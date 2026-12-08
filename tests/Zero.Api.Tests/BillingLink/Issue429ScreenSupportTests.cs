using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #429（BL-3）の画面が要る応答の項目（docs/specs/billing-link-m3-ui.md 10節の1・2・5・6）。実装の PR で足した。
/// 一覧の行の結び付けの候補（zeroEncounters）、受付一覧の会計連携の形（mode・linked）、画面B の結び付けの中身（visitLink）、設定の今の値。
/// </summary>
public sealed class Issue429ScreenSupportTests : Issue429Base
{
    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task UI10_1_the_list_row_carries_the_same_day_zero_encounters_of_the_shown_patient_with_link_and_department_marks()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var e = await EncounterAsync(s, p.PatientId);
        var visitRef = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate);

        var item = ItemOf(await ReceiptItemsOkAsync(s.Clerk, today), visitRef);
        var encounters = item["zeroEncounters"]!.AsArray();
        var only = Assert.Single(encounters);
        Assert.Equal(e, (string?)only!["encounterId"]);
        Assert.False((bool?)only["linked"]);
        Assert.False((bool?)only["submitted"]);
        Assert.True((bool?)only["sameDepartment"]);
        Assert.Equal("accepted", (string?)only["status"]);
        Assert.NotNull((string?)item["receiptDepartment"]?["name"]);

        // 結び付けた後は、同じ受付が linked で出る（候補から外れる）
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, p.PatientId, today, visitRef), HttpStatusCode.OK);
        item = ItemOf(await ReceiptItemsOkAsync(s.Clerk, today), visitRef);
        Assert.True((bool?)item["zeroEncounters"]![0]!["linked"]);
        Assert.Equal(e, (string?)item["linkedEncounterId"]);

        // 受付一覧と画面B：結び付けの形で、結び付けがある
        var row = await EncounterRowAsync(s, e);
        Assert.Equal("receipt_visit_link", (string?)row["billing"]!["mode"]);
        Assert.True((bool?)row["billing"]!["linked"]);
        var ledger = await AssertStatusAsync(await s.Clerk.GetAsync($"/api/encounters/{e}/billing-submissions"), HttpStatusCode.OK);
        Assert.Equal("receipt_visit_link", (string?)ledger!["mode"]);
        Assert.Equal(visitRef, (string?)ledger["visitLink"]?["externalVisitRef"]);
        Assert.Equal("receipt_system", (string?)ledger["visitLink"]?["owner"]);
    }

    [Fact]
    [Trait("Req", "REQ-502-4")]
    public async Task UI10_2_an_encounter_without_a_submission_or_link_follows_the_current_setting_and_the_setting_is_readable()
    {
        var s = await SetUpReceptionAsync();
        var p = await PatientAsync(s, 1, NewNumber());
        var e = await EncounterAsync(s, p.PatientId);

        var settings = await AssertStatusAsync(await s.Clerk.GetAsync("/api/billing/settings"), HttpStatusCode.OK);
        Assert.Equal("zero", (string?)settings!["receiptVisitOwner"]);
        var row = await EncounterRowAsync(s, e);
        Assert.Equal("submission", (string?)row["billing"]!["mode"]);
        Assert.False((bool?)row["billing"]!["linked"]);

        await SetOwnerAsync(s, ReceiptSystemOwner);
        settings = await AssertStatusAsync(await s.Clerk.GetAsync("/api/billing/settings"), HttpStatusCode.OK);
        Assert.Equal("receipt_system", (string?)settings!["receiptVisitOwner"]);
        Assert.True((long?)settings["receiptVisitOwnerRevision"] >= 1);
        row = await EncounterRowAsync(s, e);
        Assert.Equal("receipt_visit_link", (string?)row["billing"]!["mode"]);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI10_6_the_setting_is_readable_by_the_administrator_for_the_settings_screen_and_not_by_a_nutritionist()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminOfAsync(s);
        var settings = await AssertStatusAsync(await admin.GetAsync("/api/billing/settings"), HttpStatusCode.OK);
        Assert.Equal("zero", (string?)settings!["receiptVisitOwner"]);
        var nutritionist = await LoginAsync(s.Tenant, "test-user-30", "架空 栄養", Zero.Api.Tests.Authorization.Role.Dietitian);
        Assert.Equal(HttpStatusCode.Forbidden, (await nutritionist.GetAsync("/api/billing/settings")).StatusCode);
    }

    private static async Task<JsonNode> EncounterRowAsync(Setup s, string encounterId)
    {
        var list = await AssertStatusAsync(await s.Clerk.GetAsync("/api/encounters"), HttpStatusCode.OK);
        return list!["items"]!.AsArray().Single(i => (string?)i!["encounterId"] == encounterId)!;
    }
}
