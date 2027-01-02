using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Access;

/// <summary>
/// 認証の表（access スキーマ。docs/specs/authentication.md 4節）。
/// access.login_source_state（利用者ごと・接続元の鍵ごとの失敗の回数・ロック・最後の成功。authentication.md 12.9節）は、このモデルに入れず、
/// 移行 LoginEntranceProtection の SQL で作る（主キーの cidr を EF が扱えないため）。読み書きは AuthService が SQL で行う。すべて医療機関で分ける表で、行単位のセキュリティがかかる
/// （移行で EnableTenantIsolation を呼ぶ。EF のモデルには出ない）。CHECK 制約と zero_app への権限も移行の SQL で付けている。
/// </summary>
internal sealed class AccessDbContext : TenantScopedDbContext
{
    public AccessDbContext(DbContextOptions<AccessDbContext> options, TenantScope scope)
        : base(options, scope)
    {
    }

    /// <summary>移行・運用者のコマンド（所有者の接続）と、移行ファイルを作るときだけに使う。照会と保存はできない。</summary>
    internal AccessDbContext(DbContextOptions<AccessDbContext> options)
        : base(options)
    {
    }

    public DbSet<UserAccount> Users => Set<UserAccount>();

    public DbSet<SessionRecord> Sessions => Set<SessionRecord>();

    public DbSet<AuthEvent> Events => Set<AuthEvent>();

    public DbSet<PasswordResetRecord> PasswordResets => Set<PasswordResetRecord>();

    public DbSet<AuthSettingRecord> Settings => Set<AuthSettingRecord>();

    public DbSet<StaffRecord> Staff => Set<StaffRecord>();

    public DbSet<StaffRoleChange> StaffRoleChanges => Set<StaffRoleChange>();

    /// <summary>利用状態の変更の履歴（#84、docs/specs/staff-administration.md 5.5）。追記だけ。</summary>
    public DbSet<UserUsageChange> UserUsageChanges => Set<UserUsageChange>();

    /// <summary>権限の変更の申請と決定（#84 の実装B、staff-administration.md 5.3・5.4）。どちらも追記だけ。</summary>
    public DbSet<StaffChangeRequest> StaffChangeRequests => Set<StaffChangeRequest>();

    public DbSet<StaffChangeDecision> StaffChangeDecisions => Set<StaffChangeDecision>();

    /// <summary>2つ目の要素の登録・再登録・解除の記録（#84 の実装C、5.8）。追記だけ。</summary>
    public DbSet<SecondFactorChange> SecondFactorChanges => Set<SecondFactorChange>();

    /// <summary>運用者がロックの解除・管理者の復旧を行った記録と理由（#84 の実装D、5.10）。追記だけ。</summary>
    public DbSet<OperatorAccountAction> OperatorAccountActions => Set<OperatorAccountAction>();

    /// <summary>本人が知らせを確かめた記録（#84 の実装E、5.8）。追記だけ。</summary>
    public DbSet<UserNoticeAck> UserNoticeAcks => Set<UserNoticeAck>();

    /// <summary>兼務の今の値と、変更の履歴（5.6。履歴は追記だけ）。</summary>
    public DbSet<ApprovalPolicyRecord> ApprovalPolicies => Set<ApprovalPolicyRecord>();

    public DbSet<ApprovalPolicyChange> ApprovalPolicyChanges => Set<ApprovalPolicyChange>();

    public DbSet<AuthorizationDenial> Denials => Set<AuthorizationDenial>();

    public DbSet<PermissionSettingRecord> PermissionSettingValues => Set<PermissionSettingRecord>();

    public DbSet<PermissionSettingChange> PermissionSettingChanges => Set<PermissionSettingChange>();

    /// <summary>認証の設定の変更の履歴と、安全設定を確かめた記録（#84 の実装F、staff-administration.md 11章）。どちらも追記だけ。</summary>
    public DbSet<AuthSettingChange> AuthSettingChanges => Set<AuthSettingChange>();

    public DbSet<SecurityReview> SecurityReviews => Set<SecurityReview>();

    /// <summary>医療機関の届け出た情報の版（#910、docs/specs/prescription-slips.md 5.7）。追記だけ。</summary>
    public DbSet<FacilityProfileVersionRecord> FacilityProfileVersions => Set<FacilityProfileVersionRecord>();

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", AccessModule.Schema))
            .UseSnakeCaseNamingConvention();

