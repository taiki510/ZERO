using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Access;

/// <summary>
/// 本人が、知らせを確かめた記録（access.user_notice_ack。追記だけ。#84 の実装E、docs/specs/staff-administration.md 5.8・9節）。
/// 知らせそのものの表は作らない（元の表の行から組み立てる）。ここには「だれが・どの行を・いつ確かめたか」だけを置く。
/// </summary>
internal sealed class UserNoticeAck : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public UserId UserId { get; set; }

    /// <summary>元の表の名前（<see cref="NoticeKinds"/>）。</summary>
    public required string ItemKind { get; set; }

    /// <summary>元の表の行の番号（UUID か、連番）。</summary>
    public required string ItemId { get; set; }

    public DateTimeOffset AcknowledgedAt { get; set; }
}

/// <summary>知らせの種類の符号＝元の表の名前（21.6節）。DB の CHECK と同じ一覧。</summary>
internal static class NoticeKinds
{
    public const string PasswordReset = "password_reset";
    public const string SecondFactorChange = "second_factor_change";
    public const string StaffRoleChange = "staff_role_change";
    public const string UserUsageChange = "user_usage_change";
    public const string OperatorAccountAction = "operator_account_action";
    public const string PermissionSettingChange = "permission_setting_change";
    public const string ApprovalPolicyChange = "approval_policy_change";
    public const string AuthSettingChange = "auth_setting_change";
    public const string SecurityReview = "security_review";

    /// <summary>認証の出来事のうち、取り込んだ管理者を運用者が戻したもの（<see cref="Access.AuthEvent.ImportedAdminReissued"/>）だけ。</summary>
    public const string AuthEvent = "auth_event";

    public static readonly string[] All =
        [PasswordReset, SecondFactorChange, StaffRoleChange, UserUsageChange, OperatorAccountAction, PermissionSettingChange, ApprovalPolicyChange, AuthEvent, AuthSettingChange, SecurityReview];
}

/// <summary>
/// 本人とほかの管理者への知らせの口（9節）。ログインしている人ならだれでも、自分あてのものだけを読み、確かめられる。
/// 件数だけの口は、60秒ごとの自動の読み直しに使うので、無操作の時刻を進めない（人のいない画面を開いたままにしない）。
/// </summary>
internal static class UserNoticeEndpoints
{
    /// <summary>1回に確かめられる件数の上限（それより多ければ、画面が分けて送る）。</summary>
    private const int MaxAcknowledged = 1000;

    private const int MaxTextLength = 100;

    public static void Map(IEndpointRouteBuilder api)
    {
        // 方針を付けないので、既定の方針（業務画面に進めるセッション）になる。
        var notices = api.MapGroup("/auth/notices");
        notices.MapGet("/", ListAsync).AllowWhileReviewing();
        notices.MapPost("/ack", AcknowledgeAsync).AllowWhileReviewing();
        notices.MapGet("/count", CountAsync).WithMetadata(DoesNotExtendSessionMetadata.Instance).AllowWhileReviewing();
    }

    private static UserId Me(HttpContext context) => SessionClaims.Read(context.User)!.Value.User;

    private static Task<IResult> ListAsync(HttpContext context, UserNoticeService service, CancellationToken cancellationToken) => service.ListAsync(Me(context), cancellationToken);

    private static Task<IResult> CountAsync(HttpContext context, UserNoticeService service, CancellationToken cancellationToken) => service.CountAsync(Me(context), cancellationToken);

    /// <summary>本文 <c>{ "items": [{ "kind": "…", "id": "…" }] }</c>（1〜1000件）。</summary>
    private static async Task<IResult> AcknowledgeAsync(JsonElement body, HttpContext context, UserNoticeService service, CancellationToken cancellationToken)
    {
        var errors = RequestBody.Check(body, "{ items }", "items");
        var items = new HashSet<(string Kind, string Id)>();
        if (RequestBody.Property(body, "items") is not { ValueKind: JsonValueKind.Array } list || list.GetArrayLength() is 0 or > MaxAcknowledged)
        {
            errors["items"] = [$"確かめた知らせを、1〜{MaxAcknowledged}件の配列で指定してください。"];
        }
        else
        {
            foreach (var item in list.EnumerateArray())
            {
                if (RequestBody.Check(item, "{ kind, id }", "kind", "id").Count > 0 || Text(item, "kind") is not { } kind || Text(item, "id") is not { } id)
                {
                    errors["items"] = ["知らせの種類（kind）と番号（id）を、文字で指定してください。"];
                    break;
                }

                items.Add((kind, id));
            }
        }

        return errors.Count > 0 ? Results.ValidationProblem(errors) : await service.AcknowledgeAsync(Me(context), items, cancellationToken);
    }

