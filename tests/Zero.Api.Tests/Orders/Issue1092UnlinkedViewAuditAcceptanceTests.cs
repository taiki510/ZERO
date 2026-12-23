using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1092 の A4：生きている結び付けのない報告（一度も結び付いていない・取り消した後）を 7.7 で読むと、報告を対象にした閲覧の監査
/// <c>lab_report.unlinked_viewed</c> が残る（13.12 の LI-V15 の (a)〜(e)）。実装前の受入テスト。設計は docs/specs/lab-results-import.md 13.13 の A4・7.7・8節。
/// </summary>
[Trait("Issue", "1092")]
[Trait("Status", "Pending")]
public sealed class Issue1092UnlinkedViewAuditAcceptanceTests : Issue1092LabReadsTestBase
{
    private const string Reason = "result_followup";

    /// <summary>(a) の報告の受付番号・氏名・カナ・項目の名前（監査に入れてはならない文字）。</summary>
    private static readonly string[] ReportTexts = ["ZQV-ACCESSION", "太郎", "カクウ", "HbA1c"];

    private static (string Name, Browser Browser)[] MatchingStaff(World w) => [("医事職員", w.Clerk), ("看護師", w.Nurse), ("医師", w.DoctorA)];

    /// <summary>その報告を対象にした unlinked_viewed の行のうち、形が正しいもの（成功、患者 ID なし、対象はその報告）の数。</summary>
    private Task<long> WellFormedAsync(World w, string reportId) => CountAsync("""
        SELECT count(*) FROM audit.audit_entry
        WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'lab_report.unlinked_viewed' AND outcome = 'succeeded'
          AND patient_id IS NULL AND target_type = 'lab_report' AND target_id = @r AND actor_kind = 'staff'
        """, ("t", w.Tenant.Id), ("r", Guid.Parse(reportId)));

    // ---------- (a) ----------

    [Fact]
    [Trait("Req", "REQ-702-1")]
    [Trait("Req", "REQ-704-1")]
    public async Task A4_LI_V15a_reading_a_never_linked_report_leaves_exactly_one_record_that_points_to_the_report_without_patient_name_accession_or_value()
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZQV-ACCESSION");
        var another = await NeverLinkedAsync(w, "ZQV-ANOTHER");
        var actors = new HashSet<string>();
        foreach (var (name, browser) in MatchingStaff(w))
        {
            var (all, unlinked, views) = (await AuditRowsAsync(w.Tenant), await UnlinkedViewsAsync(w.Tenant), await ViewsAsync(w));
            await OkRawAsync(DetailAsync(browser, reportId), name);
            Assert.True(unlinked + 1 == await UnlinkedViewsAsync(w.Tenant), $"{name}：閲覧の記録が1件残っていない");
            Assert.Equal(views, await ViewsAsync(w)); // 誰のものか決まっていないので、患者の閲覧としては残さない
            Assert.Equal(all + 1, await AuditRowsAsync(w.Tenant));
            actors.Add((string)(await ScalarAdminAsync(
                "SELECT actor_user_id::text FROM audit.audit_entry WHERE tenant_id = @t AND action = 'lab_report.unlinked_viewed' ORDER BY chain_seq DESC LIMIT 1", ("t", w.Tenant.Id)))!);
        }

        Assert.Equal(3, actors.Count); // 誰が見たかが、読んだ職員ごとに違う
        Assert.Equal(3, await WellFormedAsync(w, reportId));
        Assert.Equal(0, await WellFormedAsync(w, another));
        await OkRawAsync(DetailAsync(w.Clerk, reportId), "読み直し");
        Assert.Equal(4, await WellFormedAsync(w, reportId)); // 読みごとに1件（同じ職員の読み直しも残す）

