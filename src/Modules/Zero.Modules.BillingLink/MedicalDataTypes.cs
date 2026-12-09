using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;
using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>中途データの値の形（billing-medical-data.md 4.2・4.3）。末尾は \z。</summary>
internal static partial class MedicalDataShapes
{
    [GeneratedRegex(@"^[0-9A-Za-z_-]{1,64}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex DataRef();

    [GeneratedRegex(@"^[0-9]{9}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex ClaimCode();
}

/// <summary>
/// 相手の中途データの識別子（ORCA の Medical_Uid など。英数字・_・- の1〜64文字。billing-medical-data.md 5節）。
/// <see cref="ExternalVisitRef"/> とは別の型で、互いに変換する関数を置かない（来院の識別子と取り違えない。3節の5）。<see cref="ToString"/> は値を出さない。
/// </summary>
public readonly record struct ExternalMedicalDataRef
{
    private ExternalMedicalDataRef(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse([NotNullWhen(true)] string? text, out ExternalMedicalDataRef value)
    {
        value = ReceiptValueShapes.Fits(MedicalDataShapes.DataRef(), text) ? new ExternalMedicalDataRef(text!) : default;
        return value.Value is not null;
    }

    public override string ToString() => "ExternalMedicalDataRef(***)";
}

/// <summary>
/// 薬のレセプト電算処理用のコード（請求用コード。全国共通の9桁。billing-medical-data.md 3節の3・4.5）。患者の情報ではないので <see cref="ToString"/> は値を出す。
/// </summary>
public readonly record struct DrugClaimCode
{
    private DrugClaimCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse([NotNullWhen(true)] string? text, out DrugClaimCode value)
    {
        value = ReceiptValueShapes.Fits(MedicalDataShapes.ClaimCode(), text) ? new DrugClaimCode(text!) : default;
        return value.Value is not null;
    }

    public override string ToString() => Value ?? "";
}

/// <summary>中途データの中の、相手に残った部分（一部だけ登録。REQ-503 の7）。</summary>
public enum MedicalDataPart
{
    Drugs,
    Diseases,
}

/// <summary>
/// 中途データの薬の1行（billing-medical-data.md 4.3・4.4）。量は Orders の量の型（<see cref="LineDose"/>）のまま持ち、4.4 の基準（製剤量。日数の用法は1日量、
/// 回数の用法と時点ごとの量は1回量）に直したもの。部品は量を計算しない（5節）。
/// </summary>
/// <param name="ItemNo">送信の中の通し番号（1から）。</param>
/// <param name="UsageCode">ZERO の用法の符号（ORCA の用法コードへの対応は M4。11節の4）。</param>
/// <param name="TimesPerDay">用法の1日の回数（頓用は null）。</param>
/// <param name="DurationKind">日数の種類（days・times）。</param>
public sealed record MedicalDataDrugItem(
    int ItemNo, DrugCode Drug, string DrugName, DrugClaimCode ClaimCode, string Route, LineDose Dose,
    UsageCode Usage, int? TimesPerDay, string DurationKind, int DurationValue)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("ItemNo = ").Append(ItemNo); // 薬・量はログに出さない（MD-15）
        return true;
    }
}

/// <summary>
/// 中途データの病名の1行（BL-4b。billing-medical-data.md 4.3 の <c>submission_disease_item</c>、diseases.md 4.3）。その受付で確定した病名の版の値の写し。
/// 傷病名コード・修飾語コードは版が指すマスタの行の値（今の版で引き直さない）。<paramref name="UncodedName"/> は未コード化の病名（傷病名コードが
/// <see cref="DiseaseClaimCode.Uncoded"/>）のときだけ名前を持ち、コード化した病名では null（名前はコードで決まるため送らない）。
/// 病名の名前・コードはログに出さない（<see cref="ToString"/> は番号だけ）。
/// </summary>
/// <param name="ItemNo">送信の中の病名の通し番号（1から。並びは diseases.md 4.3 の4）。</param>
/// <param name="Modifiers">修飾語コード（並びの番号の順）。</param>
public sealed record MedicalDataDiseaseItem(
    int ItemNo, DiseaseClaimCode ClaimCode, string? UncodedName, IReadOnlyList<DiseaseModifierClaimCode> Modifiers, DateOnly StartedOn,
    bool Suspected, bool Primary, DiseaseOutcomeOn Outcome)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("ItemNo = ").Append(ItemNo); // 病名はログに出さない（diseases.md 8節）
        return true;
    }
}

/// <summary>
/// レセコンへの中途データの送信（billing-medical-data.md 5節）。値はすべて送信の行と明細の行から作る（送り直しでも同じ値）。
/// 1つの受付の中途データ（処方と病名）は1つの値にまとめる（3節の1：別々に送ると ORCA のエラー80 になる）。
/// <paramref name="Visit"/> は結び付けたレセコンの受付。<see cref="ToString"/> は送信のIDと試行の番号だけを出す。
/// </summary>
public sealed record ReceiptMedicalDataSubmission(
    TenantId Tenant, BillingSubmissionId SubmissionId, int AttemptNumber, EncounterId Encounter,
    ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department,
    ReceiptPhysicianCode Physician, ExternalVisitRef Visit, IReadOnlyList<MedicalDataDrugItem> Drugs, IReadOnlyList<MedicalDataDiseaseItem> Diseases)
{
    /// <summary>ZERO の受付IDの中身（模擬の相手が Reception の型を参照せずに記録するため）。</summary>
    public Guid EncounterValue => Encounter.Value;

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("SubmissionId = ").Append(SubmissionId).Append(", AttemptNumber = ").Append(AttemptNumber);
        return true;
    }
}

