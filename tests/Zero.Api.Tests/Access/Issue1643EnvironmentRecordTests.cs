using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 環境の記録（platform.environment_event・tenancy.tenant_origin）と、写しを戻した順番（docs/specs/db-backup-restore.md 5.2・5.3。#1643）。
/// 送信の門（分1b）は、この試験では見ない。
/// </summary>
public sealed class Issue1643EnvironmentRecordTests : RecoveryTestBase
{
    /// <summary>5.3 の順番の表の1〜10。</summary>
    public enum Order
    {
        RestoreThenMigrate = 1,
        MigrateThenRestore = 2,
        MigrateThenDataOnly = 3,
        MigrateThenClean = 4,
        MigrateCreateTenantThenDataOnly = 5,
        RunningThenCleanItself = 6,
        RunningEmptiedThenDataOnly = 7,
        MigrateThenGenerationWithoutGateTables = 8,
        BeginRecoveryThenRestore = 9,
        OpenedThenCleanAnother = 10,
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task An_empty_database_gets_exactly_one_initial_row_on_the_first_migrate_and_a_clinic_made_there_opens_both_doors()
    {
        var site = await MigratedSiteAsync();
        Assert.Equal((1, 1), (await site.EnvironmentRowsAsync(), await site.EnvironmentRowsHereAsync("initial")));

        await site.MigrateAsync(); // 2回目の移行（版を上げたときも同じ）では増えない
        Assert.Equal((1, 1), (await site.EnvironmentRowsAsync(), await site.EnvironmentRowsHereAsync("initial")));

        var clinic = await site.CreateClinicAsync();
        Assert.Equal("created", await site.ScalarAsync(
            "SELECT o.origin::text FROM tenancy.tenant_origin o JOIN platform.environment_event e ON e.id = o.environment_event_id WHERE o.tenant_id = @t", ("t", clinic.Tenant.Id)));
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: true, patients: true, "始めからの環境");

        await site.MigrateAsync();
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: true, patients: true, "始めからの環境に、もう一度 --migrate");
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Status", "Pending")]
    public async Task BR17_a_generation_taken_before_the_gate_tables_existed_gets_no_initial_row_when_restored_by_hand_and_migrated_and_stays_closed()
    {
        // 門の表ができる前（このチケットの前の最後の移行）の形の DB を、移行を途中で止めて作る。
        var old = await EmptySiteAsync();
        var owner = old.Database.OwnerConnectionString;
        await MigrateToAsync(owner, "Platform", "20261201184228_GrantAppRole");
        await Zero.Modules.Audit.AuditModule.MigrateAsync(owner, Ct);
        await MigrateToAsync(owner, "Tenancy", "20261201184208_InitialTenancy");
        await MigrateToAsync(owner, "Access", "20261228170524_SecuritySettings");
        await MigrateToAsync(owner, "Patients", "20261211000530_PatientInsurance");
        var tenant = new TestTenant(Guid.NewGuid(), "kakuu-43", "架空四三医院");
        await old.ForceAsync("INSERT INTO tenancy.tenant (id, code, display_name, status) VALUES (@i, @c, @n, 'active')", ("i", tenant.Id), ("c", tenant.Code), ("n", tenant.DisplayName));
        Assert.Equal(DBNull.Value, await old.ScalarAsync("SELECT to_regclass('platform.environment_event')::text"));
        var generation = await DumpAsync(old);

        var restored = await RestoredSiteAsync(generation);

        await restored.AssertArrivedAsync(tenant);
        Assert.Equal(0, await restored.EnvironmentRowsAsync());
        var clerk = await restored.CreateStaffAsync(tenant, "test-clerk-01", "試験 事務一", Authorization.Role.Clerk);
        await RecoveryDoors.AssertStaffAsync(restored, clerk.User, open: false, "門の表ができる前の世代");
        await RecoveryDoors.AssertPatientsAsync(restored, tenant, open: false, "門の表ができる前の世代");
    }

