using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;

namespace Zero.Modules.Reception;

/// <summary>
/// 受付のモジュールの表（reception スキーマ。docs/specs/visit-flow.md 5.1節）。どの表も医療機関で分ける（行単位のセキュリティは移行の SQL で付ける）。
/// 移行の SQL で足すもの（EF のモデルには出ない）：行単位のセキュリティ、権限、encounter_state の守る列のトリガー
/// （tenant_id・encounter_id の書き換えを所有者のトリガーで拒む。SQLSTATE <see cref="ReceptionModule.GuardTriggerSqlState"/>）。
/// 追記だけの表（encounter・encounter_status_change）には、zero_app に SELECT と INSERT だけを与える。
/// </summary>
internal sealed class ReceptionDbContext : TenantScopedDbContext
{
    public ReceptionDbContext(DbContextOptions<ReceptionDbContext> options, TenantScope scope)
        : base(options, scope)
    {
    }

    /// <summary>移行と、移行ファイルを作るときだけに使う。</summary>
    internal ReceptionDbContext(DbContextOptions<ReceptionDbContext> options)
        : base(options)
    {
    }

    public DbSet<DepartmentRow> Departments => Set<DepartmentRow>();

    /// <summary>診療科の変更の記録（reception.department_change。追記だけ。#1635）。</summary>
    public DbSet<DepartmentChangeRow> DepartmentChanges => Set<DepartmentChangeRow>();

    public DbSet<EncounterRow> Encounters => Set<EncounterRow>();

    public DbSet<StatusChangeRow> StatusChanges => Set<StatusChangeRow>();

    public DbSet<StateRow> States => Set<StateRow>();

    public DbSet<PatientDayRow> PatientDays => Set<PatientDayRow>();

    public DbSet<AppointmentRow> Appointments => Set<AppointmentRow>();

    public DbSet<AppointmentEventRow> AppointmentEvents => Set<AppointmentEventRow>();

    public DbSet<AppointmentStateRow> AppointmentStates => Set<AppointmentStateRow>();

    public DbSet<InsuranceSelectionRow> InsuranceSelections => Set<InsuranceSelectionRow>();

    public DbSet<InsuranceSelectionMemberRow> InsuranceSelectionMembers => Set<InsuranceSelectionMemberRow>();

    public DbSet<EligibilityCheckRow> EligibilityChecks => Set<EligibilityCheckRow>();

