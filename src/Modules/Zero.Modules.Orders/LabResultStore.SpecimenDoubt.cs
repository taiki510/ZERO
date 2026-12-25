using Npgsql;
using NpgsqlTypes;

namespace Zero.Modules.Orders;

// 対応の指示が付いた報告 X と同じ検体かもしれない、別の報告 A の結び付けが取り消された疑い（docs/specs/lab-result-followups.md 6.6b、#1169、HZ-572）。
// 表に残さず、読むたびに求める。SQL は当たりうる組（同じ患者の、生きている結び付け X と、別の報告の取り消した結び付け A）と医師の既読を引くだけで、
// 当たるかは LabResultMatching.SameSpecimen（#1145 と同じ関数）だけで決める。

/// <summary>同じ検体の疑い（6.6b の1の表）。中身（A のこと・何が同じか・確かめた医師）は持たない。</summary>
internal enum LabFollowUpDoubt
{
    /// <summary>疑いなし（応答では null）。</summary>
    None,

    /// <summary>当たる取消が残っているが、X に関わる医師が全部を確かめたと記録した。注意だけを残し、完了は止めない。</summary>
    Confirmed,

    /// <summary>X に関わる医師がまだ確かめていない、当たる取消がある。完了を止める。</summary>
    Unconfirmed,
}

/// <summary>
/// 当たりうる組の1つ。<paramref name="ConfirmedByInvolvedPhysician"/> は、X のこの結び付けを確認したか対応を指示した医師の、A の取消の既読があるか
/// （A だけを確認した医師の既読は数えない。6.6b の5）。<paramref name="UndoneNowLinkedBack"/> は、A が今また同じ患者に結び付いているか。
/// </summary>
internal sealed record LabFollowUpDoubtPair(LabResultMatching.LinkFacts Live, LabResultMatching.LinkFacts Undone, bool ConfirmedByInvolvedPhysician, bool UndoneNowLinkedBack);

/// <summary>疑いの決め方の1か所（6.6b の1）。</summary>
internal static class LabFollowUpSpecimenDoubt
{
    /// <summary>1つの結び付け X の疑い。<paramref name="pairs"/> は、その X の当たりうる組のすべて。</summary>
    public static LabFollowUpDoubt Of(IEnumerable<LabFollowUpDoubtPair> pairs)
    {
        var matching = pairs.Where(p => LabResultMatching.SameSpecimen(p.Live, p.Undone) is not null).ToList();
        if (matching.Any(p => !p.ConfirmedByInvolvedPhysician))
        {
            // 結び付け直しだけでは消さない（事情を知らない職員の結び付け直しは、疑いが解けたことを意味しない）
            return LabFollowUpDoubt.Unconfirmed;
        }

        return matching.Any(p => !p.UndoneNowLinkedBack) ? LabFollowUpDoubt.Confirmed : LabFollowUpDoubt.None;
    }
}

/// <summary>
/// 結び付けごとの疑いの表。同じ結び付けへの指示は、どれも同じ疑いになる。一覧の1回の読みでは、行の注意・並び・件数を同じ表から出す（6.6b の4）。
/// 求めていない結び付けを「疑いなし」と読ませない：照会した範囲の外を尋ねたら例外にする。
/// </summary>
internal sealed class LabFollowUpDoubts
{
    private readonly Dictionary<Guid, LabFollowUpDoubt> _byLink;
    private readonly HashSet<Guid>? _covered;

    /// <param name="pairs">当たりうる組のすべて。</param>
    /// <param name="covered">照会した結び付け。null は医療機関のすべて。</param>
    public LabFollowUpDoubts(IEnumerable<LabFollowUpDoubtPair> pairs, IEnumerable<Guid>? covered)
    {
        _byLink = pairs.GroupBy(p => p.Live.LinkId).ToDictionary(g => g.Key, LabFollowUpSpecimenDoubt.Of);
        _covered = covered?.ToHashSet();
    }

