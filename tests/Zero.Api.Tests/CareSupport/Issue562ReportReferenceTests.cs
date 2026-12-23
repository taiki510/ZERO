using System.Text.Json.Nodes;
using Hl7.Fhir.Model;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 検査の報告が指す指示の参照（docs/specs/missed-lab-follow-up.md 4.4・「実装で決めたこと」）。実装者の試験（PR #1076 のコード・臨床安全の R2）。
/// 読めない形の参照を「指示のない結果」と数えると、結果のある指示を「結果なし」と拾い、採血の済んだ患者を呼ぶ（HZ-223）。
/// </summary>
[Trait("Issue", "562")]
public sealed class Issue562ReportReferenceTests : Issue562Base
{
    private static DiagnosticReport Report(params string?[] basedOn) => new()
    {
        Status = DiagnosticReport.DiagnosticReportStatus.Final,
        Effective = new FhirDateTime("2026-12-01"),
        BasedOn = [.. basedOn.Select(r => new ResourceReference(r))],
    };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://ehr.example.invalid/fhir/ServiceRequest/so-1")]
    [InlineData("urn:uuid:00000000-0000-4000-8000-000000000001")]
    [InlineData("ServiceRequest/so-1/_history/2")]
    [InlineData("ServiceRequest/")]
    [InlineData("ServiceRequest/so 1")]
    [InlineData("ServiceRequest/so-1\n")]
    [InlineData("ServiceRequest?identifier=so-1")]
    [InlineData("#so-1")]
    [InlineData("servicerequest/so-1")]
    [InlineData("so-1")]
    [Trait("Req", "LM-12")]
    [Trait("Hazard", "HZ-223")]
    public void A_report_whose_order_reference_cannot_be_read_is_malformed_and_never_counted_as_a_result_without_an_order(string? reference)
    {
        Assert.Throws<ClinicalSourceRecordMalformedException>(() => FhirFacts.ToFacts(Report(reference), id => "ref:" + id));
        Assert.Throws<ClinicalSourceRecordMalformedException>(() => FhirFacts.ToFacts(Report("ServiceRequest/so-2", reference), id => "ref:" + id)); // 読める参照と混じっていても
    }

    [Fact]
    [Trait("Req", "LM-12")]
    public void References_to_orders_are_read_and_references_to_other_kinds_of_requests_are_not_orders()
    {
        var day = new DateOnly(2026, 12, 1);
        static IReadOnlyList<LabReportFact> Read(params string?[] basedOn) => FhirFacts.ToFacts(Report(basedOn), id => "ref:" + id);

        Assert.Equal([new LabReportFact("ref:so-1", day), new LabReportFact("ref:so.2", day)], Read("ServiceRequest/so-1", "CarePlan/cp-1", "ServiceRequest/so.2", "ServiceRequest/so-1"));
        Assert.Equal([new LabReportFact(null, day)], Read());
        foreach (var other in new[] { "CarePlan/cp-1", "ImmunizationRecommendation/ir-1", "MedicationRequest/mr-1", "NutritionOrder/no-1" })
            Assert.Equal([new LabReportFact(null, day)], Read(other));
    }

    [Fact]
    [Trait("Req", "LM-12")]
    [Trait("Hazard", "HZ-223")]
    public async System.Threading.Tasks.Task A_patient_whose_report_points_to_an_order_in_an_unreadable_form_is_listed_for_checking_and_not_picked_as_having_no_result()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 20);
        var order = await AddWithOverdueOrderAsync(c, 2, 20);
        var report = ReportResource("dr-2", 2, order, Today().AddDays(-20));
        report["basedOn"] = new JsonArray(new JsonObject { ["reference"] = $"https://ehr.example.invalid/fhir/ServiceRequest/{order}" });
        await PutSourceAsync(c, report);

        await RunAsync(c);

        Assert.Equal([No(1)], await OpenNumbersAsync(c)); // 結果のある患者2を「結果なし」と拾わない。ほかの患者は続ける
        var row = Assert.Single((await ListTasksAsync(c, c.NurseA))[NeedsCheckField]!.AsArray())!;
        Assert.Equal((No(2), "malformed"), ((string)row["patientKey"]!["value"]!, (string)row["state"]!));
    }
}
