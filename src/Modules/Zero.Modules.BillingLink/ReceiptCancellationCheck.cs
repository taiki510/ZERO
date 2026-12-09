using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 受付の取消のレセコンの側の答え（docs/specs/billing-link-m3.md 12.6。#431）。台帳を読むだけで、ロックを取らない
/// （BillingLink の書き込みはどれも同じ受付の行を先にロックするので、Reception が受付の行をロックした下で読めば食い違わない）。部品を呼ばない。
/// </summary>
internal sealed class ReceiptCancellationCheck(EncounterLedgerReader reader) : IEncounterReceiptCancellationCheck
{
    public async Task<EncounterReceiptCancellationAnswer> CheckAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await reader.ReadAsync(encounter, cancellationToken)).CancellationAnswer();
}
