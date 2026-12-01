using Zero.Api;

namespace Zero.Api.Tests.Acceptance;

/// <summary>
/// Issue #105 の受入条件のうち、サーバー全体・プロセス全体に効く変更を加えるもの。並行させない集まり（ServerWideChanges）に入れ、
/// 終わったら --bootstrap-db と同じ処理でロールを元に戻す（docs/specs/db-roles.md 6.2節）。
/// </summary>
[Collection("ServerWideChanges")]
public sealed class Issue105ServerWideAcceptanceTests(MigratedDatabase fixture) : IClassFixture<MigratedDatabase>
{
    private async Task RestoreRolesAsync()
    {
        await DatabaseBootstrapper.EnsureRolesAsync(
            fixture.Db.AdminConnectionString,
            new DatabaseBootstrapper.Passwords(TestDatabase.OwnerPassword, TestDatabase.AppPassword),
            CancellationToken.None);
        Npgsql.NpgsqlConnection.ClearAllPools();
    }

    // ---- 受入条件2：条件3（SET ROLE できる役割）と条件2の余分な所属 ----

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-2")]
    public async Task AC2_startup_stops_when_the_app_login_can_set_role_to_zero_app_condition3()
    {
        try
        {
            await fixture.AsAdminAsync("REVOKE zero_app FROM zero_app_login; GRANT zero_app TO zero_app_login WITH INHERIT TRUE, SET TRUE");
            Assert.NotNull(fixture.StartAsApp());
        }
        finally
        {
            await RestoreRolesAsync();
        }
        Assert.Null(fixture.StartAsApp());
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-2")]
    [InlineData("pg_write_all_data")]
    [InlineData("pg_read_all_data")]
    [InlineData("pg_monitor")]
    public async Task AC2_startup_stops_when_the_app_login_has_an_extra_membership_condition2(string role)
    {
        try
        {
            await fixture.AsAdminAsync($"GRANT {role} TO zero_app_login");
            Assert.NotNull(fixture.StartAsApp());
        }
        finally
        {
            await RestoreRolesAsync();
        }
        Assert.Null(fixture.StartAsApp());
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-2")]
    public async Task AC2_startup_stops_when_zero_app_itself_has_an_extra_membership_condition2()
    {
        try
        {
            await fixture.AsAdminAsync("GRANT pg_write_all_data TO zero_app");
            Assert.NotNull(fixture.StartAsApp());
        }
        finally
        {
            await RestoreRolesAsync();
        }
        Assert.Null(fixture.StartAsApp());
    }

    // ---- 受入条件3：zero.tenant_id の既定値（サーバー全体・プロセス全体の経路） ----

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-3")]
    public async Task AC3_startup_stops_when_alter_role_sets_a_tenant_default()
    {
        try
        {
            await fixture.AsAdminAsync("ALTER ROLE zero_app_login SET zero.tenant_id = 'a0000000-0000-4000-8000-00000000000a'");
            Assert.NotNull(fixture.StartAsApp());
        }
        finally
        {
            await fixture.AsAdminAsync("ALTER ROLE zero_app_login RESET zero.tenant_id");
            Npgsql.NpgsqlConnection.ClearAllPools();
        }
        Assert.Null(fixture.StartAsApp());
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-3")]
    public void AC3_startup_stops_when_the_environment_variable_pgoptions_sets_a_tenant_default()
    {
        var before = Environment.GetEnvironmentVariable("PGOPTIONS");
        try
        {
            Environment.SetEnvironmentVariable("PGOPTIONS", "-c zero.tenant_id=a0000000-0000-4000-8000-00000000000a");
            Assert.NotNull(fixture.StartAsApp());
        }
        finally
        {
            Environment.SetEnvironmentVariable("PGOPTIONS", before);
            Npgsql.NpgsqlConnection.ClearAllPools();
        }
        Assert.Null(fixture.StartAsApp());
    }
}
