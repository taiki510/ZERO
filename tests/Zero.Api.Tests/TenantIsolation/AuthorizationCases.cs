using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 職員の職種と権限の設定のエンドポイント（#85）の分離の事例（設計メモ 7.4節）。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（Bの管理者がAの職員を指しても、存在しない職員と同じ 404 で、Aの職種は変わらない）は、
// Authorization/LeastPrivilegeAndIsolationTests の REQ703_1_* が実際に要求を送って確かめる。
// 設定は医療機関を入力に取らず、いまの医療機関（Cookie の所属）の値だけを読み書きする（tenant-settings.md 3.3）。

internal static class AuthorizationCaseData
{
    /// <summary>どの医療機関にもいない職員ID。</summary>
    public const string NonexistentStaffId = "d0000000-0000-4000-8000-0000000000d0";

    private static readonly string[] Physician = ["physician"];

    private static readonly string[] Nurse = ["nurse"];

    public static object RolesBody => new { roles = Physician, reason = "分離の試験", rolesRevision = 0 };

    /// <summary>職員の利用停止（#84）。版番号は、まだ何も変えていない職員の 0。</summary>
    public static object UsageBody => new { status = "suspended", reason = "分離の試験", usageRevision = 0 };

    /// <summary>職員の登録（#84 の実装C）。</summary>
    public static object RegisterBody => new { userId = "bunri.kakuu", displayName = "分離 架空", roles = Nurse, reason = "分離の試験", requestId = Guid.NewGuid() };

    public static object RejectBody => new { reason = "分離の試験" };

    public static object PolicyBody => new { selfApproval = true, revision = 0, reason = "分離の試験" };

    public static object SettingBody => new { value = Nurse, useDefault = false, expectedRevision = 0, reason = "分離の試験" };
}

internal sealed class ChangeStaffRolesCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/admin/staff/{staffId}/roles";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/staff/{b.ResourceIds["staffId"]}/roles", AuthorizationCaseData.RolesBody, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/staff/{AuthorizationCaseData.NonexistentStaffId}/roles", AuthorizationCaseData.RolesBody, ct);
}

internal sealed class StaffRoleHistoryCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/staff/{staffId}/roles/history";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/admin/staff/{b.ResourceIds["staffId"]}/roles/history", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/admin/staff/{AuthorizationCaseData.NonexistentStaffId}/roles/history", ct);
}

/// <summary>利用状態の変更（#84）。別の医療機関に実在する職員のIDを渡す。止まらないことは Access/Issue84UsageTransitionTests の SA9_* が確かめる。</summary>
internal sealed class ChangeStaffUsageCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/staff/{staffId}/usage";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/admin/staff/{b.ResourceIds["staffId"]}/usage", AuthorizationCaseData.UsageBody, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/admin/staff/{AuthorizationCaseData.NonexistentStaffId}/usage", AuthorizationCaseData.UsageBody, ct);
}

/// <summary>
/// 職員の登録（#84 の実装C）。いまの医療機関にだけ作る。本文に職員や医療機関を指す入力はない（<c>requestId</c> と利用者IDは、別の医療機関で使われていても見えず、
/// 登録を妨げない。Access/Issue84RegistrationTests の SA9_a_login_id_and_a_request_id_used_in_another_clinic_* が実際に送って確かめる）。
/// </summary>
internal sealed class RegisterStaffCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/staff";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/admin/staff", AuthorizationCaseData.RegisterBody, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class StaffUsageHistoryCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/staff/{staffId}/usage/history";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/admin/staff/{b.ResourceIds["staffId"]}/usage/history", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/admin/staff/{AuthorizationCaseData.NonexistentStaffId}/usage/history", ct);
}

/// <summary>
/// 権限の変更の申請（#84）。別の医療機関に実在する申請のID（<c>changeId</c>）を渡す。別の医療機関の管理者が、申請を見る・承認する・却下する・取り下げることができないことは、
/// Access/Issue84ApprovalRequestTests・Issue84ApprovalDatabaseTests が実際に送って確かめる。
/// </summary>
internal abstract class StaffChangeCase(string method, string suffix, object? body) : ITenantIsolationCase
{
    public string Method => method;

