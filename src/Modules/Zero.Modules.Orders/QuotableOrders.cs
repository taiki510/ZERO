using System.Globalization;
using System.Text.Json.Serialization;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

// 文書（docs/specs/documents.md 4節、#550）が使う、病名・処方・検査の項目の公開の読みと、結び付けの取消の知らせに文書を添える口。
// 権限の確かめと閲覧の記録は呼ぶ側が行う。どれも作業の単位のトランザクションの中で呼ぶ。読める範囲は要求の医療機関だけ。

/// <summary>
/// 文書に写す、病名か処方の確定した版1つ。文は Orders が作る（量・修飾語の書き方を Documents に写さない。4節の「病名・処方の文」）。
/// <paramref name="TextSchema"/> は文の作り方の版（<see cref="QuotableOrderText.Schema"/>）、<paramref name="Date"/> は候補に出す日付（病名は開始日、処方は処方の日）。
/// </summary>
public sealed record QuotableOrder<TVersion>(TVersion VersionId, int VersionNumber, DateTimeOffset FinalizedAt, DateOnly Date, string Text, int TextSchema)
    where TVersion : struct
{
    /// <summary>ログに文を出さない（ID だけ）。</summary>
    public override string ToString() => VersionId.ToString() ?? string.Empty;
}

/// <summary>候補の1ページ（新しい順）。<paramref name="Truncated"/> は上限で切ったか（「ない」と読ませない）。</summary>
public sealed record QuotableOrderPage<TVersion>(IReadOnlyList<QuotableOrder<TVersion>> Orders, bool Truncated)
    where TVersion : struct;

/// <summary>写した病名・処方の版の今の状態。</summary>
public enum QuotedOrderStatus
{
    Current,

    /// <summary>後の版がある。</summary>
    Superseded,

    /// <summary>病名・処方が取消された。</summary>
    Cancelled,
}

/// <summary>
/// 写した病名・処方の版の今の状態と、その版そのもの。<paramref name="CurrentVersionId"/>・<paramref name="CurrentVersionNumber"/> は後の版があるときだけ。
/// <paramref name="CorrectedSince"/> は、写した版より後に誤りの直し（訂正）があったか（病名の転帰などの更新では真にならない。6.10）。
/// </summary>
public sealed record QuotedOrderState<TVersion>(
    QuotedOrderStatus Status, TVersion? CurrentVersionId, int? CurrentVersionNumber, bool CorrectedSince, QuotableOrder<TVersion> Order)
    where TVersion : struct;

/// <summary>病名・処方の公開の読み（documents.md 4節、ADR-0063）。</summary>
public interface IQuotableOrders
{
    /// <summary>その患者の、確定していて取消していない病名の今の版（転帰済みを含む。開始日の新しい順）。</summary>
    Task<IReadOnlyList<QuotableOrder<DiseaseVersionId>>> ListCurrentDiseasesAsync(PatientId patient, CancellationToken cancellationToken);

    /// <summary>その患者の、確定していて取消していない処方の今の版（処方の日の新しい順）。</summary>
    Task<QuotableOrderPage<PrescriptionVersionId>> ListCurrentPrescriptionsAsync(PatientId patient, DateOnly? before, int limit, CancellationToken cancellationToken);

    /// <summary>病名の版の状態。その患者の版でない ID（見つからない・別の患者・別の医療機関）は結果に入らない（どれかを分けない）。</summary>
    Task<IReadOnlyDictionary<DiseaseVersionId, QuotedOrderState<DiseaseVersionId>>> GetDiseaseStatesAsync(
        PatientId patient, IReadOnlyCollection<DiseaseVersionId> versions, CancellationToken cancellationToken);

    /// <summary>処方の版の状態。結果に入らない ID の扱いは <see cref="GetDiseaseStatesAsync"/> と同じ。</summary>
    Task<IReadOnlyDictionary<PrescriptionVersionId, QuotedOrderState<PrescriptionVersionId>>> GetPrescriptionStatesAsync(
        PatientId patient, IReadOnlyCollection<PrescriptionVersionId> versions, CancellationToken cancellationToken);
}

