using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>
/// 職員の職種のAPI（REQ-701 の3・4）。管理者の職種を持つ職員だけが使える（操作 <see cref="Operation.StaffRolesUpdate"/>・<see cref="Operation.StaffRolesRead"/>）。
/// 別の医療機関の職員を指しても、存在しない職員と同じ 404 にする（REQ-703 の2）。
/// 権限付与の申請と承認（NFR-009、#84）ができるまでは、管理者1人で職種を変えられる。変更は記録に残す（変更者・日時・前後・理由）。
/// </summary>
internal static class StaffEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var staff = api.MapGroup("/admin/staff/{staffId}");
        staff.MapPut("/roles", ChangeRolesAsync).RequireOperation(Operation.StaffRolesUpdate);
        staff.MapGet("/roles/history", HistoryAsync).RequireOperation(Operation.StaffRolesRead);
        staff.MapPost("/usage", StaffUsageEndpoints.ChangeAsync).RequireOperation(Operation.StaffManage);
        staff.MapGet("/usage/history", StaffUsageEndpoints.HistoryAsync).RequireOperation(Operation.StaffRead);
    }

    private static async Task<IResult> ChangeRolesAsync(string staffId, JsonElement body, HttpContext context, StaffService service, CancellationToken cancellationToken)
    {
        if (!StaffId.TryParse(staffId, out var id))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["staffId"] = ["職員IDの形式が正しくありません。"] });
        }

        if (!TryReadRolesBody(body, out var roles, out var reason, out var errors))
        {
            return Results.ValidationProblem(errors);
        }

        var admin = SessionClaims.Read(context.User)!.Value.User;
        var result = await service.ChangeRolesAsync(admin, id, roles, reason, cancellationToken);
        return result switch
        {
            StaffService.ChangeResult.NotFound => NotFoundResults.NotFound(),
            StaffService.ChangeResult.NotAllowed => StaffProblems.NotAllowed(),
            StaffService.ChangeResult.LastAdmin => StaffProblems.LastAdmin(
                "この人から管理者の職種を外すと、使える管理者がいなくなります。先に、ログインできる別の職員に管理者の職種を付けてください。"),
            _ => Results.Ok(new { roles = StaffRoles.ToStored(roles) }),
        };
    }

    private static async Task<IResult> HistoryAsync(string staffId, StaffService service, CancellationToken cancellationToken)
    {
        if (!StaffId.TryParse(staffId, out var id))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["staffId"] = ["職員IDの形式が正しくありません。"] });
        }

        var history = await service.HistoryAsync(id, cancellationToken);
        return history is null ? NotFoundResults.NotFound() : Results.Ok(history);
    }

    /// <summary>本文 <c>{ "roles": ["nurse", ...], "reason": "…" }</c>。職種は1つ以上、重ならない既知の名前。理由は1〜500文字。</summary>
    internal static bool TryReadRolesBody(JsonElement body, out IReadOnlySet<StaffRole> roles, out string reason, out Dictionary<string, string[]> errors)
    {
        var parsed = new HashSet<StaffRole>();
        roles = parsed;
        reason = string.Empty;
        errors = [];
        if (body.ValueKind != JsonValueKind.Object)
        {
            errors["body"] = ["本文は { roles, reason } の形で送ってください。"];
            return false;
        }

        foreach (var property in body.EnumerateObject())
        {
            if (property.Name is not ("roles" or "reason"))
            {
                errors[property.Name] = ["知らない項目です。"];
            }
        }

        if (!body.TryGetProperty("roles", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
        {
            errors["roles"] = ["職種を1つ以上、名前の配列で指定してください。職種を外して無権限にする操作は、利用者の無効化（#84）で行います。"];
        }
        else
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !StaffRoles.TryParse(item.GetString(), out var role))
                {
                    errors["roles"] = ["知らない職種が含まれています。"];
                    break;
                }

                if (!parsed.Add(role))
                {
                    errors["roles"] = ["同じ職種が重なっています。"];
                    break;
                }
            }
        }

        if (!TryReadReason(body, out reason))
        {
            errors["reason"] = [$"変更の理由を1〜{PermissionSettings.ReasonMaxLength}文字で入力してください（患者の名前など患者情報は書かないでください）。"];
        }

        return errors.Count == 0;
    }

    internal static bool TryReadReason(JsonElement body, out string reason)
    {
        reason = body.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString()!.Trim() : string.Empty;
        return reason.Length is > 0 and <= PermissionSettings.ReasonMaxLength;
    }
}

