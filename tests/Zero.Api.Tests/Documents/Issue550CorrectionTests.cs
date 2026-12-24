using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 訂正・取消・破棄・受付の取消・二重送信（#550 の B。docs/specs/documents.md 5.3・5.5・6節の冒頭・6.2・6.6、13.1 の DOC-13・14・15・23）の受入試験。実装より先に qa が書いた。
/// DB の守り（生きている下書きは1つ、訂正の理由）は Issue550DatabaseTests。印刷・交付に使えないこと（DOC-14）は、B では一覧の handoutBlock で見て、印刷・交付そのものは C に置く。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
public sealed class Issue550CorrectionTests : Issue550Base
{
    private const string Reason = "架空の理由：目標の直し";

    /// <summary>訂正を始めて理由と目標を入れ、確定した版の ID を返す。</summary>
    private async Task<string> CorrectedAsync(World w, Browser doctor, Doc doc, string baseVersion, string goal)
    {
        var draft = await CorrectAsync(doctor, doc, baseVersion);
        draft.CorrectionReason = Reason;
        return await FinalizeDocAsync(doctor, await SaveDocAsync(doctor, draft.Text("goal", goal)));
    }

    // ---------- DOC-13：訂正 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Req", "REQ-320")]
    [Trait("Hazard", "HZ-103")]
    public async Task DOC13_another_physician_can_correct_the_reason_is_saved_with_the_draft_and_the_first_version_does_not_change()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var doc = await SaveDocAsync(w.Doctor, WithValues(await PlanAsync(w), s));
        var v1 = await FinalizeDocAsync(w.Doctor, doc);
        var before = await VersionPrintAsync(v1);

        var draft = await CorrectAsync(w.DoctorB, doc, v1);
        Assert.Equal((2, 1), (draft.Version, draft.Attempt));
        Assert.Equal("架空の目標甲", (string)draft["goal"]["text"]!); // 元の版の写し
        Assert.Equal(s.Weight.Id, (string)draft["weight"]["source"]!["sourceId"]!);
        Assert.Equal(["diet"], draft["focus"]["selected"]!.AsArray().Select(x => (string)x!));
        // 理由は空のまま保存できるが、確定できない
        (draft.EntryDate, draft.Round) = (DaysFrom(w.Today, -1), new JsonObject { ["kind"] = "continuation", ["number"] = 3 });
        draft = await SaveDocAsync(w.DoctorB, draft.Text("goal", "直した目標"));
        Assert.Equal((DaysFrom(w.Today, -1), "continuation", 3), (draft.EntryDate, (string)draft.Round!["kind"]!, (int)draft.Round["number"]!)); // 読み直すと残る
        await RefusedAsync(w, draft, 0, HttpStatusCode.BadRequest, "document-incomplete", () => FinalizeRawAsync(w.DoctorB, draft));
        draft.CorrectionReason = Reason;
        draft = await SaveDocAsync(w.DoctorB, draft);
        Assert.Equal(Reason, draft.CorrectionReason);
        Assert.Equal(Reason, (string)Objects(await GetDocAsync(w.DoctorB, draft)).First(o => o["correctionReason"] is not null)["correctionReason"]!);

        var v2 = await FinalizeDocAsync(w.DoctorB, draft);

