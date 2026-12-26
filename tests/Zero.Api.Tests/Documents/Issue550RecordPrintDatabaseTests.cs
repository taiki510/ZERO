using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 記録の印刷の2つの表の、DB での守り（#550 の D。docs/specs/documents.md 7.4.4・5節の「共通」、13.1 の DOC-38 の前半）の受入試験。実装より先に qa が書いた。
/// アプリの確かめを通さず、実行用（zero_app）と所有者の接続から直接書く。行は API で作った本物の行を読み、狙った列だけを変える。条件だけを正しくした「対照」が通ることも確かめる。
/// lab_link_id と報告・患者の組が実在することは DB では守れない（スキーマをまたぐ外部キーを張らない）ので、取り込みの試験（<see cref="Issue550RecordPrintExportTests"/>）で見る。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
[Trait("Req", "REQ-324")]
public sealed class Issue550RecordPrintDatabaseTests : Issue550RecordPrintBase
{
    private const string ForeignKey = "23503";
    private const string Check = "23514";
    private const string Unique = "23505";
    private const string NotNull = "23502";
    private const string Denied = "42501";

    // ---------- 接続の補助（Issue550PrintDatabaseTests と同じ形） ----------

    private sealed class Tx(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public async Task ExecAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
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

    private async Task<JsonObject[]> LinkRowsOfAsync(string printId) =>
        [.. JsonNode.Parse((string)(await ScalarAdminAsync($"SELECT coalesce(jsonb_agg(to_jsonb(x)), '[]')::text FROM {PrintLinkTable} x WHERE x.print_id = @p", ("p", Guid.Parse(printId))))!)!.AsArray().Select(r => r!.AsObject())];

    private static JsonObject Edit(JsonObject row, params (string Column, JsonNode? Value)[] changes)
    {
        var copy = row.DeepClone().AsObject();
        foreach (var (column, value) in changes)
        {
            Assert.True(copy.ContainsKey(column), $"表に列 {column} がない（設計メモ 7.4.4 の名前）");
            copy[column] = value;
        }

        return copy;
    }

    private static string NewId() => Guid.NewGuid().ToString();

    /// <summary>P1 の報告 A を引用した版を刷った行と、その結び付けの行。</summary>
    private async Task<(Rv Version, JsonObject Print, JsonObject Link)> PrintedAsync(World w)
    {
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(await LabAsync(w.Q, "DB-A")));
        var printed = await RecordPrintOkAsync(w.Doctor, version);
        return (version, Assert.Single(await RecordPrintRowsAsync(version.VersionId)), Assert.Single(await LinkRowsOfAsync((string)printed["printId"]!)));
    }

    [Fact]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC38_HZ583_the_database_refuses_a_print_of_another_patient_record_or_version_and_an_unknown_purpose()
    {
        var w = await WorldAsync();
        var (_, row, _) = await PrintedAsync(w);
        var other = await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の別の訴え");
        var theirs = await WrittenAsync(w.Doctor, w.P2, w.E2, "架空の別の患者の訴え");
        foreach (var (name, open) in new[] { ("実行用", AppAsync(w.Tenant)), ("所有者", OwnerAsync(w.Tenant)) })
        {
            await using var tx = await open;
            async Task Expect(string? state, string what, params (string Column, JsonNode? Value)[] changes)
            {
                var actual = await tx.TryAsync(t => t.InsertAsync(PrintTable, Edit(Edit(row, ("id", NewId())), changes)));
                Assert.True(state == actual, $"{name}：{what}：{actual ?? "通った"}");
            }

            await Expect(null, "対照：同じ版をもう一度刷る");
            await Expect(null, "対照：別の記録の版と記録の組", ("version_id", other.VersionId), ("record_id", other.RecordId));
            await Expect(ForeignKey, "患者が違う", ("patient_id", w.P2));
            await Expect(ForeignKey, "版だけが別の記録のもの", ("version_id", other.VersionId));
            await Expect(ForeignKey, "記録だけが別のもの", ("record_id", other.RecordId));
            await Expect(ForeignKey, "別の患者の記録と版に、P1 の患者", ("version_id", theirs.VersionId), ("record_id", theirs.RecordId));
            await Expect(ForeignKey, "見つからない（確定していない）版", ("version_id", NewId()));
            await Expect(Check, "知らない目的", ("purpose", "handout"));
            await Expect(Check, "0枚", ("page_count", 0));
            await Expect(Unique, "同じ ID", ("id", (string)row["id"]!));
            foreach (var column in new[] { "version_id", "record_id", "patient_id", "purpose", "layout_version", "page_count", "printed_at", "printed_by" }) await Expect(NotNull, $"{column} がない", (column, null));
        }
    }

