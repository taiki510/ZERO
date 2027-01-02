using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>
/// 権限の変更の申請と、兼務の設定の API（#84 の実装B、docs/specs/staff-administration.md 6.1〜6.5）。管理者だけが使える。
/// 別の医療機関の申請を指しても、存在しない申請と同じ 404 にする（REQ-703 の2）。申請を作る口は、職種（<see cref="StaffEndpoints"/>）・
/// 利用状態（<see cref="StaffUsageEndpoints"/>）・兼務（ここ）の3つ。
/// </summary>
internal static class StaffChangeEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var changes = api.MapGroup("/admin/staff-changes");
        changes.MapGet("/", ListAsync).RequireOperation(Operation.StaffRead).AllowWhileReviewing();
        changes.MapGet("/{changeId}", GetAsync).RequireOperation(Operation.StaffRead).AllowWhileReviewing();
        changes.MapPost("/{changeId}/approve", ApproveAsync).RequireOperation(Operation.StaffApprove).AllowWhileReviewing();
        changes.MapPost("/{changeId}/reject", RejectAsync).RequireOperation(Operation.StaffApprove).AllowWhileReviewing();
        changes.MapPost("/{changeId}/withdraw", WithdrawAsync).RequireOperation(Operation.StaffManage).AllowWhileReviewing();
        api.MapGet("/admin/approval-policy", GetPolicyAsync).RequireOperation(Operation.StaffRead).AllowWhileReviewing();
        api.MapPut("/admin/approval-policy", ChangePolicyAsync).RequireOperation(Operation.StaffManage).AllowWhileReviewing();
    }

    private static UserId Me(HttpContext context) => SessionClaims.Read(context.User)!.Value.User;

    private static async Task<IResult> ListAsync(string? status, HttpContext context, StaffChangeService service, CancellationToken cancellationToken) =>
        status is not null && !StaffChangeStates.IsKnown(status)
            ? Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["知らない状態です。"] })
            : await service.ListAsync(Me(context), status, cancellationToken);

    private static async Task<IResult> GetAsync(string changeId, HttpContext context, StaffChangeService service, CancellationToken cancellationToken) =>
        Guid.TryParse(changeId, out var id) ? await service.GetAsync(Me(context), id, cancellationToken) : InvalidId();

    private static async Task<IResult> ApproveAsync(string changeId, HttpContext context, StaffChangeService service, CancellationToken cancellationToken) =>
        Guid.TryParse(changeId, out var id) ? await service.ApproveAsync(Me(context), id, cancellationToken) : InvalidId();

    private static async Task<IResult> WithdrawAsync(string changeId, HttpContext context, StaffChangeService service, CancellationToken cancellationToken) =>
        Guid.TryParse(changeId, out var id) ? await service.WithdrawAsync(Me(context), id, cancellationToken) : InvalidId();

    /// <summary>本文 <c>{ "reason": "…" }</c>（1〜500文字）。</summary>
    private static async Task<IResult> RejectAsync(string changeId, JsonElement body, HttpContext context, StaffChangeService service, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(changeId, out var id))
        {
            return InvalidId();
        }

        var errors = RequestBody.Check(body, "{ reason }", "reason");
        if (!StaffEndpoints.TryReadReason(body, out var reason))
        {
            errors["reason"] = [StaffEndpoints.ReasonError];
        }

        return errors.Count > 0 ? Results.ValidationProblem(errors) : await service.RejectAsync(Me(context), id, reason, cancellationToken);
    }

    private static Task<IResult> GetPolicyAsync(ApprovalPolicyService service, CancellationToken cancellationToken) => service.GetAsync(cancellationToken);

    /// <summary>本文 <c>{ "selfApproval": false, "reason": "…", "revision": 1 }</c>。3つとも必須。</summary>
    private static async Task<IResult> ChangePolicyAsync(JsonElement body, HttpContext context, ApprovalPolicyService service, CancellationToken cancellationToken)
    {
        var errors = RequestBody.Check(body, "{ selfApproval, reason, revision }", "selfApproval", "reason", "revision");
        var selfApproval = RequestBody.Property(body, "selfApproval");
        if (selfApproval?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            errors["selfApproval"] = ["申請した人が自分で承認することを認めるか（true・false）を指定してください。"];
        }

        if (!StaffEndpoints.TryReadReason(body, out var reason))
        {
            errors["reason"] = [StaffEndpoints.ReasonError];
        }

        if (!RequestBody.TryReadRevision(body, "revision", out var revision))
        {
            errors["revision"] = ["いま見えている設定の版番号を、0以上の整数で指定してください。"];
        }

        return errors.Count > 0
            ? Results.ValidationProblem(errors)
            : await service.ChangeAsync(Me(context), selfApproval!.Value.ValueKind == JsonValueKind.True, reason, revision, cancellationToken);
    }

    private static IResult InvalidId() => Results.ValidationProblem(new Dictionary<string, string[]> { ["changeId"] = ["申請のIDの形式が正しくありません。"] });
}

