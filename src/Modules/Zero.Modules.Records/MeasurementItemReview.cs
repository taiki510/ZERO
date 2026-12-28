using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Settings;

namespace Zero.Modules.Records;

/// <summary>
/// 予診の入力の確かめの範囲を、安全設定の差の一覧に載せる（docs/specs/tenant-settings.md 5.4・7.3、docs/specs/staff-administration.md 11.2）。
/// 範囲は、誤った値を見逃す経路に直接つながる。並び順だけの変更は差にしない（値に入れない）。
/// </summary>
internal sealed class MeasurementItemReview(RecordsDbContext db, IUnitOfWork unitOfWork) : ISecurityReviewContributor
{
    public async ValueTask<IReadOnlyList<ReviewItem>> GetReviewItemsAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var items = await db.MeasurementItems.AsNoTracking().ToListAsync(cancellationToken);
        var changes = (await db.MeasurementItemChanges.AsNoTracking()
                .Select(c => new { c.ItemId, c.Revision, c.ChangedBy, c.ChangedAt })
                .ToListAsync(cancellationToken))
            .GroupBy(c => c.ItemId)
            .ToDictionary(g => g.Key, g => g.MaxBy(c => c.Revision)!);
        return
        [
            .. items.Select(item => new ReviewItem(
                $"records.measurement_item.{item.Id.Value}",
                "clinicalRule",
                JsonSerializer.SerializeToElement(new { name = item.Name, unit = item.Unit, rangeLow = item.RangeLow, rangeHigh = item.RangeHigh, active = item.Active }),
                changes.TryGetValue(item.Id, out var last) ? new ReviewItemChange(last.ChangedBy, last.ChangedAt) : null)),
        ];
    }
}