/// <summary>
/// 病名・処方の文（documents.md 4節、HZ-598）。必ず入れるもの：病名は表示名（修飾語つき）・疑い・開始日・転帰と転帰日、処方は処方の日と、行ごとの薬の名前・
/// 量の名前と基準をつけた量・用法・日数か回数・補足。材料は確定した版の行と、その版が指すマスタの版だけ（後から変えられる値を材料にしない）。
/// </summary>
public static class QuotableOrderText
{
    /// <summary>文の作り方の版。文の形（区切りや言葉を含む）を変えたら1つ上げる（前の版で作った文を、今の作り方で作り直した文と比べないため）。</summary>
    public const int Schema = 1;

    internal static string Disease(string displayName, DiseaseContentRow content)
    {
        var name = displayName + (content.Suspected ? "の疑い" : string.Empty);
        var outcome = DiseaseCodes.Outcome(content.Outcome) switch
        {
            DiseaseOutcome.None => null,
            DiseaseOutcome.Cured => "治癒",
            DiseaseOutcome.Died => "死亡",
            DiseaseOutcome.Discontinued => "中止",
            DiseaseOutcome.Transferred => "転医",
            _ => throw new InvalidOperationException("知らない転帰です。"),
        };
        return $"{name}　開始日：{Day(content.StartedOn)}"
            + (outcome is null ? string.Empty : $"　転帰：{outcome}{(content.OutcomeOn is { } on ? $"（{Day(on)}）" : string.Empty)}");
    }

    internal static string Prescription(DateOnly prescribedOn, IReadOnlyList<SlipLineInput> lines) =>
        string.Join('\n', lines.OrderBy(l => l.LineNo).Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.LineNo}) {PrescriptionSlipComposer.DocumentLineOf(l)}"))
            .Prepend($"処方日：{Day(prescribedOn)}"));

    private static string Day(DateOnly date) => string.Create(CultureInfo.InvariantCulture, $"{date.Year}年{date.Month}月{date.Day}日");
}