/// <summary>中途データの照会の鍵（患者番号・診療日・診療科。エラー80 の鍵）。<see cref="ToString"/> は医療機関のIDだけ。</summary>
public sealed record ReceiptMedicalDataQuery(TenantId Tenant, ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Tenant = ").Append(Tenant);
        return true;
    }
}

/// <summary>中途データの削除（口と模擬の実装は BL-4。使うのは BL-5）。</summary>
public sealed record ReceiptMedicalDataDeletion(
    TenantId Tenant, BillingSubmissionId SubmissionId, int AttemptNumber,
    ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department, ExternalMedicalDataRef Reference)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("SubmissionId = ").Append(SubmissionId).Append(", AttemptNumber = ").Append(AttemptNumber);
        return true;
    }
}

/// <summary>相手の中途データの1件（照会の一覧の行）。<paramref name="RegisteredAt"/> は相手が登録した時刻（返さなければ null）。</summary>
public sealed record ReceiptMedicalDataEntry(
    ExternalMedicalDataRef Reference, ReceiptPhysicianCode? Physician, ReceiptDepartmentCode Department, DateTimeOffset? RegisteredAt, bool BillingFinalized)
{
    public override string ToString() => "ReceiptMedicalDataEntry(***)";
}

/// <summary>中途データの送信の結果（billing-medical-data.md 5節）。派生の型ごとに PrintMembers を上書きし、相手の識別子を出さない。</summary>
public abstract record ReceiptMedicalDataOutcome
{
    private protected ReceiptMedicalDataOutcome()
    {
    }

    public sealed record Accepted(ExternalMedicalDataRef Reference) : ReceiptMedicalDataOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>警告つきで受け付けた（意味を確かめた警告の符号だけ。文言は持たない）。</summary>
    public sealed record AcceptedWithWarning(ExternalMedicalDataRef Reference, ReceiptErrorCode Warning) : ReceiptMedicalDataOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>一部だけ登録された（<paramref name="Registered"/> が相手に残った部分）。</summary>
    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords",
        Justification = "設計メモ billing-medical-data.md 5節の結果の名前（Partial。VB の予約語に当たる）。部品の結果は種類を型の名前で見分け、受入試験もこの名前で読む。C# だけで使う。")]
    public sealed record Partial(ExternalMedicalDataRef Reference, MedicalDataPart Registered) : ReceiptMedicalDataOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record Rejected(ReceiptErrorCode Code) : ReceiptMedicalDataOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record AuthFailure(ReceiptErrorCode? Code) : ReceiptMedicalDataOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record OtherTerminalInUse(ReceiptErrorCode? Code) : ReceiptMedicalDataOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record NotDelivered : ReceiptMedicalDataOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>結果が分からない（エラー80 は DuplicateSuspected、意味を確かめていない警告は UnrecognizedWarning）。</summary>
    public sealed record Unknown(UnknownCause Cause, ReceiptErrorCode? Code) : ReceiptMedicalDataOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Cause = ").Append(Cause);
            return true;
        }
    }
}

