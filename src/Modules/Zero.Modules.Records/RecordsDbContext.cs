using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 診療録のモジュールの表（records スキーマ。docs/specs/visit-flow.md 5.2節、ADR-0024）。どの表も医療機関で分ける（行単位のセキュリティは移行の SQL で付ける）。
/// 移行の SQL で足すもの（EF のモデルには出ない）：行単位のセキュリティ、権限（記録と確定した版は SELECT・INSERT だけ、下書きは UPDATE まで。DELETE はどの表にも与えない）、
/// record_draft の守る列のトリガー（tenant_id・record_id・version_number・patient_id・author の書き換えを所有者のトリガーで拒む。SQLSTATE
/// <see cref="RecordsModule.GuardTriggerSqlState"/>）、各表の既定値 now()。
/// </summary>
internal sealed class RecordsDbContext : TenantScopedDbContext
{
    /// <summary>
    /// 欄が「空白だけ」かを DB で決めるときに除く文字（半角の空白・タブ・改行・復帰・改ページ・垂直タブ・全角の空白）。PostgreSQL の E'' の書き方。
    /// アプリの判定（string.IsNullOrWhiteSpace）は、これより広い（ほかの Unicode の空白も空とみなす）ので、アプリが先に 400 で止め、DB の CHECK で 500 にならない。
    /// </summary>
    internal const string BlankCharactersSql = @"E' \t\n\r\f\x0B　'";

    /// <summary>4欄の字数の上限（visit-flow.md 5.2節）。</summary>
    internal const int FieldMaxLength = 20000;

    public RecordsDbContext(DbContextOptions<RecordsDbContext> options, TenantScope scope)
        : base(options, scope)
    {
    }

    /// <summary>移行と、移行ファイルを作るときだけに使う。</summary>
    internal RecordsDbContext(DbContextOptions<RecordsDbContext> options)
        : base(options)
    {
    }

    public DbSet<ClinicalRecordRow> Records => Set<ClinicalRecordRow>();

    public DbSet<RecordDraftRow> Drafts => Set<RecordDraftRow>();

    public DbSet<RecordVersionRow> Versions => Set<RecordVersionRow>();

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", RecordsModule.Schema))
            .UseSnakeCaseNamingConvention();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<PatientId>().HaveConversion<GuidIdentifierValueConverter<PatientId>>();
        configurationBuilder.Properties<StaffId>().HaveConversion<GuidIdentifierValueConverter<StaffId>>();
        configurationBuilder.Properties<EncounterId>().HaveConversion<GuidIdentifierValueConverter<EncounterId>>();
        configurationBuilder.Properties<RecordId>().HaveConversion<GuidIdentifierValueConverter<RecordId>>();
        configurationBuilder.Properties<RecordVersionId>().HaveConversion<GuidIdentifierValueConverter<RecordVersionId>>();
    }

    private static string FieldChecks(string column) => $"char_length({column}) <= {FieldMaxLength}";

    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(RecordsModule.Schema);

        modelBuilder.Entity<ClinicalRecordRow>(entity =>
        {
            entity.ToTable("clinical_record", t =>
            {
                // M3 で 'no_encounter'（受付なしの記録）、看護・栄養指導の記録の種類を足す（visit-flow.md 10.4節）。
                t.HasCheckConstraint("ck_clinical_record_context", "record_context IN ('encounter')");
                t.HasCheckConstraint("ck_clinical_record_encounter", "(record_context = 'encounter') = (encounter_id IS NOT NULL)");
                t.HasCheckConstraint("ck_clinical_record_type", "record_type IN ('physician_soap')");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId });
            entity.HasIndex(x => new { x.TenantId, x.Author, x.CreateRequestId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.EncounterId });
        });

        modelBuilder.Entity<RecordDraftRow>(entity =>
        {
            // 守る列（tenant_id・record_id・version_number・patient_id・author）の書き換えを拒むトリガーは移行の SQL にある（EF のモデルには出ない）。
            // 4欄の NUL は PostgreSQL の text に入らない（入れようとすると DB が拒む）ので、CHECK は置かず、アプリが 400 で止める。
            entity.ToTable("record_draft", t =>
            {
                t.HasCheckConstraint("ck_record_draft_version_number", "version_number >= 1");
                t.HasCheckConstraint("ck_record_draft_revision", "revision >= 1");
                t.HasCheckConstraint("ck_record_draft_fields",
                    $"{FieldChecks("subjective")} AND {FieldChecks("objective")} AND {FieldChecks("assessment")} AND {FieldChecks("plan")}");
            });
            entity.HasKey(x => new { x.TenantId, x.RecordId, x.VersionNumber });
            entity.HasOne<ClinicalRecordRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.RecordId, x.PatientId })
                .HasPrincipalKey(r => new { r.TenantId, r.Id, r.PatientId })
                .OnDelete(DeleteBehavior.Restrict);

            // 同じ記録の版だけを指せる（別の記録の版を指す誤りを DB で止める。visit-flow.md 5.2節）。確定していなければ NULL で、外部キーは確かめない。
            entity.HasOne<RecordVersionRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.FinalizedVersionId, x.RecordId })
                .HasPrincipalKey(v => new { v.TenantId, v.Id, v.RecordId })
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RecordVersionRow>(entity =>
        {
            entity.ToTable("record_version", t =>
            {
                t.HasCheckConstraint("ck_record_version_version_number", "version_number >= 1");
                t.HasCheckConstraint("ck_record_version_supersedes", "(version_number = 1) = (supersedes_version_id IS NULL)");

                // 訂正（REQ-321 の3）の理由を DB で守る口。M2.5 では版1だけなので常に NULL（ADR-0024）。
                // IS NOT NULL を明示する（NULL の理由では length が NULL になり、CHECK は NULL を「違反でない」と読むため）。
                t.HasCheckConstraint("ck_record_version_correction_reason",
                    "(version_number = 1 AND correction_reason IS NULL) OR (version_number > 1 AND correction_reason IS NOT NULL AND length(btrim(correction_reason)) BETWEEN 1 AND 500)");
                t.HasCheckConstraint("ck_record_version_fields",
                    $"{FieldChecks("subjective")} AND {FieldChecks("objective")} AND {FieldChecks("assessment")} AND {FieldChecks("plan")}");

                // REQ-303 の1：全部の欄が空（空白だけを含む）の版は確定できない。
                t.HasCheckConstraint("ck_record_version_not_all_blank",
                    $"length(btrim(subjective, {BlankCharactersSql})) + length(btrim(objective, {BlankCharactersSql})) + " +
                    $"length(btrim(assessment, {BlankCharactersSql})) + length(btrim(plan, {BlankCharactersSql})) > 0");
                t.HasCheckConstraint("ck_record_version_finalized_from_revision", "finalized_from_revision >= 1");

                // M2.5 では書き手本人だけが確定する（REQ-320 の1）。代行入力（REQ-307、M3）で置き換える（visit-flow.md 10.4節）。
                t.HasCheckConstraint("ck_record_version_finalized_by_author", "finalized_by = author");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.RecordId });
            entity.HasIndex(x => new { x.TenantId, x.RecordId, x.VersionNumber }).IsUnique(); // REQ-320 の5
            entity.HasIndex(x => new { x.TenantId, x.FinalizedBy, x.FinalizeRequestId }).IsUnique(); // 確定の冪等キー（ADR-0012）
            entity.HasOne<ClinicalRecordRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.RecordId, x.PatientId })
                .HasPrincipalKey(r => new { r.TenantId, r.Id, r.PatientId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<RecordVersionRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.SupersedesVersionId, x.RecordId })
                .HasPrincipalKey(v => new { v.TenantId, v.Id, v.RecordId })
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>記録（1件1行、変えない）。受付と患者に結び付く。</summary>
internal sealed class ClinicalRecordRow : ITenantScoped
{
    public RecordId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public required string RecordContext { get; set; }

