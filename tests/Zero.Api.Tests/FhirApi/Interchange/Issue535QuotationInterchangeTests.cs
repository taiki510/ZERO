using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Records;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// O欄への引用（#535）の FHIR の往復変換での扱い（docs/specs/record-quotations.md 6.5 の FHIR の行、fhir-interchange.md 5.3・5.4）。
/// 受入テスト（PR #1006）にない振る舞いなので、開発担当が足した試験。引用の今の状態（訂正・取消）を出さないこと（HZ-183。本番前に決める）は、決めが変わる見込みなので固定しない。
/// </summary>
[Trait("Issue", "535")]
public sealed class Issue535QuotationInterchangeTests : Issue535QuotationTestBase
{
    private static readonly string[] SoapTitles = ["S", "O", "A", "P"];

    [Fact]
    [Trait("Req", "REQ-303")]
    [Trait("Hazard", "HZ-311")]
    public async Task HZ311_quotes_follow_the_objective_text_in_order_and_a_voided_record_gives_out_no_quote()
    {
        var q = await QSetupAsync();

        // P1：確定した記録に、予診の体重と検査結果を引用する
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"));
        var weight = await MeasuredAsync(pre, Weight);
        var lab = await LabValueAsync(await LabAsync(q, "F-1", person: 1, hba1c: "7.40"));
        var (draft, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1), weight, lab);
        var version = await FinalizeOkAsync(q.Doctor, draft);

        // P1'：検査結果を引用した記録を確定し、取り違えとして取消す
        var theirLab = await LabValueAsync(await LabAsync(q, "F-2", person: 2, hba1c: "8.30"));
        var (theirDraft, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P2, q.E2), theirLab);
        var theirVersion = await FinalizeOkAsync(q.Doctor, theirDraft);
        await VoidRecordAsync(q.Doctor, theirDraft, theirVersion);

        var weightRow = await QuoteRowAsync(VersionTable, weight.Id, version);
        var labRow = await QuoteRowAsync(VersionTable, lab.Id, version);
        var theirRow = await QuoteRowAsync(VersionTable, theirLab.Id, theirVersion);
        var measuredAt = DateTimeOffset.Parse((string)weightRow["measured_at"]!, CultureInfo.InvariantCulture).ToOffset(TimeSpan.FromHours(9));

        var parent = Directory.CreateTempSubdirectory("zero-fhir-535-");
        try
        {
            var folder = Path.Combine(parent.FullName, "out");
            var (exit, output) = await TenantExportTestBase.RunAsync(Root.Database, "", "--export-fhir", q.S.Tenant.Code, folder);
            Assert.True(exit == 0, output);

            // 医師の文の後に、引用した順に1件1行。職員は ID で示し、氏名と検査会社の名前を出さない
            var objective = TextOf(DocumentOf(folder, q.P1, draft.RecordId), "O");
            Assert.Equal(
                [
                    "架空の所見",
                    $"引用：{Quoted(weightRow)}（測定 {measuredAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}、記録 Practitioner/{q.NurseStaff.StaffId:D}）",
                    $"引用：{Quoted(labRow)}（採取 {(string)labRow["collected_on"]!}）",
                ],
                objective!.Split('\n'));
            Assert.Contains("58.4", objective, StringComparison.Ordinal); // 場面の前提：引用した値そのもの
            Assert.Contains("7.40", objective, StringComparison.Ordinal);

            // 取消した記録は本文ごと出さないので、引用の文も出ない。どの患者のどの欄にも現れない
            var voided = DocumentOf(folder, q.P2, theirDraft.RecordId);
            Assert.Equal("entered-in-error", (string?)voided["status"]);
            Assert.All(voided["content"]!.AsArray(), c => Assert.Null(c!["attachment"]!["data"]));
            Assert.Contains("8.30", Quoted(theirRow), StringComparison.Ordinal);
            var texts = AllTexts(folder);
            Assert.Contains(texts, t => t.Contains(Quoted(labRow), StringComparison.Ordinal)); // 対照：同じ集め方で、取消していない引用は見つかる
            Assert.DoesNotContain(texts, t => t.Contains(Quoted(theirRow), StringComparison.Ordinal));
        }
        finally
        {
            parent.Delete(recursive: true);
        }
    }

    /// <summary>引用の文の「項目の名前 値 単位」の部分（DB の保存の形から作る）。</summary>
    private static string Quoted(JsonObject row) => $"{(string)row["item_name"]!} {(string)row["value_text"]!} {(string)row["unit"]!}";

    private static JsonNode DocumentOf(string folder, string patientId, string recordId) =>
        JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(folder, "bundles", $"{Guid.Parse(patientId):D}.json")))!["entry"]!.AsArray().Select(e => e!["resource"]!)
            .Single(r => (string?)r["resourceType"] == "DocumentReference" && (string?)r["id"] == recordId);

    private static string? TextOf(JsonNode document, string title) =>
        document["content"]!.AsArray().Select(c => c!["attachment"]!).Single(a => (string?)a["title"] == title)["data"] is { } data
            ? Encoding.UTF8.GetString(Convert.FromBase64String((string)data!))
            : null;

    /// <summary>全部のファイルの生の本文と、添付の本文（base64 を戻したもの）。</summary>
    private static List<string> AllTexts(string folder)
    {
        var texts = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            texts.Add(System.IO.File.ReadAllText(file));
            if (Path.GetFileName(Path.GetDirectoryName(file)) != "bundles") continue;
            foreach (var resource in JsonNode.Parse(texts[^1])!["entry"]!.AsArray().Select(e => e!["resource"]!).Where(r => (string?)r["resourceType"] == "DocumentReference"))
                texts.AddRange(SoapTitles.Select(t => TextOf(resource, t)).OfType<string>());
        }

        return texts;
    }
}
