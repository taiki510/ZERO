using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Patients;

/// <summary>
/// 患者のモジュールの表（patients スキーマ。docs/specs/patients.md 4節）。どの表も医療機関で分ける（行単位のセキュリティは移行の SQL で付ける）。
/// 追記だけの表（patient・demographics_version・registration_dismissed_candidate・correction_review_acknowledgement・identity_link・
/// identity_link_removal）には、zero_app に SELECT と INSERT だけを与える（移行の SQL）。
/// 移行の SQL で足すもの（EF のモデルには出ない）：関数 patients.damm_is_valid と患者番号の CHECK、行単位のセキュリティ、権限。
/// </summary>
internal sealed class PatientsDbContext : TenantScopedDbContext
{
    public PatientsDbContext(DbContextOptions<PatientsDbContext> options, TenantScope scope)
        : base(options, scope)
    {
    }

    /// <summary>移行と、移行ファイルを作るときだけに使う。</summary>
    internal PatientsDbContext(DbContextOptions<PatientsDbContext> options)
        : base(options)
    {
    }

    public DbSet<PatientRow> Patients => Set<PatientRow>();

    public DbSet<PatientNumberCounterRow> Counters => Set<PatientNumberCounterRow>();

    public DbSet<DemographicsVersionRow> Versions => Set<DemographicsVersionRow>();

    public DbSet<DismissedCandidateRow> DismissedCandidates => Set<DismissedCandidateRow>();

    public DbSet<ReviewAcknowledgementRow> ReviewAcknowledgements => Set<ReviewAcknowledgementRow>();

    public DbSet<IdentityLinkRow> IdentityLinks => Set<IdentityLinkRow>();

    public DbSet<IdentityLinkRemovalRow> IdentityLinkRemovals => Set<IdentityLinkRemovalRow>();

    // アレルギー・既往歴・他院の処方薬（#89、docs/specs/patient-background.md 4節）。どれも追記だけ。
    public DbSet<Background.BackgroundEntryRow> BackgroundEntries => Set<Background.BackgroundEntryRow>();

    public DbSet<Background.AllergyEntryVersionRow> AllergyVersions => Set<Background.AllergyEntryVersionRow>();

    public DbSet<Background.MedicalHistoryEntryVersionRow> MedicalHistoryVersions => Set<Background.MedicalHistoryEntryVersionRow>();

    public DbSet<Background.OutsideMedicationEntryVersionRow> OutsideMedicationVersions => Set<Background.OutsideMedicationEntryVersionRow>();

    public DbSet<Background.SectionEventRow> SectionEvents => Set<Background.SectionEventRow>();

    // 保険の記録（#90、docs/specs/insurance.md 4節）。どれも追記だけ。
    public DbSet<Insurance.InsuranceRow> Insurances => Set<Insurance.InsuranceRow>();

    public DbSet<Insurance.InsuranceVersionRow> InsuranceVersions => Set<Insurance.InsuranceVersionRow>();

    public DbSet<Insurance.InsuranceVerificationRow> InsuranceVerifications => Set<Insurance.InsuranceVerificationRow>();

