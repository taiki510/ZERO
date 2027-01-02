using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1636 の A：レセコンの受付の一覧・結び付け・受付の作成と、会計の結果の照会でも性別を照らす（orca-adapter.md 4.1。OR-29。重要な条件。HZ-108）。
/// 一覧の相手の側の性別は、部品の包みで付ける（<see cref="Issue1636Base.VisitListSex"/>）。「読めない値は null」は部品の中の読み方なので、ここでは確かめない（ORCA の部品の試験）。
/// </summary>
public sealed class Issue1636SexComparisonTests : Issue1636Base
{
    private async Task<(Setup S, Person429 P, DateOnly Today, string VisitRef)> ReceiptVisitAsync(string zeroSex = "male")
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var p = await PatientAsync(s, 1, NewNumber());
        if (zeroSex != "male")
            Assert.True((await CorrectAsync(s.Clerk, p.PatientId, await OpenAsync(s.Clerk, p.PatientId), sex: zeroSex, reason: "架空の理由：本人の申し出")).IsSuccessStatusCode);
        var today = await DbTodayAsync();
        var number = Assert.Single(await LinksOfAsync(p.PatientId)).Number;
        return (s, p, today, ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate));
    }

    [Theory]
    [InlineData("male", "male", "match")]
    [InlineData("male", "female", "mismatch")]
    [InlineData("female", "male", "mismatch")]
    [InlineData("male", null, "match")]
    [InlineData("other", "male", "match")]
    [InlineData("unknown", "female", "match")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-108")]
    public async Task OR29_the_receipt_visit_list_shows_the_receipt_sex_and_a_sex_that_differs_is_a_mismatch(string zeroSex, string? receiptSex, string expected)
    {
        var (s, _, today, visitRef) = await ReceiptVisitAsync(zeroSex);
        VisitListSex = receiptSex;
        var row = ItemOf(await ReceiptItemsOkAsync(s.Clerk, today), visitRef);
        var identity = Assert.IsType<JsonObject>(row["receiptIdentity"]);
        Assert.True(identity.ContainsKey("sex"), "receiptIdentity に sex がない（読めないときも null で出す）");
        Assert.Equal(receiptSex, (string?)identity["sex"]);
        Assert.Equal(expected, (string?)row["identityMatch"]);
    }

    [Theory]
    [InlineData("link")]
    [InlineData("create")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-108")]
    public async Task OR29_a_receipt_visit_whose_sex_alone_differs_cannot_be_linked_or_turned_into_an_encounter(string op)
    {
        var (s, p, today, visitRef) = await ReceiptVisitAsync();
        var encounter = op == "link" ? await EncounterAsync(s, p.PatientId) : null;
        Task<HttpResponseMessage> Do() => op == "link"
            ? LinkVisitAsync(s.Clerk, encounter!, p.PatientId, today, visitRef)
            : CreateFromReceiptAsync(s.Clerk, CreateFromBody(s, p.PatientId, today, visitRef));

        VisitListSex = "female";
        var before = await WrittenAsync(s.Tenant);
        await AssertStatusAsync(await Do(), HttpStatusCode.Conflict, "receipt-patient-identity-mismatch");
        Assert.Equal(before, await WrittenAsync(s.Tenant));
        Assert.Single(await MismatchAuditsAsync(s, p.PatientId));

        VisitListSex = "male";
        Assert.True((await Do()).IsSuccessStatusCode);
    }

    [Theory]
    [InlineData("link")]
    [InlineData("create")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-108")]
    public async Task OR29_regression_without_a_sex_on_one_side_the_link_and_the_creation_work_as_today(string op)
    {
        var (s, p, today, visitRef) = await ReceiptVisitAsync("other");
        var response = op == "link"
            ? await LinkVisitAsync(s.Clerk, await EncounterAsync(s, p.PatientId), p.PatientId, today, visitRef)
            : await CreateFromReceiptAsync(s.Clerk, CreateFromBody(s, p.PatientId, today, visitRef));
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    [Theory]
    [InlineData("female", "patient_mismatch")]
    [InlineData("male", "found")]
    [InlineData(null, "found")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-510-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR29_the_settlement_inquiry_reads_a_different_sex_as_another_patient_and_cannot_be_settled(string? receiptSex, string expected)
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        Listed(c.Number, c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice())], sex: receiptSex);

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal(expected, SettleState(settlement));
        if (expected == "found") return;
        Assert.Equal("identity_differs", await LatestCauseAsync(c.EncounterId));
        Assert.Empty(InvoicesOf(settlement)); // 別の患者の伝票を見せない
        Assert.NotEqual(HttpStatusCode.OK, (await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(settlement))).StatusCode);
        Assert.Equal(0L, await ConfirmationsAsync(s.Tenant));
    }
}