        foreach (var secret in ReportTexts.Concat(ThreeItemSecrets))
            Assert.False(await AuditRowsContainAsync(w.Tenant, secret), "監査に、受付番号・氏名・項目・値のどれかが入っている");
        AssertLogsDoNotContain("太郎", "カクウ", "陽性の疑い");
    }

    // ---------- (b)・(c) ----------

    [Fact]
    [Trait("Req", "REQ-702-1")]
    [Trait("Req", "REQ-602-6")]
    public async Task A4_LI_V15b_c_after_unlinking_the_record_is_added_to_the_previous_patients_view_and_it_stops_once_the_report_is_linked_again()
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZQW-1");

        async Task ExpectAsync(string where, int unlinked, params Known[] viewed)
        {
            foreach (var (name, browser) in MatchingStaff(w))
            {
                var before = (Unlinked: await UnlinkedViewsAsync(w.Tenant), P1: await ViewsAsync(w, w.P1.Id), P2: await ViewsAsync(w, w.P2.Id), All: await ViewsAsync(w));
                await OkRawAsync(DetailAsync(browser, reportId), $"{where}・{name}");
                var after = (Unlinked: await UnlinkedViewsAsync(w.Tenant), P1: await ViewsAsync(w, w.P1.Id), P2: await ViewsAsync(w, w.P2.Id), All: await ViewsAsync(w));
                Assert.True(before.Unlinked + unlinked == after.Unlinked, $"{where}・{name}：unlinked_viewed が {after.Unlinked - before.Unlinked} 件");
                Assert.True(before.P1 + viewed.Count(p => p == w.P1) == after.P1, $"{where}・{name}：P1 の閲覧の記録が {after.P1 - before.P1} 件");
                Assert.True(before.P2 + viewed.Count(p => p == w.P2) == after.P2, $"{where}・{name}：P1' の閲覧の記録が {after.P2 - before.P2} 件");
                Assert.Equal(before.All + viewed.Length, after.All);
            }
        }

        await LinkToAsync(w, w.Clerk, reportId, w.P1, 1);
        await ExpectAsync("結び付いている", 0, w.P1);
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 1, w.P1.Id));
        await ExpectAsync("(b) 取り消した後", 1, w.P1);
        await LinkToAsync(w, w.Clerk, reportId, w.P2, 2);
        await ExpectAsync("(c) 結び付け直した後", 0, w.P1, w.P2);
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 2, w.P2.Id));
        await ExpectAsync("2度目の取消の後", 1, w.P1, w.P2);
        Assert.Equal(6, await WellFormedAsync(w, reportId));
    }

    // ---------- (d) ----------

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-703")]
    public async Task A4_LI_V15d_reads_that_return_nothing_leave_no_record_dietitian_and_admin_403_another_clinic_404_and_unauthenticated_401()
    {
        var w = await WorldAsync();
        var never = await NeverLinkedAsync(w, "ZQX-1");
        var gone = await NeverLinkedAsync(w, "ZQX-2");
        await LinkToAsync(w, w.Clerk, gone, w.P1, 1);
        AssertSuccess(await UnlinkAsync(w.Clerk, gone, 1, w.P1.Id));
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var views = await ViewsAsync(w);

        var missing = await (await DetailAsync(other.Clerk, Guid.NewGuid().ToString())).Content.ReadAsStringAsync(Ct);
        foreach (var reportId in new[] { never, gone })
        {
            foreach (var (name, browser, status) in new[]
                     {
                         ("管理栄養士", w.Dietitian, HttpStatusCode.Forbidden), ("管理者", w.Admin, HttpStatusCode.Forbidden),
                         ("別の医療機関", other.Clerk, HttpStatusCode.NotFound), ("未ログイン", NewBrowser(), HttpStatusCode.Unauthorized),
                     })
            {
                var response = await DetailAsync(browser, reportId);
                Assert.True(response.StatusCode == status, $"{name}：{(int)response.StatusCode}");
                var raw = await response.Content.ReadAsStringAsync(Ct);
                Assert.DoesNotContain("太郎", raw, StringComparison.Ordinal);
                if (status == HttpStatusCode.NotFound)
                    Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(raw, missing), "存在しない報告と違う本文");
            }
        }

        Assert.Equal(0, await UnlinkedViewsAsync(w.Tenant));
        Assert.Equal(0, await UnlinkedViewsAsync(other.Tenant));
        Assert.Equal(views, await ViewsAsync(w));
        // 照らし：同じ報告を読める職員が読めば残る（数え方が空振りしていない）
        await OkRawAsync(DetailAsync(w.Clerk, never), "医事職員");
        Assert.Equal(1, await UnlinkedViewsAsync(w.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-702-2")]
    [Trait("Req", "REQ-702-3")]
    public async Task A4_LI_V15d_when_a_reason_is_required_for_one_of_the_previous_patients_403_returns_nothing_and_leaves_no_record_and_with_a_reason_both_records_remain()
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZQY-1");
        await LinkToAsync(w, w.Clerk, reportId, w.P1, 1); // P1 は今日の受付がある。P3 はない（10日前の受付だけ）
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 1, w.P1.Id));
        await LinkToAsync(w, w.Clerk, reportId, w.P3, 2, w.O3);
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 2, w.P3.Id));
        var never = await NeverLinkedAsync(w, "ZQY-2");
        await EnableAccessReasonRequiredAsync(w.Tenant);

        foreach (var (name, browser) in MatchingStaff(w))
        {
            var (unlinked, views) = (await UnlinkedViewsAsync(w.Tenant), await ViewsAsync(w));
            var denied = await CountAuditAsync(w.Tenant, "patient.viewed_without_appointment", w.P3.Id, "denied");

            // 理由なし：403。氏名（結果の側・前の患者のどちらも）・値を返さず、成功の閲覧は1件も残らず、P3 の拒否が残る
            var refused = await DetailAsync(browser, reportId);
            await AssertProblemAsync(refused, HttpStatusCode.Forbidden, "access-reason-required");
            AssertNoneAppears(await refused.Content.ReadAsStringAsync(Ct), ["太郎", "太朗", "カクウ", "花子", "ハナコ", w.P3.Birth, .. ThreeItemSecrets]);
            Assert.True(unlinked == await UnlinkedViewsAsync(w.Tenant), $"{name}：中身を返していないのに unlinked_viewed が残った");
            Assert.Equal(views, await ViewsAsync(w));
            Assert.Equal(denied + 1, await CountAuditAsync(w.Tenant, "patient.viewed_without_appointment", w.P3.Id, "denied"));

            // 理由の符号の誤り：400。やはり何も残らない
            Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync($"{Reports}/{reportId}?accessReason=curiosity")).StatusCode);
            Assert.Equal(unlinked, await UnlinkedViewsAsync(w.Tenant));

            // 理由つき：200。unlinked_viewed 1件と、前の患者2人の閲覧が1件ずつ
            await OkRawAsync(browser.GetAsync($"{Reports}/{reportId}?accessReason={Reason}"), name);
            Assert.True(unlinked + 1 == await UnlinkedViewsAsync(w.Tenant), $"{name}：理由つきの読みで unlinked_viewed が1件残っていない");
            Assert.Equal(views + 2, await ViewsAsync(w));

            // 一度も結び付いていない報告は、理由を尋ねる患者がいないので、理由なしで読めて1件残る
            await OkRawAsync(DetailAsync(browser, never), name);
            Assert.Equal(unlinked + 2, await UnlinkedViewsAsync(w.Tenant));
        }

        Assert.Equal(3, await CountAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'patient.viewed_without_appointment' AND outcome = 'succeeded' AND access_reason = @r AND patient_id = @p",
            ("t", w.Tenant.Id), ("r", Reason), ("p", Guid.Parse(w.P3.Id))));
    }

    // ---------- (e) ----------

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task A4_LI_V15e_when_the_audit_cannot_be_written_the_never_linked_report_is_not_returned_and_after_recovery_it_is_read_with_one_record()
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZQZ-1");
        await ScalarAdminAsync("REVOKE INSERT ON audit.audit_entry FROM zero_app");
        try
        {
            foreach (var (name, browser) in MatchingStaff(w))
            {
                var response = await DetailAsync(browser, reportId);
                Assert.True((int)response.StatusCode >= 500, $"{name}：監査が書けないのに {(int)response.StatusCode}");
                var raw = await response.Content.ReadAsStringAsync(Ct);
                foreach (var secret in new[] { "太郎", "カクウ", "ZQZ-1", "HbA1c", "陽性の疑い", "9.87" }) IdentifierNoise.AssertDoesNotContainOutsideIds(secret, raw);
            }
        }
        finally
        {
            await ScalarAdminAsync("GRANT INSERT ON audit.audit_entry TO zero_app");
        }

        Assert.Equal(0, await UnlinkedViewsAsync(w.Tenant));
        await OkRawAsync(DetailAsync(w.Clerk, reportId), "直った後");
        Assert.Equal(1, await WellFormedAsync(w, reportId));
    }
}
