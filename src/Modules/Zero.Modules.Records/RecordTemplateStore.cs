using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;

namespace Zero.Modules.Records;

/// <summary>
/// 記録のひな形の読み（record-templates.md 7.2・7.3）。持ち主の条件はここだけに置き、口ごとに書かない。
/// <c>owner</c> が null なら医療機関のひな形（管理者の口）、値があればその職員のひな形。医療機関の分離は行単位のセキュリティと共通のフィルタ。
/// </summary>
internal sealed class RecordTemplateStore(RecordsDbContext db, RecordStore records, IStaffDirectory staffDirectory)
{
    public RecordsDbContext Db => db;

    public StaffId CurrentStaff => records.CurrentStaff;

    public Task<bool> CanAsync(Operation operation, CancellationToken ct) => staffDirectory.CanStaffPerformAsync(CurrentStaff, operation, ct);

    public Task<DateTimeOffset> NowAsync(CancellationToken ct) => records.NowAsync(ct);

    /// <summary>その持ち主のひな形だけ。</summary>
    public IQueryable<RecordTemplateRow> OwnedBy(StaffId? owner) =>
        owner is { } staff ? db.Templates.Where(t => t.OwnerStaffId == staff) : db.Templates.Where(t => t.OwnerStaffId == null);

    /// <summary>
    /// 記録を書く職員に見えるひな形：自分のもの（使わないものは <paramref name="includeInactiveOwn"/> のときだけ）と、医療機関の使っているもの。
    /// </summary>
    public IQueryable<RecordTemplateRow> VisibleToStaff(bool includeInactiveOwn)
    {
        var staff = CurrentStaff;
        return db.Templates.Where(t => (t.OwnerStaffId == staff && (includeInactiveOwn || t.Active)) || (t.OwnerStaffId == null && t.Active));
    }

    /// <summary>ID で指した、記録を書く職員に見えるひな形（自分の使わないものも読める）。見えなければ null。</summary>
    public Task<RecordTemplateRow?> FindVisibleAsync(RecordTemplateId id, CancellationToken ct) =>
        VisibleToStaff(includeInactiveOwn: true).AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct);

    /// <summary>置き換えるために、その持ち主のひな形の行をロックして読む。見えなければ null。</summary>
    public async Task<RecordTemplateRow?> LockAsync(RecordTemplateId id, StaffId? owner, CancellationToken ct)
    {
        var query = owner is { } staff
            ? db.Templates.FromSql($"SELECT * FROM records.record_template WHERE id = {id.Value} AND owner_staff_id = {staff.Value} FOR UPDATE")
            : db.Templates.FromSql($"SELECT * FROM records.record_template WHERE id = {id.Value} AND owner_staff_id IS NULL FOR UPDATE");
        return await query.SingleOrDefaultAsync(ct);
    }

    /// <summary>使っている同じ名前があるか（持ち主と使う場所ごと。DB の部分の一意の索引と同じ範囲）。</summary>
    public Task<bool> NameInUseAsync(StaffId? owner, string target, string name, RecordTemplateId? except, CancellationToken ct)
    {
        var query = OwnedBy(owner).Where(t => t.Active && t.Target == target && t.Name == name);
        if (except is { } id)
        {
            query = query.Where(t => t.Id != id);
        }

        return query.AnyAsync(ct);
    }

    /// <summary>項目と選択肢（番号の順）。</summary>
    public async Task<List<TemplateItemContent>> ItemsAsync(RecordTemplateId id, CancellationToken ct)
    {
        var items = await db.TemplateItems.AsNoTracking().Where(i => i.TemplateId == id).OrderBy(i => i.ItemNo).ToListAsync(ct);
        var choices = await db.TemplateChoices.AsNoTracking().Where(c => c.TemplateId == id).OrderBy(c => c.ItemNo).ThenBy(c => c.ChoiceNo).ToListAsync(ct);
        var byItem = choices.ToLookup(c => c.ItemNo, c => c.Label);
        return [.. items.Select(i => new TemplateItemContent(i.Section, i.Kind, i.Body, i.Label, i.Selection, [.. byItem[i.ItemNo]], i.Unit, i.DecimalPlaces))];
    }

    /// <summary>項目と選択肢の行を消す（選択肢 → 項目の順。置き換えは消して入れ直す）。</summary>
    public async Task DeleteItemsAsync(RecordTemplateId id, CancellationToken ct)
    {
        await db.TemplateChoices.Where(c => c.TemplateId == id).ExecuteDeleteAsync(ct);
        await db.TemplateItems.Where(i => i.TemplateId == id).ExecuteDeleteAsync(ct);
    }

    /// <summary>項目と選択肢の行を足す（保存は呼ぶ側）。</summary>
    public static void AddItems(RecordsDbContext db, RecordTemplateId id, string target, IReadOnlyList<TemplateItemContent> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var itemNo = (short)(i + 1);
            db.TemplateItems.Add(new RecordTemplateItemRow
            {
                TemplateId = id,
                ItemNo = itemNo,
                Target = target,
                Section = item.Section,
                Kind = item.Kind,
                Body = item.Body,
                Label = item.Label,
                Selection = item.Selection,
                Unit = item.Unit,
                DecimalPlaces = (short?)item.DecimalPlaces,
            });
            for (var c = 0; c < item.Choices.Count; c++)
            {
                db.TemplateChoices.Add(new RecordTemplateChoiceRow
                {
                    TemplateId = id,
                    ItemNo = itemNo,
                    ChoiceNo = (short)(c + 1),
                    Kind = item.Kind,
                    Label = item.Choices[c],
                });
            }
        }
    }
}
