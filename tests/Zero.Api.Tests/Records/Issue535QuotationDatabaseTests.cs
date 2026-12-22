using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 引用の表の DB での守り（#535、リスクA。docs/specs/record-quotations.md 5.1、11.1 の QT-05 と QT-12 の行単位のセキュリティ）の受入試験。実装より先に qa が書いた。
/// アプリの確かめを通さず、実行用の接続から直接 INSERT・UPDATE・DELETE して、外部キー・CHECK・トリガー・行単位のセキュリティが止めることを見る。
/// 行は、API で作った本物の引用の行を JSON で読み、狙った列だけを変えて入れる。条件だけを正しくした「対照」が通ることも確かめ、止めた理由が狙った条件であることを示す。
/// 危険事象：HZ-103（確定した記録の書き換え）・HZ-133・HZ-528（別の患者の値）。
/// </summary>
[Trait("Issue", "535")]
[Trait("Status", "Pending")]
public sealed class Issue535QuotationDatabaseTests : Issue535QuotationTestBase
{
    private const string ForeignKey = "23503";
    private const string Check = "23514";
    private const string Unique = "23505";
    private const string Denied = "42501";

    // ---------- 接続の補助 ----------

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

        /// <summary>引用の行を JSON から入れる（列の名前は表の列）。</summary>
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

    private static async Task<Tx> OpenTxAsync(string connectionString, Guid? tenant)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var tx = await connection.BeginTransactionAsync(Ct);
        if (tenant is not null)
        {
            await using var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx);
            set.Parameters.AddWithValue("t", tenant.Value.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        return new Tx(connection, tx);
    }

    private Task<Tx> AppAsync(Guid tenant) => OpenTxAsync(Root.Database.ConnectionString, tenant);

    private Task<Tx> OwnerAsync(Guid tenant) => OpenTxAsync(Root.Database.OwnerConnectionString, tenant);

    private static JsonObject With(JsonObject row, params (string Column, JsonNode? Value)[] changes)
    {
        var copy = row.DeepClone().AsObject();
        copy["id"] = Guid.NewGuid().ToString();
        copy["position"] = 90;
        foreach (var (column, value) in changes)
        {
            Assert.True(copy.ContainsKey(column), $"引用の表に列 {column} がない");
            copy[column] = value;
        }

        return copy;
    }

    private static JsonValue S(string value) => JsonValue.Create(value);

    // ---------- 場面 ----------

    /// <summary>P1 の予診（体重・脈拍・血圧）と報告、P1' の予診と報告。体重と HbA1c を引用した P1 の下書き。脈拍と空腹時血糖は引用していない（対照の行に使う）。</summary>
    private sealed record Scene(QCtx Q, Draft Draft, Src Weight, Src Hba1c, JsonObject Pre, JsonObject Lab, Pre TheirPre, Src TheirWeight, string TheirReport, Src TheirHba1c);

