using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #429（BL-3）の受入試験：レセコンの受付から ZERO の受付を作る口 <c>POST /api/billing/receipt-visits/encounters</c>（設計メモ 6.4・6.4.1。受入条件4・6、M3B-12・M3B-14、
/// HZ-106・HZ-108・HZ-205）。
/// 並び：正常（受付と結び付けが1つで、患者・診療科は対応から）→ 予約 → 冪等（順を当てて確かめた場合）→ 別の患者・識別情報 → 同一人物の疑いの印 →
/// 同じ日・同じ診療科 → 業務の 409（今日でない・結び付け済み・一覧にない・設定）→ 途中で止まる（Rejected で何も残らない）→ 患者の対応の付け替え → 同時。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue429CreateFromReceiptTests : Issue429Base
{
    private sealed record Ready(Setup S, Person429 P, string Number, DateOnly Today, string VisitRef);

    private async Task<Ready> ReadyAsync(string physician = "D0001", string department = "01")
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var visitRef = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate, department, physician);
        return new Ready(s, p, number, today, visitRef);
    }

    private async Task<string?> EncounterValueAsync(string encounterId, string column) =>
        (await ScalarAdminAsync($"SELECT {column}::text FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(encounterId))))?.ToString();

    private async Task<long> EncountersOfAsync(string patientId) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM reception.encounter WHERE patient_id = @p", ("p", Guid.Parse(patientId))), System.Globalization.CultureInfo.InvariantCulture);

    // ======================= 正常 =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B14_creating_from_a_receipt_visit_makes_one_encounter_and_one_receipt_system_link_with_the_patient_and_department_taken_from_the_links()
    {
        var r = await ReadyAsync(department: "03");
        var body = await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef)), HttpStatusCode.Created);
        var e = (string)body!["encounterId"]!;
        Assert.Equal(r.P.PatientId, (string?)body["patient"]?["patientId"]);
        Assert.Equal(r.P.ZeroNumber, (string?)body["patient"]?["patientNumber"]);
        Assert.NotNull((string?)body["patient"]?["name"]);
        Assert.False((bool?)body["physicianDiffers"] ?? true);

        Assert.Equal(r.P.PatientId, await EncounterValueAsync(e, "patient_id"));
        Assert.Equal(r.S.Diabetes.ToString(), await EncounterValueAsync(e, "department_id")); // 診療科は対応（03 → 糖尿病内科）から
        var link = await VisitLinkRowAsync(e);
        Assert.Equal("receipt_system", (string?)link!["owner"]);
        Assert.Equal(Guid.Parse(r.P.PatientId), (Guid)link["patient_id"]!);
        Assert.Equal(r.Number, (string?)link["external_patient_number"]);
        Assert.Equal(r.VisitRef, (string?)link["external_visit_ref"]);
        Assert.Equal(1, await CountAuditAsync(r.S.Tenant, "reception.encounter_created", r.P.PatientId));
        Assert.Equal(1, await CountAuditAsync(r.S.Tenant, "billing_link.receipt_visit_linked", r.P.PatientId));

        // 受付一覧に出て、来院は送らない
        Assert.NotNull(RowOf(await ListAsync(r.S.Clerk), e));
        await AssertStatusAsync(await SubmitAsync(r.S.Clerk, e, r.P.PatientId), HttpStatusCode.Conflict, "visit-registration-not-used");
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B14_the_department_cannot_be_changed_by_the_body_and_a_different_physician_is_shown_not_stopped()
    {
        var r = await ReadyAsync(physician: "D0002", department: "01");
        var body = CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef);
        body["departmentId"] = r.S.Diabetes.ToString(); // 本文で診療科を変えようとしても、対応（01 → 内科）から決まる（知らない項目として 400 でもよい）
        var response = await CreateFromReceiptAsync(r.S.Clerk, body);
        if (response.StatusCode == HttpStatusCode.BadRequest) return;
        var created = await AssertStatusAsync(response, HttpStatusCode.Created);
        var e = (string)created!["encounterId"]!;
        Assert.Equal(r.S.Internal.ToString(), await EncounterValueAsync(e, "department_id"));
        Assert.True((bool?)created["physicianDiffers"]);
    }

    // ======================= 予約（HZ-205） =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-205")]
    public async Task M3B14_creating_with_an_appointment_of_the_patient_marks_the_appointment_arrived_and_one_of_another_patient_is_409_and_leaves_nothing()
    {
        var r = await ReadyAsync();
        var other = await PatientAsync(r.S, 2, NewNumber());
        var othersAppointment = await SeedBookedAsync(r.S, other.PatientId, r.Today);
        var before = await WrittenAsync(r.S.Tenant);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, appointmentId: othersAppointment)),
            HttpStatusCode.Conflict, "appointment-patient-mismatch");
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
        Assert.Equal("booked", await AppointmentStatusAsync(othersAppointment));

        var mine = await SeedBookedAsync(r.S, r.P.PatientId, r.Today);
        var body = await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, appointmentId: mine)), HttpStatusCode.Created);
        Assert.Equal(mine, (string?)body!["appointmentId"]);
        Assert.Equal("arrived", await AppointmentStatusAsync(mine));
        Assert.Equal(mine, await EncounterValueAsync((string)body["encounterId"]!, "appointment_id"));
    }

    // ======================= 冪等（6.4.1 の「順を当てて確かめた場合」） =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B14_a_resend_with_the_same_request_id_and_content_after_success_is_200_with_the_same_encounter_without_calling_the_other_side()
    {
        var r = await ReadyAsync();
        var requestId = Guid.NewGuid();
        var first = await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, requestId)), HttpStatusCode.Created);
        var e = (string)first!["encounterId"]!;

        // 部品を呼ばないこと：一覧を故障にしても 200 で返る
        FailVisitList(r.S.Tenant.Id, r.Today);
        var again = await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, requestId)), HttpStatusCode.OK);
        Assert.Equal(e, (string?)again!["encounterId"]);
        Assert.Equal(r.P.PatientId, (string?)again["patient"]?["patientId"]);
        Assert.True(again["physicianDiffers"] is null, "送り直しでは相手を読まないので physicianDiffers は null");
        Assert.Equal(1, await EncountersOfAsync(r.P.PatientId));
        Assert.Equal(1, await VisitLinksAsync(r.S.Tenant));
        Assert.Equal(1, await CountAuditAsync(r.S.Tenant, "billing_link.receipt_visit_linked", r.P.PatientId));

        // 設定を zero に戻した後も、1回目の結果を返す
        FailVisitList(r.S.Tenant.Id, r.Today, restore: true);
        await SetOwnerAsync(r.S, ZeroOwner);
        var afterSwitch = await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, requestId)), HttpStatusCode.OK);
        Assert.Equal(e, (string?)afterSwitch!["encounterId"]);
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task M3B14_a_resend_after_the_day_changed_is_still_200_with_the_first_result()
    {
        // 日付が変わった後：DB の時刻は動かせないので、1回目の受付と結び付けの診療日を所有者の接続で前の日にして、前の日の値で送り直す
        var r = await ReadyAsync();
        var requestId = Guid.NewGuid();
        var first = await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, requestId)), HttpStatusCode.Created);
        var e = (string)first!["encounterId"]!;
        var yesterday = r.Today.AddDays(-1);
        await ScalarAdminAsync("UPDATE billing_link.visit_link SET service_date = @d WHERE encounter_id = @e", ("d", yesterday), ("e", Guid.Parse(e)));

        var again = await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, yesterday, r.VisitRef, requestId)), HttpStatusCode.OK);
        Assert.Equal(e, (string?)again!["encounterId"]);
        Assert.Equal(1, await EncountersOfAsync(r.P.PatientId));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B14_the_same_request_id_with_another_patient_or_another_receipt_visit_is_409_request_id_reused_and_nothing_is_added()
    {
        var r = await ReadyAsync();
        var requestId = Guid.NewGuid();
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, requestId)), HttpStatusCode.Created);

        var otherNumber = NewNumber();
        var other = await PatientAsync(r.S, 2, otherNumber);
        var otherRef = ReceiptSide(r.S.Tenant.Id, otherNumber, r.Today, other.NameKana, other.BirthDate, time: new TimeOnly(10, 0, 0));
        var before = await WrittenAsync(r.S.Tenant);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, other.PatientId, r.Today, otherRef, requestId)), HttpStatusCode.Conflict, "request-id-reused");
        var secondOfSame = ReceiptSide(r.S.Tenant.Id, r.Number, r.Today, r.P.NameKana, r.P.BirthDate, time: new TimeOnly(16, 0, 0));
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, secondOfSame, requestId)), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task M3B14_a_request_id_already_used_at_the_reception_window_is_409_request_id_reused_on_the_create_route()
    {
        var r = await ReadyAsync();
        var requestId = Guid.NewGuid();
        var other = await PatientAsync(r.S, 2, NewNumber());
        _ = await CreateOkAsync(r.S.Clerk, CreateBody(other.PatientId, r.S, requestId: requestId));
        var before = await WrittenAsync(r.S.Tenant);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, requestId)), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B14_another_request_id_for_the_same_receipt_visit_is_409_receipt_visit_already_linked_with_the_encounter_id()
    {
        var r = await ReadyAsync();
        var first = await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef)), HttpStatusCode.Created);
        var body = await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef)), HttpStatusCode.Conflict, "receipt-visit-already-linked");
        Assert.Equal((string)first!["encounterId"]!, (string?)body!["encounterId"] ?? (string?)body["existingEncounter"]?["encounterId"]);
        Assert.Equal(1, await EncountersOfAsync(r.P.PatientId));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task M3B14_a_resend_after_the_first_was_rolled_back_is_judged_again_the_same_way()
    {
        // 1回目が手順10の途中で取り消された（同一人物の疑いの印で Rejected）→ 何も残らない → 同じ requestId の送り直しは同じ判定（409）→ 印を確かめて送ると作れる
        var r = await ReadyAsync();
        var twin = await RegisterOkAsync(r.S.Clerk, Distinct(9));
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(r.S.Clerk, r.P.PatientId, twin.Id, "試験用の印")).StatusCode);
        var requestId = Guid.NewGuid();
        var before = await WrittenAsync(r.S.Tenant);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, requestId)), HttpStatusCode.Conflict, "identity-link-acknowledgement-required");
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, requestId)), HttpStatusCode.Conflict, "identity-link-acknowledgement-required");
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, requestId, identityLinkAcknowledged: true)), HttpStatusCode.Created);
        Assert.Equal(1, await VisitLinksAsync(r.S.Tenant));
    }

    // ======================= 別の患者・識別情報（M3B-12） =======================

    [Fact]
    [Trait("Req", "REQ-103-7")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B12_the_body_patient_different_from_the_patient_of_the_patient_link_is_409_record_context_mismatch_and_nothing_is_written()
    {
        var r = await ReadyAsync();
        var other = await PatientAsync(r.S, 2, NewNumber()); // 画面が別の患者を開いたまま残っている
        var before = await WrittenAsync(r.S.Tenant);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, other.PatientId, r.Today, r.VisitRef)), HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-103-7")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B12_a_receipt_visit_whose_patient_number_has_no_patient_link_is_409_patient_link_missing()
    {
        var r = await ReadyAsync();
        var unlinkedRef = ReceiptSide(r.S.Tenant.Id, NewNumber(), r.Today, r.P.NameKana, r.P.BirthDate, time: new TimeOnly(11, 0, 0));
        var before = await WrittenAsync(r.S.Tenant);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, unlinkedRef)), HttpStatusCode.Conflict, "patient-link-missing");
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-103-7")]
    [Trait("Hazard", "HZ-108")]
    [InlineData("kana")]
    [InlineData("birth")]
    [InlineData("missing")]
    public async Task M3B12_a_wrong_patient_link_stops_create_with_409_identity_mismatch_and_nothing_is_written(string variant)
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var visitRef = variant switch
        {
            "kana" => ReceiptSide(s.Tenant.Id, number, today, "ベツジン　ハナコ", p.BirthDate),
            "birth" => ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate.AddDays(1)),
            _ => ReceiptSide(s.Tenant.Id, number, today, null, null),
        };
        var before = await WrittenAsync(s.Tenant);
        await AssertStatusAsync(await CreateFromReceiptAsync(s.Clerk, CreateFromBody(s, p.PatientId, today, visitRef)), HttpStatusCode.Conflict, "receipt-patient-identity-mismatch");
        Assert.Equal(before, await WrittenAsync(s.Tenant));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "reception.encounter_created", p.PatientId));
        // 6.2：相手の識別情報（患者番号・カナ・生年月日）はログに出さない
        AssertNoWordInLogs(number, "ベツジン", "ハナコ", p.BirthDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), p.BirthDate.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [Trait("Req", "REQ-103-7")]
    [Trait("Hazard", "HZ-108")]
    [InlineData(null)]
    [InlineData(false)]
    public async Task M3B12_create_without_identity_confirmed_true_is_400(bool? confirmed)
    {
        var r = await ReadyAsync();
        var before = await WrittenAsync(r.S.Tenant);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, identityConfirmed: confirmed)), HttpStatusCode.BadRequest);
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-103-7")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B12_a_patient_with_an_identity_link_needs_identity_link_acknowledged_like_the_reception_window()
    {
        var r = await ReadyAsync();
        var twin = await RegisterOkAsync(r.S.Clerk, Distinct(8));
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(r.S.Clerk, r.P.PatientId, twin.Id, "試験用の印")).StatusCode);
        var before = await WrittenAsync(r.S.Tenant);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, identityLinkAcknowledged: false)),
            HttpStatusCode.Conflict, "identity-link-acknowledgement-required");
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, identityLinkAcknowledged: true)), HttpStatusCode.Created);
    }

    // ======================= 同じ日・同じ診療科 =======================

    [Theory]
    [Trait("Req", "REQ-103-4")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task M3B14_an_existing_same_day_same_department_encounter_always_gives_409_same_day_encounter_exists_with_its_id_and_link_state_even_with_a_reason(bool existingLinked)
    {
        var r = await ReadyAsync();
        var existing = await EncounterAsync(r.S, r.P.PatientId); // 内科（01）
        if (existingLinked)
        {
            var earlier = ReceiptSide(r.S.Tenant.Id, r.Number, r.Today, r.P.NameKana, r.P.BirthDate, time: new TimeOnly(8, 30, 0));
            await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, existing, r.P.PatientId, r.Today, earlier), HttpStatusCode.OK);
        }

        var before = await WrittenAsync(r.S.Tenant);
        var body = CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef);
        body["sameDayReason"] = "同じ日の再診（試験）"; // 作る口は理由を受けない（入れても2つ目はできない。知らない項目として 400 でもよい）
        var response = await CreateFromReceiptAsync(r.S.Clerk, body);
        if (response.StatusCode != HttpStatusCode.BadRequest)
        {
            var problem = await AssertStatusAsync(response, HttpStatusCode.Conflict, "same-day-encounter-exists");
            Assert.Equal(existing, (string?)problem!["existingEncounter"]?["encounterId"]);
            Assert.Equal(existingLinked, (bool?)problem["existingEncounterLinked"]);
        }

        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
        body.Remove("sameDayReason");
        var plain = await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, body), HttpStatusCode.Conflict, "same-day-encounter-exists");
        Assert.Equal(existing, (string?)plain!["existingEncounter"]?["encounterId"]);
        Assert.Equal(existingLinked, (bool?)plain["existingEncounterLinked"]);
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
    }

    // ======================= 業務の 409・503 =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task M3B14_a_receipt_visit_of_another_day_is_409_not_today_a_cancelled_one_is_409_not_found_and_a_list_failure_is_503()
    {
        var r = await ReadyAsync();
        var yesterday = r.Today.AddDays(-1);
        var old = ReceiptSide(r.S.Tenant.Id, r.Number, yesterday, r.P.NameKana, r.P.BirthDate);
        var before = await WrittenAsync(r.S.Tenant);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, yesterday, old)), HttpStatusCode.Conflict, "receipt-visit-not-today");

        var cancelled = ReceiptSide(r.S.Tenant.Id, r.Number, r.Today, r.P.NameKana, r.P.BirthDate, department: "03");
        Means().CancelReceiptSide(r.S.Tenant.Id, cancelled);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, cancelled)), HttpStatusCode.Conflict, "receipt-visit-not-found");
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, "NOSUCHREF1")), HttpStatusCode.Conflict, "receipt-visit-not-found");

        FailVisitList(r.S.Tenant.Id, r.Today);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef)), HttpStatusCode.ServiceUnavailable, "receipt-visit-list-unavailable");
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task M3B14_a_receipt_department_without_a_department_link_is_409_department_link_missing()
    {
        var r = await ReadyAsync();
        var unmapped = ReceiptSide(r.S.Tenant.Id, r.Number, r.Today, r.P.NameKana, r.P.BirthDate, department: "08"); // 模擬は知るが対応表にない
        var before = await WrittenAsync(r.S.Tenant);
        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, unmapped)), HttpStatusCode.Conflict, "department-link-missing");
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
    }

    // ======================= 患者の対応の付け替え（手順7の後・トランザクションの前） =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B14_moving_the_patient_number_to_another_patient_between_step_7_and_the_transaction_is_409_mismatch_and_leaves_neither_encounter_nor_link()
    {
        // 番号から引き直す変異（visit_link を、レセコンの受付の患者番号でいまの対応から引く）で落ちる
        var r = await ReadyAsync();
        var p2 = await PatientAsync(r.S, 2, null);
        BeforeIdentityKeyRead = () => MovePatientLinkAsOwnerAsync(r.S, r.Number, r.P.PatientId, NewNumber(), p2.PatientId);
        var before = await WrittenAsync(r.S.Tenant);

        await AssertStatusAsync(await CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef)), HttpStatusCode.Conflict, "receipt-visit-mismatch");
        Assert.Null(BeforeIdentityKeyRead); // 差し込みが走った（手順8の読みを通った）
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
        Assert.Equal(0, await EncountersOfAsync(r.P.PatientId));
        Assert.Equal(0, await EncountersOfAsync(p2.PatientId));
    }

    // ======================= 同時 =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B14_creating_twice_at_once_from_the_same_receipt_visit_leaves_one_encounter_and_one_link()
    {
        // patient_day のロックか一意制約のやり直しを外す変異で落ちる
        var r = await ReadyAsync();
        var results = await Task.WhenAll(
            CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef)),
            CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef)),
            CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef)));
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Created);
        Assert.All(results, x => Assert.True(x.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict, $"5xx にしない：{(int)x.StatusCode}"));
        Assert.Equal(1, await EncountersOfAsync(r.P.PatientId));
        Assert.Equal(1, await VisitLinksAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B14_the_same_request_id_sent_twice_at_once_leaves_one_encounter_and_both_answers_point_to_it()
    {
        var r = await ReadyAsync();
        var requestId = Guid.NewGuid();
        var results = await Task.WhenAll(
            CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, requestId)),
            CreateFromReceiptAsync(r.S.Clerk, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef, requestId)));
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Created);
        var other = Assert.Single(results, x => x.StatusCode != HttpStatusCode.Created);
        Assert.True(other.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"後の方は 200（SameRequest）か 409 receipt-visit-already-linked：{(int)other.StatusCode}");
        Assert.Equal(1, await EncountersOfAsync(r.P.PatientId));
        Assert.Equal(1, await VisitLinksAsync(r.S.Tenant));
    }

    // ======================= 受付の窓口は変わらない =======================

    [Fact]
    [Trait("Req", "REQ-103-4")]
    public async Task M3B14_the_reception_window_still_answers_as_before_for_same_day_identity_link_and_idempotent_requests()
    {
        // 中の処理を1つにした後も、受付の窓口（POST /api/encounters）の応答は変わらない（今の試験 Issue244・Issue368 がそのまま通ることの一部をここでも見る）
        var r = await ReadyAsync();
        var requestId = Guid.NewGuid();
        var first = await CreateAsync(r.S.Clerk, CreateBody(r.P.PatientId, r.S, requestId: requestId));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var again = await CreateAsync(r.S.Clerk, CreateBody(r.P.PatientId, r.S, requestId: requestId));
        Assert.True(again.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created);
        Assert.Equal((string?)(await JsonOf(first))!["encounterId"], (string?)(await JsonOf(again))!["encounterId"]);
        var sameDay = await CreateAsync(r.S.Clerk, CreateBody(r.P.PatientId, r.S));
        Assert.Equal(HttpStatusCode.Conflict, sameDay.StatusCode);
        Assert.Equal(1, await EncountersOfAsync(r.P.PatientId));
        Assert.Equal(0, await VisitLinksAsync(r.S.Tenant)); // 窓口は結び付けを作らない
    }
}