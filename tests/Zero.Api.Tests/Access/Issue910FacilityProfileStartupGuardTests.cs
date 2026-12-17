using Microsoft.Extensions.Configuration;
using Npgsql;
using static Zero.Api.Tests.TenantIsolation.IsolationDb;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 医療機関の届け出た情報の表を、起動時の確かめ（DatabaseRoleGuard の7。追記だけの表に zero_app が UPDATE・DELETE などを持てば起動しない）に載せる（#910、
/// 設計メモ docs/specs/prescription-slips.md の 5.1。コードレビューの P2）。TenantIsolation/DatabaseRoleGuardConditionTests と同じ形で、
/// 使い捨ての DB を移行し、正しい状態で通ることを確かめてから1か所だけ崩す。実装前の受入テスト（qa が実装より先に書いた）。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "910")]
public sealed class Issue910FacilityProfileStartupGuardTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<TestDatabase> MigratedDatabaseAsync()
    {
        var db = new TestDatabase();
        await db.CreateAsync();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = db.OwnerConnectionString })
            .Build();
        await DatabaseMigrator.MigrateAllAsync(configuration, Ct);
        await DatabaseRoleGuard.EnsureSafeAsync(db.ConnectionString, Ct);
        return db;
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("Req", "REQ-511")]
    [InlineData("GRANT UPDATE ON access.facility_profile_version TO zero_app", "table access.facility_profile_version：zero_app に UPDATE")]
    [InlineData("GRANT DELETE ON access.facility_profile_version TO zero_app", "table access.facility_profile_version：zero_app に DELETE")]
    [InlineData("GRANT UPDATE (name) ON access.facility_profile_version TO zero_app", "table access.facility_profile_version：zero_app に UPDATE")] // 列単位の付与も
    [InlineData("GRANT TRUNCATE ON access.facility_profile_version TO zero_app", "table access.facility_profile_version：zero_app に TRUNCATE")]
    public async Task PS27_startup_stops_when_zero_app_can_rewrite_the_facility_profile_versions_condition7(string breakIt, string named)
    {
        await using var db = await MigratedDatabaseAsync();
        await using (var admin = new NpgsqlConnection(db.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await ExecAsync(admin, breakIt);
        }

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRoleGuard.EnsureSafeAsync(db.ConnectionString, Ct));
        Assert.Contains("7：", ex.Message, StringComparison.Ordinal); // 当たった条件の番号まで照らす（lessons の試験の節）
        Assert.Contains(named, ex.Message, StringComparison.Ordinal);
    }
}
