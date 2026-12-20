using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #536 の実装の PR（#940）のレビューの必須の指摘を直した分の試験（受入テストとは別。実装者が書いた）。
/// - コード M1・臨床安全 S1：1項目だけが訂正された報告で、詳細（7.4）が返す ID だけで訂正の印を確かめられる（画面が送る形）。変わった項目の ID だけでは 409。
/// - コード M2（設計メモ 14.2 の臨床安全 R2）：受診時に説明の日時が受付の診療日でなければ 400、今より後は 400（DB の CHECK に当てて 500 にしない）。
/// </summary>
public sealed class Issue536FollowUpReviewFixTests : Issue536LabFollowUpTestBase
{
    private static string[] Ids(JsonNode? node) => node?.AsArray().Select(v => Guid.Parse((string)v!).ToString()).Order().ToArray() ?? [];

    [Fact]
    [Trait("Req", "REQ-604-6")]
    [Trait("Hazard", "HZ-573")]
    public async Task LF9_one_item_corrected_the_ids_the_detail_returns_are_enough_to_ack_and_the_changed_item_ids_alone_are_409()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F9-ONE");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        // 2項目のうち HbA1c だけを直す訂正
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F9-ONE", hba1c: "8.80")));

        var detail = await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id);
        var correctionId = Guid.Parse((string)detail["correctionMark"]!["correctionId"]!);
        var values = detail["correctionValues"]!;
        var shown = values["items"]!.AsArray().Select(v => Guid.Parse((string)v!["resultId"]!).ToString()).ToArray();
        var current = Ids(values["currentResultIds"]);
        Assert.Single(shown);
        Assert.Equal(2, current.Length);
        Assert.Equal((await CurrentResultIdsAsync(reportId)).Select(x => Guid.Parse(x).ToString()).Order().ToArray(), current);

        // 医事職員の詳細には値の並べも ID の並べも返さない（6.6 の8）
        var clerkRaw = await RawAsync(await FollowUpDetailRawAsync(f.Clerk, f.C.P1, id));
        Assert.DoesNotContain("currentResultIds", clerkRaw);
        Assert.All(current, x => Assert.DoesNotContain(x, clerkRaw));

        // 変わった項目の ID だけ（今の値の全部でない）は 409 で、印は消えない
        var before = await LfRowsAsync(f.S.Tenant);
        await AssertProblemAsync(await CorrectionAckAsync(f.Nurse, id, f.C.P1, reportId, correctionId, shown), HttpStatusCode.Conflict, "lab-report-changed-since-view");
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));

        // 詳細が返した ID（画面が送るもの）で 201、印が消える
        Assert.Equal(HttpStatusCode.Created, (await CorrectionAckAsync(f.Nurse, id, f.C.P1, reportId, correctionId, current)).StatusCode);
        Assert.Null((await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["correctionMark"]);
    }

    [Fact]
    [Trait("Req", "CASE-01-R4")]
    [Trait("Hazard", "HZ-578")]
    public async Task LF3_explained_at_visit_with_a_time_not_on_the_encounters_day_is_400_and_a_future_time_is_400_not_500_on_both_the_instruct_and_actions_paths()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F3-TIME");
        var before = await LfRowsAsync(f.S.Tenant);

        async Task<HttpResponseMessage> InstructAtAsync(DateTimeOffset at) =>
            await InstructAsync(f.DoctorA, reportId, f.C.P1, await LiveLinkNoAsync(reportId), await LatestReviewIdAsync(reportId), await CurrentResultIdsAsync(reportId),
                f.KindExplain, encounterId: f.C.E1, completeAtVisit: true, occurredAt: at);

        // 指示の口（completeAtVisit）：3日前の日時を今日の受付に付けない。今より後は 500 でなく 400
        await AssertProblemAsync(await InstructAtAsync(DateTimeOffset.UtcNow.AddDays(-3)), HttpStatusCode.BadRequest, "occurred-not-on-visit-day");
        await AssertProblemAsync(await InstructAtAsync(DateTimeOffset.UtcNow.AddHours(2)), HttpStatusCode.BadRequest, "occurred-in-future");
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));

        // 記録の口（/actions）：前の日の日時（25時間前は、日本の日付がいつも今日と違う）は 400。今より後も 400
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindExplain);
        var mid = await LfRowsAsync(f.S.Tenant);
        await AssertProblemAsync(await ActionAsync(f.DoctorA, id, f.C.P1, "completion", DateTimeOffset.UtcNow.AddHours(-25), "explained_at_visit", encounterId: f.C.E1),
            HttpStatusCode.BadRequest, "occurred-not-on-visit-day");
        await AssertProblemAsync(await ActionAsync(f.DoctorA, id, f.C.P1, "completion", DateTimeOffset.UtcNow.AddHours(2), "explained_at_visit", encounterId: f.C.E1),
            HttpStatusCode.BadRequest, "occurred-in-future");
        Assert.Equal(mid, await LfRowsAsync(f.S.Tenant));

        // 今の日時なら記録できる（日時を省いた指示の口は DB の now() が入るので、LF3 の試験のとおり通る）
        Assert.Equal(HttpStatusCode.Created,
            (await ActionAsync(f.DoctorA, id, f.C.P1, "completion", DateTimeOffset.UtcNow.AddSeconds(-1), "explained_at_visit", encounterId: f.C.E1)).StatusCode);
        Assert.Equal(StateCompleted, await StateOfAsync(f.DoctorA, f.C.P1, id));
    }
}
