using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>送信の操作のID（billing_link.submission の行。docs/specs/billing-link.md 4.2）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<BillingSubmissionId>))]
public readonly record struct BillingSubmissionId : IGuidIdentifier<BillingSubmissionId>
{
    public BillingSubmissionId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(BillingSubmissionId));

    public Guid Value { get; }

    public static BillingSubmissionId From(Guid value) => new(value);

    public static BillingSubmissionId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out BillingSubmissionId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>試行のID（billing_link.submission_attempt の行）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<SubmissionAttemptId>))]
public readonly record struct SubmissionAttemptId : IGuidIdentifier<SubmissionAttemptId>
{
    public SubmissionAttemptId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(SubmissionAttemptId));

    public Guid Value { get; }

    public static SubmissionAttemptId From(Guid value) => new(value);

    public static SubmissionAttemptId New() => new(Guid.NewGuid());

    public override string ToString() => Value.ToString();
}

/// <summary>値の型の形の検査（billing-link.md 4.2）。末尾は \z（.NET の $ は末尾の改行の前でも一致するため）。前後の空白を直さずに拒む。</summary>
internal static partial class ReceiptValueShapes
{
    [GeneratedRegex(@"^[0-9A-Za-z]{1,20}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex PatientNumber();

    [GeneratedRegex(@"^[0-9A-Za-z]{1,10}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex DepartmentCode();

    [GeneratedRegex(@"^[0-9A-Za-z]{1,20}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex PhysicianCode();

    [GeneratedRegex(@"^[0-9A-Za-z_-]{1,40}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex VisitRef();

    [GeneratedRegex(@"^[0-9A-Za-z_-]{1,20}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex ErrorCode();

    internal static bool Fits(Regex shape, string? text) => text is not null && shape.IsMatch(text);
}

/// <summary>
/// レセコンの患者番号（英数字1〜20文字。visit-flow.md 4.2・5.3）。<see cref="ToString"/> は値を出さない（ログに患者番号を出さない。billing-link.md 9節）。
/// 値は <see cref="Value"/> でだけ読む。<c>default</c> は「検証を経ていない値」（<see cref="Value"/> が null）。
/// </summary>
public readonly record struct ExternalPatientNumber
{
    private ExternalPatientNumber(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse([NotNullWhen(true)] string? text, out ExternalPatientNumber value)
    {
        value = ReceiptValueShapes.Fits(ReceiptValueShapes.PatientNumber(), text) ? new ExternalPatientNumber(text!) : default;
        return value.Value is not null;
    }

    /// <summary>
    /// 書き方が違うだけの同じ番号か（orca-adapter.md 4.3 の「ゆるい形」：数字だけなら先頭の 0 を除き、英字があれば小文字にそろえて比べる）。
    /// 重なりと壊れた応答を見つけるためだけに使い、ゆるい形は保存も送信もしない。検証を経ていない値は、どの番号とも同じとしない。
    /// </summary>
    public bool IsSameNumberAs(ExternalPatientNumber other) =>
        Value is not null && other.Value is not null && string.Equals(LooseForm(Value), LooseForm(other.Value), StringComparison.Ordinal);

    /// <summary>ゆるい形（4.3）。DB の側の同じ決まりは <see cref="SubmissionLedger.LooseNumberSql"/>。</summary>
    internal static string LooseForm(string value)
    {
        if (!value.All(char.IsAsciiDigit))
        {
            return value.ToLowerInvariant();
        }

        var trimmed = value.TrimStart('0');
        return trimmed.Length == 0 ? "0" : trimmed;
    }

    public override string ToString() => "ExternalPatientNumber(***)";
}

/// <summary>レセコンへ送る診療科の符号（英数字1〜10文字。reception.department の code と同じ制約。M3 で対応表の値に替わる）。</summary>
public readonly record struct ReceiptDepartmentCode
{
    private ReceiptDepartmentCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse([NotNullWhen(true)] string? text, out ReceiptDepartmentCode value)
    {
        value = ReceiptValueShapes.Fits(ReceiptValueShapes.DepartmentCode(), text) ? new ReceiptDepartmentCode(text!) : default;
        return value.Value is not null;
    }

    public override string ToString() => "ReceiptDepartmentCode(***)";
}

/// <summary>
/// レセコンの医師コード（英数字1〜20文字。docs/specs/billing-link-m3.md 5節）。医師・診療科の対応表（billing_link.physician_link）の値で、
/// 来院の送信に必ず付ける（ORCA は医師コードのない受付登録を拒む。ADR-0035 の決定4）。<see cref="ToString"/> は値を出さない。
/// 値は <see cref="Value"/> でだけ読む。<c>default</c> は「検証を経ていない値」（<see cref="Value"/> が null）。
/// </summary>
public readonly record struct ReceiptPhysicianCode
{
    private ReceiptPhysicianCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse([NotNullWhen(true)] string? text, out ReceiptPhysicianCode value)
    {
        value = ReceiptValueShapes.Fits(ReceiptValueShapes.PhysicianCode(), text) ? new ReceiptPhysicianCode(text!) : default;
        return value.Value is not null;
    }

    public override string ToString() => "ReceiptPhysicianCode(***)";
}

/// <summary>相手の受付の識別子（英数字・_・- の1〜40文字）。<see cref="ToString"/> は値を出さない（billing-link.md 9節）。</summary>
public readonly record struct ExternalVisitRef
{
    private ExternalVisitRef(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse([NotNullWhen(true)] string? text, out ExternalVisitRef value)
    {
        value = ReceiptValueShapes.Fits(ReceiptValueShapes.VisitRef(), text) ? new ExternalVisitRef(text!) : default;
        return value.Value is not null;
    }

    public override string ToString() => "ExternalVisitRef(***)";
}

/// <summary>レセコンが返した符号（英数字・_・- の1〜20文字）。文言は持たない。患者の情報を含まないので伏せない。</summary>
public readonly record struct ReceiptErrorCode
{
    private ReceiptErrorCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse([NotNullWhen(true)] string? text, out ReceiptErrorCode value)
    {
        value = ReceiptValueShapes.Fits(ReceiptValueShapes.ErrorCode(), text) ? new ReceiptErrorCode(text!) : default;
        return value.Value is not null;
    }

    public override string ToString() => $"ReceiptErrorCode({Value})";
}

/// <summary>来院の種類。部品の口に Reception の VisitKind を出さない（模擬の相手が Reception の型を使わないため。visit-flow.md 4.1）。</summary>
public enum ReceiptVisitKind
{
    First,
    Return,
}

/// <summary>結果が分からない原因（billing-link.md 4.2・5.2）。</summary>
public enum UnknownCause
{
    /// <summary>時間切れ（上限で取り消した、相手が時間切れを返した、残りの時間がなく呼ばなかった）。</summary>
    Timeout,

    /// <summary>二重登録の疑い（ORCA のエラー16 に倣う）。</summary>
    DuplicateSuspected,

    /// <summary>部品が例外を投げた（BillingLink が付ける）。</summary>
    AdapterFault,

    /// <summary>相手の応答が読めない・形に合わない、または部品の戻り値が検証を経ていない。</summary>
    MalformedResponse,

    /// <summary>通信が途中で切れた（届いた可能性がある）。</summary>
    Transport,

    /// <summary>
    /// 照会で、同じ鍵（患者番号・診療日・診療科）に複数の受付があり、受付時刻で1件に絞れない（どの受付が ZERO の送信のものか言い切れない。
    /// billing-link-m3.md 5節）。BillingLink は、相手の受付がすでに別の ZERO の受付に結び付いているときもこの原因で書く（6.2）。
    /// </summary>
    AmbiguousMatch,

    /// <summary>
    /// 受理・一致した照会を書くときに、ZERO の受付の側にすでに結び付けがあった（結び付けを足さず「不明」にした。billing-link-m3.md 6.2）。
    /// BillingLink だけが付ける。部品が返したら検証を経ていない値として malformed_response に読み替える。
    /// </summary>
    EncounterAlreadyLinked,

    /// <summary>
    /// 相手が警告（ORCA の K で始まる結果）を返したが、その警告の意味を確かめていない（登録されたかどうか分からない。照会に回す。billing-medical-data.md 5.1）。
    /// </summary>
    UnrecognizedWarning,
}

/// <summary>
/// レセコンへの来院の登録（visit-flow.md 7.4、billing-link.md 4.2、billing-link-m3.md 5節）。値はすべて送信の行（billing_link.submission）から作る（送り直しでも同じ値）。
/// <paramref name="VisitTime"/> は ZERO の受付の <c>accepted_at</c> を Asia/Tokyo で表した時刻（秒まで）。送らないと ORCA は送った時刻を受付時刻にする（ADR-0035 の決定4）。
/// <paramref name="Physician"/> と <paramref name="Department"/> は医師・診療科の対応表の値（ZERO の符号ではない）。
/// <see cref="ToString"/> は送信のIDと試行の番号だけを出す（患者番号・診療科・診療日・受付時刻・医師コードを出さない。billing-link.md 9節）。
/// </summary>
public sealed record ReceiptVisitSubmission(
    TenantId Tenant, BillingSubmissionId SubmissionId, int AttemptNumber, EncounterId Encounter,
    ExternalPatientNumber Patient, DateOnly ServiceDate, TimeOnly VisitTime, ReceiptDepartmentCode Department,
    StaffId AttendingPhysician, ReceiptPhysicianCode Physician, ReceiptVisitKind VisitKind, int FinalizedRecordCount)
{
    /// <summary>
    /// ZERO の受付IDの中身。部品（模擬の相手）が Reception の型を参照せずに受付IDを記録するための読み口（visit-flow.md 4.1：模擬の相手が参照してよいのは
    /// Kernel と BillingLink の公開の型だけ）。<see cref="Encounter"/> と同じ値。
    /// </summary>
    public Guid EncounterValue => Encounter.Value;

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("SubmissionId = ").Append(SubmissionId).Append(", AttemptNumber = ").Append(AttemptNumber);
        return true;
    }
}

/// <summary>
/// レセコンへの照会（visit-flow.md 7.4、billing-link-m3.md 5節）。部品は、<paramref name="KnownRef"/> があればそれで（問い合わせた医療機関の受付の中だけを）探し、
/// なければ鍵（患者番号・診療日・診療科）と <paramref name="VisitTime"/> で探す。鍵に複数の受付があって受付時刻で1件に絞れなければ、
/// どれかを選んで <c>Found</c> にせず <c>Unknown(AmbiguousMatch)</c> を返す。<see cref="ToString"/> は医療機関のIDだけを出す（billing-link.md 9節）。
/// </summary>
/// <param name="VisitTime">送った受付時刻（送信の行の値。M2.5 の形の行は受付の時刻から求める）。</param>
/// <param name="KnownRef">ZERO が知っている相手の受付の識別子（なければ null）。</param>
public sealed record ReceiptVisitQuery(
    TenantId Tenant, ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department, TimeOnly VisitTime, ExternalVisitRef? KnownRef)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Tenant = ").Append(Tenant); // 医療機関のIDだけ（患者番号・診療日・診療科は出さない）
        return true;
    }
}

/// <summary>
/// 送信の結果（visit-flow.md 7.4）。決まった失敗は例外にしない。派生の型ごとに PrintMembers を上書きし、ToString に相手の識別子を出さない
/// （billing-link.md 4.2。派生を足したら試験 B15 の一覧にも足す）。
/// </summary>
public abstract record ReceiptSubmitOutcome
{
    private protected ReceiptSubmitOutcome()
    {
    }

    /// <summary>受け付けた。</summary>
    public sealed record Accepted(ExternalVisitRef Reference) : ReceiptSubmitOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>
    /// 警告つきで受け付けた（billing-medical-data.md 6.5。意味を確かめた警告の符号だけ。ORCA では acceptmodv2 01 の K2）。受理と同じく結び付けを作るが、
    /// 状態は「警告つき受理」で受理と同じ見た目にしない。
    /// </summary>
    public sealed record AcceptedWithWarning(ExternalVisitRef Reference, ReceiptErrorCode Warning) : ReceiptSubmitOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>業務のエラーで受け付けなかった（符号つき）。</summary>
    public sealed record Rejected(ReceiptErrorCode Code) : ReceiptSubmitOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>認証・証明書の失敗。</summary>
    public sealed record AuthFailure(ReceiptErrorCode? Code) : ReceiptSubmitOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>他端末使用中。</summary>
    public sealed record OtherTerminalInUse(ReceiptErrorCode? Code) : ReceiptSubmitOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>届いていないと言い切れる（接続を拒まれた、名前を引けない）。少しでも届いた可能性があれば <see cref="Unknown"/>。</summary>
    public sealed record NotDelivered : ReceiptSubmitOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>結果が分からない（照会が要る）。</summary>
    public sealed record Unknown(UnknownCause Cause, ReceiptErrorCode? Code) : ReceiptSubmitOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Cause = ").Append(Cause);
            return true;
        }
    }
}

/// <summary>照会の結果（visit-flow.md 7.4）。派生の型ごとに PrintMembers を上書きする（<see cref="ReceiptSubmitOutcome"/> と同じ）。</summary>
public abstract record ReceiptInquiryOutcome
{
    private protected ReceiptInquiryOutcome()
    {
    }

    /// <summary>相手に来院がある。<paramref name="Facts"/> は相手が返した医師・診療科・受付時刻（応答にない項目は null。billing-link-m3.md 5節）。</summary>
    public sealed record Found(ExternalVisitRef Reference, ReceiptVisitFacts Facts) : ReceiptInquiryOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>相手に来院がない。</summary>
    public sealed record NotFound : ReceiptInquiryOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>照会の結果が分からない。</summary>
    public sealed record Unknown(UnknownCause Cause, ReceiptErrorCode? Code) : ReceiptInquiryOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Cause = ").Append(Cause);
            return true;
        }
    }
}

/// <summary>
/// 相手の受付の中身（照会の <c>Found</c> と一覧の行。billing-link-m3.md 5節）。相手の応答にない項目は null で返す（合っていると推した値で埋めない）。
/// <see cref="ToString"/> は値を出さない（医師コード・受付時刻をログに出さない。billing-link.md 9節）。
/// </summary>
public sealed record ReceiptVisitFacts(ReceiptPhysicianCode? Physician, ReceiptDepartmentCode Department, TimeOnly? VisitTime)
{
    public override string ToString() => "ReceiptVisitFacts(***)";
}

/// <summary>
/// 相手が持つ患者の性別（orca-adapter.md 4.1。#1636）。相手は男女の2値しか持たない。返さない・読めない値は null で表し、ここに足さない。
/// </summary>
public enum ReceiptSex
{
    Male,
    Female,
}

/// <summary>
/// 相手が返す患者の識別情報（氏名カナ・生年月日・性別。billing-link-m3.md 5節・6.4、orca-adapter.md 4.1）。値がない・読めない項目は null。
/// <see cref="ToString"/> は値を伏せる（患者情報をログ・例外の文に出さない）。
/// </summary>
public sealed record ReceiptPatientIdentity(string? NameKana, DateOnly? BirthDate, ReceiptSex? Sex = null)
{
    public override string ToString() => "ReceiptPatientIdentity(***)";
}

/// <summary>
/// 患者の照会の問い合わせ（orca-adapter.md 4.1。#1636）。番号は、対応づけでは職員が入れた番号、送る前の照らしではその要求で相手に送る番号。
/// </summary>
public sealed record ReceiptPatientQuery(TenantId Tenant, ExternalPatientNumber Patient)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Tenant = ").Append(Tenant); // 医療機関のIDだけ
        return true;
    }
}

/// <summary>
/// 相手の患者の登録（orca-adapter.md 4.1）。<paramref name="Number"/> は相手が返した番号で、照会の値を写さない（桁の埋め方が違うことがある）。
/// <see cref="ToString"/> は値を出さない。
/// </summary>
public sealed record ReceiptPatientRecord(ExternalPatientNumber Number, ReceiptPatientIdentity Identity)
{
    public override string ToString() => "ReceiptPatientRecord(***)";
}

/// <summary>患者の照会の結果（orca-adapter.md 4.1）。派生の型ごとに PrintMembers を上書きし、値を出さない。</summary>
public abstract record ReceiptPatientOutcome
{
    private protected ReceiptPatientOutcome()
    {
    }

    /// <summary>その番号の患者がいる。</summary>
    public sealed record Found(ReceiptPatientRecord Patient) : ReceiptPatientOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>その番号の患者がいない。</summary>
    public sealed record NotFound : ReceiptPatientOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>認証・証明書の失敗。</summary>
    public sealed record AuthFailure(ReceiptErrorCode? Code) : ReceiptPatientOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>届いていないと言い切れる。</summary>
    public sealed record NotDelivered : ReceiptPatientOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>答えが分からない。</summary>
    public sealed record Unknown(UnknownCause Cause, ReceiptErrorCode? Code) : ReceiptPatientOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Cause = ").Append(Cause);
            return true;
        }
    }

    /// <summary>相手が患者の照会に答えない。受け入れるのは <see cref="ReceiptSystemTraits.PatientInquiryOptional"/> が真の部品（模擬）だけで、ほかは「不明」と読む。</summary>
    public sealed record NotSupported : ReceiptPatientOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }
}

