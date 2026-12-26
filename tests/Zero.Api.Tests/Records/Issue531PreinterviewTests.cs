using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 予診：測定値と聞き取りの記録（#531、M3-02、リスクA。REQ-106 の1〜7、REQ-105 の2、REQ-302、REQ-204 の4、REQ-701）の試験。
/// 設計は docs/specs/preinterview.md、ADR-0043。名前の PI-xx は設計メモ 11.1 の番号。実装と同じPRで開発担当が書いた（先行する受入テストのPRはない）。
/// 出てくる患者・職員・値はすべて架空。
/// </summary>
public sealed partial class Issue531PreinterviewTests : RecordsTestBase
{
    private const string Items = "/api/measurement-items";
    private const string Admin = "/api/admin/measurement-items";
    private const string Pre = "/api/preinterviews";

    /// <summary>読みの応答に出てはならない欄（範囲の写し・確かめの印・計算値。REQ-106 の6・7、設計メモ 3.3・10節）。</summary>
    private static readonly string[] ForbiddenFields = ["rangeLow", "rangeHigh", "outOfRangeConfirmed", "out_of_range_confirmed", "confirmOutOfRange", "bmi", "BMI", "flag", "abnormal"];

    private static readonly string[] HeightWeight = ["body_height", "body_weight"];

    private sealed record World(Setup S, Browser Nurse, TestStaff NurseStaff, Browser AdminBrowser, string PatientId, string EncounterId, DateTimeOffset AcceptedAt, Dictionary<string, string> Item);

    /// <summary>受付1件・看護師・管理者と、7つの標準の項目（管理者の API で入れる）を用意する。</summary>
    private async Task<World> WorldAsync(int person = 1)
    {
        var s = await SetUpReceptionAsync();
        var (nurse, nurseStaff) = await LoginStaffAsync(s.Tenant, "test-user-21", "架空 看護一", Role.Nurse);
        var (admin, _) = await LoginStaffAsync(s.Tenant, "test-user-91", "架空 管理一", Role.Admin);
        var standard = await admin.PostAsync($"{Admin}/standard", new JsonObject());
        Assert.Equal(HttpStatusCode.OK, standard.StatusCode);
        var items = (await JsonOf(standard))!["items"]!.AsArray().ToDictionary(i => (string)i!["standardKind"]!, i => (string)i!["itemId"]!);
        var patient = await RegisterOkAsync(s.Clerk, Person(person));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var accepted = (await GetEncounterAsync(s.Clerk, encounterId))["acceptedAt"]!.GetValue<DateTimeOffset>();
        return new World(s, nurse, nurseStaff, admin, patient.Id, encounterId, accepted, items);
    }

    private static JsonObject M(string itemId, string unit, JsonNode value, bool confirm = false) =>
        new() { ["itemId"] = itemId, ["unit"] = unit, ["value"] = value, ["confirmOutOfRange"] = confirm };

    private static JsonObject Body(string patientId, DateTimeOffset measuredAt, string? interview, params JsonObject[] measurements)
    {
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["measuredAt"] = measuredAt.ToString("O", CultureInfo.InvariantCulture),
            ["measurements"] = new JsonArray([.. measurements]),
        };
        if (interview is not null)
        {
            body["interview"] = interview;
        }

