using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;
using Zero.Kernel.Data;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 所有者の接続で取り込んでも、医療機関の行はアプリの役割で書く（行単位のセキュリティと権限の守りを落とさない）ことの受入試験（#1634、リスクA）。実装前の受入テスト。
/// 設計メモ docs/specs/tenant-import-retry.md 4節の T4〜T8・6.2節と、9.2節の IR-10。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1634")]
public sealed class Issue1634ImportRoleTests : Issue1634ImportRetryTestBase
{
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015")]
    public async Task IR10_clinic_rows_are_written_as_the_application_role_and_only_the_register_masters_and_import_record_as_the_owner()
    {
        var a = await SeedEverySectionAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var target = await NewTargetAsync();
        var db = target.Database;
        // 書いた役割を照らすトリガー。役割が違えば例外で取り込みが止まる
        await ExecAsync(db, """
            CREATE FUNCTION public.issue1634_role() RETURNS trigger LANGUAGE plpgsql AS $f$
            BEGIN
              IF current_user <> TG_ARGV[0] THEN RAISE EXCEPTION USING ERRCODE = 'ZT635', MESSAGE = 'role'; END IF;
              RETURN NEW;
            END $f$;
            """);
        var written = TenantExportTableCatalog.Tables.Where(t => t.Value.Kind == TenantExportTableCatalog.Kind.Exported).Select(t => t.Key)
            .Where(t => !t.StartsWith("orders.master_", StringComparison.Ordinal) && !t.StartsWith("tenancy.", StringComparison.Ordinal)).ToList();
        Assert.Contains("audit.audit_entry", written); // T6 の監査も
        foreach (var table in written)
            await ExecAsync(db, $"CREATE TRIGGER issue1634_role BEFORE INSERT OR UPDATE ON {table} FOR EACH ROW EXECUTE FUNCTION public.issue1634_role('zero_app')");
        // T7：遅らせた制約の検査も、アプリの役割で動く
        await ExecAsync(db, "CREATE CONSTRAINT TRIGGER issue1634_role_deferred AFTER INSERT ON patients.patient DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.issue1634_role('zero_app')");
        foreach (var table in new[] { "tenancy.tenant", "orders.master_release", "tenancy.import_event" }) // T2・T8、T3、P2・T8
            await ExecAsync(db, $"CREATE TRIGGER issue1634_role BEFORE INSERT OR UPDATE ON {table} FOR EACH ROW EXECUTE FUNCTION public.issue1634_role('zero_owner')");

        await ImportOkAsync(target, folder);

        await AssertImportedAsync(target, a.Tenant.Id);
        foreach (var schema in new[] { "access", "patients", "reception", "records", "orders", "documents", "billing_link", "care" })
        {
            var rows = 0L;
            foreach (var table in written.Where(t => t.StartsWith(schema + ".", StringComparison.Ordinal))) rows += await CountAsync(db, $"SELECT count(*) FROM {table}");
            Assert.True(rows > 0, $"{schema} に書いた行がなく、役割を確かめていない");
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015")]
    public async Task IR10_while_rows_are_imported_other_clinics_cannot_be_read_or_written_and_append_only_rows_cannot_be_changed()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, c, _) = await NewTargetUsedByAnotherClinicAsync();
        var before = await WholeDatabaseAsync(target.Database);
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);

        var (exit, output) = await ImportWithAsync(target, folder, Before("care", async (services, ct) =>
        {
            var unitOfWork = services.GetRequiredService<IUnitOfWork>();
            async Task<object?> RunSqlAsync(string sql, Guid? tenant = null)
            {
                await using DbCommand command = unitOfWork.Connection.CreateCommand();
                command.Transaction = unitOfWork.Transaction;
                command.CommandText = sql;
                if (tenant is { } id) command.Parameters.Add(new NpgsqlParameter("t", id));
                return await command.ExecuteScalarAsync(ct);
            }

            async Task ProbeAsync(string name, string sql, Guid? tenant = null)
            {
                await RunSqlAsync("SAVEPOINT issue1634");
                try
                {
                    seen[name] = (await RunSqlAsync(sql, tenant))?.ToString() ?? "通った";
                }
                catch (PostgresException ex)
                {
                    seen[name] = ex.SqlState + "|" + ex.MessageText;
                }

                await RunSqlAsync("ROLLBACK TO SAVEPOINT issue1634");
            }

            await ProbeAsync("役割", "SELECT current_user::text");
            await ProbeAsync("自分の患者", "SELECT count(*) FROM patients.patient WHERE tenant_id = @t", a.Tenant.Id);
            await ProbeAsync("C の患者", "SELECT count(*) FROM patients.patient WHERE tenant_id = @t", c.Tenant.Id);
            await ProbeAsync("C への追加", "INSERT INTO reception.department (id, tenant_id, code, name, display_order, active) VALUES (gen_random_uuid(), @t, '88', '架空の科', 88, true)", c.Tenant.Id);
            await ProbeAsync("追記だけの表の UPDATE", "UPDATE records.record_version SET tenant_id = tenant_id");
            await ProbeAsync("追記だけの表の DELETE", "DELETE FROM records.record_version");
            await ProbeAsync("医療機関の台帳の UPDATE", "UPDATE tenancy.tenant SET status = 'active'");
        }));

