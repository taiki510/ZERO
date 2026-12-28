using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1382（リスクA）の受入試験：レセコンの受付の取消が結果待ち・不明の間は、中途データの同じ世代の送り直し（<c>/resends</c>・自動の送り直し）も
/// 409 <c>visit-cancellation-unsettled</c> で止まり、何も書かず、相手に送らない（billing-link-m3.md 12.6・12.13 の8。最初の送信の手順1a と同じ決まり）。
/// 実装より先に、実装者とは別に qa が書いた。実装がないと落ちる試験に Status=Pending を付けた（実装の PR で外す）。付いていない試験は、今も成り立ち、直した後も残る守り。
/// <para>
/// 取消の<b>送信</b>は記録・処方・病名・検査・栄養指導が1つも残っていないことを求めるので（Reception の CanCancelLockedAsync）、
/// 「中途データが拒まれる → 取消を送る」の順番では、送った中身が必ず変わっていて <c>source-changed-since-submission</c> で止まる。
/// 取消の<b>照会</b>は記録の有無を見ない。取消が拒まれた後に記録を作り直して中途データを送り、その後で取消を照会して「不明」になると、
/// 中身が変わらないまま取消が不明になり、送り直しが相手に届く（<see cref="ReopenedAsync"/> の場面）。
/// </para>
/// 危険事象：HZ-107（主）、HZ-106。架空の値だけを使う。
/// </summary>
public sealed class Issue1382ResendWhileCancellingTests : Issue543ScreenBase
{
    private const string Unsettled = "visit-cancellation-unsettled";

    private sealed record Scene(Ready543 R, string Cancellation, string Md);

    /// <summary>
    /// 記録を取消した受付で、レセコンの受付の取消を送り、相手が拒む → 記録と栄養指導を作り直す → 中途データを送り、相手が <paramref name="mdResult"/> を返す。
    /// 取消の状態は「拒まれた」（結果は分かっている）なので、ここまでの送信は止まらない。
    /// </summary>
    private async Task<Scene> ReopenedAsync(string mdResult = "Rejected")
    {
        var r = await Ready543Async(prescriptions: _ => []);
        await VoidRecordAsync(r.X, r.X.RecordVersionId);
        Respond("CancelVisitAsync", "Rejected", "90");
        await AssertStatusAsync(await CancelReceiptVisitAsync(r.X), HttpStatusCode.OK);
        var cancellation = (await CancellationOfAsync(r.EncounterId))!;
        Assert.Equal(("send", "rejected"), await LastAttemptAsync(cancellation));

        await SecondRecordAsync(r.X);
        await FinalizedNgAsync(r);
        Respond("SubmitMedicalDataAsync", mdResult, "90");
        var state = await SendMdOkAsync(r.R);
        Assert.Equal("rejected", Status(state));
        Assert.Equal(0, Md().LiveCount(r.S.Tenant.Id));
        return new Scene(r, cancellation, SubmissionIdOf(state));
    }

    private static Task<HttpResponseMessage> InquireCancellationAsync(Scene c) =>
        InquireAsync(c.R.S.Clerk, c.Cancellation, c.R.PatientId, c.R.EncounterId);

    /// <summary>取消を照会し、結果が分からない（取消の状態は不明）。</summary>
    private async Task UnsettleAsync(Scene c)
    {
        Respond("FindVisitAsync", "Unknown", "Timeout", null);
        await AssertStatusAsync(await InquireCancellationAsync(c), HttpStatusCode.OK);
        Assert.Equal(("inquire", "unknown"), await LastAttemptAsync(c.Cancellation));
    }

    /// <summary>取消を照会し、レセコンの受付が残っていると分かる（取消の状態は「残っている」）。</summary>
    private async Task SettleAsync(Scene c)
    {
        await AssertStatusAsync(await InquireCancellationAsync(c), HttpStatusCode.OK);
        Assert.Equal(("inquire", "still_present"), await LastAttemptAsync(c.Cancellation));
    }

