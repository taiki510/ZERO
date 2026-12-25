using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 継続管理の日数の設定を画面で変えるための、設定の一覧（<c>GET /api/settings</c>）の行（#1057。missed-lab-follow-up.md 12.8 の4）。
/// 画面が使う項目（値・出どころ・版・範囲）と、管理者以外は読めも変えもできないことを確かめる。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1057")]
public sealed class Issue1057SettingListingTests : CareTestBase
{
    private const string LabDays = "care.extraction.lab_overdue_days";
    private const string NextVisitDays = "care.extraction.next_visit_overdue_days";
    private const string RepickDays = "care.extraction.repick_after_close_days";

    private async Task<JsonNode> RowAsync(Ctx c, string key)
    {
        var response = await (await As(c.Admin)).GetAsync("/api/settings");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsArray();
        return Assert.Single(rows, r => (string)r!["key"]! == key)!;
    }

    private static void AssertRow(JsonNode row, int max, int? value, string source, long revision)
    {
        Assert.Equal("clinicalRule", (string)row["category"]!);
        Assert.Equal("integer", (string)row["valueType"]!);
        Assert.Equal("day", (string)row["unit"]!);
        Assert.Equal(1, (int)row["min"]!);
        Assert.Equal(max, (int)row["max"]!);
        Assert.Null(row["defaultValue"]);
        Assert.Equal(value, (int?)row["value"]);
        Assert.Equal(source, (string)row["source"]!);
        Assert.Equal(revision, (long)row["revision"]!);
    }

    [Fact]
    public async Task The_settings_list_shows_both_day_settings_as_not_used_until_saved_and_then_the_saved_value_and_revision()
    {
        var c = await SetUpCareAsync();
        AssertRow(await RowAsync(c, LabDays), 180, null, "default", 0);
        AssertRow(await RowAsync(c, RepickDays), 365, null, "default", 0);

        await SetDaysAsync(c, LabDays, 14);
        AssertRow(await RowAsync(c, LabDays), 180, 14, "stored", 1);
        AssertRow(await RowAsync(c, RepickDays), 365, null, "default", 0);

        await SetDaysAsync(c, LabDays, null);
        AssertRow(await RowAsync(c, LabDays), 180, null, "stored", 2);
    }

    /// <summary>「次回の目安」の日数の行（#561。next-visit-follow-up.md 12.5）。この行がないと、画面は設定の全部を「読み込めませんでした」にする。</summary>
    [Fact]
    [Trait("Issue", "561")]
    public async Task The_settings_list_shows_the_next_visit_day_setting_and_its_saved_value()
    {
        var c = await SetUpCareAsync();
        AssertRow(await RowAsync(c, NextVisitDays), 365, null, "default", 0);

        await SetDaysAsync(c, NextVisitDays, 14);
        AssertRow(await RowAsync(c, NextVisitDays), 365, 14, "stored", 1);
        AssertRow(await RowAsync(c, LabDays), 180, null, "default", 0);
    }

    [Fact]
    public async Task An_unreadable_stored_value_is_listed_as_failSafe_without_a_value()
    {
        var c = await SetUpCareAsync();
        await SetDaysAsync(c, LabDays, 14);
        await Db("UPDATE care.setting SET value='{\"days\": 99999}'::jsonb WHERE tenant_id=@t AND key=@k", ("t", c.Tenant.Id), ("k", LabDays));
        AssertRow(await RowAsync(c, LabDays), 180, null, "failSafe", 1);
    }

    [Fact]
    public async Task Another_tenants_values_are_not_listed()
    {
        var c = await SetUpCareAsync();
        await SetDaysAsync(c, LabDays, 14);
        var other = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        AssertRow(await RowAsync(other, LabDays), 180, null, "default", 0);
    }

    [Fact]
    public async Task Staff_other_than_the_admin_can_neither_read_nor_change_the_settings()
    {
        var c = await SetUpCareAsync();
        foreach (var staff in new[] { c.NurseA, c.Clerk, c.Dietitian, c.Physician })
        {
            var browser = await As(staff);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync("/api/settings")).StatusCode);
            foreach (var key in new[] { NextVisitDays, LabDays, RepickDays })
            {
                var put = await browser.SendAsync(HttpMethod.Put, AuthzApi.Setting(key),
                    new JsonObject { ["value"] = new JsonObject { ["days"] = 14 }, ["expectedRevision"] = 0, ["reason"] = "試験の設定" });
                Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
            }
        }

        AssertRow(await RowAsync(c, LabDays), 180, null, "default", 0);
        AssertRow(await RowAsync(c, RepickDays), 365, null, "default", 0);
    }
}
