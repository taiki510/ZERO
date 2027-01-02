using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Patients;

/// <summary>
/// 職員が見て、口頭で伝え、入力する患者番号（ADR-0022、docs/specs/patients.md 3.1節）。医療機関ごとの連番の本体の後ろに、
/// Damm 方式の検査用の数字を1桁足したもの。検査を通らない値と 0 以下は作れない。JSON は文字列で読み書きする。
/// 数としての大小や足し算は見せない。
/// </summary>
[JsonConverter(typeof(PatientNumberJsonConverter))]
public readonly record struct PatientNumber
{
    /// <summary>検査を通らない値・0 以下は <see cref="ArgumentOutOfRangeException"/>。</summary>
    public PatientNumber(long value)
    {
        if (value <= 0 || !Damm.IsValid(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), "患者番号の検査用の数字が合いません。");
        }

        Value = value;
    }

    internal long Value { get; }

    /// <summary>連番の本体から患者番号を作る（本体 × 10 + 検査用の数字）。</summary>
    internal static PatientNumber FromBody(long body)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(body, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(body, (long.MaxValue / 10) - 1);
        return new PatientNumber((body * 10) + Damm.CheckDigit(body));
    }

    /// <summary>
    /// 入力を読む。全角の数字は半角に、空白とハイフンは除き、先頭の 0 は無視する（Damm は先頭の 0 で検査用の数字が変わらない）。
    /// 数字以外、空、桁あふれ、0、検査用の数字の誤りは false。
    /// </summary>
    public static bool TryParse(string? text, out PatientNumber result)
    {
        result = default;
        if (text is null)
        {
            return false;
        }

        var normalized = text.Normalize(System.Text.NormalizationForm.FormKC);
        var digits = new System.Text.StringBuilder();
        foreach (var c in normalized)
        {
            if (c is ' ' or '-' or '　')
            {
                continue;
            }

            if (c is < '0' or > '9')
            {
                return false;
            }

            if (digits.Length == 0 && c == '0')
            {
                continue;
            }

            digits.Append(c);
        }

        if (digits.Length is 0 or > 18 || !long.TryParse(digits.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        if (value <= 0 || !Damm.IsValid(value))
        {
            return false;
        }

        result = new PatientNumber(value);
        return true;
    }

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

internal sealed class PatientNumberJsonConverter : JsonConverter<PatientNumber>
{
    public override PatientNumber Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && PatientNumber.TryParse(reader.GetString(), out var number)
            ? number
            : throw new JsonException("患者番号の形が正しくありません。");

    public override void Write(Utf8JsonWriter writer, PatientNumber value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.ToString());
    }
}

/// <summary>Damm 方式の検査用の数字（docs/specs/patients.md 3.1節）。1桁の誤りと隣り合う2桁の入れ替えをすべて見つける。</summary>
internal static class Damm
{
    // Damm の原典の、位数10の全反対称な準群の表（H. M. Damm, 2004）。
    private static readonly byte[,] Table =
    {
        { 0, 3, 1, 7, 5, 9, 8, 6, 4, 2 },
        { 7, 0, 9, 2, 1, 5, 4, 8, 6, 3 },
        { 4, 2, 0, 6, 8, 7, 1, 3, 5, 9 },
        { 1, 7, 5, 0, 9, 8, 3, 4, 2, 6 },
        { 6, 1, 2, 3, 0, 4, 5, 9, 7, 8 },
        { 3, 6, 7, 4, 2, 0, 9, 5, 8, 1 },
        { 5, 8, 6, 9, 7, 2, 0, 1, 3, 4 },
        { 8, 9, 4, 5, 3, 6, 2, 0, 1, 7 },
        { 9, 4, 3, 8, 6, 1, 7, 2, 0, 5 },
        { 2, 5, 8, 1, 4, 3, 6, 7, 9, 0 },
    };

    private static int Interim(long value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        var interim = 0;
        foreach (var c in text)
        {
            interim = Table[interim, c - '0'];
        }

        return interim;
    }

    public static int CheckDigit(long body) => Interim(body);

    public static bool IsValid(long number) => number >= 0 && Interim(number) == 0;
}

/// <summary>性別（FHIR の AdministrativeGender と同じ符号。docs/specs/patients.md 4.3節）。<see cref="Unknown"/> は職員が明示して選ぶ値。</summary>
public enum Sex
{
    Male,
    Female,
    Other,
    Unknown,
}

internal static class SexCodes
{
    public static string Code(Sex sex) => sex switch
    {
        Sex.Male => "male",
        Sex.Female => "female",
        Sex.Other => "other",
        Sex.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(sex)),
    };

    /// <summary>DB に保存した符号を読む（DB の CHECK で一覧の値に限られる）。</summary>
    public static Sex Parse(string code) => TryParse(code, out var sex) ? sex : throw new InvalidOperationException("性別の符号が一覧にありません。");

    public static bool TryParse(string? code, out Sex sex)
    {
        (var ok, sex) = code switch
        {
            "male" => (true, Sex.Male),
            "female" => (true, Sex.Female),
            "other" => (true, Sex.Other),
            "unknown" => (true, Sex.Unknown),
            _ => (false, default),
        };
        return ok;
    }
}

