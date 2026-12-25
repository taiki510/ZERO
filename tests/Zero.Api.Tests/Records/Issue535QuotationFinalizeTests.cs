using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 引用つきの確定・読むときの状態・訂正と追記と書き直しと破棄（#535、リスクA。docs/specs/record-quotations.md 6.3〜6.5・7.3・7.4、11.1 の QT-07・QT-08・QT-09・QT-16）の受入試験。
/// 実装より先に qa が書いた。確定で全部の引用を照らし直し、確定した版の写しは変えず、状態だけを読むときに返す。
/// 画面の表示（印・文言）は画面の試験と通し試験で確かめる（ここは API の応答だけ）。
/// 危険事象：HZ-103（確定した記録の書き換え）・HZ-108（取消した記録の書き直し）・HZ-133・HZ-528。
/// </summary>
[Trait("Issue", "535")]
public sealed class Issue535QuotationFinalizeTests : Issue535QuotationTestBase
{
    /// <summary>体重と脈拍の予診、HbA1c の報告、それらを引用した P1 の下書き。</summary>
    private sealed record Quoted(QCtx Q, Pre Pre, Src Weight, string Report, Src Hba1c, Draft Draft);

    private async Task<Quoted> QuotedDraftAsync()
    {
        var q = await QSetupAsync();
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"), (Pulse, "72"));
        var report = await LabAsync(q, "Q-1");
        var (weight, hba1c) = (await MeasuredAsync(pre, Weight), await LabValueAsync(report));
        var (draft, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1), weight, hba1c);
        return new Quoted(q, pre, weight, report, hba1c, draft);
    }

    private static Task<HttpResponseMessage> FinalizeRawAsync(QCtx q, Draft draft, Guid? requestId = null) =>
        FinalizeAsync(q.Doctor, draft.RecordId, draft.PatientId, draft.EncounterId, draft.Revision, requestId, draft.VersionNumber, draft.AttemptNumber);

    // ---------- QT-07：確定 ----------

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT07_REQ303_4_the_version_keeps_exactly_the_live_quotes_of_the_draft_with_the_same_ids_and_copies()
    {
        var x = await QuotedDraftAsync();
        var pulse = await MeasuredAsync(x.Pre, Pulse);
        var (draft, _) = await QuoteAsync(x.Q.Doctor, x.Draft, x.Weight, x.Hba1c, pulse);
        (draft, _) = await QuoteAsync(x.Q.Doctor, draft, x.Weight, x.Hba1c); // 脈拍は外した
        var requestId = Guid.NewGuid();

        var version = (string)(await ReadAsync(await FinalizeRawAsync(x.Q, draft, requestId)))["versionId"]!;

        Assert.Equal(Sorted(x.Weight, x.Hba1c), await VersionSourcesAsync(version));
        foreach (var source in new[] { x.Weight, x.Hba1c })
        {
            var from = await QuoteRowAsync(DraftTable, source.Id);
            var to = await QuoteRowAsync(VersionTable, source.Id);
            Assert.Equal(version, (string)to["version_id"]!);
            foreach (var column in new[]
                     {
                         "id", "tenant_id", "record_id", "patient_id", "section", "position", "source_kind", "source_id", "preinterview_version_id", "lab_report_id", "lab_link_id",
                         "lab_result_version", "item_name", "value_text", "unit", "measured_at", "collected_on", "recorded_by", "quoted_at", "quoted_by",
                     })
            {
                Assert.True(from.ContainsKey(column) && to.ContainsKey(column), $"列 {column} がない");
                Assert.True(JsonNode.DeepEquals(from[column], to[column]), $"列 {column} が下書きの引用と違う");
            }
        }

        // 二重に送っても（同じ requestId）、版の引用は増えない
        var again = await ReadAsync(await FinalizeRawAsync(x.Q, draft, requestId));
        Assert.Equal(version, (string)again["versionId"]!);
        Assert.Equal(2, await CountAsync($"SELECT count(*) FROM {VersionTable} WHERE record_id = @r", ("r", Guid.Parse(draft.RecordId))));
    }

    [Theory]
    [Trait("Req", "REQ-303-4")]
    [InlineData("予診の訂正", "superseded")]
    [InlineData("予診の別の項目だけの訂正", "superseded")]
    [InlineData("予診の取消", "withdrawn")]
    [InlineData("検査結果の訂正", "superseded")]
    [InlineData("結び付けの取消", "withdrawn")]
    public async Task QT07_QT16_a_quote_whose_source_changed_stops_finalizing_with_its_state_and_nothing_is_written_until_it_is_quoted_again(string change, string state)
    {
        var x = await QuotedDraftAsync();
        var q = x.Q;
        var stale = change.StartsWith("予診", StringComparison.Ordinal) ? x.Weight : x.Hba1c;
        var kept = stale == x.Weight ? x.Hba1c : x.Weight;
        Src? current = null;
        switch (change)
        {
            case "予診の訂正": current = await MeasuredAsync(await CorrectPreAsync(q, x.Pre, (Weight, "57.9"), (Pulse, "72")), Weight); break;
            case "予診の別の項目だけの訂正": current = await MeasuredAsync(await CorrectPreAsync(q, x.Pre, (Weight, "58.4"), (Pulse, "75")), Weight); break;
            case "予診の取消": await VoidPreAsync(q, x.Pre); break;
            case "検査結果の訂正": await CorrectLabAsync(q, "Q-1", hba1c: "7.10"); current = await LabValueAsync(x.Report, version: 2); break;
            default: await UnlinkOkAsync(q, x.Report, q.P1); break;
        }

        var versions = await CountVersionsAsync(q.S.Tenant);
        var denied = await DeniedCountAsync(q.S.Tenant);
        var (_, json) = await UnchangedAsync(q, x.Draft, 0, async () => await FailAsync(await FinalizeRawAsync(q, x.Draft), HttpStatusCode.Conflict, "quotation-source-changed"));

        var item = Assert.Single(json["items"]!.AsArray())!.AsObject();
        Assert.Equal((string)(await QuoteRowAsync(DraftTable, stale.Id))["id"]!, (string)item["quotationId"]!);
        Assert.Equal(state, (string)item["state"]!);
        Assert.True(item.ContainsKey("currentSourceId"));
        Assert.Equal(current?.Id, (string?)item["currentSourceId"]);
        Assert.Equal(versions, await CountVersionsAsync(q.S.Tenant));
        Assert.Equal(denied, await DeniedCountAsync(q.S.Tenant));
        // 7.3 の読みも同じ値を返す
        var read = QuoteOf(await DraftQuotesAsync(q.Doctor, x.Draft), stale);
        Assert.Equal(state, (string)read["sourceState"]!);
        Assert.Equal(current?.Id, (string?)read["currentSourceId"]);

        // 今の値で引用し直す（ないときは外す）と確定できる
        var (fixedDraft, _) = await QuoteAsync(q.Doctor, x.Draft, current is null ? [kept] : [kept, current]);
        var version = await FinalizeOkAsync(q.Doctor, fixedDraft);
        Assert.Equal(current is null ? [kept.Id] : Sorted(kept, current), await VersionSourcesAsync(version));
    }

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT07_all_the_changed_quotes_are_listed_at_once()
    {
        var x = await QuotedDraftAsync();
        await VoidPreAsync(x.Q, x.Pre);
        await CorrectLabAsync(x.Q, "Q-1", hba1c: "7.10");

        var (_, json) = await UnchangedAsync(x.Q, x.Draft, 0, async () =>
            await FailAsync(await FinalizeRawAsync(x.Q, x.Draft), HttpStatusCode.Conflict, "quotation-source-changed"));

        Assert.Equal(["superseded", "withdrawn"], json["items"]!.AsArray().Select(i => (string)i!["state"]!).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// 照らせなかった引用は確定しない（3.3 の保証 (iii)、6.3 の1。画面は unknown で確定を止めず、サーバーの照らしに任せる。14.6）。
    /// 応答の符号と画面の文は設計メモにないので、成功でないこと・何も書かれないこと・拒否の記録（取り違えの未遂。8節）が増えないことだけを照らす。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-303-4")]
    [Trait("Hazard", "HZ-528")]
    public async Task QT07_HZ528_when_the_lab_side_cannot_be_read_a_draft_with_a_lab_quote_is_not_finalized_and_nothing_is_written_until_it_can_be_read_again()
    {
        var x = await QuotedDraftAsync();
        await ExecAdminAsync("REVOKE SELECT ON orders.lab_result FROM zero_app"); // QT-08 と同じ、本物の読みの失敗

        await UnchangedAsync(x.Q, x.Draft, 0, async () => await RefusedAsync(await FinalizeRawAsync(x.Q, x.Draft)));

        await ExecAdminAsync("GRANT SELECT ON orders.lab_result TO zero_app");
        var version = await FinalizeOkAsync(x.Q.Doctor, x.Draft); // 止めたのは読めなかったためで、下書きは壊れていない
        Assert.Equal(Sorted(x.Weight, x.Hba1c), await VersionSourcesAsync(version));
    }

    /// <summary>保存で足す引用も同じ（6.2 の3）。同じ本文の4欄も書かれない（6.2 の最後）。</summary>
    [Fact]
    [Trait("Req", "REQ-303-4")]
    [Trait("Hazard", "HZ-528")]
    public async Task QT06_HZ528_when_the_lab_side_cannot_be_read_a_lab_quote_is_not_added_and_nothing_is_written_until_it_can_be_read_again()
    {
        var q = await QSetupAsync();
        var weight = await MeasuredAsync(await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4")), Weight);
        var hba1c = await LabValueAsync(await LabAsync(q, "Q-1"));
        var (draft, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1), weight);
        await ExecAdminAsync("REVOKE SELECT ON orders.lab_result FROM zero_app");

        await UnchangedAsync(q, draft, 0, async () =>
            await RefusedAsync(await SaveAsync(q.Doctor, draft.RecordId, await QuoteBodyAsync(draft, [weight, hba1c], o: "書き換えた所見"))));

        await ExecAdminAsync("GRANT SELECT ON orders.lab_result TO zero_app");
        await QuoteAsync(q.Doctor, draft, weight, hba1c);
        Assert.Equal(Sorted(weight, hba1c), await LiveDraftSourcesAsync(draft.RecordId));
    }

    private static async Task<HttpStatusCode> RefusedAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.False(response.IsSuccessStatusCode, $"照らせなかった引用が通った（{(int)response.StatusCode}）：{await response.Content.ReadAsStringAsync(Ct)}");
            return response.StatusCode;
        }
    }

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT07_a_record_without_quotes_is_finalized_as_before()
    {
        var q = await QSetupAsync();
        var (draft, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1));
        var version = await FinalizeOkAsync(q.Doctor, draft);
        foreach (var (place, quotes) in await VersionQuotesEverywhereAsync(q.Doctor, draft, version)) Assert.True(quotes.Length == 0, $"{place} に引用がある");
    }

    // ---------- QT-08・QT-16：読むときの状態 ----------

    [Theory]
    [Trait("Req", "REQ-303-4")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("予診の訂正", "superseded")]
    [InlineData("予診で項目が消えた訂正", "superseded")]
    [InlineData("予診の取消", "withdrawn")]
    [InlineData("検査結果の訂正", "superseded")]
    [InlineData("結び付けの取消", "withdrawn")]
    [InlineData("P1' への結び付け直しと訂正", "withdrawn")]
    public async Task QT08_QT16_HZ103_a_finalized_quote_keeps_its_copy_and_every_reading_shows_the_state_of_the_source(string change, string state)
    {
        var x = await QuotedDraftAsync();
        var q = x.Q;
        var version = await FinalizeOkAsync(q.Doctor, x.Draft);
        var rows = await CountAsync($"SELECT count(*) FROM {VersionTable} WHERE version_id = @v", ("v", Guid.Parse(version)));
        var before = (await QuoteRowAsync(VersionTable, x.Weight.Id)).ToJsonString() + (await QuoteRowAsync(VersionTable, x.Hba1c.Id)).ToJsonString();
        foreach (var (place, quotes) in await VersionQuotesEverywhereAsync(q.Doctor, x.Draft, version))
            Assert.True(quotes.Length == 2 && quotes.All(i => (string)i["sourceState"]! == "current" && i["currentSourceId"] is null), $"{place}：変わる前は current");
        await AssertHistoryAsync(q, x.Draft, count: 2, changed: false);

        var changed = change.StartsWith("予診", StringComparison.Ordinal) ? x.Weight : x.Hba1c;
        string? current = null;
        switch (change)
        {
            case "予診の訂正": current = (await MeasuredAsync(await CorrectPreAsync(q, x.Pre, (Weight, "57.9")), Weight)).Id; break;
            case "予診で項目が消えた訂正": await CorrectPreAsync(q, x.Pre, (Pulse, "72")); break;
            case "予診の取消": await VoidPreAsync(q, x.Pre); break;
            case "検査結果の訂正": await CorrectLabAsync(q, "Q-1", hba1c: "7.10"); current = (await LabValueAsync(x.Report, version: 2)).Id; break;
            case "結び付けの取消": await UnlinkOkAsync(q, x.Report, q.P1); break;
            default:
                // 別の患者に結び直した後の版2は、P1 の記録の「今の値」ではない（別の患者の値の ID を返さない）
                await UnlinkOkAsync(q, x.Report, q.P1);
                AssertSuccess(await LinkNoOrderAsync(q.C, x.Report, q.P2, expectedLinkNo: 2, reason: "結び付けの誤りの直し（試験）"));
                await CorrectLabAsync(q, "Q-1", hba1c: "7.10");
                break;
        }

        foreach (var (place, quotes) in await VersionQuotesEverywhereAsync(q.Doctor, x.Draft, version))
        {
            var quote = QuoteOf(quotes, changed);
            Assert.True((string)quote["sourceState"]! == state, $"{place} の状態が {quote["sourceState"]}（{state} のはず）");
            Assert.True((string?)quote["currentSourceId"] == current, $"{place} の currentSourceId が {quote["currentSourceId"]}（{current ?? "null"} のはず）");
            Assert.Equal(changed == x.Weight ? "58.4" : "7.40", (string)quote["value"]!);
            Assert.Equal("current", (string)QuoteOf(quotes, changed == x.Weight ? x.Hba1c : x.Weight)["sourceState"]!);
        }

        await AssertHistoryAsync(q, x.Draft, count: 2, changed: true);
        Assert.Equal(rows, await CountAsync($"SELECT count(*) FROM {VersionTable} WHERE version_id = @v", ("v", Guid.Parse(version))));
        Assert.Equal(before, (await QuoteRowAsync(VersionTable, x.Weight.Id)).ToJsonString() + (await QuoteRowAsync(VersionTable, x.Hba1c.Id)).ToJsonString());
    }

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT08_a_correction_that_could_not_be_taken_in_is_shown_on_the_lab_quote_and_does_not_make_it_superseded()
    {
        var x = await QuotedDraftAsync();
        var q = x.Q;
        var version = await FinalizeOkAsync(q.Doctor, x.Draft);
        var rejected = await ImportAsync(q.S.Clerk, Batch(TwoItems(q.C, "Q-1", 1, "7.90", collected: Yesterday(q.C), reported: Yesterday(q.C), number: q.C.N2, viaOrder: false)));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.Status);

        foreach (var (place, quotes) in await VersionQuotesEverywhereAsync(q.Doctor, x.Draft, version))
        {
            var lab = QuoteOf(quotes, x.Hba1c);
            Assert.True((bool)lab["blockedCorrection"]!, $"{place} に取り込めていない訂正の印がない");
            Assert.Equal("current", (string)lab["sourceState"]!);
            Assert.False((bool)QuoteOf(quotes, x.Weight)["blockedCorrection"]!);
        }
    }

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT08_when_the_lab_side_cannot_be_read_the_state_is_unknown_and_the_record_itself_is_still_readable()
    {
        var x = await QuotedDraftAsync();
        var q = x.Q;
        var version = await FinalizeOkAsync(q.Doctor, x.Draft);
        // 検査結果の表だけを読めなくする（本物の失敗。要求のトランザクションは中断した状態になるので、読みの全体を失敗にしない作りが要る）
        await ExecAdminAsync("REVOKE SELECT ON orders.lab_result FROM zero_app");

        foreach (var (place, quotes) in await VersionQuotesEverywhereAsync(q.Doctor, x.Draft, version))
        {
            var lab = QuoteOf(quotes, x.Hba1c);
            Assert.True((string)lab["sourceState"]! == "unknown", $"{place} の状態が {lab["sourceState"]}（unknown のはず）");
            Assert.Null(lab["currentSourceId"]);
            Assert.Equal("7.40", (string)lab["value"]!); // 写しは読める
            Assert.Equal("current", (string)QuoteOf(quotes, x.Weight)["sourceState"]!);
        }

        var one = await ReadAsync(await q.Doctor.GetAsync($"{Rec}/{x.Draft.RecordId}/versions/{version}"));
        Assert.Contains("架空の所見", one.ToJsonString(TextOptions), StringComparison.Ordinal);
    }

    private static readonly System.Text.Json.JsonSerializerOptions TextOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>過去の記録の時系列は、件数と「変わった」だけを返し、値・項目の名前は返さない（6.5）。</summary>
    private static async Task AssertHistoryAsync(QCtx q, Draft draft, int count, bool changed)
    {
        using var response = await HistoryRawAsync(q.Doctor, draft.PatientId);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, raw);
        var row = JsonNode.Parse(raw)!["records"]!.AsArray().Single(r => (string?)r!["recordId"] == draft.RecordId)!;
        Assert.Equal(count, (int)row["quotationCount"]!);
        Assert.Equal(changed, (bool)row["quotationSourceChanged"]!);
        Assert.Null(row["quotations"]);
        foreach (var value in new[] { "58.4", "7.40" }) Assert.DoesNotContain($"\"{value}\"", row.ToJsonString(), StringComparison.Ordinal); // 値は ASCII なので ToJsonString でも形が変わらない
    }

    // ---------- QT-09：訂正・追記・書き直し・破棄 ----------

    [Fact]
    [Trait("Req", "REQ-321")]
    public async Task QT09_a_correction_draft_carries_the_quotes_with_new_ids_and_they_are_checked_again_when_it_is_finalized()
    {
        var x = await QuotedDraftAsync();
        var q = x.Q;
        var v1 = await FinalizeOkAsync(q.Doctor, x.Draft);
        var v1Rows = await RowsOfVersionAsync(v1);
        var correction = await CorrectionDraftAsync(q.Doctor, x.Draft, v1);

        Assert.Equal(Sorted(x.Weight, x.Hba1c), await LiveDraftSourcesAsync(correction.RecordId));
        Assert.Equal(2, await CountAsync($"""
            SELECT count(*) FROM {DraftTable} d JOIN {VersionTable} v ON v.version_id = @v AND v.source_kind = d.source_kind AND v.source_id = d.source_id
            WHERE d.record_id = v.record_id AND d.version_number = 2 AND d.added_revision = 1 AND d.id <> v.id AND d.patient_id = v.patient_id AND d.position = v.position
              AND d.value_text = v.value_text AND d.unit = v.unit AND d.item_name = v.item_name AND d.quoted_at = v.quoted_at AND d.quoted_by = v.quoted_by
            """, ("v", Guid.Parse(v1))));

        // 引用の後に訂正された値は、訂正の版に「今の値」として残らない
        var next = await MeasuredAsync(await CorrectPreAsync(q, x.Pre, (Weight, "57.9"), (Pulse, "72")), Weight);
        var saved = await ReadAsync(await SaveAsync(q.Doctor, correction.RecordId, await QuoteBodyAsync(correction, null, correctionReason: "体重の値の直し")));
        correction = correction with { Revision = (int)saved["revision"]! };
        await FailAsync(await FinalizeRawAsync(q, correction), HttpStatusCode.Conflict, "quotation-source-changed");

        saved = await ReadAsync(await SaveAsync(q.Doctor, correction.RecordId, await QuoteBodyAsync(correction, [x.Hba1c, next], correctionReason: "体重の値の直し")));
        var v2 = await FinalizeOkAsync(q.Doctor, correction with { Revision = (int)saved["revision"]! });
        Assert.Equal(Sorted(x.Hba1c, next), await VersionSourcesAsync(v2));
        Assert.Equal(v1Rows, await RowsOfVersionAsync(v1)); // 元の版の引用は変わらない

        // 版の一覧は、版ごとの引用をその版の写しのまま返す
        var versions = await ReadAsync(await q.Doctor.GetAsync($"{Rec}/{x.Draft.RecordId}/versions"));
        JsonNode[] Of(string id) => QuotesOf(versions["versions"]!.AsArray().Single(v => (string)v!["versionId"]! == id)!);
        Assert.Equal("58.4", (string)QuoteOf(Of(v1), x.Weight)["value"]!);
        Assert.Equal("superseded", (string)QuoteOf(Of(v1), x.Weight)["sourceState"]!);
        Assert.Equal("57.9", (string)QuoteOf(Of(v2), next)["value"]!);
        Assert.Equal("current", (string)QuoteOf(Of(v2), next)["sourceState"]!);
    }

    [Fact]
    [Trait("Req", "REQ-322")]
    [Trait("Hazard", "HZ-528")]
    public async Task QT09_an_addendum_starts_without_quotes_and_may_quote_only_the_values_of_the_original_records_patient()
    {
        var x = await QuotedDraftAsync();
        var q = x.Q;
        var v1 = await FinalizeOkAsync(q.Doctor, x.Draft);
        var created = await ReadAsync(await q.Doctor.PostAsync($"{Rec}/{x.Draft.RecordId}/addenda", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = q.P1, ["encounterId"] = q.E1, ["baseVersionId"] = v1,
        }));
        var addendum = new Draft((string)created["recordId"]!, q.P1, q.E1, (int)created["revision"]!);
        Assert.Empty(await LiveDraftSourcesAsync(addendum.RecordId));

        async Task<HttpResponseMessage> Save(Src source)
        {
            var body = await QuoteBodyAsync(addendum, [source]);
            body.Remove("clinicalAt"); // 追記の保存は診療の日時を送らない（record-addenda.md 6.2）
            return await SaveAsync(q.Doctor, addendum.RecordId, body);
        }

        var theirs = await LabValueAsync(await LabAsync(q, "Q-2", person: 2, hba1c: "8.30"));
        await UnchangedAsync(q, addendum, 1, async () => await FailAsync(await Save(theirs), HttpStatusCode.Conflict, "quotation-source-not-of-patient"));
        var saved = await ReadAsync(await Save(x.Hba1c));
        var version = await FinalizeOkAsync(q.Doctor, addendum with { Revision = (int)saved["revision"]! });
        Assert.Equal([x.Hba1c.Id], await VersionSourcesAsync(version));
        Assert.Equal(Sorted(x.Weight, x.Hba1c), await VersionSourcesAsync(v1));
    }

    [Fact]
    [Trait("Req", "REQ-303-6")]
    [Trait("Hazard", "HZ-108")]
    public async Task QT09_HZ108_CASE01_S1_rewriting_the_voided_record_of_P2_for_P1_copies_the_four_fields_but_none_of_P2s_quotes()
    {
        var q = await QSetupAsync();
        var weight = await MeasuredAsync(await PreinterviewAsync(q, q.P2, q.E2, (Weight, "87.3")), Weight);
        var hba1c = await LabValueAsync(await LabAsync(q, "Q-2", person: 2, hba1c: "8.30"));
        var (wrong, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P2, q.E2), weight, hba1c);
        var v = await FinalizeOkAsync(q.Doctor, wrong);
        await VoidRecordAsync(q.Doctor, wrong, v);

        var rewritten = await RewriteAsync(q.Doctor, q.P1, q.E1, wrong.RecordId);

        var list = await ListRecordsOkAsync(q.Doctor, q.E1);
        var row = list["myDrafts"]!.AsArray().Single(r => (string)r!["recordId"]! == rewritten.RecordId)!;
        Assert.Equal("架空の所見", (string)row["objective"]!);
        Assert.Empty(QuotesOf(row));
        Assert.Equal(0, await CountAsync($"SELECT count(*) FROM {DraftTable} WHERE record_id = @r", ("r", Guid.Parse(rewritten.RecordId))));
        // P1' の値をそのまま引用し直すこともできない
        await UnchangedAsync(q, rewritten, 1, async () =>
            await FailAsync(await QuoteRawAsync(q.Doctor, rewritten, weight, hba1c), HttpStatusCode.Conflict, "quotation-source-not-of-patient"));
        var version = await FinalizeOkAsync(q.Doctor, rewritten);
        Assert.Empty(await VersionSourcesAsync(version));
        Assert.Equal(Sorted(weight, hba1c), await VersionSourcesAsync(v)); // 取消した記録の引用は残る
    }

    [Fact]
    [Trait("Req", "REQ-323")]
    public async Task QT09_quotes_of_a_discarded_correction_attempt_stay_and_the_next_attempt_starts_from_the_original_version()
    {
        var x = await QuotedDraftAsync();
        var q = x.Q;
        var v1 = await FinalizeOkAsync(q.Doctor, x.Draft);
        var first = await CorrectionDraftAsync(q.Doctor, x.Draft, v1);
        var pulse = await MeasuredAsync(x.Pre, Pulse);
        var saved = await ReadAsync(await SaveAsync(q.Doctor, first.RecordId, await QuoteBodyAsync(first, [pulse], correctionReason: "書きかけ")));
        await DiscardDraftAsync(q.Doctor, first with { Revision = (int)saved["revision"]! }, 2, 1);
        const string Attempt = "SELECT coalesce(string_agg(to_jsonb(q)::text, E'\\n' ORDER BY q.position), '') FROM records.record_draft_quotation q WHERE q.record_id = @r AND q.version_number = 2 AND q.attempt_number = 1";
        var discarded = (string)(await ScalarAdminAsync(Attempt, ("r", Guid.Parse(first.RecordId))))!;
        Assert.Contains(pulse.Id, discarded, StringComparison.Ordinal);

        await CorrectionDraftAsync(q.Doctor, x.Draft, v1);

        Assert.Equal(Sorted(x.Weight, x.Hba1c), await LiveDraftSourcesAsync(x.Draft.RecordId)); // 訂正のやり直しは元の版から写し直す（脈拍は来ない）
        Assert.Equal(discarded, (string)(await ScalarAdminAsync(Attempt, ("r", Guid.Parse(first.RecordId))))!);
    }

    [Fact]
    [Trait("Req", "REQ-323")]
    public async Task QT09_after_discarding_the_first_draft_a_new_draft_starts_without_quotes()
    {
        var x = await QuotedDraftAsync();
        var q = x.Q;
        await DiscardDraftAsync(q.Doctor, x.Draft, 1, 1);

        var again = await NewDraftAsync(q.Doctor, q.P1, q.E1);

        Assert.Empty(await DraftQuotesAsync(q.Doctor, again));
        Assert.Equal(2, await CountAsync($"SELECT count(*) FROM {DraftTable} WHERE record_id = @r AND version_number = 1 AND attempt_number = 1 AND removed_revision IS NULL",
            ("r", Guid.Parse(x.Draft.RecordId))));
    }

    private async Task<string> RowsOfVersionAsync(string versionId) =>
        (string)(await ScalarAdminAsync($"SELECT coalesce(string_agg(to_jsonb(q)::text, E'\\n' ORDER BY q.position), '') FROM {VersionTable} q WHERE q.version_id = @v", ("v", Guid.Parse(versionId))))!;
}
