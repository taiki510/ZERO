using System.Net;
using System.Text.Json.Nodes;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #434（BL-8）の受入試験：医療機関の設定（BL8-15。設計メモ billing-automation.md 4節、ADR-0014）と、背景の処理の構成・止め方（3節、ADR-0038 決定5）。
/// 並び：値の検証（範囲・型）→ 権限 → 読めないときの値（安全設定は厳しい方、一般は最後に有効だった値）→ 止めたときの警告。
/// 構成の範囲の外で起動が止まることは <see cref="Issue434AutomationStartupTests"/>（自分の DB でアプリを何度も起動する）。
/// </summary>
public sealed class Issue434SettingsTests : Issue434Base
{
    public static TheoryData<string, string> Rejected => new()
    {
        { SendTriggerKey, "\"sometimes\"" },
        { SendTriggerKey, "\"STAFF_OPERATION\"" },
        { SendTriggerKey, "1" },
        { SendTriggerKey, "true" },
        { ResendMaxKey, "-1" },
        { ResendMaxKey, "11" },
        { ResendMaxKey, "1.5" },
        { ResendMaxKey, "\"3\"" },
        { ResendMaxKey, "true" },
        { ResendIntervalKey, "29" },
        { ResendIntervalKey, "3601" },
        { ResendIntervalKey, "120.5" },
        { ResendIntervalKey, "\"120\"" },
        { ScheduleKey, "\"true\"" },
        { ScheduleKey, "1" },
        { ReconTimeKey, "-1" },
        { ReconTimeKey, "1440" },
        { ReconTimeKey, "600.5" },
        { ReconTimeKey, "\"19:00\"" },
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    [Trait("Req", "REQ-503-2")]
    public async Task BL8_15_out_of_range_or_wrongly_typed_values_are_rejected_with_400_and_not_recorded(string key, string json)
    {
        var s = await SetUpReceptionAsync();
        var before = await SettingRevisionAsync(s.Tenant, key);

        var response = await PutSettingAsync(s, key, JsonNode.Parse(json));

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{key} = {json}：期待 400、実際 {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(before, await SettingRevisionAsync(s.Tenant, key));
    }

    public static TheoryData<string, string> Accepted => new()
    {
        { SendTriggerKey, "\"staff_operation\"" },
        { SendTriggerKey, "\"on_physician_finalize\"" },
        { ResendMaxKey, "0" },
        { ResendMaxKey, "10" },
        { ResendIntervalKey, "30" },
        { ResendIntervalKey, "3600" },
        { ScheduleKey, "true" },
        { ScheduleKey, "false" },
        { ReconTimeKey, "0" },
        { ReconTimeKey, "1439" },
    };

    [Theory]
    [MemberData(nameof(Accepted))]
    [Trait("Req", "REQ-503-2")]
    public async Task BL8_15_values_at_the_edges_of_the_range_are_accepted_and_recorded(string key, string json)
    {
        var s = await SetUpReceptionAsync();
        var before = await SettingRevisionAsync(s.Tenant, key);

        var response = await PutSettingAsync(s, key, JsonNode.Parse(json));

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{key} = {json}：期待 200、実際 {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(before + 1, await SettingRevisionAsync(s.Tenant, key));
    }

    [Theory]
    [InlineData(SendTriggerKey)]
    [InlineData(ResendMaxKey)]
    [InlineData(ResendIntervalKey)]
    [InlineData(ScheduleKey)]
    [InlineData(ReconTimeKey)]
    [Trait("Req", "REQ-701")]
    public async Task BL8_15_staff_without_settings_update_cannot_change_the_automation_settings(string key)
    {
        var s = await SetUpReceptionAsync();
        JsonNode value = key switch
        {
            SendTriggerKey => OnFinalize,
            ScheduleKey => true,
            ResendIntervalKey => 300,
            ReconTimeKey => 600,
            _ => 1,
        };

        var byClerk = await PutSettingAsync(s, key, value, s.Clerk);
        var byPhysician = await PutSettingAsync(s, key, value, s.Physician);

        Assert.Equal(HttpStatusCode.Forbidden, byClerk.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byPhysician.StatusCode);
        Assert.Equal(0, await SettingRevisionAsync(s.Tenant, key));
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_15_an_unreadable_count_falls_back_to_the_smaller_of_the_default_and_the_last_valid_value()
    {
        var s = await SetUpReceptionAsync();
        await SetSettingAsync(s, ResendMaxKey, 1);
        await AddUnreadableSettingAsync(s, ResendMaxKey);
        var (_, id) = await BusyVisitAsync(s, 1);
        Respond("SubmitVisitAsync", "OtherTerminalInUse", "90");
        Respond("SubmitVisitAsync", "OtherTerminalInUse", "90");

        await RoundAsync(s, await DueAsync(id));
        await RoundAsync(s, await DueAsync(id));

        Assert.Equal(1, await AutoResendsAsync(id)); // 既定の 3 でなく、最後に有効だった 1（少ない方）
        Unscript();
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_15_an_unreadable_interval_falls_back_to_the_longer_of_the_default_and_the_last_valid_value()
    {
        var s = await SetUpReceptionAsync();
        await SetSettingAsync(s, ResendIntervalKey, 3600);
        await AddUnreadableSettingAsync(s, ResendIntervalKey);
        var (_, id) = await BusyVisitAsync(s, 1);

        await RoundAsync(s, await DueAsync(id, interval: DefaultInterval));
        Assert.Equal(0, await AutoResendsAsync(id)); // 既定の 120 秒でなく、最後に有効だった 3600 秒（長い方）

        await RoundAsync(s, await DueAsync(id, interval: 3600));
        Assert.Equal(1, await AutoResendsAsync(id));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_15_an_unreadable_send_trigger_falls_back_to_staff_operation_even_after_on_finalize_was_set()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        await AddUnreadableSettingAsync(s, SendTriggerKey);
        var r = await FinalizedAsync(s, 1);

        await RoundAsync(s);

        Assert.Null(await JobAsync(r.EncounterId));
        Assert.Empty(await SubmissionsOfAsync(r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-504-4")]
    public async Task BL8_15_unreadable_schedule_settings_fall_back_to_the_last_valid_values()
    {
        var s = await SetUpReceptionAsync();
        await SetSettingAsync(s, ScheduleKey, true);
        await SetSettingAsync(s, ReconTimeKey, 600);
        await AddUnreadableSettingAsync(s, ScheduleKey);
        await AddUnreadableSettingAsync(s, ReconTimeKey);
        var today = await DbTodayAsync();

        await ReconRoundAsync(s, TokyoAt(today, 599));
        Assert.Empty(await RunsOfAsync(s.Tenant)); // 既定の 19:00 でも、0時でもない

        await ReconRoundAsync(s, TokyoAt(today, 600));
        Assert.Single(await RunsOfAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    public async Task BL8_15_the_test_host_turns_the_automation_off_and_the_app_warns_about_it_at_startup()
    {
        await SetUpReceptionAsync(); // アプリを起動する
        var categories = new[] { WorkerType(false).FullName, WorkerType(true).FullName };

        await WaitUntilAsync(() => LevelLog.Lines.Any(l => l.Level == Microsoft.Extensions.Logging.LogLevel.Warning && categories.Contains(l.Category)),
            "背景の処理を止めたときの起動時の警告（設計メモ 3節、ADR-0038 決定5）");
    }
}

/// <summary>
/// #434（BL-8）の受入試験：背景の処理の構成の範囲の外では起動を止める（設計メモ billing-automation.md 3節。推測 (4)）。
/// 自分の DB を作ってアプリを何度も起動する（<see cref="Issue246BillingLinkStartupTests"/> と同じ形）。
/// </summary>
public sealed class Issue434AutomationStartupTests : IAsyncLifetime
{
    private readonly TestDatabase _database = new();

    public async ValueTask InitializeAsync()
    {
        await _database.CreateAsync();
        Assert.Null(Start()); // 移行を当てる
    }

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    private sealed class Factory(TestDatabase db, IReadOnlyDictionary<string, string> settings) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Zero", db.ConnectionString);
            builder.UseSetting("ConnectionStrings:ZeroMigration", db.OwnerConnectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.UseSetting("Zero:LoginSourceCleanup:Enabled", "false");
            builder.UseSetting("BillingLink:Adapter", "mock");
            builder.UseSetting("BillingLink:Automation:Enabled", "false");
            foreach (var (key, value) in settings) builder.UseSetting(key, value);
        }

        public string? TryStart()
        {
            try
            {
                using var client = CreateClient();
                return null;
            }
            catch (Exception ex)
            {
                var text = new System.Text.StringBuilder();
                for (var e = ex; e is not null; e = e.InnerException!) text.AppendLine(e.Message);
                return text.ToString();
            }
        }
    }

    private string? Start(params (string Key, string Value)[] settings)
    {
        using var factory = new Factory(_database, settings.ToDictionary(x => x.Key, x => x.Value));
        return factory.TryStart();
    }

    [Theory]
    [InlineData("BillingLink:Automation:Tick", "00:00:10")]
    [InlineData("BillingLink:Automation:Tick", "00:05:00")]
    [InlineData("BillingLink:Automation:ReconciliationTick", "00:01:00")]
    [InlineData("BillingLink:Automation:ReconciliationTick", "01:00:00")]
    [InlineData("BillingLink:Automation:MaxItemsPerTenant", "1")] // 範囲 1〜200 は設計メモ 15.1 の (4)。端の値は実装の PR で足した
    [InlineData("BillingLink:Automation:MaxItemsPerTenant", "200")]
    [Trait("Req", "REQ-503-2")]
    public void BL8_startup_config_values_at_the_edges_of_the_range_start_the_app(string key, string value) =>
        Assert.Null(Start((key, value)));

    [Theory]
    [InlineData("BillingLink:Automation:Tick", "00:00:09")]
    [InlineData("BillingLink:Automation:Tick", "00:05:01")]
    [InlineData("BillingLink:Automation:ReconciliationTick", "00:00:59")]
    [InlineData("BillingLink:Automation:ReconciliationTick", "01:00:01")]
    [InlineData("BillingLink:Automation:MaxItemsPerTenant", "0")] // 設計メモ 15.1 の (4)：実装の PR で 0 と 201 を足す
    [InlineData("BillingLink:Automation:MaxItemsPerTenant", "201")]
    [Trait("Req", "REQ-503-2")]
    public void BL8_startup_config_values_outside_the_range_stop_the_app_and_name_the_setting(string key, string value)
    {
        var message = Start((key, value));

        Assert.NotNull(message);
        Assert.Contains(key, message, StringComparison.Ordinal);
    }
}
