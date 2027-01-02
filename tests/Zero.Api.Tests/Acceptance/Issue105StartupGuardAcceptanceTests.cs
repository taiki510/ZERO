namespace Zero.Api.Tests.Acceptance;

/// <summary>
/// Issue #105 の受入条件を、実装とは独立に固定する試験（リスクA）。docs/specs/db-roles.md 7節・8節と ADR-0013「アプリの起動時の確かめ」、
/// docs/specs/tenant-isolation.md 3.2節だけを根拠にする。アプリを起動して、止まるか止まらないかを見る。
/// 並行してよいもの（DB単位の変更だけ）。サーバー全体に効くものは Issue105ServerWideAcceptanceTests にある。
/// </summary>
public sealed class Issue105StartupGuardAcceptanceTests : IAsyncLifetime
{
    // xUnit は試験ごとにこのクラスを作り直す。試験ごとに専用の使い捨てDBを持たせ、崩した状態が他の試験に残らないようにする。
    private readonly MigratedDatabase fixture = new();

    public ValueTask InitializeAsync() => fixture.InitializeAsync();

    public ValueTask DisposeAsync() => fixture.DisposeAsync();

    /// <summary>止まったことに加えて、当たった条件が文言（内側の例外を含む）に出ていることを確かめる。</summary>
    private static void AssertStops(Exception? failure, string condition)
    {
        Assert.NotNull(failure);
        var messages = new List<string>();
        for (var e = failure; e is not null; e = e.InnerException)
        {
            messages.Add(e.Message);
        }
        Assert.Contains(condition, string.Join(" / ", messages), StringComparison.Ordinal);
    }