/// <summary>職員の職種の変更と記録（要求の範囲ごとに1つ。作業の単位の1本の接続とトランザクションを使う）。</summary>
internal sealed class StaffService(AccessDbContext db, IUnitOfWork unitOfWork, AdminOperationGuard guard, TimeProvider clock, IAuditRecorder audit)
{
    public enum ChangeResult
    {
        Changed,
        Unchanged,
        NotFound,

        /// <summary>ロックの後に見ると、操作した人がもう使える管理者でないか、要求のセッションが終わっていた（拒否の記録は残した）。</summary>
        NotAllowed,
        LastAdmin,
    }

    public sealed record HistoryEntry(string ChangedBy, DateTimeOffset ChangedAt, IReadOnlyList<string> Before, IReadOnlyList<string> After, string Reason);

    /// <summary>
    /// 職種を差し替える。同じ組み合わせなら何もしない（記録も足さない。二重送信で履歴が増えない）。
    /// 使える管理者（有効で、資格情報がそろった管理者）が0人になる降格は拒む（職種も設定も変えられず、誰も戻せなくなる。
    /// docs/specs/staff-administration.md 4.2 の1）。同じ医療機関の職種の変更は、トランザクション限りの勧告ロックで1つずつにし、ロックの後に
    /// 操作した人を読み直す（<see cref="AdminOperationGuard"/>。2人の管理者が互いに管理者を外して0人になるのを防ぐ）。
    /// </summary>
    public async Task<ChangeResult> ChangeRolesAsync(UserId admin, StaffId target, IReadOnlySet<StaffRole> roles, string reason, CancellationToken cancellationToken)
    {
        await guard.BeginAsync(cancellationToken);
        var staff = await db.Staff.SingleOrDefaultAsync(s => s.Id == target, cancellationToken);
        if (staff is null)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return ChangeResult.NotFound;
        }

        if (!await guard.LockUsersAsync(admin, staff.UserId, cancellationToken))
        {
            await guard.DenyAsync(Operation.StaffRolesUpdate, admin);
            return ChangeResult.NotAllowed;
        }

        var before = StaffRoles.ToStored(StaffRoles.FromStored(staff.Roles));
        var after = StaffRoles.ToStored(roles);
        if (before.SequenceEqual(after, StringComparer.Ordinal))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return ChangeResult.Unchanged;
        }

        var adminName = StaffRoles.Name(StaffRole.Admin);
        if (before.Contains(adminName) && !after.Contains(adminName)
            && !await guard.AnotherUsableAdminExistsAsync(staff.UserId, cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return ChangeResult.LastAdmin;
        }

        staff.Roles = after;
        db.StaffRoleChanges.Add(new StaffRoleChange
        {
            StaffId = target, ChangedBy = admin, ChangedAt = clock.GetUtcNow(), RolesBefore = before, RolesAfter = after, Reason = reason,
        });
        await db.SaveChangesAsync(cancellationToken);
        // 監査ログには対象の職員だけを残す。前後の職種と理由（自由記述）は access.staff_role_change に置く（NFR-016 の2、#86）。
        // 監査の書き込みに失敗したら、職種の変更も残らない（コミットの直前に同じトランザクションで書く。NFR-016 の3）。
        audit.Record(new AuditEvent(AuditAction.StaffRolesChanged, AuditOutcome.Succeeded) { Actor = admin, Target = AuditTarget.OfStaff(target) });
        await unitOfWork.CommitAsync(cancellationToken);
        return ChangeResult.Changed;
    }

    /// <summary>職種の変更の記録（古い順）。職員が見えなければ null。</summary>
    public async Task<IReadOnlyList<HistoryEntry>?> HistoryAsync(StaffId target, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        if (!await db.Staff.AnyAsync(s => s.Id == target, cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return null;
        }

        var rows = await (
            from change in db.StaffRoleChanges.AsNoTracking()
            join user in db.Users.AsNoTracking() on change.ChangedBy equals user.Id
            where change.StaffId == target
            orderby change.Id
            select new { user.LoginId, change.ChangedAt, change.RolesBefore, change.RolesAfter, change.Reason })
            .ToListAsync(cancellationToken);
        await unitOfWork.RollbackAsync(cancellationToken);
        return rows.Select(r => new HistoryEntry(r.LoginId.Value, r.ChangedAt, r.RolesBefore, r.RolesAfter, r.Reason)).ToList();
    }
}
