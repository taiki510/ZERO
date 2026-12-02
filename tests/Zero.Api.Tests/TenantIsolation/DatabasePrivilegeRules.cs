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
    /// M2 時点では性格を持つ表はない（監査ログの表は T-14 で足す）。
    /// </summary>
    internal static IReadOnlyDictionary<string, string[]> Characters { get; } =
        new Dictionary<string, string[]>(StringComparer.Ordinal);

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
