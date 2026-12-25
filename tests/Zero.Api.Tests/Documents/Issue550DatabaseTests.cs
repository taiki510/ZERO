using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 文書の表の DB での守り（#550 の A・B。docs/specs/documents.md 5節、13.1 の DOC-01・02・06・10・13・14・26 と、#550 の申し送り R1・R4）の受入試験。実装より先に qa が書いた。
/// アプリの確かめを通さず、実行用（zero_app）と所有者の接続から直接書く。行は、API で作った本物の行を JSON で読み、狙った列だけを変えて入れる。
/// 条件だけを正しくした「対照」が通ることも確かめ、止めた理由が狙った条件であることを示す。所有者のトリガーの符号は「ZR」で始まることだけを照らす（番号は設計メモにない）。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550DatabaseTests : Issue550Base
{
    private const string ForeignKey = "23503";
    private const string Check = "23514";
    private const string Unique = "23505";
    private const string NotNull = "23502";
    private const string Denied = "42501";
    private const string GuardedColumn = "ZR001"; // 守る列の書き換え（所有者のトリガー）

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

    /// <summary>表の行を JSON で読む（列の名前は表の列）。</summary>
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
            Assert.True(copy.ContainsKey(column), $"表に列 {column} がない（設計メモ 5節の名前）");
            copy[column] = value;
        }

        return copy;
    }

    private static string NewId() => Guid.NewGuid().ToString();

    private static void AssertGuard(string? state, string what) => Assert.True(state?.StartsWith("ZR", StringComparison.Ordinal) == true, $"{what}：{state ?? "通った"}");

    // ---------- DOC-01：様式の患者の欄 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-590")]
    public async Task DOC01_HZ590_the_database_refuses_a_template_version_without_exactly_one_patient_identity_field_and_a_field_added_later()
    {
        var w = await WorldAsync();
        var template = (await RowsAsync("documents.template", "x.id = @i", ("i", Guid.Parse(w.Care))))[0];
        var version = (await RowsAsync("documents.template_version", "x.template_id = @i", ("i", Guid.Parse(w.Care))))[0];
        var fields = await RowsAsync("documents.template_field", "x.version_id = @v", ("v", Guid.Parse((string)version["id"]!)));
        var identity = fields.Single(f => (string)f["kind"]! == "patient_identity");
        var goal = fields.Single(f => (string)f["field_key"]! == "goal");

        foreach (var (name, open) in new[] { ("実行用", AppAsync(w.Tenant)), ("所有者", OwnerAsync(w.Tenant)) })
        {
            await using var tx = await open;
            // 新しい様式の第1版を、欄 → 版の順に書く（5.2）
            async Task<string?> Create(Func<JsonObject[], IEnumerable<JsonObject>> edit, params (string Column, JsonNode? Value)[] changes) => await tx.TryAsync(async t =>
            {
                var (templateId, versionId) = (NewId(), NewId());
                await t.InsertAsync("documents.template", Edit(template, ("id", templateId), ("name", "架空の直接の様式")));
                foreach (var field in edit([.. fields.Select(f => Edit(f, ("version_id", versionId)))])) await t.InsertAsync("documents.template_field", field);
                await t.InsertAsync("documents.template_version", Edit(Edit(version, ("id", versionId), ("template_id", templateId), ("request_id", NewId())), changes));
            });

            Assert.True(await Create(f => f) is null, $"{name}：対照の様式が入らない");
            // 患者の欄がない：版が指す欄がないか、別の種類の欄を指す
            Assert.Equal(ForeignKey, await Create(f => f.Where(x => (string)x["kind"]! != "patient_identity")));
            Assert.Equal(ForeignKey, await Create(f => f, ("identity_field_no", goal["field_no"]!.DeepClone())));
            Assert.Equal(Check, await Create(f => f, ("identity_field_no", goal["field_no"]!.DeepClone()), ("identity_kind", "text")));
            Assert.Equal(NotNull, await Create(f => f, ("identity_field_no", null)));
            Assert.Equal(NotNull, await Create(f => f, ("identity_kind", null)));
            // 2つある
            Assert.Equal(Unique, await Create(f => f.Append(Edit(f.Single(x => (string)x["kind"]! == "patient_identity"), ("field_no", 79), ("field_key", "identity2")))));
            // 使われている版に、後から欄を足す
            AssertGuard(await tx.TryAsync(t => t.InsertAsync("documents.template_field", Edit(goal, ("field_no", 78), ("field_key", "late")))), $"{name}：後からの欄");
            foreach (var table in TemplateTables.Skip(1))
                Assert.True(await tx.TryAsync(t => t.ExecAsync($"DELETE FROM {table}")) is not null, $"{name}：{table} の行を消せた");
            Assert.True(await tx.TryAsync(t => t.ExecAsync("UPDATE documents.template_field SET label = '別の欄' WHERE version_id = @v AND field_no = @n", ("v", Guid.Parse((string)version["id"]!)), ("n", (int)identity["field_no"]!))) is not null, $"{name}：使われている欄の名前を変えられた");
        }
    }

    // ---------- DOC-02・R4：写した元の患者 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-584")]
    public async Task DOC02_R4_HZ584_the_database_refuses_a_field_copied_from_another_patients_version_and_a_half_reference()
    {
        var w = await WorldAsync();
        var (doc, ours) = await FinalPlanAsync(w);
        var (_, theirs) = await FinalPlanAsync(w, w.E2, w.P2, "目印乙の目標");
        var open = await PlanAsync(w);
        var no = (int)(await DraftFieldAsync(open, "goal"))["field_no"]!;
        await using var tx = await AppAsync(w.Tenant);
        async Task<string?> Point(object? version, object? field) => await tx.TryAsync(t => t.ExecAsync(
            "UPDATE documents.draft_field SET copied_from_version_id = @v::uuid, copied_from_field_no = @f::int WHERE document_id = @d AND field_no = @n",
            ("v", version), ("f", field), ("d", Guid.Parse(open.Id)), ("n", no)));

        Assert.Null(await Point(Guid.Parse(ours), no)); // 対照：同じ患者の版
        Assert.Equal(ForeignKey, await Point(Guid.Parse(theirs), no)); // P1' の版（コミットまでに拒む）
        Assert.Equal(ForeignKey, await Point(Guid.NewGuid(), no));
        // R4：片方だけ NULL だと複合の外部キーが照らされない。組で縛る
        Assert.Equal(Check, await Point(Guid.Parse(theirs), null));
        Assert.Equal(Check, await Point(null, no));
        // 欄の患者を P1' にそろえても、下書きの患者と違う
        Assert.True(await tx.TryAsync(t => t.ExecAsync("UPDATE documents.draft_field SET patient_id = @p, copied_from_version_id = @v, copied_from_field_no = field_no WHERE document_id = @d AND field_no = @n",
            ("p", Guid.Parse(w.P2)), ("v", Guid.Parse(theirs)), ("d", Guid.Parse(open.Id)), ("n", no))) is not null, "下書きの欄の患者を替えられた");

        // 版の欄も同じ（版の行より先に書く、これから作る版の子の行として）
        var field = await VersionFieldAsync(ours, "goal");
        foreach (var (version, half) in new (JsonNode?, JsonNode?)[] { (theirs, null), (null, no) })
            Assert.Equal(Check, await tx.TryAsync(t => t.InsertAsync("documents.version_field", Edit(field, ("version_id", NewId()), ("copied_from_version_id", version), ("copied_from_field_no", half)))));
        Assert.Equal(doc.PatientId, w.P1);
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC02_HZ583_the_patient_of_a_draft_a_field_and_a_source_is_tied_to_the_document()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var doc = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("labs", s.Hba1c));
        var source = (await RowsAsync("documents.draft_source", "x.document_id = @d", ("d", Guid.Parse(doc.Id))))[0];
        var document = (await RowsAsync("documents.document", "x.id = @d", ("d", Guid.Parse(doc.Id))))[0];
        await using var app = await AppAsync(w.Tenant);
        await using var owner = await OwnerAsync(w.Tenant);

        Assert.Null(await app.TryAsync(t => t.InsertAsync("documents.draft_source", Edit(source, ("id", NewId()), ("position", 40), ("source_id", s.Fpg.Id))))); // 対照
        Assert.Equal(ForeignKey, await app.TryAsync(t => t.InsertAsync("documents.draft_source", Edit(source, ("id", NewId()), ("position", 40), ("source_id", s.Fpg.Id), ("patient_id", w.P2)))));
        foreach (var (name, tx) in new[] { ("実行用", app), ("所有者", owner) })
        {
            // 患者・受付を付け替える道を作らない
            foreach (var set in new[] { "patient_id = @x", "encounter_id = @x" })
                Assert.True(await tx.TryAsync(t => t.ExecAsync($"UPDATE documents.document SET {set} WHERE id = @d", ("x", Guid.Parse(set.StartsWith('p') ? w.P2 : w.E2)), ("d", Guid.Parse(doc.Id)))) is not null, $"{name}：文書の {set} が通った");
        }

        Assert.Equal(w.P1, (string)document["patient_id"]!);
    }

    // ---------- DOC-06：血圧 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-586")]
    public async Task DOC06_HZ586_the_database_refuses_half_of_a_blood_pressure()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var doc = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("bp", s.Sbp, s.Dbp.Id));
        var row = (await RowsAsync("documents.draft_source", "x.document_id = @d", ("d", Guid.Parse(doc.Id))))[0];
        var no = (int)(await DraftFieldAsync(doc, "bp"))["field_no"]!;
        var other = await PlanAsync(w, w.DoctorB);
        await using var tx = await AppAsync(w.Tenant);

        var target = Edit(row, ("id", NewId()), ("document_id", other.Id), ("added_revision", other.Revision));
        Assert.Null(await tx.TryAsync(t => t.InsertAsync("documents.draft_source", target))); // 対照
        Assert.Equal(Check, await tx.TryAsync(t => t.InsertAsync("documents.draft_source", Edit(target, ("source2_id", null)))));
        foreach (var set in new[] { "value2_text = NULL", "value_text = NULL" })
            Assert.Equal(Check, await tx.TryAsync(t => t.ExecAsync($"UPDATE documents.draft_field SET {set} WHERE document_id = @d AND field_no = @n", ("d", Guid.Parse(doc.Id)), ("n", no))));
        // 血圧でない欄は下の値を持てず、値のない欄は日付を持てない
        var weight = (int)(await DraftFieldAsync(doc, "weight"))["field_no"]!;
        foreach (var set in new[] { "value_text = '70', value2_text = '60'", "value_date = current_date" })
            Assert.Equal(Check, await tx.TryAsync(t => t.ExecAsync($"UPDATE documents.draft_field SET {set} WHERE document_id = @d AND field_no = @n", ("d", Guid.Parse(doc.Id)), ("n", weight))));
    }

    // ---------- DOC-10：確定した版 ----------

    [Fact]
    [Trait("Req", "REQ-320")]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-103")]
    public async Task DOC10_HZ103_the_rows_of_a_finalized_version_cannot_be_updated_deleted_truncated_or_added_to_even_by_the_owner()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var doc = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("labs", s.Hba1c));
        var version = await FinalizeDocAsync(w.Doctor, doc);
        var plan = await FinalPlanAsync(w);
        var before = await VersionPrintAsync(version) + await VersionPrintAsync(plan.Version);
        var row = (await RowsAsync("documents.version_source", "x.version_id = @v", ("v", Guid.Parse(version))))[0];
        var late = Edit(row, ("id", NewId()), ("position", 40), ("source_id", s.Fpg.Id));
        await using var app = await AppAsync(w.Tenant);
        await using var owner = await OwnerAsync(w.Tenant);

        foreach (var (table, column) in new[] { ("document_version", "physician_name"), ("version_field", "text"), ("version_choice", "selected"), ("version_source", "source_id") })
        {
            foreach (var sql in new[] { $"UPDATE documents.{table} SET {column} = {column}", $"DELETE FROM documents.{table}", $"TRUNCATE documents.{table}" })
            {
                Assert.Equal(Denied, await app.TryAsync(t => t.ExecAsync(sql)));
                Assert.True(await owner.TryAsync(t => t.ExecAsync(sql)) is not null, $"所有者の接続で通った：{sql}");
            }
        }

        foreach (var (name, tx) in new[] { ("実行用", app), ("所有者", owner) }) AssertGuard(await tx.TryAsync(t => t.InsertAsync("documents.version_source", late)), $"{name}：確定した版への行の追加");
        // 確定した下書きの中身と、確定の印
        foreach (var (name, tx) in new[] { ("実行用", app), ("所有者", owner) })
        {
            foreach (var sql in new[]
                     {
                         "UPDATE documents.draft_field SET text = '書き換え' WHERE document_id = @d AND kind = 'text'",
                         "UPDATE documents.document_draft SET finalized_version_id = NULL WHERE document_id = @d",
                         "UPDATE documents.document_draft SET revision = revision + 1 WHERE document_id = @d",
                     })
                Assert.True(await tx.TryAsync(t => t.ExecAsync(sql, ("d", Guid.Parse(doc.Id)))) is { } state && (state == Denied || state.StartsWith("ZR", StringComparison.Ordinal)), $"{name}で通った：{sql}");
        }

        Assert.Equal(before, await VersionPrintAsync(version) + await VersionPrintAsync(plan.Version));
    }

    // ---------- DOC-13・14・R1：試みと版の続き方 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-103")]
    public async Task DOC13_while_a_draft_is_alive_the_database_refuses_another_attempt_and_the_next_version_and_a_correction_without_a_reason()
    {
        var w = await WorldAsync();
        var (doc, v1) = await FinalPlanAsync(w);
        var first = (await RowsAsync("documents.document_draft", "x.document_id = @d", ("d", Guid.Parse(doc.Id))))[0];
        await CorrectAsync(w.Doctor, doc, v1);
        var live = (await RowsAsync("documents.document_draft", "x.document_id = @d AND x.version_number = 2", ("d", Guid.Parse(doc.Id))))[0];
        var version = (await RowsAsync("documents.document_version", "x.id = @v", ("v", Guid.Parse(v1))))[0];
        await using (var tx = await AppAsync(w.Tenant))
        {
            async Task<string?> Draft(JsonObject row, params (string Column, JsonNode? Value)[] changes) =>
                await tx.TryAsync(t => t.InsertAsync("documents.document_draft", Edit(Edit(row, changes), ("correction_request_id", row == live ? NewId() : null))));

            Assert.Equal(ForeignKey, await Draft(live, ("attempt_number", 2), ("previous_attempt_number", 1))); // 前の試みが破棄されていない
            Assert.Equal(Check, await Draft(live, ("attempt_number", 2), ("previous_attempt_number", null)));
            Assert.Equal(Check, await Draft(live, ("attempt_number", 3), ("previous_attempt_number", 1)));
            Assert.Equal(ForeignKey, await Draft(live, ("version_number", 3), ("base_version_number", 2))); // 第2版が確定していない
            Assert.Equal(Check, await Draft(live, ("version_number", 3))); // 一つ前でない版から
            Assert.Equal(Check, await Draft(live, ("version_number", 3), ("base_version_id", null), ("base_version_number", null)));
            Assert.Equal(Unique, await Draft(live));
            // 訂正の版は理由なしで入らない
            Assert.Equal(Check, await tx.TryAsync(t => t.InsertAsync("documents.document_version", Edit(version, ("id", NewId()), ("version_number", 2), ("finalize_request_id", NewId()), ("correction_reason", null)))));
            // 書き手でない医師が確定した版
            Assert.Equal(ForeignKey, await tx.TryAsync(t => t.InsertAsync("documents.document_version",
                Edit(version, ("id", NewId()), ("version_number", 2), ("finalize_request_id", NewId()), ("correction_reason", "架空の理由"), ("finalized_by", w.DoctorBId)))));
        }

        // 破棄の後は次の試みを足せる（対照）。第1版の下書きを破棄した文書は作り直せない
        await DiscardDocAsync(w.Doctor, await LoadAsync(doc.Id));
        var alone = await PlanAsync(w);
        await DiscardDocAsync(w.Doctor, alone);
        var gone = (await RowsAsync("documents.document_draft", "x.document_id = @d", ("d", Guid.Parse(alone.Id))))[0];
        await using var after = await AppAsync(w.Tenant);
        Assert.Null(await after.TryAsync(t => t.InsertAsync("documents.document_draft", Edit(live, ("attempt_number", 2), ("previous_attempt_number", 1), ("correction_request_id", NewId())))));
        Assert.Equal(Check, await after.TryAsync(t => t.InsertAsync("documents.document_draft", Edit(gone, ("attempt_number", 2), ("previous_attempt_number", 1)))));
        Assert.Equal(1, (int)first["version_number"]!);
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-103")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC14_R1_the_database_refuses_to_change_or_finalize_a_discarded_draft_and_to_add_to_or_cancel_what_must_not_be()
    {
        var w = await WorldAsync();
        var (done, v1) = await FinalPlanAsync(w);
        var version = (await RowsAsync("documents.document_version", "x.id = @v", ("v", Guid.Parse(v1))))[0];
        var discarded = await PlanAsync(w);
        await DiscardDocAsync(w.DoctorB, discarded);
        var open = await PlanAsync(w);
        var (cancelled, cancelledVersion) = await FinalPlanAsync(w, w.E2, w.P2);
        await CancelDocAsync(w.Doctor, cancelled, cancelledVersion);
        var cancellation = (await RowsAsync("documents.document_cancellation", "x.document_id = @d", ("d", Guid.Parse(cancelled.Id))))[0];
        var discard = (await RowsAsync("documents.draft_discard", "x.document_id = @d", ("d", Guid.Parse(discarded.Id))))[0];
        var cancelledDraft = (await RowsAsync("documents.document_draft", "x.document_id = @d", ("d", Guid.Parse(cancelled.Id))))[0];

        foreach (var (name, open2) in new[] { ("実行用", AppAsync(w.Tenant)), ("所有者", OwnerAsync(w.Tenant)) })
        {
            await using var tx = await open2;
            foreach (var sql in new[]
                     {
                         "UPDATE documents.draft_field SET text = '書き換え' WHERE document_id = @d AND kind = 'text'",
                         "UPDATE documents.document_draft SET finalized_version_id = @v WHERE document_id = @d",
                     })
                Assert.True(await tx.TryAsync(t => t.ExecAsync(sql, ("d", Guid.Parse(discarded.Id)), ("v", Guid.Parse(v1)))) is { } state && (state == Denied || state.StartsWith("ZR", StringComparison.Ordinal)), $"{name}：破棄した下書きに通った：{sql}");
            // 破棄した下書きの版
            Assert.True(await tx.TryAsync(t => t.InsertAsync("documents.document_version", Edit(version, ("id", NewId()), ("document_id", discarded.Id), ("finalize_request_id", NewId())))) is not null, $"{name}：破棄した下書きを確定できた");
            // 確定した下書きの破棄、取消した文書への訂正の下書き、確定していない文書の取消、2回目の取消
            AssertGuard(await tx.TryAsync(t => t.InsertAsync("documents.draft_discard", Edit(discard, ("document_id", done.Id), ("request_id", NewId())))), $"{name}：確定した下書きの破棄");
            AssertGuard(await tx.TryAsync(t => t.InsertAsync("documents.document_draft", Edit(cancelledDraft, ("version_number", 2), ("base_version_id", cancelledVersion), ("base_version_number", 1),
                ("correction_request_id", NewId()), ("finalized_version_id", null)))), $"{name}：取消した文書への訂正の下書き");
            Assert.True(await tx.TryAsync(t => t.InsertAsync("documents.document_cancellation", Edit(cancellation, ("document_id", open.Id), ("request_id", NewId())))) is not null, $"{name}：確定していない文書を取消できた");
            Assert.True(await tx.TryAsync(t => t.InsertAsync("documents.document_cancellation", Edit(cancellation, ("request_id", NewId())))) is not null, $"{name}：2回取消できた");
            foreach (var table in new[] { "documents.draft_discard", "documents.document_cancellation" })
                foreach (var sql in new[] { $"UPDATE {table} SET reason = '別の理由'", $"DELETE FROM {table}" })
                    Assert.True(await tx.TryAsync(t => t.ExecAsync(sql)) is not null, $"{name}で通った：{sql}");
            foreach (var reason in new JsonNode?[] { null, "", new string('あ', 201) })
                Assert.True(await tx.TryAsync(t => t.InsertAsync("documents.draft_discard", Edit(discard, ("document_id", open.Id), ("request_id", NewId()), ("reason", reason)))) is Check or NotNull, $"{name}：理由のない・長すぎる破棄が入った");
        }
    }

    // ---------- DOC-26：権限の目録と行単位のセキュリティ ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task DOC26_every_table_is_row_secured_and_the_app_can_do_no_more_than_the_design_table()
    {
        await WorldAsync();
        string[] updatable = ["documents.template", "documents.document_draft", "documents.draft_field", "documents.draft_choice", "documents.draft_source"];
        foreach (var table in TemplateTables.Concat(DocumentTables))
        {
            Assert.True(1 == await CountAsync("SELECT count(*) FROM pg_class WHERE oid = @c::regclass AND relrowsecurity AND relforcerowsecurity", ("c", table)), $"{table} に行単位のセキュリティがない");
            foreach (var privilege in new[] { "DELETE", "TRUNCATE", "TRIGGER", "REFERENCES" })
                Assert.True(0 == await CountAsync("SELECT has_table_privilege('zero_app', @c, @p)::int", ("c", table), ("p", privilege)), $"{table} の {privilege}");
            foreach (var privilege in new[] { "SELECT", "INSERT" })
                Assert.True(1 == await CountAsync("SELECT has_table_privilege('zero_app', @c, @p)::int", ("c", table), ("p", privilege)), $"{table} の {privilege}");
            Assert.True((updatable.Contains(table) ? 1 : 0) == await CountAsync("SELECT has_any_column_privilege('zero_app', @c, 'UPDATE')::int", ("c", table)), $"{table} の UPDATE");
        }
    }

    /// <summary>
    /// UPDATE を持つ5つの表で、実行用の接続が変えられるのは設計メモ 5.1 の列（名前・使うか・並び順、下書きの中身と確定の印）だけ。ほかの列は、1つずつ書き換えようとしてトリガーに拒まれることを見る。
    /// 列ごとの権限の付与では守らない：起動時の確かめ（DatabaseRoleGuard の6。ADR-0013、db-roles.md 7節）が列単位の付与を見つけると起動を止めるので、
    /// どのモジュールも、表単位の UPDATE と、守る列を拒む所有者のトリガーの組にしている（visit-flow.md 5節の共通の決まり。#244・#245 の試験と同じ形）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC26_HZ583_the_app_can_change_only_the_columns_of_the_design_table_and_every_other_column_is_refused()
    {
        var w = await WorldAsync();
        var pre = await PreinterviewAsync(w.Q, w.P1, w.E1, (Weight, "72.5"));
        var open = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("weight", await PreAsync(pre, Weight)));
        var (care, doc) = (Guid.Parse(w.Care), Guid.Parse(open.Id));
        var tables = new (string Table, string Key, Guid Id, string[] Editable, string Allowed)[]
        {
            ("template", "id", care, ["name", "active", "display_order", "revision", "updated_at", "updated_by"], "name = name || '改', active = false, display_order = display_order + 1, revision = revision + 1"),
            ("document_draft", "document_id", doc, ["correction_reason", "revision", "entry_date", "plan_round_kind", "plan_round_number", "last_saved_at", "finalized_version_id"], "revision = revision + 1, entry_date = entry_date - 1, last_saved_at = now()"),
            ("draft_field", "document_id", doc, ["text", "value_text", "value2_text", "value_date", "checked", "copied_from_version_id", "copied_from_field_no"], "text = CASE WHEN kind = 'text' THEN '架空の別の文' END"),
            ("draft_choice", "document_id", doc, ["selected"], "selected = false"),
            ("draft_source", "document_id", doc, ["removed_revision"], "removed_revision = added_revision + 1"),
        };
        await using var app = await AppAsync(w.Tenant);
        foreach (var (table, key, id, editable, allowed) in tables)
        {
            Assert.True(await app.CountAsync($"SELECT count(*) FROM documents.{table} WHERE {key} = '{id}'") > 0, $"場面の {table} に行がない");
            Assert.Null(await app.TryAsync(t => t.ExecAsync($"UPDATE documents.{table} SET {allowed} WHERE {key} = @i", ("i", id)))); // 対照：変えられる列は通る
            var columns = JsonNode.Parse((string)(await ScalarAdminAsync(
                "SELECT json_object_agg(column_name, data_type)::text FROM information_schema.columns WHERE table_schema = 'documents' AND table_name = @n", ("n", table)))!)!.AsObject();
            Assert.Empty(editable.Except(columns.Select(c => c.Key))); // 変えられる列の名前が、表の列にある
            foreach (var (column, type) in columns.Where(c => !editable.Contains(c.Key)))
            {
                // 今の値と必ず違う、その型の値
                var other = (string)type! switch
                {
                    "uuid" => "gen_random_uuid()",
                    "text" => $"coalesce({column}, '') || 'x'",
                    "smallint" or "integer" => $"coalesce({column}, 0) + 1",
                    "boolean" => $"NOT coalesce({column}, false)",
                    "date" => $"coalesce({column}, current_date) + 1",
                    "timestamp with time zone" => $"coalesce({column}, now()) + interval '1 day'",
                    var unknown => throw new InvalidOperationException($"{table}.{column} の型 {unknown} の試し方がない"),
                };
                var state = await app.TryAsync(t => t.ExecAsync($"UPDATE documents.{table} SET {column} = {other} WHERE {key} = @i", ("i", id)));
                Assert.True(state == GuardedColumn, $"実行用の接続で documents.{table}.{column} の書き換えが、守る列のトリガーで拒まれない：{state ?? "通った"}");
            }

            Assert.Equal(Denied, await app.TryAsync(t => t.ExecAsync($"ALTER TABLE documents.{table} DISABLE TRIGGER ALL"))); // トリガーを自分で外せない
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM pg_attribute WHERE attrelid = @c::regclass AND attacl IS NOT NULL", ("c", "documents." + table)));
        }
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    public async Task DOC26_NFR015_1_another_clinic_sees_and_changes_no_row_of_any_table_through_the_app_connection()
    {
        var a = await WorldAsync();
        var s = await SourcesAsync(a);
        var stage = await StageAsync(a, "acknowledgements");
        await ReadAsync(await SendOpAsync(a.Doctor, stage)); // 確かめの行・取消の行・写しの行ができる
        await FinalizeDocAsync(a.Doctor, await SaveDocAsync(a.Doctor, WithLists(await LetterAsync(a), s)));
        await DiscardDocAsync(a.Doctor, await PlanAsync(a));
        var other = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var row = (await RowsAsync("documents.document", "x.tenant_id = @t", ("t", a.Tenant)))[0];

        await using (var own = await AppAsync(a.Tenant))
            foreach (var table in TemplateTables.Concat(DocumentTables)) Assert.True(await own.CountAsync($"SELECT count(*) FROM {table}") > 0, $"場面の {table} に行がない");
        await using var tx = await AppAsync(other.Id);
        foreach (var table in TemplateTables.Concat(DocumentTables)) Assert.True(await tx.CountAsync($"SELECT count(*) FROM {table}") == 0, $"{table} が別の医療機関に見えた");
        Assert.Equal(Denied, await tx.TryAsync(t => t.InsertAsync("documents.document", Edit(row, ("id", NewId()), ("request_id", NewId())))));
        Assert.Equal(ForeignKey, await tx.TryAsync(t => t.InsertAsync("documents.document", Edit(row, ("id", NewId()), ("request_id", NewId()), ("tenant_id", other.Id.ToString()))))); // 別の医療機関の様式を指す
        await using var none = await OpenTxAsync(Root.Database.ConnectionString, null);
        long? seen = null;
        try { seen = await none.CountAsync("SELECT count(*) FROM documents.document"); } catch (PostgresException) { }
        Assert.True(seen is null or 0, $"医療機関を決めていない接続に {seen} 行見えた");
    }
}
