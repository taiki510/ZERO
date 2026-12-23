using System.Net;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 再発行と訂正の後の発行の受入試験（#541、リスクA。prescription-slips.md 3.6・3.7・6.6・7.1 の手順6・7、12.1 の PS-10・PS-11・PS-13・PS-14）。実装より先に qa が書いた。
/// DB の側（PS-12・PS-14 の DB）は <c>Issue541SlipDatabaseTests</c>。
/// </summary>
public sealed class Issue541SlipReissueTests : Issue541SlipTestBase
{
    private async Task AssertRefusedAsync(World w, RxOf r, HttpStatusCode status, string code, string? cause, string? reason = null)
    {
        var rows = await SlipRowsAsync(w.Tenant);
        await ProblemAsync(await IssueAsync(w.Clerk, r, cause, reason), status, code);
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
    }

    /// <summary>同じ版の再発行の備考（6.6。#996 で、日付をやめて直前の発行の番号で指す文に変えた）。</summary>
    private static string SameVersionRemark(int issueNumber, Slip previous) =>
        $"再発行（第{issueNumber}回）。同じ処方の、この紙より前に発行した処方箋（第{issueNumber - 1}回まで。直前の発行の番号 {previous.Id[..8].ToUpperInvariant()}-{issueNumber - 1}）は使用しないでください。";

    [Theory]
    [Trait("Status", "Pending")] // #996 の実装の PR で外す（備考の文が新しくなる。6.6）
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    [InlineData("print_failed", null)]
    [InlineData("damaged", null)]
    [InlineData("lost", null)]
    [InlineData("other", "架空の理由：窓口で濡れた")]
    public async Task PS10_a_reissue_of_the_same_version_carries_the_mark_the_remark_and_the_first_slip_date(string cause, string? reason)
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        var first = await IssueOkAsync(w, r);
        await AgeAsync(w.Tenant, 1); // 翌日の再発行でも、交付年月日は第1回のまま
        var firstDate = (await SlipColumnAsync(first.Id, "slip_date"))!;

        var second = await IssueOkAsync(w, r, cause, reason);
        Assert.Equal(2, second.IssueNumber);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(firstDate, (string)second.Body["slipDate"]!);
        Assert.Equal(firstDate, (string)second.Document["slipDate"]!);
        Assert.Equal((firstDate, "1", "1", cause, reason),
            ((await SlipColumnAsync(second.Id, "slip_date"))!, (await SlipColumnAsync(second.Id, "prev_issue_number"))!, (await SlipColumnAsync(second.Id, "prev_version_number"))!,
                (await SlipColumnAsync(second.Id, "reissue_cause"))!, await SlipColumnAsync(second.Id, "reissue_reason")));

        var reissue = second.Document["reissue"]!;
        Assert.Equal((cause, "再発行（第2回）", SameVersionRemark(2, first)),
            ((string)reissue["cause"]!, (string)reissue["headline"]!, (string)reissue["remark"]!));
        Assert.Equal($"{second.Id[..8].ToUpperInvariant()}-2", (string)second.Document["slipLabel"]!);
        if (reason is not null) Assert.DoesNotContain(reason, TextsOf(second.Document)); // 再発行の理由は紙に刷らない（6.8 に項目がない）

        var third = await IssueOkAsync(w, r, "damaged");
        Assert.Equal(("再発行（第3回）", SameVersionRemark(3, second)), ((string)third.Document["reissue"]!["headline"]!, (string)third.Document["reissue"]!["remark"]!)); // 第1回でなく第2回の番号
        foreach (var remark in new[] { (string)reissue["remark"]!, (string)third.Document["reissue"]!["remark"]! })
            Assert.DoesNotContain("令和", remark, StringComparison.Ordinal); // 日付で指さない（新しい紙自身の交付年月日と同じになるため）
        Assert.Equal(firstDate, (string)third.Body["slipDate"]!);
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS10_PS14_the_cause_is_required_correction_is_refused_for_the_same_version_and_other_needs_a_reason()
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        await AssertRefusedAsync(w, r, HttpStatusCode.BadRequest, "reissue-not-allowed", "lost"); // 第1回に再発行の区分は付けられない
        await IssueOkAsync(w, r);

        await AssertRefusedAsync(w, r, HttpStatusCode.Conflict, "slip-already-issued", null);
        await AssertRefusedAsync(w, r, HttpStatusCode.BadRequest, "reissue-cause-mismatch", "correction");
        await AssertRefusedAsync(w, r, HttpStatusCode.BadRequest, "reissue-reason-required", "other");
        foreach (var bad in new[] { "　 ", new string('あ', 201) })
        {
            var rows = await SlipRowsAsync(w.Tenant);
            Assert.Equal(HttpStatusCode.BadRequest, (await IssueAsync(w.Clerk, r, "other", bad)).StatusCode);
            Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        }
    }

    [Fact]
    [Trait("Status", "Pending")] // #996 の実装の PR で外す（備考の文が新しくなる。6.6）
    [Trait("Req", "REQ-511-3")]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS11_the_first_slip_of_a_corrected_version_must_be_a_correction_reissue_dated_today()
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        await IssueOkAsync(w, r);
        await AgeAsync(w.Tenant, 2);
        var (v2, _) = await CorrectAsync(w, r);

        await AssertRefusedAsync(w, v2, HttpStatusCode.Conflict, "slip-already-issued", null);
        foreach (var cause in new[] { "lost", "print_failed", "damaged", "other" })
            await AssertRefusedAsync(w, v2, HttpStatusCode.BadRequest, "reissue-cause-mismatch", cause, cause == "other" ? "架空の理由" : null);

        var today = await TodayAsync();
        var corrected = await IssueOkAsync(w, v2, "correction");
        Assert.Equal(2, corrected.IssueNumber);
        Assert.Equal(today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), (string)corrected.Body["slipDate"]!);
        Assert.False(corrected.Body["usePeriodElapsed"]!.GetValue<bool>());
        Assert.Equal(("再発行（第2回）", "処方の訂正による再発行。同じ処方の、先に発行した処方箋は使用しないでください。"),
            ((string)corrected.Document["reissue"]!["headline"]!, (string)corrected.Document["reissue"]!["remark"]!));

        // 訂正の後の版の2枚目は、訂正の後の版の交付年月日のまま。区分 correction はもう使えない
        await AssertRefusedAsync(w, v2, HttpStatusCode.BadRequest, "reissue-cause-mismatch", "correction");
        var again = await IssueOkAsync(w, v2, "lost");
        Assert.Equal((string)corrected.Body["slipDate"]!, (string)again.Body["slipDate"]!);
        Assert.Equal(SameVersionRemark(3, corrected), (string)again.Document["reissue"]!["remark"]!);
    }

    [Theory]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    [InlineData(3, false)] // 交付の日を含めて4日目
    [InlineData(4, true)]  // 5日目
    public async Task PS13_a_reissue_tells_when_the_use_period_has_elapsed_from_the_fifth_day(int daysAfter, bool elapsed)
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        await IssueOkAsync(w, r);
        await AgeAsync(w.Tenant, daysAfter);
        var second = await IssueOkAsync(w, r, "lost"); // 刷ることは止めない（3.7）
        Assert.Equal(elapsed, second.Body["usePeriodElapsed"]!.GetValue<bool>());
        Assert.Equal((await TodayAsync()).AddDays(-daysAfter).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), (string)second.Body["slipDate"]!);
    }
}
