using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

// 職員の登録と、登録した人の資格情報（#84 の実装C。docs/specs/staff-administration.md 21節の C の行）の受入テストの共通部分。
// 実装より先に、実装者とは別に書いている（qa）。HTTP の API・DB の表・運用者のコマンドだけを通して確かめ、まだない型は使わない。
// 設計メモにない細部は 21.3節に決めて書いた（登録の 201 の change は申請の1件の応答と同じ形、second_factor_change の列の名前など）。
// 架空のデータだけを使う。

/// <summary>登録された人の1行（access.user_account と access.staff）。資格情報は、あるかないかだけを読む。</summary>
public sealed record RegistrationRow(
    Guid StaffId, Guid UserId, string LoginId, string DisplayName, string Roles, int RolesRevision, string CredentialStatus, bool HasPassword, bool HasFactor,
    string UsageStatus, Guid? RegisteredBy, Guid? RegisterRequestId);

/// <summary>2つ目の要素の変更の記録（access.second_factor_change）の1行。</summary>
public sealed record SecondFactorChangeRow(Guid UserId, string Kind, Guid? ChangedBy, string? Method);

/// <summary>登録の口と DB の読み書き。</summary>
public static class StaffRegistration
{
    public const string Path = "/api/admin/staff";
    public const string Reason = "採用のため（試験）";
    public const string NotIssued = "not_issued";
    public const string Active = "active";
    public const string AwaitingReissue = "awaiting_reissue";

    /// <summary>登録・再登録・解除の種類（21.3節）。</summary>
    public const string Enrolled = "enrolled";
    public const string ReEnrolled = "re_enrolled";
    public const string Removed = "removed";

    /// <summary>本文に置き、<see cref="Raw"/> が JSON の書き方のまま置き換える目印。</summary>
    public const string RawMark = "ZZRAWZZ";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static JsonObject Body(string userId, string displayName, Guid requestId, params Role[] roles) => new()
    {
        ["userId"] = userId, ["displayName"] = displayName, ["roles"] = new JsonArray([.. roles.Select(r => (JsonNode)RoleNames.Of(r))]), ["reason"] = Reason, ["requestId"] = requestId.ToString(),
    };

    public static JsonObject With(this JsonObject body, string field, JsonNode? value)
    {
        var copy = body.DeepClone().AsObject();
        copy[field] = value;
        return copy;
    }

    public static Task<HttpResponseMessage> SendAsync(Browser admin, JsonObject body) => admin.PostAsync(Path, body);

    /// <summary>
    /// 対にならないサロゲートなど、JSON の書き手が別の文字に直してしまう値を、\u の書き方のまま送る本文。<paramref name="body"/> の <see cref="RawMark"/> を置き換える。
    /// </summary>
    public static HttpContent Raw(JsonObject body, string escaped)
    {
        var text = body.ToJsonString();
        Assert.Contains(RawMark, text, StringComparison.Ordinal);
        return new StringContent(text.Replace(RawMark, escaped, StringComparison.Ordinal), Encoding.UTF8, "application/json");
    }