    private static string? Text(JsonElement item, string name) =>
        RequestBody.Property(item, name) is { } value && RequestBody.TextOf(value) is { Length: > 0 and <= MaxTextLength } text ? text : null;
}

/// <summary>
/// 知らせを、元の表の行から組み立てる（要求の範囲ごとに1つ。9節）。だれに出すかの決まりは <see cref="Row"/> に集め、一覧・件数・確かめる口の3つが同じ結果を使う。
/// 理由・氏名はログ・監査ログには出さない。
/// </summary>
internal sealed class UserNoticeService(AccessDbContext db, IUnitOfWork unitOfWork, ITenantContext tenantContext, StaffChangeService changes, TimeProvider clock)
{
    /// <summary>知らせに出す長さ（9節）。確かめた後も、この間は「自分のアカウントの記録」として見られる。</summary>
    private static readonly TimeSpan Period = TimeSpan.FromDays(90);

    public const string Self = "self";
    public const string Admins = "admins";

    public sealed record NoticeView(
        string Kind, string Id, string? Action, DateTimeOffset OccurredAt, string Audience, string ActorKind, StaffChangeService.PersonView? PerformedBy, StaffChangeService.PersonView? RequestedBy,
        StaffChangeService.PersonView? ApprovedBy, StaffChangeService.PersonView? Target, StaffChangeService.ValuesView? Before, StaffChangeService.ValuesView? After, string? SettingKey,
        string? Reason, string? TrustedSource, bool Acknowledged);

    /// <summary>元の表の1行。</summary>
    private sealed record Row(string Kind, string Id, DateTimeOffset At)
    {
        public string? Action { get; init; }

        /// <summary>対象の人（設定・兼務の変更は null）。</summary>
        public UserId? Target { get; init; }

        /// <summary>行った人（承認の要る変更では、申請した人）。運用者なら null。</summary>
        public UserId? ChangedBy { get; init; }

        public UserId? ApprovedBy { get; init; }

        /// <summary>申請を経た変更か。</summary>
        public bool Requested { get; init; }

        /// <summary>ほかの管理者に知らせる変更か：1人だけで決まったものと、運用者が行ったもの。2人が関わったものは、兼務を認めた変更だけ（許した後は、1人で通る変更が増えるため）。</summary>
        public bool ForAdmins { get; init; }

        public StaffChangeService.ValuesView? Before { get; init; }

        public StaffChangeService.ValuesView? After { get; init; }

        public string? SettingKey { get; init; }

        public string? Reason { get; init; }

        public string? TrustedSource { get; init; }

        /// <summary>
        /// この人へのあて先（<see cref="Self"/>・<see cref="Admins"/>。出さないなら null）。同じ行は1人に1回だけで、自分のことなら本人あて。
        /// <list type="bullet">
        /// <item>本人あて：自分が対象で、行った・申請した・承認した人のどれかが自分でない（自分1人で行ったものだけを除く）。記録の上の「自分」が、本人とは限らないため。</item>
        /// <item>ほかの管理者あて：読む人が管理者で、その変更に関わっていない。</item>
        /// </list>
        /// </summary>
        public string? AudienceOf(UserId me, bool isAdmin)
        {
            if (Target == me && (ChangedBy != me || (ApprovedBy is not null && ApprovedBy != me)))
            {
                return Self;
            }

            return isAdmin && ForAdmins && ChangedBy != me && ApprovedBy != me ? Admins : null;
        }
    }

