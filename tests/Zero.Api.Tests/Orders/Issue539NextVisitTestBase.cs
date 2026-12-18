using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 次回の目安と次の予約、「目安はあるが予約がない」（#539、M3-10、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/next-visit-guide.md（5.2 の表、6節の手順、6.7 の判定の規則と帰結の表、7節の API、9節、12.1 の NV-1〜NV-22）と ADR-0051。
/// Orders・Reception の型は参照せず、HTTP の形と DB の表（設計メモ 5.2 の名前）だけを使う（実装前でも全体がコンパイルできるように）。
///
/// 診療日は受付の作成のときに DB の now() で決まるので、過去・未来の受付は、作ったあとに管理用の接続で reception.encounter.service_date をずらして作る
/// （ずらすのは目安を記録する前。目安は記録のときの受付の診療日を写す。5.3 の1）。予約は、作成の API が今より前の日時を 422 で拒むので、
/// 予約済みの予約を管理用の接続で入れ（AppointmentTestBase.SeedBookedAsync と同じ形）、取り消し・来院せず・来院は既存の API で行う。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す。名前の合わせ込みはこの基底だけで済むようにした）：
/// V1 409・400・403・404・422 の type は「urn:zero:problem:&lt;符号&gt;」（処方・検査と同じ）。
/// V2 目安の読み（7.1）の応答：encounterId・baseDate・guide・versions・nextVisitLabCount・priorGuide・laterGuideBaseDate。
///    guide は guideId・versionNumber・kind（"set"・"removed"）・basis・intervalCount・targetDate・memo・recordedBy{staffId,displayName}・recordedAt・removalCause・removalReason。
///    versions の要素は guide と同じ項目名（番号の順）。priorGuide は kind（"set"・"withdrawn"・"none"）と、7.1 に書かれた項目（encounterId・baseDate・acceptedAt・
///    departmentName・recordedBy{staffId,displayName}・basis・intervalCount・targetDate・hasMemo）。laterGuideBaseDate は "YYYY-MM-DD" か null。
/// V3 受付一覧・受付1件の行（6.5）：nextVisitGuide{guideId・versionNumber・basis・intervalCount・targetDate・hasMemo}・nextVisitLabCount（整数）・
///    nextAppointment{appointmentId・serviceDate・startTime・kind・status}（予約の一覧の行と同じ名前）。
/// V4 一覧（6.8・7.1）の行は平らな形で、patientId・patientNumber・name・nameKana・birthDate・age・sex・hasSameKana・hasActiveIdentityLink（受付一覧の行と同じ名前）、
///    encounterId・baseDate・targetDate・basis・intervalCount・hasMemo・daysPastTarget・overdue・category・latestCancellation{appointmentId・appointmentDate・
///    cancelledAt・cancelReasonKind}・latestVisitAfterGuide・nextVisitLabCount。件数は total・overdueCount、条件は condition{overdueAfterDays・settingState・rules}。
/// V5 設定の値は整数の JSON（14）で、変更は既存の設定の API（PUT /api/settings/{key}、管理者）で入れる。設定が「読めない」状態は、保存先の表が設計メモに
///    書かれていないので、CareSupport の care.setting と同じ形の orders.setting（tenant_id・key・value jsonb）を推測して、管理用の接続で値を壊して作る
///    （MakeOverdueSettingUnreadableAsync。保存先が違えば、この1か所を合わせる）。
/// V6 記録の 200 の本文の項目名は決まっていないので、版の番号・中身は DB（orders.next_visit_guide_version）と目安の読みで確かめる。changed だけは 6.2 の名前で読む。
/// V7 拒否の記録は、監査の成否が denied の行か access.authorization_denial の行が増えることで見る（検査の指示の試験と同じ）。
/// 架空のデータだけ（「試験　一郎」など）。
/// </summary>
public abstract class Issue539NextVisitTestBase : Issue532LabTestBase
{
    protected const string Unbooked = "/api/next-visit-guides/unbooked";
    protected const string Appt = "/api/appointments";
    protected const string OverdueKey = "orders.next_visit_guide.overdue_after_days";

    /// <summary>一覧の condition.rules（7.1 のとおり、順も同じ）。</summary>
    protected static readonly string[] Rules =
    [
        "latest_guide_per_patient", "same_day_set_over_withdrawn", "appointment_after_guide_visit_date",
        "noshow_counts_as_booked", "visited_appointment_not_counted", "any_appointment_kind",
    ];

