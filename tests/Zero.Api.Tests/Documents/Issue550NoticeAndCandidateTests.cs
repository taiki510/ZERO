using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 取消の知らせの「紙が外に出たか」（K8、DOC-17）・測定の一覧の血圧の組（K5、DOC-06）・候補が読みの口の件数で切れたときの続き（K6、DOC-35）
/// （#550 の C。docs/specs/documents.md 6.3・6.4・6.7、22.3）の受入試験。実装より先に qa が書いた。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550NoticeAndCandidateTests : Issue550PrintBase
{
    // ---------- K8・DOC-17 ----------

    private static (bool Printed, bool Handed, string? On, string Copies) OutsideOf(JsonObject row) =>
        ((bool)row["handoutPrinted"]!, (bool)row["handedOver"]!, (string?)row["lastHandedOverOn"],
         string.Join(' ', row["copies"]!.AsArray().Select(c => $"{(string)c!["purpose"]!}:{(string)c["lastPrintedOn"]!}").Order(StringComparer.Ordinal)));

    /// <summary>
    /// 設計メモ 22.3 の (a)〜(e) と、版が2つある文書（PR #1198 の申し送り R1）。渡すための印刷と写しを1つの「刷ったか」にまとめない。目的は、最後の1回でなくそれぞれ残る。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-596")]
    public async Task DOC17_K8_HZ589_the_notice_says_for_each_version_whether_it_was_printed_to_hand_out_handed_over_or_went_out_as_a_copy()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        async Task<(Doc Doc, string Version)> PlanWithLab() => await LabPlanAsync(w, ("hba1c", s.Hba1c));
        var (a, _) = await PlanWithLab();
        var (b, bv) = await PlanWithLab();
        await PrintOkAsync(w.Clerk, b, bv);
        var (c, cv) = await PlanWithLab();
        await CopyPrintOkAsync(w.Doctor, c, cv, "referral");
        var (d, dv) = await PlanWithLab();
        await CopyPrintOkAsync(w.Doctor, d, dv, "referral");
        await CopyPrintOkAsync(w.Doctor, d, dv, "other");
        var (e, ev) = await PlanWithLab();
        await PrintAndHandOverAsync(w, e, ev);
        await HandOverOkAsync(w, w.Clerk, e, ev);
        // 最初に渡した日は3日前。知らせは最後に渡した日（今日）を言う
        await ExecAdminAsync("SET session_replication_role = replica; UPDATE documents.document_handover h SET handed_at = handed_at - interval '3 days' WHERE h.id = (SELECT x.id FROM documents.document_handover x WHERE x.version_id = @v ORDER BY x.handed_at LIMIT 1)", ("v", Guid.Parse(ev)));
        // R1：第1版の写しだけを紹介先に出し、第2版は刷っていない
        var (f, f1) = await PlanWithLab();
        await CopyPrintOkAsync(w.Doctor, f, f1, "referral");
        await NextVersionAsync(w, f, f1);
        var g = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", s.Hba1c)); // 書いている途中

        await UnlinkOkAsync(w.Q, s.Report, w.P1);

        var rows = await UnlinkedDocumentsAsync(w.Doctor, s.Report);
        (bool, bool, string?, string) Of(Doc doc, int version) => OutsideOf(rows.Single(r => (string)r["documentId"]! == doc.Id && (int)r["versionNumber"]! == version));
        var none = (false, false, (string?)null, "");
        Assert.Equal(none, Of(a, 1));
        Assert.Equal((true, false, null, ""), Of(b, 1));
        Assert.Equal((false, false, null, $"referral:{w.Today}"), Of(c, 1));
        Assert.Equal((false, false, null, $"other:{w.Today} referral:{w.Today}"), Of(d, 1));
        Assert.Equal((true, true, w.Today, ""), Of(e, 1));
        Assert.Equal((false, false, null, $"referral:{w.Today}"), Of(f, 1));
        Assert.Equal(none, Of(f, 2));
        Assert.Equal(none, OutsideOf(rows.Single(r => (string)r["documentId"]! == g.Id && (bool)r["draft"]!)));
        Assert.Equal(8, rows.Length);

        // 管理栄養士・医事職員も読む「結果への対応の一覧」には出ない
        foreach (var browser in new[] { w.Doctor, w.Dietitian, w.Clerk })
        {
            using var followups = await browser.GetAsync("/api/lab-followups");
            var raw = await followups.Content.ReadAsStringAsync(Ct);
            Assert.True(followups.IsSuccessStatusCode, raw);
            foreach (var hidden in new[] { "documentVersions", "handoutPrinted", "handedOver", "lastHandedOverOn", "\"copies\"" }) Assert.DoesNotContain(hidden, raw, StringComparison.Ordinal);
        }
    }

    /// <summary>第2版で差し込みを外しても、文書を取消しても、外に出た第1版の行と、その事実は残る。</summary>
    [Theory]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-589")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DOC16_DOC17_HZ589_the_version_that_was_handed_over_is_still_named_after_the_value_was_removed_or_the_document_cancelled(bool cancelled)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, v1) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        await PrintAndHandOverAsync(w, doc, v1);
        var v2 = await NextVersionAsync(w, doc, v1, d => d.Source("hba1c", null));
        if (cancelled) await CancelDocAsync(w.Doctor, doc, v2);

        await UnlinkOkAsync(w.Q, s.Report, w.P1);

        var row = Assert.Single(await UnlinkedDocumentsAsync(w.Doctor, s.Report));
        Assert.Equal((1, false, cancelled), ((int)row["versionNumber"]!, (bool)row["isCurrent"]!, (bool)row["cancelled"]!));
        Assert.Equal((true, true, w.Today, ""), OutsideOf(row));
        Assert.Contains("unlinked", (await RowAsync(w.Doctor, doc, v1)).ToJsonString(), StringComparison.Ordinal); // 患者の一覧の第1版の行にも出る
    }

    // ---------- K5・DOC-06：測定の一覧の血圧 ----------

    private static JsonObject[] CandidateRows(JsonNode candidates, string field) =>
        [.. Objects(FieldIn(candidates, field)).Where(o => o.ContainsKey("insertable"))];

    private static Doc Pairs(Doc doc, params (Src Source, string? Source2)[] rows)
    {
        doc["measurements"]["sources"] = new JsonArray(rows.Select(r => (JsonNode?)Doc.SourceJson(r.Source, r.Source2)).ToArray());
        return doc;
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-586")]
    public async Task DOC06_K5_HZ586_blood_pressure_in_the_list_of_measurements_is_offered_inserted_and_printed_only_as_a_pair()
    {
        var w = await WorldAsync();
        var pre = await PreinterviewAsync(w.Q, w.P1, w.E1, (Sbp, "138"), (Dbp, "82"), (Weight, "72.5"));
        var second = await PreinterviewAsync(w.Q, w.P1, await SecondEncounterAsync(w.Q, w.P1), (Sbp, "141")); // 上だけの予診
        var (sbp, dbp, weight, alone) = (await PreAsync(pre, Sbp), await PreAsync(pre, Dbp), await PreAsync(pre, Weight), await PreAsync(second, Sbp));
        var third = await PreinterviewAsync(w.Q, w.P2, w.E2, (Sbp, "118"), (Dbp, "67"));
        var letter = await LetterAsync(w);

        // 候補：組の1行と体重の1行だけ。上だけの予診・下だけの行は出ない
        var rows = CandidateRows(await CandidatesOfAsync(w.Doctor, letter), "measurements");
        Assert.Equal(new[] { sbp.Id, weight.Id }.Order(StringComparer.Ordinal), rows.Select(r => (string)r["sourceId"]!).Order(StringComparer.Ordinal));
        var pair = rows.Single(r => (string)r["sourceId"]! == sbp.Id);
        Assert.Equal((dbp.Id, "138", "82", true), ((string)pair["source2Id"]!, (string)pair["value"]!, (string)pair["value2"]!, (bool)pair["insertable"]!));
        Assert.Null(rows.Single(r => (string)r["sourceId"]! == weight.Id)["value2"]);

        // 上だけ・下だけ・上下の入れ替え・別の予診の版の上と下・同じ値の2つ・血圧でない項目の組は、どれも 400 で何も書かない
        foreach (var (what, wrong) in new (string, (Src, string?)[])[]
                 {
                     ("上だけ", [(sbp, null)]), ("下だけ", [(dbp, null)]), ("上下の入れ替え", [(dbp, sbp.Id)]), ("別の予診の版の上と下", [(alone, dbp.Id)]), ("上と下が同じ", [(sbp, sbp.Id)]),
                     ("体重と下", [(weight, dbp.Id)]), ("上と体重", [(sbp, weight.Id)]), ("正しい行と上だけ", [(weight, null), (sbp, null)]),
                 })
        {
            var before = await DocumentsFingerprintAsync(w.Tenant);
            var (raw, _) = await FailAsync(await SaveRawAsync(w.Doctor, Pairs(await LoadAsync(letter.Id), wrong)), HttpStatusCode.BadRequest, "source-field-mismatch");
            Assert.True(before == await DocumentsFingerprintAsync(w.Tenant), $"{what}：400 なのに行が変わった");
            IdentifierNoise.AssertNumberNotShown("138", Regex.Unescape(raw), $"{what}の応答"); // ID・時刻の数字と偶然重なっても落ちない照らし方
        }

        // 別の患者の組は、患者の照らしで止まる
        await RefusedAsync(w, letter, 1, HttpStatusCode.Conflict, "document-source-not-of-patient",
            async () => await SaveRawAsync(w.Doctor, Pairs(await LoadAsync(letter.Id), (await PreAsync(third, Sbp), (await PreAsync(third, Dbp)).Id))));

        var saved = await LoadAsync(letter.Id);
        await ReadAsync(await SaveRawAsync(w.Doctor, Pairs(saved, (sbp, dbp.Id), (weight, null))));
        var version = await FinalizeDocAsync(w.Doctor, await LoadAsync(letter.Id));
        var printed = await PrintOkAsync(w.Clerk, letter, version);
        var lines = LinesOf(printed).Select(l => l.Text).ToArray();
        Assert.Contains($"血圧 138/82 mmHg（{SlashDate(w.Today)} 測定）", lines);
        Assert.Single(lines, l => l.Contains("138", StringComparison.Ordinal) || l.Contains("82 ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("72.5 kg", StringComparison.Ordinal));

        // 組のどちらかが変われば、渡せない
        await CorrectPreAsync(w.Q, pre, (Sbp, "138"), (Dbp, "84"), (Weight, "72.5"));
        await CannotHandOutAsync(w, letter, version, SourceChanged);
        Assert.Contains("※出所が訂正された", StatesOf(await CopyPrintOkAsync(w.Doctor, letter, version)));
    }

    /// <summary>組の血圧は、1つの予診から上と下の2行に分かれて同じ一覧に2回入れられない。</summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-586")]
    public async Task DOC06_K5_an_unchanged_pair_can_be_saved_again_and_the_correction_keeps_it()
    {
        var w = await WorldAsync();
        var pre = await PreinterviewAsync(w.Q, w.P1, w.E1, (Sbp, "138"), (Dbp, "82"));
        var (sbp, dbp) = (await PreAsync(pre, Sbp), await PreAsync(pre, Dbp));
        var letter = await LetterAsync(w);
        await ReadAsync(await SaveRawAsync(w.Doctor, Pairs(letter, (sbp, dbp.Id))));
        await ReadAsync(await SaveRawAsync(w.Doctor, Pairs(await LoadAsync(letter.Id), (sbp, dbp.Id)))); // 変えない保存
        var v1 = await FinalizeDocAsync(w.Doctor, await LoadAsync(letter.Id));
        var v2 = await NextVersionAsync(w, letter, v1, d => Pairs(d, (sbp, dbp.Id)));
        foreach (var version in new[] { v1, v2 })
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.version_source WHERE version_id = @v AND source_id = @s AND source2_id = @d AND value_text = '138' AND value2_text = '82'",
                ("v", Guid.Parse(version)), ("s", Guid.Parse(sbp.Id)), ("d", Guid.Parse(dbp.Id))));
    }

    // ---------- K6・DOC-35 ----------

    /// <summary>
    /// 読みの口の上限（5000件）を超える身長だけの予診（1日に100件）を新しい日に置き、体重は切れ目の日に2件、その10日前に1件だけある患者。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-598")]
    public async Task DOC35_K6_HZ598_when_the_read_is_cut_the_first_answer_may_be_empty_but_leads_to_the_older_values_each_exactly_once()
    {
        var w = await WorldAsync();
        var height = await PreinterviewAsync(w.Q, w.P1, w.E1, (Height, "165.2"));
        var weight = await PreinterviewAsync(w.Q, w.P1, await SecondEncounterAsync(w.Q, w.P1), (Weight, "72.5"));
        // n 件目は (n-1)/100+1 日前。5060件なので51日にわたり、新しいほうから5000件（今日の1件を含む）を読むと、50日前の途中で切れる
        await CopyPreinterviewAsync(height, 5060, "(g.n - 1) / 100 + 1");
        await CopyPreinterviewAsync(weight, 3, "CASE g.n WHEN 3 THEN 60 ELSE 50 END");
        await ExecAdminAsync("""
            SET session_replication_role = replica;
            DELETE FROM records.preinterview_measurement WHERE version_id = @v; DELETE FROM records.preinterview_version WHERE id = @v; DELETE FROM records.preinterview WHERE id = @p;
            """, ("v", Guid.Parse(weight.VersionId)), ("p", Guid.Parse(weight.Id)));
        var expected = JsonNode.Parse((string)(await ScalarAdminAsync("SELECT json_agg(m.id::text)::text FROM records.preinterview_measurement m JOIN records.preinterview_version v ON v.tenant_id = m.tenant_id AND v.id = m.version_id JOIN records.measurement_item i ON i.tenant_id = m.tenant_id AND i.id = m.item_id WHERE v.patient_id = @p AND i.standard_kind = @k",
            ("p", Guid.Parse(w.P1)), ("k", Weight)))!)!.AsArray().Select(x => (string)x!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(3, expected.Length);
        var doc = await PlanAsync(w);

        var seen = new List<string>();
        var (before, pages) = ("", 0);
        while (true)
        {
            var field = FieldIn(await ReadAsync(await w.Doctor.GetAsync(At(doc, "/source-candidates") + before)), "weight");
            var rows = CandidateRows(field, "weight").Select(r => (string)r["sourceId"]!).ToArray();
            if (++pages == 1)
            {
                Assert.Empty(rows);
                Assert.True((bool)field["truncated"]!, "体重が1件も出ないのに、切れたことを言わない（「ほかにない」と読まれる）");
                Assert.Equal(DaysFrom(w.Today, -49), (string?)field["nextBefore"]); // 切れ目の日（50日前）の翌日
            }

            seen.AddRange(rows);
            if (!(bool)field["truncated"]!) break;
            Assert.True(field["nextBefore"] is not null && pages < 10, "切れたと言うのに、続きへ進めない");
            before = $"&before={(string)field["nextBefore"]!}";
        }

        Assert.Equal(expected, seen.Order(StringComparer.Ordinal).ToArray()); // 3件とも1回ずつ
    }

    /// <summary>予診（1つの測定）を count 件に写す（API で作ると数千回の要求が要るため、管理用の接続で写す）。daysBack は n（1から）を使う、何日前にするかの式。</summary>
    private Task CopyPreinterviewAsync(Pre pre, int count, string daysBack) => ExecAdminAsync($"""
        SET session_replication_role = replica;
        CREATE TEMP TABLE g AS SELECT n, gen_random_uuid() AS pid, gen_random_uuid() AS vid FROM generate_series(1, @n) n;
        INSERT INTO records.preinterview SELECT r.* FROM g, records.preinterview x,
          jsonb_populate_record(NULL::records.preinterview, to_jsonb(x) || jsonb_build_object('id', g.pid, 'create_request_id', gen_random_uuid())) r WHERE x.id = @p;
        INSERT INTO records.preinterview_version SELECT r.* FROM g, records.preinterview_version x,
          jsonb_populate_record(NULL::records.preinterview_version, to_jsonb(x) || jsonb_build_object('id', g.vid, 'preinterview_id', g.pid, 'request_id', gen_random_uuid(),
            'measured_at', x.measured_at - make_interval(days => ({daysBack})::int))) r WHERE x.id = @v;
        INSERT INTO records.preinterview_measurement SELECT r.* FROM g, records.preinterview_measurement x,
          jsonb_populate_record(NULL::records.preinterview_measurement, to_jsonb(x) || jsonb_build_object('id', gen_random_uuid(), 'version_id', g.vid)) r WHERE x.version_id = @v;
        """, ("n", count), ("p", Guid.Parse(pre.Id)), ("v", Guid.Parse(pre.VersionId)));
}
