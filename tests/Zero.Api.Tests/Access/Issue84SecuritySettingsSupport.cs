using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

// 安全設定（#84 の実装F。docs/specs/staff-administration.md 5.9・6.5・9・11節、19節の SA-60〜62・SA-11・SA-9・SA-70、21節の F の行）の受入テストの共通部分。
// 実装より先に、実装者とは別に書いている（qa）。HTTP の API・DB の表・運用者のコマンドだけを通して確かめ、まだない型は使わない。
// 設計メモに名前がなくてここで置いた応答の形・列の名前は、設計メモ 21.7節に書いた（違っていたら、試験とその節を一緒に直す）。
// 架空のデータだけを使う。

/// <summary>設定の変更の履歴の1行（<c>access.auth_setting_change</c> か <c>access.permission_setting_change</c>）。人は利用者ID。値は JSON の文字（既定に戻すと null）。</summary>
public sealed record SettingChangeRow(
    string Id, string Key, string? Old, string? New, string Reason, long Revision, string ChangedBy, string? ApprovedBy, string? ApprovalKind, Guid? ChangeRequestId, DateTimeOffset ChangedAt);

/// <summary>設定の API と、変更の履歴の読み出し。</summary>
public static class SecuritySettings
{
    public const string LockoutCount = "auth.lockout_failure_count";
    public const string LockoutDuration = "auth.lockout_duration";
    public const string IdleLock = "auth.idle_lock_after";
    public const string Registration = "staff.patient_registration_roles";
    public const string DelegatedRecord = "staff.delegated_entry.record";

    public const string Changed = "settings.changed";
    public const string Reviewed = "settings.security_reviewed";

    /// <summary>理由。監査や写しに出たかを探せるよう、ほかに現れない印を入れておく。</summary>
    public const string ReasonMark = "試験の印ZS";
    public const string Reason = "院内の決まりを見直したため（" + ReasonMark + "）";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>設定の一覧の1行。</summary>
    public static async Task<JsonObject> ItemAsync(Browser admin, string key)
    {
        using var response = await admin.GetAsync("/api/settings");
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"設定の一覧が {(int)response.StatusCode}：{text}");
        var item = JsonNode.Parse(text)!.AsArray().SingleOrDefault(s => (string?)s!["key"] == key);
        Assert.True(item is not null, $"設定の一覧に {key} がない");
        return item.AsObject();
    }

    public static async Task<long> RevisionAsync(Browser admin, string key) => (long)(await ItemAsync(admin, key))["revision"]!;

    public static Task<HttpResponseMessage> PutAsync(Browser admin, string key, object value, long revision, string reason = Reason) =>
        admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(key), new { value, useDefault = false, expectedRevision = revision, reason });

    public static Task<HttpResponseMessage> PutDefaultAsync(Browser admin, string key, long revision) =>
        admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(key), new { useDefault = true, expectedRevision = revision, reason = Reason });

    /// <summary>今の版番号で変え、200 と、1つ増えた版番号まで確かめる。新しい版番号を返す。</summary>
    public static async Task<long> PutOkAsync(Browser admin, string key, object value, string reason = Reason)
    {
        var revision = await RevisionAsync(admin, key);
        using var response = await PutAsync(admin, key, value, revision, reason);
        return await SavedAsync(response, key, revision);
    }

    public static async Task<long> SavedAsync(HttpResponseMessage response, string key, long before)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{key} の変更が {(int)response.StatusCode}：{text}");
        var json = JsonNode.Parse(text)!;
        Assert.Equal((key, before + 1), ((string?)json["key"], (long)json["revision"]!));
        return before + 1;
    }

    /// <summary>`auth.*` の変更の履歴（残した順）。</summary>
    public static Task<IReadOnlyList<SettingChangeRow>> AuthChangesAsync(ZeroApiFactory root, TestTenant tenant) => ReadAsync(root, tenant,
        """
        SELECT c.id::text, c.key, c.old_value::text, c.new_value::text, c.reason, c.revision::bigint, a.login_id, NULL, NULL, NULL::uuid, c.changed_at
        FROM access.auth_setting_change c JOIN access.user_account a ON a.tenant_id = c.tenant_id AND a.id = c.changed_by WHERE c.tenant_id = @t ORDER BY c.changed_at, c.key, c.revision
        """);

    /// <summary>権限の設定の変更の履歴（残した順）。</summary>
    public static Task<IReadOnlyList<SettingChangeRow>> PermissionChangesAsync(ZeroApiFactory root, TestTenant tenant) => ReadAsync(root, tenant,
        """
        SELECT c.id::text, c.key, c.old_value::text, c.new_value::text, c.reason, c.revision::bigint, a.login_id, b.login_id, c.approval_kind, c.change_request_id, c.changed_at
        FROM access.permission_setting_change c JOIN access.user_account a ON a.tenant_id = c.tenant_id AND a.id = c.changed_by
        LEFT JOIN access.user_account b ON b.tenant_id = c.tenant_id AND b.id = c.approved_by WHERE c.tenant_id = @t ORDER BY c.id
        """);

    private static async Task<IReadOnlyList<SettingChangeRow>> ReadAsync(ZeroApiFactory root, TestTenant tenant, string sql)
    {
        await using var connection = await StaffUsage.OpenAdminAsync(root);
#pragma warning disable CA2100 // 呼び出し元は、このファイルの定数の SQL だけ
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("t", tenant.Id);
        await using var r = await command.ExecuteReaderAsync(Ct);
        var rows = new List<SettingChangeRow>();
        while (await r.ReadAsync(Ct))
        {
            string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            rows.Add(new SettingChangeRow(
                r.GetString(0), r.GetString(1), Text(2), Text(3), r.GetString(4), r.GetInt64(5), r.GetString(6), Text(7), Text(8), r.IsDBNull(9) ? null : r.GetGuid(9), r.GetFieldValue<DateTimeOffset>(10)));
        }

        return rows;
    }

    /// <summary>設定・履歴・申請・決定・確かめた記録と、それに関わる監査の行の数。断られた操作で何も残らないことの確かめ用（値の変化も見るため、設定はハッシュ値）。</summary>
    public static async Task<string> SnapshotAsync(ZeroApiFactory root, TestTenant tenant) =>
        (string)(await StaffUsage.ScalarAsync(root,
            """
            SELECT concat_ws('/',
              (SELECT md5(coalesce(string_agg(to_jsonb(x)::text, '|'), '')) FROM access.auth_setting x WHERE tenant_id = @t),
              (SELECT md5(coalesce(string_agg(to_jsonb(x)::text, '|' ORDER BY x.key), '')) FROM access.permission_setting x WHERE tenant_id = @t),
              (SELECT count(*) FROM access.auth_setting_change WHERE tenant_id = @t), (SELECT count(*) FROM access.permission_setting_change WHERE tenant_id = @t),
              (SELECT count(*) FROM access.staff_change_request WHERE tenant_id = @t), (SELECT count(*) FROM access.staff_change_decision WHERE tenant_id = @t),
              (SELECT count(*) FROM access.security_review WHERE tenant_id = @t),
              (SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action IN ('settings.changed', 'settings.security_reviewed', 'staff.change_requested', 'staff.change_approved')))
            """, ("t", tenant.Id)))!;
}