    /// <summary>医師がまだ確かめていない結び付け（一覧・件数の SQL に渡す）。</summary>
    public Guid[] UnconfirmedLinks => _byLink.Where(kv => kv.Value == LabFollowUpDoubt.Unconfirmed).Select(kv => kv.Key).ToArray();

    public LabFollowUpDoubt Of(Guid liveLink) =>
        _covered is null || _covered.Contains(liveLink)
            ? _byLink.GetValueOrDefault(liveLink, LabFollowUpDoubt.None)
            : throw new InvalidOperationException("同じ検体の疑いを求めていない結び付けです。");
}

internal sealed partial class LabResultStore
{
    /// <summary>医療機関のすべての結び付けの疑い（一覧・件数）。取消はまれなので、組の数は小さい。</summary>
    public Task<LabFollowUpDoubts> SpecimenDoubtsAsync(CancellationToken ct) => ReadSpecimenDoubtsAsync(null, ct);

    /// <summary>渡した結び付けの疑い。</summary>
    public async Task<LabFollowUpDoubts> SpecimenDoubtsAsync(IReadOnlyCollection<Guid> links, CancellationToken ct) =>
        links.Count == 0 ? new LabFollowUpDoubts([], []) : await ReadSpecimenDoubtsAsync(links, ct);

    private async Task<LabFollowUpDoubts> ReadSpecimenDoubtsAsync(IReadOnlyCollection<Guid>? links, CancellationToken ct)
    {
        var pairs = new List<LabFollowUpDoubtPair>();
        await using var batch = await BatchAsync($"""
            SELECT x.id, x.report_id, x.patient_id, x.lab_order_id, xr.collected_on, xr.order_ref_text,
                a.id, a.report_id, a.patient_id, a.lab_order_id, ar.collected_on, ar.order_ref_text,
                EXISTS (SELECT 1 FROM orders.lab_result_unlink_ack k
                        WHERE k.tenant_id = a.tenant_id AND k.link_id = a.id
                          AND (EXISTS (SELECT 1 FROM orders.lab_result_review w WHERE w.tenant_id = x.tenant_id AND w.link_id = x.id AND w.reviewed_by = k.staff_id)
                               OR EXISTS (SELECT 1 FROM orders.lab_followup i WHERE i.tenant_id = x.tenant_id AND i.link_id = x.id AND i.instructed_by = k.staff_id))),
                EXISTS (SELECT 1 FROM orders.lab_result_link l
                        WHERE l.tenant_id = a.tenant_id AND l.report_id = a.report_id AND l.patient_id = a.patient_id AND {LiveLinkCondition})
            FROM orders.lab_result_unlink y
            JOIN orders.lab_result_link a ON a.tenant_id = y.tenant_id AND a.id = y.link_id
            JOIN orders.lab_report ar ON ar.tenant_id = a.tenant_id AND ar.id = a.report_id
            JOIN orders.lab_result_link x ON x.tenant_id = a.tenant_id AND x.patient_id = a.patient_id AND x.report_id <> a.report_id
            JOIN orders.lab_report xr ON xr.tenant_id = x.tenant_id AND xr.id = x.report_id
            WHERE NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink z WHERE z.tenant_id = x.tenant_id AND z.link_id = x.id)
              AND (@all OR x.id = ANY(@links))
            """, ct, new NpgsqlParameter("all", links is null), Array("links", NpgsqlDbType.Uuid, links?.ToArray() ?? []));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        LabResultMatching.LinkFacts Facts(int o) => new(reader.GetGuid(o), reader.GetGuid(o + 1), reader.GetGuid(o + 2), Nullable<Guid>(reader, o + 3),
            reader.GetFieldValue<DateOnly>(o + 4), NullableString(reader, o + 5));
        while (await reader.ReadAsync(ct))
        {
            pairs.Add(new LabFollowUpDoubtPair(Facts(0), Facts(6), reader.GetBoolean(12), reader.GetBoolean(13)));
        }

        return new LabFollowUpDoubts(pairs, links);
    }
}
