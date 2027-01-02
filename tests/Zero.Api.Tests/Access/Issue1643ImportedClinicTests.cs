using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

/// <summary>始めからの環境に取り込んだ（--import-tenant）医療機関の門（docs/specs/db-backup-restore.md 5.2・5.3・6.3。#1643）。</summary>
public sealed class Issue1643ImportedClinicTests : TenantExportTestBase
{
    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Status", "Pending")]
    public async Task An_imported_clinic_lets_its_reissued_admin_in_as_before_but_registers_patients_only_after_the_number_is_confirmed()
    {
        var (tenant, admin, _, _, clerk) = await SeedLightAsync();
        var browser = NewBrowser();
        using (var login = await browser.LoginAsync(clerk.User, Clock.GetUtcNow())) Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var number = await RecoveryDoors.RegisterOkAsync(browser, 1);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(tenant));
        Assert.Equal("imported", await StaffUsage.ScalarAsync(target.Root, "SELECT origin::text FROM tenancy.tenant_origin WHERE tenant_id = @t", ("t", tenant.Id)));

        // 職員の門は開いている：戻した管理者は、見直しの画面でなく、今までどおりに入る
        var (administrator, _) = await ReissueAndLoginAsync(target, tenant, admin.User.UserId, admin.User.DisplayName);
        using (var session = await administrator.GetAsync(AuthApi.Session))
        {
            var body = JsonNode.Parse(await session.Content.ReadAsStringAsync(Ct))!.AsObject();
            Assert.True(body.ContainsKey("environment"));
            Assert.Null(body["environment"]); // 戻した環境ではない
        }

        // 患者番号の門は閉じている：ほかの職員のログインは再発行が要るので、製品と同じ登録の口を通る生成器で見る
        var before = await CountersAsync();
        var (refused, _) = await RunAsync(target.Database, "", "--generate-synthetic-patients", tenant.Code, "1", "1643901");
        Assert.NotEqual(0, refused);
        Assert.Equal(before, await CountersAsync());

        var (exit, output) = await RunAsync(target.Database, $"{number}\n{RecoveryOperator.None}\n{RecoveryOperator.None}\n", RecoveryOperator.ConfirmNumber, tenant.Code, "--by", RecoveryOperator.By);
        Assert.True(exit == 0, output);
        var (accepted, says) = await RunAsync(target.Database, "", "--generate-synthetic-patients", tenant.Code, "1", "1643902");
        Assert.True(accepted == 0, says);
        Assert.Equal((before.Patients + 1, before.LastBody + 1001), await CountersAsync());

        async Task<(long Patients, long LastBody)> CountersAsync() => (
            (long)(await StaffUsage.ScalarAsync(target.Root, "SELECT count(*) FROM patients.patient WHERE tenant_id = @t", ("t", tenant.Id)))!,
            (long)(await StaffUsage.ScalarAsync(target.Root, "SELECT last_body FROM patients.patient_number_counter WHERE tenant_id = @t", ("t", tenant.Id)))!);
    }
}
