using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 印刷・交付・渡し方の表と、測定の一覧の血圧の組の、DB での守り（#550 の C。docs/specs/documents.md 5.1・5.4・5.6・7.3、22.3 の K5・K7）の受入試験。実装より先に qa が書いた。
/// アプリの確かめを通さず、実行用（zero_app）と所有者の接続から直接書く。行は API で作った本物の行を読み、狙った列だけを変える。条件だけを正しくした「対照」が通ることも確かめる。
/// 所有者のトリガーの符号は、設計メモに番号がないので、拒まれることだけを見る。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550PrintDatabaseTests : Issue550PrintBase
{
    private const string ForeignKey = "23503";
    private const string Check = "23514";
    private const string Unique = "23505";
    private const string NotNull = "23502";
    private const string Denied = "42501";
    private const string PrintTable = "documents.document_print";
    private const string HandoverTable = "documents.document_handover";
    private const string MethodTable = "documents.handover_method";

    // ---------- 接続の補助（Issue550DatabaseTests と同じ形） ----------

    private sealed class Tx(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        public async Task<long> CountAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        public async Task InsertAsync(string table, JsonObject row)
        {
            await using var command = new NpgsqlCommand($"INSERT INTO {table} SELECT * FROM jsonb_populate_record(NULL::{table}, @j)", connection, transaction);
            command.Parameters.Add(new NpgsqlParameter("j", NpgsqlDbType.Jsonb) { Value = row.ToJsonString() });
            await command.ExecuteNonQueryAsync(Ct);
        }

        /// <summary>流して SQLSTATE を返す（通れば null）。どちらでも元へ戻す。遅らせて照らす外部キーも、戻す前に照らす。</summary>
        public async Task<string?> TryAsync(Func<Tx, Task> action)
        {
            await transaction.SaveAsync("try", Ct);
            try
            {
                await action(this);
                await ExecAsync("SET CONSTRAINTS ALL IMMEDIATE");
                return null;
            }
            catch (PostgresException ex)
            {
                return ex.SqlState;
            }
            finally
            {
                await transaction.RollbackAsync("try", Ct);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private static async Task<Tx> OpenTxAsync(string connectionString, Guid tenant)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var tx = await connection.BeginTransactionAsync(Ct);
        await using var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx);
        set.Parameters.AddWithValue("t", tenant.ToString());
        await set.ExecuteScalarAsync(Ct);
        return new Tx(connection, tx);
    }

    private Task<Tx> AppAsync(Guid tenant) => OpenTxAsync(Root.Database.ConnectionString, tenant);

    private Task<Tx> OwnerAsync(Guid tenant) => OpenTxAsync(Root.Database.OwnerConnectionString, tenant);

    private async Task<JsonObject[]> RowsAsync(string table, string where, params (string Name, object Value)[] parameters)
    {
        var text = (string)(await ScalarAdminAsync($"SELECT coalesce(jsonb_agg(to_jsonb(x)), '[]')::text FROM {table} x WHERE {where}", parameters))!;
        return [.. JsonNode.Parse(text)!.AsArray().Select(r => r!.AsObject())];
    }

    private static JsonObject Edit(JsonObject row, params (string Column, JsonNode? Value)[] changes)
    {
        var copy = row.DeepClone().AsObject();
        foreach (var (column, value) in changes)
        {
            Assert.True(copy.ContainsKey(column), $"表に列 {column} がない（設計メモ 5.6 の名前）");
            copy[column] = value;
        }

        return copy;
    }

    private static string NewId() => Guid.NewGuid().ToString();

    // ---------- DOC-18〜20：印刷・交付の行 ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-590")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC18_DOC19_HZ583_the_database_refuses_a_print_of_another_patient_or_version_and_a_half_kind_purpose_or_acknowledgement()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        var (_, otherVersion) = await FinalPlanAsync(w, goal: "架空の別の目標");
        var (_, theirVersion) = await FinalPlanAsync(w, w.E2, w.P2);
        await PrintOkAsync(w.Clerk, doc, version);
        await CopyPrintOkAsync(w.Doctor, doc, version);
        var rows = await PrintRowsAsync(version);
        var (handout, copy) = (rows.Single(r => (string)r["print_kind"]! == "handout"), rows.Single(r => (string)r["print_kind"]! == "copy"));
        foreach (var (name, open) in new[] { ("実行用", AppAsync(w.Tenant)), ("所有者", OwnerAsync(w.Tenant)) })
        {
            await using var tx = await open;
            Task<string?> Insert(JsonObject from, params (string Column, JsonNode? Value)[] changes) =>
                tx.TryAsync(t => t.InsertAsync(PrintTable, Edit(Edit(from, ("id", NewId()), ("request_id", NewId()), ("print_number", 90)), changes)));
            async Task Expect(string? state, JsonObject from, string what, params (string Column, JsonNode? Value)[] changes)
            {
                var actual = await Insert(from, changes);
                Assert.True(state == actual, $"{name}：{what}：{actual ?? "通った"}");
            }

            await Expect(null, handout, "対照：渡すための印刷");
            await Expect(null, copy, "対照：写し");
            await Expect(null, handout, "対照：氏名を確かめた印", ("acknowledged_demographics_version", 1));
            await Expect(null, copy, "対照：別の患者の値を確かめた印", ("unlinked_sources_acknowledged", true));
            await Expect(ForeignKey, handout, "患者が違う", ("patient_id", w.P2));
            await Expect(ForeignKey, handout, "別の文書の版", ("version_id", otherVersion));
            await Expect(ForeignKey, handout, "別の患者の版", ("version_id", theirVersion));
            await Expect(ForeignKey, handout, "別の患者の版と患者", ("version_id", theirVersion), ("patient_id", w.P2));
            await Expect(ForeignKey, handout, "見つからない（確定していない）版", ("version_id", NewId()));
            await Expect(Check, copy, "目的のない写し", ("purpose", null));
            await Expect(Check, handout, "目的のある渡すための印刷", ("purpose", "referral"));
            await Expect(Check, copy, "知らない目的", ("purpose", "unknown_purpose"));
            await Expect(Check, handout, "知らない種類", ("print_kind", "unknown"));
            await Expect(Check, copy, "写しに氏名の印", ("acknowledged_demographics_version", 1));
            await Expect(Check, handout, "渡すための印刷に、別の患者の値を確かめた印", ("unlinked_sources_acknowledged", true));
            foreach (var column in new[] { "patient_id", "version_id", "print_kind", "unlinked_sources_acknowledged", "composed_sha256", "printed_by", "printed_at", "request_id" }) await Expect(NotNull, handout, $"{column} がない", (column, null));
            await Expect(Unique, handout, "印刷の番号が重なる", ("print_number", (int)handout["print_number"]!));
            await Expect(Unique, handout, "同じ要求", ("request_id", (string)handout["request_id"]!));
        }
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC20_HZ592_the_database_refuses_a_handover_of_another_patient_or_version_or_by_an_unknown_method()
    {
        var w = await WorldAsync();
        var b = await WorldAsync("kakuu-02", "架空第二クリニック", 50);
        var (doc, version) = await FinalPlanAsync(w);
        var (_, otherVersion) = await FinalPlanAsync(w, goal: "架空の別の目標");
        var (_, theirVersion) = await FinalPlanAsync(w, w.E2, w.P2);
        await PrintAndHandOverAsync(w, doc, version);
        var row = Assert.Single(await HandoverRowsAsync(version));
        var foreignMethod = await MethodIdAsync(b.Clerk);
        await using var tx = await AppAsync(w.Tenant);
        async Task Expect(string? state, string what, params (string Column, JsonNode? Value)[] changes)
        {
            var actual = await tx.TryAsync(t => t.InsertAsync(HandoverTable, Edit(Edit(row, ("id", NewId()), ("request_id", NewId())), changes)));
            Assert.True(state == actual, $"{what}：{actual ?? "通った"}");
        }

        await Expect(null, "対照：同じ版をもう一度渡す");
        await Expect(null, "対照：受付なし", ("encounter_id", null));
        await Expect(ForeignKey, "患者が違う", ("patient_id", w.P2));
        await Expect(ForeignKey, "別の文書の版", ("version_id", otherVersion));
        await Expect(ForeignKey, "別の患者の版", ("version_id", theirVersion));
        await Expect(ForeignKey, "見つからない（確定していない）版", ("version_id", NewId()));
        await Expect(ForeignKey, "見つからない渡し方", ("method_id", NewId()));
        await Expect(ForeignKey, "別の医療機関の渡し方", ("method_id", foreignMethod));
        await Expect(Unique, "同じ要求", ("request_id", (string)row["request_id"]!));
        foreach (var column in new[] { "patient_id", "version_id", "method_id", "not_printed_acknowledged", "handed_by", "handed_at", "request_id" }) await Expect(NotNull, $"{column} がない", (column, null));
    }

    // ---------- DOC-26：追記だけ・分離 ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    [Trait("Hazard", "HZ-103")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC26_HZ103_print_and_handover_rows_are_append_only_even_for_the_owner_and_no_row_is_visible_to_another_clinic()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await PrintAndHandOverAsync(w, doc, version);
        var other = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        await using var app = await AppAsync(w.Tenant);
        await using var owner = await OwnerAsync(w.Tenant);
        await using var foreign = await AppAsync(other.Id);

        foreach (var table in OutputTables.Append(MethodTable))
        {
            Assert.True(1 == await CountAsync("SELECT count(*) FROM pg_class WHERE oid = @c::regclass AND relrowsecurity AND relforcerowsecurity", ("c", table)), $"{table} に行単位のセキュリティがない");
            foreach (var (privilege, granted) in new[] { ("SELECT", 1), ("INSERT", 1), ("DELETE", 0), ("TRUNCATE", 0), ("TRIGGER", 0), ("REFERENCES", 0) })
                Assert.True(granted == await CountAsync("SELECT has_table_privilege('zero_app', @c, @p)::int", ("c", table), ("p", privilege)), $"{table} の {privilege}");
            Assert.True((table == MethodTable ? 1 : 0) == await CountAsync("SELECT has_any_column_privilege('zero_app', @c, 'UPDATE')::int", ("c", table)), $"{table} の UPDATE");
            Assert.Equal(Denied, await app.TryAsync(t => t.ExecAsync($"DELETE FROM {table}")));
            Assert.True(await app.CountAsync($"SELECT count(*) FROM {table}") > 0, $"場面の {table} に行がない");
            Assert.True(await foreign.CountAsync($"SELECT count(*) FROM {table}") == 0, $"{table} が別の医療機関に見えた");
            var row = (await RowsAsync(table, "x.tenant_id = @t", ("t", w.Tenant)))[0];
            Assert.Equal(Denied, await foreign.TryAsync(t => t.InsertAsync(table, row))); // 別の医療機関の行を足せない
        }

        foreach (var (table, set) in new[]
                 {
                     (PrintTable, "acknowledged_demographics_version = 1"), (PrintTable, "printed_at = printed_at - interval '1 day'"), (PrintTable, "printed_by = gen_random_uuid()"),
                     (HandoverTable, "encounter_id = NULL"), (HandoverTable, "handed_at = handed_at - interval '1 day'"), (HandoverTable, "not_printed_acknowledged = true"), (HandoverTable, "handed_by = gen_random_uuid()"),
                 })
        {
            Assert.Equal(Denied, await app.TryAsync(t => t.ExecAsync($"UPDATE {table} SET {set}")));
            Assert.True(await owner.TryAsync(t => t.ExecAsync($"UPDATE {table} SET {set}")) is not null, $"所有者の接続で {table} の {set} が通った");
        }

        // 実行用の2つの接続は、読んだ表のロックを持ったままなので、所有者の TRUNCATE の前に閉じる（閉じないと、守りでなくロック待ちで止まる）
        await app.DisposeAsync();
        await foreign.DisposeAsync();
        foreach (var table in OutputTables)
        {
            Assert.True(await owner.TryAsync(t => t.ExecAsync($"DELETE FROM {table}")) is not null, $"所有者の接続で {table} の行を消せた");
            Assert.True(await owner.TryAsync(t => t.ExecAsync($"TRUNCATE {table}")) is not null, $"所有者の接続で {table} を空にできた");
        }
    }

    // ---------- K7：渡し方 ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC20_K7_HZ592_the_app_connection_cannot_switch_off_or_delete_the_method_of_handing_over_at_the_window_nor_change_its_code()
    {
        var w = await WorldAsync();
        await MethodsAsync(w.Clerk); // 標準の3つが入る
        await using var tx = await AppAsync(w.Tenant);

        Assert.Null(await tx.TryAsync(t => t.ExecAsync($"UPDATE {MethodTable} SET active = false WHERE code = 'mail'"))); // 対照
        Assert.Null(await tx.TryAsync(t => t.ExecAsync($"UPDATE {MethodTable} SET label = '架空の窓口' WHERE code = 'in_person'"))); // 名前は変えられる
        Assert.Equal(Check, await tx.TryAsync(t => t.ExecAsync($"UPDATE {MethodTable} SET active = false WHERE code = 'in_person'")));
        Assert.True(await tx.TryAsync(t => t.ExecAsync($"UPDATE {MethodTable} SET code = 'renamed' WHERE code = 'in_person'")) is not null, "窓口で手渡しの符号を変えられた（その後に使わないにできる）");
        Assert.Equal(Denied, await tx.TryAsync(t => t.ExecAsync($"DELETE FROM {MethodTable} WHERE code = 'mail'")));
        // 使わない行を、初めから足すこともできない
        var row = (await RowsAsync(MethodTable, "x.tenant_id = @t AND x.code = 'in_person'", ("t", w.Tenant)))[0];
        var other = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        await using var fresh = await AppAsync(other.Id);
        Assert.Null(await fresh.TryAsync(t => t.InsertAsync(MethodTable, Edit(row, ("id", NewId()), ("tenant_id", other.Id.ToString()))))); // 対照
        Assert.Equal(Check, await fresh.TryAsync(t => t.InsertAsync(MethodTable, Edit(row, ("id", NewId()), ("tenant_id", other.Id.ToString()), ("active", false)))));
    }

    // ---------- K5：測定の一覧の血圧の組 ----------

    /// <summary>5.4：測定の一覧の行は、2つ目の ID と値が両方あるか両方ないか。同じ測定値を上と下に入れられない。ほかの種類の欄の条件は変えない。</summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-586")]
    public async Task DOC06_K5_HZ586_the_database_takes_a_pair_in_the_list_of_measurements_only_with_two_different_ids_and_two_values()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        // 体重だけの行を手本にし、血圧の上・下の写しを直接入れる
        var letter = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("measurements", s.Weight).List("labs", s.Hba1c));
        var rows = await RowsAsync("documents.draft_source", "x.document_id = @d", ("d", Guid.Parse(letter.Id)));
        var (measured, lab) = (rows.Single(r => (string)r["source_id"]! == s.Weight.Id), rows.Single(r => (string)r["source_id"]! == s.Hba1c.Id));
        await using var tx = await AppAsync(w.Tenant);
        async Task Expect(string? state, JsonObject from, string what, params (string Column, JsonNode? Value)[] changes)
        {
            var actual = await tx.TryAsync(t => t.InsertAsync("documents.draft_source", Edit(Edit(from, ("id", NewId()), ("position", 40)), changes)));
            Assert.True(state == actual, $"{what}：{actual ?? "通った"}");
        }

        await Expect(null, measured, "対照：血圧の組", ("source_id", s.Sbp.Id), ("source2_id", s.Dbp.Id), ("value_text", "152"), ("value2_text", "94"), ("unit", "mm[Hg]"));
        await Expect(null, measured, "対照：1つの値", ("source_id", s.Height.Id), ("value_text", "165.2"), ("unit", "cm"));
        await Expect(Check, measured, "同じ測定値を上と下に", ("source_id", s.Sbp.Id), ("source2_id", s.Sbp.Id), ("value_text", "152"), ("value2_text", "152"));
        await Expect(Check, measured, "2つ目の ID だけ", ("source_id", s.Sbp.Id), ("source2_id", s.Dbp.Id), ("value_text", "152"));
        await Expect(Check, measured, "2つ目の値だけ", ("source_id", s.Sbp.Id), ("value_text", "152"), ("value2_text", "94"));
        await Expect(Check, lab, "検査結果の行に2つ目", ("source_id", s.Fpg.Id), ("source2_id", s.Dbp.Id), ("value2_text", "94"));

        // 確定した版の写しの行も同じ（これから作る版の子の行として、版より先に書く）
        var version = await FinalizeDocAsync(w.Doctor, letter);
        var final = (await RowsAsync("documents.version_source", "x.version_id = @v AND x.source_id = @s", ("v", Guid.Parse(version)), ("s", Guid.Parse(s.Weight.Id))))[0];
        foreach (var (second, value) in new[] { (s.Sbp.Id, "152"), (s.Dbp.Id, null), ((string?)null, "94") })
            Assert.Equal(Check, await tx.TryAsync(t => t.InsertAsync("documents.version_source", Edit(final, ("id", NewId()), ("version_id", NewId()), ("source_id", s.Sbp.Id), ("source2_id", second), ("value_text", "152"), ("value2_text", value)))));
    }
}
