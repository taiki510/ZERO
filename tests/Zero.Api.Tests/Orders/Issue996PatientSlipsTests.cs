using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 患者の処方箋の一覧（8.4）と、「今日の受付があるか」を患者で決めること（9.2）の受入試験（#996、M3-12d、リスクA。prescription-slips.md 12.1 の PS-49）。
/// 実装より先に qa が、実装者とは独立に書いた。
/// </summary>
[Trait("Issue", "996")]
public sealed class Issue996PatientSlipsTests : Issue541SlipTestBase
{
    private const string WithoutVisit = "patient.viewed_without_appointment";

    private static Task<HttpResponseMessage> PatientSlipsAsync(Browser browser, string patientId, string? accessReason = null) =>
        browser.GetAsync($"/api/patients/{patientId}/prescription-slips" + (accessReason is null ? "" : $"?accessReason={accessReason}"));

    private static async Task<JsonNode> PatientSlipsOkAsync(Browser browser, string patientId, string? accessReason = null) =>
        await OkAsync(await PatientSlipsAsync(browser, patientId, accessReason), HttpStatusCode.OK);

    private static List<string> EncountersOf(JsonNode list) => [.. list["encounters"]!.AsArray().Select(e => (string)e!["encounterId"]!)];

    private static List<string> PrescriptionsOf(JsonNode list) =>
        [.. list["encounters"]!.AsArray().SelectMany(e => e!["prescriptions"]!.AsArray()).Select(p => (string)p!["prescriptionId"]!)];

    private static JsonNode EntryOf(JsonNode list, RxOf r) =>
        list["encounters"]!.AsArray().Single(e => (string)e!["encounterId"]! == r.At.E)!["prescriptions"]!.AsArray().Single(p => (string)p!["prescriptionId"]! == r.Rx)!;

