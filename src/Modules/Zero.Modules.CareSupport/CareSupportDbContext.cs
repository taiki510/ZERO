using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Zero.CareSupport.Core;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.CareSupport;

/// <summary>
/// 診療支援層の表（care スキーマ。docs/specs/care-followup.md 5節）。どの表も医療機関で分ける（行単位のセキュリティは移行の SQL で付ける）。
/// 移行の SQL で足すもの（EF のモデルには出ない）：行単位のセキュリティ、権限、遅らせて照らす外部キー（care.extraction_run を指す4つと、
/// 台帳から閉じた作業を指す2つ。受診中断と検査漏れ）、閉じた作業・終えた台帳の更新を拒むトリガー、連絡の試みの INSERT のトリガー。
/// 追記だけの表（extraction_run・task_trigger・task_assignment・contact_attempt・setting_change）には、zero_app に SELECT と INSERT だけを与える。
/// 連携元の患者の氏名・カナ・生年月日・電話番号は保存しない（毎回連携元から読む。5.3節）。
/// </summary>
internal sealed class CareSupportDbContext : TenantScopedDbContext
{
    public CareSupportDbContext(DbContextOptions<CareSupportDbContext> options, TenantScope scope)
        : base(options, scope)
    {
    }

    /// <summary>移行と、移行ファイルを作るときだけに使う。</summary>
    internal CareSupportDbContext(DbContextOptions<CareSupportDbContext> options)
        : base(options)
    {
    }

    public DbSet<EnrollmentRow> Enrollments => Set<EnrollmentRow>();

    public DbSet<EnrollmentPrimaryStaffChangeRow> EnrollmentPrimaryStaffChanges => Set<EnrollmentPrimaryStaffChangeRow>();

    public DbSet<ExtractionRunRow> ExtractionRuns => Set<ExtractionRunRow>();

    public DbSet<TaskRow> Tasks => Set<TaskRow>();

    public DbSet<TaskTriggerRow> TaskTriggers => Set<TaskTriggerRow>();

    public DbSet<TaskAssignmentRow> TaskAssignments => Set<TaskAssignmentRow>();

    public DbSet<ContactAttemptRow> ContactAttempts => Set<ContactAttemptRow>();

    public DbSet<SettingRow> Settings => Set<SettingRow>();

    public DbSet<SettingChangeRow> SettingChanges => Set<SettingChangeRow>();

