using System.Net;
using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 検査漏れの作業の閉じ方のうち、PR #1076 のレビューで足した実装者の試験。
/// 台帳の登録が終わった作業は「結果を確かめた」で閉じられない（臨床安全・コードの R3。docs/specs/missed-lab-follow-up.md 5.5）。
/// 取り違えた指示の作業を「その他」とメモで閉じると、拾い直さない（臨床安全の R4。HZ-228）。
/// </summary>
[Trait("Issue", "562")]
public sealed class Issue562CloseAfterEnrollmentEndedTests : Issue562Base
{
    /// <summary>結果が結び付き、抽出が「すべて済んだ」と確かめた開いた作業。</summary>
    private async Task<(Ctx C, Guid Task)> ResolvedTaskAsync()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var order = await AddWithOverdueOrderAsync(c, 1, 20);
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);
        await PutSourceAsync(c, ReportResource("dr-1", 1, order, Today().AddDays(-20)));
        await RunAsync(c);
        Assert.Equal(new Marks("no_longer_matching", true, 0), await MarksAsync(task));
        return (c, task);
    }

    [Fact]
    [Trait("Req", "LM-9")]
    [Trait("Hazard", "HZ-231")]
    public async Task A_task_whose_enrollment_ended_cannot_be_closed_as_resolved_even_while_the_mark_of_the_last_extraction_remains()
    {
        var (c, task) = await ResolvedTaskAsync();
        await EndEnrollmentOkAsync(c, 1);
        await PutSourceAsync(c, ReportResource("dr-1", 1, null, Today().AddDays(-20))); // 結果の結び付けも取り消された。抽出はまだ動いていない
        Assert.Equal(new Marks("no_longer_matching", true, 0), await MarksAsync(task)); // 印だけを見ると、閉じられてしまう
        var before = await SnapshotAsync(c);

        await AssertOutcomeNotAllowedAsync(await CloseAsync(c, task, No(1), c.NurseA, "lab_resolved"));

        Assert.Equal(before, await SnapshotAsync(c));
        await CloseOkAsync(c, task, 1, "other"); // ほかの閉じ方は、登録が終わっていても使える
    }

    [Fact]
    [Trait("Req", "LM-9")]
    [Trait("Hazard", "HZ-231")]
    public async Task An_enrollment_that_is_being_ended_while_the_task_is_closed_as_resolved_is_waited_for_and_the_close_is_rejected()
    {
        var (c, task) = await ResolvedTaskAsync();
        await using var holder = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await holder.OpenAsync(Ct);
        await using var tx = await holder.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand(
            "UPDATE care.enrollment SET status='ended', ended_at=now(), ended_by=@s, end_reason='transferred', version=version+1 WHERE tenant_id=@t AND patient_key_value=@v AND status='active'", holder, tx))
        {
            command.Parameters.AddWithValue("s", c.NurseB.StaffId);
            command.Parameters.AddWithValue("t", c.Tenant.Id);
            command.Parameters.AddWithValue("v", No(1));
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        var closing = Task.Run(() => CloseAsync(c, task, No(1), c.NurseA, "lab_resolved"), Ct);
        while (await Count("SELECT count(*) FROM pg_stat_activity a WHERE a.datname = current_database() AND @p = ANY(pg_blocking_pids(a.pid))", ("p", holder.ProcessID)) == 0)
        {
            if (closing.IsCompleted) Assert.Fail($"台帳を終える操作を待たずに閉じた（{(int)(await closing).StatusCode}）");
            await Task.Delay(20, Ct);
        }

        await tx.CommitAsync(Ct);
        await AssertOutcomeNotAllowedAsync(await closing);
        Assert.Equal("open", await TaskStatusAsync(c, task));
    }

    [Fact]
    [Trait("Req", "LM-7")]
    [Trait("Hazard", "HZ-228")]
    public async Task A_task_for_an_order_given_to_the_wrong_patient_closed_as_other_with_a_note_is_not_picked_again()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var wrong = await AddWithOverdueOrderAsync(c, 1, 20); // 別の患者のつもりで、この患者に確定した指示。書き手が不在で取り消せない
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);
        await AssertReasonOrdersAsync(task, wrong);

        const string Note = "別の患者と取り違えた指示。この患者には検査しない";
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, task, No(1), c.NurseA, "other", note: Note)).StatusCode);

        foreach (var days in new[] { 0, 1, 60 })
        {
            if (days > 0) AdvanceDays(days);
            await RunAsync(c);
            Assert.Empty(await OpenNumbersAsync(c));
            Assert.Equal(task, await StillMatchingLabAsync(c, 1)); // 黙って落とさず「閉じた後も」に出し続ける
        }

        Assert.Equal(1, await LabTaskCountAsync(c, 1));
        Assert.Equal(Note, (string?)JsonNode.Parse(await TaskRowAsync(task))!["close_note"]);
    }
}
