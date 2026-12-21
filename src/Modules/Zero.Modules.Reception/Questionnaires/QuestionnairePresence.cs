namespace Zero.Modules.Reception.Questionnaires;

/// <summary>
/// 生きている問診（今の結び付けがその受付のもの）がある受付は取り消せない（docs/specs/questionnaire-intake.md 6.8）。
/// 受付の取消は受付の行をロックしてから確かめ、問診の結び付けも同じ行をロックするので、確かめの後に結び付けが増えない。
/// </summary>
internal sealed class QuestionnairePresence(QuestionnaireStore store) : IEncounterRecordPresence
{
    public string RecordKind => "questionnaire";

    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        await store.LiveLinkOnEncounterAsync(encounter.Value, cancellationToken) is not null;
}
