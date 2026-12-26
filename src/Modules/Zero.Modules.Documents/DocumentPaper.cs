using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Zero.Kernel.Printing;
using Zero.Modules.Access;
using Zero.Modules.Patients;

namespace Zero.Modules.Documents;

/// <summary>紙の本文の1段（6.8 の「紙の応答の形」）。<paramref name="IsState"/> は、写しの欄の状態の段。</summary>
internal sealed record PaperLine(string Label, string Text, bool IsState);

internal sealed record PaperPage(
    string Title, string VersionText, IReadOnlyList<string> PatientNameLines, string BirthDateText, string? CopyText, string? RegistrationChangeText, string? CorrectionText,
    IReadOnlyList<PaperLine> Lines, string? ReferenceText, string? IssuedText, string PageText);

/// <summary>組み立てた紙。文字は刷るとおりの文で、画面は並べるだけ。<see cref="ToString"/> は中身を出さない。</summary>
internal sealed record Paper(int LayoutVersion, int PageCount, IReadOnlyList<PaperPage> Pages)
{
    public override string ToString() => $"Paper({PageCount})";

    /// <summary>刷った紙の足（文書の番号・出力日時）を入れる。</summary>
    public Paper Issued(Guid document, int printNumber, DateTimeOffset at) => this with
    {
        Pages = Pages.Select(p => p with
        {
            ReferenceText = ReferenceOf(document, printNumber),
            IssuedText = string.Create(CultureInfo.InvariantCulture, $"出力 {DocumentHttp.JapanTime(at):yyyy/MM/dd HH:mm}"),
        }).ToList(),
    };

    /// <summary>
    /// 文書の番号（6.8）：ID の先頭8文字・末尾4文字・印刷の番号。ID の先頭は作った時刻なので、約65秒の間に作った別の患者の文書と同じになる。乱数の末尾を足して見分ける。
    /// </summary>
    internal static string ReferenceOf(Guid document, int printNumber) =>
        string.Create(CultureInfo.InvariantCulture, $"{document.ToString("D")[..8].ToUpperInvariant()}-{document.ToString("D")[^4..].ToUpperInvariant()}-{printNumber}");

    private static readonly JsonSerializerOptions HashOptions = new(JsonSerializerDefaults.Web);

    /// <summary>刷った中身の要約値（5.6）。患者の値から作るので、応答・ログ・409 に出さない。</summary>
    public byte[] Hash() => SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, HashOptions));
}

/// <summary>紙の材料：確定した版と、その時点の患者・医療機関の値。今の値は入れない。</summary>
/// <param name="AgeOn">年齢を数える日（記入日。記入日の欄がない様式では、第1版を確定した日。6.5）。</param>
internal sealed record PaperInput(
    TemplateVersion Template, VersionRow Version, ContentRows Content, PatientMatchIdentity Identity, string? Address, FacilityProfile? Facility, DateOnly AgeOn);

/// <summary>写しだけに刷るもの：版の状態、登録の変化、欄の状態（6.8）。渡すための紙には作らない。</summary>
internal sealed record PaperCopy(string CopyText, string? RegistrationChangeText, IReadOnlyDictionary<SourceRef, SourceFacts> States, IReadOnlyCollection<Notice> Notices);

/// <summary>
/// 紙を組み立てる部品（documents.md 6.8・20.11）。印刷・送り直し・文書の読み・確定の枚数の上限が、どれもここを通る。字の割り方・段の数を変えたら <see cref="LayoutVersion"/> を上げる。
/// </summary>
internal static class DocumentPaper
{
    /// <summary>紙の型の番号。</summary>
    public const int LayoutVersion = 1;

    /// <summary>確定できる枚数の上限（6.5 の5）。印刷では見ない（確定した文書が刷れない行き止まりを作らない）。</summary>
    public const int MaxPages = 10;

    internal const int LinesPerPage = 40;
    internal const int LabelWidth = 12;
    internal const int ValueWidth = 34;

    /// <summary>氏名の1行の字の数（13pt）。後ろに「様　生年月日 …」が続くので、紙の幅（39字）から引いてある。</summary>
    internal const int NameWidth = 27;

    // 段と頭の高さ（0.01mm の単位）。
    private const int LineHeight = 550;
    private const int HeaderHeight = 3200;
    private const int TitleHeight = 825;
    private const int NameHeight = 825;
    private const int CopyHeight = 630;

    private const string Continued = "（続き）";

    /// <summary>
    /// 文書の紙の字の幅。折り返さない紙なので、測った幅（数字 0.60・大文字 0.66・% 0.70・M と W 0.82）より広めに、半角は 0.7、広い英字・% と半角カナは1と数える（20.11）。
    /// </summary>
    internal static readonly PaperTextWidth Font = new(7, "MWmw@%" + string.Concat(Enumerable.Range(0xFF61, 0xFF9F - 0xFF61 + 1).Select(c => (char)c)));

