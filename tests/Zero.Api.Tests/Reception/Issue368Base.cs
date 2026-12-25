using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 予約と受付の結び付け（#368。#306 の T-2、リスクA）の受入試験の共通部分。実装より先に、実装者とは別に qa が書いた
/// （設計メモ docs/specs/appointments.md v0.5 の 5.2（受付に足す列）・6.2〜6.6・7.2・7.3・8・10.1・11.1 の T-2、visit-flow.md 6.4・10.1）。
/// T-1（#345）の補助（AppointmentTestBase）の上に置く。設計メモが決めていなくて推測した点（実装のとき食い違えば、設計メモか試験のどちらかを直す）：
/// (1) 予約から受付の本文は CreateBody に appointmentId・revertNoShow を足したもの。
/// (2) 受付の取消の応答の「戻した予約の ID」の項目名は restoredAppointmentId（7.2は項目名を決めていない）。
/// (3) 409 appointment-already-arrived の本文の「結び付いた受付ID」の項目名は encounterId。
/// (4) 受付の1件・一覧の項目名は appointmentId（NULL 可）。
/// (5) DB の列は reception.encounter.appointment_id。予約の出来事の受付は appointment_event.encounter_id。
/// (6) 記録の確定の補助はこの試験の中に持つ（Records の補助は別の基底で、継げないため。API は #245 の形のまま）。
/// (7) 予約が想定外の状態のときの確定・受付の取消は、14節の8（344周の決定）のとおり、通し、予約の行は変えず、食い違いを監査（reception.appointment_inconsistency_detected。
///     8.2 に足した名前。推測）とログで知らせる。ログには予約か受付のIDが出て、氏名・メモ・理由・記録の中身は出ない。
/// 架空のデータだけ。
/// </summary>
public abstract class Issue368Base : AppointmentTestBase
{
    protected static JsonObject ArriveBody(string patientId, Setup s, string appointmentId, bool revertNoShow = false, Guid? requestId = null,
        Guid? department = null, bool acknowledged = false)
    {
        var body = CreateBody(patientId, s, department, requestId: requestId, acknowledged: acknowledged);
        body["appointmentId"] = appointmentId;
        body["revertNoShow"] = revertNoShow;
        return body;
    }

    protected static Task<HttpResponseMessage> ArriveAsync(Browser browser, string patientId, Setup s, string appointmentId, bool revertNoShow = false, Guid? requestId = null) =>
        CreateAsync(browser, ArriveBody(patientId, s, appointmentId, revertNoShow, requestId));

    protected static async Task<string> ArriveOkAsync(Browser browser, string patientId, Setup s, string appointmentId, bool revertNoShow = false)
    {
        var response = await ArriveAsync(browser, patientId, s, appointmentId, revertNoShow);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (string)(await JsonOf(response))!["encounterId"]!;
    }