    /// <summary>送り直しが 409 で断られ、台帳・監査・受付の状態・送信の数・レセコンの中途データのどれも変わらない。</summary>
    private async Task AssertStoppedAsync(Func<Task<HttpResponseMessage>> resend, Scene c, string before, int submits)
    {
        await AssertRefusedAsync(await resend(), Unsettled, c.R, before, submits);
        Assert.Equal(0, Md().LiveCount(c.R.S.Tenant.Id));
        Assert.Single(await AttemptsOfAsync(c.Md));
    }

    // ======================= 職員の送り直し =======================

    [Fact]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Status", "Pending")]
    public async Task RC1_HZ107_while_the_receipt_visit_cancellation_is_unknown_a_resend_of_medical_data_is_409_writes_and_sends_nothing_and_passes_once_it_is_known_to_be_present()
    {
        var c = await ReopenedAsync();
        await UnsettleAsync(c);
        var before = await Written543Async(c.R.S.Tenant);
        var submits = CallsOf("SubmitMedicalDataAsync");

        await AssertStoppedAsync(() => ResendMdAsync(c.R, c.Md), c, before, submits);

        // 照会で「残っている」と分かったら送り直せる（中身は変わっていない＝上の 409 は中身の変化のせいではない）
        await SettleAsync(c);
        Assert.Equal("accepted", Status(await StateAsync(await ResendMdAsync(c.R, c.Md), HttpStatusCode.OK)));
        Assert.Equal(1, Md().LiveCount(c.R.S.Tenant.Id));
    }

    [Fact]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Status", "Pending")]
    public async Task RC2_HZ107_while_the_result_of_the_cancellation_is_awaited_a_resend_is_409_and_no_medical_data_enters_a_receipt_visit_already_cancelled_by_hand()
    {
        // 職員がレセコンの側で受付を手で取り消した後、ZERO から取消を照会している間に、古い画面から送り直す
        var c = await ReopenedAsync();
        Means().CancelReceiptSide(c.R.S.Tenant.Id, (string)(await VisitLinkRowAsync(c.R.EncounterId))!["external_visit_ref"]!);
        var held = Hold("FindVisitAsync");
        var inquiring = InquireCancellationAsync(c);
        try
        {
            await held.EnteredAsync(inquiring);
            var before = await Written543Async(c.R.S.Tenant);
            var submits = CallsOf("SubmitMedicalDataAsync");

            await AssertStoppedAsync(() => ResendMdAsync(c.R, c.Md), c, before, submits);
        }
        finally
        {
            held.Release();
        }

        // 照会の結果は「取消済み」。記録があるので ZERO の受付は残る（12.6 の最後の形）。レセコンの取り消した受付に中途データはない
        await AssertStatusAsync(await inquiring, HttpStatusCode.Conflict, "encounter-has-records");
        Assert.Equal(("inquire", "cancelled"), await LastAttemptAsync(c.Cancellation));
        Assert.Equal(0, Md().LiveCount(c.R.S.Tenant.Id));
        await AssertStatusAsync(await ResendMdAsync(c.R, c.Md), HttpStatusCode.Conflict, "receipt-visit-cancelled");
    }

    [Fact]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Status", "Pending")]
    public async Task RC3_HZ107_a_cancellation_that_becomes_unknown_while_the_receipt_side_list_is_being_read_stops_the_resend_on_reentry()
    {
        // 送り直しの送る前の確かめでトランザクションを抜けて一覧を読んでいる間に、取消の照会が「不明」で終わる（入り直しの後に確かめないと落ちる）
        var c = await ReopenedAsync();
        var submits = CallsOf("SubmitMedicalDataAsync");
        var held = Hold("FindMedicalDataAsync");
        var resend = ResendMdAsync(c.R, c.Md);
        string before;
        try
        {
            await held.EnteredAsync(resend);
            await UnsettleAsync(c);
            before = await Written543Async(c.R.S.Tenant);
        }
        finally
        {
            held.Release();
        }

        await AssertStoppedAsync(() => resend, c, before, submits);
    }

