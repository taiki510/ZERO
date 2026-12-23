using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1061（リスクA）の受入試験の共通部分：「医師の確定と同時に送る」設定で、背景の処理が仕事を作る前に、医事職員が送り終えた順番。
/// 実装より先に、実装者とは別に qa が書いた。設計は docs/specs/billing-automation.md の 8章・12.1 の BL8-09・15.2、危険事象は HZ-107（送信が抜ける）。
/// <para>
/// 順番の作り方：試験のホストは背景の処理を止めてあり、一回りは試験が <see cref="Issue434Base.RoundAsync"/> で呼んだときだけ動く。職員の要求の応答を受け取ってから
/// 最初の一回りを呼ぶので、時刻や行のロックの待ちに頼らず、必ず「職員が先に送り終える」順番になる（<see cref="AssertNotDetectedYetAsync"/> で確かめる）。
/// </para>
/// <para>
/// 直し方（自動で送るか、送られていないことを職員に見える形で残すか）は、書いた時点で決まっていない。<see cref="AssertNotSilentlyMissingAsync"/> はどちらでも通る。
/// 前提にした点：
/// (1) 「職員に見える形」の置き場所は、設計メモ 9節の <c>automaticSend</c>（受付一覧の行と、受付の会計連携の画面の GET の両方）。値の名前は決めず、
///     別の意味が決まっている値（pending・submitted・superseded・expired・withdrawn・imported）でないことだけを求める。
/// (2) 職員が中途データまで送り終えていれば、送り漏れではない。仕事は設計メモ 12.1 の BL8-09・8.3 の3 の a のとおり <c>superseded</c> で終わる。
/// </para>
/// </summary>
public abstract class Issue1061Base : Issue542Base
{
    /// <summary>背景の処理がまだこの受付を見つけていないこと（仕事がなく、automaticSend も出ていない）。この試験が作る順番の前提。</summary>
    protected async Task AssertNotDetectedYetAsync(Setup s, Ready431 r, string status = "awaiting_billing")
    {
        Assert.Null(await JobAsync(r.EncounterId));
        Assert.Null(await AutoSendAsync(s.Clerk, r.EncounterId));
        Assert.Equal(status, await EncounterStatusAsync(r.EncounterId));
    }

