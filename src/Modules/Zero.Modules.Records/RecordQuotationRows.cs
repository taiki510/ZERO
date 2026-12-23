using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Records;

/// <summary>
/// O欄への引用の表（docs/specs/record-quotations.md 5.1、ADR-0052）。EF のモデルには列・主キー・一意・CHECK を置き、複合の外部キー（下書き・記録と患者・
/// 予診の測定値と患者・遅らせて照らす版への参照）、所有者のトリガー（下書きの引用の書き換え・閉じた下書きへの引用・確定した版の封）、行単位のセキュリティ、
/// 権限は移行の SQL にある（EF のモデルには出ない）。
/// </summary>
internal sealed partial class RecordsDbContext
{
    public DbSet<RecordDraftQuotationRow> DraftQuotations => Set<RecordDraftQuotationRow>();

    public DbSet<RecordVersionQuotationRow> VersionQuotations => Set<RecordVersionQuotationRow>();

    /// <summary>種類ごとの列の組（NULL を素通りさせないよう IS NOT NULL を明示する。5.1）。</summary>
    private const string QuotationSourceCheck =
        "(source_kind = 'preinterview_measurement' AND preinterview_version_id IS NOT NULL AND measured_at IS NOT NULL AND recorded_by IS NOT NULL " +
        "AND lab_report_id IS NULL AND lab_link_id IS NULL AND lab_result_version IS NULL AND collected_on IS NULL) " +
        "OR (source_kind = 'lab_result' AND lab_report_id IS NOT NULL AND lab_link_id IS NOT NULL AND lab_result_version IS NOT NULL AND collected_on IS NOT NULL " +
        "AND preinterview_version_id IS NULL AND measured_at IS NULL AND recorded_by IS NULL)";

    private static void BuildQuotationModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RecordDraftQuotationRow>(entity =>
        {
            entity.ToTable("record_draft_quotation", t =>
            {
                QuotationChecks(t, "record_draft_quotation");
                t.HasCheckConstraint("ck_record_draft_quotation_added_revision", "added_revision >= 1");
                t.HasCheckConstraint("ck_record_draft_quotation_removed_revision", "removed_revision IS NULL OR removed_revision > added_revision");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.QuotedAt).HasDefaultValueSql("now()");
            entity.HasIndex(x => new { x.TenantId, x.RecordId, x.VersionNumber, x.AttemptNumber, x.Position }).IsUnique()
                .HasDatabaseName("uq_record_draft_quotation_position");
            // 同じ出所を同じ下書きに2回引用しない（外した引用は数えない。5.1）。
            entity.HasIndex(x => new { x.TenantId, x.RecordId, x.VersionNumber, x.AttemptNumber, x.SourceKind, x.SourceId }).IsUnique()
                .HasFilter("removed_revision IS NULL").HasDatabaseName("uq_record_draft_quotation_live_source");
        });

        modelBuilder.Entity<RecordVersionQuotationRow>(entity =>
        {
            entity.ToTable("record_version_quotation", t => QuotationChecks(t, "record_version_quotation"));
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.QuotedAt).HasDefaultValueSql("now()");
            entity.HasIndex(x => new { x.TenantId, x.VersionId, x.Position }).IsUnique().HasDatabaseName("uq_record_version_quotation_position");
            entity.HasIndex(x => new { x.TenantId, x.VersionId, x.SourceKind, x.SourceId }).IsUnique().HasDatabaseName("uq_record_version_quotation_source");
            entity.HasIndex(x => new { x.TenantId, x.RecordId });
        });
    }

    private static void QuotationChecks<T>(TableBuilder<T> t, string table)
        where T : class
    {
        t.HasCheckConstraint($"ck_{table}_section", "section = 'objective'");
        t.HasCheckConstraint($"ck_{table}_position", "position BETWEEN 1 AND 100");
        t.HasCheckConstraint($"ck_{table}_source_kind", "source_kind IN ('preinterview_measurement', 'lab_result')");
        t.HasCheckConstraint($"ck_{table}_source", QuotationSourceCheck);
        t.HasCheckConstraint($"ck_{table}_lab_result_version", "lab_result_version IS NULL OR lab_result_version >= 1");
        // 字数の上限は出所の列と同じ（予診の項目の名前 40、検査結果の項目の名前 60・値 200・単位 20）。制御文字は入れない。
        t.HasCheckConstraint($"ck_{table}_item_name",
            "char_length(item_name) BETWEEN 1 AND CASE WHEN source_kind = 'preinterview_measurement' THEN 40 ELSE 60 END AND item_name !~ '[[:cntrl:]]'");
        t.HasCheckConstraint($"ck_{table}_value_text", "char_length(value_text) BETWEEN 1 AND 200 AND value_text !~ '[[:cntrl:]]'");
        t.HasCheckConstraint($"ck_{table}_unit", "char_length(unit) <= 20 AND unit !~ '[[:cntrl:]]'");
    }
}