    [Theory]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Status", "Pending")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RC4_HZ107_the_order_in_the_ticket_medical_data_rejected_then_the_cancellation_sent_and_unknown_then_resend_is_409_visit_cancellation_unsettled(bool rewritten)
    {
        // チケットの順番。今も相手には届かない（取消の前に記録を取消すので、中身の変化 source-changed-since-submission で止まる）が、
        // 理由が違うので画面は「新しい内容で送り直す」へ案内する。取消の結果が分からないことを答える。
        var r = await Ready543Async(prescriptions: _ => []);
        var ng = await FinalizedNgAsync(r);
        var md = await RejectedMdAsync(r);
        await VoidNgAsync(r, ng);
        await VoidRecordAsync(r.X, r.X.RecordVersionId);
        Respond("CancelVisitAsync", "Unknown", "Timeout", null);
        await AssertStatusAsync(await CancelReceiptVisitAsync(r.X), HttpStatusCode.OK);
        var c = new Scene(r, (await CancellationOfAsync(r.EncounterId))!, md);
        Assert.Equal(("send", "unknown"), await LastAttemptAsync(c.Cancellation));
        if (rewritten)
        {
            await SecondRecordAsync(r.X);
            await FinalizedNgAsync(r);
        }

        var before = await Written543Async(r.S.Tenant);
        await AssertStoppedAsync(() => ResendMdAsync(r, md), c, before, CallsOf("SubmitMedicalDataAsync"));
    }

    // ======================= 自動の送り直し =======================

