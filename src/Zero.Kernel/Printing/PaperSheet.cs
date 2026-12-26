using System.Globalization;
using System.Text;

namespace Zero.Kernel.Printing;

/// <summary>紙の本文の1段（docs/specs/documents.md 6.8 の「紙の応答の形」）。<paramref name="IsState"/> は、写しの欄の状態の段。</summary>
public sealed record PaperLine(string Label, string Text, bool IsState)
{
    /// <summary>ログに中身を出さない。</summary>
    public override string ToString() => nameof(PaperLine);
}

public sealed record PaperPage(
    string Title, string VersionText, IReadOnlyList<string> PatientNameLines, string BirthDateText, string? CopyText, string? RegistrationChangeText, string? CorrectionText,
    IReadOnlyList<PaperLine> Lines, string? ReferenceText, string? IssuedText, string PageText)
{
    /// <summary>ログに中身を出さない。</summary>
    public override string ToString() => nameof(PaperPage);
}

/// <summary>組み立てた紙。文字は刷るとおりの文で、画面は並べるだけ。文書の写しの要約値は項目の順まで含めて作るので、項目を足す・並べ替えるときは紙の型の番号を上げる。</summary>
public sealed record Paper(int LayoutVersion, int PageCount, IReadOnlyList<PaperPage> Pages)
{
    public override string ToString() => $"Paper({PageCount})";

    /// <summary>刷った紙の足（番号・出力日時）を入れる。</summary>
    public Paper Issued(string reference, DateTimeOffset at) => this with
    {
        Pages = Pages.Select(p => p with
        {
            ReferenceText = reference,
            IssuedText = string.Create(CultureInfo.InvariantCulture, $"出力 {at.ToOffset(PaperTexts.Japan):yyyy/MM/dd HH:mm}"),
        }).ToList(),
    };
}

/// <summary>本文の欄に刷る1行分の文（割る前）。</summary>
public readonly record struct PaperText(string Text, bool IsState);

/// <summary>本文の欄。<paramref name="Texts"/> は上から順に刷る文で、幅で割るのは <see cref="PaperSheet"/>。</summary>
public sealed record PaperField(string Label, IReadOnlyList<PaperText> Texts)
{
    public override string ToString() => nameof(PaperField);
}

/// <summary>すべてのページの頭。氏名・生年月日は、その版を確定した時点のもの。</summary>
public sealed record PaperHead(
    string Title, int VersionNumber, string PatientName, DateOnly BirthDate, string? CopyText, string? RegistrationChangeText, string? CorrectionText)
{
    public override string ToString() => nameof(PaperHead);
}

/// <summary>
/// A4 の紙の割り方（documents.md 6.8・20.11）。文書（Documents）と記録の版（Records。7.4.3）が同じものを使う。字の割り方・段の数を変えたら <see cref="LayoutVersion"/> を上げる。
/// </summary>
public static class PaperSheet
{
    /// <summary>紙の型の番号。</summary>
    public const int LayoutVersion = 1;

    public const int LinesPerPage = 40;
    public const int LabelWidth = 12;
    public const int ValueWidth = 34;

    /// <summary>氏名の1行の字の数（13pt）。後ろに「様　生年月日 …」が続くので、紙の幅（39字）から引いてある。</summary>
    public const int NameWidth = 27;

    // 段と頭の高さ（0.01mm の単位）。
    private const int LineHeight = 550;
    private const int HeaderHeight = 3200;
    private const int TitleHeight = 825;
    private const int NameHeight = 825;
    private const int CopyHeight = 630;

    private const string Continued = "（続き）";

    /// <summary>
    /// 字の幅。折り返さない紙なので、測った幅（数字 0.60・大文字 0.66・% 0.70・M と W 0.82）より広めに、半角は 0.7、広い英字・% と半角カナは1と数える（20.11）。
    /// </summary>
    public static readonly PaperTextWidth Font = new(7, "MWmw@%" + string.Concat(Enumerable.Range(0xFF61, 0xFF9F - 0xFF61 + 1).Select(c => (char)c)));

    /// <summary>頭の高さから1ページの段の数を決め、欄を順に並べる。足（番号・出力日時）は <see cref="Paper.Issued"/> で入れる。</summary>
    public static Paper Compose(PaperHead head, IEnumerable<PaperField> fields)
    {
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(fields);
        var nameLines = Font.Wrap(PaperTexts.OneLine(head.PatientName), NameWidth);
        var height = TitleHeight + (nameLines.Count * NameHeight) + (head.CopyText is null ? 0 : CopyHeight) + (head.CorrectionText is null ? 0 : LineHeight)
            + (head.RegistrationChangeText is null ? 0 : LineHeight);
        var perPage = LinesPerPage - ((Math.Max(height - HeaderHeight, 0) + LineHeight - 1) / LineHeight);
        var pages = Paginate(fields.Select(f => (f.Label, f.Texts.SelectMany(t => Font.Wrap(t.Text, ValueWidth).Select(row => t with { Text = row })).ToList())), perPage);
        return new Paper(LayoutVersion, pages.Count, pages.Select((lines, i) => new PaperPage(
            head.Title, string.Create(CultureInfo.InvariantCulture, $"第{head.VersionNumber}版"), nameLines, PaperTexts.Day(head.BirthDate), head.CopyText, head.RegistrationChangeText,
            head.CorrectionText, lines, null, null, string.Create(CultureInfo.InvariantCulture, $"{pages.Count}枚中{i + 1}枚目"))).ToList());
    }

