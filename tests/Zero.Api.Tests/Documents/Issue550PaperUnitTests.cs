using Zero.Kernel.Identifiers;
using Zero.Kernel.Printing;
using Zero.Modules.Documents;
using Zero.Modules.Patients;

namespace Zero.Api.Tests.Documents;

/// <summary>紙の組み立てと見直しの時期の計算の、DB の要らない試験（#550 の C。docs/specs/documents.md 6.10・20.11・21節、22.4）。</summary>
[Trait("Issue", "550")]
public sealed class Issue550PaperUnitTests
{
    private static readonly Guid Patient = Guid.NewGuid();

    private static TemplateField Text(int no, string label) => new((short)no, $"t{no}", FieldKinds.Text, label, FieldRoles.General, false, null, null, null, [], []);

    /// <summary>文の欄だけの版を、欄ごとの段の数で組み立てる。</summary>
    private static Paper Compose(int[] rowsPerField, string name = "架空　太郎", int version = 1, PaperCopy? copy = null, string label = "架空の欄")
    {
        var template = new TemplateVersion(Guid.NewGuid(), Guid.NewGuid(), 1, "架空の紹介状", Guid.NewGuid(), [.. rowsPerField.Select((_, i) => Text(i + 1, label))]);
        var row = new VersionRow(Guid.NewGuid(), Guid.NewGuid(), Patient, version, template.Id, 1, Guid.NewGuid(), DateTimeOffset.UnixEpoch, 1, Guid.NewGuid(), null, null, null, null, 1, null,
            "架空 一郎", 1);
        var content = new ContentRows([.. rowsPerField.Select((n, i) => new FieldRow((short)(i + 1), FieldKinds.Text, new string('字', n * DocumentPaper.ValueWidth)))], [], []);
        var identity = new PatientMatchIdentity(new PatientId(Patient), default, name, "カクウ　タロウ", new DateOnly(1958, 3, 14), Sex.Female, 1, default);
        return DocumentPaper.Compose(new PaperInput(template, row, content, identity, null, null, new DateOnly(2026, 12, 17)), copy);
    }

    private static PaperCopy Copy(string? registration = null) => new("写し　最新", registration, new Dictionary<SourceRef, SourceFacts>(), []);

    /// <summary>10枚の上限の境。1枚は40段で、ちょうど400段は10枚、1段増えると11枚。</summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    public void DOC12_the_page_limit_counts_the_real_pages_at_the_boundary()
    {
        Assert.Equal(DocumentPaper.MaxPages, Compose([400]).PageCount);
        Assert.Equal(DocumentPaper.MaxPages + 1, Compose([400, 1]).PageCount);
        Assert.Equal(DocumentPaper.MaxPages, Compose([.. Enumerable.Repeat(1, 400)]).PageCount);
    }

    /// <summary>頭が 32mm を超えた分だけ、本文の段を減らす（20.11 の数）。氏名が2行でも、渡すための紙は40段。</summary>
    [Theory]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    [InlineData(1, 1, false, false, 40)]
    [InlineData(1, 2, false, false, 40)]
    [InlineData(2, 2, false, false, 40)]
    [InlineData(1, 2, true, false, 40)]
    [InlineData(2, 2, true, false, 39)]
    [InlineData(1, 2, true, true, 39)]
    [InlineData(2, 2, true, true, 38)]
    public void DOC19_HZ590_a_taller_header_takes_lines_from_the_body_instead_of_cutting_it(int nameLines, int version, bool copy, bool registration, int perPage)
    {
        var name = nameLines == 1 ? "架空　太郎" : new string('長', DocumentPaper.NameWidth + 1);
        var paper = Compose([100], name, version, copy ? Copy(registration ? "※確定の後に、氏名の登録が変わった" : null) : null);

        Assert.Equal(nameLines, paper.Pages[0].PatientNameLines.Count);
        Assert.Equal(name, string.Concat(paper.Pages[0].PatientNameLines));
        Assert.Equal(perPage, paper.Pages[0].Lines.Count);
        Assert.Equal(100, paper.Pages.Sum(p => p.Lines.Count));
    }

