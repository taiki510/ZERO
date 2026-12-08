using System.Net;
using System.Reflection;

using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #430（BL-4）の受入試験：送る前の確かめ、エラー80（同じ日・同じ診療科の2回目）と照会、部分的な成功（設計メモ billing-medical-data.md 3節の6〜8、
/// 6.1 の手順2・7a、6.2〜6.4、6.7。MD-07・MD-08）。受入条件4（部分的な成功を成功にしない、「既に同日の診療データがある」は照会で確かめる）、HZ-107。
/// 故障は模擬の相手の (a)〜(d)（推測 (5)）。手で入れた中途データは PlaceMedicalData（推測 (6)）。
/// 「試行の後に職員が手で入れた」形は、部品の送信を本物に回した直後に置く差し込み（<see cref="AfterSubmit"/>）で作る。
/// 「不明」の間にレセコンで手入力しないよう示す画面の案内（6.4 の(1)）は画面の試験で確かめる（画面設計の後。範囲外）。
/// </summary>
public sealed class Issue430InquiryTests : Issue430Base
{
    private readonly CallCounter _calls = new();

    /// <summary>SubmitMedicalDataAsync を本物に回した後に1回だけ走らせる差し込み（試行の後に、レセコンで中途データが手で入れられた形）。</summary>
    private Action? AfterSubmit { get; set; }

    /// <summary>SubmitMedicalDataAsync を本物に回す前に1回だけ走らせる差し込み（送る前の確かめの後・送信の前に手で入れられた形）。</summary>
    private Action? BeforeSubmit { get; set; }

    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior => (method, args, inner) =>
    {
        if (method.Name != "SubmitMedicalDataAsync") return _calls.Forward(method, args, inner);
        var before = BeforeSubmit;
        BeforeSubmit = null;
        before?.Invoke();
        var result = _calls.Forward(method, args, inner);
        var after = AfterSubmit;
        AfterSubmit = null;
        return after is null ? result : CastLike(method, result!, after);
    };

    /// <summary>元の Task&lt;T&gt; の完了の後に after を走らせ、同じ T の Task を返す。</summary>
    private static object CastLike(MethodInfo method, object task, Action after) =>
        typeof(Issue430InquiryTests).GetMethod(nameof(ThenAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, [task, after])!;

    private static async Task<T> ThenAsync<T>(Task<T> task, Action after)
    {
        var value = await task;
        after();
        return value;
    }

    /// <summary>receipt_system の医療機関に、故障の患者番号（fault が null なら普通の番号）で、結び付けた受付を用意する。</summary>
    private static string ItemText(DrugItemRow x) =>
        (x with { Conversions = [], Timings = new Dictionary<string, decimal>() }).ToString()
        + "|" + string.Join(",", x.Conversions) + "|" + string.Join(",", x.Timings.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}={t.Value}"));

    private async Task<Ready> FaultReadyAsync(string? fault)
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var today = await DbTodayAsync();
        var number = fault is null ? NewNumber() : FaultNumber(s.Tenant.Id, fault, today);
        return await ReadyAsync(ReceiptSystemOwner, setup: s, number: number);
    }

