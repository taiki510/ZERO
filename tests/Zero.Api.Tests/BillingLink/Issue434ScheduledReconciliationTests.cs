using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #434（BL-8）の受入試験：照合の定時実行（受入条件4、REQ-504 の4。設計メモ billing-automation.md 10節。#432 の申し送り：実行した主体の列）。
/// 並び：時刻の前・後・同じ日 → 職員の照合は数えない → 設定が false → 照合できなかった後の試し直しと上限 → 読むだけ → 別の医療機関。
/// 時刻は設定 reconciliation_time（東京の0時からの分）と、試験が渡す dbNow（東京のその日の時刻）で決める。
/// </summary>
public sealed class Issue434ScheduledReconciliationTests : Issue434Base
{
    private const int TenOClock = 600;

    private async Task<Setup> ScheduledAsync(int time = TenOClock, string code = "kakuu-01", string name = "架空第一クリニック")
    {
        var s = await SetUpReceptionAsync(code, name);
        await SetSettingAsync(s, ScheduleKey, true);
        await SetSettingAsync(s, ReconTimeKey, time);
        return s;
    }

    [Fact]
    [Trait("Req", "REQ-504-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_13_the_scheduled_run_does_not_start_before_the_time_runs_once_after_it_and_not_again_that_day()
    {
        var s = await ScheduledAsync();
        var sent = await SentAsync(s, 1);
        var today = sent.R.Today;

        await ReconRoundAsync(s, TokyoAt(today, TenOClock - 1));
        Assert.Empty(await RunsOfAsync(s.Tenant));

        await ReconRoundAsync(s, TokyoAt(today, TenOClock));

        var run = Assert.Single(await RunsOfAsync(s.Tenant));
        Assert.Equal(("scheduled", (Guid?)null, "completed", today), (run.Initiator, run.By, run.Outcome, run.Date));
        var body = await GetRunOkAsync(s.Clerk, run.Id);
        Assert.Equal("scheduled", (string?)body["initiator"]);
        Assert.Null(body["reconciledBy"]);
        Assert.Equal("match", KindOf(ItemOfEncounter(body, sent.EncounterId)!)); // 手での照合と同じ中身
        // 照合の監査は BL-6（#432）から「患者ごとに1行と、患者なしの1行」。実行そのものの行（患者なし）を1行だけ確かめる。
        var audit = Assert.Single(await AuditOfAsync(s.Tenant, "billing_link.reconciled"), a => a.Target == run.Id.ToString("D") && a.Patient is null);
        Assert.Equal("system", audit.ActorKind);

        await ReconRoundAsync(s, TokyoAt(today, TenOClock + 30));
        await ReconRoundAsync(s, TokyoAt(today, 23 * 60 + 59));
        Assert.Single(await RunsOfAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-504-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_13_a_staff_run_earlier_that_day_does_not_stand_in_for_the_scheduled_run_and_keeps_its_staff_initiator()
    {
        var s = await ScheduledAsync();
        var today = await DbTodayAsync();
        var manual = await RunOkAsync(s.Clerk, today);
        Assert.Equal("staff", (string?)manual["initiator"]);
        Assert.NotNull(manual["reconciledBy"]);

        await ReconRoundAsync(s, TokyoAt(today, TenOClock));

        var runs = await RunsOfAsync(s.Tenant);
        Assert.Equal(2, runs.Count);
        Assert.Equal(1, runs.Count(r => r.Initiator == "staff" && r.By == s.ClerkStaffId));
        Assert.Equal(1, runs.Count(r => r.Initiator == "scheduled" && r.By is null));
    }

    [Fact]
    [Trait("Req", "REQ-504-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_13_with_the_schedule_off_nothing_runs_even_after_the_time()
    {
        var s = await SetUpReceptionAsync();
        await SetSettingAsync(s, ReconTimeKey, TenOClock); // 時刻だけ決めて、定時の実行は既定（false）のまま
        var today = await DbTodayAsync();

        await ReconRoundAsync(s, TokyoAt(today, TenOClock + 1));
        await ReconRoundAsync(s, TokyoAt(today, 23 * 60));

        Assert.Empty(await RunsOfAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-504-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_13_after_could_not_reconcile_it_waits_an_hour_tries_again_and_stops_after_three_runs()
    {
        var s = await ScheduledAsync(time: 0); // 0時。DB の今の時刻はいつでも時刻の後
        var today = await DbTodayAsync();
        await SentAsync(s, 1);
        FailVisitList(s.Tenant.Id, today);

        await ReconRoundAsync(s);
        Assert.Equal(["could_not_reconcile"], (await RunsOfAsync(s.Tenant)).Select(r => r.Outcome).ToArray());

        await ReconRoundAsync(s); // 1時間以内はすぐには試し直さない
        Assert.Single(await RunsOfAsync(s.Tenant));

        for (var expected = 2; expected <= 3; expected++)
        {
            await MakeRunsOldAsync(s);
            await ReconRoundAsync(s);
            Assert.Equal(expected, (await RunsOfAsync(s.Tenant)).Count);
        }

        FailVisitList(s.Tenant.Id, today, restore: true);
        await MakeRunsOldAsync(s);
        await ReconRoundAsync(s);
        Assert.Equal(3, (await RunsOfAsync(s.Tenant)).Count); // 3回で止める（読めない日が続くときに試し続けない）。職員は手で照合できる
        Assert.All(await RunsOfAsync(s.Tenant), r => Assert.Equal(("scheduled", "could_not_reconcile"), (r.Initiator, r.Outcome)));
        Assert.Equal("completed", (string?)(await RunOkAsync(s.Clerk, today))["outcome"]);
    }

    [Fact]
    [Trait("Req", "REQ-504-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_13_a_completed_run_after_a_could_not_reconcile_ends_the_day()
    {
        var s = await ScheduledAsync(time: 0);
        var today = await DbTodayAsync();
        FailVisitList(s.Tenant.Id, today);
        await ReconRoundAsync(s);
        FailVisitList(s.Tenant.Id, today, restore: true);

        await MakeRunsOldAsync(s);
        await ReconRoundAsync(s);
        await MakeRunsOldAsync(s);
        await ReconRoundAsync(s);

        Assert.Equal(["could_not_reconcile", "completed"], (await RunsOfAsync(s.Tenant)).Select(r => r.Outcome).ToArray());
    }

    [Fact]
    [Trait("Req", "REQ-504-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_13_the_scheduled_run_only_reads_and_writes_no_ledger_and_calls_no_send()
    {
        var s = await ScheduledAsync(time: 0);
        var sent = await SentAsync(s, 1);
        var (_, busyId) = await BusyVisitAsync(s, 2);
        var ledger = await LedgerAsync432(s.Tenant);
        var calls = (CallsOf("SubmitVisitAsync"), CallsOf("SubmitMedicalDataAsync"), CallsOf("CancelVisitAsync"), CallsOf("DeleteMedicalDataAsync"));

        await ReconRoundAsync(s, (await DueAsync(busyId)).AddHours(1)); // 照合の背景の処理は送り直しをしない（別の背景の処理。3節）

        Assert.Equal(ledger, await LedgerAsync432(s.Tenant));
        Assert.Equal(calls, (CallsOf("SubmitVisitAsync"), CallsOf("SubmitMedicalDataAsync"), CallsOf("CancelVisitAsync"), CallsOf("DeleteMedicalDataAsync")));
        Assert.Single(await RunsOfAsync(s.Tenant));
        Assert.Equal(0, await AutoResendsAsync(busyId));
        _ = sent;
    }

    [Fact]
    [Trait("Req", "REQ-504-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_13_the_scheduled_run_for_one_clinic_lists_only_its_own_visits_and_uses_its_own_setting()
    {
        var a = await ScheduledAsync(time: 0, code: "kakuu-01", name: "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック"); // 第二は定時の実行を使わない
        var mine = await SentAsync(a, 1);
        // 模擬のレセコンは受付の識別子を医療機関ごと・日ごとの連番で振るので、そのままでは第二の受付も第一と同じ識別子になる。
        // 第二に先に別の受付を1件置いて連番をずらし、第二の受付の識別子を第一のどの識別子とも違う値にする（文字列で漏れを確かめるため）。
        ReceiptSide(b.Tenant.Id, NewNumber(), mine.R.Today, "ﾃｽﾄ", new DateOnly(1980, 1, 1));
        var theirs = await SentAsync(b, 1);
        Assert.NotEqual(await VisitRefOfAsync(mine), await VisitRefOfAsync(theirs)); // この試験の前提

        await ReconRoundAsync(a);
        await ReconRoundAsync(b);

        var run = Assert.Single(await RunsOfAsync(a.Tenant));
        Assert.Empty(await RunsOfAsync(b.Tenant));
        var body = await GetRunOkAsync(a.Clerk, run.Id);
        Assert.NotNull(ItemOfEncounter(body, mine.EncounterId));
        Assert.Null(ItemOfEncounter(body, theirs.EncounterId));
        Assert.DoesNotContain(await VisitRefOfAsync(theirs), Plain(body), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Clerk.GetAsync($"{Recon}/{run.Id}")).StatusCode);
    }

    private static async Task<JsonNode> GetRunOkAsync(Browser browser, Guid runId)
    {
        var response = await browser.GetAsync($"{Recon}/{runId}");
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"照合の結果の読み出しが {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>その医療機関の照合の実行の時刻を1時間と1分前に動かす（所有者の接続。「1時間以内はすぐ試し直さない」の後を、待たずに作る）。</summary>
    private async Task MakeRunsOldAsync(Setup s) =>
        await ExecAdminAsync("UPDATE billing_link.reconciliation_run SET reconciled_at = reconciled_at - interval '61 minutes' WHERE tenant_id = @t", ("t", s.Tenant.Id));
}