    protected static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly string[] VisitedStatuses = ["arrived", "fulfilled"];

    protected static string D(DateOnly date) => date.ToString("yyyy-MM-dd", Inv);

    protected static DateOnly ParseD(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", Inv);

    protected static string GuidePath(string encounterId) => $"{Enc}/{encounterId}/next-visit-guide";

    // ---------- 準備 ----------

    /// <summary>準備の医療機関と、サーバーの今日（予約の一覧の serverToday。一覧の serverToday と同じ時計の前提）。</summary>
    protected sealed record Nv(Setup S, DateOnly Today);

    protected async Task<Nv> NvAsync(string code = "kakuu-01", string name = "架空第一クリニック")
    {
        var s = await SetUpReceptionAsync(code, name);
        return new Nv(s, await TodayAsync(s.Clerk));
    }

    protected static async Task<DateOnly> TodayAsync(Browser browser)
    {
        var response = await browser.GetAsync(Appt);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return ParseD((string)(await JsonOf(response))!["serverToday"]!);
    }

    private static readonly (string Name, string Kana)[] DistinctNames =
    [
        ("試験　一郎", "シケン　イチロウ"), ("試験　二郎", "シケン　ジロウ"), ("試験　三郎", "シケン　サブロウ"), ("試験　四郎", "シケン　シロウ"),
        ("試験　五郎", "シケン　ゴロウ"), ("試験　六郎", "シケン　ロクロウ"), ("試験　七郎", "シケン　シチロウ"), ("試験　八郎", "シケン　ハチロウ"),
        ("試験　九郎", "シケン　クロウ"), ("試験　十郎", "シケン　ジュウロウ"), ("試験　花子", "シケン　ハナコ"), ("試験　月子", "シケン　ツキコ"),
    ];

    /// <summary>名前・読み・生年月日がほかと重ならない架空の患者（同じ読みの候補が出ないように）。i は 0〜11。</summary>
    protected static JsonObject DistinctPerson(int i) => new()
    {
        ["name"] = DistinctNames[i].Name,
        ["nameKana"] = DistinctNames[i].Kana,
        ["birthDate"] = new DateOnly(1950, 1, 10).AddDays(397 * i).ToString("yyyy-MM-dd", Inv),
        ["sex"] = i % 2 == 0 ? "male" : "female",
        ["postalCode"] = "1000001",
        ["address"] = "架空県架空市9-9-9",
        ["phone"] = $"000-9999-{i:D4}",
        ["duplicateDecision"] = null,
    };

    protected static async Task<string> PatientAsync(Setup s, int i) => (await RegisterOkAsync(s.Clerk, DistinctPerson(i))).Id;

    /// <summary>
    /// 受付を作り、診療日を今日から offsetDays だけずらす（0 ならずらさない）。同じ患者の同じ日の2つ目の受付は sameDay を真にする
    /// （受付の作成は今日の日付で同じ日の判定をするので、ずらした受付どうしは同じ日の理由が要らない。今日の2つ目のときだけ要る）。
    /// </summary>
    protected async Task<string> EncounterAtAsync(Setup s, string patientId, int offsetDays, Guid? department = null, bool sameDayToday = false)
    {
        var body = CreateBody(patientId, s, department ?? s.Diabetes, sameDayReason: sameDayToday ? "架空の理由：同じ日の別の科" : null);
        var encounterId = await CreateOkAsync(s.Clerk, body);
        if (offsetDays != 0) await ShiftServiceDateAsync(encounterId, offsetDays);
        return encounterId;
    }

    protected async Task<DateOnly> ServiceDateInDbAsync(string encounterId) =>
        (DateOnly)(await ScalarAdminAsync("SELECT service_date FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(encounterId))))!;

    // ---------- 目安の口（6.2・6.3・7.1） ----------

    /// <summary>記録・変更の本文（6.2）。targetDate・intervalCount は null のとき項目を省く。</summary>
    protected static JsonObject GuideBody(string patientId, int? expectedVersionNumber, string basis, DateOnly? targetDate = null, int? intervalCount = null,
        string? memo = null, Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["expectedVersionNumber"] = expectedVersionNumber,
            ["basis"] = basis,
        };
        if (targetDate is not null) body["targetDate"] = D(targetDate.Value);
        if (intervalCount is not null) body["intervalCount"] = intervalCount;
        if (memo is not null) body["memo"] = memo;
        return body;
    }

    protected static Task<HttpResponseMessage> PutGuideAsync(Browser browser, string encounterId, JsonObject body) =>
        browser.SendAsync(HttpMethod.Put, GuidePath(encounterId), body);

    protected static Task<HttpResponseMessage> RemoveGuideAsync(Browser browser, string encounterId, string patientId, int? expectedVersionNumber,
        string cause, string? reason = null, Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["expectedVersionNumber"] = expectedVersionNumber,
            ["cause"] = cause,
        };
        if (reason is not null) body["reason"] = reason;
        return browser.PostAsync($"{GuidePath(encounterId)}/remove", body);
    }

    protected static Task<HttpResponseMessage> ReadGuideAsync(Browser browser, string encounterId, string patientId) =>
        browser.GetAsync($"{GuidePath(encounterId)}?patientId={Uri.EscapeDataString(patientId)}");

    protected static async Task<JsonNode> ReadGuideOkAsync(Browser browser, string encounterId, string patientId)
    {
        var response = await ReadGuideAsync(browser, encounterId, patientId);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"目安の読みが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        return (await JsonOf(response))!;
    }

    /// <summary>その受付の目安の今の版の番号（DB。なければ null）。</summary>
    protected async Task<int?> CurrentVersionAsync(string encounterId)
    {
        var value = await ScalarAdminAsync("""
            SELECT max(v.version_number) FROM orders.next_visit_guide_version v
            JOIN orders.next_visit_guide g ON g.tenant_id = v.tenant_id AND g.id = v.guide_id
            WHERE g.encounter_id = @e
            """, ("e", Guid.Parse(encounterId)));
        return value is null ? null : Convert.ToInt32(value, Inv);
    }

    /// <summary>その受付の目安の今の版の種類（"set"・"removed"）と取り除きの理由の種類（DB）。</summary>
    protected async Task<string?> CurrentKindAsync(string encounterId) =>
        (string?)await ScalarAdminAsync("""
            SELECT v.kind || coalesce(':' || v.removal_cause, '') FROM orders.next_visit_guide_version v
            JOIN orders.next_visit_guide g ON g.tenant_id = v.tenant_id AND g.id = v.guide_id
            WHERE g.encounter_id = @e ORDER BY v.version_number DESC LIMIT 1
            """, ("e", Guid.Parse(encounterId)));

    /// <summary>医師が目安を記録・変更する（今の版の番号を DB から読んで送る）。200 を確かめ、記録の後の今の版の番号を返す。</summary>
    protected async Task<int> SetGuideOkAsync(Browser physician, string encounterId, string patientId, string basis = "date", DateOnly? targetDate = null,
        int? intervalCount = null, string? memo = null)
    {
        var expected = await CurrentVersionAsync(encounterId);
        var response = await PutGuideAsync(physician, encounterId, GuideBody(patientId, expected, basis, targetDate, intervalCount, memo));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"目安の記録が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        return (await CurrentVersionAsync(encounterId))!.Value;
    }

    /// <summary>目安の日（date）で記録する。受付の診療日より後の日を渡す。</summary>
    protected Task<int> SetDateGuideOkAsync(Browser physician, string encounterId, string patientId, DateOnly targetDate, string? memo = null) =>
        SetGuideOkAsync(physician, encounterId, patientId, "date", targetDate, null, memo);

    protected async Task RemoveGuideOkAsync(Browser physician, string encounterId, string patientId, string cause, string? reason = null)
    {
        var expected = await CurrentVersionAsync(encounterId);
        var response = await RemoveGuideAsync(physician, encounterId, patientId, expected, cause, reason);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"目安の取り除きが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
    }

    // ---------- 一覧（6.8） ----------

    protected static Task<HttpResponseMessage> UnbookedAsync(Browser browser) => browser.GetAsync(Unbooked);

    protected static async Task<JsonNode> UnbookedOkAsync(Browser browser)
    {
        var response = await UnbookedAsync(browser);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"一覧が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        return (await JsonOf(response))!;
    }

    protected static JsonArray RowsOf(JsonNode list) => list["rows"]!.AsArray();

    /// <summary>その患者の行（なければ null）。同じ患者が2行出ないことも確かめる（一覧は患者ごと。6.7）。</summary>
    protected static JsonNode? UnbookedRow(JsonNode list, string patientId)
    {
        var rows = RowsOf(list).Where(r => (string?)r!["patientId"] == patientId).ToList();
        Assert.True(rows.Count <= 1, $"一覧に同じ患者の行が {rows.Count} 行ある（患者ごとに1行のはず）");
        return rows.SingleOrDefault();
    }

    /// <summary>一覧の行の要点（区分・基にする目安の受付・目安の日）。期待の値と1行で比べるための形。</summary>
    protected static string? Summary(JsonNode? row) =>
        row is null ? null : $"{(string?)row["category"]}|{(string?)row["encounterId"]}|{(string?)row["targetDate"]}";

    protected static string Expect(string category, string encounterId, DateOnly targetDate) => $"{category}|{encounterId}|{D(targetDate)}";

    // ---------- 受付一覧・受付1件（6.5） ----------

    protected static async Task<JsonNode> EncounterRowAsync(Browser browser, string encounterId) => await GetEncounterAsync(browser, encounterId);

    // ---------- 予約（予約の表は管理用の接続で入れ、状態の移り変わりは既存の API） ----------

    /// <summary>予約済みの予約を入れる（AppointmentTestBase.SeedBookedAsync と同じ形）。</summary>
    protected async Task<string> SeedBookedAsync(Setup s, string patientId, DateOnly date, string time = "09:00", string kind = "consultation")
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        await Exec("INSERT INTO reception.appointment (id, tenant_id, patient_id, created_by, identity_link_acknowledged, create_request_id) VALUES (@i, @t, @p, @by, false, gen_random_uuid())",
            ("i", id), ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("by", s.ClerkStaffId));
        await Exec("INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time, " +
                   "duration_minutes, department_id, attending_physician, kind, memo, changed_by) " +
                   "VALUES (gen_random_uuid(), @t, @i, 1, NULL, NULL, 'booked', 'created', @d, @time::time, 15, @dep, @ph, @k, NULL, @by)",
            ("t", s.Tenant.Id), ("i", id), ("d", date), ("time", time), ("dep", s.Diabetes), ("ph", s.PhysicianStaff.StaffId), ("k", kind), ("by", s.ClerkStaffId));
        await Exec("INSERT INTO reception.appointment_state (tenant_id, appointment_id, status, service_date, last_sequence, updated_at) VALUES (@t, @i, 'booked', @d, 1, now())",
            ("t", s.Tenant.Id), ("i", id), ("d", date));
        await tx.CommitAsync(Ct);
        return id.ToString();
    }

