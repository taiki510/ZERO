using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Access;

/// <summary>
/// 認証の表（access スキーマ。docs/specs/authentication.md 4節）。すべて医療機関で分ける表で、行単位のセキュリティがかかる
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

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", AccessModule.Schema))
            .UseSnakeCaseNamingConvention();

    /// <summary>利用者IDは最初から文字列の列として扱う（エンティティとして見つけられないように、規約より前に変換を決める）。</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<LoginId>().HaveConversion<LoginIdConverter>();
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
                t.HasCheckConstraint("ck_user_account_failed_count", "failed_count >= 0");
                t.HasCheckConstraint("ck_user_account_temporary", "(must_change_password AND temporary_until IS NOT NULL) OR (NOT must_change_password AND temporary_until IS NULL)");
                t.HasCheckConstraint("ck_user_account_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasConversion(userId).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.LoginId).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.LoginId }).IsUnique();
            entity.Property(x => x.DisplayName).IsRequired();
            entity.Property(x => x.PasswordHash).IsRequired();
            entity.Property(x => x.CreatedAt).IsRequired();
        });

        modelBuilder.Entity<SessionRecord>(entity =>
        {
            entity.ToTable("session", t =>
            {
                t.HasCheckConstraint("ck_session_kind", "kind IN ('full', 'password_change')");
                t.HasCheckConstraint("ck_session_end_reason", "end_reason IN ('logout', 'idle', 'absolute', 'replaced', 'password_reset', 'password_changed', 'tenant_inactive')");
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
            entity.ToTable("auth_event", t => t.HasCheckConstraint("ck_auth_event_action", $"action IN ({string.Join(", ", AuthEvent.Actions.Select(a => $"'{a}'"))})"));
            entity.HasKey(x => x.Id);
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
    }
}

/// <summary>
/// 利用者（ログインの単位）。access.user_account。行単位のセキュリティがかかる（移行の SQL）。
/// 利用者IDの一意は医療機関の中だけ（<c>UNIQUE (tenant_id, login_id)</c>）。
/// 管理者かどうか（<see cref="IsAdmin"/>）は、操作ごとの権限（#85）ができるまでの仮の印。
/// 2つ目の要素の秘密の鍵は、照合のために元の値で持つ（パスワードと違い、ハッシュにできない）。DB の権限で守る【限界。authentication.md 9節】。
/// </summary>
internal sealed class UserAccount : ITenantScoped
{
    public UserId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required LoginId LoginId { get; set; }

    public required string DisplayName { get; set; }

    public required string PasswordHash { get; set; }

    /// <summary>管理者が再設定した後、本人が新しいパスワードを決めるまで true（NFR-006 の2）。</summary>
    public bool MustChangePassword { get; set; }

    /// <summary>再設定の仮の値の有効期限（<see cref="MustChangePassword"/> のときだけ値がある）。</summary>
    public DateTimeOffset? TemporaryUntil { get; set; }

    public bool IsAdmin { get; set; }

    public byte[]? SecondFactorSecret { get; set; }

    /// <summary>最後に使ったワンタイムコードの刻み。これ以前の刻みのコードは使えない（使い回しの防止）。</summary>
    public long? SecondFactorLastStep { get; set; }

    public int FailedCount { get; set; }

    public DateTimeOffset? LockoutUntil { get; set; }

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
    ];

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
/// 医療機関ごとの認証の設定（access.auth_setting。NULL は既定値）。設定のモジュール（tenant-settings.md、ADR-0014）ができるまでの
/// 仮の置き場所で、値の範囲は tenant-settings.md 7.2 のとおり CHECK 制約で守る。zero_app は読むだけ（変えるのは運用者）。
/// </summary>
internal sealed class AuthSettingRecord : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public int? LockoutFailureCount { get; set; }

    public int? LockoutDurationMinutes { get; set; }

    public int? IdleLockAfterMinutes { get; set; }
}

/// <summary>利用者IDと DB の text の変換。読み込みでも形式を確かめる。</summary>
internal sealed class LoginIdConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<LoginId, string>(id => id.Value, value => LoginId.Parse(value));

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
