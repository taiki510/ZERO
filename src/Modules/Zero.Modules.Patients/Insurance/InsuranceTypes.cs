using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Patients;

// 保険の記録の公開の型（docs/specs/insurance.md 4.5・7.1節。NFR-014 の2）。M3-01（受付）・M3-12（処方箋）・INS-2（会計連携の組合せの対応）が使う。
// どの値の型も構築子と TryParse で 4.2節の値の決まりを確かめ、通らない値を作れない。JSON は文字列で読み書きする。

/// <summary>保険の件の ID（patients.insurance の行）。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<InsuranceId>))]
public readonly record struct InsuranceId : IGuidIdentifier<InsuranceId>
{
    public InsuranceId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(InsuranceId));

    public Guid Value { get; }

    public static InsuranceId From(Guid value) => new(value);

    public static bool TryParse(string? text, out InsuranceId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>保険の件の版の行の ID（patients.insurance_version の行）。版の番号ではない（番号は件をまたいで重なる）。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<InsuranceVersionId>))]
public readonly record struct InsuranceVersionId : IGuidIdentifier<InsuranceVersionId>
{
    public InsuranceVersionId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(InsuranceVersionId));

    public Guid Value { get; }

    public static InsuranceVersionId From(Guid value) => new(value);

    public static bool TryParse(string? text, out InsuranceVersionId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>保険の種類。主保険（医療保険）か公費負担医療か。件の同一性に持ち、訂正では変えられない。</summary>
public enum InsuranceKind
{
    /// <summary>医療保険（健康保険・国民健康保険・後期高齢者医療など）。</summary>
    Medical,

    /// <summary>公費負担医療。</summary>
    PublicExpense,
}

/// <summary>主保険の本人・家族の別。</summary>
public enum InsuredRelationship
{
    /// <summary>本人（被保険者）。</summary>
    Insured,

    /// <summary>家族（被扶養者）。</summary>
    Dependent,
}

/// <summary>確かめた方法（4.3節。施設ごとに増やさない）。</summary>
public enum InsuranceVerificationMethod
{
    /// <summary>電子資格確認（オンライン資格確認の結果を見た）。</summary>
    OnlineQualification,

    /// <summary>資格確認書の提示。</summary>
    QualificationCertificate,

    /// <summary>被保険者証の提示。</summary>
    InsuranceCard,

    /// <summary>公費の受給者証の提示。</summary>
    RecipientCertificate,

    /// <summary>その他。</summary>
    Other,
}

/// <summary>保険の値の型が共有する、数字の番号の整え方（4.2節の値の決まり）。</summary>
internal static class InsuranceDigits
{
    /// <summary>全角数字を半角にし、空白（半角・全角）とハイフンの類を除く。数字以外が残れば null。</summary>
    public static string? Normalize(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= '0' and <= '9')
            {
                builder.Append(c);
            }
            else if (c is >= '０' and <= '９')
            {
                builder.Append((char)('0' + (c - '０')));
            }
            else if (c is ' ' or '　' or '-' or '－' or '‐' or '−' or '‑')
            {
                // 区切りとして除く
            }
            else
            {
                return null;
            }
        }

        return builder.ToString();
    }

    /// <summary>保存の形（半角数字だけ）で、決まった桁数のどれかか。</summary>
    public static bool IsDigits(string? value, params int[] lengths) =>
        value is not null && lengths.Contains(value.Length) && value.All(char.IsAsciiDigit);
}

