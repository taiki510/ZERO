using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 戻した環境に、後から取り込んだ（--import-tenant）医療機関の門（docs/specs/db-backup-restore.md 5.2・6.2・6.3。#1643）。
/// 始めからの環境に取り込んだ場合は <see cref="Issue1643ImportedClinicTests"/>、復旧の後に作った医療機関は <see cref="Issue1643StaffDoorTests"/>。
/// </summary>
public sealed class Issue1643RecoveredSiteImportTests : TenantExportTestBase
{
    [Fact]
    [Trait("Issue", "1643")]
    public async Task A_clinic_imported_after_the_recovery_is_closed_and_its_reissued_admin_is_the_reviewer()
    {
        var (tenant, admin, _, _, clerk) = await SeedLightAsync();
        var folder = await ExportOkAsync(tenant);
        var target = await NewTargetAsync();
        var t = RecoveryOperator.TextOf(RecoveryOperator.SomeT());
        var databaseName = new NpgsqlConnectionStringBuilder(target.Database.AdminConnectionString).Database;
        var (began, beginSays) = await RunAsync(target.Database, $"{databaseName}\n{t}\n", RecoveryOperator.Begin, "--recovered-to", t, "--by", RecoveryOperator.By);
        Assert.True(began == 0, beginSays);

        await ImportOkAsync(target, folder);

        // 取り込んだだけでは、どちらの門も閉じている。見直し役もいないので、まだ開けられない
        await AssertClerkAsync(HttpStatusCode.Forbidden);
        var (early, _) = await OpenAsync();
        Assert.NotEqual(0, early);
        var (registered, _) = await RunAsync(target.Database, "", "--generate-synthetic-patients", tenant.Code, "1", "1643911");
        Assert.NotEqual(0, registered);

        // --reissue-imported-admin で戻した管理者は、この回の見直し役として入る
        var (reviewer, own) = await ReissueAndLoginAsync(target, tenant, admin.User.UserId, admin.User.DisplayName);
        Assert.Equal(1L, await CountAsync(target.Database, "SELECT count(*) FROM access.recovery_reviewer WHERE tenant_id = @t", ("t", tenant.Id)));
        Assert.Equal("reviewing", await PhaseAsync(reviewer));
        using (var patients = await reviewer.GetAsync("/api/patients/correction-reviews/count")) Assert.Equal(HttpStatusCode.Forbidden, patients.StatusCode);
        await AssertClerkAsync(HttpStatusCode.Forbidden); // ほかの職員には閉じたまま

        var (opened, openSays) = await OpenAsync();
        Assert.True(opened == 0, openSays);
        using (var ended = await reviewer.GetAsync(AuthApi.Session)) Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        Clock.Advance(TimeSpan.FromSeconds(30));
        var again = target.NewBrowser();
        using (var login = await again.LoginAsync(own, Clock.GetUtcNow())) Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal("open", await PhaseAsync(again));
        await AssertClerkAsync(HttpStatusCode.Unauthorized); // 取り込んだ職員は、再設定するまで今までどおり 401

        Task<(int Exit, string Output)> OpenAsync() => RunAsync(
            target.Database, $"{RecoveryOperator.Yes}\n{RecoveryOperator.Yes}\n{RecoveryOperator.Yes}\n{t}\n", RecoveryOperator.Open, tenant.Code, "--by", RecoveryOperator.By);

        async Task AssertClerkAsync(HttpStatusCode expected)
        {
            Clock.Advance(TimeSpan.FromSeconds(30));
            using var login = await target.NewBrowser().LoginAsync(clerk.User, Clock.GetUtcNow());
            Assert.Equal(expected, login.StatusCode);
            var body = await login.Content.ReadAsStringAsync(Ct);
            Assert.Equal(expected == HttpStatusCode.Forbidden, RecoveryDoors.TypeOf(body).EndsWith(":" + RecoveryOperator.NotOpen, StringComparison.Ordinal));
        }

        static async Task<string?> PhaseAsync(Browser browser)
        {
            using var session = await browser.GetAsync(AuthApi.Session);
            Assert.Equal(HttpStatusCode.OK, session.StatusCode);
            return (string?)JsonNode.Parse(await session.Content.ReadAsStringAsync(Ct))!["environment"]?["phase"];
        }
    }
}