    /// <summary>受付の設定の変更の記録（reception.setting_change。追記だけ。#545、reception-list-remaining.md 6.3）。</summary>
    public DbSet<ReceptionSettingChangeRow> SettingChanges => Set<ReceptionSettingChangeRow>();

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", ReceptionModule.Schema))
            .UseSnakeCaseNamingConvention();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<PatientId>().HaveConversion<GuidIdentifierValueConverter<PatientId>>();
        configurationBuilder.Properties<StaffId>().HaveConversion<GuidIdentifierValueConverter<StaffId>>();
        configurationBuilder.Properties<EncounterId>().HaveConversion<GuidIdentifierValueConverter<EncounterId>>();
        configurationBuilder.Properties<DepartmentId>().HaveConversion<GuidIdentifierValueConverter<DepartmentId>>();
        configurationBuilder.Properties<AppointmentId>().HaveConversion<GuidIdentifierValueConverter<AppointmentId>>();
        configurationBuilder.Properties<UserId>().HaveConversion<GuidIdentifierValueConverter<UserId>>();
        configurationBuilder.Properties<EncounterInsuranceSelectionId>().HaveConversion<GuidIdentifierValueConverter<EncounterInsuranceSelectionId>>();
        configurationBuilder.Properties<EncounterEligibilityCheckId>().HaveConversion<GuidIdentifierValueConverter<EncounterEligibilityCheckId>>();
        configurationBuilder.Properties<InsuranceId>().HaveConversion<GuidIdentifierValueConverter<InsuranceId>>();
        configurationBuilder.Properties<InsuranceVersionId>().HaveConversion<GuidIdentifierValueConverter<InsuranceVersionId>>();
        configurationBuilder.Properties<InsuranceSelectionPosition>().HaveConversion<InsuranceSelectionPositionConverter>();
    }

    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(ReceptionModule.Schema);

        modelBuilder.Entity<DepartmentRow>(entity =>
        {
            entity.ToTable("department", t =>
            {
                t.HasCheckConstraint("ck_department_code", "code ~ '^[0-9A-Za-z]{1,10}$'");
                t.HasCheckConstraint("ck_department_name", "char_length(name) BETWEEN 1 AND 40");
                t.HasCheckConstraint("ck_department_revision", "revision >= 1");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            // active の既定 true は移行の SQL で付ける（EF の既定値にすると、false を入れたときに既定値と見分けられないため）。
            entity.Property(x => x.Revision).HasDefaultValue(1).HasSentinel(0);
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });

        // 診療科の変更の記録（#1635）。追記だけ（zero_app は SELECT・INSERT）。
        modelBuilder.Entity<DepartmentChangeRow>(entity =>
        {
            entity.ToTable("department_change", t =>
            {
                t.HasCheckConstraint("ck_department_change_kind", "kind IN ('created','updated')");
                t.HasCheckConstraint("ck_department_change_name", "char_length(name) BETWEEN 1 AND 40");
                t.HasCheckConstraint("ck_department_change_previous_name", "previous_name IS NULL OR char_length(previous_name) BETWEEN 1 AND 40");
                t.HasCheckConstraint("ck_department_change_revision", "revision >= 1");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.ChangedAt).HasDefaultValueSql("now()");
            entity.HasIndex(x => new { x.TenantId, x.DepartmentId, x.Revision }).IsUnique();
            entity.HasOne<DepartmentRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.DepartmentId }).HasPrincipalKey(d => new { d.TenantId, d.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EncounterRow>(entity =>
        {
            entity.ToTable("encounter", t =>
            {
                t.HasCheckConstraint("ck_encounter_visit_kind", "visit_kind IN ('first','return')");
                t.HasCheckConstraint("ck_encounter_same_day_reason", "same_day_reason IS NULL OR char_length(btrim(same_day_reason)) BETWEEN 1 AND 200");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.AcceptedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId });
            entity.HasIndex(x => new { x.TenantId, x.AcceptedBy, x.CreateRequestId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.PatientId, x.ServiceDate });
            entity.HasIndex(x => new { x.TenantId, x.ServiceDate });
            entity.HasIndex(x => new { x.TenantId, x.AppointmentId });
            entity.HasOne<DepartmentRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.DepartmentId }).HasPrincipalKey(d => new { d.TenantId, d.Id }).OnDelete(DeleteBehavior.Restrict);

            // 予約への結び付き（#368、appointments.md 5.2節）。次の2つは移行の SQL にある（EF のモデルには出ない。列が NULL 可なので EF の代替キーにできない）：
            // 一意 (tenant_id, id, appointment_id)（予約の出来事からの外部キーの参照先）と、
            // 外部キー (tenant_id, appointment_id, patient_id) → reception.appointment (tenant_id, id, patient_id)（予約と受付の患者が同じ。HZ-204 の (a)）。
        });

        modelBuilder.Entity<StatusChangeRow>(entity =>
        {
            entity.ToTable("encounter_status_change", t =>
            {
                t.HasCheckConstraint("ck_encounter_status_change_sequence", "sequence >= 1");
                t.HasCheckConstraint("ck_encounter_status_change_first", "(sequence = 1) = (from_status IS NULL)");
                t.HasCheckConstraint("ck_encounter_status_change_from_status", $"from_status IS NULL OR from_status IN ({EncounterStatusCodes.SqlList})");
                t.HasCheckConstraint("ck_encounter_status_change_to_status", $"to_status IN ({EncounterStatusCodes.SqlList})");
                t.HasCheckConstraint("ck_encounter_status_change_cause",
                    "cause IN ('accepted','examination_started','record_finalized','billing_submitted','settlement_confirmed','cancelled','preinterview_recorded','manual_revert')");
                // 理由は取消と手での戻しだけ（#545、reception-list-remaining.md 6.1）。cause は非NULL なので左右の項が NULL にならない。
                // 空白だけの理由を DB でも拒む（btrim の既定は半角の空白だけなので、タブ・改行・全角の空白も除く。RL-14）。
                t.HasCheckConstraint("ck_encounter_status_change_reason",
                    "(cause IN ('cancelled','manual_revert') AND reason IS NOT NULL AND char_length(btrim(reason, ' ' || chr(9) || chr(10) || chr(13) || chr(12288))) BETWEEN 1 AND 200) OR (cause NOT IN ('cancelled','manual_revert') AND reason IS NULL)");
                // 手での戻しの二重送信の鍵は戻しの行だけ（6.1）。
                t.HasCheckConstraint("ck_encounter_status_change_request_id", "(cause = 'manual_revert') = (request_id IS NOT NULL)");
                // 手での戻しの組（4.2 の表）。from_status IS NOT NULL を明示する（NULL の行で IN が NULL になり CHECK を素通りするため。lessons）。
                t.HasCheckConstraint("ck_encounter_status_change_manual_revert",
                    "cause <> 'manual_revert' OR (from_status IS NOT NULL AND (from_status, to_status) IN "
                    + "(('pre_examined','accepted'), ('in_examination','accepted'), ('in_examination','pre_examined'), ('examination_finished','in_examination')))");
                t.HasCheckConstraint("ck_encounter_status_change_source",
                    "(cause IN ('record_finalized','billing_submitted','settlement_confirmed','preinterview_recorded')) = (source_id IS NOT NULL)");
                // 会計済み（billing-link-m3.md 14.3）：to_status = 'settled' は原因 settlement_confirmed だけ（source_id は会計済みの記録。上の CHECK で非NULL）。
                t.HasCheckConstraint("ck_encounter_status_change_settled_cause", "(to_status = 'settled') = (cause = 'settlement_confirmed')");
                // 遷移の主体（ADR-0038 決定4、billing-automation.md 8.2）：system（背景の処理）は職員の列が NULL で、会計連携の送信が進めた行だけ。
                t.HasCheckConstraint("ck_encounter_status_change_changed_by_kind", "changed_by_kind IN ('staff','system')");
                t.HasCheckConstraint("ck_encounter_status_change_changed_by", "(changed_by_kind = 'staff') = (changed_by IS NOT NULL)");
                t.HasCheckConstraint("ck_encounter_status_change_system_cause", "changed_by_kind = 'staff' OR cause = 'billing_submitted'");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.ChangedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.EncounterId, x.Sequence });
            entity.HasAlternateKey(x => new { x.TenantId, x.EncounterId, x.Sequence, x.ToStatus });
            entity.HasOne<EncounterRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.EncounterId }).HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Restrict);

            // 手での戻しの二重送信の鍵（職員ごと。6.1）。
            entity.HasIndex(x => new { x.TenantId, x.ChangedBy, x.RequestId }).IsUnique().HasFilter("request_id IS NOT NULL")
                .HasDatabaseName("ux_encounter_status_change_manual_request");
        });

        // 受付の設定の変更の記録（6.3。billing_link.setting_change と同じ形）。追記だけ（zero_app は SELECT・INSERT）。キーごとに最も新しい revision がいまの値。
        modelBuilder.Entity<ReceptionSettingChangeRow>(entity =>
        {
            entity.ToTable("setting_change", t =>
            {
                t.HasCheckConstraint("ck_setting_change_key", "key ~ '^reception\\.[a-z0-9_.]{1,100}$'");
                t.HasCheckConstraint("ck_setting_change_revision", "revision >= 1");
                t.HasCheckConstraint("ck_setting_change_reason", "char_length(btrim(reason)) BETWEEN 1 AND 500");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.OldValue).HasColumnType("jsonb");
            entity.Property(x => x.Value).HasColumnType("jsonb");
            entity.Property(x => x.ChangedAt).HasDefaultValueSql("now()");
            entity.HasIndex(x => new { x.TenantId, x.Key, x.Revision }).IsUnique().HasDatabaseName("ux_setting_change_key_revision");
        });

        modelBuilder.Entity<StateRow>(entity =>
        {
            // 守る列（tenant_id・encounter_id）の書き換えを拒むトリガーは移行の SQL にある（EF のモデルには出ない）。
            entity.ToTable("encounter_state");
            entity.HasKey(x => new { x.TenantId, x.EncounterId });
            entity.HasOne<EncounterRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.EncounterId }).HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Restrict);

            // いまの状態は、必ず実在する遷移の行き先と一致する（遷移を書かずに状態だけを変えると DB が拒む。visit-flow.md 5.1節）。
            entity.HasOne<StatusChangeRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.EncounterId, x.LastSequence, x.Status })
                .HasPrincipalKey(c => new { c.TenantId, c.EncounterId, c.Sequence, c.ToStatus })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PatientDayRow>(entity =>
        {
            // 書き込みは INSERT … ON CONFLICT DO UPDATE の SQL だけで行う（同じ患者・同じ日の受付の作成を1件ずつにするロック）。
            entity.ToTable("patient_day", t => t.HasCheckConstraint("ck_patient_day_encounter_count", "encounter_count >= 0"));
            entity.HasKey(x => new { x.TenantId, x.PatientId, x.ServiceDate });
        });

        BuildAppointmentModel(modelBuilder);
        BuildInsuranceModel(modelBuilder);
    }

    /// <summary>
    /// 受付の保険の選択と受付の資格確認の3つの表（docs/specs/reception-insurance.md 5節。#530）。どれも追記だけ（zero_app は SELECT と INSERT だけ）。
    /// 移行の SQL で足すもの（EF のモデルには出ない）：選択のつながりの外部キー (tenant_id, encounter_id, prev_sequence) → (tenant_id, encounter_id, sequence)、
    /// 行単位のセキュリティ、権限。保険の件・版・確かめの記録の列は Patients の行を指すが、スキーマをまたぐ外部キーは張らない（ADR-0016）。
    /// </summary>
    private static void BuildInsuranceModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InsuranceSelectionRow>(entity =>
        {
            entity.ToTable("encounter_insurance_selection", t =>
            {
                t.HasCheckConstraint("ck_encounter_insurance_selection_sequence", "sequence >= 1");
                t.HasCheckConstraint("ck_encounter_insurance_selection_first", "(sequence = 1) = (prev_sequence IS NULL)");
                t.HasCheckConstraint("ck_encounter_insurance_selection_prev", "prev_sequence IS NULL OR prev_sequence = sequence - 1");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.SelectedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId });
            entity.HasAlternateKey(x => new { x.TenantId, x.EncounterId, x.Sequence });
            entity.HasIndex(x => new { x.TenantId, x.RequestId }).IsUnique();

            // 選択の患者は受付の患者と必ず同じ（受付の (tenant_id, id, patient_id) を指す。HZ-143）。
            entity.HasOne<EncounterRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.EncounterId, x.PatientId })
                .HasPrincipalKey(e => new { e.TenantId, e.Id, e.PatientId }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InsuranceSelectionMemberRow>(entity =>
        {
            entity.ToTable("encounter_insurance_selection_member", t =>
            {
                t.HasCheckConstraint("ck_encounter_insurance_selection_member_position", "position BETWEEN 0 AND 4");
                t.HasCheckConstraint("ck_encounter_insurance_selection_member_kind", "kind IN ('medical','public_expense')");
                // 位置0は主保険だけ、1〜4は公費だけ（どちらの列も非NULLなので NULL で素通りしない）。
                t.HasCheckConstraint("ck_encounter_insurance_selection_member_position_kind", "(position = 0) = (kind = 'medical')");
            });
            entity.HasKey(x => new { x.TenantId, x.SelectionId, x.Position });
            entity.HasIndex(x => new { x.TenantId, x.SelectionId, x.InsuranceId }).IsUnique();
            entity.HasOne<InsuranceSelectionRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.SelectionId, x.PatientId })
                .HasPrincipalKey(s => new { s.TenantId, s.Id, s.PatientId }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EligibilityCheckRow>(entity =>
        {
            entity.ToTable("encounter_eligibility_check", t =>
            {
                t.HasCheckConstraint("ck_encounter_eligibility_check_sequence", "sequence >= 1");
                t.HasCheckConstraint("ck_encounter_eligibility_check_outcome", "outcome IN ('verified','not_verified')");
                t.HasCheckConstraint("ck_encounter_eligibility_check_method", $"method IN ({EligibilityCodes.MethodSqlList})");
                t.HasCheckConstraint("ck_encounter_eligibility_check_target_kind", "target_kind IN ('medical','public_expense')");
                // 確認できたなら方法と保険が要る（outcome は非NULL。method・insurance_id が NULL なら右の項が false になり拒まれる）。
                t.HasCheckConstraint("ck_encounter_eligibility_check_verified", "outcome = 'not_verified' OR (method IS NOT NULL AND insurance_id IS NOT NULL)");
                t.HasCheckConstraint("ck_encounter_eligibility_check_patient_verification", "outcome = 'verified' OR patient_verification_id IS NULL");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.CheckedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.EncounterId, x.Sequence });
            entity.HasIndex(x => new { x.TenantId, x.RequestId }).IsUnique();
            entity.HasOne<EncounterRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.EncounterId, x.PatientId })
                .HasPrincipalKey(e => new { e.TenantId, e.Id, e.PatientId }).OnDelete(DeleteBehavior.Restrict);
        });
    }

    /// <summary>
    /// 予約の3つの表（docs/specs/appointments.md 5.2節）。書き込みは AppointmentStore の SQL だけで行う（EF の変更の追跡を使わない）。
    /// 移行の SQL で足すもの（EF のモデルには出ない）：出来事のつながりの外部キー
    /// (tenant_id, appointment_id, previous_sequence, from_status) → (tenant_id, appointment_id, sequence, to_status)、
    /// 出来事 → 受付の外部キー（T-1 では (tenant_id, encounter_id) → reception.encounter。T-2 で予約も含める形に変える）、
    /// appointment_state の守る列のトリガー、行単位のセキュリティ、権限（appointment・appointment_event は SELECT と INSERT だけ）。
    /// </summary>
    private static void BuildAppointmentModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AppointmentRow>(entity =>
        {
            entity.ToTable("appointment");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId }); // 受付から予約と患者の組で指す（T-2）
            entity.HasIndex(x => new { x.TenantId, x.CreatedBy, x.CreateRequestId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.PatientId });
        });

        modelBuilder.Entity<AppointmentEventRow>(entity =>
        {
            entity.ToTable("appointment_event", t =>
            {
                t.HasCheckConstraint("ck_appointment_event_sequence", "sequence >= 1");
                // 2つ目の項の IS NOT NULL を省かない（省くと sequence >= 2 で previous_sequence が NULL の行が NULL で素通りする。5.2節の注）。
                t.HasCheckConstraint("ck_appointment_event_previous_sequence",
                    "(sequence = 1 AND previous_sequence IS NULL) OR (sequence > 1 AND previous_sequence IS NOT NULL AND previous_sequence = sequence - 1)");
                t.HasCheckConstraint("ck_appointment_event_from_status", "(previous_sequence IS NULL) = (from_status IS NULL)");
                t.HasCheckConstraint("ck_appointment_event_to_status", $"to_status IN ({AppointmentCodes.StatusSqlList})");
                // 1件目を別の項に分ける（IN に NULL を含む組を書くと、from_status が NULL の行が NULL で素通りする。5.2節の注）。
                t.HasCheckConstraint("ck_appointment_event_cause", AppointmentCodes.TransitionCheckSql);
                t.HasCheckConstraint("ck_appointment_event_start_time", "date_part('second', start_time) = 0");
                t.HasCheckConstraint("ck_appointment_event_duration", "duration_minutes BETWEEN 5 AND 480");
                t.HasCheckConstraint("ck_appointment_event_kind", $"kind IN ({AppointmentCodes.KindSqlList})");
                t.HasCheckConstraint("ck_appointment_event_memo", "memo IS NULL OR char_length(memo) BETWEEN 1 AND 500");
                t.HasCheckConstraint("ck_appointment_event_encounter", "(to_status IN ('arrived','fulfilled')) = (encounter_id IS NOT NULL)");
                t.HasCheckConstraint("ck_appointment_event_cancel_reason_kind", $"cancel_reason_kind IN ({AppointmentCodes.CancelReasonKindSqlList})");
                t.HasCheckConstraint("ck_appointment_event_cancel_reason_kind_presence", "(cause = 'cancelled') = (cancel_reason_kind IS NOT NULL)");
                t.HasCheckConstraint("ck_appointment_event_reason", "reason IS NULL OR char_length(reason) BETWEEN 1 AND 200");
                t.HasCheckConstraint("ck_appointment_event_reason_cause", "reason IS NULL OR cause IN ('cancelled','noshow_reverted','changed')");
                t.HasCheckConstraint("ck_appointment_event_other_reason", "cancel_reason_kind IS DISTINCT FROM 'other' OR reason IS NOT NULL");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.ChangedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.AppointmentId, x.Sequence });
            entity.HasAlternateKey(x => new { x.TenantId, x.AppointmentId, x.Sequence, x.ToStatus }); // つながりの外部キーの参照先（移行の SQL）
            entity.HasAlternateKey(x => new { x.TenantId, x.AppointmentId, x.Sequence, x.ToStatus, x.ServiceDate }); // いまの状態の行からの参照先
            entity.HasOne<AppointmentRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.AppointmentId }).HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<DepartmentRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.DepartmentId }).HasPrincipalKey(d => new { d.TenantId, d.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AppointmentStateRow>(entity =>
        {
            // 守る列（tenant_id・appointment_id）の書き換えを拒むトリガーは移行の SQL にある（EF のモデルには出ない）。
            entity.ToTable("appointment_state");
            entity.HasKey(x => new { x.TenantId, x.AppointmentId });
            entity.HasIndex(x => new { x.TenantId, x.ServiceDate });
            entity.HasOne<AppointmentRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.AppointmentId }).HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);

            // いまの状態と予約の日は、必ず最後の出来事と一致する（出来事を書かずに状態・日付だけを変えると DB が拒む。5.2節）。
            entity.HasOne<AppointmentEventRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.AppointmentId, x.LastSequence, x.Status, x.ServiceDate })
                .HasPrincipalKey(e => new { e.TenantId, e.AppointmentId, e.Sequence, e.ToStatus, e.ServiceDate })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>診療科（医療機関ごとの一覧）。</summary>
