using Zero.Api.Tests.Audit;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Access;

/// <summary>運用者のコマンド --verify-audit-chains（全医療機関の監査の連鎖を、読むだけで確かめる。docs/specs/db-backup-restore.md 4・7節の C7 の道具、13節の分1a。#1643）。</summary>
public sealed class Issue1643AuditChainsCommandTests : AuditTestBase
{
    [Theory]
    [InlineData("nothing", false)]
    [InlineData("audit", false)]
    [InlineData("auth", false)]
    [InlineData("audit", true)]
    [InlineData("tail", false)]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task Verifying_every_clinics_audit_and_auth_chains_fails_when_one_row_was_changed_names_the_clinic_and_writes_nothing(string broken, bool deactivated)
    {
        var sound = await CreateTenantAsync("kakuu-43", "架空四三医院");
        var suspect = await CreateTenantAsync("kakuu-44", "架空四四医院");
        foreach (var tenant in new[] { sound, suspect })
        {
            await SeedChainAsync(tenant, "auth", [Sample(11, "login.succeeded", outcome: "succeeded"), Sample(12, "login.failed", outcome: "failed")]);
            await ForgeAsync("UPDATE audit.audit_entry SET entry_id = gen_random_uuid() WHERE tenant_id = @t", tenant); // 部品の ID は連鎖をまたいで重なるので振り直す（連鎖の計算には入らない）
            var audit = await SeedChainAsync(tenant, "audit", FiveVariedEntries());
            await SeedCheckpointAsync(tenant, "audit", audit[^1]);
        }

        if (deactivated)
        {
            var (off, says) = await StaffOperator.RunAsync(Root, "", "--deactivate-tenant", suspect.Code);
            Assert.True(off == 0, says);
        }

        await ForgeAsync(broken switch
        {
            "nothing" => "SELECT 1",
            "tail" => "DELETE FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND chain_seq = 5",
            _ => $"UPDATE audit.audit_entry SET occurred_at = occurred_at + interval '1 minute' WHERE tenant_id = @t AND chain_kind = '{broken}' AND chain_seq = 2",
        }, suspect);
        var before = await ShapeAsync();

        var (exit, output) = await StaffOperator.RunAsync(Root, "", RecoveryOperator.VerifyChains);

        Assert.Equal(broken == "nothing", exit == 0);
        if (broken != "nothing") Assert.Contains(suspect.Code, output, StringComparison.Ordinal);
        Assert.Equal(before, await ShapeAsync()); // 結果も控えも書かない
        foreach (var patient in new[] { PatientP1, PatientP2, PatientP3 }) Assert.DoesNotContain(patient.ToString(), output, StringComparison.OrdinalIgnoreCase);
    }

    private Task<string?> ShapeAsync() => ScalarAdminAsync<string>(
        "SELECT (SELECT md5(string_agg(to_jsonb(e)::text, '|' ORDER BY tenant_id, chain_kind, chain_seq)) FROM audit.audit_entry e) || '/' || (SELECT count(*) FROM audit.chain_checkpoint)");

    /// <summary>追記だけの守りを越えて、DB を直接書き換えた場面。</summary>
    private async Task ForgeAsync(string sql, TestTenant tenant)
    {
        await using var connection = await OpenAdminAsync();
        await TenantIsolation.IsolationDb.ExecAsync(connection, "SET session_replication_role = replica");
        await TenantIsolation.IsolationDb.ExecAsync(connection, sql, null, ("t", tenant.Id));
        await TenantIsolation.IsolationDb.ExecAsync(connection, "SET session_replication_role = DEFAULT");
    }
}
