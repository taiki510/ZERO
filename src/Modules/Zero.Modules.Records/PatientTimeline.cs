using Zero.Kernel.Identifiers;

namespace Zero.Modules.Records;

/// <summary>
/// 患者の時系列の項目を読む口の要求（docs/specs/record-history.md 3節）。期間は診療の日時で、<paramref name="From"/> 以上・<paramref name="Before"/> 未満。
/// </summary>
/// <param name="Profession">職種で絞る（null なら絞らない）。</param>
/// <param name="ItemType">項目の種類で絞る（null なら絞らない）。</param>
/// <param name="Limit">返す件数の上限（診療の日時の新しい順に切る）。</param>
public sealed record PatientTimelineQuery(PatientId Patient, string? Profession, string? ItemType, DateTimeOffset? From, DateTimeOffset? Before, int Limit);

/// <summary>
/// 時系列の項目1件。<paramref name="Row"/> は画面にそのまま返す行（JSON にする値の組）で、集める側は中身を読まず並べるだけ。
/// 行は <c>recordType</c>・<c>profession</c>・<c>clinicalAt</c> などを口の側が持つ。
/// </summary>
public sealed record PatientTimelineItem(PatientId Patient, Guid ItemId, DateTimeOffset At, IReadOnlyDictionary<string, object?> Row);

/// <summary>
/// 他のモジュールが公開する、患者の時系列の項目を読む口（過去の記録の画面に足す。record-history.md 3節。実装は Orders の処方）。
/// 読むだけ。口の側で、呼んだ職員がその項目を読めるかを確かめ、読めなければ空を返す（読みの権限を時系列の側で広げない）。
/// 作業の単位のトランザクションの中で呼ぶ。別の医療機関の患者は空。
/// </summary>
public interface IPatientTimelineSource
{
    /// <summary>この口が返す項目の種類と、書いた職種（記録の種類 → 職種）。絞り込みの検査に使う。</summary>
    IReadOnlyDictionary<string, string> ItemTypes { get; }

    Task<IReadOnlyList<PatientTimelineItem>> ListAsync(PatientTimelineQuery query, CancellationToken cancellationToken);
}