    public async Task<IResult> ListAsync(UserId me, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var (rows, acknowledged, _) = await ReadAsync(me, cancellationToken);
        var people = (await db.Users.AsNoTracking().Select(u => new { u.Id, u.LoginId, u.DisplayName }).ToListAsync(cancellationToken))
            .ToDictionary(u => u.Id, u => new StaffChangeService.PersonView(u.LoginId.Value, u.DisplayName)); // 行より後に読むので、行が指す人は必ずいる
        await unitOfWork.RollbackAsync(cancellationToken);

        StaffChangeService.PersonView? Person(UserId? id) => id is { } value ? people[value] : null;
        var items = rows.OrderByDescending(r => r.Row.At).ThenBy(r => r.Row.Kind, StringComparer.Ordinal).ThenByDescending(r => r.Row.Id, StringComparer.Ordinal).Select(r => new NoticeView(
            r.Row.Kind, r.Row.Id, r.Row.Action, r.Row.At, r.Audience, r.Row.ChangedBy is null ? UserUsageChange.ActorOperator : UserUsageChange.ActorUser,
            Person(r.Row.ApprovedBy ?? r.Row.ChangedBy), // 変更を行ったのは、適用した人（申請を経た変更では承認した人。13節の行為者と同じ）
            r.Row.Requested ? Person(r.Row.ChangedBy) : null, Person(r.Row.ApprovedBy), Person(r.Row.Target), r.Row.Before, r.Row.After, r.Row.SettingKey, r.Row.Reason, r.Row.TrustedSource,
            acknowledged.Contains((r.Row.Kind, r.Row.Id)))).ToList();
        return Results.Ok(new { items });
    }

    /// <summary>まだ確かめていない件数（一覧と同じ組み立てから数える）と、承認できる人にだけ、承認待ちの申請の数（自分が出したものも含む）。</summary>
    public async Task<IResult> CountAsync(UserId me, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var (rows, acknowledged, canApprove) = await ReadAsync(me, cancellationToken);
        int? pending = canApprove ? await PendingApprovalsAsync(cancellationToken) : null;
        await unitOfWork.RollbackAsync(cancellationToken);
        return Results.Ok(new { unacknowledged = rows.Count(r => !acknowledged.Contains((r.Row.Kind, r.Row.Id))), pendingApprovals = pending });
    }

    /// <summary>
    /// 確かめたと残す。1つでも自分あてでない項目があれば、存在しない・別の医療機関のものと同じ 404 で、1つも残さない。送り直し・別のタブからの同時の送信は、1件のまま 200。
    /// </summary>
    public async Task<IResult> AcknowledgeAsync(UserId me, IReadOnlySet<(string Kind, string Id)> items, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var (rows, _, _) = await ReadAsync(me, cancellationToken);
        if (!items.IsSubsetOf(rows.Select(r => (r.Row.Kind, r.Row.Id))))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return NotFoundResults.NotFound();
        }