/// <summary>差の一覧の種類（6.5）と、「記録がない差」の理由（11.2 の1〜3）。</summary>
public static class Difference
{
    public const string Invalid = "invalid";
    public const string Unrecorded = "unrecorded";
    public const string SelfApproval = "self_approval";
    public const string Physician = "physician";
    public const string Changed = "changed";
    public const string Added = "added";
    public const string Removed = "removed";

    /// <summary>1：履歴の最後の「後」・版番号と、今の値・版番号が違う。</summary>
    public const string CurrentMismatch = "current_mismatch";

    /// <summary>2：履歴の行に監査の記録がないか、操作した人が違う。</summary>
    public const string AuditMismatch = "audit_mismatch";

    /// <summary>3：監査に記録があるのに、指す行がない。</summary>
    public const string MissingRow = "missing_row";

    /// <summary>並び（11.2）。前の3つはこの順で先頭に、医師の職種の付け外しは、ほかの変更より先に出す。</summary>
    public static int Order(string category) => category switch { Invalid => 0, Unrecorded => 1, SelfApproval => 2, Physician => 3, _ => 4 };
}

/// <summary>差の一覧と「確かめた」の API。</summary>
public static class SecurityReview
{
    public const string DiffPath = "/api/settings/security-review/diff";
    public const string Path = "/api/settings/security-review";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<string> TextAsync(Browser admin)
    {
        using var response = await admin.GetAsync(DiffPath);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"差の一覧が {(int)response.StatusCode}：{text}");
        return text;
    }

    /// <summary>差の一覧。種類が知らないものでないこと、並びが 11.2 の順であることも、読むたびに確かめる。</summary>
    public static async Task<JsonObject> DiffAsync(Browser admin)
    {
        var diff = JsonNode.Parse(await TextAsync(admin))!.AsObject();
        var categories = Entries(diff).Select(CategoryOf).ToList();
        Assert.All(categories, c => Assert.Contains(c, new[] { Difference.Invalid, Difference.Unrecorded, Difference.SelfApproval, Difference.Physician, Difference.Changed, Difference.Added, Difference.Removed }));
        Assert.Equal(categories.Select(Difference.Order).Order(), categories.Select(Difference.Order));
        return diff;
    }

    public static string HashOf(JsonObject diff)
    {
        var hash = (string?)diff["snapshotHash"];
        Assert.False(string.IsNullOrEmpty(hash), "snapshotHash がない");
        return hash;
    }

    public static Task<HttpResponseMessage> ConfirmAsync(Browser admin, string snapshotHash) => admin.PostAsync(Path, new { snapshotHash });

    /// <summary>差を読み、見たとおりに確かめる。確かめたときの差の一覧を返す。</summary>
    public static async Task<JsonObject> ConfirmOkAsync(Browser admin)
    {
        var diff = await DiffAsync(admin);
        using var response = await ConfirmAsync(admin, HashOf(diff));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"確かめた記録が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
        return diff;
    }

    public static IReadOnlyList<JsonObject> Entries(JsonObject diff) => [.. diff["differences"]!.AsArray().Select(e => e!.AsObject())];

    public static string CategoryOf(JsonObject entry) => (string)entry["category"]!;

    public static IReadOnlyList<JsonObject> Of(JsonObject diff, string category) => [.. Entries(diff).Where(e => CategoryOf(e) == category)];

    private static bool Is(JsonObject entry, string key) => (string?)entry["settingKey"] == key;

    private static bool Is(JsonObject entry, TestStaff staff) => (string?)entry["staff"]?["userId"] == staff.User.UserId;

    public static JsonObject Single(JsonObject diff, string category, string key) => One(Of(diff, category).Where(e => Is(e, key)), $"{key} の {category}", diff);

    public static JsonObject Single(JsonObject diff, string category, TestStaff staff) => One(Of(diff, category).Where(e => Is(e, staff)), $"{staff.User.UserId} の {category}", diff);

    public static bool Has(JsonObject diff, string key) => Entries(diff).Any(e => Is(e, key));

    public static bool Has(JsonObject diff, TestStaff staff) => Entries(diff).Any(e => Is(e, staff));

    /// <summary>設定の今の値。差に出ていれば「後」、出ていなければ「変わっていない項目」から読む。どちらにもなければ落とす。</summary>
    public static string CurrentSetting(JsonObject diff, string key)
    {
        var entry = Entries(diff).FirstOrDefault(e => Is(e, key) && CategoryOf(e) is Difference.Changed or Difference.Added) ?? Unchanged(diff).FirstOrDefault(e => Is(e, key));
        Assert.True(entry is not null, $"今の値の中に {key} がない");
        return Value(entry["after"]);
    }

    /// <summary>変わっていない項目（項目と、今の値）。</summary>
    public static IReadOnlyList<JsonObject> Unchanged(JsonObject diff) => [.. diff["unchanged"]!.AsArray().Select(e => e!.AsObject())];

    public static string Value(JsonNode? values) => values?["settingValue"] is { } value ? value.ToJsonString() : "null";

    public static string Roles(JsonNode? values) => string.Join(",", StaffDirectoryApi.Names(values!["roles"]));

    /// <summary>「記録がない差」が1つもないこと。</summary>
    public static void AssertNothingUnrecorded(JsonObject diff, string because = "")
    {
        var found = Of(diff, Difference.Unrecorded);
        Assert.True(found.Count == 0, $"{because}記録がない差が {found.Count} 件ある：{string.Join("、", found.Select(Describe))}");
    }

    public static string Describe(JsonObject entry) =>
        $"{CategoryOf(entry)}:{(string?)entry["settingKey"] ?? (string?)entry["staff"]?["userId"] ?? "-"}:{(string?)entry["unrecordedReason"] ?? "-"}";

    private static JsonObject One(IEnumerable<JsonObject> found, string what, JsonObject diff)
    {
        var list = found.ToList();
        Assert.True(list.Count == 1, $"{what} が {list.Count} 件（1件のはず）。出た差：{string.Join("、", Entries(diff).Select(Describe))}");
        return list[0];
    }

    public static async Task<long> CountAsync(ZeroApiFactory root, TestTenant tenant) =>
        (long)(await StaffUsage.ScalarAsync(root, "SELECT count(*) FROM access.security_review WHERE tenant_id = @t", ("t", tenant.Id)))!;
}

