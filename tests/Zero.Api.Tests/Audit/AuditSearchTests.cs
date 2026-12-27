using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Audit;

/// <summary>
/// 監査ログの検索・出力・条件による抽出（REQ-704 の3、REQ-702 の3、NFR-017 の2、NFR-019 の1・2）。実装より先に qa が書いた受入試験（PR #140）。#86 の実装で Pending の印を外した。
/// 記録は実装を通さずにDBへ直接足し（ReferenceChain）、期待する結果は、その入力から試験の側で数え直す。
/// NFR-019 の2の条件の値は決めていない（OQ-16）。試験は架空の設定例（業務時間 09:00〜18:00、10分に5人）を入れるだけで、既定の値を前提にしない。
/// NFR-019 の3（管理者への通知）は「本番前」の段階なので、この作業の対象外（試験を置かない）。
/// </summary>
public sealed class AuditSearchTests : AuditTestBase
{
    private static readonly DateTimeOffset Day1 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int dayOffset, int hour, int minute) => Day1.AddDays(dayOffset).AddHours(hour).AddMinutes(minute);

    /// <summary>医療機関Aの6件。同じ職員・患者の組を、医療機関Bにも別の操作の種類で入れる（取り違えを見分けるため）。</summary>
    private static IReadOnlyList<AuditFields> TenantAEntries() =>
    [
        Sample(1, "patient.viewed", PatientP1, Actor1, at: At(0, 6, 0)),
        Sample(2, "patient.viewed", PatientP2, Actor1, at: At(0, 6, 5)),
        Sample(3, "record.confirmed", PatientP1, Actor2, at: At(1, 6, 0)),
        Sample(4, "patient.viewed_without_appointment", PatientP3, Actor2, at: At(1, 15, 0)),
        Sample(5, "patient.viewed_without_appointment", PatientP3, Actor1, at: At(2, 6, 10)),
        Sample(6, "output.printed", PatientP1, Actor1, at: At(2, 15, 20)) with { Purpose = "referral" },
    ];

    private static IReadOnlyList<AuditFields> TenantBEntries() =>
    [
        Sample(1, "billing.sent", PatientP1, Actor1, at: At(0, 6, 0)),
        Sample(2, "billing.sent", PatientP2, Actor2, at: At(1, 6, 0)),
    ];

    private async Task<(TestTenant A, TestTenant B, Browser AdminA, Browser AdminB)> PrepareAsync()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var b = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var (adminA, _) = await LoggedInAdminAsync(a);
        var (adminB, _) = await LoggedInAdminAsync(b, "test-admin-02");
        await SeedChainAsync(a, "audit", TenantAEntries());
        await SeedChainAsync(b, "audit", TenantBEntries());
        return (a, b, adminA, adminB);
    }

    private static async Task<IReadOnlyList<long>> SearchSeqsAsync(Browser admin, string path)
    {
        using var response = await admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        var items = json?["items"]?.AsArray() ?? throw new Xunit.Sdk.XunitException("応答に items がない");
        return items.Select(i => i!["seq"]!.GetValue<long>()).Order().ToList();
    }

    private static List<long> Expected(Func<AuditFields, bool> predicate) =>
        TenantAEntries().Select((f, i) => (Fields: f, Seq: (long)i + 1)).Where(x => predicate(x.Fields)).Select(x => x.Seq).ToList();

    // ---- REQ-704 の3・NFR-019 の1：患者・職員・期間・操作の種類で絞り込む ----

    [Fact]
    [Trait("Req", "REQ-704-3")]
    public async Task Req704_3_Admin_can_filter_audit_records_by_patient()
    {
        var (_, _, adminA, _) = await PrepareAsync();

        Assert.Equal(Expected(f => f.Patient == PatientP1), await SearchSeqsAsync(adminA, AuditApi.Search + Query(("patientId", PatientP1.ToString()))));
    }

    [Fact]
    [Trait("Req", "REQ-704-3")]
    public async Task Req704_3_Admin_can_filter_audit_records_by_staff()
    {
        var (_, _, adminA, _) = await PrepareAsync();

        Assert.Equal(Expected(f => f.Actor == Actor2), await SearchSeqsAsync(adminA, AuditApi.Search + Query(("staffId", Actor2.ToString()))));
    }

    [Fact]
    [Trait("Req", "REQ-704-3")]
    public async Task Req704_3_Admin_can_filter_audit_records_by_period_including_the_start_and_excluding_the_end()
    {
        var (_, _, adminA, _) = await PrepareAsync();
        var from = At(1, 0, 0);
        var to = At(2, 6, 10); // 5番の時刻ちょうど。終わりは含まない（半開区間 [from, to) と仮定）

        Assert.Equal(Expected(f => f.At >= from && f.At < to), await SearchSeqsAsync(adminA, AuditApi.Search + Query(("from", Iso(from)), ("to", Iso(to)))));
    }

    [Fact]
    [Trait("Req", "REQ-704-3")]
    public async Task Req704_3_Admin_can_filter_audit_records_by_action()
    {
        var (_, _, adminA, _) = await PrepareAsync();

        Assert.Equal(Expected(f => f.Action == "record.confirmed"), await SearchSeqsAsync(adminA, AuditApi.Search + Query(("action", "record.confirmed"))));
    }

    [Fact]
    [Trait("Req", "REQ-704-3")]
    public async Task Req704_3_Filters_combine_with_and()
    {
        var (_, _, adminA, _) = await PrepareAsync();
        var from = At(0, 0, 0);
        var to = At(1, 0, 0);

        var seqs = await SearchSeqsAsync(adminA, AuditApi.Search + Query(
            ("patientId", PatientP1.ToString()), ("staffId", Actor1.ToString()), ("action", "patient.viewed"), ("from", Iso(from)), ("to", Iso(to))));

        Assert.Equal(Expected(f => f.Patient == PatientP1 && f.Actor == Actor1 && f.Action == "patient.viewed" && f.At >= from && f.At < to), seqs);
        Assert.Equal([1L], seqs);
    }

    [Fact]
    [Trait("Req", "REQ-704-3")]
    public async Task Req704_3_Search_without_a_filter_returns_all_of_the_own_tenant_records_and_total_matches()
    {
        var (_, _, adminA, _) = await PrepareAsync();

        using var response = await adminA.GetAsync(AuditApi.Search);
        var json = await JsonOf(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(json?["total"]?.GetValue<long>() >= 6);
        Assert.Subset(((long[])[1, 2, 3, 4, 5, 6]).ToHashSet(), ((IEnumerable<long>)await SearchSeqsAsync(adminA, AuditApi.Search)).Where(s => s <= 6).ToHashSet()); // 検索したこと自体の記録（7番以降）は混じってよい
    }

    // ---- REQ-702 の3：受付のない患者を開いた記録を、期間と職員を指定して一覧で見られる ----

    [Fact]
    [Trait("Req", "REQ-702-3")]
    public async Task Req702_3_Admin_can_list_openings_without_an_appointment_by_period_and_staff()
    {
        var (_, _, adminA, _) = await PrepareAsync();
        var from = At(0, 0, 0);
        var to = At(3, 0, 0);

        var all = await SearchSeqsAsync(adminA, AuditApi.Search + Query(("action", AuditActions.PatientViewedWithoutAppointment), ("from", Iso(from)), ("to", Iso(to))));
        var byStaff = await SearchSeqsAsync(adminA, AuditApi.Search + Query(("action", AuditActions.PatientViewedWithoutAppointment), ("staffId", Actor2.ToString()), ("from", Iso(from)), ("to", Iso(to))));

        Assert.Equal([4L, 5L], all);
        Assert.Equal([4L], byStaff);
    }

    // ---- REQ-703、NFR-015 の1：別の医療機関の記録に届かない ----

    [Fact]
    [Trait("Req", "NFR-015-1")]
    public async Task Nfr015_1_Search_never_returns_another_tenants_records_even_for_the_same_patient_and_staff_ids()
    {
        var (_, _, adminA, adminB) = await PrepareAsync();

        var a = await SearchSeqsAsync(adminA, AuditApi.Search + Query(("patientId", PatientP1.ToString()), ("staffId", Actor1.ToString())));
        Assert.Equal(Expected(f => f.Patient == PatientP1 && f.Actor == Actor1), a);

        // Bの管理者には、Bの記録だけ（billing.sent の2件）。Aの記録の操作の種類は出ない
        using var response = await adminB.GetAsync(AuditApi.Search + Query(("action", "patient.viewed")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await JsonOf(response))!["items"]!.AsArray());
        Assert.Equal([1L, 2L], await SearchSeqsAsync(adminB, AuditApi.Search + Query(("action", "billing.sent"))));
    }

    [Fact]
    [Trait("Req", "NFR-015-1")]
    public async Task Nfr015_1_A_tenant_id_given_in_the_query_does_not_widen_the_search_to_another_tenant()
    {
        var (_, b, adminA, _) = await PrepareAsync();

        var seqs = await SearchSeqsAsync(adminA, AuditApi.Search + Query(("tenantId", b.Id.ToString()), ("action", "billing.sent")));

        Assert.Empty(seqs); // 医療機関の指定は受け付けず、認証済みの利用者の所属で決める
    }

    // ---- NFR-017 の2：閲覧は専用の権限を持つ利用者だけ。閲覧したこと自体も記録される ----

    [Theory]
    [Trait("Req", "NFR-017-2")]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    public async Task Nfr017_2_Only_admin_can_search_export_screen_and_verify_the_audit_log(Role role)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await SeedChainAsync(tenant, "audit", TenantAEntries());
        var (browser, _) = await LoggedInAsync(tenant, "test-staff-01", role);

        using var search = await browser.GetAsync(AuditApi.Search);
        using var export = await browser.GetAsync(AuditApi.Export);
        using var screening = await browser.GetAsync(AuditApi.Screening + Query(("rule", "after_hours")));
        using var verify = await browser.PostAsync(AuditApi.Verify, new { kind = "audit" });

        foreach (var response in new[] { search, export, screening, verify })
        {
            await AssertForbiddenAsync(response, $"{RoleNames.Of(role)} の監査ログの操作");
            Assert.DoesNotContain(Actor1.ToString(), await BodyTextAsync(response), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    [Trait("Req", "NFR-017-2")]
    public async Task Nfr017_2_Unauthenticated_requests_cannot_reach_the_audit_log()
    {
        await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var anonymous = NewBrowser();

        foreach (var path in new[] { AuditApi.Search, AuditApi.Export, AuditApi.Screening })
        {
            using var response = await anonymous.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var verify = await anonymous.PostAsync(AuditApi.Verify, new { kind = "audit" });
        Assert.Equal(HttpStatusCode.Unauthorized, verify.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-017-2")]
    public async Task Nfr017_2_Viewing_and_exporting_the_audit_log_are_themselves_recorded()
    {
        var (a, _, adminA, _) = await PrepareAsync();
        var adminGuid = await UserGuidAsync("test-admin-01");

        Assert.NotEmpty(await SearchSeqsAsync(adminA, AuditApi.Search));
        using (var export = await adminA.GetAsync(AuditApi.Export))
        {
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        }

        var viewed = Assert.Single(await EntriesOfActionAsync(a, AuditActions.AuditViewed));
        var exported = Assert.Single(await EntriesOfActionAsync(a, AuditActions.AuditExported));
        Assert.Equal(adminGuid, viewed.Fields.Actor);
        Assert.Equal(adminGuid, exported.Fields.Actor);
        Assert.Equal("audit", viewed.Kind);
    }

    // ---- NFR-019 の1：出力できる ----

    [Fact]
    [Trait("Req", "NFR-019-1")]
    public async Task Nfr019_1_Export_returns_only_the_filtered_records_and_no_patient_information()
    {
        var (_, _, adminA, _) = await PrepareAsync();

        using var response = await adminA.GetAsync(AuditApi.Export + Query(("staffId", Actor2.ToString())));
        var text = await BodyTextAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(Actor2.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Actor1.ToString(), text, StringComparison.OrdinalIgnoreCase); // 絞り込みの条件が出力にも効く
        Assert.DoesNotContain("billing.sent", text, StringComparison.Ordinal); // 別の医療機関の記録は出ない
        Assert.DoesNotContain("試験 ", text, StringComparison.Ordinal); // 氏名などは入らない（IDだけ）
    }

    // ---- NFR-019 の2：医療機関が設定した条件に当たる記録を抽出できる（値は医療機関が決める。OQ-16） ----

    [Fact]
    [Trait("Req", "NFR-019-2")]
    public async Task Nfr019_2_Without_any_configured_condition_nothing_is_flagged_because_no_values_are_decided_by_default()
    {
        var (_, _, adminA, _) = await PrepareAsync();

        foreach (var rule in (string[])["after_hours", "bulk_view"])
        {
            Assert.Empty(await SearchScreeningAsync(adminA, rule));
        }
    }

    [Fact]
    [Trait("Req", "NFR-019-2")]
    public async Task Nfr019_2_After_hours_condition_flags_only_records_outside_the_configured_working_hours()
    {
        var (_, _, adminA, _) = await PrepareAsync();
        // 架空の設定例：業務時間 09:00〜18:00（日本時間）。06:00Z は日本時間の15:00、15:00Z は翌日の 0:00
        using (var set = await PutSettingAsync(adminA, AuditApi.AfterHoursSetting, new { start = "09:00", end = "18:00", timeZone = "Asia/Tokyo" }))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        Assert.Equal([4L, 6L], await SearchScreeningAsync(adminA, "after_hours", At(0, 0, 0), At(3, 0, 0)));
    }

    [Fact]
    [Trait("Req", "NFR-019-2")]
    public async Task Nfr019_2_Bulk_view_condition_flags_a_staff_who_opened_many_patients_within_the_configured_window()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(tenant);
        var views = new List<AuditFields>();
        for (var i = 1; i <= 5; i++)
        {
            views.Add(Sample(i, "patient.viewed", Guid.Parse($"c0000000-0000-4000-8000-{i:D12}"), Actor1, at: At(0, 6, i * 2))); // 10分に5人
        }

        views.Add(Sample(6, "patient.viewed", PatientP1, Actor2, at: At(0, 6, 3)));
        views.Add(Sample(7, "patient.viewed", PatientP2, Actor2, at: At(0, 6, 4))); // 別の職員は2人だけ
        await SeedChainAsync(tenant, "audit", views);
        // 架空の設定例：10分に5人以上
        using (var set = await PutSettingAsync(admin, AuditApi.BulkViewSetting, new { patients = 5, minutes = 10 }))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        Assert.Equal([1L, 2L, 3L, 4L, 5L], await SearchScreeningAsync(admin, "bulk_view", At(0, 0, 0), At(1, 0, 0)));
    }

    [Fact]
    [Trait("Req", "NFR-019-2")]
    public async Task Nfr019_2_Screening_conditions_do_not_reach_another_tenants_records()
    {
        var (_, _, adminA, adminB) = await PrepareAsync();
        using (var set = await PutSettingAsync(adminB, AuditApi.AfterHoursSetting, new { start = "00:00", end = "00:01", timeZone = "UTC" }))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        Assert.Empty(await SearchScreeningAsync(adminA, "after_hours")); // Bの設定はAに効かない
        Assert.NotEmpty(await SearchScreeningAsync(adminB, "after_hours")); // Bの記録（06:00Z）は B の設定の外
    }

    // ---- #86 への PM 追記：管理者の職種を外した管理者が、同じ利用者の再設定と再登録の両方を行った場合を異常として拾う ----

    [Fact]
    [Trait("Req", "NFR-019-2")]
    public async Task Pm_note_same_admin_resetting_and_re_enrolling_the_same_user_after_removing_the_other_admin_is_flagged()
    {
        // docs/specs/authorization.md 7.1節：管理者Bの管理者の職種が外れて、管理者Aが1人になれば、防止（409）は働かない（#84 から、外すには B の承認が要る）。
        // その上で行われた「同じ利用者への再設定と2つ目の要素の再登録」を、条件の抽出で拾えること（抽出の名前 reset_and_enrol は仮定）
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (adminA, staffA) = await LoggedInAdminAsync(tenant, "test-admin-01");
        var staffB = await CreateStaffAsync(tenant, "test-admin-02", "試験 管理者B", Role.Admin);
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var control = await CreateUserAsync(tenant, "test-user-02", "試験 花子");
        var adminB = NewBrowser();
        using (var login = await adminB.LoginAsync(staffB.User, Clock.GetUtcNow())) Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        await PutRolesApprovedAsync(adminA, adminB, staffB.StaffId, "試験のため", Role.Nurse); // Bから管理者を外す（B の承認で変わる）

        using (var reset = await adminA.PostAsync(AuthApi.AdminResetPassword(user.UserId), new { identityVerificationMethod = "窓口で確認" }))
        {
            Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        }

        using (var enrol = await adminA.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + user.UserId, AuthApi.EnrollSecondFactorBody))
        {
            Assert.Equal(HttpStatusCode.OK, enrol.StatusCode); // 管理者が1人なので止まらない
        }

        using (var resetOnly = await adminA.PostAsync(AuthApi.AdminResetPassword(control.UserId), new { identityVerificationMethod = "窓口で確認" }))
        {
            Assert.Equal(HttpStatusCode.OK, resetOnly.StatusCode); // 再設定だけで終わった対象（対照）
        }

        var flagged = await SearchScreeningAsync(adminA, "reset_and_enrol");

        var userGuid = await UserGuidAsync(user.UserId);
        var controlGuid = await UserGuidAsync(control.UserId);
        var entries = await ReadEntriesAsync(tenant);
        var flaggedEntries = entries.Where(e => flagged.Contains(e.Seq) && e.Kind == "audit").ToList();
        Assert.Contains(flaggedEntries, e => e.Fields.Action == AuditActions.PasswordReset && e.Fields.Target == userGuid);
        Assert.Contains(flaggedEntries, e => e.Fields.Action is AuditActions.SecondFactorEnrol or AuditActions.SecondFactorReplace && e.Fields.Target == userGuid);
        Assert.DoesNotContain(flaggedEntries, e => e.Fields.Target == controlGuid); // 片方だけの対象は拾わない
        var adminAGuid = await UserGuidAsync(staffA.User.UserId);
        Assert.All(flaggedEntries, e => Assert.Equal(adminAGuid, e.Fields.Actor));
    }

    private static async Task<IReadOnlyList<long>> SearchScreeningAsync(Browser admin, string rule, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        using var response = await admin.GetAsync(AuditApi.Screening + Query(("rule", rule), ("from", from is null ? null : Iso(from.Value)), ("to", to is null ? null : Iso(to.Value))));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await JsonOf(response))?["items"]?.AsArray() ?? throw new Xunit.Sdk.XunitException("応答に items がない");
        return items.Select(i => i!["seq"]!.GetValue<long>()).Order().ToList();
    }
}
