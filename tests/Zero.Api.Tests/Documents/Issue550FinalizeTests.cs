using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 確定（#550 の B。docs/specs/documents.md 5.7・6.5、13.1 の DOC-10・11・12 と、#550 の申し送り R1・R2 の確定の分）の受入試験。実装より先に qa が書いた。
/// 確定した版を DB が書き換えさせないことは Issue550DatabaseTests、確定の後の印は Issue550SourceMarkTests。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550FinalizeTests : Issue550Base
{
    private const string Changed = "document-source-changed";
    private const string Unreviewed = "lab-result-unreviewed";
    private const string Unacknowledged = "document-notices-unacknowledged";

    // ---------- DOC-10：誰が確定できるか ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Req", "REQ-701-2")]
    public async Task DOC10_only_the_physician_who_wrote_the_draft_can_finalize_it()
    {
        var w = await WorldAsync();
        var doc = await PlanAsync(w);
        var before = await DocumentsFingerprintAsync(w.Tenant);

        foreach (var (name, browser) in new[] { ("看護師", w.Nurse), ("医事職員", w.Clerk), ("管理栄養士", w.Dietitian), ("管理者", w.Admin), ("書き手でない医師", w.DoctorB) })
            using (var response = await FinalizeRawAsync(browser, doc)) Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{name}の確定が {(int)response.StatusCode}");
        // 書き手でない医師は、保存も写しもできない
        using (var saved = await SaveRawAsync(w.DoctorB, doc)) Assert.Equal(HttpStatusCode.Forbidden, saved.StatusCode);
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));

        var version = await FinalizeDocAsync(w.Doctor, doc);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document_version WHERE id = @v AND document_id = @d AND patient_id = @p AND version_number = 1 AND finalized_by = @s AND finalized_from_revision = @r",
            ("v", Guid.Parse(version)), ("d", Guid.Parse(doc.Id)), ("p", Guid.Parse(w.P1)), ("s", Guid.Parse(w.DoctorId)), ("r", doc.Revision)));
        Assert.Equal("架空の目標甲", (string)(await VersionFieldAsync(version, "goal"))["text"]!);
        Assert.Equal("架空 医師一", (string)(await ScalarAdminAsync("SELECT physician_name FROM documents.document_version WHERE id = @v", ("v", Guid.Parse(version))))!);
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-103")]
    public async Task DOC10_finalizing_a_revision_the_physician_did_not_see_is_a_409_and_a_finalized_document_cannot_be_saved_or_finalized_again()
    {
        var w = await WorldAsync();
        var seen = await PlanAsync(w);
        var saved = await SaveDocAsync(w.Doctor, (await LoadAsync(seen.Id)).Text("goal", "別のタブで書き直した目標"));
        await FailAsync(await FinalizeRawAsync(w.Doctor, seen), HttpStatusCode.Conflict, "draft-revision-conflict");
        Assert.Equal(0, await DocVersionsAsync(w));

        var version = await FinalizeDocAsync(w.Doctor, saved);
        var print = await VersionPrintAsync(version);
        var all = await DocumentsFingerprintAsync(w.Tenant);
        foreach (var response in new[] { await SaveRawAsync(w.Doctor, saved), await FinalizeRawAsync(w.Doctor, saved), await DiscardRawAsync(w.Doctor, saved) })
            using (response) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(all, await DocumentsFingerprintAsync(w.Tenant));
        Assert.Equal(print, await VersionPrintAsync(version));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-103")]
    public async Task DOC14_R1_a_draft_discarded_by_another_physician_cannot_be_saved_copied_into_or_finalized_from_an_open_screen()
    {
        var w = await WorldAsync();
        var (_, source) = await FinalPlanAsync(w);
        var doc = await PlanAsync(w); // 医師A の画面は開いたまま（revision は合っている）
        await DiscardDocAsync(w.DoctorB, doc);
        var before = await DocumentsFingerprintAsync(w.Tenant);

        foreach (var (what, call) in new (string, Func<Task<HttpResponseMessage>>)[]
                 {
                     ("確定", () => FinalizeRawAsync(w.Doctor, doc)), ("保存", () => SaveRawAsync(w.Doctor, doc)), ("写し", () => CopyRawAsync(w.Doctor, doc, source, ["goal"], "goal")),
                     ("もう一度の破棄", () => DiscardRawAsync(w.Doctor, doc)),
                 })
            using (var response = await call()) Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"破棄した下書きの{what}が {(int)response.StatusCode}");

        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM documents.document_version WHERE document_id = @d", ("d", Guid.Parse(doc.Id))));
    }

    // ---------- DOC-11：確定の照らし直し ----------

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-588")]
    [InlineData("予診の訂正", "weight")]
    [InlineData("予診の取消", "weight")]
    [InlineData("予診の訂正", "measurements")]
    [InlineData("検査結果の訂正", "hba1c")]
    [InlineData("検査結果の訂正", "labs")]
    [InlineData("結び付けの取消", "hba1c")]
    [InlineData("結び付けの取消", "labs")]
    [InlineData("病名の訂正", "diseases")]
    [InlineData("病名の取消", "diseases")]
    [InlineData("処方の訂正", "drugs")]
    [InlineData("処方の取消", "drugs")]
    public async Task DOC11_HZ588_a_source_changed_after_it_was_inserted_stops_the_finalization_until_it_is_inserted_again_or_removed(string change, string field)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var isValue = field is "weight" or "hba1c";
        var source = field switch { "weight" or "measurements" => s.Weight, "hba1c" or "labs" => s.Hba1c, "diseases" => s.Disease, _ => s.Rx };
        Doc Put(Doc doc, Src? src) => isValue ? doc.Source(field, src) : src is null ? doc.List(field) : doc.List(field, src);
        var saved = await SaveDocAsync(w.Doctor, Put(isValue ? await PlanAsync(w) : await LetterAsync(w), source));

        var (now, state) = await ChangeAsync(w, s, change);

        var (raw, _) = await RefusedAsync(w, saved, 0, HttpStatusCode.Conflict, Changed, () => FinalizeRawAsync(w.Doctor, saved));
        Assert.Contains($"\"{field}\"", raw, StringComparison.Ordinal); // 欄と状態を示す
        Assert.Contains(state, raw, StringComparison.Ordinal);
        if (now is not null) Assert.Contains(now.Id, raw, StringComparison.OrdinalIgnoreCase); // 同じ項目の今の値の ID
        foreach (var value in new[] { "72.5", "73.1", "7.45", "7.95", "架空の病名", "架空薬" }) Assert.DoesNotContain(value, IdentifierNoise.StripTimingFractions(raw), StringComparison.Ordinal);
        Assert.Equal(0, await DocVersionsAsync(w));

        var version = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, Put(await LoadAsync(saved.Id), now)));
        Assert.Equal(now is null ? 0 : 1, await CountAsync("SELECT count(*) FROM documents.version_source WHERE version_id = @v AND (@s::uuid IS NULL OR source_id = @s::uuid)",
            ("v", Guid.Parse(version)), ("s", now is null ? DBNull.Value : Guid.Parse(now.Id))));
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-588")]
    [Trait("Hazard", "HZ-587")]
    [InlineData("予診の訂正", "weight")]
    [InlineData("検査結果の訂正", "hba1c")]
    [InlineData("結び付けの取消", "hba1c")]
    public async Task DOC11_HZ587_a_value_corrected_by_hand_is_stopped_in_the_same_way_when_its_source_changes(string change, string field)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var saved = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source(field, field == "weight" ? s.Weight : s.Hba1c));
        saved = await SaveDocAsync(w.Doctor, saved.Value(field, "9.9", w.Today)); // 出所は残したまま、値だけ直す

        await ChangeAsync(w, s, change);

        await RefusedAsync(w, saved, 0, HttpStatusCode.Conflict, Changed, () => FinalizeRawAsync(w.Doctor, saved));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Req", "REQ-604")]
    [Trait("Hazard", "HZ-585")]
    public async Task DOC11_HZ585_when_another_item_of_the_report_is_corrected_the_finalization_waits_for_the_review_and_needs_no_new_insertion()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var saved = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", s.Hba1c));
        await CorrectLabAsync(w.Q, s.Accession, hba1c: "7.45", fpg: "199"); // 空腹時血糖だけの訂正。差し込んだ HbA1c は今の値のまま

        await RefusedAsync(w, saved, 0, HttpStatusCode.Conflict, Unreviewed, () => FinalizeRawAsync(w.Doctor, saved));

        await ReviewCurrentOkAsync(w.Doctor, s.Report, w.P1);
        var version = await FinalizeDocAsync(w.Doctor, saved); // 差し込み直さずに確定できる
        Assert.Equal("7.45", (string)(await VersionFieldAsync(version, "hba1c"))["value_text"]!);
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    [InlineData("予診")]
    [InlineData("検査結果")]
    [InlineData("病名")]
    [InlineData("処方")]
    public async Task DOC11_HZ583_a_draft_row_switched_in_the_database_to_another_patients_value_is_refused_at_the_finalization_and_recorded(string kind)
    {
        var w = await WorldAsync();
        var (ours, theirs) = (await SourcesAsync(w), await SourcesAsync(w, 2));
        var (saved, mine, their) = kind switch
        {
            "予診" => (await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("weight", ours.Weight)), ours.Weight, theirs.Weight),
            "検査結果" => (await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", ours.Hba1c)), ours.Hba1c, theirs.Hba1c),
            "病名" => (await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("diseases", ours.Disease)), ours.Disease, theirs.Disease),
            _ => (await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("drugs", ours.Rx)), ours.Rx, theirs.Rx),
        };
        // 保存の照らしを通らない道で、出所だけを P1' のものに替える（書き換えを守るトリガーを止めた管理用の接続）
        await ExecAdminAsync("SET session_replication_role = replica; UPDATE documents.draft_source SET source_id = @n WHERE document_id = @d AND source_id = @o",
            ("n", Guid.Parse(their.Id)), ("d", Guid.Parse(saved.Id)), ("o", Guid.Parse(mine.Id)));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.draft_source WHERE document_id = @d AND source_id = @n", ("d", Guid.Parse(saved.Id)), ("n", Guid.Parse(their.Id))));

        await RefusedAsync(w, saved, 1, HttpStatusCode.Conflict, "document-source-not-of-patient", () => FinalizeRawAsync(w.Doctor, saved));

        Assert.Equal(0, await DocVersionsAsync(w));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-588")]
    public async Task DOC11_when_the_lab_results_cannot_be_read_an_insertion_and_a_finalization_are_a_503_but_a_text_only_save_passes()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var withLab = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", s.Hba1c));
        var before = await DocumentsFingerprintAsync(w.Tenant);
        await BreakLabReadsAsync();
        try
        {
            await FailAsync(await SaveRawAsync(w.Doctor, (await LoadAsync(withLab.Id)).Source("fpg", s.Fpg)), HttpStatusCode.ServiceUnavailable, "document-source-unreadable");
            await FailAsync(await FinalizeRawAsync(w.Doctor, withLab), HttpStatusCode.ServiceUnavailable, "document-source-unreadable");
            await FailAsync(await w.Doctor.GetAsync(At(withLab, "/source-candidates")), HttpStatusCode.ServiceUnavailable, "document-source-unreadable");
            Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
            withLab = await SaveDocAsync(w.Doctor, (await LoadAsync(withLab.Id)).Text("goal", "文だけの変更"));
        }
        finally
        {
            await RestoreLabReadsAsync();
        }

        await FinalizeDocAsync(w.Doctor, withLab); // 対照：読めるようになれば通る
    }

    // ---------- DOC-12：確かめの知らせ ----------

    /// <summary>知らせが1つある、確定の前の下書きと、その知らせ。</summary>
    private async Task<(Doc Doc, string FieldKey, string Kind, string ObservedId)> WithNoticeAsync(World w, string kind)
    {
        if (kind == "lab_blocked_correction")
        {
            var report = await ReviewedLabAsync(w, "Q-1");
            var draft = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", await LabAsync(report)));
            await BlockedCorrectionAsync(w, "Q-1", "7.95");
            return (draft, "hba1c", kind, await RejectionIdAsync(report));
        }

        var (sourceDoc, source) = await FinalPlanAsync(w, goal: "架空の前回の目標");
        var doc = await CopiedDraftAsync(w, source);
        if (kind == "copied_cancelled")
        {
            await CancelDocAsync(w.Doctor, sourceDoc, source);
            return (doc, "goal", kind, source);
        }

        var correction = await CorrectAsync(w.Doctor, sourceDoc, source);
        correction.CorrectionReason = "架空の理由：目標の直し";
        return (doc, "goal", kind, await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, correction.Text("goal", "直した目標"))));
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-584")]
    [Trait("Hazard", "HZ-588")]
    [InlineData("copied_superseded")]
    [InlineData("copied_cancelled")]
    [InlineData("lab_blocked_correction")]
    public async Task DOC12_HZ584_the_finalization_needs_exactly_the_notices_of_now_and_the_version_keeps_the_acknowledgement(string kind)
    {
        var w = await WorldAsync();
        var (doc, field, k, observed) = await WithNoticeAsync(w, kind);
        var right = (field, k, observed);

        var (raw, problem) = await RefusedAsync(w, doc, 0, HttpStatusCode.Conflict, Unacknowledged, () => FinalizeRawAsync(w.Doctor, doc));
        Assert.True(JsonNode.DeepEquals(Notices(right), NoticesOf(problem)), $"知らせの一覧が違う：{raw}");
        foreach (var hidden in new[] { "架空の前回の目標", "直した目標", "7.95", "7.40" }) Assert.DoesNotContain(hidden, IdentifierNoise.StripTimingFractions(raw), StringComparison.Ordinal);
        // 足りない・違う・余分は、どれも同じ 409 で何も書かない
        foreach (var wrong in new[]
                 {
                     Notices((field, k, Guid.NewGuid().ToString())), Notices(("guidance", k, observed)), Notices(right, ("guidance", k, observed)),
                     Notices((field, k == "copied_superseded" ? "copied_cancelled" : "copied_superseded", observed)),
                 })
            await RefusedAsync(w, doc, 0, HttpStatusCode.Conflict, Unacknowledged, () => FinalizeRawAsync(w.Doctor, doc, wrong));

        var requestId = Guid.NewGuid();
        var version = (string)(await ReadAsync(await FinalizeRawAsync(w.Doctor, doc, Notices(right), requestId)))["versionId"]!;

        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM documents.document_notice_ack a JOIN documents.document_version v ON v.tenant_id = a.tenant_id AND v.id = a.version_id
            JOIN documents.template_field t ON t.tenant_id = a.tenant_id AND t.version_id = v.template_version_id AND t.field_no = a.field_no
            WHERE a.version_id = @v AND a.document_id = @d AND a.patient_id = @p AND t.field_key = @f AND a.kind = @k AND a.observed_id = @o AND a.acknowledged_by = @s AND a.request_id = @r
            """, ("v", Guid.Parse(version)), ("d", Guid.Parse(doc.Id)), ("p", Guid.Parse(w.P1)), ("f", field), ("k", k), ("o", Guid.Parse(observed)), ("s", Guid.Parse(w.DoctorId)), ("r", requestId)));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document_notice_ack WHERE tenant_id = @t", ("t", w.Tenant)));
        Assert.Null(BlockOf(VersionIn(await GetDocAsync(w.Doctor, doc), version))); // 確かめて確定した版は渡せる
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-584")]
    public async Task DOC12_a_notice_that_appeared_after_the_screen_was_opened_is_not_passed_unseen()
    {
        var w = await WorldAsync();
        var (sourceDoc, source) = await FinalPlanAsync(w);
        var doc = await CopiedDraftAsync(w, source);
        var correction = await CorrectAsync(w.Doctor, sourceDoc, source);
        correction.CorrectionReason = "架空の理由：目標の直し";
        var v2 = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, correction.Text("goal", "直した目標")));
        var seen = Notices(("goal", "copied_superseded", v2));
        await CancelDocAsync(w.Doctor, sourceDoc, v2); // 画面が一覧を出した後の取消

        var (_, problem) = await RefusedAsync(w, doc, 0, HttpStatusCode.Conflict, Unacknowledged, () => FinalizeRawAsync(w.Doctor, doc, seen));

        Assert.Contains(NoticesOf(problem), n => (string)n!["kind"]! == "copied_cancelled");
        await FinalizeDocAsync(w.Doctor, doc, NoticesOf(problem));
    }

    // ---------- DOC-12：書かれていない欄・長すぎる文書・医療機関の情報 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC12_missing_required_items_are_listed_by_the_field_key_and_nothing_is_finalized()
    {
        var w = await WorldAsync();
        var empty = await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care);
        var (raw, _) = await RefusedAsync(w, empty, 0, HttpStatusCode.BadRequest, "document-incomplete", () => FinalizeRawAsync(w.Doctor, empty));
        foreach (var key in new[] { "\"goal\"", "\"entry\"", "\"round\"" }) Assert.Contains(key, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\"behavior\"", raw, StringComparison.Ordinal); // 必須でない欄

        // 記入日が今日より後
        var future = await PlanAsync(w, encounterId: await SecondEncounterAsync(w.Q, w.P1));
        future.EntryDate = DaysFrom(w.Today, 1);
        using (var saved = await SaveRawAsync(w.Doctor, future))
        {
            if (saved.IsSuccessStatusCode)
            {
                future = await LoadAsync(future.Id);
                using var refused = await FinalizeRawAsync(w.Doctor, future);
                Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            }
            else
            {
                Assert.Equal(HttpStatusCode.BadRequest, saved.StatusCode); // 保存で止めてもよい
            }
        }

        Assert.Equal(0, await DocVersionsAsync(w));
    }

    [Fact]
    [Trait("Req", "REQ-330")]
    public async Task DOC12_a_template_without_an_entry_date_is_finalized_without_one()
    {
        var w = await WorldAsync();
        var version = await FinalizeDocAsync(w.Doctor, await LetterAsync(w));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document_version WHERE id = @v AND entry_date IS NULL AND plan_round_kind IS NULL AND plan_round_number IS NULL", ("v", Guid.Parse(version))));
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    public async Task DOC12_a_document_longer_than_the_page_limit_cannot_be_finalized()
    {
        var w = await WorldAsync();
        var fields = Enumerable.Range(1, 60).Select(i => F($"t{i}", "text", $"文{i}")).Prepend(F("identity", "patient_identity", "患者")).ToArray();
        var template = await CreateTemplateOkAsync(w.Admin, "other", "架空の長い文書", fields);
        var doc = await NewDocAsync(w.Doctor, w.E1, w.P1, template);
        foreach (var i in Enumerable.Range(1, 60)) doc.Text($"t{i}", new string('長', 1000)); // 6万字。A4 で10枚に入らない
        doc = await SaveDocAsync(w.Doctor, doc);

        await RefusedAsync(w, doc, 0, HttpStatusCode.Conflict, "document-too-long", () => FinalizeRawAsync(w.Doctor, doc));

        foreach (var i in Enumerable.Range(1, 60)) doc.Text($"t{i}", "短い文");
        await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, doc));
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    public async Task DOC12_a_template_with_the_facility_needs_the_facility_profile_and_the_version_fixes_it()
    {
        var w = await WorldAsync();
        var template = await CreateTemplateOkAsync(w.Admin, "other", "架空の医療機関つきの文書", F("identity", "patient_identity", "患者"), F("memo", "text", "文"), F("facility", "facility", "医療機関"));
        var doc = await SaveDocAsync(w.Doctor, (await NewDocAsync(w.Doctor, w.E1, w.P1, template)).Text("memo", "架空の文"));

        await RefusedAsync(w, doc, 0, HttpStatusCode.Conflict, "facility-profile-missing", () => FinalizeRawAsync(w.Doctor, doc));

        await RecordFacilityAsync(w, 0, "架空第一クリニック");
        var version = await FinalizeDocAsync(w.Doctor, doc);
        var print = await VersionPrintAsync(version);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document_version WHERE id = @v AND facility_profile_version_id IS NOT NULL", ("v", Guid.Parse(version))));
        await RecordFacilityAsync(w, 1, "架空第一クリニック（改称）");
        Assert.Equal(print, await VersionPrintAsync(version)); // 後の変更で、確定した版は変わらない
    }
}
