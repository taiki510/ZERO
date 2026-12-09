namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #434（BL-8）：背景の処理を、dbNow を渡さずに回す試験（実際の背景の処理が通る道。PR #491 の動作確認の必須の指摘）。
/// ほかの試験は一回りに dbNow を渡すので、処理の中で DB の今の時刻を読む道（BillingAutomationStore.DbNowAsync）が動いていなかった。
/// その道が一回りごとに例外で止まると、自動の送り直し・確定と同時の送信・照合の定時実行がどれも動かない（HZ-107）。
/// 故障を差し込まない一回りなので、失敗がなく、背景の処理の分類で Error のログが出ないことも確かめる（設計メモ billing-automation.md 12.1）。
/// </summary>
public sealed class Issue434RealClockRoundTests : Issue434Base
{
    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_06_a_round_reading_the_database_clock_itself_sends_on_finalize_without_errors()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);

        await RealClockRoundAsync(s);

        Assert.NotNull(await JobAsync(r.EncounterId));
        var visit = Assert.Single(await SubmissionsOfAsync(r.EncounterId), x => x.Kind == "visit_registration");
        Assert.Equal("auto_on_finalize", visit.RequestedByKind);
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_01_a_round_reading_the_database_clock_itself_keeps_a_busy_send_waiting_before_the_interval_without_errors()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyVisitAsync(s, 1);

        await RealClockRoundAsync(s); // 送った直後なので、DB の今の時刻では間隔（既定120秒）がまだ過ぎていない

        Assert.Single(await AttemptsOfAsync(id));
        Assert.Equal("waiting", StateName(await VisitAutoResendAsync(s.Clerk, r.EncounterId)));
    }

    [Fact]
    [Trait("Req", "REQ-504-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_13_a_scheduled_round_reading_the_database_clock_itself_runs_once_today_without_errors()
    {
        var s = await SetUpReceptionAsync();
        await SetSettingAsync(s, ScheduleKey, true);
        await SetSettingAsync(s, ReconTimeKey, 0); // 東京の0時。DB の今の時刻はいつでもこれより後
        await SentAsync(s, 1);

        await RealClockReconRoundAsync(s);
        await RealClockReconRoundAsync(s);

        var run = Assert.Single(await RunsOfAsync(s.Tenant));
        Assert.Equal(("scheduled", (Guid?)null, await DbTodayAsync()), (run.Initiator, run.By, run.Date));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task the_rounds_over_all_clinics_as_the_hosted_services_call_them_fail_for_no_clinic()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        await FinalizedAsync(s, 1);
        var mark = LevelLog.Lines.Count;

        var sends = await RealClockRunOnceAllAsync(false);
        var recons = await RealClockRunOnceAllAsync(true);

        Assert.Contains(sends, x => x.Tenant.Value == s.Tenant.Id);
        Assert.All(sends.Concat(recons), x => Assert.True(x.FailedExceptionType is null, $"{x.Tenant.Value}: {x.FailedExceptionType}"));
        Assert.DoesNotContain(LevelLog.Lines.Skip(mark), l => l.Level == Microsoft.Extensions.Logging.LogLevel.Error && l.Category.StartsWith("Zero.Modules.BillingLink.", StringComparison.Ordinal));
    }
}
