using System.Net;
using Npgsql;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携の表（billing_link スキーマ。docs/specs/billing-link.md 5節、visit-flow.md 5.3）の、DB での守りの受入試験（#246、リスクA）。
/// 実装より先に qa が書いた（実装前なので全件失敗する）。実装の PR（#246）で Status=Pending を外した。
/// 所有者の接続と実行用の接続（zero_app_login。表の所有者ではない）を、医療機関を設定したトランザクションで使い、どの試験も行を残さない（取り消す）。
/// SQLSTATE は制約の順（NOT NULL・CHECK → 一意 → 外部キー）に合わせて選んだ（lessons 2026-12-04）：
/// CHECK 違反の行は外部キー・一意にも違反しないように作り、外部キー違反の行は CHECK を満たす値で作る。
/// 設計メモが決めていなくて推測した点：列名は visit-flow.md 5.3 と billing-link.md 5.1・5.2 のとおり。patient_link の verification は 'not_verified'。
/// </summary>
public sealed class Issue246BillingLinkDatabaseTests : BillingLinkTestBase
{
    private const string CheckViolation = "23514";
    private const string UniqueViolation = "23505";
    private const string ForeignKeyViolation = "23503";
    private const string PrivilegeMissing = "42501";

    private static async Task<T> InTransactionAsync<T>(string connectionString, Guid tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        try
        {
            return await body(connection, tx);
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    private Task<T> AsOwnerAsync<T>(Guid tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body) => InTransactionAsync(Root.Database.OwnerConnectionString, tenant, body);

    private Task<T> AsAppAsync<T>(Guid tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body) => InTransactionAsync(Root.Database.ConnectionString, tenant, body);

    /// <summary>SQL を流し、成功なら null、失敗なら SQLSTATE を返す。</summary>
    private static async Task<string?> SqlStateOfAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var savepoint = new NpgsqlCommand("SAVEPOINT qa246", connection, tx);
        await savepoint.ExecuteNonQueryAsync(Ct);
        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            await using var rollback = new NpgsqlCommand("ROLLBACK TO SAVEPOINT qa246", connection, tx);
            await rollback.ExecuteNonQueryAsync(Ct);
            return ex.SqlState;
        }
    }

    // ---------- B-19：結果の表の組の制約（5.2） ----------

