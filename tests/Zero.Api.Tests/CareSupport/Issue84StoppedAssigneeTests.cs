using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Access;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 停止・無効の職員が、継続管理の担当の候補に出ず、停止中に抽出された作業が担当なしで作られること（#84 の実装A。SA-7 のうち継続管理。
/// docs/specs/staff-administration.md 15、care-followup.md 6.8）。実装前の受入テスト。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "84")]
public sealed class Issue84StoppedAssigneeTests : CareTestBase
{
    [Theory]
    [InlineData(StaffUsage.Suspended)]
    [InlineData(StaffUsage.Disabled)]
    [Trait("Req", "SA-7")]
    public async Task SA7_a_stopped_member_is_neither_a_candidate_nor_assignable_and_the_current_assignment_is_shown_as_not_valid(string status)
    {
        var c = await SetUpCareAsync();
        var task = await OpenCase02TaskAsync(c, c.NurseB.StaffId);
        Assert.Equal(c.NurseB.StaffId, await AssigneeAsync(c, task)); // 対照：止める前に抽出した作業は主担当に付く
        Assert.Contains(c.NurseB.StaffId, await CandidatesAsync(c));
        Assert.True((bool)(await AssigneeInDetailAsync(c, task))["valid"]!);

        if (status == StaffUsage.Suspended) await StaffUsage.SuspendOkAsync(Root, await As(c.Admin), c.NurseB.StaffId);
        else await StaffUsage.DisableOkAsync(Root, await As(c.Admin), c.NurseB.StaffId);

        Assert.DoesNotContain(c.NurseB.StaffId, await CandidatesAsync(c));
        var assignee = await AssigneeInDetailAsync(c, task);
        Assert.Equal((c.NurseB.StaffId.ToString(), c.NurseB.User.DisplayName), ((string)assignee["staffId"]!, (string)assignee["displayName"]!)); // 名前は残る
        Assert.False((bool)assignee["valid"]!);

        using (var toNurseA = await AssignAsync(c, task, "P-0002", c.NurseA, by: c.NurseA)) Assert.True(toNurseA.IsSuccessStatusCode, $"割り当て直しが {(int)toNurseA.StatusCode}");
        using (var back = await AssignAsync(c, task, "P-0002", c.NurseB, by: c.NurseA)) StaffUsage.AssertRefused(back, "停止・無効の職員への割当");
        Assert.Equal(c.NurseA.StaffId, await AssigneeAsync(c, task));
    }

    [Fact]
    [Trait("Req", "SA-7")]
    public async Task SA7_a_task_extracted_while_the_primary_member_is_suspended_has_no_assignee_and_stays_so_after_the_resumption_until_reassigned()
    {
        // 解除しても主担当には戻らない（15節）。「担当なし」として一覧に残り、割り当て直せる。
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c, c.NurseB.StaffId);
        await StaffUsage.SuspendOkAsync(Root, await As(c.Admin), c.NurseB.StaffId);
        var d0 = Today();
        AdvanceDays(21);
        await PutSourceAsync(c, AppointmentResource("ap-2-28", "pt-2", "cancelled", d0.AddDays(28), cancelReason: "患者の都合"));
        AdvanceDays(21);
        await ExtractOkAsync(c);
        var task = await OpenTaskIdAsync(c, "P-0002");
        Assert.Null(await AssigneeAsync(c, task));
        Assert.True(ListHasTask(await ListTasksAsync(c, c.NurseA), task)); // 担当がなくても、開いた作業の一覧から消えない

        await StaffUsage.ResumeOkAsync(Root, await As(c.Admin), c.NurseB.StaffId);
        await ExtractOkAsync(c); // もう一度抽出しても、主担当は自動では付かない
        Assert.Equal(task, await OpenTaskIdAsync(c, "P-0002"));
        Assert.Null(await AssigneeAsync(c, task));

        using var assigned = await AssignAsync(c, task, "P-0002", c.NurseB, by: c.NurseA);
        Assert.True(assigned.IsSuccessStatusCode, $"解除の後の割当が {(int)assigned.StatusCode}");
        Assert.Equal(c.NurseB.StaffId, await AssigneeAsync(c, task));
    }

    private async Task<Guid?> AssigneeAsync(Ctx c, Guid task) => (Guid?)await Db("SELECT assignee_staff_id FROM care.task WHERE tenant_id = @t AND id = @i", ("t", c.Tenant.Id), ("i", task));

    private async Task<JsonNode> AssigneeInDetailAsync(Ctx c, Guid task)
    {
        using var response = await (await As(c.NurseA)).GetAsync($"{Care}/tasks/{task}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!["assignee"]!;
    }

    private async Task<IReadOnlyList<Guid>> CandidatesAsync(Ctx c)
    {
        using var response = await (await As(c.NurseA)).GetAsync($"{Care}/staff-candidates");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await JsonOf(response))!;
        var rows = body is JsonArray root ? root : body["items"]!.AsArray();
        return rows.Select(r => Guid.Parse((string)r!["staffId"]!)).ToList();
    }
}
