using System.Net;
using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果の項目の順（item_no。PR #874 の画面の確認の必須4に対する設計担当の判断）と、報告の詳細（7.2）を読める職種（PR #874 のコードレビューの必須 M1）。
/// 実装の PR の直し（開発担当）が書いた。架空のデータだけを使う。
/// - 版1の番号はファイルの行の順で 1..n。訂正では版1の番号を引き継ぎ、訂正で初めて現れた項目は最後に足す（ファイルの先頭にあっても）
/// - DB は、番号の欠け（NULL）・0・同じ報告の版1の重なり・版2以降で版1と違う番号を拒む
/// - 番号を埋める移行が止めて戻した追記だけのトリガーが、移行の後も所有者の UPDATE・DELETE を拒む（PR #874 のセキュリティの再確認 M1）
/// - 7.2 は、検査結果の取り込みの閲覧か記録の時系列の閲覧のどちらかで読める（管理栄養士は記録から 7.2 を開ける）。結び付いていない報告は取り込みの閲覧が要る
/// </summary>
public sealed class Issue534ItemOrderTests : Issue534LabReviewTestBase
{
    private static string Codes(JsonNode detail, string name = "items") => string.Join(',', Items(detail, name).Select(i => (string)i["itemCode"]!));

    [Fact]
    [Trait("Req", "REQ-603-5")]
    public async Task Items_follow_the_lab_files_order_and_a_correction_keeps_it_and_appends_new_items_last()
    {
        var v = await LvSetupAsync();
        // TwoItems は HbA1c → 空腹時血糖 の順。符号の順（FPG < HBA1C）とは逆
        var reportId = await LinkedReportAsync(v, "ORD-1");
        Assert.Equal("HBA1C,FPG", Codes(await DetailOkAsync(v.DoctorA, reportId)));

        // 訂正：行の順を入れ替え、新しい項目 LDL をファイルの先頭に置く
        var rows = TwoItems(v.C, "ORD-1", hba1c: "7.90");
        var ldl = R("ORD-1", v.C.O1, v.C.N1, v.C.Today, item: "LDL", itemName: "LDLコレステロール", value: "120", unit: "mg/dL", low: "70", high: "139");
        await ImportOkAsync(v.S.Clerk, Batch(ldl, rows[1], rows[0]));
        var detail = await DetailOkAsync(v.DoctorA, reportId);
        Assert.Equal("HBA1C,FPG,LDL", Codes(detail));
        Assert.Equal("HBA1C:1,HBA1C:2,FPG:1,LDL:1",
            string.Join(',', Items(detail, "history").Select(i => $"{(string)i["itemCode"]!}:{(int)i["versionNumber"]!}")));
        Assert.Equal("1,1,2,3", (string)(await ScalarAdminAsync(
            "SELECT string_agg(item_no::text, ',' ORDER BY item_no, version_number) FROM orders.lab_result WHERE report_id = @r", ("r", Guid.Parse(reportId))))!);

        // 7.1 の系列の並びも、同じ日の報告の中では項目の順（最新の点が同じ報告なので HbA1c → 空腹時血糖 → LDL）
        Assert.Equal("HBA1C,FPG,LDL", Codes(await LabResultsOkAsync(v.DoctorA, v.C.P1), "series"));
    }

