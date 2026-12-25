using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診（#546）の受入試験のうち、問診のない受付への最初の画像の添付（作成と添付を1つの要求にする口。設計メモ docs/specs/questionnaire-intake.md 6.2a、
/// #546 の architect のコメントの表）。PR #1125 の動作確認 M1（最初の画像が断られると、中身のない問診が残る）を受けて、qa が実装者とは別に書いた。
/// 守ること：画像が断られた・途中で止まった・相手が違うときに、問診も画像も1件も残らない。同じ送信を何度送っても、問診は1つで画像は1枚。
/// 実装の細部（応答の寸法など）の確かめは Issue546QuestionnaireScreenImplementationTests（開発担当）にある。
/// </summary>
[Trait("Issue", "546")]
public sealed class Issue546QuestionnaireFirstImageTests : Issue546QuestionnaireTestBase
{
    private static Task<HttpResponseMessage> FirstAsync(Browser b, string encounterId, string patientId, HttpContent content, Guid? requestId = null, string kind = "questionnaire", bool withAntiforgery = true) =>
        b.SendAsync(HttpMethod.Post, $"{Enc}/{encounterId}/questionnaires/images?patientId={patientId}&kind={kind}&requestId={requestId ?? Guid.NewGuid()}", content, withAntiforgery);

    private static Task<HttpResponseMessage> FirstAsync(Browser b, Person546 p, byte[]? bytes = null, Guid? requestId = null, string kind = "questionnaire") =>
        FirstAsync(b, p.EncounterId, p.PatientId, Raw(bytes ?? Issue546ImageSamples.Jpeg(), "image/jpeg"), requestId, kind);

    private static async Task<(string Questionnaire, string Image)> PairOf(HttpResponseMessage r, HttpStatusCode status)
    {
        Assert.Equal(status, r.StatusCode);
        var json = (await JsonOf(r))!;
        Assert.Equal(2, (int)json["changeNumber"]!);
        return ((string)json["questionnaireId"]!, (string)json["imageId"]!);
    }

    private static async Task AssertNoQuestionnaireAsync(Browser b, Person546 p, string what)
    {
        var (json, _) = await ReadOkAsync(b, p);
        Assert.True(json.AsObject().ContainsKey("questionnaire") && json["questionnaire"] is null, $"問診のない受付の読みに問診が出た（{what}）");
    }

    [Fact]
    [Trait("Req", "NFR-036")]
    [Trait("Req", "REQ-102-1")]
    [Trait("Hazard", "HZ-610")]
    public async Task QI04_6_2a_every_unacceptable_file_is_refused_with_its_code_and_leaves_no_questionnaire_and_the_encounter_can_still_be_cancelled()
    {
        var w = await WorldAsync();
        var before = await FingerprintAsync(w.Tenant);
        var status = await EncounterStatusAdminAsync(w.P1.EncounterId);
        var records = 0;

        async Task RefusedAsync(string sample, HttpContent content, HttpStatusCode expected, string code, bool recorded)
        {
            await AssertProblemAsync(await FirstAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, content), expected, code);
            Assert.True(Enumerable.SequenceEqual(before, await FingerprintAsync(w.Tenant)), $"断った画像（{sample}）の後に、問診の表の行が増えている");
            await AssertNoQuestionnaireAsync(w.Clerk, w.P1, sample);
            if (recorded) records++;
            // 拒否の記録：対象は受付、患者IDなし（6.2a の1）
            Assert.True(records == await CountAdminAsync(
                "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'questionnaire.image_rejected' AND outcome = 'denied' AND patient_id IS NULL AND target_type = 'encounter' AND target_id = @e",
                ("t", w.Tenant.Id), ("e", Guid.Parse(w.P1.EncounterId))), $"断った画像（{sample}）の拒否の記録が {records} 件でない");
            Assert.False(await AuditRowsContainAsync(w.Tenant, code), "拒否の符号が監査に入っている");
        }

        foreach (var row in Issue546QuestionnaireImageTests.Rejected)
        {
            var (sample, contentType, expected, code) = row.Data;
            // 宣言の Content-Type で断るもの（本文を読まない）は、6.3 の口と同じく記録しない
            await RefusedAsync(sample, Raw(Issue546QuestionnaireImageTests.SampleOf(sample), contentType), (HttpStatusCode)expected, code, recorded: sample != "jpeg-as-text");
        }