        Assert.True(exit == 0, output);
        Assert.Equal("zero_app", seen["役割"]);
        Assert.NotEqual("0", seen["自分の患者"]); // 空振りでない（入れた後に見ている）
        Assert.Equal("0", seen["C の患者"]);
        Assert.StartsWith("42501|", seen["C への追加"], StringComparison.Ordinal);
        Assert.Contains("row-level security", seen["C への追加"], StringComparison.Ordinal); // 権限がないのでなく、別の医療機関だから拒まれた
        foreach (var name in new[] { "追記だけの表の UPDATE", "追記だけの表の DELETE", "医療機関の台帳の UPDATE" })
            Assert.StartsWith("42501|", seen[name], StringComparison.Ordinal);
        AssertOnlyRowsOfTenantWereAdded(before, await WholeDatabaseAsync(target.Database), a.Tenant.Id);
        await AssertImportedAsync(target, a.Tenant.Id);
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015")]
    [InlineData("RESET ROLE")]
    [InlineData("SET LOCAL ROLE NONE")]
    [InlineData("SET ROLE zero_owner")]
    public async Task IR10_an_import_that_went_back_to_the_owner_on_the_way_is_cancelled_as_a_whole(string switchBack)
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, _, _) = await NewTargetUsedByAnotherClinicAsync();
        var before = await WholeDatabaseAsync(target.Database);
        var earlier = (await EventsAsync(target.Database)).Count;
        var switched = false;

        var (exit, output) = await ImportWithAsync(target, folder, Before("care", async (services, ct) =>
        {
            var unitOfWork = services.GetRequiredService<IUnitOfWork>();
            await using DbCommand command = unitOfWork.Connection.CreateCommand();
            command.Transaction = unitOfWork.Transaction;
            command.CommandText = switchBack;
            await command.ExecuteNonQueryAsync(ct);
            switched = true;
        }));

        Assert.True(switched);
        Assert.True(exit == 1, $"終了コードが {exit}：{output}");
        AssertNothingChanged(before, await WholeDatabaseAsync(target.Database), switchBack);
        AssertOneImport([.. (await EventsAsync(target.Database)).Skip(earlier)], folder, a.Tenant.Id, "failed");
    }

    [Theory] // 今も通る（アプリの側の守りは変わらない）。所属を足す変更で、逆向き・アプリの接続に開かないための回帰試験なので、Pending を付けない
    [Trait("Req", "NFR-015")]
    [InlineData("zero_app")]
    [InlineData("zero_owner")]
    public async Task IR10_the_application_login_still_cannot_switch_roles(string role)
    {
        var target = await NewTargetAsync();
        await using var connection = new NpgsqlConnection(target.Database.ConnectionString);
        await connection.OpenAsync(Ct);
#pragma warning disable CA2100 // 役割の名前は、この試験の2つの定数だけ
        await using var command = new NpgsqlCommand($"SET ROLE {role}", connection);
#pragma warning restore CA2100
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct))).SqlState);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015")]
    public async Task IR10_an_import_configured_with_a_login_other_than_the_owner_is_stopped_before_anything_is_written()
    {
        var (tenant, _, _, _, _) = await SeedLightAsync();
        var folder = await ExportOkAsync(tenant);
        var target = await NewTargetAsync();
        var before = await WholeDatabaseAsync(target.Database);

        // 移行用の接続に、管理用の利用者（行単位のセキュリティが効かない）を設定した誤り
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Zero"] = target.Database.ConnectionString,
            ["ConnectionStrings:ZeroMigration"] = target.Database.AdminConnectionString,
        }).Build();
        var output = new StringWriter();
        var exit = await OperatorCommands.TryRunAsync(["--import-tenant", folder], configuration, TestHostEnvironment.Testing, new StringReader(""), output, Ct);

        Assert.True(exit == 1, $"終了コードが {exit}：{output}");
        AssertNothingChanged(before, await WholeDatabaseAsync(target.Database), "所有者でない接続");
        Assert.Empty(await EventsAsync(target.Database));
    }
}

