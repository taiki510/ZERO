using System.Data.Common;
using NpgsqlTypes;

namespace Zero.Modules.Orders;

// 取り消しても前の患者に残る、同じ検体かもしれない報告（docs/specs/lab-results-import.md 6.4.1、#1145）の読み。どれも読むときに求め、表に残さない。
// SQL は患者で候補を絞るだけにし、当たるかは LabResultMatching.SameSpecimen だけで決める（取消の側と読む側で、出る組が食い違わないように）。

/// <summary>患者の、生きている結び付け（取り消しても残る報告の候補）と、@me の関わり。値・項目の名前・ファイルに書かれた氏名は持たない。</summary>
internal sealed record PatientLiveLinkRow(LabResultMatching.LinkFacts Link, string SourceName, string AccessionNo, string Method, DateTimeOffset LinkedAt,
    Guid LinkedBy, string ReviewState, bool ReviewedByMe, bool InstructedByMe)
{
    public short LinkNo => Link.LinkNo;
}

/// <summary>職員が関わった結び付けと、関わり方（両方のこともある）。</summary>
internal sealed record MyLinkRow(LabResultMatching.LinkFacts Link, bool ReviewedOrInstructed, bool Printed);

/// <summary>取り消した（取り消すとした）結び付けの後に、同じ患者に残る報告と、何が同じか。</summary>
internal sealed record RemainingReport(PatientLiveLinkRow Row, LabResultMatching.SameSpecimenGrounds Same);

internal sealed partial class LabResultStore
{
    /// <summary>
    /// 照合の規則の材料を、<paramref name="o"/> 列目から読む。列の順は、結び付けの ID・報告・番号・患者・結び付けの指示・採取日・ファイルの指示の識別子の文字・それを番号として引いた指示（8列）。
    /// </summary>
    private static LabResultMatching.LinkFacts MapLinkFacts(DbDataReader r, int o) =>
        new(r.GetGuid(o), r.GetGuid(o + 1), r.GetInt16(o + 2), r.GetGuid(o + 3), Opt<Guid>(r, o + 4), r.GetFieldValue<DateOnly>(o + 5), ReadFileOrder(r, o + 6, o + 7).Order);