    /// <summary>
    /// 最初の一回りの前に、職員が来院（持ち主が receipt_system なら結び付け）を済ませ、レセコンで会計し、ZERO で「会計済み」にし終える。中途データは送っていない。
    /// receipt_system では「会計待ち」を通らず、「診察終了」から直接「会計済み」になる（#542 の AC2）。持ち主の設定は呼び出し側が先に変えておく。
    /// </summary>
    protected async Task<Ready431> SettledBeforeTheFirstRoundAsync(Setup s, int person, string owner = ZeroOwner)
    {
        Ready431 r;
        if (owner == ReceiptSystemOwner)
        {
            r = await FinalizedAsync(s, person);
            await LinkLaterAsync(r, person);
            Assert.Equal("examination_finished", await EncounterStatusAsync(r.EncounterId));
        }
        else
        {
            r = await StaffSentVisitFirstAsync(s, person);
        }

        var body = Distinct(person);
        var c = new Case542(r, person, (string)body["nameKana"]!,
            DateOnly.ParseExact((string)body["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        if (owner == ZeroOwner) RegisterPatientAtReceipt(s.Tenant.Id, c.Number, c.Kana, c.Birth); // ZERO の来院の送信は識別情報を送らないので、相手の患者の台帳に置く（#542 の準備と同じ）
        await SettledAtReceiptAsync(c);
        await SettleOkAsync(c);
        await AssertNotDetectedYetAsync(s, r, "settled");
        Assert.Equal(0, await SubmissionCountAsync(r.EncounterId, "medical_data"));
        return r;
    }

    /// <summary>確定した受付の来院を、最初の一回りの前に職員が送り終える（受理）。</summary>
    protected async Task<Ready431> StaffSentVisitFirstAsync(Setup s, int person, Func<Masters, System.Text.Json.Nodes.JsonObject[][]>? prescriptions = null)
    {
        var r = await FinalizedAsync(s, person, prescriptions);
        var state = await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);
        Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"来院の送信が受理にならない：{Status(state)}");
        await AssertNotDetectedYetAsync(s, r);
        Assert.Equal(0, await SubmissionCountAsync(r.EncounterId, "medical_data"));
        return r;
    }

    protected async Task RoundsAsync(Setup s, int count, bool tolerateErrors = false)
    {
        for (var i = 0; i < count; i++) await RoundAsync(s, tolerateErrors: tolerateErrors);
    }

    /// <summary>
    /// 中途データが黙って抜けていないこと。自動で送られていれば true（主体 auto_on_finalize が1つ、automaticSend は submitted）。
    /// 送られていなければ、職員に見える automaticSend があることを確かめて false。
    /// </summary>
    protected async Task<bool> AssertNotSilentlyMissingAsync(Setup s, Ready431 r, string? where = null)
    {
        var md = (await SubmissionsOfAsync(r.EncounterId)).Where(x => x.Kind == "medical_data").ToList();
        var shown = await AutoSendAsync(s.Clerk, r.EncounterId);
        var state = StateName(shown);
        if (md.Count > 0)
        {
            Assert.Equal(("auto_on_finalize", (Guid?)null), (Assert.Single(md).RequestedByKind, md[0].RequestedBy));
            Assert.Equal("submitted", state);
            return true;
        }

        Assert.True(shown is not null, $"中途データが黙って抜けた：送信が0件で、受付一覧と会計連携の画面の automaticSend が null（「自動の対象外」と区別がつかない）{where}");
        Assert.False(string.IsNullOrEmpty(state), "automaticSend.state がない");
        Assert.True(state is not ("pending" or "submitted" or "superseded" or "expired" or "withdrawn" or "imported"),
            $"中途データが送られていないのに、automaticSend が別の意味の {state} のまま{where}");
        return false;
    }

    /// <summary>職員が後から中途データを手で送っても、送信は1つだけ（自動で送られていれば 409 already-submitted、送られていなければ 200 で送れる）。</summary>
    protected async Task AssertStaffCannotMakeASecondMedicalDataAsync(Setup s, Ready431 r, bool sentAutomatically)
    {
        var response = await SendMdAsync(s.Clerk, r.EncounterId, r.PatientId);
        if (sentAutomatically) await AssertStatusAsync(response, HttpStatusCode.Conflict, "already-submitted");
        else await AssertStatusAsync(response, HttpStatusCode.OK);
        await RoundsAsync(s, 2);
        Assert.Equal(1, await SubmissionCountAsync(r.EncounterId, "medical_data"));
    }

    /// <summary>その受付の、その種類の送信の行に残っている患者。</summary>
    protected async Task<Guid?> SubmissionPatientAsync(string encounterId, string kind) =>
        (Guid?)await ScalarAdminAsync("SELECT patient_id FROM billing_link.submission WHERE encounter_id = @e AND kind = @k", ("e", Guid.Parse(encounterId)), ("k", kind));
}

/// <summary>#1061 の受入試験：来院の送信と中途データの送信のそれぞれで、職員が先に送り終えた順番。並び：来院 → 中途データ → 途中・失敗 → 医療機関の分離 → 対象を広げすぎない → 順番の入れ替え。</summary>
public sealed class Issue1061StaffSentFirstTests : Issue1061Base
{
    // ======================= 来院の送信（BL8-09 の来院の側） =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_09_when_staff_finished_the_visit_send_before_the_job_was_made_the_medical_data_is_sent_automatically_or_shown_as_not_sent_and_never_twice()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var received = Received(s.Tenant.Id);
        var live = Md().LiveCount(s.Tenant.Id);
        var r = await StaffSentVisitFirstAsync(s, 1);

        await RoundsAsync(s, 4);

        var sent = await AssertNotSilentlyMissingAsync(s, r);
        Assert.Equal(sent ? 1 : 0, CallsOf("SubmitMedicalDataAsync"));

