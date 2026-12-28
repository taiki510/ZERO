using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.Orders.Issue1397Support;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 過去の記録の処方の行が、訂正した後も「どの受診の処方か」を示すこと（#1397、リスクA）。前提と名前は <see cref="Issue1397Support"/>。
/// Status=Pending は、実装がないと落ちる試験。付いていない試験は今の実装でも通り、直した後も崩れないこと（誰がいつ確定したか・訂正の前の版・権限・分離）を見る。
/// </summary>
[Trait("Issue", "1397")]
public sealed class Issue1397HistoryVisitDateAcceptanceTests : Issue540Base
{
    private Task AgeAsync(TestTenant tenant, int days) => Issue1397Support.AgeAsync(Root.Database.AdminConnectionString, tenant, days, Ct);

    private static async Task<JsonNode[]> RxRowsAsync(Browser browser, string patientId, string query = "") =>
        Rows(await HistoryAsync(browser, patientId, Ct, query), "prescription");

    private static async Task<JsonNode> RxRowAsync(Browser browser, string patientId, string rx, string query = "") =>
        (await RxRowsAsync(browser, patientId, query)).Single(r => (string)r["prescriptionId"]! == rx);

    /// <summary>今の診療日（DB の now() の東京の日付。受付の診療日と同じ決まり）。</summary>
    private async Task<string> TodayAsync() => (string)(await ScalarAdminAsync("SELECT to_char(now() AT TIME ZONE 'Asia/Tokyo', 'YYYY-MM-DD')"))!;

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-302-5")]
    public async Task VD1_a_prescription_corrected_28_days_later_still_shows_its_own_visit_and_the_correction_time_only_as_the_finalized_time()
    {
        var (s, m, p, visitA, rx, v1) = await OneFinalizedAsync("1.5");
        await AgeAsync(s.Tenant, 28);
        var visitB = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes)); // 今日の受診。処方はまだない
        var v2 = await CorrectOkAsync(s, m, rx, p, visitA, v1, "3");
        var today = await TodayAsync();

        var row = await RxRowAsync(s.Physician, p, rx);

        // どの受診の処方か：訂正した日でも今日の受診でもなく、元の受付の診療日・時刻・診療科
        var encounter = await GetEncounterAsync(s.Clerk, visitA);
        Assert.Equal(PlusDays(today, -28), (string)encounter["serviceDate"]!); // 準備の確かめ：受診は28日前
        AssertVisit(encounter, row);
        Assert.NotEqual(visitB, (string)row["encounterId"]!);
        // 訂正した日時は、確定の日時（今の版は第2版）として別にある
        Assert.Equal(v2, (string)row["versionId"]!);
        Assert.Equal(2, (int)row["versionNumber"]!);
        Assert.Equal(today, TokyoDay(row["finalizedAt"]!.GetValue<DateTimeOffset>()));
        Assert.Equal("架空 医師一", (string)row["finalizedBy"]!["displayName"]!);
        Assert.Equal(3m, Dec(row["lines"]![0]!["dose"]!["amount"]));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-302-5")]
    [Trait("Req", "REQ-302-2")]
    public async Task VD2_correcting_an_older_visits_prescription_today_does_not_move_it_above_the_previous_visit_nor_into_todays_period()
    {
        var (s, m, p, older, rxOlder, v1) = await OneFinalizedAsync("1.5");
        await AgeAsync(s.Tenant, 28);
        var previous = await CreateOkAsync(s.Clerk, CreateBody(p, s));
        var (rxPrevious, _) = await FinalizedRxAsync(s, m, p, previous, "2");
        await AgeAsync(s.Tenant, 28); // 受診は56日前と28日前
        await CorrectOkAsync(s, m, rxOlder, p, older, v1, "3");
        var olderDay = (string)(await GetEncounterAsync(s.Clerk, older))["serviceDate"]!;
        var previousDay = (string)(await GetEncounterAsync(s.Clerk, previous))["serviceDate"]!;
        Assert.Equal(PlusDays(olderDay, 28), previousDay);

        // 並び：前回（28日前）の処方が先頭のまま
        Assert.Equal([rxPrevious, rxOlder], Ids(await RxRowsAsync(s.Physician, p), "prescriptionId"));
        // 期間：受診の日で絞る。訂正した日（今日）だけに絞ると出ない
        Assert.Equal([rxOlder], Ids(await RxRowsAsync(s.Physician, p, $"?from={olderDay}&to={olderDay}"), "prescriptionId"));
        Assert.Equal([rxPrevious], Ids(await RxRowsAsync(s.Physician, p, $"?from={PlusDays(olderDay, 1)}&to={previousDay}"), "prescriptionId"));
        Assert.Empty(await RxRowsAsync(s.Physician, p, $"?from={PlusDays(previousDay, 1)}"));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task VD3_after_a_later_day_correction_the_version_list_still_shows_who_finalized_each_version_and_when_and_version_1_is_unchanged()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync("1.5");
        await AgeAsync(s.Tenant, 28);
        var before = await VersionFingerprintAsync(v1);
        var v2 = await CorrectOkAsync(s, m, rx, p, e, v1, "3", "架空の理由：量を取り違えた");
        var today = await TodayAsync();

        var json = await VersionsOkAsync(s.Physician, rx);

        Assert.Equal(before, await VersionFingerprintAsync(v1));
        Assert.Equal(e, (string)json["encounterId"]!);
        var versions = json["versions"]!.AsArray();
        Assert.Equal([v1, v2], versions.Select(v => (string)v!["versionId"]!).ToArray());
        Assert.Equal([PlusDays(today, -28), today], versions.Select(v => TokyoDay(v!["finalizedAt"]!.GetValue<DateTimeOffset>())).ToArray());
        Assert.All(versions, v => Assert.Equal("架空 医師一", (string)v!["finalizedBy"]!["displayName"]!));
        Assert.Equal([1.5m, 3m], versions.Select(v => Dec(v!["lines"]![0]!["dose"]!["amount"])).ToArray());
        Assert.Equal("架空の理由：量を取り違えた", (string)versions[1]!["correctionReason"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-302-5")]
    public async Task VD4_a_prescription_first_finalized_on_a_later_day_is_also_shown_under_its_own_visit()
    {
        // 訂正していなくても同じずれが起きる形：前の受付を開いて、後の日に処方を書いて確定する
        var (s, m, p, visitA) = await OneEncounterAsync();
        await AgeAsync(s.Tenant, 28);
        var visitB = await CreateOkAsync(s.Clerk, CreateBody(p, s));
        var (rxB, _) = await FinalizedRxAsync(s, m, p, visitB, "2");
        var (rxA, _) = await FinalizedRxAsync(s, m, p, visitA, "1");

        var rows = await RxRowsAsync(s.Physician, p);

        Assert.Equal([rxB, rxA], Ids(rows, "prescriptionId"));
        AssertVisit(await GetEncounterAsync(s.Clerk, visitB), rows[0]);
        AssertVisit(await GetEncounterAsync(s.Clerk, visitA), rows[1]);
        Assert.Equal(1, (int)rows[1]["versionNumber"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-302-5")]
    [Trait("Hazard", "HZ-139")]
    public async Task VD5_a_corrected_then_cancelled_prescription_appears_only_with_include_voided_and_under_its_own_visit()
    {
        var (s, m, p, older, rxOlder, v1) = await OneFinalizedAsync("1.5");
        await AgeAsync(s.Tenant, 28);
        var previous = await CreateOkAsync(s.Clerk, CreateBody(p, s));
        var (rxPrevious, _) = await FinalizedRxAsync(s, m, p, previous, "2");
        await AgeAsync(s.Tenant, 28);
        var v2 = await CorrectOkAsync(s, m, rxOlder, p, older, v1, "3");
        await CancelRxOkAsync(s.Physician, rxOlder, p, older, v2);

        Assert.Equal([rxPrevious], Ids(await RxRowsAsync(s.Physician, p), "prescriptionId")); // 既定では出ない（今までどおり）
        var rows = await RxRowsAsync(s.Physician, p, "?includeVoided=true");
        Assert.Equal([rxPrevious, rxOlder], Ids(rows, "prescriptionId"));
        Assert.Equal("cancelled", (string)rows[1]["status"]!);
        var encounter = await GetEncounterAsync(s.Clerk, older);
        AssertVisit(encounter, rows[1]);
        Assert.Equal(await TodayAsync(), TokyoDay(rows[1]["cancellation"]!["cancelledAt"]!.GetValue<DateTimeOffset>()));
        // 期間の絞り込みも受診の日で当たる
        var day = (string)encounter["serviceDate"]!;
        Assert.Equal([rxOlder], Ids(await RxRowsAsync(s.Physician, p, $"?includeVoided=true&from={day}&to={day}"), "prescriptionId"));
        Assert.Empty(await RxRowsAsync(s.Physician, p, $"?includeVoided=true&from={await TodayAsync()}"));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-302-5")]
    [Trait("Req", "REQ-405-1")]
    public async Task VD6_an_unfinished_or_discarded_correction_changes_neither_visit_nor_finalized_time_and_sending_the_finalization_twice_adds_one_version()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync("1.5");
        await AgeAsync(s.Tenant, 28);
        var encounter = await GetEncounterAsync(s.Clerk, e);
        var day = (string)encounter["serviceDate"]!;

        async Task AssertStillVersion1Async(bool correcting)
        {
            var row = await RxRowAsync(s.Physician, p, rx);
            AssertVisit(encounter, row);
            Assert.Equal(v1, (string)row["versionId"]!);
            Assert.Equal(day, TokyoDay(row["finalizedAt"]!.GetValue<DateTimeOffset>()));
            Assert.Equal(correcting, row["correctionInProgress"] is not null);
        }

        // 途中で止まった：訂正の下書きを保存しただけ
        var c = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3");
        await AssertStillVersion1Async(correcting: true);
        // やめた
        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(s.Physician, rx, p, e, c)).StatusCode);
        await AssertStillVersion1Async(correcting: false);

        // 同じ確定を2度送る：版は1つだけ増え、受診は変わらない
        c = await StartCorrectionOkAsync(s.Physician, rx, p, e, v1);
        var saveBody = CorrectionSaveBody(p, e, c.Revision, ReasonOk, StandardLine(m, 1, "3"));
        (saveBody["versionNumber"], saveBody["attemptNumber"]) = (c.VersionNumber, c.AttemptNumber);
        var saved = await SaveRxAsync(s.Physician, rx, saveBody);
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        var revision = (int)(await JsonOf(saved))!["revision"]!;
        var key = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await FinalizeRxAsync(s.Physician, rx, p, e, revision, key)).StatusCode);
        var first = await RxRowAsync(s.Physician, p, rx);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeRxAsync(s.Physician, rx, p, e, revision, key)).StatusCode);
        var second = await RxRowAsync(s.Physician, p, rx);
        AssertVisit(encounter, second);
        Assert.Equal(2, (int)second["versionNumber"]!);
        Assert.Equal((string)first["versionId"]!, (string)second["versionId"]!);
        Assert.Equal(first["finalizedAt"]!.GetValue<DateTimeOffset>(), second["finalizedAt"]!.GetValue<DateTimeOffset>());
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-302-1")]
    [Trait("Hazard", "HZ-113")]
    public async Task VD7_two_patients_with_the_same_kana_each_get_only_their_own_prescriptions_and_their_own_visit()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var p1 = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var p2 = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1, s));
        var (rx1, v1) = await FinalizedRxAsync(s, m, p1, e1, "1.5");
        await AgeAsync(s.Tenant, 14);
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2, s, s.Diabetes));
        var (rx2, v2) = await FinalizedRxAsync(s, m, p2, e2, "2");
        await AgeAsync(s.Tenant, 14); // P1 は28日前の内科、P1' は14日前の糖尿病内科
        await CorrectOkAsync(s, m, rx1, p1, e1, v1, "3");
        await CorrectOkAsync(s, m, rx2, p2, e2, v2, "4");

        foreach (var (patient, encounter, rx, otherRx, otherEncounter) in new[] { (p1, e1, rx1, rx2, e2), (p2, e2, rx2, rx1, e1) })
        {
            var row = Assert.Single(await RxRowsAsync(s.Physician, patient));
            Assert.Equal(rx, (string)row["prescriptionId"]!);
            Assert.Equal(patient, (string)row["patientId"]!);
            AssertVisit(await GetEncounterAsync(s.Clerk, encounter), row);
            var raw = await (await HistoryRxAsync(s.Physician, patient)).Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(otherRx, raw, StringComparison.Ordinal);
            Assert.DoesNotContain(otherEncounter, raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-302-5")]
    public async Task VD8_two_visits_on_the_same_day_are_told_apart_by_their_own_accepted_time_and_department()
    {
        var (s, m, p, morning, rxMorning, v1) = await OneFinalizedAsync("1.5");
        var second = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes));
        var (rxSecond, _) = await FinalizedRxAsync(s, m, p, second, "2");
        await AgeAsync(s.Tenant, 28);
        await CorrectOkAsync(s, m, rxMorning, p, morning, v1, "3");

        var a = await GetEncounterAsync(s.Clerk, morning);
        var b = await GetEncounterAsync(s.Clerk, second);
        Assert.Equal((string)a["serviceDate"]!, (string)b["serviceDate"]!); // 準備の確かめ：同じ日で、時刻が違う
        Assert.NotEqual(a["acceptedAt"]!.GetValue<DateTimeOffset>(), b["acceptedAt"]!.GetValue<DateTimeOffset>());
        AssertVisit(a, await RxRowAsync(s.Physician, p, rxMorning));
        AssertVisit(b, await RxRowAsync(s.Physician, p, rxSecond));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-702-2")]
    [Trait("Hazard", "HZ-011")]
    public async Task VD9_staff_who_cannot_read_prescriptions_another_clinic_and_a_missing_access_reason_get_neither_the_prescription_nor_its_visit()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync("1.5");
        await AgeAsync(s.Tenant, 28);
        await CorrectOkAsync(s, m, rx, p, e, v1, "3");
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-24", "架空 看護師", Role.Nurse);

        void AssertNothing(string raw)
        {
            Assert.DoesNotContain(rx, raw, StringComparison.Ordinal);
            Assert.DoesNotContain(e, raw, StringComparison.Ordinal); // 受付の ID も出ない（この受付には処方しかない）
        }

        // 看護師：一覧は読めるが、処方は種類の名前だけ
        var asNurse = await HistoryRxAsync(nurse, p);
        var nurseRaw = await asNurse.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, asNurse.StatusCode);
        AssertNothing(nurseRaw);
        Assert.Contains("prescription", JsonNode.Parse(nurseRaw)!["omittedItemTypes"]!.AsArray().Select(x => (string)x!));
        // 医事職員：403
        var asClerk = await HistoryRxAsync(s.Clerk, p);
        Assert.Equal(HttpStatusCode.Forbidden, asClerk.StatusCode);
        AssertNothing(await asClerk.Content.ReadAsStringAsync(Ct));
        // 別の医療機関：存在しない患者と同じ 404
        var s2 = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var other = await HistoryRxAsync(s2.Physician, p);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(await (await HistoryRxAsync(s2.Physician, Guid.NewGuid().ToString())).Content.ReadAsStringAsync(Ct), await other.Content.ReadAsStringAsync(Ct));
        // 今日の受付がない患者で、理由が要る設定：理由なしは 403 で何も返らない。期間の誤りは 400
        await EnableAccessReasonRequiredAsync(s.Tenant);
        var noReason = await HistoryRxAsync(s.Physician, p);
        Assert.Equal(HttpStatusCode.Forbidden, noReason.StatusCode);
        Assert.Equal(ProblemOf("access-reason-required"), await ProblemTypeAsync(noReason));
        AssertNothing(await noReason.Content.ReadAsStringAsync(Ct));
        var badPeriod = await HistoryRxAsync(s.Physician, p, "?accessReason=result_followup&from=2026-12-02&to=2026-12-01");
        Assert.Equal(HttpStatusCode.BadRequest, badPeriod.StatusCode);
        AssertNothing(await badPeriod.Content.ReadAsStringAsync(Ct));
    }
}
