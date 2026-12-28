using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Access;

/// <summary>申請の種類の符号（docs/specs/staff-administration.md 4.3）。DB の CHECK と同じ一覧。</summary>
internal static class StaffChangeKinds
{
    /// <summary>職種を差し替える。</summary>
    public const string Roles = "roles";

    /// <summary>管理者の職種がある職員を無効にする。</summary>
    public const string Disable = "disable";

    /// <summary>無効の職員を有効に戻す。</summary>
    public const string Reactivate = "reactivate";

    /// <summary>兼務（申請と承認を同じ人が行うこと）を認める。</summary>
    public const string SelfApproval = "self_approval";

    /// <summary>
    /// 権限の設定を変える（<c>PUT /api/settings/{key}</c>。5.9）。既定値に戻す申請は、求めた値を JSON の <c>null</c> で持つ
    /// （<see cref="PermissionSettings.DefaultValueJson"/>。列の NULL は「値がない申請」なので CHECK が拒む）。
    /// </summary>
    public const string PermissionSetting = "permission_setting";

    public const string SqlList = $"'{Roles}', '{Disable}', '{Reactivate}', '{SelfApproval}', '{PermissionSetting}'";

    public static bool IsKnown(string? value) => value is Roles or Disable or Reactivate or SelfApproval or PermissionSetting;
}

/// <summary>決定の符号（5.4）。DB の CHECK と同じ一覧。</summary>
internal static class StaffChangeOutcomes
{
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";

    public const string SqlList = $"'{Approved}', '{Rejected}', '{Withdrawn}'";

    public static bool IsKnown(string? value) => value is Approved or Rejected or Withdrawn;
}

/// <summary>変更の承認の種類の符号（5.4・5.5・5.6）。どれを許すかは表ごとの CHECK で決める。</summary>
internal static class ApprovalKinds
{
    /// <summary>申請者とは別の管理者が承認した。</summary>
    public const string OtherAdmin = "other_admin";

    /// <summary>兼務の医療機関で、申請した人が自分で承認した。</summary>
    public const string Self = "self";

    /// <summary>承認の要らない変更（停止・解除など）。</summary>
    public const string NotRequired = "not_required";

    /// <summary>運用者のコマンド。</summary>
    public const string Operator = "operator";

    /// <summary>申請と承認の仕組みより前の職種の変更。新しい行は、表の所有者（取り込み）だけが入れられる（移行の SQL のトリガー）。</summary>
    public const string BeforeApproval = "before_approval";
}

/// <summary>
/// 権限の変更の申請（access.staff_change_request。追記だけ：zero_app には INSERT と SELECT だけ。5.3）。
/// 状態（承認待ち・期限切れ・前提が変わった など）は列に持たず、読むときに決める（<see cref="StaffChangeStates"/>）。
/// 種類ごとに、ある列とない列が CHECK で決まる。理由は自由入力なのでログ・監査ログには出さない。
/// </summary>
internal sealed class StaffChangeRequest : ITenantScoped
{
    /// <summary>申請が有効な長さ（4.3。忘れられた申請が、事情が変わった後に承認されるのを防ぐ）。</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string Kind { get; set; }

    public StaffId? StaffId { get; set; }

    public string[]? BaseRoles { get; set; }

    public int? BaseRolesRevision { get; set; }

    public int? BaseUsageRevision { get; set; }

    public string[]? RequestedRoles { get; set; }

    public string? SettingKey { get; set; }

    public int? BaseSettingRevision { get; set; }

    public string? BaseSettingValue { get; set; }

    public string? RequestedSettingValue { get; set; }

    public int? BasePolicyRevision { get; set; }

    public required string Reason { get; set; }

    /// <summary>申請したときの、申請者の利用状態・職種・資格情報の版番号。1つでも変わったら、この申請は二度と承認できない（4.3 の順4）。</summary>
    public int RequesterUsageRevision { get; set; }

    public int RequesterRolesRevision { get; set; }

    public int RequesterCredentialRevision { get; set; }

    public UserId RequestedBy { get; set; }

    public DateTimeOffset RequestedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>
/// 申請への決定（access.staff_change_decision。追記だけ。5.4）。主キー (tenant_id, change_request_id) で、1つの申請に1つだけ。
/// 履歴の表から (tenant_id, change_request_id, decided_by, approval_kind) を指す外部キーと、その参照先の一意の制約は、
/// approval_kind が NULL になりうるので EF のモデルでは表せず、移行 StaffChangeApproval の SQL で作っている。
/// </summary>
internal sealed class StaffChangeDecision : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public Guid ChangeRequestId { get; set; }

    public required string Outcome { get; set; }

    /// <summary>申請者の写し（申請と一致することは外部キーで守る）。</summary>
    public UserId RequestedBy { get; set; }

    public UserId DecidedBy { get; set; }

    public DateTimeOffset DecidedAt { get; set; }

    /// <summary>承認のときだけ、<see cref="ApprovalKinds.OtherAdmin"/> か <see cref="ApprovalKinds.Self"/>。</summary>
    public string? ApprovalKind { get; set; }