    /// <summary>患者の生きている結び付けのすべて（採取日の新しい順、次に報告 ID）。</summary>
    public async Task<List<PatientLiveLinkRow>> LiveLinksOfPatientsAsync(IReadOnlyCollection<Guid> patients, CancellationToken ct)
    {
        var result = new List<PatientLiveLinkRow>();
        if (patients.Count == 0)
        {
            return result;
        }

        await using var batch = await BatchAsync($"""
            SELECT l.id, l.report_id, l.link_no, l.patient_id, l.lab_order_id, r.collected_on, r.order_ref_text, {LabFileOrderRef.NumberedOrderSql("r")},
                s.name, r.accession_no, l.method, l.linked_at, l.linked_by,
                {ReviewStateOfLink},
                EXISTS (SELECT 1 FROM orders.lab_result_review w WHERE w.tenant_id = l.tenant_id AND w.link_id = l.id AND w.reviewed_by = @me),
                EXISTS (SELECT 1 FROM orders.lab_followup x WHERE x.tenant_id = l.tenant_id AND x.link_id = l.id AND x.instructed_by = @me)
            FROM orders.lab_result_link l
            JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id
            JOIN orders.lab_result_source s ON s.tenant_id = r.tenant_id AND s.id = r.source_id
            WHERE l.patient_id = ANY(@p) AND {LiveLinkCondition}
            ORDER BY r.collected_on DESC, r.id
            """, ct, Array("p", NpgsqlDbType.Uuid, patients.ToArray()), new Npgsql.NpgsqlParameter("me", CurrentStaff.Value));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new PatientLiveLinkRow(MapLinkFacts(reader, 0), reader.GetString(8), reader.GetString(9), reader.GetString(10),
                reader.GetFieldValue<DateTimeOffset>(11), reader.GetGuid(12), reader.GetString(13), reader.GetBoolean(14), reader.GetBoolean(15)));
        }

        return result;
    }

    /// <summary><paramref name="undone"/> を取り消した（取り消すとした）とき、同じ患者に残る報告（<paramref name="live"/> の順のまま）。</summary>
    public static List<RemainingReport> RemainingAfter(LabResultMatching.LinkFacts undone, IEnumerable<PatientLiveLinkRow> live)
    {
        var result = new List<RemainingReport>();
        foreach (var row in live)
        {
            if (LabResultMatching.SameSpecimen(row.Link, undone) is { } same)
            {
                result.Add(new RemainingReport(row, same));
            }
        }

        return result;
    }

    /// <summary>
    /// 「別の報告で結び付けの取消あり」の印（6.4.1 の API の3）：同じ検体と見なせる別の報告の取消が1つ以上あり、そのうち、今その患者に結び付いていないものがある。
    /// </summary>
    public static bool SameSpecimenUnlinked(LabResultMatching.LinkFacts live, IEnumerable<PatientUndoneLinkRow> undone) =>
        RemovedOfSameSpecimen(live, undone).Any(u => !u.NowLinkedToThisPatient);

    /// <summary>患者の取り消した結び付けのうち、<paramref name="live"/> と同じ検体かもしれない別の報告のもの（結び付け直されているものも含む）。</summary>
    private static IEnumerable<PatientUndoneLinkRow> RemovedOfSameSpecimen(LabResultMatching.LinkFacts live, IEnumerable<PatientUndoneLinkRow> undone) =>
        undone.Where(u => LabResultMatching.SameSpecimen(live, u.Link) is not null);

    /// <summary>
    /// 患者への結び付けのうち、@me が関わったもの（取り消し済みを含む）：確認したか対応を指示したもの、生きているときにその報告を引用した記録の版を刷ったもの
    /// （documents.md 7.4.4、#550）。取消の知らせの相手と、既読にできる人（7.6）を決めるのに使う。既読の条件は、知らせを読んだ後に残りの報告が取り消されても
    /// 断らないよう、出す相手より緩くする（6.4.1）。
    /// </summary>
    public async Task<List<MyLinkRow>> LinksInvolvingMeAsync(IReadOnlyCollection<Guid> patients, CancellationToken ct) =>
        patients.Count == 0 ? [] : await LinksInvolvingMeAsync(patients, await PrintedLinksOfMeAsync(ct), ct);

    private Task<List<MyLinkRow>> LinksInvolvingMeAsync(IReadOnlyCollection<Guid> patients, Guid[] printed, CancellationToken ct) => Db.QueryAsync($"""
        SELECT x.* FROM (
            SELECT l.id, l.report_id, l.link_no, l.patient_id, l.lab_order_id, r.collected_on, r.order_ref_text, {LabFileOrderRef.NumberedOrderSql("r")} AS numbered_order,
                {InvolvesMe("l")} AS reviewed_or_instructed, l.id = ANY(@printed) AS printed
            FROM orders.lab_result_link l JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id
            WHERE l.patient_id = ANY(@p)) x
        WHERE x.reviewed_or_instructed OR x.printed
        """, r => new MyLinkRow(MapLinkFacts(r, 0), r.GetBoolean(8), r.GetBoolean(9)), ct, ("p", patients.ToArray()), ("me", CurrentStaff.Value), ("printed", printed));

    /// <summary>結び付け（別名 <paramref name="link"/>）を @me が確認したか、対応を指示したか。</summary>
    private static string InvolvesMe(string link) => $"""
        (EXISTS (SELECT 1 FROM orders.lab_result_review w WHERE w.tenant_id = {link}.tenant_id AND w.link_id = {link}.id AND w.reviewed_by = @me)
         OR EXISTS (SELECT 1 FROM orders.lab_followup f WHERE f.tenant_id = {link}.tenant_id AND f.link_id = {link}.id AND f.instructed_by = @me))
        """;

    /// <summary>@me が記録の版を刷ったときに生きていた結び付け（Records が持つ）。</summary>
    private async Task<Guid[]> PrintedLinksOfMeAsync(CancellationToken ct) => (await recordUses.ListPrintedLinksAsync(CurrentStaff, ct)).Select(l => l.Value).ToArray();

    /// <summary>結び付けの番号。</summary>
    public async Task<IReadOnlyDictionary<Guid, short>> LinkNumbersAsync(IReadOnlyCollection<Guid> links, CancellationToken ct) =>
        links.Count == 0 ? new Dictionary<Guid, short>()
            : (await Db.QueryAsync("SELECT l.id, l.link_no FROM orders.lab_result_link l WHERE l.id = ANY(@l)", r => (Id: r.GetGuid(0), No: r.GetInt16(1)), ct, ("l", links.ToArray())))
                .ToDictionary(x => x.Id, x => x.No);
}