        return body;
    }

    /// <summary>CASE-01 の場面3の値（血圧 138/82、脈拍 72、体重 58.4、聞き取り）。</summary>
    private static JsonObject Case01Body(World w, DateTimeOffset? at = null) =>
        Body(w.PatientId, at ?? w.AcceptedAt, "低血糖の症状はなし。食事は間食が増えた",
            M(w.Item["systolic_bp"], "mm[Hg]", 138), M(w.Item["diastolic_bp"], "mm[Hg]", 82), M(w.Item["pulse_rate"], "/min", 72),
            M(w.Item["body_weight"], "kg", JsonNode.Parse("58.4")!));

    private static Task<HttpResponseMessage> RecordAsync(Browser b, string encounterId, JsonObject body) => b.PostAsync($"{Enc}/{encounterId}/preinterviews", body);

    private static async Task<JsonNode> RecordOkAsync(Browser b, string encounterId, JsonObject body)
    {
        var response = await RecordAsync(b, encounterId, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonOf(response))!;
    }

    private static async Task<(HttpResponseMessage Response, string Raw)> ListAsync(Browser b, string encounterId, string patientId)
    {
        var response = await b.GetAsync($"{Enc}/{encounterId}/preinterviews?patientId={patientId}");
        return (response, await response.Content.ReadAsStringAsync(Ct));
    }

    private Task<long> CountAsync(string sql) => ScalarLongAsync(sql);

    private async Task<long> ScalarLongAsync(string sql) => Convert.ToInt64(await ScalarAdminAsync(sql), CultureInfo.InvariantCulture);

    private static JsonObject CorrectBody(World w, string preinterviewId, int expected, string? reason, JsonObject content)
    {
        var body = (JsonObject)content.DeepClone();
        body["encounterId"] = w.EncounterId;
        body["expectedVersionNumber"] = expected;
        if (reason is not null)
        {
            body["reason"] = reason;
        }

        _ = preinterviewId;
        return body;
    }

    private static JsonObject VoidBody(World w, int expected, string reason, Guid? requestId = null) => new()
    {
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
        ["patientId"] = w.PatientId,
        ["encounterId"] = w.EncounterId,
        ["expectedVersionNumber"] = expected,
        ["reason"] = reason,
    };

    // ---- PI-01・PI-07：記録と「予診済み」 ----

    [Fact]
    [Trait("Req", "REQ-106")]
    [Trait("Req", "REQ-105")]
    public async Task PI01_PI07_nurse_records_preinterview_with_measured_and_recorded_times_and_encounter_becomes_pre_examined()
    {
        var w = await WorldAsync();
        var measuredAt = w.AcceptedAt;
        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w, measuredAt));
        Assert.Equal("pre_examined", (string)created["encounterStatus"]!);
        Assert.Equal("pre_examined", await StatusOfAsync(w.S.Clerk, w.EncounterId));

        var (response, raw) = await ListAsync(w.Nurse, w.EncounterId, w.PatientId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = JsonNode.Parse(raw)!["preinterviews"]!.AsArray().Single()!;
        Assert.Equal(measuredAt, row["measuredAt"]!.GetValue<DateTimeOffset>());
        Assert.NotEqual(row["measuredAt"]!.GetValue<DateTimeOffset>(), row["recordedAt"]!.GetValue<DateTimeOffset>()); // 測った日時と記録した日時は別
        Assert.Equal(w.NurseStaff.StaffId.ToString(), (string)row["recordedBy"]!["staffId"]!);
        Assert.Equal("nurse", (string)row["profession"]!);
        Assert.Contains("低血糖の症状はなし。食事は間食が増えた", raw, StringComparison.Ordinal);
        var values = row["measurements"]!.AsArray().ToDictionary(m => (string)m!["standardKind"]!, m => ((string)m!["value"]!, (string)m!["unit"]!));
        Assert.Equal(("138", "mm[Hg]"), values["systolic_bp"]);
        Assert.Equal(("82", "mm[Hg]"), values["diastolic_bp"]);
        Assert.Equal(("72", "/min"), values["pulse_rate"]);
        Assert.Equal(("58.4", "kg"), values["body_weight"]);

        // 遷移の行（cause = preinterview_recorded、source_id = 版1）と監査が残る。
        var source = await ScalarAdminAsync("SELECT source_id FROM reception.encounter_status_change WHERE encounter_id = @e AND cause = 'preinterview_recorded'", ("e", Guid.Parse(w.EncounterId)));
        Assert.Equal(Guid.Parse((string)created["versionId"]!), (Guid)source!);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE action = 'preinterview.recorded'"));
    }

    [Fact]
    [Trait("Req", "REQ-105")]
    public async Task PI07_second_preinterview_and_later_states_do_not_change_status_and_cancelled_encounter_is_409()
    {
        var w = await WorldAsync();
        await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w));
        var second = await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, null, M(w.Item["systolic_bp"], "mm[Hg]", 130)));
        Assert.Equal("pre_examined", (string)second["encounterStatus"]!);
        Assert.Equal(1, await CountAsync($"SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = '{w.EncounterId}' AND cause = 'preinterview_recorded'"));

        // 診察中の受付では状態を変えない。
        var patient2 = await RegisterOkAsync(w.S.Clerk, Person(3));
        var e2 = await CreateOkAsync(w.S.Clerk, CreateBody(patient2.Id, w.S));
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(w.S.Physician, e2, patient2.Id)).StatusCode);
        var at2 = (await GetEncounterAsync(w.S.Clerk, e2))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var inExam = await RecordOkAsync(w.Nurse, e2, Body(patient2.Id, at2, "架空の聞き取り"));
        Assert.Equal("in_examination", (string)inExam["encounterStatus"]!);

        // 取消の受付は 409。
        var patient3 = await RegisterOkAsync(w.S.Clerk, Person(4));
        var e3 = await CreateOkAsync(w.S.Clerk, CreateBody(patient3.Id, w.S));
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(w.S.Clerk, e3, patient3.Id, "架空の取消")).StatusCode);
        var at3 = (await GetEncounterAsync(w.S.Clerk, e3))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var cancelled = await RecordAsync(w.Nurse, e3, Body(patient3.Id, at3, "架空"));
        Assert.Equal(HttpStatusCode.Conflict, cancelled.StatusCode);
        Assert.EndsWith("encounter-cancelled", await ProblemTypeAsync(cancelled), StringComparison.Ordinal);
    }

    // ---- PI-08：予診済みから診察の開始・記録の確定・受付の取消 ----

    [Fact]
    [Trait("Req", "REQ-105")]
    public async Task PI08_start_examination_and_finalize_record_proceed_from_pre_examined()
    {
        var w = await WorldAsync();
        await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w));
        var started = await StartAsync(w.S.Physician, w.EncounterId, w.PatientId);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Equal("in_examination", (string)(await JsonOf(started))!["status"]!);

        // 予診済みから直に記録の確定（診察の開始なし）でも診察終了に進む。
        var p2 = await RegisterOkAsync(w.S.Clerk, Person(3));
        var e2 = await CreateOkAsync(w.S.Clerk, CreateBody(p2.Id, w.S));
        var at2 = (await GetEncounterAsync(w.S.Clerk, e2))["acceptedAt"]!.GetValue<DateTimeOffset>();
        await RecordOkAsync(w.Nurse, e2, Body(p2.Id, at2, "架空の聞き取り"));
        var (recordId, revision) = await CreateDraftOkAsync(w.S.Physician, e2, p2.Id);
        revision = await SaveOkAsync(w.S.Physician, recordId, p2.Id, e2, revision, s: "架空の主訴");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(w.S.Physician, recordId, p2.Id, e2, revision)).StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(w.S.Clerk, e2));
    }

    // ---- PI-10：予診のある受付の取消 ----

    [Fact]
    [Trait("Req", "REQ-106")]
    public async Task PI10_encounter_with_live_preinterview_cannot_be_cancelled_until_preinterview_is_voided_and_status_stays_pre_examined()
    {
        var w = await WorldAsync();
        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w));
        var refused = await CancelAsync(w.S.Clerk, w.EncounterId, w.PatientId, "架空の取消");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var body = (await JsonOf(refused))!;
        Assert.EndsWith("encounter-has-records", (string)body["type"]!, StringComparison.Ordinal);
        Assert.Equal(["preinterview"], body["remainingRecordKinds"]!.AsArray().Select(k => (string)k!).ToArray());

        var voided = await w.Nurse.PostAsync($"{Pre}/{created["preinterviewId"]}/void", VoidBody(w, 1, "別の患者の受付に記録した"));
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        Assert.Equal("pre_examined", await StatusOfAsync(w.S.Clerk, w.EncounterId)); // 取消しても状態は戻さない
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(w.S.Clerk, w.EncounterId, w.PatientId, "架空の取消")).StatusCode);
        Assert.Equal("cancelled", await StatusOfAsync(w.S.Clerk, w.EncounterId));
    }

    /// <summary>
    /// 「記録はすべて取消」の印は医師の記録だけで決め、生きている予診を数えない（設計メモ 6.7）。取消を止める理由には予診が残る。
    /// 実装の後に、#531 の残りとしてテスト担当が足した。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-106")]
    [Trait("Req", "REQ-103-5")]
    public async Task PI10_when_every_physician_record_is_voided_the_all_voided_mark_shows_despite_a_live_preinterview_and_only_the_preinterview_blocks_the_cancel()
    {
        var w = await WorldAsync();
        var preinterview = await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w));
        var (recordId, revision) = await CreateDraftOkAsync(w.S.Physician, w.EncounterId, w.PatientId);
        revision = await SaveOkAsync(w.S.Physician, recordId, w.PatientId, w.EncounterId, revision, s: "架空の主訴");
        var finalized = await FinalizeAsync(w.S.Physician, recordId, w.PatientId, w.EncounterId, revision);
        Assert.Equal(HttpStatusCode.OK, finalized.StatusCode);
        var versionId = (string)(await JsonOf(finalized))!["versionId"]!;
        Assert.False(await AllVoidedMarkAsync(w)); // 医師の記録が生きている間は出ない

        var voided = await w.S.Physician.PostAsync($"{Rec}/{recordId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = w.PatientId,
            ["encounterId"] = w.EncounterId,
            ["versionId"] = versionId,
            ["reason"] = "架空の理由：別の患者の受付に書いた",
        });
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        Assert.True((await JsonOf(voided))!["encounterRecordsAllVoided"]!.GetValue<bool>()); // 記録の取消の応答

        // 予診は生きたまま、受付一覧に印が出る。
        var (_, raw) = await ListAsync(w.Nurse, w.EncounterId, w.PatientId);
        Assert.Null(JsonNode.Parse(raw)!["preinterviews"]!.AsArray().Single()!["voiding"]);
        Assert.Equal("examination_finished", await StatusOfAsync(w.S.Clerk, w.EncounterId));
        Assert.True(await AllVoidedMarkAsync(w));

        // 受付の取消は、残っている予診だけを理由に断る。
        var refused = await CancelAsync(w.S.Clerk, w.EncounterId, w.PatientId, "架空の取消");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var body = (await JsonOf(refused))!;
        Assert.EndsWith("encounter-has-records", (string)body["type"]!, StringComparison.Ordinal);
        Assert.Equal(["preinterview"], body["remainingRecordKinds"]!.AsArray().Select(k => (string)k!).ToArray());
        Assert.Equal("examination_finished", await StatusOfAsync(w.S.Clerk, w.EncounterId));

        // 予診も取消すと、印は出たままで、取り消せる。
        Assert.Equal(HttpStatusCode.OK, (await w.Nurse.PostAsync($"{Pre}/{preinterview["preinterviewId"]}/void", VoidBody(w, 1, "別の患者の受付に記録した"))).StatusCode);
        Assert.True(await AllVoidedMarkAsync(w));
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(w.S.Clerk, w.EncounterId, w.PatientId, "架空の取消")).StatusCode);
    }

    /// <summary>受付一覧の行の「記録はすべて取消」の印（recordsAllVoided）。</summary>
    private static async Task<bool> AllVoidedMarkAsync(World w) => RowOf(await ListAsync(w.S.Clerk), w.EncounterId)!["recordsAllVoided"]!.GetValue<bool>();

    // ---- PI-02・PI-03：単位と値の確かめ（a） ----

    [Fact]
    [Trait("Req", "REQ-106")]
    public async Task PI02_PI03_unit_mismatch_and_invalid_values_are_400_and_nothing_is_written()
    {
        var w = await WorldAsync();
        async Task Expect400(JsonObject body, string type)
        {
            var response = await RecordAsync(w.Nurse, w.EncounterId, body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.EndsWith(type, await ProblemTypeAsync(response), StringComparison.Ordinal);
        }

        var at = w.AcceptedAt;
        var weight = w.Item["body_weight"];
        await Expect400(Body(w.PatientId, at, null, M(weight, "cm", JsonNode.Parse("58.4")!)), "measurement-unit-mismatch");
        await Expect400(Body(w.PatientId, at, null, M(weight, "kg", -1)), "measurement-value-invalid");
        await Expect400(Body(w.PatientId, at, null, M(weight, "kg", "58.4")), "measurement-value-invalid"); // 文字
        await Expect400(Body(w.PatientId, at, null, M(weight, "kg", JsonNode.Parse("5.84e1")!)), "measurement-value-invalid"); // 指数表記
        await Expect400(Body(w.PatientId, at, null, M(weight, "kg", JsonNode.Parse("58.40")!)), "measurement-value-invalid"); // 桁1に終わりの0
        await Expect400(Body(w.PatientId, at, null, M(weight, "kg", JsonNode.Parse("1234567")!)), "measurement-value-invalid"); // 整数部7桁
        await Expect400(Body(w.PatientId, at, null, M(w.Item["pulse_rate"], "/min", JsonNode.Parse("72.5")!)), "measurement-value-invalid"); // 桁0
        await Expect400(Body(w.PatientId, at, null, M(weight, "kg", 58), M(weight, "kg", 59)), "measurement-item-duplicated");
        await Expect400(Body(w.PatientId, at, null), "preinterview-empty");
        await Expect400(Body(w.PatientId, at, null, M(Guid.NewGuid().ToString(), "kg", 58)), "measurement-item-unknown");
        await Expect400(Body(w.PatientId, at.AddDays(-1), "架空"), "measured-at-outside-service-date");
        await Expect400(Body(w.PatientId, DateTimeOffset.UtcNow.AddHours(1), "架空"), "measured-at-in-future");
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM records.preinterview"));
        Assert.Equal("accepted", await StatusOfAsync(w.S.Clerk, w.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-106")]
    public async Task PI02_PI04_database_rejects_wrong_unit_unconfirmed_out_of_range_and_item_unit_update()
    {
        var w = await WorldAsync();
        await w.AdminBrowser.SendAsync(HttpMethod.Put, $"{Admin}/{w.Item["body_temperature"]}", new JsonObject
        {
            ["name"] = "体温", ["displayOrder"] = 40, ["active"] = true, ["rangeLow"] = JsonNode.Parse("34.0"), ["rangeHigh"] = JsonNode.Parse("42.0"), ["expectedRevision"] = 1,
        });
        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, "架空"));
        var versionId = Guid.Parse((string)created["versionId"]!);
        var tenant = w.S.Tenant.Id;
        var patient = Guid.Parse(w.PatientId);
        var temperature = Guid.Parse(w.Item["body_temperature"]);

        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString); // zero_app
        await connection.OpenAsync(Ct);
        async Task<string?> TryAsync(string sql, params (string, object?)[] ps)
        {
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
            {
                set.Parameters.AddWithValue("t", tenant.ToString());
                await set.ExecuteScalarAsync(Ct);
            }

            try
            {
                await using var command = new NpgsqlCommand(sql, connection, tx);
                foreach (var (n, v) in ps) command.Parameters.AddWithValue(n, v ?? DBNull.Value);
                await command.ExecuteNonQueryAsync(Ct);
                return null;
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

        const string Insert = """
            INSERT INTO records.preinterview_measurement (id, tenant_id, version_id, patient_id, item_id, unit, decimal_places, value, range_low, range_high, out_of_range_confirmed)
            VALUES (gen_random_uuid(), @t, @v, @p, @i, @u, @d, @val, @lo, @hi, @c)
            """;
        (string, object?)[] Row(string unit, short places, decimal value, decimal? lo, decimal? hi, bool confirmed) =>
            [("t", tenant), ("v", versionId), ("p", patient), ("i", temperature), ("u", unit), ("d", places), ("val", value), ("lo", lo), ("hi", hi), ("c", confirmed)];

        Assert.Null(await TryAsync(Insert, Row("Cel", 1, 36.5m, 34.0m, 42.0m, false))); // 対照：正しい行は入る
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await TryAsync(Insert, Row("kg", 1, 36.5m, 34.0m, 42.0m, false))); // 項目と違う単位
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await TryAsync(Insert, Row("Cel", 2, 36.5m, 34.0m, 42.0m, false))); // 項目と違う桁
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Insert, Row("Cel", 1, 365m, 34.0m, 42.0m, false))); // 範囲の外で印なし
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Insert, Row("Cel", 1, 36.5m, 34.0m, 42.0m, true))); // 範囲の中で印あり
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Insert, Row("Cel", 1, -1m, null, null, false))); // 負の値
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Insert, Row("Cel", 1, 36.55m, null, null, false))); // 桁の多い値
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Insert, Row("Cel", 1, 36.5m, 34.0m, null, false))); // 範囲の片方だけ（NULL の項）
        Assert.Equal("ZR001", await TryAsync("UPDATE records.measurement_item SET unit = 'kg' WHERE id = @i", ("i", temperature))); // 単位の書き換え
        Assert.Equal("ZR001", await TryAsync("UPDATE records.measurement_item SET decimal_places = 2 WHERE id = @i", ("i", temperature)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await TryAsync("DELETE FROM records.preinterview_measurement"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await TryAsync("UPDATE records.preinterview_version SET interview = 'x'"));
    }

    // ---- PI-04：範囲の確かめ（b） ----

    [Fact]
    [Trait("Req", "REQ-106")]
    public async Task PI04_no_range_by_default_and_out_of_range_needs_confirmation_then_saved_with_snapshot()
    {
        var w = await WorldAsync();
        var temperature = w.Item["body_temperature"];

        // 範囲がない（既定）なら、どんな値も確かめなしに保存できる。
        await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, null, M(temperature, "Cel", 365)));

        var put = await w.AdminBrowser.SendAsync(HttpMethod.Put, $"{Admin}/{temperature}", new JsonObject
        {
            ["name"] = "体温", ["displayOrder"] = 40, ["active"] = true, ["rangeLow"] = JsonNode.Parse("34.0"), ["rangeHigh"] = JsonNode.Parse("42.0"), ["expectedRevision"] = 1,
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var refused = await RecordAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, null, M(temperature, "Cel", 365)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var outOfRange = (await JsonOf(refused))!["outOfRange"]!.AsArray().Single()!;
        Assert.Equal(("365.0", "34.0", "42.0"), ((string)outOfRange["value"]!, (string)outOfRange["rangeLow"]!, (string)outOfRange["rangeHigh"]!));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM records.preinterview"));

        await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, null, M(temperature, "Cel", 365, confirm: true)));
        await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, null, M(temperature, "Cel", JsonNode.Parse("36.5")!, confirm: true)));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM records.preinterview_measurement WHERE out_of_range_confirmed AND value = 365 AND range_low = 34.0 AND range_high = 42.0"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM records.preinterview_measurement WHERE NOT out_of_range_confirmed AND value = 36.5 AND range_low = 34.0"));

        // 保存の後に範囲を変えても写しは変わらない。
        await w.AdminBrowser.SendAsync(HttpMethod.Put, $"{Admin}/{temperature}", new JsonObject
        {
            ["name"] = "体温", ["displayOrder"] = 40, ["active"] = true, ["rangeLow"] = null, ["rangeHigh"] = null, ["expectedRevision"] = 2,
        });
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM records.preinterview_measurement WHERE range_low = 34.0"));
    }

    // ---- PI-05：読みが印・範囲・計算値を返さない ----

    [Fact]
    [Trait("Req", "REQ-106")]
    public async Task PI05_reads_do_not_return_range_snapshot_confirmation_flag_or_calculated_values()
    {
        var w = await WorldAsync();
        await w.AdminBrowser.SendAsync(HttpMethod.Put, $"{Admin}/{w.Item["body_temperature"]}", new JsonObject
        {
            ["name"] = "体温", ["displayOrder"] = 40, ["active"] = true, ["rangeLow"] = JsonNode.Parse("34.0"), ["rangeHigh"] = JsonNode.Parse("42.0"), ["expectedRevision"] = 1,
        });
        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, "架空",
            M(w.Item["body_temperature"], "Cel", 365, confirm: true), M(w.Item["body_height"], "cm", 160), M(w.Item["body_weight"], "kg", 58)));
        var (_, list) = await ListAsync(w.Nurse, w.EncounterId, w.PatientId);
        var versions = await (await w.Nurse.GetAsync($"{Pre}/{created["preinterviewId"]}/versions?patientId={w.PatientId}&encounterId={w.EncounterId}")).Content.ReadAsStringAsync(Ct);
        var history = await (await w.Nurse.GetAsync($"/api/record-history/{w.PatientId}")).Content.ReadAsStringAsync(Ct);
        foreach (var raw in new[] { list, versions, history })
        {
            Assert.Contains("365.0", raw, StringComparison.Ordinal);
            foreach (var field in ForbiddenFields)
            {
                Assert.DoesNotContain($"\"{field}\"", raw, StringComparison.Ordinal);
            }
        }
    }

    // ---- PI-06：患者の照合 ----

    [Fact]
    [Trait("Req", "REQ-204")]
    public async Task PI06_other_patient_id_is_409_writes_nothing_and_leaves_denial_record()
    {
        var w = await WorldAsync();
        var other = await RegisterOkAsync(w.S.Clerk, Person(2)); // P1'
        var body = Case01Body(w);
        body["patientId"] = other.Id;
        var denialsBefore = await CountAsync("SELECT count(*) FROM access.authorization_denial");
        var response = await RecordAsync(w.Nurse, w.EncounterId, body);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.EndsWith("preinterview-context-mismatch", await ProblemTypeAsync(response), StringComparison.Ordinal);
        Assert.DoesNotContain(w.PatientId, await response.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM records.preinterview"));
        Assert.Equal(denialsBefore + 1, await CountAsync("SELECT count(*) FROM access.authorization_denial"));

        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w));
        var (readResponse, _) = await ListAsync(w.Nurse, w.EncounterId, other.Id);
        Assert.Equal(HttpStatusCode.Conflict, readResponse.StatusCode);
        var voidBody = VoidBody(w, 1, "架空");
        voidBody["patientId"] = other.Id;
        Assert.Equal(HttpStatusCode.Conflict, (await w.Nurse.PostAsync($"{Pre}/{created["preinterviewId"]}/void", voidBody)).StatusCode);
        var correct = CorrectBody(w, (string)created["preinterviewId"]!, 1, "架空", Case01Body(w));
        correct["patientId"] = other.Id;
        Assert.Equal(HttpStatusCode.Conflict, (await w.Nurse.PostAsync($"{Pre}/{created["preinterviewId"]}/corrections", correct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await w.Nurse.GetAsync($"{Pre}/{created["preinterviewId"]}/versions?patientId={other.Id}&encounterId={w.EncounterId}")).StatusCode);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM records.preinterview_voiding"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM records.preinterview_version"));

        // P1' の時系列に P1 の予診が出ない。
        var history = await (await w.Nurse.GetAsync($"/api/record-history/{other.Id}")).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain((string)created["preinterviewId"]!, history, StringComparison.OrdinalIgnoreCase);
    }

    // ---- PI-09：訂正と取消 ----

    [Fact]
    [Trait("Req", "REQ-106")]
    public async Task PI09_only_author_corrects_with_reason_new_version_keeps_old_and_void_rules()
    {
        var w = await WorldAsync();
        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w));
        var id = (string)created["preinterviewId"]!;
        var fixedContent = Body(w.PatientId, w.AcceptedAt, "架空の聞き取り（直した）", M(w.Item["body_weight"], "kg", JsonNode.Parse("57.4")!));

        var noReason = await w.Nurse.PostAsync($"{Pre}/{id}/corrections", CorrectBody(w, id, 1, null, fixedContent));
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.EndsWith("correction-reason-required", await ProblemTypeAsync(noReason), StringComparison.Ordinal);

        var (nurse2, _) = await LoginStaffAsync(w.S.Tenant, "test-user-22", "架空 看護二", Role.Nurse);
        var notAuthor = await nurse2.PostAsync($"{Pre}/{id}/corrections", CorrectBody(w, id, 1, "打ち間違い", fixedContent));
        Assert.Equal(HttpStatusCode.Forbidden, notAuthor.StatusCode);
        Assert.EndsWith("not-preinterview-author", await ProblemTypeAsync(notAuthor), StringComparison.Ordinal);

        var ok = await w.Nurse.PostAsync($"{Pre}/{id}/corrections", CorrectBody(w, id, 1, "打ち間違い", fixedContent));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(2, (int)(await JsonOf(ok))!["versionNumber"]!);
        var stale = await w.Nurse.PostAsync($"{Pre}/{id}/corrections", CorrectBody(w, id, 1, "打ち間違い", Case01Body(w)));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.EndsWith("version-not-latest", await ProblemTypeAsync(stale), StringComparison.Ordinal);

        var (_, raw) = await ListAsync(w.Nurse, w.EncounterId, w.PatientId);
        var row = JsonNode.Parse(raw)!["preinterviews"]!.AsArray().Single()!;
        Assert.Equal(2, (int)row["versionNumber"]!);
        Assert.Equal("57.4", (string)row["measurements"]!.AsArray().Single()!["value"]!);
        var versions = (await JsonOf(await w.Nurse.GetAsync($"{Pre}/{id}/versions?patientId={w.PatientId}&encounterId={w.EncounterId}")))!["versions"]!.AsArray();
        Assert.Equal(4, versions[0]!["measurements"]!.AsArray().Count); // 前の版は変わらない
        Assert.Equal("打ち間違い", (string)versions[1]!["correctionReason"]!);

        var requestId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await nurse2.PostAsync($"{Pre}/{id}/void", VoidBody(w, 2, "架空"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Nurse.PostAsync($"{Pre}/{id}/void", VoidBody(w, 2, "架空の取消", requestId))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Nurse.PostAsync($"{Pre}/{id}/void", VoidBody(w, 2, "架空の取消", requestId))).StatusCode); // 同じ requestId
        Assert.Equal(HttpStatusCode.Conflict, (await w.Nurse.PostAsync($"{Pre}/{id}/void", VoidBody(w, 2, "架空の取消"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await w.Nurse.PostAsync($"{Pre}/{id}/corrections", CorrectBody(w, id, 2, "架空", fixedContent))).StatusCode);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM records.preinterview_voiding"));
    }

    // ---- PI-12：権限 ----

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task PI12_dietitian_records_only_standard_height_weight_and_reads_are_filtered_clerk_is_403()
    {
        var w = await WorldAsync();
        var (dietitian, _) = await LoginStaffAsync(w.S.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);

        // 管理栄養士が範囲の外の血圧を送ると、422 でなく 403（権限の確かめが入力の確かめより先）。拒否の記録が残る。
        await w.AdminBrowser.SendAsync(HttpMethod.Put, $"{Admin}/{w.Item["systolic_bp"]}", new JsonObject
        {
            ["name"] = "血圧（上）", ["displayOrder"] = 10, ["active"] = true, ["rangeLow"] = 50, ["rangeHigh"] = 250, ["expectedRevision"] = 1,
        });
        var denialsBefore = await CountAsync("SELECT count(*) FROM access.authorization_denial");
        Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(dietitian, w.EncounterId, Body(w.PatientId, w.AcceptedAt, null, M(w.Item["systolic_bp"], "mm[Hg]", 999)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(dietitian, w.EncounterId, Body(w.PatientId, w.AcceptedAt, "架空の聞き取り", M(w.Item["body_weight"], "kg", 58)))).StatusCode);
        Assert.Equal(denialsBefore + 2, await CountAsync("SELECT count(*) FROM access.authorization_denial"));

        // 独自の「体重」の項目は身長・体重に含めない（標準と同じ名前は #1244 で足せなくなったので、別の名前で足し、管理用の接続で #1244 の前にできた行にする）。
        var custom = await w.AdminBrowser.PostAsync(Admin, new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["code"] = "custom_weight", ["name"] = "着衣の重さ", ["unit"] = "kg", ["decimalPlaces"] = 1, ["displayOrder"] = 99,
        });
        Assert.Equal(HttpStatusCode.Created, custom.StatusCode);
        var customId = (string)(await JsonOf(custom))!["itemId"]!;
        await Issue1244Support.RenamedBefore1244Async(Root.Database, customId, "体重",
            Guid.Parse(await Issue1244Support.TextAsync(Root.Database, "SELECT changed_by FROM records.measurement_item_change WHERE item_id = @i AND revision = 1", ("i", Guid.Parse(customId)))));
        Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(dietitian, w.EncounterId, Body(w.PatientId, w.AcceptedAt, null, M(customId, "kg", 58)))).StatusCode);

        var hw = await RecordOkAsync(dietitian, w.EncounterId, Body(w.PatientId, w.AcceptedAt, null, M(w.Item["body_height"], "cm", 160), M(w.Item["body_weight"], "kg", JsonNode.Parse("58.4")!)));
        Assert.Equal("accepted", (string)hw["encounterStatus"]!); // 身長・体重だけでは「予診済み」に進めない（16節の7 の案）
        await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w));
        await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, "身長体重なしの予診", M(w.Item["pulse_rate"], "/min", 70)));

        var (response, raw) = await ListAsync(dietitian, w.EncounterId, w.PatientId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = JsonNode.Parse(raw)!["preinterviews"]!.AsArray();
        Assert.Equal(2, rows.Count); // 身長・体重のない予診は出ない
        Assert.All(rows, r => Assert.True((bool)r!["withheld"]!));
        Assert.All(rows, r => Assert.All(r!["measurements"]!.AsArray(), m => Assert.Contains((string)m!["standardKind"]!, HeightWeight)));
        Assert.DoesNotContain("低血糖", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\"interview\"", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\"138\"", raw, StringComparison.Ordinal);

        var history = (await JsonOf(await dietitian.GetAsync($"/api/record-history/{w.PatientId}")))!;
        Assert.Contains("preinterview", history["omittedItemTypes"]!.AsArray().Select(t => (string)t!));
        var historyRaw = await (await dietitian.GetAsync($"/api/record-history/{w.PatientId}")).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("低血糖", historyRaw, StringComparison.Ordinal);

        // 医事職員は読む・書くとも 403。管理者は予診を読めない。
        Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(w.S.Clerk, w.EncounterId, Case01Body(w))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ListAsync(w.S.Clerk, w.EncounterId, w.PatientId)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ListAsync(w.AdminBrowser, w.EncounterId, w.PatientId)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Nurse.PostAsync($"{Admin}/standard", new JsonObject())).StatusCode);
    }

    // ---- PI-13：時系列 ----

    [Fact]
    [Trait("Req", "REQ-302")]
    public async Task PI13_timeline_shows_preinterview_with_profession_author_values_and_hides_voided_by_default()
    {
        var w = await WorldAsync();
        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w));
        var history = (await JsonOf(await w.S.Physician.GetAsync($"/api/record-history/{w.PatientId}")))!;
        var row = history["otherItems"]!.AsArray().Single(r => (string)r!["recordType"]! == "preinterview")!;
        Assert.Equal("nurse", (string)row["profession"]!);
        Assert.Equal(w.NurseStaff.StaffId.ToString(), (string)row["author"]!["staffId"]!);
        Assert.Equal(w.AcceptedAt, row["clinicalAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal(4, row["measurements"]!.AsArray().Count);

        var byPhysician = (await JsonOf(await w.S.Physician.GetAsync($"/api/record-history/{w.PatientId}?profession=physician")))!;
        Assert.DoesNotContain(byPhysician["otherItems"]!.AsArray(), r => (string)r!["recordType"]! == "preinterview");

        Assert.Equal(HttpStatusCode.OK, (await w.Nurse.PostAsync($"{Pre}/{created["preinterviewId"]}/void", VoidBody(w, 1, "架空"))).StatusCode);
        var after = (await JsonOf(await w.S.Physician.GetAsync($"/api/record-history/{w.PatientId}")))!;
        Assert.DoesNotContain(after["otherItems"]!.AsArray(), r => (string)r!["recordType"]! == "preinterview");
        var withVoided = (await JsonOf(await w.S.Physician.GetAsync($"/api/record-history/{w.PatientId}?includeVoided=true")))!;
        Assert.NotNull(withVoided["otherItems"]!.AsArray().Single(r => (string)r!["recordType"]! == "preinterview")!["voiding"]);
    }

    // ---- PI-15：医療機関の分離 ----

    [Fact]
    [Trait("Req", "NFR-015-1")]
    public async Task PI15_other_tenant_encounter_preinterview_and_item_are_404()
    {
        var w = await WorldAsync();
        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w));
        var other = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var (nurseB, _) = await LoginStaffAsync(other, "test-user-41", "架空 看護B", Role.Nurse);
        var (adminB, _) = await LoginStaffAsync(other, "test-user-42", "架空 管理B", Role.Admin);
        Assert.Equal(HttpStatusCode.NotFound, (await RecordAsync(nurseB, w.EncounterId, Case01Body(w))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ListAsync(nurseB, w.EncounterId, w.PatientId)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await nurseB.PostAsync($"{Pre}/{created["preinterviewId"]}/void", VoidBody(w, 1, "架空"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await nurseB.GetAsync($"{Pre}/{created["preinterviewId"]}/versions?patientId={w.PatientId}&encounterId={w.EncounterId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.SendAsync(HttpMethod.Put, $"{Admin}/{w.Item["body_weight"]}", new JsonObject
        {
            ["name"] = "x", ["displayOrder"] = 1, ["active"] = true, ["rangeLow"] = null, ["rangeHigh"] = null, ["expectedRevision"] = 1,
        })).StatusCode);
        var itemsB = (await JsonOf(await adminB.GetAsync($"{Items}?includeInactive=true")))!["items"]!.AsArray();
        Assert.Empty(itemsB);
    }

    // ---- PI-16：冪等 ----

    [Fact]
    [Trait("Req", "REQ-106")]
    public async Task PI16_same_request_id_returns_same_preinterview_and_different_content_is_409()
    {
        var w = await WorldAsync();
        var body = Case01Body(w);
        var first = await RecordOkAsync(w.Nurse, w.EncounterId, body);
        var again = await RecordAsync(w.Nurse, w.EncounterId, body);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal((string)first["preinterviewId"]!, (string)(await JsonOf(again))!["preinterviewId"]!);
        var changed = (JsonObject)body.DeepClone();
        changed["interview"] = "別の内容";
        var reused = await RecordAsync(w.Nurse, w.EncounterId, changed);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.EndsWith("request-id-reused", await ProblemTypeAsync(reused), StringComparison.Ordinal);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM records.preinterview"));
    }

    // ---- PI-18：項目の管理 ----

    [Fact]
    [Trait("Req", "REQ-106")]
    public async Task PI18_admin_manages_items_with_history_and_audit_and_rejects_wrong_standard_pair_and_immutable_fields()
    {
        var w = await WorldAsync();
        Assert.Equal(7, w.Item.Count);
        var again = await w.AdminBrowser.PostAsync($"{Admin}/standard", new JsonObject());
        Assert.Equal(0, (int)(await JsonOf(again))!["added"]!); // 何度呼んでも同じ

        var wrongPair = await w.AdminBrowser.PostAsync(Admin, new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["code"] = "weight_g", ["name"] = "体重", ["standardKind"] = "body_weight", ["unit"] = "kg", ["decimalPlaces"] = 2, ["displayOrder"] = 1,
        });
        Assert.Equal(HttpStatusCode.BadRequest, wrongPair.StatusCode);

        var immutable = await w.AdminBrowser.SendAsync(HttpMethod.Put, $"{Admin}/{w.Item["body_weight"]}", new JsonObject
        {
            ["name"] = "体重", ["displayOrder"] = 60, ["active"] = true, ["rangeLow"] = null, ["rangeHigh"] = null, ["expectedRevision"] = 1, ["unit"] = "cm",
        });
        Assert.Equal(HttpStatusCode.BadRequest, immutable.StatusCode);
        Assert.EndsWith("measurement-item-immutable-field", await ProblemTypeAsync(immutable), StringComparison.Ordinal);

        var conflict = await w.AdminBrowser.SendAsync(HttpMethod.Put, $"{Admin}/{w.Item["body_weight"]}", new JsonObject
        {
            ["name"] = "体重", ["displayOrder"] = 60, ["active"] = true, ["rangeLow"] = null, ["rangeHigh"] = null, ["expectedRevision"] = 9,
        });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        Assert.Equal(7, await CountAsync("SELECT count(*) FROM records.measurement_item_change WHERE kind = 'created'"));
        Assert.Equal(7, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE action = 'measurement_item.changed'"));
        var list = (await JsonOf(await w.Nurse.GetAsync(Items)))!["items"]!.AsArray();
        Assert.Equal(7, list.Count);
        Assert.All(list, i => Assert.Null(i!["rangeLow"]));
    }
}
