using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

// 申請と承認（#84 の実装B。docs/specs/staff-administration.md 21節の B の行、ADR-0065）の受入テストの共通部分。
// 実装より先に、実装者とは別に書いている（qa）。HTTP の API と DB の表（設計メモ 5節の名前）と運用者のコマンドだけを通して確かめ、まだない型は使わない。
//
// 設計メモに名前がなく、ここで置いた推測（違っていたら、実装のPRで名前だけを合わせる。確かめる中身は変えない）：
//   (1) 202 の本文は { change: { id, … }, approversAvailable }。1件の応答も、申請の番号は id、導いた状態は status、種類は kind
//   (2) 申請の一覧は { changes: [...] }（利用状態の履歴と同じ形）。絞り込みは ?status=pending
//   (3) 取り下げの本文は空。却下の本文は { reason }
//   (4) approval_policy_change の列：self_approval_before・self_approval_after・revision（ほかは user_usage_change と同じ名前）
//   (5) 409 の符号は、状態の名前そのまま（expired・stale・requester_changed）
// 人（対象・申請者・決めた人）を表す項目の名前は決めつけず、同じ1つの項目の中に利用者IDと氏名がそろって出ることを見る。
// 架空のデータだけを使う。

/// <summary>申請（access.staff_change_request）の1行のうち、試験が見る列。</summary>
public sealed record ChangeRequestRow(
    Guid Id, string Kind, Guid? StaffId, string? BaseRoles, int? BaseRolesRevision, int? BaseUsageRevision, string? RequestedRoles, int? BasePolicyRevision,
    string Reason, Guid RequestedBy, DateTime RequestedAt, DateTime ExpiresAt, int RequesterUsage, int RequesterRoles, int RequesterCredential);

/// <summary>決定（access.staff_change_decision）の1行。</summary>
public sealed record DecisionRow(Guid RequestId, string Outcome, Guid RequestedBy, Guid DecidedBy, string? ApprovalKind, string? Reason);

/// <summary>職種の変更の履歴（access.staff_role_change）の1行。</summary>
public sealed record RoleHistoryRow(Guid ChangedBy, Guid? ApprovedBy, string ApprovalKind, Guid? ChangeRequestId, string Before, string After, string Reason, DateTime ChangedAt);

/// <summary>申請と承認の API と DB の読み書き。</summary>
public static class StaffApproval
{
    public const string ChangesPath = "/api/admin/staff-changes";
    public const string PolicyPath = "/api/admin/approval-policy";
    public const string Reason = "配置換えのため（試験）";

    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";
    public const string Expired = "expired";
    public const string Stale = "stale";
    public const string RequesterChanged = "requester_changed";

    /// <summary>申請の期限（設計メモ 4.3 の定数）。</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string DetailPath(Guid id) => $"{ChangesPath}/{id}";

    public static Task<HttpResponseMessage> ApproveAsync(Browser admin, Guid id) => admin.PostAsync($"{ChangesPath}/{id}/approve");

    public static Task<HttpResponseMessage> RejectAsync(Browser admin, Guid id, string reason = "本人に確かめてから（試験）") =>
        admin.PostAsync($"{ChangesPath}/{id}/reject", new { reason });

    public static Task<HttpResponseMessage> WithdrawAsync(Browser admin, Guid id) => admin.PostAsync($"{ChangesPath}/{id}/withdraw");

