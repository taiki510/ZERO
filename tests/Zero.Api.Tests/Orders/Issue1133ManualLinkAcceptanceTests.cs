using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1133（リスクA、HZ-528）の受入試験：取り消した検体の送り直しを手で結び付けるとき、前の取消を知らせ、理由を求め、
/// 知らせていない取消があれば理由があっても結び付けないこと（LR-21・LR-25。設計メモ 6.2.1・6.3 の6・7.4・7.5）。実装より先に qa が書いた。
/// </summary>
public sealed class Issue1133ManualLinkAcceptanceTests : Issue1133SpecimenResendTestBase
{
    // ---------- LR-21 ----------

    /// <summary>設計メモ 6.2.1 の項目。</summary>
    private static readonly string[] UnlinkFields =
        ["linkId", "sourceName", "accessionNo", "collectedOn", "sameCollectedOn", "sameOrder", "unlinkedAt", "unlinkedBy", "byMe", "reason", "nowLinkedToThisPatient"];

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR21_the_preview_tells_who_undid_the_link_when_and_why_and_linking_needs_a_reason_even_though_no_field_differs()
    {
        var x = await SrSetupAsync();
        var a = await UnlinkedAsync(x);
        var resent = await ImportOneAsync(x, "SP-RESEND", P1Row(x, "SP-RESEND"), linked: false);
        var linkId = await LinkIdAsync(a, 1);

        var one = Assert.Single(await SameSpecimenAsync(x.S.Clerk, resent, x.P1));
        // 設計メモ 6.2.1 の項目だけを返す（A の別の患者・氏名・値の項目を足さない）
        Assert.Equal(UnlinkFields.Order(StringComparer.Ordinal), one.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal(linkId, (string)one["linkId"]!, ignoreCase: true);
        Assert.Equal("架空検査センター", (string)one["sourceName"]!);
        Assert.Equal("SP-ORIG", (string)one["accessionNo"]!);
        Assert.Equal(x.D, (string)one["collectedOn"]!);
        Assert.True((bool)one["sameCollectedOn"]!);
        Assert.True((bool)one["sameOrder"]!);
        Assert.Equal(x.NurseStaff.StaffId.ToString(), (string)one["unlinkedBy"]!["staffId"]!);
        Assert.Equal("試験 職員61", (string)one["unlinkedBy"]!["displayName"]!);
        Assert.False((bool)one["byMe"]!); // 取り消したのは看護師、読んでいるのは医事職員
        Assert.Equal(UnlinkReason, (string)one["reason"]!);
        Assert.False((bool)one["nowLinkedToThisPatient"]!);
        var at = (DateTime)(await ScalarAdminAsync("SELECT unlinked_at FROM orders.lab_result_unlink WHERE link_id = @l", ("l", Guid.Parse(linkId))))!;
        Assert.Equal(new DateTimeOffset(at.ToUniversalTime()).ToUnixTimeMilliseconds(),
            DateTimeOffset.Parse((string)one["unlinkedAt"]!, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds());
        Assert.True((bool)Assert.Single(await SameSpecimenAsync(x.Nurse, resent, x.P1))["byMe"]!); // 取り消した本人が読む

        // 知らせた取消の ID を送っても、理由がない・空白だけなら 400 で何も書かない
        var before = await WrittenAsync(x);
        foreach (var blank in new[] { null, "", " 　 " })
        {
            await AssertProblemAsync(await LinkSentAsync(x, resent, x.P1, blank, [linkId], labOrderId: x.C.O1), HttpStatusCode.BadRequest, "link-reason-required");
            Assert.Equal(before, await WrittenAsync(x));
        }

        // 理由つきは結び付き、違う欄はないまま（identity_differ は偽）、理由が残る。同じ ID が重なっても1つと数える
        AssertSuccess(await LinkSentAsync(x, resent, x.P1, "検査会社に確かめて P1 の検体と分かった", [linkId, linkId], labOrderId: x.C.O1));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM orders.lab_result_link WHERE report_id = @r AND patient_id = @p AND method = 'manual' AND NOT identity_differ
              AND reason = '検査会社に確かめて P1 の検体と分かった' AND linked_by = @by
            """, ("r", Guid.Parse(resent)), ("p", Guid.Parse(x.P1)), ("by", x.S.ClerkStaffId)));
        Assert.Equal((before.Rows.Links + 1, before.Audits + 1), ((await WrittenAsync(x)).Rows.Links, (await WrittenAsync(x)).Audits));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-001")]
    public async Task LR21_choosing_the_other_patient_shows_no_notice_and_nothing_of_the_previous_patient_or_of_the_undone_link()
    {
        var x = await SrSetupAsync();
        var a = await UnlinkedAsync(x);
        // 患者番号・指示の識別子のない X（X 自身の欄に P1 の番号が出ないので、応答の全体を照らせる）
        var resent = await ImportOneAsync(x, "SP-RESEND", P1Row(x, "SP-RESEND", orderRef: "", number: ""), linked: false);
        string[] secrets = [x.P1, a, await LinkIdAsync(a, 1), "SP-ORIG", UnlinkReason, x.NurseStaff.StaffId.ToString(), "試験 職員61"];

        // 照らしが空振りしないこと：P1 を選んだ応答には、報告 A の ID（返さない）を除いて全部ある
        var own = await (await PreviewRawAsync(x.S.Clerk, resent, x.P1)).Content.ReadAsStringAsync(Ct);
        foreach (var s in secrets.Where(s => s != a)) Assert.Contains(s, own, StringComparison.Ordinal);

        Assert.Empty(await SameSpecimenAsync(x.S.Clerk, resent, x.P2));
        var other = await (await PreviewRawAsync(x.S.Clerk, resent, x.P2)).Content.ReadAsStringAsync(Ct);
        foreach (var s in secrets) Assert.DoesNotContain(s, other, StringComparison.OrdinalIgnoreCase);

        // P1' には、知らせも理由の必須もなく結び付けられる（生年月日の違いの理由だけが要る）
        AssertSuccess(await LinkSentAsync(x, resent, x.P2, "生年月日は検査会社の誤記と確かめた", null));
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-528")]
    [InlineData("no-order-ref", true, false)]        // 同じ採取日。指示の識別子が空
    [InlineData("patient-number-missing", false, true)] // 同じ指示。採取日は次の日、患者番号が空
    public async Task LR21_a_report_on_the_list_for_another_reason_also_gets_the_notice_and_the_reason_is_required(string reason, bool sameDay, bool sameOrder)
    {
        var x = await SrSetupAsync();
        await UnlinkedAsync(x);
        var row = sameDay ? P1Row(x, "SP-X", orderRef: "", number: "") : P1Row(x, "SP-X", number: "", collected: x.Day(1));
        var report = await ImportOneAsync(x, "SP-X", row, linked: false);
        Assert.Equal(reason, await ReasonOfAsync(x.C, "SP-X"));
        var one = Assert.Single(await SameSpecimenAsync(x.S.Clerk, report, x.P1));
        Assert.Equal((sameDay, sameOrder), ((bool)one["sameCollectedOn"]!, (bool)one["sameOrder"]!));
        var id = (string)one["linkId"]!;
        await AssertProblemAsync(await LinkSentAsync(x, report, x.P1, null, [id], labOrderId: x.C.O1), HttpStatusCode.BadRequest, "link-reason-required");
        Assert.Equal(0, await LinkCountAsync(report));
        AssertSuccess(await LinkSentAsync(x, report, x.P1, "取り直した検体と確かめた", [id], labOrderId: x.C.O1));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-4")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR21_nowLinkedToThisPatient_is_true_only_while_the_original_is_linked_to_the_same_patient_and_every_undo_is_listed_newest_first()
    {
        var x = await SrSetupAsync();
        var a = await UnlinkedAsync(x);
        var resent = await ImportOneAsync(x, "SP-RESEND", P1Row(x, "SP-RESEND"), linked: false);

        // 取消が誤操作だった：A を P1 に結び付け直す（同じ報告を理由なしで結び付け直すのは今までどおり通る。#534 の LV-8）
        AssertSuccess(await LinkOrderAsync(x.C, a, x.P1, x.C.O1, expectedLinkNo: 2));
        Assert.True((bool)Assert.Single(await SameSpecimenAsync(x.S.Clerk, resent, x.P1))["nowLinkedToThisPatient"]!);

        // もう一度取り消すと、取消は2件。新しい順
        AssertSuccess(await UnlinkAsync(x.S.Clerk, a, 2, x.P1, "架空：二度目の取消"));
        var two = await SameSpecimenAsync(x.S.Clerk, resent, x.P1);
        Assert.Equal([await LinkIdAsync(a, 2), await LinkIdAsync(a, 1)], two.Select(n => (string)n["linkId"]!));
        Assert.Equal(["架空：二度目の取消", UnlinkReason], two.Select(n => (string)n["reason"]!));
        Assert.Equal([true, false], two.Select(n => (bool)n["byMe"]!));
        Assert.All(two, n => Assert.False((bool)n["nowLinkedToThisPatient"]!));

        // 別の患者 P1' に結び付け直したときは偽のままで、P1' のことは応答に出ない
        AssertSuccess(await LinkNoOrderAsync(x.C, a, x.P2, expectedLinkNo: 3, reason: "P1' の検体と分かった"));
        Assert.All(await SameSpecimenAsync(x.S.Clerk, resent, x.P1), n => Assert.False((bool)n["nowLinkedToThisPatient"]!));
        Assert.DoesNotContain(x.P2, await (await PreviewRawAsync(x.S.Clerk, resent, x.P1)).Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>条件に当たらないもの：空・書式の誤りの識別子どうし、別の医療機関の取消、職員が選んだ指示（ファイルの文字だけで比べる）。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Req", "REQ-703")]
    public async Task LR21_empty_or_malformed_order_refs_never_count_as_the_same_and_another_clinics_undo_and_the_chosen_order_do_not_matter()
    {
        var other = await SrSetupAsync("kakuu-02", "架空第二クリニック");
        await UnlinkedAsync(other);
        var x = await SrSetupAsync();
        // 指示の識別子が空の報告と、書式の誤った報告を、それぞれ O1 に手で結び付けて取り消す（採取日は診療日と、その次の日）
        var empty = await ImportOneAsync(x, "Z-EMPTY", P1Row(x, "Z-EMPTY", orderRef: ""), linked: false);
        AssertSuccess(await LinkOrderAsync(x.C, empty, x.P1, x.C.O1));
        AssertSuccess(await UnlinkAsync(x.Nurse, empty, 1, x.P1, UnlinkReason));
        var bad = await ImportOneAsync(x, "Z-BAD", P1Row(x, "Z-BAD", orderRef: "REF-0001", collected: x.Day(1)), linked: false);
        AssertSuccess(await LinkOrderAsync(x.C, bad, x.P1, x.C.O1, reason: "識別子の書式の誤り"));
        AssertSuccess(await UnlinkAsync(x.Nurse, bad, 1, x.P1, UnlinkReason));

        // 採取日が違い（2日後）、識別子が空・同じ書式の誤りの報告は、どちらの取消にも当たらない
        foreach (var (accession, orderRef, reason) in new[] { ("Z-X1", "", (string?)null), ("Z-X2", "REF-0001", "識別子の書式の誤り") })
        {
            var report = await ImportOneAsync(x, accession, P1Row(x, accession, orderRef: orderRef, collected: x.Day(2)), linked: false);
            Assert.Empty(await SameSpecimenAsync(x.S.Clerk, report, x.P1));
            // 取り消した結び付けと同じ指示 O1 を職員が選んでも、判定は変わらない（6.2.1 の残る危険の2）
            AssertSuccess(await LinkSentAsync(x, report, x.P1, reason, null, labOrderId: x.C.O1));
        }
    }

    // ---------- LR-25 並べを開いた後の取消 ----------

    /// <summary>A は P1 に結び付いている。X は同じ採取日で、生年月日の違いで一覧にある。並べ（空）を読んだ後に、看護師が A を取り消す。</summary>
    private async Task<(string A, string X, string LinkId)> UndoneAfterPreviewAsync(SrCtx x)
    {
        var a = await ImportOneAsync(x, "SP-ORIG", P1Row(x, "SP-ORIG"), linked: true);
        var resent = await ImportOneAsync(x, "SP-RESEND", P1Row(x, "SP-RESEND", birth: WrongBirth), linked: false);
        Assert.Equal("demographics-mismatch", await ReasonOfAsync(x.C, "SP-RESEND"));
        Assert.Empty(await SameSpecimenAsync(x.S.Clerk, resent, x.P1));
        AssertSuccess(await UnlinkAsync(x.Nurse, a, 1, x.P1, UnlinkReason));
        return (a, resent, await LinkIdAsync(a, 1));
    }

    private const string BirthReason = "架空：生年月日は検査会社の誤記";

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR25_abc_an_undo_that_was_not_shown_stops_the_link_even_with_a_reason_and_after_rereading_the_shown_undo_and_a_reason_link_it()
    {
        var x = await SrSetupAsync();
        var (a, resent, linkId) = await UndoneAfterPreviewAsync(x);
        var before = await WrittenAsync(x);
        string[] secrets = ["SP-ORIG", linkId, a];
        // (a) 空の並び＋理由。(b) 項目を省く・null・理由なし。どれも 409 で、理由の必須（400）より先
        await AssertUnlinksChangedAsync(x, await LinkSentAsync(x, resent, x.P1, BirthReason, []), before, secrets);
        await AssertUnlinksChangedAsync(x, await LinkSentAsync(x, resent, x.P1, BirthReason, null), before, secrets);
        await AssertUnlinksChangedAsync(x, await LinkSentAsync(x, resent, x.P1, null, []), before, secrets);
        await AssertUnlinksChangedAsync(x, await LinkSentAsync(x, resent, x.P1, null, null), before, secrets);
        var withNull = await LinkBodyAsync(x, x.P1, BirthReason, null);
        withNull["sameSpecimenUnlinkIds"] = null;
        await AssertUnlinksChangedAsync(x, await PostLinkAsync(x.S.Clerk, resent, withNull), before, secrets);
        Assert.Contains((await UnmatchedAsync(x.S.Clerk))["items"]!.AsArray(), i => (string)i!["reportId"]! == resent); // 一覧に残っている

        // (c) 読み直すと1件。その ID と理由で結び付く
        Assert.Equal([linkId], await SameSpecimenIdsAsync(x.S.Clerk, resent, x.P1));
        AssertSuccess(await LinkSentAsync(x, resent, x.P1, "取消の理由を検査会社に確かめた", [linkId]));
        Assert.Equal(1, await LiveLinksAsync(x.S.Tenant, resent));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR25_d_if_the_original_is_relinked_and_undone_again_after_rereading_the_old_single_id_is_refused()
    {
        var x = await SrSetupAsync();
        var (a, resent, first) = await UndoneAfterPreviewAsync(x);
        Assert.Equal([first], await SameSpecimenIdsAsync(x.S.Clerk, resent, x.P1));
        AssertSuccess(await LinkOrderAsync(x.C, a, x.P1, x.C.O1, expectedLinkNo: 2));
        AssertSuccess(await UnlinkAsync(x.Nurse, a, 2, x.P1, UnlinkReason));
        var second = await LinkIdAsync(a, 2);
        var before = await WrittenAsync(x);
        await AssertUnlinksChangedAsync(x, await LinkSentAsync(x, resent, x.P1, BirthReason, [first]), before, second, "SP-ORIG");
        await AssertUnlinksChangedAsync(x, await LinkSentAsync(x, resent, x.P1, BirthReason, [second]), before, first, "SP-ORIG");
        AssertSuccess(await LinkSentAsync(x, resent, x.P1, BirthReason, [first, second])); // 並びの順は問わない
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-001")]
    public async Task LR25_e_ids_that_do_not_apply_another_patients_list_another_clinics_id_and_malformed_ids_are_refused_and_nothing_is_written()
    {
        var other = await SrSetupAsync("kakuu-02", "架空第二クリニック");
        var foreign = await LinkIdAsync(await UnlinkedAsync(other), 1);
        var x = await SrSetupAsync();
        var (_, resent, linkId) = await UndoneAfterPreviewAsync(x);
        // P1' にも、同じ採取日で取り消した結び付けを1件作る（件数が同じでも、別の患者の並びなら止める）
        var p2Report = await ImportOneAsync(x, "SP-P2", P2Row(x, "SP-P2"), linked: true);
        AssertSuccess(await UnlinkAsync(x.Nurse, p2Report, 1, x.P2, UnlinkReason));
        var p2Ids = await SameSpecimenIdsAsync(x.S.Clerk, resent, x.P2);
        Assert.Equal([await LinkIdAsync(p2Report, 1)], p2Ids);
        var before = await WrittenAsync(x);

        foreach (var ids in new[] { p2Ids, [Guid.NewGuid().ToString()], [linkId, Guid.NewGuid().ToString()], [linkId, .. p2Ids], [foreign], [linkId, foreign] })
            await AssertUnlinksChangedAsync(x, await LinkSentAsync(x, resent, x.P1, BirthReason, ids), before, "SP-ORIG", "SP-P2");

        // 書式の誤り（UUID でない文字、並びでない）は 400
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkSentAsync(x, resent, x.P1, BirthReason, [linkId, "not-a-uuid"])).StatusCode);
        foreach (var malformed in new JsonNode[] { JsonValue.Create(linkId), JsonValue.Create(1), new JsonArray(JsonValue.Create(1)) })
        {
            var body = await LinkBodyAsync(x, x.P1, BirthReason, null);
            body["sameSpecimenUnlinkIds"] = malformed;
            Assert.Equal(HttpStatusCode.BadRequest, (await PostLinkAsync(x.S.Clerk, resent, body)).StatusCode);
        }

        // 正しい並びを送っても、別の患者の指示を選べば、今までどおり照合の 409 と拒否の記録
        var denied = await DeniedCountAsync(x.S.Tenant);
        await AssertProblemAsync(await LinkSentAsync(x, resent, x.P1, BirthReason, [linkId], labOrderId: x.C.O2), HttpStatusCode.Conflict, "lab-result-context-mismatch");
        Assert.True(await DeniedCountAsync(x.S.Tenant) > denied, "拒否の記録がない");
        Assert.Equal(before, await WrittenAsync(x));

        // 別の医療機関の職員には、この報告の並べも結び付けも見えない
        Assert.Equal(HttpStatusCode.NotFound, (await other.S.Clerk.GetAsync($"{Reports}/{resent}/link-preview?patientId={other.P1}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostLinkAsync(other.S.Clerk, resent, await LinkBodyAsync(other, other.P1, BirthReason, [linkId]))).StatusCode);
        Assert.Equal(before, await WrittenAsync(x));
    }

    /// <summary>当たる取消のない報告は、項目を省いた今までの本文のまま通る（今も通る。実装の後も通ること）。</summary>
    [Fact]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-2")]
    public async Task LR25_f_a_report_without_an_applicable_undo_links_with_the_old_body_that_omits_the_ids_and_without_a_reason()
    {
        var x = await SrSetupAsync();
        await UnlinkedAsync(x);
        var report = await ImportOneAsync(x, "SP-OTHER", P1Row(x, "SP-OTHER", orderRef: "", collected: x.Day(1)), linked: false);
        AssertSuccess(await LinkSentAsync(x, report, x.P1, null, null, labOrderId: x.O1b));
        Assert.Equal(1, await LiveLinksAsync(x.S.Tenant, report));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR25_f_an_explicit_empty_or_null_list_is_the_same_as_omitting_it_when_no_undo_applies()
    {
        var x = await SrSetupAsync();
        foreach (var (accession, ids) in new[] { ("SP-EMPTY", (JsonNode?)new JsonArray()), ("SP-NULL", null) })
        {
            var report = await ImportOneAsync(x, accession, P1Row(x, accession, orderRef: ""), linked: false);
            var body = await LinkBodyAsync(x, x.P1, null, null);
            body["sameSpecimenUnlinkIds"] = ids;
            AssertSuccess(await PostLinkAsync(x.S.Clerk, report, body));
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR25_g_a_double_submit_makes_one_link_and_resending_the_recorded_body_is_200_even_after_another_undo()
    {
        var x = await SrSetupAsync();
        var (a, resent, linkId) = await UndoneAfterPreviewAsync(x);
        var body = await LinkBodyAsync(x, x.P1, BirthReason, [linkId]);
        var sent = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => PostLinkAsync(x.S.Clerk, resent, body)));
        Assert.All(sent, AssertSuccess);
        Assert.Equal(1, await LinkCountAsync(resent));

        // 記録された後に A がまた結び付け直されて取り消されても、同じ本文の送り直しは 200 のまま
        AssertSuccess(await LinkOrderAsync(x.C, a, x.P1, x.C.O1, expectedLinkNo: 2));
        AssertSuccess(await UnlinkAsync(x.Nurse, a, 2, x.P1, UnlinkReason));
        var before = await WrittenAsync(x);
        Assert.Equal(HttpStatusCode.OK, (await PostLinkAsync(x.S.Clerk, resent, body)).StatusCode);
        Assert.Equal(before, await WrittenAsync(x));
        Assert.Equal(1, await LinkCountAsync(resent));
    }
}
