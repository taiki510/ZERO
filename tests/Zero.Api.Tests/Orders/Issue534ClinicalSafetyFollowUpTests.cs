using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// PR #854 の臨床安全レビューの推奨（実装の PR で）のうち、サーバー側で確かめられるもの。受入テスト（Issue534*AcceptanceTests）の中身は変えず、別の試験として足した。
/// LV-5：7.2 の確認の履歴に「見た値の版」が API の項目（links[].reviews[].items[].versionNumber）で出る。
/// LV-16：確認の行の item_count ＝ 確認の項目の行の数（設計メモ 5.4）。
/// LV-18：確認する医師でない「前に確認した医師」にも取り込めていない訂正の知らせが出て、その医師が既読にできる（6.10 の3・4）。
/// 実装の PR（開発担当）が書いた。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "534")]
public sealed class Issue534ClinicalSafetyFollowUpTests : Issue534LabReviewTestBase
{
    private static JsonNode[] ReviewsOf(JsonNode detail) =>
        (detail["links"] as JsonArray ?? []).SelectMany(l => l!["reviews"] as JsonArray ?? []).Select(r => r!).ToArray();

    [Fact]
    [Trait("Req", "REQ-604-4")]
    [Trait("Req", "REQ-603-5")]
    public async Task LV5_the_review_history_in_the_report_detail_names_the_value_versions_each_doctor_saw()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "F5-1");
        await ReviewCurrentOkAsync(v.DoctorA, reportId, v.C.P1);
        // 訂正（HbA1c の値が変わり版2）→ 医師B が確認し直す
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "F5-1", hba1c: "7.90")));
        await ReviewCurrentOkAsync(v.DoctorB, reportId, v.C.P1);

        var reviews = ReviewsOf(await DetailOkAsync(v.DoctorA, reportId)).OrderBy(r => (string)r["reviewedAt"]!, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, reviews.Length);
        static int VersionOf(JsonNode review, string itemCode) =>
            (int)(review["items"] as JsonArray ?? []).Single(i => (string)i!["itemCode"]! == itemCode)!["versionNumber"]!;
        Assert.Equal(1, VersionOf(reviews[0], "HBA1C")); // 前の医師が見たのは版1
        Assert.Equal(1, VersionOf(reviews[0], "FPG"));
        Assert.Equal(2, VersionOf(reviews[1], "HBA1C")); // 確認し直した医師が見たのは版2
        Assert.Equal(1, VersionOf(reviews[1], "FPG"));
        Assert.Equal(await ResultIdAsync(reportId, "HBA1C", 1),
            (string)(reviews[0]["items"] as JsonArray)!.Single(i => (string)i!["itemCode"]! == "HBA1C")!["resultId"]!);
    }

    [Fact]
    [Trait("Req", "REQ-604-2")]
    public async Task LV16_every_review_row_has_an_item_count_equal_to_its_item_rows_after_reviews_corrections_and_re_reviews()
    {
        var v = await LvSetupAsync();
        var r1 = await LinkedReportAsync(v, "F16-1");
        var r2 = await LinkedReportAsync(v, "F16-2", person: 2);
        await ReviewCurrentOkAsync(v.DoctorA, r1, v.C.P1);
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "F16-1", hba1c: "8.10")));
        await ReviewCurrentOkAsync(v.DoctorB, r1, v.C.P1);
        await ReviewCurrentOkAsync(v.DoctorA, r2, v.C.P2);

        Assert.Equal(3, (await ReviewRowsAsync(v.S.Tenant)).Reviews);
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.lab_result_review w
            WHERE w.tenant_id = @t
              AND w.item_count <> (SELECT count(*) FROM orders.lab_result_review_item i WHERE i.tenant_id = w.tenant_id AND i.review_id = w.id)
            """, ("t", v.S.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-603-5")]
    public async Task LV18_a_doctor_who_reviewed_but_is_not_the_assigned_reviewer_is_notified_of_a_blocked_correction_and_can_ack_it_once()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "F18-1"); // 確認する医師は医師A（指示の書き手）
        var other = await LinkedReportAsync(v, "F18-2");
        await ReviewCurrentOkAsync(v.DoctorB, reportId, v.C.P1); // 医師B が先に確認した
        await ReviewCurrentOkAsync(v.DoctorB, other, v.C.P1);

        // 患者番号を変えた訂正が拒まれる（同じファイルの other は blocked-by-other）
        var rejected = await ImportAsync(v.S.Clerk, Batch(TwoItems(v.C, "F18-1", number: v.C.N2).Concat(TwoItems(v.C, "F18-2", fpg: "150")).ToArray()));
        Assert.Equal("report-identity-changed", CodeOf(rejected));

        // 医師B（前に確認した医師）に知らせが出る
        var notice = Assert.Single(Items(await PendingOkAsync(v.DoctorB), "blockedCorrectionNotices"), n => (string)n["reportId"]! == reportId);
        Assert.Equal(v.C.P1, (string)notice["patientId"]!);
        var rejectionId = (string)notice["rejectionId"]!;

        // 医師B が既読にできる。同じ requestId の繰り返しは 200、別の requestId で既読にし直しても二重に書かない
        var ack = Guid.NewGuid();
        AssertSuccess(await BlockedAckAsync(v.DoctorB, reportId, rejectionId, v.C.P1, ack));
        Assert.Equal(HttpStatusCode.OK, (await BlockedAckAsync(v.DoctorB, reportId, rejectionId, v.C.P1, ack)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await BlockedAckAsync(v.DoctorB, reportId, rejectionId, v.C.P1)).StatusCode);
        Assert.Equal(1, (await ReviewRowsAsync(v.S.Tenant)).BlockedAcks);
        Assert.DoesNotContain(Items(await PendingOkAsync(v.DoctorB), "blockedCorrectionNotices"), n => (string)n["reportId"]! == reportId);

        // 同じ requestId を別の報告の知らせの既読に使うと 409 request-id-reused（何も書かない）
        var otherNotice = Assert.Single(Items(await PendingOkAsync(v.DoctorB), "blockedCorrectionNotices"), n => (string)n["reportId"]! == other);
        await AssertProblemAsync(await BlockedAckAsync(v.DoctorB, other, (string)otherNotice["rejectionId"]!, v.C.P1, ack), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, (await ReviewRowsAsync(v.S.Tenant)).BlockedAcks);

        // 医師B の既読は、確認する医師（医師A）の知らせを消さない（既読は職員ごと）
        Assert.Single(Items(await PendingOkAsync(v.DoctorA), "blockedCorrectionNotices"), n => (string)n["reportId"]! == reportId);
    }
}