    public string RoutePattern => "/api/admin/staff-changes/{changeId}" + suffix;

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) => SendAsync(clientOfA, b.ResourceIds["changeId"].ToString(), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => SendAsync(clientOfA, AuthorizationCaseData.NonexistentStaffId, ct);

    private Task<HttpResponseMessage> SendAsync(HttpClient client, string id, CancellationToken ct) =>
        method == "GET" ? client.GetAsync($"/api/admin/staff-changes/{id}{suffix}", ct) : client.PostAsJsonAsync($"/api/admin/staff-changes/{id}{suffix}", body, ct);
}

internal sealed class ReadStaffChangeCase() : StaffChangeCase("GET", "", null);

internal sealed class ApproveStaffChangeCase() : StaffChangeCase("POST", "/approve", null);

internal sealed class RejectStaffChangeCase() : StaffChangeCase("POST", "/reject", AuthorizationCaseData.RejectBody);

internal sealed class WithdrawStaffChangeCase() : StaffChangeCase("POST", "/withdraw", null);

internal sealed class ListStaffChangesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/staff-changes/";

    // いまの医療機関の申請だけを返す。対象を指定する入力はない。
    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) => clientOfA.GetAsync("/api/admin/staff-changes", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ReadApprovalPolicyCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/approval-policy";

    // いまの医療機関の値だけを返す。対象を指定する入力はない。
    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) => clientOfA.GetAsync("/api/admin/approval-policy", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ChangeApprovalPolicyCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/admin/approval-policy";

    // いまの医療機関の値だけを変える。対象を指定する入力はない。
    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync("/api/admin/approval-policy", AuthorizationCaseData.PolicyBody, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

/// <summary>
/// 一覧・CSV・知らせの読み（#84 の実装E）。いまの医療機関のものだけを返し、対象を指定する入力はない。別の医療機関の職員・知らせが出ないことは、
/// Access/Issue84StaffListTests・Issue84StaffExportTests・Issue84NoticeTests が、2つの医療機関に行を置いて実際に読んで確かめる。
/// </summary>
internal abstract class OwnTenantReadCase(string pattern) : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => pattern;

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) => clientOfA.GetAsync(pattern.TrimEnd('/'), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ListStaffCase() : OwnTenantReadCase("/api/admin/staff");

internal sealed class ExportStaffCase() : OwnTenantReadCase("/api/admin/staff/export");

internal sealed class ListPrivilegesCase() : OwnTenantReadCase("/api/admin/privileges");

internal sealed class ExportPrivilegesCase() : OwnTenantReadCase("/api/admin/privileges/export");

internal sealed class ListUserNoticesCase() : OwnTenantReadCase("/api/auth/notices/");

internal sealed class CountUserNoticesCase() : OwnTenantReadCase("/api/auth/notices/count");

/// <summary>知らせを確かめる（#84 の実装E）。別の医療機関に実在する行（利用状態の変更の行）の番号を渡す。存在しない番号と同じ 404 で、1つも残らない。</summary>
internal sealed class AcknowledgeUserNoticeCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/auth/notices/ack";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) => SendAsync(clientOfA, b.ResourceIds["usageChangeId"].ToString(), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => SendAsync(clientOfA, AuthorizationCaseData.NonexistentStaffId, ct);

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string id, CancellationToken ct) =>
        client.PostAsJsonAsync("/api/auth/notices/ack", new { items = new[] { new { kind = "user_usage_change", id } } }, ct);
}

internal sealed class ListPermissionSettingsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/settings";

    // いまの医療機関の設定だけを返す。対象を指定する入力はない。
    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/settings", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class PutPermissionSettingCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/settings/{key}";

    // キーは定義の名前で、医療機関ごとの資源のIDではない。いまの医療機関の値だけを変える。
    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync("/api/settings/staff.patient_registration_roles", AuthorizationCaseData.SettingBody, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

/// <summary>安全設定の差の一覧（#84 の実装F）。いまの医療機関の設定・職員・監査の記録だけから作る。対象を指定する入力はない。</summary>
internal sealed class SecurityReviewDiffCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/settings/security-review/diff";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/settings/security-review/diff", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

/// <summary>安全設定の差を確かめた記録（#84 の実装F）。写しのハッシュは資源のIDではなく、いまの医療機関の値から作り直した写しと比べるだけ（違えば 409）。</summary>
internal sealed class ConfirmSecurityReviewCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/settings/security-review";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/settings/security-review", new { snapshotHash = new string('0', 64) }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}
