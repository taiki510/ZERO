using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果の表（orders スキーマ。設計メモ 5節・10.1 の LR-7・LR-10・LR-11）の DB での最後の守りの受入試験（#533、リスクA）。実装より先に qa が書いた。
/// アプリの接続は追記しかできない（UPDATE・DELETE は 42501）／結び付けの患者と指示の患者が違えば複合の外部キーが拒む／番号の続き方・取消した指示・結果の付いた指示の取消はトリガーが拒む／
/// NULL になれる列を含む CHECK は NULL を当てた行を拒む（lessons「CHECK と NULL」）。
/// 設計メモが決めていなくて推測した点：違反の SQLSTATE は標準の 23xxx・42501 を使い、トリガーの独自の符号は問わない（拒まれることだけ見る）。
/// 既存の行を雛形に INSERT ... SELECT で作る（雛形の列名は 5節のとおり）。
/// </summary>
public sealed class Issue533LabResultDatabaseTests : Issue533LabResultTestBase
{
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Unique = "23505";
    private const string Privilege = "42501";

    private string App => Root.Database.ConnectionString;

    private string Owner => Root.Database.OwnerConnectionString;

    private static async Task<PostgresException?> TryAsync(string connectionString, Guid tenant, string sql, params (string Name, object? Value)[] parameters)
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
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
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

    private static async Task AssertRejectedAsync(string connection, LrCtx c, string sql, string[] allowed, params (string Name, object? Value)[] parameters)
    {
        var error = await TryAsync(connection, c.S.Tenant.Id, sql, parameters);
        Assert.True(error is not null, $"拒まれなかった：{sql}");
        if (allowed.Length > 0) Assert.Contains(error!.SqlState, allowed);
    }

    private sealed record Fx(LrCtx C, Guid Report1, Guid Link1, Guid Report2, Guid Link2);

    /// <summary>P1・P1' それぞれに自動で結び付いた報告を1件ずつ作る。</summary>
    private async Task<Fx> FixtureAsync()
    {
        var c = await LrSetupAsync();
        await ImportOkAsync(c.S.Clerk, File([R("DB-1", c.O1, c.N1, c.Today), R("DB-2", c.O2, c.N2, c.Today, person: 2)]));
        async Task<Guid> Id(string sql, string a) => (Guid)(await ScalarAdminAsync(sql, ("t", c.S.Tenant.Id), ("a", a)))!;
        var r1 = await Id("SELECT id FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a", "DB-1");
        var r2 = await Id("SELECT id FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a", "DB-2");
        var l1 = (Guid)(await ScalarAdminAsync("SELECT id FROM orders.lab_result_link WHERE report_id = @r", ("r", r1)))!;
        var l2 = (Guid)(await ScalarAdminAsync("SELECT id FROM orders.lab_result_link WHERE report_id = @r", ("r", r2)))!;
        return new Fx(c, r1, l1, r2, l2);
    }

    private const string CloneLink = """
        INSERT INTO orders.lab_result_link (tenant_id, id, report_id, link_no, patient_id, lab_order_id, reviewer_staff_id, method, demographics_version, identity_differ, reason, linked_by, linked_at, request_id)
        SELECT tenant_id, gen_random_uuid(), report_id, @no, @patient, @order, reviewer_staff_id, @method, demographics_version, @differ, @reason, linked_by, now(), @req
        FROM orders.lab_result_link WHERE id = @src
        """;

    private static (string, object?)[] LinkArgs(Guid src, int no, Guid? patient, Guid? order, string method = "manual", bool differ = false, string? reason = null, Guid? req = null) =>
        [("src", src), ("no", (short)no), ("patient", patient), ("order", order), ("method", method), ("differ", differ), ("reason", reason), ("req", req ?? Guid.NewGuid())];

    // ---------- 追記だけ（確定版の表） ----------

