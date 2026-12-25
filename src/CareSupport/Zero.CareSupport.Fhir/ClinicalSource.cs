using Zero.CareSupport.Core;

namespace Zero.CareSupport.Fhir;

/// <summary>
/// 連携元の口（docs/specs/care-followup.md 4.2節、ADR-0027）。診療支援層が本体（または既存の電子カルテ）から読むものは、この口だけを通す。
/// FHIR R4 の検索に対応する読み方だけを持つ：患者を鍵で引く（Patient?identifier=）、患者の予定（Appointment?patient=&amp;date=ge）、
/// 患者の受診（Encounter?patient=&amp;date=ge）、患者の検査の指示と結果の有無（ServiceRequest・DiagnosticReport。ADR-0060、docs/specs/missed-lab-follow-up.md 4.4）、
/// 患者の次回の目安（ServiceRequest。ADR-0064、docs/specs/next-visit-follow-up.md 4.5）。
/// 病名・検査の値・検査の名前・処方・観察は口に持たない（読めなければ抽出の条件に紛れ込まない。F-23）。
/// 連携元そのものが読めない（接続できない、時間切れ、応答の形が不正）ときは <see cref="ClinicalSourceUnavailableException"/> を出す。
/// 1人の患者の記録の形が正しくないときは、<see cref="FindPatientAsync"/> は <see cref="SourceState.Malformed"/> を返し、
/// 予定・受診の読みは <see cref="ClinicalSourceRecordMalformedException"/> を出す（抽出はその登録だけを読めないとする。6.1 の3）。
/// 読みは DB のトランザクションの外で、書き込みの前に済ませる（4.2節）。
/// </summary>
public interface IClinicalSource
{
    /// <summary>患者を鍵で引く。一致が0件・2件以上なら、それぞれの状態で返す（例外にしない）。</summary>
    Task<SourcePatientLookup> FindPatientAsync(SourcePatientKey key, CancellationToken cancellationToken);

    /// <summary>
    /// 読み（空白を除いた全体が同じ）・生年月日が同じ患者の数（docs/specs/care-enrollment.md 4・5節、ADR-0062）。両方を渡すと両方に当たる数。
    /// 数だけを返し、誰かは返さない（患者の一覧を返す口は足さない）。引いた本人も数に入る（除くのは呼ぶ側。<see cref="SimilarPatientRules"/>）。
    /// どちらも渡さなければ例外。読めない・読みを数えられる形にできないときは <see cref="ClinicalSourceUnavailableException"/>（0 と返さない）。
    /// </summary>
    Task<int> CountSimilarPatientsAsync(string? kana, DateOnly? birthDate, CancellationToken cancellationToken);

    /// <summary>患者の予定のうち、開始が <paramref name="since"/>（日本時間の日付）以後のもの。</summary>
    Task<IReadOnlyList<AppointmentFact>> ReadAppointmentsAsync(SourcePatientHandle patient, DateOnly since, CancellationToken cancellationToken);

    /// <summary>患者の受診のうち、開始が <paramref name="since"/>（日本時間の日付）以後のもの。</summary>
    Task<IReadOnlyList<EncounterFact>> ReadEncountersAsync(SourcePatientHandle patient, DateOnly since, CancellationToken cancellationToken);

    /// <summary>
    /// 患者を鍵でまとめて引く（docs/specs/fhir-read-batch.md 5.2・8.1節）。<paramref name="keys"/> と同じ長さ・同じ並びで返し、各結果は答えた鍵（Key）を持つ。
    /// 各結果は、同じ鍵を <see cref="FindPatientAsync"/> で引いたときと同じ。束に分ける大きさは実装の中で決める（呼ぶ側は全員を1回で渡す）。
    /// 連携元そのものが読めなければ <see cref="ClinicalSourceUnavailableException"/>（読めた分も返さない）。
    /// </summary>
    Task<IReadOnlyList<SourcePatientKeyedLookup>> FindPatientsAsync(IReadOnlyList<SourcePatientKey> keys, CancellationToken cancellationToken);

