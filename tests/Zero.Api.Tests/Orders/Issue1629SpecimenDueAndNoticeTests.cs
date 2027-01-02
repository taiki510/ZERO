using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA）の受入試験：「本日の検査」の数と採り残し、会計の下見の「送らない検査」（SC-10。設計メモ 3.5・5.1）、値を読む人への印（SC-17。4.6）。実装より先に qa が書いた。
/// </summary>
[Trait("Issue", "1629")]
[Trait("Status", "Pending")]
public sealed class Issue1629SpecimenDueAndNoticeTests : Issue1629SpecimenTestBase
{
    // ======================= SC-10 =======================

    /// <summary>受付一覧の数（医事職員・看護師・医師とも同じ）と、「本日の検査」に出るか・そのときの進み具合（出なければ null）。</summary>
    private static async Task AssertDueAsync(ScCtx x, string encounterId, LabOrder o, int count, string? progress, string when)
    {
        foreach (var reader in new[] { x.Nurse, x.Doctor, x.Clerk })
            Assert.True(await LabDueCountAsync(reader, encounterId) == count, $"{when}：labDueCount が {count} でない");
        var row = await DueOrderAsync(x.Nurse, encounterId, o.Id);
        Assert.True((string?)row?["progress"] == progress, $"{when}：「本日の検査」の進み具合が {progress ?? "（出ない）"} でなく {row?["progress"]?.ToString() ?? "（出ない）"}");
    }

    [Fact]
    [Trait("Req", "REQ-410-5")]
    [Trait("Req", "REQ-411-1")]
    [Trait("Hazard", "HZ-501")]
    [Trait("Hazard", "HZ-526")]
    public async Task SC10_the_mark_disappears_when_every_specimen_is_collected_and_comes_back_when_one_is_voided_or_left_over_after_a_result()
    {
        var x = await ScSetupAsync();
        await AssertDueAsync(x, x.E1, x.O1, 1, Ordered, "採る前");
        await CollectOkAsync(x.Nurse, x.O1, [Blood]);
        await AssertDueAsync(x, x.E1, x.O1, 1, Ordered, "血液だけ採った");
        var urine = await CollectOneAsync(x.Nurse, x.O1, UrineSpecimen);
        await AssertDueAsync(x, x.E1, x.O1, 0, Collected, "全部採った"); // 刷り直し・無効のため、「本日の検査」には残る
        await VoidOkAsync(x.Nurse, x.O1, urine, "record_error");
        await AssertDueAsync(x, x.E1, x.O1, 1, Ordered, "尿を無効にした");

        // 血液の結果だけが付いた：尿はまだ採っていない（採り残し）
        await ImportResultAsync(x, "SC10-1", ResultRow(x, "SC10-1", x.O1));
        await AssertDueAsync(x, x.E1, x.O1, 1, HasResult, "血液の結果だけが付いた");
        // 結果が付いた後でも、残りを採れる。採れば消え、「使えない」で無効にすればまた出る
        urine = await CollectOneAsync(x.Nurse, x.O1, UrineSpecimen);
        await AssertDueAsync(x, x.E1, x.O1, 0, null, "残りも採った");
        await VoidOkAsync(x.Nurse, x.O1, urine, "unusable");
        await AssertDueAsync(x, x.E1, x.O1, 1, HasResult, "結果の後に尿が使えなくなった");

        // 採取の記録が1つもない指示は、結果が付けば消える（記録を忘れただけかもしれないので、二重に採らせない）
        await ImportResultAsync(x, "SC10-2", ResultRow(x, "SC10-2", x.O2));
        await AssertDueAsync(x, x.E2, x.O2, 0, null, "採取の記録なしで結果が付いた");
    }

    [Fact]
    [Trait("Req", "REQ-410-5")]
    [Trait("Hazard", "HZ-526")]
    public async Task SC10_a_mixup_without_a_collection_record_counts_as_left_over_even_after_a_result()
    {
        var x = await ScSetupAsync();
        await MixupOkAsync(x.Nurse, x.O1, Blood, null);
        var report = await ImportResultAsync(x, "SC10-M", ResultRow(x, "SC10-M", x.O1), MixupReason);
        await LinkReadingMixupsAsync(x, report, x.P1, x.O1.Id);
        await AssertDueAsync(x, x.E1, x.O1, 1, HasResult, "取り違えの記録だけがある");
        await CollectOkAsync(x.Nurse, x.O1, [Blood, UrineSpecimen]);
        await AssertDueAsync(x, x.E1, x.O1, 0, null, "全部採り直した");
    }

