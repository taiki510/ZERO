using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 受付の日をまたぐ「始末・印刷の要る処方箋の一覧」の受入試験（#541、リスクA。prescription-slips.md 4.3・8.3 と申し送り、12.1 の PS-33・臨床安全の R8・セキュリティの P1）。
/// 実装より先に qa が書いた。
///
/// セキュリティの P1（一覧の単位の記録を1件残すか）：8.3 の申し送りは「決める」と書き、17.9 は「8.3 の読みは人の口（閲覧の記録を積む）」「（自動の口の印を付けると）一覧の単位の記録も積まなくなる」と、
/// 残す前提で書いている。ほかの日をまたぐ一覧（lab_reviews.pending_viewed）とも同じなので、残す形で書いた（操作の名前は設計メモの例の prescription.slip_attention_viewed）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue541SlipAttentionTests : Issue541SlipTestBase
{
    /// <summary>件のどの文字の値にも、薬名・量・用法が含まれない（8.3）。</summary>
    private static void AssertNoDrugContent(JsonNode node)
    {
        foreach (var text in TextsOf(node))
            foreach (var fragment in new[] { DrugAName, "架空薬", "錠", "毎食後", "製剤量", "日分" })
                Assert.DoesNotContain(fragment, text, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "REQ-511-4")]
    [Trait("Req", "REQ-405-2")]
    [Trait("Req", "REQ-405-4")]
    [Trait("Hazard", "HZ-560")]
    [InlineData("correct")]
    [InlineData("cancel")]
    [InlineData("inside")]
    public async Task PS33_a_prescription_of_yesterday_changed_today_appears_until_the_old_slip_is_settled_and_the_new_version_is_printed(string operation)
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var slip = await IssueOkAsync(w, r);
        await OkAsync(await HandOverAsync(w.Clerk, slip.Id, at), HttpStatusCode.OK);
        await AgeAsync(w.Tenant, 1); // 受付・発行・交付は前の日。以下は今日の操作
        Assert.Null(await AttentionOfAsync(w, r.Rx)); // 訂正の前は出ない

        var v2 = r;
        if (operation == "cancel") await CancelRxAsync(w, r); else (v2, _) = await CorrectAsync(w, r, operation == "inside" ? "inside" : "outside");
        Assert.Null(RowOf(await ListAsync(w.Clerk), at.E)); // 今日の受付一覧には、その受付の行が出ない

        var response = await w.Clerk.GetAsync(AttentionPath);
        AssertNoStore(response);
        var item = (await AttentionOfAsync(w, r.Rx))!;
        Assert.Equal((r.Rx, at.P, at.E), ((string)item["prescriptionId"]!, (string)item["patientId"]!, (string)item["encounterId"]!));
        Assert.True(item["settlementRequired"]!.GetValue<bool>());
        Assert.Equal(operation == "correct", item["newVersionPending"]!.GetValue<bool>()); // 取消・院内への訂正では刷り待ちにならない
        var yesterday = (await TodayAsync()).AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains(yesterday, TextsOf(item)); // 受付の診療日
        var paper = item["slips"]!.AsArray().Single()!;
        Assert.Equal((slip.Id, (string)slip.Document["slipLabel"]!, 1, "recorded"),
            ((string)paper["slipId"]!, (string)paper["slipLabel"]!, (int)paper["issueNumber"]!, (string)paper["handover"]!));
        Assert.NotNull(paper["issuedAt"]);
        AssertNoDrugContent(item);

        // 一覧から受付の処方箋の一覧（8.1）を開き、古い紙の始末を記録する
        Assert.Equal("outdated", (string)SlipEntry(await RxEntryAsync(w, r), slip.Id)["status"]!);
        await OkAsync(await SettleAsync(w.Clerk, slip.Id, at, "pharmacy_notified"), HttpStatusCode.OK);
        if (operation != "correct")
        {
            Assert.Null(await AttentionOfAsync(w, r.Rx));
            return;
        }

        var left = (await AttentionOfAsync(w, r.Rx))!;
        Assert.False(left["settlementRequired"]!.GetValue<bool>());
        Assert.True(left["newVersionPending"]!.GetValue<bool>());
        Assert.Empty(left["slips"]!.AsArray()); // 始末の要る紙だけを並べる
        await IssueOkAsync(w, v2, "correction");
        Assert.Null(await AttentionOfAsync(w, r.Rx));
    }

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-560")]
    public async Task PS33_prescriptions_of_another_tenant_do_not_appear()
    {
        var a = await WorldAsync();
        var b = await WorldAsync("kakuu-02", "架空第二クリニック");
        var ra = await FinalizedAsync(a, await VisitAsync(a));
        var rb = await FinalizedAsync(b, await VisitAsync(b));
        await IssueOkAsync(a, ra);
        await IssueOkAsync(b, rb);
        await CorrectAsync(a, ra);
        await CorrectAsync(b, rb);
        Assert.Equal([ra.Rx], (await AttentionAsync(a.Clerk)).Select(x => (string)x!["prescriptionId"]!));
        Assert.Equal([rb.Rx], (await AttentionAsync(b.Clerk)).Select(x => (string)x!["prescriptionId"]!));
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-010")]
    [Trait("Hazard", "HZ-562")]
    public async Task R8_two_patients_with_the_same_name_are_told_apart_by_number_and_birth_date_on_their_own_items()
    {
        var w = await WorldAsync();
        var visits = new[] { await VisitAsync(w, 1), await VisitAsync(w, 2) }; // 氏名・カナが同じ。生年月日は 1980-04-02 と 1980-04-03
        var births = new[] { "1980-04-02", "1980-04-03" };
        var prescriptions = new List<RxOf>();
        foreach (var at in visits)
        {
            var r = await FinalizedAsync(w, at);
            await IssueOkAsync(w, r);
            prescriptions.Add(r);
        }

        await AgeAsync(w.Tenant, 1);
        foreach (var r in prescriptions) await CorrectAsync(w, r);

        for (var i = 0; i < 2; i++)
        {
            var item = (await AttentionOfAsync(w, prescriptions[i].Rx))!;
            Assert.Equal(visits[i].P, (string)item["patientId"]!);
            var texts = TextsOf(item); // 値の単位で比べる（短い番号を部分一致で探さない）
            Assert.Contains("架空　太郎", texts);
            Assert.Contains(visits[i].Number, texts);
            Assert.Contains(births[i], texts);
            Assert.DoesNotContain(births[1 - i], texts);
            Assert.DoesNotContain(visits[1 - i].Number, texts.Where(t => t.Length > 1)); // 1桁の数は第N回などの数と区別できない
        }
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    public async Task The_items_are_ordered_from_the_oldest_change()
    {
        var w = await WorldAsync();
        var late = await FinalizedAsync(w, await VisitAsync(w, 1));
        var early = await FinalizedAsync(w, await VisitAsync(w, 2));
        await IssueOkAsync(w, late);
        await IssueOkAsync(w, early);
        await CorrectAsync(w, early); // 先に古くなった
        await CorrectAsync(w, late);
        Assert.Equal([early.Rx, late.Rx], (await AttentionAsync(w.Clerk)).Select(x => (string)x!["prescriptionId"]!));
    }

    [Fact]
    [Trait("Req", "REQ-801-1")]
    public async Task P1_reading_the_list_leaves_one_record_for_the_list_and_no_view_record_for_the_patients()
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        await IssueOkAsync(w, r);
        await CorrectAsync(w, r);
        var viewed = await CountAuditAsync(w.Tenant, "patient.viewed", null);
        var denials = await DenialsAsync(w.Tenant);
        await AttentionAsync(w.Clerk);
        Assert.Equal(viewed, await CountAuditAsync(w.Tenant, "patient.viewed", null)); // 患者ごとの閲覧の記録は積まない（8.3）
        Assert.Equal(denials, await DenialsAsync(w.Tenant));
        Assert.Equal(1, await CountAuditAsync(w.Tenant, "prescription.slip_attention_viewed", null, "success"));
        Assert.Equal(0, await CountAuditAsync(w.Tenant, "prescription.slip_attention_viewed", r.At.P)); // 患者の ID を持たない
    }

    [Fact]
    [Trait("Req", "NFR-012")]
    public async Task Opening_the_list_counts_as_an_operation_of_the_staff_and_extends_the_session()
    {
        // 17.9：職員が開く一覧（8.3）は「人の口」。自動の読み直しの口とは分ける（自動で呼ぶ口の形は実装が決める。PR 本文に書いた）
        var w = await WorldAsync();
        Clock.Advance(TimeSpan.FromMinutes(9));
        await AttentionAsync(w.Clerk);
        Clock.Advance(TimeSpan.FromMinutes(9));
        await AttentionAsync(w.Clerk); // 9分前の操作で延びていなければ、無操作の失効（10分）で 401 になる
    }
}
