using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Modules.CareSupport;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 検査漏れの抽出（#562）の受入試験：DB の制約（設計メモ 6節）と、継続管理の行がある DB への移行（10.3、lessons の #874）。実装前の受入テスト。
/// API で作った正しい行を写し、1つの列だけを変えて入れる。写しただけの行は入ること（対照）を先に確かめるので、別の理由で拒まれて通ることがない。
/// </summary>
[Trait("Issue", "562")]
[Trait("Status", "Pending")]
public sealed class Issue562DatabaseTests : Issue562Base
{
    private const string Check = "23514";
    private const string Unique = "23505";
    private const string ForeignKey = "23503";

    /// <summary>継続管理の、この変更より前の最後の移行。</summary>
    private const string PreviousMigration = "20261222214639_StillMatchingTaskOfSameEnrollment";

    private async Task<string?> StateAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }

    /// <summary>行を写し、指定した列だけを変えて入れる。拒まれたらその SQLSTATE、入ったら null。</summary>
    private Task<string?> CloneAsync(string table, string where, Guid key, JsonObject changes) =>
        StateAsync($"INSERT INTO care.{table} SELECT (jsonb_populate_record(x, @c::jsonb)).* FROM care.{table} x WHERE {where} LIMIT 1", ("c", changes.ToJsonString()), ("k", key));

    private static JsonObject With(params (string Column, JsonNode? Value)[] changes)
    {
        var o = new JsonObject();
        foreach (var (column, value) in changes) o[column] = value;
        return o;
    }

    private sealed record Rows(Ctx C, Guid Resolved, Guid Visit);

    /// <summary>「結果を確かめた」で閉じた検査漏れの作業と、その他で閉じた受診中断の作業（同じ患者）。</summary>
    private async Task<Rows> ClosedTasksAsync()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c, 42);
        await UseLabAsync(c);
        var order = await AddWithOverdueOrderAsync(c, 1, 50);
        await RunAsync(c);
        var lab = await OpenLabTaskAsync(c, 1);
        var visit = (await OpenTaskOrNullAsync(c, 1, VisitKind))!.Value;
        await PutSourceAsync(c, ReportResource("dr-1", 1, order, Today()));
        await RunAsync(c);
        await CloseOkAsync(c, lab, 1, "lab_resolved");
        await CloseOkAsync(c, visit, 1);
        return new Rows(c, lab, visit);
    }

    [Fact]
    [Trait("Req", "LM-9")]
    [Trait("Hazard", "HZ-230")]
    public async Task LM9_db_refuses_an_outcome_of_the_other_kind_an_unresolved_lab_resolved_and_lab_values_on_a_missed_visit_task()
    {
        var x = await ClosedTasksAsync();
        async Task<string?> Task(Guid source, params (string, JsonNode?)[] changes)
        {
            var o = With(changes);
            o["id"] = Guid.NewGuid().ToString();
            return await CloneAsync("task", "id = @k", source, o);
        }

        // 対照：写しただけ、正しい組への変更は入る
        Assert.Null(await Task(x.Resolved));
        Assert.Null(await Task(x.Visit));
        Assert.Null(await Task(x.Visit, ("outcome", "visit_confirmed")));
        Assert.Null(await Task(x.Resolved, ("outcome", "other"), ("lab_reasons_resolved", false), ("last_match_state", "matching"), ("lab_uncovered_count", 3)));

        Assert.Equal(Check, await Task(x.Visit, ("outcome", "lab_resolved")));
        Assert.Equal(Check, await Task(x.Resolved, ("outcome", "visit_confirmed")));
        Assert.Equal(Check, await Task(x.Resolved, ("lab_reasons_resolved", false))); // 済んだと確かめていない「結果を確かめた」
        Assert.Equal(Check, await Task(x.Resolved, ("outcome", "other"), ("last_match_state", "matching"))); // 済んだ印は「当たらなくなった」のときだけ
        Assert.Equal(Check, await Task(x.Resolved, ("lab_uncovered_count", -1)));
        Assert.Equal(Check, await Task(x.Visit, ("lab_uncovered_count", 1)));
        Assert.Equal(Check, await Task(x.Visit, ("lab_reasons_resolved", true), ("last_match_state", "no_longer_matching")));
        Assert.Equal(Check, await Task(x.Visit, ("fact_fingerprint", null))); // 受診中断は指紋が要る
        Assert.Equal(Check, await Task(x.Resolved, ("fact_fingerprint", "v1"))); // 検査漏れは指紋を持たない
        Assert.Equal(Check, await Task(x.Resolved, ("kind", "missed_unknown"), ("fact_fingerprint", "v1")));

        // 開いた作業を、確かめた印のないまま「結果を確かめた」で閉じる書き換えも拒む
        await AddWithOverdueOrderAsync(x.C, 2, 20);
        await RunAsync(x.C);
        var open = await OpenLabTaskAsync(x.C, 2);
        Assert.Equal(Check, await StateAsync("UPDATE care.task SET status='done', outcome='lab_resolved', closed_at=now(), closed_by=@s WHERE id=@i", ("i", open), ("s", x.C.NurseA.StaffId)));
        Assert.Equal("open", await TaskStatusAsync(x.C, open));
    }

    [Fact]
    [Trait("Req", "LM-9")]
    public async Task Db_keeps_the_condition_and_the_basis_of_a_reason_together_and_one_row_per_order()
    {
        var x = await ClosedTasksAsync();
        Task<string?> Reason(Guid task, params (string, JsonNode?)[] changes) => CloneAsync("task_trigger", "task_id = @k", task, With(changes));

        Assert.Null(await Reason(x.Resolved, ("seq", 2), ("reference_ref", "so-other"))); // 対照：別の指示なら2行目が入る
        Assert.Equal(Unique, await Reason(x.Resolved, ("seq", 3))); // 同じ指示の2行目
        Assert.Equal(Check, await Reason(x.Resolved, ("seq", 4), ("reference_ref", "so-x"), ("reference_basis", "last_visit")));
        Assert.Equal(Check, await Reason(x.Resolved, ("seq", 5), ("reference_ref", "so-y"), ("condition_kind", "since_last_visit")));
        Assert.Equal(Check, await Reason(x.Resolved, ("seq", 6), ("reference_ref", null)));
        Assert.Equal(Check, await Reason(x.Resolved, ("seq", 7), ("reference_ref", "so-z"), ("elapsed_days", 13)));
    }

    [Fact]
    [Trait("Req", "LM-8")]
    [Trait("Req", "LM-12")]
    public async Task Db_refuses_lab_counts_on_a_run_that_did_not_use_the_condition_or_that_failed()
    {
        var x = await ClosedTasksAsync();
        async Task<string?> Run(params (string, JsonNode?)[] changes)
        {
            var o = With(changes);
            o["id"] = Guid.NewGuid().ToString();
            return await CloneAsync("extraction_run", "tenant_id = @k AND outcome = 'completed' AND lab_overdue_days IS NOT NULL", x.C.Tenant.Id, o);
        }

        string[] counts = ["lab_created_count", "lab_already_open_count", "lab_suppressed_count", "lab_not_matching_count"];
        (string, JsonNode?)[] Zero(params (string, JsonNode?)[] more) => [.. counts.Select(k => (k, (JsonNode?)0)), .. more];
        Assert.Null(await Run(Zero()));
        Assert.Null(await Run(Zero(("lab_overdue_days", null))));
        foreach (var count in counts)
        {
            Assert.Null(await Run(Zero((count, 1)))); // 対照
            Assert.Equal(Check, await Run(Zero((count, -1))));
            Assert.Equal(Check, await Run(Zero((count, 1), ("lab_overdue_days", null))));
            Assert.Equal(Check, await Run(Zero(("outcome", "source_failed"), ("created_count", 0), ("already_open_count", 0), ("suppressed_count", 0), ("unreadable_count", 0),
                ("out_of_scope_count", 0), ("not_matching_count", 0), (count, 1))));
        }

        Assert.Equal(Check, await Run(Zero(("lab_overdue_days", 0))));
        Assert.Equal(Check, await Run(Zero(("lab_overdue_days", 181))));
        Assert.Null(await Run(Zero(("lab_overdue_days", 180))));
    }

    [Fact]
    [Trait("Req", "LM-7")]
    [Trait("Hazard", "HZ-224")]
    public async Task LM7_db_refuses_a_still_matching_mark_that_points_to_a_task_of_another_enrollment()
    {
        var c = await SetUpCareAsync();
        var b = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        foreach (var x in new[] { c, b })
        {
            await UseLabAsync(x);
            await AddWithOverdueOrderAsync(x, 1, 20);
            await RunAsync(x);
        }

        await AddWithOverdueOrderAsync(c, 2, 20);
        await RunAsync(c);
        var previous = await OpenLabTaskAsync(c, 1);
        var otherPatient = await OpenLabTaskAsync(c, 2);
        var otherTenant = await OpenLabTaskAsync(b, 1);
        await CloseAndEndOkAsync(c, previous, 1);
        Clock.Advance(TimeSpan.FromSeconds(1));
        await EnrollOkAsync(c, No(1));
        await RunAsync(c);
        var own = await OpenLabTaskAsync(c, 1);
        await CloseOkAsync(c, own, 1);
        Task<string?> Point(Guid task) => StateAsync(
            "UPDATE care.enrollment SET still_matching_closed_lab_task_id = @k WHERE tenant_id = @t AND patient_key_value = @v AND status = 'active'", ("k", task), ("t", c.Tenant.Id), ("v", No(1)));

        Assert.Null(await Point(own)); // 対照
        foreach (var task in new[] { previous, otherPatient, otherTenant }) Assert.Equal(ForeignKey, await Point(task));
        Assert.Equal(own, await StillMatchingLabAsync(c, 1));
    }

    /// <summary>
    /// 継続管理の行がある DB に移行を当てる：前からある作業・理由・抽出の実行・台帳の列が1つも変わらず、足した列は NULL・0・false になり、
    /// 閉じた作業の書き換えの禁止（トリガー）が移行の後も効き、開いていた作業は次の抽出で続けて使える。
    /// </summary>
    [Fact]
    [Trait("Req", "LM-13")]
    public async Task Migration_on_a_database_with_care_rows_keeps_every_existing_value_and_the_closed_task_guard()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c, 42);
        await PutSourceAsync(c, PatientResource(Pt(1), No(1)), VisitResource("enc-1", 1, Today().AddDays(-50)), PatientResource(Pt(2), No(2)), VisitResource("enc-2", 2, Today().AddDays(-50)));
        await EnrollOkAsync(c, No(1));
        await EnrollOkAsync(c, No(2));
        await RunAsync(c);
        var closed = (await OpenTaskOrNullAsync(c, 2, VisitKind))!.Value;
        await CloseOkAsync(c, closed, 2);
        await RunAsync(c);
        var open = (await OpenTaskOrNullAsync(c, 1, VisitKind))!.Value;

        var options = new DbContextOptionsBuilder<CareSupportDbContext>();
        CareSupportDbContext.Configure(options, Root.Database.OwnerConnectionString);
        await using var db = new CareSupportDbContext(options.Options);
        Assert.NotEqual(PreviousMigration, db.Database.GetMigrations().Last()); // この変更の移行がある
        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration, cancellationToken: Ct);
        string[] tables = ["enrollment", "task", "task_trigger", "extraction_run", "contact_attempt", "task_assignment"];
        var before = new Dictionary<string, List<string>>();
        foreach (var table in tables) before[table] = await RowsAsync(table);
        Assert.Equal((2, 2, 2), (before["task"].Count, before["enrollment"].Count, before["extraction_run"].Count));
        Assert.DoesNotContain("lab_", before["task"][0], StringComparison.Ordinal); // 前の形に戻っている

        await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);

        foreach (var table in tables)
        {
            var after = await RowsAsync(table);
            Assert.Equal(before[table].Count, after.Count);
            for (var i = 0; i < after.Count; i++)
            {
                var (b, a) = (JsonNode.Parse(before[table][i])!.AsObject(), JsonNode.Parse(after[i])!.AsObject());
                foreach (var (name, value) in b) Assert.True(a.ContainsKey(name) && JsonNode.DeepEquals(value, a[name]), $"{table} の {name} が変わった");
                foreach (var (name, value) in a.Where(p => !b.ContainsKey(p.Key)))
                    Assert.True(value is null || value.ToJsonString() is "0" or "false", $"{table} に足した {name} が {value?.ToJsonString()}");
            }
        }

        // 移行がトリガーを一時的に止めたなら、戻してあること（CHECK を満たす書き換えを、トリガーの理由で拒む）
        Assert.Equal("ZC001", await StateAsync("UPDATE care.task SET close_note = '書き換え' WHERE id = @i", ("i", closed)));
        AdvanceDays(1);
        await RunAsync(c);
        Assert.Equal(open, await OpenTaskOrNullAsync(c, 1, VisitKind));
    }

    private Task<List<string>> RowsAsync(string table) => QueryAsync($"SELECT to_jsonb(x)::text AS r FROM care.{table} x ORDER BY r");
}