        // 来院は職員が送った1つだけ（二重に送らない）
        var visit = Assert.Single(await SubmissionsOfAsync(r.EncounterId), x => x.Kind == "visit_registration");
        Assert.Equal(("staff", (Guid?)s.ClerkStaffId), (visit.RequestedByKind, visit.RequestedBy));
        Assert.Equal("staff", Assert.Single(await AttemptsOfAsync(visit.Id.ToString())).Kind);
        Assert.Equal(1, CallsOf("SubmitVisitAsync"));
        Assert.Equal(received + 1, Received(s.Tenant.Id));
        Assert.Equal(1, await VisitLinksOfAsync(r.EncounterId));

        await AssertStaffCannotMakeASecondMedicalDataAsync(s, r, sent);
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(live + 1, Md().LiveCount(s.Tenant.Id));
        Assert.Equal(1, CallsOf("SubmitVisitAsync"));

        // 受付を「会計待ち」に進めたのは職員の送信の1回だけ
        var transition = Assert.Single(await RowsAdminAsync(
            "SELECT changed_by_kind, changed_by FROM reception.encounter_status_change WHERE encounter_id = @e AND cause = 'billing_submitted'", ("e", Guid.Parse(r.EncounterId))));
        Assert.Equal(("staff", (Guid?)s.ClerkStaffId), ((string?)transition["changed_by_kind"], (Guid?)transition["changed_by"]));
    }

    // ======================= 中途データの送信（BL8-09 の中途データの側） =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(ReceiptSystemOwner)]
    [InlineData(ZeroOwner)]
    public async Task BL8_09_when_staff_finished_the_medical_data_send_before_the_job_was_made_it_ends_as_superseded_and_is_never_sent_twice(string owner)
    {
        var s = await SetUpReceptionAsync();
        if (owner == ReceiptSystemOwner) await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var live = Md().LiveCount(s.Tenant.Id);
        var r = await FinalizedAsync(s, 1);
        if (owner == ReceiptSystemOwner) await LinkLaterAsync(r, 1);
        else await AssertStatusAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);
        await AssertStatusAsync(await SendMdAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);
        await AssertNotDetectedYetAsync(s, r);

        await RoundsAsync(s, 4);

