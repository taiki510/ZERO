using Zero.Modules.BillingLink;
using Zero.Modules.Orders;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 「送り直すものなし」の判定（prescriptions.md 15.8 の3〜5、15.3 の5 の案A）の単体の試験（#540）。
/// 処方をすべて取消した受付の削除を許すのは、送った明細が処方だけで、その版がすべて取消した処方の版と Orders が答える世代だけ。
/// 処方と病名を両方送った世代で処方をすべて取消し、ZERO に病名が見えない（病名の見えない取り込み先）ときは許さない（設計メモのレビューの M6。HZ-306）。
/// </summary>
public sealed class Issue540NothingToResendUnitTests
{
    private static SnapSubmission Generation(IReadOnlyList<Guid> drugs, IReadOnlyList<Guid> diseases) =>
        new(Guid.NewGuid(), "medical_data", 1, 0, DateTimeOffset.UnixEpoch, null, Guid.NewGuid(), null, null, null, false, drugs)
        {
            DiseaseVersions = diseases,
        };

    private static EncounterPrescriptionFacts Facts(IReadOnlyList<Guid> current, IReadOnlyList<Guid> cancelled) =>
        new(current.Select(PrescriptionVersionId.From).ToList(), null)
        {
            CancelledVersions = cancelled.Select(PrescriptionVersionId.From).ToList(),
        };

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-306")]
    public void M6_every_sent_prescription_cancelled_but_the_generation_also_sent_a_disease_that_zero_does_not_see_is_not_nothing_to_resend()
    {
        var v = Guid.NewGuid();
        Assert.False(EncounterLedger.NothingToResend(Generation([v], [Guid.NewGuid()]), Facts([], [v]), currentDiseaseCount: 0));
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-306")]
    public void B3_every_sent_prescription_cancelled_and_no_disease_sent_or_current_is_nothing_to_resend()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.True(EncounterLedger.NothingToResend(Generation([a, b], []), Facts([], [a, b]), currentDiseaseCount: 0));
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-306")]
    public void HZ306_a_sent_prescription_version_that_orders_does_not_know_as_cancelled_is_not_nothing_to_resend()
    {
        var a = Guid.NewGuid();
        // 1つだけ取消と分かる（もう1つは処方の見えない取り込み先で見えない版）
        Assert.False(EncounterLedger.NothingToResend(Generation([a, Guid.NewGuid()], []), Facts([], [a]), currentDiseaseCount: 0));
        // 送った処方の明細がない（病名だけ・空の世代）
        Assert.False(EncounterLedger.NothingToResend(Generation([], []), Facts([], [a]), currentDiseaseCount: 0));
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    public void B4_a_current_prescription_or_a_current_disease_means_there_is_something_to_resend()
    {
        var a = Guid.NewGuid();
        Assert.False(EncounterLedger.NothingToResend(Generation([a], []), Facts([Guid.NewGuid()], [a]), currentDiseaseCount: 0));
        Assert.False(EncounterLedger.NothingToResend(Generation([a], []), Facts([], [a]), currentDiseaseCount: 1));
    }
}
