using Npgsql;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 追記の DB での守り（#548、リスクA。docs/specs/record-addenda.md の 5.1・5.3・11.1）の受入試験。実装前の受入テスト。Status=Pending。
/// アプリの確かめを通さず、実行用の接続（zero_app_login）から直接 INSERT して、外部キー・CHECK・所有者のトリガー（SQLSTATE ZR002）が止めることを見る。
/// 各試験は、条件だけを正しくした「対照」が通ることも確かめ、止めた理由が狙った条件であることを示す（対照の行はセーブポイントで戻す）。
/// 同時に走ったとき（5.3 の勧告ロック）は、実行用の2つの接続で、トランザクションを開いたまま交互に流す。危険事象：HZ-101・HZ-108。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue548AddendumDatabaseTests : Issue548TestBase
{
    private const string Guard = "ZR002";

    private sealed class Tx(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public NpgsqlConnection Connection { get; } = connection;

        public NpgsqlTransaction Transaction { get; } = transaction;

        public async Task<int> ExecAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, Connection, Transaction);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            return await command.ExecuteNonQueryAsync(Ct);
        }

        public async ValueTask DisposeAsync()
        {
            try { await Transaction.RollbackAsync(Ct); } catch (InvalidOperationException) { } catch (NpgsqlException) { }
            await Connection.DisposeAsync();
        }
    }

    private async Task<Tx> AppAsync(Guid tenant)
    {
        var connection = new NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        var tx = await connection.BeginTransactionAsync(Ct);
        await using var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx);
        set.Parameters.AddWithValue("t", tenant.ToString());
        await set.ExecuteScalarAsync(Ct);
        return new Tx(connection, tx);
    }

    /// <summary>文を流して SQLSTATE を返す（通れば null。通った行は戻す）。</summary>
    private static async Task<string?> TryAsync(Tx tx, string sql, params (string Name, object? Value)[] parameters)
    {
        await tx.Transaction.SaveAsync("try", Ct);
        try
        {
            await tx.ExecAsync(sql, parameters);
            await tx.Transaction.RollbackAsync("try", Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            await tx.Transaction.RollbackAsync("try", Ct);
            return ex.SqlState;
        }
    }

    private static async Task<string?> SqlStateOfAsync(Task task)
    {
        try
        {
            await task;
            return null;
        }
        catch (PostgresException ex)
        {
            return ex.SqlState;
        }
    }

    private async Task WaitUntilBlockedAsync(Tx waiting)
    {
        var pid = waiting.Connection.ProcessID;
        for (var i = 0; i < 100; i++)
        {
            if (await ScalarAdminAsync("SELECT wait_event_type FROM pg_stat_activity WHERE pid = @p", ("p", pid)) as string == "Lock") return;
            await Task.Delay(50, Ct);
        }

        throw new Xunit.Sdk.XunitException("相手の接続がロックを待っていない（勧告ロックを取っていない）");
    }

    private static Guid G(string id) => Guid.Parse(id);

    /// <summary>追記の記録の行（5.1 の列）。患者・受付・元の記録・元の版・番号・書き手を引数で変える。</summary>
    private const string InsertAddendumSql =
        "INSERT INTO records.clinical_record (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, create_request_id, " +
        "addendum_of_record_id, addendum_of_version_id, addendum_of_version_number) " +
        "VALUES (gen_random_uuid(), @t, @p, 'encounter', @e, 'physician_addendum', @author, gen_random_uuid(), @o, @v, @n)";

    private static (string, object?)[] Addendum(Guid tenant, string patient, string encounter, Guid author, string original, string? version, int? number = 1) =>
        [("t", tenant), ("p", G(patient)), ("e", G(encounter)), ("author", author), ("o", G(original)), ("v", version is null ? null : G(version)), ("n", number)];

    private const string InsertVoidingSql =
        "INSERT INTO records.record_voiding (tenant_id, record_id, patient_id, author, voided_version_id, voided_version_number, reason, voided_by, void_request_id) " +
        "SELECT v.tenant_id, v.record_id, v.patient_id, @author, v.id, v.version_number, '架空の理由', @author, gen_random_uuid() FROM records.record_version v WHERE v.id = @v";

    // ---------- 患者・受付・元の結び付き（5.1・5.3） ----------

    [Fact]
    [Trait("Hazard", "HZ-101")]
    public async Task HZ101_a_direct_insert_of_an_addendum_with_a_patient_different_from_the_original_is_refused_by_the_foreign_key()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var (e1b, r1b, v1b) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id);
        var author = s.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(s.Tenant.Id);

        Assert.Equal("23503", await TryAsync(tx, InsertAddendumSql, Addendum(s.Tenant.Id, p1.Id, e1b, author, r1b, v1b)));
        Assert.Null(await TryAsync(tx, InsertAddendumSql, Addendum(s.Tenant.Id, p1b.Id, e1b, author, r1b, v1b))); // 対照
    }

    [Fact]
    [Trait("Hazard", "HZ-101")]
    public async Task HZ101_a_direct_insert_of_an_addendum_with_an_encounter_different_from_the_original_is_refused_by_the_trigger()
    {
        var f = await OneFinalizedAsync();
        var otherEncounter = await CreateOkAsync(f.S.Clerk, CreateBody(f.PatientId, f.S, f.S.Diabetes, sameDayReason: "架空の理由"));
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);

        Assert.Equal(Guard, await TryAsync(tx, InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, otherEncounter, author, f.RecordId, f.VersionId)));
        Assert.Null(await TryAsync(tx, InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, f.EncounterId, author, f.RecordId, f.VersionId))); // 対照
    }

    [Fact]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_a_direct_insert_of_an_addendum_to_a_voided_record_or_to_an_addendum_is_refused_by_the_trigger()
    {
        var f = await OneFinalizedAsync();
        var (addendumId, addendumVersion) = await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var (e2, r2, v2) = await FinalizedRecordOnNewEncounterAsync(f.S, f.PatientId, "同じ患者の別の記録", f.S.Diabetes);
        await VoidOkAsync(f.S.Physician, r2, f.PatientId, e2, v2);
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);

        Assert.Equal(Guard, await TryAsync(tx, InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, e2, author, r2, v2))); // 取消した元
        Assert.Equal(Guard, await TryAsync(tx, InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, f.EncounterId, author, addendumId, addendumVersion))); // 追記への追記
        Assert.Null(await TryAsync(tx, InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, f.EncounterId, author, f.RecordId, f.VersionId))); // 対照
    }

    [Fact]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_a_direct_insert_of_an_addendum_pointing_at_an_unknown_or_foreign_version_or_with_a_broken_shape_is_refused()
    {
        var f = await OneFinalizedAsync();
        var (e2, r2, v2) = await FinalizedRecordOnNewEncounterAsync(f.S, f.PatientId, "同じ患者の別の記録", f.S.Diabetes);
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);

        Assert.Equal("23503", await TryAsync(tx, InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, f.EncounterId, author, f.RecordId, Guid.NewGuid().ToString()))); // 存在しない版
        Assert.Equal("23503", await TryAsync(tx, InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, f.EncounterId, author, f.RecordId, v2))); // 別の記録の版
        Assert.Equal("23503", await TryAsync(tx, InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, f.EncounterId, author, f.RecordId, f.VersionId, 2))); // 版の番号が違う
        Assert.Equal("23514", await TryAsync(tx, InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, f.EncounterId, author, f.RecordId, null, null))); // 追記が元の版を指さない
        Assert.Equal("23514", await TryAsync(tx,
            "INSERT INTO records.clinical_record (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, create_request_id, addendum_of_record_id, addendum_of_version_id, addendum_of_version_number) " +
            "VALUES (gen_random_uuid(), @t, @p, 'encounter', @e, 'physician_soap', @a, gen_random_uuid(), @o, @v, 1)",
            ("t", f.S.Tenant.Id), ("p", G(f.PatientId)), ("e", G(f.EncounterId)), ("a", author), ("o", G(f.RecordId)), ("v", G(f.VersionId)))); // 追記でない種類が元を指す
        Assert.Null(await TryAsync(tx, InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, f.EncounterId, author, f.RecordId, f.VersionId))); // 対照
        Assert.NotEmpty(e2 + r2);
    }

    // ---------- 元の取消（3.3 の V1。5.3） ----------

    [Fact]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_a_direct_insert_of_a_voiding_of_an_original_with_a_live_addendum_is_refused_by_the_trigger()
    {
        var f = await OneFinalizedAsync();
        var (e2, r2, v2) = await FinalizedRecordOnNewEncounterAsync(f.S, f.PatientId, "同じ患者の別の記録", f.S.Diabetes);
        var author = f.S.PhysicianStaff.StaffId;
        await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        await using var tx = await AppAsync(f.S.Tenant.Id);

        Assert.Equal(Guard, await TryAsync(tx, InsertVoidingSql, ("v", G(f.VersionId)), ("author", author)));
        Assert.Null(await TryAsync(tx, InsertVoidingSql, ("v", G(v2)), ("author", author))); // 対照：追記のない元
        Assert.NotEmpty(e2 + r2);
    }

    // ---------- 同時に走ったとき（5.3 の勧告ロック） ----------

    [Fact]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_concurrent_addendum_insert_then_voiding_of_the_original_the_voiding_waits_and_is_refused()
    {
        var f = await OneFinalizedAsync();
        var author = f.S.PhysicianStaff.StaffId;
        await using var a = await AppAsync(f.S.Tenant.Id);
        await using var b = await AppAsync(f.S.Tenant.Id);

        await a.ExecAsync(InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, f.EncounterId, author, f.RecordId, f.VersionId)); // 未コミット
        var voiding = b.ExecAsync(InsertVoidingSql, ("v", G(f.VersionId)), ("author", author));
        await WaitUntilBlockedAsync(b);
        await a.Transaction.CommitAsync(Ct);

        Assert.Equal(Guard, await SqlStateOfAsync(voiding));
    }

    [Fact]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_concurrent_voiding_of_the_original_then_addendum_insert_the_addendum_waits_and_is_refused()
    {
        var f = await OneFinalizedAsync();
        var author = f.S.PhysicianStaff.StaffId;
        await using var a = await AppAsync(f.S.Tenant.Id);
        await using var b = await AppAsync(f.S.Tenant.Id);

        await a.ExecAsync(InsertVoidingSql, ("v", G(f.VersionId)), ("author", author)); // 未コミット
        var addendum = b.ExecAsync(InsertAddendumSql, Addendum(f.S.Tenant.Id, f.PatientId, f.EncounterId, author, f.RecordId, f.VersionId));
        await WaitUntilBlockedAsync(b);
        await a.Transaction.CommitAsync(Ct);

        Assert.Equal(Guard, await SqlStateOfAsync(addendum));
        Assert.Equal(0, await CountAddendaAsync(f.S.Tenant));
    }

    // ---------- 既存の行は変わらない（5節の冒頭。取消・破棄・版の行を書き換えない） ----------

    [Fact]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_the_runtime_connection_cannot_update_or_delete_the_original_or_the_addendum_rows()
    {
        var f = await OneFinalizedAsync();
        var (addendumId, _) = await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        await using var tx = await AppAsync(f.S.Tenant.Id);

        foreach (var sql in new[]
        {
            "UPDATE records.clinical_record SET addendum_of_record_id = NULL WHERE id = @i",
            "UPDATE records.clinical_record SET record_type = 'physician_soap' WHERE id = @i",
            "UPDATE records.clinical_record SET patient_id = gen_random_uuid() WHERE id = @i",
            "DELETE FROM records.clinical_record WHERE id = @i",
        })
        {
            Assert.NotNull(await TryAsync(tx, sql, ("i", G(addendumId))));
        }
    }
}