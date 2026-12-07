using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Patients.Background;

/// <summary>
/// 区分（docs/specs/patient-background.md の用語）。状態を「あり」「なし（確認済み）」「未確認」で持つ単位。
/// DB の文字（section 列）はここだけで決める。
/// </summary>
internal static class BackgroundSection
{
    public const string AllergyDrug = "allergy_drug";
    public const string AllergyFood = "allergy_food";
    public const string AllergyOther = "allergy_other";
    public const string MedicalHistory = "medical_history";
    public const string OutsideMedication = "outside_medication";

    /// <summary>アレルギーの3分類（並びは常に 薬・食物・その他。5.3節）。</summary>
    public static readonly string[] Allergies = [AllergyDrug, AllergyFood, AllergyOther];

    public static readonly string[] All = [AllergyDrug, AllergyFood, AllergyOther, MedicalHistory, OutsideMedication];

    public static bool IsAllergy(string section) => section is AllergyDrug or AllergyFood or AllergyOther;

    /// <summary>API の分類の文字（drug・food・other）から区分へ。知らない文字は null。</summary>
    public static string? FromCategory(string? category) => category switch
    {
        "drug" => AllergyDrug,
        "food" => AllergyFood,
        "other" => AllergyOther,
        _ => null,
    };

    public static string Category(string section) => section switch
    {
        AllergyDrug => "drug",
        AllergyFood => "food",
        AllergyOther => "other",
        _ => throw new ArgumentOutOfRangeException(nameof(section), section, null),
    };
}

/// <summary>件の版の種類と状態（4.2〜4.4節）。</summary>
internal static class EntryChange
{
    public const string Created = "created";
    public const string Corrected = "corrected";
    public const string Reconfirmed = "reconfirmed";
    public const string Discontinued = "discontinued";
    public const string Retracted = "retracted";

    public const string Active = "active";
}

/// <summary>区分の台帳の出来事（4.5節）。</summary>
internal static class SectionEventKind
{
    public const string EntryCreated = "entry_created";
    public const string EntryRetracted = "entry_retracted";
    public const string EntryDiscontinued = "entry_discontinued";
    public const string DiscontinuedEntryRetracted = "discontinued_entry_retracted";
    public const string NoneConfirmed = "none_confirmed";
    public const string NoneReconfirmed = "none_reconfirmed";

    public static bool IsNone(string kind) => kind is NoneConfirmed or NoneReconfirmed;
}

/// <summary>出どころ（REQ-206 の2。4.3節の CHECK と同じ一覧）。アレルギーの「なし」では online_eligibility を除く。</summary>
internal static class BackgroundSource
{
    public static readonly string[] All = ["self_report", "family_report", "medication_notebook", "referral_letter", "online_eligibility", "other"];

    public static bool IsValid(string? source, string section) =>
        source is not null && All.Contains(source, StringComparer.Ordinal) && (source != "online_eligibility" || !BackgroundSection.IsAllergy(section));
}

/// <summary>件の同一性（1件1行、変えない。4.1節）。区分は件ごとにここだけに持ち、版を足しても変わらない。</summary>
internal sealed class BackgroundEntryRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public required string Section { get; set; }

    /// <summary>作成の二重送信の識別子（6.1節）。</summary>
    public Guid RequestId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public StaffId CreatedBy { get; set; }
}

/// <summary>件の版の共通の列（追記だけ。4.2節）。前の版の番号と状態を持ち、自分の表への複合の外部キーで前の版とつなぐ。</summary>
internal abstract class BackgroundEntryVersionRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public Guid EntryId { get; set; }

    public required string Section { get; set; }

    public int Version { get; set; }

    public required string ChangeKind { get; set; }

    public required string Status { get; set; }

    public int? PrevVersion { get; set; }

    public string? PrevStatus { get; set; }

    public string? RetractionReason { get; set; }

    public DateTimeOffset RecordedAt { get; set; }

    public StaffId RecordedBy { get; set; }

    /// <summary>内容（理由・状態・版を除く項目）が同じか（二重送信と「何も変わらない」の判定）。</summary>
    public abstract bool SameContent(BackgroundEntryVersionRow other);

    /// <summary>内容を写した、次の版の行を作る（訂正では内容を差し替える側が上書きする）。</summary>
    public abstract BackgroundEntryVersionRow CopyContent();
}