internal sealed class DepartmentRow : ITenantScoped
{
    public DepartmentId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string Code { get; set; }

    public required string Name { get; set; }

    public int DisplayOrder { get; set; }

    public bool Active { get; set; }

    /// <summary>同時の変更を見分ける版番号（作ったときが1。変えるたびに1増える。#1635）。</summary>
    public int Revision { get; set; } = 1;
}

/// <summary>診療科の変更の記録（誰が・いつ・前の名前。追記だけ。#1635）。</summary>
internal sealed class DepartmentChangeRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public DepartmentId DepartmentId { get; set; }

    /// <summary>created か updated。</summary>
    public required string Kind { get; set; }

    public required string Name { get; set; }

    /// <summary>この変更で名前が変わったときの、前の名前。変わらなければ null。</summary>
    public string? PreviousName { get; set; }

    public int DisplayOrder { get; set; }

    public bool Active { get; set; }

    public int Revision { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public StaffId ChangedBy { get; set; }
}

/// <summary>受付（1件1行、変えない）。保険は持たない（M3 で受付と保険の選択を結ぶ表を足す。visit-flow.md 10.2節）。</summary>
internal sealed class EncounterRow : ITenantScoped
{
    public EncounterId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public DateOnly ServiceDate { get; set; }

    public DateTimeOffset AcceptedAt { get; set; }

