using System.Text.Json;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;

namespace Zero.Modules.Access;

/// <summary>
/// 権限の変更の申請・決定と、承認を持つ履歴との照らし合わせ（docs/specs/staff-administration.md 14節、tenant-export.md 34節。#84 の実装B）。
/// 拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値（理由・氏名・ID）は出さない。
/// 時刻の前後、期限が過ぎていないか、申請者が今も管理者かは確かめない（正しい書き出しを拒むため）。
/// </summary>
internal sealed partial class AccessPortableSection
{
    /// <summary>形の版で、申請・決定・職種の版番号・職種の履歴の承認を足した版。</summary>
    internal const int ApprovalSinceFormatVersion = 38;

    /// <summary>
    /// 取り込みで受け入れる資格情報の版番号の上限（#1257 の申し送り）。取り込み・再発行・再設定が1つずつ進める番号なので、操作では届かず、
    /// 受け入れた後に進め続けても int の上限に届かない値にする。職種・利用状態の版番号は、書き出しの中の履歴の行数と同じことを確かめるので、別の上限は要らない。
    /// </summary>
    internal const int MaxImportedCredentialRevision = 1_000_000_000;

    internal static readonly PortableItemType ChangeRequest = new("access.staff_change_request", "access/staff_change_request.ndjson",
        ["id", "kind", "staffId", "baseRoles", "baseRolesRevision", "baseUsageRevision", "requestedRoles", "settingKey", "baseSettingRevision", "baseSettingValue",
            "requestedSettingValue", "basePolicyRevision", "reason", "requesterUsageRevision", "requesterRolesRevision", "requesterCredentialRevision", "requestedBy", "requestedAt", "expiresAt"],
        SinceFormatVersion: ApprovalSinceFormatVersion);

    internal static readonly PortableItemType ChangeDecision = new("access.staff_change_decision", "access/staff_change_decision.ndjson",
        ["changeRequestId", "outcome", "requestedBy", "decidedBy", "decidedAt", "approvalKind", "reason"],
        SinceFormatVersion: ApprovalSinceFormatVersion);

    /// <summary>取り込む申請（値の形を確かめた後）。</summary>
    private sealed record RequestIn(PortableRow Row, Guid Id, string Kind, StaffId? Staff, string[]? BaseRoles, int? BaseRolesRevision, int? BaseUsageRevision, string[]? RequestedRoles,
        string? SettingKey, int? BaseSettingRevision, string? BaseSettingValue, string? RequestedSettingValue, int? BasePolicyRevision, string Reason,
        int RequesterUsageRevision, int RequesterRolesRevision, int RequesterCredentialRevision, UserId RequestedBy, DateTime RequestedAt, DateTime ExpiresAt);

    /// <summary>取り込む決定（値の形を確かめた後）。</summary>
    private sealed record DecisionIn(PortableRow Row, Guid Request, string Outcome, UserId RequestedBy, UserId DecidedBy, DateTime DecidedAt, string? ApprovalKind, string? Reason);

    /// <summary>履歴の1行が持つ承認（申請・承認者・種類）。承認を持たない種類では、申請と承認者は null。</summary>
    private sealed record ApprovalIn(string Kind, Guid? Request, UserId? ApprovedBy);

    /// <summary>照らし合わせに使う職員の今の値。</summary>
    private sealed record StaffFacts(UserId User, int RolesRevision);