    public static Paper Compose(PaperInput input, PaperCopy? copy)
    {
        var version = input.Version;
        var nameLines = Font.Wrap(OneLine(input.Identity.Name), NameWidth);
        var correction = version.Number == 1 ? null : string.Create(CultureInfo.InvariantCulture, $"訂正版。この文書の前の版（第{version.Number - 1}版まで）は使用しないでください。");
        var height = TitleHeight + (nameLines.Count * NameHeight) + (copy is null ? 0 : CopyHeight) + (correction is null ? 0 : LineHeight)
            + (copy?.RegistrationChangeText is null ? 0 : LineHeight);
        var perPage = LinesPerPage - ((Math.Max(height - HeaderHeight, 0) + LineHeight - 1) / LineHeight);
        var pages = Paginate(input.Template.Fields.Where(f => f.Kind != FieldKinds.PatientIdentity).Select(f => (f.Label, Rows: RowsOf(input, f, copy))), perPage);
        return new Paper(LayoutVersion, pages.Count, pages.Select((lines, i) => new PaperPage(
            input.Template.Title, VersionText(version.Number), nameLines, Day(input.Identity.BirthDate), copy?.CopyText, copy?.RegistrationChangeText, correction, lines, null, null,
            string.Create(CultureInfo.InvariantCulture, $"{pages.Count}枚中{i + 1}枚目"))).ToList());
    }

    private static string VersionText(int number) => string.Create(CultureInfo.InvariantCulture, $"第{number}版");

    /// <summary>
    /// 段をページに分ける。長い欄は段で割り、次のページの最初の段の名前に「（続き）」を付ける。欄の名前が2段より長いときだけは、名前の途中で割らず次のページから始める
    /// （続きのページに名前の後ろ半分だけが出ると、何の欄か分からない）。
    /// </summary>
    internal static List<List<PaperLine>> Paginate(IEnumerable<(string Label, List<(string Text, bool IsState)> Rows)> fields, int perPage)
    {
        var pages = new List<List<PaperLine>> { new() };
        foreach (var (label, rows) in fields)
        {
            var labels = Font.Wrap(OneLine(label), LabelWidth);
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
                var (text, isState) = i < rows.Count ? rows[i] : (string.Empty, false);
                pages[^1].Add(new PaperLine(name, text, isState));
            }
        }