    protected async Task<int> ApptSequenceAsync(string appointmentId) =>
        Convert.ToInt32(await ScalarAdminAsync("SELECT last_sequence FROM reception.appointment_state WHERE appointment_id = @i", ("i", Guid.Parse(appointmentId))), Inv);

    protected async Task<string?> ApptStatusAsync(string appointmentId) =>
        (string?)await ScalarAdminAsync("SELECT status FROM reception.appointment_state WHERE appointment_id = @i", ("i", Guid.Parse(appointmentId)));

    protected async Task CancelApptOkAsync(Setup s, string appointmentId, string patientId, string cancelReasonKind = "patient_request")
    {
        var response = await s.Clerk.PostAsync($"{Appt}/{appointmentId}/cancel", new JsonObject
        {
            ["patientId"] = patientId, ["expectedSequence"] = await ApptSequenceAsync(appointmentId), ["cancelReasonKind"] = cancelReasonKind, ["reason"] = null,
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"予約の取り消しが {(int)response.StatusCode}");
        Assert.Equal("cancelled", await ApptStatusAsync(appointmentId));
    }

    protected async Task NoShowOkAsync(Setup s, string appointmentId, string patientId)
    {
        var response = await s.Clerk.PostAsync($"{Appt}/{appointmentId}/no-show", new JsonObject
        {
            ["patientId"] = patientId, ["expectedSequence"] = await ApptSequenceAsync(appointmentId),
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"来院せずが {(int)response.StatusCode}");
        Assert.Equal("noshow", await ApptStatusAsync(appointmentId));
    }

    /// <summary>今日の予約から受付を作る（来院。予約は今日の 00:00 で入れておく）。受付の ID を返す。</summary>
    protected async Task<string> ArriveOkAsync(Setup s, string patientId, string appointmentId)
    {
        var body = CreateBody(patientId, s, s.Diabetes);
        body["appointmentId"] = appointmentId;
        body["revertNoShow"] = false;
        var encounterId = await CreateOkAsync(s.Clerk, body);
        Assert.Contains(await ApptStatusAsync(appointmentId), VisitedStatuses);
        return encounterId;
    }

    protected static async Task CancelEncounterOkAsync(Setup s, string encounterId, string patientId)
    {
        var response = await CancelAsync(s.Clerk, encounterId, patientId, "架空の理由：受付の取り違え");
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"受付の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
    }

    /// <summary>予約の作成の本文（予約メモ 7.1。AppointmentTestBase.ApptBody と同じ項目）。sourceEncounterId は送るときだけ足す（6.6）。</summary>
    protected static JsonObject ApptBody(string patientId, Setup s, DateOnly date, string? sourceEncounterId = null, string time = "10:00",
        string kind = "consultation", Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["serviceDate"] = D(date),
            ["startTime"] = time,
            ["durationMinutes"] = 15,
            ["departmentId"] = s.Diabetes.ToString(),
            ["attendingPhysician"] = s.PhysicianStaff.StaffId.ToString(),
            ["kind"] = kind,
            ["memo"] = null,
            ["sameDayAcknowledged"] = false,
            ["identityLinkAcknowledged"] = false,
        };
        if (sourceEncounterId is not null) body["sourceEncounterId"] = sourceEncounterId;
        return body;
    }

    // ---------- 設定（V5） ----------

    protected async Task<Browser> AdminAsync(Setup s) =>
        (await LoginStaffAsync(s.Tenant, "test-user-90", "試験 管理者", Role.Admin)).Browser;

    protected async Task SetOverdueAsync(Setup s, int days)
    {
        var admin = await AdminAsync(s);
        var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(OverdueKey), new JsonObject
        {
            ["value"] = days, ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "架空の理由：試験の設定",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"設定 {OverdueKey} の変更が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
    }

    /// <summary>設定の保存値を、定義に合わない値に壊す（推測 V5。保存先の表が違えば、ここだけを合わせる）。</summary>
    protected async Task MakeOverdueSettingUnreadableAsync(Setup s)
    {
        await SetOverdueAsync(s, 14);
        Assert.Equal(1, await CountAsync("WITH u AS (UPDATE orders.setting SET value = '\"not-a-number\"'::jsonb WHERE tenant_id = @t AND key = @k RETURNING 1) SELECT count(*) FROM u",
            ("t", s.Tenant.Id), ("k", OverdueKey)));
    }

    // ---------- DB を数える ----------

    protected async Task<(long Guides, long Versions)> GuideRowsOfPatientAsync(string patientId)
    {
        var p = Guid.Parse(patientId);
        return (
            await CountAsync("SELECT count(*) FROM orders.next_visit_guide WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.next_visit_guide_version WHERE patient_id = @p", ("p", p)));
    }

    protected async Task<(long Guides, long Versions)> GuideRowsOfTenantAsync(TestTenant tenant) => (
        await CountAsync("SELECT count(*) FROM orders.next_visit_guide WHERE tenant_id = @t", ("t", tenant.Id)),
        await CountAsync("SELECT count(*) FROM orders.next_visit_guide_version WHERE tenant_id = @t", ("t", tenant.Id)));

    /// <summary>拒否の記録の数（推測 V7）：監査の denied の行と、認可の拒否の行。</summary>
    protected async Task<long> DenialsAsync(TestTenant tenant) =>
        await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND outcome = 'denied'", ("t", tenant.Id))
        + await CountAsync("SELECT count(*) FROM access.authorization_denial");

    protected Task<long> AuditCountAsync(TestTenant tenant, string action, string? patientId = null) =>
        patientId is null
            ? CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome <> 'denied'", ("t", tenant.Id), ("a", action))
            : CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome <> 'denied' AND patient_id = @p",
                ("t", tenant.Id), ("a", action), ("p", Guid.Parse(patientId)));

    protected static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{code} のはずが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        Assert.Equal(ProblemOf(code), await ProblemTypeAsync(response));
    }

    protected async Task<(Browser Browser, TestStaff Staff)> RoleAsync(Setup s, Role role, int n) =>
        await LoginStaffAsync(s.Tenant, $"test-user-{n}", $"試験 職員{n}", role);
}