    private async Task ExportChangesAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        // 設定の値（jsonb）は、ほかの設定の書き出しと同じく、JSON の文字列表現で書く。
        await WriteAsync(writer, ChangeRequest,
            """
            SELECT id, kind, staff_id, base_roles, base_roles_revision, base_usage_revision, requested_roles, setting_key, base_setting_revision, base_setting_value::text,
                requested_setting_value::text, base_policy_revision, reason, requester_usage_revision, requester_roles_revision, requester_credential_revision, requested_by, requested_at, expires_at
            FROM access.staff_change_request WHERE tenant_id = @tenant ORDER BY id
            """,
            cancellationToken);
        await WriteAsync(writer, ChangeDecision,
            """
            SELECT change_request_id, outcome, requested_by, decided_by, decided_at, approval_kind, reason
            FROM access.staff_change_decision WHERE tenant_id = @tenant ORDER BY change_request_id
            """,
            cancellationToken);
    }

    /// <summary>申請と決定を、書き出しの値のまま入れる。履歴（この2つを指す）より前に呼ぶ。</summary>
    private async Task ImportChangesAsync(IReadOnlyList<RequestIn> requests, IReadOnlyList<DecisionIn> decisions, CancellationToken cancellationToken)
    {
        var tenant = tenantContext.Required.Value;
        foreach (var r in requests)
        {
            await ExecuteAsync(
                """
                INSERT INTO access.staff_change_request
                    (id, tenant_id, kind, staff_id, base_roles, base_roles_revision, base_usage_revision, requested_roles, setting_key, base_setting_revision, base_setting_value,
                     requested_setting_value, base_policy_revision, reason, requester_usage_revision, requester_roles_revision, requester_credential_revision, requested_by, requested_at, expires_at)
                VALUES (@id, @tenant, @kind, @staff::uuid, @baseRoles::text[], @baseRolesRevision::int, @baseUsage::int, @requestedRoles::text[], @key::text, @baseSetting::int, @baseValue::jsonb,
                     @value::jsonb, @basePolicy::int, @reason, @byUsage, @byRoles, @byCredential, @by, @at, @expires)
                """,
                cancellationToken, ("id", r.Id), ("tenant", tenant), ("kind", r.Kind), ("staff", OrNull(r.Staff?.Value)), ("baseRoles", OrNull(r.BaseRoles)),
                ("baseRolesRevision", OrNull(r.BaseRolesRevision)), ("baseUsage", OrNull(r.BaseUsageRevision)), ("requestedRoles", OrNull(r.RequestedRoles)), ("key", OrNull(r.SettingKey)),
                ("baseSetting", OrNull(r.BaseSettingRevision)), ("baseValue", OrNull(r.BaseSettingValue)), ("value", OrNull(r.RequestedSettingValue)), ("basePolicy", OrNull(r.BasePolicyRevision)),
                ("reason", r.Reason), ("byUsage", r.RequesterUsageRevision), ("byRoles", r.RequesterRolesRevision), ("byCredential", r.RequesterCredentialRevision),
                ("by", r.RequestedBy.Value), ("at", r.RequestedAt), ("expires", r.ExpiresAt));
        }

        foreach (var d in decisions)
        {
            await ExecuteAsync(
                """
                INSERT INTO access.staff_change_decision (tenant_id, change_request_id, outcome, requested_by, decided_by, decided_at, approval_kind, reason)
                VALUES (@tenant, @request, @outcome, @requestedBy, @decidedBy, @at, @approval::text, @reason::text)
                """,
                cancellationToken, ("tenant", tenant), ("request", d.Request), ("outcome", d.Outcome), ("requestedBy", d.RequestedBy.Value), ("decidedBy", d.DecidedBy.Value),
                ("at", d.DecidedAt), ("approval", OrNull(d.ApprovalKind)), ("reason", OrNull(d.Reason)));
        }
    }

    private static object OrNull(object? value) => value ?? DBNull.Value;

    private static string ReasonOf(PortableRow row) => row.Text("reason") is var reason && !string.IsNullOrWhiteSpace(reason)
        && reason.EnumerateRunes().Count() <= PermissionSettings.ReasonMaxLength && RequestBody.IsStorable(reason)
            ? reason
            : throw row.Violation("reason", "value.invalid");

    /// <summary>種類で決まる項目の有無を確かめて、版番号を読む（ある種類では必須、ない種類では必ず null）。</summary>
    private static int? RevisionOf(PortableRow row, string field, bool expected)
    {
        RequirePresence(row, field, expected);
        if (!expected)
        {
            return null;
        }

        var revision = row.Number32(field);
        return revision >= 0 ? revision : throw row.Violation(field, "value.out_of_range");
    }

    private static void RequirePresence(PortableRow row, string field, bool expected)
    {
        if (row.IsNull(field) == expected)
        {
            throw row.Violation(field, "access.staff_change_fields_mismatch");
        }
    }

    private static string? SettingValueOf(PortableRow row, string field)
    {
        if (row.NullableText(field) is not { } text)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return IsStorableJson(document.RootElement) ? text : throw row.Violation(field, "value.invalid");
        }
        catch (JsonException)
        {
            throw row.Violation(field, "value.invalid");
        }
    }

    /// <summary>
    /// jsonb に入る値か。JSON としては正しくても、文字の中の <c>\u0000</c>・対でないサロゲートと、桁の多すぎる数は DB が受け付けず、符号でなく SQL の誤りで止まる。
    /// 数は、jsonb の文字列表現（指数を使わない）だけを受ける。
    /// </summary>
    private static bool IsStorableJson(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => RequestBody.TextOf(value) is not null,
        JsonValueKind.Number => value.GetRawText() is { Length: <= 100 } raw && !raw.Contains('e', StringComparison.OrdinalIgnoreCase),
        JsonValueKind.Array => value.EnumerateArray().All(IsStorableJson),
        JsonValueKind.Object => value.EnumerateObject().All(p => IsStorableName(p) && IsStorableJson(p.Value)),
        _ => true,
    };

    private static bool IsStorableName(JsonProperty property)
    {
        try
        {
            return RequestBody.IsStorable(property.Name);
        }
        catch (InvalidOperationException)
        {
            return false; // 対にならないサロゲートの \u の書き方
        }
    }

    private static string[]? RolesOf(PortableRow row, string field, bool expected)
    {
        RequirePresence(row, field, expected);
        if (!expected)
        {
            return null;
        }

        var roles = row.TextArray(field);
        ParseRoles(row, field, roles);
        return roles;
    }

    /// <summary>
    /// 申請の行を読む。種類ごとの項目の有無は DB の CHECK と同じ。申請者の3つの版番号と、申請したときの対象の版番号は、今の版番号以下
    /// （版番号は増えるだけなので、正しい書き出しは必ず満たす。先の番号を通すと、番号が追いついたときに古い申請が承認待ちへ戻る）。
    /// </summary>
    private static Dictionary<Guid, RequestIn> ParseRequests(IPortableReader reader, IReadOnlyDictionary<UserId, UsageIn> users, IReadOnlyDictionary<StaffId, StaffFacts> staff)
    {
        var staffOfUser = staff.GroupBy(s => s.Value.User).ToDictionary(g => g.Key, g => g.First().Value);
        var requests = new Dictionary<Guid, RequestIn>();
        foreach (var row in reader.Rows(ChangeRequest))
        {
            var id = row.Uuid("id");
            if (requests.ContainsKey(id))
            {
                throw row.Violation("id", "value.duplicate");
            }

            var kind = row.Text("kind");
            if (!StaffChangeKinds.IsKnown(kind))
            {
                throw row.Violation("kind", "value.invalid");
            }

            var ofRoles = kind == StaffChangeKinds.Roles;
            var ofUsage = kind is StaffChangeKinds.Disable or StaffChangeKinds.Reactivate;
            var ofSetting = kind == StaffChangeKinds.PermissionSetting;
            RequirePresence(row, "staffId", ofRoles || ofUsage);
            var target = row.NullableId<StaffId>("staffId");
            StaffFacts? targetFacts = null;
            if (target is { } t && !staff.TryGetValue(t, out targetFacts))
            {
                throw row.Violation("staffId", "reference.missing");
            }

            var baseRoles = RolesOf(row, "baseRoles", ofRoles || ofUsage);
            var baseRolesRevision = RevisionOf(row, "baseRolesRevision", ofRoles || ofUsage);
            var baseUsageRevision = RevisionOf(row, "baseUsageRevision", ofUsage);
            if (targetFacts is not null && baseRolesRevision > targetFacts.RolesRevision)
            {
                throw row.Violation("baseRolesRevision", "access.staff_change_revision_ahead");
            }

            if (targetFacts is not null && baseUsageRevision > users[targetFacts.User].Revision)
            {
                throw row.Violation("baseUsageRevision", "access.staff_change_revision_ahead");
            }

            var requestedRoles = RolesOf(row, "requestedRoles", ofRoles);
            if (requestedRoles is not null && (requestedRoles.Length == 0 || requestedRoles.ToHashSet(StringComparer.Ordinal).SetEquals(baseRoles!)))
            {
                throw row.Violation("requestedRoles", "value.invalid");
            }

            RequirePresence(row, "settingKey", ofSetting);
            RequirePresence(row, "requestedSettingValue", ofSetting);
            if (!ofSetting)
            {
                RequirePresence(row, "baseSettingValue", false); // 権限の設定の申請では、前の値がない（既定のまま）こともある
            }

            var settingKey = row.NullableText("settingKey");
            if (settingKey is not null && !RequestBody.IsStorable(settingKey))
            {
                throw row.Violation("settingKey", "value.invalid");
            }

            var requestedBy = row.Id<UserId>("requestedBy");
            if (!users.TryGetValue(requestedBy, out var requester) || !staffOfUser.TryGetValue(requestedBy, out var requesterStaff))
            {
                throw row.Violation("requestedBy", "reference.missing");
            }

            int Requester(string field, int current)
            {
                var revision = RevisionOf(row, field, true)!.Value;
                return revision <= current ? revision : throw row.Violation(field, "access.staff_change_revision_ahead");
            }

            var requestedAt = row.Timestamp("requestedAt");
            var expiresAt = row.Timestamp("expiresAt");
            if (expiresAt <= requestedAt)
            {
                throw row.Violation("expiresAt", "value.invalid");
            }

            requests.Add(id, new RequestIn(row, id, kind, target, baseRoles, baseRolesRevision, baseUsageRevision, requestedRoles, settingKey,
                RevisionOf(row, "baseSettingRevision", ofSetting), SettingValueOf(row, "baseSettingValue"), SettingValueOf(row, "requestedSettingValue"),
                RevisionOf(row, "basePolicyRevision", kind == StaffChangeKinds.SelfApproval), ReasonOf(row),
                Requester("requesterUsageRevision", requester.Revision), Requester("requesterRolesRevision", requesterStaff.RolesRevision),
                Requester("requesterCredentialRevision", requester.CredentialRevision), requestedBy, requestedAt, expiresAt));
        }

        return requests;
    }

    /// <summary>決定の行を読む。1つの申請に1つ。承認の種類と、申請者・決定した人が同じか別かの組は、DB の CHECK と同じ。</summary>
    private static Dictionary<Guid, DecisionIn> ParseDecisions(IPortableReader reader, IReadOnlyDictionary<UserId, UsageIn> users, Dictionary<Guid, RequestIn> requests)
    {
        var decisions = new Dictionary<Guid, DecisionIn>();
        foreach (var row in reader.Rows(ChangeDecision))
        {
            var id = row.Uuid("changeRequestId");
            if (decisions.ContainsKey(id))
            {
                throw row.Violation("changeRequestId", "value.duplicate");
            }

            if (!requests.TryGetValue(id, out var request))
            {
                throw row.Violation("changeRequestId", "reference.missing");
            }

            var outcome = row.Text("outcome");
            if (!StaffChangeOutcomes.IsKnown(outcome))
            {
                throw row.Violation("outcome", "value.invalid");
            }

            var requestedBy = row.Id<UserId>("requestedBy");
            if (requestedBy != request.RequestedBy)
            {
                throw row.Violation("requestedBy", "access.staff_change_decision_mismatch");
            }

            var decidedBy = row.Id<UserId>("decidedBy");
            if (!users.ContainsKey(decidedBy))
            {
                throw row.Violation("decidedBy", "reference.missing");
            }

            var approval = row.NullableText("approvalKind");
            var own = decidedBy == requestedBy;
            var fits = (outcome, approval) switch
            {
                (StaffChangeOutcomes.Approved, ApprovalKinds.OtherAdmin) => !own,
                (StaffChangeOutcomes.Approved, ApprovalKinds.Self) => own,
                (StaffChangeOutcomes.Withdrawn, null) => own,
                (StaffChangeOutcomes.Rejected, null) => true,
                _ => false,
            };
            if (!fits)
            {
                throw row.Violation("approvalKind", "access.staff_change_decision_mismatch");
            }

            if (row.IsNull("reason") == (outcome == StaffChangeOutcomes.Rejected))
            {
                throw row.Violation("reason", "access.staff_change_decision_mismatch");
            }

            decisions.Add(id, new DecisionIn(row, id, outcome, requestedBy, decidedBy, row.Timestamp("decidedAt"), approval, row.IsNull("reason") ? null : ReasonOf(row)));
        }

        return decisions;
    }

    /// <summary>
    /// 承認を持つ履歴の1行が、承認された申請とその決定にちょうど合うか（申請者・承認した人・承認の種類・申請の種類。対象と中身は <paramref name="fits"/>）。
    /// 合えば、その申請を <paramref name="used"/> に入れる。1つの申請は1回だけ適用される。
    /// </summary>
    private static void RequireApproved(PortableRow row, ApprovalIn approval, UserId? changedBy, Dictionary<Guid, RequestIn> requests, Dictionary<Guid, DecisionIn> decisions, HashSet<Guid> used, Func<RequestIn, bool> fits)
    {
        if (approval.Request is not { } id)
        {
            return;
        }

        if (!requests.TryGetValue(id, out var request))
        {
            throw row.Violation("changeRequestId", "reference.missing");
        }

        if (!used.Add(id))
        {
            throw row.Violation("changeRequestId", "value.duplicate");
        }

        if (!decisions.TryGetValue(id, out var decision) || decision.Outcome != StaffChangeOutcomes.Approved || !fits(request))
        {
            throw row.Violation("changeRequestId", "access.staff_change_history_mismatch");
        }

        if (changedBy != request.RequestedBy)
        {
            throw row.Violation("changedBy", "access.staff_change_history_mismatch");
        }

        if (approval.ApprovedBy != decision.DecidedBy || approval.Kind != decision.ApprovalKind)
        {
            throw row.Violation("approvedBy", "access.staff_change_history_mismatch");
        }
    }

    /// <summary>
    /// 承認された申請（職種・無効化・戻し）に、適用した履歴が1つずつあるか。兼務と権限の設定は、適用の履歴（approval_policy_change・permission_setting_change）が
    /// 書き出しの範囲の外なので照らさない（14節）。
    /// </summary>
    private static void RequireHistories(Dictionary<Guid, RequestIn> requests, Dictionary<Guid, DecisionIn> decisions, HashSet<Guid> used)
    {
        foreach (var decision in decisions.Values)
        {
            if (decision.Outcome == StaffChangeOutcomes.Approved && !used.Contains(decision.Request)
                && requests[decision.Request].Kind is (StaffChangeKinds.Roles or StaffChangeKinds.Disable or StaffChangeKinds.Reactivate))
            {
                throw decision.Row.Violation("changeRequestId", "access.staff_change_history_mismatch");
            }
        }
    }

    /// <summary>職種の変更の行の承認を読む。足す前の形の版では、すべて「仕組みより前」。</summary>
    private static ApprovalIn RoleApprovalOf(PortableRow row, bool hasApprovals, UserId changedBy)
    {
        if (!hasApprovals)
        {
            return new ApprovalIn(ApprovalKinds.BeforeApproval, null, null);
        }

        var approval = new ApprovalIn(row.Text("approvalKind"), row.NullableUuid("changeRequestId"), row.NullableId<UserId>("approvedBy"));
        var fits = approval.Kind == ApprovalKinds.BeforeApproval ? approval is { Request: null, ApprovedBy: null } : IsApproved(approval, changedBy);
        return fits ? approval : throw row.Violation("approvalKind", "access.role_change_approval_unknown");
    }

    /// <summary>承認つきの行の形（申請と承認者があり、自分の承認か別の人の承認かが種類と合う）。DB の CHECK と同じ。</summary>
    private static bool IsApproved(ApprovalIn approval, UserId? changedBy) => approval is { Request: not null, ApprovedBy: not null } && changedBy is not null && approval.Kind switch
    {
        ApprovalKinds.OtherAdmin => approval.ApprovedBy != changedBy,
        ApprovalKinds.Self => approval.ApprovedBy == changedBy,
        _ => false,
    };

    private static bool SameRoles(string[] left, string[]? right) => right is not null && left.ToHashSet(StringComparer.Ordinal).SetEquals(right);
}
