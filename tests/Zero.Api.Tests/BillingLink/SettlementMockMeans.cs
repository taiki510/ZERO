using Zero.Kernel.Identifiers;
using Zero.Modules.BillingLink;
using Zero.ReceiptSystem.Mock;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計の結果（#542、billing-link-m3.md 14.7）の模擬の相手の試験用の手段を、型つきで呼ぶ小さな包み（実装の PR で足した。受入テストの包み Issue542Base とは別）。
/// ZERO の来院の送信は患者の識別情報を送らないので、ZERO が持ち主の医療機関の受付を照会で found にするには、模擬の相手の患者の台帳（レセコンの患者登録に当たる）に
/// カナ・生年月日を先に登録する（<see cref="RegisterPatient"/>）。
/// </summary>
internal static class SettlementMockMeans
{
    private static MockReceiptSystemControl Control(object adapter) =>
        new(adapter as MockReceiptSystem ?? throw new Xunit.Sdk.XunitException("部品が模擬の相手ではない。"));

    public static void RegisterPatient(object adapter, Guid tenant, string patientNumber, string kana, DateOnly birth)
    {
        Assert.True(ExternalPatientNumber.TryParse(patientNumber, out var number));
        Control(adapter).RegisterPatient(new TenantId(tenant), number, new ReceiptPatientIdentity(kana, birth));
    }

    public static string Settle(object adapter, Guid tenant, string visitRef, long billed = 3210, long paid = 3000, long? unpaid = 210, string? invoice = null)
    {
        invoice ??= "I" + Guid.NewGuid().ToString("N")[..12];
        Assert.True(ExternalVisitRef.TryParse(visitRef, out var visit));
        Assert.True(ReceiptInvoiceNumber.TryParse(invoice, out var number));
        Control(adapter).SettleVisit(new TenantId(tenant), visit, number, null, YenAmount.From(billed), YenAmount.From(paid), unpaid is null ? null : YenAmount.From(unpaid.Value));
        return invoice;
    }
}
