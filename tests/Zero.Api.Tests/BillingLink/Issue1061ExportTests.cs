using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using Zero.Kernel.Identifiers;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1061（リスクA）の受入試験：職員が背景の処理より先に進めた受付（会計待ち・会計済み、仕事なし）を書き出して取り込んだとき、取り込み先が自動で送らないこと
/// （docs/specs/billing-automation.md 15.3 の「取り込みが足す行」・BL8-21 の2 と同じ約束を、「診察終了」より先の受付に当てる。HZ-306・HZ-107）。
/// 移行元も動いていれば、同じ受付の中途データを両方から送りうるため。実装より先に、実装者とは別に qa が書いた。架空のデータだけを使う。
/// </summary>
public sealed class Issue1061ExportTests : Issue1061Base, IAsyncLifetime
{
    private const string ImportPassword = "Kakuu-Pass-Import2026x"; // 取り込んだ管理者を戻すときの新しいパスワード（架空。Issue433 と同じ値）
    private readonly List<TargetSite> _targets = [];
    private readonly List<DirectoryInfo> _directories = [];

    public new ValueTask InitializeAsync() => base.InitializeAsync();

    public new async ValueTask DisposeAsync()
    {
        foreach (var target in _targets) await target.DisposeAsync();
        foreach (var directory in _directories)
        {
            try { directory.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        await base.DisposeAsync();
    }

    /// <summary>準備の医師・診療科の対応表を、対応表の権限を持つ管理者が作ったものにする（取り込みは時点の権限を確かめる。#434 の試験と同じ）。</summary>
    protected override async Task OnReceptionSetUpAsync(Setup setup)
    {
        await base.OnReceptionSetUpAsync(setup);
        var (_, admin) = await AdminOfAsync(setup);
        await ExecAdminAsync("UPDATE billing_link.physician_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
        await ExecAdminAsync("UPDATE billing_link.department_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_21_2_after_import_encounters_staff_had_moved_to_awaiting_billing_or_settled_without_a_job_are_not_sent_automatically_and_are_shown_as_not_sent()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        // 取り込み先の画面を見る職員：管理者を兼ねる医事職員（運用者の口で戻せるのは管理者だけなので、兼任にして戻す手順を短くする）
        var viewer = await CreateStaffAsync(s.Tenant, "test-user-31", "架空 兼任一", Role.Admin, Role.Clerk);
        var waiting = await StaffSentVisitFirstAsync(s, 1); // 会計待ち、仕事なし、結び付けあり
        var settled = await SettledBeforeTheFirstRoundAsync(s, 2); // 会計済み、仕事なし、結び付けあり

        var destination = Path.Combine(NewDirectory().FullName, "out");
        var (exported, exportOutput) = await TenantExportTestBase.RunAsync(Root.Database, "", "--export-tenant", s.Tenant.Code, destination);
        Assert.True(exported == 0, $"書き出しが失敗：{exportOutput}");
        var target = await NewTargetAsync();
        var (imported, importOutput) = await ImportAsync(target, destination);
        Assert.True(imported == 0, $"取り込みが失敗：{importOutput}");

        // 場面の前提：取り込み先でも、来院は送信済み・結び付けあり・中途データなし（見つけさえすれば、中途データを送れる形）
        foreach (var (r, status) in new[] { (waiting, "awaiting_billing"), (settled, "settled") })
        {
            Assert.Equal([$"{status}/1/0/1"], await TextsOnAsync(target.Database, """
                SELECT status || '/' || (SELECT count(*) FROM billing_link.submission WHERE encounter_id = @e AND kind = 'visit_registration')
                       || '/' || (SELECT count(*) FROM billing_link.submission WHERE encounter_id = @e AND kind = 'medical_data')
                       || '/' || (SELECT count(*) FROM billing_link.visit_link WHERE encounter_id = @e)
                FROM reception.encounter_state WHERE encounter_id = @e
                """, ("e", Guid.Parse(r.EncounterId))));
        }

        // 取り込み先で一回りしても、送信も試行も増えない（部品を呼ぶ前に試行の行を足すので、行が増えないことは部品を呼ばないこと）
        const string Count = "SELECT (SELECT count(*) FROM billing_link.submission_attempt WHERE tenant_id = @t) || '/' || (SELECT count(*) FROM billing_link.submission WHERE tenant_id = @t)";
        var before = await TextsOnAsync(target.Database, Count, ("t", s.Tenant.Id));
        var worker = target.App.Services.GetServices<IHostedService>().OfType<Zero.Modules.BillingLink.BillingAutomationWorker>().Single();
        for (var i = 0; i < 4; i++)
        {
            var run = await worker.RunTenantOnceAsync(new TenantId(s.Tenant.Id), null, Ct);
            Assert.Null(run.FailedExceptionType);
        }

        Assert.Equal(before, await TextsOnAsync(target.Database, Count, ("t", s.Tenant.Id)));

        // 送られていないことが、取り込み先の職員に見える（受付一覧と会計連携の画面の automaticSend。imported でも、止まった理由でもよい）
        var (reissued, reissueOutput, secret) = await ReissueAsync(target, s.Tenant.Code, viewer.User.UserId, ImportPassword);
        Assert.True(reissued == 0, reissueOutput);
        var browser = target.NewBrowser();
        using (var login = await browser.LoginAsync(viewer.User with { Password = ImportPassword, SecondFactorSecret = secret! }, Clock.GetUtcNow()))
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        foreach (var (r, status) in new[] { (waiting, "会計待ち"), (settled, "会計済み") })
        {
            var state = StateName(await AutoSendAsync(browser, r.EncounterId));
            Assert.False(string.IsNullOrEmpty(state), $"取り込んだ{status}の受付：中途データが送られていないのに、automaticSend が null（「自動の対象外」と区別がつかない）");
            Assert.True(state is not ("pending" or "submitted" or "superseded" or "expired" or "withdrawn"),
                $"取り込んだ{status}の受付：中途データが送られていないのに、automaticSend が別の意味の {state}");
        }
    }

    // ======================= 補助（Issue434ExportTests と同じ形） =======================

    private static async Task<List<string>> TextsOnAsync(TestDatabase db, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(db.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) result.Add(reader.GetString(0));
        return result;
    }

    private DirectoryInfo NewDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("zero-export-1061-");
        _directories.Add(directory);
        return directory;
    }

    private async Task<TargetSite> NewTargetAsync()
    {
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        var target = new TargetSite(root, Clock);
        _targets.Add(target);
        Assert.Equal(0, (await TenantExportTestBase.RunAsync(root.Database, "", "--migrate")).Exit);
        return target;
    }
}