        foreach (var withLength in new[] { true, false })
        {
            var big = new byte[(5 * 1024 * 1024) + 1];
            Issue546ImageSamples.Jpeg().AsSpan(0, 20).CopyTo(big);
            HttpContent content = withLength ? new ByteArrayContent(big) : new StreamContent(new Issue546QuestionnaireImageTests.NonSeekableStream(big));
            content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            if (!withLength) Assert.Null(content.Headers.ContentLength);
            await RefusedAsync($"5 MiB + 1（長さの宣言 {(withLength ? "あり" : "なし")}）", content, HttpStatusCode.RequestEntityTooLarge, "questionnaire-image-too-large", recorded: true);
        }

        Assert.Equal(0L, await AuditAnyOutcomeAsync(w.Tenant, "questionnaire.created"));
        Assert.Equal(status, await EncounterStatusAdminAsync(w.P1.EncounterId));
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, "架空の取消")).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-102-1")]
    public async Task QI04_6_2a_after_a_refusal_the_same_request_id_with_a_good_image_creates_one_questionnaire_with_one_image_and_the_next_steps_continue_from_number_2()
    {
        var w = await WorldAsync();
        var before = await FingerprintAsync(w.Tenant);
        var request = Guid.NewGuid();
        await AssertProblemAsync(await FirstAsync(w.Clerk, w.P1, Issue546ImageSamples.Pdf(), request), HttpStatusCode.UnsupportedMediaType, "questionnaire-image-format-unsupported");
        var (q, image) = await PairOf(await FirstAsync(w.Clerk, w.P1, requestId: request), HttpStatusCode.Created);

        // 増えた行は、問診1・変更2・状態1・結び付け1・画像1・中身1だけ
        var added = QuestionnaireTables.Zip((await FingerprintAsync(w.Tenant)).Zip(before, (now, was) => now - was)).Where(x => x.Second != 0).ToDictionary(x => x.First, x => x.Second);
        Assert.Equal(
            new Dictionary<string, long> { ["questionnaire"] = 1, ["questionnaire_change"] = 2, ["questionnaire_state"] = 1, ["questionnaire_link"] = 1, ["questionnaire_image"] = 1, ["questionnaire_image_content"] = 1 }.OrderBy(x => x.Key, StringComparer.Ordinal),
            added.OrderBy(x => x.Key, StringComparer.Ordinal));
        var (json, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal((q, 2, "unconfirmed"), ((string)json["questionnaire"]!["questionnaireId"]!, (int)json["questionnaire"]!["changeNumber"]!, (string)json["questionnaire"]!["confirmation"]!["state"]!));
        Assert.Equal(image, (string)Assert.Single(json["questionnaire"]!["images"]!.AsArray())!["imageId"]!);
        await AssertNoQuestionnaireAsync(w.Physician, w.P2, "別の患者の受付");

        // 続きの操作（添付・書き写し・確かめ）は、番号2から進む
        var (_, n) = await AttachOkAsync(w.Clerk, q, w.P1, 2);
        (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, n, null, Answer(w.Item["allergies"], "yes", "架空の薬A"));
        Assert.Equal(4, n);
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-204-4")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-601")]
    public async Task QI01_6_2a_another_patient_no_permission_no_login_no_antiforgery_token_a_cancelled_encounter_and_an_existing_questionnaire_are_refused_and_nothing_is_written()
    {
        var w = await WorldAsync();
        var existing = await CreateQOkAsync(w.Clerk, w.P2);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(w.Clerk, w.P3.EncounterId, w.P3.PatientId, "架空の取消")).StatusCode);
        var before = await FingerprintAsync(w.Tenant);
        static HttpContent Good() => Raw(Issue546ImageSamples.Jpeg(), "image/jpeg");

        // 別の患者：P1 の受付に P3 の患者ID。取り違えの未遂として拒否を記録する（6.1）
        var denials = await DenialsAsync(w.Tenant);
        await AssertProblemAsync(await FirstAsync(w.Clerk, w.P1.EncounterId, w.P3.PatientId, Good()), HttpStatusCode.Conflict, "questionnaire-context-mismatch");
        Assert.Equal(denials + 1, await DenialsAsync(w.Tenant));

        // 権限がない（管理栄養士・管理者）：本文を読む前に断る（受けない画像でも 415 でなく 403 で、画像の拒否の記録も残らない）
        foreach (var b in new[] { w.Dietitian, w.Admin })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await FirstAsync(b, w.P1)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await FirstAsync(b, w.P1, Issue546ImageSamples.Pdf())).StatusCode);
        }

        Assert.Equal(0L, await AuditAnyOutcomeAsync(w.Tenant, "questionnaire.image_rejected"));

        // ログインしていない・偽造リクエスト対策のトークンがない
        var anonymous = w.Clerk.WithCookies(new Dictionary<string, string>());
        await anonymous.VisitAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await FirstAsync(anonymous, w.P1)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await FirstAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, Good(), withAntiforgery: false)).StatusCode);

        // 取消の受付・既に問診がある受付（既にある問診のIDを返し、その問診には何も足さない）
        await AssertProblemAsync(await FirstAsync(w.Clerk, w.P3), HttpStatusCode.Conflict, "encounter-cancelled");
        var taken = await FirstAsync(w.Clerk, w.P2);
        await AssertProblemAsync(taken, HttpStatusCode.Conflict, "encounter-has-questionnaire");
        Assert.Equal(existing, (string)(await JsonOf(taken))!["questionnaireId"]!);
        Assert.Equal(1, await ChangeNumberAsync(existing));

        // 指定の誤り
        await AssertProblemAsync(await FirstAsync(w.Clerk, w.P1, kind: "x-ray"), HttpStatusCode.BadRequest, "questionnaire-image-query-invalid");

        Assert.Equal(before, await FingerprintAsync(w.Tenant));
        await AssertNoQuestionnaireAsync(w.Clerk, w.P1, "断られた後");
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task QI17_6_2a_another_clinics_encounter_answers_like_a_missing_one_and_another_clinics_patient_like_a_missing_patient_and_neither_clinic_gets_a_row()
    {
        var w = await WorldAsync();
        var other = await WorldAsync("kakuu-02", "架空第二クリニック");
        var (mine, theirs) = (await FingerprintAsync(w.Tenant), await FingerprintAsync(other.Tenant));

        async Task<string> BodyAsync(string encounter, string patient, HttpStatusCode expected)
        {
            var r = await FirstAsync(w.Clerk, encounter, patient, Raw(Issue546ImageSamples.Jpeg(), "image/jpeg"));
            Assert.Equal(expected, r.StatusCode);
            return await r.Content.ReadAsStringAsync(Ct);
        }

        var missing = Guid.NewGuid().ToString();
        var foreign = await BodyAsync(other.P1.EncounterId, other.P1.PatientId, HttpStatusCode.NotFound);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(foreign, await BodyAsync(missing, missing, HttpStatusCode.NotFound)), "別の医療機関の受付の 404 が、存在しない受付と違う本文");
        var patient = await BodyAsync(w.P1.EncounterId, other.P1.PatientId, HttpStatusCode.Conflict);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(patient, await BodyAsync(w.P1.EncounterId, missing, HttpStatusCode.Conflict)), "別の医療機関の患者の 409 が、存在しない患者と違う本文");
        Assert.Equal(mine, await FingerprintAsync(w.Tenant));
        Assert.Equal(theirs, await FingerprintAsync(other.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-102")]
    [Trait("Hazard", "HZ-601")]
    public async Task QI10_6_2a_resending_returns_the_same_pair_even_after_the_questionnaire_was_unlinked_and_the_encounter_cancelled_and_a_changed_request_is_409()
    {
        var w = await WorldAsync();
        var request = Guid.NewGuid();
        var sent = await PairOf(await FirstAsync(w.Clerk, w.P1, requestId: request), HttpStatusCode.Created);
        var before = await FingerprintAsync(w.Tenant);
        Assert.Equal(sent, await PairOf(await FirstAsync(w.Clerk, w.P1, requestId: request), HttpStatusCode.OK));

        // 同じ requestId で、ファイル・種類・受付のどれか1つが違う
        await AssertProblemAsync(await FirstAsync(w.Clerk, w.P1, Issue546ImageSamples.Jpeg(new() { Width = 20 }), request), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await FirstAsync(w.Clerk, w.P1, requestId: request, kind: "brought_document"), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await FirstAsync(w.Clerk, w.P2, requestId: request), HttpStatusCode.Conflict, "request-id-reused");
        // 別の職員の同じ requestId は送り直しではない。もう問診のある受付なので断る
        await AssertProblemAsync(await FirstAsync(w.Nurse, w.P1, requestId: request), HttpStatusCode.Conflict, "encounter-has-questionnaire");
        Assert.Equal(before, await FingerprintAsync(w.Tenant));

        // 応答が届かないまま、別の職員が取り違えに気づいて P2 へ結び付け直し、P1 の受付も取り消した後の送り直し：P1 に2つ目の問診を作らず、P2 の問診にも足さない
        var n = await UnlinkOkAsync(w.Nurse, sent.Questionnaire, w.P1, 2);
        n = await RelinkOkAsync(w.Nurse, w.P2, sent.Questionnaire, n);
        Assert.Equal(sent, await PairOf(await FirstAsync(w.Clerk, w.P1, requestId: request), HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(w.Nurse, w.P1.EncounterId, w.P1.PatientId, "架空の取消")).StatusCode);
        before = await FingerprintAsync(w.Tenant);
        Assert.Equal(sent, await PairOf(await FirstAsync(w.Clerk, w.P1, requestId: request), HttpStatusCode.OK));
        Assert.Equal(before, await FingerprintAsync(w.Tenant));
        Assert.Equal(n, await ChangeNumberAsync(sent.Questionnaire));
        await AssertNoQuestionnaireAsync(w.Clerk, w.P1, "送り直しの後");
    }

    [Fact]
    [Trait("Req", "REQ-102")]
    public async Task QI09_6_2a_first_images_sent_at_the_same_time_make_one_questionnaire_with_one_image()
    {
        var w = await WorldAsync();
        async Task<long> CountAsync(string table) => await CountAdminAsync($"SELECT count(*) FROM reception.{table} WHERE tenant_id = @t", ("t", w.Tenant.Id));

        // (1) 別の requestId で同じ受付へ：片方だけが通る
        var both = await Task.WhenAll(FirstAsync(w.Clerk, w.P1), FirstAsync(w.Nurse, w.P1));
        var (q, _) = await PairOf(Assert.Single(both, r => r.StatusCode == HttpStatusCode.Created), HttpStatusCode.Created);
        var loser = Assert.Single(both, r => r.StatusCode != HttpStatusCode.Created);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "encounter-has-questionnaire");
        Assert.Equal(q, (string)(await JsonOf(loser))!["questionnaireId"]!);
        Assert.Equal((1L, 1L), (await CountAsync("questionnaire"), await CountAsync("questionnaire_image")));

        // (2) 同じ送信が2つ（二度押し・送り直しの重なり）：同じ1組を返す
        var request = Guid.NewGuid();
        both = await Task.WhenAll(FirstAsync(w.Clerk, w.P2, requestId: request), FirstAsync(w.Clerk, w.P2, requestId: request));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], both.Select(r => r.StatusCode).Order());
        Assert.Equal(await PairOf(both[0], both[0].StatusCode), await PairOf(both[1], both[1].StatusCode));
        Assert.Equal((2L, 2L), (await CountAsync("questionnaire"), await CountAsync("questionnaire_image")));

        // (3) 同じ requestId で、別々の受付へ：500 にせず、片方は 409 request-id-reused
        var n = await UnlinkOkAsync(w.Clerk, q, w.P1, 2);
        Assert.Equal(3, n);
        request = Guid.NewGuid();
        both = await Task.WhenAll(FirstAsync(w.Clerk, w.P1, requestId: request), FirstAsync(w.Clerk, w.P3, requestId: request));
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.Created);
        await AssertProblemAsync(Assert.Single(both, r => r.StatusCode != HttpStatusCode.Created), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal((3L, 3L), (await CountAsync("questionnaire"), await CountAsync("questionnaire_image")));
    }

    [Fact]
    [Trait("Req", "REQ-102-1")]
    [Trait("Hazard", "HZ-610")]
    public async Task QI04_6_2a_when_the_image_cannot_be_stored_the_questionnaire_is_rolled_back_too_and_the_same_request_can_be_sent_again()
    {
        var w = await WorldAsync();
        var before = await FingerprintAsync(w.Tenant);
        var request = Guid.NewGuid();
        // 問診・結び付け・画像の行を足した後の、最後の行（画像の中身）だけを DB に断らせる
        await ScalarAdminAsync("REVOKE INSERT ON reception.questionnaire_image_content FROM zero_app");
        var failed = await FirstAsync(w.Clerk, w.P1, requestId: request);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(before, await FingerprintAsync(w.Tenant));
        Assert.Equal(0L, await AuditAsync(w.Tenant, "questionnaire.created") + await AuditAsync(w.Tenant, "questionnaire.image_attached"));
        await AssertNoQuestionnaireAsync(w.Clerk, w.P1, "途中で止まった後");

        await ScalarAdminAsync("GRANT INSERT ON reception.questionnaire_image_content TO zero_app");
        await PairOf(await FirstAsync(w.Clerk, w.P1, requestId: request), HttpStatusCode.Created);
    }

    /// <summary>主な防御（中身のない問診を残さない・別の患者の受付に付けない）が、操作の順番を乱数で入れ替えても成り立つ（design-and-verification.md 3.5）。</summary>
    [Theory]
    [InlineData(546)]
    [InlineData(5465)]
    [InlineData(54650)]
    [Trait("Req", "REQ-102-1")]
    [Trait("Req", "REQ-204-4")]
    public async Task QI21_6_2a_random_sequences_of_first_images_refusals_resends_and_unlinks_never_leave_an_empty_questionnaire_or_move_content_to_another_patient(int seed)
    {
        var w = await WorldAsync();
        Person546[] people = [w.P1, w.P2, w.P3];
        var linked = new Dictionary<Person546, (string Questionnaire, List<string> Images)>();
        var sent = new List<(Person546 To, Guid Request, byte[] Bytes, (string, string) Pair)>();
        var random = new Random(seed);
        var trail = new List<string>();
        var (created, resentAfterUnlink) = (0, 0);

        for (var step = 0; step < 40; step++)
        {
            string Fail(string what) => $"種 {seed}、操作の列 [{string.Join(", ", trail)}]：{what}";
            var at = random.Next(people.Length);
            var p = people[at];
            var bytes = Issue546ImageSamples.Jpeg(new() { Width = 8 + step });
            switch (random.Next(6))
            {
                case 0 or 1:
                    trail.Add($"最初の添付 P{at + 1}");
                    var request = Guid.NewGuid();
                    var r = await FirstAsync(w.Clerk, p, bytes, request);
                    if (linked.ContainsKey(p))
                    {
                        Assert.True(r.StatusCode == HttpStatusCode.Conflict, Fail($"問診のある受付への最初の添付が {(int)r.StatusCode}"));
                        break;
                    }

                    var pair = await PairOf(r, HttpStatusCode.Created);
                    linked[p] = (pair.Questionnaire, [pair.Image]);
                    sent.Add((p, request, bytes, pair));
                    created++;
                    break;
                case 2:
                    trail.Add($"断られる画像 P{at + 1}");
                    Assert.True((await FirstAsync(w.Clerk, p, Issue546ImageSamples.Pdf())).StatusCode == HttpStatusCode.UnsupportedMediaType, Fail("PDF が断られない"));
                    break;
                case 3:
                    trail.Add($"患者の食い違い P{at + 1}");
                    var wrong = await FirstAsync(w.Clerk, p.EncounterId, people[(at + 1) % people.Length].PatientId, Raw(bytes, "image/jpeg"));
                    Assert.True(wrong.StatusCode == HttpStatusCode.Conflict, Fail($"患者の食い違いが {(int)wrong.StatusCode}"));
                    break;
                case 4 when sent.Count > 0:
                    var again = sent[random.Next(sent.Count)];
                    trail.Add($"送り直し P{Array.IndexOf(people, again.To) + 1}");
                    if (!linked.TryGetValue(again.To, out var now) || now.Questionnaire != again.Pair.Item1) resentAfterUnlink++;
                    var resent = await FirstAsync(w.Clerk, again.To, again.Bytes, again.Request);
                    Assert.True(resent.StatusCode == HttpStatusCode.OK, Fail($"送り直しが {(int)resent.StatusCode}"));
                    Assert.Equal(again.Pair, await PairOf(resent, HttpStatusCode.OK));
                    break;
                case 5 when linked.TryGetValue(p, out var live):
                    trail.Add($"取消 P{at + 1}");
                    await UnlinkOkAsync(w.Clerk, live.Questionnaire, p, await ChangeNumberAsync(live.Questionnaire));
                    linked.Remove(p);
                    break;
                default:
                    trail.Add("何もしない");
                    break;
            }

            foreach (var person in people)
            {
                var (read, _) = await ReadOkAsync(w.Physician, person);
                var q = read["questionnaire"];
                if (!linked.TryGetValue(person, out var expected))
                {
                    Assert.True(q is null, Fail("問診のない受付に問診が出た"));
                    continue;
                }

                Assert.True((string?)q?["questionnaireId"] == expected.Questionnaire, Fail("受付の問診が、添付したものと違う"));
                Assert.True(q!["images"]!.AsArray().Select(i => (string)i!["imageId"]!).SequenceEqual(expected.Images), Fail("受付の問診の画像が、添付したものと違う"));
            }

            Assert.True(created == await CountAdminAsync("SELECT count(*) FROM reception.questionnaire WHERE tenant_id = @t", ("t", w.Tenant.Id)), Fail("通った添付の数と、問診の数が違う"));
            Assert.True(0 == await CountAdminAsync(
                "SELECT count(*) FROM reception.questionnaire q WHERE q.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_image i WHERE i.tenant_id = q.tenant_id AND i.questionnaire_id = q.id)", ("t", w.Tenant.Id)),
                Fail("画像のない問診が残った"));
        }

        // 空振りでないこと
        Assert.True(created > 1 && resentAfterUnlink > 0, $"種 {seed}：作成 {created}、取消の後の送り直し {resentAfterUnlink}。{string.Join(", ", trail)}");
    }
}