internal sealed class QuotableOrders(
    DiseaseStore diseases, PrescriptionStore prescriptions, IEncounterDirectory encounters, IUnitOfWork unitOfWork) : IQuotableOrders
{
    public async Task<IReadOnlyList<QuotableOrder<DiseaseVersionId>>> ListCurrentDiseasesAsync(PatientId patient, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var versions = await diseases.CurrentVersionsOfPatientAsync(patient.Value, cancellationToken);
        var orders = await DiseaseOrdersAsync(versions, cancellationToken);
        return versions.Select(v => orders[v.Id]).OrderByDescending(o => o.Date).ThenBy(o => o.VersionId.Value).ToList();
    }

    public async Task<QuotableOrderPage<PrescriptionVersionId>> ListCurrentPrescriptionsAsync(
        PatientId patient, DateOnly? before, int limit, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        // 処方の日は受付の診療日なので、確定の時刻では並べず・切らない（文を作る前に、日付だけで並べて切る）。
        var versions = await prescriptions.VersionsOfPatientAsync(patient.Value, includeCancelled: false, cancellationToken);
        var days = await PrescribedOnAsync(patient, cancellationToken);
        var ordered = versions.Where(v => before is null || days[v.PrescriptionId] < before)
            .OrderByDescending(v => days[v.PrescriptionId]).ThenByDescending(v => v.FinalizedAt).ThenBy(v => v.Id).ToList();
        var shown = ordered.Take(limit).ToList();
        var orders = await PrescriptionOrdersAsync(shown, days, cancellationToken);
        return new QuotableOrderPage<PrescriptionVersionId>(shown.Select(v => orders[v.Id]).ToList(), ordered.Count > limit);
    }

    public async Task<IReadOnlyDictionary<DiseaseVersionId, QuotedOrderState<DiseaseVersionId>>> GetDiseaseStatesAsync(
        PatientId patient, IReadOnlyCollection<DiseaseVersionId> versions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        await unitOfWork.BeginAsync(cancellationToken);
        var wanted = versions.Count == 0
            ? []
            : (await diseases.VersionsAsync(versions.Select(v => v.Value).ToList(), cancellationToken)).Where(v => v.PatientId == patient.Value).ToList();
        if (wanted.Count == 0)
        {
            return new Dictionary<DiseaseVersionId, QuotedOrderState<DiseaseVersionId>>();
        }

        var orders = await DiseaseOrdersAsync(wanted, cancellationToken);
        var siblings = (await diseases.VersionsOfDiseasesAsync(wanted.Select(v => v.DiseaseId).ToList(), cancellationToken)).ToLookup(v => v.DiseaseId);
        var cancelled = (await diseases.CancellationsOfPatientAsync(patient.Value, cancellationToken)).Select(c => c.DiseaseId).ToHashSet();
        return wanted.ToDictionary(v => new DiseaseVersionId(v.Id), v =>
        {
            var latest = siblings[v.DiseaseId].MaxBy(x => x.VersionNumber)!;
            return State(cancelled.Contains(v.DiseaseId), v.Id == latest.Id, new DiseaseVersionId(latest.Id), latest.VersionNumber,
                siblings[v.DiseaseId].Any(x => x.VersionNumber > v.VersionNumber && DiseaseCodes.ChangeKind(x.ChangeKind) == DiseaseChangeKind.Corrected), orders[v.Id]);
        });
    }

    public async Task<IReadOnlyDictionary<PrescriptionVersionId, QuotedOrderState<PrescriptionVersionId>>> GetPrescriptionStatesAsync(
        PatientId patient, IReadOnlyCollection<PrescriptionVersionId> versions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        await unitOfWork.BeginAsync(cancellationToken);
        var wanted = versions.Count == 0
            ? []
            : (await prescriptions.VersionsAsync(versions.Select(v => v.Value).ToList(), cancellationToken)).Where(v => v.PatientId == patient.Value).ToList();
        if (wanted.Count == 0)
        {
            return new Dictionary<PrescriptionVersionId, QuotedOrderState<PrescriptionVersionId>>();
        }

        var ids = wanted.Select(v => v.PrescriptionId).Distinct().ToList();
        var orders = await PrescriptionOrdersAsync(wanted, await PrescribedOnAsync(patient, cancellationToken), cancellationToken);
        var latest = (await prescriptions.LatestVersionsOfPrescriptionsAsync(ids, cancellationToken)).ToDictionary(v => v.PrescriptionId);
        var cancelled = (await prescriptions.CancellationsAsync(ids, cancellationToken)).Select(c => c.PrescriptionId).ToHashSet();

        // 処方の後の版は、訂正でしかできない。
        return wanted.ToDictionary(v => new PrescriptionVersionId(v.Id), v => State(cancelled.Contains(v.PrescriptionId), latest[v.PrescriptionId].Id == v.Id,
            new PrescriptionVersionId(latest[v.PrescriptionId].Id), latest[v.PrescriptionId].VersionNumber, latest[v.PrescriptionId].Id != v.Id, orders[v.Id]));
    }

    private static QuotedOrderState<TVersion> State<TVersion>(bool cancelled, bool isLatest, TVersion latest, int latestNumber, bool corrected, QuotableOrder<TVersion> order)
        where TVersion : struct =>
        cancelled ? new(QuotedOrderStatus.Cancelled, null, null, corrected, order)
        : isLatest ? new(QuotedOrderStatus.Current, null, null, false, order)
        : new(QuotedOrderStatus.Superseded, latest, latestNumber, corrected, order);

    private async Task<Dictionary<Guid, QuotableOrder<DiseaseVersionId>>> DiseaseOrdersAsync(List<DiseaseVersionRow> versions, CancellationToken ct)
    {
        if (versions.Count == 0)
        {
            return [];
        }

        var contents = await diseases.ContentsAsync(versions.Select(v => v.ContentId).Distinct().ToList(), ct);
        var masters = await diseases.MasterNamesAsync(contents.Values, ct);
        return versions.ToDictionary(v => v.Id, v => new QuotableOrder<DiseaseVersionId>(new DiseaseVersionId(v.Id), v.VersionNumber, v.FinalizedAt,
            contents[v.ContentId].StartedOn, QuotableOrderText.Disease(masters.DisplayName(contents[v.ContentId]), contents[v.ContentId]), QuotableOrderText.Schema));
    }

    private async Task<Dictionary<Guid, QuotableOrder<PrescriptionVersionId>>> PrescriptionOrdersAsync(
        List<VersionRow> versions, Dictionary<Guid, DateOnly> days, CancellationToken ct)
    {
        if (versions.Count == 0)
        {
            return [];
        }

        var contents = await PrescriptionSlipReader.ContentsOfAsync(prescriptions, versions, ct);
        return versions.ToDictionary(v => v.Id, v => new QuotableOrder<PrescriptionVersionId>(new PrescriptionVersionId(v.Id), v.VersionNumber, v.FinalizedAt,
            days[v.PrescriptionId], QuotableOrderText.Prescription(days[v.PrescriptionId], contents[v.Id].Lines), QuotableOrderText.Schema));
    }

    /// <summary>処方の日（受付の診療日）。</summary>
    private async Task<Dictionary<Guid, DateOnly>> PrescribedOnAsync(PatientId patient, CancellationToken ct)
    {
        var rows = await prescriptions.PrescriptionsOfPatientAsync(patient.Value, ct);
        var days = (await encounters.GetManyAsync(rows.Select(r => new EncounterId(r.EncounterId)).ToHashSet(), ct)).ToDictionary(e => e.EncounterId, e => e.ServiceDate);
        return rows.ToDictionary(r => r.Id, r => days[new EncounterId(r.EncounterId)]);
    }
}