        // 送信は職員の1つだけ
        var md = Assert.Single(await SubmissionsOfAsync(r.EncounterId), x => x.Kind == "medical_data");
        Assert.Equal(("staff", (Guid?)s.ClerkStaffId), (md.RequestedByKind, md.RequestedBy));
        Assert.Single(await AttemptsOfAsync(md.Id.ToString()));
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(owner == ZeroOwner ? 1 : 0, CallsOf("SubmitVisitAsync"));
        Assert.Equal(live + 1, Md().LiveCount(s.Tenant.Id));
        // 仕事は「職員が送った」で終わる（12.1 の BL8-09、8.3 の3 の a）
        Assert.Equal("superseded", (await JobOutcomeAsync(r.EncounterId))?.Outcome);
        Assert.Equal("superseded", StateName(await AutoSendAsync(s.Clerk, r.EncounterId)));
        await AssertStatusAsync(await SendMdAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.Conflict, "already-submitted");
        Assert.Equal(1, await SubmissionCountAsync(r.EncounterId, "medical_data"));
    }

    // ======================= 見つける前に「会計済み」まで進んだ受付 =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(ZeroOwner)]
    [InlineData(ReceiptSystemOwner)]
    public async Task BL8_09_when_the_encounter_was_settled_before_the_job_was_made_the_medical_data_is_sent_once_or_shown_as_not_sent_and_the_encounter_stays_settled(string owner)
    {
        var s = await SetUpReceptionAsync();
        if (owner == ReceiptSystemOwner) await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var live = Md().LiveCount(s.Tenant.Id);
        var r = await SettledBeforeTheFirstRoundAsync(s, 1, owner);
        var visits = owner == ZeroOwner ? 1 : 0; // receipt_system の来院はレセコンの側で作るので、ZERO からは送らない

        await RoundsAsync(s, 4);

        var sent = await AssertNotSilentlyMissingAsync(s, r, "（会計済み）");
        Assert.Equal(sent ? 1 : 0, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(visits, await SubmissionCountAsync(r.EncounterId, "visit_registration"));
        Assert.Equal(visits, CallsOf("SubmitVisitAsync"));
        await AssertStillSettledOnceAsync(s, r);

        // 後から職員が手で送っても、中途データは1つ。受付は会計済みのまま
        await AssertStaffCannotMakeASecondMedicalDataAsync(s, r, sent);
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(live + 1, Md().LiveCount(s.Tenant.Id));
        Assert.Equal(visits, CallsOf("SubmitVisitAsync"));
        await AssertStillSettledOnceAsync(s, r);
    }

    /// <summary>受付は「会計済み」のまま、会計済みの記録・使った伝票・「会計済み」への変化は1つずつ。</summary>
    private async Task AssertStillSettledOnceAsync(Setup s, Ready431 r)
    {
        await AssertSettledAsync(r.EncounterId);
        Assert.Equal((1L, 1L), (await ConfirmationsAsync(s.Tenant), await ConfirmedInvoicesAsync(s.Tenant)));
        Assert.Single(await RowsAdminAsync(
            "SELECT cause FROM reception.encounter_status_change WHERE encounter_id = @e AND to_status = 'settled'", ("e", Guid.Parse(r.EncounterId))));
    }

    // ======================= 途中・失敗 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_09_a_round_while_the_staff_visit_send_is_waiting_for_the_answer_sends_no_second_visit_and_the_medical_data_is_not_silently_missing_afterwards()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        var held = Hold("SubmitVisitAsync");
        var staff = SubmitAsync(s.Clerk, r.EncounterId, r.PatientId);
        try
        {
            await held.EnteredAsync(staff); // 送信の行はコミット済み（受付は会計待ち）、相手の答えはまだ
            Assert.Null(await JobAsync(r.EncounterId));

            await RoundAsync(s);

            Assert.Equal(1, CallsOf("SubmitVisitAsync"));
            Assert.Equal(0, CallsOf("SubmitMedicalDataAsync")); // 結び付けがまだない
        }
        finally
        {
            held.Release();
        }

        await AssertStatusAsync(await staff, HttpStatusCode.OK);
        await RoundsAsync(s, 4);

        var sent = await AssertNotSilentlyMissingAsync(s, r);
        Assert.Equal(1, await SubmissionCountAsync(r.EncounterId, "visit_registration"));
        Assert.Equal(1, CallsOf("SubmitVisitAsync"));
        await AssertStaffCannotMakeASecondMedicalDataAsync(s, r, sent);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_09_when_the_staff_visit_send_was_unknown_the_worker_neither_resends_nor_inquires_and_after_the_staff_inquiry_the_medical_data_is_not_silently_missing()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        ForwardThenRespond("SubmitVisitAsync", "Unknown", "Timeout", null); // 相手には届いたが、応答が来なかった
        var state = await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);
        Assert.Equal("unknown", Status(state));
        await AssertNotDetectedYetAsync(s, r);

        await RoundsAsync(s, 3);

        Assert.Single(await AttemptsOfAsync(SubmissionIdOf(state)));
        Assert.Equal((1, 0, 0), (CallsOf("SubmitVisitAsync"), CallsOf("FindVisitAsync"), CallsOf("SubmitMedicalDataAsync")));

        var inquired = await StateAsync(await InquireAsync(s.Clerk, SubmissionIdOf(state), r.PatientId, r.EncounterId), HttpStatusCode.OK);
        Assert.Equal("accepted", Status(inquired));
        await RoundsAsync(s, 4);

        var sent = await AssertNotSilentlyMissingAsync(s, r);
        Assert.Equal(1, CallsOf("SubmitVisitAsync"));
        await AssertStaffCannotMakeASecondMedicalDataAsync(s, r, sent);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_09_when_staff_sent_the_visit_first_and_the_medical_data_cannot_be_converted_it_is_not_sent_and_the_staff_can_see_that()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await StaffSentVisitFirstAsync(s, 1, m => [[NotConvertibleLine(m)]]);

        await RoundsAsync(s, 4);

        Assert.False(await AssertNotSilentlyMissingAsync(s, r));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
    }

    // ======================= 医療機関の分離・患者の組 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Hazard", "HZ-106")]
    public async Task BL8_12_a_round_for_one_clinic_settles_only_its_own_staff_first_encounters_and_each_medical_data_keeps_its_own_patient()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await UseOnFinalizeAsync(a);
        await UseOnFinalizeAsync(b);
        var first = await StaffSentVisitFirstAsync(a, 1);
        var second = await StaffSentVisitFirstAsync(a, 2);
        var other = await StaffSentVisitFirstAsync(b, 1);
        var before = await Written431Async(b.Tenant);

        await RoundsAsync(a, 4);

        Assert.Equal(before, await Written431Async(b.Tenant)); // 第二の台帳・受付は変わらない
        await AssertNotDetectedYetAsync(b, other);
        foreach (var r in new[] { first, second })
        {
            if (await AssertNotSilentlyMissingAsync(a, r)) Assert.Equal(Guid.Parse(r.PatientId), await SubmissionPatientAsync(r.EncounterId, "medical_data"));
            if (await JobAsync(r.EncounterId) is { } job) Assert.Equal(Guid.Parse(r.PatientId), (Guid)job["patient_id"]!);
        }

        await RoundsAsync(b, 4);
        if (await AssertNotSilentlyMissingAsync(b, other)) Assert.Equal(Guid.Parse(other.PatientId), await SubmissionPatientAsync(other.EncounterId, "medical_data"));
    }

    // ======================= 対象を広げすぎない（直す前の版でも通る。直した後も保つ） =======================

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_07_by_default_a_visit_sent_by_staff_is_not_followed_by_an_automatic_medical_data_send()
    {
        var s = await SetUpReceptionAsync(); // 既定（職員の操作で送る）
        var r = await StaffSentVisitFirstAsync(s, 1);

        await RoundsAsync(s, 3);

        await AssertUntouchedAsync(s, r);
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_07_an_encounter_finalized_before_the_switch_stays_out_even_if_staff_sent_the_visit_after_the_switch()
    {
        var s = await SetUpReceptionAsync();
        var r = await FinalizedAsync(s, 1);
        await UseOnFinalizeAsync(s);
        await AssertStatusAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK); // 「会計待ち」への変化は設定の後、確定は設定の前

        await RoundsAsync(s, 3);

        await AssertUntouchedAsync(s, r);
    }

    private async Task AssertUntouchedAsync(Setup s, Ready431 r)
    {
        Assert.Null(await JobAsync(r.EncounterId));
        Assert.Null(await AutoSendAsync(s.Clerk, r.EncounterId));
        Assert.Equal("visit_registration", Assert.Single(await SubmissionsOfAsync(r.EncounterId)).Kind);
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_09_nothing_is_sent_for_an_encounter_cancelled_after_the_staff_visit_send_and_before_the_first_round()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await StaffSentVisitFirstAsync(s, 1, _ => []);
        await VoidRecordAsync(r, r.RecordVersionId);
        await AssertStatusAsync(await CancelReceiptVisitAsync(r), HttpStatusCode.OK);
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));

        await RoundsAsync(s, 3);

        Assert.Equal(0, await SubmissionCountAsync(r.EncounterId, "medical_data"));
        Assert.Equal((1, 0), (CallsOf("SubmitVisitAsync"), CallsOf("SubmitMedicalDataAsync")));
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
    }

    // ======================= 順番を入れ替えても成り立つ（design-and-verification.md 3.5） =======================

    /// <summary>
    /// 確定・一回り・職員の来院の送信・職員の中途データの送信を乱数で並べ、操作のたびに「来院・中途データはどちらも受付ごとに1つまで」、
    /// 最後に数回の一回りの後で「どの受付も、中途データが1つあるか、送られていないことが見える」。乱数の種は 10617・10618（問題の順番が入る列を選んだ。入らない列は試験の中の確かめで落ちる）。落ちたら種と操作の列を出す。
    /// </summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(10617)]
    [InlineData(10618)]
    public async Task BL8_09_whatever_the_order_of_finalize_rounds_and_staff_sends_nothing_is_sent_twice_and_no_medical_data_is_silently_missing(int seed)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var encounters = new List<Ready431>();
        var trace = new List<string>();
        var staffFirst = 0;
        string Where() => $"（種 {seed}、操作の列 {string.Join(" ", trace)}）";

        for (var step = 0; step < 16; step++)
        {
            var op = random.Next(5);
            if (encounters.Count == 0 || (op == 0 && encounters.Count < 5))
            {
                encounters.Add(await FinalizedAsync(s, encounters.Count + 1));
                trace.Add($"finalize#{encounters.Count}");
            }
            else if (op <= 1)
            {
                trace.Add("round");
                await RoundAsync(s);
            }
            else
            {
                var pick = random.Next(encounters.Count);
                var r = encounters[pick];
                trace.Add($"{(op <= 3 ? "staff-visit" : "staff-md")}#{pick + 1}");
                var response = op <= 3 ? await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId) : await SendMdAsync(s.Clerk, r.EncounterId, r.PatientId);
                Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"職員の送信が {(int)response.StatusCode}{Where()}");
                if (op <= 3 && response.StatusCode == HttpStatusCode.OK && await JobAsync(r.EncounterId) is null) staffFirst++;
            }

            await AssertAtMostOneEachAsync(s, encounters, Where());
        }

        Assert.True(staffFirst > 0, $"職員が仕事より先に来院を送り終えた受付が、この列に1つもない（種を選び直す）{Where()}");
        trace.Add("round×4");
        await RoundsAsync(s, 4);
        await AssertAtMostOneEachAsync(s, encounters, Where());
        foreach (var r in encounters)
        {
            if (await SubmissionCountAsync(r.EncounterId, "medical_data") == 0) await AssertNotSilentlyMissingAsync(s, r, Where());
        }
    }

    private async Task AssertAtMostOneEachAsync(Setup s, IReadOnlyList<Ready431> encounters, string where)
    {
        var visits = Mock().Received(s.Tenant.Id);
        var md = Md().Received(s.Tenant.Id);
        foreach (var r in encounters)
        {
            Assert.True(visits.Count(v => v.Contains(r.R.Number)) <= 1, $"同じ受付の来院が相手に2つ届いた{where}");
            Assert.True(md.Count(v => v.Contains(r.R.Number)) <= 1, $"同じ受付の中途データが相手に2つ届いた{where}");
            Assert.True(await SubmissionCountAsync(r.EncounterId, "visit_registration") <= 1, $"同じ受付の来院の送信が2つある{where}");
            Assert.True(await SubmissionCountAsync(r.EncounterId, "medical_data") <= 1, $"同じ受付の中途データの送信が2つある{where}");
        }
    }
}