/// <summary>
/// 中途データの照会の結果。<see cref="Listed"/> は鍵の中途データを、開かれたもの・会計まで済んだものも含めてすべて持つ。読み切れなければ <see cref="Unknown"/>。
/// </summary>
public abstract record ReceiptMedicalDataListOutcome
{
    private protected ReceiptMedicalDataListOutcome()
    {
    }

    public sealed record Listed(IReadOnlyList<ReceiptMedicalDataEntry> Entries) : ReceiptMedicalDataListOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Count = ").Append(Entries?.Count ?? 0);
            return true;
        }
    }

    public sealed record Unknown(UnknownCause Cause, ReceiptErrorCode? Code) : ReceiptMedicalDataListOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Cause = ").Append(Cause);
            return true;
        }
    }
}

/// <summary>中途データの削除の結果（BL-5 で使う）。</summary>
public abstract record ReceiptMedicalDataDeleteOutcome
{
    private protected ReceiptMedicalDataDeleteOutcome()
    {
    }

    public sealed record Deleted : ReceiptMedicalDataDeleteOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record NotFound : ReceiptMedicalDataDeleteOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>相手で開かれている・会計済みなどで削除できない。</summary>
    public sealed record Rejected(ReceiptErrorCode Code) : ReceiptMedicalDataDeleteOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record AuthFailure(ReceiptErrorCode? Code) : ReceiptMedicalDataDeleteOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record OtherTerminalInUse(ReceiptErrorCode? Code) : ReceiptMedicalDataDeleteOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record NotDelivered : ReceiptMedicalDataDeleteOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record Unknown(UnknownCause Cause, ReceiptErrorCode? Code) : ReceiptMedicalDataDeleteOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Cause = ").Append(Cause);
            return true;
        }
    }
}

/// <summary>「会計待ち」の印を付けるレセコンの受付（billing-medical-data.md 5節・6.6）。<see cref="ToString"/> は医療機関のIDだけ。</summary>
public sealed record ReceiptVisitMark(TenantId Tenant, ExternalPatientNumber Patient, DateOnly ServiceDate, ExternalVisitRef Visit)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Tenant = ").Append(Tenant);
        return true;
    }
}

/// <summary>「会計待ち」の印の結果。</summary>
public abstract record ReceiptMarkOutcome
{
    private protected ReceiptMarkOutcome()
    {
    }

    public sealed record Marked : ReceiptMarkOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record Rejected(ReceiptErrorCode Code) : ReceiptMarkOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record NotDelivered : ReceiptMarkOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    public sealed record Unknown(UnknownCause Cause, ReceiptErrorCode? Code) : ReceiptMarkOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Cause = ").Append(Cause);
            return true;
        }
    }
}

/// <summary>送った病名の転帰の DB の値（billing_link.submission_disease_item.outcome。orders の値と同じ並び）。</summary>
internal static class DiseaseOutcomeCodes
{
    public static string Of(DiseaseOutcome outcome) => outcome switch
    {
        DiseaseOutcome.None => "none",
        DiseaseOutcome.Cured => "cured",
        DiseaseOutcome.Died => "died",
        DiseaseOutcome.Discontinued => "discontinued",
        DiseaseOutcome.Transferred => "transferred",
        _ => throw new InvalidOperationException("知らない転帰です。"),
    };

    public static bool TryParse(string? code, out DiseaseOutcome outcome)
    {
        outcome = code switch
        {
            "none" => DiseaseOutcome.None,
            "cured" => DiseaseOutcome.Cured,
            "died" => DiseaseOutcome.Died,
            "discontinued" => DiseaseOutcome.Discontinued,
            "transferred" => DiseaseOutcome.Transferred,
            _ => (DiseaseOutcome)(-1),
        };
        return Enum.IsDefined(outcome);
    }
}
