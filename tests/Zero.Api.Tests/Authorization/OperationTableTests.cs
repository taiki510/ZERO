using Zero.Api.Tests.Auth;
using System.Net;

namespace Zero.Api.Tests.Authorization;

/// <summary>
/// REQ-701 の1（表の「×」の操作は、APIを直接呼んでも拒まれる。表のすべての行）、表の「○」「閲」「△」の既定、
/// NFR-008 の2（権限のない操作はAPIでも拒否される）。実装より先に qa が書いた（#85）。
/// </summary>
public sealed class OperationTableTests : AuthzTestBase
{
    private async Task<(Browser Browser, TestStaff Staff)> StaffWithAsync(Role role)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        return await LoggedInAsync(tenant, "test-" + RoleNames.Of(role) + "-01", role);
    }

    [Fact]
    [Trait("Req", "REQ-701-1")]
    public void REQ701_1_the_probe_table_in_these_tests_covers_every_row_of_the_requirement_table()
    {
        // 試験の表の写しが、要求の表の行数（34行。#87 で患者の検索・基本情報の閲覧の行を、#273 で継続管理の4行を足した。限定つきの欄を別の行に分けた分を含む）より減っていないこと。
        // 行を減らす変更は、この数も変える必要があり、レビューで目に入る。
        Assert.Equal(39, Req701Table.Rows.Count); // #550 で文書の2行（document.write・document.print）と、記録の版の印刷（record.version.print）の行を足した。 #470 で「病名を見る」（disease.read）の行を足した
        Assert.Equal(Req701Table.Rows.Count, Req701Table.Rows.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(Req701Table.ForbiddenCells), MemberType = typeof(Req701Table))]
    [Trait("Req", "REQ-701-1")]
    [Trait("Req", "NFR-008-2")]
    public async Task REQ701_1_an_operation_marked_x_view_only_or_by_setting_is_refused_when_the_api_is_called_directly(string operationId, Role role)
    {
        var (browser, _) = await StaffWithAsync(role);

        using var response = await CallAsync(browser, operationId);

        await AssertForbiddenAsync(response, $"{RoleNames.Of(role)} が {operationId}");
        Assert.DoesNotContain(operationId, ProbeHits); // 拒むだけでなく、操作の中身が動いていない
    }

    [Theory]
    [MemberData(nameof(Req701Table.AllowedCells), MemberType = typeof(Req701Table))]
    [Trait("Req", "REQ-701-1")]
    public async Task REQ701_1_an_operation_marked_o_is_allowed_so_that_refusing_everything_does_not_pass_the_x_tests(string operationId, Role role)
    {
        var (browser, _) = await StaffWithAsync(role);

        using var response = await CallAsync(browser, operationId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(operationId, ProbeHits);
    }

    [Theory]
    [MemberData(nameof(Req701Table.ViewOnlyCells), MemberType = typeof(Req701Table))]
    [Trait("Req", "REQ-701-1")]
    public async Task REQ701_1_view_only_can_read_but_cannot_write(string operationId, Role role)
    {
        var (browser, _) = await StaffWithAsync(role);
        var row = Req701Table.Find(operationId);

        using var view = await CallAsync(browser, row.ViewId);
        using var write = await CallAsync(browser, row.Id);

        Assert.Equal(HttpStatusCode.OK, view.StatusCode);
        await AssertForbiddenAsync(write, $"{RoleNames.Of(role)} が {operationId} を書く");
    }

    [Theory]
    [MemberData(nameof(Req701Table.BySettingCells), MemberType = typeof(Req701Table))]
    [Trait("Req", "REQ-701-1")]
    [Trait("Req", "NFR-008-3")]
    public async Task REQ701_1_an_operation_marked_delta_is_refused_by_default_and_allowed_only_after_the_clinic_widens_it(string operationId, Role role)
    {
        var row = Req701Table.Find(operationId);
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (approver, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var (browser, _) = await LoggedInAsync(tenant, "test-" + RoleNames.Of(role) + "-01", role);

        using var before = await CallAsync(browser, operationId);
        await AssertForbiddenAsync(before, "設定を足す前");

        // 広げるのは、別の管理者が承認したとき（#84 の実装F）。申請しただけでは、まだ拒まれる。
        using var requested = await PutSettingAsync(admin, row.SettingKey!, new[] { RoleNames.Of(role) });
        using var waiting = await CallAsync(browser, operationId);
        await AssertForbiddenAsync(waiting, "申請しただけで、承認される前");
        Assert.DoesNotContain(operationId, ProbeHits);
        await ApproveSettingAsync(requested, approver);

        // 次の操作から効く（REQ-701 の3）。ログインし直さない。
        using var after = await CallAsync(browser, operationId);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Theory]
    [MemberData(nameof(Req701Table.AllRowIds), MemberType = typeof(Req701Table))]
    [Trait("Req", "REQ-701-1")]
    public async Task REQ701_1_every_operation_rejects_a_request_without_a_session_with_401(string operationId)
    {
        _ = NewBrowser(); // 起動
        var anonymous = NewBrowser();
        var row = Req701Table.Find(operationId);

        foreach (var id in new[] { row.Id, row.ViewId })
        {
            using var response = await CallAsync(anonymous, id);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Empty(ProbeHits);
    }

    [Fact]
    [Trait("Req", "REQ-701-1")]
    public async Task REQ701_1_an_operation_missing_from_the_table_is_refused_for_everyone_including_a_physician()
    {
        // 表に行がない操作（M3 以降の行が足される前）は、許す側ではなく拒む側に倒す。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, _) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician, Role.Admin);

        using var response = await physician.PostAsync(AuthzApi.UnlistedProbe, new { patientName = FictionalPatientName });

        await AssertForbiddenAsync(response, "表にない操作");
        Assert.DoesNotContain("unlisted", ProbeHits);
    }
}
