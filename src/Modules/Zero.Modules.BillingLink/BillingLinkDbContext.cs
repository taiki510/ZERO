using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 会計連携のモジュールの表（billing_link スキーマ。docs/specs/visit-flow.md 5.3節、billing-link.md 5節）。どの表も医療機関で分ける。
/// 移行の SQL で足すもの（EF のモデルには出ない）：行単位のセキュリティ、権限（5つの表とも SELECT・INSERT だけ）、時刻の既定値
/// （試行の開始は clock_timestamp()。billing-link.md 3.4）。行はアプリが SQL で足す（時刻を DB の既定値に任せるため）。読み取りは EF で行う。
/// </summary>
internal sealed class BillingLinkDbContext : TenantScopedDbContext
{
    /// <summary>来院の鍵（患者番号・診療日・診療科）ごとに来院の登録の送信を一つにする一意の索引（visit-flow.md 5.3、HZ-107）。違反は想定した経路（6.0 の例外）。</summary>
    internal const string VisitKeyIndex = "ux_submission_visit_key";

    /// <summary>同じ受付の同じ種類・同じ世代の送信は一つ。</summary>
    internal const string GenerationIndex = "ux_submission_encounter_kind_generation";

    /// <summary>冪等キー（REQ-501 の3）。</summary>
    internal const string EncounterKeyIndex = "ux_submission_encounter_idempotency_key";

    /// <summary>冪等キー（ADR-0012。職員ごと）。</summary>
    internal const string RequesterKeyIndex = "ux_submission_requested_by_idempotency_key";

    /// <summary>同じ送信の試行の番号は一つ。</summary>
    internal const string AttemptNumberIndex = "ux_submission_attempt_number";

    /// <summary>同じ送信の操作の鍵は一つ（二度押しを1回にする）。</summary>
    internal const string AttemptKeyIndex = "ux_submission_attempt_key";

    /// <summary>患者のいまの対応は一つ（主キー）。</summary>
    internal const string CurrentLinkPrimaryKey = "pk_patient_link_current";

    /// <summary>一つのレセコンの番号に一人の患者。</summary>
    internal const string CurrentLinkNumberIndex = "ux_patient_link_current_number";

    /// <summary>一つのレセコンの医師コードに一人の職員（billing-link-m3.md 4.1）。</summary>
    internal const string CurrentPhysicianCodeIndex = "ux_physician_link_current_code";

    /// <summary>一つのレセコンの診療科コードに一つの診療科（billing-link-m3.md 4.1）。</summary>
    internal const string CurrentDepartmentCodeIndex = "ux_department_link_current_code";

    /// <summary>新しい来院の送信の行の必須を縛る NOT VALID の CHECK（billing-link-m3.md 4.2）。EF のモデルに出せない（NOT VALID）ので移行の SQL だけで足す。</summary>
    internal const string NewVisitRegistrationRequiredCheck = "ck_submission_new_visit_registration_required";

    /// <summary>1つの ZERO の受付に結び付けは一つ（billing-link-m3.md 4.1）。違反は想定した経路（同時の結び付け）で、やり直して 409 にする。</summary>
    internal const string VisitLinkEncounterIndex = "ux_visit_link_encounter";

    /// <summary>1つのレセコンの受付（診療日と識別子の組）に結び付けは一つ（billing-link-m3.md 4.1）。</summary>
    internal const string VisitLinkReceiptVisitIndex = "ux_visit_link_receipt_visit";

    /// <summary>
    /// 同じ患者番号・診療日・ZERO の診療科の来院の登録は一つ（billing-link-m3.md 6.6 の最後の行。付け替えの日に、送る符号の索引だけでは
    /// 同じ ZERO の診療科の2つ目が通るため）。M2.5 の行（department_id が NULL）は対象外。
    /// </summary>
    internal const string VisitDepartmentIndex = "ux_submission_visit_department";

    public BillingLinkDbContext(DbContextOptions<BillingLinkDbContext> options, TenantScope scope)
        : base(options, scope)
    {
    }

    /// <summary>移行と、移行ファイルを作るときだけに使う。</summary>
    internal BillingLinkDbContext(DbContextOptions<BillingLinkDbContext> options)
        : base(options)
    {
    }