    [Theory]
    [InlineData(Order.RestoreThenMigrate)]
    [InlineData(Order.MigrateThenRestore)]
    [InlineData(Order.MigrateThenDataOnly)]
    [InlineData(Order.MigrateThenClean)]
    [InlineData(Order.MigrateCreateTenantThenDataOnly)]
    [InlineData(Order.RunningThenCleanItself)]
    [InlineData(Order.RunningEmptiedThenDataOnly)]
    [InlineData(Order.MigrateThenGenerationWithoutGateTables)]
    [InlineData(Order.BeginRecoveryThenRestore)]
    [InlineData(Order.OpenedThenCleanAnother)]
    [Trait("Issue", "1643")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Status", "Pending")]
    public async Task BR23_every_order_of_restoring_a_copy_leaves_the_staff_and_patient_number_doors_closed_until_the_recovery_is_done(Order order)
    {
        // 元の環境：T の時点で、患者が2人いて、医事職員のセッションが生きている。
        var original = await MigratedSiteAsync();
        var clinic = await original.CreateClinicAsync();
        var live = await original.LoginOkAsync(clinic.Clerk.User);
        await RecoveryDoors.RegisterOkAsync(live, 1);
        var highest = await RecoveryDoors.RegisterOkAsync(live, 2);
        var generation = await DumpAsync(original, withoutGateTables: order == Order.MigrateThenGenerationWithoutGateTables);
        var t = RecoveryOperator.SomeT();

        Clinic? madeHere = null;
        RecoverySite site;
        switch (order)
        {
            case Order.RestoreThenMigrate:
                site = await RestoredSiteAsync(generation);
                break;
            case Order.MigrateThenRestore:
                site = await MigratedSiteAsync();
                await site.RestoreAsync(generation, RestoreMode.Plain);
                break;
            case Order.MigrateThenDataOnly:
            case Order.MigrateThenGenerationWithoutGateTables:
                site = await MigratedSiteAsync();
                await site.RestoreAsync(generation, RestoreMode.DataOnly);
                break;
            case Order.MigrateThenClean:
                site = await MigratedSiteAsync();
                await site.RestoreAsync(generation, RestoreMode.Clean);
                break;
            case Order.MigrateCreateTenantThenDataOnly:
                site = await MigratedSiteAsync();
                madeHere = await site.CreateClinicAsync("kakuu-44", "架空四四医院");
                await site.RestoreAsync(generation, RestoreMode.DataOnly);
                break;
            case Order.RunningThenCleanItself:
                site = original;
                await site.RestoreAsync(generation, RestoreMode.Clean);
                break;
            case Order.RunningEmptiedThenDataOnly:
                site = original;
                await site.TruncateEverythingAsync();
                await site.RestoreAsync(generation, RestoreMode.DataOnly);
                break;
            case Order.BeginRecoveryThenRestore:
                site = await MigratedSiteAsync();
                await RecoveryOperator.BeginOkAsync(site, t);
                await site.RestoreAsync(generation, RestoreMode.DataOnly);
                break;
            case Order.OpenedThenCleanAnother:
                site = await RestoredSiteAsync(generation);
                await RecoveryOperator.BeginOkAsync(site, t);
                await RecoveryOperator.OpenEverythingAsync(site, clinic, t, highest);
                await RecoveryDoors.AssertBothAsync(site, clinic, staff: true, patients: true, "別の世代を流し込む前に、開けた");
                await site.RestoreAsync(generation, RestoreMode.Clean);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(order), order, null);
        }

        await site.AssertArrivedAsync(clinic.Tenant);
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: false, patients: false, $"順番 {(int)order}");
        await AssertSessionUnusableAsync(site, live, $"順番 {(int)order}：T に生きていたセッション");
        if (madeHere is not null) await RecoveryDoors.AssertBothAsync(site, madeHere, staff: true, patients: true, "写しより先に、ここで作った医療機関");

