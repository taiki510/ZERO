using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Reception;

/// <summary>受付ID（REQ-103 の6。医療機関の中で一意）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<EncounterId>))]
public readonly record struct EncounterId : IGuidIdentifier<EncounterId>
{
    public EncounterId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(EncounterId));

    public Guid Value { get; }

    public static EncounterId From(Guid value) => new(value);

    public static EncounterId New() => new(Guid.NewGuid());

    /// <summary>パスなどの文字列から変える。空の GUID・GUID でない値は失敗（Minimal API では 400）。</summary>
    public static bool TryParse(string? text, out EncounterId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>診療科ID（reception.department の行）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<DepartmentId>))]
public readonly record struct DepartmentId : IGuidIdentifier<DepartmentId>
{
    public DepartmentId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(DepartmentId));

    public Guid Value { get; }

    public static DepartmentId From(Guid value) => new(value);

    public static DepartmentId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out DepartmentId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// 受付の状態（docs/specs/visit-flow.md 5.1節の符号の表）。後ろへは戻らない（手での戻しは M3）。並びは状態の順位（<c>&gt;=</c> で比べる所がある）。
/// 予診済み（#531、docs/specs/preinterview.md 6.6、ADR-0043 の決定5）は受付済みと診察中の間で、「診察を始める前」の側に入る。
/// 値を足すときは符号の変換（<see cref="EncounterStatusCodeNames"/>）と、状態を値と比べる箇所（設計メモ 6.6 の一覧）を直す。
/// </summary>
public enum EncounterStatus
{
    Accepted,
    PreExamined,
    InExamination,
    ExaminationFinished,
    AwaitingBilling,

    /// <summary>会計済み（billing-link-m3.md 14.3。会計待ちの次。取消より前に置き、状態の順の比べ（既に先にいるか）に使う）。</summary>
    Settled,
    Cancelled,
}

/// <summary>来院の種類（初診・再診。職員が選ぶ。算定の判断はレセコン。visit-flow.md 5.1節、PR #251 の code の推奨4）。</summary>
public enum VisitKind
{
    First,
    Return,
}

/// <summary>
/// 他のモジュール向けの受付の要約（visit-flow.md 4.2節）。患者の識別情報（氏名など）と職員の表示名は持たない。
/// <paramref name="AppointmentId"/> は、予約から作った受付ならその予約（受付の表の appointment_id。appointments.md 4.2節。#368）。
/// </summary>
public sealed record EncounterSummary(
    EncounterId EncounterId,
    PatientId PatientId,
    DateOnly ServiceDate,
    DateTimeOffset AcceptedAt,
    DepartmentId DepartmentId,
    string DepartmentCode,
    string DepartmentName,
    StaffId AttendingPhysician,
    VisitKind VisitKind,
    EncounterStatus Status,
    AppointmentId? AppointmentId = null);

/// <summary>診療科の符号・名前・有効か（<see cref="IDepartmentDirectory"/> の答え）。</summary>
public sealed record DepartmentFacts(DepartmentId DepartmentId, string Code, string Name, bool Active);

/// <summary>
/// 診療科を読む公開の口（読み取りだけ。会計連携の診療科の対応表が、診療科が実在するかを確かめるため。docs/specs/billing-link-m3.md 4.1、#427）。
/// 別の医療機関の診療科は「ない」（null）。作業の単位のトランザクションの中で呼ぶ。
/// </summary>
public interface IDepartmentDirectory
{
    Task<DepartmentFacts?> GetAsync(DepartmentId department, CancellationToken cancellationToken);

    /// <summary>いまの医療機関の診療科の一覧（表示の順）。</summary>
    Task<IReadOnlyList<DepartmentFacts>> ListAsync(CancellationToken cancellationToken);
}

/// <summary>受付を読む公開の口（読み取りだけ）。別の医療機関の受付は「ない」（null）。作業の単位のトランザクションの中で呼ぶ。</summary>
public interface IEncounterDirectory
{
    Task<EncounterSummary?> GetAsync(EncounterId encounter, CancellationToken cancellationToken);