    // ======================= エラー80 の前の「不明」と照会（(a)・(b)） =======================

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD07_a_send_that_reached_the_other_side_but_timed_out_is_unknown_and_the_inquiry_finds_it_and_reads_it_as_accepted()
    {
        var r = await FaultReadyAsync("MedicalDataStoredThenTimeout");

        var sent = await SendMdOkAsync(r);
        Assert.Equal("unknown", Status(sent));
        Assert.True((bool?)sent["needsInquiry"] ?? false);

        var inquired = await InquireOkAsync(r.S.Clerk, new Visit(r.S, r.PatientId, r.ZeroNumber, r.EncounterId, r.Number, "", 0), SubmissionIdOf(sent));
        Assert.Equal("accepted", Status(inquired));

        var ledger = await MdLedgerAsync(SubmissionIdOf(sent));
        Assert.Equal(2, ledger.Count);
        Assert.Equal(("send", "unknown", "timeout"), (ledger[0].Mode, ledger[0].Outcome, ledger[0].Cause));
        Assert.Equal(("inquire", "found"), (ledger[1].Mode, ledger[1].Outcome));
        Assert.NotNull(ledger[1].DataRef);
        Assert.Null(ledger[1].VisitRef); // 中途データの識別子は external_data_ref に（MD-06）
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD07_a_send_that_did_not_reach_is_unknown_then_not_found_as_not_submitted_and_the_resend_sends_the_same_items_and_is_accepted()
    {
        var r = await FaultReadyAsync("MedicalDataLostTimeout");
        var sent = await SendMdOkAsync(r);
        Assert.Equal("unknown", Status(sent));
        var visit = new Visit(r.S, r.PatientId, r.ZeroNumber, r.EncounterId, r.Number, "", 0);
        var itemsBefore = await DrugItemRowsAsync(r.EncounterId);

        // 照会で見つからない：台帳の結果は not_found、状態は来院の送信と同じ not_submitted（前回は届かなかった）（設計メモ 6.3、visit-flow.md 5.3）
        var notFound = await InquireOkAsync(r.S.Clerk, visit, SubmissionIdOf(sent));
        Assert.Equal("not_submitted", Status(notFound));
        Assert.True((bool)notFound["previousAttemptNotDelivered"]!);
        var lastAttempt = (await MdLedgerAsync(SubmissionIdOf(sent)))[^1];
        Assert.Equal(("inquire", "not_found"), (lastAttempt.Mode, lastAttempt.Outcome));
        Assert.Equal("accepted", Status(await ResendOkAsync(r.S.Clerk, visit, SubmissionIdOf(sent))));

        // 明細の行はそのまま（送り直しは同じ内容。処方を読み直さない）。DrugItemRow は配列・辞書を持ち、レコードの等しさでは中身を比べないので、中身を文字にして比べる
        Assert.Equal(itemsBefore.Select(ItemText), (await DrugItemRowsAsync(r.EncounterId)).Select(ItemText));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
        Assert.Equal(1, await MdSubmissionsAsync(r.S.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("MedicalDataStoredThenTimeout")]
    [InlineData("MedicalDataLostTimeout")]
    public async Task MD07_resending_an_unknown_submission_with_the_same_idempotency_key_returns_the_current_state_without_asking_the_other_side(string fault)
    {
        var r = await FaultReadyAsync(fault);
        var key = Guid.NewGuid();
        var sent = await SendMdOkAsync(r, key);
        Assert.Equal("unknown", Status(sent));
        var finds = _calls["FindMedicalDataAsync"];
        var submits = _calls["SubmitMedicalDataAsync"];

        // 相手に ZERO 自身の中途データが残っていても receipt-medical-data-exists にしない（二重送信の確かめを照会の前に置く）
        var again = await SendMdOkAsync(r, key);

        Assert.Equal("unknown", Status(again));
        Assert.Equal(SubmissionIdOf(sent), SubmissionIdOf(again));
        Assert.Equal(finds, _calls["FindMedicalDataAsync"]);
        Assert.Equal(submits, _calls["SubmitMedicalDataAsync"]);
    }

    // ======================= 送る前の確かめ（6.1 の手順7a） =======================

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD07_a_medical_data_entered_by_hand_on_the_other_side_stops_the_first_send_with_409_receipt_medical_data_exists_and_returns_only_the_count()
    {
        var r = await FaultReadyAsync(null);
        var placed = Md().Place(r.S.Tenant.Id, r.Number, r.Today, "01", "D0001", DateTimeOffset.UtcNow.AddHours(-1));
        var before = await MdWrittenAsync(r.S.Tenant);

        var body = await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, "receipt-medical-data-exists");

        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(0, _calls["SubmitMedicalDataAsync"]);
        var text = body!.ToJsonString();
        Assert.DoesNotContain(placed, text, StringComparison.Ordinal); // 相手の識別子を返さない
        Assert.DoesNotContain(r.Number, text, StringComparison.Ordinal);
        AssertNoWordInLogs(placed, r.Number);

        // 同じ医療機関で、別の診療科・別の患者・別の日の中途データは止めない（医療機関を作り直さず、同じ医療機関の別の患者の受付を使う）
        var other = await ReadyAsync(ReceiptSystemOwner, setup: r.S, masters: r.M, person: 2);
        Md().Place(other.S.Tenant.Id, other.Number, other.Today, "03", "D0001", DateTimeOffset.UtcNow.AddHours(-1));
        Md().Place(other.S.Tenant.Id, NewNumber(), other.Today, "01", "D0001", DateTimeOffset.UtcNow.AddHours(-1));
        Md().Place(other.S.Tenant.Id, other.Number, other.Today.AddDays(-1), "01", "D0001", DateTimeOffset.UtcNow.AddDays(-1));
        Assert.Equal("accepted", Status(await SendMdOkAsync(other)));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD07_a_medical_data_already_billed_on_the_other_side_also_stops_the_send()
    {
        var r = await FaultReadyAsync(null);
        var placed = Md().Place(r.S.Tenant.Id, r.Number, r.Today, "01", "D0001", DateTimeOffset.UtcNow.AddHours(-1));
        Md().MarkBilled(r.S.Tenant.Id, placed); // 会計まで済んだものも一覧に出る（5節の約束）

        await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, "receipt-medical-data-exists");
        Assert.Equal(0, await MdSubmissionsAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-501-7")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD07_when_the_list_of_the_other_side_cannot_be_read_the_send_is_503_and_nothing_is_written_and_after_it_recovers_the_send_goes()
    {
        var r = await FaultReadyAsync(null);
        Md().FailList(r.S.Tenant.Id, r.Number, r.Today, "01");
        var before = await MdWrittenAsync(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.ServiceUnavailable, "receipt-medical-data-list-unavailable");
        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(0, _calls["SubmitMedicalDataAsync"]);
        // 受付一覧・記録は止まらない（REQ-501 の7）
        Assert.NotNull(RowOf(await ListAsync(r.S.Clerk), r.EncounterId));

        Md().FailList(r.S.Tenant.Id, r.Number, r.Today, "01", restore: true);
        Assert.Equal("accepted", Status(await SendMdOkAsync(r)));
    }

    // ======================= エラー80 の後の照会（6.4） =======================

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD07_error_80_from_a_hand_entry_made_after_the_pre_send_check_is_unknown_duplicate_suspected_and_the_inquiry_is_conflict_not_accepted_even_inside_the_window()
    {
        var r = await FaultReadyAsync(null);
        // 送る前の確かめの後・送信の前に、職員が同じ医師・同じ診療科で手で入れた（登録の時刻は今＝試行の時間の中）
        BeforeSubmit = () => Md().Place(r.S.Tenant.Id, r.Number, r.Today, "01", "D0001", DateTimeOffset.UtcNow);

        var sent = await SendMdOkAsync(r);
        Assert.Equal("unknown", Status(sent));
        var ledger = await MdLedgerAsync(SubmissionIdOf(sent));
        Assert.Equal(("unknown", "duplicate_suspected"), (ledger[0].Outcome, ledger[0].Cause));

        // エラー80 の試行は「届いたかもしれない試行」でないので窓に入れない → 受理と読まない
        var visit = new Visit(r.S, r.PatientId, r.ZeroNumber, r.EncounterId, r.Number, "", 0);
        var inquired = await InquireOkAsync(r.S.Clerk, visit, SubmissionIdOf(sent));
        Assert.Equal("conflict", Status(inquired));
        Assert.Contains("registered_at", ((System.Text.Json.Nodes.JsonArray?)inquired["differentItems"] ?? []).Select(x => (string?)x));
        Assert.Equal("found_different", (await MdLedgerAsync(SubmissionIdOf(sent)))[1].Outcome);
        // 送り直しは送る前の確かめで止まる（相手に残っているので）
        await AssertStatusAsync(await ResendAsync(r.S.Clerk, SubmissionIdOf(sent), r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "receipt-medical-data-exists");
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD07_after_a_timeout_a_hand_entry_with_another_physician_is_conflict_physician()
    {
        var r = await FaultReadyAsync("MedicalDataLostTimeout");
        AfterSubmit = () => Md().Place(r.S.Tenant.Id, r.Number, r.Today, "01", "D0002", DateTimeOffset.UtcNow);
        var sent = await SendMdOkAsync(r);
        Assert.Equal("unknown", Status(sent));

        var inquired = await InquireOkAsync(r.S.Clerk, new Visit(r.S, r.PatientId, r.ZeroNumber, r.EncounterId, r.Number, "", 0), SubmissionIdOf(sent));
        Assert.Equal("conflict", Status(inquired));
        Assert.Contains("physician", ((System.Text.Json.Nodes.JsonArray?)inquired["differentItems"] ?? []).Select(x => (string?)x));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD07_after_a_timeout_a_hand_entry_registered_outside_the_attempt_window_is_conflict_registered_at()
    {
        var r = await FaultReadyAsync("MedicalDataLostTimeout");
        // 登録の時刻が試行の始まりより前（試行の窓の外）。同じ医師・同じ診療科でも受理と読まない（時刻を比べない変異で落ちる）
        AfterSubmit = () => Md().Place(r.S.Tenant.Id, r.Number, r.Today, "01", "D0001", DateTimeOffset.UtcNow.AddHours(-2));
        var sent = await SendMdOkAsync(r);

        var inquired = await InquireOkAsync(r.S.Clerk, new Visit(r.S, r.PatientId, r.ZeroNumber, r.EncounterId, r.Number, "", 0), SubmissionIdOf(sent));
        Assert.Equal("conflict", Status(inquired));
        Assert.Contains("registered_at", ((System.Text.Json.Nodes.JsonArray?)inquired["differentItems"] ?? []).Select(x => (string?)x));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD07_two_medical_data_on_the_same_key_after_a_timeout_are_unknown_ambiguous_match()
    {
        var r = await FaultReadyAsync("MedicalDataLostTimeout");
        AfterSubmit = () =>
        {
            Md().Place(r.S.Tenant.Id, r.Number, r.Today, "01", "D0001", DateTimeOffset.UtcNow);
            Md().Place(r.S.Tenant.Id, r.Number, r.Today, "01", "D0001", DateTimeOffset.UtcNow);
        };
        var sent = await SendMdOkAsync(r);

        var inquired = await InquireOkAsync(r.S.Clerk, new Visit(r.S, r.PatientId, r.ZeroNumber, r.EncounterId, r.Number, "", 0), SubmissionIdOf(sent));
        Assert.Equal("unknown", Status(inquired));
        Assert.Equal("ambiguous_match", (await MdLedgerAsync(SubmissionIdOf(sent)))[1].Cause);
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-106")]
    public async Task MD07_an_inquiry_or_resend_whose_body_patient_is_not_the_submission_patient_is_409_before_the_other_side_is_asked()
    {
        var r = await FaultReadyAsync("MedicalDataLostTimeout");
        var other = await ReadyAsync(ReceiptSystemOwner, setup: r.S, masters: r.M, person: 2);
        var sent = await SendMdOkAsync(r);
        var finds = _calls["FindMedicalDataAsync"];
        var attempts = await AttemptsAsync(r.S.Tenant);

        await AssertStatusAsync(await InquireAsync(r.S.Clerk, SubmissionIdOf(sent), other.PatientId, r.EncounterId), HttpStatusCode.Conflict, "record-context-mismatch");
        await AssertStatusAsync(await ResendAsync(r.S.Clerk, SubmissionIdOf(sent), r.PatientId, other.EncounterId), HttpStatusCode.Conflict, "record-context-mismatch");

        Assert.Equal(finds, _calls["FindMedicalDataAsync"]);
        Assert.Equal(attempts, await AttemptsAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-106")]
    public async Task MD07_another_clinic_marking_inquiring_or_resending_with_this_clinics_submission_id_gets_the_same_answer_as_for_a_missing_id_and_nothing_happens()
    {
        var r = await FaultReadyAsync("MedicalDataLostTimeout");
        var sent = await SendMdOkAsync(r);
        Assert.Equal("unknown", Status(sent));
        var id = SubmissionIdOf(sent);
        // 印の付け直しを受ける状態の送信（受理され、印は failed）も同じ医療機関Aに作る
        var today = await DbTodayAsync();
        var marked = await ReadyAsync(ReceiptSystemOwner, setup: r.S, masters: r.M, person: 2, number: FaultNumber(r.S.Tenant.Id, "AwaitingBillingMarkUnknown", today));
        var sentMarked = await SendMdOkAsync(marked);
        Assert.Equal("failed", (string?)sentMarked["awaitingBillingMark"]);
        var markedId = SubmissionIdOf(sentMarked);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var writtenA = await MdWrittenAsync(r.S.Tenant);
        var writtenB = await MdWrittenAsync(b.Tenant);
        var ledgerA = await MdLedgerAsync(id);
        var receivedA = Md().Received(r.S.Tenant.Id);
        var finds = _calls["FindMedicalDataAsync"];
        var submits = _calls["SubmitMedicalDataAsync"];
        var markCalls = _calls["MarkAwaitingBillingAsync"];
        var marksA = Md().Marks(r.S.Tenant.Id);
        var ledgerMarked = await MdLedgerAsync(markedId);
        var missingId = Guid.NewGuid().ToString();

        // 付け直しを受ける状態の送信の ID で、Bが付け直しを呼ぶ（Aの patientId・encounterId つき）
        var foreignMark = await MarkAsync(b.Clerk, markedId, marked.PatientId, marked.EncounterId);
        var missingMark = await MarkAsync(b.Clerk, missingId, marked.PatientId, marked.EncounterId);
        Assert.True(foreignMark.StatusCode is HttpStatusCode.NotFound, $"mark（付け直しを受ける状態）：別の医療機関の送信ID が 404 でない（{(int)foreignMark.StatusCode}）");
        Assert.Equal(missingMark.StatusCode, foreignMark.StatusCode);
        Assert.True(
            ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreignMark.Content.ReadAsStringAsync(Ct), await missingMark.Content.ReadAsStringAsync(Ct)),
            "mark（付け直しを受ける状態）：別の医療機関の送信ID と存在しない送信ID で本文が違う");

        var calls = new (string Name, Func<string, Task<HttpResponseMessage>> Call)[]
        {
            ("mark", x => MarkAsync(b.Clerk, x, r.PatientId, r.EncounterId)),
            ("inquiry", x => InquireAsync(b.Clerk, x, r.PatientId, r.EncounterId)),
            ("resend", x => ResendAsync(b.Clerk, x, r.PatientId, r.EncounterId)),
        };
        foreach (var (name, call) in calls)
        {
            var foreign = await call(id);
            var missing = await call(missingId);
            Assert.True(foreign.StatusCode is HttpStatusCode.NotFound, $"{name}：別の医療機関の送信ID が 404 でない（{(int)foreign.StatusCode}）");
            Assert.Equal(missing.StatusCode, foreign.StatusCode);
            Assert.True(
                ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await missing.Content.ReadAsStringAsync(Ct)),
                $"{name}：別の医療機関の送信ID と存在しない送信ID で本文が違う");
        }

        // 何も起きない：どちらの医療機関の DB も、模擬の相手も、部品の呼び出しも変わらない
        Assert.Equal(writtenA, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(writtenB, await MdWrittenAsync(b.Tenant));
        Assert.Equal(ledgerA, await MdLedgerAsync(id));
        Assert.Equal(receivedA.Count, Md().Received(r.S.Tenant.Id).Count);
        Assert.Empty(Md().Received(b.Tenant.Id));
        Assert.Equal(finds, _calls["FindMedicalDataAsync"]);
        Assert.Equal(submits, _calls["SubmitMedicalDataAsync"]);
        Assert.Equal(markCalls, _calls["MarkAwaitingBillingAsync"]);
        Assert.Equal(marksA, Md().Marks(r.S.Tenant.Id));
        Assert.Equal(0, Md().Marks(b.Tenant.Id));
        Assert.Equal(ledgerMarked, await MdLedgerAsync(markedId));
        // こちらの送信は今のまま不明、印が失敗した受理は失敗のまま
        Assert.Equal("unknown", Status(await ScreenMdStateAsync(r.S.Clerk, r.EncounterId)));
        Assert.Equal("failed", (string?)(await ScreenMdStateAsync(r.S.Clerk, marked.EncounterId))["awaitingBillingMark"]);
    }

    [Fact]
    [Trait("Req", "REQ-501-3")]
    [Trait("Hazard", "HZ-106")]
    public async Task MD07_two_patients_with_different_prescriptions_sent_one_after_the_other_reach_the_other_side_each_with_their_own_number_claim_code_and_amount_also_after_a_resend()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var m = await SeedMastersAsync(s.Tenant);
        var today = await DbTodayAsync();
        // 患者1：送信は届かず不明 → 照会で見つからない → 送り直し。患者2：普通に受理
        var one = await ReadyAsync(ReceiptSystemOwner, setup: s, masters: m, person: 1, number: FaultNumber(s.Tenant.Id, "MedicalDataLostTimeout", today),
            prescriptions: mm => [[OnceLine(mm, 1)]]);
        var two = await ReadyAsync(ReceiptSystemOwner, setup: s, masters: m, person: 2, prescriptions: mm => [[TimedLine(mm, 1)]]);

        var sentOne = await SendMdOkAsync(one);
        Assert.Equal("unknown", Status(sentOne));
        Assert.Empty(Md().Received(s.Tenant.Id));
        Assert.Equal("accepted", Status(await SendMdOkAsync(two)));
        var onlyTwo = Assert.Single(Md().Received(s.Tenant.Id));
        Assert.Contains(two.Number, onlyTwo);
        Assert.DoesNotContain(one.Number, onlyTwo);
        Assert.Contains(ClaimInsulin, onlyTwo);
        Assert.DoesNotContain(ClaimA, onlyTwo);

        var visitOne = new Visit(one.S, one.PatientId, one.ZeroNumber, one.EncounterId, one.Number, "", 0);
        // 照会で見つからない：台帳の結果は not_found、状態は not_submitted（前回は届かなかった）（設計メモ 6.3、visit-flow.md 5.3）
        var notFoundOne = await InquireOkAsync(s.Clerk, visitOne, SubmissionIdOf(sentOne));
        Assert.Equal("not_submitted", Status(notFoundOne));
        Assert.True((bool)notFoundOne["previousAttemptNotDelivered"]!);
        var lastAttemptOne = (await MdLedgerAsync(SubmissionIdOf(sentOne)))[^1];
        Assert.Equal(("inquire", "not_found"), (lastAttemptOne.Mode, lastAttemptOne.Outcome));
        Assert.Equal("accepted", Status(await ResendOkAsync(s.Clerk, visitOne, SubmissionIdOf(sentOne))));

        var received = Md().Received(s.Tenant.Id);
        Assert.Equal(2, received.Count);
        var gotOne = Assert.Single(received, x => x.Contains(one.Number));
        var gotTwo = Assert.Single(received, x => x.Contains(two.Number));
        // 患者1（1回量1.5錠×1日3回 → 1日量4.5。請求用コード A）：患者2の薬・量は混ざらない
        Assert.Contains(ClaimA, gotOne);
        Assert.Contains("4.5", gotOne);
        Assert.DoesNotContain(ClaimInsulin, gotOne);
        Assert.DoesNotContain(two.Number, gotOne);
        // 患者2（時点ごと 4・6・8 のインスリン）：患者1の薬・量は混ざらない。先に届いた中身は送り直しの後も変わらない
        Assert.Contains(ClaimInsulin, gotTwo);
        Assert.DoesNotContain(ClaimA, gotTwo);
        Assert.DoesNotContain("4.5", gotTwo);
        Assert.Equal(onlyTwo, gotTwo);
        // DB の明細も各自の処方の行だけ（送り直しは同じ内容）
        Assert.All(await DrugItemRowsAsync(one.EncounterId), x => Assert.Equal(ClaimA, x.ClaimCode));
        Assert.All(await DrugItemRowsAsync(two.EncounterId), x => Assert.Equal(ClaimInsulin, x.ClaimCode));
        Assert.Equal(2, await MdSubmissionsAsync(s.Tenant));
    }

    // ======================= 部分的な成功（MD-08） =======================

    [Fact]
    [Trait("Req", "REQ-503-7")]
    [Trait("Hazard", "HZ-111")]
    public async Task MD08_a_partial_registration_is_partial_with_what_remained_and_neither_inquiry_nor_resend_is_taken()
    {
        var r = await FaultReadyAsync("MedicalDataPartialDrugsOnly");

        var sent = await SendMdOkAsync(r);

        Assert.Equal("partial", Status(sent));
        Assert.NotEqual("accepted", Status(sent));
        Assert.Equal(["drugs"], ((System.Text.Json.Nodes.JsonArray?)sent["partialRegistered"] ?? []).Select(x => (string?)x).ToArray());
        Assert.Equal("partial", await ListedMdStatusAsync(r.S.Clerk, r.EncounterId));
        var visit = new Visit(r.S, r.PatientId, r.ZeroNumber, r.EncounterId, r.Number, "", 0);
        var attempts = await AttemptsAsync(r.S.Tenant);
        await AssertStatusAsync(await InquireAsync(r.S.Clerk, SubmissionIdOf(sent), visit.PatientId, visit.EncounterId), HttpStatusCode.Conflict, "partial-needs-manual-fix");
        await AssertStatusAsync(await ResendAsync(r.S.Clerk, SubmissionIdOf(sent), visit.PatientId, visit.EncounterId), HttpStatusCode.Conflict, "partial-needs-manual-fix");
        Assert.Equal(attempts, await AttemptsAsync(r.S.Tenant));
        var ledger = Assert.Single(await MdLedgerAsync(SubmissionIdOf(sent)));
        Assert.Equal("partial", ledger.Outcome);
        Assert.NotNull(ledger.DataRef);
        // 一部だけ登録では「会計待ち」の印を付けない（6.6 は accepted・accepted_with_warning だけ）
        Assert.Equal(0, Md().Marks(r.S.Tenant.Id));
    }
}