/// <summary>アレルギーの件の版（4.2節）。コードの欄は M3 まで常に NULL。</summary>
internal sealed class AllergyEntryVersionRow : BackgroundEntryVersionRow
{
    public required string Cause { get; set; }

    public string? CauseCodeSystem { get; set; }

    public string? CauseCode { get; set; }

    public string? Symptom { get; set; }

    public override bool SameContent(BackgroundEntryVersionRow other) =>
        other is AllergyEntryVersionRow o && o.Section == Section && o.Cause == Cause && o.Symptom == Symptom;

    public override BackgroundEntryVersionRow CopyContent() => new AllergyEntryVersionRow
    {
        Section = Section, ChangeKind = ChangeKind, Status = Status, Cause = Cause, Symptom = Symptom,
    };
}

/// <summary>既往の件の版（4.3節）。</summary>
internal sealed class MedicalHistoryEntryVersionRow : BackgroundEntryVersionRow
{
    public required string ConditionName { get; set; }

    public string? Period { get; set; }

    public string? Note { get; set; }

    public string? CodeSystem { get; set; }

    public string? Code { get; set; }

    public required string Source { get; set; }

    public override bool SameContent(BackgroundEntryVersionRow other) =>
        other is MedicalHistoryEntryVersionRow o && o.ConditionName == ConditionName && o.Period == Period && o.Note == Note && o.Source == Source;

    public override BackgroundEntryVersionRow CopyContent() => new MedicalHistoryEntryVersionRow
    {
        Section = Section, ChangeKind = ChangeKind, Status = Status, ConditionName = ConditionName, Period = Period, Note = Note, Source = Source,
    };
}

/// <summary>他院の処方薬の件の版（4.4節）。</summary>
internal sealed class OutsideMedicationEntryVersionRow : BackgroundEntryVersionRow
{
    public required string DrugName { get; set; }

    public string? Dosage { get; set; }

    public required string PrescriberKind { get; set; }

    public string? PrescriberName { get; set; }

    public string? CodeSystem { get; set; }

    public string? Code { get; set; }

    public required string Source { get; set; }

    public string? EndedPeriod { get; set; }

    public override bool SameContent(BackgroundEntryVersionRow other) =>
        other is OutsideMedicationEntryVersionRow o && o.DrugName == DrugName && o.Dosage == Dosage && o.PrescriberKind == PrescriberKind
        && o.PrescriberName == PrescriberName && o.Source == Source;

    public override BackgroundEntryVersionRow CopyContent() => new OutsideMedicationEntryVersionRow
    {
        Section = Section, ChangeKind = ChangeKind, Status = Status, DrugName = DrugName, Dosage = Dosage, PrescriberKind = PrescriberKind,
        PrescriberName = PrescriberName, Source = Source, EndedPeriod = EndedPeriod,
    };
}

/// <summary>区分の台帳（追記だけ。4.5節）。状態の版の一意制約で、同じ区分の書き込みを1件ずつにする。</summary>
internal sealed class SectionEventRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public required string Section { get; set; }

    public int StateVersion { get; set; }

    public required string EventKind { get; set; }

    public Guid? EntryId { get; set; }

    public int? PrevStateVersion { get; set; }

    public string? PrevEventKind { get; set; }

    public int? ActiveEntriesBefore { get; set; }

    public int ActiveEntriesAfter { get; set; }

    public string? Source { get; set; }

    public DateTimeOffset RecordedAt { get; set; }

    public StaffId RecordedBy { get; set; }
}

