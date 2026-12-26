using System.Net;
using Zero.Api.Tests.Access;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 確認する医師が停止・無効になった検査結果が、埋もれずに未確認の一覧の先頭に出ること（#84 の実装A。SA-7 のうち LV-10。
/// docs/specs/staff-administration.md 15、lab-results-review.md 10.1 の LV-10、HZ-527）。実装前の受入テスト。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "84")]
public sealed class Issue84StoppedReviewerTests : Issue534LabReviewTestBase
{
    [Theory]
    [InlineData(StaffUsage.Suspended)]
    [InlineData(StaffUsage.Disabled)]
    [Trait("Req", "SA-7")]
    [Trait("Req", "REQ-604-1")]
    [Trait("Hazard", "HZ-527")]
    public async Task SA7_LV10_a_report_whose_reviewer_is_stopped_is_reviewer_active_false_listed_first_counted_and_reviewable_by_another_physician(string status)
    {
        var v = await LvSetupAsync();
        var active = await LinkedReportAsync(v, "S84-ACT");
        await ShiftLinkedAtAsync(active, 3); // 古いほうを先に並べる条件より、使えない医師を先にする
        var stopped = await ManualLinkedReportAsync(v, "S84-STOP");
        AssertSuccess(await UnlinkAsync(v.S.Clerk, stopped, 1, v.C.P1));
        AssertSuccess(await LinkAsync(v.S.Clerk, stopped, v.C.P1, await DemographicsVersionOfAsync(v.S.Clerk, v.C.P1), 2, null, v.DoctorBStaff.StaffId));
        Assert.Equal(0, (int)(await PendingOkAsync(v.DoctorA, "all"))["reviewerInactiveCount"]!); // 対照

        if (status == StaffUsage.Suspended) await StaffUsage.SuspendOkAsync(Root, v.Admin, v.DoctorBStaff.StaffId);
        else await StaffUsage.DisableOkAsync(Root, v.Admin, v.DoctorBStaff.StaffId);

        var list = await PendingOkAsync(v.DoctorA, "all");
        var items = Items(list);
        Assert.Equal(stopped, (string)items[0]["reportId"]!);
        Assert.False((bool)items.Single(i => (string)i["reportId"]! == stopped)["reviewerActive"]!);
        Assert.True((bool)items.Single(i => (string)i["reportId"]! == active)["reviewerActive"]!);
        Assert.Equal(1, (int)list["reviewerInactiveCount"]!);
        Assert.Equal(1, (int)(await PendingCountOkAsync(v.DoctorA))["reviewerInactive"]!);

        if (status == StaffUsage.Suspended)
        {
            await StaffUsage.ResumeOkAsync(Root, v.Admin, v.DoctorBStaff.StaffId); // 停止を解けば、印は消える
            Assert.Equal(0, (int)(await PendingOkAsync(v.DoctorA, "all"))["reviewerInactiveCount"]!);
            return;
        }

        await ReviewCurrentOkAsync(v.DoctorA, stopped, v.C.P1);
        Assert.Equal(0, (int)(await PendingOkAsync(v.DoctorA, "all"))["reviewerInactiveCount"]!);
    }

    [Fact]
    [Trait("Req", "SA-7")]
    public async Task SA7_a_report_cannot_be_assigned_to_a_suspended_physician()
    {
        // 新しい確認者の候補に出さない（4.1 の表）。画面が古いまま送っても、停止中の医師には結び付かない。
        var v = await LvSetupAsync();
        var report = await ManualLinkedReportAsync(v, "S84-NEW");
        AssertSuccess(await UnlinkAsync(v.S.Clerk, report, 1, v.C.P1));
        await StaffUsage.SuspendOkAsync(Root, v.Admin, v.DoctorBStaff.StaffId);

        using var response = await LinkAsync(v.S.Clerk, report, v.C.P1, await DemographicsVersionOfAsync(v.S.Clerk, v.C.P1), 2, null, v.DoctorBStaff.StaffId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(report, await PendingReportIdsAsync(v.DoctorA));
    }
}
