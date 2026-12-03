using System.Reflection;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;

namespace Zero.Api.Tests.Patients;

/// <summary>
/// 患者のモジュールの単体の試験（DBなし。docs/specs/patients.md 9.1節）。実装の PR（#87）で足した。
/// 架空の値だけを使う。
/// </summary>
public sealed class PatientsUnitTests
{
    // ---- 患者番号（Damm。REQ-201 の1、NFR-027 の6、ADR-0022） ----

    [Fact]
    [Trait("Req", "NFR-027-6")]
    public void PatientNumber_damm_check_digit_matches_the_known_value_572_to_4()
    {
        Assert.Equal("5724", PatientNumber.FromBody(572).ToString());
        Assert.True(PatientNumber.TryParse("5724", out _));
        Assert.False(PatientNumber.TryParse("5723", out _));
    }

    [Fact]
    [Trait("Req", "NFR-027-6")]
    public void PatientNumber_every_single_digit_error_and_adjacent_transposition_is_rejected_for_bodies_1_to_100000()
    {
        var missed = new List<string>();
        for (long body = 1; body <= 100_000; body++)
        {
            var digits = PatientNumber.FromBody(body).ToString().ToCharArray();
            for (var i = 0; i < digits.Length; i++)
            {
                var original = digits[i];
                for (var d = '0'; d <= '9'; d++)
                {
                    if (d == original) continue;
                    digits[i] = d;
                    if (PatientNumber.TryParse(new string(digits), out _) && !(i == 0 && d == '0')) missed.Add(new string(digits));
                    digits[i] = original;
                }

                if (i + 1 < digits.Length && digits[i] != digits[i + 1])
                {
                    (digits[i], digits[i + 1]) = (digits[i + 1], digits[i]);
                    if (PatientNumber.TryParse(new string(digits), out _)) missed.Add(new string(digits));
                    (digits[i], digits[i + 1]) = (digits[i + 1], digits[i]);
                }
            }
        }

        // 先頭の桁を 0 にした値は「先頭の 0 を無視する」ため、桁の抜けと同じ扱いになる（3.1節の限界）。それ以外の見逃しはない。
        Assert.Empty(missed);
    }

    [Theory]
    [Trait("Req", "NFR-027-6")]
    [InlineData("0")]
    [InlineData("")]
    [InlineData("12a40")]
    [InlineData("99999999999999999999999")]
    public void PatientNumber_rejects_zero_negative_non_digits_and_overflow(string text) =>
        Assert.False(PatientNumber.TryParse(text, out _));

