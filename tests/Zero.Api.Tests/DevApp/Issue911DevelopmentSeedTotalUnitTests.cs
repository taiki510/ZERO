using Microsoft.Extensions.Configuration;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.DevApp;

/// <summary>
/// 3.4 の申し送り（臨床安全の R9。#911、M3-12b の受入条件）：2026.12.4 の単位の一覧を配布物に入れ、起動時に読み込む。実装より先に qa が書いた。実装前なので Status=Pending。
/// 今、マスタを医療機関に読み込む起動の道は開発の種まき（--seed-dev-data。DevelopmentSeed → OrdersModule.SeedDevelopmentMastersAsync）だけで、
/// 本物のマスタの読み込みのコマンドは M4 の前（prescriptions.md 3.2・OQ-09）。そこで、種まきの後に、医療機関の今の医薬品の版が 2026.12.4 で、
/// 架空インスリン注に投与総量の単位（キット）があること（＝注射の処方を確定できる状態）を確かめる。
/// 推測した点：種まきは 2026.12.4 を医薬品・用法の今の版にする（今の種まきが 2026.12.2 を今の版にしているのと同じ形）。
/// 読み込まれていないときの応答（「マスタの更新が要る」と見分けられる）は Orders/Issue911TotalQuantityAcceptanceTests の PS16_R9 の試験。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "911")]
public sealed class Issue911DevelopmentSeedTotalUnitTests : AuthTestBase
{
    private static readonly string[] Seed = [DevelopmentSeed.Command];

    private Task<int?> RunSeedAsync() =>
        OperatorCommands.TryRunAsync(Seed,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = Root.Database.OwnerConnectionString }).Build(),
            TestHostEnvironment.Testing, TextReader.Null, TextWriter.Null, Ct);

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(sql, admin);
        return await command.ExecuteScalarAsync(Ct);
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task R9_the_seed_loads_2026_12_4_as_the_current_drug_and_usage_release_so_the_fictional_insulins_have_kits()
    {
        _ = NewBrowser(); // 起動して移行を当てる

        Assert.Equal(0, await RunSeedAsync());

        Assert.Equal("drug:2026.12.4,usage:2026.12.4", (string?)await ScalarAsync("""
            SELECT string_agg(c.kind || ':' || r.version, ',' ORDER BY c.kind)
            FROM orders.master_current c JOIN orders.master_release r ON r.id = c.release_id
            JOIN tenancy.tenant t ON t.id = c.tenant_id
            WHERE t.code = 'kakuu-dev' AND c.kind IN ('drug', 'usage')
            """));
        Assert.Equal("ZX0101:kit:0,ZXI001:kit:0", (string?)await ScalarAsync("""
            SELECT string_agg(u.drug_code || ':' || u.unit_code || ':' || u.decimals, ',' ORDER BY u.drug_code)
            FROM orders.drug_total_unit u JOIN orders.master_current c ON c.tenant_id = u.tenant_id AND c.release_id = u.release_id AND c.kind = 'drug'
            WHERE u.drug_code IN ('ZX0101', 'ZXI001')
            """));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    public async Task R9_running_the_seed_again_keeps_2026_12_4_current_and_adds_no_releases()
    {
        _ = NewBrowser();
        Assert.Equal(0, await RunSeedAsync());
        var releases = (long)(await ScalarAsync("SELECT count(*) FROM orders.master_release"))!;

        Assert.Equal(0, await RunSeedAsync());

        Assert.Equal(releases, (long)(await ScalarAsync("SELECT count(*) FROM orders.master_release"))!);
        Assert.Equal("2026.12.4", (string?)await ScalarAsync("""
            SELECT r.version FROM orders.master_current c JOIN orders.master_release r ON r.id = c.release_id WHERE c.kind = 'drug'
            """));
    }
}
