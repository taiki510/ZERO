using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.Orders.Issue1397Support;
using Pre = Zero.Api.Tests.Records.Issue1244Support;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 過去の記録の一覧のほかの種類に同じずれがないこと（#1397 の受入条件4、リスクA）。検査の指示。前提は <see cref="Issue1397Support"/>（V3）。
/// 検査の指示には訂正の版がない（lab-orders-and-nutrition-requests.md 3.5）ので、同じずれは「前の受付の指示を、後の日に確定した」ときに起きる。
/// </summary>
[Trait("Issue", "1397")]
public sealed class Issue1397LabOrderVisitDateAcceptanceTests : Issue532LabTestBase
{
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-302-1")]
    [Trait("Req", "REQ-302-2")]
    public async Task OK1_a_lab_order_finalized_today_for_an_older_visit_is_listed_and_filtered_by_its_visit_day()
    {
        var c = await TwoLabPatientsAsync();
        await AgeAsync(Root.Database.AdminConnectionString, c.S.Tenant, 28, Ct);
        var previous = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S));
        var (labPrevious, _) = await FinalizedLabAsync(c.S, c.M, c.P1, previous);
        await AgeAsync(Root.Database.AdminConnectionString, c.S.Tenant, 28, Ct);
        var (labOlder, v) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1); // 56日前の受付の指示を、今日確定した
        var olderDay = await ServiceDateOfAsync(c.S.Clerk, c.E1);
        var previousDay = await ServiceDateOfAsync(c.S.Clerk, previous);

        var rows = Rows(await HistoryAsync(c.S.Physician, c.P1, Ct), "lab-order");

        Assert.Equal([labPrevious, labOlder], Ids(rows, "labOrderId"));
        Assert.Equal([previousDay, olderDay], rows.Select(VisitDayOf).ToArray());
        Assert.Equal(c.E1, (string)rows[1]["encounterId"]!);
        Assert.Equal(PlusDays(olderDay, 56), TokyoDay(rows[1]["finalizedAt"]!.GetValue<DateTimeOffset>())); // 確定の日時は今日のまま
        Assert.Equal([labOlder], Ids(Rows(await HistoryAsync(c.S.Physician, c.P1, Ct, $"?from={olderDay}&to={olderDay}"), "lab-order"), "labOrderId"));
        Assert.Empty(Rows(await HistoryAsync(c.S.Physician, c.P1, Ct, $"?from={PlusDays(previousDay, 1)}"), "lab-order"));
        Assert.Empty(Rows(await HistoryAsync(c.S.Physician, c.P2, Ct), "lab-order")); // 同じ読みの別の患者には出ない

        // 取消した指示も、「取消を表示」のとき同じ場所に出る
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, labOlder, c.P1, c.E1, v)).StatusCode);
        rows = Rows(await HistoryAsync(c.S.Physician, c.P1, Ct, "?includeVoided=true"), "lab-order");
        Assert.Equal([labPrevious, labOlder], Ids(rows, "labOrderId"));
        Assert.Equal("cancelled", (string)rows[1]["status"]!);
        Assert.Equal(olderDay, VisitDayOf(rows[1]));
    }
}