    /// <summary>却下の理由（却下のときだけ）。</summary>
    public string? Reason { get; set; }
}

/// <summary>兼務の今の値（access.approval_policy。医療機関ごとに1行。行がなければ「認めない・版0」。5.6）。</summary>
internal sealed class ApprovalPolicyRecord : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public bool SelfApproval { get; set; }

    public int Revision { get; set; }
}

/// <summary>
/// 兼務の変更の履歴（access.approval_policy_change。追記だけ。5.6）。監査ログはこの行を対象として指す。
/// 「認める」に変えた行は、別の管理者の承認か運用者のコマンドだけ（CHECK）。決定への外部キーは <see cref="StaffChangeDecision"/> の説明のとおり移行の SQL。
/// </summary>
internal sealed class ApprovalPolicyChange : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public bool SelfApprovalBefore { get; set; }

    public bool SelfApprovalAfter { get; set; }

    public int Revision { get; set; }

    /// <summary><see cref="UserUsageChange.ActorUser"/> か <see cref="UserUsageChange.ActorOperator"/>。</summary>
    public required string ActorKind { get; set; }

    public UserId? ChangedBy { get; set; }

    public Guid? ChangeRequestId { get; set; }

    public UserId? ApprovedBy { get; set; }

    public required string ApprovalKind { get; set; }

    public required string Reason { get; set; }

    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>申請・決定・兼務の表の形（5.3・5.4・5.6）。CHECK は NULL で素通りしないよう、NULL になれる列は IS NULL・IS NOT NULL で書く。</summary>
internal static class StaffChangeModel
{
    /// <summary>承認を持つ履歴の、承認の組（申請・承認者・申請者）の決まり。<paramref name="without"/> は、承認を持たない種類の条件。</summary>
    internal static string ApprovalCheck(string without) =>
        $"({without} AND change_request_id IS NULL AND approved_by IS NULL) "
        + "OR (approval_kind = 'other_admin' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by <> changed_by) "
        + "OR (approval_kind = 'self' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by = changed_by)";

    private static readonly string[] KindColumns =
    [
        "staff_id", "base_roles", "base_roles_revision", "base_usage_revision", "requested_roles",
        "setting_key", "base_setting_revision", "base_setting_value", "requested_setting_value", "base_policy_revision",
    ];

    /// <summary>種類ごとの列の有無（5.3 の表）。書いていない列は、その種類では必ず NULL。</summary>
    private static string KindCheck(string[] kinds, string[] required, string? optional = null) =>
        $"(kind IN ({string.Join(", ", kinds.Select(k => $"'{k}'"))})"
        + string.Concat(KindColumns.Where(c => c != optional).Select(c => $" AND {c} {(required.Contains(c) ? "IS NOT NULL" : "IS NULL")}")) + ")";

