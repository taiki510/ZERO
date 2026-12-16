using System.Globalization;
using Zero.Modules.Patients;
using Zero.SyntheticData;

namespace Zero.Api.Tests.SyntheticData;

/// <summary>
/// 架空患者データの生成器の単体の試験（DB なし。docs/specs/synthetic-patients.md 7.1節 T1〜T4・T7〜T9、#91）。
/// NFR-020 の1：架空と分かる形の値を作る。#91 の2：同じ種なら同じデータ。
/// </summary>
public sealed class SyntheticPatientGeneratorTests
{
    private static readonly int[] Seeds = [1, 91, 2_000_000_000];

    private static List<SyntheticPatient> Make(int seed, int count) => [.. SyntheticPatientGenerator.Generate(seed, count)];

    [Fact]
    [Trait("Req", "NFR-020-1")]
    public void NFR020_1_T1_every_generated_value_has_the_fictional_form_of_the_policy()
    {
        foreach (var seed in Seeds)
        {
            foreach (var p in Make(seed, 10_000))
            {
                var input = p.Input;
                var latin = !input.Name!.StartsWith("架空", StringComparison.Ordinal);
                if (latin)
                {
                    Assert.Contains("Kakuu", input.Name, StringComparison.Ordinal);
                    Assert.Contains("カクウ", input.NameKana, StringComparison.Ordinal);
                }
                else
                {
                    Assert.StartsWith("カクウ", input.NameKana, StringComparison.Ordinal);
                    var afterKakuu = input.NameKana![3];
                    Assert.Contains(afterKakuu, "ガザジダバヅゾゴデドパ"); // 濁音・半濁音で続く（予約された読みと分ける）
                }

                Assert.True(input.Address is null || input.Address.StartsWith("架空県", StringComparison.Ordinal));
                Assert.True(input.PostalCode is null || (input.PostalCode.StartsWith("000", StringComparison.Ordinal) && input.PostalCode.Length == 7));
                Assert.True(input.Phone is null || input.Phone.StartsWith("000-", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    [Trait("Req", "NFR-020-1")]
    public void NFR020_1_T2_every_generated_input_passes_the_registration_validation()
    {
        var today = new DateOnly(2026, 12, 15);
        foreach (var seed in Seeds)
        {
            foreach (var p in Make(seed, 10_000))
            {
                var errors = new Dictionary<string, string[]>();
                Assert.NotNull(DemographicsInput.Validate(p.Input, today, errors));
                Assert.Empty(errors);
            }
        }
    }

    [Fact]
    [Trait("Req", "NFR-020-1")]
    public void NFR020_1_T3_generated_reading_keys_never_start_with_a_reserved_reading()
    {
        foreach (var seed in Seeds)
        {
            foreach (var p in Make(seed, 10_000))
            {
                Assert.DoesNotContain(SyntheticPatientGenerator.ReservedReadingKeys, reserved => p.ReadingKey.StartsWith(reserved, StringComparison.Ordinal));
            }
        }

        // 通しの試験（web/e2e）が作る「カクウ」＋清音5字の読みとも、先頭4字で分かれる。
        foreach (var p in Make(1, 10_000))
        {
            if (p.ReadingKey.StartsWith("カクウ", StringComparison.Ordinal))
            {
                Assert.Contains(p.ReadingKey[3], "ガザジダバヅゾゴデドパ");
            }
        }
    }

    [Fact]
    [Trait("Req", "NFR-020-1")]
    public void NFR020_1_T4_hard_shapes_are_mixed_into_ten_thousand_patients()
    {
        foreach (var seed in Seeds)
        {
            var all = Make(seed, 10_000);
            Assert.Contains(all, p => !p.Input.Name!.Contains('　', StringComparison.Ordinal) && !p.Input.Name.Contains(' ', StringComparison.Ordinal)); // 空白なし
            Assert.Contains(all, p => p.Input.Name!.Split('　').Length == 3); // 3語
            Assert.Contains(all, p => p.Input.Name!.Contains('・', StringComparison.Ordinal)); // 中黒
            Assert.Contains(all, p => p.Input.Name!.Contains("Kakuu", StringComparison.Ordinal)); // 英字
            Assert.Contains(all, p => p.Input.Sex == "other");
            Assert.Contains(all, p => p.Input.Sex == "unknown");
            Assert.Contains(all, p => p.Input.BirthDate!.EndsWith("-02-29", StringComparison.Ordinal));
            Assert.Contains(all, p => p.Input.Address is null || p.Input.Phone is null || p.Input.PostalCode is null); // 欠けた項目
        }
    }

    [Fact]
    [Trait("Req", "NFR-020-1")]
    public void NFR020_1_optional_items_are_present_at_about_the_designed_share()
    {
        // 設計メモ 5.1節の割合（郵便番号・住所 約90%、電話番号 約80%、性別の男女 約49%ずつ）。項目の抜けが偏らないことの確かめ。
        var all = Make(3, 10_000);
        Assert.InRange(all.Count(p => p.Input.PostalCode is not null), 8_700, 9_300);
        Assert.InRange(all.Count(p => p.Input.Address is not null), 8_700, 9_300);
        Assert.InRange(all.Count(p => p.Input.Phone is not null), 7_700, 8_300);
        Assert.InRange(all.Count(p => p.Input.Sex == "male"), 4_600, 5_200);
        Assert.InRange(all.Count(p => p.Input.Sex == "female"), 4_600, 5_200);
    }

    [Fact]
    [Trait("Req", "#91-AC2")]
    public void Issue91_AC2_T7_the_same_seed_gives_the_same_data_and_a_different_seed_does_not()
    {
        var first = Make(7, 500);
        var second = Make(7, 500);
        Assert.Equal(first.Select(p => (p.RequestId, p.Input)), second.Select(p => (p.RequestId, p.Input)));
        var other = Make(8, 500);
        Assert.NotEqual(first.Select(p => p.RequestId), other.Select(p => p.RequestId));
        Assert.NotEqual(first.Select(p => p.Input), other.Select(p => p.Input));
        Assert.Equal(500, first.Select(p => p.RequestId).Distinct().Count());
    }

    [Fact]
    [Trait("Req", "#91-AC2")]
    public void Issue91_AC2_T8_known_values_do_not_change_when_the_runtime_changes()
    {
        // 乱数の並び（SplitMix64 の公表の値。種 0 の最初の3つ）。
        var random = new SplitMix64(0);
        Assert.Equal(0xE220A8397B1DCDAFUL, random.NextUInt64());
        Assert.Equal(0x6E789E6AA1B965F4UL, random.NextUInt64());
        Assert.Equal(0x06C45D188009454FUL, random.NextUInt64());

        var stream = SplitMix64.ForItem(1, 0);
        ulong[] firstStream = [stream.NextUInt64(), stream.NextUInt64(), stream.NextUInt64()];
        Assert.Equal(KnownValues.FirstStream, firstStream);

        // 種1の0〜2件目の入力と登録の識別子。
        var items = Make(1, 3);
        Assert.Equal(string.Join("\n", KnownValues.RequestIds), string.Join("\n", items.Select(p => p.RequestId.Value.ToString("D"))));
        Assert.Equal(string.Join("\n", KnownValues.Inputs), string.Join("\n", items.Select(p => Describe(p.Input))));
    }

    [Fact]
    [Trait("Req", "#91-AC2")]
    public void Issue91_AC2_T9_a_longer_run_keeps_the_earlier_patients_and_never_repeats_reading_and_birth_date()
    {
        var ten = Make(5, 10);
        var twenty = Make(5, 20);
        Assert.Equal(ten.Select(p => (p.RequestId, p.Input)), twenty.Take(10).Select(p => (p.RequestId, p.Input)));

        var today = new DateOnly(2026, 12, 15);
        var all = Make(5, SyntheticPatientGenerator.MaxCount);
        Assert.Equal(SyntheticPatientGenerator.MaxCount, all.Select(p => (p.ReadingKey, p.Input.BirthDate)).Distinct().Count());
        foreach (var p in all.Take(2_000))
        {
            // 生成器の読みの鍵は、Patients の関数の鍵と一致する（登録の口が重なりを見つけるのと同じ規則）。
            var errors = new Dictionary<string, string[]>();
            var demographics = DemographicsInput.Validate(p.Input, today, errors)!;
            Assert.Equal(demographics.NameKanaKey, p.ReadingKey);
        }
    }

    [Fact]
    [Trait("Req", "#91-T17")]
    public void Issue91_T17_the_interchange_shapes_follow_the_policy_pass_validation_and_keep_every_hard_shape_of_the_old_scenario()
    {
        var shapes = SyntheticPatientCatalog.InterchangeShapes.Append(SyntheticPatientCatalog.CorrectedP1).ToList();
        var today = new DateOnly(2026, 12, 15);
        foreach (var shape in shapes)
        {
            var latin = !shape.Name.StartsWith("架空", StringComparison.Ordinal);
            Assert.True(latin ? shape.Name.Contains("Kakuu", StringComparison.Ordinal) : shape.NameKana.StartsWith("カクウ", StringComparison.Ordinal));
            Assert.True(shape.Address is null || shape.Address.StartsWith("架空県", StringComparison.Ordinal));
            Assert.True(shape.PostalCode is null || shape.PostalCode.StartsWith("000", StringComparison.Ordinal));
            Assert.True(shape.Phone is null || shape.Phone.StartsWith("000-", StringComparison.Ordinal));
            var errors = new Dictionary<string, string[]>();
            Assert.NotNull(DemographicsInput.Validate(shape.ToNewPatient(), today, errors));
        }

        var names = SyntheticPatientCatalog.InterchangeShapes;
        Assert.Contains(names, s => s.Name.Contains('　', StringComparison.Ordinal)); // 全角空白
        Assert.Contains(names, s => !s.Name.Contains('　', StringComparison.Ordinal) && !s.Name.Contains(' ', StringComparison.Ordinal)); // 空白なし
        Assert.Contains(names, s => s.Name.Contains("Kakuu", StringComparison.Ordinal) && s.Sex == "other" && s.BirthDate == "2000-02-29" && s.Address is null && s.Phone is null); // 英字
        Assert.Contains(names, s => s.Name.Contains('・', StringComparison.Ordinal) && s.NameKana.Contains('ー', StringComparison.Ordinal)); // 中黒と長音
        Assert.Contains(names, s => s.Sex == "unknown" && s.BirthDate == "1870-01-01");
        Assert.Equal(3, SyntheticPatientCatalog.CorrectedP1.Name.Split('　').Length); // 訂正の値は3語
        Assert.Contains(names, s => s.PostalCode is null && s.Address is not null);
        Assert.Contains(names, s => s.PostalCode is not null && s.Address is null && s.Phone is null);
    }

    [Fact]
    [Trait("Req", "#91-AC2")]
    public void Issue91_AC2_the_range_of_count_and_seed_is_checked()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SyntheticPatientGenerator.Generate(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SyntheticPatientGenerator.Generate(1, SyntheticPatientGenerator.MaxCount + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SyntheticPatientGenerator.Generate(-1, 1));
    }

    private static string Describe(NewPatient i) =>
        string.Create(CultureInfo.InvariantCulture, $"{i.Name}|{i.NameKana}|{i.BirthDate}|{i.Sex}|{i.PostalCode}|{i.Address}|{i.Phone}");
}