    /// <summary>利用者IDは最初から文字列の列として扱う（エンティティとして見つけられないように、規約より前に変換を決める）。</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<LoginId>().HaveConversion<LoginIdConverter>();
        configurationBuilder.Properties<StaffId>().HaveConversion<GuidIdentifierValueConverter<StaffId>>();
    }

    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(AccessModule.Schema);
        var userId = new GuidIdentifierValueConverter<UserId>();

        modelBuilder.Entity<UserAccount>(entity =>
        {
            entity.ToTable("user_account", t =>
            {
                t.HasCheckConstraint("ck_user_account_login_id_format", $"login_id ~ '{LoginId.Pattern}'");
                t.HasCheckConstraint("ck_user_account_display_name", "btrim(display_name) <> '' AND char_length(display_name) <= 100");
                t.HasCheckConstraint("ck_user_account_password_hash_not_blank", "btrim(password_hash) <> ''");
                t.HasCheckConstraint("ck_user_account_second_factor_secret_length", $"second_factor_secret IS NULL OR octet_length(second_factor_secret) = {OneTimeCode.SecretLength}");
                t.HasCheckConstraint("ck_user_account_unfamiliar_failure_count", "unfamiliar_failure_count >= 0");
                t.HasCheckConstraint("ck_user_account_temporary", "(must_change_password AND temporary_until IS NOT NULL) OR (NOT must_change_password AND temporary_until IS NULL)");
                t.HasCheckConstraint("ck_user_account_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                t.HasCheckConstraint("ck_user_account_second_factor_enrolled_by", "second_factor_enrolled_by IS NULL OR second_factor_secret IS NOT NULL");
                t.HasCheckConstraint("ck_user_account_temporary_issued_by", "temporary_issued_by IS NULL OR must_change_password");
                // 資格情報の状態（docs/specs/tenant-export.md 6.3.1節、staff-administration.md 5.1）。有効ならパスワードを持つ。再発行を待つ間と未発行の間は、
                // パスワードと鍵の両方はそろわない（そろった操作と同じトランザクションで active にする）。
                t.HasCheckConstraint("ck_user_account_credential_status",
                    $"credential_status IN ('{CredentialStatuses.Active}', '{CredentialStatuses.AwaitingReissue}', '{CredentialStatuses.NotIssued}')");
                t.HasCheckConstraint("ck_user_account_active_has_password", $"credential_status <> '{CredentialStatuses.Active}' OR password_hash IS NOT NULL");
                t.HasCheckConstraint("ck_user_account_awaiting_reissue_incomplete", $"credential_status <> '{CredentialStatuses.AwaitingReissue}' OR password_hash IS NULL OR second_factor_secret IS NULL");
                t.HasCheckConstraint("ck_user_account_not_issued_incomplete", $"credential_status <> '{CredentialStatuses.NotIssued}' OR password_hash IS NULL OR second_factor_secret IS NULL");
                // 利用状態と版番号（#84、docs/specs/staff-administration.md 5.1）。
                t.HasCheckConstraint("ck_user_account_usage_status", $"usage_status IN ({UsageStatuses.SqlList})");
                t.HasCheckConstraint("ck_user_account_usage_revision", "usage_revision >= 0");
                t.HasCheckConstraint("ck_user_account_credential_revision", "credential_revision >= 0");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasConversion(userId).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.LoginId).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.LoginId }).IsUnique();
            entity.Property(x => x.DisplayName).IsRequired();
            entity.Property(x => x.CredentialStatus).IsRequired().HasDefaultValue(CredentialStatuses.Active);
            entity.Property(x => x.UsageStatus).IsRequired().HasDefaultValue(UsageStatuses.Active);
            entity.Property(x => x.UsageRevision).HasDefaultValue(0);
            entity.Property(x => x.CredentialRevision).HasDefaultValue(0);
            entity.Property(x => x.CreatedAt).IsRequired();
            entity.Property(x => x.SecondFactorEnrolledBy).HasConversion(userId);
            entity.Property(x => x.TemporaryIssuedBy).HasConversion(userId);
        });

        modelBuilder.Entity<SessionRecord>(entity =>
        {
            entity.ToTable("session", t =>
            {
                t.HasCheckConstraint("ck_session_kind", "kind IN ('full', 'password_change')");
                t.HasCheckConstraint("ck_session_end_reason", "end_reason IN ('logout', 'idle', 'absolute', 'replaced', 'password_reset', 'password_changed', 'tenant_inactive', 'usage_stopped', 'environment_recovered')");
                t.HasCheckConstraint("ck_session_ended", "(ended_at IS NULL AND end_reason IS NULL) OR (ended_at IS NOT NULL AND end_reason IS NOT NULL)");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.UserId).HasConversion(userId).IsRequired();
            entity.Property(x => x.Kind).HasConversion(k => k == SessionKind.Full ? "full" : "password_change", v => v == "full" ? SessionKind.Full : SessionKind.PasswordChange).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.UserId });
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.UserId })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AuthEvent>(entity =>
        {
            entity.ToTable("auth_event", t =>
            {
                t.HasCheckConstraint("ck_auth_event_action", $"action IN ({string.Join(", ", AuthEvent.Actions.Select(a => $"'{a}'"))})");
                t.HasCheckConstraint("ck_auth_event_lockout_scope", "lockout_scope IS NULL OR (lockout_scope IN ('source', 'unfamiliar') AND action IN ('account.lockout', 'account.unlock'))");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.LockoutScope).HasConversion(new LockoutScopeConverter());
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Action).IsRequired();
            entity.Property(x => x.SubjectUserId).HasConversion(userId);
            entity.Property(x => x.ActorUserId).HasConversion(userId);
            entity.HasIndex(x => new { x.TenantId, x.OccurredAt });
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.SubjectUserId })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ActorUserId })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PasswordResetRecord>().WithMany().HasForeignKey(x => new { x.TenantId, x.PasswordResetId })
                .HasPrincipalKey(r => new { r.TenantId, r.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PasswordResetRecord>(entity =>
        {
            entity.ToTable("password_reset", t =>
                t.HasCheckConstraint("ck_password_reset_method", "btrim(identity_verification_method) <> '' AND char_length(identity_verification_method) <= 200"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.UserId).HasConversion(userId).IsRequired();
            entity.Property(x => x.ResetBy).HasConversion(userId).IsRequired();
            entity.Property(x => x.IdentityVerificationMethod).IsRequired();
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.UserId })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ResetBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SecondFactorChange>(entity =>
        {
            entity.ToTable("second_factor_change", t =>
            {
                t.HasCheckConstraint("ck_second_factor_change_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                t.HasCheckConstraint("ck_second_factor_change_kind", $"kind IN ('{SecondFactorChange.Enrolled}', '{SecondFactorChange.ReEnrolled}', '{SecondFactorChange.Removed}')");
                // 解除には方法を入れない。登録・再登録は、管理者なら本人確認の方法、運用者なら理由の行（5.10）の、ちょうど片方を持つ。
                // NULL で素通りしないよう、NULL になれる列は IS NULL・IS NOT NULL を先に書く。
                t.HasCheckConstraint("ck_second_factor_change_method",
                    $"(kind = '{SecondFactorChange.Removed}' AND identity_verification_method IS NULL AND operator_action_id IS NULL) "
                    + $"OR (kind <> '{SecondFactorChange.Removed}' AND changed_by IS NOT NULL AND operator_action_id IS NULL AND identity_verification_method IS NOT NULL "
                    + "AND btrim(identity_verification_method) <> '' AND char_length(identity_verification_method) <= 200) "
                    + $"OR (kind <> '{SecondFactorChange.Removed}' AND changed_by IS NULL AND operator_action_id IS NOT NULL AND identity_verification_method IS NULL)");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.UserId).HasConversion(userId).IsRequired();
            entity.Property(x => x.Kind).IsRequired();
            entity.Property(x => x.ChangedBy).HasConversion(userId);
            // 理由の行の種類は、DB が計算する列にする（だれも書けない）。外部キーがこの列まで照らすので、指せるのは復旧（recovered）の行だけになる。
            entity.Property(x => x.OperatorActionKind).HasComputedColumnSql(
                $"CASE WHEN operator_action_id IS NULL THEN NULL ELSE '{OperatorAccountAction.Recovered}' END", stored: true);
            entity.HasIndex(x => new { x.TenantId, x.UserId });
            entity.HasIndex(x => new { x.TenantId, x.OperatorActionId }).IsUnique().HasFilter("operator_action_id IS NOT NULL"); // 1回のコマンドで鍵は1つ
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.UserId })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ChangedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OperatorAccountAction>(entity =>
        {
            entity.ToTable("operator_account_action", t =>
            {
                t.HasCheckConstraint("ck_operator_account_action_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                t.HasCheckConstraint("ck_operator_account_action_kind", $"kind IN ('{OperatorAccountAction.Unlocked}', '{OperatorAccountAction.Recovered}')");
                // 認めた接続元は解除のときだけ。形は login_source_state.source と同じ（1か所だけ。範囲は入らない）。
                t.HasCheckConstraint("ck_operator_account_action_trusted_source",
                    $"trusted_source IS NULL OR (kind = '{OperatorAccountAction.Unlocked}' AND ((family(trusted_source) = 4 AND masklen(trusted_source) = 32) "
                    + "OR (family(trusted_source) = 6 AND masklen(trusted_source) IN (64, 128))))");
                t.HasCheckConstraint("ck_operator_account_action_reason", $"btrim(reason) <> '' AND char_length(reason) <= {PermissionSettings.ReasonMaxLength}");
            });
            entity.HasKey(x => x.Id);
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.UserId, x.Kind }); // 鍵の記録（second_factor_change）の外部キーの参照先
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.UserId).HasConversion(userId).IsRequired();
            entity.Property(x => x.Kind).IsRequired();
            entity.Property(x => x.TrustedSource).HasColumnType("cidr");
            entity.Property(x => x.Reason).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.UserId });
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.UserId })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UserNoticeAck>(entity =>
        {
            entity.ToTable("user_notice_ack", t =>
            {
                t.HasCheckConstraint("ck_user_notice_ack_item_kind", $"item_kind IN ({string.Join(", ", NoticeKinds.All.Select(k => $"'{k}'"))})");
                // 元の表の行の番号（UUID か、1から始まる連番）。元の表が8つに分かれるので、外部キーは張れない。自分あての行だけを残すことは、書く口が確かめる。
                t.HasCheckConstraint("ck_user_notice_ack_item_id", "item_id ~ '^([1-9][0-9]{0,18}|[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12})$'");
            });
            entity.HasKey(x => new { x.TenantId, x.UserId, x.ItemKind, x.ItemId }); // 同じ項目を2回確かめても1行
            entity.Property(x => x.UserId).HasConversion(userId);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.UserId })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AuthSettingRecord>(entity =>
        {
            entity.ToTable("auth_setting", t =>
            {
                t.HasCheckConstraint("ck_auth_setting_lockout_failure_count", $"lockout_failure_count IS NULL OR lockout_failure_count BETWEEN {AuthPolicy.LockoutFailureCountRange.Min} AND {AuthPolicy.LockoutFailureCountRange.Max}");
                t.HasCheckConstraint("ck_auth_setting_lockout_duration", $"lockout_duration_minutes IS NULL OR lockout_duration_minutes BETWEEN {AuthPolicy.LockoutDurationMinutesRange.Min} AND {AuthPolicy.LockoutDurationMinutesRange.Max}");
                t.HasCheckConstraint("ck_auth_setting_idle_lock_after", $"idle_lock_after_minutes IS NULL OR idle_lock_after_minutes BETWEEN {AuthPolicy.IdleLockAfterMinutesRange.Min} AND {AuthPolicy.IdleLockAfterMinutesRange.Max}");
            });
            entity.HasKey(x => x.TenantId);
        });

        BuildAuthorizationModel(modelBuilder, userId);
        StaffChangeModel.Build(modelBuilder, userId);
        SecuritySettingModel.Build(modelBuilder, userId);
        BuildFacilityProfileModel(modelBuilder);
    }

    /// <summary>
    /// 医療機関の届け出た情報の版（#910、docs/specs/prescription-slips.md 5.7）。CHECK は 5.7 の式のまま。名称・所在地の制御文字も DB で拒む（PS-27 の「DB も拒む」）。
    /// 版のつながりは自分の表への複合の外部キー（前の版が同じ医療機関にあること）で縛る。行単位のセキュリティと権限（SELECT・INSERT だけ）は移行の SQL。
    /// </summary>
    private static void BuildFacilityProfileModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FacilityProfileVersionRecord>(entity =>
        {
            entity.ToTable("facility_profile_version", t =>
            {
                t.HasCheckConstraint("ck_facility_profile_version_version", "version >= 1");
                t.HasCheckConstraint("ck_facility_profile_version_prev_version_first", "(version = 1) = (prev_version IS NULL)");
                t.HasCheckConstraint("ck_facility_profile_version_prev_version_chain", "prev_version IS NULL OR prev_version = version - 1");
                t.HasCheckConstraint("ck_facility_profile_version_name",
                    $"char_length(btrim(name, {FacilityProfileRules.SqlSpaces})) BETWEEN 1 AND {FacilityProfileRules.NameMaxLength} AND name !~ '[[:cntrl:]]'");
                t.HasCheckConstraint("ck_facility_profile_version_address",
                    $"char_length(address) BETWEEN 1 AND {FacilityProfileRules.AddressMaxLength} AND btrim(address, {FacilityProfileRules.SqlSpaces}) <> '' AND address !~ '[[:cntrl:]]'");
                t.HasCheckConstraint("ck_facility_profile_version_phone", "phone IS NULL OR phone ~ '^[0-9]{2,5}-[0-9]{1,4}-[0-9]{3,4}$'");
                t.HasCheckConstraint("ck_facility_profile_version_prefecture_code", "prefecture_code ~ '^(0[1-9]|[1-3][0-9]|4[0-7])$'");
                t.HasCheckConstraint("ck_facility_profile_version_institution_code", "institution_code ~ '^[0-9]{7}$'");
                t.HasCheckConstraint("ck_facility_profile_version_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Version });
            entity.HasIndex(x => new { x.TenantId, x.RequestId }).IsUnique();
            entity.Property(x => x.Name).IsRequired();
            entity.Property(x => x.Address).IsRequired();
            entity.Property(x => x.PrefectureCode).IsRequired();
            entity.Property(x => x.InstitutionCode).IsRequired();
            entity.Property(x => x.RecordedAt).HasDefaultValueSql("now()").ValueGeneratedOnAdd();
            entity.Property(x => x.RecordedBy).IsRequired();
            entity.HasOne<FacilityProfileVersionRecord>().WithMany().HasForeignKey(x => new { x.TenantId, x.PrevVersion })
                .HasPrincipalKey(v => new { v.TenantId, v.Version }).OnDelete(DeleteBehavior.Restrict);
        });
    }

    /// <summary>職員・職種・操作ごとの認可の表（#85）。行単位のセキュリティ・権限・関数は移行の SQL にある。</summary>
    private static void BuildAuthorizationModel(ModelBuilder modelBuilder, GuidIdentifierValueConverter<UserId> userId)
    {
        var roleNames = StaffRoles.SqlArray;
        const string KeyFormat = "key ~ '^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)+$' AND char_length(key) <= 200";
        var reason = $"btrim(reason) <> '' AND char_length(reason) <= {PermissionSettings.ReasonMaxLength}";

        modelBuilder.Entity<StaffRecord>(entity =>
        {
            entity.ToTable("staff", t =>
            {
                t.HasCheckConstraint("ck_staff_roles", $"roles <@ {roleNames} AND access.text_array_is_distinct(roles)");
                t.HasCheckConstraint("ck_staff_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                t.HasCheckConstraint("ck_staff_roles_revision", "roles_revision >= 0");
                // 片向き：取り込んだ人は、登録した人だけを持つ（要求の番号は書き出さない。staff-administration.md 5.2・14節）。
                t.HasCheckConstraint("ck_staff_register_request", "register_request_id IS NULL OR registered_by IS NOT NULL");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.UserId).HasConversion(userId).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique();
            entity.Property(x => x.Roles).IsRequired();
            entity.Property(x => x.RolesRevision).HasDefaultValue(0);
            // だれが登録したかは、登録のときに1度だけ書く。後から変えようとすると、EF が保存を断る。
            entity.Property(x => x.RegisteredBy).HasConversion(userId).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
            entity.Property(x => x.RegisterRequestId).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
            entity.HasIndex(x => new { x.TenantId, x.RegisterRequestId }).IsUnique().HasFilter("register_request_id IS NOT NULL"); // 二重に送られた登録で2人を作らない
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.RegisteredBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.UserId })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StaffRoleChange>(entity =>
        {
            entity.ToTable("staff_role_change", t =>
            {
                t.HasCheckConstraint("ck_staff_role_change_roles_before", $"roles_before <@ {roleNames} AND access.text_array_is_distinct(roles_before)");
                t.HasCheckConstraint("ck_staff_role_change_roles_after", $"roles_after <@ {roleNames} AND access.text_array_is_distinct(roles_after) AND cardinality(roles_after) >= 1");
                t.HasCheckConstraint("ck_staff_role_change_reason", reason);
                t.HasCheckConstraint("ck_staff_role_change_approval", StaffChangeModel.ApprovalCheck("approval_kind = 'before_approval'"));
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).UseIdentityAlwaysColumn();
            entity.Property(x => x.ChangedBy).HasConversion(userId).IsRequired();
            entity.Property(x => x.ApprovedBy).HasConversion(userId);
            entity.Property(x => x.ApprovalKind).IsRequired();
            entity.Property(x => x.RolesBefore).IsRequired();
            entity.Property(x => x.RolesAfter).IsRequired();
            entity.Property(x => x.Reason).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.StaffId });
            entity.HasIndex(x => new { x.TenantId, x.ChangeRequestId }).IsUnique().HasFilter("change_request_id IS NOT NULL"); // 1つの申請は1回だけ適用する
            entity.HasOne<StaffChangeRequest>().WithMany().HasForeignKey(x => new { x.TenantId, x.ChangeRequestId, x.ChangedBy })
                .HasPrincipalKey(q => new { q.TenantId, q.Id, q.RequestedBy }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ApprovedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<StaffRecord>().WithMany().HasForeignKey(x => new { x.TenantId, x.StaffId })
                .HasPrincipalKey(s => new { s.TenantId, s.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ChangedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UserUsageChange>(entity =>
        {
            // 制約は docs/specs/staff-administration.md 5.5。CHECK は NULL で素通りしないよう、NULL になれる列は IS NULL・IS NOT NULL で書く。
            // 承認つきの変更が指す決定への外部キーは、移行 StaffChangeApproval の SQL（StaffChangeDecision の説明）。
            entity.ToTable("user_usage_change", t =>
            {
                t.HasCheckConstraint("ck_user_usage_change_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                t.HasCheckConstraint("ck_user_usage_change_revision", "revision >= 1");
                t.HasCheckConstraint("ck_user_usage_change_transition",
                    "(status_before, status_after) IN (('active', 'suspended'), ('suspended', 'active'), ('suspended', 'disabled'), ('active', 'disabled'), ('disabled', 'active'))");
                t.HasCheckConstraint("ck_user_usage_change_actor",
                    "(actor_kind = 'user' AND changed_by IS NOT NULL) OR (actor_kind = 'operator' AND changed_by IS NULL)");
                t.HasCheckConstraint("ck_user_usage_change_approval_kind", "approval_kind IN ('not_required', 'other_admin', 'self', 'operator')");
                t.HasCheckConstraint("ck_user_usage_change_operator", "(actor_kind = 'operator') = (approval_kind = 'operator')");
                t.HasCheckConstraint("ck_user_usage_change_not_required",
                    "approval_kind <> 'not_required' OR (status_before, status_after) IN (('active', 'suspended'), ('suspended', 'active'), ('suspended', 'disabled'))");
                t.HasCheckConstraint("ck_user_usage_change_approval",
                    "(approval_kind IN ('not_required', 'operator') AND change_request_id IS NULL AND approved_by IS NULL) "
                    + "OR (approval_kind = 'other_admin' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by <> changed_by) "
                    + "OR (approval_kind = 'self' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by = changed_by)");
                t.HasCheckConstraint("ck_user_usage_change_reason", reason);
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.UserId).HasConversion(userId).IsRequired();
            entity.Property(x => x.ChangedBy).HasConversion(userId);
            entity.Property(x => x.ApprovedBy).HasConversion(userId);
            entity.Property(x => x.StatusBefore).IsRequired();
            entity.Property(x => x.StatusAfter).IsRequired();
            entity.Property(x => x.ActorKind).IsRequired();
            entity.Property(x => x.ApprovalKind).IsRequired();
            entity.Property(x => x.Reason).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.UserId, x.Revision }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ChangeRequestId }).IsUnique().HasFilter("change_request_id IS NOT NULL"); // 1つの申請は1回だけ適用する
            entity.HasOne<StaffChangeRequest>().WithMany().HasForeignKey(x => new { x.TenantId, x.ChangeRequestId, x.ChangedBy })
                .HasPrincipalKey(q => new { q.TenantId, q.Id, q.RequestedBy }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.UserId })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ChangedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ApprovedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AuthorizationDenial>(entity =>
        {
            entity.ToTable("authorization_denial", t =>
                t.HasCheckConstraint("ck_authorization_denial_operation", "operation ~ '^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$' AND char_length(operation) <= 100"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).UseIdentityAlwaysColumn();
            entity.Property(x => x.ActorUserId).HasConversion(userId).IsRequired();
            entity.Property(x => x.Operation).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.OccurredAt });
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ActorUserId })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PermissionSettingRecord>(entity =>
        {
            entity.ToTable("permission_setting", t =>
            {
                t.HasCheckConstraint("ck_permission_setting_key", KeyFormat);
                t.HasCheckConstraint("ck_permission_setting_value", "value IS NULL OR jsonb_typeof(value) IN ('boolean', 'number', 'string', 'array', 'object')");
                t.HasCheckConstraint("ck_permission_setting_revision", "revision >= 1");
            });
            entity.HasKey(x => new { x.TenantId, x.Key });
            entity.Property(x => x.Value).HasColumnType("jsonb");
            entity.Property(x => x.UpdatedBy).HasConversion(userId).IsRequired();
        });

        modelBuilder.Entity<PermissionSettingChange>(entity =>
        {
            entity.ToTable("permission_setting_change", t =>
            {
                t.HasCheckConstraint("ck_permission_setting_change_key", KeyFormat);
                t.HasCheckConstraint("ck_permission_setting_change_reason", reason);
                t.HasCheckConstraint("ck_permission_setting_change_revision", "revision >= 1");
                t.HasCheckConstraint("ck_permission_setting_change_approval", StaffChangeModel.ApprovalCheck("approval_kind = 'before_approval'"));
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).UseIdentityAlwaysColumn();
            entity.Property(x => x.Key).IsRequired();
            entity.Property(x => x.OldValue).HasColumnType("jsonb");
            entity.Property(x => x.NewValue).HasColumnType("jsonb");
            entity.Property(x => x.Reason).IsRequired();
            entity.Property(x => x.ChangedBy).HasConversion(userId).IsRequired();
            entity.Property(x => x.ApprovedBy).HasConversion(userId);
            entity.Property(x => x.ApprovalKind).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.Key });
            entity.HasIndex(x => new { x.TenantId, x.ChangeRequestId }).IsUnique().HasFilter("change_request_id IS NOT NULL"); // 1つの申請は1回だけ適用する
            entity.HasOne<StaffChangeRequest>().WithMany().HasForeignKey(x => new { x.TenantId, x.ChangeRequestId, x.ChangedBy })
                .HasPrincipalKey(q => new { q.TenantId, q.Id, q.RequestedBy }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ChangedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ApprovedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>
/// 資格情報の状態の符号（docs/specs/tenant-export.md 6.3.1節）。DB の CHECK と同じ一覧。
/// </summary>
internal static class CredentialStatuses
{
    /// <summary>有効（パスワードを持つ。今までの利用者はすべてこれ）。</summary>
    public const string Active = "active";

    /// <summary>取り込んだ利用者の、再発行を待つ状態（ログインできない。パスワードと鍵の両方はそろっていない）。</summary>
    public const string AwaitingReissue = "awaiting_reissue";

    /// <summary>
    /// 未発行（API で登録したが、パスワードと鍵がまだそろっていない。#84、staff-administration.md 5.1・8.2。ログインできない）。登録だけが作り、
    /// 一度有効になったら戻らない。<see cref="AwaitingReissue"/> と分けるのは、取り込んだ管理者を戻す運用者のコマンドを、普通の医療機関で使えなくするため。
    /// </summary>
    public const string NotIssued = "not_issued";

    /// <summary>再発行を待つ利用者・未発行の利用者に、パスワードと鍵の両方がそろったら有効にする（そろえた操作と同じトランザクションで。6.3.1節、8.2）。</summary>
    public static void CompleteIfReady(UserAccount user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (user.CredentialStatus is AwaitingReissue or NotIssued && user.PasswordHash is not null && user.SecondFactorSecret is not null)
        {
            user.CredentialStatus = Active;
        }
    }
}

/// <summary>利用状態の符号（docs/specs/staff-administration.md 4.1）。DB の CHECK と同じ一覧。</summary>
internal static class UsageStatuses
{
    /// <summary>有効。</summary>
    public const string Active = "active";

    /// <summary>利用停止（一時的。ログインできない。「数える管理者」には数える）。</summary>
    public const string Suspended = "suspended";

    /// <summary>無効（もう使わない。「数える管理者」に数えない）。</summary>
    public const string Disabled = "disabled";

    public const string SqlList = $"'{Active}', '{Suspended}', '{Disabled}'";

    public static bool IsKnown(string? value) => value is Active or Suspended or Disabled;
}

/// <summary>
/// 利用者（ログインの単位）。access.user_account。行単位のセキュリティがかかる（移行の SQL）。
/// 利用者IDの一意は医療機関の中だけ（<c>UNIQUE (tenant_id, login_id)</c>）。
/// 職種と権限は、利用者に結びつく職員（<see cref="StaffRecord"/>）が持つ（#85）。職員のない利用者は、コミットのときに DB が拒む
/// （制約トリガー trg_user_account_requires_staff。移行の SQL。#84、staff-administration.md 5.7）。
/// 2つ目の要素の秘密の鍵は、照合のために元の値で持つ（パスワードと違い、ハッシュにできない）。DB の権限で守る【限界。authentication.md 9節】。
/// </summary>
internal sealed class UserAccount : ITenantScoped
{
    public UserId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required LoginId LoginId { get; set; }

    public required string DisplayName { get; set; }

    /// <summary>パスワードのハッシュ値。取り込んだ利用者は再発行されるまで、登録した利用者は最初の再設定まで持たない（tenant-export.md 6.3.1節、staff-administration.md 8.2）。</summary>
    public string? PasswordHash { get; set; }

    /// <summary>資格情報の状態（<see cref="CredentialStatuses"/>）。再発行を待つ状態は取り込みだけ、未発行は登録だけが作る。</summary>
    public string CredentialStatus { get; set; } = CredentialStatuses.Active;

    /// <summary>管理者が再設定した後、本人が新しいパスワードを決めるまで true（NFR-006 の2）。</summary>
    public bool MustChangePassword { get; set; }

    /// <summary>再設定の仮の値の有効期限（<see cref="MustChangePassword"/> のときだけ値がある）。</summary>
    public DateTimeOffset? TemporaryUntil { get; set; }

    public byte[]? SecondFactorSecret { get; set; }

    /// <summary>
    /// いまの2つ目の要素の鍵を登録した管理者（管理者が登録したときだけ。初期の管理者・解除の後は null）。
    /// 同じ管理者が仮のパスワードも発行して、1人でなりすませる状態を作らせないために使う（#85）。
    /// </summary>
    public UserId? SecondFactorEnrolledBy { get; set; }

    /// <summary>いま有効な仮のパスワードを発行した管理者（<see cref="MustChangePassword"/> のときだけ値がある）。</summary>
    public UserId? TemporaryIssuedBy { get; set; }

    /// <summary>最後に使ったワンタイムコードの刻み。これ以前の刻みのコードは使えない（使い回しの防止）。</summary>
    public long? SecondFactorLastStep { get; set; }

    /// <summary>
    /// なじみのない接続元からの失敗の合計（authentication.md 12.5節）。数え始め（<see cref="UnfamiliarWindowStartedAt"/>）から
    /// auth.lockout_duration の間に設定の回数の2倍に達したら、なじみのない接続元からのログインを止める（<see cref="UnfamiliarLockedUntil"/>）。
    /// 接続元ごとの続けての失敗とロックは access.login_source_state（EF のモデルの外。移行 LoginEntranceProtection の SQL で作る）。
    /// </summary>
    public int UnfamiliarFailureCount { get; set; }

    public DateTimeOffset? UnfamiliarWindowStartedAt { get; set; }

    public DateTimeOffset? UnfamiliarLockedUntil { get; set; }

    /// <summary>利用状態（<see cref="UsageStatuses"/>。docs/specs/staff-administration.md 4.1）。変えるときは <see cref="UserUsageChange"/> を同じトランザクションで足す。</summary>
    public string UsageStatus { get; set; } = UsageStatuses.Active;

    /// <summary>利用状態の版番号（変えるたびに1つ増やす。履歴の最後の行の版番号と同じ）。</summary>
    public int UsageRevision { get; set; }

    /// <summary>
    /// 資格情報の版番号（5.1節）。再設定、2つ目の要素の登録・再登録・解除、本人のパスワードの変更、運用者の再発行のたびに1つ増やす。
    /// ログインのときのハッシュ値の作り直しと、失敗・ロックでは増やさない。
    /// </summary>
    public int CredentialRevision { get; set; }

    /// <summary>最後にログインに成功した時刻。</summary>
    public DateTimeOffset? LastLoginAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

internal enum SessionKind
{
    /// <summary>業務画面に進めるセッション。</summary>
    Full,

    /// <summary>再設定の後、新しいパスワードを決めることだけができるセッション（NFR-006 の2）。</summary>
    PasswordChange,
}

/// <summary>
/// サーバーのセッション。access.session。ロック（<see cref="LockedAt"/>）と失効（<see cref="EndedAt"/>）をサーバーが持つ
/// （web-shell.md 3節の必須事項1・2）。無操作の時刻（<see cref="LastActivityAt"/>）は業務のAPIの要求でだけ進める（必須事項3）。
/// </summary>
internal sealed class SessionRecord : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public UserId UserId { get; set; }

    public SessionKind Kind { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastActivityAt { get; set; }

    public DateTimeOffset? LockedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    public string? EndReason { get; set; }
}

/// <summary>
/// 認証の出来事の記録（access.auth_event。追記だけ：zero_app には INSERT と SELECT だけを与える）。
/// 監査のモジュール（#86）の auth の連鎖ができるまでの置き場所で、#86 で連鎖に移す（authentication.md 6節）。
/// 入力されたパスワード・ワンタイムコード・秘密の鍵・利用者IDとして打たれた文字列は入れない。
/// </summary>
internal sealed class AuthEvent : ITenantScoped
{
    public static readonly string[] Actions =
    [
        "login.succeeded", "login.failed", "logout", "session.locked", "session.expired",
        "account.lockout", "account.unlock",
        "second_factor.enrol", "second_factor.replace", "second_factor.remove",
        "password.changed", "password.change_failed", "password.reset",
        "initial_admin.created",
        ImportedAdminReissued,
    ];

    /// <summary>運用者が、取り込んだ管理者を戻した（tenant-export.md 6.3.2節）。本人とほかの管理者への知らせにも出る（staff-administration.md 9節）。</summary>
    public const string ImportedAdminReissued = "imported_admin.reissued";

    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public DateTimeOffset OccurredAt { get; set; }

    public required string Action { get; set; }

    /// <summary>対象の利用者（存在する利用者のときだけ）。</summary>
    public UserId? SubjectUserId { get; set; }

    /// <summary>操作した利用者（管理者の操作のとき）。</summary>
    public UserId? ActorUserId { get; set; }

    public Guid? SessionId { get; set; }

    public Guid? PasswordResetId { get; set; }

    /// <summary>接続元（NFR-016 の1）。</summary>
    public string? ClientAddress { get; set; }

    /// <summary>失敗のロックとその解除の範囲（12.9節）。管理者の解除・再設定での解除は null（すべて）。ほかの出来事では null。</summary>
    public LockoutScope? LockoutScope { get; set; }
}

/// <summary>失敗のロックの範囲（authentication.md 12.5節）。</summary>
internal enum LockoutScope
{
    /// <summary>その接続元からのその利用者のログイン。</summary>
    Source,

    /// <summary>なじみのない接続元からのその利用者のログイン。</summary>
    Unfamiliar,
}

/// <summary>
/// 管理者によるパスワードの再設定の記録（NFR-006 の1。access.password_reset。追記だけ）。本人確認の方法を残す。
/// 仮の値そのものは入れない（ハッシュにして利用者の行に入れる）。
/// </summary>
internal sealed class PasswordResetRecord : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public UserId UserId { get; set; }

    public UserId ResetBy { get; set; }

    public required string IdentityVerificationMethod { get; set; }

    public DateTimeOffset ResetAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>
/// 2つ目の要素の登録・再登録・解除の記録（access.second_factor_change。追記だけ。#84 の実装C、docs/specs/staff-administration.md 5.8）。
/// だれが・だれの・何を・どう本人を確かめて行ったか。鍵は入れない。本人確認の方法は自由入力なので、ログ・監査ログには出さない。
/// </summary>
internal sealed class SecondFactorChange : ITenantScoped
{
    /// <summary>鍵のない人への登録（解除の後も含む）。</summary>
    public const string Enrolled = "enrolled";

    /// <summary>鍵のある人への登録（新しい鍵に替えた）。</summary>
    public const string ReEnrolled = "re_enrolled";

    public const string Removed = "removed";

    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public UserId UserId { get; set; }

    public required string Kind { get; set; }

    /// <summary>行った管理者（運用者のコマンドなら null）。</summary>
    public UserId? ChangedBy { get; set; }

    /// <summary>本人確認の方法（管理者による登録・再登録で必須。1〜200文字）。</summary>
    public string? IdentityVerificationMethod { get; set; }

    /// <summary>
    /// 運用者のコマンドが鍵を出したときの、理由の行（<see cref="OperatorAccountAction"/>）。指す行が、同じ人の、復旧（recovered）の行であることは、
    /// 移行 OperatorAccountActions の SQL の外部キー（<c>(tenant_id, operator_action_id, user_id, operator_action_kind)</c>）で守る。
    /// EF のモデルにないので、理由の行を先に保存する。
    /// </summary>
    public Guid? OperatorActionId { get; set; }

    /// <summary>DB が計算する列（書けない）。理由の行を指すときは、いつも recovered。</summary>
    public string? OperatorActionKind { get; private set; }

    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>
/// 運用者が、ロックの解除（<c>--unlock-user</c>）か管理者の復旧（<c>--recover-admin</c>）を行った記録と理由（access.operator_account_action。追記だけ。
/// #84 の実装D、docs/specs/staff-administration.md 5.10）。1回のコマンドで1行。監査ログはこの行を対象として指す。
/// zero_app には SELECT だけを与える：アプリの接続を奪っても、運用者が行ったように見せる行を足せない。行った個人は、運用の記録に書く（12節）。
/// 理由と接続元は、ログ・監査ログには出さない。
/// </summary>
internal sealed class OperatorAccountAction : ITenantScoped
{
    public const string Unlocked = "unlocked";
    public const string Recovered = "recovered";

    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    /// <summary>対象の人。</summary>
    public UserId UserId { get; set; }

    public required string Kind { get; set; }

    /// <summary><c>--trust-source</c> で認めた接続元（<see cref="SourceKey"/> の形）。解除のときだけ。</summary>
    public System.Net.IPNetwork? TrustedSource { get; set; }

    public required string Reason { get; set; }

    public DateTimeOffset PerformedAt { get; set; }
}

/// <summary>
/// 医療機関ごとの認証の設定（access.auth_setting。NULL は既定値）。設定のモジュール（tenant-settings.md、ADR-0014）ができるまでの
/// 仮の置き場所で、値の範囲は tenant-settings.md 7.2 のとおり CHECK 制約で守る。zero_app は追加と更新だけで、変更は <see cref="AuthSettingChange"/> に残る。
/// </summary>
internal sealed class AuthSettingRecord : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public int? LockoutFailureCount { get; set; }

    public int? LockoutDurationMinutes { get; set; }

    public int? IdleLockAfterMinutes { get; set; }
}

/// <summary>
/// 職員（access.staff）。利用者1人に1人（<c>UNIQUE (tenant_id, user_id)</c>）。職種（REQ-701 の4：複数を持てる）は名前の配列で持ち、
/// 名前の一覧と重なりがないことを CHECK 制約で守る（access.text_array_is_distinct は移行の SQL で作る関数）。
/// 職種の変更は <see cref="StaffRoleChange"/> に残す。職種が空の職員は、どの操作も行えない（NFR-008 の3）。
/// どの利用者の職員か、だれが・どの要求で登録したかは、作った後に変えられない（トリガー trg_staff_origin_immutable。移行の SQL。#84）。
/// </summary>
internal sealed class StaffRecord : ITenantScoped
{
    public StaffId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public UserId UserId { get; set; }

    public string[] Roles { get; set; } = [];

    /// <summary>職種の版番号（変えるたびに1つ増やす。変更の記録の行数と同じ。staff-administration.md 5.2）。</summary>
    public int RolesRevision { get; set; }

    /// <summary>API で登録した人（#84 の実装C、5.2）。運用者が作った人と、この項目より前の人は null。登録の後は変えない。</summary>
    public UserId? RegisteredBy { get; set; }

    /// <summary>登録の要求の番号（二重送信の照らし。書き出さない）。</summary>
    public Guid? RegisterRequestId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// 職種の変更の記録（REQ-701 の3。access.staff_role_change。追記だけ：zero_app には INSERT と SELECT だけ）。
/// 申請した管理者（<see cref="ChangedBy"/>）・承認した管理者・適用した日時・変更前後の職種・理由を残す（staff-administration.md 5.4）。
/// 理由は自由入力なのでログには出さない（tenant-settings.md 5.1 と同じ）。承認の種類「この仕組みより前」の新しい行をアプリの接続から拒むトリガーと、
/// 決定への外部キーは、移行 StaffChangeApproval の SQL で作っている。
/// </summary>
internal sealed class StaffRoleChange : ITenantScoped
{
    public long Id { get; set; }

    public TenantId TenantId { get; private set; }

    public StaffId StaffId { get; set; }

    public UserId ChangedBy { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public string[] RolesBefore { get; set; } = [];

    public string[] RolesAfter { get; set; } = [];

    public required string Reason { get; set; }

    public Guid? ChangeRequestId { get; set; }

    public UserId? ApprovedBy { get; set; }

    /// <summary><see cref="ApprovalKinds.OtherAdmin"/>・<see cref="ApprovalKinds.Self"/>・<see cref="ApprovalKinds.BeforeApproval"/>。</summary>
    public required string ApprovalKind { get; set; }
}

/// <summary>
/// 利用状態の変更の履歴（access.user_usage_change。追記だけ：zero_app には INSERT と SELECT だけ。docs/specs/staff-administration.md 5.5）。
/// 監査ログはこの行を対象として指す。理由は自由入力なのでログ・監査ログには出さない。
/// </summary>
internal sealed class UserUsageChange : ITenantScoped
{
    public const string ActorUser = "user";
    public const string ActorOperator = "operator";
    public const string ApprovalNotRequired = "not_required";
    public const string ApprovalOtherAdmin = "other_admin";
    public const string ApprovalSelf = "self";
    public const string ApprovalOperator = "operator";

    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public UserId UserId { get; set; }

    /// <summary>適用した後の <see cref="UserAccount.UsageRevision"/>。</summary>
    public int Revision { get; set; }

    public required string StatusBefore { get; set; }

    public required string StatusAfter { get; set; }

    public required string ActorKind { get; set; }

    /// <summary>操作した利用者（運用者のコマンドなら null）。</summary>
    public UserId? ChangedBy { get; set; }

    public required string ApprovalKind { get; set; }

    public Guid? ChangeRequestId { get; set; }

    public UserId? ApprovedBy { get; set; }

    public required string Reason { get; set; }

    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>
/// 権限で拒んだ操作の記録（REQ-701 の5：誰が・いつ・何を。access.authorization_denial。追記だけ）。
/// 要求の本文・パスの値（患者IDなど）は入れず、操作の識別子だけを残す。監査のモジュール（#86）ができたら監査ログに移す。
/// </summary>
internal sealed class AuthorizationDenial : ITenantScoped
{
    public long Id { get; set; }

    public TenantId TenantId { get; private set; }

    public UserId ActorUserId { get; set; }

    public required string Operation { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>接続元（NFR-016 の1）。</summary>
    public string? ClientAddress { get; set; }
}

/// <summary>
/// 区分 Permission の設定のいまの値（access.permission_setting。tenant-settings.md 4.1 の setting_values と同じ形）。
/// 設定のモジュール（ADR-0014）ができるまでの仮の置き場所。値（jsonb）は DB では型だけを確かめ、意味の検証は読むときと書くときにアプリが行う
/// （DB を直接書き換えた不正な値は、読むときに「読めないときの値」＝広げない、になる。4.4）。NULL は既定値。
/// </summary>
internal sealed class PermissionSettingRecord : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public required string Key { get; set; }

    public string? Value { get; set; }

    public long Revision { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public UserId UpdatedBy { get; set; }
}

/// <summary>
/// 設定の変更の記録（access.permission_setting_change。追記だけ。tenant-settings.md 4.1 の setting_changes の一部）。
/// 変えるには申請と承認が要る（#84 の実装F、staff-administration.md 5.9）。承認の仕組みより前の行は <see cref="ApprovalKinds.BeforeApproval"/> で、
/// 新しくは入れられない（移行 SecuritySettings のトリガー）。決定への外部キーは <see cref="StaffChangeDecision"/> の説明のとおり移行の SQL。
/// </summary>
internal sealed class PermissionSettingChange : ITenantScoped
{
    public long Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string Key { get; set; }

    public string? OldValue { get; set; }

    public string? NewValue { get; set; }

    public required string Reason { get; set; }

    public long Revision { get; set; }

    /// <summary>申請した人。</summary>
    public UserId ChangedBy { get; set; }

    /// <summary>適用した時刻。</summary>
    public DateTimeOffset ChangedAt { get; set; }

    public Guid? ChangeRequestId { get; set; }

    public UserId? ApprovedBy { get; set; }

    public required string ApprovalKind { get; set; }
}

/// <summary>利用者IDと DB の text の変換。読み込みでも形式を確かめる。</summary>
internal sealed class LoginIdConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<LoginId, string>(id => id.Value, value => LoginId.Parse(value));

/// <summary>ロックの範囲と DB の text の変換（CHECK 制約の値 'source'・'unfamiliar'）。</summary>
internal sealed class LockoutScopeConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<LockoutScope, string>(
    scope => scope == LockoutScope.Source ? "source" : "unfamiliar",
    value => value == "source" ? LockoutScope.Source : LockoutScope.Unfamiliar);

/// <summary>dotnet ef で移行ファイルを作るときだけ使う。実際のDBには接続しない。</summary>
internal sealed class AccessDbContextDesignTimeFactory : IDesignTimeDbContextFactory<AccessDbContext>
{
    public AccessDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AccessDbContext>();
        AccessDbContext.Configure(options, "Host=localhost;Database=design_time_only");
        return new AccessDbContext(options.Options);
    }
}