        if (order == Order.MigrateThenRestore) return; // 引数なしの流し込みは行が欠けることがあるので、空の DB からやり直す（5.3）。閉じていることだけを見る
        await RecoveryOperator.BeginOkAsync(site, t);
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: false, patients: false, $"順番 {(int)order}：--begin-recovery の後、確かめの前");
        await RecoveryOperator.OpenEverythingAsync(site, clinic, t, highest);
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: true, patients: true, $"順番 {(int)order}：6節の確かめの後");
        await AssertSessionUnusableAsync(site, live, $"順番 {(int)order}：門を開けた後の、T に生きていたセッション");
        if (madeHere is not null) await RecoveryDoors.AssertBothAsync(site, madeHere, staff: false, patients: false, "--begin-recovery の後は、ここで作った医療機関も自分の確かめが要る");
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR23_a_copy_poured_in_after_begin_recovery_needs_begin_recovery_again_to_kill_the_sessions_that_lived_at_T()
    {
        // 順番9の続き：--begin-recovery の後に流し込み、もう一度 --begin-recovery を動かさずに職員の門を開けた場合（6.2：--open-to-staff もセッションを終わらせる）。
        var original = await MigratedSiteAsync();
        var clinic = await original.CreateClinicAsync();
        var live = await original.LoginOkAsync(clinic.Clerk.User);
        var generation = await DumpAsync(original);
        var site = await MigratedSiteAsync();
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        await site.RestoreAsync(generation, RestoreMode.DataOnly);
        Assert.True(await site.LiveSessionsAsync(clinic.Tenant) > 0, "場面の準備：流し込んだ写しに、T に生きていたセッションの行がある");

        await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin);
        await RecoveryOperator.OpenOkAsync(site, clinic.Tenant, t);

        Assert.Equal(0, await site.LiveSessionsAsync(clinic.Tenant));
        await AssertSessionUnusableAsync(site, live, "門を開けた後");
        await RecoveryDoors.AssertStaffAsync(site, clinic.Clerk.User, open: true, "門を開けた後の新しいログイン");
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR12_the_session_that_lived_at_T_works_in_a_copy_that_counts_as_the_same_environment_but_not_in_the_restored_one()
    {
        var original = await InitialSiteAsync();
        var clinic = await original.CreateClinicAsync();
        var live = await original.LoginOkAsync(clinic.Clerk.User);
        var generation = await DumpAsync(original);

        // 照らし：Cookie そのものは、別のアプリでも読める（読めないせいで 401 になっているのではない）。同じ写しの環境の記録を「ここで始めた」に直すと通る。
        var same = await RestoredSiteAsync(generation);
        await same.ForceAsync(
            """
            WITH here AS (SELECT c.system_identifier, d.oid FROM pg_control_system() c, pg_database d WHERE d.datname = current_database())
            UPDATE platform.environment_event SET system_identifier = here.system_identifier, database_oid = here.oid, written_xid = pg_current_xact_id()::xid FROM here
            """);
        using (var session = await same.BrowserWithCookiesOf(live).GetAsync(AuthApi.Session)) Assert.Equal(HttpStatusCode.OK, session.StatusCode);

        // 戻しただけで、--begin-recovery を通さずに起動した環境
        var restored = await RestoredSiteAsync(generation);
        Assert.True(await restored.LiveSessionsAsync(clinic.Tenant) > 0, "場面の準備：終わっていないセッションの行が戻っている");
        await AssertSessionUnusableAsync(restored, live, "--begin-recovery を通さずに起動した環境");

        await RecoveryOperator.BeginOkAsync(restored, RecoveryOperator.SomeT());
        Assert.Equal(0, await restored.LiveSessionsAsync());
        await AssertSessionUnusableAsync(restored, live, "--begin-recovery の後");
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR18_begin_recovery_on_a_running_environment_closes_both_doors_ends_every_session_and_old_confirmations_do_not_open_them()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var other = await site.CreateClinicAsync("kakuu-44", "架空四四医院");
        var clerk = await site.LoginOkAsync(clinic.Clerk.User);
        await site.LoginOkAsync(other.Clerk.User);
        var highest = await RecoveryDoors.RegisterOkAsync(clerk, 1);
        var t = RecoveryOperator.SomeT();

        await RecoveryOperator.BeginOkAsync(site, t);

        Assert.Equal((1, 1), (await site.EnvironmentRowsHereAsync("initial"), await site.EnvironmentRowsHereAsync("recovery"))); // 同じ組のまま足す
        Assert.Equal(0, await site.LiveSessionsAsync());
        await AssertSessionUnusableAsync(site, clerk, "--begin-recovery の前のセッション");
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: false, patients: false, "1回目の --begin-recovery の後");
        await RecoveryDoors.AssertBothAsync(site, other, staff: false, patients: false, "1回目の --begin-recovery の後、もう1つの医療機関");

        var opened = await RecoveryOperator.OpenEverythingAsync(site, clinic, t, highest);
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: true, patients: true, "確かめの後");

        // 新しい回になると、前の回の確かめの行（消さずに残る）では開かない。見直し役も前の回のものは数えない。
        await RecoveryOperator.BeginOkAsync(site, t.AddHours(1));
        await AssertSessionUnusableAsync(site, opened, "前の回で入ったセッション");
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: false, patients: false, "2回目の --begin-recovery の後");
        var (exit, _) = await RecoveryOperator.OpenAsync(site, clinic.Tenant, t.AddHours(1));
        Assert.NotEqual(0, exit); // この回の見直し役がいない
        await RecoveryDoors.AssertStaffAsync(site, clinic.Clerk.User, open: false, "見直し役がいないまま --open-to-staff を動かした後");
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR18_when_T_is_unknown_neither_door_can_be_opened_until_begin_recovery_is_run_again_with_T()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var highest = await RecoveryDoors.RegisterOkAsync(await site.LoginOkAsync(clinic.Clerk.User), 1);
        await RecoveryOperator.BeginOkAsync(site, null);
        Assert.Equal(1, await site.CountAsync("SELECT count(*) FROM platform.environment_event WHERE kind = 'recovery' AND recovered_to IS NULL"));
        await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin); // 見直し役は入れる（職員の見直しは進められる）
        var before = await site.SnapshotAsync(clinic.Tenant);

        var (open, _) = await RecoveryOperator.OpenAsync(site, clinic.Tenant, null);
        var (confirm, _) = await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, highest);

        Assert.NotEqual(0, open);
        Assert.NotEqual(0, confirm);
        Assert.Equal(before, await site.SnapshotAsync(clinic.Tenant));
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: false, patients: false, "T が分からないまま");

        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        await RecoveryOperator.OpenEverythingAsync(site, clinic, t, highest);
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: true, patients: true, "T が分かってから");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("future")]
    [InlineData("not-a-time")]
    [InlineData("wrong-database")]
    [InlineData("wrong-retype")]
    [InlineData("no-answer")]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task Begin_recovery_refuses_a_missing_future_or_mistyped_answer_and_changes_nothing(string mistake)
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var clerk = await site.LoginOkAsync(clinic.Clerk.User);
        var t = RecoveryOperator.SomeT();
        var future = DateTimeOffset.UtcNow.AddDays(1);

        var (exit, _) = mistake switch
        {
            "missing" => await site.RunAsync($"{site.DatabaseName}\n{RecoveryOperator.TextOf(t)}\n", RecoveryOperator.Begin, "--by", RecoveryOperator.By),
            "future" => await RecoveryOperator.BeginAsync(site, future),
            "not-a-time" => await site.RunAsync($"{site.DatabaseName}\nきのう\n", RecoveryOperator.Begin, "--recovered-to", "きのう", "--by", RecoveryOperator.By),
            "wrong-database" => await RecoveryOperator.BeginAsync(site, t, databaseName: "zero_other"),
            "wrong-retype" => await RecoveryOperator.BeginAsync(site, t, retyped: RecoveryOperator.TextOf(t.AddMinutes(1))),
            "no-answer" => await site.RunAsync("", RecoveryOperator.Begin, "--recovered-to", RecoveryOperator.TextOf(t), "--by", RecoveryOperator.By),
            _ => throw new ArgumentOutOfRangeException(nameof(mistake), mistake, null),
        };

        Assert.NotEqual(0, exit);
        Assert.Equal(0, await site.EnvironmentRowsHereAsync("recovery"));
        using var session = await site.BrowserWithCookiesOf(clerk).GetAsync(AuthApi.Session);
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: true, patients: true, $"断られた --begin-recovery（{mistake}）の後");
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task Begin_recovery_shows_how_many_sessions_it_will_end_and_records_T_and_who_ran_it()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        for (var i = 0; i < 3; i++) await site.LoginOkAsync(clinic.Clerk.User);
        Assert.Equal(3, await site.LiveSessionsAsync());
        var t = RecoveryOperator.SomeT();

        var output = await RecoveryOperator.BeginOkAsync(site, t);

        Assert.Matches(@"(?<!\d)3(?!\d)", output.Replace(site.DatabaseName, "", StringComparison.Ordinal));
        Assert.Equal(1, await site.CountAsync(
            "SELECT count(*) FROM platform.environment_event WHERE kind = 'recovery' AND recovered_to = @at AND recorded_by = @by AND written_xid::text = xmin::text", ("at", t.UtcDateTime), ("by", RecoveryOperator.By)));
    }

    [Theory]
    [InlineData("platform.environment_event")]
    [InlineData("tenancy.tenant_origin")]
    [InlineData("access.recovery_opening")]
    [InlineData("access.recovery_reviewer")]
    [InlineData("patients.patient_number_recovery")]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task The_five_record_tables_are_read_only_for_the_application_and_append_only_for_everyone(string table)
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        await RecoveryOperator.OpenEverythingAsync(site, clinic, t, RecoveryOperator.NumberOf(10));
        Assert.True(await site.CountAsync($"SELECT count(*) FROM {table}") > 0, $"場面の準備：{table} に行がある");

        // 実行用の利用者は読むだけ（列ごとの権限も、TRUNCATE も含めて）
        foreach (var privilege in new[] { "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER" })
        {
            Assert.Equal(false, await site.ScalarAsync("SELECT has_table_privilege('zero_app_login', @t, @p)", ("t", table), ("p", privilege)));
            if (privilege is "INSERT" or "UPDATE" or "REFERENCES")
                Assert.Equal(false, await site.ScalarAsync("SELECT has_any_column_privilege('zero_app_login', @t, @p)", ("t", table), ("p", privilege)));
        }

        // 管理用の接続（権限では止まらない）でも、書き換え・削除・空にすることは断られる
        foreach (var sql in new[] { $"UPDATE {table} SET environment_event_id = environment_event_id", $"DELETE FROM {table}", $"TRUNCATE {table} CASCADE" })
        {
            var statement = table == "platform.environment_event" ? sql.Replace("environment_event_id = environment_event_id", "note = note", StringComparison.Ordinal) : sql;
            await using var connection = await site.OpenAdminAsync();
            await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(connection, statement));
        }
    }

    [Theory]
    [InlineData("tenancy.tenant_origin")]
    [InlineData("access.recovery_opening")]
    [InlineData("access.recovery_reviewer")]
    [InlineData("patients.patient_number_recovery")]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task The_application_sees_only_its_own_clinics_rows_of_the_door_records(string table)
    {
        var site = await InitialSiteAsync();
        var (mine, other) = (await site.CreateClinicAsync(), await site.CreateClinicAsync("kakuu-44", "架空四四医院"));
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        foreach (var clinic in new[] { mine, other }) await RecoveryOperator.OpenEverythingAsync(site, clinic, t, RecoveryOperator.NumberOf(10));
        Assert.Equal(2, await site.CountAsync($"SELECT count(DISTINCT tenant_id) FROM {table}"));

        await using var app = new NpgsqlConnection(site.Database.ConnectionString);
        await app.OpenAsync(Ct);
        await using (var nobody = await IsolationDb.BeginForAsync(app, null))
            Assert.Equal(0L, await IsolationDb.ScalarAsync(app, $"SELECT count(*) FROM {table}", nobody));
        await using var transaction = await IsolationDb.BeginForAsync(app, mine.Tenant.Id.ToString());
        Assert.True((long)(await IsolationDb.ScalarAsync(app, $"SELECT count(*) FROM {table}", transaction))! > 0);
        Assert.Equal(0L, await IsolationDb.ScalarAsync(app, $"SELECT count(*) FROM {table} WHERE tenant_id <> @t", transaction, ("t", mine.Tenant.Id)));
    }

    [Theory]
    [InlineData("'initial', now(), NULL, NULL")] // 始めからの環境に T がある
    [InlineData("'initial', NULL, 'kakuu-generation', NULL")] // 始めからの環境に世代がある
    [InlineData("'recovery', now(), NULL, NULL")] // 戻した環境に、動かした人がない
    [InlineData("'other', NULL, NULL, '試験 運用者'")] // 知らない種類
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task The_database_refuses_an_environment_row_that_contradicts_its_kind(string values)
    {
        var site = await InitialSiteAsync();
        await using var connection = await site.OpenAdminAsync();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(connection,
            $"""
            INSERT INTO platform.environment_event (id, seq, system_identifier, database_oid, written_xid, recorded_at, kind, recovered_to, backup_id, recorded_by)
            SELECT gen_random_uuid(), 99, c.system_identifier, d.oid, pg_current_xact_id()::xid, now(), {values}
            FROM pg_control_system() c, pg_database d WHERE d.datname = current_database()
            """));

        Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
    }

    private static async Task AssertSessionUnusableAsync(RecoverySite site, Browser live, string because)
    {
        var browser = site.BrowserWithCookiesOf(live);
        foreach (var path in new[] { AuthApi.Session, "/api/patients/correction-reviews/count" })
        {
            using var response = await browser.GetAsync(path);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{because}：{path} が 401 でなく {(int)response.StatusCode}");
        }
    }

    /// <summary>1つのモジュールを、途中の移行まで進める。環境の記録を持つモジュールの DbContext は試験から見えないものがあるので、名前で探す。</summary>
    private static async Task MigrateToAsync(string owner, string module, string migration)
    {
        var type = System.Reflection.Assembly.Load($"Zero.Modules.{module}").GetType($"Zero.Modules.{module}.{module}DbContext", throwOnError: true)!;
        var options = (DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(type))!;
        type.GetMethod("Configure", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, [typeof(DbContextOptionsBuilder), typeof(string)])!.Invoke(null, [options, owner]);
        await using var db = (DbContext)type.GetConstructor(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, [options.Options.GetType()])!.Invoke([options.Options]);
        await db.GetService<IMigrator>().MigrateAsync(migration, cancellationToken: Ct);
    }
}
