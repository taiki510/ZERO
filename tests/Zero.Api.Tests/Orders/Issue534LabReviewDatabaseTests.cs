using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 確認・訂正の表（設計メモ 5.2〜5.4）の DB での最後の守り（#534、リスクA）。設計メモ 10.1 の LV-8（DB の部分）・LV-15。実装より先に qa が書いた（実装前の受入テスト）。
/// 確認の患者＝結び付けの患者、確認の報告＝結び付けの報告、確認した値＝その報告の値（複合の外部キー）／取り消した結び付けに確認を足さない（トリガー）／
/// 値の版と訂正の番号は欠けずに続く（トリガー）／版2以降は訂正から来る（CHECK）／アプリの接続は追記だけ。
/// 推測した点：違反の SQLSTATE は標準の 23xxx・42501 だけを照らし、トリガーの独自の符号は問わない（拒まれることだけ見る）。
/// 行を作るときは、既存の行を jsonb_populate_record で写して一部の列だけを変える（列の一覧を試験に書かずに済むように）。
/// </summary>
public sealed class Issue534LabReviewDatabaseTests : Issue534LabReviewTestBase
{
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Privilege = "42501";

    private static async Task<PostgresException?> TryAsync(string connectionString, Guid tenant, params (string Sql, (string Name, object? Value)[] Parameters)[] statements)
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
            foreach (var (sql, parameters) in statements)
            {
                await using var command = new NpgsqlCommand(sql, connection, tx);
                foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
                await command.ExecuteNonQueryAsync(Ct);
            }

