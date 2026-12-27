using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #427（BL-1）の実装の PR で足した試験。受入試験（qa、#455）のレビューの推奨（同じ医師コードの同時の対応づけ、有効でなくなった医師、監査の項目、
/// 付け替えの理由の検証、未ログインの 401）と、受付時刻の東京の時刻への変換（日付をまたぐ時刻）を確かめる。
/// </summary>
public sealed class Issue427ImplementationTests : Issue427Base
{
    private static readonly string[] NurseOnly = ["nurse"];

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_the_same_physician_code_given_to_two_physicians_at_the_same_time_lets_one_through_and_never_a_server_error()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        var (admin2, _) = await LoginStaffAsync(s.Tenant, "test-user-22", "架空 管理者二", Role.Admin);
        var (_, second) = await LoginStaffAsync(s.Tenant, "test-user-14", "架空 医師二", Role.Physician);

        for (var round = 0; round < 5; round++)
        {
            var code = $"D07{round:D2}";
            var (_, a) = round == 0 ? (null!, s.PhysicianStaff) : await LoginStaffAsync(s.Tenant, $"test-user-3{round}", $"架空 医師三{round}", Role.Physician);
            var (_, b) = await LoginStaffAsync(s.Tenant, $"test-user-4{round}", $"架空 医師四{round}", Role.Physician);

            var calls = await Task.WhenAll(PostPhysicianLinkAsync(admin, a.StaffId, code), PostPhysicianLinkAsync(admin2, b.StaffId, code));

            Assert.True(calls.All(c => (int)c.StatusCode < 500), $"{round} 回目：同時の対応づけが 5xx（{string.Join(",", calls.Select(c => (int)c.StatusCode))}）");
            Assert.Single(calls, c => c.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created);
            Assert.Single(calls, c => c.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal(1L, await AdminValueAsync<long>("SELECT count(*) FROM billing_link.physician_link_current WHERE tenant_id = @t AND receipt_physician_code = @c", ("t", s.Tenant.Id), ("c", code)));
            Assert.Equal(1L, await AdminValueAsync<long>("SELECT count(*) FROM billing_link.physician_link WHERE tenant_id = @t AND receipt_physician_code = @c", ("t", s.Tenant.Id), ("c", code)));
        }

        Assert.NotEqual(Guid.Empty, second.StaffId);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_a_staff_whose_physician_role_was_removed_cannot_be_linked_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        var (_, former) = await LoginStaffAsync(s.Tenant, "test-user-14", "架空 医師二", Role.Physician);
        using var changed = await admin.SendAsync(HttpMethod.Put, $"/api/admin/staff/{former.StaffId}/roles", new { roles = NurseOnly, reason = "架空の理由：職種の変更", rolesRevision = await AllowSelfApprovalAndReadRolesRevisionAsync(admin, former.StaffId) });
        Assert.True(changed.IsSuccessStatusCode, $"職種の変更が {(int)changed.StatusCode}");

        var response = await PostPhysicianLinkAsync(admin, former.StaffId, "D0009");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.All(await LinkCountsAsync(s.Tenant), c => Assert.Equal(0, c));
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Hazard", "HZ-106")]
    public async Task REQ702_the_link_audit_names_the_operator_and_the_link_record_and_holds_no_patient()
    {
        var s = await SetUpReceptionAsync();
        var (admin, adminStaff) = await AdminAsync(s);
        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode1);
        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode2, "架空の理由：振り直し");
        await LinkDepartmentOkAsync(admin, s.Diabetes, DiabetesReceiptCode);