/// <summary>検査会社の項目1つ（符号ごと）。名前と単位は、届いたことのあるものの全部。患者の情報を持たない。</summary>
public sealed record LabItemFacts(string ItemCode, IReadOnlyList<string> Names, IReadOnlyList<string> Units);

/// <summary>検査会社と、その会社から届いたことのある項目。</summary>
public sealed record LabSourceItems(LabSourceRef SourceId, string SourceName, bool Active, IReadOnlyList<LabItemFacts> Items);

/// <summary>様式の欄の対応を作るための、検査会社ごとの項目の一覧（documents.md 4節・5.2）。値と患者の情報を返さない。</summary>
public interface ILabItemCatalog
{
    /// <summary>いまの医療機関の検査会社のすべて（結果がまだ届いていない会社は、項目が空）。</summary>
    Task<IReadOnlyList<LabSourceItems>> ListAsync(CancellationToken cancellationToken);
}

internal sealed class LabItemCatalog(LabResultStore store, IUnitOfWork unitOfWork) : ILabItemCatalog
{
    public async Task<IReadOnlyList<LabSourceItems>> ListAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var sources = await store.SourcesAsync(cancellationToken);
        var seen = (await store.ItemsSeenAsync(cancellationToken)).ToLookup(i => i.SourceId);
        return sources.Select(s => new LabSourceItems(new LabSourceRef(s.Id), s.Name, s.Active, seen[s.Id].GroupBy(i => i.ItemCode, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new LabItemFacts(g.Key, g.Select(i => i.ItemName).Distinct(StringComparer.Ordinal).ToList(), g.Select(i => i.Unit).Distinct(StringComparer.Ordinal).ToList()))
            .ToList())).ToList();
    }
}