    public StaffId AcceptedBy { get; set; }

    public DepartmentId DepartmentId { get; set; }

    public StaffId AttendingPhysician { get; set; }

    public required string VisitKind { get; set; }

    public string? SameDayReason { get; set; }

    public bool IdentityLinkAcknowledged { get; set; }

    public Guid CreateRequestId { get; set; }

    /// <summary>予約から作った受付なら、その予約（予約なしの受付・M2.5 の受付は null）。予約と受付の患者は同じ（外部キー）。</summary>
    public AppointmentId? AppointmentId { get; set; }
}

/// <summary>状態の遷移（追記だけ）。</summary>
internal sealed class StatusChangeRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public EncounterId EncounterId { get; set; }

    public int Sequence { get; set; }

    public string? FromStatus { get; set; }

    public required string ToStatus { get; set; }

    public required string Cause { get; set; }

    public string? Reason { get; set; }

    public Guid? SourceId { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    /// <summary>遷移を書かせた職員。主体の種類が system（背景の処理。ADR-0038 決定4）のときだけ null。</summary>
    public StaffId? ChangedBy { get; set; }

    /// <summary>主体の種類（staff・system）。system は原因 billing_submitted の行だけ（CHECK）。</summary>
    public string ChangedByKind { get; set; } = "staff";

    /// <summary>手での戻しの二重送信の鍵（cause = manual_revert の行だけ。CHECK。#545、reception-list-remaining.md 6.1）。</summary>
    public Guid? RequestId { get; set; }
}

