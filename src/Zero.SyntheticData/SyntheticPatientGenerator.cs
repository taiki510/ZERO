using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Zero.Modules.Patients;

namespace Zero.SyntheticData;

/// <summary>生成した患者1人（登録の入力と、登録の識別子）。<see cref="ReadingKey"/> は読みの鍵（カナから空白を除いたもの）。</summary>
internal sealed record SyntheticPatient(int Index, PatientRegistrationRequestId RequestId, NewPatient Input, string ReadingKey)
{
    public override string ToString() => $"SyntheticPatient({Index})"; // 患者情報を文字列に出さない
}

/// <summary>
/// 架空患者データの生成（DB を使わない純粋な部品。docs/specs/synthetic-patients.md 5.1・5.2節）。
/// 入力は種と件数で、<c>i</c> 件目は（種、<c>i</c>）から作る乱数の流れで作る。同じ種なら同じ入力と登録の識別子になり、件数を変えても前の件は同じ。
/// 氏名は「架空」で始まる姓、郵便番号は <c>000</c>、住所は「架空県」、電話番号は <c>000-</c> で始める（5.2節の方針）。今日の日付に頼らない。
/// </summary>
internal static class SyntheticPatientGenerator
{
    public const int MaxSeed = int.MaxValue;
    public const int MaxCount = 50_000;

    /// <summary>登録の識別子の規則の版。生成の規則を変えたときは上げる（古い識別子で中身の違う登録を送って 409 にしないため。3.3節）。</summary>
    public const string RuleVersion = "v1";

    /// <summary>手で書いた試験・開発の手引きの患者の読みの鍵（5.1節の予約された読み）。生成する読みの鍵はこれらで始まらない。</summary>
    public static readonly IReadOnlyList<string> ReservedReadingKeys = ["カクウハルコ", "カクウレセタロウ", "カクウベツジロウ", "カクウタロウ"];

    private const int MaxRedraws = 10;

    private static readonly DateOnly BirthMin = new(1930, 1, 1);
    private static readonly DateOnly BirthMax = new(2024, 12, 31);
    private static readonly DateOnly CoreBirthMin = new(1935, 1, 1);
    private static readonly DateOnly CoreBirthMax = new(1985, 12, 31);
    private static readonly int[] LeapYears = [.. Enumerable.Range(BirthMin.Year, BirthMax.Year - BirthMin.Year + 1).Where(DateTime.IsLeapYear)];

    // 姓：「架空」＋1字（漢字、カナの読み、ローマ字）。読みは必ず濁音・半濁音で始める（予約された読みと分けるため）。
    private static readonly (string Kanji, string Kana, string Roman)[] Surnames =
    [
        ("川", "ガワ", "gawa"), ("沢", "ザワ", "zawa"), ("島", "ジマ", "jima"), ("田", "ダ", "da"), ("原", "バラ", "bara"),
        ("橋", "バシ", "bashi"), ("坂", "ザカ", "zaka"), ("塚", "ヅカ", "zuka"), ("崎", "ザキ", "zaki"), ("林", "バヤシ", "bayashi"),
        ("園", "ゾノ", "zono"), ("郷", "ゴウ", "gou"), ("寺", "デラ", "dera"), ("堂", "ドウ", "dou"), ("場", "バ", "ba"),
    ];

