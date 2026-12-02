namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 表の性格ごとの禁止の規則と、性格を持つ表の名前（ADR-0013「試験の形」、docs/specs/db-roles.md 6.2節「性格ごとの禁止」）。
/// 関門のファイルにする（scripts/protected-paths.regex に載せるのは T-02c）。権限の一覧 <see cref="DatabasePrivilegeManifest"/> と分けてあるのは、
/// 同じPRで表の性格を「その他」に書き換えて禁止の権限を足すと、1つのファイルなら両方の試験が通ってしまうため。
/// このファイルを変えるのは、性格（監査ログ・確定版・保存期間あり）を持つ表を足すときと、規則を変えるときだけ。ふつうの表の追加では変えない。
/// </summary>
internal static class DatabasePrivilegeRules
{
    /// <summary>
    /// 性格を持つ表（キーは schema.table、値は "audit"・"finalized"・"retention" の部分集合）。性格のない「その他」の表は載せない。
    /// 一覧 <see cref="DatabasePrivilegeManifest.Tables"/> の性格は、この写しで、食い違えば試験が落ちる。
    /// 監査ログの表は #86（docs/specs/audit-integrity-chain.md 3.1・3.3・12節）。追記だけ（NFR-017 の1）。
    /// "audit" の表は、起動時の確かめの一覧 <see cref="Zero.Modules.Audit.AuditModule.AppendOnlyTables"/> にも載っていること
    /// （<see cref="DatabasePrivilegeRulesGateTests"/> が確かめる）。
    /// </summary>
    internal static IReadOnlyDictionary<string, string[]> Characters { get; } =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["audit.audit_entry"] = ["audit"],
            ["audit.chain_checkpoint"] = ["audit"],
            ["audit.setting_change"] = ["audit"],
        };

    /// <summary>どの表（ビューなどを含む）にも、zero_app・zero_app_login・PUBLIC へ与えない権限。</summary>
    internal static readonly string[] ForbiddenOnEveryTable = ["TRUNCATE", "REFERENCES", "TRIGGER", "MAINTAIN"];

    // 性格ごとに、上の「どの表にも与えない権限」に重ねて与えない権限。複数の性格があれば重ねる。

    /// <summary>監査ログ・確定版の表：INSERT・SELECT だけ（UPDATE・DELETE を与えない。TRUNCATE などは上で禁止）。</summary>
    internal static readonly string[] ForbiddenOnAuditOrFinalized = ["UPDATE", "DELETE"];

    /// <summary>保存期間のある表：DELETE を与えない（TRUNCATE は上で禁止）。</summary>
    internal static readonly string[] ForbiddenOnRetention = ["DELETE"];

    /// <summary>この名前で終わる表（EF Core の移行の履歴表）には、何も与えない。</summary>
    internal const string MigrationHistoryTableSuffix = ".__ef_migrations_history";
}

/// <summary>
/// 規則と、モジュールのコードの側の守りが食い違わないことを確かめる試験（#86 のセキュリティレビュー S-1）。
/// 関門のファイルの中に置くのは、この試験を消す・弱める変更を gate-guard に検知させるため（ほかの試験のファイルは関門の一覧にない）。
/// </summary>
public sealed class DatabasePrivilegeRulesGateTests
{
    /// <summary>
    /// 性格 "audit" の表と、起動時の確かめ（Zero.Api の DatabaseRoleGuard の条件7）の対象の一覧
    /// <see cref="Zero.Modules.Audit.AuditModule.AppendOnlyTables"/> は、同じ表の集まりである。
    /// モジュールの一覧から表を消すと落ちる。モジュールの一覧にだけ表を足しても落ちる
    /// （追記だけの表を足す変更は、必ずこの関門のファイルに触れ、独立レビューを通る）。
    /// </summary>
    [Fact]
    [Trait("Req", "NFR-017-1")]
    public void NFR017_1_audit_tables_in_the_rules_are_exactly_the_tables_checked_at_startup_as_append_only()
    {
        var auditTables = DatabasePrivilegeRules.Characters
            .Where(pair => pair.Value.Contains("audit", StringComparer.Ordinal))
            .Select(pair => pair.Key)
            .ToArray();
        var appendOnlyTables = Zero.Modules.Audit.AuditModule.AppendOnlyTables;

        Assert.NotEmpty(auditTables);
        Assert.Empty(auditTables.Except(appendOnlyTables, StringComparer.Ordinal));
        Assert.Empty(appendOnlyTables.Except(auditTables, StringComparer.Ordinal));
    }
}
