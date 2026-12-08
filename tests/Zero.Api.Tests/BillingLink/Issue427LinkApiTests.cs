using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #427（BL-1）の受入試験：医師・診療科の対応表の API（REQ-501 の1・5、REQ-701、REQ-702、REQ-703）と、来院の送信が対応表を使うこと（M3B-01・M3B-02）。
/// 並び：正常、権限がない、入力が不正、他の職員・他の医療機関、二重・同時、付け替え、途中で止まった（対応がなくて止まる）。
/// 実装の PR で Status=Pending を外す。
/// </summary>
public sealed class Issue427LinkApiTests : Issue427Base
{
    private const string Unusual = "ZQ7731X";

    // ======================= 対応表の API（正常と一覧） =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_REQ501_1_an_admin_can_link_a_physician_and_a_department_and_the_lists_show_them_with_audit()
    {
        var s = await SetUpReceptionAsync();
        var (admin, adminStaff) = await AdminAsync(s);

        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode1);
        await LinkDepartmentOkAsync(admin, s.Diabetes, DiabetesReceiptCode);

        var physicians = await ItemsAsync(await s.Clerk.GetAsync(PhysicianLinks));
        var row = Assert.Single(physicians);
        Assert.Equal(s.PhysicianStaff.StaffId.ToString("D"), (string)row!["staffId"]!);
        Assert.Equal(DoctorCode1, (string)row["receiptPhysicianCode"]!);
        var departments = await ItemsAsync(await s.Clerk.GetAsync(DepartmentLinks));
        var dept = Assert.Single(departments);
        Assert.Equal(s.Diabetes.ToString("D"), (string)dept!["departmentId"]!);
        Assert.Equal(DiabetesReceiptCode, (string)dept["receiptDepartmentCode"]!);