    /// <summary>前の受付の「次回の受診時」の指示を、今日の受付で採る。会計の下見の「送らない検査」は、採取を記録しても中身が変わらない（2.5、HZ-168）。</summary>
    [Fact]
    [Trait("Req", "REQ-410-5")]
    [Trait("Hazard", "HZ-168")]
    public async Task SC10_orders_of_an_earlier_visit_follow_the_same_rule_and_the_billing_preview_does_not_change_when_they_are_collected()
    {
        var x = await ScSetupAsync();
        await ShiftServiceDateAsync(x.E1, -7);
        var o = await OrderAsync(x, x.P1, x.E1, timing: "next_visit");
        var today = await CreateOkAsync(x.Clerk, CreateBody(x.P1, x.S));
        async Task<JsonArray> NotSentAsync() => (await OkJsonAsync(await x.Clerk.GetAsync($"{Enc}/{today}/medical-data-preview")))["labsNotSent"]!.AsArray();

        await AssertDueAsync(x, today, o, 1, Ordered, "採る前");
        var before = await NotSentAsync();
        Assert.Single(ObjectsWith(before, "labOrderId", o.Id)); // 前提：下見に出ている
        await CollectOkAsync(x.Nurse, o, [Blood], today);
        Assert.True(JsonNode.DeepEquals(before, await NotSentAsync()), "一部を採ると、会計の下見の「送らない検査」が変わった");
        var urine = await CollectOneAsync(x.Nurse, o, UrineSpecimen, today);
        await AssertDueAsync(x, today, o, 0, Collected, "全部採った");
        Assert.True(JsonNode.DeepEquals(before, await NotSentAsync()), "全部を採ると、会計の下見の「送らない検査」が変わった");

        // 結果のある採り残しの指示は「本日の検査」には出るが、下見には今と同じく出ない
        await VoidOkAsync(x.Nurse, o, urine, "unusable", today);
        await ImportResultAsync(x, "SC10-3", ResultRow(x, "SC10-3", o));
        await AssertDueAsync(x, today, o, 1, HasResult, "採り残し");
        Assert.Empty(ObjectsWith(await NotSentAsync(), "labOrderId", o.Id));
    }

    // ======================= SC-17：値を読む人への印 =======================

