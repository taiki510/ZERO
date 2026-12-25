using NpgsqlTypes;

namespace Zero.Modules.Orders;

// 取り消しても前の患者に残る、同じ検体かもしれない報告（docs/specs/lab-results-import.md 6.4.1、#1145）の読み。どれも読むときに求め、表に残さない。
// SQL は患者で候補を絞るだけにし、当たるかは LabResultMatching.SameSpecimen だけで決める（取消の側と読む側で、出る組が食い違わないように）。

/// <summary>患者の、生きている結び付け（取り消しても残る報告の候補）と、@me の関わり。値・項目の名前・ファイルに書かれた氏名は持たない。</summary>
internal sealed record PatientLiveLinkRow(LabResultMatching.LinkFacts Link, short LinkNo, string SourceName, string AccessionNo, string Method, DateTimeOffset LinkedAt,
    Guid LinkedBy, string ReviewState, bool ReviewedByMe, bool InstructedByMe);

/// <summary>取り消した（取り消すとした）結び付けの後に、同じ患者に残る報告と、何が同じか。</summary>
internal sealed record RemainingReport(PatientLiveLinkRow Row, LabResultMatching.SameSpecimenGrounds Same);

internal sealed partial class LabResultStore
{
    /// <summary>患者の生きている結び付けのすべて（採取日の新しい順、次に報告 ID）。</summary>
    public async Task<List<PatientLiveLinkRow>> LiveLinksOfPatientsAsync(IReadOnlyCollection<Guid> patients, CancellationToken ct)
    {
        var result = new List<PatientLiveLinkRow>();
        if (patients.Count == 0)
        {
            return result;
        }

        await using var batch = await BatchAsync($"""
            SELECT l.id, l.report_id, l.patient_id, l.lab_order_id, r.collected_on, r.order_ref_text, l.link_no, s.name, r.accession_no, l.method, l.linked_at, l.linked_by,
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
            var facts = new LabResultMatching.LinkFacts(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), Nullable<Guid>(reader, 3),
                reader.GetFieldValue<DateOnly>(4), NullableString(reader, 5));
            result.Add(new PatientLiveLinkRow(facts, reader.GetInt16(6), reader.GetString(7), reader.GetString(8), reader.GetString(9),
                reader.GetFieldValue<DateTimeOffset>(10), reader.GetGuid(11), reader.GetString(12), reader.GetBoolean(13), reader.GetBoolean(14)));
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
        undone.Any(u => !u.NowLinkedToThisPatient && LabResultMatching.SameSpecimen(live, u.Link) is not null);

    /// <summary>
    /// 患者への結び付けのうち、@me が確認したか対応を指示したもの（取り消し済みを含む）。既読にできる人（7.6）の条件は、知らせを読んだ後に残りの報告が
    /// 取り消されても断らないよう、出す相手より緩くする（6.4.1）。
    /// </summary>
    public Task<List<LabResultMatching.LinkFacts>> LinksInvolvingMeAsync(Guid patient, CancellationToken ct) =>
        Db.QueryAsync("""
            SELECT l.id, l.report_id, l.patient_id, l.lab_order_id, r.collected_on, r.order_ref_text
            FROM orders.lab_result_link l JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id
            WHERE l.patient_id = @p
              AND (EXISTS (SELECT 1 FROM orders.lab_result_review w WHERE w.tenant_id = l.tenant_id AND w.link_id = l.id AND w.reviewed_by = @me)
                   OR EXISTS (SELECT 1 FROM orders.lab_followup x WHERE x.tenant_id = l.tenant_id AND x.link_id = l.id AND x.instructed_by = @me))
            """, r => new LabResultMatching.LinkFacts(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), Nullable<Guid>(r, 3), r.GetFieldValue<DateOnly>(4), NullableString(r, 5)),
            ct, ("p", patient), ("me", CurrentStaff.Value));
}
