using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Records;

/// <summary>
/// 記録のひな形（records.record_template。record-templates.md 5.2）。持ち主が null なら医療機関のひな形、値があればその職員のひな形。
/// 移行の SQL で足すもの（EF のモデルには出ない）：CHECK（職員のひな形は作成者・変更者が持ち主）、使っている名前の部分の一意の索引、
/// 行単位のセキュリティ、権限（SELECT・INSERT・UPDATE。消さずに外す）。
/// </summary>
internal sealed class RecordTemplateRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public RecordTemplateId Id { get; set; }

    /// <summary>作った後に変えない（API が受けない）。</summary>
    public StaffId? OwnerStaffId { get; set; }

    /// <summary>作った後に変えない（API が受けない）。</summary>
    public required string Target { get; set; }

    public required string Name { get; set; }

    public short DisplayOrder { get; set; }

    public bool Active { get; set; }

    public int Revision { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; }

    public StaffId CreatedBy { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public StaffId UpdatedBy { get; set; }

    public Guid CreateRequestId { get; set; }
}

/// <summary>ひな形の項目（records.record_template_item。5.3）。種類と列の組は移行の CHECK が縛る。置き換えは行を消して入れ直す。</summary>
internal sealed class RecordTemplateItemRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public RecordTemplateId TemplateId { get; set; }

    public short ItemNo { get; set; }

    public required string Target { get; set; }

    public required string Section { get; set; }

    public required string Kind { get; set; }

    public string? Body { get; set; }

    public string? Label { get; set; }

    public string? Selection { get; set; }

    public string? Unit { get; set; }

    public short? DecimalPlaces { get; set; }
}

/// <summary>選択肢の項目の選択肢（records.record_template_choice。5.3）。</summary>
internal sealed class RecordTemplateChoiceRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public RecordTemplateId TemplateId { get; set; }

    public short ItemNo { get; set; }

    public short ChoiceNo { get; set; }

    public required string Kind { get; set; }

    public required string Label { get; set; }
}

internal sealed partial class RecordsDbContext
{
    private static void BuildRecordTemplateModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RecordTemplateRow>(entity =>
        {
            entity.ToTable("record_template");
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.Target }); // 項目の外部キーの参照先
            entity.HasIndex(x => new { x.TenantId, x.CreatedBy, x.CreateRequestId }).IsUnique();
        });

        modelBuilder.Entity<RecordTemplateItemRow>(entity =>
        {
            entity.ToTable("record_template_item");
            entity.HasKey(x => new { x.TenantId, x.TemplateId, x.ItemNo });
            entity.HasAlternateKey(x => new { x.TenantId, x.TemplateId, x.ItemNo, x.Kind }); // 選択肢の外部キーの参照先
            entity.HasOne<RecordTemplateRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.TemplateId, x.Target })
                .HasPrincipalKey(t => new { t.TenantId, t.Id, t.Target })
                .OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<RecordTemplateChoiceRow>(entity =>
        {
            entity.ToTable("record_template_choice");
            entity.HasKey(x => new { x.TenantId, x.TemplateId, x.ItemNo, x.ChoiceNo });
            entity.HasIndex(x => new { x.TenantId, x.TemplateId, x.ItemNo, x.Label }).IsUnique();
            entity.HasOne<RecordTemplateItemRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.TemplateId, x.ItemNo, x.Kind })
                .HasPrincipalKey(i => new { i.TenantId, i.TemplateId, i.ItemNo, i.Kind })
                .OnDelete(DeleteBehavior.NoAction);
        });
    }
}
