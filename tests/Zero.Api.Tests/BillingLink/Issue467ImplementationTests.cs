using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 実装の PR（#467、BL-4b）で足した試験。受入試験（Issue467* の5クラス。qa が書いた）の範囲の外で、実装者が決めて足した振る舞いを確かめる
/// （コードのレビュー（PR #511）の必須2）。
/// (a) 「レセコンで直した」（fixed_at_receipt）の記録に、その時点の病名の版の集まり（ListAsync）を写し、印の比べはその写しと行う（billing-link-m3.md 12.3 の3・12.5）。
/// (b) 病名が50（<c>MedicalDataOperations.MaxDiseaseItems</c>。明細の番号の CHECK と同じ）を超えると、送らずに 409 medical-data-too-large（処方の 200 と同じ符号）。
/// </summary>
public sealed class Issue467ImplementationTests : Issue467Base
{
    // ======================= (a) 「レセコンで直した」の病名の写し =======================

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_impl_fixed_at_receipt_copies_the_disease_versions_clears_the_diseases_part_and_a_later_disease_version_brings_it_back()
    {
        var r = await Ready467Async(diseases: dm => [HtnSuspected(dm)]);
        var md = await SendMdIdAsync(r);
        AssertParts(await ChangedPartsAsync(r.R4), "送った直後");

        await AddDiseaseVersionByAdminAsync(r.Diseases[0].DiseaseId, r.EncounterId);
        AssertParts(await ChangedPartsAsync(r.R4), "病名だけを変えた", "diseases");

        // 病名の印だけでも「直した」を記録できる（nothing-to-resolve にならない：記録時の比べに病名が入っている）
        await FixedAtReceiptOkAsync(r.R4, md, "架空のメモ：レセコンで病名を直した");
        AssertParts(await ChangedPartsAsync(r.R4), "「直した」の記録の後");

        // 記録の写しは、記録した時点の ListAsync の版の集まり（増えた後の版を含む。送った明細の版ではない）
        var copied = await ResolutionDiseaseVersionsAsync(r.EncounterId);
        var listed = (await ListedVersionIdsAsync(r.S.Tenant, r.EncounterId)).Select(x => x.ToString()).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(listed, copied);
        Assert.DoesNotContain(r.Diseases[0].VersionId, copied);

        // 記録の後にさらに版が増えれば、写しと比べて再び印が出る（直した後の病名の変更を見落とさない。HZ-111）
        await AddDiseaseVersionByAdminAsync(r.Diseases[0].DiseaseId, r.EncounterId);
        AssertParts(await ChangedPartsAsync(r.R4), "記録の後にさらに病名を変えた", "diseases");
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_impl_fixed_at_receipt_without_any_disease_change_is_409_nothing_to_resolve_and_writes_nothing()
    {
        var r = await Ready467Async(diseases: dm => [HtnSuspected(dm)]);
        var md = await SendMdIdAsync(r);

        await AssertStatusAsync(await FixedAtReceiptAsync(r.R4, md), HttpStatusCode.Conflict, "nothing-to-resolve");

        Assert.Equal(0, await ManualResolutionsAsync(r.S.Tenant));
    }

    private async Task<string[]> ResolutionDiseaseVersionsAsync(string encounterId)
    {
        var text = (string?)await ScalarAdminAsync("""
            SELECT array_to_string(ARRAY(SELECT x::text FROM unnest(disease_versions) x ORDER BY 1), ',')
            FROM billing_link.manual_resolution WHERE encounter_id = @e AND kind = 'fixed_at_receipt'
            """, ("e", Guid.Parse(encounterId))) ?? throw new Xunit.Sdk.XunitException("「直した」の記録に disease_versions がない（12.5：BL-4b の後は非NULL）");
        return text.Length == 0 ? [] : text.Split(',').Order(StringComparer.Ordinal).ToArray();
    }

    // ======================= (b) 病名の件数の上限 =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_impl_fifty_diseases_are_sent_as_fifty_items()
    {
        var r = await Ready467Async(prescriptions: _ => [], diseases: _ => ManyUncoded(50));

        await SendMdIdAsync(r);

        var rows = await DiseaseItemRowsAsync(r.EncounterId);
        Assert.Equal(Enumerable.Range(1, 50), rows.Select(x => x.ItemNo));
        Assert.Equal((0, 50), await ItemCountsAsync(r.EncounterId));
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_impl_fifty_one_diseases_are_409_medical_data_too_large_write_nothing_and_do_not_call_the_adapter()
    {
        var r = await Ready467Async(prescriptions: _ => [], diseases: _ => ManyUncoded(51));
        var before = await MdWrittenAsync(r.S.Tenant);

        // 下見は送れない理由として示す（画面が「レセコンで直接入れる」へ案内できる）
        var preview = (await JsonOf(await PreviewAsync(r.S.Clerk, r.EncounterId)))!;
        var blockers = preview["blockers"]?.AsArray().Select(x => (string?)(x is JsonObject o ? o["code"] : x)).ToArray() ?? [];
        Assert.Contains("medical-data-too-large", blockers);

        await AssertStatusAsync(await SendMdAsync(r.R), HttpStatusCode.Conflict, "medical-data-too-large");

        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(0, await DiseaseItemsAsync(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync") + CallsOf("FindMedicalDataAsync"));
    }

    /// <summary>名前の違う未コード化の病名を n 個（重なりの確かめに当たらないように名前を変える）。</summary>
    private static JsonObject[] ManyUncoded(int n) =>
        Enumerable.Range(1, n).Select(i => DiseaseBody(Uncoded($"{UncodedName}{i:D2}"), startedOn: "2025-06-01")).ToArray();
}