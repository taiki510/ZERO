using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 予診と測定の項目の表（docs/specs/preinterview.md 5節、ADR-0043）。EF のモデルには主キー・一意・外部キーの主なものだけを置き、
/// CHECK・複合の外部キー（項目・単位・桁）・守る列のトリガー・行単位のセキュリティ・権限は移行の SQL にある（EF のモデルには出ない）。
/// </summary>
internal sealed partial class RecordsDbContext
{
    public DbSet<MeasurementItemRow> MeasurementItems => Set<MeasurementItemRow>();

    public DbSet<MeasurementItemChangeRow> MeasurementItemChanges => Set<MeasurementItemChangeRow>();

    public DbSet<PreinterviewRow> Preinterviews => Set<PreinterviewRow>();

    public DbSet<PreinterviewVersionRow> PreinterviewVersions => Set<PreinterviewVersionRow>();

    public DbSet<PreinterviewMeasurementRow> PreinterviewMeasurements => Set<PreinterviewMeasurementRow>();

    public DbSet<PreinterviewVoidingRow> PreinterviewVoidings => Set<PreinterviewVoidingRow>();

    private static void BuildPreinterviewModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MeasurementItemRow>(entity =>
        {
            entity.ToTable("measurement_item");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.RangeLow).HasPrecision(8, 2);
            entity.Property(x => x.RangeHigh).HasPrecision(8, 2);
            entity.Property(x => x.Active).HasDefaultValue(true);
            entity.Property(x => x.Revision).HasDefaultValue(1);
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.Unit, x.DecimalPlaces }); // 測定値の行の複合の外部キーの参照先（5.4）
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<MeasurementItemChangeRow>(entity =>
        {
            entity.ToTable("measurement_item_change");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.RangeLow).HasPrecision(8, 2);
            entity.Property(x => x.RangeHigh).HasPrecision(8, 2);
            entity.HasOne<MeasurementItemRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.ItemId })
                .HasPrincipalKey(i => new { i.TenantId, i.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PreinterviewRow>(entity =>
        {
            entity.ToTable("preinterview");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId, x.EncounterId });
            entity.HasIndex(x => new { x.TenantId, x.CreatedBy, x.CreateRequestId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.EncounterId });
            entity.HasIndex(x => new { x.TenantId, x.PatientId });
        });

        modelBuilder.Entity<PreinterviewVersionRow>(entity =>
        {
            entity.ToTable("preinterview_version");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId });
            entity.HasAlternateKey(x => new { x.TenantId, x.PreinterviewId, x.VersionNumber });
            entity.HasIndex(x => new { x.TenantId, x.RecordedBy, x.RequestId }).IsUnique();
            entity.HasOne<PreinterviewRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.PreinterviewId, x.PatientId, x.EncounterId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id, p.PatientId, p.EncounterId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PreinterviewMeasurementRow>(entity =>
        {
            entity.ToTable("preinterview_measurement");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Value).HasPrecision(8, 2);
            entity.Property(x => x.RangeLow).HasPrecision(8, 2);
            entity.Property(x => x.RangeHigh).HasPrecision(8, 2);
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.VersionId, x.PatientId }).HasName("uq_preinterview_measurement_version_patient"); // 引用の行の複合の外部キーの参照先（record-quotations.md 5.1）
            entity.HasIndex(x => new { x.TenantId, x.VersionId, x.ItemId }).IsUnique();
            entity.HasOne<PreinterviewVersionRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.VersionId, x.PatientId })
                .HasPrincipalKey(v => new { v.TenantId, v.Id, v.PatientId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<MeasurementItemRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.ItemId, x.Unit, x.DecimalPlaces })
                .HasPrincipalKey(i => new { i.TenantId, i.Id, i.Unit, i.DecimalPlaces })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PreinterviewVoidingRow>(entity =>
        {
            entity.ToTable("preinterview_voiding");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasIndex(x => new { x.TenantId, x.PreinterviewId }).IsUnique(); // 取消は1回
            entity.HasIndex(x => new { x.TenantId, x.VoidedBy, x.RequestId }).IsUnique();
            entity.HasOne<PreinterviewRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.PreinterviewId, x.PatientId, x.EncounterId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id, p.PatientId, p.EncounterId })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>測定の項目（医療機関ごと。5.2）。名前・単位・桁・符号・種類は書き換えない（所有者のトリガーが拒む。名前は #1244、ADR-0066）。行は消さない。</summary>
