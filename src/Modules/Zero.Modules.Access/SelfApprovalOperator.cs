using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>
/// 運用者のコマンド <c>--allow-self-approval</c>：兼務（申請した人が自分で承認すること）を認める（docs/specs/staff-administration.md 4.4・12節）。HTTP の口にしない。
/// 認めるのは、「数える管理者」がちょうど1人で、その人が使えるときだけ。使える管理者の数で決めない：1人の管理者が、もう1人を止めたり
/// 2つ目の要素を外したりしてから運用者に頼むと、二人の承認を外せてしまう。
/// 所有者の接続で動く。打ち直しを待つ間はロックを持たず、書く直前に、ロックの後で条件をもう一度確かめる。
/// </summary>
public static class SelfApprovalOperator
{
    /// <summary>数える管理者の1人。運用者が、頼んできた人と、止められた人の経緯を見るための値（秘密は含まない）。</summary>
    public sealed record CountedAdmin(
        Guid UserId, string LoginId, string DisplayName, IReadOnlyList<string> Roles, string UsageStatus, int UsageRevision, bool Usable,
        UsageChange? LastUsageChange, SecondFactorRemoval? LastSecondFactorRemoval);

    /// <summary>最後の利用状態の変更。<paramref name="ChangedBy"/> は利用者ID（運用者のコマンドなら null）。</summary>
    public sealed record UsageChange(string StatusAfter, DateTimeOffset ChangedAt, string? ChangedBy, string Reason);

    /// <summary>最後の2つ目の要素の解除。</summary>
    public sealed record SecondFactorRemoval(DateTimeOffset At, string? RemovedBy);

    public sealed record State(bool SelfApproval, IReadOnlyList<CountedAdmin> CountedAdmins)
    {
        /// <summary>認めてよい医療機関か（数える管理者がちょうど1人で、その人が使える）。</summary>
        public bool CanAllow => CountedAdmins is [{ Usable: true }];
    }

    /// <summary>残した監査の記録の、連鎖の番号と日時。</summary>
    public sealed record Receipt(long AuditChainSequence, DateTimeOffset AuditOccurredAt);