    [Fact]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-503-2")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Status", "Pending")]
    public async Task RC5_HZ107_the_automatic_resend_also_stops_while_the_cancellation_is_unknown_leaves_one_stop_and_is_not_repeated()
    {
        // 409 は auto_resend_stop に1行（billing-automation.md 7.3）。職員が次の試行をするまで、自動では送り直さない
        var c = await ReopenedAsync("OtherTerminalInUse");
        await UnsettleAsync(c);
        var submits = CallsOf("SubmitMedicalDataAsync");

        await RoundAsync(c.R.S, await DueAsync(c.Md));

        Assert.Equal(submits, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(0, Md().LiveCount(c.R.S.Tenant.Id));
        Assert.Single(await AttemptsOfAsync(c.Md));
        Assert.Equal((1, Unsettled), Assert.Single(await StopsAsync(c.Md)));

        await RoundAsync(c.R.S, (await DueAsync(c.Md)).AddMinutes(10));
        Assert.Single(await StopsAsync(c.Md));
        Assert.Equal(submits, CallsOf("SubmitMedicalDataAsync"));
    }

    // ======================= 止めてはいけないもの・先に効く確かめ（今も成り立つ） =======================

    [Fact]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task RC6_a_resend_is_not_stopped_when_the_cancellation_was_rejected_because_its_result_is_known()
    {
        var c = await ReopenedAsync();

        Assert.Equal("accepted", Status(await StateAsync(await ResendMdAsync(c.R, c.Md), HttpStatusCode.OK)));

        Assert.Equal(1, Md().LiveCount(c.R.S.Tenant.Id));
        Assert.Equal(2, (await AttemptsOfAsync(c.Md)).Count);
    }

    [Fact]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task RC7_HZ107_an_inquiry_of_an_unknown_medical_data_send_is_not_stopped_while_the_cancellation_is_unknown()
    {
        // 照会は中身を送らない。止めると「不明」が片付かず、医事職員がレセコンに手で入れて二重になる
        var c = await ReopenedAsync();
        ForwardThenRespond("SubmitMedicalDataAsync", "Unknown", "Timeout", null);
        Assert.Equal("unknown", Status(await StateAsync(await ResendMdAsync(c.R, c.Md), HttpStatusCode.OK)));
        await UnsettleAsync(c);
        var submits = CallsOf("SubmitMedicalDataAsync");

        var inquired = await StateAsync(await InquireAsync(c.R.S.Clerk, c.Md, c.R.PatientId, c.R.EncounterId), HttpStatusCode.OK);

        Assert.Equal("accepted", Status(inquired));
        Assert.Equal(submits, CallsOf("SubmitMedicalDataAsync"));
    }

    [Fact]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task RC8_HZ107_the_same_attempt_key_returns_the_current_state_without_sending_again_even_after_the_cancellation_became_unknown()
    {
        // 送り直しの応答が届かず、同じ鍵で確かめ直す（二重に送った場合）。送り直しは済んでいるので今の状態を答える
        var c = await ReopenedAsync();
        var key = Guid.NewGuid();
        Assert.Equal("accepted", Status(await StateAsync(await ResendMdAsync(c.R, c.Md, key), HttpStatusCode.OK)));
        await UnsettleAsync(c);
        var before = await Written543Async(c.R.S.Tenant);
        var submits = CallsOf("SubmitMedicalDataAsync");

        Assert.Equal("accepted", Status(await StateAsync(await ResendMdAsync(c.R, c.Md, key), HttpStatusCode.OK)));

        Assert.Equal(before, await Written543Async(c.R.S.Tenant));
        Assert.Equal(submits, CallsOf("SubmitMedicalDataAsync"));
    }

    [Fact]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-106")]
    public async Task RC9_HZ106_while_the_cancellation_is_unknown_a_wrong_patient_staff_without_permission_and_another_clinic_are_refused_first_and_learn_nothing_about_the_cancellation()
    {
        var c = await ReopenedAsync();
        await UnsettleAsync(c);
        var other = await PatientAsync(c.R.S, 2, NewNumber());
        var nurse = await LoginAsync(c.R.S.Tenant, "test-user-16", "架空 職員", Role.Nurse);
        var elsewhere = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var before = await Written543Async(c.R.S.Tenant);
        var submits = CallsOf("SubmitMedicalDataAsync");

        await AssertStatusAsync(await ResendAsync(c.R.S.Clerk, c.Md, other.PatientId, c.R.EncounterId), HttpStatusCode.Conflict, "record-context-mismatch");
        foreach (var (browser, status) in new (Browser, HttpStatusCode)[] { (nurse, HttpStatusCode.Forbidden), (elsewhere.Clerk, HttpStatusCode.NotFound) })
        {
            var response = await ResendAsync(browser, c.Md, c.R.PatientId, c.R.EncounterId);
            Assert.Equal(status, response.StatusCode);
            Assert.DoesNotContain(Unsettled, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal(before, await Written543Async(c.R.S.Tenant));
        Assert.Equal(submits, CallsOf("SubmitMedicalDataAsync"));
    }

    // ======================= 来院の受付の送信の送り直し =======================

    [Fact]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task RC10_HZ107_a_resend_of_the_visit_never_reaches_the_receipt_system_while_the_cancellation_is_in_flight_or_unknown()
    {
        // 取消を送れるのは来院が受理された受付だけなので、来院の送り直しは「受理済み」で止まる（抜けはない）。どちらの理由で断ってもよい
        var c = await ReopenedAsync();
        var submits = CallsOf("SubmitVisitAsync");

        async Task VisitResendIsRefusedAsync()
        {
            var before = await Written543Async(c.R.S.Tenant);
            var response = await ResendAsync(c.R.S.Clerk, c.R.R.VisitSubmissionId!, c.R.PatientId, c.R.EncounterId);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains((string?)(await JsonOf(response))!["type"], new[] { Problem("already-accepted"), Problem(Unsettled) });
            Assert.Equal(before, await Written543Async(c.R.S.Tenant));
            Assert.Equal(submits, CallsOf("SubmitVisitAsync"));
        }

        var held = Hold("FindVisitAsync");
        var inquiring = InquireCancellationAsync(c);
        try
        {
            await held.EnteredAsync(inquiring);
            await VisitResendIsRefusedAsync();
        }
        finally
        {
            held.Release();
        }

        await AssertStatusAsync(await inquiring, HttpStatusCode.OK);
        await UnsettleAsync(c);
        await VisitResendIsRefusedAsync();
    }

    // ======================= 順番の試験（design-and-verification.md 3.5） =======================

    /// <summary>
    /// 取消の照会（不明・残っている）と、中途データの送り直し（照会の後・照会の結果を待つ間）を、種を固定した乱数で並べて流す。
    /// 送り直しがレセコンに届く ⇔ 取消の結果が分かっている。届かなかった送り直しは何も書かない。落ちたら、種と操作の列を失敗の文に出す。
    /// </summary>
    [Theory]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Status", "Pending")]
    [InlineData(1382)]
    [InlineData(13821)]
    public async Task RC11_HZ107_in_any_order_a_resend_reaches_the_receipt_system_only_while_the_result_of_the_cancellation_is_known(int seed)
    {
        var random = new Random(seed);
        var c = await ReopenedAsync();
        var known = true;
        int refused = 0, refusedInFlight = 0, reached = 0;
        var ops = new List<string>();
        string Fail(string what) => $"種 {seed}、操作の列 [{string.Join(", ", ops)}]：{what}";

        async Task ResendExpectingAsync(bool expectedToReach)
        {
            var before = await Written543Async(c.R.S.Tenant);
            var submits = CallsOf("SubmitMedicalDataAsync");
            if (expectedToReach) Respond("SubmitMedicalDataAsync", "Rejected", "90"); // もう一度拒否し、また送り直せる状態に戻す
            var response = await ResendMdAsync(c.R, c.Md);
            if (expectedToReach)
            {
                Assert.True(response.StatusCode == HttpStatusCode.OK, Fail($"取消の結果が分かっているのに {(int)response.StatusCode}"));
                Assert.True(submits + 1 == CallsOf("SubmitMedicalDataAsync"), Fail("送り直しがレセコンへ届いていない"));
                return;
            }

            Assert.True(submits == CallsOf("SubmitMedicalDataAsync"), Fail("取消の結果が分からない間にレセコンへ送った"));
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, Fail($"取消の結果が分からないのに {(int)response.StatusCode}"));
            Assert.True(Problem(Unsettled) == (string?)(await JsonOf(response))!["type"], Fail("409 の符号が違う"));
            Assert.True(before == await Written543Async(c.R.S.Tenant), Fail("断られた送り直しが台帳か監査を変えた"));
        }

        async Task RunAsync(string op)
        {
            ops.Add(op);
            switch (op)
            {
                case "inquire_unknown": await UnsettleAsync(c); known = false; break;
                case "inquire_present": await SettleAsync(c); known = true; break;
                case "resend":
                    await ResendExpectingAsync(known);
                    if (known) reached++;
                    else refused++;
                    break;
                case "resend_while_inquiring":
                    var held = Hold("FindVisitAsync");
                    var inquiring = InquireCancellationAsync(c);
                    try
                    {
                        await held.EnteredAsync(inquiring);
                        await ResendExpectingAsync(false);
                        refusedInFlight++;
                    }
                    finally
                    {
                        held.Release();
                    }

                    await AssertStatusAsync(await inquiring, HttpStatusCode.OK);
                    known = true; // 解いた後は本物の模擬の相手が「残っている」と答える
                    break;
            }
        }

        string[] candidates = ["inquire_unknown", "inquire_present", "resend", "resend", "resend_while_inquiring"];
        for (var step = 0; step < 12; step++) await RunAsync(candidates[random.Next(candidates.Length)]);

        // どの種でも、4つの操作と、届く・断られるの両方が1回ずつは入る
        foreach (var op in new[] { "inquire_unknown", "resend", "resend_while_inquiring", "resend", "inquire_unknown", "inquire_present", "resend" }) await RunAsync(op);
        Assert.True(refused >= 1 && refusedInFlight >= 1 && reached >= 2, Fail($"断り {refused}回・結果待ちの断り {refusedInFlight}回・送り直し {reached}回"));
    }
}