    /// <summary>値・行を読む場所のすべて（sameSpecimenUnlinked を返す読みと同じ。取り込みメモ 6.4.1 の API の3）で、その報告の specimenNotice が expected であること。</summary>
    private static async Task AssertNoticeEverywhereAsync(Browser reader, string reportId, string patientId, bool expected, string when)
    {
        const string Mark = "specimenNotice";
        Assert.True(FlagOf(LiveLinkOf(await DetailOkAsync(reader, reportId)), Mark) == expected, $"{when}：報告の詳細の印が {expected} でない");
        var table = await LabResultsOkAsync(reader, patientId);
        Assert.True(FlagOf(ReportOf(table, reportId)!, Mark) == expected, $"{when}：結果の表の報告の印が {expected} でない");
        var points = PointsOf(table).Where(p => (string)p["reportId"]! == reportId).ToArray();
        Assert.NotEmpty(points);
        Assert.All(points, p => Assert.True(FlagOf(p, Mark) == expected, $"{when}：点の印が {expected} でない"));
        var rows = ObjectsWith(await OkJsonAsync(await HistoryRawAsync(reader, patientId)), "reportId", reportId).Where(r => r.ContainsKey("sameSpecimenUnlinked")).ToArray();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.True(FlagOf(r, Mark) == expected, $"{when}：過去の記録の印が {expected} でない"));
        var pending = Items(await PendingOkAsync(reader, "all")).Single(i => (string)i["reportId"]! == reportId);
        Assert.True(FlagOf(pending, Mark) == expected, $"{when}：未確認の一覧の印が {expected} でない");
    }

    private static async Task<JsonNode[]> NoticesOfAsync(Browser reader, string reportId)
    {
        var response = await DetailAsync(reader, reportId);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(SecretReason, raw, StringComparison.Ordinal); // 理由の文は返さない
        return ArrayOf(LiveLinkOf(JsonNode.Parse(raw)!), "specimenNotices");
    }

    [Fact]
    [Trait("Req", "REQ-411-3")]
    public async Task SC17_results_of_orders_with_unusable_specimens_are_marked_where_the_values_are_read_but_record_errors_are_not()
    {
        var x = await ScSetupAsync();
        var (error, unusable) = (await CollectOneAsync(x.Nurse, x.O2), await CollectOneAsync(x.Nurse, x.O1));
        await VoidOkAsync(x.Nurse, x.O2, error, "record_error");
        var plain = await ImportResultAsync(x, "SC17-1", ResultRow(x, "SC17-1", x.O2));
        await AssertNoticeEverywhereAsync(x.Doctor, plain, x.P2, false, "記録の誤りだけ");
        Assert.Empty(await NoticesOfAsync(x.Doctor, plain));

        // 「使えない」：結果が付いた後に無効にしても、読むときに求めるので出る
        var report = await ImportResultAsync(x, "SC17-2", ResultRow(x, "SC17-2", x.O1));
        await AssertNoticeEverywhereAsync(x.Doctor, report, x.P1, false, "無効にする前");
        await VoidOkAsync(x.Nurse, x.O1, unusable, "unusable");
        await AssertNoticeEverywhereAsync(x.Doctor, report, x.P1, true, "使えない検体");
        var notice = Assert.Single(await NoticesOfAsync(x.Doctor, report));
        AssertFields(["kind", "specimen", "collectedAt", "recordedAt", "recordedBy", "orderNumber"], notice, "specimenNotices");
        Assert.Equal(("unusable", Blood, x.O1.Number, "架空 看子"), ((string)notice["kind"]!, (string)notice["specimen"]!, (string)notice["orderNumber"]!, (string)notice["recordedBy"]!["displayName"]!));

        // 採り直しても消えない（どちらの検体の結果か、番号では見分けられない）
        await CollectOkAsync(x.Nurse, x.O1, [Blood]);
        await AssertNoticeEverywhereAsync(x.Nurse, report, x.P1, true, "採り直した後");
        await AssertNoticeEverywhereAsync(x.Doctor, plain, x.P2, false, "別の患者の結果");
    }

    /// <summary>取り違えのある指示の結果。結び付けた指示が別（出し直した指示・指示なし）でも、ファイルの番号が当たれば印が付く。管理栄養士には真偽だけ。</summary>
    [Theory]
    [Trait("Req", "REQ-411-3")]
    [InlineData("same")]
    [InlineData("reissued")]
    [InlineData("no-order")]
    public async Task SC17_results_of_mixed_up_specimens_are_marked_even_when_only_the_number_in_the_file_points_at_the_order(string way)
    {
        var x = await ScSetupAsync();
        var reissued = await OrderAsync(x, x.P1, x.E1);
        await MixupOkAsync(x.Nurse, x.O1, Blood, await CollectOneAsync(x.Nurse, x.O1));
        var report = await ImportResultAsync(x, "SC17-M", ResultRow(x, "SC17-M", x.O1), MixupReason);
        await LinkReadingMixupsAsync(x, report, x.P1, way switch { "same" => x.O1.Id, "reissued" => reissued.Id, _ => null });
        await AssertNoticeEverywhereAsync(x.Doctor, report, x.P1, true, way);
        foreach (var reader in new[] { x.Doctor, x.Clerk })
        {
            var notice = Assert.Single(await NoticesOfAsync(reader, report), n => (string)n["kind"]! == "mixup");
            Assert.Equal((Blood, x.O1.Number), ((string)notice["specimen"]!, (string)notice["orderNumber"]!));
            Assert.NotNull((string?)notice["collectedAt"]);
        }

        // 対照：取り違えのない指示の番号で返り、その指示に結び付いた結果には付かない
        var other = await ImportResultAsync(x, "SC17-N", ResultRow(x, "SC17-N", reissued));
        await AssertNoticeEverywhereAsync(x.Doctor, other, x.P1, false, "取り違えのない指示の結果");

        var (dietitian, _) = await LoginStaffAsync(x.S.Tenant, "test-user-63", "架空 栄養", Role.Dietitian);
        var response = await DetailAsync(dietitian, report);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var link = LiveLinkOf((await JsonOf(response))!);
        Assert.True(FlagOf(link, "specimenNotice"));
        Assert.Null(link["specimenNotices"]);
    }
}
