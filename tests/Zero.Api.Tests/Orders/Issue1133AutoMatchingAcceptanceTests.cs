using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1133（リスクA、HZ-528）の受入試験：取り消した検体の送り直しを自動で結び付けないこと（LR-19。設計メモ 6.2 の12・6.2.1）と、
/// 取り消しのない通常の報告の自動の照合が変わらないこと（LR-20）。実装より先に qa が書いた。
/// </summary>
public sealed class Issue1133AutoMatchingAcceptanceTests : Issue1133SpecimenResendTestBase
{
    /// <summary>
    /// LR-19 の (a)〜(j) と、(k)＝指示の識別子を文字でなく ID で比べること（A のファイルは大文字の GUID）。
    /// (c)・(h)・(i)・(j)・(k) は採取日が違うので指示の側だけで、(b)・(f) は指示が違う・ないので採取日の側だけで当たる。
    /// </summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-601-3")]
    [Trait("Hazard", "HZ-528")]
    [InlineData("a-same-except-accession")]
    [InlineData("b-same-day-other-order")]
    [InlineData("c-same-order-next-day")]
    [InlineData("d-other-items-and-values")]
    [InlineData("e-other-source")]
    [InlineData("f-original-was-linked-by-hand-without-order")]
    [InlineData("g-original-relinked-to-another-patient")]
    [InlineData("h-original-relinked-to-another-order-of-the-same-patient")]
    [InlineData("i-original-file-had-no-order-ref-but-was-linked-to-the-order-by-hand")]
    [InlineData("j-original-file-had-the-order-ref-but-was-linked-without-order-by-hand")]
    [InlineData("k-order-refs-differ-only-in-letter-case")]
    public async Task LR19_a_resent_specimen_whose_link_was_undone_is_never_linked_automatically_and_goes_to_the_unmatched_list(string scene)
    {
        var x = await SrSetupAsync();
        var c = x.C;
        const string A = "SP-ORIG";
        const string X = "SP-RESEND";
        var nextDay = x.Day(1);
        string a;
        var row = P1Row(x, X);
        switch (scene[0])
        {
            case 'a':
                await UnlinkedAsync(x);
                break;
            case 'b':
                await UnlinkedAsync(x);
                row = P1Row(x, X, orderRef: x.O1b);
                break;
            case 'c':
                await UnlinkedAsync(x);
                row = P1Row(x, X, collected: nextDay);
                break;
            case 'd':
                await UnlinkedAsync(x);
                row = P1Row(x, X, item: "LDL", itemName: "LDLコレステロール", value: "121", unit: "mg/dL");
                break;
            case 'e':
                await UnlinkedAsync(x);
                await SeedSourceAsync(x.S.Tenant, "LABY");
                break;
            case 'f':
                a = await ImportOneAsync(x, A, P1Row(x, A, orderRef: ""), linked: false);
                AssertSuccess(await LinkNoOrderAsync(c, a, x.P1));
                AssertSuccess(await UnlinkAsync(x.Nurse, a, 1, x.P1, UnlinkReason));
                break;
            case 'g':
                a = await UnlinkedAsync(x);
                AssertSuccess(await LinkNoOrderAsync(c, a, x.P2, expectedLinkNo: 2, reason: "検査会社に確かめて P1' の検体と分かった"));
                break;
            case 'h':
                a = await UnlinkedAsync(x);
                AssertSuccess(await LinkOrderAsync(c, a, x.P1, x.O1b, expectedLinkNo: 2, reason: "別の指示の検体だった"));
                row = P1Row(x, X, collected: nextDay);
                break;
            case 'i':
                a = await ImportOneAsync(x, A, P1Row(x, A, orderRef: ""), linked: false);
                AssertSuccess(await LinkOrderAsync(c, a, x.P1, c.O1));
                AssertSuccess(await UnlinkAsync(x.Nurse, a, 1, x.P1, UnlinkReason));
                row = P1Row(x, X, collected: nextDay);
                break;
            case 'j':
            case 'k':
                a = await ImportOneAsync(x, A, P1Row(x, A, orderRef: scene[0] == 'k' ? c.O1.ToUpperInvariant() : null, birth: WrongBirth), linked: false);
                Assert.Equal("demographics-mismatch", await ReasonOfAsync(c, A));
                AssertSuccess(await LinkNoOrderAsync(c, a, x.P1, reason: "生年月日は検査会社の誤記"));
                AssertSuccess(await UnlinkAsync(x.Nurse, a, 1, x.P1, UnlinkReason));
                row = P1Row(x, X, collected: nextDay);
                break;
            default:
                throw new InvalidOperationException(scene);
        }

        Assert.Equal("Ordered", await ProgressOfAsync(x.S.Physician, c.E1, c.O1), ignoreCase: true);
        var before = await RowsAsync(x.S.Tenant);
        var autoLinked = await AuditCountAsync(x.S.Tenant, "lab_report.auto_linked");
        var unmatched = (int)(await UnmatchedAsync(x.S.Clerk))["totalCount"]!;

        var body = await ImportOkAsync(x.S.Clerk, File([row], source: scene[0] == 'e' ? "LABY" : SourceCode, batch: "B-RESEND"));

        Assert.Equal((0, 1), ((int)body["linkedCount"]!, (int)body["unmatchedCount"]!));
        Assert.Equal(PreviouslyUnlinked, await ReasonOfAsync(c, X));
        Assert.Equal(before.Links, (await RowsAsync(x.S.Tenant)).Links);
        Assert.Equal(before.Reports + 1, (await RowsAsync(x.S.Tenant)).Reports); // 結び付けないだけで、結果は残す
        Assert.Equal(autoLinked, await AuditCountAsync(x.S.Tenant, "lab_report.auto_linked"));
        Assert.Equal("Ordered", await ProgressOfAsync(x.S.Physician, c.E1, c.O1), ignoreCase: true);
        var list = await UnmatchedAsync(x.S.Clerk);
        Assert.Equal(unmatched + 1, (int)list["totalCount"]!);
        Assert.Equal(PreviouslyUnlinked, (string)list["items"]!.AsArray().Single(i => (string)i!["accessionNo"]! == X)!["reason"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-601-3")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR19_in_one_file_only_the_resent_specimens_are_held_back_and_the_other_reports_still_link_and_a_second_resend_is_held_back_too()
    {
        var x = await SrSetupAsync();
        await UnlinkedAsync(x);
        var body = await ImportOkAsync(x.S.Clerk, Batch(
            P1Row(x, "F-RESEND-1"),
            P2Row(x, "F-P2"),
            P1Row(x, "F-OTHER", orderRef: x.O1b, collected: x.Day(1)),
            P1Row(x, "F-RESEND-2", collected: x.Day(2))));
        Assert.Equal((2, 2), ((int)body["linkedCount"]!, (int)body["unmatchedCount"]!));
        Assert.Equal([PreviouslyUnlinked, null, null, PreviouslyUnlinked],
            [await ReasonOfAsync(x.C, "F-RESEND-1"), await ReasonOfAsync(x.C, "F-P2"), await ReasonOfAsync(x.C, "F-OTHER"), await ReasonOfAsync(x.C, "F-RESEND-2")]);
        // 送り直しがもう一度別の受付番号で届いても同じ（X が一覧に残っていることで緩まない）
        Assert.Equal(1, (int)(await ImportOkAsync(x.S.Clerk, Batch(P1Row(x, "F-RESEND-3"))))["unmatchedCount"]!);
        Assert.Equal(PreviouslyUnlinked, await ReasonOfAsync(x.C, "F-RESEND-3"));
    }

    // ---------- LR-20 通常の報告は変わらない（今も通る。実装の後も通ること） ----------

    [Fact]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-601-3")]
    public async Task LR20_a_without_any_undone_link_a_second_report_for_the_same_order_and_day_still_links_automatically()
    {
        var x = await SrSetupAsync();
        await ImportOneAsync(x, "N-1", P1Row(x, "N-1"), linked: true);
        var second = await ImportOneAsync(x, "N-2", P1Row(x, "N-2", value: "7.50"), linked: true);
        await AssertAutoLinkedToAsync(second, x.P1, x.C.O1);
    }

    [Fact]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-601-3")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR20_bc_after_an_undone_link_an_unrelated_report_of_the_same_patient_and_a_report_of_another_patient_on_the_same_day_still_link_automatically()
    {
        var x = await SrSetupAsync();
        await UnlinkedAsync(x);
        // (b) 採取日も指示も違う P1 の報告
        await AssertAutoLinkedToAsync(await ImportOneAsync(x, "N-B", P1Row(x, "N-B", orderRef: x.O1b, collected: x.Day(1)), linked: true), x.P1, x.O1b);
        // (c) A と同じ採取日の、P1' の番号と指示で届いた報告（正しい患者に直して送り直されたものを含む）
        await AssertAutoLinkedToAsync(await ImportOneAsync(x, "N-C", P2Row(x, "N-C"), linked: true), x.P2, x.C.O2);
    }

    [Fact]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR20_d_an_undone_link_in_another_clinic_with_the_same_accession_and_day_does_not_hold_back_this_clinics_report()
    {
        var other = await SrSetupAsync("kakuu-02", "架空第二クリニック");
        await UnlinkedAsync(other, "SAME-NO");
        var x = await SrSetupAsync();
        await AssertAutoLinkedToAsync(await ImportOneAsync(x, "SAME-NO", P1Row(x, "SAME-NO"), linked: true), x.P1, x.C.O1);
    }

    /// <summary>1〜11に当たる報告は、12にも当たる（同じ患者の取り消した結び付けと、採取日か指示が同じ）ときも、前の符号のまま。</summary>
    [Fact]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-601-3")]
    public async Task LR20_e_a_report_that_already_fails_an_earlier_rule_keeps_that_reason_even_if_it_is_also_a_resent_specimen()
    {
        var x = await SrSetupAsync();
        await UnlinkedAsync(x);
        var cases = new (string Accession, string Row, string Reason)[]
        {
            ("E-01", P1Row(x, "E-01", orderRef: ""), "no-order-ref"),
            ("E-03", P1Row(x, "E-03", number: ""), "patient-number-missing"),
            ("E-07", P1Row(x, "E-07", number: x.C.N2), "patient-order-mismatch"),
            ("E-10", P1Row(x, "E-10", birth: WrongBirth), "demographics-mismatch"),
            ("E-11", P1Row(x, "E-11", collected: x.Day(-1)), "collected-before-order"),
        };
        foreach (var (accession, row, reason) in cases)
        {
            await ImportOneAsync(x, accession, row, linked: false);
            Assert.Equal(reason, await ReasonOfAsync(x.C, accession));
        }

        // 指示の取消（9）が先。O1 は生きている結び付けがないので取り消せる
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(x.S.Physician, x.C.O1, x.P1, x.C.E1, x.C.V1)).StatusCode);
        await ImportOneAsync(x, "E-09", P1Row(x, "E-09"), linked: false);
        Assert.Equal("order-cancelled", await ReasonOfAsync(x.C, "E-09"));
    }

    private async Task AssertAutoLinkedToAsync(string reportId, string patientId, string labOrderId) =>
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM orders.lab_result_link l WHERE l.report_id = @r AND l.method = 'auto' AND l.patient_id = @p AND l.lab_order_id = @o
              AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            """, ("r", Guid.Parse(reportId)), ("p", Guid.Parse(patientId)), ("o", Guid.Parse(labOrderId))));
}
