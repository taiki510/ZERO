using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Platform;
using Zero.Modules.Reception;
using Zero.Modules.Records;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 追記の移行（20261211182917_RecordAddenda、#548）を、行の入った記録の表に当てる（record-addenda.md 11.3。#658 の受入条件4）。
/// 移行の試験のひな形の DB は空なので、既存の行が変わらないことはここでだけ確かめる。1つ前の版まで当てて、記録・版・下書き・取消・破棄・書き直しの行を入れ、
/// 移行の前後で全部の列の値を比べる。スキーマを途中の版で止めるので、この試験だけの使い捨ての DB を使う（Issue540MigrationTests と同じ形）。架空のデータだけを使う。
/// </summary>
public sealed class Issue658AddendumMigrationTests
{
    private const string BeforeAddenda = "20261210121630_Preinterviews";
    private const string Addenda = "20261211182917_RecordAddenda";

    /// <summary>移行の前からある、記録の表。並び替えの列は主キー。</summary>
    private static readonly (string Table, string Key, long Rows)[] Tables =
    [
        ("clinical_record", "id", 6),
        ("record_version", "record_id, version_number", 5),
        ("record_draft", "record_id, version_number, attempt_number", 9),
        ("record_draft_discard", "record_id, version_number, attempt_number", 2),
        ("record_voiding", "record_id", 1),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "REQ-322-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task The_addendum_migration_leaves_existing_records_versions_drafts_voidings_and_discards_unchanged()
    {
        await using var database = new TestDatabase();
        await database.CreateAsync();
        var owner = database.OwnerConnectionString;
        await PlatformModule.MigrateAsync(owner, Ct);
        await AuditModule.MigrateAsync(owner, Ct);
        await TenancyModule.MigrateAsync(owner, Ct);
        await AccessModule.MigrateAsync(owner, Ct);
        await PatientsModule.MigrateAsync(owner, Ct);
        await ReceptionModule.MigrateAsync(owner, Ct);
        await MigrateRecordsToAsync(owner, BeforeAddenda);

        var tenant = (await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-01"), "架空第一クリニック", Ct)).Value;
        var rows = new Rows();
        await InsertAsync(owner, tenant, rows);
        var before = await DumpAsync(owner, tenant, []);
        Assert.All(Tables, table => Assert.Equal(table.Rows, before[table.Table].Rows)); // 比べる行が入っている（空の表どうしを比べて通らない）

        await MigrateRecordsToAsync(owner, Addenda);

        // 足した3列を除いた全部の列が、行ごとに同じ。足した3列は、どの行も NULL
        string[] added = ["addendum_of_record_id", "addendum_of_version_id", "addendum_of_version_number"];
        var after = await DumpAsync(owner, tenant, added);
        Assert.All(Tables, table => Assert.Equal(before[table.Table], after[table.Table]));

        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using (var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString()))
        {
            Assert.Equal(6L, await ScalarAsync(connection, transaction,
                "SELECT count(*) FROM records.clinical_record WHERE num_nonnulls(addendum_of_record_id, addendum_of_version_id, addendum_of_version_number) = 0 AND record_type = 'physician_soap'", rows));

            // 前からある記録も、移行の後の守りの対象になる：確定した記録に追記でき、有効な追記があると取消せない。前からある下書き・取消の守りも残る
            Assert.Null(await TryAsync(connection, transaction, VoidSql("@live", "@live1", 1), rows, rollback: true)); // 対照：追記がなければ取消せる
            Assert.Null(await TryAsync(connection, transaction, AddendumSql("@live", "@live1"), rows, rollback: false));
            Assert.Equal("ZR002", await TryAsync(connection, transaction, VoidSql("@live", "@live1", 1), rows, rollback: true));
            Assert.Equal("ZR002", await TryAsync(connection, transaction, VoidSql("@corrected", "@corrected2", 2), rows, rollback: true)); // 訂正の下書きがある
            Assert.Equal("ZR002", await TryAsync(connection, transaction, AddendumSql("@voided", "@voided1"), rows, rollback: true)); // 取消した記録
        }

        // 移行が、行単位のセキュリティの FORCE を外したまま残さない（ADR-0015）
        await using var force = new NpgsqlCommand(
            "SELECT count(*) FROM pg_class WHERE relnamespace = 'records'::regnamespace AND relname = ANY(@tables) AND relrowsecurity AND relforcerowsecurity", connection);
        force.Parameters.AddWithValue("tables", Tables.Select(table => table.Table).ToArray());
        Assert.Equal((long)Tables.Length, await force.ExecuteScalarAsync(Ct));
    }

    private static async Task MigrateRecordsToAsync(string owner, string migration)
    {
        var options = new DbContextOptionsBuilder<RecordsDbContext>();
        RecordsDbContext.Configure(options, owner);
        await using var db = new RecordsDbContext(options.Options);
        await db.GetService<IMigrator>().MigrateAsync(migration, cancellationToken: Ct);
    }

    /// <summary>SQL の引数に使う架空の行の ID。</summary>
    private sealed class Rows
    {
        public (string Name, Guid Value)[] Ids { get; } =
            [.. new[] { "p", "q", "a", "live", "live1", "corrected", "corrected1", "corrected2", "draft", "discarded", "voided", "voided1", "rewritten", "rewritten1" }
                .Select(name => (name, Guid.NewGuid()))];
    }

    private static async Task InsertAsync(string owner, Guid tenant, Rows rows)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString());
        await using var insert = Command(connection, transaction, $"""
            INSERT INTO records.clinical_record (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, create_request_id)
            SELECT x.id, {Tenant}, @p, 'encounter', gen_random_uuid(), 'physician_soap', @a, gen_random_uuid()
            FROM unnest(ARRAY[@live, @corrected, @draft, @discarded, @voided]) AS x(id);

            -- 確定した版。corrected だけは訂正で第2版まである
            {VersionSql("@live", "@live1", "@p", 1)}
            {VersionSql("@corrected", "@corrected1", "@p", 1)}
            {VersionSql("@corrected", "@corrected2", "@p", 2, "@corrected1", "架空の理由：左右の書き誤り")}
            {VersionSql("@voided", "@voided1", "@p", 1)}

            -- 下書き：確定したもの、生きているもの（最初の下書きと訂正の下書き）、破棄したもの
            {DraftSql("@live", "@p", 1, 1, "@live1")}
            {DraftSql("@corrected", "@p", 1, 1, "@corrected1")}
            {DraftSql("@corrected", "@p", 2, 1, "@corrected2", "@corrected1")}
            {DraftSql("@corrected", "@p", 3, 1, "NULL", "@corrected2")}
            {DiscardSql("@corrected", 3)}
            {DraftSql("@corrected", "@p", 3, 2, "NULL", "@corrected2")}
            {DraftSql("@draft", "@p", 1, 1, "NULL")}
            {DraftSql("@discarded", "@p", 1, 1, "NULL")}
            {DiscardSql("@discarded", 1)}
            {DraftSql("@voided", "@p", 1, 1, "@voided1")}

            -- 患者を取り違えた記録の取消と、別の患者への書き直し
            {VoidSql("@voided", "@voided1", 1)}
            INSERT INTO records.clinical_record (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, create_request_id, rewrite_of_record_id, rewrite_of_patient_id)
            VALUES (@rewritten, {Tenant}, @q, 'encounter', gen_random_uuid(), 'physician_soap', @a, gen_random_uuid(), @voided, @p);
            {VersionSql("@rewritten", "@rewritten1", "@q", 1)}
            {DraftSql("@rewritten", "@q", 1, 1, "@rewritten1")}
            """, rows);
        await insert.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    // ---- 行を作る SQL。渡すのは、この試験の中の固定の文字列だけ ----

