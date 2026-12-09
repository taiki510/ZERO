using System.Reflection;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の確定（#466、リスクA）の受入試験のうち、公開の読み IEncounterDiseasesForBilling.ListAsync（設計メモ 4.3・4.4、11.1 の DZ-15）と、
/// 公開の型（4.2、DZ-01）。実装より先に qa が書いた。実装前なので Status=Pending。
/// 受入条件（#466）：3 ListAsync(EncounterId) が、その受付で確定した版（付けた・転帰を付けた・直した）だけを返す。
/// 4 各版が、傷病名コード（7桁。未コード化は決まった符号と名前）、修飾語コード、開始日、疑い、主病、転帰と転帰日を型つきで持つ。
/// 口は反射で呼ぶ（型がまだないため。DiseasesTestBase の D4）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue466DiseaseBillingReadTests : DiseasesTestBase
{
    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "REQ-401")]
    public async Task DZ15_AC3_AC4_ListAsync_returns_only_the_versions_finalized_on_that_encounter_the_latest_per_disease_with_typed_fields()
    {
        var (s, m, p1, e1, p2, e2Other) = await TwoDiseasePatientsAsync();

        // 受付 E1：A（2型糖尿病、急性・術後、主病）と B（本態性高血圧症、疑い）
        var (a, a1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm), [Mod(m, ModAcute), Mod(m, ModPostOp)], primary: true));
        var (b, b1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, Htn), suspected: true));
        // 別の患者の受付の版（混ざらないこと）
        await AddDiseaseOkAsync(s.Physician, e2Other, p2, Disease(Coded(m, T2dm)));

        var onE1 = await ListForBillingAsync(s.Tenant, e1);
        Assert.Equal([a, b], onE1.Select(x => x.DiseaseId.ToString()).ToArray()); // 並びは版1の確定の時刻の順（4.3 の4）
        var aOnE1 = onE1[0];
        Assert.Equal(Guid.Parse(a1), aOnE1.VersionId);
        Assert.Equal(1, aOnE1.VersionNumber);
        Assert.Equal(Guid.Parse(p1), aOnE1.PatientId);
        Assert.Equal("added", aOnE1.ChangeKind);
        Assert.True(aOnE1.Coded);
        Assert.Equal(m.Release, aOnE1.Release);
        Assert.Equal(T2dm, aOnE1.Code);
        Assert.Equal(T2dmName, aOnE1.Name);
        Assert.Equal("9000001", aOnE1.ClaimCode);
        Assert.Equal([("9101", "prefix", ModAcute), ("9103", "suffix", ModPostOp)], aOnE1.Modifiers.Select(x => (x.ClaimCode, x.Position, x.Code)).ToArray());
        Assert.Equal(new DateOnly(2025, 4, 1), aOnE1.StartedOn);
        Assert.True(aOnE1.Primary);
        Assert.False(aOnE1.Suspected);
        Assert.Equal("none", aOnE1.Outcome);
        Assert.Null(aOnE1.OutcomeOn);
        Assert.True(aOnE1.IsCurrent);
        Assert.Equal(Guid.Parse(b1), onE1[1].VersionId);
        Assert.True(onE1[1].Suspected);
        Assert.All(onE1, x => Assert.Equal(Guid.Parse(p1), x.PatientId)); // 別の患者の版は混ざらない

        // E1 を診察終了にする（以後 E1 の集合と中身は変わらない。4.4）
        await FinishExaminationAsync(s, p1, e1);
        var e1Snapshot = (await ListForBillingAsync(s.Tenant, e1)).Select(x => x.FingerprintWithoutIsCurrent).ToArray();

        // 受付 E2：A に転帰、C（未コード化）を付けて同じ E2 で訂正
        var e2 = await NextEncounterAsync(s, p1);
        var a2 = await ChangeDiseaseOkAsync(s.Physician, a, p1, e2, a1, "outcome",
            Disease(Coded(m, T2dm), [Mod(m, ModAcute), Mod(m, ModPostOp)], primary: true, outcome: Outcome("discontinued", OutcomeDay)));
        var (c, c1) = await AddDiseaseOkAsync(s.Physician, e2, p1, Disease(Uncoded("架空の未コード化病名")));
        var c2 = await ChangeDiseaseOkAsync(s.Physician, c, p1, e2, c1, "corrected", Disease(Uncoded("架空の未コード化病名改")), "架空の訂正理由");

        var onE2 = await ListForBillingAsync(s.Tenant, e2);
        Assert.Equal([(a, a2, 2, "outcome"), (c, c2, 2, "corrected")],
            onE2.Select(x => (x.DiseaseId.ToString(), x.VersionId.ToString(), x.VersionNumber, x.ChangeKind)).ToArray()); // B は E2 に版がないので返さない（4.3 の3）。C は最新の版2だけ（4.3 の2）
        Assert.Equal("discontinued", onE2[0].Outcome);
        Assert.Equal(new DateOnly(2025, 10, 1), onE2[0].OutcomeOn);
        Assert.Equal("9000001", onE2[0].ClaimCode);
        Assert.False(onE2[1].Coded);
        Assert.Equal("0000999", onE2[1].ClaimCode); // 未コード化は決まった符号と名前（4.2）
        Assert.Equal("架空の未コード化病名改", onE2[1].Name);
        Assert.Null(onE2[1].Code);
        Assert.All(onE2, x => Assert.True(x.IsCurrent));

        // E1 の A(版1) は今の版でなくなる（IsCurrent が false に）が、版の ID と中身は変わらない
        var afterE2 = await ListForBillingAsync(s.Tenant, e1);
        Assert.Equal(e1Snapshot, afterE2.Select(x => x.FingerprintWithoutIsCurrent).ToArray());
        Assert.False(afterE2.Single(x => x.DiseaseId.ToString() == a).IsCurrent);
        Assert.True(afterE2.Single(x => x.DiseaseId.ToString() == b).IsCurrent);

        // 新しいマスタの版で A の傷病名コードが変わっても、版が指すマスタの行の値を返す（今の版で引き直さない。4.3）
        await SeedDiseaseMasterAsync(s.Tenant, "2026.12.2", new Dictionary<string, string> { [T2dm] = "9000011" });
        Assert.Equal("9000001", (await ListForBillingAsync(s.Tenant, e1)).Single(x => x.DiseaseId.ToString() == a).ClaimCode);
        Assert.Equal("9000001", (await ListForBillingAsync(s.Tenant, e2)).Single(x => x.DiseaseId.ToString() == a).ClaimCode);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    public async Task DZ15_AC3_an_encounter_without_disease_versions_returns_empty_even_if_the_patient_has_diseases_from_an_earlier_encounter()
    {
        var (s, m, patientId, e1) = await OneDiseaseEncounterAsync();
        await AddDiseaseOkAsync(s.Physician, e1, patientId, Disease(Coded(m, T2dm)));
        var e2 = await NextEncounterAsync(s, patientId);

        Assert.Empty(await ListForBillingAsync(s.Tenant, e2));
        Assert.Empty(await ListForBillingAsync(s.Tenant, Guid.NewGuid().ToString()));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    public async Task DZ15_AC3_several_changes_to_one_disease_on_the_same_encounter_return_only_the_highest_version()
    {
        var (s, m, patientId, e1) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e1, patientId, Disease(Coded(m, Htn), suspected: true));
        var v2 = await ChangeDiseaseOkAsync(s.Physician, d, patientId, e1, v1, "updated", Disease(Coded(m, Htn)));
        var v3 = await ChangeDiseaseOkAsync(s.Physician, d, patientId, e1, v2, "corrected", Disease(Coded(m, Htn), startedOn: "2025-03-01"), "架空の訂正理由");

        var only = Assert.Single(await ListForBillingAsync(s.Tenant, e1));
        Assert.Equal(Guid.Parse(v3), only.VersionId);
        Assert.Equal(3, only.VersionNumber);
        Assert.Equal("corrected", only.ChangeKind);
        Assert.Equal(new DateOnly(2025, 3, 1), only.StartedOn);
    }

    [Fact]
    [Trait("Req", "NFR-012")]
    public async Task DZ22_AC6_ListAsync_in_another_clinics_unit_of_work_returns_empty()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var ma = await SeedDiseaseMasterAsync(a.Tenant);
        var patientA = await RegisterOkAsync(a.Clerk, Person(1));
        var encounterA = await CreateOkAsync(a.Clerk, CreateBody(patientA.Id, a));
        await AddDiseaseOkAsync(a.Physician, encounterA, patientA.Id, Disease(Coded(ma, T2dm)));
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        Assert.Single(await ListForBillingAsync(a.Tenant, encounterA));
        Assert.Empty(await ListForBillingAsync(b.Tenant, encounterA));
    }

    // ---------- DZ-01：公開の型（4.2） ----------

    private static bool TryParse(Type type, string? text)
    {
        var method = type.GetMethod("TryParse", BindingFlags.Public | BindingFlags.Static, [typeof(string), type.MakeByRefType()])
                     ?? throw new InvalidOperationException($"{type.Name}.TryParse(string?, out {type.Name}) がない（DrugCode・DrugClaimCode と同じ形と推測）");
        return (bool)method.Invoke(null, [text, null])!;
    }

    [Theory]
    [Trait("Req", "REQ-401")]
    [InlineData("9000001", true)]
    [InlineData("0000999", true)]
    [InlineData("900001", false)]
    [InlineData("90000011", false)]
    [InlineData("9000001\n", false)]
    [InlineData("９０００００１", false)]
    [InlineData("900000a", false)]
    [InlineData(" 9000001", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void DZ01_AC4_DiseaseClaimCode_accepts_only_seven_ascii_digits(string? text, bool ok) =>
        Assert.Equal(ok, TryParse(OrdersType("DiseaseClaimCode"), text));

    [Theory]
    [Trait("Req", "REQ-401")]
    [InlineData("9101", true)]
    [InlineData("910", false)]
    [InlineData("91011", false)]
    [InlineData("9101\n", false)]
    [InlineData("９１０１", false)]
    [InlineData(null, false)]
    public void DZ01_AC4_DiseaseModifierClaimCode_accepts_only_four_ascii_digits(string? text, bool ok) =>
        Assert.Equal(ok, TryParse(OrdersType("DiseaseModifierClaimCode"), text));

    [Fact]
    [Trait("Req", "REQ-401")]
    public void DZ01_AC4_the_uncoded_claim_code_is_one_constant_0000999_and_the_public_types_exist()
    {
        var claimType = OrdersType("DiseaseClaimCode");
        var uncoded = (object?)claimType.GetProperty("Uncoded", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                      ?? claimType.GetField("Uncoded", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        Assert.Equal("0000999", uncoded?.ToString());

        foreach (var name in new[] { "DiseaseId", "DiseaseVersionId", "DiseaseCode", "DiseaseModifierCode", "DiseaseModifierClaimCode", "DiseaseOutcomeOn",
                     "DiseaseName", "CodedDiseaseName", "UncodedDiseaseName", "DiseaseModifier", "FinalizedDiseaseForBilling", "IEncounterDiseasesForBilling" })
            Assert.True(OrdersType(name).IsPublic, name);
        Assert.Equal(["None", "Cured", "Died", "Discontinued", "Transferred"], Enum.GetNames(OrdersType("DiseaseOutcome")));
        Assert.Equal(["Added", "Outcome", "Updated", "Corrected"], Enum.GetNames(OrdersType("DiseaseChangeKind")));

        // 傷病名コード・転帰の組は素の string・作りっぱなしの値で作れない（生成の関数で守る。4.2）：引数つきの公開のコンストラクタがない
        foreach (var name in new[] { "DiseaseClaimCode", "DiseaseModifierClaimCode", "DiseaseOutcomeOn" })
            Assert.DoesNotContain(OrdersType(name).GetConstructors(BindingFlags.Public | BindingFlags.Instance), c => c.GetParameters().Length > 0);

        // FinalizedDiseaseForBilling の項目は型つき（素の string で傷病名コードを持たない）
        var record = OrdersType("FinalizedDiseaseForBilling");
        Assert.Equal(typeof(DateOnly), record.GetProperty("StartedOn")!.PropertyType);
        Assert.Equal(OrdersType("DiseaseOutcomeOn"), record.GetProperty("Outcome")!.PropertyType);
        Assert.Equal(OrdersType("DiseaseName"), record.GetProperty("Name")!.PropertyType);
        Assert.Equal(OrdersType("DiseaseClaimCode"), OrdersType("CodedDiseaseName").GetProperty("ClaimCode")!.PropertyType);
        Assert.Equal(OrdersType("DiseaseModifierClaimCode"), OrdersType("DiseaseModifier").GetProperty("ClaimCode")!.PropertyType);
        Assert.Equal(OrdersType("DiseaseChangeKind"), record.GetProperty("ChangeKind")!.PropertyType);
        Assert.DoesNotContain(record.GetProperties(), p => p.PropertyType == typeof(string));
    }
}