    public DbSet<Insurance.InsuranceReviewAcknowledgementRow> InsuranceReviewAcknowledgements => Set<Insurance.InsuranceReviewAcknowledgementRow>();

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", PatientsModule.Schema))
            .UseSnakeCaseNamingConvention();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<PatientId>().HaveConversion<GuidIdentifierValueConverter<PatientId>>();
        configurationBuilder.Properties<StaffId>().HaveConversion<GuidIdentifierValueConverter<StaffId>>();
    }

    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(PatientsModule.Schema);

        modelBuilder.Entity<PatientRow>(entity =>
        {
            // 患者番号の CHECK（patient_number > 0 AND patients.damm_is_valid(patient_number)）は移行の SQL で足す（関数を先に作るため）。
            entity.ToTable("patient", t => t.HasCheckConstraint("ck_patient_duplicate_check", "duplicate_check IN ('no_candidates','registered_as_distinct')"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.RegisteredAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.PatientNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.RegistrationRequestId }).IsUnique();
        });

        modelBuilder.Entity<PatientNumberCounterRow>(entity =>
        {
            entity.ToTable("patient_number_counter", t => t.HasCheckConstraint("ck_patient_number_counter_last_body", "last_body >= 1"));
            entity.HasKey(x => x.TenantId);
        });

        modelBuilder.Entity<DemographicsVersionRow>(entity =>
        {
            entity.ToTable("demographics_version", t =>
            {
                t.HasCheckConstraint("ck_demographics_version_version", "version >= 1");
                t.HasCheckConstraint("ck_demographics_version_change_kind", "change_kind IN ('registration','contact_update','identity_correction')");
                t.HasCheckConstraint("ck_demographics_version_first_is_registration", "(version = 1) = (change_kind = 'registration')");
                t.HasCheckConstraint("ck_demographics_version_name", "char_length(name) BETWEEN 1 AND 100");
                t.HasCheckConstraint("ck_demographics_version_name_kana", "char_length(name_kana) BETWEEN 1 AND 100");
                t.HasCheckConstraint("ck_demographics_version_name_kana_key", "name_kana_key ~ '^[ァ-ヺー・]+$'");
                t.HasCheckConstraint("ck_demographics_version_birth_date", "birth_date >= DATE '1870-01-01'");
                t.HasCheckConstraint("ck_demographics_version_sex", "sex IN ('male','female','other','unknown')");
                t.HasCheckConstraint("ck_demographics_version_postal_code", "postal_code ~ '^[0-9]{7}$'");
                t.HasCheckConstraint("ck_demographics_version_address", "char_length(address) BETWEEN 1 AND 200");
                t.HasCheckConstraint("ck_demographics_version_phone", "phone ~ '^\\+?[0-9]{6,15}$'");
                t.HasCheckConstraint("ck_demographics_version_reason_required", "change_kind <> 'identity_correction' OR reason IS NOT NULL");
                t.HasCheckConstraint("ck_demographics_version_reason_not_on_registration", "change_kind <> 'registration' OR reason IS NULL");
                t.HasCheckConstraint("ck_demographics_version_reason_length", "reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 500");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.PatientId, x.Version });
            entity.HasAlternateKey(x => new { x.TenantId, x.PatientId, x.Version, x.ChangeKind });
            entity.HasOne<PatientRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.PatientId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.TenantId, x.NameKanaKey }).HasOperators("uuid_ops", "text_pattern_ops");
            entity.HasIndex(x => new { x.TenantId, x.BirthDate });
            entity.HasIndex(x => new { x.TenantId, x.Phone });
        });

        modelBuilder.Entity<DismissedCandidateRow>(entity =>
        {
            entity.ToTable("registration_dismissed_candidate", t => t.HasCheckConstraint("ck_registration_dismissed_candidate_distinct", "patient_id <> candidate_patient_id"));
            entity.HasKey(x => new { x.TenantId, x.PatientId, x.CandidatePatientId });
            entity.HasOne<PatientRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.PatientId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PatientRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.CandidatePatientId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ReviewAcknowledgementRow>(entity =>
        {
            entity.ToTable("correction_review_acknowledgement", t => t.HasCheckConstraint("ck_correction_review_acknowledgement_kind", "change_kind = 'identity_correction'"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.AcknowledgedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.PatientId, x.Version });
            entity.HasOne<DemographicsVersionRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.PatientId, x.Version, x.ChangeKind })
                .HasPrincipalKey(v => new { v.TenantId, v.PatientId, v.Version, v.ChangeKind })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IdentityLinkRow>(entity =>
        {
            entity.ToTable("identity_link", t =>
            {
                t.HasCheckConstraint("ck_identity_link_order", "patient_low < patient_high");
                t.HasCheckConstraint("ck_identity_link_generation", "generation >= 1");
                t.HasCheckConstraint("ck_identity_link_reason", "char_length(btrim(reason)) BETWEEN 1 AND 500");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.PatientLow, x.PatientHigh, x.Generation });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientLow, x.PatientHigh });
            entity.HasOne<PatientRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.PatientLow }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PatientRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.PatientHigh }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.TenantId, x.PatientHigh });
        });

        modelBuilder.Entity<IdentityLinkRemovalRow>(entity =>
        {
            entity.ToTable("identity_link_removal", t => t.HasCheckConstraint("ck_identity_link_removal_reason", "char_length(btrim(reason)) BETWEEN 1 AND 500"));
            entity.HasKey(x => new { x.TenantId, x.LinkId });
            entity.Property(x => x.RemovedAt).HasDefaultValueSql("now()");
            entity.HasOne<IdentityLinkRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.LinkId, x.PatientLow, x.PatientHigh })
                .HasPrincipalKey(l => new { l.TenantId, l.Id, l.PatientLow, l.PatientHigh })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.TenantId, x.PatientLow });
            entity.HasIndex(x => new { x.TenantId, x.PatientHigh });
        });

        Background.BackgroundModel.Build(modelBuilder);
        Insurance.InsuranceModel.Build(modelBuilder);
    }
}