/// <summary>#1061 の受入試験：職員が来院を先に送り終えた後の自動の処理で、コミットの結果が分からないまま止まった場合（BL8-11 と同じ差し替えを使う）。</summary>
public sealed class Issue1061CommitUnknownTests : Issue1061Base
{
    protected override bool UsesCommitFault => true;

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_11_after_staff_sent_the_visit_first_an_unknown_commit_of_the_automatic_send_neither_loses_nor_doubles_the_medical_data()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await StaffSentVisitFirstAsync(s, 1);

        Fault.Armed = true; // 次に試行の行を足したコミットの後で、接続が切れる（自動で送る直し方のときだけ当たる）
        await RoundsAsync(s, 4, tolerateErrors: true);
        var hit = !Fault.Armed;
        Fault.Armed = false;

        var sent = await AssertNotSilentlyMissingAsync(s, r);
        Assert.Equal(sent, hit); // 自動で送ったなら、差し込みが当たった道を通っている
        Assert.Equal(1, await SubmissionCountAsync(r.EncounterId, "visit_registration"));
        Assert.Equal(1, CallsOf("SubmitVisitAsync"));
        Assert.True(CallsOf("SubmitMedicalDataAsync") <= 1);
        if (sent)
        {
            var md = Assert.Single(await SubmissionsOfAsync(r.EncounterId), x => x.Kind == "medical_data");
            Assert.Single(await AttemptsOfAsync(md.Id.ToString()));
        }

        await AssertStaffCannotMakeASecondMedicalDataAsync(s, r, sent);
        Assert.True(Md().LiveCount(s.Tenant.Id) <= 1);
    }
}
