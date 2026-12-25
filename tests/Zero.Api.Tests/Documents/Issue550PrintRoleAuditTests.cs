using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Audit;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 印刷・交付・件数の口の、職種・患者の照合・閲覧の理由・監査・ログ・医療機関の分離（#550 の C。docs/specs/documents.md 7〜9節、13.1 の DOC-26・30〜34）の受入試験。実装より先に qa が書いた。
/// A・B の口の分は <see cref="Issue550RoleAuditTests"/>。渡し方の口の職種は <see cref="Issue550HandoverTests"/>。
/// 分離の事例の一覧（TenantIsolation/DocumentCases.cs）は、アプリに登録のない口の事例を拒むので、C の口の事例は実装の PR で足す。ここでは、正しい形の本文を実際に送って確かめる。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
public sealed class Issue550PrintRoleAuditTests : Issue550PrintBase
{
    private const string WithoutVisit = "patient.viewed_without_appointment";

    /// <summary>C の書き込みの口。</summary>
    public static TheoryData<string> OutputOps => ["handout", "copy", "handover"];

    /// <summary>その口に、文書の患者・受付・今の版で送る正しい本文。</summary>
    private static async Task<(string Url, JsonObject Body)> RequestAsync(World w, string op, Doc doc, string version, string? method = null) => op switch
    {
        "handout" => ($"{Docs}/{doc.Id}/prints", PrintBody(doc, version)),
        "copy" => ($"{Docs}/{doc.Id}/prints", PrintBody(doc, version, "copy", "disclosure_request")),
        "handover" => ($"{Docs}/{doc.Id}/handovers", HandoverBody(doc, version, method ?? await MethodIdAsync(w.Clerk), doc.PatientId == w.P1 ? w.E1 : w.E2)),
        _ => throw new ArgumentException(op),
    };

    /// <summary>通らなかった応答に現れてはいけない言葉：紙の中身と、文書に書いた文（場面の文には「目印」を入れる）・患者の氏名。</summary>
    private static readonly string[] PaperWords = ["\"paper\"", "\"pages\"", "\"lines\"", "目印", "架空の", "太郎"];

    private Task<string> RowsAsync(World w) => DocumentsFingerprintAsync(w.Tenant, [.. DocumentTables, .. OutputTables]);

