using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 結び付け直した後、誰も確認しないうちにもう一度取り消しても、別の患者の値だったかもしれない文書が、確認した医師の知らせに出ること（#1199、リスクA、HZ-589）の受入試験。
/// 実装より先に qa が書いた。決まりは docs/specs/documents.md 14節の4・6.7。渡した（交付した）版で確かめるのは、交付の口（#550 の C）が入ってから。ここでは確定した版と、文書を取消した版で確かめる。
/// </summary>
[Trait("Issue", "1199")]
public sealed class Issue1199RepeatedUnlinkNoticeDocumentTests : Issue550Base
{
    private static async Task<Dictionary<int, JsonNode>> NoticesOfAsync(Browser doctor, string reportId) =>
        Items(await PendingOkAsync(doctor), "unlinkNotices").Where(n => (string)n["reportId"]! == reportId).ToDictionary(n => (int)n["linkNo"]!);

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-528")]
    public async Task HZ589_the_second_undo_before_anyone_reviews_names_the_finalized_and_the_cancelled_document_to_the_doctor_who_reviewed_under_the_first_link()
    {
        var w = await WorldAsync();
        var report = await ReviewedLabAsync(w, "SRC-1"); // 医師A が確認
        var value = await LabAsync(report);
        async Task<(Doc Doc, string Version)> FinalizedAsync() // 文書を確定したのは、結果を確認していない医師B
        {
            var doc = await SaveDocAsync(w.DoctorB, (await PlanAsync(w, w.DoctorB)).Source("hba1c", value));
            return (doc, await FinalizeDocAsync(w.DoctorB, doc));
        }

        var (cancelled, cancelledVersion) = await FinalizedAsync();
        await CancelDocAsync(w.DoctorB, cancelled, cancelledVersion);
        var (plan, _) = await FinalizedAsync();
        await UnlinkOkAsync(w.Q, report, w.P1);
        AssertSuccess(await UnlinkAckAsync(w.Doctor, report, 1, w.P1));
        AssertSuccess(await LinkNoOrderAsync(w.Q.C, report, w.P1, expectedLinkNo: 2, reason: "結び直し（試験の理由）"));
        Assert.Empty(await NoticesOfAsync(w.Doctor, report));

        await UnlinkOkAsync(w.Q, report, w.P1);

        var notice = Assert.Single(await NoticesOfAsync(w.Doctor, report));
        Assert.Equal((2, w.P1), (notice.Key, (string)notice.Value["patientId"]!));
        var rows = notice.Value["documentVersions"]!.AsArray().Select(d => ((string)d!["documentId"]!, (int)d["versionNumber"]!, (bool)d["cancelled"]!, (string)d["finalizedBy"]!["staffId"]!)).ToHashSet();
        Assert.Equal(new HashSet<(string, int, bool, string)> { (plan.Id, 1, false, w.DoctorBId), (cancelled.Id, 1, true, w.DoctorBId) }, rows); // 誰に伝えるか（確定した医師）も分かる
        Assert.Empty(await NoticesOfAsync(w.DoctorB, report)); // 確定しただけの医師には、直接は知らせない（14節の4）
    }
}
