using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Audit;

/// <summary>
/// 変更の履歴の行に、それを指す監査の記録があるかを照らすための読み口（docs/specs/tenant-settings.md 5.3 の6、
/// docs/specs/staff-administration.md 11.2 の2）。監査の検索（<c>audit.read</c>）の代わりには使えない：読めるのは職員・権限・安全設定の
/// 変更を指す記録だけで、患者・接続元・理由の項目は返さない。いまの医療機関の行だけが見える（行単位のセキュリティ）。
/// </summary>
public interface IAuditTrailLookup
{
    /// <summary>対象の種類が <paramref name="targetTypes"/> のどれかである記録（連鎖の順）。照らせる種類の外を渡すと例外にする。</summary>
    Task<IReadOnlyList<AuditTrailRecord>> FindByTargetTypesAsync(IReadOnlyCollection<AuditTargetType> targetTypes, CancellationToken cancellationToken);

    /// <summary>
    /// この医療機関のデータを取り込んだ時刻（監査の連鎖の1件目が取り込みの記録のとき）。取り込みは監査ログを運ばないので
    /// （docs/specs/tenant-export.md）、これより前の変更には、このサーバーの監査の記録がないのが正しい。取り込んでいなければ null。
    /// </summary>
    Task<DateTimeOffset?> ImportedAtAsync(CancellationToken cancellationToken);
}

/// <summary>監査の記録のうち、照らすのに要る項目だけ。</summary>
/// <param name="ActorKind">操作した者の種類（<c>staff</c>・<c>system</c>・<c>emergency</c>・<c>anonymous</c>）。</param>
public sealed record AuditTrailRecord(string Action, string TargetType, Guid TargetId, string ActorKind, UserId? Actor, bool Succeeded, DateTimeOffset OccurredAt);

internal sealed class AuditTrailLookup(AuditDbContext db, IUnitOfWork unitOfWork) : IAuditTrailLookup
{
    private static readonly HashSet<string> Allowed =
    [
        AuditTargetType.StaffChangeRequest.Code, AuditTargetType.UserUsageChange.Code, AuditTargetType.ApprovalPolicyChange.Code,
        AuditTargetType.OperatorAccountAction.Code, AuditTargetType.AuthSettingChange.Code, AuditTargetType.SecurityReview.Code,
    ];

    private static readonly string Succeeded = AuditOutcomes.Code(AuditOutcome.Succeeded);

    public async Task<IReadOnlyList<AuditTrailRecord>> FindByTargetTypesAsync(IReadOnlyCollection<AuditTargetType> targetTypes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targetTypes);
        var codes = targetTypes.Select(t => t.Code).Distinct().ToArray();
        if (codes.FirstOrDefault(c => !Allowed.Contains(c)) is { } outside)
        {
            throw new ArgumentException($"この読み口で照らせない対象の種類です（{outside}）。", nameof(targetTypes));
        }

        await unitOfWork.BeginAsync(cancellationToken);
        return await db.Entries.AsNoTracking()
            .Where(e => e.ChainKind == "audit" && e.TargetType != null && e.TargetId != null && codes.Contains(e.TargetType))
            .OrderBy(e => e.ChainSeq)
            .Select(e => new AuditTrailRecord(e.Action, e.TargetType!, e.TargetId!.Value, e.ActorKind, e.ActorUserId, e.Outcome == Succeeded, e.OccurredAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<DateTimeOffset?> ImportedAtAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var action = AuditAction.TenantImport.Code;
        return await db.Entries.AsNoTracking()
            .Where(e => e.ChainKind == "audit" && e.ChainSeq == 1 && e.Action == action)
            .Select(e => (DateTimeOffset?)e.OccurredAt)
            .SingleOrDefaultAsync(cancellationToken);
    }
}
