namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #428（BL-2、リスクA）の受入試験：模擬の相手だけが起こせる故障と試験用の手段（組F に足すもの。docs/specs/billing-link-m3.md 5節・7.1・9節の BL-2、
/// billing-link.md 10.2、docs/research/weborca-mock-comparison.md 3節、ADR-0035）。実装より先に qa が書いた（実装の PR #428 で Status=Pending を外した）。
/// 試験の名前の先頭は、使う側の試験の番号（M3B-04〜06・11・12）か受入条件。故障の値・手段は <see cref="MockTestMeans"/> を通す（名前と値は設計メモにないため、実装の PR で結ぶ）。
/// 試験ごとに新しい医療機関（並行の試験が互いの記憶と数を消さない。billing-link.md 10.1）。
/// </summary>
public sealed class Issue428MockFaultTests
{
    private static int _counter;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateOnly Day = new(2026, 12, 8);

    private static readonly TimeOnly Morning = new(9, 15, 0);

    private static readonly TimeOnly Noon = new(11, 40, 0);

    private const string Physician = "D0001";

    private const string OtherPhysician = "D0002";

    private const string Internal = "01";

    private const string Diabetes = "03";

    private static Guid NewTenant() => new(Interlocked.Increment(ref _counter), 0x428, 0, [0, 0, 0, 0, 0, 0, 0, 4]);

    private static string NewNumber() => $"G{Interlocked.Increment(ref _counter):D8}";

    private static (object Adapter, MockHandle Mock, MockTestMeans Means, Guid Tenant) NewMock()
    {
        var adapter = MockFactory.Create();
        var means = new MockTestMeans(adapter);
        var tenant = NewTenant();
        means.Know(tenant, [Physician, OtherPhysician], [Internal, Diabetes]);
        return (adapter, new MockHandle(adapter), means, tenant);
    }

    private static object Send(Guid tenant, string number, string department = Internal, TimeOnly? time = null, string? physician = Physician, int attempt = 1) =>
        M3Port.MakeSubmission(tenant, number, Day, department, time ?? Morning, physician, attempt);

    private static object Query(Guid tenant, string number, string department = Internal, TimeOnly? time = null, string? knownRef = null) =>
        M3Port.MakeQuery(tenant, number, Day, department, time ?? Morning, knownRef);

