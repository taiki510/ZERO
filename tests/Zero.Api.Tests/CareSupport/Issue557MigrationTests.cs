using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.CareSupport.Core;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.CareSupport;
using Zero.Modules.Platform;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// #557 の移行（EnrollmentConfirmationAndPrimaryStaffHistory）を、登録と確かめの行の入った DB に当てる（docs/specs/care-enrollment.md 8節。実装者の試験）。
/// 前からある登録は、確かめの ID・履歴がないまま残る（後から埋めない）。守りのトリガーは作り直した後も効いている。
/// スキーマを途中の版で止めて行を入れるので、この試験だけの使い捨ての DB を使う（Issue540MigrationTests と同じ形）。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "557")]
public sealed class Issue557MigrationTests
{
    private const string Before = "20261223122530_MissedLabFollowUp";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "EN-15")]
    public async Task The_migration_keeps_enrollments_and_lookups_from_before_and_the_guards_still_work()
    {
        await using var database = new TestDatabase();
        await database.CreateAsync();
        var owner = database.OwnerConnectionString;
        await PlatformModule.MigrateAsync(owner, Ct);
        await AuditModule.MigrateAsync(owner, Ct);
        await TenancyModule.MigrateAsync(owner, Ct);
        await AccessModule.MigrateAsync(owner, Ct);
        var options = new DbContextOptionsBuilder<CareSupportDbContext>();
        CareSupportDbContext.Configure(options, owner);
        await using (var db = new CareSupportDbContext(options.Options))
        {
            await db.GetService<IMigrator>().MigrateAsync(Before, cancellationToken: Ct);
        }

        var tenant = await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-01"), "架空第一クリニック", Ct);
        var (enrollment, lookup, staff) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        async Task<object?> RunAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var transaction = await TenantIsolation.IsolationDb.BeginForAsync(connection, tenant.Value.ToString());
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            foreach (var (name, value) in new (string, Guid)[] { ("t", tenant.Value), ("e", enrollment), ("l", lookup), ("s", staff) })
            {
                command.Parameters.AddWithValue(name, value);
            }

            var result = await command.ExecuteScalarAsync(Ct);
            await transaction.CommitAsync(Ct);
            return result;
        }

        await RunAsync("""
            INSERT INTO care.source_patient_lookup (id, tenant_id, patient_key_system, patient_key_value, looked_up_by, looked_up_at, result)
            VALUES (@l, @t, 'https://example.invalid/sid/p', '11', @s, now() - interval '1 day', 'readable');
            INSERT INTO care.enrollment (id, tenant_id, patient_key_system, patient_key_value, program, status, primary_staff_id, started_at, started_by, version, identity_birth_date)
            VALUES (@e, @t, 'https://example.invalid/sid/p', '11', 'diabetes', 'active', @s, now() - interval '1 day', @s, 1, DATE '1980-01-01');
            """);

        await CareSupportModule.MigrateAsync(owner, Ct);

        Assert.Equal(1L, await RunAsync("SELECT count(*) FROM care.enrollment WHERE id = @e AND confirmed_lookup_id IS NULL AND primary_staff_id = @s AND version = 1"));
        Assert.Equal(1L, await RunAsync("""
            SELECT count(*) FROM care.source_patient_lookup
            WHERE id = @l AND same_kana_count IS NULL AND same_birth_date_count IS NULL AND same_kana_and_birth_date_count IS NULL
            """));
        Assert.Equal(0L, await RunAsync("SELECT count(*) FROM care.enrollment_primary_staff_change"));

        // 前からある登録に、後から確かめを付けることも、本人の照らしの値を書き換えることもできない（拒まれた理由まで照らす。所有者の接続で、CHECK を満たす値）
        foreach (var sql in new[]
                 {
                     "UPDATE care.enrollment SET confirmed_lookup_id = @l WHERE id = @e",
                     "UPDATE care.enrollment SET identity_birth_date = DATE '1981-01-01' WHERE id = @e",
                 })
        {
            Assert.Equal("ZC004", (await Assert.ThrowsAsync<PostgresException>(() => RunAsync(sql))).SqlState);
        }

        // 対照：主担当と版は変えられる
        await RunAsync("UPDATE care.enrollment SET primary_staff_id = NULL, version = 2 WHERE id = @e");
        Assert.Equal(true, await RunAsync("""
            SELECT bool_and(relforcerowsecurity) FROM pg_class
            WHERE oid IN ('care.enrollment'::regclass, 'care.source_patient_lookup'::regclass, 'care.enrollment_primary_staff_change'::regclass)
            """));
    }
}

/// <summary>似た患者の数の読み方（docs/specs/care-enrollment.md 4節・6.1。実装者の試験）。</summary>
[Trait("Issue", "557")]
public sealed class Issue557SimilarPatientRulesTests
{
    [Theory]
    [Trait("Req", "EN-7")]
    [Trait("Hazard", "HZ-215")]
    [InlineData(null, null)]
    [InlineData(0, null)] // 本人すら数えられていないので、「いない」にしない
    [InlineData(1, 0)]
    [InlineData(3, 2)]
    public void EN7_the_count_excludes_the_patient_himself_and_a_count_of_zero_means_not_counted(int? counted, int? expected) =>
        Assert.Equal(expected, SimilarPatientRules.ExcludingSelf(counted));

    [Theory]
    [Trait("Req", "EN-9")]
    [Trait("Hazard", "HZ-215")]
    [InlineData(0, 0, 0, false)]
    [InlineData(1, 0, 0, true)]
    [InlineData(0, 1, 0, true)]
    [InlineData(0, 0, 1, true)]
    [InlineData(null, 0, 0, true)]
    [InlineData(0, null, 0, true)]
    [InlineData(0, 0, null, true)]
    public void EN9_any_similar_patient_or_unknown_count_needs_the_acknowledgement(int? kana, int? birth, int? both, bool expected) =>
        Assert.Equal(expected, SimilarPatientRules.NeedsAcknowledgement(kana, birth, both));
}