/// <summary>保険者番号（6桁か8桁の数字。数として扱わず、先頭の 0 を落とさない）。検証番号の規則は確かめない（insurance.md 12節の2）。</summary>
[JsonConverter(typeof(InsurerNumberJsonConverter))]
public readonly record struct InsurerNumber
{
    /// <summary>保存の形（6桁か8桁の半角数字）でなければ <see cref="ArgumentException"/>。</summary>
    public InsurerNumber(string value)
    {
        if (!InsuranceDigits.IsDigits(value, 6, 8))
        {
            throw new ArgumentException("保険者番号は6桁か8桁の数字です。", nameof(value));
        }

        Value = value;
    }

    public string Value { get; }

    /// <summary>入力を読む（全角数字を半角に、空白・ハイフンを除く）。6桁か8桁の数字にならなければ false。</summary>
    public static bool TryParse(string? text, out InsurerNumber result)
    {
        var digits = InsuranceDigits.Normalize(text);
        result = InsuranceDigits.IsDigits(digits, 6, 8) ? new InsurerNumber(digits!) : default;
        return result.Value is not null;
    }

    public override string ToString() => Value;
}

/// <summary>公費負担者番号（8桁の数字）。保険者番号と型を分け、取り違えをコンパイルで止める。</summary>
[JsonConverter(typeof(PublicExpensePayerNumberJsonConverter))]
public readonly record struct PublicExpensePayerNumber
{
    public PublicExpensePayerNumber(string value)
    {
        if (!InsuranceDigits.IsDigits(value, 8))
        {
            throw new ArgumentException("公費負担者番号は8桁の数字です。", nameof(value));
        }

        Value = value;
    }

    public string Value { get; }

    public static bool TryParse(string? text, out PublicExpensePayerNumber result)
    {
        var digits = InsuranceDigits.Normalize(text);
        result = InsuranceDigits.IsDigits(digits, 8) ? new PublicExpensePayerNumber(digits!) : default;
        return result.Value is not null;
    }

    public override string ToString() => Value;
}

/// <summary>公費の受給者番号（7桁の数字）。</summary>
[JsonConverter(typeof(PublicExpenseRecipientNumberJsonConverter))]
public readonly record struct PublicExpenseRecipientNumber
{
    public PublicExpenseRecipientNumber(string value)
    {
        if (!InsuranceDigits.IsDigits(value, 7))
        {
            throw new ArgumentException("受給者番号は7桁の数字です。", nameof(value));
        }

        Value = value;
    }

    public string Value { get; }

    public static bool TryParse(string? text, out PublicExpenseRecipientNumber result)
    {
        var digits = InsuranceDigits.Normalize(text);
        result = InsuranceDigits.IsDigits(digits, 7) ? new PublicExpenseRecipientNumber(digits!) : default;
        return result.Value is not null;
    }

    public override string ToString() => Value;
}

internal sealed class InsurerNumberJsonConverter : JsonConverter<InsurerNumber>
{
    public override InsurerNumber Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && InsuranceDigits.IsDigits(reader.GetString(), 6, 8) ? new InsurerNumber(reader.GetString()!) : throw new JsonException("保険者番号の形が正しくありません。");

    public override void Write(Utf8JsonWriter writer, InsurerNumber value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}

internal sealed class PublicExpensePayerNumberJsonConverter : JsonConverter<PublicExpensePayerNumber>
{
    public override PublicExpensePayerNumber Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && InsuranceDigits.IsDigits(reader.GetString(), 8) ? new PublicExpensePayerNumber(reader.GetString()!) : throw new JsonException("公費負担者番号の形が正しくありません。");

    public override void Write(Utf8JsonWriter writer, PublicExpensePayerNumber value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}

internal sealed class PublicExpenseRecipientNumberJsonConverter : JsonConverter<PublicExpenseRecipientNumber>
{
    public override PublicExpenseRecipientNumber Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && InsuranceDigits.IsDigits(reader.GetString(), 7) ? new PublicExpenseRecipientNumber(reader.GetString()!) : throw new JsonException("受給者番号の形が正しくありません。");