/// <summary>安全設定の試験の土台。</summary>
public abstract class Issue84SecuritySettingsTestBase : Issue84DirectoryTestBase
{
    protected const string SettingsOperation = "settings.update";

    /// <summary>権限の設定の変更を申請し、202 で、値も履歴もまだ変わっていないことまで確かめる。</summary>
    protected async Task<Guid> RequestSettingAsync(TestTenant tenant, Browser admin, string key, params string[] roles)
    {
        var before = await SecuritySettings.ItemAsync(admin, key);
        var history = (await SecuritySettings.PermissionChangesAsync(Root, tenant)).Count;
        using var response = await SecuritySettings.PutAsync(admin, key, roles, (long)before["revision"]!);
        var id = await StaffApproval.AcceptedIdAsync(response);
        var after = await SecuritySettings.ItemAsync(admin, key);
        Assert.Equal((before["value"]!.ToJsonString(), (long)before["revision"]!), (after["value"]!.ToJsonString(), (long)after["revision"]!));
        Assert.Equal(history, (await SecuritySettings.PermissionChangesAsync(Root, tenant)).Count);
        return id;
    }

    /// <summary>権限の設定を、別の管理者の承認で変える。</summary>
    protected async Task<Guid> ChangeSettingByTwoAsync(TestTenant tenant, Browser requester, Browser approver, string key, params string[] roles)
    {
        var id = await RequestSettingAsync(tenant, requester, key, roles);
        await ApproveOkAsync(approver, id);
        return id;
    }

