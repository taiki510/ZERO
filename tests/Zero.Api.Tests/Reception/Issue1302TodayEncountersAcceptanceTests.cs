using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 患者ごとの今日の受付を読む口 GET /api/patients/{patientId}/encounters/today（#1302、リスクA）の受入試験。
/// 実装より先に、実装者とは別に qa が書いた（口がまだないので Status=Pending の試験は落ちる。実装の PR で Pending を外す）。
/// 設計メモ：docs/specs/patient-today-encounters.md 4節（応答・失敗）・5節（分離・認可・監査）・10.1 の TE-1〜TE-10。試験の名前の頭の TE の番号はその表。
/// 応答の項目名・符号・監査の対象の種類（patient_today_encounters）は設計メモのまま。推測したのは、拒否の記録の操作の名前（access.authorization_denial.operation = appointment.manage.view）だけ。
/// 口の一覧（Patients/Issue87PatientsSecurityTests.cs）と分離の事例（TenantIsolation/ReceptionCases.cs）は、口ができる前に足すと Pending でない試験が落ちるので、実装の PR で足す（10.2）。
/// 架空の患者だけを使う。
/// </summary>
[Trait("Issue", "1302")]
[Trait("Status", "Pending")]
public sealed class Issue1302TodayEncountersAcceptanceTests : Issue545Base
{
    private const string TargetType = "patient_today_encounters";
    private const string FollowUp = "result_followup";
    private const string SecondReason = "架空の理由：同じ日の二つ目の受付Q";
    private const string CancelReason = "架空の理由：受付の取消R";

    private static string TodayPath(string patientId, string? reason = null) =>
        $"{Api}/{patientId}/encounters/today" + (reason is null ? "" : $"?accessReason={reason}");

    private static Task<HttpResponseMessage> TodayAsync(Browser browser, string patientId, string? reason = null) => browser.GetAsync(TodayPath(patientId, reason));

    private static async Task<JsonNode> TodayOkAsync(Browser browser, string patientId, string? reason = null) =>
        await OkJsonAsync(await TodayAsync(browser, patientId, reason), "今日の受付の読み");

    private static JsonArray ItemsOf(JsonNode today) => today["items"]!.AsArray();

    private static string[] IdsOf(JsonNode today) => [.. ItemsOf(today).Select(i => (string)i!["encounterId"]!)];