    public EncounterId? EncounterId { get; set; }

    public required string RecordType { get; set; }

    /// <summary>書き手（下書きを作った職員）。</summary>
    public StaffId Author { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid CreateRequestId { get; set; }
}

/// <summary>下書き（版ごとに1行）。確定した後は保存を受け付けない（アプリが 409）。正式な内容は確定した版の表だけにある。</summary>
internal sealed class RecordDraftRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public RecordId RecordId { get; set; }

    /// <summary>この下書きが確定するとなる版の番号。</summary>
    public int VersionNumber { get; set; }

    public PatientId PatientId { get; set; }

    public StaffId Author { get; set; }

    public required string Subjective { get; set; }

    public required string Objective { get; set; }

    public required string Assessment { get; set; }

    public required string Plan { get; set; }

    /// <summary>診療の日時（作るときに受付時刻を入れ、医師が直せる。REQ-303 の3）。</summary>
    public DateTimeOffset ClinicalAt { get; set; }

    /// <summary>保存のたびに1つ増やす（開いたときの値と比べる）。</summary>
    public int Revision { get; set; }

    /// <summary>最後に保存した時刻（記録を書いた日時。DB の時刻）。</summary>
    public DateTimeOffset LastDraftedAt { get; set; }

    public RecordVersionId? FinalizedVersionId { get; set; }
}

/// <summary>確定した版（追記だけ。zero_app には SELECT・INSERT だけ。REQ-320 の3、ADR-0024）。「訂正済み」は列に持たない（新しい版の有無で決まる）。</summary>
internal sealed class RecordVersionRow : ITenantScoped
{
    public RecordVersionId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public RecordId RecordId { get; set; }

    public PatientId PatientId { get; set; }

    public int VersionNumber { get; set; }

    public RecordVersionId? SupersedesVersionId { get; set; }

    public string? CorrectionReason { get; set; }

    public required string Subjective { get; set; }

    public required string Objective { get; set; }

    public required string Assessment { get; set; }

    public required string Plan { get; set; }

    public DateTimeOffset ClinicalAt { get; set; }

    public DateTimeOffset LastDraftedAt { get; set; }

    public StaffId Author { get; set; }

    /// <summary>確定日時（DB の時刻。REQ-320 の2）。</summary>
    public DateTimeOffset FinalizedAt { get; set; }

    public StaffId FinalizedBy { get; set; }

    /// <summary>確定時点の患者の基本情報の版（REQ-208 の3、ADR-0022）。</summary>
    public int PatientDemographicsVersion { get; set; }

    /// <summary>確定したときの下書きの revision（医師がどの保存の内容を見て確定したか）。</summary>
    public int FinalizedFromRevision { get; set; }

    public Guid FinalizeRequestId { get; set; }
}

/// <summary>記録の文脈・種類の符号（visit-flow.md 5.2節）。DB の CHECK と同じ一覧。</summary>
internal static class RecordCodes
{
    public const string EncounterContext = "encounter";
    public const string PhysicianSoap = "physician_soap";
}

/// <summary>dotnet ef で移行ファイルを作るときだけ使う。実際のDBには接続しない。</summary>
internal sealed class RecordsDbContextDesignTimeFactory : IDesignTimeDbContextFactory<RecordsDbContext>
{
    public RecordsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<RecordsDbContext>();
        RecordsDbContext.Configure(options, "Host=localhost;Database=design_time_only");
        return new RecordsDbContext(options.Options);
    }
}