    /// <summary>今の兼務の値と、数える管理者を読む（何も変えない）。</summary>
    public static async Task<State> ReadAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken = default)
    {
        await using var services = AccessOperator.OwnerServices(ownerConnectionString);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var state = await ReadStateAsync(scope.ServiceProvider.GetRequiredService<AccessDbContext>(), TimeProvider.System.GetUtcNow(), cancellationToken);
        await unitOfWork.RollbackAsync(cancellationToken);
        return state;
    }

    /// <summary>
    /// 兼務を認める。運用者が見て打ち直した <paramref name="confirmed"/> の管理者が、ロックの後もただ1人の「数える管理者」で、使えて、
    /// 利用状態も変わっていないときだけ書く。違えば何も変えずに <see cref="InvalidOperationException"/>。
    /// </summary>
    public static async Task<Receipt> AllowAsync(string ownerConnectionString, TenantId tenant, string reason, CountedAdmin confirmed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        var trimmed = RequireReason(reason);
        await using var services = AccessOperator.OwnerServices(ownerConnectionString);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
        await unitOfWork.BeginAsync(cancellationToken);
        await AdminOperationGuard.LockTenantAsync(unitOfWork, tenant, cancellationToken);
        var now = TimeProvider.System.GetUtcNow(); // ロックの後に読む
        var state = await ReadStateAsync(db, now, cancellationToken);
        if (state.SelfApproval || !state.CanAllow || state.CountedAdmins[0].UserId != confirmed.UserId || state.CountedAdmins[0].UsageRevision != confirmed.UsageRevision)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw new InvalidOperationException("確かめている間に、管理者か設定が変わりました。何も変えていません。もう一度、初めから確かめてください。");
        }

        var changeId = await ApplyAsync(scope.ServiceProvider, trimmed, now, cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return await ReceiptAsync(unitOfWork, tenant, changeId, cancellationToken);
    }

    /// <summary>
    /// 開発・試験の構成でだけ使う：開発用の医療機関は管理者が1人なので、兼務を認めた状態にする（1度だけ。すでに変更の履歴があれば触らない）。
    /// 呼び出し側（Zero.Api の DevelopmentSeed）が、本番でないことを先に確かめる。internal（Zero.Api にだけ見せる）。入れたら true。
    /// </summary>
    internal static async Task<bool> SeedDevelopmentAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken)
    {
        await using var services = AccessOperator.OwnerServices(ownerConnectionString);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        await AdminOperationGuard.LockTenantAsync(unitOfWork, tenant, cancellationToken);
        if (await scope.ServiceProvider.GetRequiredService<AccessDbContext>().ApprovalPolicyChanges.AsNoTracking().AnyAsync(cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return false;
        }

        await ApplyAsync(scope.ServiceProvider, "開発用の医療機関は管理者が1人のため（架空のデータ）", TimeProvider.System.GetUtcNow(), cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>理由の形（前後の空白を除いて1〜500文字、保存できる文字だけ）。外れれば <see cref="ArgumentException"/>。</summary>
    public static string RequireReason(string? reason)
    {
        var trimmed = reason?.Trim() ?? string.Empty;
        return trimmed.Length is > 0 and <= PermissionSettings.ReasonMaxLength && RequestBody.IsStorable(trimmed)
            ? trimmed
            : throw new ArgumentException($"理由（--reason）を1〜{PermissionSettings.ReasonMaxLength}文字で指定してください。頼んだ人と、本人と確かめた方法を書いてください（患者の情報は書かないでください）。", nameof(reason));
    }

    private static async Task<Guid> ApplyAsync(IServiceProvider services, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var db = services.GetRequiredService<AccessDbContext>();
        await StaffChangeService.ApplyPolicyAsync(
            db, services.GetRequiredService<IAuditRecorder>(), true, changedBy: null, reason, now, approver: null, ApprovalKinds.Operator, requestId: null, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return db.ChangeTracker.Entries<ApprovalPolicyChange>().Single().Entity.Id;
    }

    private static async Task<State> ReadStateAsync(AccessDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var selfApproval = await db.ApprovalPolicies.AsNoTracking().AnyAsync(p => p.SelfApproval, cancellationToken);
        var counted = await AdminOperationGuard.CountedAdmins(db)
            .Select(u => new { u.Id, u.LoginId, u.DisplayName, u.UsageStatus, u.UsageRevision, Roles = db.Staff.Where(s => s.UserId == u.Id).Select(s => s.Roles).Single() })
            .ToListAsync(cancellationToken);
        var usable = await AdminOperationGuard.UsableAdmins(db, now).Select(u => u.Id).ToHashSetAsync(cancellationToken);
        var logins = (await db.Users.AsNoTracking().Select(u => new { u.Id, u.LoginId }).ToListAsync(cancellationToken)).ToDictionary(u => u.Id, u => u.LoginId.Value);
        string? Login(UserId? id) => id is { } value ? logins[value] : null;
        var admins = new List<CountedAdmin>();
        foreach (var admin in counted.OrderBy(a => a.LoginId.Value, StringComparer.Ordinal))
        {
            var change = await db.UserUsageChanges.AsNoTracking().Where(c => c.UserId == admin.Id).OrderByDescending(c => c.Revision).FirstOrDefaultAsync(cancellationToken);
            var removal = await db.Events.AsNoTracking().Where(e => e.SubjectUserId == admin.Id && e.Action == "second_factor.remove").OrderByDescending(e => e.OccurredAt).FirstOrDefaultAsync(cancellationToken);
            admins.Add(new CountedAdmin(
                admin.Id.Value, admin.LoginId.Value, admin.DisplayName, admin.Roles, admin.UsageStatus, admin.UsageRevision, usable.Contains(admin.Id),
                change is null ? null : new UsageChange(change.StatusAfter, change.ChangedAt, Login(change.ChangedBy), change.Reason),
                removal is null ? null : new SecondFactorRemoval(removal.OccurredAt, Login(removal.ActorUserId))));
        }

        return new State(selfApproval, admins);
    }

    /// <summary>残した監査の記録の連鎖の番号と日時（運用の記録との突き合わせに出す。12節）。</summary>
    private static async Task<Receipt> ReceiptAsync(IUnitOfWork unitOfWork, TenantId tenant, Guid changeId, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT chain_seq, occurred_at FROM audit.audit_entry WHERE tenant_id = @tenant AND action = @action AND target_id = @change ORDER BY chain_seq DESC LIMIT 1",
            (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("tenant", tenant.Value);
        command.Parameters.AddWithValue("action", AuditAction.ApprovalPolicyChanged.Code);
        command.Parameters.AddWithValue("change", changeId);
        Receipt receipt;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new InvalidOperationException("兼務を認めた記録が監査の連鎖に見つかりません。");
            }

            receipt = new Receipt(reader.GetInt64(0), new DateTimeOffset(reader.GetFieldValue<DateTime>(1), TimeSpan.Zero));
        }

        await unitOfWork.RollbackAsync(cancellationToken);
        return receipt;
    }
}