/// <summary>
/// 部品が省けること（orca-adapter.md 4.5・6.4・8.1）。真にできるのは模擬の相手だけで、ほかの部品が1つでも真なら起動を止める
/// （<see cref="BillingLinkModule.EnsureAdapterTraits"/>。患者の照らしを、実在の相手で黙って省かせない）。
/// </summary>
/// <param name="PatientInquiryOptional">患者の照会に答えないこと（<see cref="ReceiptPatientOutcome.NotSupported"/>）を受け入れる。</param>
/// <param name="InstitutionInquiryOptional">医療機関の照会に答えないことを受け入れる（使うのは #1636 の B）。</param>
/// <param name="InsuranceOptional">保険の照らしを省くことを受け入れる（使うのは #1636 の C）。</param>
public sealed record ReceiptSystemTraits(bool PatientInquiryOptional, bool InstitutionInquiryOptional, bool InsuranceOptional)
{
    /// <summary>1つでも省けるとしているか。</summary>
    public bool AnyOptional => PatientInquiryOptional || InstitutionInquiryOptional || InsuranceOptional;
}

/// <summary>日ごとのレセコンの受付の一覧の問い合わせ（billing-link-m3.md 5節）。部品は <paramref name="Tenant"/> の医療機関の受付だけを返す。</summary>
public sealed record ReceiptVisitListQuery(TenantId Tenant, DateOnly ServiceDate)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Tenant = ").Append(Tenant); // 医療機関のIDだけ
        return true;
    }
}