/// <summary>
/// 兼務（申請した人が自分で承認すること）の設定（4.4・5.6）。やめるのは管理者1人で即時、認めるのは申請と、別の管理者の承認。
/// 1人の管理者が自分だけで認める道は作らない（管理者が1人の医療機関では、運用者の --allow-self-approval）。
/// </summary>
internal sealed class ApprovalPolicyService(
    AccessDbContext db, IUnitOfWork unitOfWork, AdminOperationGuard guard, StaffChangeService changes, TimeProvider clock, IAuditRecorder audit)
{
    public async Task<IResult> GetAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return await RefuseAsync(await CurrentAsync(cancellationToken), cancellationToken);
    }

    public async Task<IResult> ChangeAsync(UserId admin, bool selfApproval, string reason, int revision, CancellationToken cancellationToken)
    {
        await guard.BeginAsync(cancellationToken);
        if (!await guard.LockUsersAsync(admin, admin, cancellationToken))
        {
            await guard.DenyAsync(Operation.StaffManage, admin);
            return StaffProblems.NotAllowed();
        }

        var policy = await db.ApprovalPolicies.AsNoTracking().SingleOrDefaultAsync(cancellationToken) ?? new ApprovalPolicyRecord();
        if (policy.Revision != revision)
        {
            // 応答が届かずに送り直したとき（6.3）：今の値が求めた値で、最後に変えたのが自分なら、前の操作が通っている。
            var resent = policy.SelfApproval == selfApproval
                         && await db.ApprovalPolicyChanges.AsNoTracking().AnyAsync(c => c.Revision == policy.Revision && c.ChangedBy == admin, cancellationToken);
            return await RefuseAsync(resent ? await CurrentAsync(cancellationToken) : StaffProblems.PolicyRevisionMismatch(policy.SelfApproval, policy.Revision), cancellationToken);
        }

        if (policy.SelfApproval == selfApproval)
        {
            return await RefuseAsync(await CurrentAsync(cancellationToken), cancellationToken);
        }

        if (selfApproval)
        {
            var request = new StaffChangeRequest { Kind = StaffChangeKinds.SelfApproval, BasePolicyRevision = policy.Revision, Reason = reason };
            return await changes.SubmitAsync(admin, request, _ => throw new InvalidOperationException("兼務を認める変更は、自分では承認できません。"), cancellationToken);
        }

        await StaffChangeService.ApplyPolicyAsync(
            db, audit, false, admin, reason, clock.GetUtcNow(), approver: null, ApprovalKinds.NotRequired, requestId: null, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        var reply = await CurrentAsync(cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return reply;
    }

    /// <summary>今の値・版番号・最後の変更（時刻と人）。</summary>
    private async Task<IResult> CurrentAsync(CancellationToken cancellationToken)
    {
        var policy = await db.ApprovalPolicies.AsNoTracking().SingleOrDefaultAsync(cancellationToken) ?? new ApprovalPolicyRecord();
        var last = await db.ApprovalPolicyChanges.AsNoTracking().OrderByDescending(c => c.Revision).FirstOrDefaultAsync(cancellationToken);
        var ids = new[] { last?.ChangedBy, last?.ApprovedBy }.OfType<UserId>().Distinct().ToList();
        var people = (await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.LoginId, u.DisplayName }).ToListAsync(cancellationToken))
            .ToDictionary(u => u.Id, u => new StaffChangeService.PersonView(u.LoginId.Value, u.DisplayName));
        StaffChangeService.PersonView? Person(UserId? id) => id is { } value ? people[value] : null;
        return Results.Ok(new
        {
            selfApproval = policy.SelfApproval,
            revision = policy.Revision,
            lastChange = last is null
                ? null
                : new { changedAt = last.ChangedAt, actorKind = last.ActorKind, changedBy = Person(last.ChangedBy), approvedBy = Person(last.ApprovedBy), approvalKind = last.ApprovalKind, reason = last.Reason },
        });
    }

    private async Task<IResult> RefuseAsync(IResult reply, CancellationToken cancellationToken)
    {
        await unitOfWork.RollbackAsync(cancellationToken);
        return reply;
    }
}

/// <summary>管理の口の本文（JSON）の読み取りの共通の決まり。保存できない文字（NUL・対にならないサロゲート）は、例外にせず形の誤り（400）にする。</summary>
internal static class RequestBody
{
    /// <summary>DB に保存できる文字だけか（PostgreSQL の text は NUL と、対にならないサロゲートを持てない）。</summary>
    public static bool IsStorable(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\0')
            {
                return false;
            }

            if (char.IsSurrogate(text[i]))
            {
                if (!char.IsSurrogatePair(text, i))
                {
                    return false;
                }

                i++;
            }
        }

        return true;
    }

    /// <summary>文字列の値。文字列でないか、文字として読めない・保存できない値なら null。</summary>
    public static string? TextOf(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return value.GetString() is { } text && IsStorable(text) ? text : null;
        }
        catch (InvalidOperationException)
        {
            return null; // 対にならないサロゲートの \u の書き方（System.Text.Json は、読むときに例外にする）
        }
    }

    public static JsonElement? Property(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) ? value : null;

    public static bool TryReadRevision(JsonElement body, string name, out int revision)
    {
        revision = 0;
        return Property(body, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out revision) && revision >= 0;
    }

    /// <summary>本文がオブジェクトで、知っている項目だけを持つことを確かめ、誤りの入れ物を返す。</summary>
    public static Dictionary<string, string[]> Check(JsonElement body, string shape, params ReadOnlySpan<string> known)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (body.ValueKind != JsonValueKind.Object)
        {
            errors["body"] = [$"本文は {shape} の形で送ってください。"];
            return errors;
        }

        foreach (var property in body.EnumerateObject())
        {
            string name;
            try
            {
                name = property.Name;
            }
            catch (InvalidOperationException)
            {
                errors["body"] = ["読めない名前の項目があります。"];
                continue;
            }

            if (!known.Contains(name))
            {
                errors[name] = ["知らない項目です。"];
            }
        }

        return errors;
    }
}