    public DbSet<PatientLinkRow> PatientLinks => Set<PatientLinkRow>();

    public DbSet<PatientLinkCurrentRow> CurrentLinks => Set<PatientLinkCurrentRow>();

    public DbSet<PhysicianLinkRow> PhysicianLinks => Set<PhysicianLinkRow>();

    public DbSet<PhysicianLinkCurrentRow> CurrentPhysicianLinks => Set<PhysicianLinkCurrentRow>();

    public DbSet<DepartmentLinkRow> DepartmentLinks => Set<DepartmentLinkRow>();

    public DbSet<DepartmentLinkCurrentRow> CurrentDepartmentLinks => Set<DepartmentLinkCurrentRow>();

    public DbSet<SubmissionRow> Submissions => Set<SubmissionRow>();

    public DbSet<AttemptRow> Attempts => Set<AttemptRow>();

    public DbSet<AttemptResultRow> Results => Set<AttemptResultRow>();

    public DbSet<VisitLinkRow> VisitLinks => Set<VisitLinkRow>();

    public DbSet<ReceiptVisitListViewRow> ReceiptVisitListViews => Set<ReceiptVisitListViewRow>();

    public DbSet<SettingChangeRow> SettingChanges => Set<SettingChangeRow>();

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", BillingLinkModule.Schema))
            .UseSnakeCaseNamingConvention();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<PatientId>().HaveConversion<GuidIdentifierValueConverter<PatientId>>();
        configurationBuilder.Properties<StaffId>().HaveConversion<GuidIdentifierValueConverter<StaffId>>();
        configurationBuilder.Properties<EncounterId>().HaveConversion<GuidIdentifierValueConverter<EncounterId>>();
        configurationBuilder.Properties<BillingSubmissionId>().HaveConversion<GuidIdentifierValueConverter<BillingSubmissionId>>();
        configurationBuilder.Properties<SubmissionAttemptId>().HaveConversion<GuidIdentifierValueConverter<SubmissionAttemptId>>();
        configurationBuilder.Properties<DepartmentId>().HaveConversion<GuidIdentifierValueConverter<DepartmentId>>();
        configurationBuilder.Properties<UserId>().HaveConversion<GuidIdentifierValueConverter<UserId>>();
    }

    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(BillingLinkModule.Schema);

        modelBuilder.Entity<PatientLinkRow>(entity =>
        {
            entity.ToTable("patient_link", t =>
            {
                t.HasCheckConstraint("ck_patient_link_number", "external_patient_number ~ '^[0-9A-Za-z]{1,20}$'");
                t.HasCheckConstraint("ck_patient_link_verification", "verification IN ('not_verified','matched')");
                // M2.5 は付け替えない（replaces_link_id・reason は常に NULL）。M3 の付け替えで「前の対応があれば理由が要る」に置き換える。
                t.HasCheckConstraint("ck_patient_link_replaces", "replaces_link_id IS NULL AND reason IS NULL");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId, x.ExternalPatientNumber });
        });

        modelBuilder.Entity<PatientLinkCurrentRow>(entity =>
        {
            entity.ToTable("patient_link_current", t =>
                t.HasCheckConstraint("ck_patient_link_current_number", "external_patient_number ~ '^[0-9A-Za-z]{1,20}$'"));
            entity.HasKey(x => new { x.TenantId, x.PatientId }).HasName(CurrentLinkPrimaryKey);
            entity.HasIndex(x => new { x.TenantId, x.ExternalPatientNumber }).IsUnique().HasDatabaseName(CurrentLinkNumberIndex);
            entity.HasOne<PatientLinkRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.LinkId, x.PatientId, x.ExternalPatientNumber })
                .HasPrincipalKey(l => new { l.TenantId, l.Id, l.PatientId, l.ExternalPatientNumber })
                .OnDelete(DeleteBehavior.Restrict);
        });

        // 医師・診療科の対応表（billing-link-m3.md 4.1。#427）。記録は追記だけ、いまの対応は付け替えで書き換える（守る列はトリガーで止める）。
        modelBuilder.Entity<PhysicianLinkRow>(entity =>
        {
            entity.ToTable("physician_link", t =>
            {
                t.HasCheckConstraint("ck_physician_link_code", "receipt_physician_code ~ '^[0-9A-Za-z]{1,20}$'");
                t.HasCheckConstraint("ck_physician_link_replaces", "(replaces_link_id IS NULL) = (reason IS NULL)");
                t.HasCheckConstraint("ck_physician_link_reason", "reason IS NULL OR (char_length(reason) BETWEEN 1 AND 200 AND btrim(reason) <> '')");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.StaffId, x.ReceiptPhysicianCode });
            entity.HasOne<PhysicianLinkRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.ReplacesLinkId })
                .HasPrincipalKey(l => new { l.TenantId, l.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PhysicianLinkCurrentRow>(entity =>
        {
            entity.ToTable("physician_link_current", t =>
                t.HasCheckConstraint("ck_physician_link_current_code", "receipt_physician_code ~ '^[0-9A-Za-z]{1,20}$'"));
            entity.HasKey(x => new { x.TenantId, x.StaffId });
            entity.HasIndex(x => new { x.TenantId, x.ReceiptPhysicianCode }).IsUnique().HasDatabaseName(CurrentPhysicianCodeIndex);
            entity.HasOne<PhysicianLinkRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.LinkId, x.StaffId, x.ReceiptPhysicianCode })
                .HasPrincipalKey(l => new { l.TenantId, l.Id, l.StaffId, l.ReceiptPhysicianCode })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DepartmentLinkRow>(entity =>
        {
            entity.ToTable("department_link", t =>
            {
                t.HasCheckConstraint("ck_department_link_code", "receipt_department_code ~ '^[0-9A-Za-z]{1,10}$'");
                t.HasCheckConstraint("ck_department_link_replaces", "(replaces_link_id IS NULL) = (reason IS NULL)");
                t.HasCheckConstraint("ck_department_link_reason", "reason IS NULL OR (char_length(reason) BETWEEN 1 AND 200 AND btrim(reason) <> '')");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.DepartmentId, x.ReceiptDepartmentCode });
            entity.HasOne<DepartmentLinkRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.ReplacesLinkId })
                .HasPrincipalKey(l => new { l.TenantId, l.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DepartmentLinkCurrentRow>(entity =>
        {
            entity.ToTable("department_link_current", t =>
                t.HasCheckConstraint("ck_department_link_current_code", "receipt_department_code ~ '^[0-9A-Za-z]{1,10}$'"));
            entity.HasKey(x => new { x.TenantId, x.DepartmentId });
            entity.HasIndex(x => new { x.TenantId, x.ReceiptDepartmentCode }).IsUnique().HasDatabaseName(CurrentDepartmentCodeIndex);
            entity.HasOne<DepartmentLinkRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.LinkId, x.DepartmentId, x.ReceiptDepartmentCode })
                .HasPrincipalKey(l => new { l.TenantId, l.Id, l.DepartmentId, l.ReceiptDepartmentCode })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SubmissionRow>(entity =>
        {
            entity.ToTable("submission", t =>
            {
                // M3 で 'medical_data'・'medical_data_deletion'・'visit_cancellation' を足す（visit-flow.md 5.3）。
                t.HasCheckConstraint("ck_submission_kind", "kind IN ('visit_registration')");
                t.HasCheckConstraint("ck_submission_generation", "generation >= 1");
                t.HasCheckConstraint("ck_submission_number", "external_patient_number ~ '^[0-9A-Za-z]{1,20}$'");
                t.HasCheckConstraint("ck_submission_department", "department_code ~ '^[0-9A-Za-z]{1,10}$'");
                t.HasCheckConstraint("ck_submission_visit_kind", "visit_kind IN ('first','return')");
                // M2.5 の行は NULL、M3 の行は医師の対応表の値（billing-link-m3.md 4.2）。新しい来院の送信の必須は NOT VALID の CHECK
                // （NewVisitRegistrationRequiredCheck。移行の SQL だけにある）が縛る。
                t.HasCheckConstraint("ck_submission_physician_code", "physician_code IS NULL OR physician_code ~ '^[0-9A-Za-z]{1,20}$'");
                t.HasCheckConstraint("ck_submission_owner", "owner IS NULL OR owner IN ('zero','receipt_system')");
                t.HasCheckConstraint("ck_submission_finalized_record_count", "finalized_record_count >= 1");
                // 送信の主体（ADR-0038 決定4、billing-automation.md 8.2）：職員の列は主体が staff のときだけ値を持つ。
                t.HasCheckConstraint("ck_submission_requested_by_kind", "requested_by_kind IN ('staff','auto_on_finalize')");
                t.HasCheckConstraint("ck_submission_requested_by", "(requested_by_kind = 'staff') = (requested_by IS NOT NULL)");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.EncounterId, x.Kind, x.Generation }).IsUnique().HasDatabaseName(GenerationIndex);
            entity.HasIndex(x => new { x.TenantId, x.EncounterId, x.IdempotencyKey }).IsUnique().HasDatabaseName(EncounterKeyIndex);
            entity.HasIndex(x => new { x.TenantId, x.RequestedBy, x.IdempotencyKey }).IsUnique().HasDatabaseName(RequesterKeyIndex);
            entity.HasIndex(x => new { x.TenantId, x.ExternalPatientNumber, x.ServiceDate, x.DepartmentCode })
                .IsUnique()
                .HasFilter("kind = 'visit_registration' AND generation = 1")
                .HasDatabaseName(VisitKeyIndex);
            entity.HasIndex(x => new { x.TenantId, x.ExternalPatientNumber, x.ServiceDate, x.DepartmentId })
                .IsUnique()
                .HasFilter("kind = 'visit_registration' AND generation = 1 AND department_id IS NOT NULL")
                .HasDatabaseName(VisitDepartmentIndex);
            // 一覧の状態を受付の集まりでまとめて引くため（billing-link.md 5.1）。
            entity.HasIndex(x => new { x.TenantId, x.EncounterId, x.Generation }).IsDescending(false, false, true).HasDatabaseName("ix_submission_encounter_generation");
            // 同じ日・同じ診療科の2つ目の受付の印（billing-link.md 6.4）を患者で引くため。
            entity.HasIndex(x => new { x.TenantId, x.PatientId, x.ServiceDate, x.DepartmentCode }).HasDatabaseName("ix_submission_patient_day_department");
            entity.HasOne<PatientLinkRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.PatientLinkId, x.PatientId, x.ExternalPatientNumber })
                .HasPrincipalKey(l => new { l.TenantId, l.Id, l.PatientId, l.ExternalPatientNumber })
                .OnDelete(DeleteBehavior.Restrict);
            // 送ったときの対応の記録を4列で指す（担当医・医師コード・診療科・診療科コードの組が記録と食い違う行を入れさせない。HZ-106）。
            // M2.5 の行は physician_link_id・department_link_id が NULL で、外部キーは確かめない（MATCH SIMPLE）。
            entity.Property(x => x.VisitTime).HasColumnType("time(0)");
            entity.HasOne<PhysicianLinkRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.PhysicianLinkId, x.AttendingPhysician, x.PhysicianCode })
                .HasPrincipalKey(l => new { l.TenantId, l.Id, l.StaffId, l.ReceiptPhysicianCode })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<DepartmentLinkRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.DepartmentLinkId, x.DepartmentId, x.DepartmentCode })
                .HasPrincipalKey(l => new { l.TenantId, l.Id, l.DepartmentId, l.ReceiptDepartmentCode })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AttemptRow>(entity =>
        {
            entity.ToTable("submission_attempt", t =>
            {
                t.HasCheckConstraint("ck_submission_attempt_number", "attempt_number >= 1");
                t.HasCheckConstraint("ck_submission_attempt_mode", "mode IN ('send','inquire')");
                // 試行の主体（ADR-0038 決定4）。自動の送り直しは送り直し（試行2以後の send）だけ（billing-automation.md 8.2）。
                t.HasCheckConstraint("ck_submission_attempt_started_by_kind",
                    "started_by_kind IN ('staff','auto_on_finalize','auto_terminal_busy_resend') AND (started_by_kind <> 'auto_terminal_busy_resend' OR (mode = 'send' AND attempt_number >= 2))");
                t.HasCheckConstraint("ck_submission_attempt_started_by", "(started_by_kind = 'staff') = (started_by IS NOT NULL)");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.Mode }); // 結果の表の複合の外部キーの参照先（billing-link.md 5.2）
            // 最後の試行を引くため、試行の番号は降順（billing-link.md 5.1 の索引を一意の索引と兼ねる）。
            entity.HasIndex(x => new { x.TenantId, x.SubmissionId, x.AttemptNumber }).IsUnique().IsDescending(false, false, true).HasDatabaseName(AttemptNumberIndex);
            entity.HasIndex(x => new { x.TenantId, x.SubmissionId, x.AttemptKey }).IsUnique().HasDatabaseName(AttemptKeyIndex);
            entity.HasOne<SubmissionRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.SubmissionId })
                .HasPrincipalKey(s => new { s.TenantId, s.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AttemptResultRow>(entity =>
        {
            entity.ToTable("submission_attempt_result", t =>
            {
                t.HasCheckConstraint("ck_attempt_result_outcome",
                    "outcome IN ('accepted','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown','found','found_different','not_found')");
                // 試行の種類と結果の組（billing-link.md 3.6・5.2、billing-link-m3.md 4.2）。送信の試行に照会の結果、照会の試行に送信の結果を入れさせない（HZ-107）。
                t.HasCheckConstraint("ck_attempt_result_mode_outcome",
                    "(mode = 'send' AND outcome IN ('accepted','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown'))"
                    + " OR (mode = 'inquire' AND outcome IN ('found','found_different','not_found','unknown'))");
                // 見つかった別の受付（相違）の識別子も、職員がレセコンで探せるよう残す（結び付けには使わない。billing-link-m3.md 4.2）。
                t.HasCheckConstraint("ck_attempt_result_ref", "(outcome IN ('accepted','found','found_different')) = (external_visit_ref IS NOT NULL)");
                t.HasCheckConstraint("ck_attempt_result_ref_shape", "external_visit_ref IS NULL OR external_visit_ref ~ '^[0-9A-Za-z_-]{1,40}$'");
                t.HasCheckConstraint("ck_attempt_result_cause", "(outcome = 'unknown') = (unknown_cause IS NOT NULL)");
                t.HasCheckConstraint("ck_attempt_result_cause_values",
                    "unknown_cause IS NULL OR unknown_cause IN ('timeout','duplicate_suspected','adapter_fault','malformed_response','transport','ambiguous_match','encounter_already_linked')");
                t.HasCheckConstraint("ck_attempt_result_error_code",
                    "error_code IS NULL OR (outcome IN ('rejected','auth_failure','other_terminal_in_use','unknown') AND error_code ~ '^[0-9A-Za-z_-]{1,20}$')");
                // 違う項目（相違のときだけ。1つ以上、知っている値だけ）。NULL を含む配列は array_position で拒む（<@ は NULL の要素を素通りさせる。lessons）。
                t.HasCheckConstraint("ck_attempt_result_different_items", "(outcome = 'found_different') = (different_items IS NOT NULL)");
                t.HasCheckConstraint("ck_attempt_result_different_items_values",
                    "different_items IS NULL OR (cardinality(different_items) >= 1 AND array_position(different_items, NULL) IS NULL"
                    + " AND different_items <@ ARRAY['physician','department','visit_time']::text[])");
            });
            // 1つの試行に結果は一つ（visit-flow.md 5.3 の主キー attempt_id）。一意の索引は tenant_id を先頭にする決まり（5節の共通）に合わせて (tenant_id, attempt_id)。
            entity.HasKey(x => new { x.TenantId, x.AttemptId });
            entity.Property(x => x.AttemptId).ValueGeneratedNever();
            entity.HasOne<AttemptRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.AttemptId, x.Mode })
                .HasPrincipalKey(a => new { a.TenantId, a.Id, a.Mode })
                .OnDelete(DeleteBehavior.Restrict);
        });

        // 会計連携の設定の変更の記録（billing-link-m3.md 4.3。ADR-0014 の安全設定）。追記だけで、キーごとに最も新しい revision がいまの値。
        // 設定のモジュール（ADR-0014）ができるまでの、このモジュールの置き場所（監査の設定 audit.setting_change と同じ形）。
        modelBuilder.Entity<SettingChangeRow>(entity =>
        {
            entity.ToTable("setting_change", t =>
            {
                t.HasCheckConstraint("ck_setting_change_key", "key ~ '^billing_link\\.[a-z0-9_.]{1,100}$'");
                t.HasCheckConstraint("ck_setting_change_revision", "revision >= 1");
                t.HasCheckConstraint("ck_setting_change_reason", "char_length(btrim(reason)) BETWEEN 1 AND 500");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasIndex(x => new { x.TenantId, x.Key, x.Revision }).IsUnique().HasDatabaseName("ux_setting_change_key_revision");
        });

        // 受付の結び付け（billing-link-m3.md 4.1。ADR-0035 決定2）。追記だけ。両向きに一つ。
        modelBuilder.Entity<VisitLinkRow>(entity =>
        {
            entity.ToTable("visit_link", t =>
            {
                t.HasCheckConstraint("ck_visit_link_ref", "external_visit_ref ~ '^[0-9A-Za-z_-]{1,40}$'");
                t.HasCheckConstraint("ck_visit_link_department", "receipt_department_code ~ '^[0-9A-Za-z]{1,10}$'");
                t.HasCheckConstraint("ck_visit_link_owner", "owner IN ('zero','receipt_system')");
                // owner が NULL の行は列の NOT NULL が拒む。ここは = の両辺が NULL にならない形（lessons の「CHECK は NULL で素通りする」）。
                t.HasCheckConstraint("ck_visit_link_source_attempt", "(owner = 'zero') = (source_attempt_id IS NOT NULL)");
                // 結び付けの主体（ADR-0038 決定4 を、自動の試行の受理が足す結び付けに当てたもの。#434）。自動の種類は ZERO の送信の受理（owner = zero）だけ。
                t.HasCheckConstraint("ck_visit_link_linked_by_kind",
                    "linked_by_kind IN ('staff','auto_on_finalize','auto_terminal_busy_resend') AND (linked_by_kind = 'staff' OR owner = 'zero')");
                t.HasCheckConstraint("ck_visit_link_linked_by", "(linked_by_kind = 'staff') = (linked_by IS NOT NULL)");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasIndex(x => new { x.TenantId, x.EncounterId }).IsUnique().HasDatabaseName(VisitLinkEncounterIndex);
            entity.HasIndex(x => new { x.TenantId, x.ServiceDate, x.ExternalVisitRef }).IsUnique().HasDatabaseName(VisitLinkReceiptVisitIndex);
            entity.HasOne<PatientLinkRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.PatientLinkId, x.PatientId, x.ExternalPatientNumber })
                .HasPrincipalKey(l => new { l.TenantId, l.Id, l.PatientId, l.ExternalPatientNumber })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AttemptResultRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.SourceAttemptId })
                .HasPrincipalKey(r => new { r.TenantId, r.AttemptId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        // レセコンの受付の一覧を見た記録（billing-link-m3.md 4.1・6.4。#429 の【設計判断】）。追記だけ。
        // 見た日付と件数を置き、監査の記録はこの行を対象として指す（監査の表に列を足さない）。氏名カナ・生年月日・患者番号・受付の識別子は持たない。
        modelBuilder.Entity<ReceiptVisitListViewRow>(entity =>
        {
            entity.ToTable("receipt_visit_list_view", t =>
            {
                t.HasCheckConstraint("ck_receipt_visit_list_view_shown", "shown_patient_count >= 0");
                t.HasCheckConstraint("ck_receipt_visit_list_view_unmatched", "unmatched_row_count >= 0");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Id).ValueGeneratedNever();
        });
    }
}

/// <summary>患者の対応の記録（追記だけ）。</summary>
internal sealed class PatientLinkRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public required string ExternalPatientNumber { get; set; }

    public DateTimeOffset LinkedAt { get; set; }

    public StaffId LinkedBy { get; set; }

    public required string Verification { get; set; }

    public Guid? ReplacesLinkId { get; set; }

    public string? Reason { get; set; }
}

/// <summary>患者のいまの対応（M2.5 は作るだけ。付け替えは M3）。</summary>
internal sealed class PatientLinkCurrentRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public Guid LinkId { get; set; }

    public required string ExternalPatientNumber { get; set; }
}

/// <summary>送信の操作（冪等キーの単位。送った内容を型つきの列で持つ。追記だけ）。</summary>
internal sealed class SubmissionRow : ITenantScoped
{
    public BillingSubmissionId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public EncounterId EncounterId { get; set; }

    public PatientId PatientId { get; set; }

    public required string Kind { get; set; }

    public int Generation { get; set; }

    public Guid IdempotencyKey { get; set; }

    public DateTimeOffset RequestedAt { get; set; }

    /// <summary>送信を求めた職員。主体が自動（<see cref="RequestedByKind"/>）のときは null（ADR-0038 決定4）。</summary>
    public StaffId? RequestedBy { get; set; }

    /// <summary>送信の主体の種類（staff・auto_on_finalize）。</summary>
    public string RequestedByKind { get; set; } = BillingActorKinds.Staff;

    public Guid PatientLinkId { get; set; }

    public required string ExternalPatientNumber { get; set; }

    public DateOnly ServiceDate { get; set; }

    public required string DepartmentCode { get; set; }

    public StaffId AttendingPhysician { get; set; }

    public string? PhysicianCode { get; set; }

    public required string VisitKind { get; set; }

    public int FinalizedRecordCount { get; set; }

    /// <summary>受付時刻（Asia/Tokyo、秒まで）。M2.5 の行は NULL。</summary>
    public TimeOnly? VisitTime { get; set; }

    /// <summary>送ったときの医師の対応の記録。M2.5 の行は NULL。</summary>
    public Guid? PhysicianLinkId { get; set; }

    /// <summary>送ったときの診療科の対応の記録。M2.5 の行は NULL。</summary>
    public Guid? DepartmentLinkId { get; set; }

    /// <summary>受付の診療科（ZERO の診療科）。M2.5 の行は NULL。</summary>
    public DepartmentId? DepartmentId { get; set; }

    /// <summary>送ったときのレセコンの受付の持ち主（ADR-0035 の決定2）。M2.5 の行は NULL。</summary>
    public string? Owner { get; set; }
}

/// <summary>医師の対応の記録（追記だけ。billing-link-m3.md 4.1）。</summary>
internal sealed class PhysicianLinkRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public StaffId StaffId { get; set; }

    public required string ReceiptPhysicianCode { get; set; }

    public DateTimeOffset LinkedAt { get; set; }

    public StaffId LinkedBy { get; set; }

    public Guid? ReplacesLinkId { get; set; }

    public string? Reason { get; set; }
}

