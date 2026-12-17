using Zero.Modules.Patients;
using Zero.SyntheticData;

namespace Zero.Api.Tests.SyntheticData;

/// <summary>
/// 架空の保険・アレルギーの生成の単体の試験（DB なし。docs/specs/synthetic-patients.md 5.2節・8節 SD-2、#91）。
/// NFR-020 の1：架空と分かる形の値。#91 の2：同じ種なら同じデータ、保険・アレルギーも。
/// </summary>
public sealed class SyntheticBackgroundGeneratorTests
{
    private const int Seed = 91;
    private const int Count = 10_000;

    private static List<SyntheticBackground> Make(int seed, int count) => [.. Enumerable.Range(0, count).Select(i => SyntheticBackgroundGenerator.For(seed, i))];

    [Fact]
    [Trait("Req", "NFR-020-1")]
    public void NFR020_1_SD2_every_insurance_and_allergy_value_has_the_fictional_form_of_the_policy()
    {
        foreach (var background in Make(Seed, Count))
        {
            foreach (var insurance in background.Insurances.Select(i => i.Input))
            {
                var insurer = insurance.InsurerNumber?.Value ?? insurance.PayerNumber!.Value.Value;
                Assert.Equal("00", insurer.Substring(2, 2)); // 都道府県に当たる桁は 00（insurance.md 8.4節）
                Assert.True(insurance.InsuredSymbol is null || insurance.InsuredSymbol.Contains("カクウ", StringComparison.Ordinal));
                Assert.True(insurance.InsuredNumber is null || insurance.InsuredNumber.Length <= 4);
                Assert.True(insurance.ValidTo is null || insurance.ValidFrom is null || insurance.ValidFrom <= insurance.ValidTo);
            }

            foreach (var allergy in background.Allergies.Select(a => a.Input))
            {
                Assert.StartsWith("架空", allergy.Cause, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    [Trait("Req", "NFR-020-1")]
    public void NFR020_1_SD2_kinds_and_shares_follow_the_design()
    {
        var all = Make(Seed, Count);

        Assert.InRange(all.Count(b => b.Insurances.Any(i => i.Input.Kind == InsuranceKind.Medical)), 9_200, 9_800); // 約95%
        Assert.InRange(all.Count(b => b.Insurances.Any(i => i.Input.Kind == InsuranceKind.PublicExpense)), 800, 1_200); // 約10%
        Assert.InRange(all.Count(b => b.Allergies.Count > 0), 1_700, 2_300); // 約20%
        Assert.All(all, b => Assert.InRange(b.Allergies.Count, 0, 2));
        Assert.All(all, b => Assert.True(b.Insurances.Count(i => i.Input.Kind == InsuranceKind.Medical) <= 1 && b.Insurances.Count(i => i.Input.Kind == InsuranceKind.PublicExpense) <= 1));
        var allergies = all.SelectMany(b => b.Allergies).Select(a => a.Input.Category).Distinct().ToList();
        Assert.Contains(AllergyCategory.Drug, allergies);
        Assert.Contains(AllergyCategory.Food, allergies);
        Assert.Contains(AllergyCategory.Other, allergies);
        Assert.All(all.Where(b => b.Allergies.Count == 2), b => Assert.NotEqual(b.Allergies[0].Input.Cause, b.Allergies[1].Input.Cause));
    }

    [Fact]
    [Trait("Req", "#91-AC2")]
    public void Issue91_AC2_SD2_the_same_seed_gives_the_same_background_and_ids_and_other_seeds_differ()
    {
        static string Describe(SyntheticBackground b) =>
            string.Join("|", b.Insurances.Select(i => $"{i.RequestId}:{i.Input.Kind}:{i.Input.InsurerNumber}{i.Input.PayerNumber}:{i.Input.InsuredNumber}:{i.Input.RecipientNumber}:{i.Input.ValidFrom}:{i.Input.ValidTo}"))
            + "#" + string.Join("|", b.Allergies.Select(a => $"{a.RequestId}:{a.Input.Category}:{a.Input.Cause}:{a.Input.Symptom}"));

        var first = Make(Seed, 500).Select(Describe).ToList();

        Assert.Equal(first, Make(Seed, 500).Select(Describe).ToList());
        Assert.Equal(first.Take(100), Make(Seed, 100).Select(Describe)); // 件数を変えても前の件は同じ
        Assert.NotEqual(first, Make(Seed + 1, 500).Select(Describe).ToList());

        // 識別子は件・種類ごとに違い、患者の登録の識別子とも重ならない。
        var ids = Make(Seed, 500).SelectMany(b => b.Insurances.Select(i => i.RequestId.Value).Concat(b.Allergies.Select(a => a.RequestId.Value))).ToList();
        ids.AddRange(SyntheticPatientGenerator.Generate(Seed, 500).Select(p => p.RequestId.Value));
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    [Trait("Req", "#91-AC2")]
    public void Issue91_AC2_SD2_the_values_are_fixed_so_a_later_toolchain_cannot_change_them_silently()
    {
        // 既知の値（乱数の並びと識別子の作り方が版で変わらないこと。患者の基本情報の既知の値とは別の流れ）。
        var described = Enumerable.Range(0, 3).Select(i =>
        {
            var b = SyntheticBackgroundGenerator.For(1, i);
            return string.Join(",", b.Insurances.Select(x => $"{x.Input.Kind}:{x.Input.InsurerNumber}{x.Input.PayerNumber}:{x.Input.InsuredNumber}")
                .Concat(b.Allergies.Select(a => $"{a.Input.Category}:{a.Input.Cause}")));
        }).ToList();

        Assert.Equal(
            ["Medical:06006743:9902", "Medical:67008274:8823,Other:架空物質A,Drug:架空薬B", "Medical:06004026:1016"],
            described);
        Assert.Equal("80748da1-0ec4-8ef3-a6ea-b8002f9de474", SyntheticBackgroundGenerator.RequestGuid(1, 0, "insurance-medical").ToString());
    }

    [Fact]
    [Trait("Req", "#91-AC2")]
    public void Issue91_AC2_SD2_adding_the_background_stream_does_not_change_the_patient_stream()
    {
        // 基本情報の流れ（stream 0）の値は、保険・アレルギーの流れを足す前と同じ（SD-1 で入れた患者と同じ識別子・入力）。
        var plain = SplitMix64.ForItem(1, 0);
        var viaDefault = SplitMix64.ForItem(1, 0, stream: 0);
        var background = SplitMix64.ForItem(1, 0, SyntheticBackgroundGenerator.Stream);

        Assert.Equal(plain.NextUInt64(), viaDefault.NextUInt64());
        Assert.NotEqual(SplitMix64.ForItem(1, 0).NextUInt64(), background.NextUInt64());
    }
}