    private static string[] KeysOf(JsonNode node) => [.. node.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal)];

    private async Task<long> CountAsync(string sql, params (string Name, object Value)[] parameters) =>
        Convert.ToInt64(await ScalarAdminAsync(sql, parameters), CultureInfo.InvariantCulture);

    /// <summary>この口の閲覧の記録の件数（対象の種類で見分ける）。</summary>
    private Task<long> ViewsAsync(TestTenant tenant, string action, string outcome) =>
        CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = @a AND outcome = @o AND target_type = @k",
            ("t", tenant.Id), ("a", action), ("o", outcome), ("k", TargetType));

    /// <summary>この口の、行為と成否ごとの4つの件数（受付あり・受付なし × 成功・拒否）。</summary>
    private async Task<long[]> ViewCountsAsync(TestTenant tenant) =>
    [
        await ViewsAsync(tenant, "patient.viewed", "succeeded"),
        await ViewsAsync(tenant, "patient.viewed_without_appointment", "succeeded"),
        await ViewsAsync(tenant, "patient.viewed", "denied"),
        await ViewsAsync(tenant, "patient.viewed_without_appointment", "denied"),
    ];

    private Task<long> DenialsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t AND operation = 'appointment.manage.view'", ("t", tenant.Id));

    private Task<long> AllAuditAsync(TestTenant tenant) => CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", tenant.Id));

    private async Task AcceptedAtAsync(string encounterId, string sqlExpression) =>
        Assert.Equal(1L, await ScalarAdminAsync($"WITH u AS (UPDATE reception.encounter SET accepted_at = {sqlExpression} WHERE id = @e RETURNING 1) SELECT count(*) FROM u",
            ("e", Guid.Parse(encounterId))));

    private Task<object?> AcceptedAtOfAsync(string encounterId) =>
        ScalarAdminAsync("SELECT accepted_at FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(encounterId)));

    private async Task<string> TokyoTodayAsync() => (string)(await ScalarAdminAsync("SELECT to_char(now() AT TIME ZONE 'Asia/Tokyo', 'YYYY-MM-DD')"))!;

    private static async Task CancelOkAsync(Setup s, string encounterId, string patientId) =>
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, encounterId, patientId, CancelReason)).StatusCode);

    // ───────────── TE-1〜TE-3：中身と、状態の移り変わり、患者と日の絞り込み ─────────────

    [Fact]
    [Trait("Req", "REQ-103")]
    [Trait("Req", "REQ-105")]
    public async Task TE1_an_accepted_patient_returns_time_department_physician_kind_and_status_and_the_status_follows_preinterview_examination_and_finalization()
    {
        var s = await SetUpReceptionAsync();
        var nurse = await NurseOfAsync(s);
        var (e, p) = await AcceptedAsync(s, 1);

        var today = await TodayOkAsync(s.Clerk, p);
        Assert.Equal(p, (string)today["patientId"]!);
        Assert.Equal(await TokyoTodayAsync(), (string)today["serviceDate"]!);
        var item = Assert.Single(ItemsOf(today))!;
        Assert.Equal(e, (string)item["encounterId"]!);
        Assert.Equal((DateTime)(await AcceptedAtOfAsync(e))!, item["acceptedAt"]!.GetValue<DateTimeOffset>().UtcDateTime);
        Assert.Equal(s.Internal.ToString(), (string)item["department"]!["id"]!);
        Assert.Equal("01", (string)item["department"]!["code"]!);
        Assert.Equal("内科", (string)item["department"]!["name"]!);
        Assert.Equal(s.PhysicianStaff.StaffId.ToString(), (string)item["attendingPhysician"]!["staffId"]!);
        Assert.Equal("架空 医師一", (string)item["attendingPhysician"]!["displayName"]!);
        Assert.Equal("first", (string)item["visitKind"]!);
        Assert.Equal("accepted", (string)item["status"]!);
        Assert.True(item.AsObject().ContainsKey("appointmentId"));
        Assert.Null(item["appointmentId"]);

        async Task<string> Status() => (string)Assert.Single(ItemsOf(await TodayOkAsync(s.Clerk, p)))!["status"]!;
        await PreExamineAsync(nurse, e, p);
        Assert.Equal("pre_examined", await Status());
        await StartOkAsync(s.Physician, e, p);
        Assert.Equal("in_examination", await Status());
        await FinishAsync(s.Physician, e, p);
        Assert.Equal("examination_finished", await Status());
    }

    [Fact]
    [Trait("Req", "REQ-103")]
    public async Task TE1_an_encounter_made_from_an_appointment_returns_that_appointment_id()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Distinct(1));
        var booked = await s.Clerk.PostAsync("/api/appointments", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p.Id, ["serviceDate"] = await TokyoTodayAsync(), ["startTime"] = "10:00", ["durationMinutes"] = 15,
            ["departmentId"] = s.Internal.ToString(), ["attendingPhysician"] = s.PhysicianStaff.StaffId.ToString(), ["kind"] = "consultation", ["memo"] = null,
            ["sameDayAcknowledged"] = false, ["identityLinkAcknowledged"] = false,
        });
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var appointmentId = (string)(await JsonOf(booked))!["appointmentId"]!;
        var body = CreateBody(p.Id, s);
        body["appointmentId"] = appointmentId;
        body["revertNoShow"] = false;
        var fromAppointment = await CreateOkAsync(s.Clerk, body);
        var walkIn = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s, s.Diabetes));

        var items = ItemsOf(await TodayOkAsync(s.Clerk, p.Id));
        Assert.Equal(2, items.Count);
        Assert.Equal(appointmentId, (string?)items.Single(i => (string)i!["encounterId"]! == fromAppointment)!["appointmentId"]);
        Assert.Null(items.Single(i => (string)i!["encounterId"]! == walkIn)!["appointmentId"]);
    }

    [Fact]
    [Trait("Req", "REQ-103")]
    public async Task TE2_two_departments_come_back_in_order_of_acceptance_with_their_own_department_and_physician()
    {
        var s = await SetUpReceptionAsync();
        var second = await CreateStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        var (madeFirst, p) = await AcceptedAsync(s, 1);
        var madeSecond = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes, "return", physician: second.StaffId));
        // 作った順と受付時刻の順を逆にする（作った順・ID の順で返しても落ちるように、入れ替えて2度見る）
        await AcceptedAtAsync(madeSecond, "(SELECT accepted_at - interval '1 minute' FROM reception.encounter WHERE id = '" + Guid.Parse(madeFirst) + "')");

        var items = ItemsOf(await TodayOkAsync(s.Clerk, p));
        Assert.Equal([madeSecond, madeFirst], items.Select(i => (string)i!["encounterId"]!));
        Assert.Equal(["糖尿病内科", "内科"], items.Select(i => (string)i!["department"]!["name"]!));
        Assert.Equal(["架空 医師二", "架空 医師一"], items.Select(i => (string)i!["attendingPhysician"]!["displayName"]!));
        Assert.Equal(["return", "first"], items.Select(i => (string)i!["visitKind"]!));

        await AcceptedAtAsync(madeSecond, "(SELECT accepted_at + interval '1 minute' FROM reception.encounter WHERE id = '" + Guid.Parse(madeFirst) + "')");
        Assert.Equal([madeFirst, madeSecond], IdsOf(await TodayOkAsync(s.Clerk, p)));
        // 受付時刻が同じなら受付 ID の順（uuid の並び）
        await AcceptedAtAsync(madeSecond, "(SELECT accepted_at FROM reception.encounter WHERE id = '" + Guid.Parse(madeFirst) + "')");
        Assert.Equal(new[] { madeFirst, madeSecond }.Order(StringComparer.Ordinal), IdsOf(await TodayOkAsync(s.Clerk, p)));
    }

    [Fact]
    [Trait("Req", "REQ-103")]
    public async Task TE2_a_cancelled_encounter_comes_back_as_cancelled_beside_the_live_one_and_no_reason_is_returned()
    {
        var s = await SetUpReceptionAsync();
        var (cancelled, p) = await AcceptedAsync(s, 1);
        await CancelOkAsync(s, cancelled, p);
        var live = await CreateOkAsync(s.Clerk, CreateBody(p, s));
        var again = await CreateOkAsync(s.Clerk, CreateBody(p, s, sameDayReason: SecondReason)); // 同じ診療科の二つ目（理由つき）

        var response = await TodayAsync(s.Clerk, p);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var status = ItemsOf(JsonNode.Parse(text)!).ToDictionary(i => (string)i!["encounterId"]!, i => (string)i!["status"]!);
        Assert.Equal(new Dictionary<string, string> { [cancelled] = "cancelled", [live] = "accepted", [again] = "accepted" }, status);
        Assert.DoesNotContain(CancelReason, text, StringComparison.Ordinal);
        Assert.DoesNotContain(SecondReason, text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-103")]
    public async Task TE3_another_patients_encounter_and_the_same_patients_yesterday_encounter_are_not_mixed_in()
    {
        var s = await SetUpReceptionAsync();
        var (yesterday, p1) = await AcceptedAsync(s, 1);
        await MoveToPastAsync(yesterday);
        var (other, p2) = await AcceptedAsync(s, 2);
        var none = ItemsOf(await TodayOkAsync(s.Clerk, p1));
        Assert.Empty(none); // 昨日の受付しかなければ 200 で空

        var mine = await CreateOkAsync(s.Clerk, CreateBody(p1, s, s.Diabetes));
        Assert.Equal([mine], IdsOf(await TodayOkAsync(s.Clerk, p1)));
        var ofOther = await TodayOkAsync(s.Clerk, p2);
        Assert.Equal(p2, (string)ofOther["patientId"]!);
        Assert.Equal([other], IdsOf(ofOther));
    }

    // ───────────── TE-4・TE-5・TE-7：別の医療機関、権限がない、入力の誤り、開く理由 ─────────────

    [Fact]
    [Trait("Req", "NFR-007")]
    public async Task TE4_a_patient_of_another_tenant_and_a_nonexistent_patient_give_the_same_404_and_leave_no_view_record_in_either_tenant()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (encounterOfB, patientOfB) = await AcceptedAsync(b, 1); // B では今日の受付がある
        Assert.Equal([encounterOfB], IdsOf(await TodayOkAsync(b.Clerk, patientOfB))); // B の職員には出る（場面が空でないこと）
        var before = (A: await ViewCountsAsync(a.Tenant), B: await ViewCountsAsync(b.Tenant), All: await AllAuditAsync(a.Tenant));

        foreach (var reason in new[] { null, FollowUp })
        {
            var foreign = await TodayAsync(a.Clerk, patientOfB, reason);
            var missing = await TodayAsync(a.Clerk, Guid.NewGuid().ToString(), reason);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            var (left, right) = (await foreign.Content.ReadAsStringAsync(Ct), await missing.Content.ReadAsStringAsync(Ct));
            // 口がまだないときの 404 と取り違えないよう、中身のある決まった本文（NotFoundResults）であることも見る
            Assert.Equal(404, (int)JsonNode.Parse(left)!["status"]!);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(left, right), "別の医療機関の患者の 404 が、存在しない患者と違う本文");
            Assert.DoesNotContain(encounterOfB, left, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(patientOfB, left, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(before.A, await ViewCountsAsync(a.Tenant));
        Assert.Equal(before.B, await ViewCountsAsync(b.Tenant));
        Assert.Equal(before.All, await AllAuditAsync(a.Tenant));
    }

    [Fact]
    [Trait("Req", "NFR-011")]
    public async Task TE5_physician_nurse_and_clerk_can_read_and_dietitian_and_admin_get_403_with_one_denial_each_and_the_403_does_not_tell_whether_an_encounter_exists()
    {
        var s = await SetUpReceptionAsync();
        var nurse = await NurseOfAsync(s);
        var dietitian = await DietitianOfAsync(s);
        var admin = await LoginAsync(s.Tenant, "test-admin-51", "架空 管理一", Role.Admin);
        var (e, p) = await AcceptedAsync(s, 1);
        foreach (var browser in new[] { s.Physician, nurse, s.Clerk }) Assert.Equal([e], IdsOf(await TodayOkAsync(browser, p)));

        var views = await ViewCountsAsync(s.Tenant);
        foreach (var browser in new[] { dietitian, admin })
        {
            var denials = await DenialsAsync(s.Tenant);
            var denied = await TodayAsync(browser, p);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal(denials + 1, await DenialsAsync(s.Tenant));
            var text = await denied.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("access-reason-required", text, StringComparison.Ordinal); // 理由を選べば読める 403 ではない
            var missing = await TodayAsync(browser, Guid.NewGuid().ToString()); // 権限を先に見るので、患者がいなくても同じ 403
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(text, await missing.Content.ReadAsStringAsync(Ct)));
        }

        Assert.Equal(views, await ViewCountsAsync(s.Tenant)); // 閲覧の記録は残らない
    }

    [Fact]
    [Trait("Req", "NFR-011")]
    public async Task TE5_an_unauthenticated_request_gets_401_and_no_encounter()
    {
        var s = await SetUpReceptionAsync();
        var (e, p) = await AcceptedAsync(s, 1);
        var response = await TodayAsync(NewBrowser(), p);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain(e, await response.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task TE7_with_the_reason_setting_a_patient_without_a_live_encounter_today_needs_a_reason_and_neither_403_nor_400_tells_what_was_found()
    {
        var s = await SetUpReceptionAsync();
        var none = await RegisterOkAsync(s.Clerk, Distinct(1));
        var (cancelled, onlyCancelled) = await AcceptedAsync(s, 2);
        await CancelOkAsync(s, cancelled, onlyCancelled);
        var (live, accepted) = await AcceptedAsync(s, 3);
        await EnableAccessReasonRequiredAsync(s.Tenant);

        Assert.Equal([live], IdsOf(await TodayOkAsync(s.Clerk, accepted))); // 今日の受付があれば理由は要らない
        var bodies = new List<string>();
        foreach (var patient in new[] { none.Id, onlyCancelled }) // 取消した受付だけは「今日の受付がない」
        {
            var before = await ViewCountsAsync(s.Tenant);
            var noReason = await TodayAsync(s.Clerk, patient);
            Assert.Equal(HttpStatusCode.Forbidden, noReason.StatusCode);
            var text = await noReason.Content.ReadAsStringAsync(Ct);
            Assert.Equal("urn:zero:problem:access-reason-required", (string?)JsonNode.Parse(text)!["type"]);
            bodies.Add(text);
            Assert.Equal([before[0], before[1], before[2], before[3] + 1], await ViewCountsAsync(s.Tenant)); // 拒否が1件だけ残る

            var bad = await TodayAsync(s.Clerk, patient, "curiosity");
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            bodies.Add(await bad.Content.ReadAsStringAsync(Ct));
            Assert.Equal([before[0], before[1]], (await ViewCountsAsync(s.Tenant))[..2]); // 誤った符号では閲覧の成功は残らない

            var ok = await TodayOkAsync(s.Clerk, patient, FollowUp);
            Assert.Equal(patient == none.Id ? [] : [cancelled], IdsOf(ok));
            Assert.Equal([before[0], before[1] + 1], (await ViewCountsAsync(s.Tenant))[..2]);
        }

        // 受付が1件もない患者と、取消した受付がある患者で、403・400 の本文が同じ（読んだものの有無・件数を出さない）
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(bodies[0], bodies[2]), "403 の本文から、取消した受付の有無が分かる");
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(bodies[1], bodies[3]), "400 の本文から、取消した受付の有無が分かる");
        Assert.All(bodies, text => Assert.DoesNotContain(cancelled, text, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2L, await CountAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND outcome = 'succeeded' AND target_type = @k AND access_reason = @r", ("t", s.Tenant.Id), ("k", TargetType), ("r", FollowUp)));
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task TE7_a_malformed_patient_id_and_a_wrong_reason_code_are_400_even_for_a_patient_accepted_today()
    {
        var s = await SetUpReceptionAsync();
        var (e, p) = await AcceptedAsync(s, 1);
        var before = await ViewCountsAsync(s.Tenant);
        foreach (var path in new[] { $"{Api}/not-a-patient/encounters/today", TodayPath(p, "curiosity"), TodayPath(p, "EMERGENCY_CONTACT") })
        {
            var response = await s.Clerk.GetAsync(path);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{path.Replace(p, "p", StringComparison.Ordinal)} が {(int)response.StatusCode}");
            Assert.DoesNotContain(e, await response.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(before[..2], (await ViewCountsAsync(s.Tenant))[..2]);
    }

    // ───────────── TE-6・TE-8・TE-9：閲覧の監査、書けないとき、返さないもの ─────────────

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Req", "NFR-016")]
    public async Task TE6_each_read_leaves_exactly_one_view_record_for_the_patient_and_the_action_follows_whether_a_live_encounter_was_returned()
    {
        var s = await SetUpReceptionAsync();
        var none = await RegisterOkAsync(s.Clerk, Distinct(1));
        var (cancelled, onlyCancelled) = await AcceptedAsync(s, 2);
        await CancelOkAsync(s, cancelled, onlyCancelled);
        var (_, accepted) = await AcceptedAsync(s, 3);
        await CreateOkAsync(s.Clerk, CreateBody(accepted, s, s.Diabetes)); // 受付が2件でも閲覧は1件

        foreach (var (patient, action, count) in new[] { (none.Id, "patient.viewed_without_appointment", 0), (onlyCancelled, "patient.viewed_without_appointment", 1), (accepted, "patient.viewed", 2) })
        {
            var all = await AllAuditAsync(s.Tenant);
            Assert.Equal(count, ItemsOf(await TodayOkAsync(s.Clerk, patient)).Count);
            Assert.Equal(all + 1, await AllAuditAsync(s.Tenant)); // 1回の読みで1件だけ
            Assert.Equal(1L, await CountAsync(
                "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome = 'succeeded' AND patient_id = @p AND target_type = @k AND target_id = @i",
                ("t", s.Tenant.Id), ("a", action), ("p", Guid.Parse(patient)), ("k", TargetType), ("i", patient)));
        }
    }

    [Fact]
    [Trait("Req", "NFR-016")]
    public async Task TE8_when_the_view_cannot_be_recorded_no_encounter_is_returned_and_reading_again_afterwards_works()
    {
        var s = await SetUpReceptionAsync();
        var (e, p) = await AcceptedAsync(s, 1);
        var before = await ViewCountsAsync(s.Tenant);
        HttpResponseMessage response;
        await using (await HoldAuditLockAsync(s.Tenant)) response = await TodayAsync(s.Clerk, p);
        Assert.True(response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.InternalServerError, $"監査に書けないのに {(int)response.StatusCode}");
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(e, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("内科", text, StringComparison.Ordinal);
        Assert.Equal(before, await ViewCountsAsync(s.Tenant));
        Assert.Equal([e], IdsOf(await TodayOkAsync(s.Clerk, p)));
    }

    [Fact]
    [Trait("Req", "NFR-012")]
    public async Task TE9_the_response_has_only_the_designed_fields_and_neither_identity_reasons_nor_billing_and_the_log_has_no_patient_id()
    {
        var s = await SetUpReceptionAsync();
        var person = Distinct(1);
        var (name, kana, birth, phone) = ((string)person["name"]!, (string)person["nameKana"]!, (string)person["birthDate"]!, (string)person["phone"]!);
        var registered = await RegisterOkAsync(s.Clerk, person);
        var first = await CreateOkAsync(s.Clerk, CreateBody(registered.Id, s));
        await CreateOkAsync(s.Clerk, CreateBody(registered.Id, s, sameDayReason: SecondReason));
        await CancelOkAsync(s, first, registered.Id);
        Assert.Equal(name, (string)(await OpenAsync(s.Clerk, registered.Id))["name"]!); // 照らす値が、本当に登録した値であること

        var response = await TodayAsync(s.Clerk, registered.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var today = JsonNode.Parse(text)!;
        Assert.Equal(["items", "patientId", "serviceDate"], KeysOf(today));
        Assert.Equal(2, ItemsOf(today).Count);
        foreach (var item in ItemsOf(today))
        {
            Assert.Equal(["acceptedAt", "appointmentId", "attendingPhysician", "department", "encounterId", "status", "visitKind"], KeysOf(item!));
            Assert.Equal(["code", "id", "name"], KeysOf(item!["department"]!));
            Assert.Equal(["displayName", "staffId"], KeysOf(item["attendingPhysician"]!));
        }

        foreach (var value in new[] { name, kana, birth, phone, SecondReason, CancelReason, "not_submitted" }) Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        foreach (var line in Logs.Lines) Assert.DoesNotContain(SecondReason, line, StringComparison.Ordinal);
        AssertLogsDoNotContain(name, kana, phone);
    }

    // ───────────── TE-10：日付の境 ─────────────

    [Fact]
    [Trait("Req", "REQ-103")]
    public async Task TE10_at_the_tokyo_midnight_boundary_only_encounters_of_the_tokyo_today_come_back()
    {
        var s = await SetUpReceptionAsync();
        var (yesterday, p) = await AcceptedAsync(s, 1);
        await MoveToPastAsync(yesterday);
        await AcceptedAtAsync(yesterday, "((service_date + 1)::timestamp AT TIME ZONE 'Asia/Tokyo') - interval '1 second'"); // 昨日の 23:59:59（日本時間）
        var today = await CreateOkAsync(s.Clerk, CreateBody(p, s));
        await AcceptedAtAsync(today, "(service_date::timestamp AT TIME ZONE 'Asia/Tokyo')"); // 今日の 0:00:00（日本時間。協定世界時では前の日の 15:00）
        var tomorrow = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes));
        await MoveToPastAsync(tomorrow, -1);
        await AcceptedAtAsync(tomorrow, "(service_date::timestamp AT TIME ZONE 'Asia/Tokyo')");

        var read = await TodayOkAsync(s.Clerk, p);
        Assert.Equal([today], IdsOf(read));
        Assert.Equal(await TokyoTodayAsync(), (string)read["serviceDate"]!);
    }
}
