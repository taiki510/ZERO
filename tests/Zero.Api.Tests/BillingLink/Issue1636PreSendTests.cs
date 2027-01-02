using System.Net;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1636 の A：来院・中途データを送る直前に、送る番号の患者を照らす（orca-adapter.md 4.2・4.3。OR-05・06・08（送信）・11（送信））。
/// 操作（op）：visit-send＝来院の送信、visit-resend＝来院の送り直し（拒否の後）、md-send＝中途データの送信、md-resend＝同じ世代の送り直し（拒否の後）、
/// md-new＝削除の後の新しい世代の送信。推測した点は <see cref="Issue1636Base"/> の注。
/// </summary>
public sealed class Issue1636PreSendTests : Issue1636Base
{
    private const int One = 1;

    /// <summary>操作の直前まで進めた受付と、操作そのもの。</summary>
    private sealed record Prepared(Ready431 R, Func<Browser, Guid?, Task<HttpResponseMessage>> Act)
    {
        public Task<HttpResponseMessage> Do() => Act(R.S.Clerk, null);
    }

    private async Task<Prepared> PrepareAsync(string op, Setup s, string? number = null, bool matched = false)
    {
        number ??= NewNumber();
        if (matched) AnswerPatient(number, KanaOf(One), BirthOf(One), "male"); // 対応づけが照らされて matched になる
        var r = await Ready431Async(setup: s, person: One, number: number, link: !op.StartsWith("visit", StringComparison.Ordinal));
        Func<Browser, Guid?, Task<HttpResponseMessage>> act;
        switch (op)
        {
            case "visit-send":
                act = (b, key) => SubmitAsync(b, r.EncounterId, r.PatientId, key);
                break;
            case "visit-resend":
                Respond("SubmitVisitAsync", "OtherTerminalInUse", "90");
                var visit = SubmissionIdOf(await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK));
                act = (b, key) => ResendAsync(b, visit, r.PatientId, r.EncounterId, key);
                break;
            case "md-send":
                act = (b, key) => SendMdAsync(b, r.EncounterId, r.PatientId, key);
                break;
            case "md-resend":
                Respond("SubmitMedicalDataAsync", "OtherTerminalInUse", "90");
                var md = SubmissionIdOf(await SendMdOkAsync(r.R));
                act = (b, key) => ResendAsync(b, md, r.PatientId, r.EncounterId, key);
                break;
            case "md-new":
                var first = await SendMdIdAsync(r);
                await AssertStatusAsync(await DeleteMdAsync(r, first), HttpStatusCode.OK);
                act = (b, key) => ReplaceMdAsync(b, r.EncounterId, r.PatientId, first, key);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(op), op, null);
        }

        PatientInquiry = null;
        return new Prepared(r, act);
    }

    /// <summary>患者が合えば送れて、相手に1回だけ届く（断りの試験が空振りでないことの確かめ）。</summary>
    private async Task AssertGoesThroughAsync(Prepared p, string? sex = "male", string? number = null)
    {
        AnswerSame(p.R, One, sex, number);
        var writes = Writes();
        var asked = CallsOf(FindPatient);
        Assert.Equal("accepted", Status(await StateAsync(await p.Do(), HttpStatusCode.OK)));
        Assert.Equal(writes + 1, Writes());
        Assert.True(CallsOf(FindPatient) > asked, "送る前に患者を照会していない");
        Assert.Equal(p.R.R.Number, AskedNumbers.Last()); // 照らしたのは、この要求で送る番号
    }

    // ---------- OR-05：患者の違い ----------

    [Theory]
    [InlineData("visit-send", false)]
    [InlineData("visit-send", true)]
    [InlineData("visit-resend", false)]
    [InlineData("visit-resend", true)]
    [InlineData("md-send", false)]
    [InlineData("md-send", true)]
    [InlineData("md-resend", false)]
    [InlineData("md-resend", true)]
    [InlineData("md-new", false)]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_a_different_or_not_comparable_patient_stops_every_send_before_anything_is_written_and_is_audited_with_the_encounter(string op, bool matched)
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync(op, s, matched: matched);
        Assert.Equal(matched ? "matched" : "not_verified", Assert.Single(await LinksOfAsync(p.R.PatientId)).Verification);
        var number = p.R.R.Number;
        (string? Kana, DateOnly? Birth, string? Sex, string[] Different, string[] NotComparable)[] cases =
        [
            (StrangerKana, BirthOf(One), "male", ["nameKana"], []),
            (KanaOf(One), StrangerBirth, "male", ["birthDate"], []),
            (KanaOf(One), BirthOf(One), "female", ["sex"], []),
            (StrangerKana, StrangerBirth, "female", ["nameKana", "birthDate", "sex"], []),
            (null, BirthOf(One), "male", [], ["nameKana"]),
            (KanaOf(One), null, "male", [], ["birthDate"]),
        ];

        await AssertNothingSentAsync(s, async () =>
        {
            foreach (var c in cases)
            {
                AnswerPatient(number, c.Kana, c.Birth, c.Sex);
                await AssertMismatchAsync(await p.Do(), c.Different, c.NotComparable);
            }
        });

        var audits = await MismatchAuditsAsync(s, p.R.PatientId);
        Assert.Equal(cases.Length, audits.Count); // 止めた1回ごとに1件
        Assert.All(audits, a => Assert.Equal(("encounter", p.R.EncounterId), (a.TargetType, a.Target)));
        Assert.All(audits, a => Assert.NotEqual("system", a.Actor));
        await AssertNoStrangerInLogsOrAuditAsync(s);
        await AssertGoesThroughAsync(p);
    }

    [Theory]
    [InlineData("visit-send")]
    [InlineData("md-send")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_the_comparison_uses_the_current_zero_patient_not_the_one_at_linking(string op)
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync(op, s, matched: true);
        var opened = await OpenAsync(s.Clerk, p.R.PatientId);
        Assert.True((await CorrectAsync(s.Clerk, p.R.PatientId, opened, birthDate: "1975-05-05", reason: "架空の理由：生年月日の聞き違い")).IsSuccessStatusCode);
        AnswerSame(p.R, One);
        await AssertNothingSentAsync(s, async () => await AssertMismatchAsync(await p.Do(), ["birthDate"], []));
    }

    [Theory]
    [InlineData("visit-send")]
    [InlineData("visit-resend")]
    [InlineData("md-send")]
    [InlineData("md-resend")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_only_the_sex_not_being_comparable_does_not_stop_the_send(string op)
    {
        var s = await SetUpReceptionAsync();
        await AssertGoesThroughAsync(await PrepareAsync(op, s), sex: null);

        // ZERO の性別を「その他」に直した患者も同じ（相手は男）
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var p = await PrepareAsync(op, b);
        var opened = await OpenAsync(b.Clerk, p.R.PatientId);
        Assert.True((await CorrectAsync(b.Clerk, p.R.PatientId, opened, sex: "other", reason: "架空の理由：本人の申し出")).IsSuccessStatusCode);
        await AssertGoesThroughAsync(p, sex: "male");
    }

    // ---------- OR-05：照会できない・いない ----------

    [Theory]
    [InlineData("visit-send")]
    [InlineData("visit-resend")]
    [InlineData("md-send")]
    [InlineData("md-resend")]
    [InlineData("md-new")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_when_the_patient_cannot_be_asked_nothing_is_written_503_and_the_same_operation_works_later(string op)
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync(op, s);

        await AssertNothingSentAsync(s, async () =>
        {
            foreach (var set in new Action[] { () => Answer("AuthFailure", [null]), () => Answer("NotDelivered"), () => Answer("Unknown", "Timeout", null), () => Answer("Unknown", "MalformedResponse", null) })
            {
                set();
                await AssertUnavailableAsync(await p.Do());
            }

            AnswerPatient("Z99999", KanaOf(One), BirthOf(One), "male"); // 別の番号の患者（識別情報は合う）
            await AssertUnavailableAsync(await p.Do());
            AnswerPatient("Z99999", StrangerKana, StrangerBirth, "female");
            await AssertUnavailableAsync(await p.Do());
            Answer("NotFound");
            await AssertStatusAsync(await p.Do(), HttpStatusCode.Conflict, "receipt-patient-not-found");
        });

        Assert.Empty(await MismatchAuditsAsync(s, p.R.PatientId));
        await AssertGoesThroughAsync(p);
    }

    // ---------- OR-05・08：判定の順と、正規の形でない番号 ----------

    [Theory]
    [InlineData("visit-send")]
    [InlineData("visit-resend")]
    [InlineData("md-send")]
    [InlineData("md-resend")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_OR08_a_number_spelled_differently_stops_as_not_canonical_only_when_the_patient_is_the_same(string op)
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync(op, s, number: "123");

        await AssertNothingSentAsync(s, async () =>
        {
            AnswerPatient("124", StrangerKana, StrangerBirth, "male"); // 1：ゆるい形でも違う番号
            await AssertUnavailableAsync(await p.Do());
            Assert.Empty(await MismatchAuditsAsync(s, p.R.PatientId));

            AnswerPatient("00123", StrangerKana, BirthOf(One), "male"); // 2：番号の文字も違い、患者も違う
            await AssertMismatchAsync(await p.Do(), ["nameKana"], []);
            AnswerPatient("00123", null, BirthOf(One), "male"); // 2：比べられない
            await AssertMismatchAsync(await p.Do(), [], ["nameKana"]);
            Assert.Equal(2, (await MismatchAuditsAsync(s, p.R.PatientId)).Count);

            foreach (var sex in new[] { "male", null }) // 3：患者は合う（性別だけ比べられないときも）
            {
                AnswerSame(p.R, One, sex, "00123");
                await AssertStatusAsync(await p.Do(), HttpStatusCode.Conflict, "receipt-patient-number-not-canonical");
            }

            Assert.Equal(2, (await MismatchAuditsAsync(s, p.R.PatientId)).Count); // 番号の形では監査を残さない
        });

        Assert.Equal("123", Assert.Single(await LinksOfAsync(p.R.PatientId)).Number); // 黙って書き換えない
        await AssertGoesThroughAsync(p);
    }

    // ---------- OR-05：付け替えた後 ----------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_resending_a_visit_after_the_link_changed_or_was_removed_is_409_without_calling_the_receipt_system(bool removed)
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync("visit-resend", s);
        if (removed) Assert.Equal(1, await ExecAdminAsync("DELETE FROM billing_link.patient_link_current WHERE patient_id = @p", ("p", Guid.Parse(p.R.PatientId))));
        else await RelinkAsOwnerAsync(s, p.R.PatientId, NewNumber());
        PatientInquiry = (m, a, _) => FoundTask(m, AskedNumbers.Last()!, KanaOf(One), BirthOf(One), "male"); // どの番号を引いても患者は合う
        var (asked, listed) = (CallsOf(FindPatient), CallsOf("ListVisitsAsync"));

        await AssertNothingSentAsync(s, async () => await AssertStatusAsync(await p.Do(), HttpStatusCode.Conflict, "patient-link-changed"));

        Assert.Equal((asked, listed), (CallsOf(FindPatient), CallsOf("ListVisitsAsync")));
        Assert.Empty(await MismatchAuditsAsync(s, p.R.PatientId));

        // 背景の処理も同じ（止まった記録が1件だけ残る）
        var id = (await SubmissionsOfAsync(p.R.EncounterId)).Single(x => x.Kind == "visit_registration").Id.ToString();
        var writes = Writes();
        await RoundAsync(s, await DueAsync(id));
        await RoundAsync(s, (await DueAsync(id)).AddMinutes(10));
        Assert.Equal("patient-link-changed", Assert.Single(await StopsAsync(id)).Code);
        Assert.Equal((writes, asked), (Writes(), CallsOf(FindPatient)));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_when_the_link_changes_while_the_patient_is_asked_the_new_number_is_asked_again_and_a_different_patient_stops_the_send()
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync("visit-send", s);
        var next = NewNumber();
        PatientInquiry = (m, _, _) =>
        {
            if (AskedNumbers.Last() == next) return FoundTask(m, next, StrangerKana, BirthOf(One), "male");
            RelinkAsOwnerAsync(s, p.R.PatientId, next).GetAwaiter().GetResult(); // 前の番号の患者は合っていた
            return FoundTask(m, p.R.R.Number, KanaOf(One), BirthOf(One), "male");
        };
        await AssertNothingSentAsync(s, async () => await AssertMismatchAsync(await p.Do(), ["nameKana"], []));
        Assert.Equal([p.R.R.Number, next], AskedNumbers.TakeLast(2));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_when_the_link_keeps_changing_while_the_patient_is_asked_the_send_stops_as_link_changed()
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync("visit-send", s);
        PatientInquiry = (m, _, _) =>
        {
            RelinkAsOwnerAsync(s, p.R.PatientId, NewNumber()).GetAwaiter().GetResult();
            return FoundTask(m, AskedNumbers.Last()!, KanaOf(One), BirthOf(One), "male");
        };
        var asked = CallsOf(FindPatient);
        await AssertNothingSentAsync(s, async () => await AssertStatusAsync(await p.Do(), HttpStatusCode.Conflict, "patient-link-changed"));
        Assert.Equal(asked + 2, CallsOf(FindPatient)); // 読み直しは1回だけ
    }

    // ---------- OR-05：二重に送った ----------

    [Theory]
    [InlineData("visit-send")]
    [InlineData("visit-resend")]
    [InlineData("md-send")]
    [InlineData("md-resend")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task OR05_the_same_key_returns_the_current_state_before_the_patient_is_asked(string op)
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync(op, s);
        AnswerSame(p.R, One);
        var key = Guid.NewGuid();
        Assert.Equal("accepted", Status(await StateAsync(await p.Act(s.Clerk, key), HttpStatusCode.OK)));
        var asked = CallsOf(FindPatient);
        Assert.True(asked > 0);

        AnswerPatient(p.R.R.Number, StrangerKana, StrangerBirth, "female");
        await AssertNothingSentAsync(s, async () => Assert.Equal("accepted", Status(await StateAsync(await p.Act(s.Clerk, key), HttpStatusCode.OK))));
        Assert.Equal(asked, CallsOf(FindPatient));
        Assert.Empty(await MismatchAuditsAsync(s, p.R.PatientId));
    }

    [Theory]
    [InlineData("visit-send")]
    [InlineData("md-send")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task OR05_two_requests_with_the_same_key_that_both_passed_the_first_check_send_once(string op)
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync(op, s);
        var writes = Writes();
        using var inside = new CountdownEvent(2);
        PatientInquiry = (m, _, _) =>
        {
            if (!inside.IsSet) inside.Signal();
            Assert.True(inside.Wait(TimeSpan.FromSeconds(60), Ct), "2つ目の要求の照会が部品に届かない");
            return FoundTask(m, p.R.R.Number, KanaOf(One), BirthOf(One), "male");
        };
        var key = Guid.NewGuid();
        var responses = await Task.WhenAll(p.Act(s.Clerk, key), p.Act(s.Clerk, key));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(writes + 1, Writes());
        Assert.Equal(1, await SubmissionCountAsync(p.R.EncounterId, op == "visit-send" ? "visit_registration" : "medical_data"));
    }

    // ---------- OR-05：背景の処理 ----------

    [Theory]
    [InlineData("visit-resend")]
    [InlineData("md-resend")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_the_automatic_resend_stops_once_for_a_different_patient_and_audits_once_as_the_system(string op)
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync(op, s);
        var id = (await SubmissionsOfAsync(p.R.EncounterId)).Single(x => x.Kind == (op == "visit-resend" ? "visit_registration" : "medical_data")).Id.ToString();
        var writes = Writes();
        AnswerPatient(p.R.R.Number, StrangerKana, BirthOf(One), "male");

        await RoundAsync(s, await DueAsync(id));
        await RoundAsync(s, (await DueAsync(id)).AddMinutes(10));
        await RoundAsync(s, (await DueAsync(id)).AddMinutes(20));

        Assert.Equal("receipt-patient-identity-mismatch", Assert.Single(await StopsAsync(id)).Code);
        Assert.Equal(writes, Writes());
        Assert.Single(await AttemptsOfAsync(id));
        Assert.Equal(("system", "encounter", p.R.EncounterId), Assert.Single(await MismatchAuditsAsync(s, p.R.PatientId)));
        var shown = op == "visit-resend" ? await VisitAutoResendAsync(s.Clerk, p.R.EncounterId) : await MdAutoResendAsync(s.Clerk, p.R.EncounterId);
        Assert.Equal("stopped", StateName(shown));
        Assert.Equal("receipt-patient-identity-mismatch", (string?)shown!["stopCode"]);
        await AssertNoStrangerInLogsOrAuditAsync(s);
    }

    [Theory]
    [InlineData("visit-resend")]
    [InlineData("md-resend")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_the_automatic_resend_writes_nothing_while_the_patient_cannot_be_asked_and_sends_in_a_later_round(string op)
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync(op, s);
        var id = (await SubmissionsOfAsync(p.R.EncounterId)).Single(x => x.Kind == (op == "visit-resend" ? "visit_registration" : "medical_data")).Id.ToString();
        await AssertNothingSentAsync(s, async () =>
        {
            Answer("NotDelivered");
            await RoundAsync(s, await DueAsync(id));
        });
        Assert.Empty(await StopsAsync(id));
        Assert.Empty(await MismatchAuditsAsync(s, p.R.PatientId));

        AnswerSame(p.R, One);
        await RoundAsync(s, (await DueAsync(id)).AddMinutes(1));
        Assert.Equal("accepted", (await AttemptsOfAsync(id))[^1].Outcome);
    }

    [Theory]
    [InlineData("visit_registration")]
    [InlineData("medical_data")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_sending_on_finalize_is_blocked_once_for_a_different_patient_at_the_step_that_found_it(string step)
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, One);
        PatientInquiry = (m, _, _) => // 来院は患者が合い、中途データの前に相手の患者が直された形も作る
            FoundTask(m, r.R.Number, step == "visit_registration" || CallsOf("SubmitVisitAsync") > 0 ? StrangerKana : KanaOf(One), BirthOf(One), "male");

        for (var i = 0; i < 3; i++) await RoundAsync(s);

        Assert.Equal(("blocked", "receipt-patient-identity-mismatch", step), await JobOutcomeAsync(r.EncounterId));
        Assert.Equal(step == "visit_registration" ? 0 : 1, CallsOf("SubmitVisitAsync"));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(("system", "encounter", r.EncounterId), Assert.Single(await MismatchAuditsAsync(s, r.PatientId)));
        Assert.Equal("blocked", StateName(await AutoSendAsync(s.Clerk, r.EncounterId)));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR05_sending_on_finalize_waits_while_the_patient_cannot_be_asked_and_sends_later()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, One);
        Answer("Unknown", "Timeout", null);
        await AssertNothingSentAsync(s, () => RoundAsync(s));
        Assert.Null(await JobOutcomeAsync(r.EncounterId));
        Assert.True(CallsOf(FindPatient) > 0);

        AnswerSame(r, One);
        for (var i = 0; i < 2; i++) await RoundAsync(s);
        Assert.Equal((1, 1), (CallsOf("SubmitVisitAsync"), CallsOf("SubmitMedicalDataAsync")));
    }

    // ---------- OR-06：取り消す操作と照会は照らさない ----------

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR06_deleting_medical_data_and_cancelling_the_visit_work_while_the_patient_is_different_and_do_not_ask()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: One);
        var md = await SendMdIdAsync(r);
        var c = await CancellableAsync(s, 2);
        var asked = CallsOf(FindPatient);
        AnswerPatient(r.R.Number, StrangerKana, StrangerBirth, "female");

        await AssertStatusAsync(await DeleteMdAsync(r, md), HttpStatusCode.OK);
        Assert.Equal("deleted", await DeletionStatusAsync(r));
        AnswerPatient(c.R.Number, StrangerKana, StrangerBirth, "female");
        await AssertStatusAsync(await CancelReceiptVisitAsync(c), HttpStatusCode.OK);
        Assert.False(await ReceiptVisitAliveAsync(c));
        Assert.Equal("cancelled", (await LastAttemptAsync((await CancellationOfAsync(c.EncounterId))!)).Outcome);
        Assert.Equal(asked, CallsOf(FindPatient));
        Assert.Empty(await MismatchAuditsAsync(s, r.PatientId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task OR05_OR06_an_inquiry_works_while_the_patient_is_different_or_after_the_link_changed_and_does_not_ask(bool relinked)
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: One, link: false);
        ForwardThenRespond("SubmitVisitAsync", "Unknown", "Timeout", null);
        var sent = await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);
        Assert.Equal("unknown", Status(sent));
        var asked = CallsOf(FindPatient);
        if (relinked) await RelinkAsOwnerAsync(s, r.PatientId, NewNumber());
        AnswerPatient(r.R.Number, StrangerKana, StrangerBirth, "female");

        var state = await StateAsync(await InquireAsync(s.Clerk, SubmissionIdOf(sent), r.PatientId, r.EncounterId), HttpStatusCode.OK);
        Assert.Equal("accepted", Status(state));
        Assert.Equal(asked, CallsOf(FindPatient));
    }

    // ---------- OR-11：送信の権限と、別の医療機関 ----------

    [Theory]
    [InlineData("visit-send", Role.Physician)]
    [InlineData("visit-resend", Role.Nurse)]
    [InlineData("md-send", Role.Physician)]
    [InlineData("md-resend", Role.Dietitian)]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR11_a_role_that_may_not_send_gets_403_without_asking_and_the_denial_is_recorded(string op, Role role)
    {
        var s = await SetUpReceptionAsync();
        var p = await PrepareAsync(op, s);
        var (browser, _) = await LoginStaffAsync(s.Tenant, "test-user-31", "架空 職員三一", role);
        AnswerSame(p.R, One);
        // md-send は下見の印を医事職員で読み、送るのだけをその職種で行う（下見を読めない職種でも、送る口の 403 を確かめる）
        var version = op == "md-send" ? await CurrentContentsVersionAsync(s.Clerk, p.R.EncounterId) : null;
        var (asked, denials) = (CallsOf(FindPatient), await DenialsAsync(s.Tenant));

        await AssertNothingSentAsync(s, async () =>
        {
            var response = op == "md-send"
                ? await browser.PostAsync(MdPath(p.R.EncounterId), new System.Text.Json.Nodes.JsonObject { ["patientId"] = p.R.PatientId, ["idempotencyKey"] = Guid.NewGuid().ToString(), ["expectedContentsVersion"] = version })
                : await p.Act(browser, null);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        });

        Assert.Equal(asked, CallsOf(FindPatient));
        Assert.Equal(denials + 1, await DenialsAsync(s.Tenant));
        await AssertGoesThroughAsync(p);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR11_an_encounter_or_a_submission_of_another_clinic_is_404_without_asking()
    {
        var a = await SetUpReceptionAsync();
        var p = await PrepareAsync("visit-resend", a);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        AnswerSame(p.R, One);
        var asked = CallsOf(FindPatient);
        await AssertNothingSentAsync(a, async () =>
        {
            Assert.Equal(HttpStatusCode.NotFound, (await p.Act(b.Clerk, null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await SubmitAsync(b.Clerk, p.R.EncounterId, p.R.PatientId)).StatusCode);
        });
        Assert.Equal(asked, CallsOf(FindPatient));
        Assert.Empty(await MismatchAuditsAsync(a, p.R.PatientId));
        await AssertGoesThroughAsync(p);
    }
}
