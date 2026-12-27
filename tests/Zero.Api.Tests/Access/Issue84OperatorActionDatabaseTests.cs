using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.Access;
using Zero.Modules.Platform;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 運用者がアカウントに行ったことの表と、運用者が出した鍵の記録の DB の守り（#84 の実装D。docs/specs/staff-administration.md 5.10節）。実装前の受入テスト。
/// 理由のない・だれのことか合わない記録が残らないことと、アプリの接続を奪っても、運用者が行ったように見せる行を足せないことを、DB への直接の書き込みで確かめる。
/// どれも、まず正しい行が通ることを対照にして、1つずつ崩し、拒まれた理由（SQLSTATE）まで見る。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84OperatorActionDatabaseTests : Issue84OperatorTestBase
{
    private const string Check = PostgresErrorCodes.CheckViolation;
    private const string NotNull = PostgresErrorCodes.NotNullViolation;
    private const string ForeignKey = PostgresErrorCodes.ForeignKeyViolation;
    private const string Unique = PostgresErrorCodes.UniqueViolation;
    private const string NoPrivilege = PostgresErrorCodes.InsufficientPrivilege;
    private const string Null = "NULL";
    private const string Actions = "access.operator_account_action";

    private static string Q(Guid id) => $"'{id}'";

    /// <summary>理由の行。値は SQL の書き方のまま渡す。</summary>
    private static string Action(Guid tenant, string id, string user, string kind = "'unlocked'", string source = Null, string reason = "'試験の理由'", string at = "now()") =>
        $"INSERT INTO {Actions} (id, tenant_id, user_id, kind, trusted_source, reason, performed_at) VALUES ({id}, {Q(tenant)}, {user}, {kind}, {source}, {reason}, {at});";

    /// <summary>2つ目の要素の変更の行。</summary>
    private static string Factor(Guid tenant, Guid user, string kind, string changedBy, string method, string action) =>
        $"""
        INSERT INTO access.second_factor_change (id, tenant_id, user_id, kind, changed_by, identity_verification_method, operator_action_id, changed_at)
        VALUES (gen_random_uuid(), {Q(tenant)}, {Q(user)}, '{kind}', {changedBy}, {method}, {action}, now());
        """;

    /// <summary>1つのトランザクションで流してコミットし、拒まれたら SQLSTATE を返す。</summary>
    private static async Task<string?> CommitAsync(NpgsqlConnection connection, Guid tenant, string sql)
    {
        try
        {
            await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString());
            await IsolationDb.ExecAsync(connection, sql, transaction);
            await transaction.CommitAsync(Ct);
            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }

    private static async Task ExpectAsync(NpgsqlConnection connection, Guid tenant, string? expected, string because, string sql)
    {
        var actual = await CommitAsync(connection, tenant, sql);
        Assert.True(expected == actual, $"{because}：{expected ?? "通る"} のはずが {actual ?? "通った"}");
    }

    [Fact]
    [Trait("Req", "SA-42")]
    [Trait("Req", "SA-9")]
    public async Task SA42_a_row_without_a_reason_or_with_a_source_that_is_not_one_place_cannot_be_kept_even_by_the_owner()
    {
        var w = await TwoAdminsAsync();
        var other = await TwoAdminsAsync(OtherClinic, "架空八五医院");
        var (t, user, foreign) = (w.Tenant.Id, Q(await UserIdOf(w.BStaff)), Q(await UserIdOf(other.BStaff)));
        const string New = "gen_random_uuid()";
        await using var owner = await new IsolationDb(Root).OpenOwnerAsync();
        Task Expect(string? expected, string because, string sql) => ExpectAsync(owner, t, expected, because, sql);

        await Expect(null, "解除", Action(t, New, user));
        await Expect(null, "復旧", Action(t, New, user, "'recovered'"));
        await Expect(null, "認めた IPv4", Action(t, New, user, source: "'192.0.2.10/32'"));
        await Expect(null, "認めた IPv6", Action(t, New, user, source: "'2001:db8:1:2::/64'"));
        await Expect(null, "500文字の理由", Action(t, New, user, reason: "repeat('長', 500)"));

        await Expect(Check, "空の番号", Action(t, Q(Guid.Empty), user));
        await Expect(Check, "知らない種類", Action(t, New, user, "'disabled'"));
        await Expect(NotNull, "種類がない", Action(t, New, user, Null));
        await Expect(Check, "復旧に接続元", Action(t, New, user, "'recovered'", "'192.0.2.10/32'"));
        await Expect(Check, "IPv4 の範囲", Action(t, New, user, source: "'192.0.2.0/24'"));
        await Expect(Check, "IPv6 の広い範囲", Action(t, New, user, source: "'2001:db8::/48'"));
        await Expect(NotNull, "理由がない", Action(t, New, user, reason: Null));
        await Expect(Check, "空の理由", Action(t, New, user, reason: "''"));
        await Expect(Check, "空白だけの理由", Action(t, New, user, reason: "'   '"));
        await Expect(Check, "501文字の理由", Action(t, New, user, reason: "repeat('長', 501)"));
        await Expect(NotNull, "だれのことか分からない", Action(t, New, Null));
        await Expect(NotNull, "いつか分からない", Action(t, New, user, at: Null));
        await Expect(ForeignKey, "いない人", Action(t, New, Q(Missing)));
        await Expect(ForeignKey, "別の医療機関の人", Action(t, New, foreign));
        await Expect(NoPrivilege, "別の医療機関を名乗る行", Action(other.Tenant.Id, New, foreign));
        Assert.Equal(5, (await StaffOperator.ActionsAsync(Root, w.Tenant)).Count);
    }

    [Fact]
    [Trait("Req", "SA-42")]
    [Trait("Req", "SA-9")]
    public async Task SA42_the_application_can_only_read_the_rows_of_its_own_clinic_and_cannot_pretend_to_be_the_operator()
    {
        var w = await TwoAdminsAsync();
        var other = await TwoAdminsAsync(OtherClinic, "架空八五医院");
        var (t, user, id) = (w.Tenant.Id, Q(await UserIdOf(w.BStaff)), Guid.NewGuid());
        await using var owner = await new IsolationDb(Root).OpenOwnerAsync();
        await ExpectAsync(owner, t, null, "運用者の行", Action(t, Q(id), user));
        await using var app = await new IsolationDb(Root).OpenAppAsync();

        foreach (var sql in new[] { Action(t, "gen_random_uuid()", user), $"UPDATE {Actions} SET reason = reason", $"DELETE FROM {Actions}", $"TRUNCATE {Actions}" })
            await ExpectAsync(app, t, NoPrivilege, sql, sql);
        foreach (var (tenant, expected) in new (string?, long)[] { (t.ToString(), 1), (other.Tenant.Id.ToString(), 0), (null, 0) })
        {
            await using var transaction = await IsolationDb.BeginForAsync(app, tenant);
            Assert.Equal(expected, await IsolationDb.ScalarAsync(app, $"SELECT count(*) FROM {Actions}", transaction));
        }

        Assert.Equal(true, await StaffUsage.ScalarAsync(Root, $"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = '{Actions}'::regclass"));
        Assert.Equal(false, await StaffUsage.ScalarAsync(Root,
            $"SELECT has_any_column_privilege('zero_app', '{Actions}', 'INSERT, UPDATE') OR has_table_privilege('zero_app', '{Actions}', 'DELETE, TRUNCATE, TRIGGER')"));
        Assert.Contains(Actions, DatabaseRoleGuard.AppendOnlyTables); // 起動時の確かめにも載る
        Assert.Equal(id, Assert.Single(await StaffOperator.ActionsAsync(Root, w.Tenant)).Id);
    }

    [Theory]
    [InlineData("app")]
    [InlineData("owner")]
    [Trait("Req", "SA-42")]
    [Trait("Req", "SA-25")]
    [Trait("Req", "SA-9")]
    public async Task SA42_a_key_issued_by_the_operator_always_points_to_the_reason_kept_for_the_same_person(string who)
    {
        var w = await TwoAdminsAsync();
        var other = await TwoAdminsAsync(OtherClinic, "架空八五医院");
        var (t, a, b, foreign) = (w.Tenant.Id, await UserIdOf(w.AStaff), await UserIdOf(w.BStaff), await UserIdOf(other.BStaff));
        var (forB, unused, forA, elsewhere) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var owner = await new IsolationDb(Root).OpenOwnerAsync();
        foreach (var (tenant, id, user) in new[] { (t, forB, b), (t, unused, b), (t, forA, a), (other.Tenant.Id, elsewhere, foreign) })
            await ExpectAsync(owner, tenant, null, "理由の行", Action(tenant, Q(id), Q(user), "'recovered'"));
        await using var connection = who == "app" ? await new IsolationDb(Root).OpenAppAsync() : await new IsolationDb(Root).OpenOwnerAsync();
        Task Expect(string? expected, string because, string sql) => ExpectAsync(connection, t, expected, because, sql);
        const string Method = "'対面で確認（試験）'";

        foreach (var kind in new[] { StaffRegistration.Enrolled, StaffRegistration.ReEnrolled })
        {
            await Expect(null, $"管理者による {kind}", Factor(t, b, kind, Q(a), Method, Null));
            await Expect(Check, $"{kind}：運用者で、理由の行を指さない", Factor(t, b, kind, Null, Null, Null));
            await Expect(Check, $"{kind}：運用者で、方法だけがある", Factor(t, b, kind, Null, Method, Null));
            await Expect(Check, $"{kind}：運用者で、方法と理由の行の両方がある", Factor(t, b, kind, Null, Method, Q(unused)));
            await Expect(Check, $"{kind}：管理者で、方法の代わりに理由の行を指す", Factor(t, b, kind, Q(a), Null, Q(unused)));
            await Expect(Check, $"{kind}：管理者で、方法と理由の行の両方がある", Factor(t, b, kind, Q(a), Method, Q(unused)));
            await Expect(Check, $"{kind}：管理者で、方法がない", Factor(t, b, kind, Q(a), Null, Null));
            await Expect(ForeignKey, $"{kind}：別の人の理由の行", Factor(t, b, kind, Null, Null, Q(forA)));
            await Expect(ForeignKey, $"{kind}：別の医療機関の理由の行", Factor(t, b, kind, Null, Null, Q(elsewhere)));
            await Expect(ForeignKey, $"{kind}：ない理由の行", Factor(t, b, kind, Null, Null, Q(Missing)));
        }

        await Expect(null, "解除", Factor(t, b, StaffRegistration.Removed, Q(a), Null, Null));
        await Expect(Check, "解除で、理由の行を指す", Factor(t, b, StaffRegistration.Removed, Null, Null, Q(unused)));
        await Expect(null, "運用者による再登録", Factor(t, b, StaffRegistration.ReEnrolled, Null, Null, Q(forB)));
        await Expect(Unique, "1つの理由の行に、2つ目の鍵", Factor(t, b, StaffRegistration.ReEnrolled, Null, Null, Q(forB)));
        Assert.Equal(4, (await StaffRegistration.SecondFactorChangesAsync(Root, t)).Count);
    }

    // ---- 今ある DB への移行 ----

    /// <summary>実装Cの最後の移行。ここまでの DB に、管理者による2つ目の要素の記録を入れてから最新にする。</summary>
    private const string BeforeOperatorCommands = "20261227062006_StaffRegistration";

    [Fact]
    [Trait("Req", "SA-25")]
    [Trait("Req", "SA-42")]
    public async Task The_migration_keeps_the_keys_issued_by_admins_and_turns_on_the_guards()
    {
        await using var database = new TestDatabase();
        await database.CreateAsync();
        var owner = database.OwnerConnectionString;
        await PlatformModule.MigrateAsync(owner, Ct);
        await TenancyModule.MigrateAsync(owner, Ct);
        var options = new DbContextOptionsBuilder<AccessDbContext>();
        AccessDbContext.Configure(options, owner);
        await using (var db = new AccessDbContext(options.Options)) await db.GetService<IMigrator>().MigrateAsync(BeforeOperatorCommands, cancellationToken: Ct);
        var tenant = (await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-84"), "架空八四医院", Ct)).Value;
        var (admin, doctor) = (Guid.NewGuid(), Guid.NewGuid());
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await ExpectAsync(connection, tenant, null, "移行の前の行", $"""
            INSERT INTO access.user_account (id, tenant_id, login_id, display_name, password_hash, second_factor_secret, credential_status, must_change_password, unfamiliar_failure_count, created_at)
            VALUES ({Q(admin)}, {Q(tenant)}, 'test-admin-01', '試験 管理', 'x', decode(repeat('ab', 20), 'hex'), 'active', false, 0, now()), ({Q(doctor)}, {Q(tenant)}, 'test-doctor-01', '試験 医師', 'x', NULL, 'active', false, 0, now());
            INSERT INTO access.staff (id, tenant_id, user_id, roles, created_at) VALUES (gen_random_uuid(), {Q(tenant)}, {Q(admin)}, ARRAY['admin'], now()), (gen_random_uuid(), {Q(tenant)}, {Q(doctor)}, ARRAY['physician'], now());
            INSERT INTO access.second_factor_change (id, tenant_id, user_id, kind, changed_by, identity_verification_method, changed_at)
            SELECT gen_random_uuid(), {Q(tenant)}, {Q(doctor)}, k, {Q(admin)}, CASE WHEN k <> 'removed' THEN repeat('長', 200) END, now() FROM unnest(ARRAY['enrolled', 're_enrolled', 'removed']) k;
            """);
        await using var check = new NpgsqlConnection(database.AdminConnectionString);
        await check.OpenAsync(Ct);
        const string Old = "SELECT string_agg(concat_ws('|', id, tenant_id, user_id, kind, changed_by, coalesce(identity_verification_method, '-'), changed_at), E'\\n' ORDER BY id) FROM access.second_factor_change";
        var before = await IsolationDb.ScalarAsync(check, Old);

        await AccessModule.MigrateAsync(owner, Ct);

        Assert.Equal(before, await IsolationDb.ScalarAsync(check, Old)); // 今ある記録の中身は変わらない
        Assert.Equal(3L, await IsolationDb.ScalarAsync(check, "SELECT count(*) FROM access.second_factor_change WHERE operator_action_id IS NULL"));
        Assert.Equal(0L, await IsolationDb.ScalarAsync(check, $"SELECT count(*) FROM {Actions}"));
        await ExpectAsync(connection, tenant, null, "管理者による登録", Factor(tenant, doctor, StaffRegistration.Enrolled, Q(admin), "'対面で確認（試験）'", Null));
        await ExpectAsync(connection, tenant, Check, "理由の行のない、運用者による登録", Factor(tenant, doctor, StaffRegistration.Enrolled, Null, Null, Null));
        Assert.Equal(true, await IsolationDb.ScalarAsync(check, $"SELECT bool_and(relrowsecurity AND relforcerowsecurity) FROM pg_class WHERE oid IN ('access.second_factor_change'::regclass, '{Actions}'::regclass)"));
        Assert.Equal(0L, await IsolationDb.ScalarAsync(check, $"SELECT count(*) FROM pg_constraint WHERE conrelid IN ('access.second_factor_change'::regclass, '{Actions}'::regclass) AND NOT convalidated")); // 今ある行を見ずに足した制約がない
        Assert.Equal(0L, await IsolationDb.ScalarAsync(check, "SELECT count(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'access' AND t.tgenabled NOT IN ('O', 'A')"));
    }
}