    protected static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal($"urn:zero:problem:{code}", await ProblemTypeAsync(response));
    }

    /// <summary>今日の予約済みの予約（時刻 00:00。過ぎていても作れるよう管理用の接続で入れる）。</summary>
    protected Task<string> TodayAppointmentAsync(Setup s, string patientId, DateOnly today, string time = "00:00") =>
        SeedBookedAsync(s, patientId, today, time);

    protected async Task<string?> EncounterAppointmentInDbAsync(string encounterId) =>
        (await ScalarAdminAsync("SELECT appointment_id::text FROM reception.encounter WHERE id = @i", ("i", Guid.Parse(encounterId))))?.ToString();

    protected async Task<string?> EncounterStatusInDbAsync(string encounterId) =>
        (string?)await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @i", ("i", Guid.Parse(encounterId)));

    protected Task<long> CountEncountersOfAppointmentAsync(string appointmentId) =>
        CountAsync("SELECT count(*) FROM reception.encounter WHERE appointment_id = @a", ("a", Guid.Parse(appointmentId)));

    /// <summary>その予約を指す、取り消されていない受付の数（6.2 の不変条件 2・3）。</summary>
    protected Task<long> CountLiveEncountersOfAppointmentAsync(string appointmentId) =>
        CountAsync("SELECT count(*) FROM reception.encounter e JOIN reception.encounter_state st ON st.tenant_id = e.tenant_id AND st.encounter_id = e.id " +
                   "WHERE e.appointment_id = @a AND st.status <> 'cancelled'", ("a", Guid.Parse(appointmentId)));

    protected static string Causes(List<Dictionary<string, object?>> events) => string.Join(",", events.Select(Cause));

    protected static string Cause(Dictionary<string, object?> row) => (string)row["cause"]!;

    // ---- 記録の確定（#245 の API。確定すると受付が「診察終了」に進み、予約が「受診済み」になる） ----

    protected static async Task<(string RecordId, int Revision)> DraftAsync(Browser physician, string encounterId, string patientId)
    {
        var created = await physician.PostAsync($"{Enc}/{encounterId}/records", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["recordType"] = "physician_soap",
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var json = (await JsonOf(created))!;
        var recordId = (string)json["recordId"]!;
        var acceptedAt = (await GetEncounterAsync(physician, encounterId))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var saved = await physician.SendAsync(HttpMethod.Put, $"/api/records/{recordId}/draft", new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionNumber"] = 1, ["attemptNumber"] = 1, ["expectedRevision"] = (int)json["revision"]!,
            ["subjective"] = "架空の訴え", ["objective"] = "架空の所見", ["assessment"] = "架空の評価", ["plan"] = "架空の計画",
            ["clinicalAt"] = acceptedAt.ToString("O", Inv),
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        return (recordId, (int)(await JsonOf(saved))!["revision"]!);
    }

    protected static Task<HttpResponseMessage> FinalizeRecordAsync(Browser physician, string recordId, string patientId, string encounterId, int revision) =>
        physician.PostAsync($"/api/records/{recordId}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionNumber"] = 1, ["attemptNumber"] = 1, ["expectedRevision"] = revision,
        });

    protected static async Task FinalizeOkAsync(Browser physician, string encounterId, string patientId)
    {
        var (recordId, revision) = await DraftAsync(physician, encounterId, patientId);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeRecordAsync(physician, recordId, patientId, encounterId, revision)).StatusCode);
    }

    // ---- 6.2 の不変条件 1〜4 と「受付の患者 = 予約の患者」の違反の数（順番を変える試験と、各試験の最後に使う） ----

    protected async Task<long> LinkViolationsAsync(TestTenant tenant) => await CountAsync("""
        SELECT
        -- 受付の患者 = 予約の患者
          (SELECT count(*) FROM reception.encounter e JOIN reception.appointment a ON a.tenant_id = e.tenant_id AND a.id = e.appointment_id
             WHERE e.tenant_id = @t AND e.patient_id <> a.patient_id)
        -- 1: 来院・受診済みの予約の最後の出来事の受付は、その予約から作った、取り消されていない受付
        + (SELECT count(*) FROM reception.appointment_state s
             JOIN reception.appointment_event ev ON ev.tenant_id = s.tenant_id AND ev.appointment_id = s.appointment_id AND ev.sequence = s.last_sequence
             WHERE s.tenant_id = @t AND s.status IN ('arrived', 'fulfilled') AND NOT EXISTS (
               SELECT 1 FROM reception.encounter e JOIN reception.encounter_state st ON st.tenant_id = e.tenant_id AND st.encounter_id = e.id
                WHERE e.tenant_id = s.tenant_id AND e.id = ev.encounter_id AND e.appointment_id = s.appointment_id AND st.status <> 'cancelled'))
        -- 2: 取り消されていない受付のうち、同じ予約を指すものは多くても1つ
        + (SELECT count(*) FROM (
             SELECT e.appointment_id FROM reception.encounter e JOIN reception.encounter_state st ON st.tenant_id = e.tenant_id AND st.encounter_id = e.id
              WHERE e.tenant_id = @t AND e.appointment_id IS NOT NULL AND st.status <> 'cancelled'
              GROUP BY e.appointment_id HAVING count(*) > 1) d)
        -- 3: 予約済み・来院せず・取り消しの予約を指す、取り消されていない受付はない
        + (SELECT count(*) FROM reception.appointment_state s
             JOIN reception.encounter e ON e.tenant_id = s.tenant_id AND e.appointment_id = s.appointment_id
             JOIN reception.encounter_state st ON st.tenant_id = e.tenant_id AND st.encounter_id = e.id
             WHERE s.tenant_id = @t AND s.status IN ('booked', 'noshow', 'cancelled') AND st.status <> 'cancelled')
        -- 4: 出来事の並び（番号が欠けず、前の「次」が後の「前」。いまの状態は最後の出来事）
        + (SELECT count(*) FROM reception.appointment_state s WHERE s.tenant_id = @t AND (
             s.last_sequence <> (SELECT count(*) FROM reception.appointment_event e WHERE e.tenant_id = s.tenant_id AND e.appointment_id = s.appointment_id)
             OR s.status IS DISTINCT FROM (SELECT e.to_status FROM reception.appointment_event e
                  WHERE e.tenant_id = s.tenant_id AND e.appointment_id = s.appointment_id ORDER BY e.sequence DESC LIMIT 1)))
        + (SELECT count(*) FROM reception.appointment_event e
             LEFT JOIN reception.appointment_event p ON p.tenant_id = e.tenant_id AND p.appointment_id = e.appointment_id AND p.sequence = e.sequence - 1
             WHERE e.tenant_id = @t AND e.sequence > 1 AND (p.id IS NULL OR p.to_status IS DISTINCT FROM e.from_status))
        """, ("t", tenant.Id));

    /// <summary>管理用の接続で SQL を流す（想定外の状態を作るため。業務の道では作れない形を、試験のためだけに用意する）。</summary>
    protected async Task AdminExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
