namespace Zero.Api.Tests.Documents;

/// <summary>
/// 記録の版の印刷と取消の知らせの、順番を入れ替える試験（DOC-37）の、期待を求める小さな模型。操作の記録だけから、次を自分で求める（実装の読みは使わない）。
/// (1) 印刷が通るか、止まるなら当たる引用（docs/specs/documents.md 7.4.2）。(2) どの医師に、どの取消の知らせが、どの理由で出るか（7.4.4）。
/// 報告は、同じ採取日の A と送り直し X、違う検体の Y の3つ。記録はすべて P1 のもの。
/// </summary>
internal sealed class Issue550RecordPrintModel
{
    internal sealed class Link(int no, bool ofP1)
    {
        public int No => no;
        public bool OfP1 => ofP1;
        public bool Removed { get; set; }
        /// <summary>(医師, 確認したときの今の値の版)。</summary>
        public List<(string Doctor, int Value)> Reviews { get; } = [];
    }

    internal sealed class Report(string key, int specimen)
    {
        public string Key => key;
        public int Specimen => specimen;
        public int Value { get; set; } = 1;
        public List<Link> Links { get; } = [new Link(1, true)];
        public Link? Live => Links.SingleOrDefault(l => !l.Removed);
        public Link? LiveOfP1 => Live is { OfP1: true } live ? live : null;
        public bool RemovedFromP1 => Links.Any(l => l is { OfP1: true, Removed: true });
        public bool Reviewed => LiveOfP1?.Reviews.Any(r => r.Value == Value) == true;
    }

    internal sealed record Quote(Report Report, int Value);

    internal sealed class Version(int record, int number, IReadOnlyList<Quote> quotes)
    {
        public int Record => record;
        public int Number => number;
        public IReadOnlyList<Quote> Quotes => quotes;
    }

    internal sealed class Record
    {
        public List<Version> Versions { get; } = [];
        public bool Voided { get; set; }
    }

    internal sealed record Print(string Doctor, Version Version, IReadOnlyList<(Report Report, int LinkNo)> Links);

    /// <summary>1つの操作。Kind ごとに、要る項目だけが入る。</summary>
    internal sealed record Step(string Kind, Report? Report = null, string? Doctor = null, Version? Version = null, IReadOnlyList<Quote>? Quotes = null, int LinkNo = 0, bool Acknowledge = false)
    {
        /// <summary>落ちたときに再現するための1行（値・氏名は入れない）。</summary>
        public override string ToString() =>
            $"{Kind}{(Report is null ? "" : $" {Report.Key}")}{(LinkNo > 0 ? $"#{LinkNo}" : "")}{(Doctor is null ? "" : $" {Doctor}")}{(Version is null ? "" : $" 記録{Version.Record}第{Version.Number}版")}{(Quotes is null ? "" : $" 引用[{string.Join(',', Quotes.Select(q => $"{q.Report.Key}v{q.Value}"))}]")}{(Acknowledge ? " 確かめあり" : "")}";
    }

    /// <summary>印刷の結果。Unreviewed が1つでもあれば未確認で止まり、なければ Unlinked（別の患者の値）を確かめていないときに止まる。</summary>
    internal sealed record PrintResult(IReadOnlyList<Quote> Unreviewed, IReadOnlyList<Quote> Unlinked, bool Acknowledged, bool Suspected)
    {
        public bool Ok => Unreviewed.Count == 0 && (Unlinked.Count == 0 || Acknowledged);
    }

    internal sealed record Notice(Report Report, int LinkNo, bool Printed, bool Reviewed);

    public const string Reviewer = "B", Printer = "C", OtherPrinter = "E", Outsider = "D";
    public static readonly string[] Doctors = [Reviewer, Printer, OtherPrinter, Outsider];

    public Report A { get; } = new("A", 1);
    public Report X { get; } = new("X", 1);
    public Report Y { get; } = new("Y", 2);
    public IReadOnlyList<Report> Reports => [A, X, Y];
    public List<Record> Records { get; } = [];
    public List<Print> Prints { get; } = [];
    public HashSet<(string Doctor, Report Report, int LinkNo)> Acks { get; } = [];
    public Dictionary<string, int> Seen { get; } = new(StringComparer.Ordinal);

    private void Count(string scene) => Seen[scene] = Seen.GetValueOrDefault(scene) + 1;

    // ---------- 操作を選ぶ ----------