/// <summary>医師のいまの対応（付け替えで書き換える）。</summary>
internal sealed class PhysicianLinkCurrentRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public StaffId StaffId { get; set; }

    public Guid LinkId { get; set; }

    public required string ReceiptPhysicianCode { get; set; }
}

/// <summary>診療科の対応の記録（追記だけ。billing-link-m3.md 4.1）。</summary>
internal sealed class DepartmentLinkRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public DepartmentId DepartmentId { get; set; }

    public required string ReceiptDepartmentCode { get; set; }

    public DateTimeOffset LinkedAt { get; set; }

    public StaffId LinkedBy { get; set; }

    public Guid? ReplacesLinkId { get; set; }

    public string? Reason { get; set; }
}

/// <summary>診療科のいまの対応（付け替えで書き換える）。</summary>
internal sealed class DepartmentLinkCurrentRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public DepartmentId DepartmentId { get; set; }

    public Guid LinkId { get; set; }

    public required string ReceiptDepartmentCode { get; set; }
}

/// <summary>試行（外へ呼ぶ前にコミットする。追記だけ）。</summary>
internal sealed class AttemptRow : ITenantScoped
{
    public SubmissionAttemptId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public BillingSubmissionId SubmissionId { get; set; }

    public int AttemptNumber { get; set; }