    /// <summary>
    /// 受付の集まりの要約（取消した受付を含む。並びは問わない）。見えない受付は結果に入らない。患者の文書の一覧が、文書ごとの受付を1件ずつ読まないため
    /// （docs/specs/documents.md 4節、#550）。
    /// </summary>
    Task<IReadOnlyList<EncounterSummary>> GetManyAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken);

    /// <summary>
    /// 患者の集まりの、ある診療日の受付（取消を除く。受付時刻の順）。過去の日も読む（会計連携のレセコンの受付の一覧が、
    /// 結び付けの候補を示すため。billing-link-m3-ui.md 10節の1）。
    /// </summary>
    Task<IReadOnlyList<EncounterSummary>> ListOfPatientsOnDateAsync(IReadOnlyCollection<PatientId> patients, DateOnly serviceDate, CancellationToken cancellationToken);

    /// <summary>
    /// いまの状態が「診察終了」「会計待ち」「会計済み」のどれかで、診療日が <paramref name="firstDate"/> から <paramref name="lastDate"/> まで（両端を含む）、
    /// 原因 record_finalized の「診察終了」への変化の時刻が <paramref name="since"/> 以後の受付（取消と、診察中に戻した受付を除く）。
    /// 件数の上限を置かず、当たる受付をすべて返す（並びは変化の時刻・受付IDの順）。会計連携の「医師の確定と同時の送信」の背景の処理が、確定を見つけるために読む
    /// （docs/specs/billing-automation.md 8.1。確定のトランザクションには何も足さない）。「診察終了」だけにすると、背景の処理が見つける前に職員が送った・
    /// 会計済みにした受付が抜ける（#1061、HZ-107）。
    /// </summary>
    Task<IReadOnlyList<EncounterSummary>> ListRecordFinalizedSinceAsync(DateOnly firstDate, DateOnly lastDate, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>
    /// 受付の患者の「前回の受診日」：この受付の診療日より前の診療日で、取消していない同じ患者の受付の最新の日（docs/specs/lab-orders-and-nutrition-requests.md 3.2・7.4、ADR-0042 の決定2）。
    /// 同じ日の別の受付は数えない（日付で比べる）。なければ null。受付一覧の「本日の検査あり」と同じ定義（定義は Reception の1か所）。
    /// 受付が見えなければ null。
    /// </summary>
    Task<DateOnly?> GetPreviousServiceDateAsync(EncounterId encounter, CancellationToken cancellationToken);

    /// <summary>
    /// 患者の、病名を付けられる状態（受付済み・予診済み・診察中）の受付（取消を除く。受付時刻の順）。病名の取消の前の読みが「付け直せる受付」を示すために読む
    /// （docs/specs/diseases.md 15.4・15.5.2、REQ-406 の19）。状態の集まりは、Orders の病名を付ける・変える操作が受ける状態と同じ（試験で照らす）。
    /// </summary>
    Task<IReadOnlyList<EncounterSummary>> ListAddableOfPatientAsync(PatientId patient, CancellationToken cancellationToken);

    /// <summary>
    /// 患者の、診療日が <paramref name="firstDate"/> から <paramref name="lastDate"/> まで（両端を含む）の受付（取消を除く）。診療日の新しい順、同じ日は受付時刻の新しい順。
    /// 患者の条件は SQL に入れる（同じ読みの別の患者の受付を混ぜない。HZ-010）。栄養指導の記録を書く受付を選ぶために読む（docs/specs/nutrition-records.md 7.6・7.7、#1126）。
    /// </summary>
    Task<IReadOnlyList<EncounterSummary>> ListOfPatientAsync(PatientId patient, DateOnly firstDate, DateOnly lastDate, CancellationToken cancellationToken);
}

/// <summary>
/// 受付の指示の状態を読むときの、受付1件の入力（lab-orders-and-nutrition-requests.md 4.2節、ADR-0041・ADR-0042）。
/// <paramref name="PreviousServiceDate"/> は Reception が決めた前回の受診日（<see cref="IEncounterDirectory.GetPreviousServiceDateAsync"/> と同じ定義）。
/// </summary>
public sealed record EncounterOrderStateQuery(EncounterId EncounterId, PatientId PatientId, DateOnly ServiceDate, DateOnly? PreviousServiceDate);

