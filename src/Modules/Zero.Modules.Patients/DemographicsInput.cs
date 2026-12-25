using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zero.Modules.Patients;

/// <summary>検査と正規化を済ませた基本情報（docs/specs/patients.md 4.3節の保存の形）。</summary>
internal sealed record Demographics(string Name, string NameKana, string NameKanaKey, DateOnly BirthDate, Sex Sex, string? PostalCode, string? Address, string? Phone)
{
    public bool SameIdentity(Demographics other) =>
        Name == other.Name && NameKanaKey == other.NameKanaKey && NameKana == other.NameKana && BirthDate == other.BirthDate && Sex == other.Sex;

    public bool SameContact(Demographics other) => PostalCode == other.PostalCode && Address == other.Address && Phone == other.Phone;

    /// <summary>前の版と違う項目の名前（API の項目名）。</summary>
    public List<string> ChangedFrom(Demographics previous)
    {
        var changed = new List<string>();
        if (Name != previous.Name) changed.Add("name");
        if (NameKana != previous.NameKana) changed.Add("nameKana");
        if (BirthDate != previous.BirthDate) changed.Add("birthDate");
        if (Sex != previous.Sex) changed.Add("sex");
        if (PostalCode != previous.PostalCode) changed.Add("postalCode");
        if (Address != previous.Address) changed.Add("address");
        if (Phone != previous.Phone) changed.Add("phone");
        return changed;
    }
}

/// <summary>
/// 基本情報の境界の検査と正規化（docs/specs/patients.md 4.3・5.2節）。誤りの文は決まった文だけで、入力の値を含めない。
/// </summary>
internal static partial class DemographicsInput
{
    public const string InvalidCharacters = "使えない文字が含まれています";

    /// <summary>生年月日の下限（DB の CHECK と同じ）。</summary>
    public static readonly DateOnly MinBirthDate = new(1870, 1, 1);

