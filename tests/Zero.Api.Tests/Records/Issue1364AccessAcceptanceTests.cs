using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 前の受診の読みの、操作の権限・閲覧の記録・開く理由・別の医療機関・途中の失敗（#1364、リスクA。設計メモ 7.2・7.6〜7.8）と、
/// 処方の古い版の読みの「開く理由」の決め方（7.6 の表。PV-23）。前提は <see cref="Issue1364TestBase"/>。
/// </summary>
[Trait("Issue", "1364")]
[Trait("Status", "Pending")]
public sealed class Issue1364AccessAcceptanceTests : Issue1364TestBase
{
    private const string Reason = "result_followup";

    /// <summary>記録1件・処方1件のある前の受診（28日前）。</summary>
    private async Task<(Setup S, MasterIds M, string P, string Past, Soap Soap, string Rx)> OnePastVisitAsync()
    {
        var (s, m, p) = await OnePatientAsync();
        var past = await VisitAsync(s, p);
        var soap = await SoapAsync(s.Physician, p, past);
        var (rx, _) = await FinalizedRxAsync(s, m, p, past);
        await AgeAsync(s.Tenant, 28);
        return (s, m, p, past, soap, rx);
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, HttpStatusCode status, params string[] secrets)
    {
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{(int)status} のはずが {(int)response.StatusCode}：{raw}");
        AssertNoPatientData(raw);
        Assert.DoesNotContain(PlanMark, raw, StringComparison.Ordinal);
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, raw, StringComparison.Ordinal));
    }

    /// <summary>閲覧の記録のうち、対象が「過去の記録の一覧」・ID が患者のもの。</summary>
    private Task<long> HistoryTargetAsync(Setup s, string patientId, string action, string outcome, string? reason = null) =>
        CountAsync("""
            SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome = @o
              AND target_type = 'patient_record_history' AND target_id = @p AND patient_id = @p AND coalesce(access_reason, '') = @r
            """, ("t", s.Tenant.Id), ("a", action), ("o", outcome), ("p", Guid.Parse(patientId)), ("r", reason ?? ""));

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task PV24_only_physicians_can_read_and_each_refusal_is_recorded_once_without_a_view_record()
    {
        var (s, _, p, past, soap, rx) = await OnePastVisitAsync();
        var today = await VisitAsync(s, p); // 今日の受付なので、理由の要否とは関係なく職種だけで決まる
        Assert.Equal([past], VisitIds(await PreviousOkAsync(s.Physician, today, p)));

        var others = new List<(string Role, Browser Browser)> { ("医事職員", s.Clerk) };
        foreach (var (user, name, role) in new[] { ("test-user-21", "看護師", Role.Nurse), ("test-user-22", "管理栄養士", Role.Dietitian), ("test-user-23", "管理者", Role.Admin) })
            others.Add((name, (await LoginStaffAsync(s.Tenant, user, "架空 " + name, role)).Browser));
        foreach (var (role, browser) in others)
        {
            var (denials, views) = (await AuthorizationDenialsAsync(), await ViewsAsync(s.Tenant));
            await AssertRefusedAsync(await PreviousAsync(browser, today), HttpStatusCode.Forbidden, past, soap.RecordId, rx, p);
            Assert.True(await AuthorizationDenialsAsync() == denials + 1, $"{role}：拒否の記録が1件増えていない");
            Assert.True(await ViewsAsync(s.Tenant) == views, $"{role}：閲覧の記録が変わった");
        }

        var before = await ViewsAsync(s.Tenant);
        await AssertRefusedAsync(await PreviousAsync(NewBrowser(), today), HttpStatusCode.Unauthorized, past, soap.RecordId, rx, p);
        Assert.Equal(before, await ViewsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    [Trait("Req", "REQ-302-6")]
    public async Task PV7_every_read_from_todays_visit_leaves_one_view_record_without_contents_and_changes_nothing()
    {
        var (s, _, p, past, _, _) = await OnePastVisitAsync();
        var today = await VisitAsync(s, p);
        var rows = await ClinicalRowsAsync(s.Tenant);

        var before = await ViewsAsync(s.Tenant);
        await PreviousOkAsync(s.Physician, today, p);
        await PreviousOkAsync(s.Physician, today, p); // 読み直し・二重の送信
        await PreviousOkAsync(s.Physician, today, p, $"?before={past}"); // 続き

        Assert.Equal((before.Viewed + 3, before.WithoutVisit, before.WithoutVisitDenied), await ViewsAsync(s.Tenant));
        Assert.Equal(3L, await HistoryTargetAsync(s, p, "patient.viewed", "succeeded"));
        Assert.False(await AuditRowsContainAsync(s.Tenant, PlanMark));
        AssertLogsDoNotContain(PlanMark, "架空　太郎", "カクウ　タロウ");
        Assert.Equal(rows, await ClinicalRowsAsync(s.Tenant)); // 受付・記録・処方を何も変えない
    }

    [Fact]
    [Trait("Req", "REQ-702-2")]
    [Trait("Req", "REQ-704")]
    public async Task PV7_from_a_past_visit_a_reason_is_needed_when_the_setting_is_on_even_if_the_patient_also_has_a_visit_today()
    {
        var (s, m, p) = await OnePatientAsync();
        var older = await VisitAsync(s, p);
        await SoapAsync(s.Physician, p, older);
        await FinalizedRxAsync(s, m, p, older);
        await AgeAsync(s.Tenant, 28);
        var past = await VisitAsync(s, p);
        await AgeAsync(s.Tenant, 28);

        // 理由を求めない設定：受付なしの閲覧として残る
        var before = await ViewsAsync(s.Tenant);
        await PreviousOkAsync(s.Physician, past, p);
        Assert.Equal((before.Viewed, before.WithoutVisit + 1, before.WithoutVisitDenied), await ViewsAsync(s.Tenant));

        await EnableAccessReasonRequiredAsync(s.Tenant);
        foreach (var patientHasVisitToday in new[] { false, true })
        {
            // 同じ患者に今日の受付があっても、パスの受付で決める（7.6 の4。同じ画面の受付ごとの読みと割れない）
            if (patientHasVisitToday) await VisitAsync(s, p);
            foreach (var query in new[] { "", $"?before={older}" }) // 最初の読みと続きの読み
            {
                var with = (query.Length == 0 ? "?" : query + "&") + "accessReason=";
                before = await ViewsAsync(s.Tenant);
                using var refused = await PreviousAsync(s.Physician, past, query);
                await AssertRefusedAsync(refused, HttpStatusCode.Forbidden, older);
                Assert.Equal(ProblemOf("access-reason-required"), await ProblemTypeAsync(refused));
                Assert.Equal((before.Viewed, before.WithoutVisit, before.WithoutVisitDenied + 1), await ViewsAsync(s.Tenant));

                using var bad = await PreviousAsync(s.Physician, past, with + "curiosity");
                await AssertRefusedAsync(bad, HttpStatusCode.BadRequest, older);
                Assert.NotNull((await JsonOf(bad))!["errors"]?["accessReason"]);
                Assert.Equal((before.Viewed, before.WithoutVisit, before.WithoutVisitDenied + 1), await ViewsAsync(s.Tenant));

                var recorded = await HistoryTargetAsync(s, p, "patient.viewed_without_appointment", "succeeded", Reason);
                await PreviousOkAsync(s.Physician, past, p, with + Reason);
                Assert.Equal((before.Viewed, before.WithoutVisit + 1, before.WithoutVisitDenied + 1), await ViewsAsync(s.Tenant));
                Assert.Equal(recorded + 1, await HistoryTargetAsync(s, p, "patient.viewed_without_appointment", "succeeded", Reason));
            }
        }

        // 今日の受付からは、理由を求めない
        await PreviousOkAsync(s.Physician, await VisitAsync(s, p, diabetes: true), p);
        Assert.False(await AuditRowsContainAsync(s.Tenant, PlanMark));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task PV7_another_clinics_visit_is_404_with_the_same_body_as_a_missing_one_and_leaves_no_record_in_either_clinic()
    {
        var (s, _, p, past, soap, rx) = await OnePastVisitAsync();
        var today = await VisitAsync(s, p);
        var clinic2 = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var before = (await ViewsAsync(s.Tenant), await ViewsAsync(clinic2.Tenant));

        using var missing = await PreviousAsync(clinic2.Physician, Guid.NewGuid().ToString());
        var missingBody = await missing.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        foreach (var query in new[] { "", $"?before={past}", $"?accessReason={Reason}" })
        {
            using var response = await PreviousAsync(clinic2.Physician, today, query);
            await AssertRefusedAsync(response, HttpStatusCode.NotFound, past, soap.RecordId, rx, p);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(missingBody, await response.Content.ReadAsStringAsync(Ct)));
        }

        Assert.Equal(before, (await ViewsAsync(s.Tenant), await ViewsAsync(clinic2.Tenant)));
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task PV7_when_the_view_cannot_be_recorded_no_contents_are_returned()
    {
        var (s, _, p, past, soap, rx) = await OnePastVisitAsync();
        var today = await VisitAsync(s, p);
        var before = await ViewsAsync(s.Tenant);
        await using (await HoldAuditLockAsync(s.Tenant))
        {
            using var response = await PreviousAsync(s.Physician, today);
            await AssertRefusedAsync(response, HttpStatusCode.ServiceUnavailable, past, soap.RecordId, rx, p);
        }

        Assert.Equal(before, await ViewsAsync(s.Tenant));
        Assert.Equal([past], VisitIds(await PreviousOkAsync(s.Physician, today, p))); // 握りを離せば読める（準備の確かめ）
    }

    /// <summary>
    /// PV-23：前の受診の処方の古い版を、今日の診察から開く。理由の要否は、処方の受付の日でなく「患者の今日の受付」で決める（記録の版と同じ）。
    /// 読み1回ごとに patient.viewed が1件増え、受付なしの閲覧は、成功も拒否も増えない。
    /// </summary>
    [Theory]
    [Trait("Req", "REQ-704")]
    [Trait("Req", "REQ-702-2")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PV23_opening_the_old_versions_of_a_previous_prescription_and_record_during_todays_visit_is_an_ordinary_view_without_a_reason(bool reasonRequired)
    {
        var (s, _, p, past, soap, rx) = await OnePastVisitAsync();
        var today = await VisitAsync(s, p);
        if (reasonRequired) await EnableAccessReasonRequiredAsync(s.Tenant);
        Assert.Equal([past], VisitIds(await PreviousOkAsync(s.Physician, today, p)));

        foreach (var path in new[] { $"{Rx}/{rx}/versions", $"{Rec}/{soap.RecordId}/versions", $"{Rec}/{soap.RecordId}/versions/{soap.VersionId}" })
        {
            var before = await ViewsAsync(s.Tenant);
            using var response = await s.Physician.GetAsync(path);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
            Assert.True((before.Viewed + 1, before.WithoutVisit, before.WithoutVisitDenied) == await ViewsAsync(s.Tenant), $"{path}：閲覧の記録が「今日の受付のある患者の閲覧」1件でない");
        }
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    [Trait("Req", "REQ-702-2")]
    public async Task PV23_without_a_visit_today_the_old_versions_need_a_reason_and_the_chosen_reason_is_recorded()
    {
        var (s, _, p, past, soap, rx) = await OnePastVisitAsync();
        await EnableAccessReasonRequiredAsync(s.Tenant);
        Assert.Equal(HttpStatusCode.Forbidden, (await PreviousAsync(s.Physician, past)).StatusCode);
        await PreviousOkAsync(s.Physician, past, p, "?accessReason=" + Reason);

        foreach (var path in new[] { $"{Rx}/{rx}/versions", $"{Rec}/{soap.RecordId}/versions" })
        {
            var before = await ViewsAsync(s.Tenant);
            var recorded = await ReasonViewsAsync(s, p);
            using var refused = await s.Physician.GetAsync(path);
            await AssertRefusedAsync(refused, HttpStatusCode.Forbidden);
            Assert.Equal(ProblemOf("access-reason-required"), await ProblemTypeAsync(refused));
            await OkAsync(s.Physician.GetAsync($"{path}?accessReason={Reason}"));
            Assert.Equal((before.Viewed, before.WithoutVisit + 1, before.WithoutVisitDenied + 1), await ViewsAsync(s.Tenant));
            Assert.Equal(recorded + 1, await ReasonViewsAsync(s, p));
        }
    }

    /// <summary>選んだ理由つきの「受付なしの閲覧」のうち、その患者のもの（版の口の対象の種類は、処方と記録で違うので問わない）。</summary>
    private Task<long> ReasonViewsAsync(Setup s, string patientId) => CountAsync("""
        SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'patient.viewed_without_appointment' AND outcome = 'succeeded'
          AND access_reason = @r AND patient_id = @p
        """, ("t", s.Tenant.Id), ("r", Reason), ("p", Guid.Parse(patientId)));

    /// <summary>受付・記録・処方の表の、その医療機関の全行（読むだけで何も変わらないことを、中身で比べる）。</summary>
    private async Task<string> ClinicalRowsAsync(TestTenant tenant)
    {
        var parts = new List<string>();
        foreach (var table in new[]
                 {
                     "reception.encounter", "reception.encounter_state", "records.clinical_record", "records.record_draft", "records.record_version", "orders.prescription",
                     "orders.prescription_draft", "orders.prescription_version", "orders.prescription_cancellation",
                 })
        {
            parts.Add(table + "\n" + (string)(await ScalarAdminAsync(
                $"SELECT coalesce(string_agg(to_jsonb(x)::text, E'\\n' ORDER BY to_jsonb(x)::text), '') FROM {table} x WHERE tenant_id = @t", ("t", tenant.Id)))!);
        }

        return string.Join("\n--\n", parts);
    }
}