    /// <summary>今できる操作（API が受け付けるもの）から1つを選ぶ。断られるはずの印刷も選ぶ。</summary>
    public Step Next(Random random)
    {
        T Pick<T>(IReadOnlyList<T> list) => list[random.Next(list.Count)];
        var options = new List<(int Weight, Func<Step> Make)>();
        var live = Reports.Where(r => r.LiveOfP1 is not null).ToList();
        var unreviewed = live.Where(r => !r.Reviewed).ToList();
        var loose = Reports.Where(r => r.Live is null).ToList();
        var versions = Records.SelectMany(r => r.Versions).ToList();
        var open = Records.Where(r => !r.Voided).ToList();
        IReadOnlyList<Quote> Quotes(int least)
        {
            var count = Math.Min(live.Count, random.Next(least, 3));
            return [.. live.OrderBy(_ => random.Next()).Take(count).Select(r => new Quote(r, r.Value))];
        }

        if (live.Count > 0 && versions.Count < 8) options.Add((versions.Count < 3 ? 30 : 6, () => new Step("記録", Quotes: Quotes(1))));
        if (open.Count > 0 && versions.Count < 8) options.Add((4, () => new Step("記録の訂正", Version: Pick(open).Versions[^1], Quotes: Quotes(0))));
        if (open.Count > 1) options.Add((6, () => new Step("記録の取消", Version: Pick(open).Versions[^1])));
        if (unreviewed.Count > 0) options.Add((10, () => new Step("確認", Pick(unreviewed), random.Next(4) == 0 ? Printer : Reviewer)));
        if (Reports.Any(r => r.Live is not null)) options.Add((9, () => new Step("結び付けの取消", Pick(Reports.Where(r => r.Live is not null).ToList()))));
        if (loose.Count > 0) options.Add((12, () => new Step("結び直し", Pick(loose))));
        if (loose.Count > 0) options.Add((3, () => new Step("別の患者へ", Pick(loose))));
        if (live.Any(r => r.Value < 4)) options.Add((4, () => new Step("値の訂正", Pick(live.Where(r => r.Value < 4).ToList()))));
        if (versions.Count > 0) options.Add((34, () => new Step("印刷", Version: Pick(versions), Doctor: random.Next(3) == 0 ? OtherPrinter : Printer, Acknowledge: random.Next(10) < 6)));
        var notices = Doctors.SelectMany(d => NoticesOf(d).Select(n => (Doctor: d, Notice: n))).ToList();
        if (notices.Count > 0) options.Add((4, () => { var n = Pick(notices); return new Step("既読", n.Notice.Report, n.Doctor, LinkNo: n.Notice.LinkNo); }));

        var at = random.Next(options.Sum(o => o.Weight));
        foreach (var (weight, make) in options)
        {
            if ((at -= weight) < 0) return make();
        }

        throw new InvalidOperationException("選べる操作がない");
    }

    // ---------- 印刷の決まり（7.4.2） ----------

    /// <summary>疑いの取消：(a) その報告の P1 への結び付けか、(b) 同じ検体かもしれない別の報告の P1 への結び付けを、一度でも取り消した。</summary>
    private bool Suspected(Report report) => report.RemovedFromP1 || SuspectedByOther(report);

    private bool SuspectedByOther(Report report) => Reports.Any(o => o != report && o.Specimen == report.Specimen && o.RemovedFromP1);

    /// <summary>今の結び付けで確認した医師がいる。今の値はその値の版で、訂正された値は結び付けで見る。</summary>
    private static bool ReviewedNow(Quote quote) => quote.Report.LiveOfP1!.Reviews.Any(r => quote.Value < quote.Report.Value || r.Value == quote.Value);

    public PrintResult Predict(Step step)
    {
        var quotes = step.Version!.Quotes;
        var here = quotes.Where(q => q.Report.LiveOfP1 is not null).ToList();
        var unlinked = quotes.Where(q => q.Report.LiveOfP1 is null).ToList();
        return new PrintResult([.. here.Where(q => Suspected(q.Report) && !ReviewedNow(q))], unlinked, step.Acknowledge && unlinked.Count > 0, here.Any(q => Suspected(q.Report)));
    }

    // ---------- 知らせの決まり（7.4.4） ----------

    /// <summary>その医師に出ているはずの取消の知らせ。</summary>
    public IReadOnlyList<Notice> NoticesOf(string doctor)
    {
        var result = new List<Notice>();
        foreach (var report in Reports)
            foreach (var link in report.Links.Where(l => l is { OfP1: true, Removed: true }))
            {
                if (Acks.Contains((doctor, report, link.No))) continue;
                var remaining = Reports.Where(o => o != report && o.Specimen == report.Specimen && o.LiveOfP1 is not null).ToList();
                bool PrintedUnder(Report r, int upTo) => Prints.Any(p => p.Doctor == doctor && p.Links.Any(l => l.Report == r && l.LinkNo <= upTo));
                bool ReviewedUnder(Report r, int upTo) => r.Links.Any(l => l.OfP1 && l.No <= upTo && l.Reviews.Any(v => v.Doctor == doctor));
                var printed = PrintedUnder(report, link.No) || remaining.Any(r => PrintedUnder(r, int.MaxValue));
                var reviewed = ReviewedUnder(report, link.No) || remaining.Any(r => ReviewedUnder(r, int.MaxValue));
                if (printed || reviewed) result.Add(new Notice(report, link.No, printed, reviewed));
            }

        return result;
    }