    public static void Build(ModelBuilder modelBuilder, GuidIdentifierValueConverter<UserId> userId)
    {
        var roleNames = StaffRoles.SqlArray;
        var reason = $"btrim(reason) <> '' AND char_length(reason) <= {PermissionSettings.ReasonMaxLength}";

        modelBuilder.Entity<StaffChangeRequest>(entity =>
        {
            entity.ToTable("staff_change_request", t =>
            {
                t.HasCheckConstraint("ck_staff_change_request_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                t.HasCheckConstraint("ck_staff_change_request_kind", $"kind IN ({StaffChangeKinds.SqlList})");
                t.HasCheckConstraint("ck_staff_change_request_columns",
                    KindCheck([StaffChangeKinds.Roles], ["staff_id", "base_roles", "base_roles_revision", "requested_roles"])
                    + " OR " + KindCheck([StaffChangeKinds.Disable, StaffChangeKinds.Reactivate], ["staff_id", "base_roles", "base_roles_revision", "base_usage_revision"])
                    + " OR " + KindCheck([StaffChangeKinds.SelfApproval], ["base_policy_revision"])
                    + " OR " + KindCheck([StaffChangeKinds.PermissionSetting], ["setting_key", "base_setting_revision", "requested_setting_value"], optional: "base_setting_value"));
                t.HasCheckConstraint("ck_staff_change_request_base_roles", $"base_roles IS NULL OR (base_roles <@ {roleNames} AND access.text_array_is_distinct(base_roles))");
                // 並びだけ違う同じ職種も「変わらない申請」として拒む（重なりがないので、互いに含めば同じ組）。
                t.HasCheckConstraint("ck_staff_change_request_requested_roles",
                    $"requested_roles IS NULL OR (cardinality(requested_roles) >= 1 AND requested_roles <@ {roleNames} AND access.text_array_is_distinct(requested_roles) "
                    + "AND NOT (requested_roles <@ base_roles AND base_roles <@ requested_roles))");
                t.HasCheckConstraint("ck_staff_change_request_base_revisions",
                    "coalesce(base_roles_revision, 0) >= 0 AND coalesce(base_usage_revision, 0) >= 0 AND coalesce(base_setting_revision, 0) >= 0 AND coalesce(base_policy_revision, 0) >= 0");
                t.HasCheckConstraint("ck_staff_change_request_requester_revisions",
                    "requester_usage_revision >= 0 AND requester_roles_revision >= 0 AND requester_credential_revision >= 0");
                t.HasCheckConstraint("ck_staff_change_request_reason", reason);
                t.HasCheckConstraint("ck_staff_change_request_expires_at", "expires_at > requested_at");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.RequestedBy }); // 決定・履歴の申請者を、申請と一致させる外部キーの参照先（5.4）
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Kind).IsRequired();
            entity.Property(x => x.BaseSettingValue).HasColumnType("jsonb");
            entity.Property(x => x.RequestedSettingValue).HasColumnType("jsonb");
            entity.Property(x => x.Reason).IsRequired();
            entity.Property(x => x.RequestedBy).HasConversion(userId).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.StaffId });
            entity.HasIndex(x => new { x.TenantId, x.RequestedAt });
            entity.HasOne<StaffRecord>().WithMany().HasForeignKey(x => new { x.TenantId, x.StaffId })
                .HasPrincipalKey(s => new { s.TenantId, s.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.RequestedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StaffChangeDecision>(entity =>
        {
            entity.ToTable("staff_change_decision", t =>
            {
                t.HasCheckConstraint("ck_staff_change_decision_outcome", $"outcome IN ({StaffChangeOutcomes.SqlList})");
                t.HasCheckConstraint("ck_staff_change_decision_approval",
                    "(outcome = 'approved' AND approval_kind IS NOT NULL AND ((approval_kind = 'other_admin' AND decided_by <> requested_by) OR (approval_kind = 'self' AND decided_by = requested_by))) "
                    + "OR (outcome <> 'approved' AND approval_kind IS NULL)");
                t.HasCheckConstraint("ck_staff_change_decision_withdrawn", "outcome <> 'withdrawn' OR decided_by = requested_by");
                t.HasCheckConstraint("ck_staff_change_decision_reason",
                    $"(outcome = 'rejected' AND reason IS NOT NULL AND {reason}) OR (outcome <> 'rejected' AND reason IS NULL)");
            });
            entity.HasKey(x => new { x.TenantId, x.ChangeRequestId });
            entity.Property(x => x.Outcome).IsRequired();
            entity.Property(x => x.RequestedBy).HasConversion(userId).IsRequired();
            entity.Property(x => x.DecidedBy).HasConversion(userId).IsRequired();
            entity.HasOne<StaffChangeRequest>().WithMany().HasForeignKey(x => new { x.TenantId, x.ChangeRequestId, x.RequestedBy })
                .HasPrincipalKey(r => new { r.TenantId, r.Id, r.RequestedBy }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.DecidedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ApprovalPolicyRecord>(entity =>
        {
            entity.ToTable("approval_policy", t => t.HasCheckConstraint("ck_approval_policy_revision", "revision >= 1"));
            entity.HasKey(x => x.TenantId);
        });

        modelBuilder.Entity<ApprovalPolicyChange>(entity =>
        {
            entity.ToTable("approval_policy_change", t =>
            {
                t.HasCheckConstraint("ck_approval_policy_change_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                t.HasCheckConstraint("ck_approval_policy_change_revision", "revision >= 1");
                t.HasCheckConstraint("ck_approval_policy_change_different", "self_approval_before <> self_approval_after");
                t.HasCheckConstraint("ck_approval_policy_change_actor",
                    "(actor_kind = 'user' AND changed_by IS NOT NULL) OR (actor_kind = 'operator' AND changed_by IS NULL)");
                t.HasCheckConstraint("ck_approval_policy_change_operator", "(actor_kind = 'operator') = (approval_kind = 'operator')");
                t.HasCheckConstraint("ck_approval_policy_change_approval", ApprovalCheck("approval_kind IN ('not_required', 'operator')"));
                // 1人で「認める」に変えた行は、アプリを通さなくても残せない（4.4。兼務を外す歯止めの中心）。
                t.HasCheckConstraint("ck_approval_policy_change_allow", "NOT self_approval_after OR approval_kind IN ('other_admin', 'operator')");
                t.HasCheckConstraint("ck_approval_policy_change_reason", reason);
            });
            entity.HasKey(x => x.Id);
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.ActorKind).IsRequired();
            entity.Property(x => x.ApprovalKind).IsRequired();
            entity.Property(x => x.Reason).IsRequired();
            entity.Property(x => x.ChangedBy).HasConversion(userId);
            entity.Property(x => x.ApprovedBy).HasConversion(userId);
            entity.HasIndex(x => new { x.TenantId, x.Revision }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ChangeRequestId }).IsUnique().HasFilter("change_request_id IS NOT NULL");
            entity.HasOne<StaffChangeRequest>().WithMany().HasForeignKey(x => new { x.TenantId, x.ChangeRequestId, x.ChangedBy })
                .HasPrincipalKey(r => new { r.TenantId, r.Id, r.RequestedBy }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ChangedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ApprovedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
