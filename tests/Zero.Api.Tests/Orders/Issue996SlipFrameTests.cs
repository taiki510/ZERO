using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Modules.Orders;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 紙の枠に収まる量（docs/specs/prescription-slips.md 6.7・17.7、#996。PR #1082 の臨床安全 S1・コード M1）。
/// 段の数え方はここで、数えたとおりに割った紙が本当に枠に入るかは、同じ場面（web/e2e/support/slipScenes.json）を通し試験の PS-44 が本物のブラウザで測る。
/// </summary>
[Trait("Req", "REQ-511-2")]
[Trait("Hazard", "HZ-563")]
[Trait("Issue", "996")]
public sealed class Issue996SlipFrameTests
{
    private static readonly SlipFacilityText ShortFacility = new("架空内科クリニック", "架空県架空市架空町1-1", "000-0000-0000", "99", "1", "0000000");
    private static readonly SlipPrescriberText Doctor = new("架空　一郎", "seal");
    private static readonly SlipMainInsuranceText Main = new("06139999", "架空12", "3456", "01");

    private static string Wide(int count) => new('架', count);

    /// <summary>1段ずつの上限の字数をすべて使った行（薬名20字＋番号・分量15字・用法及び用量32字）。2段。</summary>
    private static SlipLineInput FullLine(int lineNo, string? drugName = null, string note = "")
    {
        Assert.True(DoseUnitCode.TryParse("tablet", out var unit));
        var amount = DoseAmount.Parse("1", 0).Amount ?? throw new InvalidOperationException("量を読めない");
        return new SlipLineInput(
            lineNo, drugName ?? Wide(20), "oral", new UniformDose(new DoseQuantity(amount, unit, DosePer.Once, DoseSubstance.Product)), 0, Wide(6), null, "", Wide(14), 3, "days", 28, note);
    }

    private static SlipInput Input(
        int issueNumber, IReadOnlyList<SlipLineInput> lines, string name = "架空　春子", SlipFacilityText? facility = null, SlipPrescriberText? prescriber = null,
        SlipInsuranceText? insurance = null, IReadOnlyList<string>? remarks = null) =>
        new(issueNumber, new DateOnly(2026, 12, 17), issueNumber == 1 ? null : new SlipReissueInput("lost", false, $"3F9A21C0-{issueNumber - 1}"),
            new SlipPatientInput("101", name, new DateOnly(1958, 12, 14), "female", "insured"), insurance ?? new SlipInsuranceText(Main, []), facility ?? ShortFacility,
            prescriber ?? Doctor, lines, remarks ?? []);

    private static SlipLineInput[] Lines(int count) => [.. Enumerable.Range(1, count).Select(n => FullLine(n))];

    private static int Excess(SlipInput input)
    {
        var draft = PrescriptionSlipComposer.Compose(input);
        return PrescriptionSlipComposer.ExcessRows(draft.Patient, draft.Insurance, draft.Facility, draft.Prescriber, draft.Reissue?.Remark, draft.Remarks);
    }

    public static TheoryData<string, int> Cells => new()
    {
        { "ふつうの値", 0 },
        { "ふつうの再発行（見出しは段に数えない）", 0 },
        { "記号・番号 20字", 0 },
        { "記号・番号 20字と半角1字", 1 },
        { "第1公費の受給者番号 半角41字", 1 },
        { "記号・番号と受給者番号が同じ行で3段ずつ", 1 },
        { "保険者番号 半角21字", 1 },
        { "公費負担者番号と保険者番号が同じ行で2段ずつ", 1 },
        { "電話番号 半角40字", 0 },
        { "電話番号 半角41字", 1 },
        { "医師の氏名 22字", 0 },
        { "医師の氏名 23字", 1 },
        { "署名（氏名は刷らない）", 0 },
        { "第2公費の番号 半角30字", 0 },
        { "第2公費の番号 半角31字", 1 },
        { "所在地3段と氏名2段は足す", 2 },
        { "別々の行の欄は足す（記号・番号3段と医師の氏名3段）", 2 },
    };

    [Theory]
    [MemberData(nameof(Cells))]
    public void PS47_every_cell_that_can_grow_is_counted_and_cells_in_the_same_row_are_counted_once(string cell, int expected)
    {
        // 記号・番号：間の「・」1字を足して数える（枝番なし）
        SlipInsuranceText Member(string symbol, string number, string? recipient = null) =>
            new(new SlipMainInsuranceText("06139999", symbol, number, null), recipient is null ? [] : [new SlipPublicExpenseText("54136015", recipient)]);
        SlipInsuranceText Second(int digits) => new(Main, [new SlipPublicExpenseText("54136015", "9999996"), new SlipPublicExpenseText("21136015", new string('9', digits - 8))]);
        var input = cell switch
        {
            "ふつうの値" => Input(1, Lines(1)),
            "ふつうの再発行（見出しは段に数えない）" => Input(12, Lines(1)),
            "記号・番号 20字" => Input(1, Lines(1), insurance: Member(Wide(9), Wide(10))),
            "記号・番号 20字と半角1字" => Input(1, Lines(1), insurance: Member(Wide(9), Wide(10) + "1")),
            "第1公費の受給者番号 半角41字" => Input(1, Lines(1), insurance: Member("1", "2", new string('9', 41))),
            "記号・番号と受給者番号が同じ行で3段ずつ" => Input(1, Lines(1), insurance: Member(Wide(10), Wide(10), new string('9', 41))),
            "保険者番号 半角21字" => Input(1, Lines(1), insurance: new SlipInsuranceText(Main with { InsurerNumber = new string('0', 21) }, [])),
            "公費負担者番号と保険者番号が同じ行で2段ずつ" =>
                Input(1, Lines(1), insurance: new SlipInsuranceText(Main with { InsurerNumber = new string('0', 21) }, [new SlipPublicExpenseText(new string('5', 21), "9999996")])),
            "電話番号 半角40字" => Input(1, Lines(1), facility: ShortFacility with { Phone = new string('0', 40) }),
            "電話番号 半角41字" => Input(1, Lines(1), facility: ShortFacility with { Phone = new string('0', 41) }),
            "医師の氏名 22字" => Input(1, Lines(1), prescriber: new SlipPrescriberText(Wide(22), "seal")),
            "医師の氏名 23字" => Input(1, Lines(1), prescriber: new SlipPrescriberText(Wide(23), "seal")),
            "署名（氏名は刷らない）" => Input(1, Lines(1), prescriber: new SlipPrescriberText(null, "signature")),
            "第2公費の番号 半角30字" => Input(1, Lines(1), insurance: Second(30)),
            "第2公費の番号 半角31字" => Input(1, Lines(1), insurance: Second(31)),
            "所在地3段と氏名2段は足す" => Input(1, Lines(1), name: Wide(8), facility: ShortFacility with { Address = Wide(35), Name = Wide(10) }),
            "別々の行の欄は足す（記号・番号3段と医師の氏名3段）" => Input(1, Lines(1), insurance: Member(Wide(10), Wide(10)), prescriber: new SlipPrescriberText(Wide(23), "seal")),
            _ => throw new ArgumentOutOfRangeException(nameof(cell), cell, null),
        };
        Assert.Equal(expected, Excess(input));
    }

