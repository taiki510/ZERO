using System.Net;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 診療支援層の書き出し・取り込み（#560）の実装で変えた、通常の書き込みの「閉じた日時」を直接確かめる試験（実装担当が足したもの。受入試験ではない）。
/// 閉じる・取り消すの closed_at は、その作業の前の割当（changed_at）・連絡の試み（recorded_at）より必ず後にする（CareTaskEndpoints.ClosedAtAsync）。
/// 取り込みは「閉じた後の割当・連絡」を時刻の比べ（&gt;）で拒む（tenant-export.md 17.5 の (B)）ので、通常の書き込みで作れる履歴が取り込めなくならないようにするため。
/// 試験の時計は止まっているので、同じ「いま」で割当→連絡→閉じるを続けると、変更の前は閉じた日時が割当より前になっていた。
/// </summary>
[Trait("Issue", "560")]
public sealed class Issue560ClosedAtImplementationTests : CareTestBase
{
    private const string Number = "P-0002";

    // timestamptz は UTC の DateTime として読まれる
    private static DateTimeOffset At(object? value) => new(DateTime.SpecifyKind((DateTime)value!, DateTimeKind.Utc));

    private async Task<(DateTimeOffset ClosedAt, DateTimeOffset LastAssigned, DateTimeOffset LastAttempt)> TimesAsync(Ctx c, Guid taskId)
    {
        var closedAt = At(await Db("SELECT closed_at FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        var assigned = At(await Db("SELECT max(changed_at) FROM care.task_assignment WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        var attempted = At(await Db("SELECT max(recorded_at) FROM care.contact_attempt WHERE tenant_id=@t AND task_id=@i AND entry_kind='attempt'", ("t", c.Tenant.Id), ("i", taskId)));
        return (closedAt, assigned, attempted);
    }

    [Fact]
    public async Task Close_at_the_same_instant_as_handover_and_contact_records_a_closed_time_after_both()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c, primaryStaff: c.NurseA.StaffId); // 抽出で看護師Aに自動の割当（時刻 T）
        var now = Clock.GetUtcNow();
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, taskId, Number, c.NurseB, c.NurseA)).StatusCode); // 同じ T の引継ぎ（T+1µs）
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskId, Number, c.NurseB)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, Number, c.NurseB)).StatusCode);
        Assert.Equal(now, Clock.GetUtcNow()); // 時計は進んでいない（同じ「いま」の続けての操作であることの確かめ）

        var (closedAt, lastAssigned, lastAttempt) = await TimesAsync(c, taskId);
        Assert.True(lastAssigned > now, "割当が「いま」より後になっていない（場面が狙いの分岐を通っていない）");
        Assert.True(closedAt > lastAssigned, $"閉じた日時 {closedAt:o} が最後の割当 {lastAssigned:o} より後でない");
        Assert.True(closedAt > lastAttempt, $"閉じた日時 {closedAt:o} が最後の連絡の試み {lastAttempt:o} より後でない");
    }

    [Fact]
    public async Task Cancel_at_the_same_instant_as_contact_and_handover_records_a_closed_time_after_both()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c, primaryStaff: c.NurseA.StaffId);
        var now = Clock.GetUtcNow();
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskId, Number, c.NurseA)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, taskId, Number, c.NurseB, c.NurseA)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelTaskAsync(c, taskId, Number, c.NurseA)).StatusCode);
        Assert.Equal(now, Clock.GetUtcNow());

        var (closedAt, lastAssigned, lastAttempt) = await TimesAsync(c, taskId);
        Assert.True(lastAssigned > now, "割当が「いま」より後になっていない（場面が狙いの分岐を通っていない）");
        Assert.True(closedAt > lastAssigned, $"取り消した日時 {closedAt:o} が最後の割当 {lastAssigned:o} より後でない");
        Assert.True(closedAt > lastAttempt, $"取り消した日時 {closedAt:o} が最後の連絡の試み {lastAttempt:o} より後でない");
    }
}
