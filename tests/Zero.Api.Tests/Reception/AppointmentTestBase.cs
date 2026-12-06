using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 予約の表と API（#345。#306 の T-1、リスクA）の受入試験の共通部分。実装より先に、実装者とは別に qa が書いた
/// （設計メモ docs/specs/appointments.md v0.5 の 5.1・5.2・6.1・7.1・7.3・8・11.1 の T-1）。
/// 予約のモジュールの型はまだないので、HTTP の形と DB の表（reception.appointment・appointment_event・appointment_state）だけを使う。
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す。PR 本文にも書いた）：
/// (1) JSON の項目名。一覧の応答は serverToday・items。行と1件の予約は appointmentId・patientId・patientNumber・name・nameKana・birthDate・age・sex・
///     hasSameKana・hasActiveIdentityLink（受付の一覧と同じ名前）・serviceDate・startTime（HH:mm）・durationMinutes・department{id,name}・
///     attendingPhysician{staffId,displayName}・kind・status・overdue・encounterId・cancelReasonKind・hasMemo・lastSequence。
///     1件の予約は加えて memo・reason・events[]（sequence・cause・fromStatus・toStatus・serviceDate・startTime・durationMinutes・kind・memo・reason・
///     changedBy{staffId,displayName}・changedAt）。作成の 201・200 は appointmentId・status・lastSequence と、行と同じ識別情報の項目を上の段に並べる。
///     患者ごとの予約は items。409 appointment-changed は status・lastSequence を持つ。
/// (2) 符号は文字列（状態 booked・noshow・cancelled など、種類 consultation など、取消の理由 patient_request など）で、5.2 の DB の符号と同じ。
/// (3) 問題の本文の種類は urn:zero:problem:&lt;符号&gt;（受付と同じ）。
/// (4) サーバーの「今日」は一覧の serverToday から読む（DB の now() か DI の時計かを設計メモが決めていないため、試験はどちらにも合わせる）。
/// (5) 過去の日付の予約（来院せず・予約日を過ぎた予約）は作成の API では作れない（422 appointment-in-past）ので、管理用の接続で
///     5.2 の列のとおり1件目の出来事（created・booked）といまの状態の行を入れて用意する（時計を戻せないため）。
/// 架空のデータだけ（「架空　太郎」など）。乱数は順番を変える試験だけで、種を固定する。
/// </summary>
public abstract class AppointmentTestBase : ReceptionTestBase
{
    protected const string Appt = "/api/appointments";
    protected static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    protected static string D(DateOnly date) => date.ToString("yyyy-MM-dd", Inv);

    /// <summary>サーバーの今日（一覧の serverToday）。一覧を読むので reception.appointment_list_viewed が1件増える。</summary>
    protected static async Task<DateOnly> ServerTodayAsync(Browser browser)
    {
        var response = await browser.GetAsync(Appt);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return DateOnly.ParseExact((string)(await JsonOf(response))!["serverToday"]!, "yyyy-MM-dd", Inv);
    }

    /// <summary>作成の本文（7.1 の項目をすべて持つ）。既定は診察・内科・医師一・15分・メモなし。</summary>
    protected static JsonObject ApptBody(string patientId, Setup s, DateOnly date, string time = "10:00", int duration = 15,
        Guid? department = null, Guid? physician = null, bool withoutPhysician = false, string kind = "consultation", string? memo = null,
        bool sameDayAcknowledged = false, bool identityLinkAcknowledged = false, Guid? requestId = null) => new()
    {
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
        ["patientId"] = patientId,
        ["serviceDate"] = D(date),
        ["startTime"] = time,
        ["durationMinutes"] = duration,
        ["departmentId"] = (department ?? s.Internal).ToString(),
        ["attendingPhysician"] = withoutPhysician ? null : (physician ?? s.PhysicianStaff.StaffId).ToString(),
        ["kind"] = kind,
        ["memo"] = memo,
        ["sameDayAcknowledged"] = sameDayAcknowledged,
        ["identityLinkAcknowledged"] = identityLinkAcknowledged,
    };

    protected static Task<HttpResponseMessage> CreateApptAsync(Browser browser, JsonObject body) => browser.PostAsync(Appt, body);

    protected sealed record Created(string Id, int LastSequence, JsonNode Body);