    // ---- 受入条件1：確かめの5（所有） ----

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-1")]
    [InlineData("ALTER TABLE platform.instance OWNER TO zero_app")]
    [InlineData("ALTER SCHEMA platform OWNER TO zero_app")]
    [InlineData("ALTER TABLE platform.instance OWNER TO zero_app_login")]
    public async Task AC1_startup_stops_when_the_app_role_owns_a_table_or_schema_condition5(string sql)
    {
        await fixture.AsAdminAsync(sql);
        try
        {
            AssertStops(fixture.StartAsApp(), "5：");
        }
        finally
        {
            // スキーマの所有者を zero_app にすると、zero_app への USAGE の付与は所有者の権限にまとめられ、所有者を戻したときに消える。
            // 起動時の確かめは platform の表（環境の記録。#1643）も見るので、移行が与えた USAGE まで元に戻す。
            await fixture.AsAdminAsync("ALTER SCHEMA platform OWNER TO zero_owner; ALTER TABLE platform.instance OWNER TO zero_owner; GRANT USAGE ON SCHEMA platform TO zero_app");
        }
        Assert.Null(fixture.StartAsApp()); // 戻せば起動できる
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-1")]
    public async Task AC1_startup_stops_when_the_app_role_owns_a_function_condition5()
    {
        await fixture.AsOwnerAsync("CREATE FUNCTION platform.probe_fn() RETURNS int LANGUAGE sql AS 'SELECT 1'; REVOKE ALL ON FUNCTION platform.probe_fn() FROM PUBLIC");
        await fixture.AsAdminAsync("ALTER FUNCTION platform.probe_fn() OWNER TO zero_app");
        try
        {
            AssertStops(fixture.StartAsApp(), "5：");
        }
        finally
        {
            await fixture.AsAdminAsync("DROP FUNCTION platform.probe_fn()");
        }
        Assert.Null(fixture.StartAsApp());
    }

    // ---- 受入条件1：確かめの6（直接の付与。表の性格によらない禁止） ----

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-1")]
    [InlineData("GRANT TRUNCATE ON platform.instance TO zero_app", "REVOKE TRUNCATE ON platform.instance FROM zero_app")]
    [InlineData("GRANT REFERENCES ON platform.instance TO zero_app", "REVOKE REFERENCES ON platform.instance FROM zero_app")]
    [InlineData("GRANT TRIGGER ON platform.instance TO zero_app", "REVOKE TRIGGER ON platform.instance FROM zero_app")]
    [InlineData("GRANT MAINTAIN ON platform.instance TO zero_app", "REVOKE MAINTAIN ON platform.instance FROM zero_app")]
    [InlineData("GRANT CREATE ON SCHEMA platform TO zero_app", "REVOKE CREATE ON SCHEMA platform FROM zero_app")]
    [InlineData("GRANT SELECT ON platform.instance TO PUBLIC", "REVOKE SELECT ON platform.instance FROM PUBLIC")]
    [InlineData("GRANT SELECT ON platform.instance TO zero_app_login", "REVOKE SELECT ON platform.instance FROM zero_app_login")]
    [InlineData("GRANT CREATE ON SCHEMA public TO PUBLIC", "REVOKE CREATE ON SCHEMA public FROM PUBLIC")]
    [InlineData("GRANT CREATE ON DATABASE CURRENT_DATABASE TO zero_app_login", "REVOKE CREATE ON DATABASE CURRENT_DATABASE FROM zero_app_login")]
    public async Task AC1_startup_stops_on_a_direct_grant_condition6(string grant, string revoke)
    {
        await fixture.AsAdminAsync(Expand(grant));
        try
        {
            AssertStops(fixture.StartAsApp(), "6：");
        }
        finally
        {
            await fixture.AsAdminAsync(Expand(revoke));
        }
        Assert.Null(fixture.StartAsApp());
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-1")]
    public async Task AC1_startup_stops_on_a_column_level_grant_condition6()
    {
        await fixture.AsAdminAsync("GRANT UPDATE (id) ON platform.instance TO zero_app");
        try
        {
            AssertStops(fixture.StartAsApp(), "6：");
        }
        finally
        {
            await fixture.AsAdminAsync("REVOKE UPDATE (id) ON platform.instance FROM zero_app");
        }
        Assert.Null(fixture.StartAsApp());
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-1")]
    [InlineData("USAGE")]
    [InlineData("SELECT")]
    [InlineData("UPDATE")]
    public async Task AC1_startup_stops_on_any_sequence_privilege_condition6(string privilege)
    {
        await fixture.AsOwnerAsync("CREATE SEQUENCE platform.probe_seq");
        try
        {
            await fixture.AsOwnerAsync($"GRANT {privilege} ON SEQUENCE platform.probe_seq TO zero_app");
            AssertStops(fixture.StartAsApp(), "6：");
        }
        finally
        {
            await fixture.AsOwnerAsync("DROP SEQUENCE platform.probe_seq");
        }
        Assert.Null(fixture.StartAsApp());
    }

    /// <summary>
    /// 設計メモ 7節の決定：表ごとの SELECT・INSERT・UPDATE・DELETE は起動時には照らさない。運用者が足しても止まらない。
    /// 6を広げすぎて、この付与まで止めてしまわないことを確かめる。
    /// </summary>
    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-1")]
    public async Task AC1_startup_does_not_stop_on_table_level_select_insert_update_delete_to_the_app_role()
    {
        await fixture.AsOwnerAsync("CREATE TABLE platform.probe_rw (id int)");
        try
        {
            await fixture.AsOwnerAsync("GRANT SELECT, INSERT, UPDATE, DELETE ON platform.probe_rw TO zero_app");
            Assert.Null(fixture.StartAsApp());
        }
        finally
        {
            await fixture.AsOwnerAsync("DROP TABLE platform.probe_rw");
        }
    }

    // ---- 受入条件3：zero.tenant_id の既定値（DB単位の経路） ----

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-3")]
    [InlineData("a0000000-0000-4000-8000-00000000000a")] // 架空の医療機関
    [InlineData("not-a-guid")]
    [InlineData("0")]
    public async Task AC3_startup_stops_when_alter_database_sets_a_tenant_default(string value)
    {
        await fixture.AsAdminAsync(Expand($"ALTER DATABASE CURRENT_DATABASE SET zero.tenant_id = '{value}'"));
        try
        {
            AssertStops(fixture.StartAsApp(), "医療機関の設定：");
        }
        finally
        {
            await fixture.AsAdminAsync(Expand("ALTER DATABASE CURRENT_DATABASE RESET zero.tenant_id"));
        }
        Assert.Null(fixture.StartAsApp());
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-3")]
    public async Task AC3_startup_accepts_an_empty_tenant_default()
    {
        await fixture.AsAdminAsync(Expand("ALTER DATABASE CURRENT_DATABASE SET zero.tenant_id = ''"));
        try
        {
            Assert.Null(fixture.StartAsApp()); // NULL か空なら通る
        }
        finally
        {
            await fixture.AsAdminAsync(Expand("ALTER DATABASE CURRENT_DATABASE RESET zero.tenant_id"));
        }
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-3")]
    [InlineData(";Options=-c zero.tenant_id=a0000000-0000-4000-8000-00000000000a")]
    [InlineData(";Options=-c ZERO.TENANT_ID=a0000000-0000-4000-8000-00000000000a")]
    [InlineData(";Options='-c statement_timeout=5000 -c zero.tenant_id=a0000000-0000-4000-8000-00000000000a'")]
    public void AC3_startup_stops_when_the_connection_string_options_set_a_tenant_default(string suffix)
    {
        AssertStops(fixture.StartAsApp(fixture.Db.ConnectionString + suffix), "Options で医療機関の設定");
    }

    // ---- 受入条件4：No Reset On Close・Multiplexing（起動まで通した形） ----

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-4")]
    [InlineData(";No Reset On Close=true")]
    [InlineData(";Multiplexing=true")]
    public void AC4_startup_stops_when_the_connection_string_disables_reset_or_multiplexes(string suffix)
    {
        AssertStops(fixture.StartAsApp(fixture.Db.ConnectionString + suffix), suffix.Contains("Multiplexing", StringComparison.Ordinal) ? "Multiplexing は使えません" : "後始末を止める設定");
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-4")]
    public void AC4_startup_accepts_an_unrelated_option()
    {
        Assert.Null(fixture.StartAsApp(fixture.Db.ConnectionString + ";Options=-c statement_timeout=5000"));
    }

    private string Expand(string sql) =>
        sql.Replace("CURRENT_DATABASE", $"\"{new Npgsql.NpgsqlConnectionStringBuilder(fixture.Db.AdminConnectionString).Database}\"", StringComparison.Ordinal);
}
