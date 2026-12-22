using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 発行・交付・始末・出さないの記録の DB の守りの受入試験（#541、リスクA。prescription-slips.md 5.1・5.4〜5.6・5.8、12.1 の PS-12・PS-14・PS-32・PS-46 の DB）。実装より先に qa が書いた。
///
/// 行は、API で刷った本物の行を写し、試す列だけを差し替えて、実行用の接続（zero_app_login）で直接 INSERT する。差し替えない対照の行が通ることを、同じ試験の中で先に確かめる
/// （別の理由で拒まれているのを見分けるため）。SQLSTATE：CHECK 23514、外部キー 23503、一意・主キー 23505、権限と行単位のセキュリティ 42501。始末した紙の交付を拒むトリガーの符号は設計メモにない
/// （「Orders の次の空き」）ので、CHECK・外部キー・一意・権限のどれでもない拒否であることを照らす。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue541SlipDatabaseTests : Issue541SlipTestBase
{
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Unique = "23505";
    private const string Privilege = "42501";

    private static readonly string[] Tables = ["prescription_slip", "prescription_slip_handover", "prescription_slip_settlement", "prescription_slip_waiver"];

    /// <summary>実行用の接続で文を流し、拒まれたら例外を、通れば null を返す。どちらでも取り消す。</summary>
    private async Task<PostgresException?> AppAsync(Guid tenant, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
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

    private async Task<JsonObject> RowAsync(string table, string key, string id) =>
        JsonNode.Parse((string)(await ScalarAdminAsync($"SELECT to_jsonb(x)::text FROM orders.{table} x WHERE {key} = @i", ("i", Guid.Parse(id))))!)!.AsObject();

    /// <summary>row の列を changes で差し替えた行を、実行用の接続で入れる。拒まれたら SQLSTATE。</summary>
    private async Task<string?> InsertAsync(World w, string table, JsonObject row, params (string Column, object? Value)[] changes)
    {
        var next = (JsonObject)row.DeepClone();
        foreach (var (column, value) in changes)
        {
            Assert.True(next.ContainsKey(column), $"{table} に列 {column} がない（設計メモ 5節）");
            next[column] = value is null ? null : JsonValue.Create(value);
        }

        return (await AppAsync(w.Tenant.Id, $"INSERT INTO orders.{table} SELECT * FROM jsonb_populate_record(NULL::orders.{table}, @j::jsonb)", ("j", next.ToJsonString())))?.SqlState;
    }

    /// <summary>発行の行の差し替えの共通部分：新しい ID・要求の ID。</summary>
    private static (string, object?)[] Fresh(params (string, object?)[] changes) =>
        [("id", Guid.NewGuid().ToString()), ("issue_request_id", Guid.NewGuid().ToString()), .. changes];

    private static (string, object?)[] Next(JsonObject previous, string? cause, params (string, object?)[] changes) =>
        Fresh([("issue_number", (int)previous["issue_number"]! + 1), ("prev_issue_number", (int)previous["issue_number"]!), ("prev_version_number", (int)previous["version_number"]!),
            ("prev_slip_date", (string)previous["slip_date"]!), ("reissue_cause", cause), .. changes]);

    private sealed record Fixture(World W, RxOf V1, RxOf V2, JsonObject Slip1, RxOf SameP, RxOf OtherP);

    /// <summary>版1を刷り、版2へ訂正した処方（版2はまだ刷っていない）と、同じ患者の別の処方、別の患者（同じ読み）の処方。</summary>
    private async Task<Fixture> FixtureAsync()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var v1 = await FinalizedAsync(w, at);
        var slip = await IssueOkAsync(w, v1);
        var (v2, _) = await CorrectAsync(w, v1);
        return new Fixture(w, v1, v2, await RowAsync("prescription_slip", "id", slip.Id), await FinalizedAsync(w, at), await FinalizedAsync(w, await VisitAsync(w, 2)));
    }

    // ======================= PS-12・PS-14（発行の鎖） =======================

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS12_db_the_app_connection_can_only_continue_the_chain_of_slips_with_the_right_cause_version_and_date()
    {
        var f = await FixtureAsync();
        var s1 = f.Slip1;
        Task<string?> Insert(params (string, object?)[] changes) => InsertAsync(f.W, "prescription_slip", s1, changes);
        (string, object?)[] v2 = [("version_id", f.V2.V), ("version_number", 2)];
        var date = DateOnly.ParseExact((string)s1["slip_date"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        string Shift(int days) => date.AddDays(days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        // 対照：正しい第2回は通る
        Assert.Null(await Insert(Next(s1, "lost")));
        Assert.Null(await Insert(Next(s1, "other", ("reissue_reason", "架空の理由"))));
        Assert.Null(await Insert(Next(s1, "correction", v2)));
        Assert.Null(await Insert(Next(s1, "correction", [.. v2, ("slip_date", Shift(1))])));

        // 同じ版で交付年月日の違う第2回（使用期間を延ばす・縮める）
        Assert.Equal(Check, await Insert(Next(s1, "lost", ("slip_date", Shift(1)))));
        Assert.Equal(Check, await Insert(Next(s1, "lost", ("slip_date", Shift(-1)))));
        // 版が変わったのに correction でない、版が同じなのに correction、区分なし
        foreach (var cause in new[] { "lost", "print_failed", "damaged", null }) Assert.Equal(Check, await Insert(Next(s1, cause, v2)));
        Assert.Equal(Check, await Insert(Next(s1, "correction")));
        Assert.Equal(Check, await Insert(Next(s1, null)));
        Assert.Equal(Check, await Insert(Next(s1, "reprint")));
        // 訂正の後の版の交付年月日が、前の紙より前
        Assert.Equal(Check, await Insert(Next(s1, "correction", [.. v2, ("slip_date", Shift(-1))])));
        // 前の番号が飛ぶ・前の発行がない
        Assert.Equal(Check, await Insert(Next(s1, "lost", ("issue_number", 3))));
        Assert.Equal(ForeignKey, await Insert(Next(s1, "lost", ("issue_number", 3), ("prev_issue_number", 2))));
        Assert.Equal(Check, await Insert(Next(s1, "lost", ("prev_issue_number", null), ("prev_version_number", null), ("prev_slip_date", null))));
        Assert.Equal(Check, await Insert(Next(s1, "lost", ("prev_slip_date", null))));
        Assert.Equal(Check, await Insert(Next(s1, "lost", ("prev_version_number", null))));
        // 前の発行の版・交付年月日を写し違える（版を偽って correction を避ける、日付を偽って期間を延ばす）
        Assert.Equal(ForeignKey, await Insert(Next(s1, "lost", [.. v2, ("prev_version_number", 2)])));
        Assert.Equal(ForeignKey, await Insert(Next(s1, "lost", ("slip_date", Shift(1)), ("prev_slip_date", Shift(1)))));
        // 番号・第1回の重なり
        Assert.Equal(Unique, await Insert(Fresh()));
        Assert.Equal(Check, await Insert(Fresh(("issue_number", 0))));
        // 同じ職員・同じ要求の ID の2行目
        Assert.Equal(Unique, await Insert(Next(s1, "lost", ("issue_request_id", (string)s1["issue_request_id"]!))));
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS12_db_a_slip_cannot_go_back_to_an_older_version()
    {
        var f = await FixtureAsync();
        var second = await RowAsync("prescription_slip", "id", (await IssueOkAsync(f.W, f.V2, "correction")).Id);
        (string, object?)[] v1 = [("version_id", f.V1.V), ("version_number", 1)];
        Assert.Null(await InsertAsync(f.W, "prescription_slip", second, Next(second, "lost"))); // 対照
        foreach (var cause in new[] { "correction", "lost" })
            Assert.Equal(Check, await InsertAsync(f.W, "prescription_slip", second, Next(second, cause, v1)));
    }

    [Fact]
    [Trait("Req", "REQ-511-1")]
    [Trait("Hazard", "HZ-562")]
    public async Task PS12_db_a_slip_points_to_a_finalized_version_of_its_own_prescription_patient_and_physician()
    {
        var f = await FixtureAsync();
        Task<string?> Insert(params (string, object?)[] changes) => InsertAsync(f.W, "prescription_slip", f.Slip1, Next(f.Slip1, "lost", changes));
        Assert.Null(await Insert());
        Assert.Equal(ForeignKey, await Insert(("version_id", f.SameP.V)));                       // 同じ患者の別の処方の版
        Assert.Equal(ForeignKey, await Insert(("version_id", f.OtherP.V)));                      // 別の患者の処方の版
        Assert.Equal(ForeignKey, await Insert(("patient_id", f.OtherP.At.P)));                   // 患者だけを差し替える
        Assert.Equal(ForeignKey, await Insert(("prescriber", f.W.S.ClerkStaffId.ToString())));   // 確定した医師でない職員を刷る医師にする
        Assert.Equal(ForeignKey, await Insert(("version_id", Guid.NewGuid().ToString())));
        // 第1回でも同じ（別の処方の第1回として、P1' の版を P1 の患者で刷る）
        Assert.Null(await InsertAsync(f.W, "prescription_slip", f.Slip1, Fresh(("prescription_id", f.OtherP.Rx), ("version_id", f.OtherP.V), ("patient_id", f.OtherP.At.P))));
        Assert.Equal(ForeignKey, await InsertAsync(f.W, "prescription_slip", f.Slip1, Fresh(("prescription_id", f.OtherP.Rx), ("version_id", f.OtherP.V))));
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    [Trait("Hazard", "HZ-564")]
    public async Task PS14_db_reasons_forms_insurance_positions_and_the_stored_text_keep_their_shape()
    {
        var f = await FixtureAsync();
        Task<string?> Second(string cause, params (string, object?)[] changes) => InsertAsync(f.W, "prescription_slip", f.Slip1, Next(f.Slip1, cause, changes));
        Assert.Null(await Second("lost"));
        Assert.Equal(Check, await Second("other"));                                                                 // other は理由が要る
        Assert.Equal(Check, await Second("other", ("reissue_reason", "  ")));
        Assert.Equal(Check, await Second("lost", ("reissue_reason", new string('あ', 201))));
        Assert.Equal(Check, await InsertAsync(f.W, "prescription_slip", f.Slip1,                                    // 第1回に理由だけ
            Fresh(("prescription_id", f.SameP.Rx), ("version_id", f.SameP.V), ("reissue_reason", "架空の理由"))));
        Assert.Null(await InsertAsync(f.W, "prescription_slip", f.Slip1, Fresh(("prescription_id", f.SameP.Rx), ("version_id", f.SameP.V)))); // 対照

        Assert.Equal(Check, await Second("lost", ("public_expense2_version_id", Guid.NewGuid().ToString())));       // 第1公費なしに第2公費
        Assert.Null(await Second("lost", ("public_expense1_version_id", Guid.NewGuid().ToString())));               // 公費だけの組は持てる
        Assert.Equal(Check, await Second("lost", ("insurance_selection_sequence", 0)));
        Assert.Equal(Check, await Second("lost", ("form_edition", "2027-03-01")));
        Assert.Equal(Check, await Second("lost", ("signature_mode", "stamp_image")));
        Assert.Equal(Check, await Second("lost", ("page_count", 0)));
        Assert.Equal(Check, await Second("lost", ("page_count", 21)));
        Assert.Equal(Check, await Second("lost", ("content_schema", 2)));
        Assert.Equal(Check, await Second("lost", ("content_sha256", ((string)f.Slip1["content_sha256"]!)[..63])));
        Assert.Equal(Check, await Second("lost", ("content_sha256", new string('A', 64))));
        Assert.Equal(Check, await Second("lost", ("content", "[]")));
        Assert.Equal(Check, await Second("lost", ("content", "{\"schema\":1,\"schema\":1}")));
        Assert.Equal(Check, await Second("lost", ("content", "{\"x\":\"" + new string('a', 262_144) + "\"}")));
    }

    // ======================= PS-32（交付・始末） =======================

    [Fact]
    [Trait("Req", "REQ-511-5")]
    [Trait("Hazard", "HZ-560")]
    [Trait("Hazard", "HZ-562")]
    public async Task PS32_db_a_settled_slip_cannot_be_handed_over_and_handover_and_settlement_name_the_patient_of_the_slip()
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        var handed = await IssueOkAsync(w, r);
        await OkAsync(await HandOverAsync(w.Clerk, handed.Id, r.At), System.Net.HttpStatusCode.OK);
        var settled = await IssueOkAsync(w, r, "lost");
        await OkAsync(await SettleAsync(w.Clerk, settled.Id, r.At, "retrieved"), System.Net.HttpStatusCode.OK);
        var fresh = await IssueOkAsync(w, r, "damaged");
        var other = await VisitAsync(w, 2);
        var handover = await RowAsync("prescription_slip_handover", "slip_id", handed.Id);
        var settlement = await RowAsync("prescription_slip_settlement", "slip_id", settled.Id);
        static (string, object?)[] On(Slip slip, params (string, object?)[] changes) => [("slip_id", slip.Id), ("request_id", Guid.NewGuid().ToString()), .. changes];

        Assert.Null(await InsertAsync(w, "prescription_slip_handover", handover, On(fresh))); // 対照
        var refused = await InsertAsync(w, "prescription_slip_handover", handover, On(settled));
        Assert.NotNull(refused);
        Assert.DoesNotContain(refused, new[] { Check, ForeignKey, Unique, Privilege });
        Assert.Equal(Unique, await InsertAsync(w, "prescription_slip_handover", handover, On(handed)));
        Assert.Equal(ForeignKey, await InsertAsync(w, "prescription_slip_handover", handover, On(fresh, ("patient_id", other.P))));
        Assert.Equal(Unique, await InsertAsync(w, "prescription_slip_handover", handover, ("slip_id", fresh.Id))); // 同じ職員・同じ要求

        Assert.Null(await InsertAsync(w, "prescription_slip_settlement", settlement, On(fresh)));
        Assert.Null(await InsertAsync(w, "prescription_slip_settlement", settlement, On(fresh, ("outcome", "pharmacy_notified")))); // 交付の記録のない紙にも、薬局に連絡したと記録できる
        Assert.Null(await InsertAsync(w, "prescription_slip_settlement", settlement, On(handed)));                                 // 交付した紙も始末できる
        Assert.Equal(Unique, await InsertAsync(w, "prescription_slip_settlement", settlement, On(settled)));
        Assert.Equal(ForeignKey, await InsertAsync(w, "prescription_slip_settlement", settlement, On(fresh, ("patient_id", other.P))));
        Assert.Equal(Check, await InsertAsync(w, "prescription_slip_settlement", settlement, On(fresh, ("outcome", "lost"))));
        Assert.Equal(Check, await InsertAsync(w, "prescription_slip_settlement", settlement, On(fresh, ("note", "  "))));
        Assert.Equal(Check, await InsertAsync(w, "prescription_slip_settlement", settlement, On(fresh, ("note", new string('あ', 201)))));
    }

    // ======================= PS-46（出さないの記録） =======================

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    [Trait("Hazard", "HZ-562")]
    public async Task PS46_db_a_waiver_points_to_a_version_of_its_own_prescription_and_patient_once()
    {
        var f = await FixtureAsync();
        await OkAsync(await WaiveAsync(f.W.Physician, f.V2, "other", "架空の補足"), System.Net.HttpStatusCode.OK);
        var row = await RowAsync("prescription_slip_waiver", "version_id", f.V2.V);
        static (string, object?)[] On(RxOf r, int version, params (string, object?)[] changes) =>
            [("version_id", r.V), ("version_number", version), ("prescription_id", r.Rx), ("patient_id", r.At.P), ("request_id", Guid.NewGuid().ToString()), .. changes];

        Assert.Null(await InsertAsync(f.W, "prescription_slip_waiver", row, On(f.V1, 1))); // 対照（今の版かは DB で守らない。5.8）
        Assert.Equal(Unique, await InsertAsync(f.W, "prescription_slip_waiver", row, On(f.V2, 2)));                                     // 同じ版の2行目
        Assert.Equal(ForeignKey, await InsertAsync(f.W, "prescription_slip_waiver", row, On(f.V1, 1, ("version_id", f.SameP.V))));       // 別の処方の版
        Assert.Equal(ForeignKey, await InsertAsync(f.W, "prescription_slip_waiver", row, On(f.V1, 2)));                                 // 版の番号の写し違え
        Assert.Equal(ForeignKey, await InsertAsync(f.W, "prescription_slip_waiver", row, On(f.V1, 1, ("patient_id", f.OtherP.At.P))));   // 別の患者
        Assert.Equal(Check, await InsertAsync(f.W, "prescription_slip_waiver", row, On(f.V1, 1, ("note", null))));                      // other は補足が要る
        Assert.Equal(Check, await InsertAsync(f.W, "prescription_slip_waiver", row, On(f.V1, 1, ("note", "  "))));
        Assert.Equal(Check, await InsertAsync(f.W, "prescription_slip_waiver", row, On(f.V1, 1, ("reason", "no_need"))));
        Assert.Null(await InsertAsync(f.W, "prescription_slip_waiver", row, On(f.V1, 1, ("reason", "pharmacy_inquiry"), ("note", null))));
        Assert.Equal(Unique, await InsertAsync(f.W, "prescription_slip_waiver", row, On(f.V1, 1, ("request_id", (string)row["request_id"]!))));
    }

    // ======================= 追記だけ・医療機関の分離（5.1） =======================

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Req", "NFR-027")]
    public async Task The_app_role_can_only_append_to_the_four_tables_and_cannot_rewrite_or_delete_their_rows()
    {
        var f = await FixtureAsync();
        var slip = (string)f.Slip1["id"]!;
        await OkAsync(await SettleAsync(f.W.Clerk, slip, f.V1.At), System.Net.HttpStatusCode.OK);
        await OkAsync(await WaiveAsync(f.W.Physician, f.V2), System.Net.HttpStatusCode.OK);
        foreach (var table in Tables)
        {
            foreach (var allowed in new[] { "SELECT", "INSERT" })
                Assert.True((bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app_login', 'orders.{table}', '{allowed}')"))!, $"{table} {allowed}");
            foreach (var refused in new[] { "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER" })
                Assert.False((bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app_login', 'orders.{table}', '{refused}')"))!, $"{table} {refused}");
            Assert.False((bool)(await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app_login', 'orders.{table}', 'UPDATE')"))!, $"{table} 列の UPDATE");
        }

        foreach (var sql in new[]
                 {
                     "UPDATE orders.prescription_slip SET content = '{}'", "UPDATE orders.prescription_slip SET slip_date = slip_date + 1", "DELETE FROM orders.prescription_slip",
                     "UPDATE orders.prescription_slip_handover SET handed_at = now()", "DELETE FROM orders.prescription_slip_handover",
                     "UPDATE orders.prescription_slip_settlement SET outcome = 'retrieved'", "DELETE FROM orders.prescription_slip_settlement",
                     "UPDATE orders.prescription_slip_waiver SET reason = 'other'", "DELETE FROM orders.prescription_slip_waiver",
                 })
            Assert.Equal(Privilege, (await AppAsync(f.W.Tenant.Id, sql))?.SqlState);
    }

    [Fact]
    [Trait("Req", "NFR-027")]
    public async Task The_four_tables_are_isolated_per_tenant_with_forced_row_security()
    {
        var f = await FixtureAsync();
        await OkAsync(await HandOverAsync(f.W.Clerk, (await IssueOkAsync(f.W, f.SameP)).Id, f.SameP.At), System.Net.HttpStatusCode.OK);
        await OkAsync(await SettleAsync(f.W.Clerk, (string)f.Slip1["id"]!, f.V1.At), System.Net.HttpStatusCode.OK);
        await OkAsync(await WaiveAsync(f.W.Physician, f.V2), System.Net.HttpStatusCode.OK);
        var other = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        foreach (var table in Tables)
        {
            Assert.Equal(true, await ScalarAdminAsync($"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'orders.{table}'::regclass"));
            Assert.True(await VisibleAsync(f.W.Tenant.Id, table) > 0, $"{table}：自分の医療機関の行が見えない");
            Assert.Equal(0, await VisibleAsync(other.Id, table));
        }

        // 別の医療機関の文脈から、この医療機関の行は足せない（値はどれも正しいので、行単位のセキュリティだけが拒む）
        var next = (JsonObject)f.Slip1.DeepClone();
        foreach (var (column, value) in Next(f.Slip1, "lost")) next[column] = value is null ? null : JsonValue.Create(value);
        const string Sql = "INSERT INTO orders.prescription_slip SELECT * FROM jsonb_populate_record(NULL::orders.prescription_slip, @j::jsonb)";
        Assert.Null(await AppAsync(f.W.Tenant.Id, Sql, ("j", next.ToJsonString())));
        Assert.Equal(Privilege, (await AppAsync(other.Id, Sql, ("j", next.ToJsonString())))?.SqlState);
    }

    private async Task<long> VisibleAsync(Guid tenant, string table)
    {
        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        await using var count = new NpgsqlCommand($"SELECT count(*) FROM orders.{table}", connection, tx);
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }
}