        // 同じ順に足す：2つのタブが同じ項目を違う順で送っても、互いを待ち合わない。
        var ordered = items.OrderBy(i => i.Kind, StringComparer.Ordinal).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
        await using (var command = new NpgsqlCommand(
            """
            INSERT INTO access.user_notice_ack (tenant_id, user_id, item_kind, item_id, acknowledged_at)
            SELECT @tenant, @user, item.kind, item.id, @now FROM unnest(@kinds, @ids) WITH ORDINALITY AS item (kind, id, position) ORDER BY item.position
            ON CONFLICT DO NOTHING
            """,
            (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction))
        {
            command.Parameters.AddWithValue("tenant", tenantContext.Required.Value);
            command.Parameters.AddWithValue("user", me.Value);
            command.Parameters.AddWithValue("now", clock.GetUtcNow());
            command.Parameters.AddWithValue("kinds", ordered.Select(i => i.Kind).ToArray());
            command.Parameters.AddWithValue("ids", ordered.Select(i => i.Id).ToArray());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return Results.Ok(new { acknowledged = items.Count });
    }

    // ---- 組み立て ----

    /// <summary>
    /// 直近90日の、この人あての項目（あて先つき）と、確かめた項目。管理者かどうかは、読むときの職種で決める（管理者でなくなった人には、ほかの管理者あてを出さない）。
    /// 上限で切らない：切ると、見えないところに残った項目を確かめられない。
    /// </summary>
    private async Task<(List<(Row Row, string Audience)> Rows, HashSet<(string Kind, string Id)> Acknowledged, bool CanApprove)> ReadAsync(UserId me, CancellationToken cancellationToken)
    {
        var roles = StaffRoles.FromStored(await db.Staff.AsNoTracking().Where(s => s.UserId == me).Select(s => s.Roles).SingleOrDefaultAsync(cancellationToken) ?? []);
        var permissions = await PermissionReader.LoadAsync(db, cancellationToken);
        var isAdmin = await permissions.IsAllowedAsync(roles, Operation.StaffRead, cancellationToken);
        var rows = new List<Row>();
        var since = clock.GetUtcNow() - Period;
        await AddAccountRowsAsync(rows, me, isAdmin, since, cancellationToken);
        await AddStaffRowsAsync(rows, me, isAdmin, since, cancellationToken);
        if (isAdmin)
        {
            await AddSettingRowsAsync(rows, since, cancellationToken);
        }

        var acknowledged = (await db.UserNoticeAcks.AsNoTracking().Where(a => a.UserId == me).Select(a => new { a.ItemKind, a.ItemId }).ToListAsync(cancellationToken))
            .Select(a => (a.ItemKind, a.ItemId)).ToHashSet();
        var addressed = rows.Select(r => (Row: r, Audience: r.AudienceOf(me, isAdmin))).Where(r => r.Audience is not null).Select(r => (r.Row, r.Audience!)).ToList();
        return (addressed, acknowledged, await permissions.IsAllowedAsync(roles, Operation.StaffApprove, cancellationToken));
    }

    /// <summary>ログインに使うものへの操作：再設定・2つ目の要素（本人あてだけ）、運用者のコマンド（本人とほかの管理者）。鍵・仮のパスワード・本人確認の方法は出さない。</summary>
    private async Task AddAccountRowsAsync(List<Row> rows, UserId me, bool isAdmin, DateTimeOffset since, CancellationToken cancellationToken)
    {
        rows.AddRange((await db.PasswordResets.AsNoTracking().Where(r => r.UserId == me && r.ResetAt > since).Select(r => new { r.Id, r.ResetAt, r.ResetBy }).ToListAsync(cancellationToken))
            .Select(r => new Row(NoticeKinds.PasswordReset, r.Id.ToString(), r.ResetAt) { Target = me, ChangedBy = r.ResetBy }));

        // 運用者の復旧が出した鍵の行は、復旧の行（operator_account_action）が1つの項目として知らせる。
        rows.AddRange((await db.SecondFactorChanges.AsNoTracking().Where(c => c.UserId == me && c.ChangedAt > since && c.OperatorActionId == null)
                .Select(c => new { c.Id, c.ChangedAt, c.ChangedBy, c.Kind }).ToListAsync(cancellationToken))
            .Select(c => new Row(NoticeKinds.SecondFactorChange, c.Id.ToString(), c.ChangedAt) { Target = me, ChangedBy = c.ChangedBy, Action = c.Kind }));

        rows.AddRange((await db.OperatorAccountActions.AsNoTracking().Where(a => (isAdmin || a.UserId == me) && a.PerformedAt > since).ToListAsync(cancellationToken))
            .Select(a => new Row(NoticeKinds.OperatorAccountAction, a.Id.ToString(), a.PerformedAt)
            {
                Target = a.UserId, Action = a.Kind, Reason = a.Reason, TrustedSource = a.TrustedSource is { } source ? SourceText(source) : null, ForAdmins = true,
            }));

        // 取り込んだ管理者を運用者が戻すコマンドは理由を求めないので、理由はない。初期の管理者の作成（initial_admin.created）は、だれもいないときの操作なので出さない。
        rows.AddRange((await db.Events.AsNoTracking()
                .Where(e => e.Action == AuthEvent.ImportedAdminReissued && e.SubjectUserId != null && (isAdmin || e.SubjectUserId == me) && e.OccurredAt > since)
                .Select(e => new { e.Id, e.OccurredAt, e.SubjectUserId, e.Action }).ToListAsync(cancellationToken))
            .Select(e => new Row(NoticeKinds.AuthEvent, e.Id.ToString(), e.OccurredAt) { Target = e.SubjectUserId, Action = e.Action, ForAdmins = true }));
    }

    /// <summary>1つの番地なら長さを付けない（IPv6 は /64 で覚えるので、長さを付けて出す）。</summary>
    private static string SourceText(System.Net.IPNetwork source) =>
        source.PrefixLength == source.BaseAddress.GetAddressBytes().Length * 8 ? source.BaseAddress.ToString() : source.ToString();

    /// <summary>職種と利用状態の変更。</summary>
    private async Task AddStaffRowsAsync(List<Row> rows, UserId me, bool isAdmin, DateTimeOffset since, CancellationToken cancellationToken)
    {
        var roleChanges = await db.StaffRoleChanges.AsNoTracking().Where(c => c.ChangedAt > since)
            .Join(db.Staff.AsNoTracking().Where(s => isAdmin || s.UserId == me), c => c.StaffId, s => s.Id, (c, s) => new { Change = c, s.UserId }).ToListAsync(cancellationToken);
        rows.AddRange(roleChanges.Select(r => new Row(NoticeKinds.StaffRoleChange, r.Change.Id.ToString(CultureInfo.InvariantCulture), r.Change.ChangedAt)
        {
            Target = r.UserId, ChangedBy = r.Change.ChangedBy, ApprovedBy = r.Change.ApprovedBy, Requested = r.Change.ChangeRequestId is not null, Reason = r.Change.Reason,
            ForAdmins = r.Change.ApprovalKind == ApprovalKinds.Self,
            Before = new StaffChangeService.ValuesView(r.Change.RolesBefore, null, null, null), After = new StaffChangeService.ValuesView(r.Change.RolesAfter, null, null, null),
        }));

        var usageChanges = await db.UserUsageChanges.AsNoTracking().Where(c => (isAdmin || c.UserId == me) && c.ChangedAt > since).ToListAsync(cancellationToken);
        var wereAdmins = isAdmin ? await AdminsAtThatTimeAsync(usageChanges, cancellationToken) : [];
        rows.AddRange(usageChanges.Select(c => new Row(NoticeKinds.UserUsageChange, c.Id.ToString(), c.ChangedAt)
        {
            Target = c.UserId, ChangedBy = c.ChangedBy, ApprovedBy = c.ApprovedBy, Requested = c.ChangeRequestId is not null, Reason = c.Reason,
            ForAdmins = c.ApprovalKind is ApprovalKinds.Self or ApprovalKinds.Operator || wereAdmins.Contains(c.Id),
            Before = new StaffChangeService.ValuesView(null, c.StatusBefore, null, null), After = new StaffChangeService.ValuesView(null, c.StatusAfter, null, null),
        }));
    }

    /// <summary>
    /// 承認の要らない変更（停止・解除など）のうち、その時に管理者の職種があった人への変更。今の職種では決めない：止めた後に管理者を外すだけで、
    /// 1人で管理者を止めたという知らせが消えるため（9節）。
    /// </summary>
    private async Task<HashSet<Guid>> AdminsAtThatTimeAsync(IEnumerable<UserUsageChange> usageChanges, CancellationToken cancellationToken)
    {
        var alone = usageChanges.Where(c => c.ApprovalKind == ApprovalKinds.NotRequired).ToList();
        if (alone.Count == 0)
        {
            return [];
        }

        var staffOf = await db.Staff.AsNoTracking().Select(s => new { s.UserId, s.Id }).ToDictionaryAsync(s => s.UserId, s => s.Id, cancellationToken);
        var timeline = await PortableStaffCheck.LoadAsync(unitOfWork, cancellationToken);
        return alone.Where(c => timeline.RolesAt(staffOf[c.UserId], c.ChangedAt.UtcDateTime)?.Contains(StaffRole.Admin) == true).Select(c => c.Id).ToHashSet();
    }

    /// <summary>
    /// 権限の設定・認証の設定・兼務の変更と、安全設定の差の一覧を確かめた記録（対象の人はいない。ほかの管理者あてだけ）。
    /// 権限の設定は、別の管理者が承認したものは出さず、1人で決まったもの（兼務の自己承認と、承認の仕組みより前の変更）だけを出す。
    /// </summary>
    private async Task AddSettingRowsAsync(List<Row> rows, DateTimeOffset since, CancellationToken cancellationToken)
    {
        rows.AddRange((await db.PermissionSettingChanges.AsNoTracking().Where(c => c.ChangedAt > since).ToListAsync(cancellationToken))
            .Select(c => new Row(NoticeKinds.PermissionSettingChange, c.Id.ToString(CultureInfo.InvariantCulture), c.ChangedAt)
            {
                ChangedBy = c.ChangedBy, ApprovedBy = c.ApprovedBy, Requested = c.ChangeRequestId is not null, SettingKey = c.Key, Reason = c.Reason,
                ForAdmins = c.ApprovalKind != ApprovalKinds.OtherAdmin,
                Before = new StaffChangeService.ValuesView(null, null, null, StaffChangeService.Json(c.OldValue)), After = new StaffChangeService.ValuesView(null, null, null, StaffChangeService.Json(c.NewValue)),
            }));

        // 認証の設定は、いつも1人で変える。既定値は、変えた時点の数字が分かるように、今の既定値を出す（値の NULL を「値なし」と読ませない）。
        rows.AddRange((await db.AuthSettingChanges.AsNoTracking().Where(c => c.ChangedAt > since).ToListAsync(cancellationToken))
            .Select(c => new Row(NoticeKinds.AuthSettingChange, c.Id.ToString(), c.ChangedAt)
            {
                ChangedBy = c.ChangedBy, SettingKey = c.Key, Reason = c.Reason, ForAdmins = true,
                Before = AuthSettings.ValuesOf(c.Key, c.OldValue), After = AuthSettings.ValuesOf(c.Key, c.NewValue),
            }));

        // 差の一覧は1人で確かめて「差なし」にできるので、確かめたこと自体を、ほかの管理者に知らせる。
        rows.AddRange((await db.SecurityReviews.AsNoTracking().Where(r => r.ReviewedAt > since).Select(r => new { r.Id, r.ReviewedAt, r.ReviewedBy }).ToListAsync(cancellationToken))
            .Select(r => new Row(NoticeKinds.SecurityReview, r.Id.ToString(), r.ReviewedAt) { ChangedBy = r.ReviewedBy, ForAdmins = true }));

        // 兼務は、やめる変更（1人）・運用者が認めた変更に加えて、2人が関わって認めた変更も出す。
        rows.AddRange((await db.ApprovalPolicyChanges.AsNoTracking().Where(c => c.ChangedAt > since).ToListAsync(cancellationToken))
            .Select(c => new Row(NoticeKinds.ApprovalPolicyChange, c.Id.ToString(), c.ChangedAt)
            {
                ChangedBy = c.ChangedBy, ApprovedBy = c.ApprovedBy, Requested = c.ChangeRequestId is not null, Reason = c.Reason, ForAdmins = true,
                Before = new StaffChangeService.ValuesView(null, null, c.SelfApprovalBefore, null), After = new StaffChangeService.ValuesView(null, null, c.SelfApprovalAfter, null),
            }));
    }

    /// <summary>申請の一覧の「承認待ち」と同じ数（導いた状態で数える）。</summary>
    private async Task<int> PendingApprovalsAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var open = await db.StaffChangeRequests.AsNoTracking().Where(r => r.ExpiresAt > now && !db.StaffChangeDecisions.Any(d => d.ChangeRequestId == r.Id)).ToListAsync(cancellationToken);
        if (open.Count == 0)
        {
            return 0;
        }

        var facts = await changes.LoadFactsAsync(open, cancellationToken);
        return open.Count(r => facts.StateOf(r) == StaffChangeStates.Pending);
    }
}