    protected static async Task<Created> CreateApptOkAsync(Browser browser, JsonObject body)
    {
        var response = await CreateApptAsync(browser, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = (await JsonOf(response))!;
        return new Created((string)json["appointmentId"]!, (int)json["lastSequence"]!, json);
    }

    protected static Task<HttpResponseMessage> GetApptAsync(Browser browser, string appointmentId, string? patientId) =>
        browser.GetAsync($"{Appt}/{appointmentId}" + (patientId is null ? "" : $"?patientId={patientId}"));

    protected static async Task<JsonNode> GetApptOkAsync(Browser browser, string appointmentId, string patientId)
    {
        var response = await GetApptAsync(browser, appointmentId, patientId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static Task<HttpResponseMessage> ListApptAsync(Browser browser, DateOnly? date = null, Guid? physician = null)
    {
        var query = new List<string>();
        if (date is { } d) query.Add($"date={D(d)}");
        if (physician is { } p) query.Add($"physician={p}");
        return browser.GetAsync(Appt + (query.Count == 0 ? "" : "?" + string.Join("&", query)));
    }

    protected static async Task<JsonNode> ListApptOkAsync(Browser browser, DateOnly? date = null, Guid? physician = null)
    {
        var response = await ListApptAsync(browser, date, physician);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static JsonNode? ApptRowOf(JsonNode list, string appointmentId) =>
        list["items"]!.AsArray().FirstOrDefault(r => (string?)r!["appointmentId"] == appointmentId);

    protected static Task<HttpResponseMessage> PatientApptsAsync(Browser browser, string patientId, DateOnly? from = null, DateOnly? to = null)
    {
        var query = new List<string>();
        if (from is { } f) query.Add($"from={D(f)}");
        if (to is { } t) query.Add($"to={D(t)}");
        return browser.GetAsync($"{Api}/{patientId}/appointments" + (query.Count == 0 ? "" : "?" + string.Join("&", query)));
    }

    protected static Task<HttpResponseMessage> ChangeAsync(Browser browser, string appointmentId, string patientId, int expectedSequence, JsonObject changes, string? reason = null)
    {
        var body = new JsonObject { ["patientId"] = patientId, ["expectedSequence"] = expectedSequence, ["reason"] = reason };
        foreach (var (key, value) in changes) body[key] = value?.DeepClone();
        return browser.PostAsync($"{Appt}/{appointmentId}/change", body);
    }

    protected static Task<HttpResponseMessage> NoShowAsync(Browser browser, string appointmentId, string patientId, int expectedSequence) =>
        browser.PostAsync($"{Appt}/{appointmentId}/no-show", new JsonObject { ["patientId"] = patientId, ["expectedSequence"] = expectedSequence });

    protected static Task<HttpResponseMessage> RevertNoShowAsync(Browser browser, string appointmentId, string patientId, int expectedSequence, string? reason = null) =>
        browser.PostAsync($"{Appt}/{appointmentId}/revert-no-show", new JsonObject { ["patientId"] = patientId, ["expectedSequence"] = expectedSequence, ["reason"] = reason });

    protected static Task<HttpResponseMessage> CancelApptAsync(Browser browser, string appointmentId, string patientId, int expectedSequence, string cancelReasonKind = "patient_request", string? reason = null) =>
        browser.PostAsync($"{Appt}/{appointmentId}/cancel", new JsonObject
        {
            ["patientId"] = patientId, ["expectedSequence"] = expectedSequence, ["cancelReasonKind"] = cancelReasonKind, ["reason"] = reason,
        });

    // ---- 過去の予約を用意する（推測(5)。管理用の接続で 5.2 の列のとおりに入れる） ----

    /// <summary>予約済みの予約を、1件目の出来事（created・booked）といまの状態の行とともに入れる。作成の API では作れない過去の日付に使う。</summary>
    protected async Task<string> SeedBookedAsync(Setup s, string patientId, DateOnly date, string time = "09:00", string kind = "consultation", string? memo = null, Guid? physician = null)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Exec("INSERT INTO reception.appointment (id, tenant_id, patient_id, created_by, identity_link_acknowledged, create_request_id) VALUES (@i, @t, @p, @by, false, gen_random_uuid())",
            ("i", id), ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("by", s.ClerkStaffId));
        await Exec("INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time, " +
                   "duration_minutes, department_id, attending_physician, kind, memo, changed_by) " +
                   "VALUES (gen_random_uuid(), @t, @i, 1, NULL, NULL, 'booked', 'created', @d, @time::time, 15, @dep, @ph, @k, @m, @by)",
            ("t", s.Tenant.Id), ("i", id), ("d", date), ("time", time), ("dep", s.Internal), ("ph", physician ?? s.PhysicianStaff.StaffId), ("k", kind), ("m", memo), ("by", s.ClerkStaffId));
        await Exec("INSERT INTO reception.appointment_state (tenant_id, appointment_id, status, service_date, last_sequence, updated_at) VALUES (@t, @i, 'booked', @d, 1, now())",
            ("t", s.Tenant.Id), ("i", id), ("d", date));
        await tx.CommitAsync(Ct);
        return id.ToString();
    }

    // ---- DB の読み出し（管理用の接続。行単位のセキュリティを越える） ----

    protected async Task<long> CountAsync(string sql, params (string Name, object Value)[] parameters) =>
        Convert.ToInt64(await ScalarAdminAsync(sql, parameters), Inv);

    protected Task<long> CountAppointmentsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM reception.appointment WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountEventsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM reception.appointment_event WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountEventsAsync(string appointmentId) =>
        CountAsync("SELECT count(*) FROM reception.appointment_event WHERE appointment_id = @a", ("a", Guid.Parse(appointmentId)));

    protected async Task<string?> StatusInDbAsync(string appointmentId) =>
        (string?)await ScalarAdminAsync("SELECT status FROM reception.appointment_state WHERE appointment_id = @a", ("a", Guid.Parse(appointmentId)));

    protected async Task<int> LastSequenceInDbAsync(string appointmentId) =>
        Convert.ToInt32(await ScalarAdminAsync("SELECT last_sequence FROM reception.appointment_state WHERE appointment_id = @a", ("a", Guid.Parse(appointmentId))), Inv);

    /// <summary>予約の業務の行の写し（予約・出来事・いまの状態の行を全部の列で）。「何も書かない」を、件数でなく中身で確かめる。</summary>
    protected async Task<string> AppointmentRowsSnapshotAsync(TestTenant tenant)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        var parts = new List<string>();
        foreach (var table in new[] { "appointment", "appointment_event", "appointment_state" })
        {
            await using var command = new NpgsqlCommand($"SELECT coalesce(string_agg(to_jsonb(t)::text, '|' ORDER BY to_jsonb(t)::text), '') FROM reception.{table} t WHERE t.tenant_id = @t", connection);
            command.Parameters.AddWithValue("t", tenant.Id);
            parts.Add(table + ":" + (string)(await command.ExecuteScalarAsync(Ct))!);
        }

        return string.Join("\n", parts);
    }

    /// <summary>1件の予約の出来事の行（番号の順）。列は 5.2 のまま。日付は yyyy-MM-dd、時刻は HH:mm:ss の文字列にして読む。</summary>
    protected async Task<List<Dictionary<string, object?>>> EventRowsAsync(string appointmentId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT sequence, previous_sequence, from_status, to_status, cause, service_date::text AS service_date, to_char(start_time, 'HH24:MI:SS') AS start_time, duration_minutes, department_id, attending_physician, " +
            "kind, memo, encounter_id, cancel_reason_kind, reason, changed_at, changed_by FROM reception.appointment_event WHERE appointment_id = @a ORDER BY sequence", connection);
        command.Parameters.AddWithValue("a", Guid.Parse(appointmentId));
        var rows = new List<Dictionary<string, object?>>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }

        return rows;
    }

    /// <summary>出来事の行の「中身」（5.2 の日時・長さ・診療科・担当医・種類・メモ）。状態だけの出来事で前の行と同じかを比べる。</summary>
    protected static string ContentOf(Dictionary<string, object?> row) =>
        string.Join("|", ContentColumns.Select(k => Convert.ToString(row[k], Inv) ?? "<null>"));

    private static readonly string[] ContentColumns = ["service_date", "start_time", "duration_minutes", "department_id", "attending_physician", "kind", "memo"];

    /// <summary>その医療機関の、成否が「拒否」の監査の記録の件数（操作の種類によらない。7.1 の「拒否の記録を残す」）。</summary>
    protected Task<long> CountDeniedAuditAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND outcome = 'denied'", ("t", tenant.Id));
}