    public override void Write(Utf8JsonWriter writer, PublicExpenseRecipientNumber value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}

/// <summary>有効期間（開始日・終了日。どちらも任意。終了日はその日を含む）。開始 ≦ 終了を構築子で確かめる。</summary>
public readonly record struct InsuranceValidityPeriod
{
    /// <summary>開始日が終了日より後なら <see cref="ArgumentException"/>。</summary>
    public InsuranceValidityPeriod(DateOnly? from, DateOnly? to)
    {
        if (from is { } f && to is { } t && f > t)
        {
            throw new ArgumentException("有効期間の開始日が終了日より後です。", nameof(from));
        }

        From = from;
        To = to;
    }

    public DateOnly? From { get; }

    public DateOnly? To { get; }
}

/// <summary>ある日が有効期間の内か外か（7.1節）。</summary>
public enum InsuranceValidityStatus
{
    /// <summary>期間内。</summary>
    Within,

    /// <summary>開始日より前。</summary>
    NotYetValid,

    /// <summary>終了日より後。</summary>
    Expired,

    /// <summary>開始日・終了日とも記録がない。</summary>
    Unspecified,
}

/// <summary>期間の内外の判定の規則（7.1節）。受付・処方箋・画面で別々に書かず、ここに1つだけ置く（画面には同じ規則を写し、同じ表の試験を置く）。</summary>
public static class InsuranceValidity
{
    /// <summary>
    /// <paramref name="date"/> が期間の内か外か。開始日ちょうど・終了日ちょうどは期間内。開始日だけ・終了日だけのときは、ある方だけで判定する。
    /// どちらもなければ <see cref="InsuranceValidityStatus.Unspecified"/>。
    /// </summary>
    public static InsuranceValidityStatus On(InsuranceValidityPeriod period, DateOnly date)
    {
        if (period.From is null && period.To is null)
        {
            return InsuranceValidityStatus.Unspecified;
        }

        if (period.From is { } from && date < from)
        {
            return InsuranceValidityStatus.NotYetValid;
        }

        return period.To is { } to && date > to ? InsuranceValidityStatus.Expired : InsuranceValidityStatus.Within;
    }
}

/// <summary>保険の件の版（版の行のすべての項目。番号は専用の型）。主保険なら主保険の項目だけ、公費なら公費の項目だけに値がある。</summary>
public sealed record PatientInsuranceVersion(
    InsuranceVersionId VersionId,
    InsuranceId InsuranceId,
    PatientId PatientId,
    InsuranceKind Kind,
    int Version,
    string ChangeKind,
    bool Retracted,
    InsurerNumber? InsurerNumber,
    string? InsuredSymbol,
    string? InsuredNumber,
    string? InsuredBranch,
    InsuredRelationship? InsuredRelationship,
    PublicExpensePayerNumber? PayerNumber,
    PublicExpenseRecipientNumber? RecipientNumber,
    InsuranceValidityPeriod ValidityPeriod,
    DateTimeOffset RecordedAt,
    StaffId RecordedBy);

/// <summary>最後に確かめた日と方法（その件の確かめの記録の最も新しい行）。</summary>
public sealed record InsuranceLastVerification(DateOnly VerifiedOn, InsuranceVerificationMethod Method, DateTimeOffset RecordedAt, StaffId RecordedBy);

/// <summary>保険の件（件の ID、患者、種類、今の版、最後の確かめ）。</summary>
public sealed record PatientInsurance(InsuranceId InsuranceId, PatientId PatientId, InsuranceKind Kind, PatientInsuranceVersion CurrentVersion, InsuranceLastVerification? LastVerification);

/// <summary>版の確かめの結果（7.1節の CheckVersionsAsync）。その患者の版でないものは結果の辞書に入らない。</summary>
public sealed record InsuranceVersionCheck(InsuranceVersionId VersionId, InsuranceId InsuranceId, InsuranceKind Kind, bool IsCurrent, bool InsuranceRetracted);

/// <summary>
/// 件の今の版の頭（ListHeadsAsync の結果）。番号などの中身は持たない（会計連携の確かめ待ちの一覧が、対応づけた版と比べるためだけに使う。insurance.md 9.3節、#611）。
/// </summary>
public sealed record InsuranceHead(InsuranceId InsuranceId, PatientId PatientId, InsuranceKind Kind, InsuranceVersionId CurrentVersionId, bool Retracted);

/// <summary>
/// 保険の公開の読みの口（7.1節）。読み取りだけ。行単位のセキュリティにより別の医療機関のものは「ない」。監査の記録を積まない
/// （患者情報を画面に出すモジュールが、自分の操作として IPatientAccessAudit を呼ぶ）。
/// どのメソッドも <see cref="PatientId"/> と組で受け、組が合わなければ「ない」と同じに返す（件の ID だけ・版の ID だけで引くメソッドを作らない）。
/// </summary>
public interface IPatientInsuranceDirectory
{
    /// <summary>有効な件（今の版が取り消されていない件）の今の版と最後の確かめ。主保険・公費の順、その中で記録した順。</summary>
    Task<IReadOnlyList<PatientInsurance>> ListActiveAsync(PatientId patient, CancellationToken cancellationToken);