/// <summary>
/// 一覧の1行（相手の受付。billing-link-m3.md 5節）。<see cref="ToString"/> は値を出さない（患者番号・識別情報をログに出さない）。
/// </summary>
public sealed record ReceiptVisitListItem(
    ExternalVisitRef Ref, ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department,
    ReceiptVisitFacts Facts, ReceiptPatientIdentity? PatientIdentity)
{
    public override string ToString() => "ReceiptVisitListItem(***)";
}

/// <summary>
/// 一覧の結果（billing-link-m3.md 5節）。<see cref="Listed"/> は会計済みも含め、その日の取り消されていない受付をすべて持つ。
/// 読み切れなければ一部を <see cref="Listed"/> にせず <see cref="Unknown"/> を返す（送る前の確かめは「一覧にない」を「受付がない」と読むため）。
/// </summary>
public abstract record ReceiptVisitListOutcome
{
    private protected ReceiptVisitListOutcome()
    {
    }

    /// <summary>その日の受付の一覧。<see cref="ToString"/> は件数だけを出す。</summary>
    public sealed record Listed(IReadOnlyList<ReceiptVisitListItem> Items) : ReceiptVisitListOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Count = ").Append(Items?.Count ?? 0);
            return true;
        }
    }

    /// <summary>一覧を読み切れない。</summary>
    public sealed record Unknown(UnknownCause Cause, ReceiptErrorCode? Code) : ReceiptVisitListOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Cause = ").Append(Cause);
            return true;
        }
    }
}

