using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 認証のモジュール（#83）のエンドポイントの分離の事例（設計メモ 7.4節）。
// 認証の入口（セッションの確認・ログイン・ログアウト）は認証なしで応答してよい一覧（ApiIsolationHarnessTests.AnonymousAllowed）にある。
// 利用者IDを取るエンドポイントでは、Bの利用者の利用者ID（Access の「Bのデータを作る」処理が作る架空の利用者）を指す。
// ここの事例は、ApiIsolationHarnessTests がエンドポイントの一覧と照らして、事例の書き漏れを見つけるためのもの（要求は送らない。設計メモ 7.4節、#350）。
// 分離そのものの確かめ（Aの管理者がBの利用者を指しても存在しない場合と同じ応答で、Bの利用者のパスワード・鍵・セッションは変わらない）は、
// Auth/AuthTenantAndPoolTests の REQ703_2_* が、管理者の再設定・2つ目の要素の登録・解除のそれぞれについて実際に要求を送って確かめる。

internal static class AccessCaseData
{
    /// <summary>医療機関Bにだけいる架空の利用者の利用者ID。</summary>
    public const string OtherTenantLoginId = "kakuu-b-user-01";

    /// <summary>どの医療機関にもいない利用者ID。</summary>
    public const string NonexistentLoginId = "kakuu-nobody-99";

    /// <summary>架空の誤ったパスワードと新しいパスワード（名前は秘密情報の検査に値として読まれない短いもの）。</summary>
    public const string Wrong = "Kakuu-Pass-wrong9";

    public const string NewOne = "Kakuu-Pass-new2027";
}

internal sealed class LockCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/auth/lock";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/auth/lock", new { }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ActivityCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/auth/activity";

    // 自分のセッションの無操作の時刻を進めるだけ。対象を指定する入力はない。
    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/auth/activity", new { }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ChangePasswordCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/auth/password";

    // 本人のパスワードだけを変える。対象を指定する入力はない。
    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct)
    {
        var (w, n) = (AccessCaseData.Wrong, AccessCaseData.NewOne);
        return clientOfA.PostAsJsonAsync("/api/auth/password", new { currentPassword = w, newPassword = n }, ct);
    }

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class EnrolSecondFactorCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/auth/second-factor/{userId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/auth/second-factor/{AccessCaseData.OtherTenantLoginId}", Auth.AuthApi.EnrollSecondFactorBody, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/auth/second-factor/{AccessCaseData.NonexistentLoginId}", Auth.AuthApi.EnrollSecondFactorBody, ct);
}

internal sealed class RemoveSecondFactorCase : ITenantIsolationCase
{
    public string Method => "DELETE";

    public string RoutePattern => "/api/auth/second-factor/{userId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.DeleteAsync($"/api/auth/second-factor/{AccessCaseData.OtherTenantLoginId}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.DeleteAsync($"/api/auth/second-factor/{AccessCaseData.NonexistentLoginId}", ct);
}

internal sealed class AdminPasswordResetCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/users/{userId}/password-reset";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/admin/users/{AccessCaseData.OtherTenantLoginId}/password-reset", new { identityVerificationMethod = "窓口で確認" }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/admin/users/{AccessCaseData.NonexistentLoginId}/password-reset", new { identityVerificationMethod = "窓口で確認" }, ct);
}

/// <summary>管理者のロック解除（#146、authentication.md 12.6節）。別の医療機関の利用者は、存在しない利用者と同じ 404。</summary>
internal sealed class AdminUnlockCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/users/{userId}/unlock";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/admin/users/{AccessCaseData.OtherTenantLoginId}/unlock", new { }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/admin/users/{AccessCaseData.NonexistentLoginId}/unlock", new { }, ct);
}