    /// <summary>続きの欄の名前は、長くても12字に収め、「（続き）」を落とさない。名前が2段以上の欄は、名前の途中でページを分けない。</summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    public void DOC18_HZ590_a_field_that_continues_is_named_on_the_next_page_and_a_long_name_is_never_split_between_pages()
    {
        const string label = "この欄の名前は六十字まで入るので折り返して五段になることがある架空のとても長い名前の見本でありますから";
        var pages = Compose([38, 45], label: label).Pages;

        var labels = pages.SelectMany(p => p.Lines).Select(l => l.Label).ToList();
        Assert.All(labels, l => Assert.True(DocumentPaper.Font.Of(l) <= DocumentPaper.LabelWidth * PaperTextWidth.Full, l));
        Assert.EndsWith("（続き）", pages[^1].Lines[0].Label, StringComparison.Ordinal);
        Assert.Equal(label, string.Concat(pages[1].Lines.Take(5).Select(l => l.Label))); // 1枚目の残りの2段に、名前の頭だけを置かない
        Assert.Equal(38 + 45, pages.SelectMany(p => p.Lines).Count(l => l.Text.Length > 0));
    }

    /// <summary>行を割っても字が落ちず、どの段も幅に収まる。異体字の印や濁点の結合文字を、字から切り離さない。</summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    public void DOC18_wrapping_keeps_every_character_and_does_not_separate_a_variation_selector_from_its_character()
    {
        var kanji = "葛\U000E0100";
        var text = string.Concat(Enumerable.Repeat($"{kanji}MW@%7.4 ﾊﾞｲﾀﾙか\u3099", 30));

        var rows = DocumentPaper.Font.Wrap(text, DocumentPaper.ValueWidth);

        Assert.Equal(text, string.Concat(rows));
        Assert.All(rows, r => Assert.True(DocumentPaper.Font.Of(r) <= DocumentPaper.ValueWidth * PaperTextWidth.Full));
        Assert.All(rows, r => Assert.False(r.StartsWith("\U000E0100", StringComparison.Ordinal) || r.StartsWith('\u3099')));
        Assert.Equal(["", ""], DocumentPaper.Font.Wrap("\n", 5));
    }

    /// <summary>
    /// ほかの所から写した値の見えない文字（文字の並びを逆にする印・改行）は、紙に刷らない（21節）。処方の文の改行は残す。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    public void DOC18_invisible_characters_of_a_copied_name_are_not_printed()
    {
        var name = Compose([1], name: "架空\u202E　太\n郎").Pages[0].PatientNameLines;
        Assert.Equal("架空　太 郎", string.Concat(name));
    }

    /// <summary>処方箋の字の幅は、共用の部品に移しても変わらない（半角を1、全角を2）。</summary>
    [Fact]
    [Trait("Req", "REQ-403-2")]
    public void PS47_the_width_of_the_slip_text_is_unchanged_by_the_shared_component()
    {
        Assert.Equal(1 + 2 + 1 + 2, Zero.Modules.Orders.PrescriptionSlipComposer.HalfWidths("A字ｱ—"));
        Assert.Equal(0, Zero.Modules.Orders.PrescriptionSlipComposer.HalfWidths(""));
    }

    // ---------- 見直しの時期（6.10） ----------

    [Theory]
    [Trait("Req", "REQ-333")]
    [Trait("Hazard", "HZ-595")]
    [InlineData("2026-10-31", "2027-02-27", 3, 27)] // 4か月後は2月の末日。その前の日は3か月（1/31）と27日
    [InlineData("2026-10-31", "2027-02-28", 4, 0)]
    [InlineData("2026-10-31", "2027-03-01", 4, 1)]
    [InlineData("2027-10-31", "2028-02-28", 3, 28)] // うるう年
    [InlineData("2027-10-31", "2028-02-29", 4, 0)]
    [InlineData("2026-01-31", "2026-03-01", 1, 1)]
    [InlineData("2026-12-17", "2026-12-17", 0, 0)]
    [InlineData("2025-12-18", "2026-12-17", 11, 29)]
    public void DOC22_HZ595_the_elapsed_time_follows_the_calendar_at_the_end_of_a_month(string handed, string today, int months, int days)
    {
        var (from, to) = (DateOnly.Parse(handed, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal((months, days), CarePlanReview.Elapsed(from, to));
        Assert.Equal(months >= 4, CarePlanReview.IsDue(from, to, 4));
    }
}
