using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 前回の処方の一覧を過去の記録の時系列に足す（#448、リスクB。REQ-302 の5）。口は GET /api/record-history/{patientId} の otherItems。
/// 設計は docs/specs/record-history.md 3節、docs/specs/prescriptions.md 4.2。
/// </summary>
public sealed class Issue448PrescriptionTimelineTests : OrdersTestBase
{
    private static Task<HttpResponseMessage> HistoryAsync(Browser browser, string patientId, string query = "") =>
        browser.GetAsync($"/api/record-history/{patientId}{query}");

    private static async Task<JsonNode> HistoryOkAsync(Browser browser, string patientId, string query = "")
    {
        var response = await HistoryAsync(browser, patientId, query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    [Fact]
    [Trait("Req", "REQ-302-5")]
    [Trait("Hazard", "HZ-113")]
    public async Task REQ302_5_timeline_has_only_this_patients_current_finalized_prescriptions_across_encounters_newest_first()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (older, olderVersion) = await FinalizedRxAsync(s, m, p1, e1, "1.5");
        var (other, _) = await FinalizedRxAsync(s, m, p2, e2, "2");
        var e3 = await CreateOkAsync(s.Clerk, CreateBody(p1, s, s.Diabetes));
        var (newer, newerVersion) = await FinalizedRxAsync(s, m, p1, e3, "1");
        // 下書き（確定していない）は出さない
        var (draft, _) = await CreateRxOkAsync(s.Physician, e1, p1);

        var h = await HistoryOkAsync(s.Physician, p1);
        var items = h["otherItems"]!.AsArray();
        Assert.DoesNotContain(draft, items.Select(r => (string)r!["prescriptionId"]!));
        Assert.Equal([newer, older], items.Select(r => (string)r!["prescriptionId"]!).ToArray());
        Assert.Equal([newerVersion, olderVersion], items.Select(r => (string)r!["versionId"]!).ToArray());
        Assert.All(items, r =>
        {
            Assert.Equal(p1, (string)r!["patientId"]!);
            Assert.Equal("prescription", (string)r["recordType"]!);
            Assert.Equal("finalized", (string)r["status"]!);
            Assert.Equal(1, (int)r["versionNumber"]!);
            Assert.NotEmpty(r["lines"]!.AsArray());
        });
        Assert.NotEqual((string)items[0]!["encounterId"]!, (string)items[1]!["encounterId"]!);
        Assert.DoesNotContain(other, await (await HistoryAsync(s.Physician, p1)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal([other], (await HistoryOkAsync(s.Physician, p2))["otherItems"]!.AsArray().Select(r => (string)r!["prescriptionId"]!).ToArray());
    }

    [Fact]
    [Trait("Req", "REQ-302-5")]
    public async Task REQ302_5_filters_by_record_type_and_profession_and_period_apply_to_prescriptions()
    {
        var (s, m, p1, e1, _, _) = await TwoPatientsAsync();
        await FinalizedRxAsync(s, m, p1, e1);

        Assert.Single((await HistoryOkAsync(s.Physician, p1, "?recordType=prescription"))["otherItems"]!.AsArray());
        Assert.Empty((await HistoryOkAsync(s.Physician, p1, "?recordType=physician_soap"))["otherItems"]!.AsArray());
        Assert.Empty((await HistoryOkAsync(s.Physician, p1, "?profession=nurse"))["otherItems"]!.AsArray());
        Assert.Single((await HistoryOkAsync(s.Physician, p1, "?profession=physician"))["otherItems"]!.AsArray());
        Assert.Empty((await HistoryOkAsync(s.Physician, p1, "?from=2000-01-01&to=2000-01-31"))["otherItems"]!.AsArray());
        Assert.Single((await HistoryOkAsync(s.Physician, p1, "?from=2000-01-01"))["otherItems"]!.AsArray());
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task REQ701_timeline_does_not_widen_prescription_read_nurse_gets_no_prescriptions_and_is_told_they_are_omitted()
    {
        var (s, m, p1, e1, _, _) = await TwoPatientsAsync();
        var (rx, _) = await FinalizedRxAsync(s, m, p1, e1);
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-24", "架空 看護師", Role.Nurse);

        var response = await HistoryAsync(nurse, p1);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(JsonNode.Parse(text)!["otherItems"]!.AsArray());
        Assert.DoesNotContain(rx, text, StringComparison.Ordinal);
        // 「ない」ではなく「見せていない」と伝えるため、除いた種類の名前だけを返す（中身・件数は返さない）
        Assert.Equal(["prescription"], JsonNode.Parse(text)!["omittedItemTypes"]!.AsArray().Select(x => (string)x!).ToArray());

        var filtered = await (await HistoryAsync(nurse, p1, "?recordType=prescription")).Content.ReadAsStringAsync(Ct);
        Assert.Equal(["prescription"], JsonNode.Parse(filtered)!["omittedItemTypes"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.DoesNotContain(rx, filtered, StringComparison.Ordinal);
        // 絞り込みに合わない種類は除いたことにしない
        Assert.Empty(JsonNode.Parse(await (await HistoryAsync(nurse, p1, "?recordType=physician_soap")).Content.ReadAsStringAsync(Ct))!["omittedItemTypes"]!.AsArray());
        // 処方を読める医師には出ない
        Assert.Empty((await HistoryOkAsync(s.Physician, p1))["omittedItemTypes"]!.AsArray());
    }
}
