using System.Net;

using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #429（BL-3）の受入試験：持ち主の設定（4.3）と、設定で分かれる来院の送信（6.1。受入条件1・4の前半・7・8、M3B-08）。
/// 並び：設定そのもの（既定・権限・不正な値）→ receipt_system の送信の 409 → 設定を変えても写した持ち主の形のまま進む → 1つの受付に送信と結び付けを並べない。
/// 実装の PR で Status=Pending を外す。
/// </summary>
public sealed class Issue429OwnerSettingTests : Issue429Base
{
    // ======================= 受入条件1：設定（ADR-0014 の安全設定。既定 zero） =======================

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC1_the_owner_setting_defaults_to_zero_so_a_clinic_that_never_set_it_sends_visits_and_cannot_use_the_receipt_visit_routes()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, NewNumber());

        // 既定（zero）：来院を送れる（受理）
        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, v)));

        // 既定（zero）：一覧・結び付け・作るの3つの口は 409 receipt-visit-link-not-used（6.4.2。部品を呼ばず、何も書かない）
        var today = await DbTodayAsync();
        var before = await WrittenAsync(s.Tenant);
        await AssertStatusAsync(await ListReceiptVisitsAsync(s.Clerk, today), HttpStatusCode.Conflict, "receipt-visit-link-not-used");
        var p = await PatientAsync(s, 2, NewNumber());
        var e = await EncounterAsync(s, p.PatientId);
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, p.PatientId, today, "X1"), HttpStatusCode.Conflict, "receipt-visit-link-not-used");
        await AssertStatusAsync(await CreateFromReceiptAsync(s.Clerk, CreateFromBody(s, p.PatientId, today, "X1")), HttpStatusCode.Conflict, "receipt-visit-link-not-used");
        var after = await WrittenAsync(s.Tenant);
        Assert.Equal(before[1..], after[1..]); // 受付は e の分だけ増え、結び付け・送信・試行・結果は増えない
        Assert.Equal(before[0] + 1, after[0]);
    }

    [Theory]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    public async Task AC1_only_a_staff_with_settings_update_can_change_the_owner_others_get_403_and_the_setting_stays(Role role)
    {
        var s = await SetUpReceptionAsync();
        var user = await LoginAsync(s.Tenant, "test-user-16", "架空 職員", role);

        var response = await PutOwnerAsync(user, s, ReceiptSystemOwner);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        // 設定は変わっていない：来院を送れる
        var v = await FinalizedVisitAsync(s, 1, NewNumber());
        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, v)));
    }

    [Theory]
    [Trait("Req", "REQ-501-5")]
    [InlineData("\"other\"")]
    [InlineData("\"ZERO\"")]
    [InlineData("\"\"")]
    [InlineData("1")]
    [InlineData("{\"owner\":\"receipt_system\"}")]
    public async Task AC1_an_owner_value_outside_zero_and_receipt_system_is_400_and_the_setting_stays(string rawJson)
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminOfAsync(s);
        var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(OwnerKey), new System.Text.Json.Nodes.JsonObject
        {
            ["value"] = System.Text.Json.Nodes.JsonNode.Parse(rawJson),
            ["useDefault"] = false,
            ["expectedRevision"] = 0,
            ["reason"] = "試験の不正な値",
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var v = await FinalizedVisitAsync(s, 1, NewNumber());
        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, v)));
    }

    // ======================= 受入条件4の前半：receipt_system では来院を送らない =======================

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC4_in_a_receipt_system_clinic_a_first_visit_send_is_409_visit_registration_not_used_and_nothing_is_written_or_sent()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var v = await FinalizedVisitAsync(s, 1, NewNumber());
        var before = await WrittenAsync(s.Tenant);

        await AssertStatusAsync(await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId), HttpStatusCode.Conflict, "visit-registration-not-used");
        // 二度押し・別の冪等キーでも同じ
        await AssertStatusAsync(await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId), HttpStatusCode.Conflict, "visit-registration-not-used");

        Assert.Equal(before, await WrittenAsync(s.Tenant));
        Assert.Equal(0, Received(s.Tenant.Id));
        Assert.Equal(0, Mock().PendingCalls(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC4_the_owner_of_one_clinic_does_not_change_the_send_of_another_clinic()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await SetOwnerAsync(a, ReceiptSystemOwner);

        var va = await FinalizedVisitAsync(a, 1, NewNumber());
        var vb = await FinalizedVisitAsync(b, 1, NewNumber());
        await AssertStatusAsync(await SubmitAsync(a.Clerk, va.EncounterId, va.PatientId), HttpStatusCode.Conflict, "visit-registration-not-used");
        Assert.Equal("accepted", Status(await SubmitOkAsync(b.Clerk, vb)));
        await AssertStatusAsync(await ListReceiptVisitsAsync(b.Clerk, await DbTodayAsync()), HttpStatusCode.Conflict, "receipt-visit-link-not-used");
    }

    // ======================= 受入条件7（M3B-08）：設定を変えても、写した持ち主の形のまま進む =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B08_after_switching_to_receipt_system_a_zero_submission_can_still_be_inquired_and_resent_in_the_zero_form()
    {
        var s = await SetUpReceptionAsync();
        var unknown = await FinalizedVisitAsync(s, 1, "99001");  // 10.2：応答しない → 不明
        var rejected = await FinalizedVisitAsync(s, 2, "99003"); // 10.2：拒否
        var unknownState = await SubmitOkAsync(s.Clerk, unknown);
        Assert.Equal("unknown", Status(unknownState));
        var rejectedState = await SubmitOkAsync(s.Clerk, rejected);
        Assert.Equal("rejected", Status(rejectedState));

        await SetOwnerAsync(s, ReceiptSystemOwner);

        // 照会も送り直しも 409 visit-registration-not-used にならない（行に写した owner = zero で進む）
        await MakeAttemptsOldAsync(s.Tenant, SubmissionIdOf(unknownState));
        var inquired = await InquireAsync(s.Clerk, SubmissionIdOf(unknownState), unknown.PatientId, unknown.EncounterId);
        Assert.NotEqual(HttpStatusCode.Conflict, inquired.StatusCode);
        var resent = await ResendAsync(s.Clerk, SubmissionIdOf(rejectedState), rejected.PatientId, rejected.EncounterId);
        Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B08_after_switching_to_receipt_system_the_resend_of_a_zero_submission_runs_the_pre_send_check_and_a_billed_visit_on_the_other_side_stops_it()
    {
        // 今の設定で分ける変異（送り直しの送る前の確かめを今の設定 receipt_system で飛ばす）で落ちる
        var s = await SetUpReceptionAsync();
        var p = await PatientAsync(s, 1, "99003"); // 10.2：拒否
        var v = await FinalizedVisitAsync(s, 1, "99003", existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
        var state = await SubmitOkAsync(s.Clerk, v);
        Assert.Equal("rejected", Status(state));

        await SetOwnerAsync(s, ReceiptSystemOwner);
        var today = await DbTodayAsync();
        // 同じ患者・日・診療科の、結び付けのないレセコンの受付（ORCA の受付画面で受け付けた来院）
        _ = ReceiptSide(s.Tenant.Id, "99003", today, p.NameKana, p.BirthDate);
        var receivedBefore = Received(s.Tenant.Id);
        var before = await WrittenAsync(s.Tenant);

        await AssertStatusAsync(await ResendAsync(s.Clerk, SubmissionIdOf(state), v.PatientId, v.EncounterId), HttpStatusCode.Conflict, "receipt-visit-exists-elsewhere");

        Assert.Equal(before, await WrittenAsync(s.Tenant));
        Assert.Equal(receivedBefore, Received(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B08_after_switching_back_to_zero_an_encounter_with_a_receipt_system_link_still_does_not_send_a_visit()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var today = await DbTodayAsync();
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var visitRef = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate);
        var v = await FinalizedVisitAsync(s, 1, number, existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, v.EncounterId, p.PatientId, today, visitRef), HttpStatusCode.OK);

        await SetOwnerAsync(s, ZeroOwner);
        var before = await WrittenAsync(s.Tenant);
        await AssertStatusAsync(await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId), HttpStatusCode.Conflict, "visit-registration-not-used");
        Assert.Equal(before, await WrittenAsync(s.Tenant));
        Assert.Equal(0, Received(s.Tenant.Id));
        // 結び付けはそのまま残る（6.4.2）
        Assert.Equal(1, await VisitLinksOfAsync(v.EncounterId));
    }

    // ======================= 受入条件8（M3B-07・08）：1つの受付に送信と結び付けを並べない =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B08_linking_a_receipt_visit_to_an_encounter_with_a_rejected_zero_submission_is_409_visit_registration_exists_and_no_link_is_made()
    {
        var s = await SetUpReceptionAsync();
        var p = await PatientAsync(s, 1, "99003");
        var v = await FinalizedVisitAsync(s, 1, "99003", existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
        Assert.Equal("rejected", Status(await SubmitOkAsync(s.Clerk, v)));

        await SetOwnerAsync(s, ReceiptSystemOwner);
        var today = await DbTodayAsync();
        var visitRef = ReceiptSide(s.Tenant.Id, "99003", today, p.NameKana, p.BirthDate);

        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, v.EncounterId, p.PatientId, today, visitRef), HttpStatusCode.Conflict, "visit-registration-exists");
        Assert.Equal(0, await VisitLinksAsync(s.Tenant));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "billing_link.receipt_visit_linked", null));
    }

    [Theory]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task M3B08_a_resend_or_inquiry_of_a_zero_submission_on_an_encounter_that_has_a_visit_link_is_409_visit_registration_not_used_and_calls_nothing(bool inquiry)
    {
        // 送り直し・照会の結び付けの確かめを外す変異で落ちる。結び付けは、確かめを越えた状態として所有者の接続で入れる
        var s = await SetUpReceptionAsync();
        var number = inquiry ? "99001" : "99003";
        var p = await PatientAsync(s, 1, number);
        var v = await FinalizedVisitAsync(s, 1, number, existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
        var state = await SubmitOkAsync(s.Clerk, v);
        Assert.Equal(inquiry ? "unknown" : "rejected", Status(state));

        var today = await DbTodayAsync();
        // 識別子は架空の値（99001 の送信は模擬の相手に受付を残すので、同じ鍵にレセコンの側の受付は作れない）
        var visitRef = $"QA{Guid.NewGuid().ToString("N")[..10]}";
        await InsertVisitLinkAsOwnerAsync(s, v.EncounterId, p.PatientId, number, today, visitRef);
        if (inquiry) await MakeAttemptsOldAsync(s.Tenant, SubmissionIdOf(state));
        var receivedBefore = Received(s.Tenant.Id);
        var before = await WrittenAsync(s.Tenant);

        var response = inquiry
            ? await InquireAsync(s.Clerk, SubmissionIdOf(state), v.PatientId, v.EncounterId)
            : await ResendAsync(s.Clerk, SubmissionIdOf(state), v.PatientId, v.EncounterId);
        await AssertStatusAsync(response, HttpStatusCode.Conflict, "visit-registration-not-used");

        Assert.Equal(before, await WrittenAsync(s.Tenant));
        Assert.Equal(receivedBefore, Received(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B08_a_first_send_on_an_encounter_that_has_a_visit_link_is_409_visit_registration_not_used_even_when_the_owner_is_zero()
    {
        var s = await SetUpReceptionAsync();
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var v = await FinalizedVisitAsync(s, 1, number, existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
        var today = await DbTodayAsync();
        var visitRef = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate);
        await InsertVisitLinkAsOwnerAsync(s, v.EncounterId, p.PatientId, number, today, visitRef);
        var before = await WrittenAsync(s.Tenant);

        await AssertStatusAsync(await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId), HttpStatusCode.Conflict, "visit-registration-not-used");
        Assert.Equal(before, await WrittenAsync(s.Tenant));
        Assert.Equal(0, Received(s.Tenant.Id));
    }

    // ======================= 受入条件9：数えないのは owner = zero の結び付けだけ（別の入口） =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC9_a_receipt_visit_linked_by_create_to_another_encounter_is_still_counted_so_the_zero_resend_of_the_first_encounter_is_409_and_reaches_nothing()
    {
        // 手順（設計メモ 6.1・M3B-08 の別の入口）：zero で E を送って「拒否」→ receipt_system に変える → 同じ患者・日・診療科のレセコンの受付 R1（会計済みでも 16 にならない）
        // → E への結び付けが 409 visit-registration-exists → R1 から「作る」で別の受付 E2（owner = receipt_system）→ E を送り直す → 409 receipt-visit-exists-elsewhere。
        // 数えない行を owner で絞らない変異（visit_link に載った受付を全部数えない）で落ちる。
        // 作る口は同じ日・同じ ZERO の診療科の受付があると 409 same-day-encounter-exists になる（6.4.1）ので、E2 は別の ZERO の診療科にする：
        // 診療科の対応を付け替え、レセコンの診療科 01 を糖尿病内科に、内科を 07 にする（E の送信の行は 01 を写したまま）。
        var s = await SetUpReceptionAsync();
        var p = await PatientAsync(s, 1, "99003");
        var e = await FinalizedVisitAsync(s, 1, "99003", existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
        var state = await SubmitOkAsync(s.Clerk, e);
        Assert.Equal("rejected", Status(state));

        await SetOwnerAsync(s, ReceiptSystemOwner);
        var today = await DbTodayAsync();
        var r1 = ReceiptSide(s.Tenant.Id, "99003", today, p.NameKana, p.BirthDate, department: "01");
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e.EncounterId, p.PatientId, today, r1), HttpStatusCode.Conflict, "visit-registration-exists");

        var (admin, _) = await AdminOfAsync(s);
        await AssertLinkedOkAsync(await admin.PostAsync("/api/billing/department-links", new System.Text.Json.Nodes.JsonObject
        {
            ["departmentId"] = s.Internal.ToString(),
            ["receiptDepartmentCode"] = "07",
            ["reason"] = "試験の付け替え",
            ["expectedReceiptCode"] = "01",
        }));
        await AssertLinkedOkAsync(await admin.PostAsync("/api/billing/department-links", new System.Text.Json.Nodes.JsonObject
        {
            ["departmentId"] = s.Diabetes.ToString(),
            ["receiptDepartmentCode"] = "01",
            ["reason"] = "試験の付け替え",
            ["expectedReceiptCode"] = "03",
        }));
        var created = await AssertStatusAsync(await CreateFromReceiptAsync(s.Clerk, CreateFromBody(s, p.PatientId, today, r1)), HttpStatusCode.Created);
        var e2 = (string)created!["encounterId"]!;
        Assert.NotEqual(e.EncounterId, e2);
        Assert.Equal("receipt_system", (string?)(await VisitLinkRowAsync(e2))!["owner"]);

        var receivedBefore = Received(s.Tenant.Id);
        var before = await WrittenAsync(s.Tenant);
        await AssertStatusAsync(await ResendAsync(s.Clerk, SubmissionIdOf(state), e.PatientId, e.EncounterId), HttpStatusCode.Conflict, "receipt-visit-exists-elsewhere");
        Assert.Equal(before, await WrittenAsync(s.Tenant));
        Assert.Equal(receivedBefore, Received(s.Tenant.Id));
    }

    private static async Task AssertLinkedOkAsync(HttpResponseMessage response) =>
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"診療科の対応の付け替えが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
}