    /// <summary>
    /// 患者の予定と受診をまとめて読む（5.2・8.1節）。<paramref name="patients"/> と同じ長さ・同じ並びで返し、各結果は答えた患者（Patient）を持つ。
    /// 1人の記録の形の崩れは、その人の結果を <see cref="SourcePatientHistory.Malformed"/> にし、例外にしない（6.1 の3）。
    /// 連携元そのものが読めなければ <see cref="ClinicalSourceUnavailableException"/>（読めた分も返さない）。
    /// </summary>
    Task<IReadOnlyList<SourcePatientHistory>> ReadHistoriesAsync(IReadOnlyList<SourcePatientHandle> patients, DateOnly since, CancellationToken cancellationToken);

    /// <summary>
    /// 患者の検査の指示と、結果の有無をまとめて読む（missed-lab-follow-up.md 4.4）。<paramref name="patients"/> と同じ長さ・同じ並びで返し、各結果は答えた患者（Patient）を持つ。
    /// 2段で読む：先に指示（確定した日か検査の日が <paramref name="since"/> 以後）、後に報告（生きている指示が1つでもある患者だけ。採取日が、<paramref name="since"/> と
    /// その患者の生きている指示の最も早い確定日の、早いほう以後）。間に結果が結び付いたときに「結果がある」と読める側へ倒すため。
    /// 呼ぶのは、検査漏れの条件を使っていて、連携元の状態が「読める」、本人の照らしに合う患者だけ（使わない情報を読まない）。
    /// 1人の記録の形の崩れは <see cref="SourceLabHistory.Malformed"/>。連携元が読めない・別の患者の指示や報告が混ざっていれば <see cref="ClinicalSourceUnavailableException"/>。
    /// </summary>
    Task<IReadOnlyList<SourceLabHistory>> ReadLabHistoriesAsync(IReadOnlyList<SourcePatientHandle> patients, DateOnly since, CancellationToken cancellationToken);

    /// <summary>
    /// 患者の次回の目安をまとめて読む（next-visit-follow-up.md 4.5）。<paramref name="patients"/> と同じ長さ・同じ並びで返し、各結果は答えた患者（Patient）を持つ。
    /// 目安は、基準の日が <paramref name="since"/> 以後のもの。基にする目安（<see cref="NextVisitRules.Choose"/>）の基準の日が <paramref name="appointmentsSince"/>（予定を読んだ範囲の始まり）より
    /// 前の患者だけ、基準の日からの予定をもう一度読む（読まないと、それより古い来院せず・取り消しを見落とし、本体の一覧と違う答えになる）。
    /// 呼ぶのは、次回の目安の条件を使っていて、連携元の状態が「読める」、本人の照らしに合う患者だけ。受診・予定を読み終えた後に呼ぶ。
    /// 1人の記録の形の崩れは <see cref="SourceNextVisitHistory.Malformed"/>。連携元が読めない・別の患者の目安や、目安でない ServiceRequest が混ざっていれば <see cref="ClinicalSourceUnavailableException"/>。
    /// </summary>
    Task<IReadOnlyList<SourceNextVisitHistory>> ReadNextVisitGuidesAsync(
        IReadOnlyList<SourcePatientHandle> patients, DateOnly since, DateOnly appointmentsSince, CancellationToken cancellationToken);
}

/// <summary>次回の目安の読みの結果1つ。どの患者に答えたか（<see cref="Patient"/>）を持つ（HZ-208 と同じ照らし）。</summary>
public abstract record SourceNextVisitHistory(SourcePatientHandle Patient)
{
    /// <summary>読めた。</summary>
    public sealed record Read(SourcePatientHandle Patient, NextVisitGuideFacts Facts) : SourceNextVisitHistory(Patient);

    /// <summary>この患者の目安・予定の記録の形が崩れている（この登録だけを読めないとする）。</summary>
    public sealed record Malformed(SourcePatientHandle Patient) : SourceNextVisitHistory(Patient);
}

/// <summary>検査の指示と結果の読みの結果1つ。どの患者に答えたか（<see cref="Patient"/>）を持つ（HZ-208 と同じ照らし）。</summary>
public abstract record SourceLabHistory(SourcePatientHandle Patient)
{
    /// <summary>読めた。<paramref name="Reports"/> は、生きている指示がなく報告を読まなかったときは null（「0件」と分ける）。</summary>
    public sealed record Read(SourcePatientHandle Patient, IReadOnlyList<LabOrderFact> Orders, IReadOnlyList<LabReportFact>? Reports) : SourceLabHistory(Patient);

    /// <summary>この患者の検査の指示・報告の記録の形が崩れている（この登録だけを読めないとする）。</summary>
    public sealed record Malformed(SourcePatientHandle Patient) : SourceLabHistory(Patient);
}

