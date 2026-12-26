using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 停止・無効の医師が、新しい受付の担当の候補に出ず、過去の記録の表示名は残ること（#84 の実装A。SA-7 のうち受付の候補と職員の名簿の口、SA-4 の表示名。
/// docs/specs/staff-administration.md 4.1・15）。実装前の受入テスト。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "84")]
public sealed class Issue84StoppedPhysicianReceptionTests : ReceptionTestBase
{
    [Theory]
    [InlineData(StaffUsage.Suspended)]
    [InlineData(StaffUsage.Disabled)]
    [Trait("Req", "SA-7")]
    [Trait("Req", "SA-4")]
    public async Task SA7_SA4_a_stopped_physician_is_not_offered_or_accepted_for_a_new_visit_while_the_name_on_the_existing_visit_remains(string status)
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await LoginStaffAsync(s.Tenant, "test-admin-01", "架空 管理一", Role.Admin);
        var (_, other) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        var (patient, _) = await RegisterOkAsync(s.Clerk, Person(1));
        var stopped = s.PhysicianStaff;
        var existing = await CreateOkAsync(s.Clerk, CreateBody(patient, s, physician: stopped.StaffId));
        Assert.Contains(stopped.StaffId, await CandidatesAsync(s.Clerk)); // 止める前は候補に出る

        if (status == StaffUsage.Suspended) await StaffUsage.SuspendOkAsync(Root, admin, stopped.StaffId);
        else await StaffUsage.DisableOkAsync(Root, admin, stopped.StaffId);

        var candidates = await CandidatesAsync(s.Clerk);
        Assert.DoesNotContain(stopped.StaffId, candidates);
        Assert.Contains(other.StaffId, candidates);
        var (patient2, _) = await RegisterOkAsync(s.Clerk, Person(2));
        var before = await CountEncountersAsync(s.Tenant);
        using (var refused = await CreateAsync(s.Clerk, CreateBody(patient2, s, physician: stopped.StaffId))) Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode); // 古い画面から送った
        Assert.Equal(before, await CountEncountersAsync(s.Tenant));

        // 前からある受付の担当の表示名は残る（SA-4）
        var physician = (await GetEncounterAsync(s.Clerk, existing))["attendingPhysician"]!;
        Assert.Equal((stopped.StaffId.ToString(), stopped.User.DisplayName), ((string)physician["staffId"]!, (string)physician["displayName"]!));

        if (status != StaffUsage.Suspended) return;
        await StaffUsage.ResumeOkAsync(Root, admin, stopped.StaffId); // 停止を解くと、候補に戻る
        Assert.Contains(stopped.StaffId, await CandidatesAsync(s.Clerk));
        await CreateOkAsync(s.Clerk, CreateBody(patient2, s, physician: stopped.StaffId));
    }

    [Theory]
    [InlineData(StaffUsage.Suspended)]
    [InlineData(StaffUsage.Disabled)]
    [Trait("Req", "SA-7")]
    [Trait("Req", "SA-4")]
    public async Task SA7_SA4_the_staff_directory_treats_a_stopped_physician_as_unavailable_but_keeps_the_name_and_the_roles_of_the_time(string status)
    {
        // ほかのモジュールが読む公開の口（15節の表）。HasPhysicianRoleAsync はまだないので反射で呼ぶ。
        var s = await SetUpReceptionAsync();
        var (admin, _) = await LoginStaffAsync(s.Tenant, "test-admin-01", "架空 管理一", Role.Admin);
        var stopped = new StaffId(s.PhysicianStaff.StaffId);
        var clerk = new StaffId(s.ClerkStaffId);
        var when = DateTimeOffset.UtcNow;
        await InDirectoryAsync(s.Tenant, async directory => // 対照：止める前
        {
            Assert.Contains(await directory.ListActivePhysiciansAsync(Ct), p => p.StaffId == stopped);
            Assert.True(await directory.IsActivePhysicianAsync(stopped, Ct));
            Assert.True(await directory.CanStaffPerformAsync(stopped, Operation.CareTaskHandle, Ct));
        });

        if (status == StaffUsage.Suspended) await StaffUsage.SuspendOkAsync(Root, admin, stopped.Value);
        else await StaffUsage.DisableOkAsync(Root, admin, stopped.Value);

        await InDirectoryAsync(s.Tenant, async directory =>
        {
            Assert.DoesNotContain(await directory.ListActivePhysiciansAsync(Ct), p => p.StaffId == stopped);
            Assert.False(await directory.IsActivePhysicianAsync(stopped, Ct));
            Assert.False(await directory.CanStaffPerformAsync(stopped, Operation.CareTaskHandle, Ct));
            Assert.DoesNotContain(await directory.ListStaffWithOperationAsync(Operation.CareTaskHandle, Ct), p => p.StaffId == stopped);
            Assert.Contains(await directory.ListStaffWithOperationAsync(Operation.CareTaskHandle, Ct), p => p.StaffId == clerk); // ほかの職員は変わらない
            Assert.False((await directory.GetStaffOperationStatesAsync([stopped, clerk], Operation.CareTaskHandle, Ct)).GetValueOrDefault(stopped));
            Assert.True((await directory.GetStaffOperationStatesAsync([stopped, clerk], Operation.CareTaskHandle, Ct))[clerk]);
            Assert.Equal(s.PhysicianStaff.User.DisplayName, (await directory.GetDisplayNamesAsync([stopped], Ct))[stopped]);
            Assert.Equal("physician", Assert.Single(Assert.Single(await directory.GetRolesAtAsync([(stopped, when)], Ct))));
            Assert.True(await HasPhysicianRoleAsync(directory, stopped));
            Assert.False(await HasPhysicianRoleAsync(directory, clerk));
        });
    }

    [Fact]
    [Trait("Req", "SA-7")]
    [Trait("Req", "SA-9")]
    public async Task SA7_SA9_the_physician_role_of_another_tenant_is_not_visible_through_the_new_directory_method()
    {
        var s = await SetUpReceptionAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await InDirectoryAsync(s.Tenant, async directory =>
        {
            Assert.True(await HasPhysicianRoleAsync(directory, new StaffId(s.PhysicianStaff.StaffId)));
            Assert.False(await HasPhysicianRoleAsync(directory, new StaffId(other.PhysicianStaff.StaffId)));
            Assert.False(await HasPhysicianRoleAsync(directory, new StaffId(Guid.NewGuid())));
        });
    }

    private static async Task<IReadOnlyList<Guid>> CandidatesAsync(Browser browser)
    {
        using var response = await browser.GetAsync("/api/reception/options");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!["physicians"]!.AsArray().Select(p => Guid.Parse((string)p!["staffId"]!)).ToList();
    }

    private async Task InDirectoryAsync(TestTenant tenant, Func<IStaffDirectory, Task> act)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        await act(scope.ServiceProvider.GetRequiredService<IStaffDirectory>());
        await unitOfWork.RollbackAsync(Ct);
    }

    /// <summary>設計メモ 15節の HasPhysicianRoleAsync（医師の職種があるか。利用状態は見ない）。引数の並びはほかの口と同じ（職員、取り消し）と置いた。</summary>
    private static async Task<bool> HasPhysicianRoleAsync(IStaffDirectory directory, StaffId staff)
    {
        var method = typeof(IStaffDirectory).GetMethod("HasPhysicianRoleAsync", BindingFlags.Public | BindingFlags.Instance);
        Assert.True(method is not null, "IStaffDirectory に HasPhysicianRoleAsync がない");
        return await (Task<bool>)method.Invoke(directory, [staff, Ct])!;
    }
}