    [Fact]
    [Trait("Req", "REQ-502-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task B19_the_result_table_refuses_rows_whose_kind_outcome_ref_and_cause_do_not_fit_together()
    {
        var s = await SetUpReceptionAsync();
        var sendV = await FinalizedVisitAsync(s, 1, "ZQ7731X");
        var inquireV = await FinalizedVisitAsync(s, 2, "99001");
        // 結果のない試行を2つ作る：送信（V1 の試行1）と、照会（V2 の試行2）。結果の書き込みを失敗させて作る
        var unknownState = await SubmitOkAsync(s.Clerk, inquireV); // 99001：不明（結果あり）。照会の対象
        await BlockResultInsertsAsync(true);
        try
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SubmitAsync(s.Clerk, sendV.EncounterId, sendV.PatientId)).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await InquireAsync(s.Clerk, SubmissionIdOf(unknownState), inquireV.PatientId, inquireV.EncounterId)).StatusCode);
        }
        finally
        {
            await BlockResultInsertsAsync(false);
        }

        var sendAttempt = (Guid)(await ScalarAdminAsync("SELECT a.id FROM billing_link.submission_attempt a JOIN billing_link.submission s ON s.id = a.submission_id WHERE s.encounter_id = @e AND a.mode = 'send'", ("e", Guid.Parse(sendV.EncounterId))))!;
        var inquireAttempt = (Guid)(await ScalarAdminAsync("SELECT a.id FROM billing_link.submission_attempt a JOIN billing_link.submission s ON s.id = a.submission_id WHERE s.encounter_id = @e AND a.mode = 'inquire'", ("e", Guid.Parse(inquireV.EncounterId))))!;

        const string Insert = "INSERT INTO billing_link.submission_attempt_result (attempt_id, tenant_id, mode, outcome, external_visit_ref, error_code, unknown_cause) VALUES (@a, @t, @m, @o, @r, @c, @u)";
        var cases = new (string Name, Guid Attempt, string Mode, string Outcome, string? Ref, string? Code, string? Cause, string? Expected)[]
        {
            ("send に found", sendAttempt, "send", "found", "20261204-00001", null, null, CheckViolation),
            ("send に not_found", sendAttempt, "send", "not_found", null, null, null, CheckViolation),
            ("inquire に accepted", inquireAttempt, "inquire", "accepted", "20261204-00001", null, null, CheckViolation),
            ("inquire に rejected", inquireAttempt, "inquire", "rejected", null, "E99", null, CheckViolation),
            ("inquire に not_delivered", inquireAttempt, "inquire", "not_delivered", null, null, null, CheckViolation),
            ("mode を試行と違う値にした行（試行は send、行は inquire。組は合っている）", sendAttempt, "inquire", "found", "20261204-00001", null, null, ForeignKeyViolation),
            ("mode を試行と違う値にした行（試行は inquire、行は send。組は合っている）", inquireAttempt, "send", "accepted", "20261204-00001", null, null, ForeignKeyViolation),
            ("accepted で相手の識別子なし", sendAttempt, "send", "accepted", null, null, null, CheckViolation),
            ("found で相手の識別子なし", inquireAttempt, "inquire", "found", null, null, null, CheckViolation),
            ("rejected に相手の識別子あり", sendAttempt, "send", "rejected", "20261204-00001", "E99", null, CheckViolation),
            ("unknown で原因なし", sendAttempt, "send", "unknown", null, null, null, CheckViolation),
            ("unknown 以外に原因あり", sendAttempt, "send", "rejected", null, "E99", "timeout", CheckViolation),
            ("原因が知らない値", sendAttempt, "send", "unknown", null, null, "bogus", CheckViolation),
            ("not_delivered に符号あり", sendAttempt, "send", "not_delivered", null, "E99", null, CheckViolation),
            ("符号が形に合わない", sendAttempt, "send", "rejected", null, "E99\n", null, CheckViolation),
            ("相手の識別子が形に合わない", sendAttempt, "send", "accepted", "20261204-00001\n", null, null, CheckViolation),
            // 組み合わせとして正しい行は入る（上の拒否が、別の理由で起きていないことの確かめ）
            ("send の accepted", sendAttempt, "send", "accepted", "20261204-00001", null, null, null),
            ("send の rejected", sendAttempt, "send", "rejected", null, "E99", null, null),
            ("send の unknown（timeout）", sendAttempt, "send", "unknown", null, null, "timeout", null),
            ("send の unknown（duplicate_suspected、符号あり）", sendAttempt, "send", "unknown", null, "16", "duplicate_suspected", null),
            ("inquire の found", inquireAttempt, "inquire", "found", "20261204-00001", null, null, null),
            ("inquire の not_found", inquireAttempt, "inquire", "not_found", null, null, null, null),
            ("inquire の unknown（malformed_response）", inquireAttempt, "inquire", "unknown", null, null, "malformed_response", null),
        };

        foreach (var c in cases)
        {
            var state = await AsOwnerAsync(s.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx, Insert,
                ("a", c.Attempt), ("t", s.Tenant.Id), ("m", c.Mode), ("o", c.Outcome), ("r", c.Ref), ("c", c.Code), ("u", c.Cause)));
            Assert.True(c.Expected == state, $"{c.Name}：期待 {c.Expected ?? "成功"}、実際 {state ?? "成功"}");
        }
    }

    // ---------- 送信の表の列の制約（5.1）・4列の外部キー・来院の鍵の一意の索引（HZ-106・HZ-107） ----------

    private const string CopySubmission = """
        INSERT INTO billing_link.submission
          (id, tenant_id, encounter_id, patient_id, kind, generation, idempotency_key, requested_by, patient_link_id,
           external_patient_number, service_date, department_code, attending_physician, physician_code, visit_kind, finalized_record_count,
           visit_time, physician_link_id, department_link_id, department_id, owner)
        SELECT gen_random_uuid(), tenant_id, {ENCOUNTER}, {PATIENT}, kind, {GENERATION}, gen_random_uuid(), requested_by, patient_link_id,
               {NUMBER}, service_date, {DEPARTMENT}, attending_physician, {PHYSICIAN}, {KIND}, {COUNT},
               visit_time, physician_link_id, department_link_id, department_id, owner
        FROM billing_link.submission WHERE tenant_id = @t
        """;

    private static string Copy(string encounter = "encounter_id", string patient = "patient_id", string generation = "generation + 1", string number = "external_patient_number",
        string department = "department_code", string physician = "physician_code", string kind = "visit_kind", string count = "finalized_record_count") =>
        CopySubmission.Replace("{ENCOUNTER}", encounter, StringComparison.Ordinal).Replace("{PATIENT}", patient, StringComparison.Ordinal)
            .Replace("{GENERATION}", generation, StringComparison.Ordinal).Replace("{NUMBER}", number, StringComparison.Ordinal)
            .Replace("{DEPARTMENT}", department, StringComparison.Ordinal).Replace("{PHYSICIAN}", physician, StringComparison.Ordinal)
            .Replace("{KIND}", kind, StringComparison.Ordinal).Replace("{COUNT}", count, StringComparison.Ordinal);

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task REQ501_the_submission_table_refuses_content_that_does_not_fit_and_a_patient_and_number_pair_that_differs_from_the_link()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "ZQ7731X");
        await SubmitOkAsync(s.Clerk, v);

        var cases = new (string Name, string Sql, string? Expected)[]
        {
            ("基準：2世代目の複写は入る（来院の鍵の一意の索引は generation 1 だけ）", Copy(), null),
            ("患者番号が形に合わない", Copy(number: "'ZQ7731X!'"), CheckViolation),
            ("患者番号の末尾が改行", Copy(number: "E'ZQ7731X\\n'"), CheckViolation),
            ("診療科の符号が長すぎる（11文字）", Copy(department: "'ABCDEFGHIJK'"), CheckViolation),
            ("来院の種類が知らない値", Copy(kind: "'visit'"), CheckViolation),
            // #427 で「M2.5 は常に NULL」の CHECK を、医師の対応表の値の形の CHECK に置き換えた（billing-link-m3.md 4.2。必須と4列の外部キーは #427 の M3B-03 が確かめる）。
            ("医師の符号が形に合わない", Copy(physician: "'D 0001'"), CheckViolation),
            ("確定した記録の件数が0", Copy(count: "0"), CheckViolation),
            ("世代が0", Copy(generation: "0"), CheckViolation),
            ("患者番号は形に合うが、対応の記録と違う（4列の外部キー）", Copy(number: "'ZQ0000Y'"), ForeignKeyViolation),
            ("患者が対応の記録と違う（4列の外部キー）", Copy(patient: "gen_random_uuid()"), ForeignKeyViolation),
            ("同じ来院の鍵（患者番号・診療日・診療科）の1世代目を別の受付に入れる", Copy(encounter: "gen_random_uuid()", generation: "1"), UniqueViolation),
            ("同じ受付・同じ種類・同じ世代", Copy(generation: "1"), UniqueViolation),
        };

        foreach (var c in cases)
        {
            var state = await AsOwnerAsync(s.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx, c.Sql, ("t", s.Tenant.Id)));
            Assert.True(c.Expected == state, $"{c.Name}：期待 {c.Expected ?? "成功"}、実際 {state ?? "成功"}");
        }
    }

    [Fact]
    [Trait("Req", "REQ-501-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task REQ501_3_the_attempt_table_refuses_a_second_attempt_with_the_same_number_or_key_and_a_number_below_one()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "ZQ7731X");
        var sent = await SubmitOkAsync(s.Clerk, v);
        var submissionId = Guid.Parse(SubmissionIdOf(sent));
        const string Insert = """
            INSERT INTO billing_link.submission_attempt (id, tenant_id, submission_id, attempt_number, mode, attempt_key, started_by)
            SELECT gen_random_uuid(), tenant_id, submission_id, {NUMBER}, 'inquire', {KEY}, started_by FROM billing_link.submission_attempt WHERE submission_id = @s
            """;

        var cases = new (string Name, string Sql, string? Expected)[]
        {
            ("基準：2番目の試行は入る", Insert.Replace("{NUMBER}", "2", StringComparison.Ordinal).Replace("{KEY}", "gen_random_uuid()", StringComparison.Ordinal), null),
            ("同じ試行の番号", Insert.Replace("{NUMBER}", "1", StringComparison.Ordinal).Replace("{KEY}", "gen_random_uuid()", StringComparison.Ordinal), UniqueViolation),
            ("同じ操作の鍵", Insert.Replace("{NUMBER}", "2", StringComparison.Ordinal).Replace("{KEY}", "attempt_key", StringComparison.Ordinal), UniqueViolation),
            ("試行の番号が0", Insert.Replace("{NUMBER}", "0", StringComparison.Ordinal).Replace("{KEY}", "gen_random_uuid()", StringComparison.Ordinal), CheckViolation),
            ("種類が知らない値", Insert.Replace("{NUMBER}", "2", StringComparison.Ordinal).Replace("{KEY}", "gen_random_uuid()", StringComparison.Ordinal).Replace("'inquire'", "'resend'", StringComparison.Ordinal), CheckViolation),
        };

        foreach (var c in cases)
        {
            var state = await AsOwnerAsync(s.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx, c.Sql, ("s", submissionId)));
            Assert.True(c.Expected == state, $"{c.Name}：期待 {c.Expected ?? "成功"}、実際 {state ?? "成功"}");
        }
    }

    // ---------- B-20：追記だけ（REQ-501 の4） ----------

    private static readonly string[] Tables =
        ["billing_link.patient_link", "billing_link.patient_link_current", "billing_link.submission", "billing_link.submission_attempt", "billing_link.submission_attempt_result"];

    [Fact]
    [Trait("Req", "REQ-501-4")]
    public async Task B20_REQ501_4_the_app_role_can_only_select_and_insert_into_the_five_ledger_tables()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "ZQ7731X");
        await SubmitOkAsync(s.Clerk, v); // 5つの表すべてに行がある

        foreach (var table in Tables)
        {
            foreach (var sql in new[] { $"UPDATE {table} SET tenant_id = tenant_id", $"DELETE FROM {table}", $"TRUNCATE {table}" })
            {
                var state = await AsAppAsync(s.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx, sql));
                Assert.True(state == PrivilegeMissing, $"{sql}：期待 {PrivilegeMissing}、実際 {state ?? "成功"}");
            }

            var rowsStillThere = await AsAppAsync(s.Tenant.Id, async (conn, tx) =>
            {
                await using var count = new NpgsqlCommand($"SELECT count(*) FROM {table}", conn, tx);
                return Convert.ToInt64(await count.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
            });
            Assert.True(rowsStillThere >= 1, $"{table}：行が消えた");

            // 列単位の付与もない（lessons：has_any_column_privilege も見る）
            foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
            {
                var granted = (bool)(await ScalarAdminAsync("SELECT has_table_privilege('zero_app_login', @t, @p) OR (@p IN ('UPDATE') AND has_any_column_privilege('zero_app_login', @t, 'UPDATE'))", ("t", table), ("p", privilege)))!;
                Assert.False(granted, $"{table}：実行用の利用者に {privilege} がある");
            }

            var select = (bool)(await ScalarAdminAsync("SELECT has_table_privilege('zero_app_login', @t, 'SELECT') AND has_table_privilege('zero_app_login', @t, 'INSERT')", ("t", table)))!;
            Assert.True(select, $"{table}：実行用の利用者に SELECT・INSERT がない");
        }
    }

    [Fact]
    [Trait("Req", "REQ-501-4")]
    public async Task B20_REQ501_4_the_ledger_tables_are_covered_by_row_level_security_for_each_clinic()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var va = await FinalizedVisitAsync(a, 1, "ZQ7731X");
        await SubmitOkAsync(a.Clerk, va);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        foreach (var table in Tables)
        {
            var seenByB = await AsAppAsync(b.Tenant.Id, async (conn, tx) =>
            {
                await using var count = new NpgsqlCommand($"SELECT count(*) FROM {table}", conn, tx);
                return Convert.ToInt64(await count.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
            });
            Assert.True(seenByB == 0, $"{table}：別の医療機関の行が見える");
            var forced = (bool)(await ScalarAdminAsync("SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = @t::regclass", ("t", table)))!;
            Assert.True(forced, $"{table}：行単位のセキュリティ（FORCE）が有効でない");
        }
    }

    // ---------- 付け替え後の同じ日・同じ診療科の 409 に、別の患者の受付を出さない（visit-flow.md 11.1、PR #251 の security の推奨1） ----------

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task REQ501_after_a_number_is_moved_to_another_patient_the_same_day_409_does_not_show_the_other_patients_encounter()
    {
        var s = await SetUpReceptionAsync();
        var a = await FinalizedVisitAsync(s, 1, "ZQ7731X");
        await SubmitOkAsync(s.Clerk, a);
        var b = await FinalizedVisitAsync(s, 2, "ZQ2222B");

        // 所有者の接続で、患者 A の番号を患者 B に付け替える（M3 の付け替えの後の状態。患者 A の送信は残る）
        await using (var connection = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await connection.OpenAsync(Ct);
            const string Sql = """
                WITH a_new AS (
                  INSERT INTO billing_link.patient_link (id, tenant_id, patient_id, external_patient_number, linked_by, verification)
                  VALUES (gen_random_uuid(), @t, @pa, 'ZQ9999Z', @by, 'not_verified') RETURNING id),
                a_move AS (
                  UPDATE billing_link.patient_link_current SET link_id = (SELECT id FROM a_new), external_patient_number = 'ZQ9999Z'
                  WHERE tenant_id = @t AND patient_id = @pa RETURNING 1),
                b_new AS (
                  INSERT INTO billing_link.patient_link (id, tenant_id, patient_id, external_patient_number, linked_by, verification)
                  SELECT gen_random_uuid(), @t, @pb, 'ZQ7731X', @by, 'not_verified' FROM a_move RETURNING id)
                UPDATE billing_link.patient_link_current SET link_id = (SELECT id FROM b_new), external_patient_number = 'ZQ7731X'
                WHERE tenant_id = @t AND patient_id = @pb
                """;
            await using var command = new NpgsqlCommand(Sql, connection);
            command.Parameters.AddWithValue("t", s.Tenant.Id);
            command.Parameters.AddWithValue("pa", Guid.Parse(a.PatientId));
            command.Parameters.AddWithValue("pb", Guid.Parse(b.PatientId));
            command.Parameters.AddWithValue("by", s.ClerkStaffId);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        var response = await SubmitAsync(s.Clerk, b.EncounterId, b.PatientId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Problem("same-day-visit-already-submitted"), await ProblemTypeAsync(response));
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Null((await JsonOf(response))!["encounterId"]); // 別の患者の受付の ID を返さない
        Assert.DoesNotContain(a.EncounterId, text, StringComparison.Ordinal);
        Assert.DoesNotContain(a.PatientId, text, StringComparison.Ordinal);
        IdentifierNoise.AssertNumberNotShown(a.ZeroNumber, text); // 日付・traceId と重なっても落ちない（#705）
        Assert.Equal(1, await SubmissionsAsync(s.Tenant));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
    }
}