            return null;
        }
        catch (PostgresException e)
        {
            return e;
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    private async Task AssertRejectedAsync(LvCtx v, string[] allowed, params (string Sql, (string Name, object? Value)[] Parameters)[] statements)
    {
        var error = await TryAsync(Root.Database.ConnectionString, v.S.Tenant.Id, statements);
        Assert.True(error is not null, $"拒まれなかった：{statements[^1].Sql}");
        if (allowed.Length > 0) Assert.Contains(error!.SqlState, allowed);
    }

    private async Task AssertAcceptedAsync(LvCtx v, params (string Sql, (string Name, object? Value)[] Parameters)[] statements) =>
        Assert.Null(await TryAsync(Root.Database.ConnectionString, v.S.Tenant.Id, statements));

    private const string InsertReview = """
        INSERT INTO orders.lab_result_review (tenant_id, id, link_id, patient_id, report_id, reviewed_by, reviewed_at, item_count, request_id)
        VALUES (@t, @id, @link, @patient, @report, @by, now(), @n, gen_random_uuid())
        """;

    private const string InsertItem = "INSERT INTO orders.lab_result_review_item (tenant_id, review_id, result_id, report_id) VALUES (@t, @id, @result, @report)";

    private static (string, (string, object?)[]) Review(LvCtx v, Guid id, Guid link, string patient, string report, short n = 1) =>
        (InsertReview, [("t", v.S.Tenant.Id), ("id", id), ("link", link), ("patient", Guid.Parse(patient)), ("report", Guid.Parse(report)), ("by", v.DoctorAId), ("n", n)]);

    private static (string, (string, object?)[]) Item(LvCtx v, Guid id, string result, string report) =>
        (InsertItem, [("t", v.S.Tenant.Id), ("id", id), ("result", Guid.Parse(result)), ("report", Guid.Parse(report))]);

    // ---------- LV-8 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-2")]
    [Trait("Hazard", "HZ-007")]
    public async Task LV8_db_rejects_a_review_whose_patient_or_report_differs_from_its_link_and_an_item_that_points_at_another_reports_value()
    {
        var v = await LvSetupAsync();
        var r1 = await LinkedReportAsync(v, "DB8-1", person: 1);
        var r2 = await LinkedReportAsync(v, "DB8-2", person: 2);
        var l1 = await LiveLinkIdAsync(r1);
        var id = Guid.NewGuid();
        var v1 = (await CurrentResultIdsAsync(r1))[0];
        var v2 = (await CurrentResultIdsAsync(r2))[0];

        await AssertAcceptedAsync(v, Review(v, id, l1, v.C.P1, r1), Item(v, id, v1, r1)); // 正しい組は通る（試験が空振りしないこと）
        await AssertRejectedAsync(v, [ForeignKey], Review(v, Guid.NewGuid(), l1, v.C.P2, r1)); // 結び付けと違う患者
        await AssertRejectedAsync(v, [ForeignKey], Review(v, Guid.NewGuid(), l1, v.C.P1, r2)); // 結び付けと違う報告
        await AssertRejectedAsync(v, [ForeignKey], Review(v, id, l1, v.C.P1, r1), Item(v, id, v2, r1)); // 別の報告の値を、確認の報告として指す
        await AssertRejectedAsync(v, [ForeignKey], Review(v, id, l1, v.C.P1, r1), Item(v, id, v2, r2)); // 確認と違う報告
        await AssertRejectedAsync(v, [Check], Review(v, Guid.NewGuid(), l1, v.C.P1, r1, n: 0)); // item_count は1以上
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-528")]
    public async Task LV8_db_rejects_a_review_on_an_unlinked_link_and_the_app_cannot_update_or_delete_reviews_items_or_acks()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "DB8-UNLINK");
        var link = await LiveLinkIdAsync(reportId);
        await ReviewCurrentOkAsync(v.DoctorA, reportId, v.C.P1);
        AssertSuccess(await UnlinkAsync(v.S.Clerk, reportId, 1, v.C.P1));
        await AssertRejectedAsync(v, [], Review(v, Guid.NewGuid(), link, v.C.P1, reportId));

        foreach (var table in new[] { "lab_result_review", "lab_result_review_item", "lab_report_correction", "lab_result_unlink_ack", "lab_result_import_rejection_report", "lab_result_blocked_correction_ack" })
        {
            await AssertRejectedAsync(v, [Privilege], ($"UPDATE orders.{table} SET tenant_id = tenant_id", []));
            await AssertRejectedAsync(v, [Privilege], ($"DELETE FROM orders.{table}", []));
            await AssertRejectedAsync(v, [Privilege], ($"TRUNCATE orders.{table}", []));
        }
    }

    // ---------- LV-15 ----------

    private const string CloneResult = """
        INSERT INTO orders.lab_result
        SELECT (jsonb_populate_record(NULL::orders.lab_result, to_jsonb(x) || jsonb_build_object('id', gen_random_uuid(), 'version_number', @ver::int, 'correction_id', @corr::uuid))).*
        FROM orders.lab_result x WHERE x.id = @src
        """;

    private const string CloneCorrection = """
        INSERT INTO orders.lab_report_correction
        SELECT (jsonb_populate_record(NULL::orders.lab_report_correction, to_jsonb(x) || jsonb_build_object('id', gen_random_uuid(), 'revision_no', @rev::int, 'content_sha256', @sha::text))).*
        FROM orders.lab_report_correction x WHERE x.id = @src
        """;

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-603-5")]
    public async Task LV15_db_rejects_skipped_versions_a_version_2_without_a_correction_two_versions_from_one_correction_and_skipped_revision_numbers()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "DB15");
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "DB15", hba1c: "7.80"))); // HbA1c 版2・訂正の改訂2
        var v1 = await ResultIdAsync(reportId, "HBA1C", 1);
        var v2 = await ResultIdAsync(reportId, "HBA1C", 2);
        var fpg1 = await ResultIdAsync(reportId, "FPG", 1);
        var correction = (Guid)(await ScalarAdminAsync("SELECT id FROM orders.lab_report_correction WHERE report_id = @r", ("r", Guid.Parse(reportId))))!;
        string Sha() => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        (string, (string, object?)[]) Result(string src, int ver, Guid? corr) => (CloneResult, [("src", Guid.Parse(src)), ("ver", ver), ("corr", corr?.ToString())]);
        (string, (string, object?)[]) Correction(int rev) => (CloneCorrection, [("src", correction), ("rev", rev), ("sha", "\\x" + Sha())]);

        await AssertRejectedAsync(v, [], Result(v2, 4, correction)); // 版3を飛ばした版4
        await AssertRejectedAsync(v, [Check], Result(fpg1, 2, null)); // correction_id のない版2（CHECK と NULL）
        await AssertRejectedAsync(v, [], Result(v1, 2, correction)); // 同じ版の番号
        await AssertRejectedAsync(v, [], Result(fpg1, 2, correction), Result(fpg1, 3, correction)); // 1つの訂正で同じ項目に2つの版
        await AssertRejectedAsync(v, [], Correction(4)); // 改訂3を飛ばした改訂4
        await AssertRejectedAsync(v, [Check], Correction(1)); // revision_no は2以上
        await AssertAcceptedAsync(v, Correction(3)); // 続きの改訂3は通る（空振りしないこと）
    }
}
