using System.Globalization;
using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// Records の側の栄養指導の依頼の識別子（#538、docs/specs/nutrition-records.md 4.2、ADR-0052 の「口の識別子は Records の側の専用の型」）。
/// Orders は自分の依頼の ID と口の境界で相互に変える。素の Guid で受け渡さない。空の GUID は拒む。
/// </summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<NutritionRequestRef>))]
public readonly record struct NutritionRequestRef : IGuidIdentifier<NutritionRequestRef>
{
    public NutritionRequestRef(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(NutritionRequestRef));

    public Guid Value { get; }

    public static NutritionRequestRef From(Guid value) => new(value);

    public static bool TryParse(string? text, out NutritionRequestRef result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// 記録を結び付けるときに照らす、依頼の事実（中身（目的など）は持たない。nutrition-records.md 4.2・3.2）。
/// </summary>
/// <param name="Patient">依頼の患者。</param>
/// <param name="Encounter">依頼を出した受付。</param>
/// <param name="ServiceDate">依頼の受付の診療日。</param>
/// <param name="RequestedBy">依頼した医師（依頼の作成者。依頼の行で変わらない）。</param>
/// <param name="HasCurrentVersion">確定した版があるか（下書きだけの依頼は偽。取消した依頼でも確定していれば真で、取消は <paramref name="Cancelled"/> で見分ける）。</param>
/// <param name="Cancelled">取消の行があるか。</param>
/// <param name="AcceptedAt">受け付けの時刻（受け付けのトランザクションの DB の <c>now()</c>）。受け付けていなければ null。作成は、これが自分のトランザクションの
/// 始まりより後ならやり直す（nutrition-records.md 6.1 の手順5。取り込みの「記録の作成の時点で受け付けてある」を、同時の操作でも保つため）。</param>
public sealed record NutritionRequestLinkInfo(
    PatientId Patient, EncounterId Encounter, DateOnly ServiceDate, StaffId RequestedBy, bool HasCurrentVersion, bool Cancelled, DateTimeOffset? AcceptedAt)
{
    /// <summary>受け付けの行があるか。</summary>
    public bool Accepted => AcceptedAt is not null;
}

/// <summary>
/// 栄養指導の依頼を読む口（nutrition-records.md 4.2、ADR-0053 の決定2）。Records が定め、Orders が実装する（Records は Orders を参照できないため）。
/// 見えなければ（存在しない・別の医療機関）null。作業の単位のトランザクションの中で呼ぶ。ロックは呼ぶ側が先に取る（依頼の受付の行。6.1）。
/// 登録がなければ起動を止める（なければ照合なしに結び付けてしまうため）。
/// </summary>
public interface INutritionRequestLinks
{
    Task<NutritionRequestLinkInfo?> GetAsync(NutritionRequestRef request, CancellationToken cancellationToken);

    /// <summary>
    /// 依頼ごとの、取消の有無によらない最新の確定版の確定の日時（7.7、#1126）。表示のためだけに使う（同じ医師の依頼が2つある患者で、記録の依頼を見分ける）。
    /// 見えない依頼は結果に入れない（呼ぶ側は null と返し、例外にしない。日時1つのために患者の過去の記録の全体を読めなくしない）。
    /// </summary>
    Task<IReadOnlyDictionary<NutritionRequestRef, DateTimeOffset>> GetFinalizedAtAsync(IReadOnlyCollection<NutritionRequestRef> requests, CancellationToken cancellationToken);
}

/// <summary>
/// 栄養指導の画面のために返す受付の形（nutrition-records.md 7.7 の <c>encounter</c>、#1126）。Records と Orders のどの応答でも同じ形にするため、ここの1か所で作る。
/// 来院の種類・来院の理由・予約・保険・会計連携の状態は入れない（管理栄養士は受付の一覧の権限を持たない。8節）。
/// </summary>
public static class NutritionEncounterView
{
    /// <param name="encounter">受付の要約。</param>
    /// <param name="attendingPhysician">担当医の <c>staffId</c>・<c>displayName</c>（呼ぶ側の職員の表示の形）。</param>
    public static object Of(EncounterSummary encounter, object attendingPhysician)
    {
        ArgumentNullException.ThrowIfNull(encounter);
        return new
        {
            encounterId = encounter.EncounterId.Value,
            serviceDate = encounter.ServiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            acceptedAt = encounter.AcceptedAt,
            departmentName = encounter.DepartmentName,
            attendingPhysician,
            status = EncounterStatusCodeNames.Of(encounter.Status),
        };
    }
}

/// <summary>依頼した医師ごとの、栄養指導の記録の読みの状態（nutrition-records.md 3.5・5.4。列に持たず、読むときに決める）。</summary>
public enum NutritionRecordReadState
{
    /// <summary>確定した版があり、どの版も読んでいない。</summary>
    Unread,

    /// <summary>前の版を読んでいて、今の版（訂正）を読んでいない。</summary>
    UnreadCorrected,

    /// <summary>今の版を読んだ。</summary>
    Read,

    /// <summary>どれかの版を読んだ後に取消され、取消の知らせを確かめていない。</summary>
    VoidedUnacknowledged,

    /// <summary>読む前に取消された（知らせを出さない）か、取消の知らせを確かめた。</summary>
    Voided,
}

/// <summary>読みの状態の符号（API の値。nutrition-records.md 3.5）。</summary>
public static class NutritionRecordReadStateCodes
{
    public static string Of(NutritionRecordReadState state) => state switch
    {
        NutritionRecordReadState.Unread => "unread",
        NutritionRecordReadState.UnreadCorrected => "unread_corrected",
        NutritionRecordReadState.Read => "read",
        NutritionRecordReadState.VoidedUnacknowledged => "voided_unacknowledged",
        NutritionRecordReadState.Voided => "voided",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };
}

/// <summary>依頼に結び付いた確定した栄養指導の記録の要約（中身（4欄）は持たない）。</summary>
/// <param name="ReadStateForViewer">読む職員が依頼した医師のときだけ値。ほかは null。</param>
public sealed record NutritionRecordSummaryItem(
    RecordId RecordId, int VersionNumber, StaffId Author, DateTimeOffset FinalizedAt, DateTimeOffset ClinicalAt, bool Voided, NutritionRecordReadState? ReadStateForViewer);

/// <summary>依頼ごとの、結び付いた栄養指導の記録の要約（nutrition-records.md 4.2）。</summary>
/// <param name="HasLiveRecord">生きている記録（破棄していない確定前の下書きがあるか、確定した版があり取消していない記録）があるか。</param>
/// <param name="HasLiveFinalizedRecord">確定した版があり取消していない記録があるか。</param>
/// <param name="OpenDraftCount">確定も破棄もしていない下書き（記録中）の数（訂正の下書きを含む）。</param>
/// <param name="Finalized">確定した版のある記録（取消していないもの）。確定の古い順。</param>
/// <param name="LiveRecords">生きている記録の書き手と状態（依頼の取消の 409 に使う。draft・finalized）。</param>
/// <param name="Voided">確定した後に取消した記録（取消の新しい順）。<paramref name="Finalized"/> には入れない（7.5、#1126 の A7）。</param>
/// <param name="MyDrafts">自分の下書きを分ける職員（<see cref="NutritionSummaryViewer.DraftsOf"/>）が書き手の下書き。最後に保存した日時の古い順。</param>
/// <param name="OtherDraftAuthors">ほかの職員の下書きの書き手。同じ人は1つ、職員の ID の順（書いた順・件数を返さない。REQ-302 の4）。</param>
public sealed record NutritionRequestRecordSummary(
    bool HasLiveRecord, bool HasLiveFinalizedRecord, int OpenDraftCount, IReadOnlyList<NutritionRecordSummaryItem> Finalized,
    IReadOnlyList<NutritionLiveRecord> LiveRecords, IReadOnlyList<NutritionVoidedRecordItem> Voided, IReadOnlyList<NutritionMyDraftItem> MyDrafts,
    IReadOnlyList<StaffId> OtherDraftAuthors)
{
    public static readonly NutritionRequestRecordSummary None = new(false, false, 0, [], [], [], [], []);
}

/// <summary>依頼に結び付いた、確定した後に取消した記録（中身（4欄）・取消の理由・取消した人は持たない。7.5）。</summary>
/// <param name="VersionNumber">取消したときの版。</param>
/// <param name="ReadStateForViewer">読む職員が依頼した医師のときだけ値。ほかは null。</param>
public sealed record NutritionVoidedRecordItem(RecordId RecordId, int VersionNumber, StaffId Author, DateTimeOffset VoidedAt, NutritionRecordReadState? ReadStateForViewer);

/// <summary>依頼に結び付いた、自分の下書き（中身は持たない。7.7）。</summary>
public sealed record NutritionMyDraftItem(RecordId RecordId, EncounterId EncounterId, int VersionNumber);

/// <summary>患者の、ある職員が書き手の確定していない栄養指導の下書き（中身は持たない。7.6 の <c>myOpenDrafts</c>）。</summary>
/// <param name="DraftStartedAt">版1の下書きを書き始めた日時（記録の作成の時刻）。訂正の下書きでは DB にないので null。</param>
public sealed record NutritionOpenDraft(
    RecordId RecordId, PatientId PatientId, EncounterId EncounterId, int VersionNumber, DateTimeOffset? DraftStartedAt, DateTimeOffset LastDraftedAt,
    NutritionRequestRef? Request, StaffId? RequestedBy);

/// <summary>
/// 要約を読む職員の2つの役（7.7、#1126）。引数の順の取り違えを防ぐため、StaffId? を2つ並べず、名前で入れる型にする。
/// </summary>
public sealed record NutritionSummaryViewer
{
    public static readonly NutritionSummaryViewer None = new();

    /// <summary>既読の状態を返す職員（依頼した医師のときだけ値が入る）。</summary>
    public StaffId? ReadStatesOf { get; init; }

    /// <summary>
    /// 自分の下書きを分ける職員。null なら、全員の下書きを <see cref="NutritionRequestRecordSummary.OtherDraftAuthors"/> の側に入れる
    /// （渡し忘れても、同僚の下書きの記録 ID・受付が応答に出ない向きにする）。
    /// </summary>
    public StaffId? DraftsOf { get; init; }
}

/// <summary>生きている記録の書き手と状態（中身は持たない）。</summary>
/// <param name="State">"draft"（確定した版がない）か "finalized"。</param>
public sealed record NutritionLiveRecord(RecordId RecordId, StaffId Author, string State);

/// <summary>
/// 栄養指導の記録の公開の読み（nutrition-records.md 4.2）。Orders（と後の BillingLink）が使う。中身（4欄）は返さない。作業の単位のトランザクションの中で呼ぶ。
/// </summary>
public interface INutritionRecordFacts
{
    /// <summary>依頼ごとの要約。結び付いた記録のない依頼は <see cref="NutritionRequestRecordSummary.None"/>。</summary>
    Task<IReadOnlyDictionary<NutritionRequestRef, NutritionRequestRecordSummary>> GetByRequestsAsync(
        IReadOnlyCollection<NutritionRequestRef> requests, NutritionSummaryViewer viewer, CancellationToken cancellationToken);

    /// <summary>
    /// 患者の、<paramref name="author"/> が書き手の、確定も破棄もしていない栄養指導の下書きすべて（受付の日・依頼の有無・版によらない。上限なし）。
    /// 最後に保存した日時の古い順。患者・書き手・種類の3つを SQL の条件に入れる（7.7、HZ-010）。
    /// </summary>
    Task<IReadOnlyList<NutritionOpenDraft>> ListOpenDraftsOfPatientAsync(PatientId patient, StaffId author, CancellationToken cancellationToken);

    /// <summary>その日（Asia/Tokyo）に確定した版のある、生きている（取消していない）記録の依頼（6.8 の (e)）。</summary>
    Task<IReadOnlyCollection<NutritionRequestRef>> ListRequestsFinalizedOnAsync(DateOnly serviceDate, CancellationToken cancellationToken);

    /// <summary>
    /// 受付の栄養指導の記録のうち、会計連携へ送るもの（billing-medical-data.md 12.5、#543）：確定した版があり取消していない記録の今の版と、確定も破棄もしていない下書き
    /// （版1・訂正の下書き）の数と書き手。種類が栄養指導の記録だけを数える（医師の記録は数えない。nutrition-records.md 4.3、HZ-519）。中身（4欄）は返さない。
    /// </summary>
    Task<EncounterNutritionRecordsForBilling> ListForBillingAsync(EncounterId encounter, CancellationToken cancellationToken);

    /// <summary>
    /// 受付ごとの栄養指導の記録の版の集まり（12.5・12.7。受付一覧の印）。生きている確定した記録の今の版、取消した記録、最後の確定・取消の時刻（示すためだけ）。
    /// 頼んだ受付はすべて（記録がなくても）返す。
    /// </summary>
    Task<IReadOnlyDictionary<EncounterId, EncounterNutritionRecordFacts>> GetEncounterFactsManyAsync(
        IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken);
}

/// <summary>栄養指導の形（records.record_version.guidance_form。nutrition-records.md 5.3）。値を足すときは会計連携の明細の CHECK も同じ PR で広げる。</summary>
public enum GuidanceForm
{
    Individual,
    Group,
}

/// <summary>栄養指導の形の DB・API の値。</summary>
public static class GuidanceFormCodes
{
    public static string Of(GuidanceForm form) => form switch
    {
        GuidanceForm.Individual => "individual",
        GuidanceForm.Group => "group",
        _ => throw new ArgumentOutOfRangeException(nameof(form)),
    };

    public static bool TryParse(string? code, out GuidanceForm form)
    {
        form = code switch
        {
            "individual" => GuidanceForm.Individual,
            "group" => GuidanceForm.Group,
            _ => (GuidanceForm)(-1),
        };
        return Enum.IsDefined(form);
    }
}

/// <summary>
/// 確定して取消していない栄養指導の記録の今の版の、実施の事実（12.5）。中身（4欄）は持たない。<paramref name="Author"/> は記録の書き手（確定した管理栄養士）。
/// </summary>
public sealed record FinalizedNutritionRecordForBilling(
    RecordId RecordId, RecordVersionId RecordVersionId, int VersionNumber, PatientId PatientId, EncounterId EncounterId, DateTimeOffset ClinicalAt, int GuidanceMinutes,
    GuidanceForm Form, NutritionRequestRef? Request, StaffId Author);

/// <summary>受付の栄養指導の記録（会計連携の読み。12.5）。<paramref name="OpenDraftAuthors"/> は下書きの書き手（重なりなし）。</summary>
public sealed record EncounterNutritionRecordsForBilling(
    IReadOnlyList<FinalizedNutritionRecordForBilling> Finalized, int OpenDraftCount, IReadOnlyList<StaffId> OpenDraftAuthors);

/// <summary>受付ごとの栄養指導の記録の版の集まり（12.5・12.7）。</summary>
public sealed record EncounterNutritionRecordFacts(IReadOnlySet<RecordVersionId> CurrentVersions, IReadOnlySet<RecordId> VoidedRecords, DateTimeOffset? LastChangedAt)
{
    public static readonly EncounterNutritionRecordFacts None = new(new HashSet<RecordVersionId>(), new HashSet<RecordId>(), null);
}