/// <summary>受付の設定の変更の記録（reception.setting_change。追記だけ。6.3）。</summary>
internal sealed class ReceptionSettingChangeRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string Key { get; set; }

    public long Revision { get; set; }

    /// <summary>前の値（JSON。既定値からなら null）。</summary>
    public string? OldValue { get; set; }

    /// <summary>新しい値（JSON。既定値に戻したなら null）。</summary>
    public string? Value { get; set; }

    public required string Reason { get; set; }

    public UserId ChangedBy { get; set; }

    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>受付のいまの状態（受付ごとに1行。ロックの対象）。</summary>
internal sealed class StateRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public EncounterId EncounterId { get; set; }

    public required string Status { get; set; }

    public int LastSequence { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>同じ患者・同じ日の受付を1件ずつ作るためのロックの行。</summary>
internal sealed class PatientDayRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public DateOnly ServiceDate { get; set; }

    public int EncounterCount { get; set; }
}

/// <summary>予約の同一性（1件1行、変えない。appointments.md 5.2節）。患者は予約の同一性の一部で、変える操作を置かない。</summary>
internal sealed class AppointmentRow : ITenantScoped
{
    public AppointmentId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public StaffId CreatedBy { get; set; }

    public bool IdentityLinkAcknowledged { get; set; }

