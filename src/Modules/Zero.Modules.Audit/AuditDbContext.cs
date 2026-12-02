using System.Net;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Audit;

/// <summary>
/// 監査の表（audit スキーマ。docs/specs/audit-integrity-chain.md 3.1・3.3節）。すべて医療機関で分ける表で、行単位のセキュリティがかかる
/// （移行で EnableTenantIsolation を呼ぶ）。zero_app には INSERT と SELECT だけを与える（移行の SQL。NFR-017 の1）。
/// 記録の書き込みは並べ方とロックの順序を守るため EF を通さず <see cref="AuditRecorder"/> が SQL で行う。EF は検索と設定の読み書きに使う。
/// </summary>
internal sealed class AuditDbContext : TenantScopedDbContext
{
    public AuditDbContext(DbContextOptions<AuditDbContext> options, TenantScope scope)
        : base(options, scope)
    {
    }

    /// <summary>移行と、移行ファイルを作るときだけに使う。照会と保存はできない。</summary>
    internal AuditDbContext(DbContextOptions<AuditDbContext> options)
        : base(options)
    {
    }

    public DbSet<AuditEntryRow> Entries => Set<AuditEntryRow>();

    public DbSet<ChainCheckpointRow> Checkpoints => Set<ChainCheckpointRow>();

    public DbSet<AuditSettingChangeRow> SettingChanges => Set<AuditSettingChangeRow>();

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", AuditModule.Schema))
            .UseSnakeCaseNamingConvention();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<UserId>().HaveConversion<GuidIdentifierValueConverter<UserId>>();
        configurationBuilder.Properties<PatientId>().HaveConversion<GuidIdentifierValueConverter<PatientId>>();
    }

    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(AuditModule.Schema);

        modelBuilder.Entity<AuditEntryRow>(entity =>
        {
            entity.ToTable("audit_entry", t =>
            {
                t.HasCheckConstraint("ck_audit_entry_chain_kind", "chain_kind IN ('audit', 'auth')");
                t.HasCheckConstraint("ck_audit_entry_chain_seq", "chain_seq >= 1");
                t.HasCheckConstraint("ck_audit_entry_actor_kind", "actor_kind IN ('staff', 'system', 'emergency', 'anonymous')");
                t.HasCheckConstraint(
                    "ck_audit_entry_actor_user",
                    "(actor_kind IN ('staff', 'emergency') AND actor_user_id IS NOT NULL) OR (actor_kind IN ('system', 'anonymous') AND actor_user_id IS NULL)");
                t.HasCheckConstraint("ck_audit_entry_action", "char_length(action) BETWEEN 1 AND 100");
                t.HasCheckConstraint("ck_audit_entry_outcome", "outcome IN ('succeeded', 'denied', 'failed')");
                t.HasCheckConstraint("ck_audit_entry_target", "(target_type IS NULL) = (target_id IS NULL)");
                t.HasCheckConstraint("ck_audit_entry_target_type", "target_type IS NULL OR target_type ~ '^[a-z][a-z0-9_]{0,63}$'");
                t.HasCheckConstraint("ck_audit_entry_purpose", "purpose IS NULL OR purpose IN ('disclosure_request', 'referral', 'other')");
                t.HasCheckConstraint(
                    "ck_audit_entry_access_reason",
                    "access_reason IS NULL OR access_reason IN ('emergency_contact', 'result_followup', 'document_preparation', 'visit_preparation', 'other')");
                t.HasCheckConstraint("ck_audit_entry_format_version", "format_version = 1");
                t.HasCheckConstraint("ck_audit_entry_prev_hash", "octet_length(prev_hash) = 32");
                t.HasCheckConstraint("ck_audit_entry_entry_hash", "octet_length(entry_hash) = 32");
                t.HasCheckConstraint("ck_audit_entry_first_prev_hash", "chain_seq > 1 OR prev_hash = decode(repeat('00', 32), 'hex')");
            });
            entity.HasKey(x => new { x.TenantId, x.ChainKind, x.ChainSeq });
            // 一意は医療機関の中で（tenant-isolation.md 4.3節：一意制約の先頭は tenant_id）。全体で一意にすると、追加の重なりの
            // 失敗から、別の医療機関に同じIDの記録があるかを推し量れる（#86 で決めた。設計メモ 12節）。
            entity.HasIndex(x => new { x.TenantId, x.EntryId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ChainKind, x.OccurredAt });
            entity.HasIndex(x => new { x.TenantId, x.PatientId });
            entity.HasIndex(x => new { x.TenantId, x.ActorUserId });
            entity.Property(x => x.ChainKind).IsRequired();
            entity.Property(x => x.ActorKind).IsRequired();
            entity.Property(x => x.Action).IsRequired();
            entity.Property(x => x.Outcome).IsRequired();
            entity.Property(x => x.ClientAddress).HasColumnType("inet");
            entity.Property(x => x.PrevHash).IsRequired();
            entity.Property(x => x.EntryHash).IsRequired();
        });

        modelBuilder.Entity<ChainCheckpointRow>(entity =>
        {
            entity.ToTable("chain_checkpoint", t =>
            {
                t.HasCheckConstraint("ck_chain_checkpoint_chain_kind", "chain_kind IN ('audit', 'auth')");
                t.HasCheckConstraint("ck_chain_checkpoint_chain_seq", "chain_seq >= 1");
                t.HasCheckConstraint("ck_chain_checkpoint_entry_hash", "octet_length(entry_hash) = 32");
                t.HasCheckConstraint("ck_chain_checkpoint_format_version", "format_version = 1");
            });
            entity.HasKey(x => new { x.TenantId, x.ChainKind, x.ChainSeq });
            entity.Property(x => x.ChainKind).IsRequired();
            entity.Property(x => x.EntryHash).IsRequired();
        });

        modelBuilder.Entity<AuditSettingChangeRow>(entity =>
        {
            entity.ToTable("setting_change", t =>
            {
                t.HasCheckConstraint("ck_setting_change_key", "key ~ '^audit\\.[a-z][a-z0-9_.]{0,99}$'");
                t.HasCheckConstraint("ck_setting_change_revision", "revision >= 1");
                t.HasCheckConstraint("ck_setting_change_reason", "btrim(reason) <> '' AND char_length(reason) <= 500");
                t.HasCheckConstraint("ck_setting_change_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
            });
            entity.HasKey(x => new { x.TenantId, x.Key, x.Revision });
            entity.HasIndex(x => x.Id).IsUnique();
            entity.Property(x => x.Key).IsRequired();
            entity.Property(x => x.Value).HasColumnType("jsonb");
            entity.Property(x => x.Reason).IsRequired();
        });
    }
}