internal sealed class MeasurementItemRow : ITenantScoped
{
    public MeasurementItemId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string Code { get; set; }

    /// <summary>標準の種類の符号（独自の項目は null）。</summary>
    public string? StandardKind { get; set; }

    public required string Name { get; set; }

    /// <summary>UCUM の符号（<see cref="MeasurementCodes"/>）。</summary>
    public required string Unit { get; set; }

    public short DecimalPlaces { get; set; }

    /// <summary>入力の確かめの範囲（既定 NULL＝使わない）。</summary>
    public decimal? RangeLow { get; set; }

    public decimal? RangeHigh { get; set; }

    public int DisplayOrder { get; set; }

    public bool Active { get; set; } = true;

    public int Revision { get; set; } = 1;
}

/// <summary>測定の項目の変更の履歴（追記だけ。5.2）。監査ログはこの行を対象として指す。</summary>
internal sealed class MeasurementItemChangeRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public MeasurementItemId ItemId { get; set; }

    public required string Kind { get; set; }

    public required string Name { get; set; }

    public decimal? RangeLow { get; set; }

    public decimal? RangeHigh { get; set; }

    public int DisplayOrder { get; set; }

    public bool Active { get; set; }

    public int Revision { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public StaffId ChangedBy { get; set; }
}

/// <summary>予診1件の同一性（1件1行、変えない。5.3）。</summary>
internal sealed class PreinterviewRow : ITenantScoped
{
    public PreinterviewId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public EncounterId EncounterId { get; set; }

    /// <summary>作った職員（訂正・取消ができる職員）。</summary>
    public StaffId CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid CreateRequestId { get; set; }
}

/// <summary>予診の版（追記だけ。5.3）。今の版はその予診の版の番号が最大のもの。</summary>
internal sealed class PreinterviewVersionRow : ITenantScoped
{
    public PreinterviewVersionId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PreinterviewId PreinterviewId { get; set; }

    public PatientId PatientId { get; set; }

    public EncounterId EncounterId { get; set; }

    public int VersionNumber { get; set; }

    public int? PreviousVersionNumber { get; set; }

    /// <summary>測った日時（職員が入れる。REQ-106 の4）。</summary>
    public DateTimeOffset MeasuredAt { get; set; }

    /// <summary>聞き取り（自由記述。なければ null）。</summary>
    public string? Interview { get; set; }

    public string? CorrectionReason { get; set; }

    /// <summary>記録した日時（DB の now()。測った日時と別。REQ-106 の4）。</summary>
    public DateTimeOffset RecordedAt { get; set; }

    public StaffId RecordedBy { get; set; }

    /// <summary>時系列の職種（physician・nurse・dietitian。5.3）。</summary>
    public required string RecordedProfession { get; set; }

    public Guid RequestId { get; set; }
}

/// <summary>予診の測定値（追記だけ。5.4）。範囲の写しと「範囲の外を確かめた」を持つが、読みの API は返さない（3.3）。</summary>
internal sealed class PreinterviewMeasurementRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PreinterviewVersionId VersionId { get; set; }

    public PatientId PatientId { get; set; }

    public MeasurementItemId ItemId { get; set; }

    public required string Unit { get; set; }

    public short DecimalPlaces { get; set; }

    public decimal Value { get; set; }

    public decimal? RangeLow { get; set; }

    public decimal? RangeHigh { get; set; }

    public bool OutOfRangeConfirmed { get; set; }
}

/// <summary>予診の取消（予診ごとに1行、追記だけ。5.5）。</summary>
internal sealed class PreinterviewVoidingRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PreinterviewId PreinterviewId { get; set; }

    public PatientId PatientId { get; set; }

    public EncounterId EncounterId { get; set; }

    public required string Reason { get; set; }

    public DateTimeOffset VoidedAt { get; set; }

    public StaffId VoidedBy { get; set; }

    public Guid RequestId { get; set; }
}