        Assert.All(await LinkCountsAsync(s.Tenant), c => Assert.Equal(1, c));
        Assert.Equal(1, await AuditCountAsync(s.Tenant, "billing_link.physician_linked"));
        Assert.Equal(1, await AuditCountAsync(s.Tenant, "billing_link.department_linked"));
        Assert.NotEqual(Guid.Empty, adminStaff.StaffId);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task REQ701_billing_mapping_manage_is_for_admins_only_and_viewing_follows_billing_operate_view()
    {
        var s = await SetUpReceptionAsync();
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var (dietitian, _) = await LoginStaffAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var (admin, _) = await AdminAsync(s);

        // 管理者以外は対応づけられない（403。何も書かれない）
        foreach (var browser in new[] { s.Clerk, s.Physician, nurse, dietitian })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await PostPhysicianLinkAsync(browser, s.PhysicianStaff.StaffId, DoctorCode1)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await PostDepartmentLinkAsync(browser, s.Diabetes, DiabetesReceiptCode)).StatusCode);
        }

        Assert.All(await LinkCountsAsync(s.Tenant), c => Assert.Equal(0, c));
        Assert.Equal(0, await AuditCountAsync(s.Tenant, "billing_link.physician_linked"));
        // 拒否は共通の認可の口を通り、拒否の記録が残る（口の数だけ。操作の名前つき。管理者かどうかを手元で見て 403 を返す実装を許さない）
        Assert.Equal(8, await DenialCountAsync(s.Tenant, "billing.mapping.manage"));

        // 閲覧は billing.operate.view を持つ職種（医事・医師・看護師）。管理栄養士は持たない
        foreach (var browser in new[] { s.Clerk, s.Physician, nurse })
        {
            Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(PhysicianLinks)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(DepartmentLinks)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await dietitian.GetAsync(PhysicianLinks)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dietitian.GetAsync(DepartmentLinks)).StatusCode);
        Assert.Equal(2, await DenialCountAsync(s.Tenant, "billing.operate.view"));
        Assert.Equal(8, await DenialCountAsync(s.Tenant, "billing.mapping.manage")); // 閲覧の拒否で増えない

        // ログインしていない人は 401
        var anonymous = NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(PhysicianLinks)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostDepartmentLinkAsync(anonymous, s.Diabetes, DiabetesReceiptCode)).StatusCode);

        // 管理者は対応づけられる
        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode1);
    }

    // ======================= 入力が不正 =======================

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("D 001")]
    [InlineData("D0001\n")]
    [InlineData("D-0001")]
    [InlineData("ＤＯＯＯ１")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")] // 21文字
    [InlineData(null)]
    public async Task HZ106_a_physician_code_that_does_not_fit_the_shape_is_400_and_nothing_is_written(string? code)
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);

        var response = await PostPhysicianLinkAsync(admin, s.PhysicianStaff.StaffId, code);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.All(await LinkCountsAsync(s.Tenant), c => Assert.Equal(0, c));
        Assert.Equal(0, await AuditCountAsync(s.Tenant, "billing_link.physician_linked"));
    }

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("")]
    [InlineData("0 1")]
    [InlineData("01\n")]
    [InlineData("ABCDEFGHIJK")] // 11文字
    [InlineData("０１")]
    [InlineData(null)]
    public async Task HZ106_a_department_code_that_does_not_fit_the_shape_is_400_and_nothing_is_written(string? code)
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);

        var response = await PostDepartmentLinkAsync(admin, s.Diabetes, code);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.All(await LinkCountsAsync(s.Tenant), c => Assert.Equal(0, c));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_a_staff_who_is_not_an_active_physician_and_a_department_that_does_not_exist_cannot_be_linked()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        var (_, nurseStaff) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        var refusals = new[]
        {
            await PostPhysicianLinkAsync(admin, s.ClerkStaffId, "D0009"), // 医師でない職員（医事）
            await PostPhysicianLinkAsync(admin, nurseStaff.StaffId, "D0009"), // 医師でない職員（看護師）
            await PostPhysicianLinkAsync(admin, Guid.NewGuid(), "D0009"), // 実在しない職員
            await PostPhysicianLinkAsync(admin, other.PhysicianStaff.StaffId, "D0009"), // 別の医療機関の医師
            await PostDepartmentLinkAsync(admin, Guid.NewGuid(), "09"), // 実在しない診療科
            await PostDepartmentLinkAsync(admin, other.Diabetes, "09"), // 別の医療機関の診療科
        };

        foreach (var response in refusals)
        {
            Assert.True(ValidationRefusals.Contains(response.StatusCode), $"期待は 400・404・409・422 のどれか、実際 {(int)response.StatusCode}");
        }

        Assert.All(await LinkCountsAsync(s.Tenant), c => Assert.Equal(0, c));
        Assert.All(await LinkCountsAsync(other.Tenant), c => Assert.Equal(0, c)); // 別の医療機関の側にも何も書かれない
    }

    // ======================= 付け替え・一意・二重・同時 =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_replacing_a_link_needs_a_reason_keeps_the_old_row_and_the_old_submission_keeps_pointing_at_the_old_link()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        await LinkAllAsync(s, admin);
        var v = await FinalizedVisitAsync(s, 1, Unusual, s.Diabetes);
        await SubmitOkAsync(s.Clerk, v);
        var before = await SubmissionRowAsync(v.EncounterId);

        // 理由なし・空白だけの理由の付け替えは 400。何も変わらない
        Assert.Equal(HttpStatusCode.BadRequest, (await PostPhysicianLinkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode2)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostPhysicianLinkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode2, "  　")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostDepartmentLinkAsync(admin, s.Diabetes, "08")).StatusCode);
        Assert.Equal(1, await CountAsync("physician_link", s.Tenant));

        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode2, "架空の理由：レセコンの医師コードを振り直した");
        await LinkDepartmentOkAsync(admin, s.Diabetes, "08", "架空の理由：レセコンの診療科を振り直した");

        Assert.Equal(2, await CountAsync("physician_link", s.Tenant)); // 追記だけ。古い行は残る
        Assert.Equal(1, await CountAsync("physician_link_current", s.Tenant));
        Assert.Equal(3, await CountAsync("department_link", s.Tenant)); // 内科 1 + 糖尿病内科 2
        Assert.Equal(2, await CountAsync("department_link_current", s.Tenant));
        var row = Assert.Single(await ItemsAsync(await s.Clerk.GetAsync(PhysicianLinks)));
        Assert.Equal(DoctorCode2, (string)row!["receiptPhysicianCode"]!);

        // 送ったときの送信の行は、送ったときの対応の記録を指したまま
        var after = await SubmissionRowAsync(v.EncounterId);
        Assert.Equal(before["physician_link_id"], after["physician_link_id"]);
        Assert.Equal(DoctorCode1, after["physician_code"]);
        Assert.Equal(DiabetesReceiptCode, after["department_code"]);
        Assert.Equal(2, await AuditCountAsync(s.Tenant, "billing_link.physician_linked"));

        // 付け替えの後の新しい送信は、いまの対応（付け替えた後の値）で送られ、いまの対応の記録を指す
        var v2 = await FinalizedVisitAsync(s, 2, "ZQ8842Z", s.Diabetes);
        await SubmitOkAsync(s.Clerk, v2);
        var row2 = await SubmissionRowAsync(v2.EncounterId);
        Assert.Equal(DoctorCode2, row2["physician_code"]);
        Assert.Equal("08", row2["department_code"]);
        var currentPhysicianLink = await AdminValueAsync<Guid>("SELECT link_id FROM billing_link.physician_link_current WHERE tenant_id = @t AND staff_id = @s", ("t", s.Tenant.Id), ("s", s.PhysicianStaff.StaffId));
        var currentDepartmentLink = await AdminValueAsync<Guid>("SELECT link_id FROM billing_link.department_link_current WHERE tenant_id = @t AND department_id = @d", ("t", s.Tenant.Id), ("d", s.Diabetes));
        Assert.Equal(currentPhysicianLink, row2["physician_link_id"]);
        Assert.Equal(currentDepartmentLink, row2["department_link_id"]);
        Assert.NotEqual(before["physician_link_id"], row2["physician_link_id"]);
        Assert.NotEqual(before["department_link_id"], row2["department_link_id"]);
        var receivedAfter = ReceivedItems(s.Tenant.Id);
        Assert.Equal(2, receivedAfter.Count);
        Assert.Equal(DoctorCode2, receivedAfter[1][KeyHolding(receivedAfter[0], DoctorCode1)]); // 古い送信で医師コードを持っていた項目が、新しい送信では新しい符号
        Assert.Equal("08", receivedAfter[1][KeyHolding(receivedAfter[0], DiabetesReceiptCode)]);
        Assert.DoesNotContain(DoctorCode1, receivedAfter[1].Values);
        Assert.DoesNotContain(DiabetesReceiptCode, receivedAfter[1].Values);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_one_receipt_code_cannot_be_given_to_two_physicians_or_two_departments_and_the_same_code_in_another_clinic_is_fine()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        var (_, second) = await LoginStaffAsync(s.Tenant, "test-user-14", "架空 医師二", Role.Physician);
        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode1);
        await LinkDepartmentOkAsync(admin, s.Diabetes, DiabetesReceiptCode);

        Assert.Equal(HttpStatusCode.Conflict, (await PostPhysicianLinkAsync(admin, second.StaffId, DoctorCode1)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PostDepartmentLinkAsync(admin, s.Internal, DiabetesReceiptCode)).StatusCode);
        Assert.Equal(1, await CountAsync("physician_link", s.Tenant));
        Assert.Equal(1, await CountAsync("department_link", s.Tenant));

        // 別の医療機関なら同じ符号を使える（符号は医療機関ごと）
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (adminB, _) = await AdminAsync(b);
        await LinkPhysicianOkAsync(adminB, b.PhysicianStaff.StaffId, DoctorCode1);
        await LinkDepartmentOkAsync(adminB, b.Diabetes, DiabetesReceiptCode);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_the_same_physician_linked_twice_or_at_the_same_time_leaves_one_current_link_and_never_a_server_error()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);

        // 二重に送る（理由なしの2回目は付け替えの形になるので 4xx）
        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode1);
        var again = await PostPhysicianLinkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode1);
        Assert.True((int)again.StatusCode is >= 400 and < 500, $"二度目の対応づけが {(int)again.StatusCode}");
        Assert.Equal(1, await CountAsync("physician_link", s.Tenant));

        // 別の医師に、同時に、同じ符号と別の符号（最初の対応づけ）
        var (_, second) = await LoginStaffAsync(s.Tenant, "test-user-14", "架空 医師二", Role.Physician);
        var (admin2, _) = await LoginStaffAsync(s.Tenant, "test-user-22", "架空 管理者二", Role.Admin);
        var calls = await Task.WhenAll(
            PostPhysicianLinkAsync(admin, second.StaffId, DoctorCode2),
            PostPhysicianLinkAsync(admin2, second.StaffId, "D0003"));
        Assert.True(calls.All(c => (int)c.StatusCode < 500), "同時の対応づけが 5xx");
        Assert.Single(calls, c => c.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created); // 理由のない付け替えは通らないので、先に着いた1つだけが通る
        Assert.Equal(2, await CountAsync("physician_link_current", s.Tenant)); // 医師ごとに現在の対応は1つ
    }

    // ======================= 医療機関の分離 =======================

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-106")]
    public async Task REQ703_the_lists_show_only_the_own_clinic_and_a_link_made_in_one_clinic_does_not_satisfy_another()
    {
        var a = await SetUpReceptionAsync();
        var (adminA, _) = await AdminAsync(a);
        await LinkAllAsync(a, adminA);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        Assert.Empty(await ItemsAsync(await b.Clerk.GetAsync(PhysicianLinks)));
        Assert.Empty(await ItemsAsync(await b.Clerk.GetAsync(DepartmentLinks)));
        Assert.Single(await ItemsAsync(await a.Clerk.GetAsync(PhysicianLinks)));

        // B にはまだ対応がないので、B の送信は 409（A の対応で通ってはならない）
        var vb = await FinalizedVisitAsync(b, 1, Unusual);
        var response = await SubmitAsync(b.Clerk, vb.EncounterId, vb.PatientId);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await AssertNothingWrittenAsync(b.Tenant, b.Tenant.Id);
    }

    // ======================= M3B-01：対応がなければ送れない =======================

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B01_REQ501_5_without_a_physician_link_the_submission_is_409_and_nothing_is_written_or_sent_and_it_goes_through_with_the_same_key_after_linking()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        await LinkDepartmentOkAsync(admin, s.Diabetes, DiabetesReceiptCode); // 診療科だけ
        var v = await FinalizedVisitAsync(s, 1, Unusual, s.Diabetes);
        var key = Guid.NewGuid();

        var response = await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId, key);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Problem("physician-link-missing"), await ProblemTypeAsync(response));
        await AssertNothingWrittenAsync(s.Tenant, s.Tenant.Id);
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "billing_link.attempt_started", v.PatientId));

        // 対応づけの後、同じ鍵で送れる（断られた送信が鍵を使い切らない）
        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode1);
        var sent = await StateAsync(await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId, key), HttpStatusCode.OK);
        Assert.Equal("accepted", Status(sent));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B01_REQ501_5_without_a_department_link_the_submission_is_409_and_nothing_is_written_or_sent_and_other_departments_are_not_affected()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode1);
        await LinkDepartmentOkAsync(admin, s.Internal, InternalReceiptCode); // 糖尿病内科だけない
        var diabetes = await FinalizedVisitAsync(s, 1, Unusual, s.Diabetes);

        var response = await SubmitAsync(s.Clerk, diabetes.EncounterId, diabetes.PatientId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Problem("department-link-missing"), await ProblemTypeAsync(response));
        await AssertNothingWrittenAsync(s.Tenant, s.Tenant.Id);

        // 対応のある内科の受付は送れる
        var internalVisit = await FinalizedVisitAsync(s, 2, "ZQ8842Z", s.Internal);
        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, internalVisit)));
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B01_REQ501_5_with_no_links_at_all_the_submission_is_refused_with_one_of_the_two_missing_link_problems()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, Unusual, s.Diabetes);

        var response = await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(await ProblemTypeAsync(response), new[] { Problem("physician-link-missing"), Problem("department-link-missing") });
        await AssertNothingWrittenAsync(s.Tenant, s.Tenant.Id);
    }

    // ======================= M3B-02：送る値 =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B02_the_ledger_row_and_what_the_mock_received_carry_the_accept_time_the_physician_code_and_the_receipt_department_code()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        await LinkAllAsync(s, admin);
        var v = await FinalizedVisitAsync(s, 1, Unusual, s.Diabetes);
        var expectedTime = await AcceptedTimeTokyoAsync(v.EncounterId);

        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, v)));

        var row = await SubmissionRowAsync(v.EncounterId);
        // 受付時刻は分の単位（秒を0）で送る（billing-link-m3.md 6.2.1。#429 で設計を変えたので、BL-1 の「秒まで」から期待値を変えた）。
        Assert.Equal(expectedTime.ToString("HH:mm:00", System.Globalization.CultureInfo.InvariantCulture), (string)row["visit_time"]!);
        Assert.Equal(DoctorCode1, row["physician_code"]);
        Assert.Equal(DiabetesReceiptCode, row["department_code"]); // 対応表の値。ZERO の符号（03）ではない
        Assert.Equal(s.Diabetes, row["department_id"]);
        Assert.Equal("zero", row["owner"]);
        Assert.Equal(s.PhysicianStaff.StaffId, row["attending_physician"]);
        Assert.NotNull(row["physician_link_id"]);
        Assert.NotNull(row["department_link_id"]);
        var linkCode = await AdminValueAsync<string>("SELECT receipt_physician_code FROM billing_link.physician_link WHERE id = @i AND staff_id = @s", ("i", row["physician_link_id"]!), ("s", s.PhysicianStaff.StaffId));
        Assert.Equal(DoctorCode1, linkCode);
        var deptCode = await AdminValueAsync<string>("SELECT receipt_department_code FROM billing_link.department_link WHERE id = @i AND department_id = @d", ("i", row["department_link_id"]!), ("d", s.Diabetes));
        Assert.Equal(DiabetesReceiptCode, deptCode);

        var received = Assert.Single(ReceivedItems(s.Tenant.Id));
        Assert.Contains(DoctorCode1, received.Values);
        Assert.Contains(DiabetesReceiptCode, received.Values);
        Assert.DoesNotContain("03", received.Values);
        Assert.Contains(expectedTime.ToString("HH:mm:00", System.Globalization.CultureInfo.InvariantCulture), received.Values); // 分の単位（6.2.1）
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B02_each_encounter_is_sent_with_its_own_physician_and_department_and_its_own_accept_time()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        var (secondBrowser, second) = await LoginStaffAsync(s.Tenant, "test-user-14", "架空 医師二", Role.Physician);
        await LinkAllAsync(s, admin); // 医師1 = D0001
        await LinkPhysicianOkAsync(admin, second.StaffId, DoctorCode2);
        // 担当医の違う2つの受付。受付時刻も違う値にする（所有者の接続で秒の違う値にずらす）
        var a = await FinalizedVisitAsync(s, 1, Unusual, s.Diabetes);
        var b = await FinalizedVisitAsync(s, 2, "ZQ8842Z", s.Internal, attendingPhysician: second.StaffId, physicianBrowser: secondBrowser);
        await AdminRunAsync($"UPDATE reception.encounter SET accepted_at = accepted_at + interval '7 minutes 13 seconds' WHERE id = '{Guid.Parse(b.EncounterId)}'");
        // 受付時刻は分の単位（秒を0）で送る（billing-link-m3.md 6.2.1。#429 で「秒まで」から変えた）。ずらしは7分なので分でも違う値になる。
        var timeA = (await AcceptedTimeTokyoAsync(a.EncounterId)).ToString("HH:mm:00", System.Globalization.CultureInfo.InvariantCulture);
        var timeB = (await AcceptedTimeTokyoAsync(b.EncounterId)).ToString("HH:mm:00", System.Globalization.CultureInfo.InvariantCulture);
        Assert.NotEqual(timeA, timeB);

        await SubmitOkAsync(s.Clerk, a);
        await SubmitOkAsync(s.Clerk, b);

        var rowA = await SubmissionRowAsync(a.EncounterId);
        var rowB = await SubmissionRowAsync(b.EncounterId);
        Assert.Equal((DiabetesReceiptCode, DoctorCode1, s.PhysicianStaff.StaffId, timeA),
            ((string)rowA["department_code"]!, (string)rowA["physician_code"]!, (Guid)rowA["attending_physician"]!, (string)rowA["visit_time"]!));
        Assert.Equal((InternalReceiptCode, DoctorCode2, second.StaffId, timeB),
            ((string)rowB["department_code"]!, (string)rowB["physician_code"]!, (Guid)rowB["attending_physician"]!, (string)rowB["visit_time"]!));
        Assert.NotEqual(rowA["physician_link_id"], rowB["physician_link_id"]);

        // 模擬の相手が受け取った値は、項目の名前を合わせて、受付ごとに入れ替わっていないこと（受付 A の医師コードの項目が、B では D0002）
        var received = ReceivedItems(s.Tenant.Id);
        Assert.Equal(2, received.Count);
        var (receivedA, receivedB) = (received.Single(r => r.Values.Contains(DoctorCode1)), received.Single(r => r.Values.Contains(DoctorCode2)));
        Assert.Equal(DoctorCode2, receivedB[KeyHolding(receivedA, DoctorCode1)]);
        Assert.Equal(InternalReceiptCode, receivedB[KeyHolding(receivedA, DiabetesReceiptCode)]);
        Assert.Equal(timeB, receivedB[KeyHolding(receivedA, timeA)]);
        Assert.DoesNotContain(DoctorCode1, receivedB.Values);
        Assert.DoesNotContain(timeA, receivedB.Values);
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B01_a_second_physicians_encounter_without_that_physicians_link_is_409_even_when_another_physician_is_linked_and_it_is_sent_with_its_own_code_after_linking()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        var (secondBrowser, second) = await LoginStaffAsync(s.Tenant, "test-user-14", "架空 医師二", Role.Physician);
        await LinkAllAsync(s, admin); // 医師1 だけ対応づけ。医師2 はまだ
        var a = await FinalizedVisitAsync(s, 1, Unusual, s.Diabetes);
        var b = await FinalizedVisitAsync(s, 2, "ZQ8842Z", s.Internal, attendingPhysician: second.StaffId, physicianBrowser: secondBrowser);
        await SubmitOkAsync(s.Clerk, a); // 医師1 の受付は通る
        var keyB = Guid.NewGuid();
        var sentBefore = Mock().ReceivedCount(s.Tenant.Id);

        var response = await SubmitAsync(s.Clerk, b.EncounterId, b.PatientId, keyB);

        // 医療機関に医師の対応が1つあっても、担当医の対応がなければ 409。何も書かず、部品も呼ばない
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Problem("physician-link-missing"), await ProblemTypeAsync(response));
        Assert.Equal(1, await SubmissionsAsync(s.Tenant));
        Assert.Equal(sentBefore, Mock().ReceivedCount(s.Tenant.Id));
        Assert.Equal(0, Mock().PendingCalls(s.Tenant.Id));

        // 医師2 を、医師1 より後に対応づけても、B の受付は D0002 で送られ、A の行は D0001 のまま
        await LinkPhysicianOkAsync(admin, second.StaffId, DoctorCode2);
        Assert.Equal("accepted", Status(await StateAsync(await SubmitAsync(s.Clerk, b.EncounterId, b.PatientId, keyB), HttpStatusCode.OK)));
        Assert.Equal(DoctorCode1, (await SubmissionRowAsync(a.EncounterId))["physician_code"]);
        var rowB = await SubmissionRowAsync(b.EncounterId);
        Assert.Equal(DoctorCode2, rowB["physician_code"]);
        Assert.Equal(second.StaffId, rowB["attending_physician"]);
    }

    /// <summary>模擬の相手が受け取った1件の中で、ある値を持つ項目の名前（ちょうど1つ。名前を推測せず、値から引く）。</summary>
    private static string KeyHolding(IReadOnlyDictionary<string, string> received, string value) =>
        received.Where(kv => kv.Value == value).Select(kv => kv.Key).Distinct().Single();

    private async Task<long> DenialCountAsync(TestTenant tenant, string operation) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t AND operation = @o", ("t", tenant.Id), ("o", operation)), System.Globalization.CultureInfo.InvariantCulture);

    // ======================= 同じ日・同じ診療科の 409 は対応表の診療科コードで照らす =======================

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task HZ107_the_same_day_and_department_409_uses_the_receipt_department_code_so_another_department_of_the_same_patient_can_be_sent()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        await LinkAllAsync(s, admin);
        var first = await FinalizedVisitAsync(s, 1, Unusual, s.Diabetes);
        var sameDept = await FinalizedVisitAsync(s, 1, Unusual, s.Diabetes, "return", existingPatientId: first.PatientId, existingZeroNumber: first.ZeroNumber, sameDayReason: "架空の理由：結果の説明で再度受付");
        var otherDept = await FinalizedVisitAsync(s, 1, Unusual, s.Internal, "return", existingPatientId: first.PatientId, existingZeroNumber: first.ZeroNumber, sameDayReason: "架空の理由：別の科も受診");
        await SubmitOkAsync(s.Clerk, first);

        var refused = await SubmitAsync(s.Clerk, sameDept.EncounterId, sameDept.PatientId);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(Problem("same-day-visit-already-submitted"), await ProblemTypeAsync(refused));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));

        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, otherDept)));
        Assert.Equal(2, Mock().ReceivedCount(s.Tenant.Id));
    }

    // ======================= M2.5 の行（対応の記録のない行）は照会・送り直しをしない =======================

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task HZ107_a_legacy_submission_without_a_physician_link_cannot_be_inquired_or_resent_and_the_mock_is_not_called()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        await LinkAllAsync(s, admin);
        var unknown = await FinalizedVisitAsync(s, 1, "99007", s.Diabetes); // 不明になる
        var rejected = await FinalizedVisitAsync(s, 2, "99003", s.Diabetes); // 拒否になる
        var unknownState = await SubmitOkAsync(s.Clerk, unknown);
        var rejectedState = await SubmitOkAsync(s.Clerk, rejected);
        Assert.Equal(("unknown", "rejected"), (Status(unknownState), Status(rejectedState)));

        await MakeSubmissionsLegacyShapedAsync(s.Tenant);
        var received = Mock().ReceivedCount(s.Tenant.Id);
        var attempts = await AttemptsAsync(s.Tenant);

        var inquiry = await InquireAsync(s.Clerk, SubmissionIdOf(unknownState), unknown.PatientId, unknown.EncounterId);
        var resend = await ResendAsync(s.Clerk, SubmissionIdOf(rejectedState), rejected.PatientId, rejected.EncounterId);

        Assert.Equal(HttpStatusCode.Conflict, inquiry.StatusCode);
        Assert.Equal(Problem("legacy-submission"), await ProblemTypeAsync(inquiry));
        Assert.Equal(HttpStatusCode.Conflict, resend.StatusCode);
        Assert.Equal(Problem("legacy-submission"), await ProblemTypeAsync(resend));
        Assert.Equal(attempts, await AttemptsAsync(s.Tenant));
        Assert.Equal(received, Mock().ReceivedCount(s.Tenant.Id));
    }

    /// <summary>送信の行を M2.5 の形（受付時刻・医師の対応・診療科の対応・持ち主が NULL）にする。所有者の接続で、NOT VALID の CHECK を一度外して戻す（試験の準備）。</summary>
    private async Task MakeSubmissionsLegacyShapedAsync(TestTenant tenant)
    {
        await AdminRunAsync("""
            DO $$
            DECLARE c text;
            BEGIN
              SELECT conname INTO c FROM pg_constraint
               WHERE conrelid = 'billing_link.submission'::regclass AND contype = 'c' AND NOT convalidated;
              IF c IS NULL THEN RAISE EXCEPTION 'NOT VALID の CHECK がない（設計メモ 4.2）'; END IF;
              EXECUTE format('ALTER TABLE billing_link.submission DROP CONSTRAINT %I', c);
              UPDATE billing_link.submission SET visit_time = NULL, physician_link_id = NULL, department_link_id = NULL, department_id = NULL, owner = NULL, physician_code = NULL
               WHERE tenant_id = '${TENANT}';
              EXECUTE 'ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_new_visit_registration_required CHECK (kind <> ''visit_registration'' OR (visit_time IS NOT NULL AND physician_code IS NOT NULL AND physician_link_id IS NOT NULL AND department_link_id IS NOT NULL AND department_id IS NOT NULL AND owner IS NOT DISTINCT FROM ''zero'')) NOT VALID';
            END $$;
            """.Replace("${TENANT}", tenant.Id.ToString("D"), StringComparison.Ordinal));
    }
}