    [Fact]
    [Trait("Req", "REQ-601-5")]
    public async Task DB_the_app_connection_can_only_select_and_insert_and_never_update_or_delete_the_result_tables_and_even_the_owner_cannot_change_a_stored_value_or_the_source_code()
    {
        var f = await FixtureAsync();
        foreach (var table in new[] { "lab_result_import", "lab_report", "lab_result", "lab_result_link" })
        {
            await AssertRejectedAsync(App, f.C, $"UPDATE orders.{table} SET tenant_id = tenant_id", [Privilege]);
            await AssertRejectedAsync(App, f.C, $"DELETE FROM orders.{table}", [Privilege]);
        }

        await AssertRejectedAsync(App, f.C, "DELETE FROM orders.lab_result_unlink", [Privilege]);
        await AssertRejectedAsync(App, f.C, "UPDATE orders.lab_result_unlink SET reason = reason", [Privilege]);
        // 検査会社の符号と形式は、設定の表でも変えられない（名前と active は変えられる）
        await AssertRejectedAsync(App, f.C, "UPDATE orders.lab_result_source SET code = 'LABQ'", []);
        await AssertRejectedAsync(App, f.C, "UPDATE orders.lab_result_source SET format = 'zero-fictional-v1', code = 'LABQ'", []);
        Assert.Null(await TryAsync(App, f.C.S.Tenant.Id, "UPDATE orders.lab_result_source SET name = '新しい名前', active = true, updated_at = now()"));
    }

    // ---------- 結び付けの患者と指示の患者（LR-7） ----------

