using System.Net;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 停止・無効の医師の受付を、診療した医師の符号でレセコンに送れること（#84 の実装A。SA-71。
/// docs/specs/staff-administration.md 15、#84 の実装Aへの申し送り）。実装前の受入テスト。
/// 対応の一覧に足す利用者IDと利用状態は、項目の名前が設計メモにないので、行の中に値が出ることだけを見る。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84StoppedPhysicianLinkTests : Issue427Base
{
    /// <summary>レセコンで使っていない符号（15節の手順で、古い職員を付け替える先）。模擬の相手は知らない。</summary>
    private const string UnusedCode = "D9999";

    private sealed record Scene(Setup S, Browser Admin, TestStaff AdminStaff, Browser Doctor, TestStaff DoctorStaff);

    private async Task<Scene> SceneAsync()
    {
        var s = await SetUpReceptionAsync();
        var (admin, adminStaff) = await AdminAsync(s);
        var (doctor, doctorStaff) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        await LinkDepartmentOkAsync(admin, s.Internal, InternalReceiptCode);
        await LinkDepartmentOkAsync(admin, s.Diabetes, DiabetesReceiptCode);
        return new Scene(s, admin, adminStaff, doctor, doctorStaff);
    }

    private static Task<Visit> VisitOfAsync(Scene x, int person, string external, TestStaff? doctor = null, Browser? browser = null) =>
        FinalizedVisitAsync(x.S, person, external, x.S.Diabetes, attendingPhysician: (doctor ?? x.DoctorStaff).StaffId, physicianBrowser: browser ?? x.Doctor);

    private Task<UsageState> StopAsync(Scene x, string status) =>
        status == StaffUsage.Suspended ? StaffUsage.SuspendOkAsync(Root, x.Admin, x.DoctorStaff.StaffId) : StaffUsage.DisableOkAsync(Root, x.Admin, x.DoctorStaff.StaffId);

    [Theory]
    [InlineData(StaffUsage.Suspended)]
    [InlineData(StaffUsage.Disabled)]
    [Trait("Req", "SA-71")]
    public async Task SA71_a_physician_stopped_before_the_link_can_be_linked_and_relinked_and_the_visit_is_sent_with_the_code(string status)
    {
        var x = await SceneAsync();
        var visit = await VisitOfAsync(x, 1, "000101");
        await StopAsync(x, status);

        using (var unlinked = await SubmitAsync(x.S.Clerk, visit.EncounterId, visit.PatientId))
        {
            Assert.Equal(HttpStatusCode.Conflict, unlinked.StatusCode);
            Assert.Equal(Problem("physician-link-missing"), await ProblemTypeAsync(unlinked));
        }

        await LinkPhysicianOkAsync(x.Admin, x.DoctorStaff.StaffId, DoctorCode1);
        await LinkPhysicianOkAsync(x.Admin, x.DoctorStaff.StaffId, DoctorCode2, "符号の誤りを直した（試験）"); // 付け替え
        Assert.Equal("accepted", Status(await SubmitOkAsync(x.S.Clerk, visit)));
        Assert.Equal(DoctorCode2, (await SubmissionRowAsync(visit.EncounterId))["physician_code"]);
        Assert.Equal(status, (await StaffUsage.StateAsync(Root, x.DoctorStaff.StaffId)).Status); // 対応づけで、利用状態は変わらない
    }

    [Theory]
    [InlineData(StaffUsage.Suspended)]
    [InlineData(StaffUsage.Disabled)]
    [Trait("Req", "SA-71")]
    public async Task SA71_the_link_list_shows_the_login_id_and_the_usage_status_so_two_physicians_with_the_same_name_can_be_told_apart(string status)
    {
        // 登録の誤りで登録し直すと、同じ氏名の職員が2人並ぶ。止めた方と今の方を取り違えて付け替えない（#84 の実装Aへの申し送り）。
        var x = await SceneAsync();
        var again = (await LoginStaffAsync(x.S.Tenant, "test-user-13", "架空 医師二", Role.Physician)).Staff;
        await LinkPhysicianOkAsync(x.Admin, x.DoctorStaff.StaffId, DoctorCode1);
        await LinkPhysicianOkAsync(x.Admin, again.StaffId, DoctorCode2);
        await StopAsync(x, status);

        // 一覧を読めるのは会計連携の操作の「閲」の職種（REQ-701 の表。管理者の職種だけの人は読めない）
        var rows = (await ItemsAsync(await x.S.Clerk.GetAsync(PhysicianLinks))).Select(r => r!.ToJsonString()).ToList();
        var stopped = Assert.Single(rows, r => r.Contains(x.DoctorStaff.StaffId.ToString(), StringComparison.OrdinalIgnoreCase));
        var current = Assert.Single(rows, r => r.Contains(again.StaffId.ToString(), StringComparison.OrdinalIgnoreCase));

        Assert.Contains("\"test-user-12\"", stopped, StringComparison.Ordinal);
        Assert.Contains($"\"{status}\"", stopped, StringComparison.Ordinal);
        Assert.Contains("\"test-user-13\"", current, StringComparison.Ordinal);
        Assert.Contains($"\"{StaffUsage.Active}\"", current, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nurse")]
    [InlineData("suspended-nurse")]
    [InlineData("other-tenant-physician")]
    [InlineData("other-tenant-suspended-physician")]
    [InlineData("nonexistent")]
    [Trait("Req", "SA-71")]
    [Trait("Req", "SA-9")]
    public async Task SA71_SA9_a_member_without_the_physician_role_or_of_another_tenant_is_still_400_and_nothing_is_linked(string who)
    {
        // 確かめを「利用状態を見ない」に緩めても、職種と医療機関の確かめは残る。
        var x = await SceneAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (otherAdmin, _) = await LoginStaffAsync(other.Tenant, "test-user-21", "架空 管理者二", Role.Admin);
        var (_, nurse) = await LoginStaffAsync(x.S.Tenant, "test-user-14", "架空 看護一", Role.Nurse);
        if (who == "suspended-nurse") await StaffUsage.SuspendOkAsync(Root, x.Admin, nurse.StaffId);
        if (who == "other-tenant-suspended-physician") await StaffUsage.SuspendOkAsync(Root, otherAdmin, other.PhysicianStaff.StaffId);
        var target = who switch
        {
            "nurse" or "suspended-nurse" => nurse.StaffId,
            "nonexistent" => Guid.Parse("d0000000-0000-4000-8000-0000000000d0"),
            _ => other.PhysicianStaff.StaffId,
        };
        await StaffUsage.SuspendOkAsync(Root, x.Admin, x.DoctorStaff.StaffId);
        await LinkPhysicianOkAsync(x.Admin, x.DoctorStaff.StaffId, DoctorCode2); // 対照：同じ画面から、停止中の医師には付けられる
        var before = await LinkCountsAsync(x.S.Tenant);

        using var response = await PostPhysicianLinkAsync(x.Admin, target, DoctorCode1);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await LinkCountsAsync(x.S.Tenant));
    }

    [Fact]
    [Trait("Req", "SA-71")]
    public async Task SA71_a_physician_registered_again_gets_the_same_code_by_the_procedure_of_chapter_15_and_the_export_can_be_imported()
    {
        // 15節の手順：古い職員の受付の送信が終わったのを確かめ、古い職員を使っていない符号に付け替えてから、新しい職員に同じコードを付ける。
        var x = await SceneAsync();
        await LinkPhysicianOkAsync(x.Admin, x.DoctorStaff.StaffId, DoctorCode1);
        var oldVisit = await VisitOfAsync(x, 1, "000101");
        Assert.Equal("accepted", Status(await SubmitOkAsync(x.S.Clerk, oldVisit)));
        await StopAsync(x, StaffUsage.Disabled);
        var (again, againStaff) = await LoginStaffAsync(x.S.Tenant, "test-user-13", "架空 医師二", Role.Physician);

        using (var tooEarly = await PostPhysicianLinkAsync(x.Admin, againStaff.StaffId, DoctorCode1)) // 先に付け替えないと、1つのコードが2人に付く
            await StaffUsage.AssertProblemAsync(tooEarly, HttpStatusCode.Conflict, "receipt-physician-code-in-use");
        await LinkPhysicianOkAsync(x.Admin, x.DoctorStaff.StaffId, UnusedCode, "登録し直したため（試験）");
        await LinkPhysicianOkAsync(x.Admin, againStaff.StaffId, DoctorCode1);

        var newVisit = await VisitOfAsync(x, 2, "000102", againStaff, again);
        Assert.Equal("accepted", Status(await SubmitOkAsync(x.S.Clerk, newVisit)));
        Assert.Equal(DoctorCode1, (await SubmissionRowAsync(newVisit.EncounterId))["physician_code"]);
        Assert.Equal(DoctorCode1, (await SubmissionRowAsync(oldVisit.EncounterId))["physician_code"]); // 送った時の符号は変わらない

        // その書き出しを、空の DB に取り込める（無効の医師の対応づけの行を、取り込みの検査が拒まない）
        await AssertImportableAsync(x, x.DoctorStaff.StaffId, UnusedCode, StaffUsage.Disabled);
    }

    [Fact]
    [Trait("Req", "SA-71")]
    public async Task SA71_the_export_of_a_link_made_while_the_physician_was_suspended_can_be_imported()
    {
        var x = await SceneAsync();
        await StopAsync(x, StaffUsage.Suspended);
        await LinkPhysicianOkAsync(x.Admin, x.DoctorStaff.StaffId, DoctorCode2);
        await AssertImportableAsync(x, x.DoctorStaff.StaffId, DoctorCode2, StaffUsage.Suspended);
    }

    private async Task AssertImportableAsync(Scene x, Guid staffId, string code, string status)
    {
        var parent = Directory.CreateTempSubdirectory("zero-export-");
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        await using var target = new TargetSite(root, Clock);
        try
        {
            var folder = Path.Combine(parent.FullName, "out");
            var (exported, _) = await TenantExportTestBase.RunAsync(Root.Database, "", "--export-tenant", x.S.Tenant.Code, folder);
            Assert.Equal(0, exported);
            Assert.Equal(0, (await TenantExportTestBase.RunAsync(root.Database, "", "--migrate")).Exit);
            var (imported, output) = await ImportAsync(target, folder);
            Assert.True(imported == 0, $"取り込みが失敗：{output}");
            const string Sql = "SELECT receipt_physician_code FROM billing_link.physician_link_current WHERE staff_id = @s";
            Assert.Equal(code, await StaffUsage.ScalarAsync(root, Sql, ("s", staffId)));
            Assert.Equal(status, (await StaffUsage.StateAsync(root, staffId)).Status);
        }
        finally
        {
            parent.Delete(recursive: true);
        }
    }
}