/// <summary>束の患者の引きの結果1つ。どの鍵に答えたか（<see cref="Key"/>）を持つ（位置だけで対応させない。fhir-read-batch.md 8.4節、HZ-208）。</summary>
public sealed record SourcePatientKeyedLookup(SourcePatientKey Key, SourcePatientLookup Lookup);

/// <summary>束の履歴の読みの結果1つ。どの患者に答えたか（<see cref="Patient"/>）を持つ（8.4節、HZ-208）。</summary>
public abstract record SourcePatientHistory(SourcePatientHandle Patient)
{
    /// <summary>読めた。予定・受診は、1件の読み（ReadAppointmentsAsync・ReadEncountersAsync）と同じもの。</summary>
    public sealed record Read(SourcePatientHandle Patient, IReadOnlyList<AppointmentFact> Appointments, IReadOnlyList<EncounterFact> Encounters) : SourcePatientHistory(Patient);

    /// <summary>この患者の予定・受診の記録の形が崩れている（6.1 の3。この登録だけを読めないとする）。</summary>
    public sealed record Malformed(SourcePatientHandle Patient) : SourcePatientHistory(Patient);
}

/// <summary>連携元の中で患者を指す値（FHIR の論理ID）。連携元の外へは出さない（保存しない。患者は業務上の識別子で指す。ADR-0027）。</summary>
public sealed record SourcePatientHandle(string SourceId);

/// <summary>連携元の患者の表示（画面と登録の前の確かめにだけ使う。保存しない。5.3節）。</summary>
public sealed record SourcePatientDisplay(string? Name, string? Kana, DateOnly? BirthDate, string? Gender, string Number, string? Phone);

/// <summary>連携元で引いた患者。</summary>
public sealed record SourcePatientRecord(SourcePatientHandle Handle, SourcePatientDisplay Display, PatientFacts Facts);

/// <summary>
/// 患者を鍵で引いた結果。<see cref="State"/> が Readable・Inactive・Deceased のときだけ <see cref="Patient"/> がある。
/// NotFound（0件）・Ambiguous（2件以上）・Malformed（形が不正）のときはない。
/// </summary>
public sealed record SourcePatientLookup(SourceState State, SourcePatientRecord? Patient);

/// <summary>
/// 連携元の読みの失敗の共通の型。連携元そのものの失敗（<see cref="ClinicalSourceUnavailableException"/>）と、
/// 1人の患者の記録の形の崩れ（<see cref="ClinicalSourceRecordMalformedException"/>）の2つだけがある。
/// 画面の表示や登録の確かめのように、1人の患者だけを読む口は、どちらも「読めない」として扱ってよい。抽出は2つを分けて扱う（6.1 の3・4）。
/// </summary>
public abstract class ClinicalSourceReadException : Exception
{
    protected ClinicalSourceReadException(string message)
        : base(message)
    {
    }

    protected ClinicalSourceReadException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>連携元そのものが読めない（接続できない、時間切れ、応答の形が不正）。抽出は途中まで読めた結果も使わない（6.1 の4）。</summary>
public sealed class ClinicalSourceUnavailableException : ClinicalSourceReadException
{
    public ClinicalSourceUnavailableException()
        : base("連携元を読めませんでした。")
    {
    }

    public ClinicalSourceUnavailableException(string message)
        : base(message)
    {
    }

    public ClinicalSourceUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// 連携元は読めたが、1人の患者の記録（Patient・Appointment・Encounter・ServiceRequest・DiagnosticReport）の形が正しくない（論理IDがない、参照の値が鍵の形に合わない、状態が読めない）。
/// 抽出はその登録だけを <see cref="SourceState.Malformed"/>（読めない）として数え、ほかの患者の判定は続ける（6.1 の3）。
/// 1件の崩れで医療機関の抽出全体を止めると、関係のない患者も拾われなくなるため（#335 のコードレビュー必須1）。
/// 文には入力の値を入れない。
/// </summary>
public sealed class ClinicalSourceRecordMalformedException : ClinicalSourceReadException
{
    public ClinicalSourceRecordMalformedException()
        : base("連携元の患者の記録の形が正しくありません。")
    {
    }

    public ClinicalSourceRecordMalformedException(string message)
        : base(message)
    {
    }

    public ClinicalSourceRecordMalformedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