    /// <summary>同じ患者の次の受付（既定では「保険なし」を選ぶ）。</summary>
    private static async Task<Visit> NextVisitAsync(World w, Visit previous, bool selectNoInsurance = true)
    {
        var visit = previous with { E = await CreateOkAsync(w.Clerk, CreateBody(previous.P, w.S, visitKind: "return", sameDayReason: "架空の理由：同じ日の2回目")) };
        if (selectNoInsurance) await SelectAsync(w, visit, null, [], null);
        return visit;
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS49_a_handed_over_slip_of_an_earlier_day_is_found_from_the_patient_and_reissued_from_its_visit()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var slip = await IssueOkAsync(w, r);
        await OkAsync(await HandOverAsync(w.Clerk, slip.Id, at), HttpStatusCode.OK);
        await AgeAsync(w.Tenant, 1);
        Assert.Null(await AttentionOfAsync(w, r.Rx)); // 訂正も取消もない今の紙は、対応待ち（8.3）には出ない
        Assert.Null(RowOf(await ListAsync(w.Clerk), at.E)); // 今日の受付一覧にも出ない

        var response = await PatientSlipsAsync(w.Clerk, at.P);
        AssertNoStore(response);
        var list = await OkAsync(response, HttpStatusCode.OK);
        Assert.Equal((at.P, false), ((string)list["patientId"]!, list["truncated"]!.GetValue<bool>()));
        var encounter = Assert.Single(list["encounters"]!.AsArray())!;
        var original = await GetEncounterAsync(w.Clerk, at.E);
        Assert.Equal((at.E, (await TodayAsync()).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ((string)encounter["encounterId"]!, (string)encounter["serviceDate"]!));
        Assert.Equal(original["acceptedAt"]!.GetValue<DateTimeOffset>(), encounter["acceptedAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal(("内科", w.S.PhysicianStaff.StaffId.ToString(), "架空 医師一"),
            ((string)encounter["departmentName"]!, (string)encounter["attendingPhysician"]!["staffId"]!, (string)encounter["attendingPhysician"]!["displayName"]!));

        var entry = EntryOf(list, r);
        Assert.Equal((1, "current", "outside", 1, false, false), ((int)entry["versionNumber"]!, (string)entry["state"]!, (string)entry["dispensing"]!, (int)entry["slipCount"]!,
            entry["settlementRequired"]!.GetValue<bool>(), entry["newVersionPending"]!.GetValue<bool>()));
        var last = entry["lastSlip"]!;
        Assert.Equal((1, (string)slip.Document["slipLabel"]!, "current", "recorded", await SlipColumnAsync(slip.Id, "slip_date")),
            ((int)last["issueNumber"]!, (string)last["slipLabel"]!, (string)last["status"]!, (string)last["handover"]!, (string)last["slipDate"]!));
        Assert.NotNull(last["issuedAt"]);

        var second = await IssueOkAsync(w, r, "lost"); // この受付から同じ版の再発行ができる
        Assert.Equal(2, second.IssueNumber);
        last = EntryOf(await PatientSlipsOkAsync(w.Physician, at.P), r)["lastSlip"]!; // 医師も読める。最後の紙は第2回
        Assert.Equal((2, "not-recorded"), ((int)last["issueNumber"]!, (string)last["handover"]!));
    }

    [Fact]
    [Trait("Req", "REQ-511-1")]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-560")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS49_the_same_prescriptions_as_the_visit_list_appear_newest_visit_first_and_no_drug_or_dose_is_returned()
    {
        var w = await WorldAsync();
        var old = await VisitAsync(w);
        var never = await FinalizedAsync(w, old); // 一度も刷っていない前の日の院外処方
        var inside = await FinalizedInsideAsync(w, old); // 発行のない院内の処方
        var turnedInside = await FinalizedAsync(w, old);
        await IssueOkAsync(w, turnedInside);
        var (draft, revision) = await CreateRxOkAsync(w.Physician, old.E, old.P);
        await SaveRxOkAsync(w.Physician, draft, old.P, old.E, revision, StandardLine(w.M, 1, "1"));
        await AgeAsync(w.Tenant, 1);
        await CorrectAsync(w, turnedInside, "inside");
        var empty = await NextVisitAsync(w, old); // 処方のない受付は出ない
        await AgeAsync(w.Tenant, 1);
        var today = await NextVisitAsync(w, old);
        var cancelled = await FinalizedAsync(w, today);
        await IssueOkAsync(w, cancelled);
        await CancelRxAsync(w, cancelled);
        // 処方の取消の後に受付も取消した形（取り消しの口で止まりうるので、管理用の接続で状態だけを変える）。始末の要る紙が残るので、除かない
        await ReplicaAsync(("UPDATE reception.encounter_state SET status = 'cancelled' WHERE tenant_id = @t AND encounter_id = @e", [("t", w.Tenant.Id), ("e", Guid.Parse(today.E))]));

        var response = await PatientSlipsAsync(w.Clerk, old.P);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var list = await OkAsync(response, HttpStatusCode.OK);
        Assert.Equal([today.E, old.E], EncountersOf(list));
        Assert.DoesNotContain(empty.E, EncountersOf(list));
        Assert.DoesNotContain(inside.Rx, PrescriptionsOf(list));
        Assert.DoesNotContain(draft, PrescriptionsOf(list));
        foreach (var at in new[] { today, old }) // 条件は 8.1 と同じ1つの関数
            Assert.Equal((await SlipsOfOkAsync(w.Clerk, at.E))["prescriptions"]!.AsArray().Select(p => (string)p!["prescriptionId"]!),
                list["encounters"]!.AsArray().Single(e => (string)e!["encounterId"]! == at.E)!["prescriptions"]!.AsArray().Select(p => (string)p!["prescriptionId"]!));

        var first = EntryOf(list, never);
        Assert.Equal(("current", "outside", 0), ((string)first["state"]!, (string)first["dispensing"]!, (int)first["slipCount"]!));
        Assert.True(first.AsObject().ContainsKey("lastSlip"));
        Assert.Null(first["lastSlip"]);
        var turned = EntryOf(list, turnedInside);
        Assert.Equal((2, "current", "inside", true, false, "outdated"), ((int)turned["versionNumber"]!, (string)turned["state"]!, (string)turned["dispensing"]!, turned["settlementRequired"]!.GetValue<bool>(),
            turned["newVersionPending"]!.GetValue<bool>(), (string)turned["lastSlip"]!["status"]!));
        var gone = EntryOf(list, cancelled);
        Assert.Equal(("cancelled", true, "outdated"), ((string)gone["state"]!, gone["settlementRequired"]!.GetValue<bool>(), (string)gone["lastSlip"]!["status"]!));

        foreach (var fragment in new[] { DrugAName, "架空薬", "錠", "毎食後", "製剤量", "日分", CorrectionReason })
            Assert.DoesNotContain(fragment, text, StringComparison.Ordinal); // 応答の生の本文に当てる
    }

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-562")]
    [Trait("Hazard", "HZ-001")]
    public async Task PS49_no_prescription_of_another_patient_tenant_or_role_is_read()
    {
        var a = await WorldAsync();
        var b = await WorldAsync("kakuu-02", "架空第二クリニック");
        var (at1, at2) = (await VisitAsync(a, 1), await VisitAsync(a, 2)); // 氏名・カナが同じ
        var (r1, r2) = (await FinalizedAsync(a, at1), await FinalizedAsync(a, at2));
        await IssueOkAsync(a, r2);

        Assert.Equal([r1.Rx], PrescriptionsOf(await PatientSlipsOkAsync(a.Clerk, at1.P)));
        Assert.Equal([r2.Rx], PrescriptionsOf(await PatientSlipsOkAsync(a.Clerk, at2.P)));

        // 別の医療機関の患者は、実在しない患者と同じ 404
        var foreign = await PatientSlipsAsync(b.Clerk, at2.P);
        var unknown = await PatientSlipsAsync(b.Clerk, Guid.NewGuid().ToString());
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (foreign.StatusCode, unknown.StatusCode));
        var foreignText = await foreign.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(r2.Rx, foreignText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(at2.E, foreignText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await CountAuditAsync(b.Tenant, "patient.viewed", at2.P));

        var dietitian = await LoginAsync(a.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);
        var nurse = await LoginAsync(a.Tenant, "test-user-21", "架空 看護一", Role.Nurse);
        foreach (var browser in new[] { dietitian, nurse })
        {
            var refused = await PatientSlipsAsync(browser, at2.P);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.DoesNotContain(r2.Rx, await refused.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await PatientSlipsAsync(NewBrowser(), at2.P)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutSettingAsync(a.Admin, "staff.prescription_print_roles", NurseOnly)).StatusCode);
        Assert.Equal([r2.Rx], PrescriptionsOf(await PatientSlipsOkAsync(nurse, at2.P)));
        Assert.Equal(HttpStatusCode.Forbidden, (await PatientSlipsAsync(dietitian, at2.P)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-801-1")]
    [Trait("Req", "REQ-511-3")]
    public async Task PS49_without_a_visit_today_the_reason_is_required_when_the_setting_asks_for_it_and_one_view_is_recorded()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        await FinalizedAsync(w, at);
        await AgeAsync(w.Tenant, 1);
        await EnableAccessReasonRequiredAsync(w.Tenant);
        var (viewed, denied) = (await CountAuditAsync(w.Tenant, WithoutVisit, at.P, "succeeded"), await CountAuditAsync(w.Tenant, WithoutVisit, at.P, "denied"));
        var withVisit = await CountAuditAsync(w.Tenant, "patient.viewed", at.P);
        var refused = await PatientSlipsAsync(w.Clerk, at.P);
        Assert.DoesNotContain(at.E, await refused.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        await ProblemAsync(refused, HttpStatusCode.Forbidden, "access-reason-required");
        // 閲覧の記録は増えず、拒否が1件残る（audit-integrity-chain.md 12.4 の OpenAsync。9.2）
        Assert.Equal((viewed, denied + 1), (await CountAuditAsync(w.Tenant, WithoutVisit, at.P, "succeeded"), await CountAuditAsync(w.Tenant, WithoutVisit, at.P, "denied")));

        await PatientSlipsOkAsync(w.Clerk, at.P, AccessReason);
        Assert.Equal((viewed + 1, denied + 1), (await CountAuditAsync(w.Tenant, WithoutVisit, at.P, "succeeded"), await CountAuditAsync(w.Tenant, WithoutVisit, at.P, "denied")));
        Assert.Equal(withVisit, await CountAuditAsync(w.Tenant, "patient.viewed", at.P)); // 今日の受付があるときの閲覧としては残らない
    }

    /// <summary>
    /// 今日の受付もある患者は、患者の画面が理由なしで開く。前の日の受付の処方箋の読み・控え・再発行も理由なしで通る（読む受付の日でなく患者で決める。9.2）。
    /// 今日の受付が取消されていれば、理由が要る。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-801-1")]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS49_a_patient_with_a_visit_today_is_not_asked_for_a_reason_on_the_slips_of_an_earlier_visit()
    {
        var w = await WorldAsync();
        var old = await VisitAsync(w);
        var r = await FinalizedAsync(w, old);
        var slip = await IssueOkAsync(w, r);
        await AgeAsync(w.Tenant, 1);
        await EnableAccessReasonRequiredAsync(w.Tenant);
        var today = await NextVisitAsync(w, old);
        var (viewed, without) = (await CountAuditAsync(w.Tenant, "patient.viewed", old.P), await CountAuditAsync(w.Tenant, WithoutVisit, old.P));

        await PatientSlipsOkAsync(w.Clerk, old.P);
        var digest = (string)RxEntry(await SlipsOfOkAsync(w.Clerk, old.E), r.Rx)["previewDigest"]!;
        await OkAsync(await w.Clerk.GetAsync($"{Slips}/{slip.Id}"), HttpStatusCode.OK);
        var body = IssueBody(r, cause: "lost");
        body["previewDigest"] = digest;
        await OkAsync(await PostIssueAsync(w.Clerk, r.Rx, body), HttpStatusCode.Created);
        Assert.Equal((viewed + 4, without), (await CountAuditAsync(w.Tenant, "patient.viewed", old.P), await CountAuditAsync(w.Tenant, WithoutVisit, old.P)));

        await OkAsync(await CancelAsync(w.Clerk, today.E, today.P, "架空の理由：受付の誤り"), HttpStatusCode.OK, HttpStatusCode.NoContent);
        await ProblemAsync(await PatientSlipsAsync(w.Clerk, old.P), HttpStatusCode.Forbidden, "access-reason-required");
        await ProblemAsync(await SlipsOfAsync(w.Clerk, old.E), HttpStatusCode.Forbidden, "access-reason-required");
        await ProblemAsync(await w.Clerk.GetAsync($"{Slips}/{slip.Id}"), HttpStatusCode.Forbidden, "access-reason-required");
        var rows = await SlipRowsAsync(w.Tenant);
        var again = IssueBody(r, cause: "lost");
        again["previewDigest"] = await DigestAsync(w.Clerk, r.Rx, old.E);
        await ProblemAsync(await PostIssueAsync(w.Clerk, r.Rx, again), HttpStatusCode.Forbidden, "access-reason-required");
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant)); // 発行の行だけが残らない
    }

    [Fact]
    [Trait("Req", "REQ-511-1")]
    public async Task PS49_the_newest_50_visits_are_kept_whole_and_the_cut_is_told()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var visits = new List<Visit>();
        for (var i = 0; i < 51; i++)
        {
            if (i > 0) at = await NextVisitAsync(w, at, selectNoInsurance: false);
            await FinalizedAsync(w, at);
            if (i % 2 == 0) await FinalizedAsync(w, at); // 1つの受付に処方が2つある形を混ぜる（処方の数で切ると、並びと truncated がずれる）
            visits.Add(at);
            if (i < 49) continue;
            var list = await PatientSlipsOkAsync(w.Clerk, at.P);
            Assert.Equal(i == 50, list["truncated"]!.GetValue<bool>()); // ちょうど50件では偽
            Assert.Equal(visits.AsEnumerable().Reverse().Take(50).Select(v => v.E), EncountersOf(list));
            foreach (var encounter in list["encounters"]!.AsArray())
                Assert.Equal(visits.FindIndex(v => v.E == (string)encounter!["encounterId"]!) % 2 == 0 ? 2 : 1, encounter!["prescriptions"]!.AsArray().Count);
        }
    }
}

/// <summary>
/// 件数だけの口 <c>GET /api/prescription-slips/attention/count</c>（8.3・17.9・18節の3）の受入試験。口は #541 で作られていて、受付一覧の見出し（#996）が定期に読む。
/// PR #1015 のレビューで「確かめる試験がない」とされた分（#996 への申し送り）。実装済みの口なので Pending を付けない。
/// </summary>
[Trait("Issue", "996")]
public sealed class Issue996SlipAttentionCountTests : Issue541SlipTestBase
{
    private const string CountPath = AttentionPath + "/count";

    private static async Task<int> CountOfAsync(Browser browser)
    {
        var response = await browser.GetAsync(CountPath);
        AssertNoStore(response);
        var body = await OkAsync(response, HttpStatusCode.OK);
        Assert.Equal("count", Assert.Single(body.AsObject()).Key); // 件数だけ。患者の情報を返さない
        return (int)body["count"]!;
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-561")]
    public async Task The_count_follows_the_list_of_this_tenant_only()
    {
        var a = await WorldAsync();
        var b = await WorldAsync("kakuu-02", "架空第二クリニック");
        Assert.Equal((0, 0), (await CountOfAsync(a.Clerk), await CountOfAsync(b.Clerk)));
        var (first, second) = (await FinalizedAsync(a, await VisitAsync(a, 1)), await FinalizedAsync(a, await VisitAsync(a, 2)));
        var other = await FinalizedAsync(b, await VisitAsync(b));
        var slip = await IssueOkAsync(a, first);
        await IssueOkAsync(a, second);
        await IssueOkAsync(b, other);
        await AgeAsync(a.Tenant, 1); // 前の日の受付も数える
        await CorrectAsync(a, first);
        await CancelRxAsync(a, second);
        await CancelRxAsync(b, other);
        Assert.Equal((2, 1), (await CountOfAsync(a.Clerk), await CountOfAsync(b.Clerk)));
        Assert.Equal((await AttentionAsync(a.Clerk)).Count, await CountOfAsync(a.Clerk));

        // 1つの処方に始末と刷り待ちの両方があっても1件。始末しても、刷り待ちが残る間は減らない
        await OkAsync(await SettleAsync(a.Clerk, slip.Id, first.At), HttpStatusCode.OK);
        Assert.Equal(2, await CountOfAsync(a.Clerk));
        Assert.Equal((await AttentionAsync(a.Clerk)).Count, await CountOfAsync(a.Clerk));
        Assert.Equal(1, await CountOfAsync(b.Clerk));
    }

    [Fact]
    [Trait("Req", "NFR-012")]
    [Trait("Req", "REQ-801-1")]
    public async Task Reading_the_count_neither_extends_the_session_nor_writes_an_audit_entry()
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        await IssueOkAsync(w, r);
        await CorrectAsync(w, r);
        var entries = await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", w.Tenant.Id));
        await CountOfAsync(w.Clerk);
        Assert.Equal(entries, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", w.Tenant.Id)));

        await AttentionAsync(w.Clerk); // 最後の、人の操作
        Clock.Advance(TimeSpan.FromMinutes(6));
        await CountOfAsync(w.Clerk); // まだ失効していないので読める
        Clock.Advance(TimeSpan.FromMinutes(6)); // 最後の人の操作から12分。件数の読みが時刻を進めていたら、6分しかたっていないことになり通ってしまう
        Assert.False((await w.Clerk.GetAsync(AttentionPath)).IsSuccessStatusCode, "件数の読みで無操作の時刻が進み、自動ロックが効かない");
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task The_count_needs_a_login_and_the_print_view_permission()
    {
        var w = await WorldAsync();
        var dietitian = await LoginAsync(w.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);
        var nurse = await LoginAsync(w.Tenant, "test-user-21", "架空 看護一", Role.Nurse);
        foreach (var browser in new[] { dietitian, nurse })
        {
            var response = await browser.GetAsync(CountPath);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain("count", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await NewBrowser().GetAsync(CountPath)).StatusCode);
        Assert.Equal(0, await CountOfAsync(w.Physician));
    }
}