/// <summary>文書の参照（<c>documents.document</c> の行の ID。Orders は Documents を参照できないため、ここに置く）。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<DocumentRef>))]
public readonly record struct DocumentRef : IGuidIdentifier<DocumentRef>
{
    public DocumentRef(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(DocumentRef));

    public Guid Value { get; }

    public static DocumentRef From(Guid value) => new(value);

    public static bool TryParse(string? text, out DocumentRef result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// 検査結果の結び付けの値を差し込んでいる、文書の確定した版か書きかけの下書き1つ（documents.md 6.7）。値と文書の中身は持たない。
/// 下書き（<paramref name="Draft"/>）では、<paramref name="FinalizedBy"/> は null、<paramref name="IsCurrent"/>・<paramref name="Cancelled"/> は偽。
/// </summary>
public sealed record LabResultDocumentUse(
    LabResultLinkRef LinkId, DocumentRef DocumentId, string Kind, int VersionNumber, StaffId? FinalizedBy, bool IsCurrent, bool Cancelled, bool Draft)
{
    /// <summary>渡すための印刷をした行があるか。写しは <see cref="Copies"/> に分ける（1つにまとめると、紹介先・開示先へ出た紙を見落とす。documents.md 6.7）。</summary>
    public bool HandoutPrinted { get; init; }

    /// <summary>最後に交付した日（日本の日付）。交付の記録がなければ null。</summary>
    public DateOnly? LastHandedOverOn { get; init; }

    /// <summary>写しの印刷。目的ごとに1つ。</summary>
    public IReadOnlyList<LabResultDocumentCopy> Copies { get; init; } = [];
}

/// <summary>写しを刷った目的（OutputPurpose の符号）と、その目的で最後に刷った日（日本の日付）。</summary>
public sealed record LabResultDocumentCopy(string Purpose, DateOnly LastPrintedOn);

/// <summary>
/// 取消の知らせに出る結び付け1つ（文書を探す材料）。報告と患者で探すのは、同じ患者へ結び付け直した値を、差し込んだときの結び付けの ID だけでは見つけられないため。
/// </summary>
/// <param name="UnlinkedAt">取り消した日時。null は、取り消していない（同じ検体かもしれないのに同じ患者に残っている報告。その報告の値の文書を、時刻で絞らず全部）。</param>
public sealed record NoticedLabLink(LabResultLinkRef LinkId, LabReportRef ReportId, PatientId PatientId, DateTimeOffset? UnlinkedAt);

/// <summary>
/// 結び付けの取消の知らせ（確認メモ 6.7 の unlinkNotices）に文書を添えるための口（documents.md 4・6.7）。Orders が定め、Documents が実装する
/// （Orders は Documents を参照できないため）。登録がなければ起動を止める（知らせが黙って空にならないように）。
/// </summary>
public interface ILabResultDocumentUses
{
    /// <summary>
    /// 結び付けの値に頼っていた文書の版（古い版・取消した文書を含む）と、生きている下書き（外した差し込みと破棄した下書きは除く）。
    /// その患者の文書に、その報告の値が、取消より前に入っていたもの。前の結び付けのときに差し込み、結び付け直しで「今の値」に戻っていた文書も含む。
    /// 残っている報告の下書きも返す：その報告の結び付けは生きているので、下書きの差し込みは「今の値」のままで、書き手に印が出ない。
    /// </summary>
    Task<IReadOnlyList<LabResultDocumentUse>> ListAsync(IReadOnlyCollection<NoticedLabLink> links, CancellationToken cancellationToken);
}

/// <summary>検査結果の値の版の事実（文書の差し込みの取り込みの照らし。documents.md 11節の X2）。</summary>
public sealed record PortableLabValueFacts(
    LabResultRef ResultId, LabReportRef ReportId, int VersionNumber, LabSourceRef SourceId, string ItemCode, string ItemName, string ValueText, string Unit, DateOnly CollectedOn,
    IReadOnlySet<LabResultLinkRef> LinksOfPatient)
{
    public override string ToString() => ResultId.ToString();
}

/// <summary>
/// 取り込みの中で、文書の行が指す検査結果を確かめる口（documents.md 11節）。Orders の取り込みの後に呼ぶ。訂正で置き換わった版・取り消した結び付けも引ける。
/// </summary>
public interface IPortableLabValueCheck
{
    /// <summary>その患者に結び付いた（取り消したものを含む）報告の値の事実。ほかの ID は結果に入らない（どれかを分けない）。</summary>
    Task<IReadOnlyDictionary<LabResultRef, PortableLabValueFacts>> GetAsync(PatientId patient, IReadOnlyCollection<LabResultRef> ids, CancellationToken cancellationToken);

    /// <summary>取り込めなかった訂正が指す報告（渡した ID のうち、いまの医療機関にあるものだけ）。</summary>
    Task<ILookup<LabRejectionRef, LabReportRef>> GetRejectedReportsAsync(IReadOnlyCollection<LabRejectionRef> ids, CancellationToken cancellationToken);
}

internal sealed class PortableLabValueCheck(LabResultStore store, IUnitOfWork unitOfWork) : IPortableLabValueCheck
{
    public async Task<IReadOnlyDictionary<LabResultRef, PortableLabValueFacts>> GetAsync(
        PatientId patient, IReadOnlyCollection<LabResultRef> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = ids.Count == 0 ? [] : await store.LabValueFactsAsync(patient.Value, ids.Select(i => i.Value).Distinct().ToArray(), cancellationToken);
        return rows.ToDictionary(r => new LabResultRef(r.ResultId), r => new PortableLabValueFacts(
            new LabResultRef(r.ResultId), new LabReportRef(r.ReportId), r.VersionNumber, new LabSourceRef(r.SourceId), r.ItemCode, r.ItemName, r.ValueText, r.Unit, r.CollectedOn,
            r.LinkIds.Select(l => new LabResultLinkRef(l)).ToHashSet()));
    }

    public async Task<ILookup<LabRejectionRef, LabReportRef>> GetRejectedReportsAsync(IReadOnlyCollection<LabRejectionRef> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = ids.Count == 0 ? [] : await store.RejectionsOfReportsAsync(ids.Select(i => i.Value).Distinct().ToArray(), cancellationToken);
        return rows.ToLookup(r => new LabRejectionRef(r.Rejection), r => new LabReportRef(r.Report));
    }
}