    private static async Task<string> RawAsync(HttpResponseMessage response, HttpStatusCode? status = null)
    {
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status is null ? response.IsSuccessStatusCode : response.StatusCode == status, $"{(int)response.StatusCode}：{raw}");
        return raw;
    }

    private static string CountsUrl(string patientId) => $"{Api}/{patientId}/document-counts";

    // ---------- DOC-32：職種 ----------

    [Theory]
    [MemberData(nameof(OutputOps))]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC32_REQ701_who_can_print_to_hand_out_print_a_copy_and_record_a_handover(string op)
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w, goal: "目印の目標");
        await PrintOkAsync(w.Doctor, doc, version); // 交付の前提
        foreach (var (role, browser, status) in new[]
                 {
                     ("管理栄養士", w.Dietitian, HttpStatusCode.Forbidden), ("管理者", w.Admin, HttpStatusCode.Forbidden), ("未ログイン", NewBrowser(), HttpStatusCode.Unauthorized),
                     ("看護師", w.Nurse, op == "copy" ? HttpStatusCode.Forbidden : HttpStatusCode.OK), ("医事職員", w.Clerk, op == "copy" ? HttpStatusCode.Forbidden : HttpStatusCode.OK), ("医師", w.Doctor, HttpStatusCode.OK),
                 })
        {
            var (url, body) = await RequestAsync(w, op, doc, version);
            var (rows, audits) = (await RowsAsync(w), await OutputAuditsAsync(w));
            using var response = await browser.PostAsync(url, body);
            if (status == HttpStatusCode.OK)
            {
                await RawAsync(response);
                continue;
            }

            var raw = await RawAsync(response, status);
            Assert.False(Regex.Unescape(raw).Contains("目印", StringComparison.Ordinal), $"{role} の断りに文書の中身が出た");
            Assert.True(rows == await RowsAsync(w), $"{role} の {op}：断ったのに行が変わった");
            Assert.Equal(audits, await OutputAuditsAsync(w));
        }
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC32_REQ701_the_counts_are_read_by_the_roles_that_print_and_only_the_physician_gets_needs_attention()
    {
        var w = await WorldAsync();
        await FinalPlanAsync(w);
        foreach (var browser in new[] { w.Nurse, w.Clerk })
            foreach (var url in new[] { CountsUrl(w.P1), $"{Api}/{w.P1}/documents" })
                Assert.DoesNotContain("needsAttention", await RawAsync(await browser.GetAsync(url)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("needsAttention", await RawAsync(await w.Doctor.GetAsync(CountsUrl(w.P1))), StringComparison.Ordinal); // 対照
        foreach (var browser in new[] { w.Dietitian, w.Admin }) await RawAsync(await browser.GetAsync(CountsUrl(w.P1)), HttpStatusCode.Forbidden);
        await RawAsync(await NewBrowser().GetAsync(CountsUrl(w.P1)), HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// 渡せる版では、医事職員・看護師にも紙の中身が返る。その生の本文に、出所の ID・手で直す前の値・手で直した印と、医師が写しを刷ったこと・その目的がない。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC32_HZ600_the_paper_for_the_clerk_and_the_nurse_has_no_source_no_value_before_the_edit_and_nothing_about_the_copy()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var draft = await SaveDocAsync(w.Doctor, WithValues(await PlanAsync(w, goal: "目印の目標"), s));
        draft = await SaveDocAsync(w.Doctor, draft.Value("weight", "71.9", w.Today));
        var version = await FinalizeDocAsync(w.Doctor, draft);
        await CopyPrintOkAsync(w.Doctor, draft, version, "disclosure_request");
        await PrintOkAsync(w.Clerk, draft, version);

        foreach (var (role, browser) in new[] { ("医事職員", w.Clerk), ("看護師", w.Nurse) })
        {
            var opened = Regex.Unescape(await RawAsync(await browser.GetAsync(At(draft))));
            var printed = Regex.Unescape(await RawAsync(await PrintRawAsync(browser, draft, version)));
            foreach (var (place, raw) in new[] { ("文書", opened), ("印刷", printed) })
                foreach (var word in new[] { "目印の目標", "71.9", "\"paper\"" }) Assert.True(raw.Contains(word, StringComparison.Ordinal), $"{role} の{place}の応答に {word} がない");
            foreach (var (place, raw) in new[] { ("文書", opened), ("印刷", printed), ("一覧", Regex.Unescape(await RawAsync(await browser.GetAsync($"{Api}/{w.P1}/documents")))), ("版の一覧", Regex.Unescape(await RawAsync(await browser.GetAsync(At(draft, "/versions"))))) })
                foreach (var word in s.Ids.Concat(["72.5", "disclosure_request", "\"copy\"", "fieldKey", "sourceState", "sourceId", "needsAttention", "edited", "手で直した", "composed", "sha256", "acknowledged"]))
                    Assert.False(raw.Contains(word, StringComparison.OrdinalIgnoreCase), $"{role} の{place}の応答に {word} が出た");
        }

        // 対照：医師には、写しを刷ったことと目的、出所の値が返る
        var physician = Regex.Unescape(await RawAsync(await w.Doctor.GetAsync($"{Api}/{w.P1}/documents")) + await RawAsync(await w.Doctor.GetAsync(At(draft, $"/versions/{version}"))) + await RawAsync(await w.Doctor.GetAsync(At(draft, "/versions"))));
        foreach (var word in new[] { "disclosure_request", "72.5", s.Weight.Id }) Assert.True(physician.Contains(word, StringComparison.Ordinal), $"医師の応答に {word} がない");
    }

    /// <summary>口の一覧：C の口がアプリにそろっている。ここにない文書の口があれば、<see cref="Issue550RoleAuditTests"/> の照らしが落とす。</summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    public void DOC32_REQ701_every_print_handover_and_count_route_of_the_design_is_in_the_app()
    {
        string[] expected =
        [
            "POST api/documents/{}/prints", "POST api/documents/{}/handovers", "GET api/patients/{}/document-counts",
            "GET api/document-handover-methods", "POST api/document-handover-methods", "PATCH api/document-handover-methods/{}",
        ];
        var routes = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => $"{m} {Regex.Replace((e.RoutePattern.RawText ?? "").Trim('/'), @"\{[^}]*\}", "{}")}"));
        Assert.Empty(expected.Except(routes, StringComparer.OrdinalIgnoreCase));
    }

    // ---------- DOC-31：患者の照合 ----------

    [Theory]
    [MemberData(nameof(OutputOps))]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-001")]
    public async Task DOC31_HZ583_a_print_or_a_handover_with_another_patient_or_another_encounter_is_a_409_writes_nothing_and_a_denial_is_recorded(string op)
    {
        var w = await WorldAsync();
        var elsewhere = await SecondEncounterAsync(w.Q, w.P1);
        var (doc, version) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Doctor, doc, version);
        var (url, good) = await RequestAsync(w, op, doc, version);

        foreach (var (patient, encounter) in new[] { (w.P2, w.E1), (w.P2, w.E2), (w.P1, w.E2), (w.P1, elsewhere), (Guid.NewGuid().ToString(), w.E1) })
        {
            var denied = await SourceDeniedAsync(w, doc);
            await StoppedAsync(w, "document-context-mismatch", () => w.Doctor.PostAsync(url, With(good.DeepClone().AsObject(), ("requestId", Guid.NewGuid().ToString()), ("patientId", patient), ("encounterId", encounter))));
            Assert.Equal(denied + 1, await SourceDeniedAsync(w, doc));
        }

        // 患者か受付がない本文、知らない項目は 400
        var rows = await RowsAsync(w);
        foreach (var (what, edit) in new (string, Action<JsonObject>)[]
                 {
                     ("patientId がない", b => b.Remove("patientId")), ("encounterId がない", b => b.Remove("encounterId")), ("patientId が null", b => b["patientId"] = null),
                     ("versionId がない", b => b.Remove("versionId")), ("requestId がない", b => b.Remove("requestId")), ("知らない項目", b => b["targetValue"] = "7.0"),
                 })
        {
            var body = good.DeepClone().AsObject();
            edit(body);
            using var response = await w.Doctor.PostAsync(url, body);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{op} で {what}：{(int)response.StatusCode}");
        }

        Assert.Equal(rows, await RowsAsync(w));
        await RawAsync(await w.Doctor.PostAsync(url, good)); // 対照
    }

    /// <summary>
    /// 開いている文書の患者・受付は合っていて、版の ID だけが別の文書のもの（遅れて届いた応答、2つのタブ、画面の誤り）。別の文書の紙を出さず、渡した記録にしない。
    /// どの版も、それ自身の文書でなら通る（対照）。止まる理由は、文書と版の組だけになる。断りの符号は設計メモにないので決めない（4xx で、中身がないことまで）。
    /// </summary>
    [Theory]
    [MemberData(nameof(OutputOps))]
    [Trait("Req", "REQ-331")]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC31_HZ583_a_version_of_another_document_of_the_same_patient_or_of_another_patient_is_not_printed_copied_or_handed_over(string op)
    {
        var w = await WorldAsync();
        var (open, version) = await FinalPlanAsync(w, goal: "目印の開いた目標");
        var letter = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).Text("purpose", "目印の紹介の目的")); // 患者も受付も同じ
        var (elsewhere, elsewhereVersion) = await FinalPlanAsync(w, await SecondEncounterAsync(w.Q, w.P1), goal: "目印の別の受付の目標");
        var (another, anotherVersion) = await FinalPlanAsync(w, w.E2, w.P2, goal: "目印の別の患者の目標");
        (string What, Doc Doc, string Version)[] others =
        [
            ("同じ患者・同じ受付の紹介状", letter, await FinalizeDocAsync(w.Doctor, letter)), ("同じ患者の別の受付の計画", elsewhere, elsewhereVersion), ("別の患者の計画", another, anotherVersion),
        ];

        // 交付は、刷っていないことで先に止まらないよう、印を付ける
        async Task<HttpResponseMessage> SendAsync(Doc doc, string versionId)
        {
            var (url, body) = await RequestAsync(w, op, doc, versionId);
            if (op == "handover") body["notPrintedAcknowledged"] = true;
            return await w.Doctor.PostAsync(url, body);
        }

        foreach (var (what, _, foreign) in others)
        {
            var (rows, audits) = (await RowsAsync(w), await OutputAuditsAsync(w));
            using var response = await SendAsync(open, foreign);
            var raw = Regex.Unescape(await response.Content.ReadAsStringAsync(Ct));
            Assert.True((int)response.StatusCode is >= 400 and < 500, $"{op} で{what}の版：{(int)response.StatusCode}：{raw}");
            foreach (var word in PaperWords) Assert.False(raw.Contains(word, StringComparison.Ordinal), $"{op} で{what}の版：断りに {word} がある");
            Assert.True(rows == await RowsAsync(w), $"{op} で{what}の版：断ったのに行が変わった");
            Assert.Equal(audits, await OutputAuditsAsync(w));
        }

        foreach (var (what, doc, own) in others.Prepend(("開いている文書", open, version)))
        {
            using var response = await SendAsync(doc, own);
            Assert.True(response.IsSuccessStatusCode, $"対照：{what}が {(int)response.StatusCode}");
            Assert.Equal(doc.Id, (string)Assert.Single(await OutputRowsAsync(op == "handover" ? "document_handover" : "document_print", own))["document_id"]!);
        }
    }

    // ---------- DOC-33：閲覧の理由と記録 ----------

    /// <summary>印刷の 201・送り直しの 200・件数は、患者の情報を返す口（9.1）。理由が要るのになければ、印刷の行も「刷った」記録も残らない。</summary>
    [Theory]
    [InlineData("handout")]
    [InlineData("copy")]
    [Trait("Req", "REQ-801-1")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC33_REQ801_1_a_print_and_its_resend_need_a_reason_without_an_encounter_today_and_each_leaves_one_record_of_the_view(string op)
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await EnableAccessReasonRequiredAsync(w.Q.S.Tenant);
        async Task<(long Seen, long Without, long Denied)> Views() => (await CountAuditAsync(w.Q.S.Tenant, "patient.viewed", w.P1, "succeeded"),
            await CountAuditAsync(w.Q.S.Tenant, WithoutVisit, w.P1, "succeeded"), await CountAuditAsync(w.Q.S.Tenant, WithoutVisit, w.P1, "denied"));

        // 今日の受付がある：理由は要らず、最初も送り直しも閲覧の記録が1件ずつ
        var (url, body) = await RequestAsync(w, op, doc, version);
        for (var time = 0; time < 2; time++)
        {
            var before = await Views();
            var response = await w.Doctor.PostAsync(url, body.DeepClone());
            await RawAsync(response, time == 0 ? HttpStatusCode.Created : HttpStatusCode.OK);
            Assert.True(response.Headers.CacheControl?.NoStore == true, "紙の中身の応答に no-store がない");
            Assert.Equal((before.Seen + 1, before.Without, before.Denied), await Views());
        }

        await ShiftServiceDateAsync(w.E1, -1);
        var fresh = With(body.DeepClone().AsObject(), ("requestId", Guid.NewGuid().ToString()));
        foreach (var refused in new[] { body, fresh }) // 前に刷った要求の送り直しも、新しい印刷も
        {
            var before = await Views();
            await StoppedAsync(w, "access-reason-required", () => w.Doctor.PostAsync(url, refused.DeepClone()), HttpStatusCode.Forbidden);
            Assert.Equal((before.Seen, before.Without, before.Denied + 1), await Views());
        }

        Assert.Single(await PrintRowsAsync(version));
        foreach (var allowed in new[] { body, fresh })
        {
            var before = await Views();
            await RawAsync(await w.Doctor.PostAsync(url, With(allowed.DeepClone().AsObject(), ("accessReason", "result_followup"))));
            Assert.Equal((before.Seen, before.Without + 1, before.Denied), await Views());
        }

        Assert.Equal(2, (await PrintRowsAsync(version)).Length);
    }

    [Fact]
    [Trait("Req", "REQ-801-1")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC33_REQ801_1_reading_only_the_counts_is_recorded_apart_from_the_list_and_still_needs_a_reason()
    {
        var w = await WorldAsync();
        await FinalPlanAsync(w);
        await EnableAccessReasonRequiredAsync(w.Q.S.Tenant);
        Task<long> Kind(string action, string outcome, bool counts) => CountAsync(
            $"SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND patient_id = @p AND action = @a AND outcome = @o AND target_type {(counts ? "=" : "<>")} 'patient_document_counts'",
            ("t", w.Tenant), ("p", Guid.Parse(w.P1)), ("a", action), ("o", outcome));

        var (countsBefore, listBefore) = (await Kind("patient.viewed", "succeeded", true), await Kind("patient.viewed", "succeeded", false));
        var response = await w.Clerk.GetAsync(CountsUrl(w.P1));
        await RawAsync(response);
        Assert.True(response.Headers.CacheControl?.NoStore == true, "件数の応答に no-store がない");
        Assert.Equal((countsBefore + 1, listBefore), (await Kind("patient.viewed", "succeeded", true), await Kind("patient.viewed", "succeeded", false)));
        await RawAsync(await w.Clerk.GetAsync($"{Api}/{w.P1}/documents"));
        Assert.Equal((countsBefore + 1, listBefore + 1), (await Kind("patient.viewed", "succeeded", true), await Kind("patient.viewed", "succeeded", false)));

        await ShiftServiceDateAsync(w.E1, -1);
        var refused = await FailAsync(await w.Clerk.GetAsync(CountsUrl(w.P1)), HttpStatusCode.Forbidden, "access-reason-required");
        Assert.DoesNotContain("undelivered", refused.Raw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((0, 1), (await Kind(WithoutVisit, "succeeded", true), await CountAuditAsync(w.Q.S.Tenant, WithoutVisit, w.P1, "denied")));
        await RawAsync(await w.Clerk.GetAsync(CountsUrl(w.P1) + "?accessReason=result_followup"));
        Assert.Equal((1, 1), (await Kind(WithoutVisit, "succeeded", true), await CountAuditAsync(w.Q.S.Tenant, WithoutVisit, w.P1, "denied")));
    }

    /// <summary>件数だけを読んで多くの患者を順に調べても、抽出（大量の閲覧）に出る。</summary>
    [Fact]
    [Trait("Req", "REQ-801-1")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC33_HZ600_reading_only_the_counts_of_many_patients_is_found_by_the_bulk_view_screening()
    {
        var w = await WorldAsync();
        using (var set = await PutSettingAsync(w.Admin, AuditApi.BulkViewSetting, new { patients = 2, minutes = 60 })) await RawAsync(set);
        foreach (var patient in new[] { w.P1, w.P2 }) await RawAsync(await w.Dietitian.GetAsync(CountsUrl(patient)), HttpStatusCode.Forbidden); // 断られた読みは数えない
        var (reader, _) = await StaffOfAsync(w.Q.S.Tenant, Role.Clerk, 48); // ほかに患者を開いていない職員
        foreach (var patient in new[] { w.P1, w.P2 }) await RawAsync(await reader.GetAsync(CountsUrl(patient)));
        var expected = JsonNode.Parse((string)(await ScalarAdminAsync("SELECT coalesce(json_agg(seq ORDER BY seq), '[]')::text FROM audit.audit_entry WHERE tenant_id = @t AND target_type = 'patient_document_counts' AND outcome = 'succeeded'", ("t", w.Tenant)))!)!
            .AsArray().Select(x => (long)x!).ToArray();
        Assert.Equal(2, expected.Length);

        var flagged = (await ReadAsync(await w.Admin.GetAsync($"{AuditApi.Screening}?rule=bulk_view")))["items"]!.AsArray().Select(i => (long)i!["seq"]!).ToArray();

        Assert.Empty(expected.Except(flagged));
    }

    [Fact]
    [Trait("Req", "REQ-801-1")]
    public async Task DOC33_the_answer_of_a_handover_and_its_resend_has_no_patient_information()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Clerk, doc, version);
        var (url, body) = await RequestAsync(w, "handover", doc, version);
        var raw = await RawAsync(await w.Clerk.PostAsync(url, body.DeepClone())) + await RawAsync(await w.Clerk.PostAsync(url, body.DeepClone()));
        foreach (var word in new[] { "架空", "太郎", "目標", "\"paper\"", "birth", "sha256", w.P1 }) Assert.DoesNotContain(word, Regex.Unescape(raw), StringComparison.OrdinalIgnoreCase);
    }

    // ---------- DOC-34：操作の記録 ----------

    [Fact]
    [Trait("Req", "REQ-801")]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC34_REQ801_REQ332_a_print_a_copy_and_a_handover_each_leave_one_entry_with_the_patient_the_target_the_staff_and_the_purpose()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        var printed = await PrintOkAsync(w.Nurse, doc, version);
        var copied = await CopyPrintOkAsync(w.Doctor, doc, version, "disclosure_request");
        await HandOverOkAsync(w, w.Clerk, doc, version);
        // 送り直しは「刷った」「渡した」を増やさない（閲覧の記録だけが増える）
        var again = Guid.NewGuid();
        for (var i = 0; i < 2; i++) await PrintOkAsync(w.Nurse, doc, version, requestId: again);

        foreach (var (action, target, staff, purpose, count) in new[]
                 {
                     ("document.printed", (string)printed["printId"]!, w.Q.NurseStaff.StaffId.ToString(), null, 2), ("output.printed", (string)copied["printId"]!, w.DoctorId, "disclosure_request", 1),
                     ("document.handed_over", doc.Id, w.Q.S.ClerkStaffId.ToString(), (string?)null, 1),
                 })
        {
            Assert.Equal(count, await DoneAsync(w, action));
            Assert.True(1 == await CountAsync("""
                SELECT count(*) FROM audit.audit_entry a JOIN access.staff s ON s.tenant_id = a.tenant_id AND s.user_id = a.actor_user_id
                WHERE a.tenant_id = @t AND a.chain_kind = 'audit' AND a.action = @a AND a.outcome = 'succeeded' AND a.patient_id = @p AND a.target_id = @i AND s.id = @s AND a.purpose IS NOT DISTINCT FROM @u::text
                """, ("t", w.Tenant), ("a", action), ("p", Guid.Parse(w.P1)), ("i", Guid.Parse(target)), ("s", Guid.Parse(staff)), ("u", purpose is null ? DBNull.Value : purpose)), $"{action} の患者・対象・職員・目的のどれかが違う");
        }
    }

    /// <summary>
    /// 行を書き始めた後に、操作の記録を書けずに止まる：行だけが残らず、紙の中身を返さない。直った後に同じ requestId で送ると1行だけできる。
    /// 監査の全部が書けない場合だけだと、閲覧の記録（9.1）が先に落ちて、行と操作の記録が別々に書かれる作りでも通る。そこで、その操作の記録だけが書けない場合も見る。
    /// </summary>
    [Theory]
    [InlineData("handout", false)]
    [InlineData("handout", true)]
    [InlineData("copy", false)]
    [InlineData("copy", true)]
    [InlineData("handover", false)]
    [InlineData("handover", true)]
    [Trait("Req", "REQ-801")]
    [Trait("Req", "REQ-332")]
    public async Task DOC34_stopped_midway_when_the_record_of_the_operation_cannot_be_written_no_row_and_no_paper_is_left_and_the_same_request_later_makes_one_row(string op, bool onlyThisOperation)
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w, goal: "目印の目標");
        if (op == "handover") await PrintOkAsync(w.Clerk, doc, version); // 交付の前提
        var staff = op == "copy" ? w.Doctor : w.Clerk;
        var table = op == "handover" ? "document_handover" : "document_print";
        var (url, body) = await RequestAsync(w, op, doc, version);
        var (rows, audits) = (await RowsAsync(w), await OutputAuditsAsync(w));

        await ExecAdminAsync(onlyThisOperation
            ? """
              CREATE FUNCTION public.qa550_block() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'qa550: audit insert blocked'; END $$;
              CREATE TRIGGER qa550_block BEFORE INSERT ON audit.audit_entry FOR EACH ROW WHEN (NEW.action IN ('document.printed', 'output.printed', 'document.handed_over')) EXECUTE FUNCTION public.qa550_block();
              """
            : "REVOKE INSERT ON audit.audit_entry FROM zero_app");
        try
        {
            using var response = await staff.PostAsync(url, body.DeepClone());
            var raw = Regex.Unescape(await response.Content.ReadAsStringAsync(Ct));
            Assert.True((int)response.StatusCode >= 500, $"{op}：操作の記録が書けないのに {(int)response.StatusCode}：{raw}");
            foreach (var word in PaperWords) Assert.False(raw.Contains(word, StringComparison.Ordinal), $"{op}：止まった応答に {word} がある");
        }
        finally
        {
            await ExecAdminAsync(onlyThisOperation ? "DROP TRIGGER qa550_block ON audit.audit_entry; DROP FUNCTION public.qa550_block()" : "GRANT INSERT ON audit.audit_entry TO zero_app");
        }

        Assert.True(rows == await RowsAsync(w), $"{op}：操作の記録が書けなかったのに、行が残った");
        Assert.Equal(audits, await OutputAuditsAsync(w));

        var again = await RawAsync(await staff.PostAsync(url, body.DeepClone()));
        Assert.Equal(op != "handover", again.Contains("\"paper\"", StringComparison.Ordinal));
        Assert.Equal((string)body["requestId"]!, (string)Assert.Single(await OutputRowsAsync(table, version))["request_id"]!);
        Assert.Equal((audits.Handout + (op == "handout" ? 1 : 0), audits.Copy + (op == "copy" ? 1 : 0), audits.Handover + (op == "handover" ? 1 : 0)), await OutputAuditsAsync(w));
    }

    // ---------- DOC-30：値を出さない ----------

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Req", "REQ-801")]
    public async Task DOC30_the_logs_the_audit_and_the_answers_of_prints_and_handovers_have_no_value_and_no_digest()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var draft = await SaveDocAsync(w.Doctor, WithValues(await PlanAsync(w, goal: "目印ログの目標"), s));
        var version = await FinalizeDocAsync(w.Doctor, draft);
        var answers = new List<string> { await RawAsync(await PrintRawAsync(w.Clerk, draft, version)), await RawAsync(await CopyPrintRawAsync(w.Doctor, draft, version)), await RawAsync(await HandOverRawAsync(w, w.Clerk, draft, version)) };
        var refusals = new List<string>
        {
            (await FailAsync(await PrintRawAsync(w.Clerk, draft.As(w.P2, w.E2), version), HttpStatusCode.Conflict, "document-context-mismatch")).Raw,
            (await FailAsync(await HandOverRawAsync(w, w.Clerk, draft, version, encounterId: w.E2), HttpStatusCode.Conflict, "document-context-mismatch")).Raw,
        };
        await ChangePatientAsync(w, name: "架空　目印太郎");
        refusals.Add((await FailAsync(await PrintRawAsync(w.Clerk, draft, version), HttpStatusCode.Conflict, NameChanged)).Raw);
        await UnlinkOkAsync(w.Q, s.Report, w.P1);
        refusals.Add((await FailAsync(await PrintRawAsync(w.Clerk, draft, version), HttpStatusCode.Conflict, SourceChanged)).Raw);
        refusals.Add((await FailAsync(await CopyPrintRawAsync(w.Doctor, draft, version), HttpStatusCode.Conflict, CopyUnlinked)).Raw);

        var digests = JsonNode.Parse((string)(await ScalarAdminAsync("""
            SELECT json_agg(x)::text FROM (SELECT ltrim(to_jsonb(p)->>'composed_sha256', '\x') AS x FROM documents.document_print p WHERE p.version_id = @v
              UNION SELECT ltrim(to_jsonb(v)->>'content_sha256', '\x') FROM documents.document_version v WHERE v.id = @v) d
            """, ("v", Guid.Parse(version))))!)!.AsArray().Select(d => (string)d!).ToArray();
        Assert.Equal(3, digests.Length);
        Assert.All(digests, d => Assert.True(d.Length >= 40, "要約値の形が違う"));

        string[] values = ["目印", "架空の指導", "架空の病名", "太郎", "72.5", "7.45", .. digests];
        foreach (var raw in refusals)
            foreach (var value in values.Append(w.P2).Append(s.Hba1c.Id)) Assert.False(Regex.Unescape(raw).Contains(value, StringComparison.OrdinalIgnoreCase), $"断りに {value} が出た");
        foreach (var value in values) Assert.False(await AuditRowsContainAsync(w.Q.S.Tenant, value), $"監査に {value} が出た");
        AssertLogsDoNotContain(values);
        foreach (var raw in answers.Append(await RawAsync(await w.Doctor.GetAsync(At(draft, $"/versions/{version}")))).Append(await RawAsync(await w.Doctor.GetAsync($"{Api}/{w.P1}/documents"))))
            foreach (var digest in digests.Append("sha256")) Assert.DoesNotContain(digest, raw, StringComparison.OrdinalIgnoreCase); // 要約値は、通った応答にも出ない
    }

    // ---------- DOC-26：医療機関の分離 ----------

    /// <summary>
    /// 正しい形の本文・クエリを、別の医療機関の実在する ID と、見つからない ID で送り、どちらも同じ 404（400 で止まる事例は、分離を確かめたことにならない。PR #1187 のセキュリティ R2）。
    /// 受付を指して文書を作る口（A・B の口だが、別の医療機関の受付の事例がなかった）もここで確かめる。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task DOC26_NFR015_1_another_clinics_document_patient_encounter_and_method_are_the_same_404_as_unknown_ids_at_every_print_handover_and_count_route()
    {
        var a = await WorldAsync();
        var b = await WorldAsync("kakuu-02", "架空第二クリニック", 50);
        var (theirs, theirVersion) = await FinalPlanAsync(a, goal: "目印第一の目標");
        await PrintOkAsync(a.Clerk, theirs, theirVersion);
        var theirMethod = await MethodIdAsync(a.Clerk);
        var ownMethod = await MethodIdAsync(b.Clerk);
        async Task<string> Rows() => await DocumentsFingerprintAsync(a.Tenant, [.. DocumentTables, .. OutputTables, "documents.handover_method"]) + await DocumentsFingerprintAsync(b.Tenant, [.. DocumentTables, .. OutputTables, "documents.handover_method"]);
        var before = await Rows();

        async Task Same404(string what, Func<bool, Task<HttpResponseMessage>> send)
        {
            using var foreign = await send(true);
            using var unknown = await send(false);
            var (left, right) = (await foreign.Content.ReadAsStringAsync(Ct), await unknown.Content.ReadAsStringAsync(Ct));
            Assert.True((HttpStatusCode.NotFound, HttpStatusCode.NotFound) == (foreign.StatusCode, unknown.StatusCode), $"{what}：{(int)foreign.StatusCode}・{(int)unknown.StatusCode}：{left}");
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(left, right), $"{what}：別の医療機関と見つからない ID で本文が違う");
            Assert.False(Regex.Unescape(left).Contains("目印", StringComparison.Ordinal), $"{what}：中身が出た");
        }

        foreach (var op in new[] { "handout", "copy", "handover" })
        {
            await Same404(op, async exists =>
            {
                var target = exists ? theirs : new Doc(Guid.NewGuid().ToString(), theirs.PatientId, theirs.EncounterId);
                var (url, body) = await RequestAsync(a, op, target, theirVersion, ownMethod);
                return await b.Doctor.PostAsync(url, body);
            });
        }

        await Same404("件数", exists => b.Doctor.GetAsync(CountsUrl(exists ? a.P1 : Guid.NewGuid().ToString())));
        await Same404("渡し方を変える", exists => PatchMethodAsync(b, exists ? theirMethod : Guid.NewGuid().ToString(), ("label", "架空の書き換え")));
        await Same404("文書を作る", exists => CreateDocRawAsync(b.Doctor, exists ? a.E1 : Guid.NewGuid().ToString(), exists ? a.P1 : Guid.NewGuid().ToString(), b.Care));

        // 自分の文書の口に、別の医療機関の版・受付・基本情報の版を渡す：見つからない ID と同じ答えで、行ができない
        var (own, ownVersion) = await FinalPlanAsync(b);
        await PrintOkAsync(b.Clerk, own, ownVersion);
        before = await Rows();
        async Task SameRefusal(string what, Func<string, Task<HttpResponseMessage>> send, string foreignId)
        {
            using var foreign = await send(foreignId);
            using var unknown = await send(Guid.NewGuid().ToString());
            Assert.True(!foreign.IsSuccessStatusCode && foreign.StatusCode == unknown.StatusCode, $"{what}：{(int)foreign.StatusCode}・{(int)unknown.StatusCode}");
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await unknown.Content.ReadAsStringAsync(Ct)), $"{what}：本文が違う");
        }

        await SameRefusal("版（印刷）", id => PrintRawAsync(b.Doctor, own, id), theirVersion);
        await SameRefusal("版（写し）", id => CopyPrintRawAsync(b.Doctor, own, id), theirVersion);
        await SameRefusal("版（交付）", id => HandOverRawAsync(b, b.Doctor, own, id, notPrinted: true), theirVersion);
        await SameRefusal("交付の受付", id => HandOverRawAsync(b, b.Doctor, own, ownVersion, encounterId: id), a.E1);
        Assert.Equal(before, await Rows());

        var renamed = await ChangePatientAsync(b, name: "架空　花太郎");
        await SameRefusal("氏名を確かめた印", id => PrintRawAsync(b.Clerk, own, ownVersion, id), await CurrentVersionIdAsync(a.Q.S.Tenant, a.P1));
        await PrintOkAsync(b.Clerk, own, ownVersion, renamed); // 対照
        // 渡し方の一覧に、別の医療機関のものがない
        Assert.DoesNotContain(theirMethod, await RawAsync(await b.Admin.GetAsync(Methods)), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND (patient_id = @p OR target_id = @d OR target_id = @v)",
            ("t", b.Tenant), ("p", Guid.Parse(a.P1)), ("d", Guid.Parse(theirs.Id)), ("v", Guid.Parse(theirVersion))));
    }
}
