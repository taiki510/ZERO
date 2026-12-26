using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Records;

/// <summary>
/// 記録の版を刷った事実の2つの表（docs/specs/documents.md 7.4.4、#550 の D）。どちらも追記だけ。書き換え・削除を拒む所有者のトリガー、行単位のセキュリティ、権限は
/// 移行の SQL にある（EF のモデルには出ない）。結び付けの行の報告・結び付けは別のスキーマなので外部キーを張らず、書き出しの取り込みで確かめる。
/// </summary>
internal sealed partial class RecordsDbContext
{
    public DbSet<RecordVersionPrintRow> Prints => Set<RecordVersionPrintRow>();

    public DbSet<RecordVersionPrintLabLinkRow> PrintLabLinks => Set<RecordVersionPrintLabLinkRow>();

    private static void BuildPrintModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RecordVersionPrintRow>(entity =>
        {
            entity.ToTable("record_version_print", t =>
            {
                t.HasCheckConstraint("ck_record_version_print_purpose", "purpose IN ('disclosure_request', 'referral', 'other')");
                t.HasCheckConstraint("ck_record_version_print_layout", "layout_version >= 1 AND page_count >= 1");
            });
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId }).HasName("ak_record_version_print_patient");
            entity.Property(x => x.PrintedAt).HasDefaultValueSql("now()");
            entity.HasIndex(x => new { x.TenantId, x.PrintedBy }).HasDatabaseName("ix_record_version_print_printed_by");
            entity.HasOne<RecordVersionRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.VersionId, x.RecordId })
                .HasPrincipalKey(v => new { v.TenantId, v.Id, v.RecordId })
                .HasConstraintName("fk_record_version_print_version").OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<ClinicalRecordRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.RecordId, x.PatientId })
                .HasPrincipalKey(r => new { r.TenantId, r.Id, r.PatientId })
                .HasConstraintName("fk_record_version_print_record_patient").OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<RecordVersionPrintLabLinkRow>(entity =>
        {
            entity.ToTable("record_version_print_lab_link");

            // 1つの印刷に同じ報告の行は1つだけ（生きている結び付けは報告に1つだけ）。
            entity.HasKey(x => new { x.TenantId, x.PrintId, x.LabReportId });
            entity.HasIndex(x => new { x.TenantId, x.PatientId, x.LabReportId }).HasDatabaseName("ix_record_version_print_lab_link_report");
            entity.HasOne<RecordVersionPrintRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.PrintId, x.PatientId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id, p.PatientId })
                .HasConstraintName("fk_record_version_print_lab_link_print").OnDelete(DeleteBehavior.NoAction);
        });
    }
}

/// <summary>記録の版を1回刷った事実。</summary>
internal sealed class RecordVersionPrintRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public RecordVersionId VersionId { get; set; }

    public RecordId RecordId { get; set; }

    public PatientId PatientId { get; set; }

    /// <summary>出力の目的（OutputPurpose の符号）。</summary>
    public required string Purpose { get; set; }

    public int LayoutVersion { get; set; }

    public int PageCount { get; set; }

    /// <summary>刷った時刻（DB の now()）。</summary>
    public DateTimeOffset PrintedAt { get; set; }

    public StaffId PrintedBy { get; set; }
}

/// <summary>その版が引用した検査結果の報告ごとに、刷ったときに生きていた結び付け。刷ったときに取り消されていた報告は、行がない。</summary>
internal sealed class RecordVersionPrintLabLinkRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public Guid PrintId { get; set; }

    public PatientId PatientId { get; set; }

    public LabReportRef LabReportId { get; set; }

    public LabResultLinkRef LabLinkId { get; set; }
}