/// <summary>
/// 5表の EF のモデル（4節）。CHECK・一意・外部キーはここに書き、移行に出る。行単位のセキュリティと zero_app の権限（SELECT・INSERT だけ）は
/// 移行の SQL で足す（EF のモデルには出ない）。
/// </summary>
internal static class BackgroundModel
{
    private const string Sections = "'allergy_drug','allergy_food','allergy_other','medical_history','outside_medication'";
    private const string Sources = "'self_report','family_report','medication_notebook','referral_letter','online_eligibility','other'";

    private static string Text(string column, int max, bool nullable) =>
        nullable
            ? $"{column} IS NULL OR (char_length(btrim({column})) >= 1 AND char_length({column}) <= {max})"
            : $"char_length(btrim({column})) >= 1 AND char_length({column}) <= {max}";

    public static void Build(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BackgroundEntryRow>(entity =>
        {
            entity.ToTable("background_entry", t => t.HasCheckConstraint("ck_background_entry_section", $"section IN ({Sections})"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.RequestId });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId, x.Section });
            entity.HasIndex(x => new { x.TenantId, x.PatientId, x.Section });
            entity.HasOne<PatientRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.PatientId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AllergyEntryVersionRow>(entity =>
        {
            entity.ToTable("allergy_entry_version", t =>
            {
                VersionChecks(t, "allergy_entry_version", "section IN ('allergy_drug','allergy_food','allergy_other')", "('created','active','none'), ('corrected','active','active'), ('retracted','retracted','active')", "status IN ('active','retracted')");
                t.HasCheckConstraint("ck_allergy_entry_version_cause", Text("cause", 200, false));
                t.HasCheckConstraint("ck_allergy_entry_version_cause_code", "(cause_code_system IS NULL) = (cause_code IS NULL)");
                t.HasCheckConstraint("ck_allergy_entry_version_symptom", Text("symptom", 1000, true));
            });
            VersionKeys(entity);
        });

        modelBuilder.Entity<MedicalHistoryEntryVersionRow>(entity =>
        {
            entity.ToTable("medical_history_entry_version", t =>
            {
                VersionChecks(t, "medical_history_entry_version", "section = 'medical_history'", "('created','active','none'), ('corrected','active','active'), ('reconfirmed','active','active'), ('retracted','retracted','active')", "status IN ('active','retracted')");
                t.HasCheckConstraint("ck_medical_history_entry_version_condition_name", Text("condition_name", 200, false));
                t.HasCheckConstraint("ck_medical_history_entry_version_period", Text("period", 100, true));
                t.HasCheckConstraint("ck_medical_history_entry_version_note", Text("note", 1000, true));
                t.HasCheckConstraint("ck_medical_history_entry_version_code", "(code_system IS NULL) = (code IS NULL)");
                t.HasCheckConstraint("ck_medical_history_entry_version_source", $"source IN ({Sources})");
            });
            VersionKeys(entity);
        });

        modelBuilder.Entity<OutsideMedicationEntryVersionRow>(entity =>
        {
            entity.ToTable("outside_medication_entry_version", t =>
            {
                VersionChecks(
                    t, "outside_medication_entry_version", "section = 'outside_medication'",
                    "('created','active','none'), ('corrected','active','active'), ('reconfirmed','active','active'), ('discontinued','discontinued','active'), "
                    + "('corrected','discontinued','discontinued'), ('retracted','retracted','active'), ('retracted','retracted','discontinued')",
                    "status IN ('active','discontinued','retracted')");
                t.HasCheckConstraint("ck_outside_medication_entry_version_drug_name", Text("drug_name", 200, false));
                t.HasCheckConstraint("ck_outside_medication_entry_version_dosage", Text("dosage", 500, true));
                t.HasCheckConstraint("ck_outside_medication_entry_version_prescriber_kind", "prescriber_kind IN ('institution','otc_supplement')");
                t.HasCheckConstraint("ck_outside_medication_entry_version_prescriber_name", Text("prescriber_name", 200, true));
                t.HasCheckConstraint("ck_outside_medication_entry_version_prescriber_name_kind", "(prescriber_kind = 'institution') = (prescriber_name IS NOT NULL)");
                t.HasCheckConstraint("ck_outside_medication_entry_version_code", "(code_system IS NULL) = (code IS NULL)");
                t.HasCheckConstraint("ck_outside_medication_entry_version_source", $"source IN ({Sources})");
                t.HasCheckConstraint("ck_outside_medication_entry_version_ended_period", Text("ended_period", 100, true));
                t.HasCheckConstraint("ck_outside_medication_entry_version_ended_period_status", "ended_period IS NULL OR status IN ('discontinued','retracted')");
            });
            VersionKeys(entity);
        });

        modelBuilder.Entity<SectionEventRow>(entity =>
        {
            entity.ToTable("background_section_event", t =>
            {
                t.HasCheckConstraint("ck_background_section_event_section", $"section IN ({Sections})");
                t.HasCheckConstraint("ck_background_section_event_state_version", "state_version >= 1");
                t.HasCheckConstraint("ck_background_section_event_event_kind", "event_kind IN ('entry_created','entry_retracted','entry_discontinued','discontinued_entry_retracted','none_confirmed','none_reconfirmed')");
                t.HasCheckConstraint("ck_background_section_event_active_after", "active_entries_after >= 0");
                t.HasCheckConstraint("ck_background_section_event_first", "(state_version = 1) = (prev_state_version IS NULL)");
                t.HasCheckConstraint("ck_background_section_event_prev_kind", "(prev_state_version IS NULL) = (prev_event_kind IS NULL)");
                t.HasCheckConstraint("ck_background_section_event_prev_count", "(prev_state_version IS NULL) = (active_entries_before IS NULL)");
                t.HasCheckConstraint("ck_background_section_event_prev_next", "prev_state_version IS NULL OR prev_state_version = state_version - 1");
                t.HasCheckConstraint("ck_background_section_event_entry", "(entry_id IS NULL) = (event_kind IN ('none_confirmed','none_reconfirmed'))");
                t.HasCheckConstraint("ck_background_section_event_source", "(source IS NOT NULL) = (event_kind = 'none_confirmed')");
                t.HasCheckConstraint("ck_background_section_event_source_value", $"source IS NULL OR source IN ({Sources})");
                t.HasCheckConstraint("ck_background_section_event_kind_reconfirm_section", "event_kind NOT IN ('entry_discontinued','discontinued_entry_retracted','none_reconfirmed') OR section IN ('medical_history','outside_medication')");
                t.HasCheckConstraint("ck_background_section_event_kind_discontinue_section", "event_kind NOT IN ('entry_discontinued','discontinued_entry_retracted') OR section = 'outside_medication'");
                t.HasCheckConstraint("ck_background_section_event_source_section", "source IS NULL OR source <> 'online_eligibility' OR section IN ('medical_history','outside_medication')");
                t.HasCheckConstraint("ck_background_section_event_count", """
                    CASE event_kind
                        WHEN 'entry_created' THEN active_entries_after = coalesce(active_entries_before, 0) + 1
                        WHEN 'entry_retracted' THEN active_entries_after = coalesce(active_entries_before, 0) - 1
                        WHEN 'entry_discontinued' THEN active_entries_after = coalesce(active_entries_before, 0) - 1
                        WHEN 'discontinued_entry_retracted' THEN active_entries_after = coalesce(active_entries_before, 0)
                        WHEN 'none_confirmed' THEN coalesce(active_entries_before, 0) = 0 AND active_entries_after = 0
                        WHEN 'none_reconfirmed' THEN active_entries_after = 0 AND coalesce(prev_event_kind, 'none') IN ('none_confirmed','none_reconfirmed')
                        ELSE false
                    END
                    """);
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.PatientId, x.Section, x.StateVersion });
            entity.HasAlternateKey(x => new { x.TenantId, x.PatientId, x.Section, x.StateVersion, x.EventKind, x.ActiveEntriesAfter });
            entity.HasOne<PatientRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.PatientId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<BackgroundEntryRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.EntryId, x.PatientId, x.Section })
                .HasPrincipalKey(e => new { e.TenantId, e.Id, e.PatientId, e.Section })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<SectionEventRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.PatientId, x.Section, x.PrevStateVersion, x.PrevEventKind, x.ActiveEntriesBefore })
                .HasPrincipalKey(e => new { e.TenantId, e.PatientId, e.Section, e.StateVersion, e.EventKind, e.ActiveEntriesAfter })
                .OnDelete(DeleteBehavior.Restrict);
            // 同じ列の組に部分一意索引を3つ重ねるので、名前つきの索引にする（名前がないと EF Core は1つの索引とみなし、最後の設定だけが残る）。
            entity.HasIndex(x => new { x.TenantId, x.EntryId }, "ux_background_section_event_entry_created").IsUnique().HasFilter("event_kind = 'entry_created'").HasDatabaseName("ux_background_section_event_entry_created");
            entity.HasIndex(x => new { x.TenantId, x.EntryId }, "ux_background_section_event_entry_retracted").IsUnique().HasFilter("event_kind IN ('entry_retracted','discontinued_entry_retracted')").HasDatabaseName("ux_background_section_event_entry_retracted");
            entity.HasIndex(x => new { x.TenantId, x.EntryId }, "ux_background_section_event_entry_discontinued").IsUnique().HasFilter("event_kind = 'entry_discontinued'").HasDatabaseName("ux_background_section_event_entry_discontinued");
            entity.HasIndex(x => new { x.TenantId, x.PatientId, x.Section, x.StateVersion }).IsDescending(false, false, false, true).HasDatabaseName("ix_background_section_event_head");
        });
    }

    private static void VersionChecks(Microsoft.EntityFrameworkCore.Metadata.Builders.TableBuilder t, string table, string section, string transitions, string status)
    {
        t.HasCheckConstraint($"ck_{table}_section", section);
        t.HasCheckConstraint($"ck_{table}_version", "version >= 1");
        t.HasCheckConstraint($"ck_{table}_status", status);
        t.HasCheckConstraint($"ck_{table}_first", "(version = 1) = (prev_version IS NULL)");
        t.HasCheckConstraint($"ck_{table}_prev_status", "(prev_version IS NULL) = (prev_status IS NULL)");
        t.HasCheckConstraint($"ck_{table}_prev_next", "prev_version IS NULL OR prev_version = version - 1");
        // coalesce は、前の状態が NULL のときに IN が NULL になって CHECK を素通りするのを防ぐ（4.2節の注）。
        t.HasCheckConstraint($"ck_{table}_transition", $"(change_kind, status, coalesce(prev_status, 'none')) IN ({transitions})");
        t.HasCheckConstraint($"ck_{table}_retraction_reason", "(status = 'retracted') = (retraction_reason IS NOT NULL)");
        t.HasCheckConstraint($"ck_{table}_retraction_reason_text", "retraction_reason IS NULL OR char_length(btrim(retraction_reason)) BETWEEN 1 AND 500");
    }

    private static void VersionKeys<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> entity)
        where T : BackgroundEntryVersionRow
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Id).ValueGeneratedNever();
        entity.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
        entity.HasAlternateKey(x => new { x.TenantId, x.Id });
        entity.HasAlternateKey(x => new { x.TenantId, x.EntryId, x.Version });
        entity.HasAlternateKey(x => new { x.TenantId, x.EntryId, x.Version, x.Status });
        entity.HasIndex(x => new { x.TenantId, x.PatientId });
        entity.HasOne<BackgroundEntryRow>().WithMany()
            .HasForeignKey(x => new { x.TenantId, x.EntryId, x.PatientId, x.Section })
            .HasPrincipalKey(e => new { e.TenantId, e.Id, e.PatientId, e.Section })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<T>().WithMany()
            .HasForeignKey(x => new { x.TenantId, x.EntryId, x.PrevVersion, x.PrevStatus })
            .HasPrincipalKey(x => new { x.TenantId, x.EntryId, x.Version, x.Status })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
