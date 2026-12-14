using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 病名の取消（#470、リスクA。REQ-406 の13〜15）の会計連携側の受入試験。実装より先に qa が書いた。
/// 設計は docs/specs/diseases.md 15.7、ADR-0048 の決定4（ADR-0041 の決定3 を病名に広げる）、15.12 の DZ-40・DZ-42。危険事象：HZ-127・HZ-138・HZ-156・HZ-306。
/// 設計メモが決めていなくて推測した点：
/// E1 中途データの状態（GET …/billing-submissions の medicalData）に cancelledDiseaseCount（整数）が並ぶ（15.7 の4。resendRequired と同じ所）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue470DiseaseCancelBillingTests : Issue467Base
{
    private static async Task CancelDiseaseApiAsync(Ready467 r, string diseaseId, string versionId, string? encounterId = null)
    {
        var response = await r.S.Physician.PostAsync($"/api/diseases/{diseaseId}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = encounterId ?? r.EncounterId, ["versionId"] = versionId,
            ["cause"] = "mixup", ["reason"] = "架空の理由：同じ読みの別の患者の受付に付けた",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"病名の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        var json = (await JsonOf(response))!;
        Assert.DoesNotContain(T2dmName, json.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-406-13")]
    [Trait("Req", "REQ-406-15")]
    [Trait("Hazard", "HZ-156")]
    [Trait("Hazard", "HZ-127")]
    public async Task DZ40_REQ406_13_15_cancelling_a_sent_disease_marks_diseases_blocks_the_same_generation_counts_it_and_a_new_generation_drops_it()
    {
        var r = await Ready467Async();
        var md = await SendMdIdAsync(r);
        var (cancelled, cancelledVersion) = r.Diseases[0];
        var kept = r.Diseases[1];
        AssertParts(await ChangedPartsAsync(r.R4), "送った直後");

        await CancelDiseaseApiAsync(r, cancelled, cancelledVersion);

        AssertParts(await ChangedPartsAsync(r.R4), "送った後の病名の取消", "diseases");
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal(1, (int)medicalData!["cancelledDiseaseCount"]!);
        Assert.DoesNotContain(T2dmName, medicalData.ToJsonString(), StringComparison.Ordinal);

        var sameGeneration = await SendMdAsync(r.R);
        Assert.Equal(HttpStatusCode.Conflict, sameGeneration.StatusCode);
        Assert.Equal("urn:zero:problem:source-changed-since-submission", await ProblemTypeAsync(sameGeneration));

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.R4, md)).StatusCode); // 処方と病名が残るので「送り直すものなし」ではない
        var state = await StateAsync(await ReplaceMdAsync(r.R4, md), HttpStatusCode.OK);
        var g2 = Guid.Parse(SubmissionIdOf(state));
        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", g2), ("v", Guid.Parse(cancelledVersion))));
        Assert.Equal(1L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", g2), ("v", Guid.Parse(kept.VersionId))));
        AssertParts(await ChangedPartsAsync(r.R4), "新しい世代の受理の後");
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Hazard", "HZ-138")]
    [Trait("Hazard", "HZ-306")]
    public async Task DZ42a_REQ406_14_when_every_sent_disease_of_a_disease_only_generation_is_cancelled_the_medical_data_can_be_deleted_with_nothing_to_resend()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var md = await SendMdIdAsync(r);
        foreach (var (d, v) in r.Diseases) await CancelDiseaseApiAsync(r, d, v);

        var deletion = await DeleteMdAsync(r.R4, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"送った病名がすべて取消なのに削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}");
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal("deleted", DeletionStatusOf(medicalData));
        Assert.False((bool)medicalData!["resendRequired"]!);
        var replace = await ReplaceMdAsync(r.R4, md);
        Assert.Equal(HttpStatusCode.Conflict, replace.StatusCode);
        Assert.Equal("urn:zero:problem:medical-data-empty", await ProblemTypeAsync(replace));
        var cancel = await CancelReceiptVisitAsync(r.R4);
        Assert.DoesNotContain("medical-data", await ProblemTypeAsync(cancel), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Hazard", "HZ-138")]
    public async Task DZ42c_REQ406_14_when_only_some_sent_diseases_are_cancelled_deletion_still_requires_a_resend()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var md = await SendMdIdAsync(r);
        var (d, v) = r.Diseases[0];
        await CancelDiseaseApiAsync(r, d, v);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.R4, md)).StatusCode);
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.True((bool)medicalData!["resendRequired"]!);
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Req", "REQ-406-15")]
    [Trait("Hazard", "HZ-156")]
    public async Task DZ42e_REQ406_15_on_a_settled_encounter_the_api_still_accepts_the_nothing_to_resend_deletion()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var md = await SendMdIdAsync(r);
        foreach (var (d, v) in r.Diseases) await CancelDiseaseApiAsync(r, d, v);
        await ForceSettledAsync(r);

        var deletion = await DeleteMdAsync(r.R4, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"会計済みで削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}");
    }

    private async Task ForceSettledAsync(Ready467 r)
    {
        await using var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("""
            WITH last AS (SELECT sequence, to_status FROM reception.encounter_status_change WHERE tenant_id = @t AND encounter_id = @e ORDER BY sequence DESC LIMIT 1),
            ins AS (
              INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, source_id, changed_at, changed_by)
              SELECT gen_random_uuid(), @t, @e, sequence + 1, to_status, 'settled', 'settlement_confirmed', NULL, gen_random_uuid(), now(), @by FROM last
              RETURNING sequence, changed_at)
            UPDATE reception.encounter_state st SET status = 'settled', last_sequence = ins.sequence, updated_at = ins.changed_at
            FROM ins WHERE st.tenant_id = @t AND st.encounter_id = @e
            """, admin);
        command.Parameters.AddWithValue("t", r.S.Tenant.Id);
        command.Parameters.AddWithValue("e", Guid.Parse(r.EncounterId));
        command.Parameters.AddWithValue("by", r.S.ClerkStaffId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }
}
