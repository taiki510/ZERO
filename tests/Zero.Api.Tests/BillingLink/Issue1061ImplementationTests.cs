using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1061 の実装で決めたこと（docs/specs/billing-automation.md 8.1・8.3）の試験。受入テスト（Issue1061StaffSentFirstTests）が直し方を決めずに書いているところを、決めたとおりに絞る。
/// 実装者が書いた。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1061")]
public sealed class Issue1061ImplementationTests : Issue1061Base
{
    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_09_an_awaiting_billing_encounter_staff_had_sent_first_gets_its_medical_data_automatically()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await StaffSentVisitFirstAsync(s, 1);

        await RoundAsync(s);

        Assert.True(await AssertNotSilentlyMissingAsync(s, r)); // 見える形で残すのでなく、自動で送る（8.1。15.2 と同じ）
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_09_an_encounter_settled_before_detection_ends_as_blocked_encounter_settled()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await SettledBeforeTheFirstRoundAsync(s, 1);

        await RoundsAsync(s, 2);

        await AssertBlockedAsSettledAsync(s, r);
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_09_an_encounter_settled_while_its_job_was_waiting_is_not_sent_either_and_staff_can_still_send_by_hand()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        await RoundAsync(s); // 仕事ができ、結び付けを待つ
        Assert.Equal("pending", StateName(await AutoSendAsync(s.Clerk, r.EncounterId)));
        await LinkLaterAsync(r, 1);
        var body = Distinct(1);
        var c = new Case542(r, 1, (string)body["nameKana"]!,
            DateOnly.ParseExact((string)body["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        await SettledAtReceiptAsync(c);
        await SettleOkAsync(c);

        await RoundsAsync(s, 2);

        await AssertBlockedAsSettledAsync(s, r);
        await AssertStaffCannotMakeASecondMedicalDataAsync(s, r, sentAutomatically: false); // 会計済みで止めるのは自動の送信だけ
        await AssertSettledAsync(r.EncounterId);
    }

    private async Task AssertBlockedAsSettledAsync(Setup s, Ready431 r)
    {
        Assert.Equal(("blocked", "encounter-settled", "medical_data"), await JobOutcomeAsync(r.EncounterId));
        var shown = await AutoSendAsync(s.Clerk, r.EncounterId);
        Assert.Equal(("blocked", "encounter-settled", "medical_data"), (StateName(shown), (string?)shown?["blockedCode"], (string?)shown?["blockedKind"]));
        Assert.Equal(0, await SubmissionCountAsync(r.EncounterId, "medical_data"));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
    }

    // ======================= 見つける前に日付をまたいだ受付（8.1・8.3 の4） =======================

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_10_an_encounter_first_seen_on_a_later_day_is_not_sent_and_ends_as_expired_or_as_superseded_when_staff_had_sent_the_medical_data()
    {
        var s = await SetUpReceptionAsync();
        var beforeSwitch = await FinalizedAsync(s, 1);
        await UseOnFinalizeAsync(s);
        var untouched = await FinalizedAsync(s, 2); // 「診察終了」のまま
        var visitSent = await StaffSentVisitFirstAsync(s, 3); // 「会計待ち」、中途データなし
        var allSent = await StaffSentVisitFirstAsync(s, 4);
        await AssertStatusAsync(await SendMdAsync(s.Clerk, allSent.EncounterId, allSent.PatientId), HttpStatusCode.OK);
        var (visits, md) = (CallsOf("SubmitVisitAsync"), CallsOf("SubmitMedicalDataAsync"));

        for (var i = 0; i < 2; i++) await RoundAsync(s, (await DbNowAsync()).AddDays(1));

        Assert.Equal((visits, md), (CallsOf("SubmitVisitAsync"), CallsOf("SubmitMedicalDataAsync"))); // 前の日の受付は自動で送らない
        Assert.Equal("expired", StateName(await AutoSendAsync(s.Clerk, untouched.EncounterId)));
        Assert.Equal("expired", StateName(await AutoSendAsync(s.Clerk, visitSent.EncounterId)));
        Assert.Equal("superseded", StateName(await AutoSendAsync(s.Clerk, allSent.EncounterId)));
        Assert.Null(await JobAsync(beforeSwitch.EncounterId)); // 設定を変える前の確定は対象にしない
    }

    [Theory]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(31, "expired")]
    [InlineData(32, null)] // 範囲の外。残る危険として HZ-107 の「まだ確かめていないこと」に書いた
    public async Task BL8_10_unseen_encounters_are_looked_for_back_to_31_days(int daysLater, string? expected)
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);

        await RoundAsync(s, (await DbNowAsync()).AddDays(daysLater));

        Assert.Equal(expected, StateName(await AutoSendAsync(s.Clerk, r.EncounterId)));
        Assert.Equal(0, CallsOf("SubmitVisitAsync"));
    }
}
