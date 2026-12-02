using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 監査ログのエンドポイント（#86）の分離の事例（設計メモ 7.4節）。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// どれも医療機関を入力に取らず、いまの医療機関（Cookie の所属）の記録だけを読む。要求に tenantId を付けても広がらない。
// 分離そのものの確かめ（Aの管理者に、同じ患者ID・利用者IDのBの記録が出ない。tenantId を付けても広がらない。抽出の設定がBに効かない）は、
// Audit/AuditSearchTests の Nfr015_1_* と Nfr019_2_Screening_conditions_do_not_reach_another_tenants_records が実際に要求を送って確かめる。

internal sealed class SearchAuditCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/audit";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/admin/audit?patientId={b.ResourceIds.Values.First()}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ExportAuditCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/audit/export";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/admin/audit/export?patientId={b.ResourceIds.Values.First()}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ScreeningAuditCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/audit/screening";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/admin/audit/screening?rule=reset_and_enrol", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class VerifyAuditCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/audit/verify";

    // いまの医療機関の連鎖だけを検証する。対象を指定する入力は連鎖の種類だけ。
    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/admin/audit/verify", new { kind = "audit" }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}