    [Fact]
    public void PS47_a_long_doctor_name_takes_a_row_from_the_page_so_the_seventh_line_moves_to_the_next_sheet()
    {
        static string Layout(SlipInput input) => string.Join('|', PrescriptionSlipComposer.Compose(input).Pages.Select(p => p.Lines.Count));
        Assert.Equal("7", Layout(Input(2, Lines(7))));
        Assert.Equal("6|1", Layout(Input(2, Lines(7), prescriber: new SlipPrescriberText(Wide(23), "seal"))));
    }

    /// <summary>通し試験の PS-44 が測る場面。どの行・欄も、数え方の上限の字数まで詰める。</summary>
    private static readonly (string Id, string Title, string Layout, SlipInput Input)[] Scenes =
    [
        ("first-7", "初回・7行", "7", Input(1, Lines(7))),
        ("reissue-7", "ふつうの再発行（第12回）・短い所在地・7行", "7", Input(12, Lines(7))),
        ("reissue-long-facility", "再発行・所在地と名称が5段・公費2つ・5行", "5", Input(2, Lines(5), facility: ShortFacility with { Address = Wide(55), Name = Wide(20) },
            insurance: new SlipInsuranceText(Main, [new SlipPublicExpenseText("54136015", "9999996"), new SlipPublicExpenseText("21136015", "9999996")]))),
        ("reissue-long-names", "再発行・長い氏名と医師名と記号・番号と電話番号・5行", "5", Input(2, Lines(5), name: Wide(20), prescriber: new SlipPrescriberText(Wide(22), "seal"),
            facility: ShortFacility with { Phone = new string('0', 40) }, insurance: new SlipInsuranceText(new SlipMainInsuranceText("06139999", Wide(12), Wide(12), "01"), []))),
        ("reissue-two-sheets", "再発行・2枚（7行と6行。10行目以降を含む）", "7|6", Input(3, Lines(13))),
        ("longest-line-second-sheet", "再発行・13段の行（薬名200字と補足）が2枚目", "1|1", Input(2, [FullLine(1), FullLine(2, Wide(200), Wide(59))])),
        ("signature", "再発行・署名（氏名を刷らない）・7行", "7", Input(2, Lines(7), prescriber: new SlipPrescriberText(null, "signature"))),
        ("everything-longest", "再発行・氏名20字と所在地5段と備考3件（超過11段。容量は1行だけ）", "1", Input(2, Lines(1), name: Wide(20),
            facility: ShortFacility with { Address = Wide(55), Name = Wide(20) }, remarks: [Wide(64), Wide(64), Wide(64)])),
    ];

    private static string ScenesPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない"), "web", "e2e", "support", "slipScenes.json");
    }

    [Fact]
    [Trait("Hazard", "HZ-562")]
    public void PS44_the_scenes_measured_in_the_browser_are_exactly_what_this_server_would_print()
    {
        var slipId = Guid.Parse("3f9a21c0-0000-4000-8000-000000000000");
        var actual = new JsonArray();
        foreach (var (id, title, layout, input) in Scenes)
        {
            var draft = PrescriptionSlipComposer.Compose(input);
            Assert.Empty(draft.Blockers);
            Assert.Equal((id, layout), (id, string.Join('|', draft.Pages.Select(p => p.Lines.Count))));
            actual.Add(new JsonObject { ["id"] = id, ["title"] = title, ["document"] = JsonNode.Parse(SlipDocumentJson.Serialize(draft.ToDocument(slipId, input.IssueNumber))) });
        }

        // 食い違ったら、今のサーバーの中身を書き出したファイルを見て、場面のファイルを差し替える（数え方を変えたときは、差し替えた後に通し試験の PS-44 で測り直す）
        var written = Path.Combine(AppContext.BaseDirectory, "slipScenes.actual.json");
        File.WriteAllText(written, actual.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");
        var path = ScenesPath();
        Assert.True(
            File.Exists(path) && JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(path)), actual),
            $"web/e2e/support/slipScenes.json が、サーバーが作る中身と違う。今の中身：{written}");
    }
}