    /// <summary>
    /// 段をページに分ける。長い欄は段で割り、次のページの最初の段の名前に「（続き）」を付ける。欄の名前が2段より長いときだけは、名前の途中で割らず次のページから始める
    /// （続きのページに名前の後ろ半分だけが出ると、何の欄か分からない）。
    /// </summary>
    private static List<List<PaperLine>> Paginate(IEnumerable<(string Label, List<PaperText> Rows)> fields, int perPage)
    {
        var pages = new List<List<PaperLine>> { new() };
        foreach (var (label, rows) in fields)
        {
            var labels = Font.Wrap(PaperTexts.OneLine(label), LabelWidth);
            if (labels.Count > 1 && pages[^1].Count > 0 && pages[^1].Count + labels.Count > perPage)
            {
                pages.Add([]);
            }

            for (var i = 0; i < Math.Max(labels.Count, rows.Count); i++)
            {
                if (pages[^1].Count == perPage)
                {
                    pages.Add([]);
                }

                var name = i < labels.Count ? labels[i] : pages[^1].Count == 0 ? ContinuedLabel(label) : string.Empty;
                var (text, isState) = i < rows.Count ? rows[i] : new PaperText(string.Empty, false);
                pages[^1].Add(new PaperLine(name, text, isState));
            }
        }

        return pages;
    }

    /// <summary>続きの欄の名前。名前が長ければ縮め、「（続き）」までを1段（12字）に収める。</summary>
    private static string ContinuedLabel(string label)
    {
        var text = PaperTexts.OneLine(label);
        var room = LabelWidth - Continued.Length;
        return (Font.Of(text) <= room * PaperTextWidth.Full ? text : Font.Wrap(text, room - 1)[0] + "…") + Continued;
    }
}

/// <summary>紙に刷る決まった文（documents.md 6.8）。文書の写しと記録の版で、同じ事実を違う文で書かないように、1か所に置く。</summary>
public static class PaperTexts
{
    /// <summary>日本の時刻（夏時間がない）。</summary>
    internal static readonly TimeSpan Japan = TimeSpan.FromHours(9);

    public const string SourceCorrected = "※出所が訂正された";
    public const string SourceVoided = "※出所が取消された";
    public const string SourceOfAnotherPatient = "※別の患者の値だった";
    public const string BlockedCorrection = "※取り込めていない訂正あり";

    /// <summary>写しの状態。<paramref name="latestVersion"/> は、この版が最新でないときの最新の版の番号。</summary>
    public static string CopyStatus(int? latestVersion, DateTimeOffset? cancelledAt)
    {
        var replaced = latestVersion is { } latest ? string.Create(CultureInfo.InvariantCulture, $"第{latest}版に置き換え") : null;
        return "写し　" + (cancelledAt is { } cancelled
            ? $"取消（{Slash(JapanDate(cancelled))}{(replaced is null ? string.Empty : $"。この版は{replaced}")}）"
            : replaced is null ? "最新" : $"訂正済み（{replaced}）");
    }

    /// <summary>確定の後に変わった登録の項目（値は刷らない）。どちらも変わっていなければ null。</summary>
    public static string? RegistrationChange(bool name, bool birthDate) => (name, birthDate) switch
    {
        (false, false) => null,
        (true, false) => "※確定の後に、氏名の登録が変わった",
        (false, true) => "※確定の後に、生年月日の登録が変わった",
        _ => "※確定の後に、氏名と生年月日の登録が変わった",
    };

    /// <summary>予診の単位の符号（UCUM）は、読む人の書き方に直す。検査会社の単位は届いたまま。</summary>
    public static string WithUnit(string value, string? unit) => unit switch
    {
        null or "" => value,
        "mm[Hg]" => value + " mmHg",
        "Cel" => value + " ℃",
        "/min" => value + " 回/分",
        _ => $"{value} {unit}",
    };

    public static string Collected(DateOnly on) => $"（{Slash(on)} 採取）";

    public static string Measured(DateTimeOffset at) => $"（{Slash(JapanDate(at))} 測定）";

    public static string Day(DateOnly date) => string.Create(CultureInfo.InvariantCulture, $"{date.Year}年{date.Month}月{date.Day}日");

    public static string Slash(DateOnly date) => date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);

    /// <summary>日時（日本の時刻、分まで）。</summary>
    public static string SlashTime(DateTimeOffset at) => at.ToOffset(Japan).ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);

    private static DateOnly JapanDate(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(Japan).DateTime);

    public static string OneLine(string text) => Printable(text, multiline: false);

    public static string ManyLines(string text) => Printable(text, multiline: true);

    /// <summary>
    /// ほかの所から写した値には、入口が違うと見えない文字が入りうる。制御文字と行の区切りは空白にし、書式の文字（並びを逆にする印など）は刷らない（字の幅を数えられず、行からはみ出すため）。
    /// </summary>
    private static string Printable(string text, bool multiline)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.Format:
                    break;
                case UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator when !(multiline && rune.Value == '\n'):
                    result.Append(' ');
                    break;
                default:
                    result.Append(rune.ToString());
                    break;
            }
        }

        return result.ToString();
    }
}