/// <summary>患者（1人1行、変えない）。患者番号の CHECK（damm_is_valid）は移行の SQL にある。</summary>
internal sealed class PatientRow : ITenantScoped
{
    public PatientId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public long PatientNumber { get; set; }

    public Guid RegistrationRequestId { get; set; }

    public required string DuplicateCheck { get; set; }

    public DateTimeOffset RegisteredAt { get; set; }

    public StaffId RegisteredBy { get; set; }
}

/// <summary>患者番号の連番（医療機関ごとに1行）。書き込みは移行と同じ形の SQL（INSERT … ON CONFLICT DO UPDATE）だけで行う。</summary>
internal sealed class PatientNumberCounterRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public long LastBody { get; set; }
}

/// <summary>基本情報の版（追記だけ）。</summary>
internal sealed class DemographicsVersionRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public int Version { get; set; }

    public required string ChangeKind { get; set; }

    public required string Name { get; set; }

    public required string NameKana { get; set; }

    public required string NameKanaKey { get; set; }

    public DateOnly BirthDate { get; set; }

    public required string Sex { get; set; }

    public string? PostalCode { get; set; }

    public string? Address { get; set; }

    public string? Phone { get; set; }

    public string? Reason { get; set; }

    public DateTimeOffset RecordedAt { get; set; }

    public StaffId RecordedBy { get; set; }
}

/// <summary>「別人として登録」のときに見せた候補。</summary>
internal sealed class DismissedCandidateRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public PatientId CandidatePatientId { get; set; }
}

/// <summary>識別情報の訂正の後の確かめ終わり（追記だけ）。</summary>
internal sealed class ReviewAcknowledgementRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public int Version { get; set; }

    public string ChangeKind { get; set; } = PatientChangeKind.IdentityCorrection;

    public DateTimeOffset AcknowledgedAt { get; set; }

    public StaffId AcknowledgedBy { get; set; }
}

/// <summary>同一人物の疑いの印（追記だけ）。二人は <see cref="PatientPair"/> の順で持つ。</summary>
internal sealed class IdentityLinkRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientLow { get; set; }

    public PatientId PatientHigh { get; set; }

    public int Generation { get; set; }

    public required string Reason { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public StaffId CreatedBy { get; set; }
}

/// <summary>印を外した記録（追記だけ。一つの印は一度だけ外せる）。</summary>
internal sealed class IdentityLinkRemovalRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public Guid LinkId { get; set; }

    public PatientId PatientLow { get; set; }

    public PatientId PatientHigh { get; set; }

    public required string Reason { get; set; }

    public DateTimeOffset RemovedAt { get; set; }

    public StaffId RemovedBy { get; set; }
}

internal static class PatientChangeKind
{
    public const string Registration = "registration";
    public const string ContactUpdate = "contact_update";
    public const string IdentityCorrection = "identity_correction";
}

/// <summary>
/// 二人の患者の並べ方（docs/specs/patients.md 4.6節）。並べ方の決まりはここだけに置く。小文字の文字列の順序比較で、
/// PostgreSQL の uuid の大小（16バイトの先頭からの比較）と同じ順になる。
/// </summary>
internal static class PatientPair
{
    public static (PatientId Low, PatientId High) Order(PatientId a, PatientId b) =>
        StringComparer.Ordinal.Compare(a.Value.ToString("D"), b.Value.ToString("D")) < 0 ? (a, b) : (b, a);
}

/// <summary>dotnet ef で移行ファイルを作るときだけ使う。実際のDBには接続しない。</summary>
internal sealed class PatientsDbContextDesignTimeFactory : IDesignTimeDbContextFactory<PatientsDbContext>
{
    public PatientsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PatientsDbContext>();
        PatientsDbContext.Configure(options, "Host=localhost;Database=design_time_only");
        return new PatientsDbContext(options.Options);
    }
}
