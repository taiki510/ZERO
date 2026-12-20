using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診（#546）の受入試験のうち、状態の移り変わりと失敗したときの扱い：QI-08・QI-09・QI-10・QI-11・QI-12・QI-13・QI-16・QI-17・QI-23・QI-24。
/// 実装前の受入テスト（qa が実装より先に書いた）。設計メモ docs/specs/questionnaire-intake.md 5.7・6.2〜6.9・7.2・7.4・9節。
/// </summary>
public sealed class Issue546QuestionnaireStateTests : Issue546QuestionnaireTestBase
{
    private static async Task<string> StateOfAsync(Browser b, Person546 p) =>
        (string)(await ReadOkAsync(b, p)).Json["questionnaire"]!["confirmation"]!["state"]!;

    // ---- QI-08：確かめ ----

    [Fact]
    [Trait("Req", "REQ-102-4")]
    public async Task QI08_a_nurse_confirmation_records_staff_time_and_nurse_and_any_later_entry_attach_or_removal_makes_it_changed_after_confirmation()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        await AssertProblemAsync(await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, 1), HttpStatusCode.Conflict, "questionnaire-empty");
        Assert.Equal(0L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_confirmation WHERE questionnaire_id = @q", ("q", Guid.Parse(q))));

        var (image, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, n, null, Answer(w.Item["chief_complaint"], text: "架空の咳"));
        Assert.Equal("unconfirmed", await StateOfAsync(w.Physician, w.P1));

        // 古い番号で確かめると 409 で行が残らない
        await AssertProblemAsync(await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n - 1), HttpStatusCode.Conflict, "questionnaire-changed");
        Assert.Equal(0L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_confirmation WHERE questionnaire_id = @q", ("q", Guid.Parse(q))));

        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);
        Assert.Equal(n, await ChangeNumberAsync(q)); // 確かめは番号を進めない
        var (read, _) = await ReadOkAsync(w.Physician, w.P1);
        var c = read["questionnaire"]!["confirmation"]!;
        Assert.Equal("confirmed", (string)c["state"]!);
        Assert.Equal("nurse", (string)c["confirmedProfession"]!);
        Assert.Equal(n, (int)c["confirmedThroughChangeNumber"]!);
        Assert.NotNull(c["confirmedAt"]);
        Assert.Contains(w.NurseStaff.StaffId.ToString(), c["confirmedBy"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await AuditAsync(w.Tenant, "questionnaire.confirmed", w.P1.PatientId));

        // 確かめた後の直しに理由がなければ 400 correction-reason-required で何も書かない（6.4 の5・16節の9の1。PR #933 の臨床安全 M1）
        var unchanged = await FingerprintAsync(w.Tenant);
        await AssertProblemAsync(await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["chief_complaint"], text: "架空の咳と熱")]),
            HttpStatusCode.BadRequest, "correction-reason-required");
        Assert.Equal(unchanged, await FingerprintAsync(w.Tenant));
        Assert.Equal(n, await ChangeNumberAsync(q));
        Assert.Equal("confirmed", await StateOfAsync(w.Physician, w.P1));

        // 入力の直し（理由つき） → changed-after-confirmation、確かめ直し → confirmed、画像の追加 → changed、確かめ直し、取り除き → changed
        (_, n) = await CorrectOkAsync(w.Clerk, q, w.P1, n, null, Answer(w.Item["chief_complaint"], text: "架空の咳と熱"));
        Assert.Equal(CorrectionReason, (string)(await ScalarAdminAsync(
            "SELECT correction_reason FROM reception.questionnaire_entry_version WHERE questionnaire_id = @q AND change_number = @n", ("q", Guid.Parse(q)), ("n", n)))!);
        Assert.Equal("changed-after-confirmation", await StateOfAsync(w.Physician, w.P1));
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);
        (_, n) = await AttachOkAsync(w.Clerk, q, w.P1, n, Issue546ImageSamples.Png());
        Assert.Equal("changed-after-confirmation", await StateOfAsync(w.Physician, w.P1));
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);
        Assert.Equal("confirmed", await StateOfAsync(w.Physician, w.P1));
        await RemoveOkAsync(w.Clerk, q, image, w.P1, n, "duplicate");
        Assert.Equal("changed-after-confirmation", await StateOfAsync(w.Physician, w.P1));
        Assert.Equal(3L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_confirmation WHERE questionnaire_id = @q", ("q", Guid.Parse(q)))); // 前の確かめの行は残る
    }

    [Fact]
    [Trait("Req", "REQ-102-4")]
    public async Task QI08_the_confirming_profession_is_clerk_or_physician_when_the_staff_is_not_a_nurse()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Physician, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);
        var professions = new List<string>();
        foreach (var by in new[] { w.S.ClerkStaffId, w.S.PhysicianStaff.StaffId })
            professions.Add((string)(await ScalarAdminAsync("SELECT confirmed_profession FROM reception.questionnaire_confirmation WHERE questionnaire_id = @q AND confirmed_by = @b", ("q", Guid.Parse(q)), ("b", by)))!);
        Assert.Equal(["clerk", "physician"], professions);
    }

    [Fact]
    [Trait("Req", "REQ-102-4")]
    [Trait("Req", "REQ-102-6")]
    public async Task QI08_a_correction_reason_is_required_only_while_the_current_link_has_a_confirmation_and_not_after_relinking()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);

        // 確かめの前の直しは理由なしで通る（書き写しの途中の直し。6.4 の5）
        var (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, 1, null, Answer(w.Item["allergies"], presence: "yes", text: "架空の薬D"));
        (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, n, null, Answer(w.Item["allergies"], presence: "yes", text: "架空の薬E"));
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);

        // 確かめた後：理由なし・空白だけ・長すぎる理由は 400 で、版も変更も増えない
        var unchanged = await FingerprintAsync(w.Tenant);
        foreach (var reason in new string?[] { null, "　 ", new string('あ', 201) })
        {
            await AssertProblemAsync(await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["allergies"], presence: "no")], correctionReason: reason),
                HttpStatusCode.BadRequest, "correction-reason-required");
        }

        Assert.Equal(unchanged, await FingerprintAsync(w.Tenant));
        Assert.Equal("confirmed", await StateOfAsync(w.Physician, w.P1));

        // 理由つきなら通り、理由が版に残り、履歴にも出る
        (_, n) = await CorrectOkAsync(w.Clerk, q, w.P1, n, null, Answer(w.Item["allergies"], presence: "no"));
        var history = (await JsonOf(await HistoryAsync(w.Physician, q, w.P1.PatientId, w.P1.EncounterId)))!;
        Assert.Equal(CorrectionReason, (string?)history["entries"]!.AsArray()[^1]!["correctionReason"]);
        Assert.Null(history["entries"]!.AsArray()[0]!["correctionReason"]);

        // 取り消して P2 の受付に結び付け直すと、今の結び付けに確かめがないので、理由なしで通る（確かめは unconfirmed から始まる。6.7 の3）
        n = await UnlinkOkAsync(w.Clerk, q, w.P1, n);
        n = await RelinkOkAsync(w.Clerk, w.P2, q, n);
        Assert.Equal("unconfirmed", await StateOfAsync(w.Physician, w.P2));
        (_, n) = await EntryOkAsync(w.Clerk, q, w.P2, n, null, Answer(w.Item["allergies"], presence: "unknown"));
        Assert.Null(await ScalarAdminAsync(
            "SELECT correction_reason FROM reception.questionnaire_entry_version WHERE questionnaire_id = @q AND change_number = @n", ("q", Guid.Parse(q)), ("n", n)));

        // 結び付け直した先で確かめると、また理由が要る
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P2.PatientId, w.P2.EncounterId, n)).StatusCode);
        await AssertProblemAsync(await EntryAsync(w.Clerk, q, w.P2.PatientId, w.P2.EncounterId, n, null, [Answer(w.Item["allergies"], presence: "no")]),
            HttpStatusCode.BadRequest, "correction-reason-required");
        Assert.Equal(n, await ChangeNumberAsync(q));
    }

    // ---- QI-09：1つの受付に問診は1つ・受付の取消 ----

    [Fact]
    [Trait("Req", "REQ-102-1")]
    public async Task QI09_a_second_questionnaire_on_one_encounter_is_409_and_two_concurrent_creations_end_with_one()
    {
        var w = await WorldAsync();
        var results = await Task.WhenAll(CreateQAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId), CreateQAsync(w.Nurse, w.P1.EncounterId, w.P1.PatientId));
        var winner = Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        var loser = Assert.Single(results, r => r.StatusCode != HttpStatusCode.Created);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "encounter-has-questionnaire");
        var q = (string)(await JsonOf(winner))!["questionnaireId"]!;
        Assert.Equal(q, (string)(await JsonOf(loser))!["questionnaireId"]!);
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire WHERE tenant_id = @t", ("t", w.Tenant.Id)));

        // 結び付け直しでも2つ目は 409
        var q2 = await CreateQOkAsync(w.Clerk, w.P2);
        var n2 = await UnlinkOkAsync(w.Clerk, q2, w.P2, 1);
        await AssertProblemAsync(await RelinkAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, q2, n2), HttpStatusCode.Conflict, "encounter-has-questionnaire");
        Assert.Equal(n2, await ChangeNumberAsync(q2));
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI09_an_encounter_with_a_live_questionnaire_cannot_be_cancelled_until_the_questionnaire_is_unlinked_and_a_cancelled_one_takes_no_new_questionnaire()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var r = await CancelAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, "架空の取消");
        await AssertProblemAsync(r, HttpStatusCode.Conflict, "encounter-has-records");
        Assert.Contains("questionnaire", (await JsonOf(r))!["remainingRecordKinds"]!.AsArray().Select(k => (string)k!), StringComparer.Ordinal);
        var n = await UnlinkOkAsync(w.Clerk, q, w.P1, 1);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, "架空の取消")).StatusCode);

        // 取り消した受付に、作る・結び付ける のは 409 encounter-cancelled
        await AssertProblemAsync(await CreateQAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId), HttpStatusCode.Conflict, "encounter-cancelled");
        await AssertProblemAsync(await RelinkAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, q, n), HttpStatusCode.Conflict, "encounter-cancelled");
    }

    // ---- QI-10：冪等 ----

    [Fact]
    [Trait("Req", "REQ-102")]
    public async Task QI10_resending_create_attach_entry_confirm_and_removal_with_the_same_requestId_returns_200_with_one_row_and_a_changed_body_is_409()
    {
        var w = await WorldAsync();
        var createId = Guid.NewGuid();
        var first = await CreateQAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, createId);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var q = (string)(await JsonOf(first))!["questionnaireId"]!;
        var again = await CreateQAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, createId);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(q, (string)(await JsonOf(again))!["questionnaireId"]!);
        await AssertProblemAsync(await CreateQAsync(w.Clerk, w.P2.EncounterId, w.P2.PatientId, createId), HttpStatusCode.Conflict, "request-id-reused");

        var attachId = Guid.NewGuid();
        var jpeg = Issue546ImageSamples.Jpeg();
        Assert.Equal(HttpStatusCode.Created, (await AttachAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, 1, jpeg, requestId: attachId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AttachAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, 1, jpeg, requestId: attachId)).StatusCode);
        await AssertProblemAsync(await AttachAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, 1, Issue546ImageSamples.Png(), requestId: attachId, contentType: "image/png"), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await AttachAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, 1, jpeg, kind: "brought_document", requestId: attachId), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_image WHERE questionnaire_id = @q", ("q", Guid.Parse(q))));
        var n = await ChangeNumberAsync(q);
        Assert.Equal(2, n);

        var entryId = Guid.NewGuid();
        JsonObject[] answers = [Answer(w.Item["chief_complaint"], text: "架空の頭痛")];
        Assert.Equal(HttpStatusCode.Created, (await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, answers, entryId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["chief_complaint"], text: "架空の頭痛")], entryId)).StatusCode);
        await AssertProblemAsync(await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["chief_complaint"], text: "架空の腹痛")], entryId), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_entry_version WHERE questionnaire_id = @q", ("q", Guid.Parse(q))));
        n = await ChangeNumberAsync(q);

        var confirmId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n, confirmId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n, confirmId)).StatusCode);
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_confirmation WHERE questionnaire_id = @q", ("q", Guid.Parse(q))));

        var image = (string)(await ScalarAdminAsync("SELECT id::text FROM reception.questionnaire_image WHERE questionnaire_id = @q", ("q", Guid.Parse(q))))!;
        var removeId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created, (await RemoveAsync(w.Clerk, q, image, w.P1.PatientId, w.P1.EncounterId, n, "unreadable", requestId: removeId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RemoveAsync(w.Clerk, q, image, w.P1.PatientId, w.P1.EncounterId, n, "unreadable", requestId: removeId)).StatusCode);
        // 同じ requestId で中身を変えた取り除きの送り直し（理由の種類を unreadable から wrong_patient に選び直す、理由の文を足す、番号を変える）は
        // 409 request-id-reused で何も書かない。取り除きの行は unreadable のまま1つ（6.6。PR #933 の臨床安全 M2。前の理由のまま成功に見せない）
        await AssertProblemAsync(await RemoveAsync(w.Clerk, q, image, w.P1.PatientId, w.P1.EncounterId, n, "wrong_patient", disposition: "awaiting_transfer", requestId: removeId),
            HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await RemoveAsync(w.Clerk, q, image, w.P1.PatientId, w.P1.EncounterId, n, "other", reason: "架空の選び直した理由", requestId: removeId),
            HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await RemoveAsync(w.Clerk, q, image, w.P1.PatientId, w.P1.EncounterId, n + 1, "unreadable", requestId: removeId),
            HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal("unreadable", (string)(await ScalarAdminAsync("SELECT reason_kind FROM reception.questionnaire_image_removal WHERE image_id = @i", ("i", Guid.Parse(image))))!);
        Assert.Equal(0L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_image_removal WHERE image_id = @i AND disposition IS NOT NULL", ("i", Guid.Parse(image))));
        Assert.Equal(n + 1, await ChangeNumberAsync(q));
        await AssertProblemAsync(await RemoveAsync(w.Clerk, q, image, w.P1.PatientId, w.P1.EncounterId, n + 1, "duplicate"), HttpStatusCode.Conflict, "questionnaire-image-removed");
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_image_removal WHERE questionnaire_id = @q", ("q", Guid.Parse(q))));
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI10_resending_an_unlink_returns_200_with_the_same_change_number_even_after_relinking_elsewhere_and_without_any_content()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, 1, "架空の申告", Answer(w.Item["allergies"], presence: "yes"));
        var unlinkId = Guid.NewGuid();
        var first = await UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, requestId: unlinkId);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var unlinkedAt = (int)(await JsonOf(first))!["changeNumber"]!;
        var audits = await AuditAsync(w.Tenant, "questionnaire.unlinked");

        var again = await UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, requestId: unlinkId);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(unlinkedAt, (int)(await JsonOf(again))!["changeNumber"]!);
        Assert.Equal(unlinkedAt, await ChangeNumberAsync(q));

        // P2 に結び付け直した後でも、P1 のままの送り直しは 200 で番号だけ
        await RelinkOkAsync(w.Clerk, w.P2, q, unlinkedAt);
        var later = await UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, requestId: unlinkId);
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        var laterRaw = await later.Content.ReadAsStringAsync(Ct);
        Assert.Equal(unlinkedAt, (int)JsonNode.Parse(laterRaw)!["changeNumber"]!);
        foreach (var id in new[] { w.P2.PatientId, w.P2.EncounterId }) AssertNoId(laterRaw, id, "結び付け直した先");
        Assert.DoesNotContain("架空の申告", laterRaw, StringComparison.Ordinal);
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_unlink WHERE questionnaire_id = @q", ("q", Guid.Parse(q))));
        Assert.Equal(audits, await AuditAsync(w.Tenant, "questionnaire.unlinked"));

        // どれかを変えた送り直しは 409 request-id-reused
        foreach (var r in new[]
                 {
                     await UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, reason: "別の理由", requestId: unlinkId),
                     await UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, disposition: "set_aside", requestId: unlinkId),
                     await UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n + 1, requestId: unlinkId),
                     await UnlinkAsync(w.Clerk, q, w.P2.PatientId, w.P2.EncounterId, n, requestId: unlinkId),
                 })
            await AssertProblemAsync(r, HttpStatusCode.Conflict, "request-id-reused");

        // 取消の後に、添付・入力の送り直しは 409 questionnaire-unlinked（P1 のまま）
        await AssertProblemAsync(await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, "架空の申告", []), HttpStatusCode.Conflict, "questionnaire-unlinked");
        await AssertProblemAsync(await AttachAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, Issue546ImageSamples.Jpeg()), HttpStatusCode.Conflict, "questionnaire-unlinked");
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI10_two_identical_unlinks_at_once_leave_one_unlink_row_and_answer_201_and_200()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var id = Guid.NewGuid();
        var results = await Task.WhenAll(
            UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, 1, requestId: id),
            UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, 1, requestId: id));
        // Order() は列挙の値の順（OK=200 が Created=201 より前）に並べるので、期待も同じ順に書く
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], results.Select(r => r.StatusCode).Order().ToArray());
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_unlink WHERE questionnaire_id = @q", ("q", Guid.Parse(q))));
    }

    // ---- QI-11：同時の変更 ----

    [Fact]
    [Trait("Req", "REQ-102-4")]
    public async Task QI11_two_entries_with_the_same_expected_change_number_end_with_one_and_the_other_is_409_questionnaire_changed()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var results = await Task.WhenAll(
            EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, 1, "架空の一", []),
            EntryAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, 1, "架空の二", []));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        var loser = Assert.Single(results, r => r.StatusCode != HttpStatusCode.Created);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "questionnaire-changed");
        Assert.Equal(2, (int)(await JsonOf(loser))!["changeNumber"]!);
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_entry_version WHERE questionnaire_id = @q", ("q", Guid.Parse(q))));
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI11_an_unlink_and_an_entry_sent_together_never_leave_an_entry_written_after_the_unlink()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var results = await Task.WhenAll(
            UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, 1),
            EntryAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, 1, "架空の申告", []));
        var unlink = results[0];
        var entry = results[1];
        if (unlink.StatusCode == HttpStatusCode.Created)
        {
            // 取消が先なら入力は 409 unlinked。入力が先なら取消は 409 changed（番号がずれる）
            Assert.Equal(HttpStatusCode.Conflict, entry.StatusCode);
            Assert.Equal(Urn("questionnaire-unlinked"), await TypeOfAsync(entry));
        }
        else
        {
            Assert.Equal(HttpStatusCode.Created, entry.StatusCode);
            await AssertProblemAsync(unlink, HttpStatusCode.Conflict, "questionnaire-changed");
        }

        Assert.Equal(0L, await CountAdminAsync("""
            SELECT count(*) FROM reception.questionnaire_entry_version v JOIN reception.questionnaire_unlink u ON u.questionnaire_id = v.questionnaire_id
            WHERE v.questionnaire_id = @q AND v.change_number > u.change_number
            """, ("q", Guid.Parse(q))));
    }

    // ---- QI-12：申告と記録の分離 ----

    [Fact]
    [Trait("Req", "REQ-102-3")]
    [Trait("Req", "REQ-102-5")]
    public async Task QI12_entering_and_confirming_allergies_yes_and_medications_yes_does_not_change_the_patients_allergy_or_medication_records()
    {
        var w = await WorldAsync();
        const string ledgers = """
            SELECT (SELECT count(*) FROM patients.allergy_entry_version WHERE tenant_id = @t) * 1000000 + (SELECT count(*) FROM patients.outside_medication_entry_version WHERE tenant_id = @t)
            """;
        var before = await CountAdminAsync(ledgers, ("t", w.Tenant.Id));
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, 1, null,
            Answer(w.Item["allergies"], presence: "yes", text: "架空の薬B"), Answer(w.Item["current_medications"], presence: "yes", text: "架空の薬C"));
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);
        (_, n) = await CorrectOkAsync(w.Clerk, q, w.P1, n, null, Answer(w.Item["allergies"], presence: "no"));
        Assert.Equal(before, await CountAdminAsync(ledgers, ("t", w.Tenant.Id)));
        var (read, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal("patient-reported", (string)read["questionnaire"]!["provenance"]!);
    }

    [Fact]
    [Trait("Req", "REQ-102-5")]
    public void QI12_the_reception_questionnaire_code_does_not_reference_the_patients_write_entrances()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "CLAUDE.md"))) root = root.Parent;
        Assert.NotNull(root);
        var files = Directory.EnumerateFiles(Path.Combine(root.FullName, "src", "Modules", "Zero.Modules.Reception"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => Path.GetFileName(f).Contains("Questionnaire", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(files); // 問診の手順のファイル（名前に Questionnaire を含む）がまだない
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            // Patients の公開の書き込みの口（アレルギー・服薬の台帳の記録）。読みの口の名前に Write・Record・Save・Allergy・Medication が出ないことで見る（推測：公開の口の名前の付け方）
            foreach (var forbidden in new[] { "IPatientAllergy", "IPatientMedication", "AllergyWriter", "MedicationWriter", "RecordAllergy", "RecordMedication", "IPatientsWrite", "IPatientBackgroundWrite" })
                Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
        }
    }

    // ---- QI-13：入力の版 ----

    [Fact]
    [Trait("Req", "REQ-102-2")]
    public async Task QI13_entries_are_kept_as_versions_item_names_are_copied_inactive_items_are_refused_for_new_but_carried_over_and_bad_input_is_400()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (v1, n) = await EntryOkAsync(w.Clerk, q, w.P1, 1, "架空の自由記述一", Answer(w.Item["onset"], text: "架空の三日前"));
        var (v2, n2) = await EntryOkAsync(w.Nurse, q, w.P1, n, "架空の自由記述二", Answer(w.Item["onset"], text: "架空の四日前"), Answer(w.Item["allergies"], presence: "unknown"));
        Assert.Equal((1, 2), (v1, v2));
        n = n2;
        Assert.Equal("架空の三日前", (string)(await ScalarAdminAsync("""
            SELECT a.text FROM reception.questionnaire_answer a JOIN reception.questionnaire_entry_version v ON v.id = a.entry_version_id
            WHERE v.questionnaire_id = @q AND v.version_number = 1
            """, ("q", Guid.Parse(q))))!);

        // 項目の名前を変えても、過去の版の itemName は変わらない
        var put = await w.Admin.SendAsync(HttpMethod.Put, $"/api/admin/questionnaire-items/{w.Item["onset"]}", new JsonObject { ["name"] = "架空の発症時期", ["displayOrder"] = 2, ["active"] = true, ["expectedRevision"] = 1 });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var (read, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal("症状が始まった時期", (string)read["questionnaire"]!["entry"]!["answers"]!.AsArray().Single(a => (string)a!["itemId"]! == w.Item["onset"])!["itemName"]!);

        // 答えの形を変えようとすると 400
        await AssertProblemAsync(await w.Admin.SendAsync(HttpMethod.Put, $"/api/admin/questionnaire-items/{w.Item["onset"]}", new JsonObject { ["name"] = "x", ["displayOrder"] = 2, ["active"] = true, ["expectedRevision"] = 2, ["kind"] = "presence" }), HttpStatusCode.BadRequest, "questionnaire-item-immutable-field");

        // allergies を使わなくする：今の版にあるので持ち越せる。新しい問診では 400
        Assert.Equal(HttpStatusCode.OK, (await w.Admin.SendAsync(HttpMethod.Put, $"/api/admin/questionnaire-items/{w.Item["allergies"]}", new JsonObject { ["name"] = "アレルギー", ["displayOrder"] = 4, ["active"] = false, ["expectedRevision"] = 1 })).StatusCode);
        (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, n, null, Answer(w.Item["allergies"], presence: "yes"));
        var q2 = await CreateQOkAsync(w.Clerk, w.P2);
        await AssertProblemAsync(await EntryAsync(w.Clerk, q2, w.P2.PatientId, w.P2.EncounterId, 1, null, [Answer(w.Item["allergies"], presence: "yes")]), HttpStatusCode.BadRequest, "questionnaire-answer-invalid");

        // 形の違い・同じ項目2回・長さ・制御文字・空の入力は 400 で、何も書かない
        var before = await FingerprintAsync(w.Tenant);
        await AssertProblemAsync(await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["chief_complaint"], presence: "yes")]), HttpStatusCode.BadRequest, "questionnaire-answer-invalid");
        await AssertProblemAsync(await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["current_medications"], text: "架空")]), HttpStatusCode.BadRequest, "questionnaire-answer-invalid");
        await AssertProblemAsync(await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["onset"], text: "一"), Answer(w.Item["onset"], text: "二")]), HttpStatusCode.BadRequest, "questionnaire-answer-invalid");
        await AssertProblemAsync(await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, []), HttpStatusCode.BadRequest, "questionnaire-entry-empty");
        foreach (var bad in new[]
                 {
                     await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["onset"], text: new string('架', 1001))]),
                     await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["onset"], text: "架空\u0007")]),
                     await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, new string('架', 4001), []),
                     await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, "架空\u001b", []),
                 })
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal(before, await FingerprintAsync(w.Tenant));
        // 改行は自由記述に入れられる
        Assert.Equal(HttpStatusCode.Created, (await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, "架空の一行目\n架空の二行目", [])).StatusCode);
    }

    // ---- QI-16：権限 ----

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task QI16_a_dietitian_reads_but_every_write_is_403_and_recorded_and_an_admin_cannot_read_questionnaires()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (image, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        var (misfiled, n2) = await AttachOkAsync(w.Clerk, q, w.P1, n, Issue546ImageSamples.Png());
        n = await RemoveOkAsync(w.Clerk, q, misfiled, w.P1, n2, "wrong_patient");
        var before = await FingerprintAsync(w.Tenant);
        var denials = await DenialsAsync(w.Tenant);

        var writes = new[]
        {
            await CreateQAsync(w.Dietitian, w.P2.EncounterId, w.P2.PatientId),
            await AttachAsync(w.Dietitian, q, w.P1.PatientId, w.P1.EncounterId, n, Issue546ImageSamples.Jpeg()),
            await EntryAsync(w.Dietitian, q, w.P1.PatientId, w.P1.EncounterId, n, "架空", []),
            await ConfirmAsync(w.Dietitian, q, w.P1.PatientId, w.P1.EncounterId, n),
            await RemoveAsync(w.Dietitian, q, image, w.P1.PatientId, w.P1.EncounterId, n, "unreadable"),
            await UnlinkAsync(w.Dietitian, q, w.P1.PatientId, w.P1.EncounterId, n),
            await RelinkAsync(w.Dietitian, w.P2.EncounterId, w.P2.PatientId, q, n),
            await TransferAsync(w.Dietitian, q, w.P1.PatientId, w.P1.EncounterId, n, misfiled),
            await MisfiledListAsync(w.Dietitian),
            await MisfiledContentAsync(w.Dietitian, misfiled),
            await UnlinkedListAsync(w.Dietitian),
        };
        foreach (var r in writes) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(before, await FingerprintAsync(w.Tenant));
        Assert.True(await DenialsAsync(w.Tenant) >= denials + writes.Length, "管理栄養士の書き込みの拒否が口ごとに記録されていない");

        // 管理栄養士は読める
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(w.Dietitian, w.P1.EncounterId, w.P1.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ContentAsync(w.Dietitian, q, image, w.P1.PatientId, w.P1.EncounterId)).StatusCode);

        // 管理者は問診を読めない（項目の管理はできる）
        foreach (var r in new[]
                 {
                     await ReadAsync(w.Admin, w.P1.EncounterId, w.P1.PatientId),
                     await ContentAsync(w.Admin, q, image, w.P1.PatientId, w.P1.EncounterId),
                     await HistoryAsync(w.Admin, q, w.P1.PatientId, w.P1.EncounterId),
                     await PatientListAsync(w.Admin, w.P1.PatientId),
                 })
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        // 医師・看護師・医事職員は書ける（看護師の入力、医師の確かめ）
        Assert.Equal(HttpStatusCode.Created, (await EntryAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n, "架空", [])).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Physician, q, w.P1.PatientId, w.P1.EncounterId, n + 1)).StatusCode);
    }

    // ---- QI-17：医療機関の分離 ----

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task QI17_another_clinics_encounter_questionnaire_image_and_item_are_404_with_the_same_body_as_a_missing_id()
    {
        var w = await WorldAsync();
        var other = await WorldAsync("kakuu-02", "架空第二クリニック");
        var qo = await CreateQOkAsync(other.Clerk, other.P1);
        var (imageO, no) = await AttachOkAsync(other.Clerk, qo, other.P1, 1);
        var before = await FingerprintAsync(other.Tenant);
        var missing = Guid.NewGuid().ToString();

        static async Task PairAsync(Func<string, Task<HttpResponseMessage>> call)
        {
            var a = await call("other");
            var b = await call("missing");
            Assert.Equal(HttpStatusCode.NotFound, a.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, b.StatusCode);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await a.Content.ReadAsStringAsync(Ct), await b.Content.ReadAsStringAsync(Ct)), "別の医療機関の 404 が存在しない ID と違う本文");
        }

        await PairAsync(k => CreateQAsync(w.Clerk, k == "other" ? other.P1.EncounterId : missing, w.P1.PatientId));
        await PairAsync(k => ReadAsync(w.Clerk, k == "other" ? other.P1.EncounterId : missing, w.P1.PatientId));
        await PairAsync(k => UnlinkedDetailAsync(w.Clerk, k == "other" ? qo : missing));
        await PairAsync(k => MisfiledContentAsync(w.Clerk, k == "other" ? imageO : missing));
        await PairAsync(k => w.Admin.SendAsync(HttpMethod.Put, $"/api/admin/questionnaire-items/{(k == "other" ? other.Item["onset"] : missing)}", new JsonObject { ["name"] = "x", ["displayOrder"] = 1, ["active"] = true, ["expectedRevision"] = 1 }));
        Assert.Equal(before, await FingerprintAsync(other.Tenant));
        Assert.Equal(no, await ChangeNumberAsync(qo));

        // 行単位のセキュリティ：医療機関 w を設定した実行用の接続から、別の医療機関の問診の行は1件も見えない（画像の中身の表を含む）
        foreach (var table in QuestionnaireTables)
            Assert.Null(await AppSqlStateAsync(w.Tenant.Id, $"DO $$ BEGIN IF (SELECT count(*) FROM reception.{table} WHERE tenant_id = '{other.Tenant.Id}') > 0 THEN RAISE EXCEPTION 'visible' USING ERRCODE = 'ZQ001'; END IF; END $$"));
        Assert.True(await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_image_content WHERE tenant_id = @t", ("t", other.Tenant.Id)) > 0);
    }

    // ---- QI-23：未入力を「なし」と読まない ----

    [Fact]
    [Trait("Req", "REQ-102-2")]
    public async Task QI23_unanswered_standard_items_are_listed_and_never_shown_as_no()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        var (read, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal(["allergies", "chief_complaint", "current_medications", "onset"], Unanswered(read));

        (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, n, null, Answer(w.Item["chief_complaint"], text: "架空の咳"));
        (read, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal(["allergies", "current_medications", "onset"], Unanswered(read));
        var answers = read["questionnaire"]!["entry"]!["answers"]!.AsArray();
        Assert.DoesNotContain(answers, a => (string?)a!["standardKind"] is "allergies" or "current_medications");
        Assert.DoesNotContain(answers, a => (string?)a!["presence"] == "no");

        (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, n, null, Answer(w.Item["chief_complaint"], text: "架空の咳"), Answer(w.Item["allergies"], presence: "no"));
        (read, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal(["current_medications", "onset"], Unanswered(read));

        // 服用中の薬の項目を使わなくしても、答えがなければ入る
        Assert.Equal(HttpStatusCode.OK, (await w.Admin.SendAsync(HttpMethod.Put, $"/api/admin/questionnaire-items/{w.Item["current_medications"]}", new JsonObject { ["name"] = "服用中の薬", ["displayOrder"] = 3, ["active"] = false, ["expectedRevision"] = 1 })).StatusCode);
        (read, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Contains("current_medications", Unanswered(read));
    }

    private static string[] Unanswered(JsonNode read) =>
        [.. read["questionnaire"]!["unansweredStandardKinds"]!.AsArray().Select(k => (string)k!).Order(StringComparer.Ordinal)];

    // ---- QI-24：診察の後の変更と自動の読み直し ----

    [Fact]
    [Trait("Req", "REQ-102-3")]
    public async Task QI24_change_timing_is_none_before_examination_started_after_start_and_finished_after_finalizing_and_confirmation_does_not_move_it()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        var (read, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal("none", (string)read["questionnaire"]!["changeTiming"]!);
        Assert.Equal("image_attached", (string)read["questionnaire"]!["lastChangeKind"]!);

        Assert.Equal(HttpStatusCode.OK, (await StartAsync(w.Physician, w.P1.EncounterId, w.P1.PatientId)).StatusCode);
        (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, n, "架空の追記");
        (read, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal("after-examination-started", (string)read["questionnaire"]!["changeTiming"]!);
        Assert.Equal("entry_saved", (string)read["questionnaire"]!["lastChangeKind"]!);
        var changedAt = (DateTimeOffset)(await ScalarAdminAsync("SELECT changed_at FROM reception.questionnaire_change WHERE questionnaire_id = @q AND change_number = @n", ("q", Guid.Parse(q)), ("n", n)))!;
        Assert.Equal(changedAt, read["questionnaire"]!["lastChangedAt"]!.GetValue<DateTimeOffset>());

        // 記録を確定して受付が診察終了 → 確かめは changeTiming を変えない → 添付で after-examination-finished
        var (recordId, revision) = await CreateDraftOkAsync(w.Physician, w.P1.EncounterId, w.P1.PatientId);
        revision = await SaveOkAsync(w.Physician, recordId, w.P1.PatientId, w.P1.EncounterId, revision, s: "架空の主観");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(w.Physician, recordId, w.P1.PatientId, w.P1.EncounterId, revision)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);
        (read, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal("after-examination-started", (string)read["questionnaire"]!["changeTiming"]!);
        await AttachOkAsync(w.Clerk, q, w.P1, n, Issue546ImageSamples.Png());
        (read, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal("after-examination-finished", (string)read["questionnaire"]!["changeTiming"]!);
    }

    [Fact]
    [Trait("Req", "REQ-102-3")]
    public async Task QI24_the_refresh_route_answers_only_with_the_open_token_of_the_same_session_staff_patient_and_encounter()
    {
        var w = await WorldAsync();
        var q1 = await CreateQOkAsync(w.Clerk, w.P1);
        await CreateQOkAsync(w.Clerk, w.P2);
        var (opened, openedRaw) = await ReadOkAsync(w.Physician, w.P1);
        var token = (string)opened["openToken"]!;
        var (openedP2, _) = await ReadOkAsync(w.Physician, w.P2);
        var tokenP2 = (string)openedP2["openToken"]!;
        var (byNurse, _) = await ReadOkAsync(w.Nurse, w.P1);
        var nurseToken = (string)byNurse["openToken"]!;
        static Task<HttpResponseMessage> Refresh(Browser b, Person546 p, string? t) => t is null
            ? b.GetAsync($"{Enc}/{p.EncounterId}/questionnaire/refresh?patientId={p.PatientId}")
            : b.SendWithHeaderAsync(HttpMethod.Get, $"{Enc}/{p.EncounterId}/questionnaire/refresh?patientId={p.PatientId}", null, "X-Zero-Open-Token", t);

        var viewed = await ViewedAsync(w.Tenant, w.P1.PatientId, "questionnaire_refresh");
        var ok = await Refresh(w.Physician, w.P1, token);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var okJson = (await JsonOf(ok))!;
        Assert.Null(okJson["openToken"]);
        Assert.Equal(q1, (string)okJson["questionnaire"]!["questionnaireId"]!);
        Assert.Equal(viewed + 1, await ViewedAsync(w.Tenant, w.P1.PatientId, "questionnaire_refresh"));
        _ = openedRaw;

        var denials = await DenialsAsync(w.Tenant);
        var otherSession = NewBrowser();
        Clock.Advance(TimeSpan.FromSeconds(31)); // 同じワンタイムコードを使い回さない（使い回しはログインで拒まれる。Issue245RecordsAcceptanceTests と同じ）。印の寿命よりずっと短い
        Assert.Equal(HttpStatusCode.OK, (await otherSession.LoginAsync(w.S.PhysicianStaff.User, Clock.GetUtcNow())).StatusCode);
        var tampered = token[..^2] + (token[^2] == 'A' ? "BB" : "AA");
        var refused = new[]
        {
            await Refresh(w.Physician, w.P1, null),
            await Refresh(otherSession, w.P1, token),
            await Refresh(w.Physician, w.P1, nurseToken),
            await Refresh(w.Physician, w.P1, tokenP2),
            await Refresh(w.Physician, w.P1, tampered),
        };
        foreach (var r in refused) await AssertProblemAsync(r, HttpStatusCode.Forbidden, "refresh-not-opened");
        Assert.Equal(viewed + 1, await ViewedAsync(w.Tenant, w.P1.PatientId, "questionnaire_refresh"));
        Assert.True(await DenialsAsync(w.Tenant) >= denials + refused.Length, "読み直しの拒否が記録されていない");
    }
}