/// <summary>登録する基本情報（検査と正規化の前の入力）。</summary>
public sealed record NewPatient(string? Name, string? NameKana, string? BirthDate, string? Sex, string? PostalCode, string? Address, string? Phone);

/// <summary>候補を見たうえで「別人として登録する」とき、見せた候補（docs/specs/patients.md 5.1節）。</summary>
public sealed record DuplicateDecision(IReadOnlyList<PatientId> CandidatePatientIds);

/// <summary>患者の常時表示などに使う識別情報（docs/specs/patients.md 7.1節）。</summary>
public sealed record PatientBanner(
    PatientId PatientId,
    PatientNumber PatientNumber,
    string Name,
    string NameKana,
    DateOnly BirthDate,
    int Age,
    Sex Sex,
    bool HasSameKana,
    IReadOnlyList<LinkedPatient> ActiveIdentityLinks);

/// <summary>有効な同一人物の疑いの印の相手。</summary>
public sealed record LinkedPatient(PatientId PatientId, PatientNumber PatientNumber);

/// <summary>ある版の基本情報（REQ-208 の3。確定した記録が確定時点の版で読む）。</summary>
public sealed record PatientDemographics(
    PatientId PatientId,
    int Version,
    string Name,
    string NameKana,
    DateOnly BirthDate,
    Sex Sex,
    string? PostalCode,
    string? Address,
    string? Phone);

/// <summary>
/// 患者の実在と識別情報を読む公開の口（読み取りだけ。docs/specs/patients.md 7.1節）。行単位のセキュリティにより、別の医療機関の患者は「いない」。
/// 監査の記録は積まない。患者情報を画面に出すモジュールが、自分の操作として IPatientAccessAudit を呼ぶ。
/// </summary>
public interface IPatientDirectory
{
    Task<bool> ExistsAsync(PatientId id, CancellationToken cancellationToken);

    Task<PatientBanner?> GetBannerAsync(PatientId id, CancellationToken cancellationToken);

    /// <summary>
    /// 複数の患者の識別情報を一度に読む（受付一覧。docs/specs/visit-flow.md 4.2節、#244）。項目は <see cref="GetBannerAsync"/> と同じで、
    /// 患者ごとの今の版から作る。見えない患者（別の医療機関・存在しない）は結果に含めない。
    /// </summary>
    Task<IReadOnlyDictionary<PatientId, PatientBanner>> GetBannersAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken);

    Task<PatientDemographics?> GetDemographicsAsync(PatientId id, int version, CancellationToken cancellationToken);

    Task<int?> GetCurrentDemographicsVersionAsync(PatientId id, CancellationToken cancellationToken);

    /// <summary>
    /// 患者の今の版の読みの鍵と生年月日（docs/specs/billing-link-m3.md 6.4.3。レセコンの受付の患者と照らし合わせるため）。見えない患者は null。
    /// </summary>
    Task<PatientIdentityKey?> GetIdentityKeyAsync(PatientId id, CancellationToken cancellationToken);

    /// <summary>複数の患者の <see cref="GetIdentityKeyAsync"/> を一度に読む（一覧のため）。見えない患者は結果に含めない。</summary>
    Task<IReadOnlyDictionary<PatientId, PatientIdentityKey>> GetIdentityKeysAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken);
}

