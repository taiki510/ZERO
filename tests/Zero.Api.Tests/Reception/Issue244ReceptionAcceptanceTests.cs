using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 受付の作成・取消・一覧・診察の開始（#244、リスクA）の受入試験。実装より先に、実装者とは別に qa が書いた
/// （docs/specs/visit-flow.md 5.1・6.1・6.4・7.1・8・9.1・11.1。要求は REQ-103 の2〜7、REQ-105 の1・2・7、REQ-301 の1・2、REQ-703）。
/// 名前の REQ103_2 などは要求の受入条件の番号。ISO は医療機関の分離（REQ-703）、HZ は docs/requirements/hazards.md の事象。
/// 実装の PR（#244）で Status=Pending を外した。
/// 入れないもの（#244 の受入条件）：予約、保険、手での状態の戻し、絞り込み、自動の反映。これらの試験は置かない。
/// この PR にない試験：記録がある受付の取消 409 のうち、記録の作り方（#245 の API）に依存するものは Blocked=#245 の印を付けて置いた。
/// 診療科の符号の形・同じ日の受付の「診療日」の日跨ぎ（Asia/Tokyo 0時）は、時計を DB の now() に頼るので、ここでは確かめない（設計メモの 11.2 の動作確認で見る）。
/// 架空のデータだけ（「架空　太郎」など）。乱数は使わない。
/// </summary>
public sealed class Issue244ReceptionAcceptanceTests : ReceptionTestBase
{
    // ---------- REQ-103 の2・3・6：予約なしで受付を作る ----------

    [Fact]
    [Trait("Req", "REQ-103-2")]
    public async Task REQ103_2_and_3_clerk_creates_encounter_without_appointment_and_four_items_are_saved_with_server_time()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var before = DateTimeOffset.UtcNow;

