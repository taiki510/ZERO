using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1092 の実装のPRで足した試験（開発担当）。実装前の確かめ（PR #1097）の R1〜R3 と、設計メモで決めた自動の結び付けの byMe。
/// 設計は docs/specs/lab-results-import.md 7節（7.4・「7.7 の結び付けの形」「開く理由が要るときの形」）・8節。
/// </summary>
[Trait("Issue", "1092")]
public sealed class Issue1092ImplementationTests : Issue1092LabReadsTestBase
{
    private const string Reason = "result_followup";

    private static Task<HttpResponseMessage> PreviewAsync(Browser browser, string reportId, string patientId, string? reason = null) =>
        browser.GetAsync($"{Reports}/{reportId}/link-preview?patientId={patientId}{(reason is null ? "" : "&accessReason=" + reason)}");

    private Task<long> DeniedViewsAsync(World w, string patientId) => CountAuditAsync(w.Tenant, "patient.viewed_without_appointment", patientId, "denied");

    // ---------- R1：並べ（7.4）の閲覧の監査 ----------

    [Fact]
    [Trait("Req", "REQ-702-1")]
    public async Task R1_the_link_preview_records_the_view_of_the_report_side_too_unlinked_viewed_without_a_live_link_and_the_linked_patient_with_one()
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZRA-1");

        async Task ExpectAsync(string where, Known chosen, int unlinked, int p1, int p2)
        {
            var before = (Unlinked: await UnlinkedViewsAsync(w.Tenant), P1: await ViewsAsync(w, w.P1.Id), P2: await ViewsAsync(w, w.P2.Id), All: await AuditRowsAsync(w.Tenant));
            await OkRawAsync(PreviewAsync(w.Clerk, reportId, chosen.Id), where);
            Assert.True(before.Unlinked + unlinked == await UnlinkedViewsAsync(w.Tenant), $"{where}：unlinked_viewed の数が違う");
            Assert.True(before.P1 + p1 == await ViewsAsync(w, w.P1.Id), $"{where}：P1 の閲覧の数が違う");
            Assert.True(before.P2 + p2 == await ViewsAsync(w, w.P2.Id), $"{where}：P1' の閲覧の数が違う");
            Assert.Equal(before.All + unlinked + p1 + p2, await AuditRowsAsync(w.Tenant));
        }