    /// <summary>利用者IDの人の行。いなければ null。</summary>
    public static async Task<RegistrationRow?> FindAsync(ZeroApiFactory root, Guid tenant, string userId)
    {
        await using var connection = await StaffUsage.OpenAdminAsync(root);
        await using var command = new NpgsqlCommand(
            """
            SELECT s.id, u.id, u.login_id, u.display_name, array_to_string(ARRAY(SELECT r FROM unnest(s.roles) r ORDER BY r COLLATE "C"), ','), s.roles_revision, u.credential_status,
                   u.password_hash IS NOT NULL, u.second_factor_secret IS NOT NULL, u.usage_status, s.registered_by, s.register_request_id
            FROM access.user_account u JOIN access.staff s ON s.tenant_id = u.tenant_id AND s.user_id = u.id WHERE u.tenant_id = @t AND u.login_id = @l
            """, connection);
        command.Parameters.AddWithValue("t", tenant);
        command.Parameters.AddWithValue("l", userId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        if (!await reader.ReadAsync(Ct)) return null;
        var row = new RegistrationRow(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetInt32(5), reader.GetString(6), reader.GetBoolean(7), reader.GetBoolean(8),
            reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetGuid(10), reader.IsDBNull(11) ? null : reader.GetGuid(11));
        Assert.False(await reader.ReadAsync(Ct), "同じ利用者IDの人が2人いる");
        return row;
    }

    public static async Task<RegistrationRow> GetAsync(ZeroApiFactory root, Guid tenant, string userId)
    {
        var row = await FindAsync(root, tenant, userId);
        Assert.True(row is not null, $"{userId} が登録されていない");
        return row;
    }

    /// <summary>利用者・職員・申請・決定・職種の履歴・登録の監査の行の数。断られた登録で何も残らないことの確かめ用。</summary>
    public static async Task<string> CountsAsync(ZeroApiFactory root, Guid tenant) =>
        (string)(await StaffUsage.ScalarAsync(root,
            """
            SELECT concat_ws('/', (SELECT count(*) FROM access.user_account WHERE tenant_id = @t), (SELECT count(*) FROM access.staff WHERE tenant_id = @t),
                             (SELECT count(*) FROM access.staff_change_request WHERE tenant_id = @t), (SELECT count(*) FROM access.staff_change_decision WHERE tenant_id = @t),
                             (SELECT count(*) FROM access.staff_role_change WHERE tenant_id = @t), (SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action IN ('staff.registered', 'staff.change_requested')))
            """, ("t", tenant)))!;

    public static async Task<IReadOnlyList<SecondFactorChangeRow>> SecondFactorChangesAsync(ZeroApiFactory root, Guid tenant)
    {
        await using var connection = await StaffUsage.OpenAdminAsync(root);
        await using var command = new NpgsqlCommand(
            "SELECT user_id, kind, changed_by, identity_verification_method FROM access.second_factor_change WHERE tenant_id = @t ORDER BY changed_at, id", connection);
        command.Parameters.AddWithValue("t", tenant);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<SecondFactorChangeRow>();
        while (await reader.ReadAsync(Ct))
            rows.Add(new SecondFactorChangeRow(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        return rows;
    }

    /// <summary>断られたときに見る、知らせの本文の「どの項目の誤りか」。400 で、その項目の名前が出る。</summary>
    public static async Task AssertInvalidAsync(HttpResponseMessage response, string field, string because)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{because}：400 のはずが {(int)response.StatusCode}：{text}");
        Assert.True(JsonNode.Parse(text)?["errors"]?[field] is not null, $"{because}：誤りの項目に {field} がない：{text}");
    }
}

/// <summary>登録の試験の土台。</summary>
public abstract class Issue84RegistrationTestBase : Issue84ApprovalTestBase
{
    protected const string RegisteredAction = "staff.registered";
    protected const string LoginIdTaken = "login-id-taken";
    protected const string RequestIdReused = "request-id-reused";
    protected const string NewUser = "yamada.taro";
    protected const string NewName = "試験 太郎";

    /// <summary>登録された人。職種は空、資格情報はまだない（<see cref="IssueOkAsync"/> が入れる）。</summary>
    protected sealed record Newcomer(TestStaff Staff, Guid ChangeId, Guid RequestId)
    {
        public string UserId => Staff.User.UserId;
    }

    protected Task<RegistrationRow> RowAsync(TestTenant tenant, string userId) => StaffRegistration.GetAsync(Root, tenant.Id, userId);

    protected Task<string> CountsAsync(TestTenant tenant) => StaffRegistration.CountsAsync(Root, tenant.Id);

    /// <summary>登録し、201 と、職員の番号・申請の番号が返ることを確かめる。</summary>
    protected static async Task<Newcomer> RegisterOkAsync(TestTenant tenant, Browser admin, string userId, string displayName, params Role[] roles)
    {
        var requestId = Guid.NewGuid();
        using var response = await StaffRegistration.SendAsync(admin, StaffRegistration.Body(userId, displayName, requestId, roles));
        var (staffId, change) = await ReadCreatedAsync(response);
        return new Newcomer(new TestStaff(new TestUser(tenant, userId, displayName, "", [], IsAdmin: false), staffId, []), StaffApproval.IdOf(change), requestId);
    }

    protected static async Task<(Guid StaffId, JsonObject Change)> ReadCreatedAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.Created)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"登録が {(int)status} のはずが {(int)response.StatusCode}：{text}");
        var json = JsonNode.Parse(text)!;
        return (Guid.Parse((string)json["staffId"]!), json["change"]!.AsObject());
    }

    /// <summary>仮のパスワードを出す（再設定）。</summary>
    protected static async Task<TestUser> ResetOkAsync(Browser admin, TestStaff target, TestUser credentials)
    {
        using var response = await ResetAsync(admin, target);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"再設定が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
        return credentials with { Password = (string)(await JsonOf(response))!["resetCode"]! };
    }

    /// <summary>2つ目の要素を登録する。</summary>
    protected static async Task<TestUser> EnrolOkAsync(Browser admin, TestStaff target, TestUser credentials)
    {
        using var response = await EnrolAsync(admin, target);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"2つ目の要素の登録が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
        return credentials with { SecondFactorSecret = TenantExportTestBase.Base32Decode((string)(await JsonOf(response))!["secret"]!) };
    }

    /// <summary>2人で資格情報をそろえる（1人がパスワード、もう1人が2つ目の要素）。</summary>
    protected static async Task<TestUser> IssueOkAsync(Browser resetBy, Browser enrolBy, TestStaff target) =>
        await EnrolOkAsync(enrolBy, target, await ResetOkAsync(resetBy, target, target.User));

    /// <summary>仮のパスワードで入り、自分のパスワードに変えて、入り直す。</summary>
    protected async Task<(Browser Browser, TestUser User)> FirstLoginOkAsync(TestUser user)
    {
        var temporary = await LoginWithTemporaryPasswordAsync(user);
        using (var change = await temporary.PostAsync(AuthApi.ChangePassword, new { currentPassword = user.Password, newPassword = NewOne }))
            Assert.True(change.IsSuccessStatusCode, $"最初のパスワードの変更が {(int)change.StatusCode}：{await change.Content.ReadAsStringAsync(Ct)}");
        var own = user with { Password = NewOne };
        return (await LoginAgainOkAsync(own), own);
    }

    /// <summary>いま入っている人の、できること。</summary>
    protected static async Task<IReadOnlyList<string>> PermissionsAsync(Browser browser)
    {
        using var response = await browser.GetAsync(AuthApi.Session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await JsonOf(response))!["permissions"]!.AsArray().Select(p => (string)p!)];
    }

    /// <summary>この利用者IDと仮の資格情報でのログインが、いない利用者と同じ 401（本文も同じ）であること。</summary>
    protected async Task AssertLooksLikeNobodyAsync(TestUser user, string because)
    {
        var (_, status, body) = await TryLoginAsync(Filled(user));
        var (_, nobodyStatus, nobodyBody) = await TryLoginAsync(Filled(user) with { UserId = "nobody.at.all" });
        Assert.True(status == HttpStatusCode.Unauthorized && nobodyStatus == status, $"{because}：401 のはずが {(int)status}");
        Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(nobodyBody, body), $"{because}：いない利用者と本文が違う");
    }

    /// <summary>まだない資格情報を、形だけ正しい値で埋める。</summary>
    private static TestUser Filled(TestUser user) => user with
    {
        Password = user.Password.Length == 0 ? Password : user.Password, SecondFactorSecret = user.SecondFactorSecret.Length == 0 ? SecretFor(user.UserId) : user.SecondFactorSecret,
    };
}
