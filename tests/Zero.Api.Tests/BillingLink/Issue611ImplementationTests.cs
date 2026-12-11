using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Patients;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #611（INS-2）の実装の試験。受入試験（Issue611AcceptanceTests・Issue611SafetyTests）が触れない、実装で決めた細部を確かめる：
/// 対応を外す口（insurance.md 9.5節）、確かめ待ちの「対応のない保険」の範囲（レセコンの患者番号の対応がある患者だけ）、
/// Patients の公開の読みの口 ListHeadsAsync（患者を指定した分だけを返す）。
/// </summary>
[Trait("Issue", "611")]
public sealed class Issue611ImplementationTests : Issue611Base
{
    private static string RemovalPath(string patientId, string linkId) => $"{LinkPath(patientId)}/{linkId}/removal";

    private static JsonObject RemovalBody(string patientId, string? reason = "レセコンで組合せを廃止した（架空）") =>
        new() { ["patientId"] = patientId, ["reason"] = reason };

    private static async Task<string> SingleLinkIdAsync(Browser b, string patientId) => (string)Assert.Single(await LinksAsync(b, patientId))!["linkId"]!;

    private Task<long> RemovalRowsAsync(TestTenant t) => CountAsync("insurance_combination_link_removal", t);

    [Fact]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_REQ207_4_removing_a_link_hides_it_lists_the_insurance_as_not_linked_and_a_second_send_adds_nothing()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, medical);
        var linkId = await SingleLinkIdAsync(s.Clerk, p.Id);

        var first = await s.Clerk.PostAsync(RemovalPath(p.Id, linkId), RemovalBody(p.Id));
        var second = await s.Clerk.PostAsync(RemovalPath(p.Id, linkId), RemovalBody(p.Id));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Empty(await LinksAsync(s.Clerk, p.Id));
        Assert.Equal("not-linked", ReasonFor(await ReviewsAsync(s.Clerk), medical.InsuranceId));
        Assert.Equal(1, await RemovalRowsAsync(s.Tenant));
        await AssertCountsAsync(s.Tenant, 1, 1); // 対応の行は消さない（追記だけ）
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.insurance_combination_removed", p.Id));

        // 外した後に同じ番号を対応づけ直せる（外した対応を付け替えの相手にしない）
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, medical);
        Assert.Equal("current", StateOfNumber(await LinksAsync(s.Clerk, p.Id), CombinationNumber));
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    public async Task Issue611_REQ207_4_a_replaced_link_cannot_be_removed_and_a_blank_or_multiline_reason_is_a_400()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, medical);
        var oldLinkId = await SingleLinkIdAsync(s.Clerk, p.Id);
        var v2 = await CorrectAsync(s.Clerk, p.Id, medical, Medical(number: "5678"));
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, new Ins(medical.InsuranceId, v2)); // 付け替え
        var newLinkId = await SingleLinkIdAsync(s.Clerk, p.Id);
        Assert.NotEqual(oldLinkId, newLinkId);

        var replaced = await s.Clerk.PostAsync(RemovalPath(p.Id, oldLinkId), RemovalBody(p.Id));
        var blank = await s.Clerk.PostAsync(RemovalPath(p.Id, newLinkId), RemovalBody(p.Id, "  "));
        var multiline = await s.Clerk.PostAsync(RemovalPath(p.Id, newLinkId), RemovalBody(p.Id, "理由\n二行目"));
        var missing = await s.Clerk.PostAsync(RemovalPath(p.Id, newLinkId), RemovalBody(p.Id, null));

        Assert.Equal(HttpStatusCode.Conflict, replaced.StatusCode);
        Assert.Equal(Problem("combination-link-replaced"), (string?)JsonNode.Parse(await replaced.Content.ReadAsStringAsync(Ct))?["type"]);
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, multiline.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(0, await RemovalRowsAsync(s.Tenant));
        Assert.Equal("current", StateOfNumber(await LinksAsync(s.Clerk, p.Id), CombinationNumber));
    }

    [Fact]
    [Trait("Req", "NFR-027-3")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_NFR027_3_removing_with_another_patient_in_the_body_is_409_and_a_link_of_another_patient_is_404_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var a = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var b = await LinkedPatientAsync(s, 2, "ZQ8842Z");
        var insA = await RecordInsuranceAsync(s.Clerk, a.Id, Medical());
        await LinkOkAsync(s.Clerk, a.Id, CombinationNumber, insA);
        var linkA = await SingleLinkIdAsync(s.Clerk, a.Id);

        var mismatch = await s.Clerk.PostAsync(RemovalPath(a.Id, linkA), RemovalBody(b.Id));
        var otherPath = await s.Clerk.PostAsync(RemovalPath(b.Id, linkA), RemovalBody(b.Id)); // B のパスで A の対応を指す
        var ghost = await s.Clerk.PostAsync(RemovalPath(b.Id, Guid.NewGuid().ToString()), RemovalBody(b.Id));

        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        Assert.Equal(Problem("patient-mismatch"), (string?)JsonNode.Parse(await mismatch.Content.ReadAsStringAsync(Ct))?["type"]);
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.insurance_combination_patient_mismatch", a.Id));
        Assert.Equal(HttpStatusCode.NotFound, otherPath.StatusCode);
        Assert.Equal(await ghost.Content.ReadAsStringAsync(Ct), await otherPath.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, await RemovalRowsAsync(s.Tenant));
        Assert.Equal("current", StateOfNumber(await LinksAsync(s.Clerk, a.Id), CombinationNumber));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task Issue611_REQ701_a_physician_can_read_but_cannot_link_or_remove()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, medical);
        var linkId = await SingleLinkIdAsync(s.Clerk, p.Id);

        Assert.Single(await LinksAsync(s.Physician, p.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await PostLinkAsync(s.Physician, p.Id, Combination(p.Id, OtherCombinationNumber, Member(0, medical.InsuranceId, medical.VersionId)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Physician.PostAsync(RemovalPath(p.Id, linkId), RemovalBody(p.Id))).StatusCode);
        await AssertCountsAsync(s.Tenant, 1, 1);
        Assert.Equal(0, await RemovalRowsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_HZ014_an_insurance_of_a_patient_without_a_receipt_patient_number_is_not_listed_as_not_linked()
    {
        // 9.3節の「対応のない保険」は、レセコンに患者がいる（患者番号の対応がある）患者の分だけ。患者番号の対応のない患者は、患者番号の対応づけが先（billing-link.md 6.5節）。
        var s = await SetUpReceptionAsync();
        var unlinkedPatient = await RegisterOkAsync(s.Clerk, Distinct(1));
        var insurance = await RecordInsuranceAsync(s.Clerk, unlinkedPatient.Id, Medical());
        var linked = await LinkedPatientAsync(s, 2, "ZQ8842Z");
        var other = await RecordInsuranceAsync(s.Clerk, linked.Id, Medical(number: "1235"));

        var reviews = await ReviewsAsync(s.Clerk);

        Assert.Null(ReasonFor(reviews, insurance.InsuranceId));
        Assert.Equal("not-linked", ReasonFor(reviews, other.InsuranceId));
        var row = reviews.OfType<JsonObject>().Single(r => (string?)r["insuranceId"] == other.InsuranceId);
        Assert.Equal(linked.Id, (string?)row["patientId"]);
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    public async Task Issue611_REQ207_4_ListHeadsAsync_returns_the_current_head_of_every_insurance_of_the_given_patients_only()
    {
        var s = await SetUpReceptionAsync();
        var a = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var b = await LinkedPatientAsync(s, 2, "ZQ8842Z");
        var medical = await RecordInsuranceAsync(s.Clerk, a.Id, Medical());
        var v2 = await CorrectAsync(s.Clerk, a.Id, medical, Medical(number: "5678"));
        var pub = await RecordInsuranceAsync(s.Clerk, a.Id, PublicExpense());
        await RetractAsync(s.Clerk, a.Id, pub.InsuranceId, pub.VersionId);
        var insB = await RecordInsuranceAsync(s.Clerk, b.Id, Medical(number: "1235"));

        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(TenantId.From(s.Tenant.Id), Ct);
        var directory = scope.ServiceProvider.GetRequiredService<IPatientInsuranceDirectory>();
        var pa = PatientId.From(Guid.Parse(a.Id));

        var heads = await directory.ListHeadsAsync([pa], Ct);

        Assert.Equal(2, heads.Count);
        Assert.All(heads, h => Assert.Equal(pa, h.PatientId));
        var m = Assert.Single(heads, h => h.InsuranceId == InsuranceId.From(Guid.Parse(medical.InsuranceId)));
        Assert.Equal(InsuranceVersionId.From(Guid.Parse(v2)), m.CurrentVersionId);
        Assert.Equal(InsuranceKind.Medical, m.Kind);
        Assert.False(m.Retracted);
        var r = Assert.Single(heads, h => h.InsuranceId == InsuranceId.From(Guid.Parse(pub.InsuranceId)));
        Assert.True(r.Retracted);
        Assert.Equal(InsuranceKind.PublicExpense, r.Kind);
        Assert.DoesNotContain(heads, h => h.InsuranceId == InsuranceId.From(Guid.Parse(insB.InsuranceId)));
        Assert.Empty(await directory.ListHeadsAsync([], Ct));
        Assert.Empty(await directory.ListHeadsAsync([PatientId.From(Guid.NewGuid())], Ct));
    }
}