        foreach (var (action, table) in new[] { ("billing_link.physician_linked", "physician_link"), ("billing_link.department_linked", "department_link") })
        {
            // 対象は足した対応の記録（付け替えの理由・対象の職員や診療科は記録の行にある）。患者は持たない。操作した利用者は管理者。
            var mismatched = await AdminValueAsync<long>($"""
                SELECT count(*) FROM audit.audit_entry e
                WHERE e.tenant_id = @t AND e.action = @a
                  AND NOT (e.patient_id IS NULL AND e.target_type = @tt
                           AND EXISTS (SELECT 1 FROM billing_link.{table} l WHERE l.tenant_id = e.tenant_id AND l.id = e.target_id AND l.linked_by = @by)
                           AND e.actor_user_id = (SELECT user_id FROM access.staff WHERE id = @by))
                """, ("t", s.Tenant.Id), ("a", action), ("tt", table), ("by", adminStaff.StaffId));
            Assert.Equal(0L, mismatched);
        }

        Assert.Equal(2, await AuditCountAsync(s.Tenant, "billing_link.physician_linked"));
        Assert.Equal(1, await AuditCountAsync(s.Tenant, "billing_link.department_linked"));
        var reason = await AdminValueAsync<string>("SELECT reason FROM billing_link.physician_link WHERE tenant_id = @t AND replaces_link_id IS NOT NULL", ("t", s.Tenant.Id));
        Assert.Equal("架空の理由：振り直し", reason);
    }

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("架空の理由\n二行目")]
    [InlineData("架空の\u0000理由")]
    [InlineData("架空の\t理由")]
    [InlineData(null)] // 201 文字（下で作る）
    public async Task HZ106_a_replacement_reason_with_control_characters_or_over_200_characters_is_400_and_nothing_changes(string? reason)
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode1);
        await LinkDepartmentOkAsync(admin, s.Diabetes, DiabetesReceiptCode);
        var text = reason ?? new string('理', 201);

        Assert.Equal(HttpStatusCode.BadRequest, (await PostPhysicianLinkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode2, text)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostDepartmentLinkAsync(admin, s.Diabetes, "08", text)).StatusCode);
        Assert.All(await LinkCountsAsync(s.Tenant), c => Assert.Equal(1, c));

        // 200 文字ちょうどは通る（前後の空白は除く）
        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode2, "  " + new string('理', 200) + "　");
        Assert.Equal(200, (await AdminValueAsync<string>("SELECT reason FROM billing_link.physician_link WHERE tenant_id = @t AND replaces_link_id IS NOT NULL", ("t", s.Tenant.Id))).Length);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task REQ701_every_link_endpoint_is_401_for_a_visitor_who_is_not_logged_in_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var anonymous = NewBrowser();

        var responses = new[]
        {
            await anonymous.GetAsync(PhysicianLinks),
            await anonymous.GetAsync(DepartmentLinks),
            await PostPhysicianLinkAsync(anonymous, s.PhysicianStaff.StaffId, DoctorCode1),
            await PostDepartmentLinkAsync(anonymous, s.Diabetes, DiabetesReceiptCode),
        };

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        Assert.All(await LinkCountsAsync(s.Tenant), c => Assert.Equal(0, c));
    }

    [Theory]
    [Trait("Req", "REQ-501-1")]
    // 受付時刻は分の単位（秒を0）にする（billing-link-m3.md 6.2.1。#429 で「秒まで」から変えた。日付をまたぐ・+9 時間の確かめはそのまま）。
    [InlineData("2026-12-08T14:59:59.999Z", "23:59:00")] // 東京の 23:59（秒は0）
    [InlineData("2026-12-08T15:00:00Z", "00:00:00")] // 東京では翌日の 0 時
    [InlineData("2026-12-08T00:00:17.5+09:00", "00:00:00")]
    [InlineData("2026-06-30T23:55:17Z", "08:55:00")] // 夏でも +9 時間（日本は夏時間がない）
    public void REQ501_1_the_visit_time_is_the_accept_time_in_tokyo_to_the_second_even_across_midnight(string acceptedAt, string expected)
    {
        var accepted = DateTimeOffset.Parse(acceptedAt, System.Globalization.CultureInfo.InvariantCulture);

        var time = Zero.Modules.BillingLink.BillingOperations.VisitTimeOf(accepted);

        Assert.Equal(expected, time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
    }
}