        var response = await CreateAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes, "return"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await JsonOf(response))!;
        var id = (string)created["encounterId"]!;
        Assert.Equal("accepted", (string)created["status"]!);

        var enc = await GetEncounterAsync(s.Clerk, id);
        Assert.Equal(patient.Id, (string)enc["patientId"]!);
        Assert.Equal(s.Diabetes.ToString(), (string)enc["department"]!["id"]!);
        Assert.Equal("糖尿病内科", (string)enc["department"]!["name"]!);
        Assert.Equal(s.PhysicianStaff.StaffId.ToString(), (string)enc["attendingPhysician"]!["staffId"]!);
        Assert.Equal("架空 医師一", (string)enc["attendingPhysician"]!["displayName"]!);
        Assert.Equal("return", (string)enc["visitKind"]!);
        Assert.Equal("accepted", (string)enc["status"]!);
        // 受付時刻はサーバー（DB）の時刻。本文に時刻の欄はない
        var acceptedAt = (DateTimeOffset)enc["acceptedAt"]!.GetValue<DateTimeOffset>();
        Assert.InRange(acceptedAt, before.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        // 受付を作った職員は本文からでなくログインした職員（事務一）
        var acceptedBy = await ScalarAdminAsync("SELECT accepted_by FROM reception.encounter WHERE id = @i", ("i", Guid.Parse(id)));
        Assert.NotNull(acceptedBy);
        Assert.NotEqual(s.PhysicianStaff.StaffId, (Guid)acceptedBy!);
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task REQ103_3_physician_and_nurse_may_create_but_dietitian_and_admin_get_403_and_nothing_is_created()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var nurse = await LoginAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var admin = await LoginAsync(s.Tenant, "test-user-14", "架空 管理一", Role.Admin);

        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAsync(dietitian, CreateBody(patient.Id, s))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAsync(admin, CreateBody(patient.Id, s))).StatusCode);
        Assert.Equal(0, await CountEncountersAsync(s.Tenant));

        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(nurse, CreateBody(patient.Id, s, s.Internal))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(s.Physician, CreateBody(patient.Id, s, s.Diabetes))).StatusCode);
        Assert.Equal(2, await CountEncountersAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task REQ103_3_options_list_active_departments_and_physicians_only_without_patient_data()
    {
        var s = await SetUpReceptionAsync();
        await SeedDepartmentAsync(s.Tenant, "99", "廃止した科", 9, active: false);
        await LoginAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);

        var response = await s.Clerk.GetAsync("/api/reception/options");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("内科", text, StringComparison.Ordinal);
        Assert.Contains("糖尿病内科", text, StringComparison.Ordinal);
        Assert.DoesNotContain("廃止した科", text, StringComparison.Ordinal);
        Assert.Contains("架空 医師一", text, StringComparison.Ordinal);
        Assert.DoesNotContain("架空 看護一", text, StringComparison.Ordinal); // 担当医の候補は医師だけ
        AssertNoPatientData(text);
    }

    [Theory]
    [Trait("Req", "REQ-103-3")]
    [InlineData("nurse-as-attending")]
    [InlineData("unknown-physician")]
    [InlineData("unknown-department")]
    [InlineData("inactive-department")]
    [InlineData("bad-visit-kind")]
    [InlineData("missing-request-id")]
    [InlineData("reason-over-200-chars")]
    public async Task REQ103_3_invalid_input_is_400_and_nothing_is_created(string defect)
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var nurseStaff = await CreateStaffAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var inactive = await SeedDepartmentAsync(s.Tenant, "99", "廃止した科", 9, active: false);
        var body = defect switch
        {
            "nurse-as-attending" => CreateBody(patient.Id, s, physician: nurseStaff.StaffId),
            "unknown-physician" => CreateBody(patient.Id, s, physician: Guid.NewGuid()),
            "unknown-department" => CreateBody(patient.Id, s, department: Guid.NewGuid()),
            "inactive-department" => CreateBody(patient.Id, s, department: inactive),
            "bad-visit-kind" => CreateBody(patient.Id, s, visitKind: "other"),
            "missing-request-id" => CreateBody(patient.Id, s),
            _ => CreateBody(patient.Id, s, sameDayReason: new string('あ', 201)),
        };
        if (defect == "missing-request-id") body.Remove("requestId");

        var response = await CreateAsync(s.Clerk, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountEncountersAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task REQ103_3_unknown_patient_is_404_and_client_cannot_choose_the_acceptance_time_or_staff()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));

        Assert.Equal(HttpStatusCode.NotFound, (await CreateAsync(s.Clerk, CreateBody(Guid.NewGuid().ToString(), s))).StatusCode);
        Assert.Equal(0, await CountEncountersAsync(s.Tenant));

        // 本文に acceptedAt・acceptedBy を足しても、サーバーの時刻と本人が使われる（無視される）
        var body = CreateBody(patient.Id, s);
        body["acceptedAt"] = "2000-01-01T00:00:00Z";
        body["acceptedBy"] = s.PhysicianStaff.StaffId.ToString();
        var response = await CreateAsync(s.Clerk, body);
        if (response.StatusCode == HttpStatusCode.Created)
        {
            var id = (string)(await JsonOf(response))!["encounterId"]!;
            var enc = await GetEncounterAsync(s.Clerk, id);
            Assert.True(enc["acceptedAt"]!.GetValue<DateTimeOffset>() > new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var by = (Guid)(await ScalarAdminAsync("SELECT accepted_by FROM reception.encounter WHERE id = @i", ("i", Guid.Parse(id))))!;
            Assert.NotEqual(s.PhysicianStaff.StaffId, by);
        }
        else
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); // 知らない項目を断るのも許す
        }
    }

    // ---------- REQ-103 の6：受付ID ----------

    [Fact]
    [Trait("Req", "REQ-103-6")]
    public async Task REQ103_6_each_encounter_gets_its_own_id_and_an_unknown_id_is_404()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var a = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var b = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        var c = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s, s.Diabetes));

        Assert.Equal(3, new[] { a, b, c }.Distinct().Count());
        Assert.All(new[] { a, b, c }, id => Assert.True(Guid.TryParse(id, out _)));
        Assert.Equal(HttpStatusCode.NotFound, (await s.Clerk.GetAsync($"{Enc}/{Guid.NewGuid()}")).StatusCode);
    }

    // ---------- REQ-103 の4：同じ日・同じ診療科 ----------

    [Fact]
    [Trait("Req", "REQ-103-4")]
    public async Task REQ103_4_second_encounter_same_day_same_department_is_409_with_the_existing_one_and_a_reason_creates_it()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var first = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));

        var conflict = await CreateAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("urn:zero:problem:same-day-encounter-exists", await ProblemTypeAsync(conflict));
        Assert.Contains(first, await conflict.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 既にある受付のID
        Assert.Equal(1, await CountEncountersAsync(s.Tenant));

        // 理由が空・空白だけでは作れない
        var blank = await CreateAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal, sameDayReason: "   "));
        Assert.True(blank.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict);
        Assert.Equal(1, await CountEncountersAsync(s.Tenant));

        var second = await CreateAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal, sameDayReason: "架空の理由：検査結果の説明のため再度受付"));
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var secondId = (string)(await JsonOf(second))!["encounterId"]!;
        Assert.NotEqual(first, secondId);
        Assert.Equal(2, await CountEncountersAsync(s.Tenant));
        Assert.Equal("架空の理由：検査結果の説明のため再度受付", await ScalarAdminAsync("SELECT same_day_reason FROM reception.encounter WHERE id = @i", ("i", Guid.Parse(secondId))));
    }

    [Fact]
    [Trait("Req", "REQ-103-4")]
    public async Task REQ103_4_other_department_or_other_patient_needs_no_reason_and_a_cancelled_encounter_does_not_block()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var first = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s, s.Internal));

        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(s.Clerk, CreateBody(p1.Id, s, s.Diabetes))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(s.Clerk, CreateBody(p2.Id, s, s.Internal))).StatusCode);

        // 取消した受付は「同じ日・同じ診療科の受付」に数えない（7.1：取消でない受付を返す）
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, first, p1.Id, "架空の理由：別の診療科を選び間違えた")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(s.Clerk, CreateBody(p1.Id, s, s.Internal))).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-103-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task REQ103_4_two_clerks_accepting_the_same_patient_at_the_same_time_yield_one_created_and_one_409()
    {
        var s = await SetUpReceptionAsync();
        var clerk2 = await LoginAsync(s.Tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));

        var responses = await Task.WhenAll(
            CreateAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal)),
            CreateAsync(clerk2, CreateBody(patient.Id, s, s.Internal)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        var loser = responses.Single(r => r.StatusCode != HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        Assert.Equal("urn:zero:problem:same-day-encounter-exists", await ProblemTypeAsync(loser));
        Assert.Equal(1, await CountEncountersAsync(s.Tenant));
    }

    // ---------- 二重送信（HZ-101）：requestId ----------

    [Fact]
    [Trait("Req", "REQ-103-2")]
    [Trait("Hazard", "HZ-108")]
    public async Task REQ103_double_submit_with_the_same_request_id_returns_the_first_result_and_a_different_content_is_409()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var requestId = Guid.NewGuid();

        var first = await CreateAsync(s.Clerk, CreateBody(p1.Id, s, requestId: requestId));
        var again = await CreateAsync(s.Clerk, CreateBody(p1.Id, s, requestId: requestId));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal((string)(await JsonOf(first))!["encounterId"]!, (string)(await JsonOf(again))!["encounterId"]!);
        Assert.Equal(1, await CountEncountersAsync(s.Tenant));

        // 同じ requestId で別の患者：1回目の結果を返さず 409
        var reused = await CreateAsync(s.Clerk, CreateBody(p2.Id, s, requestId: requestId));
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal("urn:zero:problem:request-id-reused", await ProblemTypeAsync(reused));
        Assert.Equal(1, await CountEncountersAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-103-2")]
    [Trait("Hazard", "HZ-108")]
    public async Task REQ103_concurrent_double_submit_with_the_same_request_id_creates_one()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var requestId = Guid.NewGuid();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => CreateAsync(s.Clerk, CreateBody(patient.Id, s, requestId: requestId))));

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"{(int)r.StatusCode}"));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(1, await CountEncountersAsync(s.Tenant));
    }

    // ---------- REQ-103 の7：同一人物の疑いの印 ----------

    [Fact]
    [Trait("Req", "REQ-103-7")]
    [Trait("Hazard", "HZ-108")]
    public async Task REQ103_7_marked_patient_needs_an_explicit_choice_and_the_409_names_the_other_patient()
    {
        var s = await SetUpReceptionAsync();
        var a = await RegisterOkAsync(s.Clerk, Person(1));
        var b = await RegisterOkAsync(s.Clerk, Person(2), Decision(a.Id));
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(s.Clerk, a.Id, b.Id, "疑い（試験の理由）")).StatusCode);

        var refused = await CreateAsync(s.Clerk, CreateBody(a.Id, s, acknowledged: false));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("urn:zero:problem:identity-link-acknowledgement-required", await ProblemTypeAsync(refused));
        var text = await refused.Content.ReadAsStringAsync(Ct);
        Assert.Contains(b.Id, text, StringComparison.Ordinal); // 相手の患者ID
        Assert.Contains(b.Number, text, StringComparison.Ordinal); // 相手の患者番号
        Assert.Equal(0, await CountEncountersAsync(s.Tenant));

        // この患者のまま受け付けると選ぶ（印を示されたことが残る）
        var id = await CreateOkAsync(s.Clerk, CreateBody(a.Id, s, acknowledged: true));
        var stored = await ScalarAdminAsync("SELECT identity_link_acknowledged FROM reception.encounter WHERE id = @i", ("i", Guid.Parse(id)));
        Assert.Equal(true, stored);

        // 相手の患者で受け付ける場合も、印があるので同じ選びを求める。選べばその患者の受付になる
        var other = await CreateAsync(s.Clerk, CreateBody(b.Id, s, acknowledged: false));
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        var otherId = await CreateOkAsync(s.Clerk, CreateBody(b.Id, s, acknowledged: true));
        Assert.Equal(b.Id, (string)(await GetEncounterAsync(s.Clerk, otherId))["patientId"]!);
        Assert.Equal(a.Id, (string)(await GetEncounterAsync(s.Clerk, id))["patientId"]!);
    }

    [Fact]
    [Trait("Req", "REQ-103-7")]
    public async Task REQ103_7_patient_without_a_mark_is_created_and_the_acknowledgement_stays_false_even_if_sent_true()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));

        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, acknowledged: true));

        var stored = await ScalarAdminAsync("SELECT identity_link_acknowledged FROM reception.encounter WHERE id = @i", ("i", Guid.Parse(id)));
        Assert.Equal(false, stored); // 印がなければ false（5.1）
    }

    [Fact]
    [Trait("Req", "REQ-103-7")]
    public async Task REQ103_7_a_removed_mark_no_longer_requires_the_choice()
    {
        var s = await SetUpReceptionAsync();
        var a = await RegisterOkAsync(s.Clerk, Person(1));
        var b = await RegisterOkAsync(s.Clerk, Person(2), Decision(a.Id));
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(s.Clerk, a.Id, b.Id, "疑い（試験の理由）")).StatusCode);
        var linkId = await LinkIdOfAsync(s.Tenant, a.Id);
        var removal = await s.Clerk.PostAsync($"/api/patients/{a.Id}/identity-links/{linkId}/removal", new JsonObject { ["reason"] = "別人と確認（試験の理由）" });
        Assert.True(removal.IsSuccessStatusCode, $"印を外せなかった：{(int)removal.StatusCode}");

        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(s.Clerk, CreateBody(a.Id, s))).StatusCode);
    }

    // ---------- REQ-103 の5：取消 ----------

    [Fact]
    [Trait("Req", "REQ-103-5")]
    public async Task REQ103_5_cancel_keeps_who_when_and_why_and_a_second_press_with_the_same_reason_is_not_an_error()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        // 取り消すのは、受付を作った職員（事務一）とは別の職員（看護師）。誰が取り消したかを値で照らす
        var (nurse, nurseStaff) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var before = DateTimeOffset.UtcNow;

        var response = await CancelAsync(nurse, id, patient.Id, "架空の理由：別の患者を選び間違えた");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("cancelled", (await GetEncounterAsync(s.Clerk, id))["status"]!.GetValue<string>());

        var e = Guid.Parse(id);
        Assert.Equal("架空の理由：別の患者を選び間違えた", await ScalarAdminAsync("SELECT reason FROM reception.encounter_status_change WHERE encounter_id = @i AND to_status = 'cancelled'", ("i", e)));
        Assert.Equal(nurseStaff.StaffId, await ScalarAdminAsync("SELECT changed_by FROM reception.encounter_status_change WHERE encounter_id = @i AND to_status = 'cancelled'", ("i", e)));
        Assert.Equal(s.ClerkStaffId, await ScalarAdminAsync("SELECT accepted_by FROM reception.encounter WHERE id = @i", ("i", e))); // 作った職員は変わらない
        var at = (DateTime)(await ScalarAdminAsync(
            "SELECT changed_at AT TIME ZONE 'UTC' FROM reception.encounter_status_change WHERE encounter_id = @i AND to_status = 'cancelled'", ("i", e)))!;
        Assert.InRange(at, before.UtcDateTime.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));

        // 二度押し（同じ理由・同じ職員）は変えずに成功。遷移の行は増えない
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(nurse, id, patient.Id, "架空の理由：別の患者を選び間違えた")).StatusCode);
        Assert.Equal(1L, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i AND to_status = 'cancelled'", ("i", e)));

        // 別の職員・別の理由での取消は 409。最初の理由・職員・時刻は変わらない
        var other = await CancelAsync(s.Clerk, id, patient.Id, "架空の理由：別の理由で上書きしたい");
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal("架空の理由：別の患者を選び間違えた", await ScalarAdminAsync("SELECT reason FROM reception.encounter_status_change WHERE encounter_id = @i AND to_status = 'cancelled'", ("i", e)));
        Assert.Equal(nurseStaff.StaffId, await ScalarAdminAsync("SELECT changed_by FROM reception.encounter_status_change WHERE encounter_id = @i AND to_status = 'cancelled'", ("i", e)));
        Assert.Equal(at, (DateTime)(await ScalarAdminAsync(
            "SELECT changed_at AT TIME ZONE 'UTC' FROM reception.encounter_status_change WHERE encounter_id = @i AND to_status = 'cancelled'", ("i", e)))!);
    }

    [Theory]
    [Trait("Req", "REQ-103-5")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task REQ103_5_cancel_without_a_reason_is_400_and_the_encounter_stays(string? reason)
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));

        Assert.Equal(HttpStatusCode.BadRequest, (await CancelAsync(s.Clerk, id, patient.Id, reason)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CancelAsync(s.Clerk, id, patient.Id, new string('あ', 201))).StatusCode);
        Assert.Equal("accepted", (await GetEncounterAsync(s.Clerk, id))["status"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-109")]
    public async Task REQ103_5_cancel_with_a_different_patient_in_the_body_is_409_context_mismatch_and_changes_nothing()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var id = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));

        var response = await CancelAsync(s.Clerk, id, p2.Id, "架空の理由：古い画面から");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("urn:zero:problem:record-context-mismatch", await ProblemTypeAsync(response));
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(p1.Id, text, StringComparison.Ordinal); // 実際の患者を教えない
        Assert.Equal("accepted", (await GetEncounterAsync(s.Clerk, id))["status"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    public async Task REQ103_5_cancel_is_allowed_while_in_examination_when_no_record_exists_and_dietitian_cannot_cancel()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, id, patient.Id)).StatusCode);
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);

        Assert.Equal(HttpStatusCode.Forbidden, (await CancelAsync(dietitian, id, patient.Id, "架空の理由")).StatusCode);
        Assert.Equal("in_examination", (await GetEncounterAsync(s.Clerk, id))["status"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, id, patient.Id, "架空の理由：診察前に帰った")).StatusCode);
        Assert.Equal("cancelled", (await GetEncounterAsync(s.Clerk, id))["status"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-105")]
    public async Task REQ103_5_encounter_with_a_record_cannot_be_cancelled_and_a_cancelled_encounter_cannot_get_a_record()
    {
        // 記録の作成（7.2 POST /api/encounters/{id}/records）は #245 の API。#245 の実装の PR で Skip を外した。
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var withRecord = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        var cancelled = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes));
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, withRecord, patient.Id)).StatusCode);
        var draft = await s.Physician.PostAsync($"{Enc}/{withRecord}/records",
            new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient.Id, ["recordType"] = "physician_soap" });
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode); // 下書きだけでも「記録がある」

        var refused = await CancelAsync(s.Clerk, withRecord, patient.Id, "架空の理由：取り消したい");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("urn:zero:problem:encounter-has-records", await ProblemTypeAsync(refused));
        Assert.Equal("in_examination", (await GetEncounterAsync(s.Clerk, withRecord))["status"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, cancelled, patient.Id, "架空の理由：選び間違い")).StatusCode);
        var late = await s.Physician.PostAsync($"{Enc}/{cancelled}/records",
            new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient.Id, ["recordType"] = "physician_soap" });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
    }

    // ---------- REQ-301 の2・REQ-105 の2：診察の開始と自動の遷移 ----------

    [Fact]
    [Trait("Req", "REQ-301-2")]
    public async Task REQ301_2_first_physician_starts_the_examination_and_a_second_physician_sees_who_started_without_changing_it()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var second = await LoginAsync(s.Tenant, "test-user-15", "架空 医師二", Role.Physician);
        var before = DateTimeOffset.UtcNow;

        var first = await StartAsync(s.Physician, id, patient.Id);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstJson = (await JsonOf(first))!;
        Assert.Equal("in_examination", (string)firstJson["status"]!);
        Assert.True((bool)firstJson["startedNow"]!);
        Assert.Equal("架空 医師一", (string)firstJson["startedBy"]!["displayName"]!);
        Assert.InRange(firstJson["startedAt"]!.GetValue<DateTimeOffset>(), before.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));

        var again = await StartAsync(second, id, patient.Id);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var againJson = (await JsonOf(again))!;
        Assert.False((bool)againJson["startedNow"]!);
        Assert.Equal("架空 医師一", (string)againJson["startedBy"]!["displayName"]!);
        Assert.Equal(firstJson["startedAt"]!.GetValue<DateTimeOffset>(), againJson["startedAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal("in_examination", (string)againJson["status"]!);
        // 遷移の行は1件だけ増えた（受付済み→診察中）。計2件（作成と開始）
        Assert.Equal(2L, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i", ("i", Guid.Parse(id))));
    }

    [Theory]
    [Trait("Req", "REQ-301-2")]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task REQ301_2_only_physicians_may_start_an_examination_and_state_stays_accepted(Role role)
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var user = await LoginAsync(s.Tenant, "test-user-16", "架空 職員", role);

        Assert.Equal(HttpStatusCode.Forbidden, (await StartAsync(user, id, patient.Id)).StatusCode);
        Assert.Equal("accepted", (await GetEncounterAsync(s.Clerk, id))["status"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Req", "REQ-301-1")]
    [Trait("Hazard", "HZ-101")]
    public async Task REQ301_1_start_with_a_patient_that_does_not_belong_to_the_encounter_is_409_and_nothing_changes()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var id = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));

        var response = await StartAsync(s.Physician, id, p2.Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("urn:zero:problem:record-context-mismatch", await ProblemTypeAsync(response));
        Assert.DoesNotContain(p1.Id, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 実際の患者を教えない
        Assert.Equal("accepted", (await GetEncounterAsync(s.Clerk, id))["status"]!.GetValue<string>());
        Assert.Equal(1L, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i", ("i", Guid.Parse(id))));
    }

    [Fact]
    [Trait("Req", "REQ-301-2")]
    public async Task REQ301_2_start_on_a_cancelled_encounter_is_409_and_missing_patient_or_unknown_encounter_is_rejected()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, id, patient.Id, "架空の理由")).StatusCode);

        var cancelled = await StartAsync(s.Physician, id, patient.Id);
        Assert.Equal(HttpStatusCode.Conflict, cancelled.StatusCode);
        Assert.Equal("urn:zero:problem:encounter-cancelled", await ProblemTypeAsync(cancelled));

        Assert.Equal(HttpStatusCode.NotFound, (await StartAsync(s.Physician, Guid.NewGuid().ToString(), patient.Id)).StatusCode);
        var noPatient = await s.Physician.PostAsync($"{Enc}/{id}/start-examination", new JsonObject());
        Assert.Equal(HttpStatusCode.BadRequest, noPatient.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    // 名前（PR #924 の臨床安全の S3、reception-list-remaining.md 15.2 の7）：#545 で手での戻し（POST status-reverts）を作ったので、
    // 「手で状態を変える道がない」とは言わず、確かめている範囲（状態を直接指定する道がないこと）だけを名乗る。
    // 手での戻しの道（status-reverts）で表にない組・前へ進める組が 400 になることは Issue545RevertAcceptanceTests の RL02 が確かめる。
    public async Task REQ105_2_status_moves_only_by_the_defined_operations_and_there_is_no_path_to_set_a_status_directly()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        Assert.Equal("accepted", RowOf(await ListAsync(s.Clerk), id)!["status"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, id, patient.Id)).StatusCode);
        Assert.Equal("in_examination", RowOf(await ListAsync(s.Clerk), id)!["status"]!.GetValue<string>());

        // 状態を直接指定する道はない（手での戻しは #545 の status-reverts だけで、ここでは試さない。RL02 が確かめる）
        foreach (var path in new[] { $"{Enc}/{id}/status", $"{Enc}/{id}/revert", $"{Enc}/{id}/reopen" })
        {
            var response = await s.Clerk.PostAsync(path, new JsonObject { ["patientId"] = patient.Id, ["status"] = "accepted", ["reason"] = "戻す" });
            Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"{path}: {(int)response.StatusCode}");
        }
        Assert.Equal("in_examination", (await GetEncounterAsync(s.Clerk, id))["status"]!.GetValue<string>());
    }

    // ---------- REQ-105 の1・7：受付一覧 ----------

    [Fact]
    [Trait("Req", "REQ-105-1")]
    [Trait("Hazard", "HZ-108")]
    [Trait("Hazard", "HZ-010")]
    public async Task REQ105_1_every_list_row_carries_its_own_patients_current_identity_even_for_look_alike_patients_and_after_a_correction()
    {
        var s = await SetUpReceptionAsync();
        static JsonObject Body(string name, string kana, string birth, string sex) => new()
        {
            ["name"] = name, ["nameKana"] = kana, ["birthDate"] = birth, ["sex"] = sex, ["duplicateDecision"] = null,
        };
        // 4人。1人目と4人目は氏名・カナが同じで生年月日だけ違う（紛らわしい組）。2・3人目は4項目がすべて違う
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Body("架空　花子", "カクウ　ハナコ", "1990-01-01", "female"));
        var p3 = await RegisterOkAsync(s.Clerk, Body("架空　次郎", "カクウ　ジロウ", "1975-07-07", "male"));
        var p4 = await RegisterOkAsync(s.Clerk, Person(5), Decision(p1.Id));
        var people = new[] { p1, p2, p3, p4 };
        var enc = new List<string>();
        for (var i = 0; i < people.Length; i++)
            enc.Add(await CreateOkAsync(s.Clerk, CreateBody(people[i].Id, s, i == 1 ? s.Diabetes : s.Internal, i == 3 ? "return" : "first")));

        // 3人目の基本情報を訂正して版を進める（受付はその前に作ってある）
        var opened = await OpenAsync(s.Clerk, p3.Id);
        var corrected = await CorrectAsync(s.Clerk, p3.Id, opened, name: "架空　三郎", nameKana: "カクウ　サブロウ", birthDate: "1975-07-08", sex: "female", reason: "試験：訂正");
        Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);

        var expected = new[]
        {
            (p1, "架空　太郎", "カクウ　タロウ", "1980-04-02", "male"),
            (p2, "架空　花子", "カクウ　ハナコ", "1990-01-01", "female"),
            (p3, "架空　三郎", "カクウ　サブロウ", "1975-07-08", "female"), // いまの版
            (p4, "架空　太郎", "カクウ　タロウ", "1980-04-06", "male"),
        };
        var list = await ListAsync(s.Clerk);
        var today = ServerClockTokyoToday();
        Assert.Equal(4, list["items"]!.AsArray().Count);
        for (var i = 0; i < expected.Length; i++)
        {
            var (p, name, kana, birth, sex) = expected[i];
            var row = RowOf(list, enc[i])!;
            Assert.NotNull(row);
            Assert.Equal(p.Id, (string)row["patientId"]!);
            Assert.Equal(p.Number, (string)row["patientNumber"]!);
            Assert.Equal(name, (string)row["name"]!);
            Assert.Equal(kana, (string)row["nameKana"]!);
            Assert.Equal(birth, (string)row["birthDate"]!);
            Assert.Equal(sex, (string)row["sex"]!);
            Assert.Equal(AgeOn(DateOnly.ParseExact(birth, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), today), (int)row["age"]!);
            Assert.Equal(i == 1 ? s.Diabetes.ToString() : s.Internal.ToString(), (string)row["department"]!["id"]!);
            Assert.Equal(s.PhysicianStaff.StaffId.ToString(), (string)row["attendingPhysician"]!["staffId"]!);
            Assert.Equal(i == 3 ? "return" : "first", (string)row["visitKind"]!);
            Assert.Equal("accepted", (string)row["status"]!);
        }
    }

    [Fact]
    [Trait("Req", "REQ-105-1")]
    public async Task REQ105_1_list_rows_have_all_items_and_server_now_and_show_cancelled_encounters_as_cancelled()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s, s.Internal, "first"));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s, s.Diabetes, "return"));
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e2, p2.Id, "架空の理由")).StatusCode);

        var list = await ListAsync(s.Clerk);
        Assert.NotNull(list["serverNow"]);
        var row = RowOf(list, e1)!;
        Assert.Equal(p1.Id, (string)row["patientId"]!);
        Assert.Equal(p1.Number, (string)row["patientNumber"]!);
        Assert.Equal("架空　太郎", (string)row["name"]!);
        Assert.Equal("カクウ　タロウ", (string)row["nameKana"]!);
        Assert.Equal("1980-04-02", (string)row["birthDate"]!);
        Assert.NotNull(row["age"]);
        Assert.Equal("male", (string)row["sex"]!);
        Assert.NotNull(row["acceptedAt"]);
        Assert.Equal("内科", (string)row["department"]!["name"]!);
        Assert.Equal("架空 医師一", (string)row["attendingPhysician"]!["displayName"]!);
        Assert.Equal("first", (string)row["visitKind"]!);
        Assert.Equal("accepted", (string)row["status"]!);
        Assert.NotNull(row["billing"]); // 連携の状態の欄（#246 までは未送信）
        Assert.Equal("cancelled", (string)RowOf(list, e2)!["status"]!);
        Assert.Equal("return", (string)RowOf(list, e2)!["visitKind"]!);
    }

    [Fact]
    [Trait("Req", "REQ-105-1")]
    [Trait("Hazard", "HZ-108")]
    [Trait("Hazard", "HZ-010")]
    public async Task REQ105_1_list_rows_show_same_kana_and_mark_flags_and_the_current_version_values_after_a_correction()
    {
        var s = await SetUpReceptionAsync();
        var a = await RegisterOkAsync(s.Clerk, Person(1));
        var b = await RegisterOkAsync(s.Clerk, Person(2), Decision(a.Id)); // 同じカナ
        var c = await RegisterOkAsync(s.Clerk, new JsonObject
        {
            ["name"] = "架空　花子", ["nameKana"] = "カクウ　ハナコ", ["birthDate"] = "1990-01-01", ["sex"] = "female", ["duplicateDecision"] = null,
        });
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(s.Clerk, a.Id, b.Id, "疑い（試験の理由）")).StatusCode);
        var ea = await CreateOkAsync(s.Clerk, CreateBody(a.Id, s, acknowledged: true));
        var ec = await CreateOkAsync(s.Clerk, CreateBody(c.Id, s));

        var list = await ListAsync(s.Clerk);
        Assert.True((bool)RowOf(list, ea)!["hasSameKana"]!);
        Assert.True((bool)RowOf(list, ea)!["hasActiveIdentityLink"]!);
        Assert.False((bool)RowOf(list, ec)!["hasSameKana"]!);
        Assert.False((bool)RowOf(list, ec)!["hasActiveIdentityLink"]!);

        // 患者の基本情報を訂正すると、一覧はいまの版の値を出す（受付の行に氏名を写していない）
        var opened = await OpenAsync(s.Clerk, c.Id);
        var corrected = await CorrectAsync(s.Clerk, c.Id, opened, name: "架空　春子", nameKana: "カクウ　ハルコ", reason: "試験：氏名の誤り");
        Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);
        var after = RowOf(await ListAsync(s.Clerk), ec)!;
        Assert.Equal("架空　春子", (string)after["name"]!);
        Assert.Equal("カクウ　ハルコ", (string)after["nameKana"]!);
    }

    [Fact]
    [Trait("Req", "REQ-105-1")]
    public async Task REQ105_1_list_returns_identity_row_only_never_address_or_phone_and_only_today_is_accepted()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));

        var response = await s.Clerk.GetAsync(Enc);
        AssertNoPatientData(await response.Content.ReadAsStringAsync(Ct), identityRowAllowed: true);

        var otherDay = await s.Clerk.GetAsync($"{Enc}?serviceDate=2000-01-01"); // M2.5 は今日だけ
        Assert.Equal(HttpStatusCode.BadRequest, otherDay.StatusCode);
    }

    [Theory]
    [Trait("Req", "REQ-105-1")]
    [InlineData(Role.Physician, true)]
    [InlineData(Role.Nurse, true)]
    [InlineData(Role.Clerk, true)]
    [InlineData(Role.Dietitian, false)]
    [InlineData(Role.Admin, false)]
    public async Task REQ105_1_list_and_single_encounter_are_visible_to_physician_nurse_and_clerk_only(Role role, bool allowed)
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var user = await LoginAsync(s.Tenant, "test-user-16", "架空 職員", role);

        var list = await user.GetAsync(Enc);
        var one = await user.GetAsync($"{Enc}/{id}");
        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, one.StatusCode);
        if (!allowed)
        {
            AssertNoPatientData(await list.Content.ReadAsStringAsync(Ct));
            Assert.DoesNotContain("架空　太郎", await list.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Req", "REQ-105-7")]
    public async Task REQ105_7_single_encounter_carries_patient_id_and_physician_name_but_no_identity_information()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));

        var response = await s.Physician.GetAsync($"{Enc}/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains(patient.Id, text, StringComparison.Ordinal);
        Assert.Contains("架空 医師一", text, StringComparison.Ordinal);
        AssertNoPatientData(text); // 氏名・カナ・住所・電話は入らない
        Assert.DoesNotContain("1980-04-02", text, StringComparison.Ordinal);
    }

    // ---------- IPatientVisitInfo（patients.md 7.2） ----------

    [Fact]
    [Trait("Req", "REQ-702-1")]
    public async Task IPatientVisitInfo_opening_a_patient_with_an_encounter_today_is_recorded_as_with_appointment_and_shows_the_last_visit_date()
    {
        var s = await SetUpReceptionAsync();
        var withEncounter = await RegisterOkAsync(s.Clerk, Person(1));
        var without = await RegisterOkAsync(s.Clerk, Person(2), Decision(withEncounter.Id));
        await CreateOkAsync(s.Clerk, CreateBody(withEncounter.Id, s));
        var tokyoToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);

        var detail = await OpenAsync(s.Clerk, withEncounter.Id);
        Assert.True((bool)detail["visitInfoAvailable"]!);
        Assert.Equal(tokyoToday.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), (string)detail["lastVisitDate"]!);
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "patient.viewed", withEncounter.Id));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "patient.viewed_without_appointment", withEncounter.Id));

        var other = await OpenAsync(s.Clerk, without.Id);
        Assert.Null(other["lastVisitDate"]);
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "patient.viewed_without_appointment", without.Id));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "patient.viewed", without.Id));
    }

    [Fact]
    [Trait("Req", "REQ-702-1")]
    [Trait("Hazard", "HZ-108")]
    [Trait("Hazard", "HZ-003")]
    public async Task IPatientVisitInfo_a_cancelled_encounter_is_not_counted_so_the_patient_is_opened_without_appointment_and_has_no_last_visit()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, id, patient.Id, "架空の理由：誤って作った")).StatusCode);

        var detail = await OpenAsync(s.Clerk, patient.Id);

        Assert.Null(detail["lastVisitDate"]); // 誤って作った受付で「来院あり」にしない
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "patient.viewed_without_appointment", patient.Id));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "patient.viewed", patient.Id));
    }

    [Fact]
    [Trait("Req", "REQ-301-2")]
    [Trait("Hazard", "HZ-109")]
    public async Task opening_the_encounter_or_the_patient_does_not_start_the_examination()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));

        await GetEncounterAsync(s.Physician, id);
        await OpenAsync(s.Physician, patient.Id);
        await ListAsync(s.Physician);

        Assert.Equal("accepted", (await GetEncounterAsync(s.Clerk, id))["status"]!.GetValue<string>());
        Assert.Equal(1L, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i", ("i", Guid.Parse(id))));
    }

    [Theory]
    [Trait("Req", "REQ-103-3")]
    [InlineData(Role.Admin)]
    // 管理栄養士は、栄養指導の予約を作る段で診療科の候補を読むため 200 にした（appointments.md 13.11 の11、#376）。
    // 管理栄養士の 200 と受付の 403 は Issue376AppointmentScreenApiTests.REQ107_dietitian_can_read_reception_options_to_make_a_nutrition_appointment_but_not_create_an_encounter が確かめる。
    public async Task REQ103_3_reception_options_are_refused_to_staff_without_appointment_permission(Role role)
    {
        var s = await SetUpReceptionAsync();
        var user = await LoginAsync(s.Tenant, "test-user-16", "架空 職員", role);

        var response = await user.GetAsync("/api/reception/options");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("架空 医師一", text, StringComparison.Ordinal);
    }

    // ---------- 認証・偽造リクエスト対策 ----------

    [Fact]
    [Trait("Req", "REQ-103-2")]
    public async Task REQ103_unauthenticated_and_forged_requests_do_not_create_or_read_anything()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var anonymous = NewBrowser();

        // 口の数だけ：読む3つ
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Enc)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Enc}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/reception/options")).StatusCode);
        // 書く3つ：未認証は 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateAsync(anonymous, CreateBody(patient.Id, s, s.Diabetes))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await StartAsync(anonymous, id, patient.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CancelAsync(anonymous, id, patient.Id, "架空の理由")).StatusCode);

        // 書く3つ：偽造リクエスト対策の合言葉なしは通らず、何も変わらない（ログイン済みの職員の合言葉なし）
        var noTokenCreate = await s.Clerk.SendAsync(HttpMethod.Post, Enc, CreateBody(patient.Id, s, s.Diabetes), withAntiforgery: false);
        Assert.False(noTokenCreate.IsSuccessStatusCode, $"create {(int)noTokenCreate.StatusCode}");
        var noTokenStart = await s.Physician.SendAsync(HttpMethod.Post, $"{Enc}/{id}/start-examination", new JsonObject { ["patientId"] = patient.Id }, withAntiforgery: false);
        Assert.False(noTokenStart.IsSuccessStatusCode, $"start {(int)noTokenStart.StatusCode}");
        var noTokenCancel = await s.Clerk.SendAsync(HttpMethod.Post, $"{Enc}/{id}/cancel", new JsonObject { ["patientId"] = patient.Id, ["reason"] = "架空の理由" }, withAntiforgery: false);
        Assert.False(noTokenCancel.IsSuccessStatusCode, $"cancel {(int)noTokenCancel.StatusCode}");

        Assert.Equal(1, await CountEncountersAsync(s.Tenant));
        Assert.Equal("accepted", (await GetEncounterAsync(s.Clerk, id))["status"]!.GetValue<string>());
    }

    // ---------- 監査とログ ----------

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task AUDIT_create_cancel_start_and_list_leave_records_without_the_reason_text_or_patient_data_and_logs_stay_clean()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        var id2 = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes));
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, id, patient.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, id2, patient.Id, "秘匿理由：架空の取消の理由")).StatusCode);
        await ListAsync(s.Clerk);

        Assert.Equal(2, await CountAuditAsync(s.Tenant, "reception.encounter_created", patient.Id));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.encounter_cancelled", patient.Id));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.status_changed", patient.Id)); // 作成・取消を除く遷移（診察の開始）
        Assert.True(await CountAuditAsync(s.Tenant, "reception.list_viewed", null) >= 1);

        Assert.False(await AuditRowsContainAsync(s.Tenant, "秘匿理由"));
        Assert.False(await AuditRowsContainAsync(s.Tenant, "架空　太郎"));
        AssertLogsDoNotContain("秘匿理由", "架空　太郎", "カクウ", "架空県", "000-0000-");
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Hazard", "HZ-109")]
    public async Task AUDIT_failure_paths_do_not_copy_the_reason_text_into_the_response_body_or_the_logs()
    {
        // 失敗の経路（400・409）でも、理由の文字列を本文・ログに写さない（visit-flow.md 7・9.3節。#257 のセキュリティの推奨）
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var id = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        const string marker = "秘匿理由の目印";
        var tooLong = marker + new string('あ', 200);

        var responses = new List<HttpResponseMessage>
        {
            await CreateAsync(s.Clerk, CreateBody(p1.Id, s, sameDayReason: tooLong)), // 400（長すぎる）
            await CancelAsync(s.Clerk, id, p1.Id, tooLong), // 400（長すぎる）
            await CancelAsync(s.Clerk, id, p2.Id, marker), // 409（別の患者）
        };
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, id, p1.Id, "架空の理由：最初の取消")).StatusCode);
        responses.Add(await CancelAsync(s.Clerk, id, p1.Id, marker)); // 409（別の理由での二度目）

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.Conflict, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode));
        foreach (var response in responses)
            Assert.DoesNotContain(marker, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.False(await AuditRowsContainAsync(s.Tenant, marker));
        AssertLogsDoNotContain(marker);
    }

    [Fact]
    [Trait("Req", "REQ-103-2")]
    [Trait("Hazard", "HZ-109")]
    public async Task stopped_midway_when_the_audit_cannot_be_written_no_encounter_or_transition_is_left()
    {
        // 完了の定義の「途中で止まった」：監査を書けないときは、業務の書き込みも残らない（ADR-0012、visit-flow.md 9.1節の最後の行）
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        var transitions = await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i", ("i", Guid.Parse(id)));
        await using (var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var revoke = new Npgsql.NpgsqlCommand("REVOKE INSERT ON audit.audit_entry FROM zero_app", admin);
            await revoke.ExecuteNonQueryAsync(Ct);
        }

        var create = await CreateAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes));
        var start = await StartAsync(s.Physician, id, patient.Id);
        var cancel = await CancelAsync(s.Clerk, id, patient.Id, "架空の理由");

        Assert.All(new[] { create, start, cancel }, r => Assert.True((int)r.StatusCode >= 500, $"{(int)r.StatusCode}"));
        Assert.Equal(1, await CountEncountersAsync(s.Tenant));
        Assert.Equal(transitions, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i", ("i", Guid.Parse(id))));
        Assert.Equal("accepted", await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @i", ("i", Guid.Parse(id))));
    }

    // ---------- 医療機関の分離（REQ-703） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task ISO_another_clinics_user_cannot_read_or_write_an_encounter_and_the_answer_equals_that_of_a_nonexistent_id()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var patientA = await RegisterOkAsync(a.Clerk, Person(1));
        var idA = await CreateOkAsync(a.Clerk, CreateBody(patientA.Id, a));

        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var patientB = await RegisterOkAsync(b.Clerk, Person(5));
        var countA = await CountEncountersAsync(a.Tenant);

        // 読み：別の医療機関の受付ID は、存在しない ID と同じ応答（状態・本文）
        var missing = Guid.NewGuid().ToString();
        var foreign = await b.Clerk.GetAsync($"{Enc}/{idA}");
        var unknown = await b.Clerk.GetAsync($"{Enc}/{missing}");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(unknown.StatusCode, foreign.StatusCode);
        Assert.Equal((await unknown.Content.ReadAsStringAsync(Ct)).Replace(missing, "X", StringComparison.Ordinal),
            (await foreign.Content.ReadAsStringAsync(Ct)).Replace(idA, "X", StringComparison.Ordinal));

        // 書き：開始・取消。存在しない受付IDと本文まで同じ（#257 のレビューの推奨。REQ-703 の2）
        var foreignStart = await StartAsync(b.Physician, idA, patientA.Id);
        var unknownStart = await StartAsync(b.Physician, missing, patientA.Id);
        Assert.Equal(HttpStatusCode.NotFound, foreignStart.StatusCode);
        Assert.Equal(unknownStart.StatusCode, foreignStart.StatusCode);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await unknownStart.Content.ReadAsStringAsync(Ct), await foreignStart.Content.ReadAsStringAsync(Ct)));
        var foreignCancel = await CancelAsync(b.Clerk, idA, patientA.Id, "架空の理由");
        var unknownCancel = await CancelAsync(b.Clerk, missing, patientA.Id, "架空の理由");
        Assert.Equal(HttpStatusCode.NotFound, foreignCancel.StatusCode);
        Assert.Equal(unknownCancel.StatusCode, foreignCancel.StatusCode);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await unknownCancel.Content.ReadAsStringAsync(Ct), await foreignCancel.Content.ReadAsStringAsync(Ct)));
        Assert.Equal("accepted", (await GetEncounterAsync(a.Clerk, idA))["status"]!.GetValue<string>());

        // 書き：Bの利用者がAの患者・Aの診療科・Aの医師で受付を作ろうとしても、作られない
        var withForeignPatient = await CreateAsync(b.Clerk, CreateBody(patientA.Id, b));
        Assert.Equal(HttpStatusCode.NotFound, withForeignPatient.StatusCode);
        var withForeignDepartment = await CreateAsync(b.Clerk, CreateBody(patientB.Id, b, department: a.Internal));
        Assert.False(withForeignDepartment.IsSuccessStatusCode);
        var withForeignPhysician = await CreateAsync(b.Clerk, CreateBody(patientB.Id, b, physician: a.PhysicianStaff.StaffId));
        Assert.False(withForeignPhysician.IsSuccessStatusCode);
        // 別の医療機関の診療科・医師の応答は、存在しない診療科・医師の応答と状態・本文まで同じ（実在の手がかりを与えない。#257 のセキュリティの推奨）
        var withUnknownDepartment = await CreateAsync(b.Clerk, CreateBody(patientB.Id, b, department: Guid.NewGuid()));
        var withUnknownPhysician = await CreateAsync(b.Clerk, CreateBody(patientB.Id, b, physician: Guid.NewGuid()));
        Assert.Equal(withUnknownDepartment.StatusCode, withForeignDepartment.StatusCode);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            await withUnknownDepartment.Content.ReadAsStringAsync(Ct), await withForeignDepartment.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(withUnknownPhysician.StatusCode, withForeignPhysician.StatusCode);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            await withUnknownPhysician.Content.ReadAsStringAsync(Ct), await withForeignPhysician.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(countA, await CountEncountersAsync(a.Tenant));
        Assert.Equal(0, await CountEncountersAsync(b.Tenant));

        // 一覧・選択肢にAの情報が出ない
        var listB = await b.Clerk.GetAsync(Enc);
        var textB = await listB.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(idA, textB, StringComparison.Ordinal);
        Assert.DoesNotContain(patientA.Id, textB, StringComparison.Ordinal);
        var optionsB = await (await b.Clerk.GetAsync("/api/reception/options")).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(a.Internal.ToString(), optionsB, StringComparison.Ordinal);
        Assert.DoesNotContain(a.PhysicianStaff.StaffId.ToString(), optionsB, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task ISO_two_clinics_with_the_same_patient_number_and_same_day_do_not_see_each_others_same_day_conflict()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pa = await RegisterOkAsync(a.Clerk, Person(1));
        var pb = await RegisterOkAsync(b.Clerk, Person(1)); // 同じ入力。患者番号も同じになりうる

        await CreateOkAsync(a.Clerk, CreateBody(pa.Id, a));
        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(b.Clerk, CreateBody(pb.Id, b))).StatusCode); // Bには「同じ日の受付」がない
        Assert.Equal(1, await CountEncountersAsync(a.Tenant));
        Assert.Equal(1, await CountEncountersAsync(b.Tenant));
    }
}