/// <summary>
/// レセコンの受付の取消（billing-link-m3.md 12.6・12.7。#431）。持ち主が zero の受付だけを ZERO から取り消す。値は送信の行と結び付けから作る。
/// <see cref="ToString"/> は送信のIDと試行の番号だけを出す（患者番号・診療日・診療科・相手の識別子を出さない）。
/// </summary>
public sealed record ReceiptVisitCancellation(
    TenantId Tenant, BillingSubmissionId SubmissionId, int AttemptNumber, ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department, ExternalVisitRef Ref)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("SubmissionId = ").Append(SubmissionId).Append(", AttemptNumber = ").Append(AttemptNumber);
        return true;
    }
}

/// <summary>レセコンの受付の取消の結果（12.7）。派生の型ごとに PrintMembers を上書きする（<see cref="ReceiptSubmitOutcome"/> と同じ）。</summary>
public abstract record ReceiptVisitCancelOutcome
{
    private protected ReceiptVisitCancelOutcome()
    {
    }

    /// <summary>取り消した。</summary>
    public sealed record Cancelled : ReceiptVisitCancelOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>相手にその受付がない（取消済み）。ZERO は取り消せたと読む。</summary>
    public sealed record NotFound : ReceiptVisitCancelOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>業務のエラーで取り消さなかった（中途データがある・会計済みなど）。</summary>
    public sealed record Rejected(ReceiptErrorCode Code) : ReceiptVisitCancelOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>認証・証明書の失敗。</summary>
    public sealed record AuthFailure(ReceiptErrorCode? Code) : ReceiptVisitCancelOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>他端末使用中。</summary>
    public sealed record OtherTerminalInUse(ReceiptErrorCode? Code) : ReceiptVisitCancelOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>届いていないと言い切れる。</summary>
    public sealed record NotDelivered : ReceiptVisitCancelOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>結果が分からない（照会が要る）。</summary>
    public sealed record Unknown(UnknownCause Cause, ReceiptErrorCode? Code) : ReceiptVisitCancelOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Cause = ").Append(Cause);
            return true;
        }
    }
}

