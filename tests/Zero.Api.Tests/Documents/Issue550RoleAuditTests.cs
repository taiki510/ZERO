using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 職種ごとの口と項目・監査・閲覧の理由・値の出ないこと（#550 の A・B。docs/specs/documents.md 7〜9節、13.1 の DOC-26・30・32・33・34）の受入試験。実装より先に qa が書いた。
/// 印刷・交付・件数（document-counts）・紙の中身（paper）・needsAttention の値は C の受入試験に置く。様式の口の分は <see cref="Issue550TemplateTests"/>。
///
/// 設計メモが決めていなくて推測した点：
/// A1 document.finalized・correction_started・cancelled の対象は「版・文書」とだけあるので、文書の ID でも、その版（訂正の開始は、もとの版）の ID でもよい形で確かめる。
/// A2 理由の要る読みの拒否は、今の OpenAsync と同じ patient.viewed_without_appointment の denied 1件（#996 の PS-49 と同じ）。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550RoleAuditTests : Issue550Base
{
    private const string WithoutVisit = "patient.viewed_without_appointment";

    /// <summary>医師でない職員の応答に現れてはいけない項目の名前（8.1）。</summary>
    private static readonly string[] PhysicianOnlyNames =
        ["sourceState", "copiedSourceState", "blockedCorrection", "unlinked", "superseded", "withdrawn", "needsAttention", "observedId", "sourceId", "copiedFrom", "\"notices\"", "correctionReason", "\"reason\""];

    private static async Task<string> RawAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}：{raw}");
        return raw;
    }

    // ---------- DOC-32 ----------

    [Theory]
    [MemberData(nameof(AllWriteOps))]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC32_REQ701_only_a_physician_can_write_a_document_and_a_refused_write_changes_nothing(string op)
    {
        var w = await WorldAsync();
        var stage = await StageAsync(w, op);
        var before = await DocumentsFingerprintAsync(w.Tenant);
        foreach (var (role, browser) in new[] { ("看護師", w.Nurse), ("管理栄養士", w.Dietitian), ("医事職員", w.Clerk), ("管理者", w.Admin) })
        {
            var response = await SendOpAsync(browser, stage);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{role} の {op}：{(int)response.StatusCode}");
            Assert.DoesNotContain("架空の", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendOpAsync(NewBrowser(), stage)).StatusCode);
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        await ReadAsync(await SendOpAsync(w.Doctor, stage)); // 対照：同じ要求は医師なら通る
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC32_REQ701_who_can_create_a_document_and_open_each_read()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await CorrectAsync(w.Doctor, doc, version); // 書き手の下書きがあり、候補の口も通る
        var before = await DocumentsFingerprintAsync(w.Tenant);
        // 8節の表：document.write.view は医師だけ、document.print.view は医師・看護師・医事職員
        var physicianOnly = new[] { "/source-candidates", "/copy-sources", $"/versions/{version}" };
        foreach (var (role, browser, print, write) in new[]
                 {
                     ("医師", w.Doctor, true, true), ("看護師", w.Nurse, true, false), ("医事職員", w.Clerk, true, false), ("管理栄養士", w.Dietitian, false, false), ("管理者", w.Admin, false, false),
                 })
        {
            foreach (var tail in ReadTails(version))
            {
                var response = await browser.GetAsync(At(doc, tail));
                var expected = (physicianOnly.Contains(tail) ? write : print) ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
                Assert.True(expected == response.StatusCode, $"{role} の {tail}：{(int)response.StatusCode}");
                if (expected == HttpStatusCode.Forbidden) Assert.DoesNotContain("架空の目標", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            }

            Assert.Equal(print ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await browser.GetAsync($"{Api}/{w.P1}/documents")).StatusCode);
            if (!write) Assert.Equal(HttpStatusCode.Forbidden, (await CreateDocRawAsync(browser, w.E1, w.P1, w.Care)).StatusCode);
        }

        foreach (var url in ReadTails(version).Select(t => At(doc, t)).Append($"{Api}/{w.P1}/documents")) Assert.Equal(HttpStatusCode.Unauthorized, (await NewBrowser().GetAsync(url)).StatusCode);
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
    }

    /// <summary>
    /// 医師でない職員の応答の生の本文に、8.1 の「返さないもの」が現れない。目印の文字は、同じ場面を医師が読むと現れることも確かめる（場面に入っていない値を探して通ることのないように）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    [Trait("Hazard", "HZ-589")]
    public async Task DOC32_HZ600_HZ589_the_raw_answers_to_the_clerk_and_the_nurse_have_no_draft_old_version_cancelled_content_reason_or_source_state()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (cancelled, cancelledVersion) = await FinalPlanAsync(w, goal: "目印取消した文書の目標");
        await ReadAsync(await CancelDocRawAsync(w.Doctor, cancelled, cancelledVersion, "目印取消の理由"));
        var discarded = await PlanAsync(w, goal: "目印破棄した下書きの目標");
        await ReadAsync(await DiscardRawAsync(w.Doctor, discarded, "目印破棄の理由"));
        // 第1版 → 手で直した第2版（出所つき） → 訂正の途中の第3版
        var (doc, v1) = await FinalPlanAsync(w, goal: "目印第一版の目標");
        var second = await CorrectAsync(w.Doctor, doc, v1);
        second.CorrectionReason = "目印訂正の理由";
        second = await SaveDocAsync(w.Doctor, second.Text("goal", "目印第二版の目標").Source("weight", s.Weight).Source("hba1c", s.Hba1c));
        second = await SaveDocAsync(w.Doctor, second.Value("weight", "71.9"));
        var v2 = await FinalizeDocAsync(w.Doctor, second);
        var third = await CorrectAsync(w.Doctor, doc, v2);
        third.CorrectionReason = "目印訂正中の理由";
        await SaveDocAsync(w.Doctor, third.Text("goal", "目印訂正中の目標"));
        // 出所の変わった版
        var letter = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).Text("purpose", "目印紹介の目的").List("labs", s.Hba1c));
        var letterVersion = await FinalizeDocAsync(w.Doctor, letter);
        await UnlinkOkAsync(w.Q, s.Report, w.P1);
        // 第1版の書きかけは最後に作る（書きかけがあると、同じ種類の新しい文書は open-draft-exists で作れない。設計 6.2）
        var draft = await PlanAsync(w, goal: "目印下書きの目標");

        string[] marks = ["目印", "72.5", "7.45", .. s.Ids];
        foreach (var (role, browser) in new[] { ("医事職員", w.Clerk), ("看護師", w.Nurse) })
        {
            var list = await RawAsync(await browser.GetAsync($"{Api}/{w.P1}/documents"));
            var raws = new List<(string Place, string Raw)> { ("一覧", list) };
            foreach (var (name, target) in new[] { ("下書き", draft), ("取消", cancelled), ("破棄", discarded), ("訂正中", doc), ("出所の変化", letter) })
                foreach (var tail in new[] { "", "/versions" }) raws.Add(($"{name}{tail}", await RawAsync(await browser.GetAsync(At(target, tail)))));
            foreach (var (place, raw) in raws)
                foreach (var word in marks.Concat(PhysicianOnlyNames).Append("\"fieldKey\""))
                    Assert.False(IdentifierNoise.StripTimingFractions(raw).Contains(word, StringComparison.OrdinalIgnoreCase), $"{role} の {place} の応答に {word} が現れた");

            var json = JsonNode.Parse(list)!;
            Assert.Equal("document-source-changed", BlockOf(VersionIn(DocRowIn(json, letter.Id), letterVersion))); // 理由は符号だけ
            var row = DocRowIn(json, draft.Id)["draft"]!;
            Assert.Equal(("new", "架空 医師一", false), ((string)row["kind"]!, (string)row["authorName"]!, row["isMine"]!.GetValue<bool>()));
            Assert.NotNull(row["lastSavedAt"]);
            Assert.Equal("correction", (string)DocRowIn(json, doc.Id)["draft"]!["kind"]!);
        }

        // 対照：書き手の医師には出る
        var own = new List<string> { await RawAsync(await w.Doctor.GetAsync(At(draft))), await RawAsync(await w.Doctor.GetAsync(At(doc))) };
        foreach (var (target, version) in new[] { (cancelled, cancelledVersion), (doc, v1), (doc, v2), (letter, letterVersion) }) own.Add(await RawAsync(await w.Doctor.GetAsync(At(target, $"/versions/{version}"))));
        var all = string.Join("\n", own);
        foreach (var word in new[] { "目印下書きの目標", "目印取消した文書の目標", "目印第一版の目標", "目印第二版の目標", "目印訂正中の目標", "目印訂正の理由", "目印紹介の目的", "72.5", "7.45", "unlinked" })
            Assert.True(Decode(all).Contains(word, StringComparison.Ordinal), $"医師の応答に {word} がない（場面の誤りか、返すべき項目の抜け）");
        // ほかの医師には、下書きの中身を返さない（7.1）
        foreach (var target in new[] { draft, doc })
        {
            var other = Decode(await RawAsync(await w.DoctorB.GetAsync(At(target))));
            Assert.DoesNotContain("目印下書きの目標", other, StringComparison.Ordinal);
            Assert.DoesNotContain("目印訂正中の", other, StringComparison.Ordinal);
            Assert.Contains("lastSavedAt", other, StringComparison.Ordinal);
        }
    }

    private static string Decode(string raw) => Regex.Unescape(raw);

    /// <summary>口の一覧と試験の表を照らす（DOC-32 の最後の文）。C の口は、その受入試験が足すまでここに名前だけを置く。</summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    public void DOC32_REQ701_every_document_route_of_the_app_is_in_the_table_of_these_tests()
    {
        string[] tested =
        [
            "POST api/encounters/{}/documents", "GET api/patients/{}/documents",
            "GET api/documents/{}", "GET api/documents/{}/source-candidates", "GET api/documents/{}/copy-sources", "GET api/documents/{}/versions", "GET api/documents/{}/versions/{}",
            "PUT api/documents/{}/draft", "POST api/documents/{}/draft/copies", "POST api/documents/{}/draft/discard", "POST api/documents/{}/finalize",
            "POST api/documents/{}/corrections", "POST api/documents/{}/cancellation", "POST api/documents/{}/acknowledgements",
            "GET api/document-templates", "POST api/document-templates", "POST api/document-templates/{}/versions", "PATCH api/document-templates/{}", "GET api/document-templates/lab-items",
        ];
        string[] later =
        [
            "POST api/documents/{}/prints", "POST api/documents/{}/handovers", "GET api/patients/{}/document-counts",
            "GET api/document-handover-methods", "POST api/document-handover-methods", "PATCH api/document-handover-methods/{}",
        ];
        var routes = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => $"{m} {Regex.Replace((e.RoutePattern.RawText ?? "").Trim('/'), @"\{[^}]*\}", "{}")}"))
            .Where(r => Regex.IsMatch(r, "/document(s|-)", RegexOptions.IgnoreCase)).Distinct().ToArray();
        Assert.Empty(tested.Except(routes, StringComparer.OrdinalIgnoreCase));
        Assert.Empty(routes.Except(tested.Concat(later), StringComparer.OrdinalIgnoreCase));
    }

    // ---------- DOC-26 ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    public async Task DOC26_NFR015_1_another_clinics_documents_versions_and_copy_sources_are_the_same_404_as_unknown_ids_at_every_route()
    {
        var a = await WorldAsync();
        var b = await WorldAsync("kakuu-02", "架空第二クリニック", 50);
        var before = await DocumentsFingerprintAsync(a.Tenant);
        foreach (var op in WriteOps)
        {
            var stage = await StageAsync(a, op);
            before = await DocumentsFingerprintAsync(a.Tenant);
            var foreign = await SendOpAsync(b.Doctor, stage);
            var unknown = await SendOpAsync(b.Doctor, stage with { Doc = Renamed(stage.Doc) });
            Assert.True((HttpStatusCode.NotFound, HttpStatusCode.NotFound) == (foreign.StatusCode, unknown.StatusCode), $"{op}：{(int)foreign.StatusCode}・{(int)unknown.StatusCode}");
            Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await unknown.Content.ReadAsStringAsync(Ct)), $"{op}：別の医療機関と見つからない ID で本文が違う");
            Assert.Equal(before, await DocumentsFingerprintAsync(a.Tenant));
            // 第1版の書きかけを残すと、次の口の場面が open-draft-exists で作れない（設計 6.2）。持ち主の医師が破棄してから次へ進む
            if (op is "save" or "copies" or "discard" or "finalize") await DiscardDocAsync(a.Doctor, stage.Doc);
        }

        var (doc, version) = await FinalPlanAsync(a, goal: "目印第一の目標");
        foreach (var tail in ReadTails(version))
        {
            var foreign = await b.Doctor.GetAsync(At(doc, tail));
            var unknown = await b.Doctor.GetAsync(At(Renamed(doc), tail));
            Assert.True((HttpStatusCode.NotFound, HttpStatusCode.NotFound) == (foreign.StatusCode, unknown.StatusCode), $"{tail}：{(int)foreign.StatusCode}・{(int)unknown.StatusCode}");
            Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await unknown.Content.ReadAsStringAsync(Ct)), $"{tail}：本文が違う");
        }

        Assert.Equal(HttpStatusCode.NotFound, (await b.Doctor.GetAsync($"{Api}/{a.P1}/documents")).StatusCode);
        // 自分の文書の口に、別の医療機関の版・写す元を渡す
        var (own, ownVersion) = await FinalPlanAsync(b);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Doctor.GetAsync(At(own, $"/versions/{version}"))).StatusCode);
        var open = await NewDocAsync(b.Doctor, b.E1, b.P1, b.Care);
        var theirs = await RefusedAsync(b, open, 1, HttpStatusCode.Conflict, "copy-source-not-of-patient", () => CopyRawAsync(b.Doctor, open, version, ["goal"]));
        Assert.DoesNotContain("目印", theirs.Raw, StringComparison.Ordinal);
        foreach (var raw in new[] { await RawAsync(await b.Doctor.GetAsync($"{Api}/{b.P1}/documents")), await RawAsync(await b.Doctor.GetAsync(At(own, $"/versions/{ownVersion}"))) })
            foreach (var word in new[] { doc.Id, version, "目印" }) Assert.DoesNotContain(word, raw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND (patient_id = @p OR target_id = @d OR target_id = @v)", ("t", b.Tenant), ("p", Guid.Parse(a.P1)), ("d", Guid.Parse(doc.Id)), ("v", Guid.Parse(version))));
    }

    /// <summary>同じ中身で、見つからない文書の ID を持つもの。</summary>
    private static Doc Renamed(Doc doc) => new(Guid.NewGuid().ToString(), doc.PatientId, doc.EncounterId)
    {
        Revision = doc.Revision, Version = doc.Version, Attempt = doc.Attempt, EntryDate = doc.EntryDate, Round = doc.Round?.DeepClone().AsObject(), CorrectionReason = doc.CorrectionReason, Fields = doc.Fields,
    };

    // ---------- DOC-30 ----------

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Req", "REQ-801")]
    public async Task DOC30_the_logs_the_audit_and_the_409s_have_no_name_value_text_reason_or_digest()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var theirs = await SourcesAsync(w, 2);
        var plan = await PlanAsync(w, goal: "目印ログの目標");
        var refusals = new List<string>
        {
            (await FailAsync(await SaveRawAsync(w.Doctor, plan.As(plan.PatientId, plan.EncounterId).Source("weight", theirs.Weight)), HttpStatusCode.Conflict, "document-source-not-of-patient")).Raw,
            (await FailAsync(await SaveRawAsync(w.Doctor, plan.As(w.P2, w.E2)), HttpStatusCode.Conflict, "document-context-mismatch")).Raw,
        };
        var doc = await SaveDocAsync(w.Doctor, WithValues(plan, s));
        await ChangeAsync(w, s, "予診の訂正");
        await ChangeAsync(w, s, "検査結果の訂正");
        refusals.Add((await FailAsync(await FinalizeRawAsync(w.Doctor, doc), HttpStatusCode.Conflict, "document-source-changed")).Raw);
        // 差し込みを外す保存と、同じ欄に値を入れる保存は分ける（設計 6.4 の3）
        doc = await SaveDocAsync(w.Doctor, doc.Source("weight", null).Source("height", null).Source("bp", null).Source("hba1c", null).Source("fpg", null));
        doc = await SaveDocAsync(w.Doctor, doc.Value("weight", "71.95", w.Today));
        var version = await FinalizeDocAsync(w.Doctor, doc);
        var correction = await CorrectAsync(w.Doctor, doc, version);
        correction.CorrectionReason = "目印ログの訂正の理由";
        var v2 = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, correction.Text("goal", "目印ログの二つ目の目標")));
        await GetDocAsync(w.Doctor, doc);
        await PatientDocsAsync(w.Clerk, w.P1);
        await ReadAsync(await CancelDocRawAsync(w.Doctor, doc, v2, "目印ログの取消の理由"));
        refusals.Add((await RawAsync(await CancelDocRawAsync(w.Doctor, doc, v2, "目印ログの別の理由"), HttpStatusCode.Conflict)));
        await DiscardDocAsync(w.Doctor, await PlanAsync(w));

        var digests = new List<string>();
        foreach (var id in new[] { version, v2 })
        {
            var digest = (string?)await ScalarAdminAsync("SELECT to_jsonb(v)->>'content_sha256' FROM documents.document_version v WHERE v.id = @v", ("v", Guid.Parse(id)));
            digests.Add((digest ?? throw new Xunit.Sdk.XunitException("版に要約値 content_sha256 がない")).TrimStart('\\', 'x'));
        }

        // 患者 ID・出所の ID は 409 に出さない（監査は患者 ID の列を持つので、出所の ID だけ）
        string[] values = ["目印", "架空の病名", "太郎", "71.95", "72.5", "87.3", "7.45", "7.95", .. digests];
        foreach (var raw in refusals)
            foreach (var value in values.Append(theirs.Weight.Id).Append(w.P2)) Assert.False(IdentifierNoise.StripTimingFractions(Decode(raw)).Contains(value, StringComparison.OrdinalIgnoreCase), $"409 に {value} が出た");
        foreach (var value in values.Append(theirs.Weight.Id)) Assert.False(await AuditRowsContainAsync(w.Q.S.Tenant, value), $"監査に {value} が出た");
        AssertLogsDoNotContain(values);
        // 読みの応答にも要約値を出さない（9.2）
        var read = await RawAsync(await w.Doctor.GetAsync(At(doc, $"/versions/{version}"))) + await RawAsync(await w.Doctor.GetAsync(At(doc)));
        foreach (var digest in digests.Append("sha256")) Assert.DoesNotContain(digest, read, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- DOC-33 ----------

    [Fact]
    [Trait("Req", "REQ-801-1")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC33_REQ801_1_every_read_needs_a_reason_when_the_patient_has_no_encounter_today_and_leaves_one_record_of_the_view()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await CorrectAsync(w.Doctor, doc, version);
        string[] urls = [.. ReadTails(version).Select(t => At(doc, t)), $"{Api}/{w.P1}/documents"];

        // 今日の受付があれば理由は要らず、閲覧の記録が1件残る
        await EnableAccessReasonRequiredAsync(w.Q.S.Tenant);
        foreach (var url in urls)
        {
            var seen = await CountAuditAsync(w.Q.S.Tenant, "patient.viewed", w.P1, "succeeded");
            var response = await w.Doctor.GetAsync(url);
            await RawAsync(response);
            Assert.True(response.Headers.CacheControl?.NoStore == true, $"{url} に no-store がない");
            Assert.True(seen + 1 == await CountAuditAsync(w.Q.S.Tenant, "patient.viewed", w.P1, "succeeded"), $"{url} の閲覧の記録が1件でない");
        }

        await ShiftServiceDateAsync(w.E1, -1);
        foreach (var url in urls)
        {
            async Task<(long Seen, long Denied)> Records() => (await CountAuditAsync(w.Q.S.Tenant, WithoutVisit, w.P1, "succeeded"), await CountAuditAsync(w.Q.S.Tenant, WithoutVisit, w.P1, "denied"));
            var before = await Records();
            var refused = await FailAsync(await w.Doctor.GetAsync(url), HttpStatusCode.Forbidden, "access-reason-required");
            Assert.DoesNotContain("架空の目標", Decode(refused.Raw), StringComparison.Ordinal);
            Assert.True((before.Seen, before.Denied + 1) == await Records(), $"{url}：理由なしの記録");
            await RawAsync(await w.Doctor.GetAsync(url + (url.Contains('?') ? "&" : "?") + "accessReason=result_followup"));
            Assert.True((before.Seen + 1, before.Denied + 1) == await Records(), $"{url}：理由つきの記録");
        }
    }

    [Theory]
    [MemberData(nameof(AllWriteOps))]
    [Trait("Req", "REQ-801-1")]
    public async Task DOC33_the_answer_of_a_write_has_no_patient_information(string op)
    {
        var w = await WorldAsync();
        var stage = await StageAsync(w, op);
        var id = Guid.NewGuid();
        var response = await SendOpAsync(w.Doctor, stage, requestId: id);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, raw);
        if (op is not ("save" or "copies")) raw += await (await SendOpAsync(w.Doctor, stage, requestId: id)).Content.ReadAsStringAsync(Ct); // 送り直しの 200 も同じ
        foreach (var word in new[] { "架空", "太郎", "目標", "\"text\"", "\"value\"", "birth", "sha256" }) Assert.DoesNotContain(word, Decode(raw), StringComparison.OrdinalIgnoreCase);
    }

    // ---------- DOC-34 ----------

    [Fact]
    [Trait("Req", "REQ-801")]
    public async Task DOC34_REQ801_each_successful_operation_leaves_one_entry_with_its_patient_target_and_staff()
    {
        var w = await WorldAsync();
        async Task Expect(string action, string? patient, string[] targets, Func<Task> run)
        {
            async Task<long> OfPatient() => await CountAsync("""
                SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome = 'succeeded'
                  AND patient_id IS NOT DISTINCT FROM @p::uuid
                """, ("t", w.Tenant), ("a", action), ("p", patient is null ? DBNull.Value : Guid.Parse(patient)));
            var before = await DoneAsync(w, action);
            var known = await Targets(action);
            await run();
            Assert.True(before + 1 == await DoneAsync(w, action), $"{action} の記録が1件でない");
            Assert.True(await OfPatient() == await DoneAsync(w, action), $"{action} の患者が違う");
            var added = Assert.Single((await Targets(action)).Except(known).DefaultIfEmpty(""));
            if (targets.Length > 0) Assert.True(targets.Contains(added), $"{action} の対象が違う：{added}");
        }

        async Task<string[]> Targets(string action) => JsonNode.Parse((string)(await ScalarAdminAsync(
            "SELECT coalesce(json_agg(DISTINCT target_id::text), '[]')::text FROM audit.audit_entry WHERE tenant_id = @t AND action = @a AND outcome = 'succeeded'", ("t", w.Tenant), ("a", action)))!)!
            .AsArray().Select(t => (string?)t ?? "").ToArray();
        Doc doc = null!;
        await Expect("document.draft_created", w.P1, [], async () => doc = await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care));
        Assert.Contains(doc.Id, await Targets("document.draft_created"));
        (doc.EntryDate, doc.Round) = (w.Today, new JsonObject { ["kind"] = "initial", ["number"] = null });
        // 対象が同じ文書の2件目以降は Except で消えるので、操作ごとに文書を1つずつ使う
        await Expect("document.draft_saved", w.P1, [doc.Id], async () => doc = await SaveDocAsync(w.Doctor, doc.Text("goal", "架空の目標")));
        var version = "";
        await Expect("document.finalized", w.P1, [], async () => version = await FinalizeDocAsync(w.Doctor, doc));
        Assert.Contains((await Targets("document.finalized")).Single(), new[] { doc.Id, version });

        var copy = await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care);
        await Expect("document.previous_copied", w.P1, [version], async () => copy = await CopyAsync(w.Doctor, copy, version, ["goal"]));
        (copy.EntryDate, copy.Round) = (w.Today, new JsonObject { ["kind"] = "continuation", ["number"] = 2 });
        var copied = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, copy));

        Doc correction = null!;
        await Expect("document.correction_started", w.P1, [doc.Id, version], async () => correction = await CorrectAsync(w.Doctor, doc, version));
        await Expect("document.draft_discarded", w.P1, [doc.Id], () => DiscardDocAsync(w.Doctor, correction));
        await Expect("document.cancelled", w.P1, [doc.Id, version], () => CancelDocAsync(w.Doctor, doc, version));
        await Expect("document.notices_acknowledged", w.P1, [copied], async () => await ReadAsync(await AcknowledgeRawAsync(w.Doctor, copy, copied, Notices(("goal", "copied_cancelled", version)))));

        // 様式は患者なし。対象は様式の版
        string template = "";
        await Expect("document.template_saved", null, [], async () => template = await CreateTemplateOkAsync(w.Admin, "referral", "架空の別の紹介状", ReferralFields()));
        var templateVersion = (string)(await ScalarAdminAsync("SELECT id::text FROM documents.template_version WHERE template_id = @i", ("i", Guid.Parse(template))))!;
        Assert.Contains(templateVersion, await Targets("document.template_saved"));
        // 職員：患者のある操作はどれも、いま文書を読んだ医師のもので、様式は別の職員（管理者）のもの
        await GetDocAsync(w.Doctor, copy);
        var actors = JsonNode.Parse((string)(await ScalarAdminAsync("""
            SELECT json_build_object('document', (SELECT json_agg(DISTINCT actor_user_id::text) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'document.%' AND outcome = 'succeeded' AND patient_id IS NOT NULL),
              'template', (SELECT json_agg(DISTINCT actor_user_id::text) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'document.template_saved'),
              'viewer', (SELECT json_agg(DISTINCT actor_user_id::text) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'patient.viewed' AND target_id = @d))::text
            """, ("t", w.Tenant), ("d", Guid.Parse(copy.Id))))!)!;
        var doctor = (string)Assert.Single(actors["document"]!.AsArray())!;
        Assert.NotEqual(doctor, (string)Assert.Single(actors["template"]!.AsArray())!);
        if (actors["viewer"] is JsonArray viewer) Assert.Equal(doctor, (string)Assert.Single(viewer)!); // 閲覧の記録の対象が文書の ID でない実装では、この1行は照らさない

        // 拒否は成功の記録を増やさず、拒否の記録だけが残る
        var open = await PlanAsync(w);
        var (saved, denied) = (await DoneAsync(w, "document.draft_saved"), await SourceDeniedAsync(w, open));
        await FailAsync(await SaveRawAsync(w.Doctor, open.As(w.P2, w.E2)), HttpStatusCode.Conflict, "document-context-mismatch");
        Assert.Equal((saved, denied + 1), (await DoneAsync(w, "document.draft_saved"), await SourceDeniedAsync(w, open)));
    }
}
