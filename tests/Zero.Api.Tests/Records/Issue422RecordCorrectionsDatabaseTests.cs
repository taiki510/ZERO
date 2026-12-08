using System.Net;
using Npgsql;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 訂正・取消・破棄・書き直しの DB での守り（#422、リスクA。docs/specs/record-corrections.md の 5.1〜5.4・12.1、ADR-0037）の受入試験。実装より先に qa が書いた。
/// アプリの確かめを通さず、実行用の接続（zero_app_login）から直接 INSERT・UPDATE して、CHECK・外部キー・所有者のトリガー（SQLSTATE ZR002）が止めることを見る。
/// 各試験は、同じ文で条件だけを正しくした「対照」が通ることも確かめ、止めた理由が狙った条件であることを示す（対照の行はトランザクションの終わりに戻す）。
/// 同時に走ったとき（5.4 の勧告ロック）は、受付のロックを取らない2つの実行用の接続で、トランザクションを開いたまま交互に流す。
/// 設計メモが決めていなくて推測した点：トリガーの関数名（records スキーマの PL/pgSQL 関数が投げたことまで見る）。
/// 危険事象：HZ-103（確定した記録の書き換え）・HZ-108（取り違えた記録の取消と書き直し）・HZ-104（同時の確定）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue422RecordCorrectionsDatabaseTests : Issue422TestBase
{
    private const string Guard = "ZR002";

    // ---------- 接続の補助 ----------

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

        public async Task<object?> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, Connection, Transaction);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            var result = await command.ExecuteScalarAsync(Ct);
            return result is DBNull ? null : result;
        }

        public async Task SavepointAsync(string name) => await Transaction.SaveAsync(name, Ct);

        public async Task RollbackToAsync(string name) => await Transaction.RollbackAsync(name, Ct);

        public async ValueTask DisposeAsync()
        {
            try { await Transaction.RollbackAsync(Ct); } catch (InvalidOperationException) { } catch (NpgsqlException) { }
            await Connection.DisposeAsync();
        }
    }

    private static async Task<Tx> OpenAsync(string connectionString, Guid tenant)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var tx = await connection.BeginTransactionAsync(Ct);
        await using var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx);
        set.Parameters.AddWithValue("t", tenant.ToString());
        await set.ExecuteScalarAsync(Ct);
        return new Tx(connection, tx);
    }

    private Task<Tx> AppAsync(Guid tenant) => OpenAsync(Root.Database.ConnectionString, tenant);

    /// <summary>文を流して SQLSTATE を返す（通れば null）。失敗しても続けて使えるよう、セーブポイントで包む。</summary>
    private static async Task<string?> TryAsync(Tx tx, string sql, params (string Name, object? Value)[] parameters)
    {
        await tx.SavepointAsync("try");
        try
        {
            await tx.ExecAsync(sql, parameters);
            await tx.RollbackToAsync("try"); // 対照で通った行も戻す
            return null;
        }
        catch (PostgresException ex)
        {
            await tx.RollbackToAsync("try");
            return ex.SqlState;
        }
    }

    private static async Task<PostgresException> RaisesAsync(Tx tx, string sql, params (string Name, object? Value)[] parameters)
    {
        await tx.SavepointAsync("raise");
        try
        {
            await tx.ExecAsync(sql, parameters);
        }
        catch (PostgresException ex)
        {
            await tx.RollbackToAsync("raise");
            return ex;
        }

        await tx.RollbackToAsync("raise");
        throw new Xunit.Sdk.XunitException($"拒まれなかった：{sql}");
    }

    private static void AssertGuardTrigger(PostgresException ex)
    {
        Assert.Equal(Guard, ex.SqlState);
        Assert.Contains("PL/pgSQL function records.", ex.Where ?? string.Empty, StringComparison.Ordinal);
    }

    // ---------- 行を作る SQL（5.2・5.3 の列） ----------

    /// <summary>版 n+1 を、版 n（@v）から写して足す。理由・置き換える版の番号・確定の requestId・書き手は引数で変える。</summary>
    private const string InsertNextVersionSql =
        "INSERT INTO records.record_version (id, tenant_id, record_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, correction_reason, " +
        "subjective, objective, assessment, plan, clinical_at, last_drafted_at, author, finalized_by, patient_demographics_version, finalized_from_revision, finalize_request_id) " +
        "SELECT gen_random_uuid(), tenant_id, record_id, patient_id, version_number + 1, @sv, @svn, @reason, subjective, objective, assessment, plan, clinical_at, last_drafted_at, " +
        "@author, @author, patient_demographics_version, 1, gen_random_uuid() FROM records.record_version WHERE id = @v";

    private static (string, object?)[] NextVersion(Guid from, Guid? supersedes, int? supersedesNumber, string? reason, Guid author) =>
        [("v", from), ("sv", supersedes), ("svn", supersedesNumber), ("reason", reason), ("author", author)];

    /// <summary>訂正の下書き（版 @n・試み @a）を、版（@v）から写して足す。</summary>
    private const string InsertCorrectionDraftSql =
        "INSERT INTO records.record_draft (tenant_id, record_id, version_number, attempt_number, previous_attempt_number, patient_id, author, " +
        "subjective, objective, assessment, plan, clinical_at, revision, last_drafted_at, base_version_id, base_version_number, correction_reason, create_request_id) " +
        "SELECT tenant_id, record_id, @n, @a, @pa, patient_id, @author, subjective, objective, assessment, plan, clinical_at, 1, now(), id, version_number, NULL, gen_random_uuid() " +
        "FROM records.record_version WHERE id = @v";

    private static (string, object?)[] CorrectionDraft(Guid baseVersion, int number, int attempt, int? previousAttempt, Guid author) =>
        [("v", baseVersion), ("n", number), ("a", attempt), ("pa", previousAttempt), ("author", author)];

    /// <summary>取消の行を、版（@v）について足す。</summary>
    private const string InsertVoidingSql =
        "INSERT INTO records.record_voiding (tenant_id, record_id, patient_id, author, voided_version_id, voided_version_number, reason, voided_by, void_request_id) " +
        "SELECT v.tenant_id, v.record_id, v.patient_id, @author, v.id, v.version_number, @reason, @by, gen_random_uuid() FROM records.record_version v WHERE v.id = @v";

    private static (string, object?)[] Voiding(Guid version, Guid author, Guid by, string? reason = "架空の理由") =>
        [("v", version), ("author", author), ("by", by), ("reason", reason)];

    /// <summary>破棄の行を、下書き（記録 @r・版 @n・試み @a）について足す。</summary>
    private const string InsertDiscardSql =
        "INSERT INTO records.record_draft_discard (tenant_id, record_id, version_number, attempt_number, patient_id, author, reason, discarded_by) " +
        "SELECT tenant_id, record_id, version_number, attempt_number, patient_id, author, @reason, @by FROM records.record_draft " +
        "WHERE record_id = @r AND version_number = @n AND attempt_number = @a";

    private static (string, object?)[] Discard(Guid record, int number, int attempt, Guid by, string? reason = "架空の理由") =>
        [("r", record), ("n", number), ("a", attempt), ("by", by), ("reason", reason)];

    /// <summary>書き直しの記録を、受付（@e）の患者（@p）に足す。写す元は @src。</summary>
    private const string InsertRewriteRecordSql =
        "INSERT INTO records.clinical_record (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, create_request_id, rewrite_of_record_id, rewrite_of_patient_id) " +
        "VALUES (gen_random_uuid(), @t, @p, 'encounter', @e, 'physician_soap', @author, gen_random_uuid(), @src, @srcp)";

    private static (string, object?)[] RewriteRecord(Guid tenant, string patient, string encounter, Guid author, Guid? source, Guid? sourcePatient) =>
        [("t", tenant), ("p", Guid.Parse(patient)), ("e", Guid.Parse(encounter)), ("author", author), ("src", source), ("srcp", sourcePatient)];

    private static Guid G(string id) => Guid.Parse(id);

    // ---------- 版の訂正の理由の CHECK（REQ-321 の3。5.2） ----------

    [Theory]
    [Trait("Req", "REQ-321-3")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("　")] // 今の CHECK が通してしまう全角の空白だけ
    [InlineData("\t\n\r")]
    [InlineData("pad-after-one-char")] // 1文字の後に空白を500個以上続ける（除く前の長さで上限を測る）
    [InlineData("over-500")]
    public async Task HZ103_REQ321_3_a_correction_version_with_a_blank_or_too_long_reason_is_refused_by_the_check(string reason)
    {
        var f = await OneFinalizedAsync();
        var value = reason switch { "null" => null, "pad-after-one-char" => "a" + new string(' ', 600), "over-500" => new string('理', 501), _ => reason };
        await using var tx = await AppAsync(f.S.Tenant.Id);

        Assert.Equal("23514", await TryAsync(tx, InsertNextVersionSql, NextVersion(G(f.VersionId), G(f.VersionId), 1, value, f.S.PhysicianStaff.StaffId)));
        Assert.Null(await TryAsync(tx, InsertNextVersionSql, NextVersion(G(f.VersionId), G(f.VersionId), 1, "架空の理由", f.S.PhysicianStaff.StaffId))); // 対照
    }

    [Fact]
    [Trait("Req", "REQ-321-2")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ321_2_a_version_can_supersede_only_the_previous_version_of_the_same_record()
    {
        var f = await OneFinalizedAsync();
        var v2 = await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var (_, _, otherVersion) = await FinalizedRecordOnNewEncounterAsync(f.S, f.PatientId, "同じ患者の別の記録", f.S.Diabetes);
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);

        // 版3が版1を置き換える（番号は 2 と偽る）：外部キー（id と番号の組）が拒む
        Assert.Equal("23503", await TryAsync(tx, InsertNextVersionSql, NextVersion(G(v2), G(f.VersionId), 2, "理由", author)));
        // 版3が版1を、番号 1 で置き換える：CHECK（一つ前の番号だけ）が拒む
        Assert.Equal("23514", await TryAsync(tx, InsertNextVersionSql, NextVersion(G(v2), G(f.VersionId), 1, "理由", author)));
        // 別の記録の版を置き換える
        Assert.Equal("23503", await TryAsync(tx, InsertNextVersionSql, NextVersion(G(v2), G(otherVersion), 2, "理由", author)));
        // 版2以降で置き換える版がない
        Assert.Equal("23514", await TryAsync(tx, InsertNextVersionSql, NextVersion(G(v2), null, null, "理由", author)));
        Assert.Null(await TryAsync(tx, InsertNextVersionSql, NextVersion(G(v2), G(v2), 2, "理由", author))); // 対照
    }

    // ---------- 書き手の外部キー（REQ-321 の5・REQ-323 の6。5.2・5.3。PR #441 のセキュリティの必須2） ----------

    [Fact]
    [Trait("Req", "REQ-321-5")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ321_5_a_correction_draft_or_version_by_someone_other_than_the_record_author_is_refused_by_the_foreign_key()
    {
        var f = await OneFinalizedAsync();
        var (_, other) = await SecondPhysicianAsync(f.S);
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);

        Assert.Equal("23503", await TryAsync(tx, InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 1, null, other.StaffId)));
        Assert.Equal("23503", await TryAsync(tx, InsertNextVersionSql, NextVersion(G(f.VersionId), G(f.VersionId), 1, "理由", other.StaffId))); // finalized_by = author = 書き手でない
        Assert.Null(await TryAsync(tx, InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 1, null, author))); // 対照
        Assert.Null(await TryAsync(tx, InsertNextVersionSql, NextVersion(G(f.VersionId), G(f.VersionId), 1, "理由", author)));
    }

    [Fact]
    [Trait("Req", "REQ-323-6")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_6_a_voiding_by_someone_other_than_the_author_is_refused()
    {
        var f = await OneFinalizedAsync();
        var (_, other) = await SecondPhysicianAsync(f.S);
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);

        Assert.Equal("23514", await TryAsync(tx, InsertVoidingSql, Voiding(G(f.VersionId), author, other.StaffId))); // CHECK (voided_by = author)
        Assert.Equal("23503", await TryAsync(tx, InsertVoidingSql, Voiding(G(f.VersionId), other.StaffId, other.StaffId))); // author は記録の書き手だけ
        Assert.Null(await TryAsync(tx, InsertVoidingSql, Voiding(G(f.VersionId), author, author)));
    }

    // ---------- 取消の理由の CHECK（REQ-323 の1。5.3） ----------

    [Theory]
    [Trait("Req", "REQ-323-1")]
    [Trait("Hazard", "HZ-108")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("　　")]
    [InlineData("\n")]
    [InlineData("pad-after-one-char")]
    [InlineData("over-500")]
    public async Task HZ108_REQ323_1_a_voiding_or_discard_with_a_blank_or_too_long_reason_is_refused_by_the_check(string reason)
    {
        var f = await OneFinalizedAsync();
        var (_, revision) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        _ = revision;
        var value = reason switch { "null" => null, "pad-after-one-char" => "a" + new string('　', 600), "over-500" => new string('理', 501), _ => reason };
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);

        var discard = await TryAsync(tx, InsertDiscardSql, Discard(G(f.RecordId), 2, 1, author, value));
        Assert.True(discard is "23514" or "23502", $"破棄の理由：{discard}"); // NULL は非NULL の制約（23502）でもよい
        Assert.Null(await TryAsync(tx, InsertDiscardSql, Discard(G(f.RecordId), 2, 1, author))); // 対照

        await tx.ExecAsync(InsertDiscardSql, Discard(G(f.RecordId), 2, 1, author)); // 取消の前に訂正の下書きを破棄しておく
        var voiding = await TryAsync(tx, InsertVoidingSql, Voiding(G(f.VersionId), author, author, value));
        Assert.True(voiding is "23514" or "23502", $"取消の理由：{voiding}");
        Assert.Null(await TryAsync(tx, InsertVoidingSql, Voiding(G(f.VersionId), author, author)));
    }

    // ---------- 取消の後に版・下書きが増えない、取消の条件（5.4） ----------

    [Fact]
    [Trait("Req", "REQ-323-3")]
    [Trait("Hazard", "HZ-103")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ103_HZ108_after_a_voiding_no_version_or_draft_can_be_added_to_the_record()
    {
        var f = await OneFinalizedAsync();
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);
        Assert.Null(await TryAsync(tx, InsertNextVersionSql, NextVersion(G(f.VersionId), G(f.VersionId), 1, "理由", author))); // 対照：取消の前は通る
        Assert.Null(await TryAsync(tx, InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 1, null, author)));

        await tx.ExecAsync(InsertVoidingSql, Voiding(G(f.VersionId), author, author));

        AssertGuardTrigger(await RaisesAsync(tx, InsertNextVersionSql, NextVersion(G(f.VersionId), G(f.VersionId), 1, "理由", author)));
        AssertGuardTrigger(await RaisesAsync(tx, InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 1, null, author)));
    }

    [Fact]
    [Trait("Req", "REQ-323-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ323_a_voiding_of_a_version_that_is_not_the_latest_or_with_an_open_draft_is_refused_by_the_trigger()
    {
        var f = await OneFinalizedAsync();
        var v2 = await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);

        AssertGuardTrigger(await RaisesAsync(tx, InsertVoidingSql, Voiding(G(f.VersionId), author, author))); // 最新でない版（7.3 の状態はこの値で決まる）
        Assert.Null(await TryAsync(tx, InsertVoidingSql, Voiding(G(v2), author, author))); // 対照

        // 訂正の途中の下書き（破棄していない）があるときは取消さない
        await tx.ExecAsync(InsertCorrectionDraftSql, CorrectionDraft(G(v2), 3, 1, null, author));
        AssertGuardTrigger(await RaisesAsync(tx, InsertVoidingSql, Voiding(G(v2), author, author)));
        await tx.ExecAsync(InsertDiscardSql, Discard(G(f.RecordId), 3, 1, author));
        Assert.Null(await TryAsync(tx, InsertVoidingSql, Voiding(G(v2), author, author)));
    }

    [Fact]
    [Trait("Req", "REQ-323-1")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_a_record_can_be_voided_only_once_by_the_primary_key()
    {
        var f = await OneFinalizedAsync();
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);
        await tx.ExecAsync(InsertVoidingSql, Voiding(G(f.VersionId), author, author));

        var second = await TryAsync(tx, InsertVoidingSql, Voiding(G(f.VersionId), author, author));
        Assert.True(second is "23505" or Guard, second);
    }

    // ---------- 下書きの試み（3.3。5.2） ----------

    [Fact]
    [Trait("Req", "REQ-321-6")]
    [Trait("Req", "REQ-326")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_REQ326_a_second_attempt_cannot_be_inserted_while_the_previous_attempt_is_not_discarded()
    {
        var f = await OneFinalizedAsync();
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);
        await tx.ExecAsync(InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 1, null, author));

        Assert.Equal("23503", await TryAsync(tx, InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 2, 1, author))); // 前の試みに破棄の行がない
        Assert.Equal("23505", await TryAsync(tx, InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 1, null, author))); // 同じ試みの番号は1つ
        Assert.Equal("23514", await TryAsync(tx, InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 2, null, author))); // 試み2は前の試みを指す
        Assert.Equal("23514", await TryAsync(tx, InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 3, 1, author))); // 前の試みは一つ前だけ

        await tx.ExecAsync(InsertDiscardSql, Discard(G(f.RecordId), 2, 1, author));
        Assert.Null(await TryAsync(tx, InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 2, 1, author))); // 対照：破棄の後は通る
    }

    [Fact]
    [Trait("Req", "REQ-321-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ321_1_a_correction_draft_must_be_based_on_the_previous_version_of_the_same_record()
    {
        var f = await OneFinalizedAsync();
        var (_, _, otherVersion) = await FinalizedRecordOnNewEncounterAsync(f.S, f.PatientId, "同じ患者の別の記録", f.S.Diabetes);
        var author = f.S.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(f.S.Tenant.Id);

        // 版3の下書きを版1から作る（一つ前でない）
        Assert.Equal("23514", await TryAsync(tx, InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 3, 1, null, author)));
        // 別の記録の版を元にした下書きを、この記録に足す
        Assert.Equal("23503", await TryAsync(tx,
            InsertCorrectionDraftSql.Replace("SELECT tenant_id, record_id, @n", "SELECT tenant_id, @rec, @n", StringComparison.Ordinal),
            [.. CorrectionDraft(G(otherVersion), 2, 1, null, author), ("rec", G(f.RecordId))]));
        Assert.Null(await TryAsync(tx, InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 1, null, author)));
    }

    [Fact]
    [Trait("Hazard", "HZ-103")]
    [Trait("Hazard", "HZ-105")]
    public async Task HZ103_HZ105_a_discarded_draft_cannot_be_updated_a_finalized_draft_cannot_be_rewritten_or_discarded()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (finalRecord, finalVersion) = await FinalizedRecordAsync(s.Physician, e, p.Id, "確定した記録"); // 先に確定する（生きている下書きがあると次の記録を作れない）
        var (draftRecord, _) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        var author = s.PhysicianStaff.StaffId;
        await using var tx = await AppAsync(s.Tenant.Id);

        // 対照：破棄の前は保存（UPDATE）できる
        Assert.Null(await TryAsync(tx, "UPDATE records.record_draft SET subjective = '書く', revision = revision + 1 WHERE record_id = @r", ("r", G(draftRecord))));
        await tx.ExecAsync(InsertDiscardSql, Discard(G(draftRecord), 1, 1, author));
        AssertGuardTrigger(await RaisesAsync(tx, "UPDATE records.record_draft SET subjective = '破棄の後に書く', revision = revision + 1 WHERE record_id = @r", ("r", G(draftRecord))));

        // 確定した下書きの finalized_version_id を書き換えない（確定は一度だけ）・中身も書き換えない
        AssertGuardTrigger(await RaisesAsync(tx, "UPDATE records.record_draft SET finalized_version_id = NULL WHERE record_id = @r", ("r", G(finalRecord))));
        AssertGuardTrigger(await RaisesAsync(tx, "UPDATE records.record_draft SET subjective = '確定の後に書く' WHERE record_id = @r", ("r", G(finalRecord))));
        _ = finalVersion;

        // 確定した下書きは破棄しない
        AssertGuardTrigger(await RaisesAsync(tx, InsertDiscardSql, Discard(G(finalRecord), 1, 1, author)));
    }

    [Fact]
    [Trait("Hazard", "HZ-105")]
    public async Task HZ105_a_discard_by_someone_other_than_the_draft_author_is_refused()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (draftRecord, _) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        var (_, other) = await SecondPhysicianAsync(s);
        await using var tx = await AppAsync(s.Tenant.Id);

        Assert.Equal("23514", await TryAsync(tx, InsertDiscardSql, Discard(G(draftRecord), 1, 1, other.StaffId)));
        Assert.Null(await TryAsync(tx, InsertDiscardSql, Discard(G(draftRecord), 1, 1, s.PhysicianStaff.StaffId)));
    }

    [Fact]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_the_identity_columns_added_to_the_draft_cannot_be_rewritten()
    {
        var f = await OneFinalizedAsync();
        await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        await using var tx = await AppAsync(f.S.Tenant.Id);

        foreach (var set in new[] { "attempt_number = 3", "previous_attempt_number = 1", "base_version_id = NULL", "base_version_number = 2", "create_request_id = gen_random_uuid()" })
        {
            var ex = await RaisesAsync(tx, $"UPDATE records.record_draft SET {set} WHERE record_id = @r AND version_number = 2", ("r", G(f.RecordId)));
            Assert.NotEqual("23505", ex.SqlState);
            Assert.NotEqual("23503", ex.SqlState);
            Assert.Contains("PL/pgSQL function records.", ex.Where ?? string.Empty, StringComparison.Ordinal); // 守る列のトリガー（5.2）
        }
    }

    // ---------- 書き直しの記録（REQ-323 の4。5.2・5.4） ----------

    private sealed record Rewritable(Setup S, string P1, string P1b, string P1Encounter, string P1bEncounter, string Voided, string VoidedVersion);

    private async Task<Rewritable> VoidedOnP1bAsync()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var (e1b, r, v) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id, "P1の診察");
        await VoidOkAsync(s.Physician, r, p1b.Id, e1b, v);
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        return new Rewritable(s, p1.Id, p1b.Id, e1, e1b, r, v);
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_a_rewrite_record_must_point_at_a_voiding_of_the_same_author_and_another_patient()
    {
        var m = await VoidedOnP1bAsync();
        var (_, other) = await SecondPhysicianAsync(m.S);
        var (_, notVoided, _) = await FinalizedRecordOnNewEncounterAsync(m.S, m.P1b, "取消していない記録", m.S.Diabetes);
        var author = m.S.PhysicianStaff.StaffId;
        var t = m.S.Tenant.Id;
        await using var tx = await AppAsync(t);

        // 同じ患者へは写せない（CHECK）
        Assert.Equal("23514", await TryAsync(tx, InsertRewriteRecordSql, RewriteRecord(t, m.P1b, m.P1bEncounter, author, G(m.Voided), G(m.P1b))));
        // 写す元の患者を偽る（P1 と書く）：同じ患者の CHECK が先に止める
        Assert.Equal("23514", await TryAsync(tx, InsertRewriteRecordSql, RewriteRecord(t, m.P1, m.P1Encounter, author, G(m.Voided), G(m.P1))));
        // 取消していない記録は写せない（取消の行への外部キー）
        Assert.Equal("23503", await TryAsync(tx, InsertRewriteRecordSql, RewriteRecord(t, m.P1, m.P1Encounter, author, G(notVoided), G(m.P1b))));
        // 写す元の患者を別の患者と偽る
        var p3 = await RegisterOkAsync(m.S.Clerk, Person(3));
        Assert.Equal("23503", await TryAsync(tx, InsertRewriteRecordSql, RewriteRecord(t, m.P1, m.P1Encounter, author, G(m.Voided), G(p3.Id))));
        // 取消した記録の書き手でない医師が写す
        Assert.Equal("23503", await TryAsync(tx, InsertRewriteRecordSql, RewriteRecord(t, m.P1, m.P1Encounter, other.StaffId, G(m.Voided), G(m.P1b))));
        // 片方だけ
        Assert.Equal("23514", await TryAsync(tx, InsertRewriteRecordSql, RewriteRecord(t, m.P1, m.P1Encounter, author, G(m.Voided), null)));
        Assert.Null(await TryAsync(tx, InsertRewriteRecordSql, RewriteRecord(t, m.P1, m.P1Encounter, author, G(m.Voided), G(m.P1b)))); // 対照
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_a_second_live_rewrite_of_the_same_voiding_and_a_rewrite_of_a_rewrite_are_refused_by_the_trigger()
    {
        var m = await VoidedOnP1bAsync();
        var p3 = await RegisterOkAsync(m.S.Clerk, Person(3));
        var e3 = await CreateOkAsync(m.S.Clerk, CreateBody(p3.Id, m.S));
        var (rewritten, revision) = await RewriteOkAsync(m.S.Physician, m.P1Encounter, m.P1, m.Voided); // アプリで1つ目（生きている下書き）
        var author = m.S.PhysicianStaff.StaffId;
        var t = m.S.Tenant.Id;

        await using (var tx = await AppAsync(t))
        {
            AssertGuardTrigger(await RaisesAsync(tx, InsertRewriteRecordSql, RewriteRecord(t, p3.Id, e3, author, G(m.Voided), G(m.P1b))));
        }

        // 1つ目の下書きを破棄すると、もう一度写せる（生きている書き直しが死んだ）
        await DiscardOkAsync(m.S.Physician, rewritten, m.P1, m.P1Encounter, 1, 1, revision);
        await using (var tx = await AppAsync(t))
        {
            Assert.Null(await TryAsync(tx, InsertRewriteRecordSql, RewriteRecord(t, p3.Id, e3, author, G(m.Voided), G(m.P1b))));
        }

        // 書き直しの記録を取消したものを写す元にする：トリガーが拒む
        var (again, revision2) = await RewriteOkAsync(m.S.Physician, e3, p3.Id, m.Voided);
        var fin = await FinalizeAsync(m.S.Physician, again, p3.Id, e3, revision2);
        Assert.Equal(HttpStatusCode.OK, fin.StatusCode);
        await VoidOkAsync(m.S.Physician, again, p3.Id, e3, (string)(await JsonOf(fin))!["versionId"]!);
        await using (var tx = await AppAsync(t))
        {
            AssertGuardTrigger(await RaisesAsync(tx, InsertRewriteRecordSql, RewriteRecord(t, m.P1, m.P1Encounter, author, G(again), G(p3.Id))));
        }
    }

    // ---------- 同時に走ったとき（5.4 の勧告ロック。PR #441 のセキュリティの必須1） ----------

    /// <summary>相手の接続が、ロックを待って止まっていることを確かめる（待たずに通った・落ちたのではない）。</summary>
    private async Task WaitUntilBlockedAsync(Tx waiting)
    {
        var pid = waiting.Connection.ProcessID;
        for (var i = 0; i < 100; i++)
        {
            var state = await ScalarAdminAsync("SELECT wait_event_type FROM pg_stat_activity WHERE pid = @p", ("p", pid));
            if (state as string == "Lock") return;
            await Task.Delay(50, Ct);
        }

        throw new Xunit.Sdk.XunitException("相手の接続がロックを待っていない（勧告ロックを取っていない）");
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

    [Fact]
    [Trait("Req", "REQ-323-3")]
    [Trait("Hazard", "HZ-103")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ103_concurrent_voiding_then_version_insert_the_version_waits_and_is_refused()
    {
        var f = await OneFinalizedAsync();
        var author = f.S.PhysicianStaff.StaffId;
        await using var a = await AppAsync(f.S.Tenant.Id);
        await using var b = await AppAsync(f.S.Tenant.Id);

        await a.ExecAsync(InsertVoidingSql, Voiding(G(f.VersionId), author, author)); // 未コミット
        var version = b.ExecAsync(InsertNextVersionSql, NextVersion(G(f.VersionId), G(f.VersionId), 1, "理由", author));
        await WaitUntilBlockedAsync(b);
        await a.Transaction.CommitAsync(Ct);

        Assert.Equal(Guard, await SqlStateOfAsync(version));
    }

    [Fact]
    [Trait("Req", "REQ-323-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_concurrent_version_insert_then_voiding_the_voiding_waits_and_is_refused_as_not_latest()
    {
        var f = await OneFinalizedAsync();
        var author = f.S.PhysicianStaff.StaffId;
        await using var a = await AppAsync(f.S.Tenant.Id);
        await using var b = await AppAsync(f.S.Tenant.Id);

        await a.ExecAsync(InsertNextVersionSql, NextVersion(G(f.VersionId), G(f.VersionId), 1, "理由", author)); // 版2（未コミット）
        var voiding = b.ExecAsync(InsertVoidingSql, Voiding(G(f.VersionId), author, author)); // 医師が見ていたのは版1
        await WaitUntilBlockedAsync(b);
        await a.Transaction.CommitAsync(Ct);

        Assert.Equal(Guard, await SqlStateOfAsync(voiding));
    }

    [Theory]
    [Trait("Req", "REQ-323-3")]
    [Trait("Hazard", "HZ-103")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HZ103_concurrent_correction_draft_and_voiding_in_either_order_leave_only_one(bool draftFirst)
    {
        var f = await OneFinalizedAsync();
        var author = f.S.PhysicianStaff.StaffId;
        await using var a = await AppAsync(f.S.Tenant.Id);
        await using var b = await AppAsync(f.S.Tenant.Id);
        var draftSql = (InsertCorrectionDraftSql, CorrectionDraft(G(f.VersionId), 2, 1, null, author));
        var voidSql = (InsertVoidingSql, Voiding(G(f.VersionId), author, author));
        var (first, second) = draftFirst ? (draftSql, voidSql) : (voidSql, draftSql);

        await a.ExecAsync(first.Item1, first.Item2);
        var later = b.ExecAsync(second.Item1, second.Item2);
        await WaitUntilBlockedAsync(b);
        await a.Transaction.CommitAsync(Ct);

        Assert.Equal(Guard, await SqlStateOfAsync(later));
        await b.DisposeAsync();
        Assert.Equal(draftFirst ? 0L : 1L, await CountVoidingsAsync(f.S.Tenant));
        Assert.Equal(draftFirst ? 1L : 0L, await CountAdminAsync("SELECT count(*) FROM records.record_draft WHERE record_id = @r AND version_number = 2", ("r", G(f.RecordId))));
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_two_concurrent_rewrites_of_the_same_voiding_leave_only_one()
    {
        var m = await VoidedOnP1bAsync();
        var p3 = await RegisterOkAsync(m.S.Clerk, Person(3));
        var e3 = await CreateOkAsync(m.S.Clerk, CreateBody(p3.Id, m.S));
        var author = m.S.PhysicianStaff.StaffId;
        var t = m.S.Tenant.Id;
        await using var a = await AppAsync(t);
        await using var b = await AppAsync(t);

        // 1つ目の書き直し（記録の行と、生きている版1の下書き）を、接続 a で未コミットのまま足す。「生きている」は下書きか版で決まる（3.4.2）ので下書きも足す
        const string draftOfNewest =
            "INSERT INTO records.record_draft (tenant_id, record_id, version_number, attempt_number, patient_id, author, subjective, objective, assessment, plan, clinical_at, revision, last_drafted_at) " +
            "SELECT tenant_id, id, 1, 1, patient_id, author, '写した', '', '', '', now(), 1, now() FROM records.clinical_record WHERE rewrite_of_record_id = @src AND patient_id = @p";
        await a.ExecAsync(InsertRewriteRecordSql, RewriteRecord(t, m.P1, m.P1Encounter, author, G(m.Voided), G(m.P1b)));
        await a.ExecAsync(draftOfNewest, ("src", G(m.Voided)), ("p", G(m.P1)));
        var later = b.ExecAsync(InsertRewriteRecordSql, RewriteRecord(t, p3.Id, e3, author, G(m.Voided), G(m.P1b)));
        await WaitUntilBlockedAsync(b);
        await a.Transaction.CommitAsync(Ct);

        Assert.Equal(Guard, await SqlStateOfAsync(later));
        await b.DisposeAsync();
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM records.clinical_record WHERE rewrite_of_record_id = @r", ("r", G(m.Voided))));
    }

    // ---------- 権限と医療機関の分離（5.1） ----------

    [Fact]
    [Trait("Req", "REQ-320-3")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ320_3_the_new_tables_allow_only_select_and_insert_to_the_app_and_have_forced_row_security()
    {
        foreach (var table in new[] { "records.record_voiding", "records.record_draft_discard" })
        {
            foreach (var privilege in new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER" })
            {
                var has = (bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app_login', '{table}', '{privilege}')"))!;
                Assert.Equal(privilege is "SELECT" or "INSERT", has);
            }

            foreach (var privilege in new[] { "UPDATE", "REFERENCES" })
            {
                Assert.Equal(false, await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app_login', '{table}', '{privilege}')"));
            }

            Assert.Equal(true, await ScalarAdminAsync("SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = @t::regclass", ("t", table)));
            Assert.True(await CountAdminAsync("SELECT count(*) FROM pg_policy WHERE polrelid = @t::regclass", ("t", table)) >= 1);
        }

    }

    [Theory]
    [Trait("Req", "REQ-320-3")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("UPDATE records.record_voiding SET reason = '書き換え'")]
    [InlineData("DELETE FROM records.record_voiding")]
    [InlineData("TRUNCATE records.record_voiding")]
    [InlineData("UPDATE records.record_draft_discard SET reason = '書き換え'")]
    [InlineData("DELETE FROM records.record_draft_discard")]
    [InlineData("TRUNCATE records.record_draft_discard")]
    public async Task HZ103_REQ320_3_the_app_cannot_update_delete_or_truncate_voiding_or_discard_rows(string sql)
    {
        var f = await OneFinalizedAsync();
        var (n, revision) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        await DiscardOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, n, 1, revision, "架空の破棄の理由");
        await VoidOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, "架空の取消の理由");
        await using var tx = await AppAsync(f.S.Tenant.Id);

        Assert.Equal("42501", await TryAsync(tx, sql));
        Assert.Equal("架空の取消の理由", await ScalarAdminAsync("SELECT reason FROM records.record_voiding WHERE record_id = @r", ("r", G(f.RecordId))));
        Assert.Equal("架空の破棄の理由", await ScalarAdminAsync("SELECT reason FROM records.record_draft_discard WHERE record_id = @r", ("r", G(f.RecordId))));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task REQ703_voiding_and_discard_rows_of_another_tenant_are_invisible_and_cannot_be_written()
    {
        var a = await OneFinalizedAsync();
        var (n, revision) = await StartCorrectionOkAsync(a.S.Physician, a.RecordId, a.PatientId, a.EncounterId, a.VersionId);
        await DiscardOkAsync(a.S.Physician, a.RecordId, a.PatientId, a.EncounterId, n, 1, revision);
        await VoidOkAsync(a.S.Physician, a.RecordId, a.PatientId, a.EncounterId, a.VersionId);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        await using var tx = await AppAsync(b.Tenant.Id);
        Assert.Equal(0L, await tx.ScalarAsync("SELECT count(*) FROM records.record_voiding"));
        Assert.Equal(0L, await tx.ScalarAsync("SELECT count(*) FROM records.record_draft_discard"));
        var write = await TryAsync(tx,
            "INSERT INTO records.record_voiding (tenant_id, record_id, patient_id, author, voided_version_id, voided_version_number, reason, voided_by, void_request_id) " +
            "VALUES (@t, gen_random_uuid(), gen_random_uuid(), @a, gen_random_uuid(), 1, '理由', @a, gen_random_uuid())",
            ("t", a.S.Tenant.Id), ("a", a.S.PhysicianStaff.StaffId));
        Assert.True(write is "42501" or "23503", write); // 行単位のセキュリティ（WITH CHECK）か外部キー。どちらでも書けない
        Assert.Equal(1L, await CountVoidingsAsync(a.S.Tenant));
    }

    // ---------- 移行：既存の行が新しい制約を満たし、書き換わらない（5.1） ----------

    [Fact]
    [Trait("Req", "REQ-320-3")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_existing_version_1_rows_and_drafts_satisfy_the_new_constraints_with_default_values()
    {
        var f = await OneFinalizedAsync();

        Assert.Equal(1, Convert.ToInt32(await ScalarAdminAsync("SELECT attempt_number FROM records.record_draft WHERE record_id = @r", ("r", G(f.RecordId))), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Null(await ScalarAdminAsync("SELECT previous_attempt_number FROM records.record_draft WHERE record_id = @r", ("r", G(f.RecordId))));
        Assert.Null(await ScalarAdminAsync("SELECT base_version_id FROM records.record_draft WHERE record_id = @r", ("r", G(f.RecordId))));
        Assert.Null(await ScalarAdminAsync("SELECT create_request_id FROM records.record_draft WHERE record_id = @r", ("r", G(f.RecordId))));
        Assert.Null(await ScalarAdminAsync("SELECT supersedes_version_number FROM records.record_version WHERE id = @i", ("i", G(f.VersionId))));
        Assert.Null(await ScalarAdminAsync("SELECT rewrite_of_record_id FROM records.clinical_record WHERE id = @i", ("i", G(f.RecordId))));
        Assert.Equal(0L, await CountAdminAsync(
            "SELECT count(*) FROM pg_constraint c JOIN pg_namespace n ON n.oid = c.connamespace WHERE n.nspname = 'records' AND NOT c.convalidated"));
    }
}