    private const string Tenant = "current_setting('zero.tenant_id')::uuid";

    private static string VersionSql(string record, string id, string patient, int number, string supersedes = "NULL", string? reason = null) => $"""
        INSERT INTO records.record_version (id, tenant_id, record_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, correction_reason,
            subjective, objective, assessment, plan, clinical_at, last_drafted_at, author, finalized_by, patient_demographics_version, finalized_from_revision, finalize_request_id)
        VALUES ({id}, {Tenant}, {record}, {patient}, {number}, {supersedes}, {(number == 1 ? "NULL" : number - 1)}, {(reason is null ? "NULL" : $"'{reason}'")},
            '架空の訴え {number}', E'架空の所見\n2行目', '架空の評価', '', now() - interval '1 day', now(), @a, @a, 1, 3, gen_random_uuid());
        """;

    private static string DraftSql(string record, string patient, int number, int attempt, string finalizedVersion, string baseVersion = "NULL") => $"""
        INSERT INTO records.record_draft (tenant_id, record_id, version_number, attempt_number, previous_attempt_number, patient_id, author,
            subjective, objective, assessment, plan, clinical_at, revision, last_drafted_at, finalized_version_id, base_version_id, base_version_number, correction_reason, create_request_id)
        VALUES ({Tenant}, {record}, {number}, {attempt}, {(attempt == 1 ? "NULL" : attempt - 1)}, {patient}, @a,
            '下書きの訴え {number}-{attempt}', '下書きの所見', '', '下書きの計画', now() - interval '1 day', {number + attempt}, now(), {finalizedVersion},
            {baseVersion}, {(number == 1 ? "NULL" : number - 1)}, {(number == 1 ? "NULL" : "'架空の理由'")}, {(number == 1 ? "NULL" : "gen_random_uuid()")});
        """;

