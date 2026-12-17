using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の記録が医師の SOAP として扱われないこと（#538、NG-12。設計メモ docs/specs/nutrition-records.md の 4.3、12節の (f)）。実装より先に qa が書いた。
/// 受付の状態（診察終了に進めない）、会計連携の確定した記録の件数、医師の受付ごとの記録の一覧、受付一覧の「記録はすべて取消」、書き直しの写す元、追記の元、
/// 受付の取消（生きている栄養指導の記録で止まる）を見る。記録の種類の一覧は DB の CHECK（ck_clinical_record_type）から読み、4.3 の表が扱う種類と照らす。
/// まだ確かめていないこと：FHIR の往復変換の読み（IFhirInterchangeRecordReads）に出ないこと（HTTP の入口がなく、型を参照しないと呼べないため。実装の PR で足す）。
/// </summary>
public sealed class Issue538NutritionRecordKindsTests : Issue538NutritionRecordTestBase
{
    /// <summary>来院の送信は医師・診療科の対応表が要る（#427）ので、準備で入れる。</summary>
    protected override Task OnReceptionSetUpAsync(Setup setup) => LinkReceiptCodesForBillingAsync(setup);

    /// <summary>4.3 の表が扱いを決めた記録の種類。種類を足したら、4.3 の表に行を足してからここに足す。</summary>
    private static readonly string[] KindsDecidedIn43 = ["physician_soap", "physician_addendum", "nutrition_guidance"];

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    public async Task NG12_every_record_type_allowed_by_the_database_is_one_whose_handling_is_decided_in_the_kinds_table()
    {
        var definition = (string)(await ScalarAdminAsync(
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'records.clinical_record'::regclass AND conname = 'ck_clinical_record_type'"))!;
        var allowed = System.Text.RegularExpressions.Regex.Matches(definition, "'([a-z_]+)'").Select(m => m.Groups[1].Value).Distinct().Order().ToArray();
        Assert.Equal(KindsDecidedIn43.Order().ToArray(), allowed);
    }

    private static Task<HttpResponseMessage> SubmitAsync(Browser browser, string encounterId, string patientId) =>
        browser.PostAsync($"{Enc}/{encounterId}/billing-submissions", new JsonObject
        {
            ["idempotencyKey"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
        });

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    [Trait("Req", "REQ-505")]
    public async Task NG12_a_finished_encounter_whose_only_live_record_is_a_nutrition_record_cannot_be_sent_to_billing_shows_all_voided_and_cannot_be_cancelled()
    {
        var c0 = await NgSetUpAsync();
        var patient = await RegisterOkAsync(c0.S.Clerk, Person(5));
        var c = c0 with { P1 = patient.Id, E1 = await CreateOkAsync(c0.S.Clerk, CreateBody(patient.Id, c0.S)) };
        var link = await c.S.Clerk.PostAsync($"/api/patients/{c.P1}/receipt-system-link", new JsonObject
        {
            ["externalPatientNumber"] = "ZQ5381X",
            ["confirmedPatientNumber"] = patient.Number,
        });
        Assert.True(link.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, await link.Content.ReadAsStringAsync(Ct));

        // 医師の SOAP を確定（診察終了）してから取消し、栄養指導の記録だけを生かす
        var (soapId, soapRevision) = await CreateDraftOkAsync(c.S.Physician, c.E1, c.P1);
        soapRevision = await SaveOkAsync(c.S.Physician, soapId, c.P1, c.E1, soapRevision, "架空の訴え", "", "", "");
        var soapVersion = (string)(await JsonOf(await FinalizeAsync(c.S.Physician, soapId, c.P1, c.E1, soapRevision)))!["versionId"]!;
        var (ngId, ngVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null);
        var voidSoap = await c.S.Physician.PostAsync($"{Rec}/{soapId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = c.P1, ["encounterId"] = c.E1, ["versionId"] = soapVersion, ["reason"] = "架空の理由：取り違え",
        });
        Assert.Equal(HttpStatusCode.OK, voidSoap.StatusCode);

        // 会計連携の確定した記録に数えない（4.3 の IEncounterRecordFacts）
        await AssertProblemAsync(await SubmitAsync(c.S.Clerk, c.E1, c.P1), HttpStatusCode.Conflict, "no-finalized-record");
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM billing_link.submission WHERE tenant_id = @t", ("t", c.S.Tenant.Id)));
        // 受付一覧の「記録はすべて取消」は今のまま（栄養指導の記録を数えない）
        Assert.True(RowOf(await ListAsync(c.S.Clerk), c.E1)!["recordsAllVoided"]!.GetValue<bool>());
        // 受付の取消は、生きている栄養指導の記録で止まる（止まる向き。食い違いを今の振る舞いとして固定する）
        await AssertProblemAsync(await CancelAsync(c.S.Clerk, c.E1, c.P1, "架空の理由"), HttpStatusCode.Conflict, "encounter-has-records");

        // 栄養指導の記録を取消すと、受付を取り消せる
        await VoidNgOkAsync(c.Dietitian, ngId, c.P1, c.E1, ngVersion);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(c.S.Clerk, c.E1, c.P1, "架空の理由")).StatusCode);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    public async Task NG12_a_live_nutrition_draft_blocks_the_encounter_cancellation_until_it_is_discarded()
    {
        var c = await NgSetUpAsync();
        var (draftId, revision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, null);
        await AssertProblemAsync(await CancelAsync(c.S.Clerk, c.E1, c.P1, "架空の理由"), HttpStatusCode.Conflict, "encounter-has-records");
        Assert.Equal(HttpStatusCode.OK, (await DiscardNgAsync(c.Dietitian, draftId, c.P1, c.E1, 1, 1, revision)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(c.S.Clerk, c.E1, c.P1, "架空の理由")).StatusCode);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    public async Task NG12_nutrition_records_are_not_in_the_physicians_encounter_records_list_and_do_not_move_the_encounter()
    {
        var c = await NgSetUpAsync();
        var (ngId, _) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null);
        var (draftId, _) = await CreateNgOkAsync(c.Dietitian2, c.E1, c.P1, null);

        Assert.Equal("accepted", await StatusOfAsync(c.S.Clerk, c.E1));
        var raw = await ListRecordsRawAsync(c.S.Physician, c.E1);
        Assert.DoesNotContain(ngId, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(draftId, raw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    [Trait("Req", "REQ-322")]
    public async Task NG12_a_voided_nutrition_record_is_not_a_rewrite_source_and_a_nutrition_record_cannot_be_the_origin_of_an_addendum()
    {
        var c = await NgSetUpAsync();
        var (ngId, ngVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null);
        await VoidNgOkAsync(c.Dietitian, ngId, c.P1, c.E1, ngVersion);
        var second = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S));

        // 書き直しの写す元の候補に出ない（4.3）。写す元に指すと 400
        var sources = await c.S.Physician.GetAsync($"{Rec}/rewrite-sources?encounterId={second}");
        Assert.Equal(HttpStatusCode.OK, sources.StatusCode);
        Assert.DoesNotContain(ngId, await sources.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        var rewrite = await c.S.Physician.PostAsync($"{Enc}/{second}/records", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = c.P1, ["recordType"] = "physician_soap", ["rewriteOfRecordId"] = ngId,
        });
        Assert.True(rewrite.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound, $"書き直しが {(int)rewrite.StatusCode}");

        // 追記の元にならない（/api/records/ に栄養指導の記録の ID は 404。6.0）
        var (live, liveVersion) = await FinalizedNgAsync(c.Dietitian, second, c.P1, null);
        var addendum = await c.S.Physician.PostAsync($"{Rec}/{live}/addenda", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = c.P1, ["encounterId"] = second, ["baseVersionId"] = liveVersion,
        });
        Assert.Equal(HttpStatusCode.NotFound, addendum.StatusCode);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM records.clinical_record WHERE tenant_id = @t AND record_type <> 'nutrition_guidance'", ("t", c.S.Tenant.Id)));
    }
}
