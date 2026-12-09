using Npgsql;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #434（BL-8）の受入試験：DB の制約と権限（BL8-14。設計メモ billing-automation.md 8.2、ADR-0038 決定4）。
/// 実際の流れで作った行を管理用の接続で一時表に写し、1か所だけ変えて入れ直す（<see cref="Issue430Base.InsertCopyAsync"/>。#430・#431 と同じ）。
/// 新しい3つの表は、設計メモ 8.2 の列で直接入れる。NULL にできる列を NULL にした行と、CHECK の組の両側を当てる。
/// PostgreSQL は NOT NULL・CHECK → 一意 → 外部キーの順に確かめるので、通るはずの行（対照）は「CHECK・NOT NULL で拒まれない」ことを見る。
/// </summary>
public sealed class Issue434DatabaseTests : Issue434Base
{
    private static readonly string[] NotByCheck = [CheckViolation, NotNullViolation];

    /// <summary>保存点の中で入れて、通っても取り消す（対照の行が次の確かめの一意に当たらないように）。</summary>
    private static Task<string?> TryAndUndoAsync(NpgsqlConnection c, NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] parameters) =>
        SqlStateOfAsync(c, tx, $"SAVEPOINT qa434_try; {sql}; ROLLBACK TO SAVEPOINT qa434_try", parameters);

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_14_staff_rows_keep_staff_as_the_kind_and_the_staff_id()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyVisitAsync(s, 1);

        var submission = Assert.Single(await SubmissionsOfAsync(r.EncounterId));
        Assert.Equal(("staff", (Guid?)s.ClerkStaffId), (submission.RequestedByKind, submission.RequestedBy));
        var attempt = Assert.Single(await AttemptsOfAsync(id));
        Assert.Equal(("staff", (Guid?)s.ClerkStaffId), (attempt.Kind, attempt.StartedBy));
        await RunOkAsync(s.Clerk, r.R.Today);
        var run = Assert.Single(await RunsOfAsync(s.Tenant));
        Assert.Equal(("staff", (Guid?)s.ClerkStaffId), (run.Initiator, run.By));
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_14_the_submission_table_ties_the_requester_kind_to_the_staff_column()
    {
        var s = await SetUpReceptionAsync();
        var (_, id) = await BusyVisitAsync(s, 1);
        const string Table = "billing_link.submission";
        const string Where = "id = @s";
        const string Fresh = "id = gen_random_uuid(), idempotency_key = gen_random_uuid()";
        var p = ("s", (object?)Guid.Parse(id));

        var states = await AsAdminAsync(s.Tenant.Id, async (c, tx) => new Dictionary<string, string?>
        {
            ["staff-without-staff"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, requested_by = NULL", p),
            ["auto-with-staff"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, requested_by_kind = 'auto_on_finalize'", p),
            ["resend-kind-on-submission"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, requested_by_kind = 'auto_terminal_busy_resend', requested_by = NULL", p),
            ["scheduled-kind-on-submission"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, requested_by_kind = 'scheduled', requested_by = NULL", p),
            ["null-kind"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, requested_by_kind = NULL", p),
            ["auto-control"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, requested_by_kind = 'auto_on_finalize', requested_by = NULL", p),
        });

        Assert.Equal(CheckViolation, states["staff-without-staff"]);
        Assert.Equal(CheckViolation, states["auto-with-staff"]);
        Assert.Equal(CheckViolation, states["resend-kind-on-submission"]);
        Assert.Equal(CheckViolation, states["scheduled-kind-on-submission"]);
        Assert.Equal(NotNullViolation, states["null-kind"]);
        Assert.DoesNotContain(states["auto-control"], NotByCheck); // 同じ世代の一意（23505）には当たってよい
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_14_the_attempt_table_ties_the_starter_kind_to_the_staff_column_and_never_starts_with_an_automatic_resend()
    {
        var s = await SetUpReceptionAsync();
        var (_, id) = await BusyVisitAsync(s, 1);
        const string Table = "billing_link.submission_attempt";
        const string Where = "submission_id = @s AND attempt_number = 1";
        const string Fresh = "id = gen_random_uuid(), attempt_key = gen_random_uuid()";
        var p = ("s", (object?)Guid.Parse(id));

        var states = await AsAdminAsync(s.Tenant.Id, async (c, tx) => new Dictionary<string, string?>
        {
            ["staff-without-staff"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, attempt_number = 2, started_by = NULL", p),
            ["finalize-with-staff"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, attempt_number = 2, started_by_kind = 'auto_on_finalize'", p),
            ["resend-with-staff"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, attempt_number = 2, started_by_kind = 'auto_terminal_busy_resend'", p),
            ["resend-as-attempt-1"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, started_by_kind = 'auto_terminal_busy_resend', started_by = NULL", p),
            ["resend-as-inquiry"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, attempt_number = 2, mode = 'inquire', started_by_kind = 'auto_terminal_busy_resend', started_by = NULL", p),
            ["scheduled-kind"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, attempt_number = 2, started_by_kind = 'scheduled', started_by = NULL", p),
            ["null-kind"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, attempt_number = 2, started_by_kind = NULL", p),
            ["resend-control"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, attempt_number = 2, started_by_kind = 'auto_terminal_busy_resend', started_by = NULL", p),
            ["finalize-control"] = await InsertCopyAsync(c, tx, Table, Where, $"{Fresh}, attempt_number = 3, started_by_kind = 'auto_on_finalize', started_by = NULL", p),
        });

        foreach (var name in new[] { "staff-without-staff", "finalize-with-staff", "resend-with-staff", "resend-as-attempt-1", "resend-as-inquiry", "scheduled-kind" })
            Assert.True(states[name] == CheckViolation, $"{name}：期待 {CheckViolation}、実際 {states[name] ?? "通った"}");
        Assert.Equal(NotNullViolation, states["null-kind"]);
        Assert.DoesNotContain(states["resend-control"], NotByCheck);
        Assert.DoesNotContain(states["finalize-control"], NotByCheck);
    }

    [Fact]
    [Trait("Req", "REQ-504-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_14_the_reconciliation_run_table_ties_the_initiator_to_the_staff_column()
    {
        var s = await SetUpReceptionAsync();
        await RunOkAsync(s.Clerk, await DbTodayAsync());
        var runId = Assert.Single(await RunsOfAsync(s.Tenant)).Id;
        const string Table = "billing_link.reconciliation_run";
        const string Where = "id = @r";
        var p = ("r", (object?)runId);

        var states = await AsAdminAsync(s.Tenant.Id, async (c, tx) => new Dictionary<string, string?>
        {
            ["scheduled-with-staff"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid(), initiator = 'scheduled'", p),
            ["staff-without-staff"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid(), reconciled_by = NULL", p),
            ["finalize-initiator"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid(), initiator = 'auto_on_finalize', reconciled_by = NULL", p),
            ["null-initiator"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid(), initiator = NULL", p),
            ["scheduled-control"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid(), initiator = 'scheduled', reconciled_by = NULL", p),
        });

        Assert.Equal(CheckViolation, states["scheduled-with-staff"]);
        Assert.Equal(CheckViolation, states["staff-without-staff"]);
        Assert.Equal(CheckViolation, states["finalize-initiator"]);
        Assert.Equal(NotNullViolation, states["null-initiator"]);
        Assert.Null(states["scheduled-control"]);
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_14_the_job_table_keeps_one_job_per_encounter_and_its_columns_not_null()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        await RoundAsync(s);
        var job = await JobAsync(r.EncounterId) ?? throw new Xunit.Sdk.XunitException("仕事の行がない");
        const string Table = "billing_link.auto_send_request";
        const string Where = "id = @j";
        var p = ("j", (object?)(Guid)job["id"]!);

        var states = await AsAdminAsync(s.Tenant.Id, async (c, tx) => new Dictionary<string, string?>
        {
            ["second-job"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid()", p),
            ["bad-owner"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid(), encounter_id = gen_random_uuid(), owner = 'clinic'", p),
            ["null-patient"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid(), encounter_id = gen_random_uuid(), patient_id = NULL", p),
            ["null-visit-key"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid(), encounter_id = gen_random_uuid(), visit_idempotency_key = NULL", p),
            ["null-md-key"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid(), encounter_id = gen_random_uuid(), medical_data_idempotency_key = NULL", p),
            ["null-date"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid(), encounter_id = gen_random_uuid(), service_date = NULL", p),
            ["null-owner"] = await InsertCopyAsync(c, tx, Table, Where, "id = gen_random_uuid(), encounter_id = gen_random_uuid(), owner = NULL", p),
        });

        Assert.Equal(UniqueViolation, states["second-job"]);
        Assert.Equal(CheckViolation, states["bad-owner"]);
        foreach (var name in new[] { "null-patient", "null-visit-key", "null-md-key", "null-date", "null-owner" })
            Assert.True(states[name] == NotNullViolation, $"{name}：期待 {NotNullViolation}、実際 {states[name] ?? "通った"}");
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_14_the_job_outcome_ties_blocked_to_its_code_and_kind_and_allows_one_end_per_job()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        await RoundAsync(s);
        var jobId = (Guid)(await JobAsync(r.EncounterId))!["id"]!;
        const string Insert = "INSERT INTO billing_link.auto_send_outcome (tenant_id, request_id, outcome, blocked_code, blocked_kind, decided_at) VALUES (@t, @j, @o, @c, @k, now())";
        (string, object?)[] P(object? outcome, object? code, object? kind, Guid? job = null) =>
            [("t", s.Tenant.Id), ("j", job ?? jobId), ("o", outcome), ("c", code), ("k", kind)];

        var states = await AsAdminAsync(s.Tenant.Id, async (c, tx) => new Dictionary<string, string?>
        {
            ["blocked-without-code"] = await TryAndUndoAsync(c, tx, Insert, P("blocked", null, "medical_data")),
            ["blocked-without-kind"] = await TryAndUndoAsync(c, tx, Insert, P("blocked", "dose-not-convertible", null)),
            ["blocked-bad-code"] = await TryAndUndoAsync(c, tx, Insert, P("blocked", "Dose Not Convertible", "medical_data")),
            ["blocked-bad-kind"] = await TryAndUndoAsync(c, tx, Insert, P("blocked", "dose-not-convertible", "medical_data_deletion")),
            ["submitted-with-code"] = await TryAndUndoAsync(c, tx, Insert, P("submitted", "already-submitted", null)),
            ["withdrawn-with-kind"] = await TryAndUndoAsync(c, tx, Insert, P("withdrawn", null, "visit_registration")),
            ["unknown-outcome"] = await TryAndUndoAsync(c, tx, Insert, P("pending", null, null)),
            ["null-outcome"] = await TryAndUndoAsync(c, tx, Insert, P(null, null, null)),
            ["no-such-job"] = await TryAndUndoAsync(c, tx, Insert, P("expired", null, null, Guid.NewGuid())),
            ["submitted"] = await TryAndUndoAsync(c, tx, Insert, P("submitted", null, null)),
            ["superseded"] = await TryAndUndoAsync(c, tx, Insert, P("superseded", null, null)),
            ["expired"] = await TryAndUndoAsync(c, tx, Insert, P("expired", null, null)),
            ["withdrawn"] = await TryAndUndoAsync(c, tx, Insert, P("withdrawn", null, null)),
            ["blocked"] = await TryAndUndoAsync(c, tx, Insert, P("blocked", "dose-not-convertible", "medical_data")),
            ["second-end"] = await SqlStateOfAsync(c, tx, $"{Insert.Replace("@o", "'expired'", StringComparison.Ordinal)}; {Insert.Replace("@o", "'withdrawn'", StringComparison.Ordinal)}",
                ("t", s.Tenant.Id), ("j", jobId), ("c", null), ("k", null)),
        });

        foreach (var name in new[] { "blocked-without-code", "blocked-without-kind", "blocked-bad-code", "blocked-bad-kind", "submitted-with-code", "withdrawn-with-kind", "unknown-outcome" })
            Assert.True(states[name] == CheckViolation, $"{name}：期待 {CheckViolation}、実際 {states[name] ?? "通った"}");
        Assert.Equal(NotNullViolation, states["null-outcome"]);
        Assert.Equal(ForeignKeyViolation, states["no-such-job"]);
        foreach (var name in new[] { "submitted", "superseded", "expired", "withdrawn", "blocked" })
            Assert.True(states[name] is null, $"{name}：通るはずの終わりが {states[name]} で拒まれた");
        Assert.Equal(UniqueViolation, states["second-end"]);
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_14_the_resend_stop_table_checks_its_code_and_points_at_a_real_submission()
    {
        var s = await SetUpReceptionAsync();
        var (_, id) = await BusyVisitAsync(s, 1);
        const string Insert = "INSERT INTO billing_link.auto_resend_stop (tenant_id, submission_id, after_attempt_number, stop_code, stopped_at) VALUES (@t, @s, @n, @c, now())";
        (string, object?)[] P(object? code, int n = 1, Guid? submission = null) => [("t", s.Tenant.Id), ("s", submission ?? Guid.Parse(id)), ("n", n), ("c", code)];

        var states = await AsAdminAsync(s.Tenant.Id, async (c, tx) => new Dictionary<string, string?>
        {
            ["bad-code"] = await TryAndUndoAsync(c, tx, Insert, P("Receipt Visit Exists")),
            ["long-code"] = await TryAndUndoAsync(c, tx, Insert, P(new string('a', 65))),
            ["null-code"] = await TryAndUndoAsync(c, tx, Insert, P(null)),
            ["no-such-submission"] = await TryAndUndoAsync(c, tx, Insert, P("receipt-visit-exists-elsewhere", 1, Guid.NewGuid())),
            ["control"] = await TryAndUndoAsync(c, tx, Insert, P("receipt-visit-exists-elsewhere")),
            ["second-stop-same-attempt"] = await SqlStateOfAsync(c, tx, $"{Insert}; {Insert}", P("receipt-visit-exists-elsewhere")),
        });

        Assert.Equal(CheckViolation, states["bad-code"]);
        Assert.Equal(CheckViolation, states["long-code"]);
        Assert.Equal(NotNullViolation, states["null-code"]);
        Assert.Equal(ForeignKeyViolation, states["no-such-submission"]);
        Assert.Null(states["control"]);
        Assert.Equal(UniqueViolation, states["second-stop-same-attempt"]);
    }

    [Theory]
    [InlineData("auto_send_request")]
    [InlineData("auto_send_outcome")]
    [InlineData("auto_resend_stop")]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_14_the_new_tables_are_append_only_for_the_app_and_separated_by_clinic(string table)
    {
        await SetUpReceptionAsync();
        var name = $"billing_link.{table}";

        foreach (var privilege in new[] { "SELECT", "INSERT" })
            Assert.True(await PrivilegeAsync(name, privilege), $"zero_app に {name} の {privilege} がない");
        foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
            Assert.False(await PrivilegeAsync(name, privilege), $"zero_app が {name} を {privilege} できる（追記だけの表）");
        Assert.False((bool)(await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app', '{name}', 'UPDATE')"))!, $"zero_app が {name} の列を UPDATE できる");
        Assert.Equal(true, await ScalarAdminAsync("SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = @n::regclass", ("n", name)));
    }

    /// <summary>
    /// 別の医療機関に切り替えた接続からは、その医療機関の行が1行も読めない（PM の申し送り：行単位のセキュリティを、旗だけでなく読みで確かめる。実装の PR で足した）。
    /// </summary>
    [Theory]
    [InlineData("auto_send_request")]
    [InlineData("auto_send_outcome")]
    [InlineData("auto_resend_stop")]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_14_a_connection_switched_to_another_clinic_reads_no_row_of_the_new_tables(string table)
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (_, busyId) = await BusyVisitAsync(a, 1);
        await ExecAdminAsync("INSERT INTO billing_link.auto_resend_stop (tenant_id, submission_id, after_attempt_number, stop_code) VALUES (@t, @s, 1, 'qa434-stop')",
            ("t", a.Tenant.Id), ("s", Guid.Parse(busyId)));
        await UseOnFinalizeAsync(a);
        var r = await FinalizedAsync(a, 2);
        for (var i = 0; i < 4 && await JobOutcomeAsync(r.EncounterId) is null; i++) await RoundAsync(a);

        Assert.True(await AppCountAsync(table, a.Tenant.Id) > 0, $"{table}：第一の医療機関の行が場面にない");
        Assert.Equal(0, await AppCountAsync(table, b.Tenant.Id));
        Assert.Equal(0, await AppCountAsync(table, null)); // 医療機関を決めていない接続も読めない
    }

    /// <summary>アプリの接続（zero_app_login）で、医療機関を決めて（null なら決めずに）表の行を数える。</summary>
    private async Task<long> AppCountAsync(string table, Guid? tenant)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        if (tenant is not null)
        {
            await using var set = new Npgsql.NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx);
            set.Parameters.AddWithValue("t", tenant.Value.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        await using var count = new Npgsql.NpgsqlCommand($"SELECT count(*) FROM billing_link.{table}", connection, tx);
        var result = (long)(await count.ExecuteScalarAsync(Ct))!;
        await tx.RollbackAsync(Ct);
        return result;
    }

    private async Task<bool> PrivilegeAsync(string table, string privilege) =>
        (bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', '{table}', '{privilege}')"))!;
}