    public required string Mode { get; set; }

    public Guid AttemptKey { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    /// <summary>試行を始めた職員。主体が自動のときは null（ADR-0038 決定4）。</summary>
    public StaffId? StartedBy { get; set; }

    /// <summary>試行の主体の種類（staff・auto_on_finalize・auto_terminal_busy_resend）。</summary>
    public string StartedByKind { get; set; } = BillingActorKinds.Staff;
}

/// <summary>試行の結果（外から戻った後に別のトランザクションで書く。1つの試行に一つ。追記だけ）。</summary>
internal sealed class AttemptResultRow : ITenantScoped
{
    public SubmissionAttemptId AttemptId { get; set; }

    public TenantId TenantId { get; private set; }

    public required string Mode { get; set; }

    public required string Outcome { get; set; }

    public string? ExternalVisitRef { get; set; }

    public string? ErrorCode { get; set; }

    public string? UnknownCause { get; set; }

    public DateTimeOffset FinishedAt { get; set; }

    /// <summary>相違のときの違う項目（physician・department・visit_time）。相手の値そのものは残さない（billing-link-m3.md 4.2）。</summary>
    public string[]? DifferentItems { get; set; }
}

/// <summary>会計連携の設定の変更の記録（追記だけ。キーごとに最も新しい revision がいまの値。billing-link-m3.md 4.3）。</summary>
internal sealed class SettingChangeRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string Key { get; set; }