    // ---------- 受入条件1：医師コードなし（03）・知らない医師（14）・知らない診療科（13）。医療機関ごとに知る ----------

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC1_a_send_without_a_physician_code_is_rejected_with_03_and_is_neither_remembered_nor_listed()
    {
        var (adapter, mock, _, tenant) = NewMock();
        var number = NewNumber();

        var outcome = await M3Port.SubmitAsync(adapter, Send(tenant, number, physician: null), Ct);

        Assert.Equal(("Rejected", "03"), (outcome.Kind, outcome.ErrorCode)); // ORCA のエラー03「ドクターが未設定です」
        Assert.Equal(0, mock.ReceivedCount(tenant));
        Assert.Empty((await M3Port.ListAsync(adapter, tenant, Day, Ct)).Items);
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC1_a_physician_code_the_mock_does_not_know_is_rejected_with_14_and_a_department_it_does_not_know_with_13()
    {
        var (adapter, mock, _, tenant) = NewMock();

        var physician = await M3Port.SubmitAsync(adapter, Send(tenant, NewNumber(), physician: "D9999"), Ct);
        var department = await M3Port.SubmitAsync(adapter, Send(tenant, NewNumber(), department: "99"), Ct);

        Assert.Equal(("Rejected", "14"), (physician.Kind, physician.ErrorCode));
        Assert.Equal(("Rejected", "13"), (department.Kind, department.ErrorCode));
        Assert.Equal(0, mock.ReceivedCount(tenant));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-106")]
    public async Task AC1_codes_the_mock_knows_for_one_clinic_are_not_known_for_another_clinic()
    {
        var (adapter, mock, means, a) = NewMock();
        var b = NewTenant();
        means.Know(b, ["D0101"], ["05"]);

        var aCodesInB = await M3Port.SubmitAsync(adapter, Send(b, NewNumber()), Ct);               // A の医師 D0001・診療科 01 を B で
        var bCodesInA = await M3Port.SubmitAsync(adapter, Send(a, NewNumber(), "05", physician: "D0101"), Ct);
        var bOwn = await M3Port.SubmitAsync(adapter, Send(b, NewNumber(), "05", physician: "D0101"), Ct);

        Assert.False(aCodesInB.IsAccepted, "別の医療機関の医師・診療科の符号で受理された：" + aCodesInB);
        Assert.False(bCodesInA.IsAccepted, "別の医療機関の医師・診療科の符号で受理された：" + bCodesInA);
        Assert.True(bOwn.IsAccepted, bOwn.ToString());
        Assert.Equal(0, mock.ReceivedCount(a));
        Assert.Equal(1, mock.ReceivedCount(b));
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    public async Task AC1_a_clinic_for_which_nothing_was_put_in_knows_no_physician_or_department()
    {
        var adapter = MockFactory.Create();
        var tenant = NewTenant(); // 知る符号を入れていない

        var outcome = await M3Port.SubmitAsync(adapter, Send(tenant, NewNumber()), Ct);

        Assert.False(outcome.IsAccepted, "知る符号を入れていない医療機関で受理された（何でも受け付ける M2.5 の振る舞いのまま）：" + outcome);
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    public async Task AC1_the_faults_of_billing_link_10_2_still_come_before_the_code_check_for_known_codes()
    {
        var (adapter, _, _, tenant) = NewMock();

        var rejected = await M3Port.SubmitAsync(adapter, Send(tenant, "99003"), Ct);
        var noPatient = await M3Port.SubmitAsync(adapter, Send(tenant, "99009"), Ct);
        var other = await M3Port.SubmitAsync(adapter, Send(tenant, "99005"), Ct);

        Assert.Equal(("Rejected", "E99"), (rejected.Kind, rejected.ErrorCode));
        Assert.Equal(("Rejected", "E10"), (noPatient.Kind, noPatient.ErrorCode));
        Assert.Equal("OtherTerminalInUse", other.Kind);
    }

    // ---------- 受入条件2：相手に別の内容の受付がすでにある（M3B-04） ----------

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B04_a_different_visit_already_there_makes_every_send_a_suspected_double_registration_16_and_is_not_listed_before_the_first_send()
    {
        var (adapter, mock, means, tenant) = NewMock();
        var number = means.Arrange(tenant, Issue428Fault.DifferentVisitAlreadyThere, Day, Internal);

        var listBefore = await M3Port.ListAsync(adapter, tenant, Day, Ct); // 送る前の確かめの一覧には出ない（一覧の後にできた受付を模す）
        var first = await M3Port.SubmitAsync(adapter, Send(tenant, number), Ct);
        var second = await M3Port.SubmitAsync(adapter, Send(tenant, number, attempt: 2), Ct);

        Assert.True(listBefore.IsListed, listBefore.Kind);
        Assert.DoesNotContain(listBefore.Items, i => i.Patient == number);
        Assert.Equal(("Unknown", "DuplicateSuspected", "16"), (first.Kind, first.Cause, first.ErrorCode));
        Assert.Equal(("Unknown", "DuplicateSuspected", "16"), (second.Kind, second.Cause, second.ErrorCode));
        Assert.DoesNotContain(mock.Received(tenant), r => r.Contains(number)); // ZERO の送信を受け付けていない
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B04_from_the_first_send_on_the_different_visit_is_listed_once_as_the_visit_the_inquiry_returns()
    {
        // 設計メモ 7.1 の M3B-04：「相違」からの送り直しは送る前の確かめで 409 receipt-visit-exists-elsewhere（その受付は以後の一覧に出る）。
        // いつから出すか（この PR で決める。MockTestMeans.Arrange の説明）：最初の送信（16 を返したとき）から以後の一覧に出す。
        // 字面どおり「いつも一覧に出さない」模擬では、BL-3 の送り直しが送る前の確かめを素通りし、409 で止める経路を試験で起こせない。
        var (adapter, _, means, tenant) = NewMock();
        var number = means.Arrange(tenant, Issue428Fault.DifferentVisitAlreadyThere, Day, Internal);

        var first = await M3Port.SubmitAsync(adapter, Send(tenant, number), Ct);
        var listAfterSend = await M3Port.ListAsync(adapter, tenant, Day, Ct);
        var found = await M3Port.FindAsync(adapter, Query(tenant, number), Ct);
        var listAfterInquiry = await M3Port.ListAsync(adapter, tenant, Day, Ct);

        Assert.Equal(("Unknown", "16"), (first.Kind, first.ErrorCode));
        Assert.True(found.IsFound, found.ToString());
        foreach (var list in new[] { listAfterSend, listAfterInquiry })
        {
            Assert.True(list.IsListed, list.Kind);
            var row = Assert.Single(list.Items, i => i.Patient == number); // 1件だけ（ZERO の送信は受け付けていないので2件にならない）
            Assert.Equal(found.VisitRef, row.Ref);                          // 照会が返す「別の受付」と同じ受付
            Assert.Equal(Day, row.ServiceDate);
            Assert.Equal(Internal, row.Department);
            Assert.NotNull(row.Facts);
            Assert.Equal(found.Facts, row.Facts);                           // 医師・受付時刻も照会と同じ（ZERO が送った値ではない）
            Assert.NotEqual(Physician, row.Facts!.Physician);
        }
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B04_a_different_visit_already_there_is_always_found_with_another_physician_and_another_visit_time()
    {
        var (adapter, _, means, tenant) = NewMock();
        var number = means.Arrange(tenant, Issue428Fault.DifferentVisitAlreadyThere, Day, Internal);
        _ = await M3Port.SubmitAsync(adapter, Send(tenant, number, time: Morning, physician: Physician), Ct);

        for (var i = 0; i < 3; i++) // 「いつも」：何度照会しても同じ
        {
            var found = await M3Port.FindAsync(adapter, Query(tenant, number, time: Morning), Ct);
            Assert.True(found.IsFound, found.ToString());
            Assert.NotNull(found.Facts);
            Assert.NotNull(found.Facts!.Physician);
            Assert.NotNull(found.Facts.VisitTime);
            Assert.NotEqual(Physician, found.Facts.Physician);
            Assert.NotEqual(Morning, found.Facts.VisitTime);
            Assert.Equal(Internal, found.Facts.Department);
        }

        // 照会の前に送らなくても、同じ別の受付を返す（受付は ZERO の送信の前からある）
        var otherNumber = means.Arrange(tenant, Issue428Fault.DifferentVisitAlreadyThere, Day, Internal);
        var unsent = await M3Port.FindAsync(adapter, Query(tenant, otherNumber), Ct);
        Assert.True(unsent.IsFound, unsent.ToString());
        Assert.NotNull(unsent.Facts);
        Assert.NotNull(unsent.Facts!.Physician);
        Assert.NotEqual(Physician, unsent.Facts.Physician);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B04_after_the_receipt_side_is_fixed_the_inquiry_returns_the_visit_with_what_zero_sent()
    {
        var (adapter, _, means, tenant) = NewMock();
        var number = means.Arrange(tenant, Issue428Fault.DifferentVisitAlreadyThere, Day, Internal);
        _ = await M3Port.SubmitAsync(adapter, Send(tenant, number, time: Noon, physician: OtherPhysician), Ct);
        var before = await M3Port.FindAsync(adapter, Query(tenant, number, time: Noon), Ct);

        means.FixReceiptSide(tenant, number, Day, Internal, Noon, OtherPhysician);
        var after = await M3Port.FindAsync(adapter, Query(tenant, number, time: Noon), Ct);

        Assert.True(after.IsFound, after.ToString());
        Assert.Equal(before.VisitRef, after.VisitRef); // 同じ受付を直した
        Assert.Equal(new FactsView(OtherPhysician, Internal, Noon), after.Facts);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B04_after_the_receipt_side_visit_is_cancelled_a_resend_is_accepted_and_the_inquiry_points_at_the_new_visit()
    {
        var (adapter, _, means, tenant) = NewMock();
        var number = means.Arrange(tenant, Issue428Fault.DifferentVisitAlreadyThere, Day, Internal);
        var first = await M3Port.SubmitAsync(adapter, Send(tenant, number), Ct);
        var existing = await M3Port.FindAsync(adapter, Query(tenant, number), Ct);
        Assert.Equal("16", first.ErrorCode);

        means.CancelReceiptSide(tenant, existing.VisitRef!);
        var resend = await M3Port.SubmitAsync(adapter, Send(tenant, number, attempt: 2), Ct);
        var found = await M3Port.FindAsync(adapter, Query(tenant, number), Ct);
        var list = await M3Port.ListAsync(adapter, tenant, Day, Ct);

        Assert.True(resend.IsAccepted, resend.ToString());
        Assert.NotEqual(existing.VisitRef, resend.VisitRef);
        Assert.Equal(resend.VisitRef, found.VisitRef); // 取り消した受付を指さない
        Assert.Equal(new FactsView(Physician, Internal, Morning), found.Facts);
        Assert.DoesNotContain(list.Items, i => i.Ref == existing.VisitRef);
    }

    // ---------- #1094：故障で置く受付の受付時刻は、送信・照会がどの分でも違う ----------

    private static IEnumerable<TimeOnly> EveryMinute() => Enumerable.Range(0, 24 * 60).Select(m => TimeOnly.MinValue.AddMinutes(m));

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task Issue1094_the_different_visit_has_another_visit_time_at_every_minute_of_the_day_whether_sent_first_or_not()
    {
        var (adapter, _, means, tenant) = NewMock();

        foreach (var time in EveryMinute())
        {
            var sentNumber = means.Arrange(tenant, Issue428Fault.DifferentVisitAlreadyThere, Day, Internal);
            var sent = await M3Port.SubmitAsync(adapter, Send(tenant, sentNumber, time: time), Ct);
            var afterSend = await M3Port.FindAsync(adapter, Query(tenant, sentNumber, time: time), Ct);
            var unsentNumber = means.Arrange(tenant, Issue428Fault.DifferentVisitAlreadyThere, Day, Internal);
            var unsent = await M3Port.FindAsync(adapter, Query(tenant, unsentNumber, time: time), Ct);

            Assert.Equal("16", sent.ErrorCode);
            Assert.True(afterSend.IsFound && unsent.IsFound, $"{time:HH:mm}：{afterSend} / {unsent}");
            Assert.NotEqual(time, afterSend.Facts!.VisitTime);
            Assert.NotEqual(time, unsent.Facts!.VisitTime);
        }
    }

    [Theory]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(Issue428Fault.BilledVisitAlreadyThere)]
    [InlineData(Issue428Fault.OtherInsuranceCombinationVisitAlreadyThere)]
    public async Task Issue1094_a_sent_visit_is_still_told_apart_from_the_billed_or_other_insurance_one_at_every_minute_of_the_day(Issue428Fault fault)
    {
        var (adapter, _, means, tenant) = NewMock();

        foreach (var time in EveryMinute())
        {
            var number = means.Arrange(tenant, fault, Day, Internal);
            var sent = await M3Port.SubmitAsync(adapter, Send(tenant, number, time: time), Ct);
            var found = await M3Port.FindAsync(adapter, Query(tenant, number, time: time), Ct); // 鍵に2件：受付時刻で1件に絞る

            Assert.True(sent.IsAccepted && found.IsFound, $"{time:HH:mm}：{sent} / {found}");
            Assert.Equal(sent.VisitRef, found.VisitRef);
        }
    }

    [Theory]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(Issue428Fault.PatientIdentityMissing)]
    [InlineData(Issue428Fault.PatientKanaOutsideZeroRules)]
    public async Task Issue1094_a_receipt_side_visit_with_a_faulty_identity_has_another_visit_time_at_every_minute_of_the_day(Issue428Fault fault)
    {
        var (adapter, _, means, tenant) = NewMock();

        foreach (var time in EveryMinute())
        {
            var number = means.Arrange(tenant, fault, Day, Internal);
            var found = await M3Port.FindAsync(adapter, Query(tenant, number, time: time), Ct);

            Assert.True(found.IsFound, $"{time:HH:mm}：{found}");
            Assert.NotEqual(time, found.Facts!.VisitTime);
        }
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task Issue1094_after_the_receipt_side_is_fixed_to_the_time_the_fault_used_the_inquiry_returns_that_time()
    {
        var (adapter, _, means, tenant) = NewMock();
        var faultTime = new TimeOnly(7, 7, 0); // 故障で置く受付の時刻。直した後は、この時刻もそのまま返す
        var number = means.Arrange(tenant, Issue428Fault.DifferentVisitAlreadyThere, Day, Internal);
        _ = await M3Port.SubmitAsync(adapter, Send(tenant, number, time: faultTime), Ct);

        means.FixReceiptSide(tenant, number, Day, Internal, faultTime, Physician);
        var found = await M3Port.FindAsync(adapter, Query(tenant, number, time: faultTime), Ct);

        Assert.Equal(new FactsView(Physician, Internal, faultTime), found.Facts);
    }

    // ---------- 受入条件3：Found の項目が欠ける（M3B-05）と、同じ鍵の2つの受付（M3B-06） ----------

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B05_the_found_facts_missing_fault_returns_found_with_the_physician_and_visit_time_left_out()
    {
        var (adapter, _, means, tenant) = NewMock();
        var number = means.Arrange(tenant, Issue428Fault.FoundFactsMissing, Day, Internal);

        var sent = await M3Port.SubmitAsync(adapter, Send(tenant, number), Ct);
        var found = await M3Port.FindAsync(adapter, Query(tenant, number), Ct);

        Assert.True(sent.IsAccepted, sent.ToString());
        Assert.True(found.IsFound, found.ToString());
        Assert.Equal(sent.VisitRef, found.VisitRef);
        Assert.NotNull(found.Facts);
        Assert.Null(found.Facts!.Physician); // 相手の応答にない項目は null（5節）。合っていると推した値で埋めない
        Assert.Null(found.Facts.VisitTime);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B06_two_visits_on_the_same_key_are_both_listed_and_an_inquiry_that_matches_neither_time_is_unknown_ambiguous_match()
    {
        var (adapter, _, means, tenant) = NewMock();
        var number = NewNumber();
        var (first, second) = means.AddTwoVisitsOnSameKey(tenant, number, Day, Internal, Morning, Noon, Physician);

        var list = await M3Port.ListAsync(adapter, tenant, Day, Ct);
        var neither = await M3Port.FindAsync(adapter, Query(tenant, number, time: new TimeOnly(15, 5, 0)), Ct);
        var send = await M3Port.SubmitAsync(adapter, Send(tenant, number), Ct);

        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal), list.Items.Where(i => i.Patient == number).Select(i => i.Ref).Order(StringComparer.Ordinal));
        Assert.Equal(("Unknown", "AmbiguousMatch"), (neither.Kind, neither.Cause));
        Assert.False(send.IsAccepted, "同じ鍵に受付があるのに、3つ目の送信が受理された：" + send);
    }

    // ---------- 受入条件4：会計済みの受付・保険組合せの違う受付（M3B-11。ORCA の二重登録の確かめは会計前・同じ保険組合せだけを見る） ----------

    [Theory]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(Issue428Fault.BilledVisitAlreadyThere)]
    [InlineData(Issue428Fault.OtherInsuranceCombinationVisitAlreadyThere)]
    public async Task M3B11_an_existing_billed_or_other_insurance_visit_is_listed_and_a_send_on_the_same_key_is_accepted_not_16(Issue428Fault fault)
    {
        var (adapter, mock, means, tenant) = NewMock();
        var number = means.Arrange(tenant, fault, Day, Internal);

        var before = await M3Port.ListAsync(adapter, tenant, Day, Ct);
        var sent = await M3Port.SubmitAsync(adapter, Send(tenant, number), Ct);
        var after = await M3Port.ListAsync(adapter, tenant, Day, Ct);

        var existing = Assert.Single(before.Items, i => i.Patient == number); // 送る前の確かめが見つけられるよう、一覧に相手の受付として出る
        Assert.Equal((Day, Internal), (existing.ServiceDate, existing.Department));
        Assert.True(sent.IsAccepted, "ORCA は会計済み・保険組合せ違いの受付があっても二重登録（16）にしない：" + sent);
        Assert.NotEqual(existing.Ref, sent.VisitRef);
        Assert.Equal(2, after.Items.Count(i => i.Patient == number));
        Assert.Contains(mock.Received(tenant), r => r.Contains(number));
    }

    // ---------- 受入条件5：レセコンの受付の患者の識別情報（M3B-12） ----------

    [Fact]
    [Trait("Req", "REQ-103-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B12_a_receipt_side_visit_carries_the_patient_name_kana_and_birth_date_in_the_list()
    {
        var (adapter, _, means, tenant) = NewMock();
        var number = NewNumber();
        var visitRef = means.CreateReceiptSideVisit(tenant, new ReceiptSideVisit(number, Day, Internal, Morning, Physician, "シケン タロウ", new DateOnly(1960, 4, 1)));

        var item = Assert.Single((await M3Port.ListAsync(adapter, tenant, Day, Ct)).Items);

        Assert.Equal((visitRef, number, "シケン タロウ", (DateOnly?)new DateOnly(1960, 4, 1)), (item.Ref, item.Patient, item.NameKana, item.BirthDate));
        Assert.Equal(new FactsView(Physician, Internal, Morning), item.Facts);
    }

    [Fact]
    [Trait("Req", "REQ-103-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B12_the_identity_missing_fault_lists_the_visit_without_the_name_kana_and_birth_date()
    {
        var (adapter, _, means, tenant) = NewMock();
        var number = means.Arrange(tenant, Issue428Fault.PatientIdentityMissing, Day, Internal);

        var item = Assert.Single((await M3Port.ListAsync(adapter, tenant, Day, Ct)).Items, i => i.Patient == number);

        Assert.Null(item.NameKana);
        Assert.Null(item.BirthDate);
        Assert.False(string.IsNullOrEmpty(item.Ref)); // 行は落ちない（送る前の確かめが数える）
        Assert.Equal(Internal, item.Department);
    }

    [Fact]
    [Trait("Req", "REQ-103-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B12_the_kana_outside_zero_rules_fault_keeps_the_row_in_the_list_with_a_kana_that_is_not_a_valid_zero_kana()
    {
        var (adapter, _, means, tenant) = NewMock();
        var number = means.Arrange(tenant, Issue428Fault.PatientKanaOutsideZeroRules, Day, Internal);

        var list = await M3Port.ListAsync(adapter, tenant, Day, Ct);

        Assert.True(list.IsListed, "1人のカナが規則に外れるだけで一覧全体を Listed にしなかった：" + list.Kind);
        var item = Assert.Single(list.Items, i => i.Patient == number);
        Assert.True(item.HasIdentity, "識別情報そのものが欠けた（欠ける故障とは別の故障のはず）");
        // 模擬は規則に外れるカナ（半角カナなど）を返す。部品の境目の検証で null にする形（5節）も許す。全角カナの正しい値を返したなら故障になっていない
        Assert.True(item.NameKana is null || item.NameKana.Any(c => c is >= '｡' and <= 'ﾟ') || item.NameKana.Any(c => !(c is >= '゠' and <= 'ヿ') && c != '　' && c != ' '),
            "規則に外れるカナの故障なのに、全角カナだけの値が返った");
        Assert.NotNull(item.BirthDate);
    }

    // ---------- 受入条件6：レセコンの側で作った受付（BL-3 で使う） ----------

    [Fact]
    [Trait("Req", "REQ-502-1")]
    public async Task AC6_a_receipt_side_visit_is_listed_found_by_key_and_time_and_blocks_a_zero_send_on_the_same_key_with_16()
    {
        var (adapter, _, means, tenant) = NewMock();
        var number = NewNumber();
        var visitRef = means.CreateReceiptSideVisit(tenant, new ReceiptSideVisit(number, Day, Diabetes, Noon, OtherPhysician, "シケン ハナコ", new DateOnly(1975, 10, 10)));

        var found = await M3Port.FindAsync(adapter, Query(tenant, number, Diabetes, Noon), Ct);
        var send = await M3Port.SubmitAsync(adapter, Send(tenant, number, Diabetes, Noon, OtherPhysician), Ct);

        Assert.Matches(@"^20261208-\d{5}\z", visitRef); // 模擬の識別子の形（billing-link.md 10.1）
        Assert.True(found.IsFound, found.ToString());
        Assert.Equal(visitRef, found.VisitRef);
        Assert.Equal(new FactsView(OtherPhysician, Diabetes, Noon), found.Facts);
        Assert.Equal(("Unknown", "16"), (send.Kind, send.ErrorCode)); // 会計前・同じ鍵の受付があれば二重登録の疑い
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-108")]
    public async Task AC6_a_receipt_side_visit_made_for_one_clinic_is_not_seen_from_another_clinic()
    {
        var (adapter, _, means, a) = NewMock();
        var b = NewTenant();
        means.Know(b, [Physician], [Internal]);
        var number = NewNumber();
        _ = means.CreateReceiptSideVisit(a, new ReceiptSideVisit(number, Day, Internal, Morning, Physician, "シケン タロウ", new DateOnly(1960, 4, 1)));

        var listB = await M3Port.ListAsync(adapter, b, Day, Ct);
        var findB = await M3Port.FindAsync(adapter, Query(b, number), Ct);
        var sendB = await M3Port.SubmitAsync(adapter, Send(b, number), Ct);

        Assert.Empty(listB.Items);
        Assert.Equal("NotFound", findB.Kind);
        Assert.True(sendB.IsAccepted, "別の医療機関の受付で、こちらの送信が二重登録の疑いになった：" + sendB);
    }

    // ---------- 受入条件7：一覧は医療機関ごと・取り消した受付を返さない ----------

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC7_the_list_holds_both_zero_sent_and_receipt_side_visits_of_the_day_and_drops_cancelled_ones_of_either_kind()
    {
        var (adapter, _, means, tenant) = NewMock();
        var sent = await M3Port.SubmitAsync(adapter, Send(tenant, NewNumber()), Ct);
        var kept = await M3Port.SubmitAsync(adapter, Send(tenant, NewNumber(), Diabetes), Ct);
        var receiptSide = means.CreateReceiptSideVisit(tenant, new ReceiptSideVisit(NewNumber(), Day, Internal, Noon, Physician, "シケン ジロウ", new DateOnly(1950, 1, 31)));
        var receiptSideKept = means.CreateReceiptSideVisit(tenant, new ReceiptSideVisit(NewNumber(), Day, Diabetes, Noon, OtherPhysician, "シケン サブロウ", new DateOnly(1949, 2, 28)));

        var before = await M3Port.ListAsync(adapter, tenant, Day, Ct);
        means.CancelReceiptSide(tenant, sent.VisitRef!);
        means.CancelReceiptSide(tenant, receiptSide);
        var after = await M3Port.ListAsync(adapter, tenant, Day, Ct);

        Assert.Equal(new[] { sent.VisitRef!, kept.VisitRef!, receiptSide, receiptSideKept }.Order(StringComparer.Ordinal), before.Items.Select(i => i.Ref).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { kept.VisitRef!, receiptSideKept }.Order(StringComparer.Ordinal), after.Items.Select(i => i.Ref).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task AC7_after_a_zero_sent_visit_is_cancelled_on_the_receipt_side_a_resend_on_the_same_key_is_accepted()
    {
        var (adapter, _, means, tenant) = NewMock();
        var number = NewNumber();
        var sent = await M3Port.SubmitAsync(adapter, Send(tenant, number), Ct);

        means.CancelReceiptSide(tenant, sent.VisitRef!);
        var resend = await M3Port.SubmitAsync(adapter, Send(tenant, number, attempt: 2), Ct);

        Assert.True(resend.IsAccepted, "取り消した受付が二重登録の確かめに数えられた：" + resend);
        Assert.NotEqual(sent.VisitRef, resend.VisitRef);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task AC7_cancelling_in_one_clinic_does_not_touch_the_same_reference_text_in_another_clinic()
    {
        var (adapter, _, means, a) = NewMock();
        var b = NewTenant();
        means.Know(b, [Physician], [Internal]);
        var numberB = NewNumber();
        var sentA = await M3Port.SubmitAsync(adapter, Send(a, NewNumber()), Ct);
        var sentB = await M3Port.SubmitAsync(adapter, Send(b, numberB), Ct);
        Assert.Equal(sentA.VisitRef, sentB.VisitRef); // 通し番号は医療機関・診療日ごとなので、識別子の文字は同じになる

        means.CancelReceiptSide(a, sentA.VisitRef!);

        Assert.Empty((await M3Port.ListAsync(adapter, a, Day, Ct)).Items);
        Assert.Equal(sentB.VisitRef, Assert.Single((await M3Port.ListAsync(adapter, b, Day, Ct)).Items).Ref);

        // 照会の KnownRef も医療機関ごとに探す（PR #457 の臨床安全の必須2）：同じ文字の識別子でも、B の照会は B の受付を返し、
        // 取り消した A の受付は A の照会でも見つからない（B の受付を A の照会に返さない）。
        var inB = await M3Port.FindAsync(adapter, Query(b, numberB, knownRef: sentB.VisitRef), Ct);
        var inA = await M3Port.FindAsync(adapter, Query(a, numberB, knownRef: sentB.VisitRef), Ct);
        Assert.True(inB.IsFound, inB.ToString());
        Assert.Equal(sentB.VisitRef, inB.VisitRef);
        Assert.Equal(new FactsView(Physician, Internal, Morning), inB.Facts);
        Assert.False(inA.IsFound, "A の照会が、同じ文字の識別子を持つ B の受付を Found で返した：" + inA);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task AC7_reset_of_one_clinic_empties_its_list_including_receipt_side_visits_without_touching_the_list_or_known_codes_of_another_clinic()
    {
        var (adapter, mock, means, a) = NewMock();
        var b = NewTenant();
        means.Know(b, [Physician], [Internal]);
        _ = await M3Port.SubmitAsync(adapter, Send(a, NewNumber()), Ct);
        _ = means.CreateReceiptSideVisit(a, new ReceiptSideVisit(NewNumber(), Day, Internal, Noon, Physician, "シケン タロウ", new DateOnly(1960, 4, 1)));
        var sentB = await M3Port.SubmitAsync(adapter, Send(b, NewNumber()), Ct);

        mock.Reset(a);

        Assert.Empty((await M3Port.ListAsync(adapter, a, Day, Ct)).Items); // レセコンの側で作った受付も消える
        Assert.Equal(sentB.VisitRef, Assert.Single((await M3Port.ListAsync(adapter, b, Day, Ct)).Items).Ref);
        Assert.True((await M3Port.SubmitAsync(adapter, Send(b, NewNumber()), Ct)).IsAccepted); // B の知る符号は残る
    }
}
