using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Orders;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// 栄養指導の記録が FHIR の往復変換の書き出し（--export-fhir。読みの口 IFhirInterchangeRecordReads）に出ないこと
/// （#929、NG-12。設計メモ docs/specs/nutrition-records.md 4.3：往復変換は医師の SOAP だけ。HZ-519）。
/// 栄養指導の記録の ID・4欄・訂正と取消の理由・依頼の文が、どのファイルにも、base64 で入る本文の中にも現れないことを、同じ受付の医師の SOAP を対照にして見る。
/// </summary>
[Trait("Issue", "929")]
public sealed class Issue929NutritionNotInterchangedTests : Issue538NutritionRecordTestBase
{
    private const string SoapMarker = "架空の訴え：対照ZK7";
    private const string NutritionMarker = "架空栄養WQ3";

    [Fact]
    [Trait("Req", "M3-09")]
    [Trait("Hazard", "HZ-519")]
    public async Task NG12_HZ519_the_fhir_export_carries_the_physicians_soap_only_and_no_trace_of_a_finalized_corrected_voided_or_draft_nutrition_record()
    {
        var c = await NgSetUpAsync();
        var (request, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, NutritionMarker + "依頼の目的", NutritionMarker + "依頼の注意点");
        var clinicalAt = await EncounterAcceptedAtAsync(c.E1);
        JsonObject Body(string patient, string encounter, int revision, string mark, string? reason = null, int version = 1) =>
            NgSaveBody(patient, encounter, revision, clinicalAt, 30, "individual", mark + "S", mark + "O", mark + "A", mark + "P", reason, version);

        async Task<(string Id, string Version)> FinalizedAsync(string patient, string encounter, string? linked, string mark)
        {
            var (id, revision) = await CreateNgOkAsync(c.Dietitian, encounter, patient, linked);
            revision = await SaveNgOkAsync(c.Dietitian, id, Body(patient, encounter, revision, mark));
            return (id, await FinalizeNgOkAsync(c.Dietitian, id, patient, encounter, revision));
        }

        // P1：医師の SOAP（対照）、訂正した記録、取消した記録、下書き。P2：栄養指導の記録だけ
        var (soap, soapRevision) = await CreateDraftOkAsync(c.S.Physician, c.E1, c.P1);
        soapRevision = await SaveOkAsync(c.S.Physician, soap, c.P1, c.E1, soapRevision, SoapMarker, "", "", "");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(c.S.Physician, soap, c.P1, c.E1, soapRevision)).StatusCode);
        var (corrected, v1) = await FinalizedAsync(c.P1, c.E1, request, NutritionMarker + "版1");
        var started = await OkJsonAsync(await StartNgCorrectionAsync(c.Dietitian, corrected, c.P1, c.E1, v1), HttpStatusCode.Created);
        var correction = await SaveNgOkAsync(c.Dietitian, corrected, Body(c.P1, c.E1, (int)started["revision"]!, NutritionMarker + "版2", NutritionMarker + "訂正の理由", 2));
        await FinalizeNgOkAsync(c.Dietitian, corrected, c.P1, c.E1, correction, 2);
        var (voided, voidedVersion) = await FinalizedAsync(c.P1, c.E1, null, NutritionMarker + "取消");
        await OkJsonAsync(await VoidNgAsync(c.Dietitian, voided, c.P1, c.E1, voidedVersion, NutritionMarker + "取消の理由"));
        var (draft, draftRevision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, request);
        await SaveNgOkAsync(c.Dietitian, draft, Body(c.P1, c.E1, draftRevision, NutritionMarker + "下書き"));
        var (onlyNutrition, _) = await FinalizedAsync(c.P2, c.E2, null, NutritionMarker + "P2");

        var parent = Directory.CreateTempSubdirectory("zero-fhir-929-");
        try
        {
            var folder = Path.Combine(parent.FullName, "out");
            var (exit, output) = await TenantExportTestBase.RunAsync(Root.Database, "", "--export-fhir", c.S.Tenant.Code, folder);
            Assert.True(exit == 0, output); // 種類の絞りがなければ、知らない種類の記録として止まるか、下の照らしで見つかる

            var texts = TextsOf(folder);
            Assert.Contains(texts, t => t.Contains(SoapMarker, StringComparison.Ordinal)); // 対照：base64 の本文まで開いて探せている
            Assert.DoesNotContain(texts, t => t.Contains(NutritionMarker, StringComparison.Ordinal));
            foreach (var id in new[] { corrected, voided, draft, onlyNutrition, request })
                Assert.DoesNotContain(texts, t => t.Contains(id, StringComparison.OrdinalIgnoreCase));

            // 患者ごとの記録の文書：P1 は医師の SOAP の1件だけ、栄養指導の記録だけの P2 は0件（患者の Bundle はある）
            Assert.Equal([soap], DocumentsOf(folder, c.P1).Distinct());
            Assert.Empty(DocumentsOf(folder, c.P2));
        }
        finally
        {
            parent.Delete(recursive: true);
        }
    }

    private static List<string> DocumentsOf(string folder, string patientId) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "bundles", $"{Guid.Parse(patientId):D}.json")))!["entry"]!.AsArray()
            .Select(e => e!["resource"]!).Where(r => (string?)r["resourceType"] == "DocumentReference").Select(r => (string)r["id"]!).ToList();

    /// <summary>全部のファイルの生の本文と、JSON の文字列の値（\u の書き方を戻したもの）、base64 として読める値を戻した文字列。</summary>
    private static List<string> TextsOf(string folder)
    {
        var texts = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var raw = File.ReadAllText(file);
            texts.Add(raw);
            JsonDocument document;
            try { document = JsonDocument.Parse(raw); }
            catch (JsonException) { continue; }
            using (document) Collect(document.RootElement, texts);
        }

        return texts;
    }

    private static void Collect(JsonElement element, List<string> texts)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject()) Collect(property.Value, texts);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray()) Collect(item, texts);
                break;
            case JsonValueKind.String:
                texts.Add(element.GetString()!);
                if (element.TryGetBytesFromBase64(out var bytes)) texts.Add(Encoding.UTF8.GetString(bytes));
                break;
        }
    }
}