    public Guid CreateRequestId { get; set; }
}

/// <summary>予約の出来事（追記だけ。出来事ごとに状態と中身の全写し。appointments.md 5.2節）。</summary>
internal sealed class AppointmentEventRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public AppointmentId AppointmentId { get; set; }

    public int Sequence { get; set; }

    public int? PreviousSequence { get; set; }

    public string? FromStatus { get; set; }

    public required string ToStatus { get; set; }

    public required string Cause { get; set; }

    public DateOnly ServiceDate { get; set; }

    public TimeOnly StartTime { get; set; }

    public int DurationMinutes { get; set; }

    public DepartmentId DepartmentId { get; set; }

    public StaffId? AttendingPhysician { get; set; }

    public required string Kind { get; set; }

    public string? Memo { get; set; }

    public Guid? EncounterId { get; set; }

    public string? CancelReasonKind { get; set; }

    public string? Reason { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public StaffId ChangedBy { get; set; }
}

/// <summary>予約のいまの状態（予約ごとに1行。ロックの対象。appointments.md 5.2節）。</summary>
internal sealed class AppointmentStateRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public AppointmentId AppointmentId { get; set; }

    public required string Status { get; set; }

    public DateOnly ServiceDate { get; set; }

    public int LastSequence { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>受付の保険の選択（1回の選択で1行、追記だけ。reception-insurance.md 5.1節）。今の選択は受付ごとに番号の最も大きい行。</summary>
internal sealed class InsuranceSelectionRow : ITenantScoped
{
    public EncounterInsuranceSelectionId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public EncounterId EncounterId { get; set; }

    public PatientId PatientId { get; set; }

    public int Sequence { get; set; }

    public int? PrevSequence { get; set; }

    public Guid RequestId { get; set; }

    public DateTimeOffset SelectedAt { get; set; }

    public StaffId SelectedBy { get; set; }
}

/// <summary>選択の中身（位置0が主保険、1〜4が公費。5.2節）。件と、選んだときの版を持つ（Patients の行。外部キーは張らない）。</summary>
internal sealed class InsuranceSelectionMemberRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public EncounterInsuranceSelectionId SelectionId { get; set; }

    public PatientId PatientId { get; set; }

    public required InsuranceSelectionPosition Position { get; set; }

    public required string Kind { get; set; }

    public required InsuranceId InsuranceId { get; set; }

    public required InsuranceVersionId InsuranceVersionId { get; set; }
}