    // 名（漢字、カナ）。よくある名。名だけでは人を特定しない。
    private static readonly (string Kanji, string Kana)[] GivenNames =
    [
        ("太郎", "タロウ"), ("次郎", "ジロウ"), ("三郎", "サブロウ"), ("一郎", "イチロウ"), ("健一", "ケンイチ"),
        ("健二", "ケンジ"), ("健太", "ケンタ"), ("大輔", "ダイスケ"), ("翔太", "ショウタ"), ("拓也", "タクヤ"),
        ("誠", "マコト"), ("修", "オサム"), ("進", "ススム"), ("勇", "イサム"), ("茂", "シゲル"),
        ("博", "ヒロシ"), ("実", "ミノル"), ("清", "キヨシ"), ("豊", "ユタカ"), ("正", "タダシ"),
        ("武", "タケシ"), ("学", "マナブ"), ("功", "イサオ"), ("明", "アキラ"), ("浩", "ヒロシ"),
        ("隆", "タカシ"), ("敏夫", "トシオ"), ("和夫", "カズオ"), ("英樹", "ヒデキ"), ("信夫", "ノブオ"),
        ("康夫", "ヤスオ"), ("幸一", "コウイチ"), ("秀夫", "ヒデオ"), ("正雄", "マサオ"), ("義雄", "ヨシオ"),
        ("忠", "タダシ"), ("昭", "アキラ"), ("保", "タモツ"), ("稔", "ミノル"), ("渉", "ワタル"),
        ("悟", "サトル"), ("聡", "サトシ"), ("剛", "ツヨシ"), ("徹", "トオル"), ("亮", "リョウ"),
        ("蓮", "レン"), ("陸", "リク"), ("悠真", "ユウマ"), ("颯太", "ソウタ"), ("優", "ユウ"),
        ("花子", "ハナコ"), ("春子", "ハルコ"), ("夏子", "ナツコ"), ("秋子", "アキコ"), ("冬子", "フユコ"),
        ("花", "ハナ"), ("桜", "サクラ"), ("美咲", "ミサキ"), ("愛", "アイ"), ("恵", "メグミ"),
        ("幸子", "サチコ"), ("和子", "カズコ"), ("芳子", "ヨシコ"), ("洋子", "ヨウコ"), ("京子", "キョウコ"),
        ("久美子", "クミコ"), ("由美子", "ユミコ"), ("美智子", "ミチコ"), ("恵子", "ケイコ"), ("節子", "セツコ"),
        ("百合子", "ユリコ"), ("昭子", "アキコ"), ("文子", "フミコ"), ("貞子", "サダコ"), ("静子", "シズコ"),
        ("陽子", "ヨウコ"), ("真理子", "マリコ"), ("裕子", "ユウコ"), ("智子", "トモコ"), ("典子", "ノリコ"),
        ("直美", "ナオミ"), ("麻衣", "マイ"), ("彩", "アヤ"), ("結衣", "ユイ"), ("凛", "リン"),
        ("葵", "アオイ"), ("楓", "カエデ"), ("紬", "ツムギ"), ("陽菜", "ヒナ"), ("莉子", "リコ"),
        ("栄子", "エイコ"), ("雅子", "マサコ"), ("敬子", "ケイコ"), ("里美", "サトミ"), ("千代", "チヨ"),
        ("ミキ", "ミキ"), ("ヒロ", "ヒロ"), ("ユキ", "ユキ"), ("アキ", "アキ"), ("ナオ", "ナオ"),
    ];

    // 性別に合う名の候補（男性の名50、女性の名45、どちらにも使える名5。男女の名が画面で食い違わないようにする。性別 other・unknown は全部から）。
    private const int MaleGivenCount = 50;
    private const int NeutralGivenCount = 5;
    private static readonly (string Kanji, string Kana)[] MaleGivenNames = [.. GivenNames[..MaleGivenCount], .. GivenNames[^NeutralGivenCount..]];
    private static readonly (string Kanji, string Kana)[] FemaleGivenNames = [.. GivenNames[MaleGivenCount..^NeutralGivenCount], .. GivenNames[^NeutralGivenCount..]];

    // 英字の氏名の形（名の英字、カナ）。
    private static readonly (string Latin, string Kana)[] LatinMaleGivenNames =
        [("John", "ジョン"), ("David", "デイビッド"), ("Michael", "マイケル"), ("James", "ジェームズ"), ("Robert", "ロバート")];

    private static readonly (string Latin, string Kana)[] LatinFemaleGivenNames =
        [("Emily", "エミリー"), ("Mary", "メアリー"), ("Anna", "アンナ"), ("Sarah", "サラ"), ("Linda", "リンダ")];

    private static readonly (string Latin, string Kana)[] LatinGivenNames = [.. LatinMaleGivenNames, .. LatinFemaleGivenNames];