    public static Task<HttpResponseMessage> PutRolesAsync(Browser admin, Guid staffId, int rolesRevision, string reason, params Role[] roles) =>
        admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(staffId), new { roles = roles.Select(RoleNames.Of).ToArray(), reason, rolesRevision });

    public static Task<HttpResponseMessage> PutPolicyAsync(Browser admin, bool selfApproval, int revision, string reason = "管理者の体制が変わったため（試験）") =>
        admin.SendAsync(HttpMethod.Put, PolicyPath, new { selfApproval, reason, revision });

    // ---- 応答の読み取り ----

    /// <summary>承認待ちの 202 から、申請の番号を取り出す。</summary>
    public static async Task<Guid> AcceptedIdAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, $"承認待ちの 202 のはずが {(int)response.StatusCode}：{text}");
        return Guid.Parse((string)JsonNode.Parse(text)!["change"]!["id"]!);
    }

    public static async Task<JsonObject> DetailAsync(Browser admin, Guid id)
    {
        using var response = await admin.GetAsync(DetailPath(id));
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"申請の1件が {(int)response.StatusCode}：{text}");
        return JsonNode.Parse(text)!.AsObject();
    }

    public static async Task<string> StatusAsync(Browser admin, Guid id) => (string)(await DetailAsync(admin, id))["status"]!;

    public static async Task<IReadOnlyList<JsonObject>> ListAsync(Browser admin, string? status = null)
    {
        using var response = await admin.GetAsync(ChangesPath + (status is null ? "" : $"?status={status}"));
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"申請の一覧が {(int)response.StatusCode}：{text}");
        return [.. JsonNode.Parse(text)!["changes"]!.AsArray().Select(c => c!.AsObject())];
    }

    public static Guid IdOf(JsonObject change) => Guid.Parse((string)change["id"]!);

    /// <summary>
    /// 応答の中の1つの項目に、この人の利用者IDと氏名（とそのほかの値）がそろって出ているか。人を取り違えて組にした応答（対象の氏名と申請者の利用者ID など）は通さない。
    /// </summary>
    public static bool ShowsPerson(JsonNode? node, TestUser user, params string[] others)
    {
        switch (node)
        {
            case JsonArray array:
                return array.Any(n => ShowsPerson(n, user, others));
            case JsonObject item:
                // その項目のすぐ下の値だけを見る（配列の中の文字は、職種の並びとして数える）
                var values = item.Select(p => p.Value).SelectMany(v => v is JsonArray list ? list : (IEnumerable<JsonNode?>)[v])
                    .Where(v => v is JsonValue && v.GetValueKind() == System.Text.Json.JsonValueKind.String).Select(v => (string)v!).ToHashSet(StringComparer.Ordinal);
                return (values.Contains(user.UserId) && values.Contains(user.DisplayName) && others.All(values.Contains)) || item.Any(p => ShowsPerson(p.Value, user, others));
            default:
                return false;
        }
    }

    // ---- DB の読み出し（管理用の接続。行単位のセキュリティを越える） ----

    /// <summary>今の職種（名前の順）と版番号。</summary>
    public static async Task<(string Roles, int Revision)> RolesAsync(ZeroApiFactory root, Guid staffId)
    {
        var text = (string)(await StaffUsage.ScalarAsync(root,
            "SELECT array_to_string(ARRAY(SELECT r FROM unnest(roles) r ORDER BY r COLLATE \"C\"), ',') || '/' || roles_revision FROM access.staff WHERE id = @s", ("s", staffId)))!;
        var parts = text.Split('/');
        return (parts[0], int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
    }

    public static async Task<IReadOnlyList<RoleHistoryRow>> RoleHistoryAsync(ZeroApiFactory root, Guid staffId) => await ReadAsync(root,
        """
        SELECT changed_by, approved_by, approval_kind, change_request_id,
               array_to_string(ARRAY(SELECT r FROM unnest(roles_before) r ORDER BY r COLLATE "C"), ','),
               array_to_string(ARRAY(SELECT r FROM unnest(roles_after) r ORDER BY r COLLATE "C"), ','), reason, changed_at
        FROM access.staff_role_change WHERE staff_id = @k ORDER BY id
        """,
        staffId,
        r => new RoleHistoryRow(r.GetGuid(0), Id(r, 1), r.GetString(2), Id(r, 3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetDateTime(7)));

    public static async Task<IReadOnlyList<ChangeRequestRow>> RequestsAsync(ZeroApiFactory root, Guid tenant) => await ReadAsync(root,
        """
        SELECT id, kind, staff_id, array_to_string(ARRAY(SELECT r FROM unnest(base_roles) r ORDER BY r COLLATE "C"), ','), base_roles_revision, base_usage_revision,
               array_to_string(ARRAY(SELECT r FROM unnest(requested_roles) r ORDER BY r COLLATE "C"), ','), base_policy_revision, reason, requested_by, requested_at, expires_at,
               requester_usage_revision, requester_roles_revision, requester_credential_revision
        FROM access.staff_change_request WHERE tenant_id = @k ORDER BY requested_at, id
        """,
        tenant,
        r => new ChangeRequestRow(
            r.GetGuid(0), r.GetString(1), Id(r, 2), Text(r, 3), Number(r, 4), Number(r, 5), Text(r, 6), Number(r, 7), r.GetString(8), r.GetGuid(9),
            r.GetDateTime(10), r.GetDateTime(11), r.GetInt32(12), r.GetInt32(13), r.GetInt32(14)));

    public static async Task<IReadOnlyList<DecisionRow>> DecisionsAsync(ZeroApiFactory root, Guid tenant) => await ReadAsync(root,
        "SELECT change_request_id, outcome, requested_by, decided_by, approval_kind, reason FROM access.staff_change_decision WHERE tenant_id = @k ORDER BY decided_at, change_request_id",
        tenant,
        r => new DecisionRow(r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetGuid(3), Text(r, 4), Text(r, 5)));

    /// <summary>兼務の今の値と版番号。行がなければ false・版0（5.6）。</summary>
    public static async Task<(bool SelfApproval, int Revision)> PolicyAsync(ZeroApiFactory root, Guid tenant)
    {
        var rows = await ReadAsync(root, "SELECT self_approval, revision FROM access.approval_policy WHERE tenant_id = @k", tenant, r => (r.GetBoolean(0), r.GetInt32(1)));
        return rows.Count == 0 ? (false, 0) : Assert.Single(rows);
    }

    public static async Task<IReadOnlyList<string>> PolicyChangesAsync(ZeroApiFactory root, Guid tenant) => await ReadAsync(root,
        """
        SELECT concat_ws('|', self_approval_before::text, self_approval_after::text, revision, actor_kind, coalesce(a.login_id, '-'), coalesce(b.login_id, '-'), approval_kind)
        FROM access.approval_policy_change c
        LEFT JOIN access.user_account a ON a.tenant_id = c.tenant_id AND a.id = c.changed_by
        LEFT JOIN access.user_account b ON b.tenant_id = c.tenant_id AND b.id = c.approved_by
        WHERE c.tenant_id = @k ORDER BY c.revision
        """,
        tenant, r => r.GetString(0));

    /// <summary>
    /// 兼務を、運用者が許した状態にする（コマンドの試験のほかの準備）。値と履歴の行が合う形で書く。
    /// コマンドを使わないのは、「ほかに管理者がいるのに兼務が true」の医療機関（後から2人目が増えた形。4.4）も作るため。
    /// </summary>
    public static async Task AllowSelfApprovalInDbAsync(ZeroApiFactory root, Guid tenant)
    {
        await using var connection = await StaffUsage.OpenAdminAsync(root);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO access.approval_policy (tenant_id, self_approval, revision) VALUES (@t, true, 1);
            INSERT INTO access.approval_policy_change
                (id, tenant_id, self_approval_before, self_approval_after, revision, actor_kind, changed_by, change_request_id, approved_by, approval_kind, reason, changed_at)
            VALUES (gen_random_uuid(), @t, false, true, 1, 'operator', NULL, NULL, NULL, 'operator', '管理者が1人のため（試験の準備）', now());
            """, connection, transaction);
        command.Parameters.AddWithValue("t", tenant);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private static Guid? Id(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);

    private static string? Text(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static int? Number(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt32(i);

    private static async Task<IReadOnlyList<T>> ReadAsync<T>(ZeroApiFactory root, string sql, Guid key, Func<NpgsqlDataReader, T> read)
    {
        await using var connection = await StaffUsage.OpenAdminAsync(root);
#pragma warning disable CA2100 // 呼び出し元は、このファイルの定数の SQL だけ
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("k", key);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(Ct)) rows.Add(read(reader));
        return rows;
    }
}

/// <summary>申請と承認の試験の土台。兼務は既定（許さない）のまま、管理者A・Bと職員がいる架空の医療機関を作る。</summary>
public abstract class Issue84ApprovalTestBase : Issue84UsageTestBase
{
    /// <summary>承認・却下の操作（6.1）。拒否の記録に残る符号。</summary>
    protected const string ApproveOperation = "staff.approve";

    protected const string RolesOperation = "staff.roles.update";

    protected static readonly Guid Missing = Guid.Parse("d0000000-0000-4000-8000-0000000000d0");

    protected sealed record Admins(TestTenant Tenant, Browser A, TestStaff AStaff, Browser B, TestStaff BStaff);

    /// <summary>使える管理者が2人（A・B）。兼務は許していない。</summary>
    protected async Task<Admins> TwoAdminsAsync(string code = "kakuu-84", string name = "架空八四医院")
    {
        var (tenant, a, aStaff) = await OneAdminAsync(code, name);
        var (b, bStaff) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        return new Admins(tenant, a, aStaff, b, bStaff);
    }

    /// <summary>
    /// 管理者のパスワードを再設定し、仮のパスワードの期限（24時間）が切れるまで進める。その人は「使える管理者」でなくなるが、「数える管理者」のまま（HZ-804 の決定）。
    /// 時計を進めるとほかの人のセッションも切れるので、<paramref name="loginAgain"/> が入り直す。
    /// </summary>
    protected async Task<Browser> ExpireTemporaryPasswordAsync(Browser resetBy, TestStaff target, TestStaff loginAgain)
    {
        using (var reset = await ResetAsync(resetBy, target)) Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Clock.Advance(TimeSpan.FromHours(25));
        return await LoginAgainOkAsync(loginAgain.User);
    }

    protected Task<TestStaff> NurseAsync(TestTenant tenant, int number = 1) =>
        CreateStaffAsync(tenant, $"test-nurse-{number:00}", $"架空 看護{number}", Role.Nurse);

    protected Task<(string Roles, int Revision)> RolesOfAsync(TestStaff staff) => StaffApproval.RolesAsync(Root, staff.StaffId);

    protected Task<Guid> UserIdOf(TestStaff staff) => StaffUsage.UserIdAsync(Root, staff.StaffId);

    protected Task<IReadOnlyList<ChangeRequestRow>> RequestsAsync(TestTenant tenant) => StaffApproval.RequestsAsync(Root, tenant.Id);

    protected Task<IReadOnlyList<DecisionRow>> DecisionsAsync(TestTenant tenant) => StaffApproval.DecisionsAsync(Root, tenant.Id);

    protected Task<IReadOnlyList<RoleHistoryRow>> RoleHistoryAsync(TestStaff staff) => StaffApproval.RoleHistoryAsync(Root, staff.StaffId);

    protected Task AllowSelfApprovalAsync(TestTenant tenant) => StaffApproval.AllowSelfApprovalInDbAsync(Root, tenant.Id);

    /// <summary>職種の変更を、今の版番号で頼む。</summary>
    protected async Task<HttpResponseMessage> PutRolesNowAsync(Browser admin, TestStaff target, params Role[] roles) =>
        await StaffApproval.PutRolesAsync(admin, target.StaffId, (await RolesOfAsync(target)).Revision, StaffApproval.Reason, roles);

    /// <summary>職種の変更を申請し、202 で、職種がまだ変わっていないことまで確かめる。</summary>
    protected async Task<Guid> RequestRolesAsync(Browser admin, TestStaff target, params Role[] roles)
    {
        var before = await RolesOfAsync(target);
        using var response = await PutRolesNowAsync(admin, target, roles);
        var id = await StaffApproval.AcceptedIdAsync(response);
        Assert.Equal(before, await RolesOfAsync(target));
        return id;
    }

    /// <summary>利用状態の変更（無効化・無効からの戻し）を申請し、202 で、状態がまだ変わっていないことまで確かめる。</summary>
    protected async Task<Guid> RequestUsageAsync(Browser admin, TestStaff target, string status)
    {
        var before = await StateAsync(target);
        using var response = await StaffUsage.SendAsync(admin, target.StaffId, status, before.Revision, StaffApproval.Reason);
        var id = await StaffApproval.AcceptedIdAsync(response);
        Assert.Equal(before, await StateAsync(target));
        return id;
    }

    protected async Task<Guid> RequestSelfApprovalAsync(TestTenant tenant, Browser admin)
    {
        var before = await StaffApproval.PolicyAsync(Root, tenant.Id);
        using var response = await StaffApproval.PutPolicyAsync(admin, true, before.Revision);
        var id = await StaffApproval.AcceptedIdAsync(response);
        Assert.Equal(before, await StaffApproval.PolicyAsync(Root, tenant.Id));
        return id;
    }

    protected static async Task ApproveOkAsync(Browser admin, Guid id)
    {
        using var response = await StaffApproval.ApproveAsync(admin, id);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"承認が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>承認を断られ、決定の行ができないことを確かめる。</summary>
    protected async Task AssertApprovalRefusedAsync(TestTenant tenant, Browser admin, Guid id, string code)
    {
        using (var response = await StaffApproval.ApproveAsync(admin, id)) await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, code);
        Assert.DoesNotContain(await DecisionsAsync(tenant), d => d.RequestId == id);
    }

    /// <summary>兼務・申請・決定・履歴の行の数（断られた操作で何も増えないことの確かめ用）。</summary>
    protected async Task<string> RowCountsAsync(TestTenant tenant) =>
        (string)(await StaffUsage.ScalarAsync(Root,
            """
            SELECT concat_ws('/', (SELECT count(*) FROM access.staff_change_request WHERE tenant_id = @t), (SELECT count(*) FROM access.staff_change_decision WHERE tenant_id = @t),
                             (SELECT count(*) FROM access.staff_role_change WHERE tenant_id = @t), (SELECT count(*) FROM access.user_usage_change WHERE tenant_id = @t),
                             (SELECT count(*) FROM access.approval_policy_change WHERE tenant_id = @t))
            """, ("t", tenant.Id)))!;
}