    [Fact]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC38_HZ528_the_database_refuses_a_link_row_of_another_patient_or_print_and_a_second_row_of_the_same_report()
    {
        var w = await WorldAsync();
        var (_, print, link) = await PrintedAsync(w);
        foreach (var (name, open) in new[] { ("実行用", AppAsync(w.Tenant)), ("所有者", OwnerAsync(w.Tenant)) })
        {
            await using var tx = await open;
            // 新しい印刷の行と一緒に、その結び付けの行を入れる
            async Task Expect(string? state, string what, params (string Column, JsonNode? Value)[] changes)
            {
                var id = NewId();
                var actual = await tx.TryAsync(async t =>
                {
                    await t.InsertAsync(PrintTable, Edit(print, ("id", id)));
                    await t.InsertAsync(PrintLinkTable, Edit(Edit(link, ("print_id", id)), changes));
                });
                Assert.True(state == actual, $"{name}：{what}：{actual ?? "通った"}");
            }

            await Expect(null, "対照：正しい行");
            await Expect(ForeignKey, "患者が印刷の患者と違う", ("patient_id", w.P2));
            await Expect(ForeignKey, "見つからない印刷", ("print_id", NewId()));
            foreach (var column in new[] { "patient_id", "lab_report_id", "lab_link_id" }) await Expect(NotNull, $"{column} がない", (column, null));
            // 1つの印刷に、同じ報告の2つ目の行（結び付けが同じでも、違っても）
            foreach (var second in new[] { (string)link["lab_link_id"]!, NewId() })
                Assert.True(Unique == await tx.TryAsync(t => t.InsertAsync(PrintLinkTable, Edit(link, ("lab_link_id", second)))), $"{name}：同じ印刷・同じ報告の2つ目の行が通った");
            Assert.Null(await tx.TryAsync(t => t.InsertAsync(PrintLinkTable, Edit(link, ("lab_report_id", NewId()), ("lab_link_id", NewId()))))); // 対照：別の報告の行は並べられる
        }
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task DOC38_HZ103_the_rows_can_only_be_added_by_the_app_and_are_invisible_to_and_not_writable_as_another_clinic()
    {
        var w = await WorldAsync();
        var (_, print, link) = await PrintedAsync(w);
        var other = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        await using var app = await AppAsync(w.Tenant);
        await using var foreign = await AppAsync(other.Id);
        foreach (var (table, row, key) in new[] { (PrintTable, print, "id"), (PrintLinkTable, link, "lab_report_id") })
        {
            Assert.True(1 == await CountAsync("SELECT count(*) FROM pg_class WHERE oid = @c::regclass AND relrowsecurity AND relforcerowsecurity", ("c", table)), $"{table} に行単位のセキュリティがない");
            foreach (var (privilege, granted) in new[] { ("SELECT", 1), ("INSERT", 1), ("DELETE", 0), ("TRUNCATE", 0), ("TRIGGER", 0), ("REFERENCES", 0) })
                Assert.True(granted == await CountAsync("SELECT has_table_privilege('zero_app', @c, @p)::int", ("c", table), ("p", privilege)), $"{table} の {privilege}");
            Assert.True(0 == await CountAsync("SELECT has_any_column_privilege('zero_app', @c, 'UPDATE')::int", ("c", table)), $"{table} の UPDATE");
            Assert.Equal(Denied, await app.TryAsync(t => t.ExecAsync($"UPDATE {table} SET patient_id = patient_id")));
            Assert.Equal(Denied, await app.TryAsync(t => t.ExecAsync($"DELETE FROM {table}")));
            Assert.True(await app.CountAsync($"SELECT count(*) FROM {table}") == 1, $"場面の {table} に行がない");
            Assert.True(await foreign.CountAsync($"SELECT count(*) FROM {table}") == 0, $"{table} が別の医療機関に見えた");
            Assert.Equal(Denied, await foreign.TryAsync(t => t.InsertAsync(table, Edit(row, (key, NewId()))))); // 別の医療機関の行を足せない
            Assert.Equal(Denied, await app.TryAsync(t => t.InsertAsync(table, Edit(row, (key, NewId()), ("tenant_id", other.Id.ToString()))))); // 自分の行の医療機関を替えられない
        }
    }
}