/// <summary>
/// カナの読みの鍵（REQ-202 の3 の正規化。重複の候補と同じ）。<see cref="PatientReading.TryCreateKey"/> でだけ作る。
/// <see cref="ToString"/> は値を伏せる（患者情報をログ・例外の文に出さない）。
/// </summary>
public readonly record struct PatientReadingKey
{
    internal PatientReadingKey(string value) => Value = value;

    internal string? Value { get; }

    public override string ToString() => "PatientReadingKey(***)";
}

/// <summary>
/// 患者の識別情報の鍵（今の版の読みの鍵・生年月日・性別。読みの鍵と生年月日は欠けうる。性別は orca-adapter.md 4.1、#1636）。<see cref="ToString"/> は値を伏せる。
/// </summary>
public sealed record PatientIdentityKey(PatientReadingKey? Reading, DateOnly? BirthDate, Sex Sex)
{
    public override string ToString() => "PatientIdentityKey(***)";
}

/// <summary>
/// 満年齢の数え方（docs/specs/lab-orders-and-nutrition-requests.md 14.10 の2、#752）。患者の常時表示の年齢（<see cref="PatientBanner.Age"/>）と同じ関数で、
/// 日付を渡して数える。ほかのモジュールが自分で数えると、2月29日生まれの年齢が一覧と常時表示で食い違い、取り違えを疑わせる・見逃させる（HZ-001）。
/// </summary>
public static class PatientAge
{
    /// <summary><paramref name="day"/> の時点の満年齢。2月29日生まれは、うるう年でない年は3月1日に1つ上がる。</summary>
    public static int On(DateOnly birthDate, DateOnly day) => DemographicsInput.Age(birthDate, day);
}

/// <summary>
/// 患者の氏名カナの検証と読みの鍵（docs/specs/billing-link-m3.md 6.4.3）。部品の戻り値の境目の検証と、識別情報の比べの両方がこの1つを使う
/// （規則を BillingLink や部品に写さない）。
/// </summary>
public static class PatientReading
{
    /// <summary>
    /// 外から受け取ったカナから読みの鍵を作る。Patients の氏名カナの検証を通る値で、かつ保存の形の文字（全角のカタカナ・長音・中黒・空白）だけの値に限る。
    /// 半角カナのように互換の読み替え（NFKC）を要する値は鍵を作らない（読み替えた結果で別人と合ってしまう余地を残さず、比べられないとして止める側に倒す。
    /// 画面の入力は読み替えて保存するが、ここは相手の記録の値をそのまま比べる所なので厳しくする）。
    /// </summary>
    public static bool TryCreateKey(string? nameKana, out PatientReadingKey key)
    {
        key = default;
        if (string.IsNullOrEmpty(nameKana))
        {
            return false;
        }

        foreach (var c in nameKana)
        {
            if (c is not ((>= 'ァ' and <= 'ヺ') or 'ー' or '・' or ' ' or '　'))
            {
                return false;
            }
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (DemographicsInput.NormalizeKana(nameKana, "nameKana", errors) is not { } normalized)
        {
            return false;
        }

        key = new PatientReadingKey(DemographicsInput.KanaKey(normalized));
        return true;
    }

    /// <summary>2つの鍵が同じ読みか（どちらかが検証を経ていなければ false）。</summary>
    public static bool SameReading(PatientReadingKey a, PatientReadingKey b) =>
        a.Value is not null && b.Value is not null && string.Equals(a.Value, b.Value, StringComparison.Ordinal);
}

/// <summary>
/// 来院の情報（受付のモジュールが実装し、DI に登録する。docs/specs/patients.md 7.2節、#244）。登録がなければ、
/// Patients は visitInfoAvailable を false、最終来院日を null、「受付なし」として扱う。
/// </summary>
public interface IPatientVisitInfo
{
    Task<IReadOnlyDictionary<PatientId, DateOnly?>> GetLastVisitDatesAsync(IReadOnlyCollection<PatientId> patients, CancellationToken cancellationToken);

    Task<bool> HasVisitTodayAsync(PatientId patient, CancellationToken cancellationToken);
}
