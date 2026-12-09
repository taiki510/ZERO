using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #434（BL-8）の受入試験：「他端末使用中」の自動の送り直し（受入条件2・5・6、REQ-503 の2・3。設計メモ billing-automation.md 7節・9節。HZ-107）。
/// 並び：BL8-01 間隔の後に送り直す → BL8-02 回数 → BL8-03 職員の送り直しとの順序 → BL8-04 「不明」などを送り直さない → BL8-05 止まったとき → BL8-19 照らし合わせの患者。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue434TerminalBusyResendTests : Issue434Base
{
    // ======================= BL8-01：間隔の後に自動で送り直す（来院・中途データ） =======================

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_01_a_visit_sent_while_another_terminal_was_in_use_is_resent_automatically_after_the_interval_and_not_before()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyVisitAsync(s, 1);
        var received = Received(s.Tenant.Id);

        await RoundAsync(s, await DueAsync(id, after: -1)); // 間隔の1秒前

        Assert.Single(await AttemptsOfAsync(id));
        Assert.Equal(received, Received(s.Tenant.Id));
        var waiting = await VisitAutoResendAsync(s.Clerk, r.EncounterId);
        Assert.Equal("waiting", StateName(waiting));
        Assert.Equal(0, (int?)waiting!["used"]);
        Assert.Equal(DefaultMax, (int?)waiting["max"]);
        Assert.NotNull(waiting["nextAt"]);

        await RoundAsync(s, await DueAsync(id)); // 間隔の1秒後

        var attempts = await AttemptsOfAsync(id);
        Assert.Equal(2, attempts.Count);
        Assert.Equal(("send", "auto_terminal_busy_resend", (Guid?)null, "accepted"), (attempts[1].Mode, attempts[1].Kind, attempts[1].StartedBy, attempts[1].Outcome));
        Assert.Equal("staff", attempts[0].Kind); // 前からの職員の試行は staff のまま
        Assert.Equal(received + 1, Received(s.Tenant.Id));
        var state = await AssertListAndStateAgreeAsync(s.Clerk, r.EncounterId);
        Assert.Equal("accepted", Status(state));
        Assert.Null(state["automaticResend"]); // 最後の試行が「他端末使用中」でなくなれば対象外（9節）
        Assert.Equal(1, await VisitLinksOfAsync(r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_01_medical_data_sent_while_another_terminal_was_in_use_is_resent_automatically_after_the_interval()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyMdAsync(s, 1);
        var live = Md().LiveCount(s.Tenant.Id);

        await RoundAsync(s, await DueAsync(id, after: -1));
        Assert.Single(await MdLedgerAsync(id));
        Assert.Equal("waiting", StateName(await MdAutoResendAsync(s.Clerk, r.EncounterId)));

        await RoundAsync(s, await DueAsync(id));

        var attempts = await AttemptsOfAsync(id);
        Assert.Equal(2, attempts.Count);
        Assert.Equal(("auto_terminal_busy_resend", "accepted"), (attempts[1].Kind, attempts[1].Outcome));
        Assert.Equal(live + 1, Md().LiveCount(s.Tenant.Id));
        Assert.Equal(1, await SubmissionCountAsync(r.EncounterId, "medical_data")); // 同じ送信の試行2。新しい世代を作らない
        Assert.Null(await MdAutoResendAsync(s.Clerk, r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_01_a_busy_result_older_than_24_hours_is_not_resent()
    {
        var s = await SetUpReceptionAsync();
        var (_, id) = await BusyVisitAsync(s, 1);

        await RoundAsync(s, (await LastFinishedAtAsync(id)).AddHours(24).AddMinutes(1)); // 背景の処理が長く止まっていた後（7.1）

        Assert.Single(await AttemptsOfAsync(id));
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_01_the_interval_comes_from_the_clinic_setting()
    {
        var s = await SetUpReceptionAsync();
        await SetSettingAsync(s, ResendIntervalKey, 600);
        var (_, id) = await BusyVisitAsync(s, 1);

        await RoundAsync(s, await DueAsync(id, interval: DefaultInterval)); // 既定の間隔は過ぎたが、設定の 600 秒は過ぎていない
        Assert.Single(await AttemptsOfAsync(id));

        await RoundAsync(s, await DueAsync(id, interval: 600));
        Assert.Equal(2, (await AttemptsOfAsync(id)).Count);
    }

    // ======================= BL8-02：回数を使い切る・回数0 =======================

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_02_after_the_set_number_of_automatic_resends_it_stops_and_shows_exhausted()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyVisitAsync(s, 1);
        for (var i = 0; i < DefaultMax; i++) Respond("SubmitVisitAsync", "OtherTerminalInUse", "90"); // 自動の送り直しも毎回「他端末使用中」

        for (var i = 0; i < DefaultMax; i++)
        {
            await RoundAsync(s, await DueAsync(id));
            Assert.Equal(i + 1, await AutoResendsAsync(id));
        }

        var shown = await VisitAutoResendAsync(s.Clerk, r.EncounterId);
        Assert.Equal("exhausted", StateName(shown));
        Assert.Equal(DefaultMax, (int?)shown!["used"]);
        Assert.Equal(DefaultMax, (int?)shown["max"]);

        await RoundAsync(s, await DueAsync(id));
        await RoundAsync(s, (await DueAsync(id)).AddHours(1));

        Assert.Equal(DefaultMax, await AutoResendsAsync(id));
        Assert.Equal(1 + DefaultMax, (await AttemptsOfAsync(id)).Count);
        var state = await AssertListAndStateAgreeAsync(s.Clerk, r.EncounterId);
        Assert.Equal("rejected", Status(state)); // 状態は「拒否（他端末使用中）」のまま。受理に見せない
        Assert.Equal("exhausted", StateName(state["automaticResend"]));
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_02_with_the_count_set_to_zero_nothing_is_resent_and_the_state_is_off()
    {
        var s = await SetUpReceptionAsync();
        await SetSettingAsync(s, ResendMaxKey, 0);
        var (r, id) = await BusyVisitAsync(s, 1);

        await RoundAsync(s, await DueAsync(id));

        Assert.Single(await AttemptsOfAsync(id));
        Assert.Equal("off", StateName(await VisitAutoResendAsync(s.Clerk, r.EncounterId)));
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_02_the_count_comes_from_the_clinic_setting()
    {
        var s = await SetUpReceptionAsync();
        await SetSettingAsync(s, ResendMaxKey, 1);
        var (r, id) = await BusyVisitAsync(s, 1);
        Respond("SubmitVisitAsync", "OtherTerminalInUse", "90");
        Respond("SubmitVisitAsync", "OtherTerminalInUse", "90");

        await RoundAsync(s, await DueAsync(id));
        await RoundAsync(s, await DueAsync(id));

        Assert.Equal(1, await AutoResendsAsync(id));
        var shown = await VisitAutoResendAsync(s.Clerk, r.EncounterId);
        Assert.Equal("exhausted", StateName(shown));
        Assert.Equal(1, (int?)shown!["max"]);
        Unscript();
    }

    // ======================= BL8-03：職員の送り直しで数え直し・職員の操作が勝つ =======================

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_03_a_resend_by_staff_restarts_the_count()
    {
        var s = await SetUpReceptionAsync();
        await SetSettingAsync(s, ResendMaxKey, 1);
        var (r, id) = await BusyVisitAsync(s, 1);
        Respond("SubmitVisitAsync", "OtherTerminalInUse", "90"); // 自動の1回目
        await RoundAsync(s, await DueAsync(id));
        Assert.Equal("exhausted", StateName(await VisitAutoResendAsync(s.Clerk, r.EncounterId)));

        Respond("SubmitVisitAsync", "OtherTerminalInUse", "90"); // 職員の送り直しもまた「他端末使用中」
        var resent = await ResendOkAsync(s.Clerk, r.AsVisit, id);
        Assert.Equal("rejected", Status(resent));
        var shown = await VisitAutoResendAsync(s.Clerk, r.EncounterId);
        Assert.Equal("waiting", StateName(shown));
        Assert.Equal(0, (int?)shown!["used"]);

        await RoundAsync(s, await DueAsync(id)); // 数え直したので、もう一度自動で送り直す（本物の模擬の相手が受理）

        var attempts = await AttemptsOfAsync(id);
        Assert.Equal(["staff", "auto_terminal_busy_resend", "staff", "auto_terminal_busy_resend"], attempts.Select(a => a.Kind).ToArray());
        Assert.Equal("accepted", attempts[^1].Outcome);
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_03_after_staff_resent_and_it_was_accepted_the_worker_writes_nothing_and_sends_nothing()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyVisitAsync(s, 1);
        var due = await DueAsync(id);

        // 職員が先に手で送り直して受理になった後の一回り（ロックを挟んで同時に当てる形は Issue434ConcurrencyTests の BL8-03・09）。
        var resent = await ResendOkAsync(s.Clerk, r.AsVisit, id);
        Assert.Equal("accepted", Status(resent));
        var before = await Written431Async(s.Tenant);
        var received = Received(s.Tenant.Id);

        await RoundAsync(s, due);

        Assert.Equal(before, await Written431Async(s.Tenant));
        Assert.Equal(received, Received(s.Tenant.Id));
        Assert.Equal(0, await AutoResendsAsync(id));
        Assert.Empty(await StopsAsync(id)); // 手を引くときは止まった記録も残さない（6.3 の2）
    }

    // ======================= BL8-04：「不明」などは送り直さない・照会しない（受入条件5・6） =======================

    public static TheoryData<string> UnknownCauses => new() { "Timeout", "DuplicateSuspected", "Transport" };

    [Theory]
    [MemberData(nameof(UnknownCauses))]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_04_an_unknown_visit_send_is_neither_resent_nor_inquired_automatically(string cause)
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1, link: false);
        Respond("SubmitVisitAsync", "Unknown", cause, null);
        var id = SubmissionIdOf(await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK));
        await MakeAttemptsOldAsync(s.Tenant, id); // 照会できる時期を過ぎた後でも
        var calls = (CallsOf("SubmitVisitAsync"), CallsOf("FindVisitAsync"));

        await RoundAsync(s, (await LastFinishedAtAsync(id)).AddHours(1));

        Assert.Single(await AttemptsOfAsync(id));
        Assert.Equal(calls, (CallsOf("SubmitVisitAsync"), CallsOf("FindVisitAsync")));
        Assert.Null(await VisitAutoResendAsync(s.Clerk, r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_04_an_unknown_medical_data_send_is_neither_resent_nor_inquired_automatically()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1);
        Respond("SubmitMedicalDataAsync", "Unknown", "Timeout", null);
        var id = SubmissionIdOf(await SendMdOkAsync(r.R));
        await MakeAttemptsOldAsync(s.Tenant, id);
        var calls = (CallsOf("SubmitMedicalDataAsync"), CallsOf("FindMedicalDataAsync"));

        await RoundAsync(s, (await LastFinishedAtAsync(id)).AddHours(1));

        Assert.Single(await AttemptsOfAsync(id));
        Assert.Equal(calls, (CallsOf("SubmitMedicalDataAsync"), CallsOf("FindMedicalDataAsync")));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_04_an_encounter_already_linked_unknown_is_neither_resent_nor_inquired_automatically()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var r = await Ready431Async(setup: s, person: 1, link: false);
        var otherRef = $"QA{Guid.NewGuid().ToString("N")[..10]}";
        Next("SubmitVisitAsync", (m, a, inner) =>
        {
            InsertVisitLinkAsOwnerAsync(s, r.EncounterId, r.PatientId, r.R.Number, today, otherRef).GetAwaiter().GetResult();
            return Pass(m, a, inner);
        });
        var id = SubmissionIdOf(await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK));
        Assert.Equal("encounter_already_linked", (await LedgerAsync(id))[^1].Cause);
        await MakeAttemptsOldAsync(s.Tenant, id);
        var calls = (CallsOf("SubmitVisitAsync"), CallsOf("FindVisitAsync"));
        var before = await Written431Async(s.Tenant);

        await RoundAsync(s, (await LastFinishedAtAsync(id)).AddHours(1));

        Assert.Equal(before, await Written431Async(s.Tenant));
        Assert.Equal(calls, (CallsOf("SubmitVisitAsync"), CallsOf("FindVisitAsync")));
        Assert.Empty(await StopsAsync(id));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_04_an_attempt_without_a_result_is_not_resent()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1, link: false);
        await BlockResultInsertsAsync(true); // 試行の行だけが残り、結果が書けない（送信中・期限の後は「不明」）
        try
        {
            await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId);
        }
        finally
        {
            await BlockResultInsertsAsync(false);
        }

        var id = (await SubmissionsOfAsync(r.EncounterId)).Single().Id.ToString();
        await MakeAttemptsOldAsync(s.Tenant, id);
        var calls = CallsOf("SubmitVisitAsync");

        await RoundAsync(s, (await DbNowAsync()).AddHours(1));

        Assert.Single(await AttemptsOfAsync(id));
        Assert.Equal(calls, CallsOf("SubmitVisitAsync"));
    }

    public static TheoryData<string, string?> OtherVisitResults => new()
    {
        { "Rejected", "E99" },
        { "AuthFailure", null },
        { "NotDelivered", null },
    };

    [Theory]
    [MemberData(nameof(OtherVisitResults))]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_04_other_rejections_and_not_delivered_are_not_resent_automatically(string result, string? code)
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1, link: false);
        if (result == "NotDelivered") Respond("SubmitVisitAsync", result);
        else Respond("SubmitVisitAsync", result, code);
        var id = SubmissionIdOf(await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK));
        var calls = CallsOf("SubmitVisitAsync");

        await RoundAsync(s, (await LastFinishedAtAsync(id)).AddHours(1));

        Assert.Single(await AttemptsOfAsync(id));
        Assert.Equal(calls, CallsOf("SubmitVisitAsync"));
        Assert.Null(await VisitAutoResendAsync(s.Clerk, r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_04_a_conflict_after_inquiry_is_not_resent_automatically()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var number = Means().Arrange(s.Tenant.Id, ReceiptSystemContract.Issue428Fault.DifferentVisitAlreadyThere, today, "01");
        var v = await FinalizedVisitAsync(s, 1, number);
        var id = SubmissionIdOf(await SubmitOkAsync(s.Clerk, v));
        await MakeAttemptsOldAsync(s.Tenant, id);
        Assert.Equal("conflict", Status(await InquireOkAsync(s.Clerk, v, id)));
        var calls = (CallsOf("SubmitVisitAsync"), CallsOf("FindVisitAsync"));

        await RoundAsync(s, (await LastFinishedAtAsync(id)).AddHours(1));

        Assert.Equal(calls, (CallsOf("SubmitVisitAsync"), CallsOf("FindVisitAsync")));
        Assert.Equal(2, (await AttemptsOfAsync(id)).Count);
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_04_a_partial_medical_data_registration_is_not_resent_automatically()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1);
        Respond("SubmitMedicalDataAsync", "Partial", "MDQA0001", "Drugs");
        var id = SubmissionIdOf(await SendMdOkAsync(r.R));
        Assert.Equal("partial", (await MdLedgerAsync(id))[^1].Outcome);
        var calls = CallsOf("SubmitMedicalDataAsync");

        await RoundAsync(s, (await LastFinishedAtAsync(id)).AddHours(1));

        Assert.Equal(calls, CallsOf("SubmitMedicalDataAsync"));
        Assert.Single(await AttemptsOfAsync(id));
    }

    // ======================= BL8-05：自動の送り直しが 409・503 で止まったとき =======================

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_05_a_409_from_the_pre_send_check_records_one_stop_shows_stopped_and_is_not_repeated()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyVisitAsync(s, 1);
        // 「他端末使用中」の間に、ORCA の受付画面で同じ患者・同じ日の受付ができた（送る前の確かめで 409 receipt-visit-exists-elsewhere。billing-link-m3.md 6.1）
        ReceiptSide(s.Tenant.Id, r.R.Number, r.R.Today, null, null, "01");
        var calls = CallsOf("SubmitVisitAsync");

        await RoundAsync(s, await DueAsync(id));

        var stop = Assert.Single(await StopsAsync(id));
        Assert.Equal(1, stop.After);
        Assert.Equal("receipt-visit-exists-elsewhere", stop.Code);
        Assert.Equal(calls, CallsOf("SubmitVisitAsync"));
        var shown = await VisitAutoResendAsync(s.Clerk, r.EncounterId);
        Assert.Equal("stopped", StateName(shown));
        Assert.Equal("receipt-visit-exists-elsewhere", (string?)shown!["stopCode"]);

        await RoundAsync(s, (await DueAsync(id)).AddMinutes(10));

        Assert.Single(await StopsAsync(id)); // 一回りごとに同じ 409 を繰り返さない
        Assert.Single(await AttemptsOfAsync(id));
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL8_05_medical_data_changed_since_the_busy_send_stops_the_automatic_resend()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyMdAsync(s, 1);
        await AddPrescriptionVersionAsync(r.R.Prescriptions[0].VersionId); // 送った後に処方が変わった（BL-5 の source-changed-since-submission）
        var calls = CallsOf("SubmitMedicalDataAsync");

        await RoundAsync(s, await DueAsync(id));

        Assert.Equal(calls, CallsOf("SubmitMedicalDataAsync"));
        var stop = Assert.Single(await StopsAsync(id));
        Assert.Equal(1, stop.After);
        Assert.Equal("stopped", StateName(await MdAutoResendAsync(s.Clerk, r.EncounterId)));
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_05_a_503_writes_nothing_uses_no_count_and_is_tried_again_next_round()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyVisitAsync(s, 1);
        FailVisitList(s.Tenant.Id, r.R.Today); // 送る前の確かめが相手の一覧を読めない（503 receipt-visit-list-unavailable）
        var before = await Written431Async(s.Tenant);

        await RoundAsync(s, await DueAsync(id));

        Assert.Equal(before, await Written431Async(s.Tenant));
        Assert.Empty(await StopsAsync(id));
        Assert.Equal(0, (int?)(await VisitAutoResendAsync(s.Clerk, r.EncounterId))!["used"]);

        FailVisitList(s.Tenant.Id, r.R.Today, restore: true);
        await RoundAsync(s, await DueAsync(id));

        Assert.Equal(("auto_terminal_busy_resend", "accepted"), ((await AttemptsOfAsync(id))[^1].Kind, (await AttemptsOfAsync(id))[^1].Outcome));
    }

    // ======================= BL8-19：自動の送り直しの照らし合わせは送信の行の患者 =======================

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-106")]
    public async Task BL8_19_the_automatic_resend_checks_the_patient_of_the_submission_row_not_a_fresh_read_of_the_encounter()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyVisitAsync(s, 1);
        var other = await PatientAsync(s, 2, NewNumber());
        // 送信の行の患者と、受付の患者を食い違わせる（受付の要約から取り直す実装だと一致してしまい送られる。設計メモ 6.1 の表）
        // 送信の行は患者の対応（patient_link）を外部キーで指すので、患者・対応・患者番号の組ごと別の患者のものにする
        Assert.Equal(1, await ExecAdminAsync("""
            UPDATE billing_link.submission s SET patient_id = c.patient_id, patient_link_id = c.link_id, external_patient_number = c.external_patient_number
            FROM billing_link.patient_link_current c WHERE c.tenant_id = s.tenant_id AND c.patient_id = @p AND s.id = @s
            """, ("p", Guid.Parse(other.PatientId)), ("s", Guid.Parse(id))));
        var calls = CallsOf("SubmitVisitAsync");

        await RoundAsync(s, await DueAsync(id));

        Assert.Equal(calls, CallsOf("SubmitVisitAsync"));
        Assert.Single(await AttemptsOfAsync(id));
        Assert.Single(await StopsAsync(id)); // 照らし合わせの 409 も「止まった」として残す（7.3）
    }
}
