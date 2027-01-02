using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1636 の A：対応づけのときに相手の患者を照会し、カナ・生年月日・性別を照らす（orca-adapter.md 4.1・4.3・4.5。OR-01〜04・07・08（対応づけ）・11（対応づけ））。
/// 推測した点は <see cref="Issue1636Base"/> の注。
/// </summary>
public sealed class Issue1636LinkTests : Issue1636Base
{
    // ---------- OR-01 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR01_all_three_items_match_links_as_matched_with_the_number_the_receipt_system_returned()
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);
        AnswerPatient("00123", p.Kana, p.Birth, "male");

        var body = await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, "123"), HttpStatusCode.Created);

        Assert.Equal("00123", (string?)body!["externalPatientNumber"]);
        Assert.Equal("matched", (string?)body["verification"]);
        Assert.Equal([("00123", "matched")], await LinksOfAsync(p.Id));
        Assert.Equal("123", Assert.Single(AskedNumbers)); // 照会は職員が入れた番号
        var read = await JsonOf(await s.Clerk.GetAsync($"/api/patients/{p.Id}/receipt-system-link"));
        Assert.Equal("00123", (string?)read!["externalPatientNumber"]);
        Assert.Equal("matched", (string?)read["verification"]);
        Assert.Empty(await MismatchAuditsAsync(s, p.Id));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR01_the_mock_answers_from_its_patient_ledger_123_finds_0000123_and_the_visit_goes_out_with_the_returned_number()
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);
        RegisterPatientAtReceipt(s.Tenant.Id, "0000123", p.Kana, p.Birth, "male");

        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, "123"), HttpStatusCode.Created);

        Assert.Equal([("0000123", "matched")], await LinksOfAsync(p.Id));
        var visit = await FinalizedVisitAsync(s, 0, "", existingPatientId: p.Id, existingZeroNumber: p.Number);
        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, visit)));
        Assert.Contains("0000123", Assert.Single(Mock().Received(s.Tenant.Id)));
    }

    [Theory]
    [InlineData("124")]
    [InlineData("00124")]
    [InlineData("1230")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR01_a_patient_of_another_number_is_read_as_a_broken_answer_503_and_never_linked_even_when_the_identity_matches(string returned)
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);

        AnswerPatient(returned, p.Kana, p.Birth, "male");
        await AssertUnavailableAsync(await LinkPatientAsync(s.Clerk, p, "123"));
        AnswerPatient(returned, StrangerKana, StrangerBirth, "female"); // 関係のない患者と比べた結果も返さない
        await AssertUnavailableAsync(await LinkPatientAsync(s.Clerk, p, "123", sexConfirmed: true));

        await AssertNotLinkedAsync(p);
        Assert.Empty(await MismatchAuditsAsync(s, p.Id));
    }

    // ---------- OR-02 ----------

    public static TheoryData<string, string?, bool, string?, string[], string[]> Differences => new()
    {
        // 名前、相手のカナ（null は欠ける、"" は ZERO と同じ）、生年月日が違う、相手の性別、違う項目、比べられない項目
        { "カナだけ違う", StrangerKana, false, "male", ["nameKana"], [] },
        { "生年月日だけ違う", "", true, "male", ["birthDate"], [] },
        { "性別だけ違う", "", false, "female", ["sex"], [] },
        { "3項目とも違う", StrangerKana, true, "female", ["nameKana", "birthDate", "sex"], [] },
        { "カナが欠ける", null, false, "male", [], ["nameKana"] },
        { "カナが欠け、性別が違う", null, false, "female", ["sex"], ["nameKana"] },
    };

    [Theory]
    [MemberData(nameof(Differences))]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR02_any_difference_or_missing_kana_stops_the_link_names_only_the_items_and_never_shows_the_other_patient(
        string name, string? kana, bool otherBirth, string? sex, string[] different, string[] notComparable)
    {
        Assert.NotEmpty(name);
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);
        AnswerPatient("123", kana == "" ? p.Kana : kana, otherBirth ? StrangerBirth : p.Birth, sex);

        // 性別の確かめの印は、違い・カナの欠けを越えさせない
        foreach (bool? confirmed in new bool?[] { null, true })
            await AssertMismatchAsync(await LinkPatientAsync(s.Clerk, p, "123", confirmed), different, notComparable);

        await AssertNotLinkedAsync(p);
        Assert.Equal(2, (await MismatchAuditsAsync(s, p.Id)).Count); // 断った1回ごとに1件
        Assert.Equal(0L, await AuditCountAsync(s.Tenant, SexConfirmedAudit));
        await AssertNoStrangerInLogsOrAuditAsync(s);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR02_a_missing_birth_date_stops_the_link_as_not_comparable()
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);
        AnswerPatient("123", p.Kana, null, "male");
        await AssertMismatchAsync(await LinkPatientAsync(s.Clerk, p, "123", sexConfirmed: true), [], ["birthDate"]);
        await AssertNotLinkedAsync(p);
        Assert.Single(await MismatchAuditsAsync(s, p.Id));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR02_the_comparison_uses_the_zero_patient_as_corrected_while_the_receipt_system_was_being_asked()
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);
        var opened = await OpenAsync(s.Clerk, p.Id);
        AnswerPatientAfter(async () =>
        {
            var corrected = await CorrectAsync(s.Clerk, p.Id, opened, birthDate: "1975-05-05", reason: "架空の理由：生年月日の聞き違い");
            Assert.True(corrected.IsSuccessStatusCode, $"訂正が {(int)corrected.StatusCode}");
        }, "123", p.Kana, p.Birth, "male");

        await AssertMismatchAsync(await LinkPatientAsync(s.Clerk, p, "123"), ["birthDate"], []);
        await AssertNotLinkedAsync(p);
    }

    // ---------- OR-03 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR03_an_unknown_number_is_409_and_not_linked_and_leaves_no_mismatch_audit()
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);
        Answer("NotFound");
        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, "123"), HttpStatusCode.Conflict, "receipt-patient-not-found");
        await AssertNotLinkedAsync(p);
        Assert.Empty(await MismatchAuditsAsync(s, p.Id));
    }

    [Theory]
    [InlineData("AuthFailure", null)]
    [InlineData("NotDelivered", null)]
    [InlineData("Unknown", "Timeout")]
    [InlineData("Unknown", "Transport")]
    [InlineData("Unknown", "MalformedResponse")]
    [InlineData("（例外）", null)]
    [InlineData("（null）", null)]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR03_when_the_patient_cannot_be_asked_nothing_is_linked_503_and_a_later_try_works(string outcome, string? cause)
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);
        switch (outcome)
        {
            case "Unknown": Answer(outcome, cause, null); break;
            case "AuthFailure": Answer(outcome, [null]); break;
            case "（例外）": PatientInquiry = (_, _, _) => throw new InvalidOperationException("架空の部品の故障"); break;
            case "（null）": PatientInquiry = (m, _, _) => FakeAdapterProxy.CompletedNull(m); break;
            default: Answer(outcome); break;
        }

        foreach (bool? confirmed in new bool?[] { null, true })
            await AssertUnavailableAsync(await LinkPatientAsync(s.Clerk, p, "123", confirmed));
        await AssertNotLinkedAsync(p);
        Assert.Empty(await MismatchAuditsAsync(s, p.Id));

        AnswerPatient("123", p.Kana, p.Birth, "male");
        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, "123"), HttpStatusCode.Created);
        Assert.Equal([("123", "matched")], await LinksOfAsync(p.Id));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    public async Task OR03_regression_the_mock_may_not_answer_for_a_number_it_does_not_know_and_the_link_stays_not_verified()
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);
        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, "123"), HttpStatusCode.Created);
        Assert.Equal([("123", "not_verified")], await LinksOfAsync(p.Id));
    }

    // ---------- OR-04 ----------

    [Theory]
    [InlineData("other", "male")]
    [InlineData("other", "female")]
    [InlineData("unknown", "male")]
    [InlineData("male", null)]
    [InlineData("unknown", null)]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR04_when_only_the_sex_cannot_be_compared_the_link_needs_the_staff_confirmation_and_is_recorded(string zeroSex, string? receiptSex)
    {
        var s = await SetUpReceptionAsync();
        var (second, secondStaff) = await LoginStaffAsync(s.Tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var p = await ZeroPatientAsync(s, 1, zeroSex);
        AnswerPatient("00123", p.Kana, p.Birth, receiptSex);

        foreach (bool? confirmed in new bool?[] { null, false })
            await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, "123", confirmed), HttpStatusCode.Conflict, "receipt-patient-sex-not-comparable");
        await AssertNotLinkedAsync(p);
        Assert.Equal(0L, await AuditCountAsync(s.Tenant, SexConfirmedAudit));

        await AssertStatusAsync(await LinkPatientAsync(second, p, "123", sexConfirmed: true), HttpStatusCode.Created);
        Assert.Equal([("00123", "not_verified")], await LinksOfAsync(p.Id));
        Assert.Equal(1L, await AuditCountAsync(s.Tenant, SexConfirmedAudit));
        Assert.Equal(1L, await AdminCountAsync("""
            SELECT count(*) FROM audit.audit_entry a JOIN access.staff st ON st.tenant_id = a.tenant_id AND st.user_id = a.actor_user_id
            WHERE a.tenant_id = @t AND a.action = @a AND a.patient_id = @p AND st.id = @s
            """, ("t", s.Tenant.Id), ("a", SexConfirmedAudit), ("p", Guid.Parse(p.Id)), ("s", secondStaff.StaffId)));
    }

    [Theory]
    [InlineData("male", "female")]
    [InlineData("female", "male")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR04_male_against_female_is_409_even_with_the_confirmation(string zeroSex, string receiptSex)
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1, zeroSex);
        AnswerPatient("123", p.Kana, p.Birth, receiptSex);
        await AssertMismatchAsync(await LinkPatientAsync(s.Clerk, p, "123", sexConfirmed: true), ["sex"], []);
        await AssertNotLinkedAsync(p);
        Assert.Equal(0L, await AuditCountAsync(s.Tenant, SexConfirmedAudit));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR04_a_different_birth_date_is_a_mismatch_even_when_the_sex_cannot_be_compared_and_was_confirmed()
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1, "other");
        AnswerPatient("123", p.Kana, StrangerBirth, "male");
        var response = await LinkPatientAsync(s.Clerk, p, "123", sexConfirmed: true);
        AssertNoStranger(await response.Content.ReadAsStringAsync(Ct));
        var body = await AssertStatusAsync(response, HttpStatusCode.Conflict, "receipt-patient-identity-mismatch");
        Assert.Equal(["birthDate"], Items(body, "differentItems"));
        await AssertNotLinkedAsync(p);
    }

    // ---------- OR-07 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR07_another_staff_linking_the_same_patient_while_the_receipt_system_is_asked_leaves_only_their_link()
    {
        var s = await SetUpReceptionAsync();
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var p = await ZeroPatientAsync(s, 1);
        AnswerPatientAfter(async () => await AssertStatusAsync(await LinkPatientAsync(second, p, "777"), HttpStatusCode.Created), "00123", p.Kana, p.Birth, "male");

        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, "123"), HttpStatusCode.Conflict, "patient-link-exists");
        Assert.Equal("777", Assert.Single(await LinksOfAsync(p.Id)).Number);
    }

    [Theory]
    [InlineData("00123")]
    [InlineData("0000123")] // 文字は違うが、ゆるい形が同じ
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR07_another_patient_taking_the_same_number_while_the_receipt_system_is_asked_leaves_only_their_link(string taken)
    {
        var s = await SetUpReceptionAsync();
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var (p, other) = (await ZeroPatientAsync(s, 1), await ZeroPatientAsync(s, 2));
        AnswerPatientAfter(async () => await AssertStatusAsync(await LinkPatientAsync(second, other, taken), HttpStatusCode.Created), "00123", p.Kana, p.Birth, "male");

        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, "123"), HttpStatusCode.Conflict, "external-number-in-use");
        await AssertNotLinkedAsync(p);
        Assert.Equal(taken, Assert.Single(await LinksOfAsync(other.Id)).Number);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR07_two_patients_linked_at_the_same_moment_with_two_spellings_of_one_number_leave_one_link()
    {
        var s = await SetUpReceptionAsync();
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var (p, other) = (await ZeroPatientAsync(s, 1), await ZeroPatientAsync(s, 2));
        // 2人の照会を、両方が部品に入るまで待たせてから、それぞれ自分の患者で答える（文字の違う番号なので、DB の一意の制約だけでは止まらない）
        using var inside = new CountdownEvent(2);
        PatientInquiry = (m, a, _) => HeldAnswer(m, a, inside, p, other);

        var responses = await Task.WhenAll(LinkPatientAsync(s.Clerk, p, "123"), LinkPatientAsync(second, other, "0000123"));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        await AssertStatusAsync(Assert.Single(responses, r => r.StatusCode != HttpStatusCode.Created), HttpStatusCode.Conflict, "external-number-in-use");
        Assert.Equal(1, (await LinksOfAsync(p.Id)).Count + (await LinksOfAsync(other.Id)).Count);
    }

    private static object HeldAnswer(System.Reflection.MethodInfo method, object?[] args, CountdownEvent inside, Zero1636 p, Zero1636 other)
    {
        if (!inside.IsSet) inside.Signal(); // 照会のやり直しがあっても数えすぎない
        Assert.True(inside.Wait(TimeSpan.FromSeconds(60), Ct), "2人目の照会が部品に届かない");
        var number = AskedNumberOf(args);
        var who = number == "123" ? p : other;
        return FoundTask(method, number, who.Kana, who.Birth, "male");
    }

    private static string AskedNumberOf(object?[] args) =>
        BillingReflection.Flat(args[0]!.GetType().GetProperties().First(x => x.PropertyType.Name == "ExternalPatientNumber").GetValue(args[0]))!;

    // ---------- OR-08（対応づけ） ----------

    [Theory]
    [InlineData("123", "0000123")]
    [InlineData("123", "00123")]
    [InlineData("00123", "123")]
    [InlineData("AB12", "ab12")]
    [InlineData("ab12", "Ab12")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR08_another_spelling_of_a_number_in_use_is_not_linked_to_a_second_patient(string existing, string typed)
    {
        var s = await SetUpReceptionAsync();
        var (owner, p) = (await ZeroPatientAsync(s, 1), await ZeroPatientAsync(s, 2));
        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, owner, existing), HttpStatusCode.Created);

        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, typed), HttpStatusCode.Conflict, "external-number-in-use");
        AnswerPatient(typed, p.Kana, p.Birth, "male"); // 照会で患者が合っていても同じ
        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, typed), HttpStatusCode.Conflict, "external-number-in-use");

        await AssertNotLinkedAsync(p);
        Assert.Equal(existing, Assert.Single(await LinksOfAsync(owner.Id)).Number); // 前の対応を黙って書き換えない
    }

    [Theory]
    [InlineData("123", "1230")]
    [InlineData("AB12", "0AB12")] // 英字のある番号の先頭の 0 は除かない
    [Trait("Req", "REQ-501-1")]
    public async Task OR08_regression_a_different_number_can_be_linked_to_a_second_patient_and_another_clinic_may_use_the_same_number(string existing, string typed)
    {
        var s = await SetUpReceptionAsync();
        var (owner, p) = (await ZeroPatientAsync(s, 1), await ZeroPatientAsync(s, 2));
        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, owner, existing), HttpStatusCode.Created);
        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, typed), HttpStatusCode.Created);

        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await AssertStatusAsync(await LinkPatientAsync(b.Clerk, await ZeroPatientAsync(b, 3), existing), HttpStatusCode.Created);
    }

    // ---------- OR-11（対応づけ） ----------

    [Theory]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR11_a_role_that_may_not_link_gets_403_without_asking_the_receipt_system_and_the_denial_is_recorded(Role role)
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);
        var (browser, _) = await LoginStaffAsync(s.Tenant, "test-user-31", "架空 職員三一", role);
        AnswerPatient("123", p.Kana, p.Birth, "male");
        var denials = await DenialsAsync(s.Tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await LinkPatientAsync(browser, p, "123", sexConfirmed: true)).StatusCode);

        Assert.Equal(0, CallsOf(FindPatient));
        Assert.Equal(denials + 1, await DenialsAsync(s.Tenant));
        await AssertNotLinkedAsync(p);
        // 同じ要求を、許された職種が送れば照会される（空振りでないことの確かめ）
        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, p, "123"), HttpStatusCode.Created);
        Assert.Equal(1, CallsOf(FindPatient));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR11_a_patient_of_another_clinic_is_404_without_asking_the_receipt_system()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (own, foreign) = (await ZeroPatientAsync(a, 1), await ZeroPatientAsync(b, 2));
        AnswerPatient("123", foreign.Kana, foreign.Birth, "male");

        Assert.Equal(HttpStatusCode.NotFound, (await LinkPatientAsync(a.Clerk, foreign, "123")).StatusCode);
        Assert.Equal(0, CallsOf(FindPatient));
        await AssertNotLinkedAsync(foreign);

        AnswerPatient("123", own.Kana, own.Birth, "male");
        await AssertStatusAsync(await LinkPatientAsync(a.Clerk, own, "123"), HttpStatusCode.Created);
        Assert.Equal(1, CallsOf(FindPatient));
    }

    [Theory]
    [InlineData("patient-number-mismatch")]
    [InlineData("patient-link-exists")]
    [InlineData("external-number-in-use")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    public async Task The_checks_that_exist_today_still_come_first_and_do_not_ask_the_receipt_system(string problem)
    {
        var s = await SetUpReceptionAsync();
        var (p, other) = (await ZeroPatientAsync(s, 1), await ZeroPatientAsync(s, 2));
        if (problem == "patient-link-exists") await LinkAsOwnerAsync(s, p.Id, "777", 0);
        if (problem == "external-number-in-use") await LinkAsOwnerAsync(s, other.Id, "123", 0);
        AnswerPatient("123", p.Kana, p.Birth, "male");
        var asked = problem == "patient-number-mismatch" ? p with { Number = other.Number } : p;

        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, asked, "123"), HttpStatusCode.Conflict, problem);
        Assert.Equal(0, CallsOf(FindPatient));

        var third = await ZeroPatientAsync(s, 3);
        AnswerPatient("555", third.Kana, third.Birth, "male");
        await AssertStatusAsync(await LinkPatientAsync(s.Clerk, third, "555"), HttpStatusCode.Created);
        Assert.Equal(1, CallsOf(FindPatient)); // 確かめを通れば照会する（空振りでないことの確かめ）
    }
}

/// <summary>OR-03：患者の照会に答えないことを許していない部品（模擬でない部品を模す）が NotSupported を返したら、「不明」と読んで対応を足さない（4.5）。</summary>
public sealed class Issue1636RequiredInquiryTests : Issue1636Base
{
    protected override bool PatientInquiryRequired => true;

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR03_not_supported_from_an_adapter_that_must_answer_is_503_for_linking_and_for_sending()
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);
        Answer("NotSupported");
        await AssertUnavailableAsync(await LinkPatientAsync(s.Clerk, p, "123", sexConfirmed: true));
        await AssertNotLinkedAsync(p);

        // 送信も同じ（対応は所有者の接続で先に足す）
        await LinkAsOwnerAsync(s, p.Id, "123", 0);
        var visit = await FinalizedVisitAsync(s, 0, "", existingPatientId: p.Id, existingZeroNumber: p.Number);
        await AssertNothingSentAsync(s, async () => await AssertUnavailableAsync(await SubmitAsync(s.Clerk, visit.EncounterId, p.Id)));
    }
}
