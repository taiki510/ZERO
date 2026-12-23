using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1092 の A1（件数だけの口）・A6（受付番号から報告を引く口）・A7（取り込みの一覧の拒否と訂正の件数、取り込み済みの職員の名前）。実装前の受入テスト。
/// 設計は docs/specs/lab-results-import.md 13.13・13.3〜13.5・5.5・7.1〜7.3。推測した名前は <see cref="Issue1092LabReadsTestBase"/> の W1・W6〜W8。
/// </summary>
[Trait("Issue", "1092")]
[Trait("Status", "Pending")]
public sealed class Issue1092CountLookupImportsAcceptanceTests : Issue1092LabReadsTestBase
{
    /// <summary>受付番号の口が返してはならない、患者・結果の側の情報の項目。</summary>
    private static readonly string[] PatientFields =
        ["patientId", "patientNumber", "patient", "subject", "name", "nameKana", "birthDate", "sex", "orderRef", "itemNames"];

    // ---------- A1 ----------

    [Fact]
    [Trait("Req", "REQ-601-4")]
    public async Task A1_the_count_equals_the_unmatched_list_totals_after_import_link_and_unlink_even_beyond_the_list_limit_and_returns_nothing_but_two_numbers()
    {
        var w = await WorldAsync();
        Assert.Equal((0, 0), await CountOkAsync(w.Clerk)); // 0件でも 0 を返す（画面は 0件でも出す）

        var urgent = await NeverLinkedAsync(w, "A1-URGENT"); // LL を含む
        await ImportOkAsync(w.Clerk, Batch([.. TwoItems(w.C, "A1-PLAIN-1", viaOrder: false), .. TwoItems(w.C, "A1-PLAIN-2", viaOrder: false)]));
        await LinkedReportAsync(w.V, "A1-AUTO"); // 自動で結び付いた報告は数えない
        Assert.Equal((3, 1), await CountOkAsync(w.Clerk));

        await LinkToAsync(w, w.Clerk, urgent, w.P1, 1);
        Assert.Equal((2, 0), await CountOkAsync(w.Nurse));
        AssertSuccess(await UnlinkAsync(w.Clerk, urgent, 1, w.P1.Id));
        Assert.Equal((3, 1), await CountOkAsync(w.DoctorA));

        // 一覧の上限で切れていても、件数は全体の数。一覧の先頭の件数と同じ
        var list = JsonNode.Parse(await OkRawAsync(w.Clerk.GetAsync($"{Reports}/unmatched?limit=1"), "一覧"))!;
        Assert.Single(Items(list));
        Assert.Equal(((int)list["totalCount"]!, (int)list["urgentCount"]!), await CountOkAsync(w.Clerk));

        // 患者の情報・報告の ID を返さない：応答の項目は件数の2つだけ
        var raw = await OkRawAsync(w.Clerk.GetAsync(CountApi), "件数の口");
        Assert.Equal(["totalCount", "urgentCount"], PropertyNames(JsonNode.Parse(raw)).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Req", "NFR-012-2")]
    public async Task A1_the_count_leaves_no_audit_and_does_not_extend_the_session_while_the_list_does_both()
    {
        var w = await WorldAsync();
        await NeverLinkedAsync(w, "A1-AUDIT");
        await CountOkAsync(w.Clerk);
        Clock.Advance(TimeSpan.FromMinutes(1)); // 時計を進めてから呼ぶ。進めないと、時刻を延ばしていても同じ値で見分けられない
        var audits = await AuditRowsAsync(w.Tenant);
        var activity = await LastActivityAsync(w);

        for (var i = 0; i < 3; i++) await CountOkAsync(w.Clerk);
        Assert.Equal(audits, await AuditRowsAsync(w.Tenant));
        Assert.Equal(activity, await LastActivityAsync(w));

        // 照らし：同じ時計で一覧（人が開く口）を読むと、監査が残り、無操作の時刻が進む
        await UnmatchedAsync(w.Clerk);
        Assert.Equal(audits + 1, await AuditRowsAsync(w.Tenant));
        Assert.NotEqual(activity, await LastActivityAsync(w));
    }

    private async Task<string> LastActivityAsync(World w) =>
        (string)(await ScalarAdminAsync("SELECT max(last_activity_at)::text FROM access.session WHERE tenant_id = @t", ("t", w.Tenant.Id)))!;

    // ---------- 認可・医療機関の分離（A1・A6・A7） ----------

    [Theory]
    [InlineData("count")]
    [InlineData("lookup")]
    [InlineData("imports")]
    [Trait("Req", "REQ-701")]
    public async Task A1_A6_A7_dietitian_and_admin_get_403_with_a_denial_record_unauthenticated_gets_401_and_the_other_three_roles_can_read(string route)
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZQAUTH-1");
        Task<HttpResponseMessage> Send(Browser b) => route switch
        {
            "count" => b.GetAsync(CountApi),
            "lookup" => LookupAsync(b, "ZQAUTH-1"),
            _ => ImportsRawAsync(b),
        };

        foreach (var (name, browser) in new[] { ("管理栄養士", w.Dietitian), ("管理者", w.Admin) })
        {
            var denied = await CountAuditAsync(w.Tenant, "authorization.denied", null, "denied");
            var response = await Send(browser);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{name}：{(int)response.StatusCode}");
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(reportId, raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("totalCount", raw, StringComparison.Ordinal);
            Assert.Equal(denied + 1, await CountAuditAsync(w.Tenant, "authorization.denied", null, "denied"));
        }

        var anonymous = NewBrowser();
        await anonymous.VisitAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(anonymous)).StatusCode);
        foreach (var browser in new[] { w.Clerk, w.Nurse, w.DoctorA }) Assert.Equal(HttpStatusCode.OK, (await Send(browser)).StatusCode);
        if (route == "lookup")
            Assert.Equal(HttpStatusCode.BadRequest,
                (await w.Clerk.SendAsync(HttpMethod.Post, LookupApi, new JsonObject { ["accessionNo"] = "ZQAUTH-1" }, withAntiforgery: false)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task A1_A6_A7_another_clinic_sees_no_count_no_report_by_the_same_accession_number_and_no_rejection()
    {
        var w = await WorldAsync();
        await NeverLinkedAsync(w, "ZQISO-1");
        Assert.Equal(HttpStatusCode.BadRequest, (await ImportAsync(w.Clerk, File(["R,broken"]))).Status);
        Assert.Contains(await ImportRowsAsync(w.Clerk), IsRejection);

        var other = await WorldAsync("kakuu-02", "架空第二クリニック");
        Assert.Equal((0, 0), await CountOkAsync(other.Clerk));
        Assert.Empty(await LookupOkAsync(other.Clerk, "ZQISO-1")); // 別の医療機関の受付番号は、ない番号と同じ（あることを漏らさない）
        Assert.Empty(await ImportRowsAsync(other.Clerk));

        // 同じ検査会社の符号・受付番号の報告が両方にあっても、自分の医療機関のものだけを返す
        var theirs = await NeverLinkedAsync(other, "ZQISO-1");
        Assert.Equal(theirs, (string?)Assert.Single(await LookupOkAsync(other.Clerk, "ZQISO-1"))["reportId"]);
        Assert.Equal((1, 1), await CountOkAsync(other.Clerk));
        Assert.Equal((1, 1), await CountOkAsync(w.Clerk));
    }

    // ---------- A6 ----------

    [Fact]
    [Trait("Req", "REQ-602-1")]
    public async Task A6_the_accession_number_finds_exactly_its_reports_with_lab_date_and_whether_a_live_link_exists_and_returns_no_patient_information_or_value()
    {
        var w = await WorldAsync();
        // 同じ受付番号が2つの検査会社にある。名前と採取日で選ばせる
        var second = await SeedSourceAsync(w.Tenant, "LABY");
        Assert.True((await w.Admin.SendAsync(HttpMethod.Put, $"/api/admin/lab-result-sources/{second}", new { name = "架空第二検査所", active = true })).IsSuccessStatusCode);
        await ImportOkAsync(w.Clerk, Batch(ThreeItems(w.C, "ZQK-1")));
        await ImportOkAsync(w.Clerk, File(TwoItems(w.C, "ZQK-1", collected: Yesterday(w.C), viaOrder: false), source: "LABY", batch: "B-LABY"));
        await NeverLinkedAsync(w, "ZQK-10"); // 前方一致で拾わない

        var rows = await LookupOkAsync(w.Clerk, "ZQK-1");
        Assert.Equal(2, rows.Length);
        var first = rows.Single(r => (string?)r["sourceName"] == "架空検査センター");
        var other = rows.Single(r => (string?)r["sourceName"] == "架空第二検査所");
        Assert.Equal(w.C.Today, (string?)first["collectedOn"]);
        Assert.True((bool)first["linked"]!);
        Assert.Equal(Yesterday(w.C), (string?)other["collectedOn"]);
        Assert.False((bool)other["linked"]!);
        var reportId = (string)first["reportId"]!;
        foreach (var row in rows)
        {
            var raw = await OkRawAsync(DetailAsync(w.Clerk, (string)row["reportId"]!), "引いた報告を開く");
            Assert.Equal("ZQK-1", (string?)JsonNode.Parse(raw)!["accessionNo"]);
        }

        // 患者の情報・指示の番号・値を返さない
        var lookup = await OkRawAsync(LookupAsync(w.Clerk, "ZQK-1"), "受付番号の口");
        AssertNoneAppears(lookup, ["太郎", "太朗", "カクウ", w.P1.Birth, .. ThreeItemSecrets]);
        foreach (var id in new[] { w.P1.Id, w.C.O1 }) Assert.DoesNotContain(id, lookup, StringComparison.OrdinalIgnoreCase);
        var names = PropertyNames(JsonNode.Parse(lookup));
        foreach (var name in PatientFields.Concat(WithheldFields))
            Assert.False(names.Contains(name), $"返さないはずの項目 {name} がある");

        // 結び付けを取り消すと「結び付いていない」になる（一度でも結び付いたかではなく、今）
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 1, w.P1.Id));
        Assert.False((bool)(await LookupOkAsync(w.Clerk, "ZQK-1")).Single(r => (string?)r["reportId"] == reportId)["linked"]!);

        Assert.Empty(await LookupOkAsync(w.Clerk, "ZQK-99")); // ない番号は空（画面は「この受付番号の報告はありません」）
        AssertLogsDoNotContain("ZQK-1"); // 受付番号を URL に入れない（要求のログに残る。PR #1091 のセキュリティ R3）
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ZQ 1")]
    [InlineData("ＺＱ－１")]
    [InlineData("ZQ%")]
    [InlineData("ZQ-1\n")]
    [InlineData("ZQ-3456789012345678901")] // 22文字（書式の上限は20文字。4.3 の2）
    [Trait("Req", "REQ-602-1")]
    public async Task A6_an_accession_number_that_breaks_the_format_is_400_and_the_value_is_not_echoed(string? accessionNo)
    {
        var w = await WorldAsync();
        var response = await LookupAsync(w.Clerk, accessionNo);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        if (!string.IsNullOrEmpty(accessionNo)) AssertNoneAppears(await response.Content.ReadAsStringAsync(Ct), accessionNo.TrimEnd());
    }

    [Fact]
    [Trait("Req", "REQ-602-1")]
    public async Task A6_an_unknown_field_in_the_body_is_400()
    {
        var w = await WorldAsync();
        var response = await w.Clerk.PostAsync(LookupApi, new JsonObject { ["accessionNo"] = "ZQK-1", ["patientNumber"] = w.P1.Number });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); // 本文の知らない項目は 400（7節）
    }

    // ---------- A7 ----------

    [Fact]
    [Trait("Req", "REQ-601-5")]
    public async Task A7_the_import_list_mixes_rejections_newest_first_with_who_when_code_line_field_and_accession_and_shows_the_corrected_count()
    {
        var w = await WorldAsync();
        // 1 新しい報告1件　2 訂正1件　3 採取日だけが違う訂正（拒否）　4 届いた日が古い訂正（拒否）　5 決まりに合わない欄（拒否）　6 大きすぎる（行も欄も受付番号もない拒否）
        await ImportOkAsync(w.Clerk, Batch(ThreeItems(w.C, "ZQL-1")));
        await ImportOkAsync(w.Nurse, Batch(ThreeItems(w.C, "ZQL-1", hba1c: "10.21")));
        var dated = await ImportAsync(w.Nurse, Batch(TwoItems(w.C, "ZQL-1", collected: Yesterday(w.C))));
        await ImportOkAsync(w.Clerk, Batch(TwoItems(w.C, "ZQL-2", collected: Yesterday(w.C))));
        var regressed = await ImportAsync(w.Clerk, Batch(TwoItems(w.C, "ZQL-2", hba1c: "7.11", collected: Yesterday(w.C), reported: Yesterday(w.C))));
        var invalid = await ImportAsync(w.Nurse, Batch(R("ZQL-3", "", w.P1.Number, w.C.Today, value: "8.88"), R("ZQL-3", "", w.P1.Number, w.C.Today, item: "FPG", value: "1e3")));
        var tooLarge = await ImportAsync(w.Clerk, new byte[(1024 * 1024) + 1]);
        Assert.Equal("report-identity-changed", CodeOf(dated));
        Assert.Equal("collectedOn", (string?)dated.Body!["field"]);
        Assert.Equal("report-date-regressed", CodeOf(regressed));
        Assert.Equal("reportedOn", (string?)regressed.Body!["field"]);
        Assert.Equal("field-invalid", CodeOf(invalid));
        Assert.Equal("file-too-large", CodeOf(tooLarge));

        var raw = await OkRawAsync(ImportsRawAsync(w.Clerk), "取り込みの一覧");
        var rows = Items(JsonNode.Parse(raw)!);
        Assert.Equal(["file-too-large", "field-invalid", "report-date-regressed", null, "report-identity-changed", null, null], rows.Select(r => (string?)r["code"]));

        // 拒否の行は、取り込んだときの応答と同じ符号・行・欄・受付番号。職員はその操作をした人
        foreach (var (row, response, who) in new[] { (rows[0], tooLarge, ClerkName), (rows[1], invalid, "試験 職員42"), (rows[2], regressed, ClerkName), (rows[4], dated, "試験 職員42") })
        {
            Assert.Equal(CodeOf(response), (string?)row["code"]);
            Assert.Equal((int?)response.Body!["line"], (int?)row["line"]);
            Assert.Equal((string?)response.Body["field"], (string?)row["field"]);
            Assert.Equal((string?)response.Body["accessionNo"], (string?)row["accessionNo"]);
            Assert.Equal(who, (string?)row["rejectedBy"]!["displayName"]);
            Assert.NotNull((DateTimeOffset?)row["rejectedAt"]);
        }

        Assert.Equal("ZQL-1", (string?)rows[4]["accessionNo"]);
        Assert.Equal(w.NurseStaff.StaffId.ToString(), (string?)rows[4]["rejectedBy"]!["staffId"]);
        Assert.Equal(3, (int?)rows[1]["line"]); // 見出し行が1行目。2つ目の結果の行
        Assert.Null(rows[0]["line"]);
        Assert.Null(rows[0]["accessionNo"]);

        // 訂正の件数
        Assert.Equal([0, 1, 0], new[] { rows[3], rows[5], rows[6] }.Select(r => (int)r["correctedReportCount"]!));
        Assert.Equal(ClerkName, (string?)rows[6]["importedBy"]!["displayName"]);

        // 拒否の行に、ファイルの名前・氏名・カナ・患者番号の欄・値を出さない（5.5）
        foreach (var rejection in rows.Where(IsRejection))
        {
            AssertNoneAppears(rejection.ToJsonString(), "result-0001", ".csv", "太郎", "カクウ", w.P1.Birth, "8.88", "1e3", "7.11");
            Assert.DoesNotContain("fileName", PropertyNames(rejection));
        }

        // 受付番号のある拒否からは、A6 の口で前の報告を引ける（13.4 の5）
        Assert.Equal(await ReportIdAsync(w.C, "ZQL-1"), (string?)Assert.Single(await LookupOkAsync(w.Clerk, (string)rows[4]["accessionNo"]!))["reportId"]);

        // 件数の指定は、取り込んだ行と拒んだ行を合わせて新しい順に数える
        Assert.Equal("file-too-large", (string?)Assert.Single(await ImportRowsAsync(w.Clerk, 1))["code"]);
        Assert.Equal(rows.Take(4).Select(r => (string?)r["code"]), (await ImportRowsAsync(w.Clerk, 4)).Select(r => (string?)r["code"]));
    }

    [Fact]
    [Trait("Req", "REQ-601-6")]
    public async Task A7_already_imported_names_the_staff_who_imported_it_first_not_the_staff_who_sent_it_again_and_writes_nothing()
    {
        var w = await WorldAsync();
        var file = Batch(ThreeItems(w.C, "ZQM-1"));
        await ImportOkAsync(w.Clerk, file);
        var importedAt = (DateTimeOffset?)Assert.Single(await ImportRowsAsync(w.Clerk))["importedAt"];
        var rows = await RowsAsync(w.Tenant);

        var again = await ImportAsync(w.Nurse, file);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.True((bool)again.Body!["alreadyImported"]!);
        Assert.Equal(ClerkName, (string?)(again.Body["importedBy"] as JsonObject)?["displayName"]);
        Assert.Equal(w.C.S.ClerkStaffId.ToString(), (string?)(again.Body["importedBy"] as JsonObject)?["staffId"]);
        Assert.Equal(importedAt, (DateTimeOffset?)again.Body["importedAt"]);
        Assert.Equal(rows, await RowsAsync(w.Tenant));
    }
}
