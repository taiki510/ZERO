using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 下書きへの引用の出し入れ（#535、リスクA。docs/specs/record-quotations.md 3.4・6.0・6.2・7.2、11.1 の QT-02・QT-03・QT-06・QT-10・QT-11・QT-12 の書く側）の受入試験。
/// 実装より先に qa が書いた。写しはサーバーが出所から作り、別の患者の値・今の値でない値は何も書かずに拒む。
/// 危険事象：HZ-133（予診の取り違え）・HZ-528（検査結果の取り違え）・HZ-529（値の文字が変わる）。
/// </summary>
[Trait("Issue", "535")]
public sealed class Issue535QuotationDraftTests : Issue535QuotationTestBase
{
    // ---------- QT-02：足す・外す ----------

    [Fact]
    [Trait("Req", "REQ-303-4")]
    [Trait("Hazard", "HZ-529")]
    public async Task QT02_HZ529_the_copy_is_made_by_the_server_from_the_source_and_kept_with_who_when_and_where()
    {
        var q = await QSetupAsync();
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Sbp, "138"), (Weight, "58.0"));
        var report = await LabAsync(q, "Q-1", hba1c: "7.40");
        var (weight, hba1c) = (await MeasuredAsync(pre, Weight), await LabValueAsync(report));
        var link = await LiveLinkIdAsync(report);
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);

        var (saved, json) = await QuoteAsync(q.Doctor, draft, weight, hba1c);

        Assert.Equal(draft.Revision + 1, saved.Revision);
        var quotes = QuotesOf(json);
        Assert.Equal(2, quotes.Length);
        var m = QuoteOf(quotes, weight);
        Assert.Equal(Measurement, (string)m["sourceKind"]!);
        Assert.Equal("objective", (string)m["section"]!);
        Assert.Equal("58.0", (string)m["value"]!); // 項目の桁の文字
        Assert.Equal("kg", (string)m["unit"]!);
        Assert.Equal((await AcceptedAtAsync(q.E1)).ToUniversalTime(), m["measuredAt"]!.GetValue<DateTimeOffset>().ToUniversalTime());
        Assert.Equal(q.NurseStaff.StaffId.ToString(), (string)m["recordedBy"]!["staffId"]!);
        Assert.Equal("試験 職員42", (string)m["recordedBy"]!["displayName"]!);
        Assert.Equal(pre.Id, (string)m["preinterviewId"]!);
        Assert.Equal(pre.VersionId, (string)m["preinterviewVersionId"]!);
        Assert.Equal(Weight, (string)m["standardKind"]!);
        Assert.True((bool)m["sameEncounter"]!);
        Assert.Null(m["collectedOn"]);
        Assert.Null(m["sourceName"]);
        Assert.Null(m["reportId"]);

        var l = QuoteOf(quotes, hba1c);
        Assert.Equal(LabResult, (string)l["sourceKind"]!);
        Assert.Equal("HbA1c", (string)l["itemName"]!);
        Assert.Equal("7.40", (string)l["value"]!); // 届いた文字のまま。7.4 にしない
        Assert.Equal("%", (string)l["unit"]!);
        Assert.Equal(Yesterday(q.C), (string)l["collectedOn"]!);
        Assert.Equal("架空検査センター", (string)l["sourceName"]!);
        Assert.Equal(report, (string)l["reportId"]!);
        Assert.Equal(1, (int)l["linkNo"]!);
        foreach (var absent in new[] { "measuredAt", "recordedBy", "preinterviewId", "preinterviewVersionId", "standardKind", "sameEncounter" })
            Assert.True(l.AsObject().ContainsKey(absent) && l[absent] is null, $"検査結果の引用の {absent} は null");
        Assert.All(quotes, x => Assert.Equal("current", (string)x["sourceState"]!));
        Assert.All(quotes, x => Assert.Null(x["currentSourceId"]));

        // DB の行：引用の患者は記録の患者、書いた人は書き手、足した保存の revision
        var row = await QuoteRowAsync(DraftTable, hba1c.Id);
        Assert.Equal(q.P1, (string)row["patient_id"]!);
        Assert.Equal(q.S.PhysicianStaff.StaffId.ToString(), (string)row["quoted_by"]!);
        Assert.Equal(saved.Revision, (int)row["added_revision"]!);
        Assert.Null(row["removed_revision"]);
        Assert.Equal(report, (string)row["lab_report_id"]!);
        Assert.Equal(link.ToString(), (string)row["lab_link_id"]!);
        Assert.Equal(1, (int)row["lab_result_version"]!);
        Assert.Equal("7.40", (string)row["value_text"]!);

        // 一覧の下書きの読みも、保存の応答と同じ引用を返す
        Assert.Equal(quotes.Select(x => (string)x["quotationId"]!).Order(), (await DraftQuotesAsync(q.Doctor, saved)).Select(x => (string)x["quotationId"]!).Order());
    }

    [Theory]
    [Trait("Req", "REQ-303-4")]
    [InlineData("value", "999")]
    [InlineData("valueText", "999")]
    [InlineData("unit", "g")]
    [InlineData("itemName", "架空の項目")]
    [InlineData("measuredAt", "2026-01-01T00:00:00+09:00")]
    [InlineData("patientId", "self")]
    public async Task QT02_a_value_or_any_other_unknown_field_sent_by_the_client_is_a_400_and_nothing_is_written(string field, string value)
    {
        var q = await QSetupAsync();
        var weight = await MeasuredAsync(await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4")), Weight);
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        var body = await QuoteBodyAsync(draft, [weight]);
        body["quotations"]!.AsArray()[0]![field] = value == "self" ? q.P1 : value;

        await UnchangedAsync(q, draft, 0, async () =>
        {
            using var response = await SaveAsync(q.Doctor, draft.RecordId, body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            return 0;
        });
        await QuoteAsync(q.Doctor, draft, weight); // 対照：余分な項目がなければ通る
    }

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT02_a_save_without_quotations_keeps_the_quotes_an_empty_list_removes_them_and_the_removed_rows_stay()
    {
        var q = await QSetupAsync();
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Sbp, "138"), (Weight, "58.4"));
        var (sbp, weight) = (await MeasuredAsync(pre, Sbp), await MeasuredAsync(pre, Weight));
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        (draft, _) = await QuoteAsync(q.Doctor, draft, sbp, weight);

        // quotations のない保存（今の画面の本文）
        var plain = await ReadAsync(await SaveAsync(q.Doctor, draft.RecordId, await QuoteBodyAsync(draft, null, o: "書き足した所見")));
        draft = draft with { Revision = (int)plain["revision"]! };
        Assert.Equal(Sorted(sbp, weight), await LiveDraftSourcesAsync(draft.RecordId));

        // 片方だけの一覧 → もう片方が外れる。4欄が同じでも1回の保存
        var before = draft.Revision;
        (draft, var one) = await QuoteAsync(q.Doctor, draft, weight);
        Assert.Equal(before + 1, draft.Revision);
        Assert.Equal([weight.Id], QuotesOf(one).Select(x => (string)x["sourceId"]!));
        var removed = await QuoteRowAsync(DraftTable, sbp.Id);
        Assert.Equal(draft.Revision, (int)removed["removed_revision"]!);

        // 外した出所をもう一度引用すると新しい行になり、番号は詰めない
        (draft, _) = await QuoteAsync(q.Doctor, draft, weight, sbp);
        Assert.Equal(2, await CountAsync($"SELECT count(*) FROM {DraftTable} WHERE source_id = @s", ("s", Guid.Parse(sbp.Id))));
        Assert.Equal(3, await CountAsync($"SELECT position FROM {DraftTable} WHERE source_id = @s AND removed_revision IS NULL", ("s", Guid.Parse(sbp.Id))));

        (draft, var none) = await QuoteAsync(q.Doctor, draft);
        Assert.Empty(QuotesOf(none));
        Assert.Empty(await LiveDraftSourcesAsync(draft.RecordId));
        Assert.Equal(3, await CountAsync($"SELECT count(*) FROM {DraftTable} WHERE record_id = @r", ("r", Guid.Parse(draft.RecordId))));
    }

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT02_the_same_source_twice_101_sources_and_an_unknown_kind_are_400_and_nothing_is_written()
    {
        var q = await QSetupAsync();
        var weight = await MeasuredAsync(await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4")), Weight);
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        var many = Enumerable.Range(0, 101).Select(_ => new Src(Measurement, Guid.NewGuid().ToString())).ToArray();

        await UnchangedAsync(q, draft, 0, async () => await FailAsync(await QuoteRawAsync(q.Doctor, draft, weight, weight), HttpStatusCode.BadRequest, "quotation-duplicated"));
        await UnchangedAsync(q, draft, 0, async () => await FailAsync(await QuoteRawAsync(q.Doctor, draft, many), HttpStatusCode.BadRequest, "quotation-too-many"));
        foreach (var bad in new[] { new Src("questionnaire_answer", weight.Id), new Src(Measurement, "not-a-guid"), new Src(Measurement, Guid.Empty.ToString()) })
        {
            await UnchangedAsync(q, draft, 0, async () =>
            {
                using var response = await QuoteRawAsync(q.Doctor, draft, bad);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                return 0;
            });
        }
    }

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT02_a_quote_already_in_the_draft_is_not_checked_again_when_autosave_runs_after_the_source_was_corrected()
    {
        var q = await QSetupAsync();
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"));
        var weight = await MeasuredAsync(pre, Weight);
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        (draft, _) = await QuoteAsync(q.Doctor, draft, weight);
        var next = await CorrectPreAsync(q, pre, (Weight, "57.9"));

        // 看護師の訂正で自動の保存は止まらない。引用は付け替わらず、古くなったと分かる
        (draft, var json) = await QuoteAsync(q.Doctor, draft, weight);
        var quote = Assert.Single(QuotesOf(json));
        Assert.Equal("58.4", (string)quote["value"]!);
        Assert.Equal("superseded", (string)quote["sourceState"]!);
        Assert.Equal((await MeasuredAsync(next, Weight)).Id, (string)quote["currentSourceId"]!);
        Assert.Equal([weight.Id], await LiveDraftSourcesAsync(draft.RecordId));
    }

    // ---------- QT-03：【患者の照合】書く側 ----------

    [Theory]
    [Trait("Req", "REQ-303-6")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-133")]
    [InlineData("P1' の測定値")]
    [InlineData("P1' の HbA1c 8.3%")]
    [InlineData("見つからない測定値")]
    [InlineData("見つからない検査結果")]
    [InlineData("別の医療機関の測定値")]
    [InlineData("別の医療機関の検査結果")]
    [InlineData("結び付けのない検査結果")]
    [InlineData("種類を取り違えた自分の測定値")]
    public async Task QT03_HZ528_HZ133_CASE01_S1_a_source_that_is_not_of_the_records_patient_is_refused_audited_and_nothing_is_written(string which)
    {
        var q = await QSetupAsync();
        var mine = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"), (Pulse, "72"));
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        (draft, _) = await QuoteAsync(q.Doctor, draft, await MeasuredAsync(mine, Pulse));
        var bad = which switch
        {
            "P1' の測定値" => await MeasuredAsync(await PreinterviewAsync(q, q.P2, q.E2, (Weight, "87.3")), Weight),
            "P1' の HbA1c 8.3%" => await LabValueAsync(await LabAsync(q, "Q-2", person: 2, hba1c: "8.3")),
            "見つからない測定値" => new Src(Measurement, Guid.NewGuid().ToString()),
            "見つからない検査結果" => new Src(LabResult, Guid.NewGuid().ToString()),
            "結び付けのない検査結果" => await UnlinkedValueAsync(q),
            "種類を取り違えた自分の測定値" => (await MeasuredAsync(mine, Weight)) with { Kind = LabResult },
            _ => await OtherClinicAsync(which == "別の医療機関の測定値"),
        };

        // 正しい引用と4欄の変更が混ざっていても、何も書かない
        var body = await QuoteBodyAsync(draft, [await MeasuredAsync(mine, Pulse), await MeasuredAsync(mine, Weight), bad], o: "混ざった保存の所見");
        var (raw, json) = await UnchangedAsync(q, draft, 1, async () =>
            await FailAsync(await SaveAsync(q.Doctor, draft.RecordId, body), HttpStatusCode.Conflict, "quotation-source-not-of-patient"));

        Assert.Equal([2 + FirstPosition], json["positions"]!.AsArray().Select(x => (int)x!));
        foreach (var leaked in new[] { "87.3", "\"8.3", bad.Id, q.P2, "混ざった保存" }) Assert.DoesNotContain(leaked, raw, StringComparison.OrdinalIgnoreCase);
        // 拒否の記録に、送った出所の ID を残さない（8節）
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry x WHERE tenant_id = @t AND action = 'record.quotation_denied' AND to_jsonb(x)::text LIKE '%' || @s || '%'",
            ("t", q.Tenant), ("s", bad.Id)));
        await QuoteAsync(q.Doctor, draft, await MeasuredAsync(mine, Pulse), await MeasuredAsync(mine, Weight)); // 対照：その出所を除けば通る
    }

    [Theory]
    [Trait("Req", "REQ-303-6")]
    [Trait("Hazard", "HZ-528")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QT03_HZ528_a_save_with_quotations_naming_another_patient_or_encounter_is_refused_and_audited(bool patient)
    {
        var q = await QSetupAsync();
        var theirs = await MeasuredAsync(await PreinterviewAsync(q, q.P2, q.E2, (Weight, "87.3")), Weight);
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        var body = await QuoteBodyAsync(draft, [theirs]);
        body[patient ? "patientId" : "encounterId"] = patient ? q.P2 : q.E2;

        await UnchangedAsync(q, draft, 1, async () => await FailAsync(await SaveAsync(q.Doctor, draft.RecordId, body), HttpStatusCode.Conflict, "record-context-mismatch"));
    }

    [Fact]
    [Trait("Req", "REQ-303-6")]
    public async Task QT03_a_save_without_quotations_naming_another_patient_is_refused_as_today_without_a_quotation_refusal_in_the_audit()
    {
        var q = await QSetupAsync();
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        var body = await QuoteBodyAsync(draft, null);
        body["patientId"] = q.P2;
        var denied = await DeniedCountAsync(q.S.Tenant);

        await UnchangedAsync(q, draft, 0, async () => await FailAsync(await SaveAsync(q.Doctor, draft.RecordId, body), HttpStatusCode.Conflict, "record-context-mismatch"));
        Assert.Equal(denied, await DeniedCountAsync(q.S.Tenant));
    }

    // ---------- QT-06：今の値でない ----------

    [Theory]
    [Trait("Req", "REQ-303-4")]
    [InlineData("予診の訂正", "superseded")]
    [InlineData("予診の取消", "withdrawn")]
    [InlineData("検査結果の訂正", "superseded")]
    [InlineData("結び付けの取消", "withdrawn")]
    [InlineData("P1' への結び付け直し", "withdrawn")]
    public async Task QT06_a_source_that_changed_while_the_screen_was_open_is_refused_with_its_state_and_without_an_audit_refusal(string change, string state)
    {
        var q = await QSetupAsync();
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"), (Pulse, "72"));
        var report = await LabAsync(q, "Q-1");
        var other = await MeasuredAsync(await PreinterviewAsync(q, q.P1, await SecondEncounterAsync(q, q.P1), (Weight, "59.0")), Weight);
        var stale = change.StartsWith("予診", StringComparison.Ordinal) ? await MeasuredAsync(pre, Weight) : await LabValueAsync(report);
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        switch (change)
        {
            case "予診の訂正": await CorrectPreAsync(q, pre, (Weight, "57.9"), (Pulse, "72")); break;
            case "予診の取消": await VoidPreAsync(q, pre); break;
            case "検査結果の訂正": await CorrectLabAsync(q, "Q-1", hba1c: "7.10"); break;
            default:
                await UnlinkOkAsync(q, report, q.P1);
                if (change != "結び付けの取消") AssertSuccess(await LinkNoOrderAsync(q.C, report, q.P2, expectedLinkNo: 2, reason: "結び付けの誤りの直し（試験）"));
                break;
        }

        var denied = await DeniedCountAsync(q.S.Tenant);
        var (raw, json) = await UnchangedAsync(q, draft, 0, async () =>
            await FailAsync(await QuoteRawAsync(q.Doctor, draft, other, stale), HttpStatusCode.Conflict, "quotation-source-not-current"));

        var item = Assert.Single(json["items"]!.AsArray())!;
        Assert.Equal(1 + FirstPosition, (int)item["position"]!);
        Assert.Equal(state, (string)item["state"]!);
        Assert.DoesNotContain(q.P2, raw, StringComparison.OrdinalIgnoreCase); // 結び直した先の患者を返さない
        Assert.Equal(denied, await DeniedCountAsync(q.S.Tenant));
        await QuoteAsync(q.Doctor, draft, other); // 対照：引用を除いた一覧で送り直せば、4欄は残る（14節）
    }

    [Fact]
    [Trait("Req", "REQ-303-6")]
    public async Task QT06_when_a_foreign_source_and_a_stale_source_are_sent_together_the_foreign_one_wins_and_is_audited()
    {
        var q = await QSetupAsync();
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"));
        var stale = await MeasuredAsync(pre, Weight);
        await CorrectPreAsync(q, pre, (Weight, "57.9"));
        var theirs = await MeasuredAsync(await PreinterviewAsync(q, q.P2, q.E2, (Weight, "87.3")), Weight);
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);

        await UnchangedAsync(q, draft, 1, async () =>
            await FailAsync(await QuoteRawAsync(q.Doctor, draft, stale, theirs), HttpStatusCode.Conflict, "quotation-source-not-of-patient"));
    }

    // ---------- QT-10：権限（書き） ----------

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task QT10_REQ701_only_the_author_may_quote_and_every_refusal_is_audited_without_changing_the_draft()
    {
        var q = await QSetupAsync();
        var weight = await MeasuredAsync(await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4")), Weight);
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        var body = await QuoteBodyAsync(draft, [weight]);
        foreach (var (who, browser) in new[]
                 { ("医事職員", q.S.Clerk), ("看護師", q.Nurse), ("管理栄養士", q.V.Dietitian), ("管理者", q.V.Admin), ("書き手でない医師", q.V.DoctorB) })
        {
            var before = await RecordFingerprintAsync(q.P1);
            var denied = await DeniedCountAsync(q.S.Tenant);
            using var response = await SaveAsync(browser, draft.RecordId, body.DeepClone().AsObject());
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{who} の引用つきの保存が {(int)response.StatusCode}");
            Assert.Equal(denied + 1, await DeniedCountAsync(q.S.Tenant));
            Assert.Equal(before, await RecordFingerprintAsync(q.P1));
        }
    }

    // ---------- QT-11：二重送信・同時 ----------

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT11_two_saves_of_the_same_quote_at_the_same_time_leave_one_live_quote_and_one_of_them_gets_the_conflict()
    {
        var q = await QSetupAsync();
        var weight = await MeasuredAsync(await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4")), Weight);
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        var body = await QuoteBodyAsync(draft, [weight]);

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => SaveAsync(q.Doctor, draft.RecordId, body.DeepClone().AsObject())));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        foreach (var response in responses) response.Dispose();
        Assert.Equal(1, await CountAsync($"SELECT count(*) FROM {DraftTable} WHERE record_id = @r", ("r", Guid.Parse(draft.RecordId))));

        // 遅れて届いた同じ revision の保存（別のタブ・二度押し）も、引用を増やさない
        await UnchangedAsync(q, draft, 0, async () =>
        {
            using var late = await QuoteRawAsync(q.Doctor, draft, weight);
            Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
            return 0;
        });
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task QT02_refusals_do_not_write_the_values_or_the_item_names_or_the_names_of_the_patients_to_the_log()
    {
        var q = await QSetupAsync();
        var mine = await MeasuredAsync(await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4")), Weight);
        var theirs = await LabValueAsync(await LabAsync(q, "Q-2", person: 2, hba1c: "8.3777"));
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        await FailAsync(await QuoteRawAsync(q.Doctor, draft, mine, theirs), HttpStatusCode.Conflict, "quotation-source-not-of-patient");
        await QuoteAsync(q.Doctor, draft, mine);

        var log = IdentifierNoise.StripTimingFractions(string.Join('\n', Logs.Lines)); // ログの時刻と経過時間の小数部に当たらないように（#1225）
        foreach (var secret in new[] { "8.3777", "架空　太郎", "カクウ", "HbA1c", "架空の所見" }) Assert.DoesNotContain(secret, log, StringComparison.Ordinal);
    }

    private async Task<Src> UnlinkedValueAsync(QCtx q)
    {
        await ImportOkAsync(q.S.Clerk, Batch(TwoItems(q.C, "Q-9", hba1c: "9.10", collected: Yesterday(q.C), reported: Yesterday(q.C), viaOrder: false)));
        return await LabValueAsync(await ReportIdAsync(q.C, "Q-9"));
    }

    private async Task<Src> OtherClinicAsync(bool measurement)
    {
        var other = await QSetupAsync("kakuu-02", "架空第二クリニック", 50);
        return measurement
            ? await MeasuredAsync(await PreinterviewAsync(other, other.P1, other.E1, (Weight, "87.3")), Weight)
            : await LabValueAsync(await LabAsync(other, "Q-8", hba1c: "8.3"));
    }
}
