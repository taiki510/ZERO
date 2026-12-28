using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 前の受診の読みが返す引用（#1364、リスクA。record-history.md 7.2・7.8、7.11 の PV-18）：値は確定した時の写しのまま、出所の状態は今のもの。
/// 引用は O の文に写っていないので、返さないと、値だけを引用した記録の O が空に見える（ADR-0052）。引用の準備は #535 の部品（<see cref="Issue535QuotationTestBase"/>）を使う。
/// 前の受診は、同じ日の先の受付で作る（行の形は、前の日の受付と同じ。日の決め方は <see cref="Issue1364PreviousVisitsAcceptanceTests"/>）。
/// </summary>
[Trait("Issue", "1364")]
[Trait("Status", "Pending")]
public sealed class Issue1364QuotationAcceptanceTests : Issue535QuotationTestBase
{
    /// <summary>P1 の先の受付に、体重と HbA1c を引用した記録と、HbA1c を引用した追記を確定する。読むのは、同じ日の後の受付から。</summary>
    private sealed record Scene(QCtx Q, Pre Pre, string Report, Src Weight, Src Hba1c, string Record, string Addendum, string Opened);

    private async Task<Scene> QuotedVisitAsync()
    {
        var q = await QSetupAsync();
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"), (Pulse, "72"));
        var report = await LabAsync(q, "Q-1");
        var (weight, hba1c) = (await MeasuredAsync(pre, Weight), await LabValueAsync(report));
        var (draft, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1), weight, hba1c);
        var version = await FinalizeOkAsync(q.Doctor, draft);

        var created = await ReadAsync(await q.Doctor.PostAsync($"{Rec}/{draft.RecordId}/addenda", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = q.P1, ["encounterId"] = q.E1, ["baseVersionId"] = version,
        }));
        var addendum = new Draft((string)created["recordId"]!, q.P1, q.E1, (int)created["revision"]!);
        var body = await QuoteBodyAsync(addendum, [hba1c]);
        body.Remove("clinicalAt"); // 追記の保存は診療の日時を送らない（record-addenda.md 6.2）
        var saved = await ReadAsync(await SaveAsync(q.Doctor, addendum.RecordId, body));
        await FinalizeOkAsync(q.Doctor, addendum with { Revision = (int)saved["revision"]! });
        return new Scene(q, pre, report, weight, hba1c, draft.RecordId, addendum.RecordId, await SecondEncounterAsync(q, q.P1));
    }

    /// <summary>前の受診の読みから、記録の引用と追記の引用を取り出す。</summary>
    private static async Task<(JsonNode[] Record, JsonNode[] Addendum)> QuotesAsync(Scene x)
    {
        using var response = await x.Q.Doctor.GetAsync($"{Enc}/{x.Opened}/previous-visits");
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"前の受診の読みが {(int)response.StatusCode}：{raw}");
        var visit = JsonNode.Parse(raw)!["visits"]!.AsArray().Single(v => (string)v!["encounterId"]! == x.Q.E1)!;
        var record = Assert.Single(visit["records"]!.AsArray())!;
        Assert.Equal(x.Record, (string)record["recordId"]!);
        Assert.Equal("架空の所見", (string)record["objective"]!); // 値は文に写っていない
        var addendum = Assert.Single(record["addenda"]!.AsArray())!;
        Assert.Equal(x.Addendum, (string)addendum["recordId"]!);
        return (QuotesOf(record), QuotesOf(addendum));
    }

    private static void AssertQuote(JsonNode quote, string value, string state, string? current)
    {
        Assert.Equal(value, (string)quote["value"]!);
        Assert.Equal(state, (string)quote["sourceState"]!);
        Assert.Equal(current, (string?)quote["currentSourceId"]);
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Req", "REQ-303-4")]
    [Trait("Hazard", "HZ-528")]
    public async Task PV18_quoted_values_of_a_previous_record_and_its_addendum_stay_as_finalized_while_their_source_state_follows_a_correction_and_an_unlink()
    {
        var x = await QuotedVisitAsync();
        var (record, addendum) = await QuotesAsync(x);
        Assert.Equal((2, 1), (record.Length, addendum.Length));
        AssertQuote(QuoteOf(record, x.Weight), "58.4", "current", null);
        AssertQuote(QuoteOf(record, x.Hba1c), "7.40", "current", null);
        AssertQuote(QuoteOf(addendum, x.Hba1c), "7.40", "current", null);
        // 行の形は、版の読みの引用と同じ（record-quotations.md 7.3）
        var one = QuotesOf((await ListRecordsOkAsync(x.Q.Doctor, x.Q.E1))["finalizedVersions"]!.AsArray().Single(r => (string)r!["recordId"]! == x.Record)!);
        static string[] Keys(JsonNode node) => [.. node.AsObject().Select(kv => kv.Key).Order(StringComparer.Ordinal)];
        Assert.Equal(Keys(QuoteOf(one, x.Weight)), Keys(QuoteOf(record, x.Weight)));

        // 引用の後に、予診の訂正と、検査結果の結び付けの取消
        var next = await MeasuredAsync(await CorrectPreAsync(x.Q, x.Pre, (Weight, "57.9"), (Pulse, "72")), Weight);
        await UnlinkOkAsync(x.Q, x.Report, x.Q.P1);

        (record, addendum) = await QuotesAsync(x);
        AssertQuote(QuoteOf(record, x.Weight), "58.4", "superseded", next.Id); // 写しの値は変えない
        AssertQuote(QuoteOf(record, x.Hba1c), "7.40", "withdrawn", null);
        AssertQuote(QuoteOf(addendum, x.Hba1c), "7.40", "withdrawn", null);
    }

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task PV18_when_the_lab_side_cannot_be_read_the_previous_record_is_still_returned_and_only_that_quote_says_unknown()
    {
        var x = await QuotedVisitAsync();
        await ExecAdminAsync("REVOKE SELECT ON orders.lab_result FROM zero_app"); // 本物の読みの失敗（#535 の QT-08 と同じ）

        var (record, addendum) = await QuotesAsync(x);

        AssertQuote(QuoteOf(record, x.Hba1c), "7.40", "unknown", null); // 「今の値」と読ませない
        AssertQuote(QuoteOf(addendum, x.Hba1c), "7.40", "unknown", null);
        AssertQuote(QuoteOf(record, x.Weight), "58.4", "current", null);
    }
}