    [Fact]
    [Trait("Req", "REQ-302")]
    public async Task The_dietitian_and_the_nurse_can_read_a_linked_report_detail_but_not_an_unlinked_one()
    {
        var v = await LvSetupAsync();
        var live = await LinkedReportAsync(v, "ORD-DT");
        var viewedBefore = await AuditCountAsync(v.S.Tenant, "patient.viewed");
        foreach (var reader in new[] { v.Dietitian, v.Nurse })
            Assert.Equal("HBA1C,FPG", Codes(await DetailOkAsync(reader, live)));
        Assert.True(await AuditCountAsync(v.S.Tenant, "patient.viewed") >= viewedBefore + 2, "7.2 を開いた閲覧の記録が積まれない");

        // 結び付けを取り消した報告は、記録の時系列からは開けない（取り込みの閲覧を持たない管理栄養士は拒まれる）
        var gone = await ManualLinkedReportAsync(v, "ORD-DT-GONE");
        AssertSuccess(await UnlinkAsync(v.S.Clerk, gone, 1, v.C.P1));
        Assert.Equal(HttpStatusCode.Forbidden, (await DetailAsync(v.Dietitian, gone)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DetailAsync(v.S.Clerk, gone)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-302")]
    [Trait("Hazard", "HZ-528")]
    public async Task R5_a_reader_without_import_view_sees_only_the_live_link_and_not_the_previous_patient_of_an_unlinked_one()
    {
        // PR #874 のセキュリティの推奨 R5：record_history.read だけの職員（管理栄養士）が 7.2 を読むと、取り消した結び付けの患者 ID・理由・違った欄・確認が返っていた。
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "R5-RELINK");
        await ReviewCurrentOkAsync(v.DoctorA, reportId, v.C.P1);
        AssertSuccess(await UnlinkAsync(v.S.Clerk, reportId, 1, v.C.P1, reason: "R5の取消の理由"));
        AssertSuccess(await LinkAsync(v.S.Clerk, reportId, v.C.P2, await DemographicsVersionOfAsync(v.S.Clerk, v.C.P2), 2, null, v.DoctorBStaff.StaffId, reason: "R5の結び付けの理由"));

        var viewedP1 = await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P1);
        var viewedP2 = await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P2);
        var response = await DetailAsync(v.Dietitian, reportId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        // 前の患者の ID と取消の理由は、生の本文のどこにも出ない。今の結び付けだけが返る
        Assert.DoesNotContain(v.C.P1, raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("R5の取消の理由", raw, StringComparison.Ordinal);
        var detail = JsonNode.Parse(raw)!;
        var link = Assert.Single(Items(detail, "links"));
        Assert.Equal(2, (int)link["linkNo"]!);
        Assert.Equal(v.C.P2, (string)link["patientId"]!);
        Assert.Equal(v.C.P2, (string)detail["patientId"]!);
        // 閲覧の記録は今の患者の分だけ（前の患者の閲覧を残さない）
        Assert.Equal(viewedP1, await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P1));
        Assert.Equal(viewedP2 + 1, await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P2));

        // 照合を受け持つ職員（取り込みの閲覧を持つ看護師・医師）は、今までどおり取り消した結び付けも読む
        foreach (var reader in new[] { v.Nurse, v.DoctorA })
        {
            var full = await DetailOkAsync(reader, reportId);
            Assert.Equal("1,2", string.Join(',', Items(full, "links").Select(l => (int)l["linkNo"]!)));
            Assert.Equal(v.C.P1, (string)Items(full, "links")[0]["patientId"]!);
        }
    }

    // ---------- DB の守り ----------

    private const string CloneResult = """
        INSERT INTO orders.lab_result
        SELECT (jsonb_populate_record(NULL::orders.lab_result, to_jsonb(x) || jsonb_build_object('id', gen_random_uuid(), 'item_code', @code::text, 'item_no', @no::int,
            'version_number', @ver::int, 'correction_id', @corr::uuid))).*
        FROM orders.lab_result x WHERE x.id = @src
        """;

    private const string CloneCorrection = """
        INSERT INTO orders.lab_report_correction
        SELECT (jsonb_populate_record(NULL::orders.lab_report_correction, to_jsonb(x) || jsonb_build_object('id', @id::uuid, 'revision_no', 3, 'content_sha256', @sha::text))).*
        FROM orders.lab_report_correction x WHERE x.id = @src
        """;

    private Task<PostgresException?> TryAsync(Guid tenant, params (string Sql, (string Name, object? Value)[] Parameters)[] statements) =>
        TryOnAsync(Root.Database.ConnectionString, tenant, statements);

    /// <summary>医療機関を設定した1つのトランザクションで文を順に流し、最初の拒否を返す（最後は必ず取り消す）。</summary>
    private static async Task<PostgresException?> TryOnAsync(string connectionString, Guid tenant, params (string Sql, (string Name, object? Value)[] Parameters)[] statements)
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