/// <summary>監査の記録の1行（3.1節）。列の順は並べ方（3.2節）の順。書き込みは <see cref="AuditRecorder"/> だけ。</summary>
internal sealed class AuditEntryRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public required string ChainKind { get; init; }

    public long ChainSeq { get; init; }

    public Guid EntryId { get; init; }

    public DateTimeOffset OccurredAt { get; init; }

    public required string ActorKind { get; init; }

    public UserId? ActorUserId { get; init; }

    public required string Action { get; init; }

    public required string Outcome { get; init; }

    public PatientId? PatientId { get; init; }

    public string? TargetType { get; init; }

    public Guid? TargetId { get; init; }

    public string? Purpose { get; init; }

    public string? AccessReason { get; init; }

    public IPAddress? ClientAddress { get; init; }

    public Guid CorrelationId { get; init; }

    public short FormatVersion { get; init; }

    public required byte[] PrevHash { get; init; }

    public required byte[] EntryHash { get; init; }
}

/// <summary>移行ファイルを作るとき（dotnet ef）だけに使う。DB にはつながない。</summary>
internal sealed class AuditDbContextDesignTimeFactory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<AuditDbContext>
{
    public AuditDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AuditDbContext>();
        AuditDbContext.Configure(options, "Host=localhost;Database=design_time_only");
        return new AuditDbContext(options.Options);
    }
}

/// <summary>要約値（3.3節）。</summary>
internal sealed class ChainCheckpointRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public required string ChainKind { get; init; }

    public long ChainSeq { get; init; }

    public required byte[] EntryHash { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public short FormatVersion { get; init; }
}

/// <summary>
/// 監査の設定の変更（追記だけ。最も新しい revision がいまの値）。値が null は既定値に戻したこと。
/// 理由（自由記述）はここにだけ残し、監査ログには入れない（監査ログは target_id でこの行の id を指す。tenant-settings.md 5.1）。
/// </summary>
internal sealed class AuditSettingChangeRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public Guid Id { get; init; }

    public required string Key { get; init; }

    public long Revision { get; init; }

    public string? Value { get; init; }

    public required string Reason { get; init; }

    public UserId ChangedBy { get; init; }

    public DateTimeOffset ChangedAt { get; init; }
}