    private static readonly TimeZoneInfo ClinicTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    /// <summary>医療機関の地域の今日（M2 では Asia/Tokyo に固定。10節）。</summary>
    public static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), ClinicTimeZone).DateTime);

    /// <summary>満年齢。2月29日生まれは、うるう年でない年は3月1日に1つ上がる（日付で数える）。</summary>
    public static int Age(DateOnly birthDate, DateOnly today)
    {
        var age = today.Year - birthDate.Year;
        var birthdayThisYear = birthDate.Month == 2 && birthDate.Day == 29 && !DateTime.IsLeapYear(today.Year)
            ? new DateOnly(today.Year, 3, 1)
            : new DateOnly(today.Year, birthDate.Month, birthDate.Day);
        return today < birthdayThisYear ? age - 1 : age;
    }

    /// <summary>入力を検査して保存の形にする。誤りは項目ごとに <paramref name="errors"/> に入れ、null を返す。</summary>
    public static Demographics? Validate(NewPatient input, DateOnly today, Dictionary<string, string[]> errors)
    {
        var name = NormalizeName(input.Name, errors);
        var kana = NormalizeKana(input.NameKana, "nameKana", errors);
        var birth = ParseBirthDate(input.BirthDate, today, errors);
        Sex sex = default;
        if (!SexCodes.TryParse(input.Sex, out sex))
        {
            errors["sex"] = ["性別を選んでください"];
        }

        var postal = NormalizePostalCode(input.PostalCode, errors);
        var address = NormalizeOptionalText(input.Address, "address", 200, errors);
        var phone = NormalizePhone(input.Phone, "phone", errors);
        if (errors.Count > 0 || name is null || kana is null || birth is null)
        {
            return null;
        }

        return new Demographics(name, kana, KanaKey(kana), birth.Value, sex, postal, address, phone);
    }

    /// <summary>書式の文字（Cf）・対になっていないサロゲート・制御文字（Cc。<paramref name="allowNewline"/> なら改行だけ許す）を含むか。</summary>
    public static bool HasForbiddenCharacters(string text, bool allowNewline = false)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    return true;
                }

                if (Rune.GetUnicodeCategory(new Rune(c, text[i + 1])) == UnicodeCategory.Format)
                {
                    return true;
                }

                i++;
                continue;
            }

            if (char.IsLowSurrogate(c))
            {
                return true;
            }

            var category = char.GetUnicodeCategory(c);
            if (category == UnicodeCategory.Format)
            {
                return true;
            }

            if (category == UnicodeCategory.Control && !(allowNewline && c is '\n' or '\r'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 保存の形の文字か（取り込みが、画面から入る値と同じ形だけを受けるための確かめ。書き直さず、違えば拒む）：前後の半角・全角の空白を除いた1文字以上で、
    /// 空白の文字だけでなく、共通の拒否（<see cref="HasForbiddenCharacters"/>）に当たらず、<paramref name="max"/> 文字（スカラー値）以内。
    /// 画面からの入口（BackgroundInput.Optional）と同じ決まり。
    /// </summary>
    public static bool IsStoredText(string text, int max) =>
        !string.IsNullOrWhiteSpace(text) && text.Trim(' ', '　') == text && !HasForbiddenCharacters(text) && Length(text) <= max;

    /// <summary>保存の形の理由か：<see cref="NormalizeReason"/> を通した後の形（500文字まで。改行は許すが、前後の空白と改行はない）。</summary>
    public static bool IsStoredReason(string text) =>
        !string.IsNullOrWhiteSpace(text) && text.Trim(' ', '　', '\n', '\r') == text && !HasForbiddenCharacters(text, allowNewline: true) && Length(text) <= 500;

    private static int Length(string text) => text.EnumerateRunes().Count();

    /// <summary>前後の空白を除き、続く空白（半角・全角）を全角の空白1つにまとめる。</summary>
    private static string CollapseSpaces(string text) => Spaces().Replace(text.Trim(' ', '　'), "　");

    public static string? NormalizeName(string? value, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim(' ', '　').Length == 0)
        {
            errors["name"] = ["氏名を入れてください"];
            return null;
        }

        if (HasForbiddenCharacters(value))
        {
            errors["name"] = [InvalidCharacters];
            return null;
        }

        var name = CollapseSpaces(value);
        if (Length(name) > 100)
        {
            errors["name"] = ["氏名は100文字以内で入れてください"];
            return null;
        }

        return name;
    }

    /// <summary>カナの保存の形（NFKC の後、前後の空白を除き、続く空白を全角の空白1つに）。カタカナを1字以上含み、カタカナ・長音・中黒・空白だけ。</summary>
    public static string? NormalizeKana(string? value, string field, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrEmpty(value) || value.Trim(' ', '　').Length == 0)
        {
            errors[field] = ["カナを入れてください"];
            return null;
        }

        if (HasForbiddenCharacters(value))
        {
            errors[field] = [InvalidCharacters];
            return null;
        }

        var normalized = CollapseSpaces(value.Normalize(NormalizationForm.FormKC));
        var hasKatakana = false;
        foreach (var c in normalized)
        {
            if (c is >= 'ァ' and <= 'ヺ')
            {
                hasKatakana = true;
            }
            else if (c is not ('ー' or '・' or '　'))
            {
                errors[field] = ["カタカナで入れてください"];
                return null;
            }
        }

        if (!hasKatakana)
        {
            errors[field] = ["カタカナで入れてください"];
            return null;
        }

        if (Length(normalized) > 100)
        {
            errors[field] = ["カナは100文字以内で入れてください"];
            return null;
        }

        return normalized;
    }

    /// <summary>読みの鍵：保存の形のカナから空白をすべて除いたもの（REQ-202 の3）。</summary>
    public static string KanaKey(string storedKana) => storedKana.Replace("　", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);

    public static DateOnly? ParseBirthDate(string? value, DateOnly today, Dictionary<string, string[]> errors, string field = "birthDate")
    {
        if (value is null || !DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || date < MinBirthDate)
        {
            errors[field] = ["生年月日を正しい日付で入れてください"];
            return null;
        }

        if (date > today)
        {
            errors[field] = ["生年月日に今日より後の日付は入れられません"];
            return null;
        }

        return date;
    }

    private static string? NormalizePostalCode(string? value, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (HasForbiddenCharacters(value))
        {
            errors["postalCode"] = [InvalidCharacters];
            return null;
        }

        var digits = Separators().Replace(value.Normalize(NormalizationForm.FormKC), string.Empty);
        if (!PostalPattern().IsMatch(digits))
        {
            errors["postalCode"] = ["郵便番号は7桁の数字で入れてください"];
            return null;
        }

        return digits;
    }

    public static string? NormalizePhone(string? value, string field, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (HasForbiddenCharacters(value))
        {
            errors[field] = [InvalidCharacters];
            return null;
        }

        var phone = PhoneSeparators().Replace(value.Normalize(NormalizationForm.FormKC), string.Empty);
        if (!PhonePattern().IsMatch(phone))
        {
            errors[field] = ["電話番号は数字で入れてください"];
            return null;
        }

        return phone;
    }

    private static string? NormalizeOptionalText(string? value, string field, int max, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (HasForbiddenCharacters(value))
        {
            errors[field] = [InvalidCharacters];
            return null;
        }

        var text = value.Trim(' ', '　');
        if (Length(text) > max)
        {
            errors[field] = [$"{max}文字以内で入れてください"];
            return null;
        }

        return text;
    }

    /// <summary>理由（1〜500文字、改行は許す）。空なら null で、誤りにはしない（必須かどうかは呼ぶ側が決める）。</summary>
    public static string? NormalizeReason(string? value, Dictionary<string, string[]> errors, out bool invalid)
    {
        invalid = false;
        if (string.IsNullOrWhiteSpace(value) || value.Trim(' ', '　', '\n', '\r').Length == 0)
        {
            return null;
        }

        if (HasForbiddenCharacters(value, allowNewline: true))
        {
            errors["reason"] = [InvalidCharacters];
            invalid = true;
            return null;
        }

        var text = value.Trim(' ', '　', '\n', '\r');
        if (Length(text) > 500)
        {
            errors["reason"] = ["理由は500文字以内で入れてください"];
            invalid = true;
            return null;
        }

        return text;
    }

    [GeneratedRegex("[ 　]+")]
    private static partial Regex Spaces();

    [GeneratedRegex("[ 　\\-]")]
    private static partial Regex Separators();

    [GeneratedRegex("^[0-9]{7}$")]
    private static partial Regex PostalPattern();

    [GeneratedRegex("[ 　\\-()]")]
    private static partial Regex PhoneSeparators();

    [GeneratedRegex("^\\+?[0-9]{6,15}$")]
    private static partial Regex PhonePattern();
}