/// <summary>引用の、出所の参照と値の写し（下書きと版で同じ列。5.1）。写しはサーバーが出所から作る（画面からは受けない）。</summary>
internal abstract class QuotationRow : ITenantScoped
{
    public QuotationId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public RecordId RecordId { get; set; }

    public PatientId PatientId { get; set; }

    public string Section { get; set; } = QuotationCodes.ObjectiveSection;

    public short Position { get; set; }

    public required string SourceKind { get; set; }

    public Guid SourceId { get; set; }

    public PreinterviewVersionId? PreinterviewVersionId { get; set; }

    public LabReportRef? LabReportId { get; set; }

    public LabResultLinkRef? LabLinkId { get; set; }

    public int? LabResultVersion { get; set; }

    public required string ItemName { get; set; }

    public required string ValueText { get; set; }

    public required string Unit { get; set; }

    public DateTimeOffset? MeasuredAt { get; set; }

    public DateOnly? CollectedOn { get; set; }

    public StaffId? RecordedBy { get; set; }

    public DateTimeOffset QuotedAt { get; set; }

    public StaffId QuotedBy { get; set; }

    public QuotationSource Source => new(SourceKind, SourceId);

    /// <summary>同じ引用（位置・出所・写し・引用した時刻と職員）を別の行に写す（ID と、どの下書き・版の行かは呼ぶ側が決める）。</summary>
    protected T CopyInto<T>(T target)
        where T : QuotationRow
    {
        target.RecordId = RecordId;
        target.PatientId = PatientId;
        target.Section = Section;
        target.Position = Position;
        target.SourceKind = SourceKind;
        target.SourceId = SourceId;
        target.PreinterviewVersionId = PreinterviewVersionId;
        target.LabReportId = LabReportId;
        target.LabLinkId = LabLinkId;
        target.LabResultVersion = LabResultVersion;
        target.ItemName = ItemName;
        target.ValueText = ValueText;
        target.Unit = Unit;
        target.MeasuredAt = MeasuredAt;
        target.CollectedOn = CollectedOn;
        target.RecordedBy = RecordedBy;
        target.QuotedAt = QuotedAt;
        target.QuotedBy = QuotedBy;
        return target;
    }

    /// <summary>ログに値を出さない（ID だけ）。</summary>
    public override string ToString() => Id.ToString();
}

/// <summary>下書きの引用。外しても行を消さず <see cref="RemovedRevision"/> を入れる（変えられる列はこれだけ。移行のトリガーが守る）。</summary>
internal sealed class RecordDraftQuotationRow : QuotationRow
{
    public int VersionNumber { get; set; }

    public short AttemptNumber { get; set; }

    /// <summary>引用を足した保存の後の下書きの revision。</summary>
    public int AddedRevision { get; set; }

    /// <summary>外した保存の後の下書きの revision。外していなければ null。</summary>
    public int? RemovedRevision { get; set; }

    /// <summary>確定する版の引用にする（同じ ID・位置・写し。6.3 の4）。</summary>
    public RecordVersionQuotationRow ToVersion(RecordVersionId version) =>
        CopyInto(new RecordVersionQuotationRow { Id = Id, VersionId = version, SourceKind = SourceKind, ItemName = ItemName, ValueText = ValueText, Unit = Unit });
}

/// <summary>確定した版の引用（追記だけ。版の行より先に、同じトランザクションの中でだけ入れられる。5.1 の封）。</summary>
internal sealed class RecordVersionQuotationRow : QuotationRow
{
    public RecordVersionId VersionId { get; set; }

    /// <summary>訂正の下書きの引用にする（新しい ID。引用した時刻・職員は元のまま。6.4）。</summary>
    public RecordDraftQuotationRow ToCorrectionDraft(int versionNumber, short attemptNumber) =>
        CopyInto(new RecordDraftQuotationRow
        {
            Id = QuotationId.New(),
            VersionNumber = versionNumber,
            AttemptNumber = attemptNumber,
            AddedRevision = 1,
            SourceKind = SourceKind,
            ItemName = ItemName,
            ValueText = ValueText,
            Unit = Unit,
        });
}
