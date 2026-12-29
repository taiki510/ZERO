using Zero.Kernel.Identifiers;

namespace Zero.Modules.Records;

/// <summary>
/// 患者の時系列の項目を読む口の要求（docs/specs/record-history.md 3節）。期間は診療の日時で、<paramref name="From"/> 以上・<paramref name="Before"/> 未満
/// （どちらも診療日の始まりの時刻）。受付で出した指示（処方・検査の指示・栄養指導の依頼）は、確定の日時でなく受付の診療日で当てる（#1397）。
/// </summary>
/// <param name="Profession">職種で絞る（null なら絞らない）。</param>
/// <param name="ItemType">項目の種類で絞る（null なら絞らない）。</param>
/// <param name="Limit">返す件数の上限（診療の日時の新しい順に切る）。</param>
/// <param name="IncludeVoided">取消した項目を印つきで出すか（既定は出さない。record-history.md 4節。予診で使う。#531）。</param>
public sealed record PatientTimelineQuery(
    PatientId Patient, string? Profession, string? ItemType, DateTimeOffset? From, DateTimeOffset? Before, int Limit, bool IncludeVoided = false);

/// <summary>
/// 時系列の項目1件。<paramref name="At"/> は並べる時刻（受付で出した指示は受付の時刻）。口は <paramref name="At"/> の新しい順に返し、同じ時刻の中は、
/// 集める側が口の順のまま並べる。<paramref name="Row"/> は画面にそのまま返す行（JSON にする値の組）で、集める側は中身を読まず並べるだけ。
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

    /// <summary>呼んだ職員がこの口の項目を読めるか。読めないとき、集める側は中身も件数も求めず、除いた種類の名前だけを画面に返す（「ない」と「見せていない」を区別するため）。</summary>
    Task<bool> CanReadAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<PatientTimelineItem>> ListAsync(PatientTimelineQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// 読めるが、呼んだ職員には一部を除いて返した種類（例：管理栄養士の予診は身長・体重だけ。preinterview.md 6.8）。集める側は <c>omittedItemTypes</c> に足し、
    /// 画面が「ない」と読ませない。既定は空（既存の口は変えない）。
    /// </summary>
    Task<IReadOnlyList<string>> PartiallyOmittedItemTypesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
}
