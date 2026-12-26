using Zero.Kernel.Identifiers;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>写しを刷った目的ごとの、誰かが最後に刷った日と、知らせを読んでいる医師が最後に刷った日（刷っていなければ null。どちらも日本の日付）。</summary>
internal sealed record RecordVersionCopy(string Purpose, DateOnly LastPrintedOn, DateOnly? MyLastPrintedOn);

/// <summary>取消の知らせに出す記録の版と、数える印刷。</summary>
internal sealed record NoticedRecordVersion(RecordVersionLabUse Version, IReadOnlyList<RecordVersionCopy> Copies);

/// <summary>
/// 取消の知らせの <c>recordVersions[]</c> の決め方（docs/specs/documents.md 7.4.4 の表）。A は取り消した報告、X は同じ検体かもしれないのに同じ患者に残っている報告。
/// </summary>
internal static class UnlinkNoticeVersions
{
    /// <summary>
    /// A の側：A の値を引用していて、引用の結び付けが取り消した結び付けか、引用がその取消より前のもの。または、その結び付けまでの番号を生きたものとして刷ったもの。
    /// 数える印刷は、その結び付けか番号の小さい結び付けを生きたものとして刷ったものだけ（取り消した後に確かめて刷った紙・後の結び付けで刷った紙を、連絡の要る紙に混ぜない）。
    /// </summary>
    /// <param name="uses">A と、取り消した結び付けの患者の分だけ（番号は報告の中で患者をまたいで数えるので、別の患者の分を渡さない）。</param>
    /// <param name="linkNumbers">印刷に残っている結び付けの番号。</param>
    public static List<NoticedRecordVersion> OfUnlinked(
        UnlinkNoticeRow notice, IEnumerable<RecordVersionLabUse> uses, IReadOnlyDictionary<Guid, short> linkNumbers, StaffId reader)
    {
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(uses);
        ArgumentNullException.ThrowIfNull(linkNumbers);
        var result = new List<NoticedRecordVersion>();
        foreach (var use in uses)
        {
            var prints = use.Prints.Where(p => linkNumbers[p.LinkId.Value] <= notice.LinkNo).ToList();
            if (prints.Count > 0 || use.Quotations.Any(q => q.LinkId.Value == notice.LinkId || q.QuotedAt < notice.UnlinkedAt))
            {
                result.Add(new NoticedRecordVersion(use, CopiesOf(prints, reader)));
            }
        }

        return result;
    }

    /// <summary>X の側：X の値を引用しているもの全部と、X を生きたものとして刷った印刷の全部（時刻でも番号でも絞らない。X も違うと分かれば、同じく連絡が要る）。</summary>
    public static List<NoticedRecordVersion> OfRemaining(IEnumerable<RecordVersionLabUse> uses, StaffId reader)
    {
        ArgumentNullException.ThrowIfNull(uses);
        return uses.Select(u => new NoticedRecordVersion(u, CopiesOf(u.Prints, reader))).ToList();
    }

    private static List<RecordVersionCopy> CopiesOf(IEnumerable<RecordVersionLabPrint> prints, StaffId reader) =>
        prints.GroupBy(p => p.Purpose, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new RecordVersionCopy(g.Key, g.Max(p => p.PrintedOn), g.Where(p => p.PrintedBy == reader).Select(p => (DateOnly?)p.PrintedOn).Max())).ToList();
}
