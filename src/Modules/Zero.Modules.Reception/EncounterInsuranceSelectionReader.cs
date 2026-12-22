using Zero.Kernel.Data;
using Zero.Modules.Patients;

namespace Zero.Modules.Reception;

/// <summary>受付で選んだ保険の1つ（docs/specs/prescription-slips.md 4.2）。位置0は主保険、1からは公費（選んだ順）。番号は持たない。</summary>
public sealed record EncounterSelectedInsurance(int Position, InsuranceKind Kind, InsuranceId InsuranceId, InsuranceVersionId VersionId);

/// <summary>受付の今の保険の選択（<paramref name="Sequence"/> は受付の中の選択の番号）。保険なしを選んだときは <paramref name="Members"/> が空。</summary>
public sealed record EncounterInsuranceSelectionSnapshot(int Sequence, IReadOnlyList<EncounterSelectedInsurance> Members);

/// <summary>
/// 受付の今の保険の選択を読む公開の口（読み取りだけ。docs/specs/prescription-slips.md 4.2、#541）。患者の識別情報と保険の番号は持たない
/// （番号は Patients の口で、患者と組で読む）。別の医療機関の受付は行単位のセキュリティで見えず、選択がないのと同じになる。
/// </summary>
public interface IEncounterInsuranceSelectionReader
{
    /// <summary>今の選択。選択の行がなければ null（「保険なしを選んだ」とは違う）。</summary>
    Task<EncounterInsuranceSelectionSnapshot?> GetCurrentAsync(EncounterId encounter, CancellationToken cancellationToken);
}

internal sealed class EncounterInsuranceSelectionReader(ReceptionDbContext db, IUnitOfWork unitOfWork) : IEncounterInsuranceSelectionReader
{
    public async Task<EncounterInsuranceSelectionSnapshot?> GetCurrentAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var selections = await EncounterInsuranceReads.CurrentSelectionsAsync(db, [encounter], cancellationToken);
        return selections.TryGetValue(encounter, out var current)
            ? new EncounterInsuranceSelectionSnapshot(current.Selection.Sequence, current.Members
                .Select(m => new EncounterSelectedInsurance(m.Position, EligibilityCodes.ParseKind(m.Kind), InsuranceId.From(m.InsuranceId), InsuranceVersionId.From(m.InsuranceVersionId)))
                .ToList())
            : null;
    }
}