    [Fact]
    [Trait("Req", "NFR-027-6")]
    public void PatientNumber_constructor_rejects_zero_negative_and_a_wrong_check_digit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PatientNumber(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PatientNumber(-5724));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PatientNumber(5723));
    }

    [Fact]
    [Trait("Req", "REQ-201-3")]
    public void Spec4_3_a_lone_surrogate_is_rejected()
    {
        // 属性の引数に対になっていないサロゲートを書くと、メタデータで別の文字に置き換わるので、実行時に作る。
        var text = "架空" + (char)0xD800 + "太郎";
        Assert.True(DemographicsInput.HasForbiddenCharacters(text));
        Assert.True(DemographicsInput.HasForbiddenCharacters("架空" + (char)0xDC00));
    }

    [Fact]
    [Trait("Req", "NFR-027-6")]
    public void PatientNumber_leading_zeros_full_width_digits_and_hyphens_read_as_the_same_number()
    {
        Assert.True(PatientNumber.TryParse("0005724", out var a));
        Assert.True(PatientNumber.TryParse("５７２４", out var b));
        Assert.True(PatientNumber.TryParse("57-24", out var c));
        Assert.Equal(PatientNumber.FromBody(572), a);
        Assert.Equal(a, b);
        Assert.Equal(a, c);
    }

    // ---- カナ（REQ-201 の3、REQ-202 の3） ----

    [Theory]
    [Trait("Req", "REQ-202-3")]
    [InlineData("カクウ　タロウ")]
    [InlineData("カクウ タロウ")]
    [InlineData("ｶｸｳ ﾀﾛｳ")]
    [InlineData("  カクウ　　 タロウ ")]
    [InlineData("カクウタロウ")]
    public void REQ202_3_half_width_kana_and_spaces_give_the_same_reading_key(string input)
    {
        var errors = new Dictionary<string, string[]>();
        var stored = DemographicsInput.NormalizeKana(input, "nameKana", errors);
        Assert.Empty(errors);
        Assert.Equal("カクウタロウ", DemographicsInput.KanaKey(stored!));
    }

    [Theory]
    [Trait("Req", "REQ-201-3")]
    [InlineData("かくう たろう")]
    [InlineData("架空 太郎")]
    [InlineData("Kakuu Taro")]
    [InlineData("カクウ1")]
    [InlineData("　 ")]
    [InlineData("ー・")]
    public void REQ201_3_kana_other_than_katakana_is_rejected(string input)
    {
        var errors = new Dictionary<string, string[]>();
        Assert.Null(DemographicsInput.NormalizeKana(input, "nameKana", errors));
        Assert.True(errors.ContainsKey("nameKana"));
    }

    [Fact]
    [Trait("Req", "REQ-201-5")]
    public void REQ201_5_name_keeps_letters_and_collapses_spaces_to_one_full_width_space()
    {
        var errors = new Dictionary<string, string[]>();
        Assert.Equal("Kakuu　Taro", DemographicsInput.NormalizeName("  Kakuu   Taro ", errors));
        Assert.Equal("架空　太郎", DemographicsInput.NormalizeName("架空 太郎", errors));
        Assert.Empty(errors);
    }

    // ---- 使えない文字（4.3節） ----

    [Theory]
    [Trait("Req", "REQ-201-3")]
    [InlineData("架空‮太郎")]
    [InlineData("架空​太郎")]
    [InlineData("﻿架空太郎")]
    [InlineData("架空\t太郎")]
    [InlineData("架空\n太郎")]
    public void Spec4_3_format_characters_lone_surrogates_and_control_characters_are_rejected(string text)
    {
        Assert.True(DemographicsInput.HasForbiddenCharacters(text));
        var errors = new Dictionary<string, string[]>();
        Assert.Null(DemographicsInput.NormalizeName(text, errors));
        Assert.Equal(DemographicsInput.InvalidCharacters, Assert.Single(errors["name"]));
    }

    [Fact]
    [Trait("Req", "REQ-208-1")]
    public void Spec4_3_reason_allows_a_newline_but_not_other_control_characters()
    {
        var errors = new Dictionary<string, string[]>();
        Assert.Equal("一行目\n二行目", DemographicsInput.NormalizeReason("一行目\n二行目", errors, out var bad));
        Assert.False(bad);
        Assert.Null(DemographicsInput.NormalizeReason("一行目\t二行目", errors, out bad));
        Assert.True(bad);
    }

    // ---- 生年月日と年齢（REQ-201 の4） ----

    [Fact]
    [Trait("Req", "REQ-201-4")]
    public void REQ201_4_today_is_decided_in_the_clinic_time_zone_so_tomorrow_in_japan_is_rejected_after_15_utc()
    {
        var clock = new FakeClock(); // 2026-12-02 09:00 UTC = 日本の 18:00
        Assert.Equal(new DateOnly(2026, 12, 2), DemographicsInput.Today(clock));
        clock.Advance(TimeSpan.FromHours(6)); // 15:00 UTC = 日本の翌日 00:00
        var today = DemographicsInput.Today(clock);
        Assert.Equal(new DateOnly(2026, 12, 3), today);

        var errors = new Dictionary<string, string[]>();
        Assert.NotNull(DemographicsInput.ParseBirthDate("2026-12-03", today, errors));
        Assert.Null(DemographicsInput.ParseBirthDate("2026-12-04", today, errors));
        Assert.Null(DemographicsInput.ParseBirthDate("2026-02-30", today, errors));
        Assert.Null(DemographicsInput.ParseBirthDate("1869-12-31", today, errors));
    }

    [Theory]
    [Trait("Req", "REQ-203-1")]
    [InlineData("2000-02-29", "2027-02-28", 26)]
    [InlineData("2000-02-29", "2027-03-01", 27)]
    [InlineData("2000-02-29", "2028-02-28", 27)]
    [InlineData("2000-02-29", "2028-02-29", 28)]
    [InlineData("1980-04-02", "2026-04-01", 45)]
    [InlineData("1980-04-02", "2026-04-02", 46)]
    public void REQ203_1_age_counts_the_birthday_and_february_29_turns_on_march_1_in_common_years(string birth, string today, int age) =>
        Assert.Equal(age, DemographicsInput.Age(DateOnly.Parse(birth, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)));

    // ---- 訂正の種類の判定（REQ-208 の1・2） ----

    [Fact]
    [Trait("Req", "REQ-208-2")]
    public void REQ208_2_normalization_only_differences_are_not_changes_and_each_field_is_detected()
    {
        var today = new DateOnly(2026, 12, 3);
        Demographics Of(string kana, string? phone = "000-0000-0001", string sex = "male")
        {
            var errors = new Dictionary<string, string[]>();
            var d = DemographicsInput.Validate(new NewPatient("架空 太郎", kana, "1980-04-02", sex, "1000001", "架空県架空市1-2-3", phone), today, errors);
            Assert.Empty(errors);
            return d!;
        }

        var baseline = Of("カクウ　タロウ");
        Assert.Empty(Of("ｶｸｳ  ﾀﾛｳ").ChangedFrom(baseline));
        Assert.Equal(["nameKana"], Of("カクウ　ジロウ").ChangedFrom(baseline));
        Assert.Equal(["sex"], Of("カクウ　タロウ", sex: "unknown").ChangedFrom(baseline));
        Assert.Equal(["phone"], Of("カクウ　タロウ", phone: "000-0000-0002").ChangedFrom(baseline));
        Assert.True(Of("カクウ　タロウ", phone: null).SameIdentity(baseline));
    }

    // ---- 二人の並べ方（4.6節） ----

    [Fact]
    [Trait("Req", "REQ-209-1")]
    public void Spec4_6_pair_order_by_ordinal_string_matches_guid_compare_including_high_bit_first_bytes()
    {
        var random = new Random(87);
        var bytes = new byte[16];
        for (var i = 0; i < 20_000; i++)
        {
            random.NextBytes(bytes);
            var a = new Guid(bytes);
            random.NextBytes(bytes);
            if (i % 3 == 0) bytes[3] = (byte)(bytes[3] | 0x80); // 先頭の桁の上位ビットが立つ組を混ぜる
            var b = new Guid(bytes);
            if (a == b) continue;
            var (low, high) = PatientPair.Order(new PatientId(a), new PatientId(b));
            Assert.True(low.Value.CompareTo(high.Value) < 0);
        }
    }

    // ---- NFR-014 の2：患者を指す項目に素の string・Guid・long を使わない ----

    [Fact]
    [Trait("Req", "NFR-014-2")]
    public void NFR014_2_public_patient_api_does_not_pass_patients_as_raw_string_guid_or_long()
    {
        var assembly = typeof(PatientsModule).Assembly;
        var problems = new List<string>();
        foreach (var type in assembly.GetExportedTypes())
        {
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                Check($"{type.Name}.{property.Name}", property.Name, property.PropertyType);
            }

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                foreach (var parameter in method.GetParameters())
                {
                    Check($"{type.Name}.{method.Name}({parameter.Name})", parameter.Name ?? string.Empty, parameter.ParameterType);
                }
            }
        }

        // 患者を指す口の形（エンドポイントの引数）も同じ：パスの患者は PatientId で受ける。
        var endpoints = assembly.GetType("Zero.Modules.Patients.PatientEndpoints")!;
        foreach (var method in endpoints.GetMethods(BindingFlags.NonPublic | BindingFlags.Static))
        {
            foreach (var parameter in method.GetParameters())
            {
                Check($"PatientEndpoints.{method.Name}({parameter.Name})", parameter.Name ?? string.Empty, parameter.ParameterType);
            }
        }

        Assert.Empty(problems);

        void Check(string where, string name, Type type)
        {
            if (!name.Contains("patient", StringComparison.OrdinalIgnoreCase)) return;
            foreach (var t in Unwrap(type))
            {
                if (t == typeof(string) || t == typeof(Guid) || t == typeof(long))
                {
                    problems.Add($"{where}：{t.Name}");
                }
            }
        }
    }

    private static IEnumerable<Type> Unwrap(Type type)
    {
        if (type.IsByRef || type.HasElementType)
        {
            foreach (var t in Unwrap(type.GetElementType()!)) yield return t;
            yield break;
        }

        yield return type;
        if (type.IsGenericType)
        {
            foreach (var arg in type.GetGenericArguments())
                foreach (var t in Unwrap(arg)) yield return t;
        }
    }

    [Fact]
    [Trait("Req", "NFR-014-2")]
    public void NFR014_2_the_unwrap_check_finds_raw_types_inside_collections_and_nullables()
    {
        Assert.Contains(typeof(Guid), Unwrap(typeof(IReadOnlyList<Guid?>)));
        Assert.Contains(typeof(string), Unwrap(typeof(Dictionary<string, int>)));
        Assert.Contains(typeof(long), Unwrap(typeof(long[])));
    }
}