    [Fact]
    [Trait("Req", "REQ-603-5")]
    public async Task The_database_rejects_a_missing_zero_duplicated_or_changed_item_no()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "ORD-DB");
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "ORD-DB", hba1c: "7.80"))); // HbA1c 版2・訂正の改訂2
        var hba1c2 = await ResultIdAsync(reportId, "HBA1C", 2);
        var fpg1 = await ResultIdAsync(reportId, "FPG", 1);
        var correction = (Guid)(await ScalarAdminAsync("SELECT id FROM orders.lab_report_correction WHERE report_id = @r", ("r", Guid.Parse(reportId))))!;
        var t = v.S.Tenant.Id;
        static (string, (string, object?)[]) Result(string src, string code, int? no, int ver, Guid? corr) =>
            (CloneResult, [("src", Guid.Parse(src)), ("code", code), ("no", no), ("ver", ver), ("corr", corr?.ToString())]);
        var revision3 = Guid.NewGuid();
        var newCorrection = (CloneCorrection, new (string, object?)[]
        {
            ("src", correction), ("id", revision3.ToString()),
            ("sha", "\\x" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))),
        });

        Assert.Null(await TryAsync(t, Result(fpg1, "LDL", 3, 1, null))); // 正しい番号は通る（空振りしないこと）
        Assert.Equal("23502", (await TryAsync(t, Result(fpg1, "LDL", null, 1, null)))?.SqlState); // 番号なし
        Assert.Equal("23514", (await TryAsync(t, Result(fpg1, "LDL", 0, 1, null)))?.SqlState); // 0
        Assert.Equal("23505", (await TryAsync(t, Result(fpg1, "LDL", 2, 1, null)))?.SqlState); // 同じ報告の版1の番号と重なる

        Assert.Null(await TryAsync(t, newCorrection, Result(hba1c2, "HBA1C", 1, 3, revision3))); // 版3が版2と同じ番号なら通る
        // 版3が版2と違う番号：拒んだ理由を、項目の順を見るトリガーの符号と文に絞る（PR #874 の動作確認の推奨。NotNull だけでは別の理由の拒否でも通る）
        var changed = await TryAsync(t, newCorrection, Result(hba1c2, "HBA1C", 2, 3, revision3));
        Assert.Equal("ZR005", changed?.SqlState);
        Assert.Contains("項目の順が前の版と違います", changed!.MessageText, StringComparison.Ordinal);
    }

    /// <summary>
    /// 移行 20261218010000_LabResultItemOrder は、既にある行に番号を埋めるため、追記だけのトリガー lab_result_immutable を止めて戻す（設計メモ 5.3）。
    /// 戻し忘れ（ENABLE の行の抜け・別の表の名前）を、そのトリガーでしか止まらない操作で見る（PR #874 のセキュリティの再確認 M1、lessons「全員」）：
    /// - 所有者（移行の役割）の接続で流す。アプリの接続は権限（42501）で先に止まり、トリガーがなくても通ってしまう
    /// - CHECK・NOT NULL を満たす値（今の値のまま）の UPDATE と DELETE にする。CHECK に反する値では、トリガーがなくても CHECK で拒まれる
    /// - 拒まれた理由を、トリガーの符号（ZR005）と文（追記だけの表）に絞る
    /// - 所有者の接続でその行が見えることを先に確かめる（FORCE ROW LEVEL SECURITY で行が見えなければ、0行の更新で黙って通るので空振りしない）
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-601-5")]
    public async Task After_the_item_order_migration_even_the_owner_cannot_update_or_delete_a_stored_value_because_the_append_only_trigger_is_back_on()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "ORD-IMM");
        var hba1c = Guid.Parse(await ResultIdAsync(reportId, "HBA1C", 1));
        var t = v.S.Tenant.Id;
        var owner = Root.Database.OwnerConnectionString;

        Assert.Equal("O", (await ScalarAdminAsync("""
            SELECT g.tgenabled::text FROM pg_trigger g JOIN pg_class c ON c.oid = g.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'orders' AND c.relname = 'lab_result' AND g.tgname = 'lab_result_immutable'
            """))?.ToString());

        // 空振りしないこと：所有者の接続で、この医療機関の値の行が見える
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
            {
                set.Parameters.AddWithValue("t", t.ToString());
                await set.ExecuteScalarAsync(Ct);
            }

            await using var count = new NpgsqlCommand("SELECT count(*) FROM orders.lab_result WHERE id = @id", connection, tx);
            count.Parameters.AddWithValue("id", hba1c);
            Assert.Equal(1L, (long)(await count.ExecuteScalarAsync(Ct))!);
            await tx.RollbackAsync(Ct);
        }

        foreach (var sql in new[]
                 {
                     "UPDATE orders.lab_result SET item_name = item_name WHERE id = @id",
                     "UPDATE orders.lab_result SET item_no = item_no WHERE id = @id", // この移行が埋めた列
                     "DELETE FROM orders.lab_result WHERE id = @id",
                 })
        {
            var error = await TryOnAsync(owner, t, (sql, [("id", hba1c)]));
            Assert.True(error is not null, $"所有者の接続で拒まれなかった：{sql}");
            Assert.Equal(Zero.Modules.Orders.OrdersModule.LabResultGuardSqlState, error!.SqlState);
            Assert.Contains("追記だけの表", error.MessageText, StringComparison.Ordinal);
        }
    }
}