/// <summary>受付の資格確認（追記だけ。5.3節）。</summary>
internal sealed class EligibilityCheckRow : ITenantScoped
{
    public EncounterEligibilityCheckId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public EncounterId EncounterId { get; set; }

    public PatientId PatientId { get; set; }

    public int Sequence { get; set; }

    public required string Outcome { get; set; }

    public string? Method { get; set; }

    public Guid? InsuranceId { get; set; }

    public required string TargetKind { get; set; }

    public Guid? PatientVerificationId { get; set; }

    public Guid RequestId { get; set; }

    public DateTimeOffset CheckedAt { get; set; }

    public StaffId CheckedBy { get; set; }
}

/// <summary>状態・遷移の契機・来院の種類の符号（visit-flow.md 5.1節）。DB の CHECK と同じ一覧。</summary>
internal static class EncounterStatusCodes
{
    public const string Accepted = "accepted";
    public const string PreExamined = "pre_examined";
    public const string InExamination = "in_examination";
    public const string ExaminationFinished = "examination_finished";
    public const string AwaitingBilling = "awaiting_billing";
    public const string Settled = "settled";
    public const string Cancelled = "cancelled";

    public const string SqlList = "'accepted','pre_examined','in_examination','examination_finished','awaiting_billing','settled','cancelled'";

