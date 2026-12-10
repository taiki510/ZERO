using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.BillingLink;

/// <summary>伝票番号の形（billing-link-m3.md 14.5。ORCA の Invoice_Number・Group_Invoice_Number）。末尾は \z。前後の空白を直さずに拒む。</summary>
internal static partial class SettlementValueShapes
{
    [GeneratedRegex(@"^[0-9A-Za-z_-]{1,20}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex InvoiceNumber();
}

/// <summary>
/// レセコンの伝票番号（英数字・_・- の1〜20文字。billing-link-m3.md 14.5・14.7）。<see cref="ToString"/> は値を出さない（伝票番号をログに出さない）。
/// 値は <see cref="Value"/> でだけ読む。<c>default</c> は「検証を経ていない値」（<see cref="Value"/> が null）。
/// </summary>
public readonly record struct ReceiptInvoiceNumber
{
    private ReceiptInvoiceNumber(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse([NotNullWhen(true)] string? text, out ReceiptInvoiceNumber value)
    {
        value = text is not null && SettlementValueShapes.InvoiceNumber().IsMatch(text) ? new ReceiptInvoiceNumber(text) : default;
        return value.Value is not null;
    }

    public override string ToString() => "ReceiptInvoiceNumber(***)";
}

/// <summary>
/// 円の金額（整数。billing-link-m3.md 14.5）。表示のためだけの値で、四則演算・足し合わせの口を持たない（ZERO は金額を計算しない。ADR-0006、REQ-510 の2）。
/// 「取得できなかった」は <c>null</c>（<c>YenAmount?</c>）で表し、0 と混ぜない（HZ-130）。負の値は未収の過入金だけに現れる（請求額・入金額の負は境目で拒む）。
/// <see cref="ToString"/> は値を出さない（金額をログに出さない）。
/// </summary>
public readonly record struct YenAmount
{
    private YenAmount(long value) => Value = value;

    public long Value { get; }

    public static YenAmount From(long value) => new(value);

    public override string ToString() => "YenAmount(***)";
}

/// <summary>
/// 会計の結果の照会（billing-link-m3.md 14.7）。伝票は患者番号・診療日で引く（収納情報は受付の識別子を持たない）。部品は <paramref name="Tenant"/> の医療機関の伝票だけを返す。
/// <see cref="ToString"/> は医療機関のIDだけを出す。
/// </summary>
public sealed record ReceiptSettlementQuery(TenantId Tenant, ExternalPatientNumber Patient, DateOnly ServiceDate)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Tenant = ").Append(Tenant); // 医療機関のIDだけ（患者番号・診療日は出さない）
        return true;
    }
}

/// <summary>
/// 相手の伝票1件（billing-link-m3.md 14.7）。金額の <c>null</c> は「取得できなかった」（0 で埋めない）。<see cref="ToString"/> は値を出さない。
/// </summary>
public sealed record ReceiptInvoice(
    ReceiptInvoiceNumber Number, ReceiptInvoiceNumber? Group, DateOnly PerformDate, bool Outpatient, ReceiptDepartmentCode Department,
    YenAmount? Billed, YenAmount? Paid, YenAmount? Unpaid)
{
    public override string ToString() => "ReceiptInvoice(***)";
}

/// <summary>
/// 相手が返した伝票の一覧（billing-link-m3.md 14.7）。<paramref name="Patient"/> は相手が返した患者番号（照会の値を写さない）。
/// <paramref name="IncomeTruncated"/> は相手の伝票の一覧が途切れていること（ORCA の Income_Information_Overflow）。<see cref="ToString"/> は件数だけを出す。
/// </summary>
public sealed record ReceiptSettlementList(
    ExternalPatientNumber Patient, ReceiptPatientIdentity? PatientIdentity, IReadOnlyList<ReceiptInvoice> Invoices, bool IncomeTruncated)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Count = ").Append(Invoices?.Count ?? 0);
        return true;
    }
}

/// <summary>会計の結果の照会の結果（billing-link-m3.md 14.7）。派生の型ごとに PrintMembers を上書きする（<see cref="ReceiptSubmitOutcome"/> と同じ）。</summary>
public abstract record ReceiptSettlementOutcome
{
    private protected ReceiptSettlementOutcome()
    {
    }

    /// <summary>相手がその患者の伝票の一覧を返した（0件を含む）。</summary>
    public sealed record Listed(ReceiptSettlementList List) : ReceiptSettlementOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Count = ").Append(List?.Invoices?.Count ?? 0);
            return true;
        }
    }

    /// <summary>相手にその患者番号の患者がいない。</summary>
    public sealed record PatientNotFound : ReceiptSettlementOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>認証・証明書の失敗。</summary>
    public sealed record AuthFailure(ReceiptErrorCode? Code) : ReceiptSettlementOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>届いていないと言い切れる。</summary>
    public sealed record NotDelivered : ReceiptSettlementOutcome
    {
        protected override bool PrintMembers(StringBuilder builder) => false;
    }

    /// <summary>結果が分からない。</summary>
    public sealed record Unknown(UnknownCause Cause, ReceiptErrorCode? Code) : ReceiptSettlementOutcome
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("Cause = ").Append(Cause);
            return true;
        }
    }
}
