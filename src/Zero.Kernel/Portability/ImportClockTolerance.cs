namespace Zero.Kernel.Portability;

/// <summary>
/// 取り込みで、アプリの時計で書かれた値と DB の時計で書かれた値を比べる確かめの対象の行（docs/specs/tenant-import-retry.md 7.3節）。
/// 値は持たず、どのファイルの何行目の、どの項目を、どの規則で照らすかと、知らせに出す行の ID だけを持つ。
/// </summary>
/// <param name="Path">ファイル。</param>
/// <param name="Line">1から数えた行の番号。</param>
/// <param name="Field">拒むときに名指しする項目。</param>
/// <param name="Rule">拒むときの規則の符号（例：role.not_held_at_time）。</param>
/// <param name="Id">行の ID。ID のない種類の行は null（ファイルと行の番号で示す）。</param>
public sealed record PortableRowSource(string Path, int Line, string Field, string Rule, Guid? Id);

/// <summary>
/// 2つの時計のずれの幅（#337、docs/specs/tenant-import-retry.md 7節）。職種の変更と保険を確かめた日はアプリの時計、受付・記録・処方などの日時は DB の時計で
/// 書かれるので、そのまま比べると正しい書き出しを拒む。幅の判断をここ1か所に集め、幅で通った行と、幅を最大にすれば通る行を覚える
/// （知らせと案内は、取り込みの手順がまとめて出す）。取り込みの組み立てに1つ。
/// </summary>
public sealed class ImportClockTolerance
{
    /// <summary>指定がないときの幅（分）。時刻の同期が止まって数か月のずれと、トランザクションの重なりが収まる（7.2節）。</summary>
    public const int DefaultMinutes = 10;

    /// <summary>運用者が指定できる最大の幅（分）。</summary>
    public const int MaximumMinutes = 1440;

    private static readonly TimeSpan Default = TimeSpan.FromMinutes(DefaultMinutes);

    /// <summary>指定できる最大の幅。これより先は、どの指定でも通らない。</summary>
    public static readonly TimeSpan Maximum = TimeSpan.FromMinutes(MaximumMinutes);

    private readonly TimeSpan _width;
    private readonly Dictionary<(string Path, int Line, string Rule), (TimeSpan Needed, Guid? Id)> _accepted = [];
    private readonly HashSet<(string Path, int Line, string Field)> _acceptableIfWidened = [];
    private readonly HashSet<(string Path, int Line)> _neverAcceptable = [];

    public ImportClockTolerance(int minutes = DefaultMinutes)
    {
        if (!IsAllowed(minutes))
        {
            throw new ArgumentOutOfRangeException(nameof(minutes), $"時計のずれの幅は {DefaultMinutes}〜{MaximumMinutes} 分です。");
        }

        Minutes = minutes;
        _width = TimeSpan.FromMinutes(minutes);
    }

    /// <summary>使う幅（分）。</summary>
    public int Minutes { get; }

    /// <summary>既定より広げてあるか。</summary>
    public bool IsWidened => Minutes > DefaultMinutes;

    public static bool IsAllowed(int minutes) => minutes is >= DefaultMinutes and <= MaximumMinutes;

    /// <summary>
    /// 規則を満たすのに要る幅 <paramref name="needed"/>（0なら幅がなくても満たす。null ならどれだけ広げても満たさない）が、使う幅に収まるか。ちょうど同じ幅は収まる。
    /// </summary>
    public bool Accepts(PortableRowSource? source, TimeSpan? needed)
    {
        var accepted = needed is { } width && width <= _width;
        if (source is null || needed == TimeSpan.Zero)
        {
            return accepted;
        }

        if (accepted)
        {
            var key = (source.Path, source.Line, source.Rule);
            if (!_accepted.TryGetValue(key, out var before) || before.Needed < needed)
            {
                _accepted[key] = (needed!.Value, source.Id);
            }
        }
        else if (needed <= Maximum)
        {
            _acceptableIfWidened.Add((source.Path, source.Line, source.Field));
        }
        else
        {
            _neverAcceptable.Add((source.Path, source.Line));
        }

        return accepted;
    }

    /// <summary>
    /// 拒んだ行が、幅を最大にすれば通るか（幅を広げる案内を出すか）。規則の符号では決めない：同じ職種の確かめでも、処方箋・文書・予診・問診は別の符号で拒むため（7.3節）。
    /// 同じ行に、広げても満たせない確かめがあれば案内しない。
    /// </summary>
    public bool WouldAcceptIfWidened(PortableImportException refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return refusal is { Line: { } line, Field: { } field }
            && _acceptableIfWidened.Contains((refusal.Path, line, field)) && !_neverAcceptable.Contains((refusal.Path, line));
    }

    /// <summary>既定の幅では拒んだ行（広げたおかげで通った行）。ファイルと行の順。</summary>
    public IReadOnlyList<PortableRowSource> AcceptedByWidening() =>
        [.. _accepted.Where(a => a.Value.Needed > Default)
            .OrderBy(a => a.Key.Path, StringComparer.Ordinal).ThenBy(a => a.Key.Line).ThenBy(a => a.Key.Rule, StringComparer.Ordinal)
            .Select(a => new PortableRowSource(a.Key.Path, a.Key.Line, string.Empty, a.Key.Rule, a.Value.Id))];

    /// <summary>幅がなければ拒んだが、既定の幅で通った行の、規則ごとの件数。</summary>
    public IReadOnlyList<(string Rule, int Rows)> AcceptedByDefault() =>
        [.. _accepted.Where(a => a.Value.Needed <= Default).GroupBy(a => a.Key.Rule, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, g.Count()))];
}
