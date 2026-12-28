using System.Net;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 登録したばかりで資格情報のない医師を、受付と予約の担当には選べること（#84。docs/specs/staff-administration.md 15節、【相談への答え】（2026-12-28）の1）。
/// 着任の前に予約の担当を決めるため。検査結果の確認者だけは選べなくする（<c>Orders/Issue84ReviewerWhoCannotLogInTests</c>）ので、同じ読みを変えて、こちらまで選べなくしないことを見る。
/// 今も成り立っているので、<c>Status=Pending</c> を付けない。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84NotIssuedPhysicianTests : AppointmentTestBase
{
    [Fact]
    [Trait("Req", "SA-7")]
    public async Task SA7_a_physician_without_credentials_yet_can_be_the_attending_physician_of_a_visit_and_of_an_appointment()
    {
        const string UserId = "test-doctor-84";
        var s = await SetUpReceptionAsync();
        var (admin, _) = await LoginStaffAsync(s.Tenant, "test-admin-01", "架空 管理一", Role.Admin);
        await StaffApproval.AllowSelfApprovalInDbAsync(Root, s.Tenant.Id);
        using (var registered = await StaffRegistration.SendAsync(admin, StaffRegistration.Body(UserId, "架空 医師八四", Guid.NewGuid(), Role.Physician)))
            Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var newcomer = await StaffRegistration.GetAsync(Root, s.Tenant.Id, UserId);
        Assert.Equal(("physician", StaffRegistration.NotIssued), (newcomer.Roles, newcomer.CredentialStatus));
        var (patient, _) = await RegisterOkAsync(s.Clerk, Person(1));

        using (var options = await s.Clerk.GetAsync("/api/reception/options"))
        {
            Assert.Equal(HttpStatusCode.OK, options.StatusCode);
            Assert.Contains(newcomer.StaffId.ToString(), (await JsonOf(options))!["physicians"]!.AsArray().Select(p => (string?)p!["staffId"]));
        }

        var visit = await GetEncounterAsync(s.Clerk, await CreateOkAsync(s.Clerk, CreateBody(patient, s, physician: newcomer.StaffId)));
        Assert.Equal(newcomer.StaffId.ToString(), (string?)visit["attendingPhysician"]!["staffId"]);
        var appointment = await CreateApptOkAsync(s.Clerk, ApptBody(patient, s, (await ServerTodayAsync(s.Clerk)).AddDays(7), physician: newcomer.StaffId));
        Assert.Equal(newcomer.StaffId.ToString(), (string?)(await GetApptOkAsync(s.Clerk, appointment.Id, patient))["attendingPhysician"]!["staffId"]);
    }
}
