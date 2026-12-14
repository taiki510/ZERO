using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Audit;

/// <summary>
/// 監査の設定の保存（REQ-702 の2、NFR-019 の2の設定。docs/specs/tenant-settings.md 4.1・5.1・8節、docs/specs/audit-integrity-chain.md 12.7節）。
/// 実装担当（#86）がコードレビューの指摘で足した。保存に失敗した場合（409・400）に、変更の記録の行も監査の記録も増えないことと、
/// 保存できた場合に監査ログへ「設定が変わった」ことだけが残ることを確かめる。
/// </summary>
public sealed class AuditSettingTests : AuditTestBase
{
    private const string Reason = "架空の理由（試験のため）";

    private async Task<long> CountSettingChangesAsync(TestTenant tenant) =>
        await ScalarAdminAsync<long>("SELECT count(*) FROM audit.setting_change WHERE tenant_id = @t", ("t", tenant.Id));

    private async Task AssertNothingSavedAsync(TestTenant tenant, long changes, long audited)
    {
        Assert.Equal(changes, await CountSettingChangesAsync(tenant));
        Assert.Equal(audited, (await EntriesOfActionAsync(tenant, "settings.changed")).Count);
    }

    private static Task<HttpResponseMessage> PutRawAsync(Browser admin, string key, object body) =>
        admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(key), body);

    [Fact]
    [Trait("Req", "REQ-702-2")]
    public async Task Req702_2_Saving_an_audit_setting_with_a_stale_revision_is_refused_with_409_and_nothing_is_added()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(tenant);
        using (var first = await PutSettingAsync(admin, AuditApi.AccessReasonRequiredSetting, true))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using var stale = await PutSettingAsync(admin, AuditApi.AccessReasonRequiredSetting, false, expectedRevision: 0);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(1, (await JsonOf(stale))?["revision"]?.GetValue<long>());
        await AssertNothingSavedAsync(tenant, changes: 1, audited: 1);
    }

    [Fact]
    [Trait("Req", "REQ-702-2")]
    public async Task Req702_2_Two_admins_saving_the_same_audit_setting_at_once_leave_exactly_one_change()
    {
        // lessons：先に確かめてから更新する判定には、同時送信の試験を置く。どちらも revision 0 から送る（主キーの重なりで後の方が 409）。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (adminA, _) = await LoggedInAdminAsync(tenant);
        var (adminB, _) = await LoggedInAdminAsync(tenant, "test-admin-02");

        var responses = await Task.WhenAll(
            PutSettingAsync(adminA, AuditApi.BulkViewSetting, new { patients = 5, minutes = 10 }),
            PutSettingAsync(adminB, AuditApi.BulkViewSetting, new { patients = 20, minutes = 60 }));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        foreach (var response in responses)
        {
            response.Dispose();
        }

        await AssertNothingSavedAsync(tenant, changes: 1, audited: 1);
    }

    public static TheoryData<string, string> InvalidValues => new()
    {
        { AuditApi.BulkViewSetting, """{ "patients": 1, "minutes": 10 }""" },
        { AuditApi.BulkViewSetting, """{ "patients": 5 }""" },
        { AuditApi.BulkViewSetting, """{ "patients": 5, "minutes": 10, "extra": 1 }""" },
        { AuditApi.AfterHoursSetting, """{ "start": "09:00", "end": "18:00", "timeZone": "Kakuu/Nowhere" }""" },
        { AuditApi.AfterHoursSetting, """{ "start": "09:00", "end": "09:00", "timeZone": "Asia/Tokyo" }""" },
        { AuditApi.AfterHoursSetting, """{ "start": "9時", "end": "18:00", "timeZone": "Asia/Tokyo" }""" },
        { AuditApi.AccessReasonRequiredSetting, "\"yes\"" },
        { AuditApi.AccessReasonRequiredSetting, "1" },
    };

    [Theory]
    [MemberData(nameof(InvalidValues))]
    [Trait("Req", "REQ-702-2")]
    public async Task Req702_2_Saving_an_audit_setting_with_an_invalid_value_is_rejected_with_400_and_nothing_is_added(string key, string valueJson)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(tenant);

        using var response = await PutRawAsync(admin, key, new { value = JsonNode.Parse(valueJson), useDefault = false, expectedRevision = 0, reason = Reason });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertNothingSavedAsync(tenant, changes: 0, audited: 0);
    }

    public static TheoryData<string> InvalidBodies => new()
    {
        """{ "value": true, "useDefault": true, "expectedRevision": 0, "reason": "架空の理由" }""",
        """{ "useDefault": false, "expectedRevision": 0, "reason": "架空の理由" }""",
        """{ "value": true, "useDefault": false, "expectedRevision": 0, "reason": "  " }""",
        """{ "value": true, "useDefault": false, "expectedRevision": 0 }""",
        """{ "value": true, "useDefault": false, "expectedRevision": -1, "reason": "架空の理由" }""",
        """{ "value": true, "useDefault": false, "expectedRevision": 0, "reason": "架空の理由", "tenantId": "a0000000-0000-4000-8000-000000000001" }""",
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    [Trait("Req", "REQ-702-2")]
    public async Task Req702_2_Saving_an_audit_setting_with_a_malformed_body_is_rejected_with_400_and_nothing_is_added(string bodyJson)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(tenant);

        using var response = await PutRawAsync(admin, AuditApi.AccessReasonRequiredSetting, JsonNode.Parse(bodyJson)!);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertNothingSavedAsync(tenant, changes: 0, audited: 0);
    }

    [Fact]
    [Trait("Req", "REQ-704-1")]
    public async Task Req704_1_Saving_an_audit_setting_records_settings_changed_pointing_to_the_change_row_without_key_value_or_reason()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(tenant);

        using var response = await PutSettingAsync(admin, AuditApi.AfterHoursSetting, new { start = "08:45", end = "17:15", timeZone = "Asia/Tokyo" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var changeId = await ScalarAdminAsync<Guid>("SELECT id FROM audit.setting_change WHERE tenant_id = @t", ("t", tenant.Id));
        var entry = Assert.Single(await EntriesOfActionAsync(tenant, "settings.changed"));
        Assert.Equal("succeeded", entry.Fields.Outcome);
        Assert.Equal("audit_setting_change", entry.Fields.TargetType);
        Assert.Equal(changeId, entry.Fields.Target);
        Assert.Null(entry.Fields.Patient);
        var rowText = RowTextWithoutOccurredAt(entry.RowText);
        foreach (var secret in (string[])[AuditApi.AfterHoursSetting, "08:45", "17:15", "Asia/Tokyo", "架空の理由", "試験のため"])
        {
            Assert.DoesNotContain(secret, rowText, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// 監査の行（row_to_json）から、記録の時刻（occurred_at）を除いた、列の名前と値の並び。
    /// occurred_at は DB の時計の時刻（timestamptz の列）で、設定の値は入りえない。ところが文字列にすると、試験の時刻しだいで
    /// "17:15" や "08:45" を含む（時:分、分:秒）ため、照合から外す（#786）。ほかの列は、文字列の値をエスケープを戻した形で並べる。
    /// </summary>
    private static string RowTextWithoutOccurredAt(string rowJson)
    {
        var row = JsonNode.Parse(rowJson)!.AsObject();
        Assert.True(row.Remove("occurred_at"), "監査の行に occurred_at の列がない");
        var relaxed = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        return string.Join("\n", row.Select(p =>
            $"{p.Key}={(p.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : p.Value?.ToJsonString(relaxed))}"));
    }
}
