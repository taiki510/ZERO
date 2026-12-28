using Zero.Kernel.Identifiers;
using Zero.Modules.BillingLink;
using Zero.Modules.Reception;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1327 の実装の試験：「レセコンで直した」の前に職員が見た内容の印（billing-link-m3.md 12.5）の材料。DB を通すと読みの並びを入れ替えられないので、印の作り方だけを確かめる。
/// </summary>
public sealed class Issue1327CorrectionContentsUnitTests
{
    private static readonly EncounterId Encounter = EncounterId.From(Guid.CreateVersion7());
    private static readonly PatientId Patient = PatientId.From(Guid.CreateVersion7());
    private static readonly Guid A = Guid.CreateVersion7();
    private static readonly Guid B = Guid.CreateVersion7();

    private static SnapSubmission Basis(Guid id) =>
        new(id, SubmissionKinds.MedicalData, 1, 1, DateTimeOffset.UnixEpoch, null, Guid.Empty, null, null, null, false, []);

    private static readonly SnapSubmission Sent = Basis(Guid.CreateVersion7());

    private static string Version(CorrectionContents contents) => CorrectionContentsVersion.Of(Encounter, Patient, Sent, contents).Value;

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public void The_order_in_which_the_versions_are_read_does_not_change_the_version_so_unchanged_contents_are_not_refused() =>
        Assert.Equal(Version(new CorrectionContents(1, [A, B], [A, B], [A, B], [A, B])), Version(new CorrectionContents(1, [B, A], [B, A], [B, A], [B, A])));

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-106")]
    public void Every_part_the_encounter_the_patient_and_the_submission_change_the_version_and_the_same_id_in_another_part_is_different()
    {
        var none = new CorrectionContents(1, [], [], [], []);
        string[] versions =
        [
            Version(none), Version(none with { RecordChangeCount = 2 }), Version(none with { Prescriptions = [A] }), Version(none with { Diseases = [A] }),
            Version(none with { LabOrders = [A] }), Version(none with { NutritionRecords = [A] }),
            CorrectionContentsVersion.Of(EncounterId.From(Guid.CreateVersion7()), Patient, Sent, none).Value,
            CorrectionContentsVersion.Of(Encounter, PatientId.From(Guid.CreateVersion7()), Sent, none).Value,
            CorrectionContentsVersion.Of(Encounter, Patient, Basis(Guid.CreateVersion7()), none).Value,
        ];
        Assert.Equal(versions.Length, versions.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    public void The_value_is_accepted_back_as_is_and_never_appears_in_text_made_from_the_object()
    {
        var version = CorrectionContentsVersion.Of(Encounter, Patient, Sent, new CorrectionContents(1, [A], [], [], []));
        Assert.True(CorrectionContentsVersion.TryParse(version.Value, out var parsed));
        Assert.Equal(version, parsed);
        Assert.False(CorrectionContentsVersion.TryParse(version.Value + "\n", out _));
        Assert.DoesNotContain(version.Value, $"{version}", StringComparison.Ordinal);
    }
}
