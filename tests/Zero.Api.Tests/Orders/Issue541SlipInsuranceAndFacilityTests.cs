using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方箋に載せる保険・医療機関の情報・署名の設定の受入試験（#541、リスクA。prescription-slips.md 3.9〜3.11・6.3〜6.5、12.1 の PS-23〜PS-29）。実装より先に qa が書いた。
/// PS-27・PS-29 のうち医療機関の情報の API・DB・公開の読み・行単位のセキュリティは #910 の試験（Issue910FacilityProfile*）が確かめている。ここでは発行に関わる残りだけを見る。
/// 409 insurance-patient-mismatch（3.9。受付の患者と違う患者の保険の版が選ばれている）は、Reception の DB の外部キーで普通は起きないので、管理用の接続で作って確かめる。
/// </summary>
public sealed class Issue541SlipInsuranceAndFacilityTests : Issue541SlipTestBase
{
    private const string SignatureSetting = "orders.prescription_slip.signature_mode";

    private async Task AssertBlockedAsync(World w, RxOf r, string code, string state)
    {
        var rows = await SlipRowsAsync(w.Tenant);
        AssertOnly(await NotPrintableAsync(await IssueAsync(w.Clerk, r)), code, null);
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        var list = await SlipsOfOkAsync(w.Clerk, r.At.E);
        Assert.Equal(state, InsuranceState(list));
        Assert.Contains((code, null), BlockersOf(RxEntry(list, r.Rx)));
    }

    private async Task<(string? Main, string? Public1, string? Public2)> InsuranceColumnsAsync(string slip) =>
        (await SlipColumnAsync(slip, "main_insurance_version_id"), await SlipColumnAsync(slip, "public_expense1_version_id"), await SlipColumnAsync(slip, "public_expense2_version_id"));

