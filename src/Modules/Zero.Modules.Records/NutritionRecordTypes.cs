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
public sealed record NutritionRequestRecordSummary(
    bool HasLiveRecord, bool HasLiveFinalizedRecord, int OpenDraftCount, IReadOnlyList<NutritionRecordSummaryItem> Finalized,
    IReadOnlyList<NutritionLiveRecord> LiveRecords)
{
    public static readonly NutritionRequestRecordSummary None = new(false, false, 0, [], []);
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
        IReadOnlyCollection<NutritionRequestRef> requests, StaffId? viewer, CancellationToken cancellationToken);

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