        return pages;
    }

    /// <summary>続きの欄の名前。名前が長ければ縮め、「（続き）」までを1段（12字）に収める。</summary>
    private static string ContinuedLabel(string label)
    {
        var text = OneLine(label);
        var room = LabelWidth - Continued.Length;
        return (Font.Of(text) <= room * PaperTextWidth.Full ? text : Font.Wrap(text, room - 1)[0] + "…") + Continued;
    }

    private static List<(string Text, bool IsState)> RowsOf(PaperInput input, TemplateField field, PaperCopy? copy)
    {
        var row = input.Content.Field(field.No);
        var sources = input.Content.SourcesOf(field.No).ToList();
        var rows = new List<(string, bool)>();
        void Text(string text) => rows.AddRange(Font.Wrap(text, ValueWidth).Select(t => (t, false)));
        void States(IEnumerable<string> states) => rows.AddRange(states.SelectMany(s => Font.Wrap(s, ValueWidth)).Select(t => (t, true)));
        if (FieldKinds.IsList(field.Kind))
        {
            foreach (var source in sources)
            {
                Text(source.Copy.Text is { } text ? ManyLines(text) : OneLine(ListItem(source.Copy)));
                States(SourceStatesOf(copy, source));
            }
        }
        else
        {
            Text(field.Kind switch
            {
                FieldKinds.Text => ManyLines(row.Text ?? string.Empty),
                FieldKinds.EntryDate => input.Version.EntryDate is { } on ? Day(on) : string.Empty,
                FieldKinds.PlanRound => input.Version.RoundKind switch
                {
                    PlanRounds.Initial => "初回",
                    PlanRounds.Continuation => string.Create(CultureInfo.InvariantCulture, $"継続（{input.Version.RoundNumber}回目）"),
                    _ => string.Empty,
                },
                FieldKinds.UnderstoodCheck => Box(row.Checked == true) + "患者が内容を理解したことを医師が確かめた",
                "patient_sex" => input.Identity.Sex switch { Sex.Male => "男", Sex.Female => "女", Sex.Other => "その他", _ => "不明" },
                "patient_age" => string.Create(CultureInfo.InvariantCulture, $"{Age(input.Identity.BirthDate, input.AgeOn)}歳"),
                "patient_number" => input.Identity.PatientNumber.ToString()!,
                "patient_address" => OneLine(input.Address ?? string.Empty),
                "physician" => OneLine(input.Version.PhysicianName),
                FieldKinds.Facility => input.Facility is { } f ? OneLine($"{f.Name}　{f.Address}" + (f.Phone is null ? string.Empty : $"　電話 {f.Phone}")) : string.Empty,

                // 署名欄は書くための空き（2段）。
                "patient_signature" => "\n",
                _ when FieldKinds.IsChoice(field.Kind) => OneLine(string.Join('　', field.Choices.Select(c =>
                    Box(input.Content.Choices.Any(s => s.FieldNo == field.No && s.ChoiceNo == c.No && s.Selected)) + c.Label))),
                _ => OneLine(ValueText(field, row, sources.SingleOrDefault())),
            });
            States(sources.SelectMany(s => SourceStatesOf(copy, s)));
        }

        if (copy is not null)
        {
            // 写した元の変化は、順にたどった先（2つ前の計画など）も含む。文は種類ごとに1段。
            States(copy.Notices.Where(n => n.FieldNo == field.No).Select(n => n.Kind).Distinct().Order(StringComparer.Ordinal).Select(kind => kind switch
            {
                NoticeKinds.CopiedCancelled => "※写した元が取消された",
                NoticeKinds.CopiedSuperseded => "※写した元が訂正された",
                _ => null,
            }).OfType<string>());
        }

        return rows;
    }

    private static string Box(bool on) => on ? "■" : "□";

    /// <summary>
    /// 値の欄。差し込みのままの値には出所の日付、手で直した・手で入れた値には医師が入れた日付だけを刷る（手で直した値に、検査会社がその日に報告した値と読める日付を付けない。HZ-597）。
    /// </summary>
    private static string ValueText(TemplateField field, FieldRow row, SourceRow? source)
    {
        if (row.Value is null)
        {
            return string.Empty;
        }

        var date = source is not null && !DocumentReader.IsEdited(row, source) ? DateOf(source.Copy) : row.ValueDate is { } on ? $"（{Slash(on)}）" : "（日付なし）";
        return WithUnit(row.Value + (row.Value2 is null ? string.Empty : "/" + row.Value2), field.Unit) + date;
    }

    /// <summary>一覧の検査結果・測定の1件。血圧の組は、上と下で項目の名前が違うので「血圧」と刷る。</summary>
    private static string ListItem(SourceCopy copy) =>
        $"{(copy.Ref.Id2 is null ? copy.ItemName : "血圧")} {WithUnit(copy.Value + (copy.Value2 is null ? string.Empty : "/" + copy.Value2), copy.Unit)}{DateOf(copy)}";

    private static string DateOf(SourceCopy copy) => copy.CollectedOn is { } collected ? $"（{Slash(collected)} 採取）"
        : copy.MeasuredAt is { } measured ? $"（{Slash(DocumentHttp.JapanDate(measured))} 測定）" : "（日付なし）";

    /// <summary>予診の単位の符号（UCUM）は、読む人の書き方に直す。検査会社の単位は届いたまま。</summary>
    private static string WithUnit(string value, string? unit) => unit switch
    {
        null or "" => value,
        "mm[Hg]" => value + " mmHg",
        "Cel" => value + " ℃",
        "/min" => value + " 回/分",
        _ => $"{value} {unit}",
    };

    private static IEnumerable<string> SourceStatesOf(PaperCopy? copy, SourceRow source)
    {
        if (copy is null)
        {
            yield break;
        }

        var state = copy.States[source.Copy.Ref];
        var text = state.Code switch
        {
            SourceStateCodes.Superseded => state.CorrectedSince ? "※出所が訂正された" : "※新しい版に変わった",
            SourceStateCodes.Withdrawn => "※出所が取消された",
            SourceStateCodes.Unlinked => "※別の患者の値だった",
            _ => null,
        };
        if (text is not null)
        {
            yield return text;
        }

        if (state.BlockedRejectionId is not null && state.Code is SourceStateCodes.Current or SourceStateCodes.Superseded)
        {
            yield return "※取り込めていない訂正あり";
        }
    }

    internal static int Age(DateOnly birth, DateOnly on) => on.Year - birth.Year - (birth.AddYears(on.Year - birth.Year) > on ? 1 : 0);

    private static string Day(DateOnly date) => string.Create(CultureInfo.InvariantCulture, $"{date.Year}年{date.Month}月{date.Day}日");

    internal static string Slash(DateOnly date) => date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);

    private static string OneLine(string text) => Printable(text, multiline: false);

    private static string ManyLines(string text) => Printable(text, multiline: true);

    /// <summary>
    /// ほかの所から写した値には、入口が違うと見えない文字が入りうる。制御文字と行の区切りは空白にし、書式の文字（並びを逆にする印など）は刷らない（字の幅を数えられず、行からはみ出すため）。
    /// </summary>
    private static string Printable(string text, bool multiline)
    {
        if (DocumentText.IsAllowed(text, multiline))
        {
            return text;
        }

        var result = new StringBuilder();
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