    /// <summary>登録の識別子。<c>SHA-256("zero-synthetic-patients/v1/" + 種 + "/" + i)</c> の先頭16バイトから作る（UUID の版8・変種の印を立てる。3.3節）。</summary>
    public static PatientRegistrationRequestId RequestIdFor(int seed, int index)
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"zero-synthetic-patients/{RuleVersion}/{seed}/{index}");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new PatientRegistrationRequestId(new Guid(bytes, bigEndian: true));
    }

    /// <summary>種と件数から、<paramref name="count"/> 人を順に作る。範囲の外は <see cref="ArgumentOutOfRangeException"/>。</summary>
    public static IEnumerable<SyntheticPatient> Generate(int seed, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seed);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxCount);
        return GenerateCore(seed, count);
    }

    private static IEnumerable<SyntheticPatient> GenerateCore(int seed, int count)
    {
        var used = new HashSet<(string Key, DateOnly Birth)>();
        for (var i = 0; i < count; i++)
        {
            var random = SplitMix64.ForItem(seed, i);
            for (var attempt = 0; ; attempt++)
            {
                var (input, key, birth) = Draw(ref random);
                if (used.Add((key, birth)))
                {
                    yield return new SyntheticPatient(i, RequestIdFor(seed, i), input, key);
                    break;
                }

                if (attempt + 1 >= MaxRedraws)
                {
                    throw new InvalidOperationException("同じ読みと生年月日の組を引き直しても重なりが解けませんでした。");
                }
            }
        }
    }

    private static (NewPatient Input, string Key, DateOnly Birth) Draw(ref SplitMix64 random)
    {
        var sex = random.Percent() switch { < 49 => "male", < 98 => "female", 98 => "other", _ => "unknown" };
        var pool = sex switch { "male" => MaleGivenNames, "female" => FemaleGivenNames, _ => GivenNames };
        var latinPool = sex switch { "male" => LatinMaleGivenNames, "female" => LatinFemaleGivenNames, _ => LatinGivenNames };
        var surname = Surnames[random.Next(Surnames.Length)];
        var given = pool[random.Next(pool.Length)];
        var form = random.Percent();
        string name, kana;
        if (form < 3)
        {
            (name, kana) = ($"架空{surname.Kanji}{given.Kanji}", $"カクウ{surname.Kana}{given.Kana}");
        }
        else if (form < 5)
        {
            var second = pool[random.Next(pool.Length)];
            (name, kana) = ($"架空{surname.Kanji}　{given.Kanji}　{second.Kanji}", $"カクウ{surname.Kana}　{given.Kana}　{second.Kana}");
        }
        else if (form < 7)
        {
            var second = pool[random.Next(pool.Length)];
            (name, kana) = ($"架空{surname.Kanji}　{given.Kanji}・{second.Kanji}", $"カクウ{surname.Kana}　{given.Kana}・{second.Kana}");
        }
        else if (form < 9)
        {
            var latin = latinPool[random.Next(latinPool.Length)];
            (name, kana) = ($"{latin.Latin} Kakuu{surname.Roman}", $"{latin.Kana}　カクウ{surname.Kana}");
        }
        else
        {
            (name, kana) = ($"架空{surname.Kanji}　{given.Kanji}", $"カクウ{surname.Kana}　{given.Kana}");
        }

        var birth = DrawBirthDate(ref random);
        var postal = random.Percent() < 90 ? "000" + random.Next(10_000).ToString("D4", CultureInfo.InvariantCulture) : null;
        var address = random.Percent() < 90
            ? string.Create(CultureInfo.InvariantCulture, $"架空県架空市架空町{1 + random.Next(9)}-{1 + random.Next(20)}-{1 + random.Next(30)}")
            : null;
        var phone = random.Percent() < 80
            ? string.Create(CultureInfo.InvariantCulture, $"000-{random.Next(10_000):D4}-{random.Next(10_000):D4}")
            : null;

        var key = kana.Replace("　", string.Empty, StringComparison.Ordinal);
        var input = new NewPatient(name, kana, birth.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), sex, postal, address, phone);
        return (input, key, birth);
    }

    private static DateOnly DrawBirthDate(ref SplitMix64 random)
    {
        var roll = random.Percent();
        if (roll < 2)
        {
            return new DateOnly(LeapYears[random.Next(LeapYears.Length)], 2, 29); // 2月29日生まれ（試験の落ちやすい形）
        }

        var (low, high) = roll < 72 ? (CoreBirthMin, CoreBirthMax) : (BirthMin, BirthMax);
        return DateOnly.FromDayNumber(low.DayNumber + random.Next(high.DayNumber - low.DayNumber + 1));
    }
}