    // ======================= PS-23・PS-25 =======================

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-564")]
    public async Task PS23_without_an_insurance_selection_nothing_is_printed_and_choosing_no_insurance_prints_an_empty_insurance()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, selectNoInsurance: false);
        var r = await FinalizedAsync(w, at);
        await AssertBlockedAsync(w, r, "insurance-not-selected", "not-selected");

        await SelectAsync(w, at, null, [], null);
        Assert.Equal("no-insurance", InsuranceState(await SlipsOfOkAsync(w.Clerk, at.E)));
        var issued = await IssueOkAsync(w, r);
        Assert.Null(issued.Document["insurance"]);
        Assert.Null(issued.Document["patient"]!["relationship"]);
        Assert.Equal((null, null, null), await InsuranceColumnsAsync(issued.Id));
        Assert.Equal("1", await SlipColumnAsync(issued.Id, "insurance_selection_sequence"));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-564")]
    public async Task PS23_PS25_a_main_only_a_public_only_and_a_combined_selection_are_kept_apart_in_the_document_and_in_the_row()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, selectNoInsurance: false);
        var main = await RecordInsAsync(w, at, MedicalBody());
        var public1 = await RecordInsAsync(w, at, PublicBody(4));
        var public2 = await RecordInsAsync(w, at, PublicBody(5));

        var selection = await SelectAsync(w, at, main.VersionId, [], null);
        var mainOnly = await IssueOkAsync(w, await FinalizedAsync(w, at));
        var m = mainOnly.Document["insurance"]!["main"]!;
        Assert.Equal(("06000003", "1234", "00"), ((string)m["insurerNumber"]!, (string)m["number"]!, (string)m["branch"]!)); // 先頭の0を落とさない
        Assert.Equal("insured", (string)mainOnly.Document["patient"]!["relationship"]!);
        Assert.Empty(mainOnly.Document["insurance"]!["publicExpenses"]!.AsArray());
        Assert.Equal((main.VersionId, null, null), await InsuranceColumnsAsync(mainOnly.Id));

        selection = await SelectAsync(w, at, null, [public1.VersionId], selection);
        var publicOnly = await IssueOkAsync(w, await FinalizedAsync(w, at));
        Assert.Null(publicOnly.Document["insurance"]!["main"]);
        Assert.Null(publicOnly.Document["patient"]!["relationship"]);
        Assert.Equal([("54000004", "0000004")], Publics(publicOnly.Document));
        Assert.Equal((null, public1.VersionId, null), await InsuranceColumnsAsync(publicOnly.Id));

        await SelectAsync(w, at, main.VersionId, [public2.VersionId, public1.VersionId], selection); // 選んだ順が第1公費・第2公費
        var combined = await IssueOkAsync(w, await FinalizedAsync(w, at));
        Assert.Equal([("54000005", "0000005"), ("54000004", "0000004")], Publics(combined.Document));
        Assert.Equal((main.VersionId, public2.VersionId, public1.VersionId), await InsuranceColumnsAsync(combined.Id));
        Assert.Equal("3", await SlipColumnAsync(combined.Id, "insurance_selection_sequence"));

        // 保険の番号は監査とログに出さない（9.2）
        foreach (var number in new[] { "06000003", "54000004", "54000005" })
        {
            Assert.False(await AuditRowsContainAsync(w.Tenant, number));
            AssertLogsDoNotContain(number);
        }
    }

    private static List<(string Payer, string Recipient)> Publics(JsonNode document) =>
        [.. document["insurance"]!["publicExpenses"]!.AsArray().Select(p => ((string)p!["payerNumber"]!, (string)p["recipientNumber"]!))];

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-564")]
    public async Task PS25_three_public_expenses_are_not_printed()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, selectNoInsurance: false);
        var publics = new List<string>();
        foreach (var i in new[] { 4, 5, 6 }) publics.Add((await RecordInsAsync(w, at, PublicBody(i))).VersionId);
        await SelectAsync(w, at, null, [.. publics], null);
        await AssertBlockedAsync(w, await FinalizedAsync(w, at), "insurance-too-many-public-expenses", "too-many-public-expenses");
    }

    // ======================= PS-24 =======================

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-564")]
    [Trait("Hazard", "HZ-014")]
    public async Task PS24_a_corrected_insurance_must_be_selected_again_and_the_document_then_carries_the_new_number()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, selectNoInsurance: false);
        var main = await RecordInsAsync(w, at, MedicalBody("1234"));
        var selection = await SelectAsync(w, at, main.VersionId, [], null);
        var r = await FinalizedAsync(w, at);
        var printed = await FinalizedAsync(w, at);
        var before = await IssueOkAsync(w, printed);
        Assert.False(SlipEntry(await RxEntryAsync(w, printed), before.Id)["insuranceChangedSincePrint"]!.GetValue<bool>());

        var updated = await UpdateInsAsync(w, at, main, MedicalBody("5678"));
        await AssertBlockedAsync(w, r, "insurance-selection-stale", "stale");
        Assert.True(SlipEntry(await RxEntryAsync(w, printed), before.Id)["insuranceChangedSincePrint"]!.GetValue<bool>()); // 刷った後の保険の訂正を一覧で示す（3.9）

        await SelectAsync(w, at, updated, [], selection);
        var issued = await IssueOkAsync(w, r);
        Assert.Equal("5678", (string)issued.Document["insurance"]!["main"]!["number"]!);
        Assert.Equal(updated, await SlipColumnAsync(issued.Id, "main_insurance_version_id"));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-564")]
    [Trait("Hazard", "HZ-013")]
    public async Task PS24_a_retracted_insurance_is_not_printed_until_another_choice_is_made()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, selectNoInsurance: false);
        var main = await RecordInsAsync(w, at, MedicalBody());
        var public1 = await RecordInsAsync(w, at, PublicBody(4));
        var selection = await SelectAsync(w, at, main.VersionId, [public1.VersionId], null);
        var r = await FinalizedAsync(w, at);
        await RetractInsAsync(w, at, public1); // 主保険でなく公費だけを取り消しても止まる
        await AssertBlockedAsync(w, r, "insurance-selection-stale", "stale");
        await SelectAsync(w, at, main.VersionId, [], selection);
        await IssueOkAsync(w, r);
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-564")]
    [Trait("Hazard", "HZ-001")]
    public async Task An_insurance_version_of_another_patient_is_refused_with_a_denial_only_when_printing()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, 1, selectNoInsurance: false);
        var other = await VisitAsync(w, 2, selectNoInsurance: false);
        var mine = await RecordInsAsync(w, at, MedicalBody("1234"));
        var others = await RecordInsAsync(w, other, MedicalBody("9876"));
        await SelectAsync(w, at, mine.VersionId, [], null);
        var r = await FinalizedAsync(w, at);
        await ReplicaAsync(("UPDATE reception.encounter_insurance_selection_member SET insurance_id = @i, insurance_version_id = @v WHERE tenant_id = @t",
            [("i", Guid.Parse(others.InsuranceId)), ("v", Guid.Parse(others.VersionId)), ("t", w.Tenant.Id)]));

        var mismatches = await MismatchDenialsAsync(w.Tenant);
        var list = await SlipsOfOkAsync(w.Clerk, at.E);
        Assert.Contains(("insurance-patient-mismatch", null), BlockersOf(RxEntry(list, r.Rx)));
        Assert.DoesNotContain("9876", TextsOf(list)); // 別の患者の番号を preview に出さない
        Assert.Equal(mismatches, await MismatchDenialsAsync(w.Tenant)); // 読みでは記録しない（3.9）

        AssertOnly(await NotPrintableAsync(await IssueAsync(w.Clerk, r)), "insurance-patient-mismatch", null);
        Assert.Equal(mismatches + 1, await MismatchDenialsAsync(w.Tenant));
        Assert.Equal(0, (await SlipRowsAsync(w.Tenant))[0]);
    }

    // ======================= PS-26 =======================

    [Fact]
    [Trait("Status", "Pending")] // #996 の実装の PR で外す（8.1 の値が処方ごとになる。3.9）
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-564")]
    public async Task PS26_an_insurance_out_of_its_period_on_the_slip_date_is_printed_and_the_response_tells_it()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, selectNoInsurance: false);
        var expired = await RecordInsAsync(w, at, MedicalBody(from: "2025-04-01", to: "2026-03-31"));
        await SelectAsync(w, at, expired.VersionId, [], null);
        var r = await FinalizedAsync(w, at);
        Assert.True((await RxEntryAsync(w, r))["insuranceOutOfPeriod"]!.GetValue<bool>()); // 発行の前に分かる
        var issued = await IssueOkAsync(w, r);
        Assert.True(issued.Body["insuranceOutOfPeriod"]!.GetValue<bool>());
        Assert.Equal("1234", (string)issued.Document["insurance"]!["main"]!["number"]!);
        var list = await SlipsOfOkAsync(w.Clerk, at.E);
        Assert.True(RxEntry(list, r.Rx)["insuranceOutOfPeriod"]!.GetValue<bool>());
        Assert.False((list["insurance"] as JsonObject)?.ContainsKey("outOfPeriod") ?? false, "受付に1つの outOfPeriod が残っている（8.1 でなくした）");
    }

    // ======================= PS-27・PS-29（発行に関わる残り） =======================

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-566")]
    public async Task PS27_a_tenant_without_its_facility_profile_cannot_print_until_an_administrator_records_it()
    {
        var w = await WorldAsync(withFacility: false);
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        AssertOnly(await NotPrintableAsync(await IssueAsync(w.Clerk, r)), "facility-profile-missing", null);
        Assert.Equal(0, (await SlipRowsAsync(w.Tenant))[0]);
        var list = await SlipsOfOkAsync(w.Clerk, at.E);
        Assert.Equal("missing", (string)list["facilityProfile"]!);
        Assert.Contains(("facility-profile-missing", null), BlockersOf(RxEntry(list, r.Rx)));

        await RecordFacilityAsync(w.Admin, 0);
        await RecordFacilityAsync(w.Admin, 1, "架空新内科");
        var issued = await IssueOkAsync(w, r);
        Assert.Equal("架空新内科", (string)issued.Document["facility"]!["name"]!); // 今の版を刷り、使った版の ID を残す
        Assert.Equal((string?)await ScalarAdminAsync("SELECT id::text FROM access.facility_profile_version WHERE tenant_id = @t AND version = 2", ("t", w.Tenant.Id)),
            await SlipColumnAsync(issued.Id, "facility_profile_version_id"));
    }

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-566")]
    public async Task PS29_each_tenant_prints_only_its_own_facility_and_never_borrows_the_other_tenants()
    {
        var a = await WorldAsync(facilityName: "架空甲内科", facilityAddress: "架空県甲市1-1");
        var b = await WorldAsync("kakuu-02", "架空第二クリニック", withFacility: false);
        var ra = await FinalizedAsync(a, await VisitAsync(a));
        var rb = await FinalizedAsync(b, await VisitAsync(b));

        // B に版がなく A にだけある：B の発行は止まる（A の版で刷られない）
        var refused = await IssueAsync(b.Clerk, rb);
        Assert.DoesNotContain("甲", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        AssertOnly(await NotPrintableAsync(refused), "facility-profile-missing", null);
        Assert.DoesNotContain(TextsOf(await SlipsOfOkAsync(b.Clerk, rb.At.E)), t => t.Contains('甲'));
        Assert.Equal(0, (await SlipRowsAsync(b.Tenant))[0]);

        await RecordFacilityAsync(b.Admin, 0, "架空乙内科", "架空県乙市2-2", "000-2000-0002", "27", "0000002");
        var (documentA, documentB) = ((await IssueOkAsync(a, ra)).Document, (await IssueOkAsync(b, rb)).Document);
        Assert.Equal(("架空甲内科", "架空県甲市1-1", "0000000"), Facility(documentA));
        Assert.Equal(("架空乙内科", "架空県乙市2-2", "0000002"), Facility(documentB));
        Assert.DoesNotContain(TextsOf(documentA), t => t.Contains('乙'));
        Assert.DoesNotContain(TextsOf(documentB), t => t.Contains('甲'));
    }

    private static (string Name, string Address, string Code) Facility(JsonNode document) =>
        ((string)document["facility"]!["name"]!, (string)document["facility"]!["address"]!, (string)document["facility"]!["institutionCode"]!);

    // ======================= PS-28 =======================

    [Fact]
    [Trait("Req", "REQ-511-6")]
    public async Task PS28_the_default_prints_the_physicians_name_for_a_seal_and_the_signature_setting_leaves_the_name_out()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var seal = await IssueOkAsync(w, await FinalizedAsync(w, at));
        Assert.Equal(("seal", "架空 医師一"), ((string)seal.Document["prescriber"]!["signatureMode"]!, (string)seal.Document["prescriber"]!["name"]!));
        Assert.Equal("seal", await SlipColumnAsync(seal.Id, "signature_mode"));

        Assert.False((await PutSettingAsync(w.Clerk, SignatureSetting, "signature")).IsSuccessStatusCode); // 設定を書けるのは管理者だけ
        Assert.False((await PutSettingAsync(w.Admin, SignatureSetting, "stamp_image")).IsSuccessStatusCode); // 印影の画像はない（3.11）
        var put = await PutSettingAsync(w.Admin, SignatureSetting, "signature");
        Assert.True(put.StatusCode == HttpStatusCode.OK, $"{(int)put.StatusCode} {await put.Content.ReadAsStringAsync(Ct)}");
        var signature = await IssueOkAsync(w, await FinalizedAsync(w, at));
        Assert.Equal("signature", (string)signature.Document["prescriber"]!["signatureMode"]!);
        Assert.True(string.IsNullOrEmpty((string?)signature.Document["prescriber"]!["name"]));
        Assert.DoesNotContain(TextsOf(signature.Document), t => t.Contains("医師一", StringComparison.Ordinal));
        Assert.Equal("signature", await SlipColumnAsync(signature.Id, "signature_mode"));
    }
}
