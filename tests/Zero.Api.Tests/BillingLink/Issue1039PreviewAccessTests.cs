using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1039 の1（リスクA。PR #1020 のセキュリティ E1）の受入試験：中途データの下見（処方・病名・検査・栄養指導の事実を返す読み）が、
/// ほかの患者の読みと同じ共通の確かめ（<c>IPatientAccessAudit.OpenAsync</c>）を通ること（REQ-702 の1〜3）。
/// 理由は、ほかの読みの口と同じ問い合わせの項目 <c>accessReason</c> で渡す。「受付が今日か」は、下見の受付の診療日が今日（Asia/Tokyo）で取消でないこと
/// （処方・病名・検査の指示の読みと同じ決め方）。
/// </summary>
public sealed class Issue1039PreviewAccessTests : Issue543ScreenBase
{
    private const string Reason = "result_followup";
    private const string Viewed = "patient.viewed";
    private const string ViewedWithout = "patient.viewed_without_appointment";

    /// <summary>下見に中身が出る受付（処方・当日の検査・栄養指導・病名）。<paramref name="past"/> なら30日前の受付にする（今日の受付のない患者。準備は管理用の接続）。</summary>
    private async Task<Ready543> SceneAsync(bool past)
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)], beforeRecordFinalized: (s, p, e) => AddDiseaseAsync(s, p, e));
        await FinalizedNgAsync(r);
        if (past)
            Assert.Equal(1, await ExecAdminAsync("UPDATE reception.encounter SET service_date = service_date - 30 WHERE id = @e", ("e", Guid.Parse(r.EncounterId))));
        return r;
    }

    private static readonly string[] Contents = [DrugAName, "HbA1c", DiseaseName543, "架空 栄養士一"];

    private Task<long> ViewsAsync(Ready543 r, string action, string outcome) =>
        AdminCountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = @a AND outcome = @o AND patient_id = @p",
            ("t", r.S.Tenant.Id), ("a", action), ("o", outcome), ("p", Guid.Parse(r.PatientId)));

    private async Task<(long Today, long Without, long Denied)> CountsAsync(Ready543 r) =>
        (await ViewsAsync(r, Viewed, "succeeded"), await ViewsAsync(r, ViewedWithout, "succeeded"), await ViewsAsync(r, ViewedWithout, "denied"));

    private static Task<HttpResponseMessage> PreviewWithAsync(Browser browser, string encounterId, string? reason) =>
        browser.GetAsync($"{Enc}/{encounterId}/medical-data-preview{(reason is null ? "" : $"?accessReason={reason}")}");

    private static async Task<string> AssertNoContentsAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct); // 応答の生の本文
        Assert.True(response.StatusCode == expected, $"{(int)expected} のはずが {(int)response.StatusCode}");
        foreach (var word in Contents) Assert.DoesNotContain(word, text, StringComparison.Ordinal);
        return text;
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-702-2")]
    [Trait("Req", "REQ-702-3")]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    public async Task E1_with_the_reason_setting_the_preview_of_a_past_encounter_is_403_without_contents_and_200_with_a_reason_that_is_recorded(Role role)
    {
        var r = await SceneAsync(past: true);
        await EnableAccessReasonRequiredAsync(r.S.Tenant);
        var staff = await LoginAsync(r.S.Tenant, "test-user-39", "架空 職員", role);
        var start = await CountsAsync(r);

        // 理由なし：403。中身を返さず、拒否が1件増え、成功の閲覧は増えない
        var refused = await AssertNoContentsAsync(await PreviewWithAsync(staff, r.EncounterId, null), HttpStatusCode.Forbidden);
        Assert.Equal(Problem("access-reason-required"), (string?)JsonNode.Parse(refused)!["type"]);
        Assert.Equal((start.Today, start.Without, start.Denied + 1), await CountsAsync(r));

        // 決まりにない理由：400。中身を返さず、成功の閲覧は増えない
        await AssertNoContentsAsync(await PreviewWithAsync(staff, r.EncounterId, "curiosity"), HttpStatusCode.BadRequest);
        var afterBad = await CountsAsync(r);
        Assert.Equal((start.Today, start.Without), (afterBad.Today, afterBad.Without));

        // 理由つき：200。受付のない閲覧の成功が1件、理由つきで残る
        var ok = await PreviewWithAsync(staff, r.EncounterId, Reason);
        var text = Plain(await AssertStatusAsync(ok, HttpStatusCode.OK));
        foreach (var word in Contents) Assert.Contains(word, text, StringComparison.Ordinal);
        Assert.Equal((start.Today, start.Without + 1), ((await CountsAsync(r)).Today, (await CountsAsync(r)).Without));
        Assert.Equal(1, await AdminCountAsync("""
            SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = @a AND outcome = 'succeeded' AND access_reason = @r AND patient_id = @p
            """, ("t", r.S.Tenant.Id), ("a", ViewedWithout), ("r", Reason), ("p", Guid.Parse(r.PatientId))));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-702-1")]
    [Trait("Req", "REQ-702-3")]
    public async Task E1_with_the_default_setting_a_past_encounter_is_viewed_without_appointment_and_a_today_encounter_is_patient_viewed()
    {
        foreach (var past in new[] { true, false })
        {
            var r = await SceneAsync(past);
            var start = await CountsAsync(r);

            await PreviewOkAsync(r.S.Clerk, r.EncounterId);

            Assert.Equal(past ? (start.Today, start.Without + 1, start.Denied) : (start.Today + 1, start.Without, start.Denied), await CountsAsync(r));
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-702-2")]
    public async Task E1_with_the_reason_setting_a_today_encounter_needs_no_reason_and_the_view_is_recorded()
    {
        var r = await SceneAsync(past: false);
        await EnableAccessReasonRequiredAsync(r.S.Tenant);
        var start = await CountsAsync(r);

        await PreviewOkAsync(r.S.Clerk, r.EncounterId);

        Assert.Equal((start.Today + 1, start.Without, start.Denied), await CountsAsync(r));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-702-1")]
    public async Task E1_when_the_view_cannot_be_recorded_the_preview_returns_no_contents()
    {
        // 監査の行を書けない間は、記録のない閲覧を作らない（監査の連鎖の錠を別の接続で握る。Issue246 の監査の試験と同じ方法）
        var r = await SceneAsync(past: false);
        var start = await CountsAsync(r);
        await using (await HoldAuditLockAsync(r.S.Tenant))
            await AssertNoContentsAsync(await PreviewAsync(r.S.Clerk, r.EncounterId), HttpStatusCode.ServiceUnavailable);

        Assert.Equal(start, await CountsAsync(r));
    }

    [Theory]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task E1_a_reason_does_not_open_the_preview_to_staff_without_the_permission_and_no_view_is_recorded(Role role)
    {
        var r = await SceneAsync(past: true);
        await EnableAccessReasonRequiredAsync(r.S.Tenant);
        var staff = await LoginAsync(r.S.Tenant, "test-user-39", "架空 職員", role);
        var start = await CountsAsync(r);

        await AssertNoContentsAsync(await PreviewWithAsync(staff, r.EncounterId, Reason), HttpStatusCode.Forbidden);

        Assert.Equal(start, await CountsAsync(r));
    }

    [Fact]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-106")]
    public async Task E1_another_clinics_encounter_is_404_like_an_unknown_one_with_or_without_a_reason_and_no_view_is_recorded()
    {
        // 403 access-reason-required が先に返ると、別の医療機関の受付があるかどうかを推し量れる
        var r = await SceneAsync(past: true);
        var mine = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await EnableAccessReasonRequiredAsync(mine.Tenant);
        var start = await CountsAsync(r);
        var rows = await AdminCountAsync("SELECT count(*) FROM audit.audit_entry WHERE patient_id = @p", ("p", Guid.Parse(r.PatientId)));
        foreach (var reason in new[] { null, Reason, "curiosity" })
        {
            var foreign = await AssertNoContentsAsync(await PreviewWithAsync(mine.Clerk, r.EncounterId, reason), HttpStatusCode.NotFound);
            var unknown = await AssertNoContentsAsync(await PreviewWithAsync(mine.Clerk, Guid.NewGuid().ToString(), reason), HttpStatusCode.NotFound);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(foreign, unknown), $"理由 {reason ?? "なし"}：別の医療機関の受付と、ない受付の応答が違う");
        }

        Assert.Equal(start, await CountsAsync(r));
        Assert.Equal(rows, await AdminCountAsync("SELECT count(*) FROM audit.audit_entry WHERE patient_id = @p", ("p", Guid.Parse(r.PatientId))));
    }
}
