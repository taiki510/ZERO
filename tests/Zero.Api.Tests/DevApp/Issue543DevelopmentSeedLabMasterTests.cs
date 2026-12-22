using Microsoft.Extensions.Configuration;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.DevApp;

/// <summary>
/// #543（billing-medical-data.md 12.4・12.13.2）：開発の種まき（--seed-dev-data）が、請求用コードを持つ検査マスタの版 2026.12.2 を今の版にする。
/// 2026.12.1（請求用コードなし）が今の版のままだと、開発のアプリで出した当日の検査の指示がすべて請求用コードのない行を指し、
/// その受付の中途データが 409 lab-claim-code-missing で止まって、12.13.2 の CASE-01 の通しができない（PR #939 のコードレビュー M1。開発担当が書いた）。
/// </summary>
[Trait("Issue", "543")]
public sealed class Issue543DevelopmentSeedLabMasterTests : AuthTestBase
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
    [Trait("Req", "CASE-01-R9")]
    public async Task The_seed_makes_lab_master_2026_12_2_current_and_every_current_lab_test_has_a_claim_code()
    {
        _ = NewBrowser(); // アプリを起動する（移行は当て済み）

        Assert.Equal(0, await RunSeedAsync());

        Assert.Equal("2026.12.2", (string?)await ScalarAsync("""
            SELECT r.version
            FROM orders.master_current c JOIN orders.master_release r ON r.id = c.release_id
            JOIN tenancy.tenant t ON t.id = c.tenant_id
            WHERE t.code = 'kakuu-dev' AND c.kind = 'lab'
            """));
        Assert.Equal("12:0", (string?)await ScalarAsync("""
            SELECT count(*) || ':' || count(*) FILTER (WHERE l.claim_code IS NULL)
            FROM orders.lab_test l JOIN orders.master_current c ON c.tenant_id = l.tenant_id AND c.release_id = l.release_id AND c.kind = 'lab'
            JOIN tenancy.tenant t ON t.id = c.tenant_id
            WHERE t.code = 'kakuu-dev'
            """));

        Assert.Equal(0, await RunSeedAsync()); // 2回目の種まきも同じ版のまま（同じ中身の読み込み直しは何もしない）
        Assert.Equal("2026.12.2", (string?)await ScalarAsync("""
            SELECT r.version FROM orders.master_current c JOIN orders.master_release r ON r.id = c.release_id WHERE c.kind = 'lab'
            """));
    }
}
