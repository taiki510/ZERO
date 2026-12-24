using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の記録の画面が要る API の受入試験（#1126、NG-17〜NG-22）。実装より先に qa が書いた。設計と推測した点は <see cref="Issue1126NutritionScreenTestBase"/>。
/// 書きかけの読み（NG-23・NG-24）と順番の試験は Issue1126NutritionDraftListsTests.cs。
/// </summary>
[Trait("Issue", "1126")]
[Trait("Status", "Pending")]
public sealed class Issue1126NutritionScreenApiTests : Issue1126NutritionScreenTestBase
{
    // ---------- NG-17：A1（7.2） ----------

    [Fact]
    [Trait("Req", "REQ-306")]
    [Trait("Hazard", "HZ-010")]
    public async Task NG17_the_encounter_of_the_records_list_has_only_the_six_fields_of_the_encounter_in_the_path_and_the_dietitian_can_read_it()
    {
        var c = await NgSetUpAsync();
        // 同じ患者の同じ日の2つ目の受付。診療科・担当・状態が違う
        var second = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S, department: c.S.Diabetes, physician: c.Physician2Staff.StaffId, sameDayReason: "架空の理由：同じ日の栄養指導の受付"));
        Assert.True((await StartAsync(c.Physician2, second, c.P1)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.Dietitian.GetAsync($"{Enc}/{c.E1}")).StatusCode); // 管理栄養士は受付の読みを使えないので、ここで読める必要がある

        foreach (var (encounter, department, physician, status) in new[]
                 {
                     (c.E1, "内科", c.S.PhysicianStaff.StaffId, "accepted"), (second, "糖尿病内科", c.Physician2Staff.StaffId, "in_examination"),
                 })
        {
            foreach (var browser in new[] { c.Dietitian, c.S.Physician, c.Nurse })
            {
                var before = await DbNowAsync();
                var (json, _) = await ReadOkAsync(ListNgAsync(browser, encounter));
                var after = await DbNowAsync();
                Assert.Equal(encounter, (string)json["encounterId"]!);
                Assert.Equal(c.P1, (string)json["patientId"]!);
                var e = Field(json, "encounter", "7.2 の応答");
                AssertKeys(EncounterKeys, e, "7.2 の encounter");
                AssertKeys(StaffKeys, e!["attendingPhysician"], "7.2 の encounter の担当");
                Assert.Equal(encounter, (string)e["encounterId"]!);
                Assert.Equal(Iso(await ServerTodayAsync(c.S.Clerk)), (string)e["serviceDate"]!);
                Assert.Equal(await EncounterAcceptedAtAsync(encounter), Time(e["acceptedAt"], "acceptedAt"));
                Assert.Equal(department, (string)e["departmentName"]!);
                Assert.Equal(physician.ToString(), (string)e["attendingPhysician"]!["staffId"]!);
                Assert.Equal(status, (string)e["status"]!);
                Assert.InRange(Time(Field(json, "serverNow", "7.2 の応答"), "serverNow"), before, after);
            }
        }
    }

    [Fact]
    [Trait("Req", "REQ-306-2")]
    public async Task NG17_draft_started_at_is_the_creation_time_and_never_moves_and_is_null_for_a_correction_whose_last_drafted_at_alone_moves()
    {
        var c = await NgSetUpAsync();
        var (recordId, revision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, null);
        var createdAt = await DbTimeAsync("SELECT created_at FROM records.clinical_record WHERE id = @r", ("r", Guid.Parse(recordId)));
        async Task<JsonNode> MineAsync() => Assert.Single(Rows(await ListNgOkAsync(c.Dietitian, c.E1), "myDrafts", "7.2 の応答"))!;

        var first = await MineAsync();
        Assert.Equal(createdAt, Time(Field(first, "draftStartedAt", "版1の下書き"), "draftStartedAt"));
        Assert.Equal(createdAt, Time(first["clinicalAt"], "clinicalAt")); // 「書き始めた時刻のまま」の判定が成り立つ（15.6）
        revision = await SaveNgOkAsync(c.Dietitian, recordId, await SaveBodyOnAsync(c.P1, c.E1, revision, "架空の聞き取り"));
        var saved = await MineAsync();
        Assert.Equal(createdAt, Time(saved["draftStartedAt"], "保存した後の draftStartedAt"));
        Assert.True(Time(saved["lastDraftedAt"], "lastDraftedAt") > createdAt);

        var version = await FinalizeNgOkAsync(c.Dietitian, recordId, c.P1, c.E1, revision);
        revision = await StartedCorrectionAsync(c.Dietitian, recordId, c.P1, c.E1, version);
        var correction = await MineAsync();
        Assert.Equal(2, (int)correction["versionNumber"]!);
        Assert.Null(Field(correction, "draftStartedAt", "訂正の下書き"));
        await SaveNgOkAsync(c.Dietitian, recordId, await SaveBodyOnAsync(c.P1, c.E1, revision, "訂正した聞き取り", "架空の理由"));
        var touched = await MineAsync();
        Assert.Null(Field(touched, "draftStartedAt", "保存した後の訂正の下書き"));
        Assert.True(Time(touched["lastDraftedAt"], "lastDraftedAt") > Time(correction["lastDraftedAt"], "lastDraftedAt"));

        // ほかの職員の下書きは、今までどおり recordId と書き手だけ（REQ-302 の4）
        var seen = await ListNgOkAsync(c.Dietitian2, c.E1);
        Assert.Empty(Rows(seen, "myDrafts", "同僚の読み"));
        AssertKeys(["author", "recordId"], Assert.Single(Rows(seen, "otherDrafts", "同僚の読み")), "同僚から見た下書き");
    }

    [Fact]
    [Trait("Req", "REQ-306-1")]
    [Trait("Hazard", "HZ-532")]
    public async Task NG17_NG21_two_requests_of_the_same_physician_are_told_apart_by_the_finalized_time_of_the_linked_request_in_every_reading()
    {
        var c = await NgSetUpAsync();
        var (r1, v1) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：一");
        var (r2, v2) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：二");
        var times = new Dictionary<string, DateTimeOffset> { [r1] = await RequestFinalizedAtAsync(v1), [r2] = await RequestFinalizedAtAsync(v2) };
        Assert.NotEqual(times[r1], times[r2]);
        var physician = c.S.PhysicianStaff.StaffId.ToString();
        var (second, secondVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, r2);
        var (none, noneVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null);
        var (draft, _) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, r1);

        var list = await ListNgOkAsync(c.Dietitian, c.E1);
        var finalized = Rows(list, "finalizedVersions", "7.2");
        AssertRequest(finalized.Single(r => (string)r!["recordId"]! == second)!["nutritionRequest"], r2, physician, times[r2], "7.2 の確定した記録");
        Assert.Null(Field(finalized.Single(r => (string)r!["recordId"]! == none), "nutritionRequest", "依頼なしの記録"));
        AssertRequest(Assert.Single(Rows(list, "myDrafts", "7.2"))!["nutritionRequest"], r1, physician, times[r1], "7.2 の下書き");

        var history = (await ReadOkAsync(HistoryOfAsync(c.Dietitian, c.P1))).Json;
        AssertRequest(HistoryRow(history, second)!["nutritionRequest"], r2, physician, times[r2], "時系列の行");
        AssertRequest(HistoryRow(history, draft)!["nutritionRequest"], r1, physician, times[r1], "時系列の下書きの行");
        Assert.Null(Field(HistoryRow(history, none), "nutritionRequest", "時系列の依頼なしの行"));
        AssertRequest((await ReadOkAsync(VersionsOfAsync(c.S.Physician, second))).Json["nutritionRequest"], r2, physician, times[r2], "版の一覧");
        AssertRequest((await ReadOkAsync(VersionOfAsync(c.S.Physician, second, secondVersion))).Json["nutritionRequest"], r2, physician, times[r2], "版の中身");
        Assert.Null(Field((await ReadOkAsync(VersionOfAsync(c.S.Physician, none, noneVersion))).Json, "nutritionRequest", "依頼なしの版の中身"));
    }

    [Fact]
    [Trait("Req", "REQ-306")]
    public async Task NG17_a_cancelled_encounter_is_returned_as_cancelled_with_its_voided_record()
    {
        var c = await NgSetUpAsync();
        var (recordId, version) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null);
        await VoidNgOkAsync(c.Dietitian, recordId, c.P1, c.E1, version);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(c.S.Clerk, c.E1, c.P1, "架空の理由")).StatusCode);

        var list = await ListNgOkAsync(c.Dietitian, c.E1);
        Assert.Equal("cancelled", (string)Field(list, "encounter", "取消の受付")!["status"]!);
        Assert.NotNull(Assert.Single(Rows(list, "finalizedVersions", "取消の受付"))!["voiding"]);
    }

    // ---------- NG-18：A2・A3（7.6 の linkable） ----------

    [Fact]
    [Trait("Req", "REQ-306-1")]
    [Trait("Hazard", "HZ-010")]
    public async Task NG18_encounters_are_this_patients_from_fourteen_days_ago_to_today_without_cancelled_ones_newest_first()
    {
        var c = await NgSetUpAsync();
        var today = await ServerTodayAsync(c.S.Clerk);
        var later = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S, department: c.S.Diabetes, physician: c.Physician2Staff.StaffId, sameDayReason: "架空の理由：同じ日の栄養指導の受付"));
        var fourteen = await OtherDayAsync(c.S, c.P1, -14);
        var fifteen = await OtherDayAsync(c.S, c.P1, -15);
        var cancelled = await SameDayEncounterAsync(c.S, c.P1);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(c.S.Clerk, cancelled, c.P1, "架空の理由")).StatusCode);
        var twinToday = c.E2;
        var twinEarlier = await OtherDayAsync(c.S, c.P2, -3);

        var before = await DbNowAsync();
        var (json, raw) = await ReadOkAsync(LinkableAsync(c.Dietitian, c.P1));
        var after = await DbNowAsync();
        Assert.Equal(c.P1, (string)json["patientId"]!);
        Assert.InRange(Time(Field(json, "serverNow", "linkable"), "serverNow"), before, after);
        var rows = Rows(json, "encounters", "linkable");
        Assert.Equal([later, c.E1, fourteen], Values(rows, "encounterId")); // 今日の2つ（受付時刻の新しい順）と14日前
        foreach (var row in rows)
        {
            AssertKeys(EncounterKeys, row, "linkable の encounters の行");
            AssertKeys(StaffKeys, row!["attendingPhysician"], "linkable の encounters の担当");
        }

        Assert.Equal([Iso(today), Iso(today), Iso(today.AddDays(-14))], Values(rows, "serviceDate"));
        Assert.Equal(("糖尿病内科", c.Physician2Staff.StaffId.ToString(), "accepted"),
            ((string)rows[0]!["departmentName"]!, (string)rows[0]!["attendingPhysician"]!["staffId"]!, (string)rows[0]!["status"]!));
        foreach (var (id, what) in new[] { (fifteen, "15日前の受付"), (cancelled, "取消した受付"), (twinToday, "同じ読みの別の患者の今日の受付"), (twinEarlier, "同じ読みの別の患者の前の受付"), (c.P2, "同じ読みの別の患者のID") })
            AssertAbsent(raw, id, what);
    }

    [Fact]
    [Trait("Req", "M3-09")]
    [Trait("Hazard", "HZ-516")]
    [Trait("Hazard", "HZ-010")]
    public async Task NG18_other_requests_count_the_unaccepted_and_the_cancelled_ones_by_their_own_conditions_without_ids_or_content()
    {
        var c = await NgSetUpAsync();
        var today = await ServerTodayAsync(c.S.Clerk);
        var old = await OtherDayAsync(c.S, c.P1, -30);
        var hidden = new List<string>();
        async Task<(string Id, string VersionId)> RequestAsync(string purpose, bool accept, string? patient = null, string? encounter = null)
        {
            var (p, e) = (patient ?? c.P1, encounter ?? old);
            var r = accept ? await AcceptedNrAsync(c.S.Physician, c.Dietitian, p, e, purpose) : await FinalizedNrAsync(c.S.Physician, p, e, purpose);
            hidden.Add(r.Id);
            return r;
        }

        // 取消の日時（日本時間）を決める。日付の境は Asia/Tokyo で決まるので、0時の前後の30秒に置く
        async Task CancelledAtAsync((string Id, string VersionId) r, DateTimeOffset? at, bool ack = false, string? patient = null, string? encounter = null)
        {
            await CancelRequestOkAsync(c.S.Physician, r.Id, patient ?? c.P1, encounter ?? old, r.VersionId);
            if (ack) await OkJsonAsync(await AckCancellationAsync(c.Dietitian2, r.Id, patient ?? c.P1));
            if (at is { } t)
                Assert.Equal(1, await CountAsync("WITH u AS (UPDATE orders.nutrition_request_cancellation SET cancelled_at = @a WHERE nutrition_request_id = @r RETURNING 1) SELECT count(*) FROM u",
                    ("a", t.ToUniversalTime()), ("r", Guid.Parse(r.Id))));
        }

        DateTimeOffset Start(int days) => new(today.AddDays(days).ToDateTime(TimeOnly.MinValue), Jst);
        var edge = TimeSpan.FromSeconds(30);

        // 引き受けていない：2件。下書きだけの依頼は数えない
        await RequestAsync("架空の目的：引き受けていない一", accept: false);
        await RequestAsync("架空の目的：引き受けていない二", accept: false, encounter: c.E1);
        hidden.Add((await CreateNrOkAsync(c.S.Physician, c.E1, c.P1)).Id);
        // 取消：数えるのは4件
        await CancelledAtAsync(await RequestAsync("架空の目的：18日前に取消・未確かめ", accept: true), Start(-18));
        await CancelledAtAsync(await RequestAsync("架空の目的：今日取消・未確かめ", accept: true), null); // 両方の条件に当たっても1
        await CancelledAtAsync(await RequestAsync("架空の目的：確かめた・14日前の始まり", accept: true), Start(-14) + edge, ack: true);
        await CancelledAtAsync(await RequestAsync("架空の目的：引き受ける前に取消・14日以内", accept: false), Start(-14) + edge);
        // 数えない2件
        await CancelledAtAsync(await RequestAsync("架空の目的：確かめた・15日前の終わり", accept: true), Start(-14) - edge, ack: true);
        await CancelledAtAsync(await RequestAsync("架空の目的：引き受ける前に取消・15日前", accept: false), Start(-14) - edge);
        // 同じ読みの別の患者のもの
        await RequestAsync("架空の目的：別の患者", accept: false, c.P2, c.E2);
        await CancelledAtAsync(await RequestAsync("架空の目的：別の患者の取消", accept: true, c.P2, c.E2), null, patient: c.P2, encounter: c.E2);
        // 結び付けられる依頼（どちらにも数えない）
        var (linkable, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, old, "架空の目的：結び付けられる");

        var (json, raw) = await ReadOkAsync(LinkableAsync(c.Dietitian, c.P1));
        Assert.Equal([linkable], Values(Rows(json, "items", "linkable"), "nutritionRequestId"));
        var other = Field(json, "otherRequests", "linkable");
        AssertKeys(["cancelledCount", "notAcceptedCount"], other, "otherRequests");
        Assert.Equal((2, 4), ((int)other!["notAcceptedCount"]!, (int)other["cancelledCount"]!));
        Assert.Contains("架空の目的：結び付けられる", raw, StringComparison.Ordinal); // 照らしが効く形であること
        foreach (var id in hidden) AssertAbsent(raw, id, "件数だけを返す依頼の ID");
        foreach (var text in new[] { "引き受けていない", "取消・", "に取消", "別の患者", "確かめた・" }) AssertAbsent(raw, text, $"依頼の中身（{text}）");
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-101")]
    public async Task NG18_when_a_reason_is_needed_and_missing_nothing_of_the_new_fields_is_returned()
    {
        var c = await NgSetUpAsync();
        await ShiftServiceDateAsync(c.E1, -1);
        await FinalizedNrAsync(c.S.Physician, c.P1, c.E1);
        var (draft, _) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, null);
        await EnableAccessReasonRequiredAsync(c.S.Tenant);

        var denied = await LinkableAsync(c.Dietitian, c.P1);
        await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "access-reason-required");
        var raw = await denied.Content.ReadAsStringAsync(Ct);
        foreach (var name in new[] { "encounters", "otherRequests", "notAcceptedCount", "myOpenDrafts", c.E1, draft }) AssertAbsent(raw, name, name);

        var (json, _) = await ReadOkAsync(c.Dietitian.GetAsync($"/api/patients/{c.P1}/nutrition-requests/linkable?accessReason=result_followup"));
        Assert.Equal([c.E1], Values(Rows(json, "encounters", "理由つきの linkable"), "encounterId"));
        Assert.Equal(1, (int)Field(json, "otherRequests", "理由つきの linkable")!["notAcceptedCount"]!);
        Assert.Equal([draft], Values(Rows(json, "myOpenDrafts", "理由つきの linkable"), "recordId"));
        // 閲覧の記録は、足した読みの分だけ増えたりしない（1件のまま）
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'patient.viewed_without_appointment' AND outcome = 'succeeded' AND patient_id = @p",
            ("t", c.S.Tenant.Id), ("p", Guid.Parse(c.P1))));
    }

    // ---------- NG-19：A4（6.7） ----------

    [Fact]
    [Trait("Req", "REQ-412-3")]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-703")]
    public async Task NG19_the_count_is_the_unread_corrected_and_voided_records_of_the_requesting_physician_in_this_clinic_only()
    {
        var c = await NgSetUpAsync();
        var (request, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        Assert.Equal(0, await UnreadCountAsync(c.S.Physician));
        await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request); // 未読
        Assert.Equal(1, await UnreadCountAsync(c.S.Physician));
        var (corrected, correctedV1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        await ReadOkByAsync(c.S.Physician, corrected, c.P1, correctedV1);
        await CorrectNgOkAsync(c.Dietitian, corrected, c.P1, c.E1, correctedV1); // 訂正あり（未読）
        var (voided, voidedV1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        await ReadOkByAsync(c.S.Physician, voided, c.P1, voidedV1);
        await VoidNgOkAsync(c.Dietitian, voided, c.P1, c.E1, voidedV1); // 取消（未確かめ）
        var (done, doneV1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        await ReadOkByAsync(c.S.Physician, done, c.P1, doneV1); // 読んだ
        await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null); // 依頼なし
        await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, request); // 下書き

        // 別の医療機関：同じ形の未読が1件
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (otherDietitian, _) = await StaffOfAsync(other.Tenant, Role.Dietitian, 70);
        var otherPatient = await RegisterOkAsync(other.Clerk, Person(1));
        var otherEncounter = await CreateOkAsync(other.Clerk, CreateBody(otherPatient.Id, other));
        var (otherRequest, _) = await AcceptedNrAsync(other.Physician, otherDietitian, otherPatient.Id, otherEncounter);
        await FinalizedNgAsync(otherDietitian, otherEncounter, otherPatient.Id, otherRequest);

        Assert.Equal(3, await UnreadCountAsync(c.S.Physician));
        Assert.Equal(3, (await UnreadItemsAsync(c.S.Physician)).Count);
        Assert.Equal(1, await UnreadCountAsync(other.Physician));
        foreach (var browser in new[] { c.Physician2, c.Nurse, c.Dietitian }) Assert.Equal(0, await UnreadCountAsync(browser));

        var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 71);
        foreach (var (name, browser) in new[] { ("医事職員", c.S.Clerk), ("管理者", admin) })
        {
            var denials = await DenialsOfAsync(c.S.Tenant);
            var response = await browser.GetAsync(UnreadCountApi);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{name}：{(int)response.StatusCode}");
            AssertAbsent(await response.Content.ReadAsStringAsync(Ct), "\"count\"", $"{name}に件数");
            Assert.True(await DenialsOfAsync(c.S.Tenant) > denials, $"{name}：拒否の記録がない");
        }

        var anonymous = NewBrowser();
        await anonymous.VisitAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(UnreadCountApi)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-412-3")]
    public async Task NG19_the_count_is_not_cut_at_the_hundred_rows_of_the_list()
    {
        var c = await NgSetUpAsync();
        var (request, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        for (var i = 0; i < 101; i++) await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);

        var list = await OkJsonAsync(await UnreadAsync(c.S.Physician));
        Assert.Equal(100, list["items"]!.AsArray().Count);
        Assert.True((bool)list["truncated"]!);
        Assert.Equal(101, await UnreadCountAsync(c.S.Physician));
    }

    private async Task<string> LastActivityAsync(TestTenant tenant) =>
        (string)(await ScalarAdminAsync("SELECT max(last_activity_at)::text FROM access.session WHERE tenant_id = @t", ("t", tenant.Id)))!;

    private Task<long> AuditRowsAsync(TestTenant tenant) => CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", tenant.Id));

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Req", "NFR-012")]
    public async Task NG19_the_count_leaves_no_audit_and_does_not_extend_the_session_while_the_list_does_both()
    {
        var c = await NgSetUpAsync();
        var (request, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        Clock.Advance(TimeSpan.FromMinutes(1)); // 進めないと、時刻を延ばしていても同じ値で見分けられない
        var audits = await AuditRowsAsync(c.S.Tenant);
        var activity = await LastActivityAsync(c.S.Tenant);
        for (var i = 0; i < 3; i++) Assert.Equal(1, await UnreadCountAsync(c.S.Physician));
        Assert.Equal(audits, await AuditRowsAsync(c.S.Tenant));
        Assert.Equal(activity, await LastActivityAsync(c.S.Tenant));

        // 照らし：同じ時計で一覧（人が開く口）を読むと、監査が1件残り、無操作の時刻が進む
        var viewed = await CountAuditAsync(c.S.Tenant, "record.nutrition_unread_viewed", null);
        await UnreadItemsAsync(c.S.Physician);
        Assert.Equal(viewed + 1, await CountAuditAsync(c.S.Tenant, "record.nutrition_unread_viewed", null));
        Assert.Equal(audits + 1, await AuditRowsAsync(c.S.Tenant));
        Assert.NotEqual(activity, await LastActivityAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-412-3")]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-010")]
    public async Task NG19_the_age_and_the_same_kana_mark_of_an_unread_row_are_those_of_its_own_patient()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = (await StaffOfAsync(s.Tenant, Role.Dietitian, 60)).Browser;
        static JsonObject Body(string name, string kana, string birth) => new()
        {
            ["name"] = name, ["nameKana"] = kana, ["birthDate"] = birth, ["sex"] = "female", ["duplicateDecision"] = null,
        };
        var owners = new Dictionary<string, string>();
        foreach (var body in new[] { Body("架空　花子", "カクウ　ハナコ", "1962-03-03"), Body("架空　次江", "カクウ　ツギエ", "1975-07-07"), Body("架空　華子", "カクウ　ハナコ", "1990-10-10") })
        {
            var patient = await RegisterOkAsync(s.Clerk, body);
            var e = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
            var (request, _) = await AcceptedNrAsync(s.Physician, dietitian, patient.Id, e);
            owners[(await FinalizedNgAsync(dietitian, e, patient.Id, request)).RecordId] = patient.Id;
        }

        var items = await UnreadItemsAsync(s.Physician);
        var marks = new List<bool>();
        foreach (var (recordId, owner) in owners)
        {
            var banner = await OpenAsync(s.Clerk, owner);
            var patient = UnreadRow(items, recordId)!["patient"]!;
            Assert.Equal((int)banner["age"]!, (int)Field(patient, "age", "未読の行の患者")!);
            Assert.Equal((bool)banner["hasSameKana"]!, (bool)Field(patient, "hasSameKana", "未読の行の患者")!);
            marks.Add((bool)patient["hasSameKana"]!);
        }

        Assert.Equal([true, false, true], marks); // 印の付く人と付かない人がいる
    }

    // ---------- NG-20：A5（受付の取消の 409） ----------

    private static async Task<string[]> RemainingKindsAsync(Setup s, string encounterId, string patientId)
    {
        var response = await CancelAsync(s.Clerk, encounterId, patientId, "架空の理由");
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "encounter-has-records");
        return (await JsonOf(response))!["remainingRecordKinds"]!.AsArray().Select(k => (string)k!).ToArray();
    }

    [Fact]
    [Trait("Req", "M3-09")]
    [Trait("Hazard", "HZ-519")]
    public async Task NG20_the_cancellation_of_an_encounter_names_the_nutrition_record_apart_from_the_physicians_record()
    {
        var c = await NgSetUpAsync();
        // 下書き → 確定 → 取消
        var (recordId, revision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, null);
        Assert.Equal(["nutrition_record"], await RemainingKindsAsync(c.S, c.E1, c.P1));
        revision = await SaveNgOkAsync(c.Dietitian, recordId, await SaveBodyOnAsync(c.P1, c.E1, revision, "架空の聞き取り"));
        var version = await FinalizeNgOkAsync(c.Dietitian, recordId, c.P1, c.E1, revision);
        Assert.Equal(["nutrition_record"], await RemainingKindsAsync(c.S, c.E1, c.P1));

        // 医師の記録の下書きもある：両方（符号の順）
        var (soap, _) = await CreateDraftOkAsync(c.S.Physician, c.E1, c.P1);
        Assert.Equal(["clinical_record", "nutrition_record"], await RemainingKindsAsync(c.S, c.E1, c.P1));
        await VoidNgOkAsync(c.Dietitian, recordId, c.P1, c.E1, version);
        Assert.Equal(["clinical_record"], await RemainingKindsAsync(c.S, c.E1, c.P1));
        Assert.NotEmpty(soap);

        // 破棄した下書きは残らない（P2 の受付）
        var (discarded, discardedRevision) = await CreateNgOkAsync(c.Dietitian, c.E2, c.P2, null);
        Assert.Equal(["nutrition_record"], await RemainingKindsAsync(c.S, c.E2, c.P2));
        Assert.Equal(HttpStatusCode.OK, (await DiscardNgAsync(c.Dietitian, discarded, c.P2, c.E2, 1, 1, discardedRevision)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(c.S.Clerk, c.E2, c.P2, "架空の理由")).StatusCode);
    }

    /// <summary>
    /// 記録の種類の全部（DB の CHECK から読む）と、まだない種類が、どちらか1つに数えられる。数えられない種類があると、記録のある受付を取り消せてしまう（7.7 の A5）。
    /// 追記や後で足す種類だけが生きている受付は API の操作だけでは作れないので、試験ごとの使い捨ての DB で CHECK を外し、下書きのある記録の種類を書き換えて作る。
    /// </summary>
    [Fact]
    [Trait("Req", "M3-09")]
    [Trait("Hazard", "HZ-519")]
    public async Task NG20_every_record_type_and_a_type_added_later_is_counted_by_exactly_one_kind()
    {
        var c = await NgSetUpAsync();
        var definition = (string)(await ScalarAdminAsync(
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'records.clinical_record'::regclass AND conname = 'ck_clinical_record_type'"))!;
        var types = System.Text.RegularExpressions.Regex.Matches(definition, "'([a-z_]+)'").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("nutrition_guidance", types);
        var (recordId, _) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, null);
        foreach (var type in types.Append("kind_added_later"))
        {
            await using (var connection = new NpgsqlConnection(Root.Database.AdminConnectionString))
            {
                await connection.OpenAsync(Ct);
                await using var command = new NpgsqlCommand("""
                    DO $$ DECLARE c record; BEGIN
                      FOR c IN SELECT conname FROM pg_constraint WHERE conrelid = 'records.clinical_record'::regclass AND contype = 'c' LOOP
                        EXECUTE format('ALTER TABLE records.clinical_record DROP CONSTRAINT %I', c.conname);
                      END LOOP; END $$;
                    SET session_replication_role = replica;
                    """, connection);
                await command.ExecuteNonQueryAsync(Ct);
                await using var update = new NpgsqlCommand("UPDATE records.clinical_record SET record_type = @k WHERE id = @r", connection);
                update.Parameters.AddWithValue("k", type);
                update.Parameters.AddWithValue("r", Guid.Parse(recordId));
                Assert.Equal(1, await update.ExecuteNonQueryAsync(Ct));
                await connection.CloseAsync();
                NpgsqlConnection.ClearPool(connection); // session_replication_role を次の接続に持ち越さない
            }

            var kinds = await RemainingKindsAsync(c.S, c.E1, c.P1);
            Assert.True(kinds is [var only] && only == (type == "nutrition_guidance" ? "nutrition_record" : "clinical_record"),
                $"種類 {type} の記録だけがある受付：[{string.Join(", ", kinds)}]");
        }
    }

    // ---------- NG-21：A6（7.4） ----------

    [Fact]
    [Trait("Req", "REQ-306-3")]
    [Trait("Req", "REQ-302")]
    [Trait("Hazard", "HZ-517")]
    public async Task NG21_the_timeline_tells_the_requesting_physician_all_five_states_like_the_version_list_and_tells_nobody_else()
    {
        var c = await NgSetUpAsync();
        var (request, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var expected = new Dictionary<string, string>();
        var (unread, _) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        expected[unread] = "unread";
        var (corrected, correctedV1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        await ReadOkByAsync(c.S.Physician, corrected, c.P1, correctedV1);
        await CorrectNgOkAsync(c.Dietitian, corrected, c.P1, c.E1, correctedV1);
        expected[corrected] = "unread_corrected";
        var (read, readV1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        await ReadOkByAsync(c.S.Physician, read, c.P1, readV1);
        expected[read] = "read";
        var (voidedLate, voidedLateV1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        await ReadOkByAsync(c.S.Physician, voidedLate, c.P1, voidedLateV1);
        await VoidNgOkAsync(c.Dietitian, voidedLate, c.P1, c.E1, voidedLateV1);
        expected[voidedLate] = "voided_unacknowledged";
        var (voidedEarly, voidedEarlyV1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        await VoidNgOkAsync(c.Dietitian, voidedEarly, c.P1, c.E1, voidedEarlyV1);
        expected[voidedEarly] = "voided";
        var (none, _) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null);
        var (draft, _) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, request);
        var (soap, soapRevision) = await CreateDraftOkAsync(c.S.Physician, c.E1, c.P1);
        await SaveOkAsync(c.S.Physician, soap, c.P1, c.E1, soapRevision, "架空の訴え", "", "", "");

        const string All = "?includeVoided=true";
        var mine = (await ReadOkAsync(HistoryOfAsync(c.S.Physician, c.P1, All))).Json;
        foreach (var (recordId, state) in expected)
        {
            var row = HistoryRow(mine, recordId);
            Assert.True(row is not null, $"{state} の行がない");
            Assert.Equal(state, (string?)Field(row, "readStateForViewer", $"{state} の行"));
            Assert.Equal(state, (string?)(await ReadOkAsync(VersionsOfAsync(c.S.Physician, recordId))).Json["readStateForViewer"]);
        }

        Assert.Null(Field(HistoryRow(mine, none), "readStateForViewer", "依頼なしの行"));
        // 医師の SOAP の行には、栄養指導の項目を足さない
        var soapRow = HistoryRow(mine, soap)!.AsObject();
        foreach (var name in new[] { "readStateForViewer", "nutritionRequest", "guidanceMinutes", "guidanceForm" }) Assert.False(soapRow.ContainsKey(name), $"SOAP の行に {name} がある");
        // 取消を頼まなければ、取消した記録は出ない（今までどおり）
        var plain = (await ReadOkAsync(HistoryOfAsync(c.S.Physician, c.P1))).Json;
        Assert.Null(HistoryRow(plain, voidedLate));
        Assert.Equal("unread", (string?)HistoryRow(plain, unread)!["readStateForViewer"]);

        foreach (var (name, browser) in new[] { ("別の医師", c.Physician2), ("看護師", c.Nurse), ("管理栄養士", c.Dietitian) })
        {
            var history = (await ReadOkAsync(HistoryOfAsync(browser, c.P1, All))).Json;
            foreach (var recordId in expected.Keys.Append(none))
                Assert.True(Field(HistoryRow(history, recordId), "readStateForViewer", $"{name}の行") is null, $"{name}に状態が出た");
        }

        var own = HistoryRow((await ReadOkAsync(HistoryOfAsync(c.Dietitian, c.P1))).Json, draft);
        Assert.Equal("draft", (string)own!["status"]!);
        Assert.Null(Field(own, "readStateForViewer", "自分の下書きの行"));
    }

    // ---------- NG-22：A7（7.5）と、前の受付の依頼（臨床安全 R3） ----------

    private const string VoidSecret = "架空の理由：取り違えた相手は別棟の架空さん";
    private static readonly string[] Written = ["架空の聞き取り", "架空の所見", "架空の評価", "架空の計画"];

    private static async Task<JsonNode> RecordsOfAsync(Browser physician, string encounterId, string requestId, string list)
    {
        var (json, raw) = await ReadOkAsync(ListNrAsync(physician, encounterId));
        foreach (var text in Written.Append(VoidSecret)) AssertAbsent(raw, text, $"記録の中身か取消の理由（{text}）");
        var row = Rows(json, list, "7.5 の応答").SingleOrDefault(r => (string)r!["nutritionRequestId"]! == requestId);
        Assert.True(row is not null, $"{list} に依頼の行がない");
        return Field(row, "records", $"{list} の行")!;
    }

    private static void AssertVoided(JsonNode records, string recordId, int versionNumber, string authorStaffId, string? state, string where)
    {
        var row = Rows(records, "voided", where).SingleOrDefault(r => (string)r!["recordId"]! == recordId);
        Assert.True(row is not null, $"{where}：voided に取消した記録がない");
        AssertKeys(VoidedKeys, row, $"{where}の voided の行");
        AssertKeys(StaffKeys, row!["author"], $"{where}の voided の書き手");
        Assert.Equal(versionNumber, (int)row["versionNumber"]!);
        Assert.Equal(authorStaffId, (string)row["author"]!["staffId"]!);
        Assert.Equal(state, (string?)row["readStateForViewer"]);
        Time(row["voidedAt"], $"{where}の voidedAt");
        Assert.DoesNotContain(recordId, Values(Rows(records, "finalized", where), "recordId"));
    }

    private static Task<HttpResponseMessage> VoidSecretlyAsync(Browser dietitian, string recordId, string patientId, string encounterId, string versionId) =>
        VoidNgAsync(dietitian, recordId, patientId, encounterId, versionId, VoidSecret);

    [Fact]
    [Trait("Req", "REQ-412-3")]
    [Trait("Hazard", "HZ-517")]
    public async Task NG22_a_record_voided_after_reading_stays_visible_on_the_request_until_acknowledged_and_even_after_the_request_itself_is_cancelled()
    {
        var c = await NgSetUpAsync();
        var author = c.DietitianStaff.StaffId.ToString();
        var (request, requestVersion) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (recordId, v1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        await ReadOkByAsync(c.S.Physician, recordId, c.P1, v1);
        var v2 = await CorrectNgOkAsync(c.Dietitian, recordId, c.P1, c.E1, v1);
        Assert.Empty(Rows(await RecordsOfAsync(c.S.Physician, c.E1, request, "finalized"), "voided", "取消の前"));
        Assert.Equal(HttpStatusCode.OK, (await VoidSecretlyAsync(c.Dietitian, recordId, c.P1, c.E1, v2)).StatusCode);

        var records = await RecordsOfAsync(c.S.Physician, c.E1, request, "finalized");
        AssertVoided(records, recordId, 2, author, "voided_unacknowledged", "読んだ後の取消");
        Assert.Empty(Rows(records, "finalized", "読んだ後の取消"));
        AssertVoided(await RecordsOfAsync(c.Physician2, c.E1, request, "finalized"), recordId, 2, author, null, "依頼していない医師");

        // 依頼も取消す：取消した依頼の行に、未確かめのまま出る
        await CancelRequestOkAsync(c.S.Physician, request, c.P1, c.E1, requestVersion);
        records = await RecordsOfAsync(c.S.Physician, c.E1, request, "cancelled");
        AssertVoided(records, recordId, 2, author, "voided_unacknowledged", "取消した依頼の行");
        foreach (var name in new[] { "finalized", "myDrafts", "otherDraftAuthors" }) Assert.Empty(Rows(records, name, "取消した依頼の行"));
        Assert.Equal(0, (int)records["openDraftCount"]!);
        AssertVoided(await RecordsOfAsync(c.Physician2, c.E1, request, "cancelled"), recordId, 2, author, null, "依頼していない医師（取消した依頼）");

        Assert.Equal(HttpStatusCode.OK, (await AckVoidAsync(c.S.Physician, recordId, c.P1)).StatusCode);
        AssertVoided(await RecordsOfAsync(c.S.Physician, c.E1, request, "cancelled"), recordId, 2, author, "voided", "確かめた後");

        // 看護師・管理栄養士・医事職員は 7.5 を読めない（医師だけの入口。PR #1136 のセキュリティ R1）
        foreach (var browser in new[] { c.Nurse, c.Dietitian, c.S.Clerk }) Assert.Equal(HttpStatusCode.Forbidden, (await ListNrAsync(browser, c.E1)).StatusCode);
        // 依頼を開く読み（7.6）には voided を足さない
        foreach (var browser in new[] { c.Nurse, c.Dietitian, c.S.Physician })
        {
            var (opened, raw) = await ReadOkAsync(OpenNrAsync(browser, request));
            Assert.False(opened["records"]!.AsObject().ContainsKey("voided"), "7.6 の records に voided がある");
            foreach (var text in Written.Append(VoidSecret)) AssertAbsent(raw, text, $"記録の中身か取消の理由（{text}）");
        }
    }

    [Fact]
    [Trait("Req", "REQ-412-3")]
    [Trait("Hazard", "HZ-517")]
    public async Task NG22_a_record_voided_before_reading_is_voided_and_a_request_with_another_record_splits_finalized_and_voided_newest_voiding_first()
    {
        var c = await NgSetUpAsync();
        var author = c.DietitianStaff.StaffId.ToString();
        var (request, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (first, firstV) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        var (second, secondV) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        var (kept, _) = await FinalizedNgAsync(c.Dietitian2, c.E1, c.P1, request);
        await ReadOkByAsync(c.S.Physician, first, c.P1, firstV);
        // 確定した順と逆に取消す（並びが取消の新しい順であること）
        Assert.Equal(HttpStatusCode.OK, (await VoidSecretlyAsync(c.Dietitian, second, c.P1, c.E1, secondV)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await VoidSecretlyAsync(c.Dietitian, first, c.P1, c.E1, firstV)).StatusCode);

        var records = await RecordsOfAsync(c.S.Physician, c.E1, request, "finalized");
        Assert.Equal([first, second], Values(Rows(records, "voided", "2件の取消"), "recordId"));
        AssertVoided(records, first, 1, author, "voided_unacknowledged", "読んだ後の取消");
        AssertVoided(records, second, 1, author, "voided", "読む前の取消");
        var live = Assert.Single(Rows(records, "finalized", "生きている記録"))!;
        Assert.Equal((kept, "unread"), ((string)live["recordId"]!, (string)live["readStateForViewer"]!));
    }

    /// <summary>
    /// 前の受付で出した依頼（PR #1136 の臨床安全 R3）。札（earlierOpen）は別の関数で作るので、名指しで確かめる。
    /// 札に出ない2つ（書き直した記録がある・依頼も取消した。7.5 の「残る範囲」）は、今日の受付から開いた時系列に出ることを確かめる。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-412-3")]
    [Trait("Hazard", "HZ-517")]
    [Trait("Hazard", "HZ-010")]
    public async Task NG22_NG21_an_unacknowledged_voiding_of_an_earlier_encounters_request_is_on_the_card_or_at_least_in_the_timeline()
    {
        var c = await NgSetUpAsync();
        var author = c.DietitianStaff.StaffId.ToString();
        var past = await OtherDayAsync(c.S, c.P1, -20);
        async Task<(string Request, string RequestVersion, string Record)> VoidedAfterReadingAsync(string patient, string encounter, string purpose)
        {
            var (request, version) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, patient, encounter, purpose);
            var (record, v1) = await FinalizedOnAsync(c.Dietitian, encounter, patient, request);
            await ReadOkByAsync(c.S.Physician, record, patient, v1);
            Assert.Equal(HttpStatusCode.OK, (await VoidSecretlyAsync(c.Dietitian, record, patient, encounter, v1)).StatusCode);
            return (request, version, record);
        }

        var onCard = await VoidedAfterReadingAsync(c.P1, past, "架空の目的：記録だけ取消した");
        var rewritten = await VoidedAfterReadingAsync(c.P1, past, "架空の目的：書き直した");
        var (rewrittenRecord, _) = await FinalizedOnAsync(c.Dietitian, past, c.P1, rewritten.Request);
        var both = await VoidedAfterReadingAsync(c.P1, past, "架空の目的：依頼も取消した");
        await CancelRequestOkAsync(c.S.Physician, both.Request, c.P1, past, both.RequestVersion);
        var twinPast = await OtherDayAsync(c.S, c.P2, -20);
        var twin = await VoidedAfterReadingAsync(c.P2, twinPast, "架空の目的：同じ読みの別の患者");

        // 札：今日の受付（E1）から読む
        AssertVoided(await RecordsOfAsync(c.S.Physician, c.E1, onCard.Request, "earlierOpen"), onCard.Record, 1, author, "voided_unacknowledged", "前の受付の依頼の札");
        AssertVoided(await RecordsOfAsync(c.Physician2, c.E1, onCard.Request, "earlierOpen"), onCard.Record, 1, author, null, "前の受付の依頼の札（依頼していない医師）");
        var (list, raw) = await ReadOkAsync(ListNrAsync(c.S.Physician, c.E1));
        Assert.Equal([onCard.Request], Values(Rows(list, "earlierOpen", "7.5"), "nutritionRequestId"));
        AssertAbsent(raw, twin.Request, "別の患者の依頼");
        AssertAbsent(raw, twin.Record, "別の患者の記録");

        // 札に出ない2つと合わせて、3つとも時系列と未読の一覧に出る
        var (history, historyRaw) = await ReadOkAsync(HistoryOfAsync(c.S.Physician, c.P1, "?recordType=nutrition_guidance&includeVoided=true"));
        var unread = await UnreadItemsAsync(c.S.Physician);
        foreach (var (_, _, record) in new[] { onCard, rewritten, both })
        {
            Assert.Equal("voided_unacknowledged", (string?)Field(HistoryRow(history, record), "readStateForViewer", "前の受付の取消した記録の行"));
            Assert.Equal("voided_unacknowledged", (string?)UnreadRow(unread, record)?["state"]);
        }

        Assert.Equal("unread", (string?)HistoryRow(history, rewrittenRecord)!["readStateForViewer"]);
        AssertAbsent(historyRaw, twin.Record, "別の患者の記録");
        // 確かめると、札も時系列も「確かめ済み」になる
        Assert.Equal(HttpStatusCode.OK, (await AckVoidAsync(c.S.Physician, onCard.Record, c.P1)).StatusCode);
        AssertVoided(await RecordsOfAsync(c.S.Physician, c.E1, onCard.Request, "earlierOpen"), onCard.Record, 1, author, "voided", "確かめた後の札");
        history = (await ReadOkAsync(HistoryOfAsync(c.S.Physician, c.P1, "?includeVoided=true"))).Json;
        Assert.Equal("voided", (string?)HistoryRow(history, onCard.Record)!["readStateForViewer"]);
    }
}
