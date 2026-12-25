using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 交付の記録・交付の状態・渡し方（#550 の C。docs/specs/documents.md 6.9・6.10・7.3、13.1 の DOC-20・21、22.3 の K7）の受入試験。実装より先に qa が書いた。
/// 渡せる状態の表の8つの符号で交付が止まることは <see cref="Issue550PrintTests"/>、結び付け直した後の未確認は <see cref="Issue550RelinkedPrintTests"/>。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
public sealed class Issue550HandoverTests : Issue550PrintBase
{
    private static async Task<string> StateAsync(Browser browser, Doc doc, string versionId) =>
        (string?)(await RowAsync(browser, doc, versionId))[HandoverStateName] ?? throw new Xunit.Sdk.XunitException($"版の行に交付の状態（{HandoverStateName}）がない");

    // ---------- DOC-20：記録 ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC20_REQ332_printing_is_not_handing_over_and_the_record_keeps_the_version_encounter_method_staff_and_the_time_of_the_server()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Clerk, doc, version);
        Assert.Equal("not-handed", await StateAsync(w.Clerk, doc, version));

        // 日時は受けない（知らない項目は 400）
        var body = HandoverBody(doc, version, await MethodIdAsync(w.Clerk, "mail"), w.E1);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Clerk.PostAsync($"{Docs}/{doc.Id}/handovers", With(body.DeepClone().AsObject(), ("handedAt", "2026-01-01T00:00:00Z")))).StatusCode);
        Assert.Empty(await HandoverRowsAsync(version));
        var before = (DateTime)(await ScalarAdminAsync("SELECT now()"))!;
        await ReadAsync(await w.Clerk.PostAsync($"{Docs}/{doc.Id}/handovers", body));

        var row = Assert.Single(await HandoverRowsAsync(version));
        Assert.Equal((doc.Id, w.P1, w.E1, w.Q.S.ClerkStaffId.ToString()), ((string)row["document_id"]!, (string)row["patient_id"]!, (string)row["encounter_id"]!, (string)row["handed_by"]!));
        Assert.False((bool)row["not_printed_acknowledged"]!);
        Assert.Null(row["acknowledged_demographics_version"]);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document_handover h JOIN documents.handover_method m ON m.tenant_id = h.tenant_id AND m.id = h.method_id WHERE h.version_id = @v AND m.code = 'mail' AND h.handed_at BETWEEN @b AND now()",
            ("v", Guid.Parse(version)), ("b", before)));
        foreach (var browser in new[] { w.Doctor, w.Nurse, w.Clerk })
        {
            Assert.Equal("handed", await StateAsync(browser, doc, version));
            Assert.Contains("郵送", (await RowAsync(browser, doc, version)).ToJsonString(Plain), StringComparison.Ordinal); // 渡し方の名前が一覧に出る
        }

        // 1つの版を2回渡してもよい（紙をなくした）
        await HandOverOkAsync(w, w.Nurse, doc, version);
        Assert.Equal(2, (await HandoverRowsAsync(version)).Length);
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-006")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC20_HZ006_the_encounter_of_the_handover_must_be_a_live_encounter_of_this_patient_today()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Clerk, doc, version);

        // 別の患者の受付：拒否の記録も残る
        var denied = await SourceDeniedAsync(w, doc);
        await StoppedAsync(w, "document-context-mismatch", () => HandOverRawAsync(w, w.Clerk, doc, version, encounterId: w.E2));
        Assert.Equal(denied + 1, await SourceDeniedAsync(w, doc));

        // 取消の受付
        var cancelled = await SecondEncounterAsync(w.Q, w.P1);
        AssertSuccess(await CancelAsync(w.Clerk, cancelled, w.P1, "架空の理由：受付の誤り"));
        await StoppedAsync(w, "handover-encounter-invalid", () => HandOverRawAsync(w, w.Clerk, doc, version, encounterId: cancelled));

        // 今日の受付があるのに省く（受付の ID は返さない）。取消の受付は「今日の受付」に数えない
        var method = await MethodIdAsync(w.Clerk);
        Task<HttpResponseMessage> WithoutEncounter() => w.Clerk.PostAsync($"{Docs}/{doc.Id}/handovers", HandoverBody(doc, version, method, null));
        var refused = await StoppedAsync(w, "handover-encounter-required", WithoutEncounter);
        Assert.DoesNotContain(w.E1, refused.ToJsonString(), StringComparison.OrdinalIgnoreCase);

        // 今日の受付が2つ：省けず、どちらかを選ぶと通る（文書の受付でないほうでもよい）
        var second = await SecondEncounterAsync(w.Q, w.P1);
        refused = await StoppedAsync(w, "handover-encounter-required", WithoutEncounter);
        foreach (var id in new[] { w.E1, second }) Assert.DoesNotContain(id, refused.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var today = (await PatientDocsAsync(w.Clerk, w.P1))["todayEncounters"]!.AsArray().Select(e => (string)e!["encounterId"]!).ToArray();
        Assert.Equal([w.E1, second], today); // 受付の順。取消の受付と別の患者の受付はない
        await HandOverOkAsync(w, w.Clerk, doc, version, encounterId: second);
        Assert.Equal(second, (string)Assert.Single(await HandoverRowsAsync(version))["encounter_id"]!);

        // 別の日の受付。今日の受付がなければ、省いて「受付なし」で記録できる
        await ShiftServiceDateAsync(second, -1);
        await ShiftServiceDateAsync(w.E1, -1);
        await StoppedAsync(w, "handover-encounter-invalid", () => HandOverRawAsync(w, w.Clerk, doc, version, encounterId: w.E1));
        await ReadAsync(await WithoutEncounter());
        Assert.Contains(await HandoverRowsAsync(version), r => r["encounter_id"] is null);
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC20_REQ332_a_version_that_was_not_printed_to_hand_out_needs_an_acknowledgement_that_stays_in_the_row()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await CopyPrintOkAsync(w.Doctor, doc, version); // 写しは、渡すために刷ったことにならない
        var never = await StoppedAsync(w, "version-not-printed", () => HandOverRawAsync(w, w.Clerk, doc, version));
        Assert.Null(never[LastPrintedName]);
        await StoppedAsync(w, "version-not-printed", () => HandOverRawAsync(w, w.Clerk, doc, version, notPrinted: false));

        // 第1版を刷った後に訂正した：手元の紙は前の版
        await PrintOkAsync(w.Clerk, doc, version);
        var v2 = await NextVersionAsync(w, doc, version);
        var old = await StoppedAsync(w, "version-not-printed", () => HandOverRawAsync(w, w.Clerk, doc, v2));
        Assert.Equal(1, (int)old[LastPrintedName]!);
        var request = Guid.NewGuid();
        await FailAsync(await HandOverRawAsync(w, w.Clerk, doc, v2, requestId: request), HttpStatusCode.Conflict, "version-not-printed");
        await HandOverOkAsync(w, w.Clerk, doc, v2, notPrinted: true, requestId: request); // 行のできなかった要求に印を足して送れる
        Assert.True((bool)Assert.Single(await HandoverRowsAsync(v2))["not_printed_acknowledged"]!);

        // 刷ってあれば、印を送っても行には残らない
        await PrintOkAsync(w.Clerk, doc, v2);
        await HandOverOkAsync(w, w.Clerk, doc, v2, notPrinted: true);
        var kept = (await HandoverRowsAsync(v2)).Select(r => (bool)r["not_printed_acknowledged"]!).ToArray();
        Assert.Equal((2, true, false), (kept.Length, kept[0], kept[^1]));
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-591")]
    public async Task DOC20_HZ591_a_paper_printed_before_a_correction_cannot_be_recorded_as_handed_over_and_discarding_the_correction_lets_it()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Clerk, doc, version);

        var correction = await CorrectAsync(w.Doctor, doc, version);
        await StoppedAsync(w, "correction-in-progress", () => HandOverRawAsync(w, w.Clerk, doc, version));
        await DiscardDocAsync(w.Doctor, correction);
        await HandOverOkAsync(w, w.Clerk, doc, version);

        var v2 = await NextVersionAsync(w, doc, version);
        await StoppedAsync(w, "version-not-latest", () => HandOverRawAsync(w, w.Clerk, doc, version));
        Assert.Single(await HandoverRowsAsync(version));
        Assert.Empty(await HandoverRowsAsync(v2));
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    public async Task DOC20_HZ590_the_name_acknowledged_for_the_print_must_be_acknowledged_again_for_the_handover()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Clerk, doc, version);
        var renamed = await ChangePatientAsync(w, name: "架空　花太郎");
        await StoppedAsync(w, NameChanged, () => HandOverRawAsync(w, w.Clerk, doc, version));
        await PrintOkAsync(w.Clerk, doc, version, renamed);
        await StoppedAsync(w, NameChanged, () => HandOverRawAsync(w, w.Clerk, doc, version)); // 印刷の印は引き継がない
        await StoppedAsync(w, NameChanged, () => HandOverRawAsync(w, w.Clerk, doc, version, demographics: Guid.NewGuid().ToString()));
        await StoppedAsync(w, NameChanged, () => HandOverRawAsync(w, w.Clerk, doc, version, demographics: null, notPrinted: true));

        await HandOverOkAsync(w, w.Clerk, doc, version, demographics: renamed);

        var row = Assert.Single(await HandoverRowsAsync(version));
        Assert.Equal(await DemographicsNumberAsync(renamed), (int)row["acknowledged_demographics_version"]!);
        Assert.False((bool)row["not_printed_acknowledged"]!);
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-589")]
    public async Task DOC20_DOC23_the_same_handover_sent_again_answers_that_it_was_recorded_even_if_the_document_must_not_be_handed_over_now()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        await PrintOkAsync(w.Clerk, doc, version);
        var request = Guid.NewGuid();
        await HandOverOkAsync(w, w.Clerk, doc, version, requestId: request);
        await UnlinkOkAsync(w.Q, s.Report, w.P1);

        Assert.Equal(HttpStatusCode.OK, (await HandOverRawAsync(w, w.Clerk, doc, version, requestId: request)).StatusCode);

        Assert.Single(await HandoverRowsAsync(version));
        Assert.Equal(1, await DoneAsync(w, "document.handed_over"));
        // 200 は「今も渡してよい」ではない：文書を読み直すと、渡せない理由が分かり、紙はない
        var read = await GetDocAsync(w.Clerk, doc);
        Assert.Equal(SourceChanged, BlockOf(VersionIn(read, version)));
        AssertNoPaper(read);
        await StoppedAsync(w, SourceChanged, () => HandOverRawAsync(w, w.Clerk, doc, version));
    }

    // ---------- DOC-23：同じ requestId で中身が違う ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    public async Task DOC23_the_same_request_id_with_another_content_or_document_is_a_409_for_the_print_and_the_handover()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        var (other, otherVersion) = await FinalPlanAsync(w, goal: "架空の別の目標");
        var (print, copy, handover) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await PrintOkAsync(w.Doctor, doc, version, requestId: print);
        await PrintOkAsync(w.Doctor, other, otherVersion);
        await CopyPrintOkAsync(w.Doctor, doc, version, requestId: copy);
        await HandOverOkAsync(w, w.Doctor, doc, version, requestId: handover);
        var second = await SecondEncounterAsync(w.Q, w.P1);
        var mail = await MethodIdAsync(w.Clerk, "mail");

        foreach (var (what, act) in new (string, Func<Task<HttpResponseMessage>>)[]
                 {
                     ("印刷：別の文書", () => PrintRawAsync(w.Doctor, other, otherVersion, requestId: print)), ("印刷：種類", () => CopyPrintRawAsync(w.Doctor, doc, version, requestId: print)),
                     ("写し：目的", () => CopyPrintRawAsync(w.Doctor, doc, version, "other", requestId: copy)),
                     ("交付：別の文書", () => HandOverRawAsync(w, w.Doctor, other, otherVersion, requestId: handover)), ("交付：受付", () => HandOverRawAsync(w, w.Doctor, doc, version, requestId: handover, encounterId: second)),
                     ("交付：渡し方", () => w.Doctor.PostAsync($"{Docs}/{doc.Id}/handovers", HandoverBody(doc, version, mail, w.E1, requestId: handover))),
                 })
        {
            Assert.NotEmpty(what);
            await StoppedAsync(w, "request-id-reused", act);
        }

        // 確かめの印だけが違う送り直しは、同じ中身
        Assert.Equal(HttpStatusCode.OK, (await HandOverRawAsync(w, w.Doctor, doc, version, notPrinted: true, requestId: handover)).StatusCode);
        // 同じ requestId の同時の2回も1行
        var twice = Guid.NewGuid();
        var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => HandOverRawAsync(w, w.Doctor, doc, version, requestId: twice), Ct)));
        Assert.All(answers, AssertSuccess);
        Assert.Equal(2, (await HandoverRowsAsync(version)).Length);
    }

    // ---------- DOC-21 ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC21_the_state_of_each_version_follows_the_facts_handed_corrected_after_the_handover_and_cancelled_after_the_handover()
    {
        var w = await WorldAsync();
        var (doc, v1) = await FinalPlanAsync(w);
        await PrintAndHandOverAsync(w, doc, v1);
        await CorrectAsync(w.Doctor, doc, v1);
        Assert.Equal("handed", await StateAsync(w.Clerk, doc, v1)); // 訂正を始めただけでは変わらない
        var draft = await LoadAsync(doc.Id);
        draft.CorrectionReason = "架空の理由：直し";
        var v2 = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, draft));
        Assert.Equal(("corrected-after-handover", "not-handed"), (await StateAsync(w.Clerk, doc, v1), await StateAsync(w.Clerk, doc, v2)));

        await PrintAndHandOverAsync(w, doc, v2);
        Assert.Equal(("corrected-after-handover", "handed"), (await StateAsync(w.Clerk, doc, v1), await StateAsync(w.Clerk, doc, v2)));

        await CancelDocAsync(w.Doctor, doc, v2);
        Assert.Equal("cancelled-after-handover", await StateAsync(w.Clerk, doc, v2));
        // 渡した後に訂正され、文書ごと取消された第1版は、6.10 の表の2行のどちらにも当たる（設計メモが順を決めていない）。「渡した」「未交付」には戻らないことだけを見る
        var old = await StateAsync(w.Clerk, doc, v1);
        Assert.True(old is "cancelled-after-handover" or "corrected-after-handover", old);

        // 渡さずに取消した文書は「未交付」のまま
        var (other, only) = await FinalPlanAsync(w, goal: "架空の別の目標");
        await CancelDocAsync(w.Doctor, other, only);
        Assert.Equal("not-handed", await StateAsync(w.Clerk, other, only));
    }

    // ---------- K7・7.3：渡し方 ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC20_K7_HZ592_an_inactive_an_unknown_and_another_clinics_method_get_the_same_answer_and_leave_no_row()
    {
        var w = await WorldAsync();
        var b = await WorldAsync("kakuu-02", "架空第二クリニック", 50);
        var (doc, version) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Clerk, doc, version);
        var mail = await MethodIdAsync(w.Clerk, "mail");
        await ReadAsync(await w.Clerk.PostAsync($"{Docs}/{doc.Id}/handovers", HandoverBody(doc, version, mail, w.E1))); // 使っているうちの交付
        await ReadAsync(await PatchMethodAsync(w, mail, ("active", false)));

        var answers = new List<string>();
        foreach (var method in new[] { mail, Guid.NewGuid().ToString(), await MethodIdAsync(b.Clerk) })
        {
            var json = (await StoppedAsync(w, "handover-method-unavailable", () => w.Clerk.PostAsync($"{Docs}/{doc.Id}/handovers", HandoverBody(doc, version, method, w.E1)))).AsObject();
            json.Remove("traceId");
            answers.Add(json.ToJsonString());
        }

        Assert.Single(answers.Distinct());
        // 使わないにした渡し方の過去の交付は、一覧に名前が出続ける
        Assert.Contains("郵送", (await RowAsync(w.Clerk, doc, version)).ToJsonString(Plain), StringComparison.Ordinal);
        // 使わない渡し方は、渡す職員の一覧に出ず、管理者には出る
        Assert.DoesNotContain(await MethodsAsync(w.Clerk), m => (string?)m["code"] == "mail");
        Assert.Contains(await MethodsAsync(w.Admin), m => (string?)m["code"] == "mail" && !(bool)m["active"]!);
        // また使うに戻せる
        await ReadAsync(await PatchMethodAsync(w, mail, ("active", true)));
        await ReadAsync(await w.Clerk.PostAsync($"{Docs}/{doc.Id}/handovers", HandoverBody(doc, version, mail, w.E1)));
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC01_DOC20_DOC32_K7_the_three_standard_methods_appear_at_the_first_read_and_handing_over_at_the_window_can_never_be_switched_off()
    {
        var w = await WorldAsync();
        var methods = await MethodsAsync(w.Admin);
        Assert.Equal("in_person mail other", string.Join(' ', methods.Select(m => (string)m["code"]!).Order(StringComparer.Ordinal)));
        Assert.All(methods, m => Assert.True((bool)m["active"]!));
        Assert.Equal("窓口で手渡し", (string)methods.Single(m => (string)m["code"]! == "in_person")["label"]!);
        var inPerson = await MethodIdAsync(w.Clerk);

        var rows = await DocumentsFingerprintAsync(w.Tenant, "documents.handover_method");
        await FailAsync(await PatchMethodAsync(w, inPerson, ("active", false)), HttpStatusCode.Conflict, "handover-method-required");
        Assert.Equal(rows, await DocumentsFingerprintAsync(w.Tenant, "documents.handover_method"));

        // 職種：読みは設定を読む職員と渡す職員、変えるのは管理者だけ。消す口はない
        var newMethod = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["label"] = "架空の訪問で手渡し", ["displayOrder"] = 9 };
        foreach (var (browser, reads) in new[] { (w.Doctor, true), (w.Nurse, true), (w.Clerk, true), (w.Admin, true), (w.Dietitian, false) })
        {
            Assert.Equal(reads ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await browser.GetAsync(Methods)).StatusCode);
            if (browser == w.Admin) continue;
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync(Methods, newMethod.DeepClone())).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.SendAsync(HttpMethod.Patch, $"{Methods}/{inPerson}", new JsonObject { ["label"] = "目印" })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await NewBrowser().GetAsync(Methods)).StatusCode);
        Assert.False((await w.Admin.SendAsync(HttpMethod.Delete, $"{Methods}/{inPerson}")).IsSuccessStatusCode);
        Assert.Equal(rows, await DocumentsFingerprintAsync(w.Tenant, "documents.handover_method"));

        await ReadAsync(await w.Admin.PostAsync(Methods, newMethod));
        await ReadAsync(await PatchMethodAsync(w, inPerson, ("label", "架空の窓口で手渡し"))); // 名前は変えられる
        var after = await MethodsAsync(w.Clerk);
        foreach (var label in new[] { "架空の訪問で手渡し", "架空の窓口で手渡し" }) Assert.Contains(after, m => (string)m["label"]! == label);
        Assert.True(await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'document.handover_method_saved' AND outcome = 'succeeded' AND patient_id IS NULL", ("t", w.Tenant)) == 2, "渡し方を変えた記録が2件でない");
    }
}