    private async Task<Scene> SeedAsync()
    {
        var q = await QSetupAsync();
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"), (Pulse, "72"));
        var report = await LabAsync(q, "Q-1");
        var theirPre = await PreinterviewAsync(q, q.P2, q.E2, (Weight, "87.3"));
        var theirReport = await LabAsync(q, "Q-2", person: 2, hba1c: "8.30");
        var (weight, hba1c) = (await MeasuredAsync(pre, Weight), await LabValueAsync(report));
        var pulse = await MeasuredAsync(pre, Pulse);
        var fpg = await LabValueAsync(report, "FPG");
        var (draft, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1), weight, hba1c);
        // まだ引用していない出所を指す、正しい行（対照）
        var preRow = With(await QuoteRowAsync(DraftTable, weight.Id), ("source_id", S(pulse.Id)), ("item_name", S("脈拍")), ("value_text", S("72")), ("unit", S("/min")));
        var labRow = With(await QuoteRowAsync(DraftTable, hba1c.Id), ("source_id", S(fpg.Id)), ("item_name", S("空腹時血糖")), ("value_text", S("130")), ("unit", S("mg/dL")));
        return new Scene(q, draft, weight, hba1c, preRow, labRow, theirPre, await MeasuredAsync(theirPre, Weight), theirReport, await LabValueAsync(theirReport));
    }

    // ---------- QT-05：患者の外部キー ----------

    [Fact]
    [Trait("Req", "REQ-303-6")]
    [Trait("Hazard", "HZ-133")]
    public async Task QT05_HZ133_a_draft_quote_of_another_patient_or_of_another_patients_measurement_is_refused_by_the_foreign_keys()
    {
        var x = await SeedAsync();
        await using var tx = await AppAsync(x.Q.Tenant);

        Assert.Null(await tx.TryAsync(t => t.InsertAsync(DraftTable, x.Pre))); // 対照
        Assert.Null(await tx.TryAsync(t => t.InsertAsync(DraftTable, x.Lab))); // 対照
        // 引用の患者だけが違う
        Assert.Equal(ForeignKey, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, ("patient_id", S(x.Q.P2))))));
        Assert.Equal(ForeignKey, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Lab, ("patient_id", S(x.Q.P2))))));
        // 測定値だけが別の患者のもの（引用の患者は記録の患者）
        Assert.Equal(ForeignKey, await tx.TryAsync(t => t.InsertAsync(DraftTable,
            With(x.Pre, ("source_id", S(x.TheirWeight.Id)), ("preinterview_version_id", S(x.TheirPre.VersionId))))));
        // 測定値と引用の患者をそろえて P1' にしても、記録の患者と違う
        Assert.Equal(ForeignKey, await tx.TryAsync(t => t.InsertAsync(DraftTable,
            With(x.Pre, ("source_id", S(x.TheirWeight.Id)), ("preinterview_version_id", S(x.TheirPre.VersionId)), ("patient_id", S(x.Q.P2))))));
        // 測定値と版の組が違う、見つからない測定値、別の下書きの試み
        Assert.Equal(ForeignKey, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, ("preinterview_version_id", S(x.TheirPre.VersionId))))));
        Assert.Equal(ForeignKey, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, ("source_id", S(Guid.NewGuid().ToString()))))));
        Assert.Equal(ForeignKey, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, ("attempt_number", 9)))));
    }

    // ---------- QT-05：CHECK と一意 ----------

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT05_the_columns_of_the_kind_are_checked_also_when_a_column_is_null()
    {
        var x = await SeedAsync();
        await using var tx = await AppAsync(x.Q.Tenant);
        Assert.Null(await tx.TryAsync(t => t.InsertAsync(DraftTable, x.Pre)));
        Assert.Null(await tx.TryAsync(t => t.InsertAsync(DraftTable, x.Lab)));

        // 自分の種類の列が欠けている（NULL）
        foreach (var column in new[] { "preinterview_version_id", "measured_at", "recorded_by" })
            Assert.True(await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, (column, null)))) == Check, $"予診の引用で {column} が NULL の行が入った");
        foreach (var column in new[] { "lab_report_id", "lab_link_id", "lab_result_version", "collected_on" })
            Assert.True(await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Lab, (column, null)))) == Check, $"検査結果の引用で {column} が NULL の行が入った");
        // もう一方の種類の列が入っている
        foreach (var column in new[] { "lab_report_id", "lab_link_id", "lab_result_version", "collected_on" })
            Assert.True(await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, (column, x.Lab[column]!.DeepClone())))) == Check, $"予診の引用に {column} がある行が入った");
        foreach (var column in new[] { "measured_at", "recorded_by" })
            Assert.True(await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Lab, (column, x.Pre[column]!.DeepClone())))) == Check, $"検査結果の引用に {column} がある行が入った");

        Assert.Equal(Check, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, ("source_kind", S("questionnaire_answer"))))));
        Assert.Equal(Check, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, ("section", S("plan"))))));
        Assert.Equal(Check, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, ("position", 0)))));
        Assert.Equal(Check, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, ("position", 101)))));
        Assert.Equal(Check, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Lab, ("lab_result_version", 0)))));
        Assert.Equal(Check, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, ("value_text", S("7\n2"))))));
        Assert.Equal(Check, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, ("removed_revision", x.Pre["added_revision"]!.DeepClone())))));
        foreach (var column in new[] { "tenant_id", "record_id", "patient_id", "section", "position", "source_kind", "source_id", "item_name", "value_text", "unit", "quoted_by", "added_revision" })
        {
            var state = await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, (column, null))));
            Assert.True(state is "23502" or Check or Denied, $"{column} が NULL の行：{state ?? "入った"}"); // tenant_id は行単位のセキュリティが先に止めてよい
        }

        // 同じ出所・同じ番号
        Assert.Equal(Unique, await tx.TryAsync(async t => { await t.InsertAsync(DraftTable, x.Pre); await t.InsertAsync(DraftTable, With(x.Pre, ("position", 91))); }));
        Assert.Equal(Unique, await tx.TryAsync(async t => { await t.InsertAsync(DraftTable, x.Pre); await t.InsertAsync(DraftTable, x.Lab); })); // どちらも position 90
        // 外した行があれば、同じ出所を足せる（部分の一意）
        Assert.Null(await tx.TryAsync(async t =>
        {
            await t.InsertAsync(DraftTable, With(x.Pre, ("removed_revision", (int)x.Pre["added_revision"]! + 1)));
            await t.InsertAsync(DraftTable, With(x.Pre, ("position", 91)));
        }));
    }

    // ---------- QT-05：下書きの引用の書き換え ----------

    [Fact]
    [Trait("Req", "REQ-320")]
    [Trait("Hazard", "HZ-103")]
    public async Task QT05_HZ103_only_removed_revision_can_be_set_once_and_nothing_else_even_by_the_owner()
    {
        var x = await SeedAsync();
        var id = (string)(await QuoteRowAsync(DraftTable, x.Weight.Id))["id"]!;
        await using var app = await AppAsync(x.Q.Tenant);
        await using var owner = await OwnerAsync(x.Q.Tenant);
        var parameters = ("i", (object?)Guid.Parse(id));

        Assert.Null(await app.TryAsync(t => t.ExecAsync($"UPDATE {DraftTable} SET removed_revision = added_revision + 1 WHERE id = @i", parameters))); // 対照
        foreach (var (name, tx) in new[] { ("実行用", app), ("所有者", owner) })
        {
            foreach (var set in new[]
                     {
                         "value_text = '99'", "unit = 'g'", "item_name = '別の名前'", "source_id = gen_random_uuid()", "position = 77", "measured_at = now()", "quoted_at = now()",
                         "added_revision = added_revision + 1", "quoted_by = gen_random_uuid()",
                     })
            {
                var state = await tx.TryAsync(t => t.ExecAsync($"UPDATE {DraftTable} SET {set} WHERE id = @i", parameters));
                Assert.True(state is not null && (name == "実行用" ? state == Denied || state.StartsWith("ZR", StringComparison.Ordinal) : state.StartsWith("ZR", StringComparison.Ordinal)),
                    $"{name}の接続の {set}：{state ?? "通った"}");
            }

            foreach (var second in new[] { "NULL", "removed_revision + 1" })
            {
                var state = await tx.TryAsync(async t =>
                {
                    await t.ExecAsync($"UPDATE {DraftTable} SET removed_revision = added_revision + 1 WHERE id = @i", parameters);
                    await t.ExecAsync($"UPDATE {DraftTable} SET removed_revision = {second} WHERE id = @i", parameters);
                });
                Assert.True(state?.StartsWith("ZR", StringComparison.Ordinal) == true, $"{name}の接続で外した印を {second} に変えられた（{state ?? "通った"}）");
            }
        }

        Assert.Equal(Denied, await app.TryAsync(t => t.ExecAsync($"DELETE FROM {DraftTable} WHERE id = @i", parameters)));
        Assert.Equal(Denied, await app.TryAsync(t => t.ExecAsync($"TRUNCATE {DraftTable}")));
    }

    [Theory]
    [Trait("Req", "REQ-320")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("確定済み")]
    [InlineData("破棄済み")]
    public async Task QT05_HZ103_the_quotes_of_a_finalized_or_discarded_draft_cannot_be_removed_any_more(string end)
    {
        var x = await SeedAsync();
        await EndAsync(x, end);
        await using var tx = await AppAsync(x.Q.Tenant);
        var state = await tx.TryAsync(t => t.ExecAsync($"UPDATE {DraftTable} SET removed_revision = added_revision + 1 WHERE source_id = @s", ("s", Guid.Parse(x.Weight.Id))));
        Assert.True(state?.StartsWith("ZR", StringComparison.Ordinal) == true, $"{end}の下書きの引用を外せた（{state ?? "通った"}）");
    }

    /// <summary>
    /// 確定済み・破棄済みの下書きへの引用の INSERT。設計メモ 9.1 は、取り込みの入れる順と合わないときはこのトリガーを置かない道（(b)）も認めている。
    /// 実装が (b) を選んだときは、この試験を外す理由を実装の PR に書き、テスト担当に確かめさせる（実装者だけで外さない）。
    /// </summary>
    [Theory]
    [Trait("Req", "REQ-320")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("確定済み")]
    [InlineData("破棄済み")]
    public async Task QT05_HZ103_a_quote_cannot_be_added_to_a_finalized_or_discarded_draft_unless_the_design_chose_9_1_b(string end)
    {
        var x = await SeedAsync();
        await EndAsync(x, end);
        await using var tx = await AppAsync(x.Q.Tenant);
        var state = await tx.TryAsync(t => t.InsertAsync(DraftTable, x.Pre));
        Assert.True(state?.StartsWith("ZR", StringComparison.Ordinal) == true, $"{end}の下書きに引用を足せた（{state ?? "通った"}）");
    }

    private static async Task EndAsync(Scene x, string end)
    {
        if (end == "確定済み") await FinalizeOkAsync(x.Q.Doctor, x.Draft);
        else await DiscardDraftAsync(x.Q.Doctor, x.Draft, 1, 1);
    }

    // ---------- QT-05：確定した版の封 ----------

    /// <summary>版2を、版1から写して足す（id は @n）。</summary>
    private const string InsertNextVersionSql =
        "INSERT INTO records.record_version (id, tenant_id, record_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, correction_reason, " +
        "subjective, objective, assessment, plan, clinical_at, last_drafted_at, author, finalized_by, patient_demographics_version, finalized_from_revision, finalize_request_id) " +
        "SELECT @n, tenant_id, record_id, patient_id, version_number + 1, id, version_number, '架空の理由', subjective, objective, assessment, plan, clinical_at, last_drafted_at, " +
        "author, author, patient_demographics_version, 1, gen_random_uuid() FROM records.record_version WHERE id = @v";

    [Fact]
    [Trait("Req", "REQ-320")]
    [Trait("Hazard", "HZ-103")]
    public async Task QT05_HZ103_a_correct_quote_cannot_be_added_later_to_a_version_that_already_exists_but_can_be_written_before_its_version()
    {
        var x = await SeedAsync();
        var pulse = (string)x.Pre["source_id"]!;
        var v1 = await FinalizeOkAsync(x.Q.Doctor, x.Draft);
        var correction = await CorrectionDraftAsync(x.Q.Doctor, x.Draft, v1);
        Assert.NotEmpty(await LiveDraftSourcesAsync(correction.RecordId));
        // 記録の患者の今の値で、写しも出所と同じ（引用していなかった脈拍）
        var row = With(await QuoteRowAsync(VersionTable, x.Weight.Id), ("source_id", S(pulse)), ("item_name", S("脈拍")), ("value_text", S("72")), ("unit", S("/min")));
        var labRow = With(await QuoteRowAsync(VersionTable, x.Hba1c.Id), ("source_id", x.Lab["source_id"]!.DeepClone()), ("item_name", S("空腹時血糖")), ("value_text", S("130")), ("unit", S("mg/dL")));
        var before = await VersionSourcesAsync(v1);

        foreach (var (name, open) in new[] { ("実行用", AppAsync(x.Q.Tenant)), ("所有者", OwnerAsync(x.Q.Tenant)) })
        {
            await using var tx = await open;
            // 確定した版1に、別のトランザクションから足す。訂正の確定で元の版の ID に写す誤りも、同じ行の形になる
            foreach (var late in new[] { row, labRow })
            {
                var state = await tx.TryAsync(t => t.InsertAsync(VersionTable, late));
                Assert.True(state?.StartsWith("ZR", StringComparison.Ordinal) == true, $"{name}の接続で、確定した版に引用を足せた（{state ?? "通った"}）");
            }

            // 対照：同じ行を、これから作る版2に、版の行より先に書くなら通る
            var v2 = Guid.NewGuid();
            Assert.Null(await tx.TryAsync(async t =>
            {
                await t.InsertAsync(VersionTable, With(row, ("version_id", S(v2.ToString()))));
                await t.ExecAsync(InsertNextVersionSql, ("n", v2), ("v", Guid.Parse(v1)));
            }));
            // 指す版の行がないままの引用は、コミットで拒まれる
            Assert.Equal(ForeignKey, await tx.TryAsync(t => t.InsertAsync(VersionTable, With(row, ("version_id", S(Guid.NewGuid().ToString()))))));
            // 版2の引用でも、患者は記録の患者・測定値は記録の患者のもの
            Assert.Equal(ForeignKey, await tx.TryAsync(async t =>
            {
                await t.InsertAsync(VersionTable, With(row, ("version_id", S(v2.ToString())), ("source_id", S(x.TheirWeight.Id)), ("preinterview_version_id", S(x.TheirPre.VersionId))));
                await t.ExecAsync(InsertNextVersionSql, ("n", v2), ("v", Guid.Parse(v1)));
            }));
        }

        Assert.Equal(before, await VersionSourcesAsync(v1));
    }

    [Fact]
    [Trait("Req", "REQ-320")]
    [Trait("Hazard", "HZ-103")]
    public async Task QT05_HZ103_the_quotes_of_a_version_cannot_be_updated_deleted_or_truncated_even_by_the_owner()
    {
        var x = await SeedAsync();
        await FinalizeOkAsync(x.Q.Doctor, x.Draft);
        await using var app = await AppAsync(x.Q.Tenant);
        await using var owner = await OwnerAsync(x.Q.Tenant);
        foreach (var sql in new[] { $"UPDATE {VersionTable} SET value_text = value_text", $"DELETE FROM {VersionTable}", $"TRUNCATE {VersionTable}" })
        {
            Assert.Equal(Denied, await app.TryAsync(t => t.ExecAsync(sql)));
            Assert.True(await owner.TryAsync(t => t.ExecAsync(sql)) is { } state && state != ForeignKey, $"所有者の接続で通った：{sql}");
        }
    }

    [Fact]
    [Trait("Req", "REQ-320")]
    public async Task QT05_the_catalog_defers_the_version_key_and_gives_the_app_no_more_than_the_design()
    {
        await QSetupAsync();
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM pg_constraint WHERE contype = 'f' AND conrelid = 'records.record_version_quotation'::regclass AND confrelid = 'records.record_version'::regclass
              AND condeferrable AND condeferred
            """));
        foreach (var table in new[] { DraftTable, VersionTable })
        {
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM pg_class WHERE oid = @c::regclass AND relrowsecurity AND relforcerowsecurity", ("c", table)));
            foreach (var privilege in new[] { "DELETE", "TRUNCATE", "TRIGGER", "REFERENCES" })
                Assert.Equal(0, await CountAsync("SELECT has_table_privilege('zero_app', @c, @p)::int", ("c", table), ("p", privilege)));
            foreach (var privilege in new[] { "SELECT", "INSERT" })
                Assert.Equal(1, await CountAsync("SELECT has_table_privilege('zero_app', @c, @p)::int", ("c", table), ("p", privilege)));
        }

        Assert.Equal(0, await CountAsync("SELECT has_any_column_privilege('zero_app', @c, 'UPDATE')::int", ("c", VersionTable)));
        // 下書きの引用で書き換えられるのは removed_revision だけ（列の権限で絞っていなければ、上の試験のとおりトリガーが守る）
        Assert.Equal(1, await CountAsync("SELECT has_column_privilege('zero_app', @c, 'removed_revision', 'UPDATE')::int", ("c", DraftTable)));
    }

    // ---------- QT-12：行単位のセキュリティ ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    public async Task QT12_NFR015_1_another_clinic_cannot_see_remove_or_add_quotes_through_the_app_connection()
    {
        var x = await SeedAsync();
        await FinalizeOkAsync(x.Q.Doctor, x.Draft);
        var version = await QuoteRowAsync(VersionTable, x.Weight.Id);
        var other = await CreateTenantAsync("kakuu-02", "架空第二クリニック");

        await using (var own = await AppAsync(x.Q.Tenant))
        {
            Assert.Equal(2, await own.CountAsync($"SELECT count(*) FROM {DraftTable}"));
            Assert.Equal(2, await own.CountAsync($"SELECT count(*) FROM {VersionTable}"));
        }

        await using var tx = await AppAsync(other.Id);
        foreach (var table in new[] { DraftTable, VersionTable }) Assert.Equal(0, await tx.CountAsync($"SELECT count(*) FROM {table}"));
        Assert.Equal(Denied, await tx.TryAsync(t => t.InsertAsync(DraftTable, x.Pre)));
        Assert.Equal(Denied, await tx.TryAsync(t => t.InsertAsync(VersionTable, With(version, ("version_id", S(Guid.NewGuid().ToString()))))));
        // 医療機関の列だけを自分のものに書き換えても、別の医療機関の記録・測定値は指せない
        Assert.Equal(ForeignKey, await tx.TryAsync(t => t.InsertAsync(DraftTable, With(x.Pre, ("tenant_id", S(other.Id.ToString()))))));

        // 医療機関を決めていない接続には見えない
        await using var none = await OpenTxAsync(Root.Database.ConnectionString, null);
        long? seen = null;
        try { seen = await none.CountAsync($"SELECT count(*) FROM {DraftTable}"); } catch (PostgresException) { }
        Assert.True(seen is null or 0, $"医療機関を決めていない接続に {seen} 行見えた");
    }
}
