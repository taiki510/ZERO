using Microsoft.Extensions.DependencyInjection;
using Zero.Modules.Reception;

namespace Zero.Api.Tests.Reception;

/// <summary>受付のモジュールの、DB を使わない決まりの試験（#244。docs/specs/visit-flow.md 4.1・4.2節）。</summary>
public sealed class ReceptionUnitTests
{
    [Fact]
    [Trait("Req", "REQ-105-6")]
    public void BillingLinkStatusView_only_allows_the_combinations_of_the_design()
    {
        // 拒否のときだけ分類がある。照会が要るのは不明のときだけ。前回届かなかった印は未送信のときだけ（4.2節）。
        var all = new[]
        {
            BillingLinkStatusView.NotSubmitted(false), BillingLinkStatusView.NotSubmitted(true), BillingLinkStatusView.Sending(),
            BillingLinkStatusView.Accepted(), BillingLinkStatusView.Unknown(),
            BillingLinkStatusView.Rejected(BillingRejectionCategory.BusinessError), BillingLinkStatusView.Rejected(BillingRejectionCategory.AuthFailure),
            BillingLinkStatusView.Rejected(BillingRejectionCategory.OtherTerminalInUse),
            BillingLinkStatusView.NotSubmittedSameDayVisitSubmittedElsewhere(),
        };
        foreach (var view in all)
        {
            Assert.Equal(view.Status == BillingLinkStatus.Rejected, view.RejectionCategory is not null);
            Assert.Equal(view.Status == BillingLinkStatus.Unknown, view.NeedsInquiry);
            Assert.True(!view.PreviousAttemptNotDelivered || view.Status == BillingLinkStatus.NotSubmitted);
            // 同じ日・同じ診療科の2つ目の印は、送信のない未送信のときだけ（前回届かなかった印とは同時に立たない。billing-link.md 6.4）
            Assert.True(!view.SameDayVisitSubmittedElsewhere || (view.Status == BillingLinkStatus.NotSubmitted && !view.PreviousAttemptNotDelivered));
        }

        Assert.Empty(typeof(BillingLinkStatusView).GetConstructors()); // 公開の構築子はない（静的メソッドだけで作る）
    }

    [Theory]
    [Trait("Req", "REQ-103-5")]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void startup_stops_when_the_record_presence_or_billing_status_source_is_not_registered(bool records, bool billing)
    {
        // 記録の有無が分からないまま受付を取り消させないため、頼る口の登録がなければ起動を止める（4.1節）
        var services = new ServiceCollection();
        if (records) services.AddScoped<IEncounterRecordPresence, FakeRecords>();
        if (billing) services.AddScoped<IEncounterBillingStatusSource, FakeBilling>();
        using var provider = services.BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() => ReceptionModule.EnsureDependenciesRegistered(provider.GetRequiredService<IServiceProviderIsService>()));
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    public void startup_passes_when_both_dependencies_are_registered()
    {
        var services = new ServiceCollection();
        services.AddScoped<IEncounterRecordPresence, FakeRecords>();
        services.AddScoped<IEncounterBillingStatusSource, FakeBilling>();
        services.AddScoped<IEncounterRecordStateSource, FakeRecordStates>(); // #422（record-corrections.md 4.2）で足した3つ目の口
        services.AddScoped<IEncounterReceiptCancellationCheck, FakeReceiptCancellationCheck>(); // #431（billing-link-m3.md 12.6）で足した4つ目の口
        services.AddScoped<IEncounterOrderStateSource, FakeOrderStates>(); // #540（prescriptions.md 15.4）で足し、#532（lab-orders-and-nutrition-requests.md 6.3）で入力を広げた5つ目の口
        services.AddScoped<IEncounterRevertBlockers, FakeRevertBlockers>(); // #545（reception-list-remaining.md 5.3）で足した6つ目の口
        services.AddScoped<IEncounterOpenWork, FakeOpenWork>(); // #545（同 5.3）で足した7つ目の口
        using var provider = services.BuildServiceProvider();

        ReceptionModule.EnsureDependenciesRegistered(provider.GetRequiredService<IServiceProviderIsService>());
    }

    private sealed class FakeRevertBlockers : IEncounterRevertBlockers
    {
        public Task<IReadOnlyDictionary<EncounterId, EncounterRevertBlocker>> GetAsync(IReadOnlyCollection<EncounterSummary> encounters, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<EncounterId, EncounterRevertBlocker>>(new Dictionary<EncounterId, EncounterRevertBlocker>());
    }

    private sealed class FakeOpenWork : IEncounterOpenWork
    {
        public Task<IReadOnlyList<EncounterOpenWorkItem>> GetAsync(EncounterId encounter, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EncounterOpenWorkItem>>([]);
    }

    private sealed class FakeOrderStates : IEncounterOrderStateSource
    {
        public Task<IReadOnlyDictionary<EncounterId, EncounterOrderState>> GetAsync(IReadOnlyCollection<EncounterOrderStateQuery> encounters, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<EncounterId, EncounterOrderState>>(new Dictionary<EncounterId, EncounterOrderState>());
    }

    private sealed class FakeReceiptCancellationCheck : IEncounterReceiptCancellationCheck
    {
        public Task<EncounterReceiptCancellationAnswer> CheckAsync(EncounterId encounter, CancellationToken cancellationToken) =>
            Task.FromResult(EncounterReceiptCancellationAnswer.None);
    }

    private sealed class FakeRecordStates : IEncounterRecordStateSource
    {
        public Task<IReadOnlyDictionary<EncounterId, EncounterRecordState>> GetAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<EncounterId, EncounterRecordState>>(new Dictionary<EncounterId, EncounterRecordState>());
    }

    private sealed class FakeRecords : IEncounterRecordPresence
    {
        public string RecordKind => "clinical_record";

        public Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class FakeBilling : IEncounterBillingStatusSource
    {
        public Task<IReadOnlyDictionary<EncounterId, BillingLinkStatusView>> GetStatusesAsync(IReadOnlyCollection<EncounterSummary> encounters, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<EncounterId, BillingLinkStatusView>>(new Dictionary<EncounterId, BillingLinkStatusView>());
    }
}