        await ExpectAsync("一度も結び付いていない", w.P2, unlinked: 1, p1: 0, p2: 1);
        await LinkToAsync(w, w.Clerk, reportId, w.P1, 1);
        // P1 に結び付いた報告を P1' と並べると、P1 の結果の氏名・生年月日も見える
        await ExpectAsync("P1 に結び付いた報告を P1' と並べる", w.P2, unlinked: 0, p1: 1, p2: 1);
        await ExpectAsync("P1 に結び付いた報告を P1 と並べる", w.P1, unlinked: 0, p1: 1, p2: 0);
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 1, w.P1.Id));
        await ExpectAsync("取り消した後", w.P2, unlinked: 1, p1: 0, p2: 1);

        // 記録の形：患者 ID なし、対象はその報告
        Assert.Equal(2, await CountAsync("""
            SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'lab_report.unlinked_viewed' AND outcome = 'succeeded'
              AND patient_id IS NULL AND target_type = 'lab_report' AND target_id = @r
            """, ("t", w.Tenant.Id), ("r", Guid.Parse(reportId))));
    }

    [Fact]
    [Trait("Req", "REQ-702-1")]
    [Trait("Req", "REQ-701")]
    public async Task R1_a_link_preview_that_returns_nothing_leaves_no_view_record()
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZRB-1");
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await EnableAccessReasonRequiredAsync(w.Tenant);
        var views = await ViewsAsync(w);

        Assert.Equal(HttpStatusCode.Forbidden, (await PreviewAsync(w.Dietitian, reportId, w.P1.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PreviewAsync(other.Clerk, reportId, w.P1.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PreviewAsync(w.Clerk, reportId, Guid.NewGuid().ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PreviewAsync(w.Clerk, reportId, "zz")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PreviewAsync(w.Clerk, reportId, w.P3.Id, "curiosity")).StatusCode);
        await AssertProblemAsync(await PreviewAsync(w.Clerk, reportId, w.P3.Id), HttpStatusCode.Forbidden, "access-reason-required"); // P3 は今日の受付がない
        Assert.Equal(0, await UnlinkedViewsAsync(w.Tenant));
        Assert.Equal(0, await UnlinkedViewsAsync(other.Tenant));
        Assert.Equal(views, await ViewsAsync(w));

        await OkRawAsync(PreviewAsync(w.Clerk, reportId, w.P3.Id, Reason), "理由つき");
        Assert.Equal(1, await UnlinkedViewsAsync(w.Tenant));
        Assert.Equal(views + 1, await ViewsAsync(w));
    }

    // ---------- R2：別の医療機関に、バイトまで同じファイル ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "REQ-601-6")]
    public async Task R2_the_same_bytes_already_imported_by_another_clinic_are_a_new_import_and_never_name_that_clinics_staff_or_time()
    {
        var w = await WorldAsync();
        var other = await WorldAsync("kakuu-02", "架空第二クリニック");
        var file = Batch(ThreeItems(w.C, "ZRC-1", viaOrder: false)); // 指示・患者番号のない行なので、どちらの医療機関でも同じバイト
        var first = await ImportOkAsync(w.Nurse, file);

        var second = await ImportAsync(other.Clerk, file);
        Assert.Equal(HttpStatusCode.Created, second.Status);
        Assert.False((bool)second.Body!["alreadyImported"]!);
        Assert.Equal(1, (int)second.Body["newReportCount"]!);
        Assert.Equal(other.C.S.ClerkStaffId.ToString(), (string?)second.Body["importedBy"]!["staffId"]);
        var raw = second.Body.ToJsonString();
        foreach (var theirs in new[] { (string)first["importId"]!, w.NurseStaff.StaffId.ToString() })
            Assert.DoesNotContain(theirs, raw, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual((DateTimeOffset)first["importedAt"]!, (DateTimeOffset)second.Body["importedAt"]!);
        Assert.Equal((string?)second.Body["importId"], (string?)Assert.Single(await ImportRowsAsync(other.Clerk))["importId"]);

        // もう一度送ると、それぞれ自分の医療機関の取り込みを指す
        var again = await ImportAsync(other.Nurse, file);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal((string?)second.Body["importId"], (string?)again.Body!["importId"]);
        Assert.Equal(other.C.S.ClerkStaffId.ToString(), (string?)again.Body["importedBy"]!["staffId"]);
        Assert.Equal((string?)first["importId"], (string?)(await ImportAsync(w.Clerk, file)).Body!["importId"]);
    }

    // ---------- R3：開く理由が要る患者が2人以上いるとき ----------

    [Fact]
    [Trait("Req", "REQ-702-2")]
    [Trait("Req", "REQ-702-3")]
    public async Task R3_403_lists_every_patient_who_needs_a_reason_by_id_and_link_numbers_only_and_one_reason_opens_and_is_recorded_for_all_of_them()
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZRD-1");
        // 番号1 P1'　番号2 P1　番号3 P3　番号4 P1'（生きている）。今日の受付があるのは P1 だけにする
        await LinkToAsync(w, w.Clerk, reportId, w.P2, 1);
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 1, w.P2.Id));
        await LinkToAsync(w, w.Clerk, reportId, w.P1, 2);
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 2, w.P1.Id));
        await LinkToAsync(w, w.Clerk, reportId, w.P3, 3, w.O3);
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 3, w.P3.Id));
        await LinkToAsync(w, w.Clerk, reportId, w.P2, 4);
        await ShiftServiceDateAsync(w.C.E2, -5);
        await EnableAccessReasonRequiredAsync(w.Tenant);
        var views = await ViewsAsync(w);
        var denied = (P1: await DeniedViewsAsync(w, w.P1.Id), P2: await DeniedViewsAsync(w, w.P2.Id), P3: await DeniedViewsAsync(w, w.P3.Id));

        var refused = await DetailAsync(w.Clerk, reportId);
        await AssertProblemAsync(refused, HttpStatusCode.Forbidden, "access-reason-required");
        var raw = await refused.Content.ReadAsStringAsync(Ct);
        AssertPatients(raw, (w.P2.Id, [1, 4]), (w.P3.Id, [3]));
        AssertNoneAppears(raw, "太郎", "太朗", "花子", "カクウ", "ハナコ", w.P1.Birth, w.P2.Birth, w.P3.Birth, w.P2.Number, w.P3.Number);
        // 成功の閲覧は、受付のある P1 の分も含めて1件も残らず、拒否は理由の要る2人に1件ずつ残る
        Assert.Equal(views, await ViewsAsync(w));
        Assert.Equal((denied.P1, denied.P2 + 1, denied.P3 + 1), (await DeniedViewsAsync(w, w.P1.Id), await DeniedViewsAsync(w, w.P2.Id), await DeniedViewsAsync(w, w.P3.Id)));

        // 管理栄養士には、見せられる患者（生きている結び付け）だけ。前の患者がいることを 403 から漏らさない
        var dietitian = await DetailAsync(w.Dietitian, reportId);
        await AssertProblemAsync(dietitian, HttpStatusCode.Forbidden, "access-reason-required");
        var dietitianRaw = await dietitian.Content.ReadAsStringAsync(Ct);
        AssertPatients(dietitianRaw, (w.P2.Id, [4]));
        Assert.DoesNotContain(w.P3.Id, dietitianRaw, StringComparison.OrdinalIgnoreCase);

        // 並べ（7.4）も同じ形。選んだ P3 と、生きている結び付けの P1' の2人
        var preview = await PreviewAsync(w.Clerk, reportId, w.P3.Id);
        await AssertProblemAsync(preview, HttpStatusCode.Forbidden, "access-reason-required");
        AssertPatients(await preview.Content.ReadAsStringAsync(Ct), (w.P3.Id, [3]), (w.P2.Id, [1, 4]));
        Assert.Equal(views, await ViewsAsync(w));

        // 理由は1回の読みに1つ。受付のない2人の記録に同じ理由が残り、受付のある P1 は理由なしの閲覧として残る
        await OkRawAsync(w.Clerk.GetAsync($"{Reports}/{reportId}?accessReason={Reason}"), "理由つき");
        Assert.Equal(views + 3, await ViewsAsync(w));
        foreach (var p in new[] { w.P2, w.P3 })
            Assert.Equal(1, await CountAsync(
                "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'patient.viewed_without_appointment' AND outcome = 'succeeded' AND access_reason = @r AND patient_id = @p",
                ("t", w.Tenant.Id), ("r", Reason), ("p", Guid.Parse(p.Id))));
    }

    /// <summary>403 の accessReasonPatients が、渡した患者の ID と結び付けの番号の組だけで、ほかの項目を持たないこと。</summary>
    private static void AssertPatients(string raw, params (string Id, int[] LinkNos)[] expected)
    {
        var rows = Items(JsonNode.Parse(raw)!, "accessReasonPatients");
        Assert.All(rows, r => Assert.Equal(["linkNos", "patientId"], r.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal)));
        Assert.Equal(
            expected.Select(e => $"{e.Id}:{string.Join(',', e.LinkNos)}"),
            rows.Select(r => $"{(string)r["patientId"]!}:{string.Join(',', r["linkNos"]!.AsArray().Select(n => (int)n!))}"));
    }

    // ---------- 自動の結び付けの byMe ----------

    [Fact]
    [Trait("Req", "REQ-601-3")]
    public async Task An_automatic_link_is_not_byMe_even_for_the_staff_who_imported_the_file()
    {
        var w = await WorldAsync();
        var reportId = await LinkedReportAsync(w.V, "ZRE-1"); // 医事職員が取り込み、照合の規則が結び付けた
        var link = LinkOf(await DetailOkAsync(w.Clerk, reportId), 1);
        Assert.Equal("auto", (string?)link["method"]);
        Assert.Equal(w.C.S.ClerkStaffId.ToString(), (string?)link["linkedBy"]!["staffId"]);
        Assert.False((bool)link["byMe"]!);
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 1, w.P1.Id));
        Assert.True((bool)LinkOf(await DetailOkAsync(w.Clerk, reportId), 1)["unlink"]!["byMe"]!); // 取消は人の操作
    }
}