    public long Revision { get; set; }

    /// <summary>前の値（JSON。最初の変更・既定値からの変更なら null）。</summary>
    public string? OldValue { get; set; }

    /// <summary>新しい値（JSON。既定値に戻したなら null）。</summary>
    public string? Value { get; set; }

    public required string Reason { get; set; }

    public UserId ChangedBy { get; set; }

    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>受付の結び付け（ZERO の受付とレセコンの受付の対応。追記だけ。billing-link-m3.md 4.1）。</summary>
internal sealed class VisitLinkRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public EncounterId EncounterId { get; set; }

    public PatientId PatientId { get; set; }

    public Guid PatientLinkId { get; set; }

    public required string ExternalPatientNumber { get; set; }

    public DateOnly ServiceDate { get; set; }

    public required string ReceiptDepartmentCode { get; set; }

    public required string ExternalVisitRef { get; set; }

    /// <summary>結び付けたときの持ち主の設定の値（zero・receipt_system。ADR-0035 決定2）。</summary>
    public required string Owner { get; set; }

    /// <summary>owner = zero のときの受理か一致した照会の試行。receipt_system では NULL。</summary>
    public SubmissionAttemptId? SourceAttemptId { get; set; }

    public DateTimeOffset LinkedAt { get; set; }

    /// <summary>結び付けた職員。自動の試行の受理が足した結び付けでは null（<see cref="LinkedByKind"/>）。</summary>
    public StaffId? LinkedBy { get; set; }

