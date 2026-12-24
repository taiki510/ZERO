using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 「次回の目安」による抽出（#561）の受入試験：DB の制約（設計メモ 6.1）。実装前の受入テスト。
/// API で作った正しい行を写し、列だけを変えて入れる。正しい組への変更が入ること（対照）を先に確かめるので、別の理由で拒まれて通ることがない。
/// 行のある DB への移行の試験は、実装者が足す（設計メモ 9.2）。
/// </summary>
[Trait("Issue", "561")]
[Trait("Status", "Pending")]
public sealed class Issue561DatabaseTests : Issue561Base
{
    private const string Check = PostgresErrorCodes.CheckViolation;
    private const string Unique = PostgresErrorCodes.UniqueViolation;

    private async Task<string?> CloneAsync(string table, string where, Guid key, params (string Column, JsonNode? Value)[] changes)
    {
        var o = new JsonObject();
        foreach (var (column, value) in changes) o[column] = value;
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"INSERT INTO care.{table} SELECT (jsonb_populate_record(x, @c::jsonb)).* FROM care.{table} x WHERE {where} LIMIT 1", connection);
        command.Parameters.AddWithValue("c", o.ToJsonString());
        command.Parameters.AddWithValue("k", key);
        try
        {
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }

    private static JsonNode NewId() => Guid.NewGuid().ToString();

    [Fact]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-202")]
    public async Task Db_keeps_the_guide_condition_and_its_basis_together_with_a_reference_and_one_row_per_task()
    {
        var (_, task) = await PickedByGuideAsync();
        Task<string?> Reason(params (string, JsonNode?)[] changes) => CloneAsync("task_trigger", "task_id = @k", task, changes);

        // 対照：正しい別の条件の行なら2行目が入る
        Assert.Null(await Reason(("seq", 2), ("condition_kind", "since_last_visit"), ("reference_basis", "no_visit_in_lookback"), ("reference_ref", null)));

        Assert.Equal(Unique, await Reason(("seq", 3))); // C4 の2行目（同じ目安）
        Assert.Equal(Unique, await Reason(("seq", 4), ("reference_ref", "nv-other"), ("reference_date", "2026-11-30"))); // C4 の2行目（別の目安）
        Assert.Equal(Check, await Reason(("seq", 5), ("reference_basis", "last_visit")));
        Assert.Equal(Check, await Reason(("seq", 6), ("reference_basis", "appointment")));
        Assert.Equal(Check, await Reason(("seq", 7), ("reference_basis", "lab_order")));
        Assert.Equal(Check, await Reason(("seq", 8), ("condition_kind", "since_last_visit")));
        Assert.Equal(Check, await Reason(("seq", 9), ("condition_kind", "appointment_overdue")));
        Assert.Equal(Check, await Reason(("seq", 10), ("condition_kind", "lab_order_without_result")));
        Assert.Equal(Check, await Reason(("seq", 11), ("elapsed_days", N - 1)));
    }

    /// <summary>参照のない C4 の行。上の試験では、同じ作業の C4 の2行目としても拒まれてしまうので、C4 の行のない作業に入れて確かめる。</summary>
    [Fact]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-202")]
    public async Task Db_refuses_a_guide_reason_without_a_reference()
    {
        var (_, task) = await PickedByNoShowAsync();
        Task<string?> Reason(JsonNode? reference, int seq) => CloneAsync("task_trigger", "task_id = @k", task,
            ("seq", seq), ("condition_kind", GuideCondition), ("reference_basis", GuideBasis), ("reference_ref", reference));
        Assert.Equal(Check, await Reason(null, 2));
        Assert.Null(await Reason("nv-1", 3)); // 対照：参照があれば入る
    }

    [Fact]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-219")]
    public async Task Db_allows_a_found_visit_or_booking_only_on_a_missed_visit_task_that_was_judged()
    {
        var (c, task) = await PickedByGuideAsync();
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 2, 20);
        await RunAsync(c);
        var lab = await OpenLabTaskAsync(c, 2);
        await CloseOkAsync(c, task, 1);
        await CloseOkAsync(c, lab, 2);
        Task<string?> Task(Guid source, JsonNode? found, string? state)
        {
            List<(string, JsonNode?)> changes = [("id", NewId()), ("visit_or_booking_found", found), ("last_match_state", state)];
            if (state is null) changes.Add(("last_run_id", null)); // 印と実行は、必ず組（前からある CHECK）
            return CloneAsync("task", "id = @k", source, [.. changes]);
        }

        foreach (var state in new[] { "matching", "no_longer_matching" }) // 対照
        {
            Assert.Null(await Task(task, true, state));
            Assert.Null(await Task(task, false, state));
        }

        foreach (var state in new[] { "unreadable", "out_of_scope", null })
        {
            Assert.Null(await Task(task, false, state));
            Assert.Equal(Check, await Task(task, true, state)); // NULL の印でも拒む
        }

        Assert.Null(await Task(lab, false, "matching"));
        Assert.Equal(Check, await Task(lab, true, "matching"));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, await Task(task, null, "matching"));
        Assert.Equal("false", await Db("SELECT column_default FROM information_schema.columns WHERE table_schema='care' AND table_name='task' AND column_name='visit_or_booking_found'"));
    }

    [Fact]
    [Trait("Req", "NB-11")]
    public async Task Db_keeps_the_days_of_a_run_between_1_and_365_or_null()
    {
        var (c, _) = await PickedByGuideAsync();
        Task<string?> Run(JsonNode? days) => CloneAsync("extraction_run", "tenant_id = @k AND outcome = 'completed'", c.Tenant.Id, ("id", NewId()), ("next_visit_overdue_days", days));
        foreach (var ok in new int?[] { 1, 365, null }) Assert.Null(await Run(ok));
        foreach (var bad in new[] { 0, 366, -1 }) Assert.Equal(Check, await Run(bad));
    }
}
