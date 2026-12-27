using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.Access;
using Zero.Modules.Platform;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 登録に関わる DB の守り（#84 の実装C。docs/specs/staff-administration.md 5.1・5.2・5.7・5.8、SA-20・25）。実装前の受入テスト。
/// アプリの誤りだけでは、職員のない利用者・未発行なのに入れる利用者・登録した人の分からない登録・本人確認のない鍵の付け替えが残らないことを、DB への直接の書き込みで確かめる。
/// どれも、まず正しい行が通ることを対照にして、1つずつ崩し、拒まれた理由（SQLSTATE）まで見る。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84RegistrationDatabaseTests : Issue84RegistrationTestBase
{
    private const string Check = PostgresErrorCodes.CheckViolation;
    private const string ForeignKey = PostgresErrorCodes.ForeignKeyViolation;
    private const string Unique = PostgresErrorCodes.UniqueViolation;
    private const string NoPrivilege = PostgresErrorCodes.InsufficientPrivilege;

    private static string Q(Guid id) => $"'{id}'";

    /// <summary>利用者の行。資格情報は、あるかないかだけを変える（中身は架空の値）。</summary>
    private static string User(Guid tenant, Guid id, string status = "active", bool password = true, bool factor = true, string? login = null) =>
        $"""
        INSERT INTO access.user_account (id, tenant_id, login_id, display_name, password_hash, second_factor_secret, credential_status, must_change_password, unfamiliar_failure_count, created_at)
        VALUES ({Q(id)}, {Q(tenant)}, '{login ?? "u" + id.ToString("N")[..12]}', '試験 太郎', {(password ? "'x'" : "NULL")}, {(factor ? "decode(repeat('ab', 20), 'hex')" : "NULL")}, '{status}', false, 0, now());
        """;

    private static string Staff(Guid tenant, Guid user, string registeredBy = "NULL", string requestId = "NULL") =>
        $"INSERT INTO access.staff (id, tenant_id, user_id, roles, created_at, registered_by, register_request_id) VALUES (gen_random_uuid(), {Q(tenant)}, {Q(user)}, '{{}}', now(), {registeredBy}, {requestId});";

    /// <summary>1つのトランザクションで順に流し、コミットまで行う。拒まれたら、その SQLSTATE と、コミットのときだったか。</summary>
    private static async Task<(string? SqlState, bool AtCommit)> CommitAsync(NpgsqlConnection connection, Guid tenant, params string[] statements)
    {
        var committing = false;
        try
        {
            await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString());
            foreach (var sql in statements) await IsolationDb.ExecAsync(connection, sql, transaction);
            committing = true;
            await transaction.CommitAsync(Ct);
            return (null, false);
        }
        catch (PostgresException exception)
        {
            return (exception.SqlState, committing);
        }
    }

    // ---- 職員のない利用者（5.7） ----

    [Theory]
    [InlineData("app")]
    [InlineData("owner")]
    [Trait("Req", "SA-20")]
    [Trait("Req", "NFR-007-1")]
    public async Task SA20_a_user_without_a_member_of_staff_cannot_be_committed_through_any_connection(string who)
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var other = await CreateTenantAsync("kakuu-85", "架空八五医院");
        await using var connection = who == "app" ? await new IsolationDb(Root).OpenAppAsync() : await new IsolationDb(Root).OpenOwnerAsync();
        var (alone, together) = (Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal((Check, true), await CommitAsync(connection, tenant.Id, User(tenant.Id, alone))); // 拒むのはコミットのとき
        Assert.Equal((null, false), await CommitAsync(connection, tenant.Id, User(tenant.Id, together), Staff(tenant.Id, together))); // 同じトランザクションで後から職員を入れれば通る
        Assert.Equal(1L, await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", tenant.Id)));

        // 2人のうち1人だけに職員があっても、通らない
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal((Check, true), await CommitAsync(connection, tenant.Id, User(tenant.Id, first), User(tenant.Id, second), Staff(tenant.Id, first)));

        // 別の医療機関の職員では、代わりにならない。この利用者を指す別の医療機関の職員は、そのままでは行単位のセキュリティが、途中で医療機関を切り替えても外部キーが、その場で拒む
        Assert.Equal((NoPrivilege, false), await CommitAsync(connection, tenant.Id, User(tenant.Id, first), Staff(other.Id, first)));
        Assert.Equal((ForeignKey, false), await CommitAsync(connection, tenant.Id, User(tenant.Id, first), $"SELECT set_config('zero.tenant_id', {Q(other.Id)}, true);", Staff(other.Id, first)));

        // 別の医療機関に、職員のある同じIDの利用者がいても同じ。利用者のIDは全体で1つなので、コミットの前に拒まれる
        Assert.Equal((null, false), await CommitAsync(connection, other.Id, User(other.Id, first), Staff(other.Id, first)));
        Assert.Equal((Unique, false), await CommitAsync(connection, tenant.Id, User(tenant.Id, first)));
        Assert.Equal((Check, true), await CommitAsync(connection, tenant.Id, User(tenant.Id, second))); // 別の医療機関に職員がいる状態で、職員のない利用者はやはりコミットで拒まれる
        Assert.Equal(1L, await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", tenant.Id)));
        Assert.Equal(0L, await StaffUsage.ScalarAsync(Root,
            "SELECT count(*) FROM access.user_account u WHERE NOT EXISTS (SELECT 1 FROM access.staff s WHERE s.tenant_id = u.tenant_id AND s.user_id = u.id)"));
    }

    // ---- 資格情報の状態（5.1） ----

    [Fact]
    [Trait("Req", "SA-20")]
    [Trait("Req", "SA-21")]
    public async Task SA21_the_credential_status_and_the_credentials_can_never_contradict_each_other()
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        await using var owner = await new IsolationDb(Root).OpenOwnerAsync();
        foreach (var (status, password, factor, expected) in new (string, bool, bool, string?)[]
                 {
                     ("not_issued", false, false, null), ("not_issued", true, false, null), ("not_issued", false, true, null),
                     ("not_issued", true, true, Check), // そろったのに未発行のまま残らない
                     ("active", true, true, null), ("active", true, false, null), ("active", false, true, Check), ("active", false, false, Check), // 入れる状態にはパスワードがある
                     ("awaiting_reissue", false, false, null), ("awaiting_reissue", true, true, Check),
                     ("issued", true, true, Check),
                 })
        {
            var id = Guid.NewGuid();
            var (actual, _) = await CommitAsync(owner, tenant.Id, User(tenant.Id, id, status, password, factor), Staff(tenant.Id, id));
            Assert.True(expected == actual, $"{status}（パスワード {password}、鍵 {factor}）：{expected ?? "通る"} のはずが {actual ?? "通った"}");
        }
    }

    // ---- 登録した人と、登録の要求の番号（5.2） ----

    [Fact]
    [Trait("Req", "SA-20")]
    [Trait("Req", "SA-22")]
    [Trait("Req", "SA-9")]
    public async Task SA22_a_request_id_is_unique_in_the_clinic_and_always_comes_with_an_admin_of_the_same_clinic()
    {
        var w = await TwoAdminsAsync();
        var other = await TwoAdminsAsync("kakuu-85", "架空八五医院");
        var (admin, foreign) = (await UserIdOf(w.AStaff), await UserIdOf(other.AStaff));
        var requestId = Guid.NewGuid();
        await using var owner = await new IsolationDb(Root).OpenOwnerAsync();

        Task<(string? SqlState, bool)> InsertAsync(Guid tenant, string registeredBy, string request)
        {
            var id = Guid.NewGuid();
            return CommitAsync(owner, tenant, User(tenant, id), Staff(tenant, id, registeredBy, request));
        }

        Assert.Null((await InsertAsync(w.Tenant.Id, "NULL", "NULL")).SqlState); // 運用者が作った人
        Assert.Null((await InsertAsync(w.Tenant.Id, Q(admin), "NULL")).SqlState); // 取り込んだ人（要求の番号は書き出さない）
        Assert.Null((await InsertAsync(w.Tenant.Id, Q(admin), Q(requestId))).SqlState); // API で登録した人
        Assert.Equal(Check, (await InsertAsync(w.Tenant.Id, "NULL", Q(Guid.NewGuid()))).SqlState); // だれが登録したか分からない
        Assert.Equal(Unique, (await InsertAsync(w.Tenant.Id, Q(admin), Q(requestId))).SqlState); // 二重に送ったものが2人にならない
        Assert.Null((await InsertAsync(other.Tenant.Id, Q(foreign), Q(requestId))).SqlState); // 別の医療機関の番号とはぶつからない
        Assert.Equal(ForeignKey, (await InsertAsync(w.Tenant.Id, Q(foreign), Q(Guid.NewGuid()))).SqlState); // 別の医療機関の管理者は指せない
        Assert.Equal(ForeignKey, (await InsertAsync(w.Tenant.Id, Q(Missing), Q(Guid.NewGuid()))).SqlState);
    }

    // ---- 2つ目の要素の変更の記録（5.8） ----

    private static string Change(Guid tenant, Guid user, string kind, string changedBy, string method) =>
        $"INSERT INTO access.second_factor_change (id, tenant_id, user_id, kind, changed_by, identity_verification_method, changed_at) VALUES (gen_random_uuid(), {Q(tenant)}, {Q(user)}, '{kind}', {changedBy}, {method}, now());";

    [Fact]
    [Trait("Req", "SA-25")]
    [Trait("Req", "SA-9")]
    public async Task SA25_the_database_refuses_an_enrolment_without_a_way_of_verification_and_people_of_another_clinic()
    {
        var w = await TwoAdminsAsync();
        var other = await TwoAdminsAsync("kakuu-85", "架空八五医院");
        var (a, b, foreign) = (await UserIdOf(w.AStaff), await UserIdOf(w.BStaff), await UserIdOf(other.AStaff));
        await using var app = await new IsolationDb(Root).OpenAppAsync();

        async Task ExpectAsync(string? expected, string because, string sql)
        {
            var (actual, _) = await CommitAsync(app, w.Tenant.Id, sql);
            Assert.True(expected == actual, $"{because}：{expected ?? "通る"} のはずが {actual ?? "通った"}");
        }

        foreach (var kind in new[] { StaffRegistration.Enrolled, StaffRegistration.ReEnrolled })
        {
            await ExpectAsync(null, kind, Change(w.Tenant.Id, b, kind, Q(a), "'対面で確認（試験）'"));
            await ExpectAsync(Check, $"{kind} で方法がない", Change(w.Tenant.Id, b, kind, Q(a), "NULL"));
            await ExpectAsync(Check, $"{kind} で方法が空白だけ", Change(w.Tenant.Id, b, kind, Q(a), "'  '"));
            await ExpectAsync(Check, $"{kind} で方法が201文字", Change(w.Tenant.Id, b, kind, Q(a), "repeat('長', 201)"));
        }

        await ExpectAsync(null, "解除", Change(w.Tenant.Id, b, StaffRegistration.Removed, Q(a), "NULL"));
        await ExpectAsync(Check, "知らない種類", Change(w.Tenant.Id, b, "replaced", Q(a), "'対面で確認（試験）'"));
        await ExpectAsync(ForeignKey, "別の医療機関の対象", Change(w.Tenant.Id, foreign, StaffRegistration.Removed, Q(a), "NULL"));
        await ExpectAsync(ForeignKey, "別の医療機関の管理者", Change(w.Tenant.Id, b, StaffRegistration.Removed, Q(foreign), "NULL"));
        await ExpectAsync(NoPrivilege, "別の医療機関を名乗る行", Change(other.Tenant.Id, foreign, StaffRegistration.Removed, Q(foreign), "NULL"));
        Assert.Equal(3, (await StaffRegistration.SecondFactorChangesAsync(Root, w.Tenant.Id)).Count);

        // 別の医療機関からは見えず、書き換え・削除はできない
        await using (var own = await IsolationDb.BeginForAsync(app, w.Tenant.Id.ToString())) Assert.Equal(3L, await IsolationDb.ScalarAsync(app, "SELECT count(*) FROM access.second_factor_change", own));
        await using (var theirs = await IsolationDb.BeginForAsync(app, other.Tenant.Id.ToString())) Assert.Equal(0L, await IsolationDb.ScalarAsync(app, "SELECT count(*) FROM access.second_factor_change", theirs));
        await using (var none = await IsolationDb.BeginForAsync(app, null)) Assert.Equal(0L, await IsolationDb.ScalarAsync(app, "SELECT count(*) FROM access.second_factor_change", none));
        foreach (var sql in new[] { "DELETE FROM access.second_factor_change", "UPDATE access.second_factor_change SET tenant_id = tenant_id", "TRUNCATE access.second_factor_change" })
            await ExpectAsync(NoPrivilege, sql, sql);
        Assert.Equal(true, await StaffUsage.ScalarAsync(Root, "SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'access.second_factor_change'::regclass"));
        Assert.Equal(false, await StaffUsage.ScalarAsync(Root,
            "SELECT has_any_column_privilege('zero_app', 'access.second_factor_change', 'UPDATE') OR has_table_privilege('zero_app', 'access.second_factor_change', 'DELETE, TRUNCATE, TRIGGER')"));
        Assert.Contains("access.second_factor_change", DatabaseRoleGuard.AppendOnlyTables); // 起動時の確かめにも載る
        Assert.Equal(3, (await StaffRegistration.SecondFactorChangesAsync(Root, w.Tenant.Id)).Count);
    }

    // ---- 今ある DB への移行 ----

    /// <summary>実装Bの最後の移行。ここまでの DB に、今の API で作れる人を入れてから最新にする。</summary>
    private const string BeforeRegistration = "20261226211703_StaffChangeApproval";

    [Fact]
    [Trait("Req", "SA-20")]
    [Trait("Req", "SA-21")]
    public async Task The_migration_keeps_every_existing_person_and_turns_on_the_guards()
    {
        await using var database = new TestDatabase();
        await database.CreateAsync();
        var owner = database.OwnerConnectionString;
        await PlatformModule.MigrateAsync(owner, Ct);
        await TenancyModule.MigrateAsync(owner, Ct);
        var options = new DbContextOptionsBuilder<AccessDbContext>();
        AccessDbContext.Configure(options, owner);
        await using (var db = new AccessDbContext(options.Options)) await db.GetService<IMigrator>().MigrateAsync(BeforeRegistration, cancellationToken: Ct);
        var tenant = (await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-84"), "架空八四医院", Ct)).Value;
        var (working, imported, orphan) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        const string OldStaff = "INSERT INTO access.staff (id, tenant_id, user_id, roles, created_at) VALUES (gen_random_uuid(), '{0}', '{1}', '{{admin}}', now());";
        static string Old(string format, params object[] values) => string.Format(System.Globalization.CultureInfo.InvariantCulture, format, values);
        Assert.Null((await CommitAsync(connection, tenant,
            User(tenant, working), Old(OldStaff, tenant, working),
            User(tenant, imported, "awaiting_reissue", password: false, factor: false), Old(OldStaff, tenant, imported))).SqlState);

        await AccessModule.MigrateAsync(owner, Ct);

        await using var check = new NpgsqlConnection(database.AdminConnectionString);
        await check.OpenAsync(Ct);
        async Task<string> StatusAsync(Guid user) => (string)(await IsolationDb.ScalarAsync(check,
            "SELECT concat_ws('|', u.credential_status, u.password_hash IS NOT NULL, coalesce(s.registered_by::text, '-'), coalesce(s.register_request_id::text, '-')) FROM access.user_account u JOIN access.staff s ON s.user_id = u.id WHERE u.id = @u",
            null, ("u", user)))!;
        Assert.Equal("active|t|-|-", await StatusAsync(working)); // 前からいる人は、入れるまま。だれが登録したかは分からない
        Assert.Equal("awaiting_reissue|f|-|-", await StatusAsync(imported));
        Assert.Equal((Check, true), await CommitAsync(connection, tenant, User(tenant, orphan)));
        Assert.Equal(true, await IsolationDb.ScalarAsync(check,
            "SELECT bool_and(relrowsecurity AND relforcerowsecurity) FROM pg_class WHERE oid IN ('access.user_account'::regclass, 'access.staff'::regclass, 'access.second_factor_change'::regclass)"));
    }
}