/// <summary>次回の目安の ID（orders.next_visit_guide の行。docs/specs/next-visit-guide.md 5.2）。公開の型で素の Guid を受け渡さないため、要約と一緒に Reception に置く。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<NextVisitGuideId>))]
public readonly record struct NextVisitGuideId : IGuidIdentifier<NextVisitGuideId>
{
    public NextVisitGuideId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(NextVisitGuideId));

    public Guid Value { get; }

    public static NextVisitGuideId From(Guid value) => new(value);

    public static bool TryParse(string? text, out NextVisitGuideId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// 次回の目安の要約（受付一覧・受付の読みの <c>nextVisitGuide</c>。docs/specs/next-visit-guide.md 6.5）。Orders が目安の今の版（「記録」）から作る。
/// <paramref name="Basis"/> は <c>date</c>・<c>weeks</c>・<c>months</c>。メモの中身は持たない（受付一覧は医事職員も見る）。
/// </summary>
public sealed record NextVisitGuideSummary(NextVisitGuideId GuideId, int VersionNumber, string Basis, int? IntervalCount, DateOnly TargetDate, bool HasMemo);

/// <summary>受付の指示の状態（受付一覧・受付の読みの印。prescriptions.md 15.4・15.7（#540）、lab-orders-and-nutrition-requests.md 4.2・6.6節（#532））。</summary>
/// <param name="HasLivePrescription">生きている処方（確定も破棄もしていない版1の下書きがある、または確定した版があり取消していない処方）があるか。</param>
/// <param name="HasCancelledPrescription">取消した処方があるか。</param>
/// <param name="HasOpenCorrectionDraft">確定も破棄もしていない処方の訂正の下書き（版2以降）があるか。</param>
/// <param name="SlipReissueRequired">
/// 処方箋について対応が要るか（古い版の紙の始末が要る処方か、訂正の後の版の紙をまだ刷っていない処方がある。prescription-slips.md 4.3、#541）。
/// </param>
/// <param name="LabDueCount">この受付に当たる検査の指示の数（「本日の検査あり」。REQ-410 の5、3.2節）。</param>
/// <param name="NextVisitGuide">今の版が「記録」の次回の目安の要約（#539、next-visit-guide.md 4.3・6.5）。メモの中身は持たない。なければ null。</param>
/// <param name="NextVisitLabCount">この受付で確定して取消していない、「次回の受診時」の検査の指示の数（「次回の検査あり」。REQ-512 の3）。</param>
public sealed record EncounterOrderState(
    bool HasLivePrescription, bool HasCancelledPrescription, bool HasOpenCorrectionDraft, bool SlipReissueRequired, int LabDueCount,
    NextVisitGuideSummary? NextVisitGuide = null, int NextVisitLabCount = 0)
{
    /// <summary>
    /// 古い版の処方箋の紙の始末（回収か薬局への連絡の記録）が要る処方があるか（prescription-slips.md 4.3、#541）。交付の記録の有無によらない。
    /// 真なら <see cref="SlipReissueRequired"/> も真。
    /// </summary>
    public bool SlipSettlementRequired { get; init; }

    /// <summary>処方も検査の指示もない受付の状態（結果に含まれない受付を呼ぶ側がこう読む）。</summary>
    public static readonly EncounterOrderState None = new(false, false, false, false, 0);

    /// <summary>取消した処方があり、生きている処方がない（受付一覧の「処方はすべて取消」の印の、処方の側）。</summary>
    public bool AllCancelled => HasCancelledPrescription && !HasLivePrescription;
}

/// <summary>
/// 受付ごとの指示の状態を読む口（ADR-0041 で決めた口。#540 で処方の印、#532 で検査の「本日の検査あり」を足した）。Reception が定め、Orders が実装する
/// （記録の <see cref="IEncounterRecordStateSource"/> と同じ形。ADR-0023 の決定3：印は持たずに照会で決める）。
/// 登録がなければ起動を止める（印が出ないと、受付の取消・送信の 409 の理由が分からなくなり、「次回の受診時」の検査が漏れるため）。作業の単位のトランザクションの中で呼ぶ。
/// 受付の集まりをまとめて読む（受付ごとに往復しない）。処方も当たる検査の指示もない受付は結果に含めなくてよい（呼ぶ側は <see cref="EncounterOrderState.None"/> と読む）。
/// 取消した受付も渡してよいが、その受付の <see cref="EncounterOrderState.LabDueCount"/> は呼ぶ側が使わない（取消した受付に「本日の検査あり」を出さない。6.6節）。
/// </summary>
public interface IEncounterOrderStateSource
{
    Task<IReadOnlyDictionary<EncounterId, EncounterOrderState>> GetAsync(IReadOnlyCollection<EncounterOrderStateQuery> encounters, CancellationToken cancellationToken);
}

/// <summary>
/// 受付の遷移を書かせる主体（ADR-0038 決定4、docs/specs/billing-automation.md 8.2「受付の遷移の主体」）。職員（<see cref="Staff"/>）か、
/// 職員のいない背景の処理（<see cref="System"/>）の2つだけ。呼ぶ側のモジュールの自動の種類は持ち込まない（どの自動の種類かは遷移の source_id から辿る）。
/// </summary>
public sealed record EncounterTransitionActor
{
    private EncounterTransitionActor(StaffId? staff) => StaffId = staff;

    /// <summary>職員のとき、その職員。<see cref="System"/> のとき null。</summary>
    public StaffId? StaffId { get; }

    /// <summary>職員が書かせる遷移（今の要求の職員と同じでなければ口が拒む）。</summary>
    public static EncounterTransitionActor Staff(StaffId staff) => new(staff);

    /// <summary>職員のいない背景の処理が書かせる遷移（背景の処理の範囲の外では口が拒む）。</summary>
    public static EncounterTransitionActor System { get; } = new((StaffId?)null);
}

/// <summary>
/// 受付のいまの状態の行をロックした手形（visit-flow.md 4.2節）。Reception の外では作れない（構築子は internal）。
/// 取ったときの作業の単位とトランザクションの番号を持ち、別のトランザクションで渡されたら <see cref="EncounterLockNotHeldException"/>。
/// </summary>
public sealed class LockedEncounter
{
    internal LockedEncounter(EncounterId encounterId, PatientId patientId, EncounterStatus status, object unitOfWork, long transactionNumber)
    {
        EncounterId = encounterId;
        PatientId = patientId;
        Status = status;
        UnitOfWork = unitOfWork;
        TransactionNumber = transactionNumber;
    }

    public EncounterId EncounterId { get; }

    /// <summary>受付が属する患者（記録を作るときに本文の患者と照らす。visit-flow.md 6.1節）。</summary>
    public PatientId PatientId { get; }

    /// <summary>ロックを取ったときの状態。</summary>
    public EncounterStatus Status { get; }

    internal object UnitOfWork { get; }

    internal long TransactionNumber { get; }
}

/// <summary>状態の連動の結果（visit-flow.md 4.2節）。</summary>
public enum EncounterTransitionResult
{
    /// <summary>進めた。</summary>
    Advanced,

    /// <summary>既に先にいる（変えない）。</summary>
    AlreadyAhead,

    /// <summary>取り消された受付（拒む。呼ぶ側は 409 にする）。</summary>
    Cancelled,
}

/// <summary>
/// 受付の状態の連動の書き込み（visit-flow.md 4.2節・6.1節）。呼ぶ側と同じ作業の単位のトランザクションの中で呼ぶ。
/// ロックの順番は「受付のいまの状態の行 → 自分のモジュールの行 → 監査の連鎖」（6.0節）。
/// </summary>
public interface IEncounterProgress
{
    /// <summary>受付のいまの状態の行をロックして、いまの状態を返す。見えなければ（存在しない・別の医療機関）null。</summary>
    Task<LockedEncounter?> LockAsync(EncounterId encounter, CancellationToken cancellationToken);

    /// <summary>
    /// 医師の記録の確定による遷移：受付済み・診察中 → 診察終了。既に診察終了・会計待ちなら変えない。取消なら <see cref="EncounterTransitionResult.Cancelled"/>。
    /// <paramref name="recordVersionId"/> は確定した版のID（Reception は Records の型を参照できないので素の Guid。visit-flow.md 4.2節の例外）。
    /// </summary>
    Task<EncounterTransitionResult> RecordFinalizedAsync(LockedEncounter encounter, Guid recordVersionId, CancellationToken cancellationToken);

    /// <summary>
    /// 送信の操作による遷移：診察終了 → 会計待ち。既に会計待ちなら変えない。取消なら <see cref="EncounterTransitionResult.Cancelled"/>。
    /// 診察終了より前（受付済み・診察中）からは進めず <see cref="EncounterTransitionNotAllowedException"/>（送信の側が確定した記録を先に確かめるので、通常は起きない）。
    /// <paramref name="submissionId"/> は送信の操作のID（BillingLink の型を参照できないので素の Guid）。
    /// <paramref name="actor"/> は送信の行に書いた主体と同じもの（ADR-0038 決定4）。<see cref="EncounterTransitionActor.Staff"/> は今の利用者の職員と同じとき、
    /// <see cref="EncounterTransitionActor.System"/> は背景の処理の範囲（<see cref="Zero.Kernel.Tenancy.BackgroundExecution"/>）で職員がいないときだけ受け、
    /// ほかは <see cref="InvalidOperationException"/>（不具合）。
    /// </summary>
    Task<EncounterTransitionResult> BillingSubmittedAsync(LockedEncounter encounter, Guid submissionId, EncounterTransitionActor actor, CancellationToken cancellationToken);

    /// <summary>
    /// 会計済みにする遷移（billing-link-m3.md 14.3・14.6。#542）：診察終了・会計待ち → 会計済み。既に会計済みなら変えない。取消なら <see cref="EncounterTransitionResult.Cancelled"/>。
    /// 受付済み・診察中（記録が確定していない）からは進めず <see cref="EncounterTransitionNotAllowedException"/>（会計連携の側が先に確かめて 409 にするので、通常は起きない）。
    /// <paramref name="confirmationId"/> は会計済みの記録の ID（BillingLink の型を参照できないので素の Guid。visit-flow.md 4.2 の例外）。
    /// 主体は職員だけ（M3 の会計済みは、自動でも照会した職員が主体。14.2 の6）。
    /// </summary>
    Task<EncounterTransitionResult> SettlementConfirmedAsync(LockedEncounter encounter, Guid confirmationId, EncounterTransitionActor actor, CancellationToken cancellationToken);

    /// <summary>
    /// 予診の記録による遷移：受付済み → 予診済み（#531、docs/specs/preinterview.md 6.6）。予診済み以降なら変えない（<see cref="EncounterTransitionResult.AlreadyAhead"/>）。
    /// 取消なら <see cref="EncounterTransitionResult.Cancelled"/>。主体は今の要求の職員。<paramref name="preinterviewVersion"/> は予診の版1の ID
    /// （Reception は Records の型を参照できないので、Reception の側の型 <see cref="PreinterviewVersionRef"/> で受ける。遷移の行の source_id に写すだけ）。
    /// </summary>
    Task<EncounterTransitionResult> PreinterviewRecordedAsync(LockedEncounter encounter, PreinterviewVersionRef preinterviewVersion, CancellationToken cancellationToken);
}

/// <summary>
/// 受付の遷移の元になった予診の版の ID（#531）。Records の予診の版 ID を、Reception の公開の口で素の Guid にしないための型（visit-flow.md 4.2）。
/// </summary>
public readonly record struct PreinterviewVersionRef(Guid Value);

/// <summary>
/// 受付の状態の API・DB の符号（visit-flow.md 5.1節）。他のモジュールは状態の符号をここから得て、自分で switch を持たない（#531、preinterview.md 6.6）。
/// </summary>
public static class EncounterStatusCodeNames
{
    /// <summary>状態の符号（例：<c>pre_examined</c>）。</summary>
    public static string Of(EncounterStatus status) => EncounterStatusCodes.Code(status);
}

/// <summary>前のトランザクション（または別の作業の単位）で取った <see cref="LockedEncounter"/> を使おうとした（ロックが切れている）。</summary>
public sealed class EncounterLockNotHeldException : InvalidOperationException
{
    public EncounterLockNotHeldException()
        : base("受付のロックは、取ったときのトランザクションの中でだけ使えます。")
    {
    }

    public EncounterLockNotHeldException(string message)
        : base(message)
    {
    }

    public EncounterLockNotHeldException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>遷移の表（visit-flow.md 6.1節）にない遷移を求められた（例：受付済みから会計待ちへの飛び越し）。</summary>
public sealed class EncounterTransitionNotAllowedException : InvalidOperationException
{
    public EncounterTransitionNotAllowedException()
        : base("受付の状態の遷移の表にない遷移です。")
    {
    }

    public EncounterTransitionNotAllowedException(string message)
        : base(message)
    {
    }

    public EncounterTransitionNotAllowedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// 受付に記録があるか（受付を取り消せるか。visit-flow.md 4.1節）。Records（#245）と Orders（#421）が実装する。
/// 登録がなければ起動を止める。
/// </summary>
public interface IEncounterRecordPresence
{
    /// <summary>
    /// 生きている記録が1件でもあれば true。Records の実装は、破棄していない確定前の下書きがあるか、確定した版があり取消していない記録を数え、
    /// 破棄した下書きしかない記録・取消した記録は数えない（#422、docs/specs/record-corrections.md 4.2）。Orders の実装は自分の規則で答える。
    /// </summary>
    Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken);

    /// <summary>
    /// この実装が数える記録の種類の符号（<c>clinical_record</c>・<c>preinterview</c>・<c>prescription</c>・<c>disease</c>）。受付の取消の 409 encounter-has-records の
    /// 本文 <c>remainingRecordKinds</c> に、true を返した実装の種類を入れる（#531、preinterview.md 6.7）。
    /// </summary>
    string RecordKind { get; }
}

/// <summary>手での状態の戻しを止める理由（Reception が定め、右のモジュールが実装する。ADR-0023 の決定4、ADR-0055 の決定3）。</summary>
public enum EncounterRevertBlocker
{
    /// <summary>会計連携の側で、この受付の送信・会計の照会・会計の確定のどれかが始まっている、または終わりのない確定と同時の送信の仕事がある。</summary>
    BillingActivity,
}

/// <summary>
/// 受付を手で戻してよいかを、右のモジュールが自分の事実で答える口（docs/specs/reception-list-remaining.md 5.2）。複数の実装を許し、すべての答えを合わせる。
/// 一覧の表示（戻せるか）と、戻す操作のロックの下の確かめの両方で同じ実装を呼ぶ。登録がなければ起動を止める。
/// </summary>
public interface IEncounterRevertBlockers
{
    /// <summary>止める受付だけを返す（止めない受付は辞書に入れない）。作業の単位のトランザクションの中で呼ぶ。ロックは取らない。</summary>
    Task<IReadOnlyDictionary<EncounterId, EncounterRevertBlocker>> GetAsync(IReadOnlyCollection<EncounterSummary> encounters, CancellationToken cancellationToken);
}

/// <summary>受付に残る記録・指示の状態（下書きか、確定して取消していないものか。5.2）。</summary>
public enum EncounterOpenWorkState
{
    Draft,
    Finalized,
}

/// <summary>受付に残るものの種類ごとの件数。中身・患者の値・書き手は持たない（4.4）。</summary>
/// <param name="Kind">種類の符号（clinical_record・preinterview・prescription・lab_order・disease・nutrition_request）。</param>
public sealed record EncounterOpenWorkItem(string Kind, EncounterOpenWorkState State, int Count);

/// <summary>
/// 受付に残るもの（破棄していない下書き、確定して取消していないもの、取消していない予診）を、右のモジュールが自分の事実で答える口（4.4・5.2）。
/// Reception が定め、Records と Orders が実装する。複数の実装を許し、すべての答えを合わせる。登録がなければ起動を止める。
/// 受付の取消の判定（<see cref="IEncounterRecordPresence"/>）には使わない（表示のための口）。
/// </summary>
public interface IEncounterOpenWork
{
    /// <summary>件数が1以上の項目だけを返す。作業の単位のトランザクションの中で呼ぶ。ロックは取らない。</summary>
    Task<IReadOnlyList<EncounterOpenWorkItem>> GetAsync(EncounterId encounter, CancellationToken cancellationToken);
}

/// <summary>受付の記録の状態（受付一覧の「記録はすべて取消」の印のため。record-corrections.md 4.2・7.5）。</summary>
/// <param name="HasLiveRecord">生きている記録（<see cref="IEncounterRecordPresence"/> の Records の意味）があるか。</param>
/// <param name="HasVoidedRecord">取消した記録があるか。</param>
public sealed record EncounterRecordState(bool HasLiveRecord, bool HasVoidedRecord)
{
    /// <summary>取消した記録があり、生きている記録がない（受付一覧の印の条件の、記録の側）。</summary>
    public bool AllVoided => HasVoidedRecord && !HasLiveRecord;
}

/// <summary>
/// 受付ごとの記録の状態を読む口（受付一覧の印。#422、record-corrections.md 4.2）。Reception が定め、Records が実装する。
/// 登録がなければ起動を止める（印が出ないまま、会計連携の送信の 409 の理由が分からなくなるため。ADR-0023 の決定4）。作業の単位のトランザクションの中で呼ぶ。
/// 記録のない受付は結果に含めなくてよい（呼ぶ側は「記録なし」と読む）。
/// </summary>
public interface IEncounterRecordStateSource
{
    Task<IReadOnlyDictionary<EncounterId, EncounterRecordState>> GetAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken);
}

/// <summary>
/// 受付一覧に出す会計連携の状態（visit-flow.md 4.1・4.2節）。BillingLink が実装する（#246）。登録がなければ起動を止める。
/// 入力は受付の要約（同じ日・同じ診療科の2つ目の受付の印を、BillingLink が受付の表を読まずに決めるため。docs/specs/billing-link.md 6.4・12節）。
/// 作業の単位のトランザクションの中で呼ぶ。部品（レセコン）を呼ばず、台帳だけを読む（REQ-501 の7）。
/// </summary>
public interface IEncounterBillingStatusSource
{
    Task<IReadOnlyDictionary<EncounterId, BillingLinkStatusView>> GetStatusesAsync(IReadOnlyCollection<EncounterSummary> encounters, CancellationToken cancellationToken);
}

/// <summary>送った後に変わった印の中身（billing-link-m3.md 12.3 の4）。<paramref name="LastChangedAt"/> は示すためだけに使う（判定に使わない）。</summary>
public sealed record BillingChangedAfterSubmission(IReadOnlyList<string> Parts, DateTimeOffset? LastChangedAt);

/// <summary>連携の状態（visit-flow.md 5.3節の5つ）。</summary>
public enum BillingLinkStatus
{
    NotSubmitted,
    Sending,
    Accepted,
    Rejected,
    Unknown,

    /// <summary>相違：照会でレセコンに内容の違う受付が見つかった（受理と読まない。billing-link-m3.md 6.3）。</summary>
    Conflict,

    /// <summary>警告つき受理（billing-medical-data.md 6.3・6.5。REQ-502 の2）。受理と同じく次へ進めるが、受理と同じ見た目にしない。</summary>
    AcceptedWithWarning,

    /// <summary>一部だけ登録（中途データだけ。billing-medical-data.md 6.3。REQ-503 の7）。成功として扱わない。</summary>
    Partial,
}

/// <summary>
/// 受付の会計連携の形（billing-link-m3-ui.md 6.1・10節の2。ADR-0035 決定1・2）。来院を ZERO から送る形か、レセコンの受付に結び付ける形か。
/// どちらの形かはサーバーが受付ごとに決める（送信の行に写した持ち主、結び付けの有無、今の設定の順。billing-link-m3.md 6.1）。
/// </summary>
public enum BillingLinkMode
{
    Submission,
    ReceiptVisitLink,
}

/// <summary>拒否の理由の分類（visit-flow.md 4.2節）。</summary>
public enum BillingRejectionCategory
{
    BusinessError,
    AuthFailure,
    OtherTerminalInUse,
}

/// <summary>
/// 「他端末使用中」の自動の送り直しの状態（docs/specs/billing-automation.md 9節）。<paramref name="State"/> は waiting・exhausted・stopped・off。
/// <paramref name="NextAt"/> は waiting のときの次の時機、<paramref name="StopCode"/> は stopped のときの符号。
/// </summary>
public sealed record BillingAutomaticResend(string State, int Used, int Max, DateTimeOffset? NextAt, string? StopCode);

/// <summary>
/// 医師の確定と同時の送信の仕事の状態（docs/specs/billing-automation.md 9節）。<paramref name="State"/> は pending・submitted・superseded・blocked・expired・withdrawn・imported。
/// 符号と種類は blocked のときだけ。
/// </summary>
public sealed record BillingAutomaticSend(string State, string? BlockedCode, string? BlockedKind);

/// <summary>
/// 受付の最新の会計の結果の照会（docs/specs/billing-link-m3.md 14.9）。<paramref name="State"/> は found・not_found・ambiguous・patient_mismatch・unavailable。
/// 受付一覧は全患者の行を出すので、金額・伝票番号は持たない（受付を開いたときの読みの口だけが出す）。照会がなければ持たない（null）。
/// </summary>
public sealed record BillingSettlementSummary(string State, DateTimeOffset InquiredAt);

/// <summary>
/// 受付一覧の1行の連携の状態（visit-flow.md 4.2節）。組み合わせの決まり（拒否のときだけ分類がある、照会が要るのは不明のときだけ、
/// 前回届かなかった印は未送信のときだけ、同じ日・同じ診療科の2つ目の印は送信のない未送信のときだけ）は、生成をこの型の静的メソッドだけにして守る。
/// </summary>
public sealed record BillingLinkStatusView
{
    private BillingLinkStatusView(
        BillingLinkStatus status, bool previousAttemptNotDelivered, BillingRejectionCategory? rejectionCategory, bool sameDayVisitSubmittedElsewhere = false,
        IReadOnlyList<string>? differentItems = null)
    {
        Status = status;
        PreviousAttemptNotDelivered = previousAttemptNotDelivered;
        RejectionCategory = rejectionCategory;
        SameDayVisitSubmittedElsewhere = sameDayVisitSubmittedElsewhere;
        DifferentItems = differentItems;
    }

    /// <summary>相違のときだけ：違う項目（physician・department・visit_time）。相手の値そのものは持たない（billing-link-m3.md 6.3）。</summary>
    public IReadOnlyList<string>? DifferentItems { get; }

    public BillingLinkStatus Status { get; }

    public bool PreviousAttemptNotDelivered { get; }

    public BillingRejectionCategory? RejectionCategory { get; }

    /// <summary>照会が要る（不明と同じ値。画面が送り直しを出さないための印）。</summary>
    public bool NeedsInquiry => Status == BillingLinkStatus.Unknown;

    /// <summary>
    /// この受付に送信はないが、同じ患者・同じ日・同じ診療科の来院の登録を別の受付で送っている（docs/specs/billing-link.md 6.4。HZ-107）。
    /// 送り忘れた本当の未送信と、レセコンで直接扱う2つ目の受付を見分けるための印。相手の受付は示さない。
    /// </summary>
    public bool SameDayVisitSubmittedElsewhere { get; }

    /// <summary>受付の会計連携の形（既定は送信の形）。</summary>
    public BillingLinkMode Mode { get; private init; } = BillingLinkMode.Submission;

    /// <summary>この受付にレセコンの受付との結び付けがあるか（billing_link.visit_link。持ち主を問わない）。</summary>
    public bool Linked { get; private init; }

    /// <summary>不明のときだけ：結果の表の原因（例 encounter_already_linked。照会では片付かない不明を見分ける。billing-link-m3-ui.md 6.1）。</summary>
    public string? UnknownCause { get; private init; }

    /// <summary>警告つき受理のときだけ：相手の警告の符号（文言は持たない）。</summary>
    public string? WarningCode { get; private init; }

    /// <summary>一部だけ登録のときだけ：相手に残った部分（drugs・diseases）。</summary>
    public IReadOnlyList<string>? PartialRegistered { get; private init; }

    /// <summary>
    /// 中途データの送信の状態（billing-medical-data.md 6.3。来院の送信の状態とまとめない）。受付一覧と画面Bの口が返す。中途データの状態そのものでは null。
    /// </summary>
    public BillingLinkStatusView? MedicalData { get; private init; }

    /// <summary>中途データの「会計待ち」の印（marked・failed・not_tried。billing-medical-data.md 6.6）。中途データの状態でだけ使う。</summary>
    public string? AwaitingBillingMark { get; private init; }

    /// <summary>
    /// 送った後に変わった印（billing-link-m3.md 12.3。#431）：変わった部分（records・prescriptions・diseases）と、示すためだけの最後に変わった時刻。印がなければ null。
    /// 来院の送信の状態（受付の会計連携の状態）にだけ置く。
    /// </summary>
    public BillingChangedAfterSubmission? ChangedAfterSubmission { get; private init; }

    /// <summary>
    /// レセコンの側の受付の取消の示し（12.6）。"at_receipt_required"：取消の受付で、レセコンの側で受付の取消が要る（「レセコンで取り消した」の記録がまだない）。
    /// "cancelled_at_receipt"：ZERO が送ったレセコンの受付の取消は取消済み（cancelled）なのに、ZERO の受付が取消でなく残っている（12.6 の最後の形。#478 の臨床安全の必須1）。なければ null。
    /// </summary>
    public string? ReceiptVisitCancellation { get; private init; }

    /// <summary>
    /// ZERO が送ったレセコンの受付の取消（visit_cancellation）の送信の状態（cancelling・cancelled・rejected・still_present・not_delivered・unknown など。12.6）。
    /// 取消の送信がなければ null。画面を開き直した後も、照会・送り直しが要る取消を見つけられるようにする（#478 の臨床安全の必須1）。
    /// </summary>
    public string? VisitCancellation { get; private init; }

    /// <summary>中途データの状態でだけ：最大の世代の削除の状態（deleting・deleted・rejected・unknown・still_present・not_delivered。12.4）。削除がなければ null。</summary>
    public string? Deletion { get; private init; }

    /// <summary>
    /// 中途データの状態でだけ：削除（<see cref="Deletion"/>）が deleted のとき、新しい内容で送り直すものがあるか（docs/specs/prescriptions.md 15.8 の4）。それ以外は null。
    /// 受付一覧で「削除したまま送り直していない」受付を見つけるため、画面Bの口だけでなく一覧でも返す（billing-link-m3-ui.md 14.7。HZ-171）。
    /// </summary>
    public bool? ResendRequired { get; private init; }

    /// <summary>
    /// 「他端末使用中」の自動の送り直しの状態（docs/specs/billing-automation.md 9節）。最後の試行が「他端末使用中」のときだけ値を持つ。
    /// 来院・中途データのそれぞれの層に置く（送信ごとに決まる）。
    /// </summary>
    public BillingAutomaticResend? AutomaticResend { get; private init; }

    /// <summary>医師の確定と同時の送信の仕事の状態（9節）。受付ごとに1つなので来院（外側）の層にだけ置き、中途データの層では常に null。</summary>
    public BillingAutomaticSend? AutomaticSend { get; private init; }

    /// <summary>受付の最新の会計の結果の照会（14.9）。来院（外側）の層にだけ置き、中途データの層では常に null。照会がなければ null。</summary>
    public BillingSettlementSummary? Settlement { get; private init; }

    /// <summary>会計の結果の照会を足した写し。</summary>
    public BillingLinkStatusView WithSettlement(BillingSettlementSummary? settlement) => this with { Settlement = settlement };

    /// <summary>自動の送り直しの状態を足した写し。</summary>
    public BillingLinkStatusView WithAutomaticResend(BillingAutomaticResend? resend) => this with { AutomaticResend = resend };

    /// <summary>確定と同時の送信の状態を足した写し。</summary>
    public BillingLinkStatusView WithAutomaticSend(BillingAutomaticSend? send) => this with { AutomaticSend = send };

    /// <summary>印を足した写し。</summary>
    public BillingLinkStatusView WithChangedAfterSubmission(BillingChangedAfterSubmission? changed) => this with { ChangedAfterSubmission = changed };

    /// <summary>レセコンの側の受付の取消の示しを足した写し。</summary>
    public BillingLinkStatusView WithReceiptVisitCancellation(string? receiptVisitCancellation) => this with { ReceiptVisitCancellation = receiptVisitCancellation };

    /// <summary>レセコンの受付の取消の送信の状態を足した写し。</summary>
    public BillingLinkStatusView WithVisitCancellation(string? visitCancellation) => this with { VisitCancellation = visitCancellation };

    /// <summary>削除の状態と、削除の後に送り直すものがあるかを足した写し。</summary>
    public BillingLinkStatusView WithDeletion(string? deletion, bool? resendRequired) => this with { Deletion = deletion, ResendRequired = resendRequired };

    /// <summary>形と結び付けの有無を足した写し。</summary>
    public BillingLinkStatusView WithLink(BillingLinkMode mode, bool linked) => this with { Mode = mode, Linked = linked };

    /// <summary>中途データの状態を足した写し。</summary>
    public BillingLinkStatusView WithMedicalData(BillingLinkStatusView medicalData) => this with { MedicalData = medicalData };

    /// <summary>「会計待ち」の印を足した写し。</summary>
    public BillingLinkStatusView WithAwaitingBillingMark(string mark) => this with { AwaitingBillingMark = mark };

    /// <summary>警告つき受理（警告の符号つき）。</summary>
    public static BillingLinkStatusView AcceptedWithWarning(string warningCode)
    {
        ArgumentException.ThrowIfNullOrEmpty(warningCode);
        return new(BillingLinkStatus.AcceptedWithWarning, false, null) { WarningCode = warningCode };
    }

    /// <summary>一部だけ登録（残った部分を1つ以上持つ）。</summary>
    public static BillingLinkStatusView Partial(IReadOnlyList<string> registered)
    {
        ArgumentNullException.ThrowIfNull(registered);
        if (registered.Count == 0)
        {
            throw new ArgumentException("一部だけ登録には残った部分が1つ以上要ります。", nameof(registered));
        }

        return new(BillingLinkStatus.Partial, false, null) { PartialRegistered = [.. registered] };
    }

    public static BillingLinkStatusView NotSubmitted(bool previousAttemptNotDelivered) => new(BillingLinkStatus.NotSubmitted, previousAttemptNotDelivered, null);

    /// <summary>送信のない未送信で、同じ日・同じ診療科の来院の登録を別の受付で送っている（前回届かなかった印は付かない）。</summary>
    public static BillingLinkStatusView NotSubmittedSameDayVisitSubmittedElsewhere() => new(BillingLinkStatus.NotSubmitted, false, null, sameDayVisitSubmittedElsewhere: true);

    public static BillingLinkStatusView Sending() => new(BillingLinkStatus.Sending, false, null);

    public static BillingLinkStatusView Accepted() => new(BillingLinkStatus.Accepted, false, null);

    public static BillingLinkStatusView Rejected(BillingRejectionCategory category) => new(BillingLinkStatus.Rejected, false, category);

    public static BillingLinkStatusView Unknown(string? cause = null) => new(BillingLinkStatus.Unknown, false, null) { UnknownCause = cause };

    /// <summary>相違（違う項目を1つ以上持つ）。</summary>
    public static BillingLinkStatusView Conflict(IReadOnlyList<string> differentItems)
    {
        ArgumentNullException.ThrowIfNull(differentItems);
        if (differentItems.Count == 0)
        {
            throw new ArgumentException("相違には違う項目が1つ以上要ります。", nameof(differentItems));
        }

        return new(BillingLinkStatus.Conflict, false, null, differentItems: [.. differentItems]);
    }
}
