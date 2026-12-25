using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 確定した後の印・知らせ・渡せない理由の符号（#550 の B。docs/specs/documents.md 6.7・6.8 の表・7.1、13.1 の DOC-16・17・36 と、#550 の申し送り R2・R3）の受入試験。実装より先に qa が書いた。
/// 印刷・交付が止まること、渡した（刷った）古い版が一覧に出ること、件数、needsAttention は C の受入試験に置く（印刷と交付の行がないと作れない）。
///
/// 設計メモが決めていなくて推測した点：
/// M1 写した元の状態は、写した欄の入れ物の copiedSourceState。知らせの一覧は notices[]（fieldKey・kind・observedId。W7 と同じ）で、まだ確かめていないものだけが並ぶ。
/// M2 患者の一覧の版の行は、変わった差し込みを、欄の符号と sourceState で並べる（6.7 の「版ごとに出所の変化を並べる」）。
/// M3 unlinkNotices[].documentVersions[] の項目は documentId・kind・versionNumber・isCurrent・cancelled・draft（6.7 の並びから）。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550SourceMarkTests : Issue550Base
{
    private static string[] StatesOf(JsonNode version) =>
        [.. Objects(version).Where(o => o["sourceState"] is JsonValue).Select(o => (string)o["sourceState"]!).Where(s => s != "current").Distinct().Order(StringComparer.Ordinal)];

    /// <summary>文書・版の中身・患者の一覧（医師）の3つの読みから、その版の入れ物を返す。</summary>
    private static async Task<(string Place, JsonObject Version)[]> EverywhereAsync(Browser doctor, Doc doc, string versionId) =>
    [
        ("文書", VersionIn(await GetDocAsync(doctor, doc), versionId)),
        ("版の中身", VersionIn(await GetVersionAsync(doctor, doc, versionId), versionId)),
        ("患者の一覧", VersionIn(DocRowIn(await PatientDocsAsync(doctor, doc.PatientId), doc.Id), versionId)),
    ];

    private static (string Field, string Kind, string Observed)[] OpenNoticesOf(JsonNode version) =>
        [.. (version["notices"] as JsonArray ?? throw new Xunit.Sdk.XunitException("版に notices がない")).Select(n => ((string)n!["fieldKey"]!, (string)n["kind"]!, (string)n["observedId"]!))];

    private static async Task<string?> BlockAsync(World w, Doc doc, string versionId, Browser? browser = null) =>
        BlockOf(VersionIn(DocRowIn(await PatientDocsAsync(browser ?? w.Clerk, doc.PatientId), doc.Id), versionId));

    /// <summary>訂正を1回通す。edit で下書きを変え、理由を付けて確定する。</summary>
    private async Task<string> CorrectedAsync(World w, Doc doc, string baseVersion, Func<Doc, Doc> edit)
    {
        var draft = await CorrectAsync(w.Doctor, doc, baseVersion);
        draft.CorrectionReason = "架空の理由：直し";
        return await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, edit(draft)));
    }

    // ---------- DOC-16：出所の印 ----------

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-588")]
    [Trait("Hazard", "HZ-589")]
    [InlineData("予診の訂正", "weight")]
    [InlineData("予診の取消", "weight")]
    [InlineData("検査結果の訂正", "hba1c")]
    [InlineData("結び付けの取消", "hba1c")]
    [InlineData("結び付けの取消", "labs")]
    [InlineData("病名の訂正", "diseases")]
    [InlineData("病名の取消", "diseases")]
    [InlineData("処方の訂正", "drugs")]
    [InlineData("処方の取消", "drugs")]
    public async Task DOC16_HZ588_HZ589_a_source_changed_after_the_finalization_is_marked_at_every_read_and_the_version_itself_does_not_change(string change, string field)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var isPlan = field is "weight" or "hba1c";
        var source = field switch { "weight" => s.Weight, "hba1c" or "labs" => s.Hba1c, "diseases" => s.Disease, _ => s.Rx };
        var doc = await SaveDocAsync(w.Doctor, isPlan ? WithValues(await PlanAsync(w), s) : WithLists(await LetterAsync(w), s));
        var version = await FinalizeDocAsync(w.Doctor, doc);
        var print = await VersionPrintAsync(version);
        foreach (var (place, row) in await EverywhereAsync(w.Doctor, doc, version)) Assert.True(StatesOf(row).Length == 0, $"{place}：変わる前から印がある");
        Assert.Null(await BlockAsync(w, doc, version));

        var (_, state) = await ChangeAsync(w, s, change);

        foreach (var (place, row) in await EverywhereAsync(w.Doctor, doc, version))
        {
            Assert.True(StatesOf(row) is [var only] && only == state, $"{place}：{string.Join("・", StatesOf(row))}（{state} のはず）");
            Assert.Contains($"\"{field}\"", row.ToJsonString(), StringComparison.Ordinal);
        }

        Assert.Equal(state, StateIn(VersionIn(await GetVersionAsync(w.Doctor, doc, version), version), source.Id));
        Assert.Equal(print, await VersionPrintAsync(version));
        Assert.Equal("document-source-changed", await BlockAsync(w, doc, version));

        // 訂正で差し込みを外しても、文書を取消しても、古い版の印は残る
        var v2 = await CorrectedAsync(w, doc, version, d => isPlan ? field == "weight" ? d.Source("weight", null).Source("height", null).Source("bp", null) : d.Source("hba1c", null).Source("fpg", null) : d.List(field).List("measurements").List("labs"));
        Assert.Equal(state, StateIn(VersionIn(await GetVersionAsync(w.Doctor, doc, version), version), source.Id));
        Assert.Empty(StatesOf(VersionIn(await GetDocAsync(w.Doctor, doc), v2)));
        await CancelDocAsync(w.Doctor, doc, v2);
        Assert.Equal(state, StateIn(VersionIn(await GetVersionAsync(w.Doctor, doc, version), version), source.Id));
        Assert.Equal(print, await VersionPrintAsync(version));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-589")]
    public async Task DOC16_HZ589_the_physician_is_told_that_the_link_was_cancelled_but_not_whose_result_it_was()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var doc = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", s.Hba1c));
        var version = await FinalizeDocAsync(w.Doctor, doc);
        await UnlinkOkAsync(w.Q, s.Report, w.P1);
        AssertSuccess(await LinkNoOrderAsync(w.Q.C, s.Report, w.P2, expectedLinkNo: 2, reason: "結び直し（試験の理由）"));

        foreach (var url in new[] { At(doc), At(doc, $"/versions/{version}"), $"{Api}/{w.P1}/documents" })
        {
            using var response = await w.Doctor.GetAsync(url);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, raw);
            Assert.Contains("unlinked", raw, StringComparison.Ordinal);
            Assert.DoesNotContain(w.P2, raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(w.E2, raw, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-599")]
    public async Task DOC16_DOC36_when_the_lab_results_cannot_be_read_the_state_is_unknown_and_the_row_stays_in_the_list()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var doc = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", s.Hba1c));
        var version = await FinalizeDocAsync(w.Doctor, doc);
        var letter = await LetterAsync(w);
        var letterVersion = await FinalizeDocAsync(w.Doctor, letter);
        await BreakLabReadsAsync();
        try
        {
            foreach (var (place, row) in await EverywhereAsync(w.Doctor, doc, version)) Assert.True(StatesOf(row) is ["unknown"], $"{place}：{string.Join("・", StatesOf(row))}");
            Assert.Equal("document-source-unreadable", await BlockAsync(w, doc, version));
            Assert.Null(await BlockAsync(w, letter, letterVersion)); // 検査結果のない文書は渡せる
        }
        finally
        {
            await RestoreLabReadsAsync();
        }

        Assert.Null(await BlockAsync(w, doc, version));
    }

    // ---------- DOC-16：写した元の変化 ----------

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-584")]
    [Trait("Hazard", "HZ-140")]
    [InlineData("取消", false)]
    [InlineData("訂正", false)]
    [InlineData("取消", true)]
    [InlineData("訂正", true)]
    public async Task DOC16_HZ584_a_change_of_the_plan_it_was_copied_from_is_told_also_through_one_plan_between_until_a_physician_acknowledges_it(string change, bool throughOne)
    {
        var w = await WorldAsync();
        var (a, v1) = await FinalPlanAsync(w);
        var (b, copied) = await CopiedPlanAsync(w, v1);
        if (throughOne) (b, copied) = await CopiedPlanAsync(w, copied);
        Assert.Empty(OpenNoticesOf(VersionIn(await GetDocAsync(w.Doctor, b), copied)));

        string observed;
        if (change == "取消") await CancelDocAsync(w.Doctor, a, observed = v1);
        else observed = await CorrectedAsync(w, a, v1, d => d.Text("goal", "直した目標"));

        var kind = change == "取消" ? "copied_cancelled" : "copied_superseded";
        foreach (var (place, row) in await EverywhereAsync(w.Doctor, b, copied)) Assert.True(OpenNoticesOf(row) is [var only] && only == ("goal", kind, observed), $"{place} の知らせが違う");
        if (!throughOne) Assert.Equal(change == "取消" ? "cancelled" : "superseded", (string)FieldIn(VersionIn(await GetVersionAsync(w.Doctor, b, copied), copied), "goal")["copiedSourceState"]!);
        Assert.Equal("document-notices-unacknowledged", await BlockAsync(w, b, copied));

        // 確かめは、今の知らせとちょうど同じ一覧だけ
        foreach (var wrong in new[] { new JsonArray(), Notices(("goal", kind, Guid.NewGuid().ToString())), Notices(("goal", kind, observed), ("guidance", kind, observed)) })
        {
            var before = await DocumentsFingerprintAsync(w.Tenant);
            using var response = await AcknowledgeRawAsync(w.DoctorB, b, copied, wrong);
            Assert.True(response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest, $"{(int)response.StatusCode}");
            Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        }

        await ReadAsync(await AcknowledgeRawAsync(w.DoctorB, b, copied, Notices(("goal", kind, observed)))); // 医師なら誰でも

        foreach (var (place, row) in await EverywhereAsync(w.Doctor, b, copied)) Assert.True(OpenNoticesOf(row).Length == 0, $"{place}：確かめた知らせがまだ出る");
        Assert.Null(await BlockAsync(w, b, copied));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document_notice_ack WHERE version_id = @v AND kind = @k AND observed_id = @o AND acknowledged_by = @s",
            ("v", Guid.Parse(copied)), ("k", kind), ("o", Guid.Parse(observed)), ("s", Guid.Parse(w.DoctorBId))));

        // その版から写した次の文書では、同じ知らせは出ず（知らせなしで確定できる）、別の変化は出る
        var (next, nextVersion) = await CopiedPlanAsync(w, copied);
        Assert.Empty(OpenNoticesOf(VersionIn(await GetDocAsync(w.Doctor, next), nextVersion)));
        await CancelDocAsync(w.Doctor, b, copied);
        Assert.Equal([("goal", "copied_cancelled", copied)], OpenNoticesOf(VersionIn(await GetDocAsync(w.Doctor, next), nextVersion)));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-584")]
    public async Task DOC16_R3_the_older_version_of_the_same_document_is_not_counted_as_a_changed_copy_source()
    {
        var w = await WorldAsync();
        var (a, v1) = await FinalPlanAsync(w);
        var (b, copied) = await CopiedPlanAsync(w, v1); // A の第1版 → B
        var correction = await CopyAsync(w.Doctor, await CorrectAsync(w.Doctor, a, v1), copied, ["goal"], "goal"); // B → A の第2版
        correction.CorrectionReason = "架空の理由：直し";

        var v2 = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, correction)); // 知らせなしで確定できる

        Assert.Equal(copied, (string?)(await VersionFieldAsync(v2, "goal"))["copied_from_version_id"]);
        foreach (var (place, row) in await EverywhereAsync(w.Doctor, a, v2)) Assert.True(OpenNoticesOf(row).Length == 0, $"{place}：自分の古い版が知らせに出た");
        Assert.Null(await BlockAsync(w, a, v2));
        Assert.Equal([("goal", "copied_superseded", v2)], OpenNoticesOf(VersionIn(await GetDocAsync(w.Doctor, b), copied))); // B には出る（写した元の訂正）
    }

    // ---------- DOC-16：取り込めていない訂正 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-540")]
    [Trait("Hazard", "HZ-588")]
    public async Task DOC16_R2_HZ540_a_refused_correction_is_told_while_the_value_stays_current_and_the_same_contents_again_do_not_bring_the_notice_back()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var doc = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", s.Hba1c).Source("weight", s.Weight));
        var version = await FinalizeDocAsync(w.Doctor, doc);

        await BlockedCorrectionAsync(w, s.Accession, "7.95");

        var first = await RejectionIdAsync(s.Report);
        foreach (var (place, row) in await EverywhereAsync(w.Doctor, doc, version))
        {
            Assert.True(StatesOf(row).Length == 0, $"{place}：値は今の値のまま");
            Assert.True(OpenNoticesOf(row) is [var only] && only == ("hba1c", "lab_blocked_correction", first), $"{place} の知らせが違う");
        }

        var field = FieldIn(VersionIn(await GetVersionAsync(w.Doctor, doc, version), version), "hba1c");
        Assert.True((bool)Objects(field).First(o => o.ContainsKey("blockedCorrection"))["blockedCorrection"]!);
        Assert.Equal("document-notices-unacknowledged", await BlockAsync(w, doc, version));
        await ReadAsync(await AcknowledgeRawAsync(w.Doctor, doc, version, Notices(("hba1c", "lab_blocked_correction", first))));
        Assert.Null(await BlockAsync(w, doc, version));

        // R2：検査会社が同じ中身のファイルを送り直しても、確かめ直しは要らない
        await BlockedCorrectionAsync(w, s.Accession, "7.95");
        Assert.NotEqual(first, await RejectionIdAsync(s.Report));
        Assert.Null(await BlockAsync(w, doc, version));
        Assert.Empty(OpenNoticesOf(VersionIn(await GetDocAsync(w.Doctor, doc), version)));

        // 別の中身の訂正なら、また知らせる
        await BlockedCorrectionAsync(w, s.Accession, "8.88");
        Assert.Equal([("hba1c", "lab_blocked_correction", await RejectionIdAsync(s.Report))], OpenNoticesOf(VersionIn(await GetDocAsync(w.Doctor, doc), version)));
        Assert.Equal("document-notices-unacknowledged", await BlockAsync(w, doc, version));
    }

    // ---------- DOC-17：結び付けの取消の知らせ ----------

    private static async Task<JsonObject[]> UnlinkDocumentsAsync(World w, string reportId)
    {
        var notice = Items(await PendingOkAsync(w.Doctor), "unlinkNotices").Single(n => (string)n["reportId"]! == reportId);
        return [.. (notice["documentVersions"] as JsonArray ?? throw new Xunit.Sdk.XunitException("取消の知らせに documentVersions がない")).Select(x => x!.AsObject())];
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-528")]
    public async Task DOC17_HZ589_the_notice_of_a_cancelled_link_names_the_documents_that_still_carry_the_value_and_only_those()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        async Task<Doc> WithLab(string encounter) => await SaveDocAsync(w.Doctor, (await PlanAsync(w, null, encounter)).Source("hba1c", s.Hba1c));
        var final = await WithLab(w.E1);
        var finalVersion = await FinalizeDocAsync(w.Doctor, final);
        var cancelled = await WithLab(w.E1);
        var cancelledVersion = await FinalizeDocAsync(w.Doctor, cancelled);
        await CancelDocAsync(w.Doctor, cancelled, cancelledVersion);
        var discarded = await WithLab(w.E1);
        await DiscardDocAsync(w.Doctor, discarded);
        var open = await WithLab(w.E1);
        // 下書きの中で外した差し込み、差し込みのない文書
        var letter = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("labs", s.Hba1c));
        await SaveDocAsync(w.Doctor, letter.List("labs"));
        var theirs = await FinalPlanAsync(w, w.E2, w.P2);

        await UnlinkOkAsync(w.Q, s.Report, w.P1);

        var rows = await UnlinkDocumentsAsync(w, s.Report);
        Assert.Equal(new[] { final.Id, cancelled.Id, open.Id }.Order(StringComparer.Ordinal), rows.Select(r => (string)r["documentId"]!).Order(StringComparer.Ordinal));
        JsonObject Row(Doc d) => rows.Single(r => (string)r["documentId"]! == d.Id);
        Assert.Equal(("care_plan", 1, true, false), ((string)Row(final)["kind"]!, (int)Row(final)["versionNumber"]!, (bool)Row(final)["isCurrent"]!, (bool)Row(final)["cancelled"]!));
        Assert.True((bool)Row(cancelled)["cancelled"]!);
        Assert.True((bool)Row(open)["draft"]!);
        Assert.NotEqual(true, (bool?)Row(final)["draft"]);
        var raw = new JsonArray(rows.Select(r => (JsonNode?)r.DeepClone()).ToArray()).ToJsonString(Plain);
        foreach (var hidden in new[] { "7.45", "架空の目標", theirs.Doc.Id }) Assert.DoesNotContain(hidden, IdentifierNoise.StripTimingFractions(raw), StringComparison.OrdinalIgnoreCase); // 値と中身は返さない
        Assert.NotEmpty(finalVersion);

        // 管理栄養士・医事職員も読む「結果への対応の一覧」には、文書の項目がない
        foreach (var browser in new[] { w.Doctor, w.Dietitian, w.Clerk })
        {
            using var followups = await browser.GetAsync("/api/lab-followups");
            var text = await followups.Content.ReadAsStringAsync(Ct);
            foreach (var hidden in new[] { "documentVersions", final.Id }) Assert.DoesNotContain(hidden, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------- DOC-36：渡し忘れの印と、渡せない理由の符号 ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-599")]
    public async Task DOC36_HZ599_the_clerk_sees_a_draft_a_finalized_document_and_a_correction_in_progress_of_every_physician()
    {
        var w = await WorldAsync();
        async Task<JsonObject> Row(Doc d) => DocRowIn(await PatientDocsAsync(w.Clerk, w.P1), d.Id);
        var plan = await PlanAsync(w, w.DoctorB);
        var letter = await LetterAsync(w);
        var draft = (await Row(plan))["draft"]!;
        Assert.Equal(("new", "試験 職員41", false), ((string)draft["kind"]!, (string)draft["authorName"]!, (bool)draft["isMine"]!));
        Assert.NotNull(draft["lastSavedAt"]);
        Assert.Equal("new", (string)(await Row(letter))["draft"]!["kind"]!); // 同じ受付の療養計画書と紹介状は別々に出る

        var v1 = await FinalizeDocAsync(w.DoctorB, plan);
        var row = await Row(plan);
        Assert.Null(row["draft"]);
        Assert.Null(BlockOf(VersionIn(row, v1)));
        Assert.Equal((w.E1, true), ((string)row["encounter"]!["encounterId"]!, (bool)row["encounter"]!["isToday"]!));

        var correction = await CorrectAsync(w.Doctor, plan, v1);
        row = await Row(plan);
        Assert.Equal("correction", (string)row["draft"]!["kind"]!);
        Assert.Equal("correction-in-progress", BlockOf(VersionIn(row, v1)));
        await DiscardDocAsync(w.DoctorB, correction);
        row = await Row(plan);
        Assert.Null(row["draft"]);
        Assert.Null(BlockOf(VersionIn(row, v1)));

        var v2 = await CorrectedAsync(w, plan, v1, d => d.Text("goal", "直した目標"));
        row = await Row(plan);
        Assert.Null(BlockOf(VersionIn(row, v2)));
        Assert.Equal("version-not-latest", BlockOf(VersionIn(row, v1)));

        await DiscardDocAsync(w.Doctor, letter);
        Assert.True((await PatientDocsAsync(w.Clerk, w.P1))["documents"]!.AsArray().All(d => d!["draft"] is null), "破棄した下書きが「書きかけ」に残った");
        await CancelDocAsync(w.Doctor, plan, v2);
        Assert.Equal("document-cancelled", BlockOf(VersionIn(await Row(plan), v2)));
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-590")]
    public async Task DOC36_HZ590_the_reason_code_is_the_first_of_the_design_table_when_several_apply()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (_, source) = await FinalPlanAsync(w);
        var draft = await CopiedDraftAsync(w, source);
        var doc = await SaveDocAsync(w.Doctor, draft.Source("weight", s.Weight).Source("hba1c", s.Hba1c));
        var version = await FinalizeDocAsync(w.Doctor, doc);
        var birth = (string)(await OpenAsync(w.Clerk, w.P1))["birthDate"]!;
        async Task Birth(string date) => AssertSuccess(await CorrectAsync(w.Clerk, w.P1, await OpenAsync(w.Clerk, w.P1), birthDate: date, reason: "試験用の訂正"));

        // 表の下から順に、条件を1つずつ重ねる
        await BlockedCorrectionAsync(w, s.Accession, "7.95");
        Assert.Equal("document-notices-unacknowledged", await BlockAsync(w, doc, version));
        await VoidPreAsync(w.Q, s.Pre);
        Assert.Equal("document-source-changed", await BlockAsync(w, doc, version));
        await BreakLabReadsAsync();
        try
        {
            Assert.Equal("document-source-unreadable", await BlockAsync(w, doc, version));
            await Birth("1979-01-31");
            Assert.Equal("patient-birth-date-changed", await BlockAsync(w, doc, version));
        }
        finally
        {
            await RestoreLabReadsAsync();
        }

        Assert.Equal("patient-birth-date-changed", await BlockAsync(w, doc, version, w.Nurse));
        await Birth(birth); // 元の値に戻すと、次の条件に戻る
        Assert.Equal("document-source-changed", await BlockAsync(w, doc, version));
        await Birth("1979-01-31");
        var correction = await CorrectAsync(w.Doctor, doc, version);
        Assert.Equal("correction-in-progress", await BlockAsync(w, doc, version));
        await DiscardDocAsync(w.Doctor, correction);
        var fixedVersion = await FinalizeAfterBlockAsync(w, doc, version);
        Assert.Equal("version-not-latest", await BlockAsync(w, doc, version));
        Assert.Null(await BlockAsync(w, doc, fixedVersion)); // 訂正の版は、今の生年月日と今の出所で照らし直した
        await CancelDocAsync(w.Doctor, doc, fixedVersion);
        Assert.Equal("document-cancelled", await BlockAsync(w, doc, version));
    }

    private Task<string> FinalizeAfterBlockAsync(World w, Doc doc, string version) => CorrectedAsync(w, doc, version, d => d.Source("weight", null).Source("hba1c", null));

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    public async Task DOC36_HZ590_a_changed_name_is_told_to_every_reader_without_the_value_and_an_address_is_not()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        async Task<string[]> ChangedAsync(Browser browser)
        {
            var row = VersionIn(DocRowIn(await PatientDocsAsync(browser, w.P1), doc.Id), version);
            return [.. (row["patientDemographicsChanged"] as JsonArray ?? []).Select(x => (string)x!).Order(StringComparer.Ordinal)];
        }

        AssertSuccess(await CorrectAsync(w.Clerk, w.P1, await OpenAsync(w.Clerk, w.P1), address: "架空県架空市7-7-7"));
        Assert.Empty(await ChangedAsync(w.Clerk));
        AssertSuccess(await CorrectAsync(w.Clerk, w.P1, await OpenAsync(w.Clerk, w.P1), name: "改姓　太郎", reason: "試験用の訂正"));
        var current = await CurrentVersionIdAsync(w.Q.S.Tenant, w.P1);

        foreach (var browser in new[] { w.Clerk, w.Nurse, w.Doctor })
        {
            Assert.Equal(["name"], await ChangedAsync(browser));
            using var response = await browser.GetAsync(At(doc));
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, raw);
            Assert.Contains(current, raw, StringComparison.OrdinalIgnoreCase); // 渡すときの確かめに使う、今の基本情報の版の ID
            Assert.DoesNotContain("改姓", raw, StringComparison.Ordinal); // 値は入れない
        }

        Assert.Null(await BlockAsync(w, doc, version)); // 氏名は渡せない理由にしない（職員の確かめで通す）
        AssertSuccess(await CorrectAsync(w.Clerk, w.P1, await OpenAsync(w.Clerk, w.P1), birthDate: "1979-01-31", reason: "試験用の訂正"));
        Assert.Equal(["birth_date", "name"], await ChangedAsync(w.Clerk));
        var v2 = await CorrectedAsync(w, doc, version, d => d); // 訂正の版は、今の登録を固定する
        Assert.Empty((VersionIn(DocRowIn(await PatientDocsAsync(w.Clerk, w.P1), doc.Id), v2)["patientDemographicsChanged"] as JsonArray) ?? []);
    }
}