    /// <summary>7つの状態の符号のどれかか（要求の本文の検査）。</summary>
    public static bool IsCode(string code) =>
        code is Accepted or PreExamined or InExamination or ExaminationFinished or AwaitingBilling or Settled or Cancelled;

    public static string Code(EncounterStatus status) => status switch
    {
        EncounterStatus.Accepted => Accepted,
        EncounterStatus.PreExamined => PreExamined,
        EncounterStatus.InExamination => InExamination,
        EncounterStatus.ExaminationFinished => ExaminationFinished,
        EncounterStatus.AwaitingBilling => AwaitingBilling,
        EncounterStatus.Settled => Settled,
        EncounterStatus.Cancelled => Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    /// <summary>DB に保存した符号を読む（DB の CHECK で一覧の値に限られる）。</summary>
    public static EncounterStatus Parse(string code) => code switch
    {
        Accepted => EncounterStatus.Accepted,
        PreExamined => EncounterStatus.PreExamined,
        InExamination => EncounterStatus.InExamination,
        ExaminationFinished => EncounterStatus.ExaminationFinished,
        AwaitingBilling => EncounterStatus.AwaitingBilling,
        Settled => EncounterStatus.Settled,
        Cancelled => EncounterStatus.Cancelled,
        _ => throw new InvalidOperationException("受付の状態の符号が一覧にありません。"),
    };
}

internal static class Causes
{
    public const string Accepted = "accepted";
    public const string ExaminationStarted = "examination_started";
    public const string RecordFinalized = "record_finalized";
    public const string BillingSubmitted = "billing_submitted";
    public const string SettlementConfirmed = "settlement_confirmed";
    public const string Cancelled = "cancelled";
    public const string PreinterviewRecorded = "preinterview_recorded";

    /// <summary>職員が理由を付けて一つ前の段へ戻した（#545、reception-list-remaining.md 4.2）。</summary>
    public const string ManualRevert = "manual_revert";
}

internal static class VisitKinds
{
    public static string Code(VisitKind kind) => kind switch
    {
        VisitKind.First => "first",
        VisitKind.Return => "return",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static bool TryParse(string? code, out VisitKind kind)
    {
        (var ok, kind) = code switch
        {
            "first" => (true, VisitKind.First),
            "return" => (true, VisitKind.Return),
            _ => (false, default),
        };
        return ok;
    }

    public static VisitKind Parse(string code) => TryParse(code, out var kind) ? kind : throw new InvalidOperationException("来院の種類の符号が一覧にありません。");
}

/// <summary>dotnet ef で移行ファイルを作るときだけ使う。実際のDBには接続しない。</summary>
internal sealed class ReceptionDbContextDesignTimeFactory : IDesignTimeDbContextFactory<ReceptionDbContext>
{
    public ReceptionDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ReceptionDbContext>();
        ReceptionDbContext.Configure(options, "Host=localhost;Database=design_time_only");
        return new ReceptionDbContext(options.Options);
    }
}