    [Fact]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-001")]
    public async Task DB_a_link_row_whose_patient_differs_from_the_orders_patient_is_refused_by_the_composite_foreign_key_and_an_unlink_row_of_another_patient_too()
    {
        var f = await FixtureAsync();
        var p1 = Guid.Parse(f.C.P1);
        var p2 = Guid.Parse(f.C.P2);
        var o1 = Guid.Parse(f.C.O1);
        var o2 = Guid.Parse(f.C.O2);
        // 先に P1 の結び付け 1 を取り消した状態を作る（番号 2 を足せるように）
        await using (var conn = new NpgsqlConnection(Owner))
        {
            await conn.OpenAsync(Ct);
            await using var cmd = new NpgsqlCommand("""
                SELECT set_config('zero.tenant_id', @t, false);
                INSERT INTO orders.lab_result_unlink (tenant_id, link_id, report_id, patient_id, reason, unlinked_by, unlinked_at, request_id)
                VALUES (@t::uuid, @l, @r, @p, '試験の取消', @by, now(), gen_random_uuid())
                """, conn);
            cmd.Parameters.AddWithValue("t", f.C.S.Tenant.Id.ToString());
            cmd.Parameters.AddWithValue("l", f.Link1);
            cmd.Parameters.AddWithValue("r", f.Report1);
            cmd.Parameters.AddWithValue("p", p1);
            cmd.Parameters.AddWithValue("by", f.C.S.ClerkStaffId);
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        // 指示 O1（P1 の指示）に患者 P2 で結び付ける → 外部キーが拒む
        await AssertRejectedAsync(App, f.C, CloneLink, [ForeignKey], LinkArgs(f.Link1, 2, p2, o1, differ: true, reason: "理由"));
        // 指示 O2（P2 の指示）に患者 P1 で
        await AssertRejectedAsync(App, f.C, CloneLink, [ForeignKey], LinkArgs(f.Link1, 2, p1, o2, differ: true, reason: "理由"));
        // 整合する組（P1 と O1）は通る：雛形が正しいことの確かめ
        Assert.Null(await TryAsync(App, f.C.S.Tenant.Id, CloneLink, LinkArgs(f.Link1, 2, p1, o1, differ: true, reason: "理由")));
        // 別の患者の取消の行。結び付け 1 は上で取消済み（同じ結び付けへの 2 度目の取消は主キーの重複 23505 が先に出る）なので、
        // まだ取り消していない P2 の結び付け（Link2）に、患者 P1 を名乗る取消を足し、複合外部キーが拒むことを確かめる
        const string UnlinkAs = """
            INSERT INTO orders.lab_result_unlink (tenant_id, link_id, report_id, patient_id, reason, unlinked_by, unlinked_at, request_id)
            SELECT tenant_id, id, report_id, @p, '別の患者を名乗る', linked_by, now(), gen_random_uuid() FROM orders.lab_result_link WHERE id = @l
            """;
        await AssertRejectedAsync(App, f.C, UnlinkAs, [ForeignKey], ("p", p1), ("l", f.Link2));
        Assert.Null(await TryAsync(App, f.C.S.Tenant.Id, UnlinkAs, ("p", p2), ("l", f.Link2))); // 同じ患者なら入る（雛形の確かめ）
    }

    // ---------- CHECK と NULL ----------

    [Fact]
    [Trait("Req", "REQ-602-2")]
    public async Task DB_check_constraints_refuse_rows_with_NULL_in_the_columns_they_guard_auto_without_order_difference_without_reason_manual_without_request_id()
    {
        var f = await FixtureAsync();
        var p1 = Guid.Parse(f.C.P1);
        var o1 = Guid.Parse(f.C.O1);
        // 先に番号の続きを可能にするため、同じ報告の既存の結び付けを使わずに別の報告へ：雛形の報告を差し替える（report_id は雛形のまま、番号 1 の重複は Unique で拒まれうるので allowed に含める）
        string[] bad = [Check, Unique, "P0001", "ZR001", "ZR002", "ZR003", "ZR004"];
        // 自動は指示が必須（NULL を当てる）
        await AssertRejectedAsync(App, f.C, CloneLink, bad, LinkArgs(f.Link1, 1, p1, null, "auto"));
        // 自動は identity_differ が偽・理由なし・requestId なし
        await AssertRejectedAsync(App, f.C, CloneLink, bad, LinkArgs(f.Link1, 1, p1, o1, "auto", differ: true, reason: "理由"));
        await AssertRejectedAsync(App, f.C, CloneLink, bad, LinkArgs(f.Link1, 1, p1, o1, "auto", req: Guid.NewGuid()));
        // 違いがあるのに理由が NULL・空白だけ
        await AssertRejectedAsync(App, f.C, CloneLink, bad, LinkArgs(f.Link1, 2, p1, o1, differ: true, reason: null));
        await AssertRejectedAsync(App, f.C, CloneLink, bad, LinkArgs(f.Link1, 2, p1, o1, differ: true, reason: " 　 "));
        // 手の結び付けは requestId が必須
        await AssertRejectedAsync(App, f.C, CloneLink.Replace("@req", "NULL", StringComparison.Ordinal), bad, LinkArgs(f.Link1, 2, p1, o1).Where(a => a.Item1 != "req").ToArray());
        // 値の版は 1 だけ（訂正は M3-05）
        await AssertRejectedAsync(App, f.C, """
            INSERT INTO orders.lab_result (tenant_id, id, report_id, item_code, item_name, version_number, value_kind, value_text, value_numeric, unit, reference_low, reference_high, reference_text, lab_flag, import_id, item_no)
            SELECT tenant_id, gen_random_uuid(), report_id, 'V2', item_name, 2, value_kind, value_text, value_numeric, unit, reference_low, reference_high, reference_text, lab_flag, import_id, item_no FROM orders.lab_result LIMIT 1
            """, [Check]);
        // 数の値は numeric が要る・文字の値には要らない、基準の下限 > 上限、印の閉じた集合
        foreach (var set in new[] { "value_numeric = NULL", "reference_low = 9, reference_high = 1", "lab_flag = 'Z'", "unit = NULL", "value_kind = 'x'" })
            await AssertRejectedAsync(Owner, f.C, $"UPDATE orders.lab_result SET {set}", []); // 所有者でも CHECK・NOT NULL は拒む（UPDATE の権限の拒否より前に確かめられない場合は 42501 も可）
    }

    // ---------- 番号の続き方・取消した指示・結果の付いた指示の取消（トリガー） ----------

    [Fact]
    [Trait("Req", "REQ-602-6")]
    public async Task DB_triggers_refuse_link_numbers_that_skip_or_repeat_while_a_live_link_exists_a_link_to_a_cancelled_order_and_cancelling_an_order_with_a_live_link()
    {
        var f = await FixtureAsync();
        var p1 = Guid.Parse(f.C.P1);
        var o1 = Guid.Parse(f.C.O1);
        // 生きている結び付け（番号 1）があるまま、番号 2 を足す・番号 1 を重ねる・番号 3 に飛ぶ
        await AssertRejectedAsync(App, f.C, CloneLink, [], LinkArgs(f.Link1, 2, p1, o1, differ: true, reason: "理由"));
        await AssertRejectedAsync(App, f.C, CloneLink, [Unique], LinkArgs(f.Link1, 1, p1, o1, differ: true, reason: "理由"));
        await AssertRejectedAsync(App, f.C, CloneLink, [], LinkArgs(f.Link1, 3, p1, o1, differ: true, reason: "理由"));
        // 結果の付いた指示の取消の行は、アプリの接続でも所有者でも拒まれる
        await AssertRejectedAsync(App, f.C, """
            INSERT INTO orders.lab_order_cancellation (tenant_id, id, lab_order_id, patient_id, cancelled_version_id, cause, reason, cancelled_by, cancelled_at, request_id)
            SELECT v.tenant_id, gen_random_uuid(), v.lab_order_id, v.patient_id, v.id, 'mixup', '試験', v.finalized_by, now(), gen_random_uuid()
            FROM orders.lab_order_version v WHERE v.lab_order_id = @o
            """, [], ("o", o1));
    }
}
