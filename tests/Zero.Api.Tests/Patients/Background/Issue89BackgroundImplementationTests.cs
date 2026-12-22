using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Patients.Background;

/// <summary>
/// アレルギー・既往歴・他院の処方薬（#89）の、実装の PR で足した試験（docs/specs/patient-background.md 10.2・10.3節のうち、受入テストの PR #404 に
/// なかったもの）：DB の守り（zero_app の UPDATE・DELETE、CHECK・外部キー・一意を、アプリを通さない INSERT で当てる）、
/// 日本時間 00:30 の日付、台帳と件の数の食い違い（管理用の接続で作る）、履歴の中身（生の本文で照らす）。
/// </summary>
public sealed class Issue89BackgroundImplementationTests : BackgroundTestBase
{
    private async Task<NpgsqlConnection> AdminAsync()
    {
        var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    private static async Task<int> ExecAsync(NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<string> SqlStateOfAsync(NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var tx = await connection.BeginTransactionAsync(Ct);
        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            await command.ExecuteNonQueryAsync(Ct);
            return "ok";
        }
        catch (PostgresException ex)
        {
            return ex.SqlState;
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    // ---------- 10.3：zero_app は追記だけ（HZ-404） ----------

    [Theory]
    [Trait("Req", "REQ-205-4")]
    [Trait("Hazard", "HZ-404")]
    [InlineData("UPDATE patients.background_entry SET section = 'allergy_food'")]
    [InlineData("DELETE FROM patients.background_entry")]
    [InlineData("UPDATE patients.allergy_entry_version SET cause = '書き換え'")]
    [InlineData("DELETE FROM patients.allergy_entry_version")]
    [InlineData("UPDATE patients.medical_history_entry_version SET condition_name = '書き換え'")]
    [InlineData("DELETE FROM patients.medical_history_entry_version")]
    [InlineData("UPDATE patients.outside_medication_entry_version SET drug_name = '書き換え'")]
    [InlineData("DELETE FROM patients.outside_medication_entry_version")]
    [InlineData("UPDATE patients.background_section_event SET event_kind = 'none_confirmed'")]
    [InlineData("DELETE FROM patients.background_section_event")]
    [InlineData("TRUNCATE patients.background_section_event")]
    public async Task REQ205_4_the_app_role_cannot_update_or_delete_background_rows(string sql)
    {
        await SetUpStaffAsync(); // アプリを起動する（移行は当て済み）
        await using var admin = await AdminAsync();
        await using var tx = await admin.BeginTransactionAsync(Ct);
        await using (var role = new NpgsqlCommand("SET LOCAL ROLE zero_app", admin, tx))
        {
            await role.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new NpgsqlCommand(sql, admin, tx);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    // ---------- 10.3：CHECK・外部キー・一意（4.5節の「prototype で確かめたこと」と、NULL になれる列） ----------

    private const string EventSql = """
        INSERT INTO patients.background_section_event (id, tenant_id, patient_id, section, state_version, event_kind, entry_id, prev_state_version, prev_event_kind, active_entries_before, active_entries_after, source, recorded_by)
        VALUES (gen_random_uuid(), @t, @p, @section, @v, @kind, @e, @pv, @pk, @before, @after, @source, gen_random_uuid())
        """;

    private static (string, object)[] Event(Guid tenant, Guid patient, string section, int v, string kind, Guid? entry, int? pv, string? pk, int? before, int after, string? source) =>
    [
        ("t", tenant), ("p", patient), ("section", section), ("v", v), ("kind", kind), ("e", (object?)entry ?? DBNull.Value), ("pv", (object?)pv ?? DBNull.Value),
        ("pk", (object?)pk ?? DBNull.Value), ("before", (object?)before ?? DBNull.Value), ("after", after), ("source", (object?)source ?? DBNull.Value),
    ];

    [Fact]
    [Trait("Req", "REQ-205-2")]
    [Trait("Req2", "REQ-206-7")]
    [Trait("Hazard", "HZ-403")]
    public async Task REQ205_2_the_ledger_rejects_inconsistent_rows_without_the_app()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = Guid.Parse(await NewPatientAsync(s.Clerk, 1));
        var b = Guid.Parse(await NewPatientAsync(s.Clerk, 2));
        var t = tenant.Id;
        var entryB = await CreateOkAsync(s.Doctor, b.ToString(), K.Outside); // 別の患者の件
        await using var admin = await AdminAsync();
        const string outside = "outside_medication";

        // 最初の行が「なしの変わりない」
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, EventSql, Event(t, a, outside, 1, "none_reconfirmed", null, null, null, null, 0, null)));
        // アレルギーの区分の「なしの変わりない」
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, EventSql, Event(t, a, "allergy_drug", 1, "none_reconfirmed", null, null, null, null, 0, null)));
        // 出どころのない「なし」（NULL の列で CHECK を素通りしない）
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, EventSql, Event(t, a, outside, 1, "none_confirmed", null, null, null, null, 0, null)));
        // 件を指さない entry_created
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, EventSql, Event(t, a, outside, 1, "entry_created", null, null, null, null, 1, null)));
        // 正しい行は通る（試験の組み立ての誤りで全部落ちていないことの確かめ）
        Assert.Equal("ok", await SqlStateOfAsync(admin, EventSql, Event(t, a, outside, 1, "none_confirmed", null, null, null, null, 0, "self_report")));

        // 件数1の後の「なし」：前の件数を0と偽ると外部キー、正直に1と書くと CHECK。同じ状態の版の2行目は一意。
        var entryA = await CreateOkAsync(s.Doctor, a.ToString(), K.Outside);
        // 別の患者の件を指す出来事（外部キー）。件Bの entry_created は患者Bの台帳にあり、同じ件の2回目の entry_created は部分一意索引が先に止めるので、
        // 件Bにまだない服用終了で当てる。
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await SqlStateOfAsync(admin, EventSql, Event(t, a, outside, 2, "entry_discontinued", Guid.Parse(entryB.EntryId), 1, "entry_created", 1, 0, null)));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await SqlStateOfAsync(admin, EventSql, Event(t, a, outside, 2, "none_confirmed", null, 1, "entry_created", 0, 0, "self_report")));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, EventSql, Event(t, a, outside, 2, "none_confirmed", null, 1, "entry_created", 1, 0, "self_report")));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, EventSql, Event(t, a, outside, 2, "none_reconfirmed", null, 1, "entry_created", 1, 0, null)));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, await SqlStateOfAsync(admin, EventSql, Event(t, a, outside, 1, "entry_created", Guid.Parse(entryA.EntryId), null, null, null, 1, null)));
        // 前の版を NULL にした2番目の行（NULL の列で CHECK を素通りしない）
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, EventSql, Event(t, a, outside, 2, "entry_retracted", Guid.Parse(entryA.EntryId), null, null, null, 0, null)));
    }

    [Fact]
    [Trait("Req", "REQ-205-2")]
    [Trait("Req2", "REQ-206-7")]
    [Trait("Hazard", "HZ-403")]
    public async Task REQ205_2_the_ledger_records_each_entry_event_only_once_without_the_app()
    {
        // 4.5節の部分一意索引3つ（同じ件の作成・取り消し・服用終了は台帳に一度だけ）。版・件数・外部キーはすべて満たした行で当て、
        // 一意違反（23505）が状態の版の一意ではなく、この索引から出ていることを制約の名前で確かめる。
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var p = Guid.Parse(pid);
        var t = tenant.Id;
        const string outside = "outside_medication";
        var x = await CreateOkAsync(s.Doctor, pid, K.Outside, "架空薬X"); // 版1：entry_created（件数1）
        var y = await CreateOkAsync(s.Doctor, pid, K.Outside, "架空薬Y"); // 版2：entry_created（件数2）
        var ex = Guid.Parse(x.EntryId);
        var ey = Guid.Parse(y.EntryId);
        await using var admin = await AdminAsync();

        // 同じ件の2回目の entry_created
        Assert.Equal("ux_background_section_event_entry_created", await UniqueIndexOfAsync(admin, Event(t, p, outside, 3, "entry_created", ex, 2, "entry_created", 2, 3, null)));
        Assert.Equal("ok", await SqlStateOfAsync(admin, EventSql, Event(t, p, outside, 3, "entry_retracted", ex, 2, "entry_created", 2, 1, null)));

        Assert.True((await RetractAsync(s.Doctor, pid, K.Outside, x.EntryId, x.VersionId)).IsSuccessStatusCode); // 版3：entry_retracted（件数1）
        // 同じ件の2回目の取り消し（entry_retracted・discontinued_entry_retracted は同じ索引）
        Assert.Equal("ux_background_section_event_entry_retracted", await UniqueIndexOfAsync(admin, Event(t, p, outside, 4, "entry_retracted", ex, 3, "entry_retracted", 1, 0, null)));
        Assert.Equal("ux_background_section_event_entry_retracted", await UniqueIndexOfAsync(admin, Event(t, p, outside, 4, "discontinued_entry_retracted", ex, 3, "entry_retracted", 1, 1, null)));
        Assert.Equal("ok", await SqlStateOfAsync(admin, EventSql, Event(t, p, outside, 4, "entry_retracted", ey, 3, "entry_retracted", 1, 0, null)));

        Assert.True((await DiscontinueAsync(s.Doctor, pid, y.EntryId, y.VersionId)).IsSuccessStatusCode); // 版4：entry_discontinued（件数0）
        var z = await CreateOkAsync(s.Doctor, pid, K.Outside, "架空薬W"); // 版5：entry_created（件数1）
        // 同じ件の2回目の服用終了
        Assert.Equal("ux_background_section_event_entry_discontinued", await UniqueIndexOfAsync(admin, Event(t, p, outside, 6, "entry_discontinued", ey, 5, "entry_created", 1, 0, null)));
        Assert.Equal("ok", await SqlStateOfAsync(admin, EventSql, Event(t, p, outside, 6, "entry_discontinued", Guid.Parse(z.EntryId), 5, "entry_created", 1, 0, null)));
    }

    private static async Task<string> UniqueIndexOfAsync(NpgsqlConnection connection, (string, object)[] parameters)
    {
        await using var tx = await connection.BeginTransactionAsync(Ct);
        try
        {
            await using var command = new NpgsqlCommand(EventSql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            await command.ExecuteNonQueryAsync(Ct);
            return "ok";
        }
        catch (PostgresException ex)
        {
            Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
            return ex.ConstraintName ?? "";
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    private const string OutsideVersionSql = """
        INSERT INTO patients.outside_medication_entry_version (id, tenant_id, patient_id, entry_id, section, version, change_kind, status, prev_version, prev_status, drug_name, prescriber_kind, source, retraction_reason, recorded_by)
        VALUES (gen_random_uuid(), @t, @p, @e, 'outside_medication', @v, @kind, @status, @pv, @ps, '架空薬Z', 'otc_supplement', 'self_report', @reason, gen_random_uuid())
        """;

    private static (string, object)[] Version(Guid tenant, Guid patient, Guid entry, int v, string kind, string status, int? pv, string? ps, string? reason = null) =>
    [
        ("t", tenant), ("p", patient), ("e", entry), ("v", v), ("kind", kind), ("status", status), ("pv", (object?)pv ?? DBNull.Value), ("ps", (object?)ps ?? DBNull.Value), ("reason", (object?)reason ?? DBNull.Value),
    ];

    [Fact]
    [Trait("Req", "REQ-206-6")]
    [Trait("Req2", "REQ-206-7")]
    [Trait("Hazard", "HZ-406")]
    public async Task REQ206_6_entry_versions_reject_forbidden_transitions_without_the_app()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var t = tenant.Id;
        var p = Guid.Parse(pid);
        var e = await CreateOkAsync(s.Doctor, pid, K.Outside);
        var entry = Guid.Parse(e.EntryId);
        var d = await DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId); // 版2：服用終了
        Assert.True(d.IsSuccessStatusCode);
        await using var admin = await AdminAsync();

        // 服用終了の件への「変わりない」・服用中への訂正
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, OutsideVersionSql, Version(t, p, entry, 3, "reconfirmed", "active", 2, "discontinued")));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, OutsideVersionSql, Version(t, p, entry, 3, "corrected", "active", 2, "discontinued")));
        // 前の版の状態を偽る（版2は服用終了なのに服用中と書く）：外部キー
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await SqlStateOfAsync(admin, OutsideVersionSql, Version(t, p, entry, 3, "reconfirmed", "active", 2, "active")));
        // 前の版の状態を NULL にした3番目の版（NULL で CHECK を素通りしない）
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, OutsideVersionSql, Version(t, p, entry, 3, "retracted", "retracted", 2, null, "誤り")));
        // 版1が服用終了の新しい件
        var other = await CreateOkAsync(s.Doctor, pid, K.Outside, "架空薬Y");
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, OutsideVersionSql, Version(t, p, Guid.NewGuid(), 1, "created", "discontinued", null, null)));
        // 取り消した件の後の版
        Assert.True((await RetractAsync(s.Doctor, pid, K.Outside, other.EntryId, other.VersionId, "誤り")).IsSuccessStatusCode);
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, OutsideVersionSql, Version(t, p, Guid.Parse(other.EntryId), 3, "corrected", "active", 2, "retracted")));
        // 正しい行は通る（服用終了の件の訂正）
        Assert.Equal("ok", await SqlStateOfAsync(admin, OutsideVersionSql, Version(t, p, entry, 3, "corrected", "discontinued", 2, "discontinued")));
    }

    // ---------- 10.2：台帳と件の数の食い違い（管理用の接続で作る） ----------

    private async Task BreakAsAdminAsync(TestTenant tenant, string patientId)
    {
        await using var admin = await AdminAsync();
        // 台帳の先頭の件数と、件の版の表から数えた有効な件の数を食い違わせる（取り消しの版を、台帳に書かずに足す）。
        var removed = await ExecAsync(admin, """
            INSERT INTO patients.allergy_entry_version (id, tenant_id, patient_id, entry_id, section, version, change_kind, status, prev_version, prev_status, cause, retraction_reason, recorded_by)
            SELECT gen_random_uuid(), v.tenant_id, v.patient_id, v.entry_id, v.section, 2, 'retracted', 'retracted', 1, 'active', v.cause, '試験の食い違い', v.recorded_by
            FROM patients.allergy_entry_version v WHERE v.tenant_id = @t AND v.patient_id = @p AND v.version = 1
            """, ("t", tenant.Id), ("p", Guid.Parse(patientId)));
        Assert.True(removed > 0);
    }

    [Fact]
    [Trait("Req", "REQ-205-10")]
    [Trait("Hazard", "HZ-401")]
    public async Task REQ205_10_ledger_and_entries_disagreeing_gives_500_without_content()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await CreateOkAsync(s.Doctor, pid, K.Drug);
        await BreakAsAdminAsync(tenant, pid);

        var r = await s.Doctor.GetAsync($"{Api}/{pid}/allergies");
        Assert.Equal(HttpStatusCode.InternalServerError, r.StatusCode);
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("unconfirmed", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-205-7")]
    [Trait("Req2", "REQ-205-10")]
    public async Task REQ205_7_partner_inconsistency_marks_only_that_partner_unreadable()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = await NewPatientAsync(s.Clerk, 1);
        var b = await NewPatientAsync(s.Clerk, 2);
        var c = await NewPatientAsync(s.Clerk, 3);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(s.Clerk, a, b, "試験用の印")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(s.Clerk, a, c, "試験用の印2")).StatusCode);
        await CreateOkAsync(s.Doctor, a, K.Drug, "架空薬自分");
        await CreateOkAsync(s.Doctor, b, K.Drug);
        await CreateOkAsync(s.Doctor, c, K.Drug, "架空薬C相手");
        await BreakAsAdminAsync(tenant, b);

        var json = await ReadAllergiesAsync(s.Doctor, a);
        var links = json["linkedPatients"]!.AsArray();
        Assert.Equal("unreadable", (string)links.Single(l => (string)l!["patientId"]! == b)!["allergyInVisibleScope"]!);
        Assert.Equal("present", (string)links.Single(l => (string)l!["patientId"]! == c)!["allergyInVisibleScope"]!);
        Assert.Equal("present", (string)json["summary"]!["overall"]!);
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.linked_allergy_checked", b)); // 読めなくても、相手の行を読んだので残す
    }

    // ---------- 10.2：履歴に前の内容と理由が残る（生の本文で照らす） ----------

    [Fact]
    [Trait("Req", "REQ-205-4")]
    [Trait("Req2", "REQ-206-3")]
    public async Task REQ205_4_history_keeps_previous_content_and_retraction_reason_in_the_raw_body()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Nurse, pid, K.Drug, "架空薬旧");
        var c = await CorrectEntryAsync(s.Doctor, pid, K.Drug, e.EntryId, e.VersionId, "架空薬新");
        var v2 = (string)(await JsonOf(c))!["versionId"]!;
        Assert.True((await RetractAsync(s.Doctor, pid, K.Drug, e.EntryId, v2, "誤って記録した")).IsSuccessStatusCode);
        var h = await CreateOkAsync(s.Doctor, pid, K.History, "架空病旧");
        Assert.True((await CorrectEntryAsync(s.Doctor, pid, K.History, h.EntryId, h.VersionId, "架空病新")).IsSuccessStatusCode);

        var allergies = await (await s.Doctor.GetAsync($"{Api}/{pid}/allergies?include=history")).Content.ReadAsStringAsync(Ct);
        Assert.Contains("架空薬旧", allergies, StringComparison.Ordinal);
        Assert.Contains("架空薬新", allergies, StringComparison.Ordinal);
        Assert.Contains("誤って記録した", allergies, StringComparison.Ordinal);
        var medical = await (await s.Doctor.GetAsync($"{Api}/{pid}/medical-background?include=history")).Content.ReadAsStringAsync(Ct);
        Assert.Contains("架空病旧", medical, StringComparison.Ordinal);
        Assert.Contains("架空病新", medical, StringComparison.Ordinal);
    }

    // ---------- 10.2：日本時間 00:30 の日付（HZ-406） ----------

    [Fact]
    [Trait("Req", "REQ-205-2")]
    [Trait("Req2", "REQ-206-7")]
    [Trait("Hazard", "HZ-406")]
    public async Task REQ206_7_checked_confirmed_and_discontinued_dates_are_facility_local_near_midnight()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await NoneOkAsync(s.Doctor, pid, K.Drug);
        var h = await CreateOkAsync(s.Doctor, pid, K.History);
        Assert.True((await ReconfirmAsync(s.Doctor, pid, h.EntryId, h.VersionId)).IsSuccessStatusCode);
        var o = await CreateOkAsync(s.Doctor, pid, K.Outside);
        Assert.True((await DiscontinueAsync(s.Doctor, pid, o.EntryId, o.VersionId)).IsSuccessStatusCode);

        // 記録の時刻を、日本時間 2026-12-07 00:30（UTC の前の日 15:30）に置く（DB の now() は試験の時計で動かないため、管理用の接続で置く）。
        var at = new DateTimeOffset(2026, 12, 6, 15, 30, 0, TimeSpan.Zero);
        await using (var admin = await AdminAsync())
        {
            foreach (var table in new[] { "background_section_event", "medical_history_entry_version", "outside_medication_entry_version" })
            {
                await ExecAsync(admin, $"UPDATE patients.{table} SET recorded_at = @at WHERE tenant_id = @t AND patient_id = @p", ("at", at), ("t", tenant.Id), ("p", Guid.Parse(pid)));
            }
        }

        var drug = await SectionOfAsync(s.Doctor, pid, K.Drug);
        Assert.Equal("2026-12-07", (string)drug["noneConfirmation"]!["confirmedOn"]!);
        var medical = await ReadMedicalAsync(s.Doctor, pid);
        Assert.Equal("2026-12-07", (string)medical["medicalHistory"]!["entries"]![0]!["lastCheckedOn"]!);
        Assert.Equal("2026-12-07", (string)medical["outsideMedications"]!["discontinuedEntries"]![0]!["discontinuedOn"]!);
    }

    // ---------- 10.1：入力の検査（上限＋1、理由の改行、コードの欄） ----------

    [Fact]
    [Trait("Req", "REQ-205-3")]
    [Trait("Req2", "REQ-206-1")]
    public async Task REQ205_3_length_limits_newline_in_reason_and_code_fields()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var tooLong = Content(K.Drug, new string('薬', 201), pid);
        tooLong["requestId"] = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Doctor.PostAsync(CreatePath(pid, K.Drug), tooLong)).StatusCode);
        var atLimit = Content(K.Drug, new string('薬', 200), pid);
        atLimit["requestId"] = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.Created, (await s.Doctor.PostAsync(CreatePath(pid, K.Drug), atLimit)).StatusCode);

        var withCode = Content(K.History, "架空病A", pid);
        withCode["code"] = "X1";
        withCode["requestId"] = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Doctor.PostAsync(CreatePath(pid, K.History), withCode)).StatusCode);

        var e = await CreateOkAsync(s.Doctor, pid, K.Other);
        Assert.Equal(HttpStatusCode.BadRequest, (await RetractAsync(s.Doctor, pid, K.Other, e.EntryId, e.VersionId, new string('理', 501))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(s.Doctor, pid, K.Other, e.EntryId, e.VersionId, "1行目\n2行目")).StatusCode);
        Assert.Equal(3, await CountRowsAsync("patients.allergy_entry_version", tenant)); // 200文字の件の版1と、その他の件の版1・版2
    }

    // ---------- 6節：書き込みの応答の形（画面が読む項目の名前） ----------

    [Fact]
    [Trait("Req", "REQ-205-8")]
    public async Task REQ205_8_write_responses_name_the_recording_staff_in_camel_case()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var created = await CreateAsync(s.Nurse, pid, K.Drug);
        var text = await created.Content.ReadAsStringAsync(Ct);
        var json = System.Text.Json.Nodes.JsonNode.Parse(text)!;
        Assert.Equal("架空 看護一", (string)json["recordedBy"]!["displayName"]!);
        Assert.NotNull(json["recordedBy"]!["staffId"]);
        Assert.DoesNotContain("\"StaffId\"", text, StringComparison.Ordinal);

        var retracted = await RetractAsync(s.Doctor, pid, K.Drug, (string)json["entryId"]!, (string)json["versionId"]!, "誤り");
        var r = (await JsonOf(retracted))!;
        Assert.Equal("架空 医師一", (string)r["recordedBy"]!["displayName"]!);
        Assert.NotNull(r["stateEventId"]);
    }
}