    // ---------- 操作を当てる ----------

    public void Apply(Step step)
    {
        Count(step.Kind);
        switch (step.Kind)
        {
            case "記録":
                Records.Add(new Record());
                Records[^1].Versions.Add(new Version(Records.Count, 1, step.Quotes!));
                break;
            case "記録の訂正":
                Records[step.Version!.Record - 1].Versions.Add(new Version(step.Version.Record, step.Version.Number + 1, step.Quotes!));
                break;
            case "記録の取消":
                Records[step.Version!.Record - 1].Voided = true;
                break;
            case "確認":
                step.Report!.LiveOfP1!.Reviews.Add((step.Doctor!, step.Report.Value));
                break;
            case "結び付けの取消":
                step.Report!.Live!.Removed = true;
                break;
            case "結び直し" or "別の患者へ":
                step.Report!.Links.Add(new Link(step.Report.Links.Count + 1, step.Kind == "結び直し"));
                break;
            case "値の訂正":
                step.Report!.Value++;
                break;
            case "既読":
                if (step.Doctor is Printer or OtherPrinter && NoticesOf(step.Doctor).Any(n => n.Report == step.Report && n.LinkNo == step.LinkNo && !n.Reviewed)) Count("刷っただけの医師の既読");
                Acks.Add((step.Doctor!, step.Report!, step.LinkNo));
                break;
            case "印刷":
                ApplyPrint(step, Predict(step));
                break;
            default:
                throw new ArgumentException(step.Kind);
        }

        foreach (var doctor in new[] { Printer, OtherPrinter })
        {
            var notices = NoticesOf(doctor);
            if (notices.Any(n => n is { Printed: true, Reviewed: false })) Count("刷っただけの医師に知らせ");
            if (notices.Any(n => n.Printed && !Prints.Any(p => p.Doctor == doctor && p.Links.Any(l => l.Report == n.Report && l.LinkNo <= n.LinkNo)))) Count("残っている報告を刷った医師に知らせ");
            if (notices.Any(n => n.Printed && n.Report.LiveOfP1 is not null)) Count("結び直した後も残る知らせ");
            if (notices.GroupBy(n => n.Report).Any(g => g.Count() > 1)) Count("同じ報告の2つの知らせ");
        }
    }

    private void ApplyPrint(Step step, PrintResult result)
    {
        if (result.Unreviewed.Count > 0)
        {
            Count("未確認で止まる");
            if (result.Unreviewed.Any(q => !q.Report.RemovedFromP1)) Count("送り直しの未確認で止まる");
            if (result.Unreviewed.Any(q => q.Value < q.Report.Value)) Count("訂正された値の未確認で止まる");
        }
        else if (!result.Ok)
        {
            Count("別の患者の値で止まる");
        }
        else
        {
            Prints.Add(new Print(step.Doctor!, step.Version!, [.. step.Version!.Quotes.Select(q => q.Report).Distinct().Where(r => r.LiveOfP1 is not null).Select(r => (r, r.LiveOfP1!.No))]));
            Count("刷れた");
            if (result.Suspected) Count("疑いがあり確認済みで刷れた");
            if (step.Version.Quotes.Any(q => q.Report.LiveOfP1 is { Reviews.Count: 0 } && !Suspected(q.Report))) Count("疑いのない未確認で刷れた");
            if (result.Unlinked.Count > 0) Count("確かめて刷れた");
            if (Records[step.Version.Record - 1].Voided || Records[step.Version.Record - 1].Versions[^1] != step.Version) Count("古い版か取消した記録を刷れた");
        }
    }

    /// <summary>空振りを防ぐために、試験の種の全体で1回以上起きていなければならない場面。</summary>
    public static readonly string[] Required =
    [
        "記録", "記録の訂正", "記録の取消", "確認", "結び付けの取消", "結び直し", "別の患者へ", "値の訂正", "既読",
        "刷れた", "疑いがあり確認済みで刷れた", "疑いのない未確認で刷れた", "確かめて刷れた", "古い版か取消した記録を刷れた",
        "未確認で止まる", "送り直しの未確認で止まる", "訂正された値の未確認で止まる", "別の患者の値で止まる",
        "刷っただけの医師に知らせ", "残っている報告を刷った医師に知らせ", "結び直した後も残る知らせ", "同じ報告の2つの知らせ", "刷っただけの医師の既読",
    ];
}