/// <summary>
/// 過去の記録の一覧のほかの種類（#1397 の受入条件4、リスクA）。栄養指導の依頼（訂正の版はない。検査の指示と同じずれ）と、訂正できる3つの種類（医師の SOAP・栄養指導の記録・予診）。
/// 訂正できる3つは、診療の日時（測った日時）が受付の診療日の中に決まっているので、今もずれない。直した後もずれないことを見る（Pending を付けない）。
/// 検査結果の行は採取日で出す決まりで（lab-results-review.md 6.8）、受付のものではないので対象にしない。
/// </summary>
[Trait("Issue", "1397")]
public sealed class Issue1397NutritionAndRecordsVisitDateAcceptanceTests : Issue538NutritionRecordTestBase
{
    private Task AgeAsync(TestTenant tenant, int days) => Issue1397Support.AgeAsync(Root.Database.AdminConnectionString, tenant, days, Ct);

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-302-1")]
    [Trait("Req", "REQ-302-2")]
    public async Task OK2_a_nutrition_request_finalized_today_for_an_older_visit_is_listed_and_filtered_by_its_visit_day()
    {
        var c = await TwoNutritionPatientsAsync();
        await AgeAsync(c.S.Tenant, 28);
        var previous = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S));
        var (nrPrevious, _) = await FinalizedNrAsync(c.S.Physician, c.P1, previous);
        await AgeAsync(c.S.Tenant, 28);
        var (nrOlder, _) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1); // 56日前の受付の依頼を、今日確定した
        var olderDay = (string)(await GetEncounterAsync(c.S.Clerk, c.E1))["serviceDate"]!;
        var previousDay = (string)(await GetEncounterAsync(c.S.Clerk, previous))["serviceDate"]!;

        var rows = Rows(await HistoryAsync(c.S.Physician, c.P1, Ct), "nutrition-request");

        Assert.Equal([nrPrevious, nrOlder], Ids(rows, "nutritionRequestId"));
        Assert.Equal([previousDay, olderDay], rows.Select(VisitDayOf).ToArray());
        Assert.Equal(PlusDays(olderDay, 56), TokyoDay(rows[1]["finalizedAt"]!.GetValue<DateTimeOffset>()));
        Assert.Equal([nrOlder], Ids(Rows(await HistoryAsync(c.S.Physician, c.P1, Ct, $"?from={olderDay}&to={olderDay}"), "nutrition-request"), "nutritionRequestId"));
        Assert.Empty(Rows(await HistoryAsync(c.S.Physician, c.P1, Ct, $"?from={PlusDays(previousDay, 1)}"), "nutrition-request"));
        Assert.Empty(Rows(await HistoryAsync(c.S.Physician, c.P2, Ct), "nutrition-request"));
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Req", "REQ-405-1")]
    public async Task OK3_a_physician_record_and_a_nutrition_record_corrected_28_days_later_stay_on_their_visit_day_and_keep_the_correction_time_apart()
    {
        var c = await NgSetUpAsync();
        var (soap, soapV1) = await FinalizedSoapAsync(c.S.Physician, c.P1, c.E1);
        var (ng, ngV1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null);
        await AgeAsync(c.S.Tenant, 28);
        var previous = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S));
        var (soapPrevious, _) = await FinalizedSoapAsync(c.S.Physician, c.P1, previous);
        var accepted = await EncounterAcceptedAtAsync(c.E1);
        var day = (string)(await GetEncounterAsync(c.S.Clerk, c.E1))["serviceDate"]!;

        // 28日後に両方を訂正する
        var soapV2 = await CorrectSoapAsync(c.S.Physician, soap, c.P1, c.E1, soapV1, accepted);
        var ngV2 = await CorrectNgOkAsync(c.Dietitian, ng, c.P1, c.E1, ngV1);

        var history = await HistoryAsync(c.S.Physician, c.P1, Ct);
        Assert.Equal(soapPrevious, (string)history["records"]![0]!["recordId"]!); // 訂正しても、前回の記録より上に来ない
        foreach (var (id, version) in new[] { (soap, soapV2), (ng, ngV2) })
        {
            var row = HistoryRow(history, id)!;
            Assert.Equal((version, 2), ((string)row["versionId"]!, (int)row["versionNumber"]!));
            Assert.Equal(c.E1, (string)row["encounterId"]!);
            Assert.Equal(day, TokyoDay(row["clinicalAt"]!.GetValue<DateTimeOffset>()));
            Assert.Equal(PlusDays(day, 28), TokyoDay(row["finalizedAt"]!.GetValue<DateTimeOffset>()));
        }

        var byDay = (await HistoryAsync(c.S.Physician, c.P1, Ct, $"?from={day}&to={day}"))["records"]!.AsArray();
        Assert.Equal(new[] { soap, ng }.Order(), byDay.Select(r => (string)r!["recordId"]!).Order());
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    public async Task OK4_a_preinterview_corrected_28_days_later_stays_on_its_visit_day()
    {
        var c = await TwoNutritionPatientsAsync();
        var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 70);
        var (nurse, _) = await StaffOfAsync(c.S.Tenant, Role.Nurse, 71);
        var weight = (await Pre.AddStandardAsync(admin))["body_weight"];
        var taken = await Pre.RecordAsync(nurse, new Pre.Visit(c.P1, c.E1, await EncounterAcceptedAtAsync(c.E1)), (weight, "kg", "70.0"));
        await AgeAsync(c.S.Tenant, 28);
        var previous = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S));
        var later = await Pre.RecordAsync(nurse, new Pre.Visit(c.P1, previous, await EncounterAcceptedAtAsync(previous)), (weight, "kg", "69.0"));
        await Pre.CorrectAsync(nurse, taken with { Visit = taken.Visit with { At = await EncounterAcceptedAtAsync(c.E1) } }, (weight, "kg", "71.0"));

        var rows = Rows(await HistoryAsync(c.S.Physician, c.P1, Ct), "preinterview");

        Assert.Equal([later.Id, taken.Id], Ids(rows, "preinterviewId"));
        Assert.Equal((string)(await GetEncounterAsync(c.S.Clerk, c.E1))["serviceDate"]!, TokyoDay(rows[1]["clinicalAt"]!.GetValue<DateTimeOffset>()));
        Assert.Equal(2, (int)rows[1]["versionNumber"]!);
    }

    private static async Task<(string RecordId, string VersionId)> FinalizedSoapAsync(Browser physician, string patientId, string encounterId)
    {
        var (recordId, revision) = await CreateDraftOkAsync(physician, encounterId, patientId);
        revision = await SaveOkAsync(physician, recordId, patientId, encounterId, revision, "架空の訴え");
        var response = await FinalizeAsync(physician, recordId, patientId, encounterId, revision);
        return (recordId, (string)(await OkJsonAsync(response))["versionId"]!);
    }

    private static async Task<string> CorrectSoapAsync(Browser physician, string recordId, string patientId, string encounterId, string baseVersionId, DateTimeOffset clinicalAt)
    {
        var started = await OkJsonAsync(await physician.PostAsync($"{Rec}/{recordId}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["baseVersionId"] = baseVersionId,
        }), HttpStatusCode.Created);
        var body = SaveBody(patientId, encounterId, (int)started["revision"]!, "訂正した訴え", clinicalAt: clinicalAt, versionNumber: 2);
        body["correctionReason"] = "架空の理由：書き誤り";
        var revision = (int)(await OkJsonAsync(await SaveAsync(physician, recordId, body)))["revision"]!;
        return (string)(await OkJsonAsync(await FinalizeAsync(physician, recordId, patientId, encounterId, revision, versionNumber: 2)))["versionId"]!;
    }
}
