namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 表ごとの期待の権限の一覧（ADR-0013「試験の形」、docs/specs/db-roles.md 6.2節・7節）。テストのコードで、モジュールの移行とは別に書く。
/// 移行で権限を変える PR は、この一覧も変えることになり、レビューで権限の変更として見える。
/// 性格（監査ログ・確定版・保存期間あり）を持つ表の名前の正本は、ここではなく <c>DatabasePrivilegeRules</c>（関門のファイル）。
/// この一覧の <see cref="TableEntry.Characters"/> は規則のファイルの写しで、食い違えば試験が落ちる。
/// 調べる役割は zero_app・zero_app_login・PUBLIC。zero_app_login は zero_app の権限を受け継ぐので期待は同じ、PUBLIC は何もない。
/// </summary>
internal static class DatabasePrivilegeManifest
{
    internal const string Audit = "audit";
    internal const string Finalized = "finalized";
    internal const string Retention = "retention";

    /// <param name="AppPrivileges">zero_app に与える表の権限。</param>
    /// <param name="Characters">性格。空なら「その他」。</param>
    internal sealed record TableEntry(string[] AppPrivileges, string[] Characters)
    {
        public TableEntry(params string[] appPrivileges) : this(appPrivileges, []) { }
    }

    /// <summary>キーは schema.table。移行の履歴表（__ef_migrations_history）には何も与えない。</summary>
    internal static readonly IReadOnlyDictionary<string, TableEntry> Tables = new Dictionary<string, TableEntry>(StringComparer.Ordinal)
    {
        ["platform.__ef_migrations_history"] = new(),
        ["platform.instance"] = new("SELECT"),
        ["tenancy.__ef_migrations_history"] = new(),
        ["tenancy.tenant"] = new("SELECT"),
        ["access.__ef_migrations_history"] = new(),
        ["access.user_account"] = new("SELECT", "INSERT", "UPDATE"),
        ["access.session"] = new("SELECT", "INSERT", "UPDATE"),
        ["access.auth_event"] = new("SELECT", "INSERT"),
        ["access.password_reset"] = new("SELECT", "INSERT"),
        ["access.auth_setting"] = new("SELECT"),
        // #85（docs/specs/authorization.md 2.1〜2.4節）。職員は差し替えを UPDATE で行い、DELETE は与えない。記録の表は追記だけ。
        ["access.staff"] = new("SELECT", "INSERT", "UPDATE"),
        ["access.staff_role_change"] = new("SELECT", "INSERT"),
        ["access.authorization_denial"] = new("SELECT", "INSERT"),
        ["access.permission_setting"] = new("SELECT", "INSERT", "UPDATE"),
        ["access.permission_setting_change"] = new("SELECT", "INSERT"),
        // #86（docs/specs/audit-integrity-chain.md 3.1・3.3・12節）。監査ログは追記だけ（NFR-017 の1）。
        // 性格「監査ログ」は、性格の正本 DatabasePrivilegeRules（関門のファイル）に足してから、ここにも写す。
        // 関門のファイルの変更は実装担当が行えないので、#86 の PR では性格を空にしてあり、PM が gate-change-approved つきで両方に "audit" を足す。
        // それまでも、UPDATE・DELETE・TRUNCATE を与えていないことは、この一覧（完全一致）と AuditStorageTests・起動時の確かめ（条件7）で確かめている。
        ["audit.__ef_migrations_history"] = new(),
        ["audit.audit_entry"] = new("SELECT", "INSERT"),
        ["audit.chain_checkpoint"] = new("SELECT", "INSERT"),
        ["audit.setting_change"] = new("SELECT", "INSERT"),
    };

    /// <summary>zero_app に USAGE を与えるスキーマ。ここにないスキーマ（public を含む）には何も与えない。CREATE はどこにも与えない。</summary>
    internal static readonly IReadOnlySet<string> SchemasWithAppUsage = new HashSet<string>(StringComparer.Ordinal) { "platform", "tenancy", "access", "audit" };

    /// <summary>
    /// EXECUTE を与える関数（schema.name）と、その役割。破棄の関数（NFR-063 の2）ができたら zero_purge だけで足す。
    /// この一覧にない関数は、zero_app・zero_app_login・PUBLIC のだれも実行できない。zero_app_login は zero_app の権限を受け継ぐので、zero_app に与えた関数は両方に書く。
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> FunctionExecute = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        // #85（docs/specs/authorization.md 2.1節）。職種の配列の CHECK 制約の評価に要る。表を読まない不変の関数で、SECURITY DEFINER ではない。
        ["access.text_array_is_distinct"] = ["zero_app", "zero_app_login"],
    };

    /// <summary>SECURITY DEFINER にしてよい関数（schema.name）。M2 時点では空。</summary>
    internal static readonly IReadOnlySet<string> AllowedSecurityDefiner = new HashSet<string>(StringComparer.Ordinal);
}
