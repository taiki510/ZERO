using Zero.Modules.Reception;

namespace Zero.Api;

/// <summary>
/// 記録のモジュール（#245）ができるまでの、記録の有無の仮の実装（docs/specs/visit-flow.md 12節）。記録のモジュールがない間は記録が
/// 一つもないので、「ない」は事実どおりで、取消を誤って通すことにならない。#245 が消して Records の実装を登録する。
/// </summary>
internal sealed class NoRecordsYet : IEncounterRecordPresence
{
    public Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken) => Task.FromResult(false);
}

/// <summary>
/// 会計連携のモジュール（#246）ができるまでの、連携の状態の仮の実装（visit-flow.md 12節）。送信の口がないので、すべて「未送信」。
/// #246 が消して BillingLink の実装を登録する。
/// </summary>
internal sealed class NothingSubmittedYet : IEncounterBillingStatusSource
{
    public Task<IReadOnlyDictionary<EncounterId, BillingLinkStatusView>> GetStatusesAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        IReadOnlyDictionary<EncounterId, BillingLinkStatusView> result = encounters.Distinct().ToDictionary(e => e, _ => BillingLinkStatusView.NotSubmitted(false));
        return Task.FromResult(result);
    }
}
