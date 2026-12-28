using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.Orders.Issue1397Support;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// ［前回の処方を写す］の一覧の並びと日付も、受診の日で決まること（#1397 の PM のコメントで足した受入条件、リスクA。REQ-403・REQ-302）。
/// 訂正を確定した日時で並ぶと、前回より前の処方が1行目に来て、古い薬・量を写しうる。前提と名前は <see cref="Issue1397Support"/>（V2）。
/// </summary>
[Trait("Issue", "1397")]
public sealed class Issue1397CopySourceVisitDateAcceptanceTests : Issue540Base
{
    private Task AgeAsync(TestTenant tenant, int days) => Issue1397Support.AgeAsync(Root.Database.AdminConnectionString, tenant, days, Ct);

    private static async Task<JsonNode[]> ItemsAsync(Browser browser, string encounterId, string query = "")
    {
        var response = await browser.GetAsync($"{Enc}/{encounterId}/prescription-sources");
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"写す元の一覧が {(int)response.StatusCode}: {body}");
        return (await FixAsync(browser, SourceItems(JsonNode.Parse(body)!), Ct)).Select(i => i.Row).Take(query.Contains("limit=1", StringComparison.Ordinal) ? 1 : 20).ToArray();
    }

    /// <summary>56日前（older）と28日前（previous）の受診の処方と、今日の受付（today）。older の処方は、今日になって訂正した。</summary>
    private sealed record Ctx(Setup S, MasterIds M, string P, string Older, string RxOlder, string OlderV2, string Previous, string RxPrevious, string Today);

    private async Task<Ctx> OlderCorrectedTodayAsync()
    {
        var (s, m, p, older, rxOlder, v1) = await OneFinalizedAsync("1.5");
        await AgeAsync(s.Tenant, 28);
        var previous = await CreateOkAsync(s.Clerk, CreateBody(p, s));
        var (rxPrevious, _) = await FinalizedRxAsync(s, m, p, previous, "2");
        await AgeAsync(s.Tenant, 28);
        var today = await CreateOkAsync(s.Clerk, CreateBody(p, s));
        var v2 = await CorrectOkAsync(s, m, rxOlder, p, older, v1, "3");
        return new Ctx(s, m, p, older, rxOlder, v2, previous, rxPrevious, today);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-403-1")]
    public async Task CS1_the_previous_visits_prescription_stays_first_after_an_older_one_is_corrected_today_and_each_row_shows_its_visit_day()
    {
        var c = await OlderCorrectedTodayAsync();

        var items = await ItemsAsync(c.S.Physician, c.Today);

        Assert.Equal([c.RxPrevious, c.RxOlder], Ids(items, "prescriptionId"));
        Assert.Equal((string)(await GetEncounterAsync(c.S.Clerk, c.Previous))["serviceDate"]!, (string?)items[0]["serviceDate"]);
        Assert.Equal((string)(await GetEncounterAsync(c.S.Clerk, c.Older))["serviceDate"]!, (string?)items[1]["serviceDate"]);
        // 訂正した日時は確定の日時のまま。写す元は今の版（第2版）
        Assert.Equal(c.OlderV2, (string)items[1]["versionId"]!);
        Assert.Equal((string)(await GetEncounterAsync(c.S.Clerk, c.Today))["serviceDate"]!, TokyoDay(items[1]["finalizedAt"]!.GetValue<DateTimeOffset>()));
        Assert.Equal(3m, Dec(items[1]["lines"]![0]!["dose"]!["amount"]));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-403-1")]
    public async Task CS2_when_the_list_is_cut_by_limit_the_previous_visits_prescription_is_kept_not_the_one_corrected_last()
    {
        // 並べ替えだけを後から当てて、切るのを確定の日時のままにすると、前回の処方が黙って落ちる
        var c = await OlderCorrectedTodayAsync();

        Assert.Equal([c.RxPrevious], Ids(await ItemsAsync(c.S.Physician, c.Today, "?limit=1"), "prescriptionId"));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-403-1")]
    [Trait("Hazard", "HZ-141")]
    public async Task CS3_a_correction_in_progress_does_not_move_the_row_and_cancelling_removes_only_that_row()
    {
        var c = await OlderCorrectedTodayAsync();
        await StartCorrectionOkAsync(c.S.Physician, c.RxOlder, c.P, c.Older, c.OlderV2); // 訂正の途中

        var items = await ItemsAsync(c.S.Physician, c.Today);
        Assert.Equal([c.RxPrevious, c.RxOlder], Ids(items, "prescriptionId"));
        Assert.NotNull(items[1]["correctionInProgress"]);

        var (rxToday, vToday) = await FinalizedRxAsync(c.S, c.M, c.P, c.Today, "4");
        Assert.Equal([rxToday, c.RxPrevious, c.RxOlder], Ids(await ItemsAsync(c.S.Physician, c.Today), "prescriptionId"));
        await CancelRxOkAsync(c.S.Physician, rxToday, c.P, c.Today, vToday);
        Assert.Equal([c.RxPrevious, c.RxOlder], Ids(await ItemsAsync(c.S.Physician, c.Today), "prescriptionId"));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-403-4")]
    [Trait("Hazard", "HZ-113")]
    public async Task CS4_two_patients_with_the_same_kana_each_get_only_their_own_sources_with_their_own_visit_day()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var p1 = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var p2 = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1, s));
        var (rx1, v1) = await FinalizedRxAsync(s, m, p1, e1, "1.5");
        await AgeAsync(s.Tenant, 14);
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2, s));
        var (rx2, _) = await FinalizedRxAsync(s, m, p2, e2, "2");
        await AgeAsync(s.Tenant, 14);
        await CorrectOkAsync(s, m, rx1, p1, e1, v1, "3");

        foreach (var (patient, encounter, rx, otherRx) in new[] { (p1, e1, rx1, rx2), (p2, e2, rx2, rx1) })
        {
            var today = await CreateOkAsync(s.Clerk, CreateBody(patient, s));
            var item = Assert.Single(await ItemsAsync(s.Physician, today));
            Assert.Equal(rx, (string)item["prescriptionId"]!);
            Assert.Equal((string)(await GetEncounterAsync(s.Clerk, encounter))["serviceDate"]!, (string?)item["serviceDate"]);
            Assert.DoesNotContain(otherRx, await (await SourcesAsync(s.Physician, today)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-011")]
    public async Task CS5_staff_without_the_order_permission_get_403_another_clinic_gets_404_and_a_bad_limit_is_400_without_any_source()
    {
        var c = await OlderCorrectedTodayAsync();
        var (nurse, _) = await LoginStaffAsync(c.S.Tenant, "test-user-24", "架空 看護師", Role.Nurse);
        var s2 = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        foreach (var (browser, query, expected) in new[]
                 {
                     (nurse, "", HttpStatusCode.Forbidden), (c.S.Clerk, "", HttpStatusCode.Forbidden), (s2.Physician, "", HttpStatusCode.NotFound),
                     (c.S.Physician, "?limit=0", HttpStatusCode.BadRequest), (c.S.Physician, "?limit=21", HttpStatusCode.BadRequest),
                 })
        {
            var response = await browser.GetAsync($"{Enc}/{c.Today}/prescription-sources{query}");
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.Equal(expected, response.StatusCode);
            Assert.DoesNotContain(c.RxOlder, raw, StringComparison.Ordinal);
            Assert.DoesNotContain(c.RxPrevious, raw, StringComparison.Ordinal);
        }
    }
}