    /// <summary>件。その患者の件でなければ null。取り消した件も返す（今の版の Retracted で分かる）。</summary>
    Task<PatientInsurance?> GetAsync(PatientId patient, InsuranceId insurance, CancellationToken cancellationToken);

    /// <summary>版の行の ID で版を引く。その患者の版でなければ null。</summary>
    Task<PatientInsuranceVersion?> GetVersionAsync(PatientId patient, InsuranceVersionId version, CancellationToken cancellationToken);

    /// <summary>版ごとに「件の種類」「今の版か」「件が取り消し済みか」を返す。その患者の版でないものは辞書に入らない。</summary>
    Task<IReadOnlyDictionary<InsuranceVersionId, InsuranceVersionCheck>> CheckVersionsAsync(PatientId patient, IReadOnlyCollection<InsuranceVersionId> versions, CancellationToken cancellationToken);

    /// <summary>
    /// 指定した患者たちの、すべての件（取り消した件を含む）の今の版の頭。患者の指定のない件は返さない（件の ID だけで引く口にしない）。
    /// 会計連携の確かめ待ちの一覧（insurance.md 9.3節の「古くなった対応」「どの対応にも入っていない件」。#611）が、患者ごとに呼ばずにまとめて読むため。
    /// </summary>
    Task<IReadOnlyList<InsuranceHead>> ListHeadsAsync(IReadOnlyCollection<PatientId> patients, CancellationToken cancellationToken);
}

/// <summary>確かめの記録の結果。</summary>
public enum InsuranceVerificationOutcome
{
    /// <summary>行を足した。</summary>
    Recorded,

    /// <summary>同じ要求の識別子・同じ中身の行が既にあった（足していない）。</summary>
    AlreadyRecorded,

    /// <summary>件がない、またはその患者の件でない。</summary>
    NotFound,

    /// <summary>件が取り消されている。</summary>
    InsuranceRetracted,

    /// <summary>同じ要求の識別子が別の中身・別の職員で使われている。</summary>
    RequestIdReused,

    /// <summary>確かめた日が今日（医療機関の地域）より後。</summary>
    FutureDate,
}

/// <summary>確かめの記録の結果と、行の ID（足した・既にあったときだけ）。</summary>
public sealed record InsuranceVerificationResult(InsuranceVerificationOutcome Outcome, Guid? VerificationId);

/// <summary>
/// 保険の確かめの記録を書く口（3.3・7.1節。M3-01 が使うかを決める）。呼ぶ側の作業の単位（トランザクション）に乗り、コミットしない。
/// 操作の権限を確かめない：呼ぶ側のエンドポイントが確かめる（insurance.record も求めることを既定とする）。
/// </summary>
public interface IPatientInsuranceVerificationRecorder
{
    Task<InsuranceVerificationResult> RecordAsync(PatientId patient, InsuranceId insurance, DateOnly verifiedOn, InsuranceVerificationMethod method, Guid requestId, CancellationToken cancellationToken);
}