    public DbSet<SourcePatientLookupRow> SourcePatientLookups => Set<SourcePatientLookupRow>();

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", CareSupportModule.Schema))
            .UseSnakeCaseNamingConvention();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<StaffId>().HaveConversion<GuidIdentifierValueConverter<StaffId>>();
        configurationBuilder.Properties<UserId>().HaveConversion<GuidIdentifierValueConverter<UserId>>();
    }

    /// <summary>連携元の患者の鍵の列の CHECK（SourcePatientKey の形と同じ長さの上限）。</summary>
    private const string PatientKeyCheck =
        "char_length(patient_key_system) BETWEEN 1 AND 200 AND patient_key_value ~ '^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$'";

    private const string NoteMax = "2000";

    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(CareSupportModule.Schema);

        modelBuilder.Entity<EnrollmentRow>(entity =>
        {
            entity.ToTable("enrollment", t =>
            {
                t.HasCheckConstraint("ck_enrollment_patient_key", PatientKeyCheck);
                t.HasCheckConstraint("ck_enrollment_program", $"program IN ({CareCodes.SqlList<CareProgram>()})");
                t.HasCheckConstraint("ck_enrollment_status", $"status IN ({CareCodes.SqlList<EnrollmentStatus>()})");
                t.HasCheckConstraint("ck_enrollment_end_reason", $"end_reason IS NULL OR end_reason IN ({CareCodes.SqlList<EnrollmentEndReason>()})");
                t.HasCheckConstraint("ck_enrollment_ended_columns",
                    "(status = 'ended' AND ended_at IS NOT NULL AND ended_by IS NOT NULL AND end_reason IS NOT NULL)"
                    + " OR (status = 'active' AND ended_at IS NULL AND ended_by IS NULL AND end_reason IS NULL AND end_note IS NULL)");
                t.HasCheckConstraint("ck_enrollment_end_note", $"end_note IS NULL OR char_length(btrim(end_note)) BETWEEN 1 AND {NoteMax}");
                t.HasCheckConstraint("ck_enrollment_source_state", $"last_source_state IS NULL OR last_source_state IN ({CareCodes.SqlList<SourceState>()})");
                t.HasCheckConstraint("ck_enrollment_source_state_since", "(last_source_state IS NULL) = (source_state_since_run_id IS NULL)");
                t.HasCheckConstraint("ck_enrollment_last_run", "(last_source_state IS NULL) = (last_run_id IS NULL)");
                t.HasCheckConstraint("ck_enrollment_version", "version >= 1");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientKeySystem, x.PatientKeyValue });
            entity.HasIndex(x => new { x.TenantId, x.PatientKeySystem, x.PatientKeyValue, x.Program })
                .IsUnique().HasFilter("status = 'active'").HasDatabaseName("ux_enrollment_active_per_patient_program");

            // 登録が指す確かめの行は、同じ患者・同じ職員のものだけ（docs/specs/care-enrollment.md 8.2）。1つの確かめから作れる登録は1つ。NULL はこの列を足す移行より前の登録だけ。
            entity.HasOne<SourcePatientLookupRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.ConfirmedLookupId, x.PatientKeySystem, x.PatientKeyValue, x.StartedBy })
                .HasPrincipalKey(l => new { l.TenantId, l.Id, l.PatientKeySystem, l.PatientKeyValue, l.LookedUpBy })
                .HasConstraintName("fk_enrollment_confirmed_lookup").OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(x => new { x.TenantId, x.ConfirmedLookupId }).IsUnique().HasDatabaseName("ux_enrollment_confirmed_lookup");
        });

        // 主担当の履歴（docs/specs/care-enrollment.md 8.3）。追記だけ（UPDATE・DELETE は権限とトリガー enrollment_primary_staff_change_guard が拒む。トリガーは EF のモデルに出ない）。
        modelBuilder.Entity<EnrollmentPrimaryStaffChangeRow>(entity =>
        {
            entity.ToTable("enrollment_primary_staff_change", t =>
            {
                t.HasCheckConstraint("ck_enrollment_primary_staff_change_version", "enrollment_version >= 1");
                t.HasCheckConstraint("ck_enrollment_primary_staff_change_first", "enrollment_version <> 1 OR from_staff_id IS NULL");
                t.HasCheckConstraint("ck_enrollment_primary_staff_change_changed", "enrollment_version = 1 OR from_staff_id IS DISTINCT FROM to_staff_id");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasIndex(x => new { x.TenantId, x.EnrollmentId, x.EnrollmentVersion }).IsUnique().HasDatabaseName("ux_enrollment_primary_staff_change_version");
            entity.HasOne<EnrollmentRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.EnrollmentId }).HasPrincipalKey(e => new { e.TenantId, e.Id })
                .HasConstraintName("fk_enrollment_primary_staff_change_enrollment").OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<ExtractionRunRow>(entity =>
        {
            entity.ToTable("extraction_run", t =>
            {
                t.HasCheckConstraint("ck_extraction_run_outcome", "outcome IN ('completed','source_failed')");
                t.HasCheckConstraint("ck_extraction_run_days",
                    "(overdue_days IS NULL OR overdue_days BETWEEN 1 AND 365) AND (since_last_visit_days IS NULL OR since_last_visit_days BETWEEN 1 AND 365)"
                    + " AND (early_window_days IS NULL OR early_window_days BETWEEN 1 AND 30) AND (repick_after_close_days IS NULL OR repick_after_close_days BETWEEN 1 AND 365)");
                t.HasCheckConstraint("ck_extraction_run_counts",
                    "enrolled_count >= 0 AND created_count >= 0 AND already_open_count >= 0 AND suppressed_count >= 0"
                    + " AND unreadable_count >= 0 AND out_of_scope_count >= 0 AND not_matching_count >= 0");

                // 検査漏れ（C3。missed-lab-follow-up.md 6節）。使っていない・読めなかった実行に、検査漏れの件数を残さない。
                t.HasCheckConstraint("ck_extraction_run_lab",
                    $"(lab_overdue_days IS NULL OR lab_overdue_days BETWEEN 1 AND {LabRules.MaxDays})"
                    + " AND lab_created_count >= 0 AND lab_already_open_count >= 0 AND lab_suppressed_count >= 0 AND lab_not_matching_count >= 0"
                    + " AND ((lab_overdue_days IS NOT NULL AND outcome = 'completed')"
                    + " OR (lab_created_count = 0 AND lab_already_open_count = 0 AND lab_suppressed_count = 0 AND lab_not_matching_count = 0))");

                // 次回の目安（C4。next-visit-follow-up.md 6.1）。件数は受診中断の列に入るので、日数だけを持つ。
                t.HasCheckConstraint("ck_extraction_run_next_visit", $"next_visit_overdue_days IS NULL OR next_visit_overdue_days BETWEEN 1 AND {ExtractionRules.MaxDays}");
                t.HasCheckConstraint("ck_extraction_run_failed_counts",
                    "outcome = 'completed' OR (created_count + already_open_count + suppressed_count + unreadable_count + out_of_scope_count + not_matching_count) = 0");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.FailsafeSettingKeys).HasDefaultValueSql("'{}'::text[]");
            entity.Property(x => x.LabCreatedCount).HasDefaultValue(0);
            entity.Property(x => x.LabAlreadyOpenCount).HasDefaultValue(0);
            entity.Property(x => x.LabSuppressedCount).HasDefaultValue(0);
            entity.Property(x => x.LabNotMatchingCount).HasDefaultValue(0);
            entity.HasIndex(x => new { x.TenantId, x.RunAt });
        });

        modelBuilder.Entity<TaskRow>(entity =>
        {
            entity.ToTable("task", t =>
            {
                t.HasCheckConstraint("ck_task_patient_key", PatientKeyCheck);
                t.HasCheckConstraint("ck_task_kind", $"kind IN ({CareCodes.SqlList<CareTaskKind>()})");
                t.HasCheckConstraint("ck_task_status", $"status IN ({CareCodes.SqlList<CareTaskStatus>()})");
                t.HasCheckConstraint("ck_task_outcome", $"((status = 'done') = (outcome IS NOT NULL)) AND (outcome IS NULL OR outcome IN ({CareCodes.SqlList<TaskOutcome>()}))");
                t.HasCheckConstraint("ck_task_outcome_appointment",
                    "(outcome IS NOT DISTINCT FROM 'appointment_booked') = (outcome_appointment_ref IS NOT NULL)"
                    + " AND (outcome_appointment_ref IS NULL OR outcome_appointment_ref ~ '^[0-9A-Za-z][0-9A-Za-z:._-]{0,127}$')");
                t.HasCheckConstraint("ck_task_cancel_reason",
                    $"((status = 'cancelled') = (cancel_reason IS NOT NULL)) AND (cancel_reason IS NULL OR cancel_reason IN ({CareCodes.SqlList<TaskCancelReason>()}))");
                t.HasCheckConstraint("ck_task_closed_columns",
                    "(status = 'open' AND closed_at IS NULL AND closed_by IS NULL AND close_note IS NULL)"
                    + " OR (status <> 'open' AND closed_at IS NOT NULL AND closed_by IS NOT NULL)");
                t.HasCheckConstraint("ck_task_close_note", $"close_note IS NULL OR char_length(btrim(close_note)) BETWEEN 1 AND {NoteMax}");

                // 「本人が受診を望まない」で閉じるときはメモ必須（12.11 の7。画面で押せなくするのは補助）。
                // 「その他」の閉じ方・取消のメモ必須はサーバーだけで確かめる。前の API はメモなしで受け付けていたので、
                // 前からある行・前の書き出し（版11）を移行と取り込みで止めない（tenant-export.md 17.11）。
                t.HasCheckConstraint("ck_task_note_required", "close_note IS NOT NULL OR outcome IS DISTINCT FROM 'declined'");
                t.HasCheckConstraint("ck_task_match_state", $"last_match_state IS NULL OR last_match_state IN ({CareCodes.SqlList<MatchState>()})");
                t.HasCheckConstraint("ck_task_last_run", "(last_match_state IS NULL) = (last_run_id IS NULL)");

                // 事実の指紋は受診中断だけが持つ（検査漏れの拾い直しは、理由の指示の参照で決める。missed-lab-follow-up.md 5.3）。
                t.HasCheckConstraint("ck_task_fingerprint",
                    "(kind = 'missed_visit_follow_up') = (fact_fingerprint IS NOT NULL) AND (fact_fingerprint IS NULL OR char_length(fact_fingerprint) BETWEEN 1 AND 400)");

                // 種類の違う閉じ方を持たせない（5.5）。
                t.HasCheckConstraint("ck_task_outcome_kind",
                    "(outcome IS DISTINCT FROM 'lab_resolved' OR kind = 'missed_lab_follow_up') AND (outcome IS DISTINCT FROM 'visit_confirmed' OR kind = 'missed_visit_follow_up')");

                // 検査漏れの印（5.2・5.4）。「結果を確かめた」で閉じられるのは、理由の指示がすべて済んだと抽出が確かめた印があるときだけ（HZ-223）。
                t.HasCheckConstraint("ck_task_lab_state",
                    "lab_uncovered_count >= 0 AND (kind = 'missed_lab_follow_up' OR (lab_uncovered_count = 0 AND NOT lab_reasons_resolved))"
                    + " AND (NOT lab_reasons_resolved OR last_match_state IS NOT DISTINCT FROM 'no_longer_matching')"
                    + " AND (outcome IS DISTINCT FROM 'lab_resolved' OR lab_reasons_resolved)");

                // 「先の予定か、作業の後の受診がある」と確かめた値（next-visit-follow-up.md 5.5・6.1）。受診中断の作業で、最後の抽出が判定できたときだけ真になる。
                // 印が NULL のときに条件の全体が NULL になって素通りしないよう、NULL でないことを先に照らす。
                t.HasCheckConstraint("ck_task_visit_found",
                    "NOT visit_or_booking_found OR (kind = 'missed_visit_follow_up' AND last_match_state IS NOT NULL AND last_match_state IN ('matching','no_longer_matching'))");
                t.HasCheckConstraint("ck_task_version", "version >= 1");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.LabUncoveredCount).HasDefaultValue(0);
            entity.Property(x => x.LabReasonsResolved).HasDefaultValue(false);
            entity.Property(x => x.VisitOrBookingFound).HasDefaultValue(false);
            entity.HasIndex(x => new { x.TenantId, x.PatientKeySystem, x.PatientKeyValue, x.Kind })
                .IsUnique().HasFilter("status = 'open'").HasDatabaseName("ux_task_open_per_patient_kind");
            entity.HasIndex(x => new { x.TenantId, x.Status, x.AssigneeStaffId });

            // 台帳の「閉じた後も」の列が、同じ登録の作業だけを指すための一意（外部キー fk_enrollment_still_matching_closed_task の先。遅らせて照らすので移行に SQL で書く。#1019）。
            entity.HasAlternateKey(x => new { x.TenantId, x.EnrollmentId, x.Id });

            // 作業の患者の鍵は、台帳の登録の鍵と同じ（DB が守る。HZ-001）。
            entity.HasOne<EnrollmentRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.EnrollmentId, x.PatientKeySystem, x.PatientKeyValue })
                .HasPrincipalKey(e => new { e.TenantId, e.Id, e.PatientKeySystem, e.PatientKeyValue })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TaskTriggerRow>(entity =>
        {
            entity.ToTable("task_trigger", t =>
            {
                t.HasCheckConstraint("ck_task_trigger_condition", $"condition_kind IN ({CareCodes.SqlList<ConditionKind>()})");
                t.HasCheckConstraint("ck_task_trigger_basis", $"reference_basis IN ({CareCodes.SqlList<ReferenceBasis>()})");
                t.HasCheckConstraint("ck_task_trigger_condition_basis", "(condition_kind = 'appointment_overdue') = (reference_basis = 'appointment')");
                t.HasCheckConstraint("ck_task_trigger_lab_basis", "(condition_kind = 'lab_order_without_result') = (reference_basis = 'lab_order')");
                t.HasCheckConstraint("ck_task_trigger_guide_basis", "(condition_kind = 'next_visit_unbooked') = (reference_basis = 'next_visit_guide')");
                t.HasCheckConstraint("ck_task_trigger_reference",
                    "(reference_basis IN ('appointment','last_visit','lab_order','next_visit_guide')) = (reference_ref IS NOT NULL)"
                    + " AND (reference_ref IS NULL OR reference_ref ~ '^[0-9A-Za-z][0-9A-Za-z:._-]{0,127}$')");
                t.HasCheckConstraint("ck_task_trigger_days", "threshold_days > 0 AND elapsed_days >= threshold_days");
                t.HasCheckConstraint("ck_task_trigger_seq", "seq >= 1");
            });
            entity.HasKey(x => new { x.TenantId, x.TaskId, x.Seq });

            // 検査漏れの理由は、指示ごとに1行（missed-lab-follow-up.md 6節）。
            entity.HasIndex(x => new { x.TenantId, x.TaskId, x.ReferenceRef }).IsUnique().HasFilter("reference_basis = 'lab_order'").HasDatabaseName("ux_task_trigger_lab_order");

            // 次回の目安の理由は、作業に1つまで（next-visit-follow-up.md 5.2・6.1）。
            entity.HasIndex(x => new { x.TenantId, x.TaskId }).IsUnique().HasFilter("condition_kind = 'next_visit_unbooked'").HasDatabaseName("ux_task_trigger_next_visit");
            entity.HasOne<TaskRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.TaskId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TaskAssignmentRow>(entity =>
        {
            entity.ToTable("task_assignment", t =>
            {
                t.HasCheckConstraint("ck_task_assignment_kind", $"kind IN ({CareCodes.SqlList<AssignmentKind>()})");
                t.HasCheckConstraint("ck_task_assignment_handoff", "(kind = 'handoff') = (from_staff_id IS NOT NULL)");
                t.HasCheckConstraint("ck_task_assignment_memo", $"memo IS NULL OR char_length(btrim(memo)) BETWEEN 1 AND {NoteMax}");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasIndex(x => new { x.TenantId, x.TaskId, x.ChangedAt });
            entity.HasOne<TaskRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.TaskId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ContactAttemptRow>(entity =>
        {
            entity.ToTable("contact_attempt", t =>
            {
                t.HasCheckConstraint("ck_contact_attempt_entry_kind", "entry_kind IN ('attempt','retraction')");
                t.HasCheckConstraint("ck_contact_attempt_method", $"method IS NULL OR method IN ({CareCodes.SqlList<ContactMethod>()})");
                t.HasCheckConstraint("ck_contact_attempt_result", $"result IS NULL OR result IN ({CareCodes.SqlList<ContactResult>()})");
                t.HasCheckConstraint("ck_contact_attempt_columns",
                    "(entry_kind = 'attempt' AND attempted_at IS NOT NULL AND method IS NOT NULL AND result IS NOT NULL AND entered_in_error_of IS NULL)"
                    + " OR (entry_kind = 'retraction' AND entered_in_error_of IS NOT NULL AND note IS NOT NULL AND attempted_at IS NULL AND method IS NULL AND result IS NULL)");
                t.HasCheckConstraint("ck_contact_attempt_note", $"note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND {NoteMax}");

                // 方法か結果が「その他」の試みのメモ必須（12.11 の7、REQ-807 の4）は、サーバーだけで確かめる。DB の CHECK にしない
                // （前の API はメモなしで受け付けていたので、前からある行・前の書き出しを移行と取り込みで止めない。tenant-export.md 17.11）。
                t.HasCheckConstraint("ck_contact_attempt_not_self", "entered_in_error_of IS NULL OR entered_in_error_of <> id");
                t.HasCheckConstraint("ck_contact_attempt_attempted_at", "attempted_at IS NULL OR attempted_at <= recorded_at");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.TaskId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.ClientRequestId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.EnteredInErrorOf }).IsUnique().HasFilter("entered_in_error_of IS NOT NULL")
                .HasDatabaseName("ux_contact_attempt_one_retraction");
            entity.HasOne<TaskRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.TaskId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);

            // 誤記の印は、同じ作業の試みしか指せない（5.2節。複合の外部キー）。
            entity.HasOne<ContactAttemptRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.TaskId, x.EnteredInErrorOf })
                .HasPrincipalKey(x => new { x.TenantId, x.TaskId, x.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SettingRow>(entity =>
        {
            entity.ToTable("setting", t =>
            {
                t.HasCheckConstraint("ck_setting_key", "key ~ '^care\\.[a-z0-9_.]{1,100}$'");
                t.HasCheckConstraint("ck_setting_revision", "revision >= 1");
            });
            entity.HasKey(x => new { x.TenantId, x.Key });
            entity.Property(x => x.Value).HasColumnType("jsonb");
        });

        modelBuilder.Entity<SettingChangeRow>(entity =>
        {
            entity.ToTable("setting_change", t =>
            {
                t.HasCheckConstraint("ck_setting_change_key", "key ~ '^care\\.[a-z0-9_.]{1,100}$'");
                t.HasCheckConstraint("ck_setting_change_reason", "char_length(btrim(reason)) BETWEEN 1 AND 500");
                t.HasCheckConstraint("ck_setting_change_revision", "revision >= 1");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Value).HasColumnType("jsonb");
            entity.HasIndex(x => new { x.TenantId, x.Key, x.Revision }).IsUnique();
        });

        // 登録の前の確かめで連携元の患者を引いた記録（#308、fhir-read-api.md 9節）。追記だけ。looked_up_at の既定は DB の時計。
        modelBuilder.Entity<SourcePatientLookupRow>(entity =>
        {
            entity.ToTable("source_patient_lookup", t =>
            {
                t.HasCheckConstraint("ck_source_patient_lookup_patient_key", PatientKeyCheck);
                t.HasCheckConstraint("ck_source_patient_lookup_result", $"result IN ({SourcePatientLookupResults.SqlList})");

                // 似た患者の数（care-enrollment.md 8.1）。NULL は「数えられなかった」。患者をちょうど1人読めたとき以外は数を持たない。
                t.HasCheckConstraint("ck_source_patient_lookup_counts",
                    "(same_kana_count IS NULL OR same_kana_count >= 0) AND (same_birth_date_count IS NULL OR same_birth_date_count >= 0)"
                    + " AND (same_kana_and_birth_date_count IS NULL OR same_kana_and_birth_date_count >= 0)");
                t.HasCheckConstraint("ck_source_patient_lookup_counts_readable",
                    "result = 'readable' OR (same_kana_count IS NULL AND same_birth_date_count IS NULL AND same_kana_and_birth_date_count IS NULL)");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.LookedUpAt).HasDefaultValueSql("now()");

            // 登録（enrollment.confirmed_lookup_id）が、同じ患者・同じ職員の確かめだけを指すための候補キー（care-enrollment.md 8.1・8.2）。
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientKeySystem, x.PatientKeyValue, x.LookedUpBy }).HasName("ak_source_patient_lookup_key_and_staff");
            entity.HasIndex(x => new { x.TenantId, x.PatientKeySystem, x.PatientKeyValue, x.LookedUpAt });
        });
    }
}

/// <summary>
/// 登録の前の確かめで連携元の患者を引いた記録（care.source_patient_lookup。#308、#326 の対策1。fhir-read-api.md 3.6・8.2・9節）。追記だけ。
/// 監査 care.source_patient_looked_up は、この行を対象（care_source_patient_lookup）にして同じトランザクションで積む。
/// 氏名・生年月日など、引いた結果の表示は保存しない。
/// </summary>
internal sealed class SourcePatientLookupRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string PatientKeySystem { get; set; }

    public required string PatientKeyValue { get; set; }

    public StaffId LookedUpBy { get; set; }

    public DateTimeOffset LookedUpAt { get; set; }

    public required string Result { get; set; }

    /// <summary>同じ読みの、ほかの患者の数（本人を除く。care-enrollment.md 4・8.1節）。NULL は「数えられなかった」で、0（いない）と読まない。</summary>
    public int? SameKanaCount { get; set; }

    public int? SameBirthDateCount { get; set; }

    public int? SameKanaAndBirthDateCount { get; set; }
}

/// <summary>確かめの結果の符号（9節。Core の SourceState の符号と、連携元が読めない・構成がない）。</summary>
internal static class SourcePatientLookupResults
{
    public const string SourceUnavailable = "source_unavailable";
    public const string NotConfigured = "not_configured";

    /// <summary>
    /// 確かめ（登録の前）は台帳の登録と照らさないので、本人の照らしの状態（identity_mismatch・identity_unconfirmed）は入らない。
    /// 本人の照らしを足したとき（#587）に、この CHECK を広げないよう連携元の引きの状態だけに限った。
    /// </summary>
    public static string SqlList =>
        string.Join(",", Enum.GetValues<SourceState>().Where(s => !IdentityRules.IsIdentityFailure(s)).Select(s => $"'{CareCodes.Code(s)}'"))
        + $",'{SourceUnavailable}','{NotConfigured}'";
}

/// <summary>管理対象の台帳（5.2節の care.enrollment）。</summary>
internal sealed class EnrollmentRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string PatientKeySystem { get; set; }

    public required string PatientKeyValue { get; set; }

    public required string Program { get; set; }

    public required string Status { get; set; }

    public StaffId? PrimaryStaffId { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public StaffId StartedBy { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    public StaffId? EndedBy { get; set; }

    public string? EndReason { get; set; }

    public string? EndNote { get; set; }

    public Guid? LastRunId { get; set; }

    public string? LastSourceState { get; set; }

    public Guid? SourceStateSinceRunId { get; set; }

    /// <summary>
    /// 登録のときに職員が確かめ、サーバーが連携元と照らした生年月日（5.2節の identity_birth_date。6.5節の confirmedBirthDate）。
    /// 本人を見分けるための照らしの値で、表示にも応答にも出さず、連携元の値が変わっても書き換えない（5.3節。DB のトリガー enrollment_guard が守る）。
    /// NULL はこの列を足す移行より前の登録だけで、identity_unconfirmed として扱う（6.7節）。
    /// </summary>
    public DateOnly? IdentityBirthDate { get; set; }

    /// <summary>
    /// 最後の抽出で「閉じた後も条件に当たり続けている」と判定したときの、その閉じた作業（6.4節）。それ以外は NULL。
    /// 閉じた作業の行は書き換えないので、どの患者が当たり続けているかを一覧の別の欄に出すために台帳の側に持つ（5.2節）。
    /// この登録の作業しか指せないことを DB の外部キーが守る（移行 StillMatchingTaskOfSameEnrollment。EF のモデルには出ない。#1019）。対応済みであることはアプリだけが守る。
    /// </summary>
    public Guid? StillMatchingClosedTaskId { get; set; }

    /// <summary>
    /// 検査漏れの「閉じた後も」の列（missed-lab-follow-up.md 5.3・6節）。当たる指示を片付けている作業のうち、閉じた日時が最も新しいもの。
    /// 受診中断の列と同じく、この登録の作業しか指せないことを DB の外部キーが守る（移行 MissedLabFollowUp。EF のモデルには出ない）。
    /// </summary>
    public Guid? StillMatchingClosedLabTaskId { get; set; }

    /// <summary>
    /// どの確かめ（care.source_patient_lookup）から作った登録か（care-enrollment.md 8.2）。職員が何を見て確かめたかを後からたどり、送り直しを見分けるため。
    /// 書き換えない（DB のトリガー enrollment_guard が守る）。NULL はこの列を足す移行より前の登録だけ。
    /// </summary>
    public Guid? ConfirmedLookupId { get; set; }

    public int Version { get; set; }
}

/// <summary>
/// 台帳の登録の主担当の履歴（care.enrollment_primary_staff_change。care-enrollment.md 8.3、REQ-802 の6）。追記だけ。
/// 登録で1行（版1。主担当なしでも1行）、変えるたびに1行。<see cref="EnrollmentVersion"/> は、その変更でできた登録の版。
/// </summary>
internal sealed class EnrollmentPrimaryStaffChangeRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public Guid EnrollmentId { get; set; }

    public int EnrollmentVersion { get; set; }

    public StaffId? FromStaffId { get; set; }

    public StaffId? ToStaffId { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public StaffId ChangedBy { get; set; }
}

/// <summary>抽出の実行（5.2節の care.extraction_run。追記だけ）。</summary>
internal sealed class ExtractionRunRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public DateTimeOffset RunAt { get; set; }

    public DateOnly AsOfDate { get; set; }

    public StaffId RunBy { get; set; }

    public int? OverdueDays { get; set; }

    public int? SinceLastVisitDays { get; set; }

    public int? EarlyWindowDays { get; set; }

    public int? RepickAfterCloseDays { get; set; }

    public string[] FailsafeSettingKeys { get; set; } = [];

    public string[] VisitClasses { get; set; } = [];

    public required string Outcome { get; set; }

    public int EnrolledCount { get; set; }

    public int CreatedCount { get; set; }

    public int AlreadyOpenCount { get; set; }

    public int SuppressedCount { get; set; }

    public int UnreadableCount { get; set; }

    public int OutOfScopeCount { get; set; }

    public int NotMatchingCount { get; set; }

    /// <summary>検査漏れの条件（C3）の日数。使っていない・設定が読めないなら null で、下の4つは0（missed-lab-follow-up.md 6節）。</summary>
    public int? LabOverdueDays { get; set; }

    public int LabCreatedCount { get; set; }

    public int LabAlreadyOpenCount { get; set; }

    public int LabSuppressedCount { get; set; }

    public int LabNotMatchingCount { get; set; }

    /// <summary>次回の目安の条件（C4）の日数。使っていない・設定が読めないなら null（読めなかったことは <see cref="FailsafeSettingKeys"/> に残る）。</summary>
    public int? NextVisitOverdueDays { get; set; }
}

/// <summary>作業（5.2節の care.task）。閉じた作業は書き換えない（トリガー）。</summary>
internal sealed class TaskRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string Kind { get; set; }

    public Guid EnrollmentId { get; set; }

    public required string PatientKeySystem { get; set; }

    public required string PatientKeyValue { get; set; }

    public required string Status { get; set; }

    public StaffId? AssigneeStaffId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid CreatedByRunId { get; set; }

    /// <summary>作ったときの事実の指紋（受診中断だけ。検査漏れは null）。</summary>
    public string? FactFingerprint { get; set; }

    public string? Outcome { get; set; }

    public string? OutcomeAppointmentRef { get; set; }

    public string? CancelReason { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    public StaffId? ClosedBy { get; set; }

    public string? CloseNote { get; set; }

    public Guid? LastRunId { get; set; }

    public string? LastMatchState { get; set; }

    /// <summary>この作業の理由にない、いま当たる指示の数（検査漏れだけ。最後に判定できた抽出のもの。missed-lab-follow-up.md 5.2・5.4）。</summary>
    public int LabUncoveredCount { get; set; }

    /// <summary>理由の指示がすべて読めて、どれも結果があるか終わっていると、最後の抽出が確かめたか（検査漏れだけ。5.4）。</summary>
    public bool LabReasonsResolved { get; set; }

    /// <summary>
    /// 先の予定か、作業の後の受診があり、「予定の超過」「最終受診からの期間」にはもう当たらないと、最後の抽出が確かめたか（受診中断だけ。next-visit-follow-up.md 5.5）。
    /// 印（<see cref="LastMatchState"/>）とは別に決める：受診しただけで目安の漏れが残っている作業は、matching のまま真になる。
    /// </summary>
    public bool VisitOrBookingFound { get; set; }

    public int Version { get; set; }
}

/// <summary>拾った理由（5.2節の care.task_trigger。作るときに書き、変えない）。</summary>
internal sealed class TaskTriggerRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public Guid TaskId { get; set; }

    public int Seq { get; set; }

    public required string ConditionKind { get; set; }

    public required string ReferenceBasis { get; set; }

    public string? ReferenceRef { get; set; }

    public DateOnly ReferenceDate { get; set; }

    public int ThresholdDays { get; set; }

    public int ElapsedDays { get; set; }

    public DateOnly AsOfDate { get; set; }
}

/// <summary>割当と引継ぎの履歴（5.2節の care.task_assignment。追記だけ）。</summary>
internal sealed class TaskAssignmentRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public Guid TaskId { get; set; }

    public StaffId? FromStaffId { get; set; }

    public StaffId ToStaffId { get; set; }

    public required string Kind { get; set; }

    public string? Memo { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public StaffId ChangedBy { get; set; }
}

/// <summary>連絡の試みと、その誤記の印（5.2節の care.contact_attempt。追記だけ）。</summary>
internal sealed class ContactAttemptRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public Guid TaskId { get; set; }

    public required string EntryKind { get; set; }

    public Guid ClientRequestId { get; set; }

    public DateTimeOffset? AttemptedAt { get; set; }

    public string? Method { get; set; }

    public string? Result { get; set; }

    public string? Note { get; set; }

    public Guid? EnteredInErrorOf { get; set; }

    public DateTimeOffset RecordedAt { get; set; }

    public StaffId RecordedBy { get; set; }
}

/// <summary>
/// 継続管理の設定のいまの値（7.1節。tenant-settings.md 4.1 の setting_values と同じ形）。設定のモジュール（ADR-0014）ができるまでの、このモジュールの置き場所。
/// </summary>
internal sealed class SettingRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public required string Key { get; set; }

    public string? Value { get; set; }

    public long Revision { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public UserId UpdatedBy { get; set; }
}

/// <summary>継続管理の設定の変更の記録（追記だけ。理由を残す。監査ログには値・理由を入れない）。</summary>
internal sealed class SettingChangeRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string Key { get; set; }

    public long Revision { get; set; }

    public string? OldValue { get; set; }

    public string? Value { get; set; }

    public required string Reason { get; set; }

    public UserId ChangedBy { get; set; }

    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>dotnet ef で移行ファイルを作るときだけ使う。実際のDBには接続しない。</summary>
internal sealed class CareSupportDbContextDesignTimeFactory : IDesignTimeDbContextFactory<CareSupportDbContext>
{
    public CareSupportDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CareSupportDbContext>();
        CareSupportDbContext.Configure(options, "Host=localhost;Database=design_time_only");
        return new CareSupportDbContext(options.Options);
    }
}
