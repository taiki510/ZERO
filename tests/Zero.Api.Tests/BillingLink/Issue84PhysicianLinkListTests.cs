using System.Net;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 医師の対応の一覧に足した利用者IDと利用状態の、項目の名前と読める職種（#84 の実装A。docs/specs/staff-administration.md 15節・21.1）。実装者が書いた。
/// 一覧を読めるのは billing.operate.view の職種（医事・医師・看護師）で、対応づける管理者は、管理者の職種だけでは読めない（#427 からの決まり。#84 では変えない）。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84PhysicianLinkListTests : Issue427Base
{
    [Theory]
    [InlineData(StaffUsage.Suspended)]
    [InlineData(StaffUsage.Disabled)]
    [Trait("Req", "SA-71")]
    public async Task The_list_read_by_the_clerk_names_the_login_id_and_the_usage_status_of_each_physician_with_the_same_name(string status)
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        var stopped = (await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician)).Staff;
        var current = (await LoginStaffAsync(s.Tenant, "test-user-13", "架空 医師二", Role.Physician)).Staff;
        await LinkPhysicianOkAsync(admin, stopped.StaffId, DoctorCode1);
        await LinkPhysicianOkAsync(admin, current.StaffId, DoctorCode2);
        if (status == StaffUsage.Suspended) await StaffUsage.SuspendOkAsync(Root, admin, stopped.StaffId);
        else await StaffUsage.DisableOkAsync(Root, admin, stopped.StaffId);

        var items = await ItemsAsync(await s.Clerk.GetAsync(PhysicianLinks));
        (string?, string?) Of(TestStaff staff)
        {
            var row = Assert.Single(items, r => Guid.Parse((string)r!["staffId"]!) == staff.StaffId)!;
            return ((string?)row["userId"], (string?)row["usageStatus"]);
        }

        Assert.Equal(("test-user-12", status), Of(stopped));
        Assert.Equal(("test-user-13", StaffUsage.Active), Of(current));
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(PhysicianLinks)).StatusCode);
    }
}
