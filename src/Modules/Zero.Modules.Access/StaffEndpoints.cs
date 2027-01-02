using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Access;

/// <summary>
/// 職員の職種のAPI（REQ-701 の3・4）。管理者の職種を持つ職員だけが使える（操作 <see cref="Operation.StaffRolesUpdate"/>・<see cref="Operation.StaffRolesRead"/>）。
/// 別の医療機関の職員を指しても、存在しない職員と同じ 404 にする（REQ-703 の2）。
/// 職員の登録（#84 の実装C）は <see cref="StaffRegistrationEndpoints"/>。職種は、申請と承認を経て変わる（NFR-009、#84 の実装B、staff-administration.md 4.3・4.4）。変更は記録に残す（申請者・承認者・日時・前後・理由）。
/// </summary>
internal static class StaffEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/admin/staff", StaffRegistrationEndpoints.RegisterAsync).RequireOperation(Operation.StaffManage).AllowWhileReviewing();
        var staff = api.MapGroup("/admin/staff/{staffId}");
        staff.MapPut("/roles", ChangeRolesAsync).RequireOperation(Operation.StaffRolesUpdate).AllowWhileReviewing();
        staff.MapGet("/roles/history", HistoryAsync).RequireOperation(Operation.StaffRolesRead).AllowWhileReviewing();
        staff.MapPost("/usage", StaffUsageEndpoints.ChangeAsync).RequireOperation(Operation.StaffManage).AllowWhileReviewing();
        staff.MapGet("/usage/history", StaffUsageEndpoints.HistoryAsync).RequireOperation(Operation.StaffRead).AllowWhileReviewing();
    }

    private static async Task<IResult> ChangeRolesAsync(string staffId, JsonElement body, HttpContext context, StaffService service, CancellationToken cancellationToken)
    {
        if (!StaffId.TryParse(staffId, out var id))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["staffId"] = ["職員IDの形式が正しくありません。"] });
        }

        if (!TryReadRolesBody(body, out var roles, out var reason, out var revision, out var errors))
        {
            return Results.ValidationProblem(errors);
        }

        return await service.ChangeRolesAsync(SessionClaims.Read(context.User)!.Value.User, id, roles, reason, revision, cancellationToken);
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

    /// <summary>本文 <c>{ "roles": ["nurse", ...], "reason": "…", "rolesRevision": 0 }</c>。3つとも必須。職種は1つ以上、重ならない既知の名前。理由は1〜500文字。</summary>
    private static bool TryReadRolesBody(JsonElement body, out IReadOnlySet<StaffRole> roles, out string reason, out int revision, out Dictionary<string, string[]> errors)
    {
        errors = RequestBody.Check(body, "{ roles, reason, rolesRevision }", "roles", "reason", "rolesRevision");
        roles = ReadRoles(body, errors);
        if (!TryReadReason(body, out reason))
        {
            errors["reason"] = [ReasonError];
        }

        if (!RequestBody.TryReadRevision(body, "rolesRevision", out revision))
        {
            errors["rolesRevision"] = ["いま見えている職種の版番号を、0以上の整数で指定してください。"];
        }

        return errors.Count == 0;
    }

    /// <summary>本文の <c>roles</c>：1つ以上、重ならない既知の名前。違えば <paramref name="errors"/> に足す（登録と職種の変更で同じ決まり）。</summary>
    internal static IReadOnlySet<StaffRole> ReadRoles(JsonElement body, Dictionary<string, string[]> errors)
    {
        var parsed = new HashSet<StaffRole>();
        if (RequestBody.Property(body, "roles") is not { ValueKind: JsonValueKind.Array } list || list.GetArrayLength() == 0)
        {
            errors["roles"] = ["職種を1つ以上、名前の配列で指定してください。職種を外して無権限にする操作は、利用停止か無効化で行います。"];
        }
        else
        {
            foreach (var item in list.EnumerateArray())
            {
                if (!StaffRoles.TryParse(RequestBody.TextOf(item), out var role))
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

        return parsed;
    }

    internal static readonly string ReasonError =
        $"理由を1〜{PermissionSettings.ReasonMaxLength}文字で入力してください（患者の名前など患者情報や、使えない制御文字は書かないでください）。";

    /// <summary>設定・職員の管理の「理由」。前後の空白を除いて1〜500文字。保存できない文字（NUL など）があれば読めないと扱う。</summary>
    internal static bool TryReadReason(JsonElement body, out string reason)
    {
        reason = RequestBody.Property(body, "reason") is { } r ? RequestBody.TextOf(r)?.Trim() ?? string.Empty : string.Empty;
        return reason.Length is > 0 and <= PermissionSettings.ReasonMaxLength;
    }
}

/// <summary>職員の職種の変更の申請と、変更の記録（要求の範囲ごとに1つ。作業の単位の1本の接続とトランザクションを使う）。</summary>
internal sealed class StaffService(AccessDbContext db, IUnitOfWork unitOfWork, AdminOperationGuard guard, StaffChangeService changes)
{
    /// <summary>
    /// 記録の1行。<see cref="ChangedBy"/> は申請した人の利用者ID（前からある項目）で、同じ人の氏名は <see cref="ChangedByPerson"/> に入れる。
    /// <see cref="ApprovedBy"/> は承認した人（申請と承認の仕組みより前の変更は null）。
    /// </summary>
    public sealed record HistoryEntry(
        string ChangedBy, DateTimeOffset ChangedAt, IReadOnlyList<string> Before, IReadOnlyList<string> After, string Reason,
        StaffChangeService.PersonView ChangedByPerson, StaffChangeService.PersonView? ApprovedBy, string ApprovalKind);

    /// <summary>
    /// 職種を変える（NFR-009）。判定の順は 6.4：見えない職員 404 → 操作した人の読み直し 403 → 版番号 → 同じ職種 → 無効の職員 → 使える管理者の数。
    /// 通れば申請になり（202）、兼務の医療機関で自分で承認できる変更なら、その場で適用する（200）。同じ職種を頼まれたら何も作らない。
    /// 使える管理者（有効で、資格情報がそろった管理者）が0人になる降格は、申請の前に断る（4.2 の1。承認のときにもう一度確かめる）。
    /// </summary>
    public async Task<IResult> ChangeRolesAsync(UserId admin, StaffId target, IReadOnlySet<StaffRole> roles, string reason, int revision, CancellationToken cancellationToken)
    {
        await guard.BeginAsync(cancellationToken);
        var staff = await db.Staff.SingleOrDefaultAsync(s => s.Id == target, cancellationToken);
        if (staff is null)
        {
            return await RefuseAsync(NotFoundResults.NotFound(), cancellationToken);
        }

        if (!await guard.LockUsersAsync(admin, staff.UserId, cancellationToken))
        {
            await guard.DenyAsync(Operation.StaffRolesUpdate, admin);
            return StaffProblems.NotAllowed();
        }

        var before = StaffRoles.ToStored(StaffRoles.FromStored(staff.Roles));
        var after = StaffRoles.ToStored(roles);
        var same = before.SequenceEqual(after, StringComparer.Ordinal);
        if (staff.RolesRevision != revision)
        {
            // 応答が届かずに送り直したとき（6.3）：今の職種が求めた職種で、最後に変えたのが自分なら、前の操作が通っている。
            var last = await db.StaffRoleChanges.AsNoTracking().Where(c => c.StaffId == target).OrderByDescending(c => c.Id).FirstOrDefaultAsync(cancellationToken);
            return await RefuseAsync(same && last?.ChangedBy == admin ? await CurrentAsync(cancellationToken) : StaffProblems.RolesRevisionMismatch(before, staff.RolesRevision), cancellationToken);
        }

        if (same)
        {
            return await RefuseAsync(await CurrentAsync(cancellationToken), cancellationToken);
        }

        if (await db.Users.AsNoTracking().AnyAsync(u => u.Id == staff.UserId && u.UsageStatus == UsageStatuses.Disabled, cancellationToken))
        {
            return await RefuseAsync(StaffProblems.StaffDisabled(), cancellationToken);
        }

        var adminName = StaffRoles.Name(StaffRole.Admin);
        if (before.Contains(adminName) && !after.Contains(adminName) && !await guard.AnotherUsableAdminExistsAsync(staff.UserId, cancellationToken))
        {
            return await RefuseAsync(
                StaffProblems.LastAdmin("この人から管理者の職種を外すと、使える管理者がいなくなります。先に、ログインできる別の職員に管理者の職種を付けてください。"), cancellationToken);
        }

        var request = new StaffChangeRequest
        {
            Kind = StaffChangeKinds.Roles, StaffId = target, BaseRoles = before, BaseRolesRevision = staff.RolesRevision, RequestedRoles = after, Reason = reason,
        };
        return await changes.SubmitAsync(admin, request, Current, cancellationToken);

        IResult Current(bool selfApproval) => Results.Ok(new { roles = StaffRoles.ToStored(StaffRoles.FromStored(staff.Roles)), rolesRevision = staff.RolesRevision, selfApproval });
        async Task<IResult> CurrentAsync(CancellationToken ct) => Current(await db.ApprovalPolicies.AsNoTracking().AnyAsync(p => p.SelfApproval, ct));
    }

    private async Task<IResult> RefuseAsync(IResult reply, CancellationToken cancellationToken)
    {
        await unitOfWork.RollbackAsync(cancellationToken);
        return reply;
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

        var rows = await db.StaffRoleChanges.AsNoTracking().Where(c => c.StaffId == target).OrderBy(c => c.Id).ToListAsync(cancellationToken);
        var ids = rows.SelectMany(r => new UserId?[] { r.ChangedBy, r.ApprovedBy }).OfType<UserId>().Distinct().ToList();
        var people = (await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.LoginId, u.DisplayName }).ToListAsync(cancellationToken))
            .ToDictionary(u => u.Id, u => new StaffChangeService.PersonView(u.LoginId.Value, u.DisplayName));
        await unitOfWork.RollbackAsync(cancellationToken);
        return rows.Select(r => new HistoryEntry(
            people[r.ChangedBy].UserId, r.ChangedAt, r.RolesBefore, r.RolesAfter, r.Reason, people[r.ChangedBy], r.ApprovedBy is { } by ? people[by] : null, r.ApprovalKind)).ToList();
    }
}