    protected Task<IReadOnlyList<SettingChangeRow>> AuthChangesAsync(TestTenant tenant) => SecuritySettings.AuthChangesAsync(Root, tenant);

    protected Task<IReadOnlyList<SettingChangeRow>> PermissionChangesAsync(TestTenant tenant) => SecuritySettings.PermissionChangesAsync(Root, tenant);

    protected Task<string> SettingsSnapshotAsync(TestTenant tenant) => SecuritySettings.SnapshotAsync(Root, tenant);

    /// <summary>看護師が患者を登録できるか（<c>staff.patient_registration_roles</c> が実際に効いているか）。</summary>
    protected static async Task<HttpStatusCode> TryRegisterPatientAsync(Browser nurse, int person)
    {
        using var response = await RegisterAsync(nurse, Person(person));
        return response.StatusCode;
    }

    /// <summary>要求を、渡した順に職員の操作の勧告ロックの列に並べてから一度に放し、応答を順に返す。ロックを待たずに終わったものがあれば落とす。</summary>
    protected async Task<IReadOnlyList<HttpResponseMessage>> InOrderAsync(TestTenant tenant, params Func<Task<HttpResponseMessage>>[] sends)
    {
        List<Task<HttpResponseMessage>> waiting = [];
        await using (var gate = await StaffOperationGate.HoldAsync(Root, tenant.Id))
        {
            foreach (var send in sends)
            {
                waiting.Add(send());
                Assert.True(await gate.WaitForWaitersAsync(waiting.Count, waiting[^1]), $"{waiting.Count} 番目の要求が、職員の操作の勧告ロックを待たずに終わった");
            }

            await gate.ReleaseAsync();
        }

        return await Task.WhenAll(waiting);
    }

    /// <summary>
    /// 追記だけの表や監査を、所有者より強い権限で書き換える（トリガーを止める。画面を通らずに変わった跡を作る）。変わった行が <paramref name="expected"/> 行であることも確かめる。
    /// </summary>
    protected async Task TamperAsync(int expected, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await StaffUsage.OpenAdminAsync(Root);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await IsolationDb.ExecAsync(connection, "SET LOCAL session_replication_role = replica", transaction);
        Assert.Equal(expected, await IsolationDb.ExecAsync(connection, sql, transaction, parameters));
        await transaction.CommitAsync(Ct);
    }

    /// <summary>監査の1行の対象の種類。ちょうど1行であることも確かめる。</summary>
    protected async Task<string> AuditTargetTypeAsync(TestTenant tenant, string action, string targetId) =>
        (string)(await StaffUsage.ScalarAsync(Root,
            "SELECT CASE count(*) WHEN 1 THEN min(target_type) ELSE count(*) || ' 行' END FROM audit.audit_entry WHERE tenant_id = @t AND action = @a AND target_id::text = @g",
            ("t", tenant.Id), ("a", action), ("g", targetId)))!;

    protected static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    protected static string Invariant(long value) => value.ToString(CultureInfo.InvariantCulture);
}