/// <summary>
/// 差し替えられる部品の口（visit-flow.md 7.4）。レセコンとのやりとりだけを持ち、台帳・状態・再送の規則は BillingLink が持つ。
/// 入力と応答の本文をログに出さない。取り消しの合図に従う（billing-link.md 10.3 の C9。M4 の部品の受入条件）。
/// 医療機関IDを受け取るのはこの口だけの例外（docs/specs/m2-modules.md 4節）。
/// </summary>
public interface IReceiptSystemAdapter
{
    Task<ReceiptSubmitOutcome> SubmitVisitAsync(ReceiptVisitSubmission submission, CancellationToken cancellationToken);

    Task<ReceiptInquiryOutcome> FindVisitAsync(ReceiptVisitQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// 日ごとのレセコンの受付の一覧（会計済みも含む、取り消されていない全受付。問い合わせた医療機関の受付だけ。billing-link-m3.md 5節）。
    /// BL-2（#428）で口に足し、BL-3（#429）の送る前の確かめと照合で使う。
    /// </summary>
    Task<ReceiptVisitListOutcome> ListVisitsAsync(ReceiptVisitListQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// 中途データ（処方の明細）の送信（billing-medical-data.md 5節。BL-4）。明細を相手の形に直すときに量を計算しない。表せない明細は
    /// <c>Rejected(item-not-representable)</c>。同じ日・同じ診療科の2回目（ORCA のエラー80）は <c>Unknown(DuplicateSuspected)</c>。
    /// </summary>
    Task<ReceiptMedicalDataOutcome> SubmitMedicalDataAsync(ReceiptMedicalDataSubmission submission, CancellationToken cancellationToken);

    /// <summary>鍵（患者番号・診療日・診療科）の中途データを、開かれたもの・会計まで済んだものも含めてすべて返す。一部だけを返さず、読み切れなければ Unknown。</summary>
    Task<ReceiptMedicalDataListOutcome> FindMedicalDataAsync(ReceiptMedicalDataQuery query, CancellationToken cancellationToken);

    /// <summary>中途データの削除（口と模擬の実装は BL-4。使うのは BL-5）。</summary>
    Task<ReceiptMedicalDataDeleteOutcome> DeleteMedicalDataAsync(ReceiptMedicalDataDeletion deletion, CancellationToken cancellationToken);

    /// <summary>レセコンの受付に「会計待ち」の印を付ける（receipt_system の医療機関で、中途データが受理された後。billing-medical-data.md 6.6）。</summary>
    Task<ReceiptMarkOutcome> MarkAwaitingBillingAsync(ReceiptVisitMark mark, CancellationToken cancellationToken);

    /// <summary>
    /// レセコンの受付の取消（billing-link-m3.md 12.6・12.7。BL-5）。取り消した受付は一覧・照会に出さない。相手にその受付がなければ NotFound。
    /// 削除していない中途データがある受付・会計済みの受付は Rejected。ORCA では acceptmodv2 の取消。
    /// </summary>
    Task<ReceiptVisitCancelOutcome> CancelVisitAsync(ReceiptVisitCancellation cancellation, CancellationToken cancellationToken);

    /// <summary>
    /// 会計の結果（伝票と金額）の照会（billing-link-m3.md 14.7。#542）。患者番号・診療日で引き、問い合わせた医療機関の伝票だけを返す。相手の応答にない金額は null で返し 0 で埋めない。
    /// 患者番号は相手の応答の値を入れる（照会の値を写さない）。伝票番号・まとめ伝票番号・診療科の形が外れた伝票が1つでもあれば Unknown(MalformedResponse)。
    /// ORCA では収納情報の照会（incomeinfv2）。
    /// </summary>
    Task<ReceiptSettlementOutcome> FindSettlementsAsync(ReceiptSettlementQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// 患者の照会（orca-adapter.md 4.1。#1636）。問い合わせた医療機関の患者だけを返す。番号は相手の応答の値を入れ（照会の値を写さない）、相手が返さない・読めない項目は null にする。
    /// 対応づけのときと、来院・中途データを送る直前に呼ぶ。
    /// </summary>
    Task<ReceiptPatientOutcome> FindPatientAsync(ReceiptPatientQuery query, CancellationToken cancellationToken);

    /// <summary>この部品が省けること（4.5）。相手にはつながない。</summary>
    ReceiptSystemTraits DescribeTraits();
}