/// <summary>
/// IR-10 のうち、サーバー全体の役割を崩すもの。並行させない集まりに入れ、終わりに --bootstrap-db と同じ処理で元に戻す。
/// 手元の開発用 DB は作業コピーの間で共有なので、この変更の前の版の作業コピーの試験が初期化で zero_owner の所属を外すと、#1634 の取り込みの試験が P1 で止まることがある
/// （tenant-import-retry.md 9.2節。CI はジョブごとに別のサーバーなので影響しない）。
/// </summary>
[Collection(nameof(ServerWideChanges))]
[Trait("Issue", "1634")]
public sealed class Issue1634ImportRoleServerWideTests : Issue1634ImportRetryTestBase
{
    private static readonly DatabaseBootstrapper.Passwords DevPasswords = new(TestDatabase.OwnerPassword, TestDatabase.AppPassword);

    private static async Task RestoreAsync(TestDatabase db)
    {
        await using (var admin = new NpgsqlConnection(db.AdminConnectionString))
        {
            await admin.OpenAsync(CancellationToken.None);
            await using var command = new NpgsqlCommand("ALTER ROLE zero_app NOSUPERUSER NOBYPASSRLS NOCREATEROLE NOCREATEDB NOREPLICATION", admin);
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }

        await DatabaseBootstrapper.EnsureRolesAsync(db.AdminConnectionString, DevPasswords, CancellationToken.None);
        await DatabaseRoleGuard.EnsureSafeAsync(db.ConnectionString, CancellationToken.None);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015")]
    public async Task IR10_an_import_without_the_role_membership_is_stopped_before_anything_is_written_and_told_to_run_the_bootstrap_again()
    {
        var (tenant, _, _, _, _) = await SeedLightAsync();
        var folder = await ExportOkAsync(tenant);
        var target = await NewTargetAsync();
        var before = await WholeDatabaseAsync(target.Database);
        try
        {
            await ExecAsync(target.Database, "REVOKE zero_app FROM zero_owner");

            var (exit, output) = await ImportAsync(target, folder);

            Assert.True(exit == 1, $"終了コードが {exit}：{output}");
            Assert.Contains("--bootstrap-db", output, StringComparison.Ordinal);
            AssertNothingChanged(before, await WholeDatabaseAsync(target.Database), "所属がない");
            Assert.Empty(await EventsAsync(target.Database));
        }
        finally
        {
            await RestoreAsync(target.Database);
        }

        await ImportOkAsync(target, folder); // 案内のとおりに初期化をもう一度流すと、取り込める
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015")]
    [InlineData("SUPERUSER")]
    [InlineData("BYPASSRLS")]
    [InlineData("CREATEROLE")]
    [InlineData("CREATEDB")]
    [InlineData("REPLICATION")]
    public async Task IR10_an_import_is_stopped_before_anything_is_written_when_the_application_role_has_a_dangerous_attribute(string attribute)
    {
        var (tenant, _, _, _, _) = await SeedLightAsync();
        var folder = await ExportOkAsync(tenant);
        var target = await NewTargetAsync();
        var before = await WholeDatabaseAsync(target.Database);
        try
        {
            await ExecAsync(target.Database, $"ALTER ROLE zero_app {attribute}");

            var (exit, output) = await ImportAsync(target, folder);

            Assert.True(exit == 1, $"終了コードが {exit}：{output}");
            AssertNothingChanged(before, await WholeDatabaseAsync(target.Database), attribute);
            Assert.Empty(await EventsAsync(target.Database));
        }
        finally
        {
            await RestoreAsync(target.Database);
        }

        await ImportOkAsync(target, folder); // 止まった理由が、その属性だったこと
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015")]
    public async Task IR10_running_the_bootstrap_twice_leaves_one_membership_that_neither_inherits_nor_can_be_handed_on()
    {
        var target = await NewTargetAsync();
        try
        {
            for (var run = 1; run <= 2; run++)
            {
                await DatabaseBootstrapper.RunAsync(target.Database.AdminConnectionString, DevPasswords, Ct);
                Assert.Equal(["zero_app>zero_owner admin=false inherit=false set=true"], await TextsAsync(target.Database, """
                    SELECT r.rolname || '>' || m.rolname || ' admin=' || a.admin_option || ' inherit=' || a.inherit_option || ' set=' || a.set_option
                    FROM pg_auth_members a JOIN pg_roles r ON r.oid = a.roleid JOIN pg_roles m ON m.oid = a.member WHERE m.rolname = 'zero_owner' OR r.rolname = 'zero_owner'
                    """)); // 逆向き（アプリから所有者へ）の所属もない
            }
        }
        finally
        {
            await RestoreAsync(target.Database);
        }
    }
}