    /// <summary>結び付けの主体の種類（staff・auto_on_finalize・auto_terminal_busy_resend）。</summary>
    public string LinkedByKind { get; set; } = BillingActorKinds.Staff;
}

/// <summary>レセコンの受付の一覧を見た記録（1回の一覧につき1行。追記だけ。billing-link-m3.md 4.1）。</summary>
internal sealed class ReceiptVisitListViewRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    /// <summary>一覧の要求の日付（見た日付）。見た時刻（監査の occurred_at・viewed_at）とは別。</summary>
    public DateOnly ServiceDate { get; set; }

    /// <summary>患者の絞り込み（?patientId=）で引いたときのその患者。絞り込みなしは null。</summary>
    public PatientId? PatientFilterId { get; set; }

    /// <summary>示した ZERO の患者の人数（重なりを除く）。</summary>
    public int ShownPatientCount { get; set; }

    /// <summary>示した行のうち、患者の対応のない行の件数。</summary>
    public int UnmatchedRowCount { get; set; }

    /// <summary>DB の時計（行は SQL で足し、時刻を入れない）。</summary>
    public DateTimeOffset ViewedAt { get; set; }

    public StaffId ViewedBy { get; set; }
}

/// <summary>dotnet ef で移行ファイルを作るときだけ使う。実際のDBには接続しない。</summary>
internal sealed class BillingLinkDbContextDesignTimeFactory : IDesignTimeDbContextFactory<BillingLinkDbContext>
{
    public BillingLinkDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<BillingLinkDbContext>();
        BillingLinkDbContext.Configure(options, "Host=localhost;Database=design_time_only");
        return new BillingLinkDbContext(options.Options);
    }
}