        Assert.Equal(before, await VersionPrintAsync(v1));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document_version WHERE id = @v AND document_id = @d AND version_number = 2 AND finalized_by = @s AND physician_name = @n AND correction_reason = @r AND entry_date = @e::date AND plan_round_number = 3",
            ("v", Guid.Parse(v2)), ("d", Guid.Parse(doc.Id)), ("s", Guid.Parse(w.DoctorBId)), ("n", "試験 職員41"), ("r", Reason), ("e", DaysFrom(w.Today, -1))));
        Assert.Equal("直した目標", (string)(await VersionFieldAsync(v2, "goal"))["text"]!);
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC13_a_correction_reason_on_the_first_version_is_a_400()
    {
        var w = await WorldAsync();
        var doc = await PlanAsync(w);
        var before = await DocumentsFingerprintAsync(w.Tenant);
        doc.CorrectionReason = Reason;
        using var response = await SaveRawAsync(w.Doctor, doc);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-591")]
    public async Task DOC13_only_the_current_version_can_be_corrected_and_simultaneous_corrections_leave_one_draft()
    {
        var w = await WorldAsync();
        var (doc, v1) = await FinalPlanAsync(w);

        var both = await Task.WhenAll(StartCorrectionRawAsync(w.Doctor, doc, v1), StartCorrectionRawAsync(w.DoctorB, doc, v1));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], both.Select(r => r.StatusCode).Order());
        foreach (var response in both) response.Dispose();
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document_draft WHERE document_id = @d AND version_number = 2", ("d", Guid.Parse(doc.Id))));
        using (var third = await StartCorrectionRawAsync(w.Doctor, doc, v1)) Assert.Equal(HttpStatusCode.Conflict, third.StatusCode); // 生きている下書きがある間

        await DiscardDocAsync(w.Doctor, await LoadAsync(doc.Id));
        var v2 = await CorrectedAsync(w, w.Doctor, doc, v1, "直した目標");
        var before = await DocumentsFingerprintAsync(w.Tenant);
        using (var old = await StartCorrectionRawAsync(w.Doctor, doc, v1)) Assert.Equal(HttpStatusCode.Conflict, old.StatusCode); // 古い版から
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        await CorrectAsync(w.Doctor, doc, v2); // 対照
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC13_a_correction_can_be_started_again_after_its_draft_was_discarded_and_then_finalized()
    {
        var w = await WorldAsync();
        var (doc, v1) = await FinalPlanAsync(w);
        var first = await SaveDocAsync(w.Doctor, (await CorrectAsync(w.Doctor, doc, v1)).Text("goal", "捨てる書きかけ"));
        await DiscardDocAsync(w.DoctorB, first);

        var second = await CorrectAsync(w.DoctorB, doc, v1);

        Assert.Equal((2, 2), (second.Version, second.Attempt));
        Assert.Equal("架空の目標甲", (string)second["goal"]["text"]!); // 捨てた書きかけでなく、元の版の写し
        second.CorrectionReason = Reason;
        var v2 = await FinalizeDocAsync(w.DoctorB, await SaveDocAsync(w.DoctorB, second.Text("goal", "直した目標")));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document_version WHERE id = @v AND version_number = 2 AND draft_attempt_number = 2", ("v", Guid.Parse(v2))));
        await StatusAsync(await FinalizeRawAsync(w.Doctor, first), HttpStatusCode.Conflict);
    }

    /// <summary>符号が設計メモで1つに決まっていない 409（破棄した下書きの確定など）。状態だけを照らし、符号はどれでもよい。</summary>
    private static async Task StatusAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        using (response) Assert.True(response.StatusCode == status, $"{(int)status} のはずが {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
    }

    // ---------- DOC-14：取消・破棄 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-591")]
    public async Task DOC14_a_cancelled_document_cannot_be_corrected_copied_or_handed_out_and_its_version_does_not_change()
    {
        var w = await WorldAsync();
        var (doc, v1) = await FinalPlanAsync(w);
        var print = await VersionPrintAsync(v1);
        foreach (var reason in new[] { null, "", " 　", new string('あ', 201) })
            using (var response = await CancelDocRawAsync(w.Doctor, doc, v1, reason)) Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"理由「{reason?.Length}」字の取消が {(int)response.StatusCode}");
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM documents.document_cancellation WHERE tenant_id = @t", ("t", w.Tenant)));

        await CancelDocAsync(w.DoctorB, doc, v1); // 書き手でない医師も取消できる

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document_cancellation WHERE document_id = @d AND cancelled_version_id = @v AND cancelled_version_number = 1 AND cancelled_by = @s",
            ("d", Guid.Parse(doc.Id)), ("v", Guid.Parse(v1)), ("s", Guid.Parse(w.DoctorBId))));
        Assert.Equal(print, await VersionPrintAsync(v1));
        Assert.Equal("document-cancelled", BlockOf(VersionIn(await PatientDocsAsync(w.Clerk, w.P1), v1)));
        var target = await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care);
        var before = await DocumentsFingerprintAsync(w.Tenant);
        await StatusAsync(await StartCorrectionRawAsync(w.Doctor, doc, v1), HttpStatusCode.Conflict);
        await StatusAsync(await CancelDocRawAsync(w.Doctor, doc, v1), HttpStatusCode.Conflict); // 別の requestId のもう一度の取消
        await RefusedAsync(w, target, 0, HttpStatusCode.Conflict, "copy-source-not-current", () => CopyRawAsync(w.Doctor, target, v1, ["goal"]));
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC14_a_document_under_correction_or_not_finalized_or_with_a_newer_version_cannot_be_cancelled_by_the_version_shown()
    {
        var w = await WorldAsync();
        var (doc, v1) = await FinalPlanAsync(w);
        var draft = await CorrectAsync(w.Doctor, doc, v1);
        await RefusedAsync(w, doc, 0, HttpStatusCode.Conflict, "open-correction-exists", () => CancelDocRawAsync(w.Doctor, doc, v1));
        draft.CorrectionReason = Reason;
        var v2 = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, draft.Text("goal", "直した目標")));

        var before = await DocumentsFingerprintAsync(w.Tenant);
        await StatusAsync(await CancelDocRawAsync(w.Doctor, doc, v1), HttpStatusCode.Conflict); // 画面が見ていたのは古い版
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        await CancelDocAsync(w.Doctor, doc, v2);
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC14_another_physician_can_discard_a_draft_with_a_reason_without_seeing_its_contents()
    {
        var w = await WorldAsync();
        var doc = await PlanAsync(w, goal: "目印甲の書きかけ");
        using (var response = await DiscardRawAsync(w.DoctorB, doc, " ")) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var read = await w.DoctorB.GetAsync(At(doc)))
        {
            var raw = await read.Content.ReadAsStringAsync(Ct);
            Assert.True(read.IsSuccessStatusCode, raw);
            Assert.DoesNotContain("目印甲", raw, StringComparison.Ordinal);
            Assert.Contains("架空 医師一", raw, StringComparison.Ordinal); // 誰に聞くかは分かる
        }

        using (var discarded = await DiscardRawAsync(w.DoctorB, doc))
        {
            var raw = await discarded.Content.ReadAsStringAsync(Ct);
            Assert.True(discarded.IsSuccessStatusCode, raw);
            Assert.DoesNotContain("目印甲", raw, StringComparison.Ordinal);
        }

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.draft_discard WHERE document_id = @d AND version_number = 1 AND attempt_number = 1 AND discarded_by = @s",
            ("d", Guid.Parse(doc.Id)), ("s", Guid.Parse(w.DoctorBId))));
        // 版1の下書きを破棄した文書は作り直せない（新しい文書は作れる）
        var before = await DocumentsFingerprintAsync(w.Tenant);
        using (var again = await StartCorrectionRawAsync(w.Doctor, doc, Guid.NewGuid().ToString())) Assert.True(again.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound or HttpStatusCode.BadRequest, $"{(int)again.StatusCode}");
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care);
    }

    // ---------- DOC-15：受付 ----------

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-105")]
    [Trait("Hazard", "HZ-124")]
    [InlineData("下書き")]
    [InlineData("確定した文書")]
    [InlineData("訂正の下書き")]
    public async Task DOC15_HZ105_an_encounter_with_a_live_document_cannot_be_cancelled_until_it_is_discarded_or_cancelled(string live)
    {
        var w = await WorldAsync();
        var (doc, version) = live == "下書き" ? (await PlanAsync(w), "") : await FinalPlanAsync(w);
        if (live == "訂正の下書き") doc = await CorrectAsync(w.Doctor, doc, version);

        using (var refused = await CancelAsync(w.Clerk, w.E1, w.P1, "架空の理由：受付の誤り"))
        {
            var raw = await refused.Content.ReadAsStringAsync(Ct);
            Assert.True(refused.StatusCode == HttpStatusCode.Conflict, $"{(int)refused.StatusCode}：{raw}");
            Assert.Contains("\"document\"", raw, StringComparison.Ordinal); // 残りの種類
        }

        Assert.NotEqual("cancelled", await StatusOfAsync(w.Clerk, w.E1));
        if (live != "確定した文書") await DiscardDocAsync(w.DoctorB, doc); // 書き手が不在でも行き止まりにならない
        if (live != "下書き") await CancelDocAsync(w.DoctorB, doc, version);
        AssertSuccess(await CancelAsync(w.Clerk, w.E1, w.P1, "架空の理由：受付の誤り"));
        // 取消の受付には作れない
        await FailAsync(await CreateDocRawAsync(w.Doctor, w.E1, w.P1, w.Care), HttpStatusCode.Conflict, "encounter-cancelled");
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-105")]
    public async Task DOC15_HZ105_a_document_created_while_the_encounter_is_being_cancelled_does_not_stay_in_a_cancelled_encounter()
    {
        var w = await WorldAsync();
        for (var i = 0; i < 6; i++)
        {
            var encounter = await SecondEncounterAsync(w.Q, i % 2 == 0 ? w.P1 : w.P2);
            var patient = i % 2 == 0 ? w.P1 : w.P2;
            var (create, cancel) = (CreateDocRawAsync(w.Doctor, encounter, patient, w.Care), CancelAsync(w.Clerk, encounter, patient, "架空の理由：受付の誤り"));
            await Task.WhenAll(create, cancel);
            using var created = await create;
            using var cancelled = await cancel;
            Assert.True((int)created.StatusCode < 500 && (int)cancelled.StatusCode < 500, $"{(int)created.StatusCode}・{(int)cancelled.StatusCode}");
            var isCancelled = await StatusOfAsync(w.Clerk, encounter) == "cancelled";
            var documents = await CountAsync("SELECT count(*) FROM documents.document WHERE encounter_id = @e", ("e", Guid.Parse(encounter)));
            Assert.True(isCancelled ? documents == 0 : documents == 1, $"{i}回目：受付の取消 {isCancelled}、文書 {documents} 件");
            if (isCancelled) continue;
            await DiscardDocAsync(w.Doctor, await LoadAsync((string)(await JsonOf(created))!["documentId"]!));
            AssertSuccess(await CancelAsync(w.Clerk, encounter, patient, "架空の理由：受付の誤り"));
        }
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC15_a_second_open_draft_of_the_same_kind_by_the_same_physician_is_a_409_but_the_other_kind_and_the_other_physician_can_write()
    {
        var w = await WorldAsync();
        var first = await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care);

        var (raw, _) = await RefusedAsync(w, first, 0, HttpStatusCode.Conflict, "open-draft-exists", () => CreateDocRawAsync(w.Doctor, w.E1, w.P1, w.Care));

        Assert.Contains(first.Id, raw, StringComparison.OrdinalIgnoreCase); // 続きを開ける
        await NewDocAsync(w.Doctor, w.E1, w.P1, w.Referral);
        await NewDocAsync(w.DoctorB, w.E1, w.P1, w.Care);
        // 書きかけは受付の状態を変えず、診察の開始も止めない
        Assert.Equal("accepted", await StatusOfAsync(w.Clerk, w.E1));
        AssertSuccess(await StartAsync(w.Doctor, w.E1, w.P1));
    }

    // ---------- DOC-23：二重送信 ----------

    public static TheoryData<string> OpsWithRequestId() => [.. WriteOps.Where(o => o is not ("save" or "copies"))];

    [Theory]
    [MemberData(nameof(OpsWithRequestId))]
    [Trait("Req", "REQ-331")]
    public async Task DOC23_the_same_request_twice_is_the_same_result_with_one_row_and_other_contents_are_a_409(string op)
    {
        var w = await WorldAsync();
        var stage = await StageAsync(w, op);
        var requestId = Guid.NewGuid();
        var first = await ReadAsync(await SendOpAsync(w.Doctor, stage, requestId: requestId));
        var after = await DocumentsFingerprintAsync(w.Tenant);

        // 応答が届かず、状態が変わった後に送り直しても 200（「確定済み」などの 409 にしない）
        using (var again = await SendOpAsync(w.Doctor, stage, requestId: requestId))
        {
            var raw = await again.Content.ReadAsStringAsync(Ct);
            Assert.True(again.StatusCode == HttpStatusCode.OK, $"{(int)again.StatusCode}：{raw}");
            foreach (var name in new[] { "versionId", "versionNumber", "attemptNumber" })
                Assert.Equal(first[name]?.ToJsonString(), JsonNode.Parse(raw)![name]?.ToJsonString());
        }

        Assert.Equal(after, await DocumentsFingerprintAsync(w.Tenant));
        // 中身を変えた同じ requestId
        await RefusedAsync(w, stage.Doc, 0, HttpStatusCode.Conflict, "request-id-reused", () => SendOpAsync(w.Doctor, stage, body =>
        {
            switch (op)
            {
                case "discard" or "cancellation": body["reason"] = "架空の理由：違う理由"; break;
                case "finalize": body["expectedRevision"] = stage.Doc.Revision + 1; break;
                case "corrections": body["baseVersionId"] = Guid.NewGuid().ToString(); break;
                default: body["acknowledged"] = Notices(("goal", "copied_cancelled", Guid.NewGuid().ToString())); break;
            }
        }, requestId));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC23_creating_twice_makes_one_document_and_the_same_request_for_another_target_is_a_409()
    {
        var w = await WorldAsync();
        var requestId = Guid.NewGuid();
        var first = await ReadAsync(await CreateDocRawAsync(w.Doctor, w.E1, w.P1, w.Care, requestId));
        var again = await ReadAsync(await CreateDocRawAsync(w.Doctor, w.E1, w.P1, w.Care, requestId));
        Assert.Equal((string)first["documentId"]!, (string)again["documentId"]!);
        var doc = await LoadAsync((string)first["documentId"]!);
        await RefusedAsync(w, doc, 0, HttpStatusCode.Conflict, "request-id-reused", () => CreateDocRawAsync(w.Doctor, w.E1, w.P1, w.Referral, requestId));
        await RefusedAsync(w, doc, 0, HttpStatusCode.Conflict, "request-id-reused", () => CreateDocRawAsync(w.Doctor, w.E2, w.P2, w.Care, requestId));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document WHERE tenant_id = @t", ("t", w.Tenant)));

        // 別の文書の確定に、前の確定の requestId を使う
        var (one, two) = (await PlanAsync(w, encounterId: await SecondEncounterAsync(w.Q, w.P1)), await PlanAsync(w, null, w.E2, w.P2));
        var finalize = Guid.NewGuid();
        await ReadAsync(await FinalizeRawAsync(w.Doctor, one, requestId: finalize));
        await RefusedAsync(w, two, 0, HttpStatusCode.Conflict, "request-id-reused", () => FinalizeRawAsync(w.Doctor, two, requestId: finalize));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC23_a_double_click_on_finalize_makes_one_version()
    {
        var w = await WorldAsync();
        var doc = await PlanAsync(w);
        var requestId = Guid.NewGuid();
        var same = await Task.WhenAll(FinalizeRawAsync(w.Doctor, doc, requestId: requestId), FinalizeRawAsync(w.Doctor, doc, requestId: requestId));
        Assert.All(same, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var other = await PlanAsync(w, null, w.E2, w.P2);
        var different = await Task.WhenAll(FinalizeRawAsync(w.Doctor, other), FinalizeRawAsync(w.Doctor, other));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], different.Select(r => r.StatusCode).Order());
        Assert.Equal(2, await DocVersionsAsync(w));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC23_the_second_save_and_the_second_copy_are_a_revision_conflict_and_add_nothing()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var stage = await StageAsync(w, "copies");
        var seen = stage.Doc;
        await CopyAsync(w.Doctor, seen, stage.Source, ["goal"]);
        await RefusedAsync(w, seen, 0, HttpStatusCode.Conflict, "draft-revision-conflict", () => CopyRawAsync(w.Doctor, seen, stage.Source, ["goal"]));

        var draft = (await LoadAsync(seen.Id)).Source("weight", s.Weight);
        await SaveDocAsync(w.Doctor, draft);
        await RefusedAsync(w, draft, 0, HttpStatusCode.Conflict, "draft-revision-conflict", () => SaveRawAsync(w.Doctor, draft));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.draft_source WHERE document_id = @d", ("d", Guid.Parse(seen.Id))));
    }
}