    private static string DiscardSql(string record, int number) => $"""
        INSERT INTO records.record_draft_discard (tenant_id, record_id, version_number, attempt_number, patient_id, author, reason, discarded_by)
        VALUES ({Tenant}, {record}, {number}, 1, @p, @a, '架空の理由：書き直すため', @a);
        """;

    private static string VoidSql(string record, string version, int number) => $"""
        INSERT INTO records.record_voiding (tenant_id, record_id, patient_id, author, voided_version_id, voided_version_number, reason, voided_by, void_request_id)
        VALUES ({Tenant}, {record}, @p, @a, {version}, {number}, '架空の理由：患者の取り違え', @a, gen_random_uuid());
        """;

    /// <summary>元の記録の受付をそのまま写した追記の行（第1版への追記）。</summary>
    private static string AddendumSql(string record, string version) => $"""
        INSERT INTO records.clinical_record (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, create_request_id,
            addendum_of_record_id, addendum_of_version_id, addendum_of_version_number)
        SELECT gen_random_uuid(), tenant_id, patient_id, record_context, encounter_id, 'physician_addendum', @a, gen_random_uuid(), id, {version}, 1
        FROM records.clinical_record WHERE id = {record};
        """;

    // ---- 読む・流す ----

    /// <summary>表ごとの行の数と、全部の行の全部の列（omitted を除く）を並べた文字。</summary>
    private static async Task<Dictionary<string, (long Rows, string Values)>> DumpAsync(string owner, Guid tenant, string[] omitted)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString());
        var dump = new Dictionary<string, (long, string)>();
        foreach (var (table, key, _) in Tables)
        {
            await using var command = new NpgsqlCommand(
                $"SELECT count(*), coalesce(string_agg((to_jsonb(t) - @omitted)::text, E'\\n' ORDER BY {key}), '') FROM records.{table} t", connection, transaction);
            command.Parameters.AddWithValue("omitted", omitted);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            dump[table] = (reader.GetInt64(0), reader.GetString(1));
        }

        return dump;
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, Rows rows)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in rows.Ids)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, Rows rows)
    {
        await using var command = Command(connection, transaction, sql, rows);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>1行を足してみて、断られた SQLSTATE を返す（通れば null。rollback なら足した行も戻す）。1行も足さなかったら失敗にする。</summary>
    private static async Task<string?> TryAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, Rows rows, bool rollback)
    {
        await transaction.SaveAsync("attempt", Ct);
        try
        {
            await using var command = Command(connection, transaction, sql, rows);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }
        catch (PostgresException ex)
        {
            await transaction.RollbackAsync("attempt", Ct);
            return ex.SqlState;
        }

        if (rollback)
        {
            await transaction.RollbackAsync("attempt", Ct);
        }

        return null;
    }
}
