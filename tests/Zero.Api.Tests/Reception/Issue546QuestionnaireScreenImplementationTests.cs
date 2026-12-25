using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Modules.Reception.Questionnaires;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診の画面のPR（#546）で直した、API の側の実装者の確かめ：画面が頼る応答の項目（セッションの staffId、履歴の画像の changeNumber）と、
/// PR #933 のレビューの推奨（セキュリティ R1・R2、臨床安全 R1・R2、コード R3・R4）。
/// </summary>
[Trait("Issue", "546")]
public sealed class Issue546QuestionnaireScreenImplementationTests : Issue546QuestionnaireTestBase
{
    [Fact]
    [Trait("Req", "REQ-102")]
    public async Task The_session_carries_the_staff_id_that_the_questionnaire_uses_and_the_history_carries_the_change_number_of_each_image()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (first, n) = await AttachOkAsync(w.Nurse, q, w.P1, 1);
        (_, n) = await EntryOkAsync(w.Nurse, q, w.P1, n, null, Answer(w.Item["allergies"], "yes"));
        var (second, _) = await AttachOkAsync(w.Nurse, q, w.P1, n);

        var session = (await JsonOf(await w.Nurse.GetAsync("/api/auth/session")))!;
        var entry = (await ReadOkAsync(w.Nurse, w.P1)).Json["questionnaire"]!["entry"]!;
        Assert.Equal(w.NurseStaff.StaffId.ToString(), (string?)session["staffId"]);
        Assert.Equal((string?)session["staffId"], (string?)entry["enteredBy"]!["staffId"]);

        var images = (await JsonOf(await HistoryAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId)))!["images"]!.AsArray();
        Assert.Equal([(first, 2), (second, 4)], images.Select(i => ((string)i!["imageId"]!, (int)i["changeNumber"]!)));
    }

    /// <summary>最小の EXIF（次の IFD の位置を省いた形）で向きが6の、ちょうど size バイトの JPEG。作り直すと EXIF が4バイト長くなる。</summary>
    private static byte[] MinimalExifJpeg(int size)
    {
        var exif = Issue546ImageSamples.ExifPayload(6);
        byte[] minimal = [.. exif.AsSpan(0, 6), 0x4D, 0x4D, 0x00, 0x2A, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0];
        var jpeg = Issue546ImageSamples.Jpeg(new() { RawExifPayload = minimal });
        // 符号化された部分の後ろ（EOI の前）を 0 で埋めて、大きさを合わせる
        return [.. jpeg.AsSpan(0, jpeg.Length - 2), .. new byte[size - jpeg.Length], 0xFF, 0xD9];
    }

    [Fact]
    [Trait("Req", "NFR-036")]
    public async Task An_image_that_grows_over_5_MiB_when_rebuilt_is_413_and_nothing_is_written_while_one_that_stays_within_is_accepted()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        const int max = 5 * 1024 * 1024;
        var before = await FingerprintAsync(w.S.Tenant);
        await AssertProblemAsync(await AttachAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, 1, MinimalExifJpeg(max)), HttpStatusCode.RequestEntityTooLarge, "questionnaire-image-too-large");
        Assert.Equal(before, await FingerprintAsync(w.S.Tenant));
        var (image, _) = await AttachOkAsync(w.Clerk, q, w.P1, 1, MinimalExifJpeg(max - 4));
        Assert.Equal(max, (await StoredBytesAsync(image)).Length);
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task The_list_of_misfiled_images_leaves_a_view_record_for_each_image_it_shows()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (a, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        (var b, n) = await AttachOkAsync(w.Clerk, q, w.P1, n);
        n = await RemoveOkAsync(w.Clerk, q, a, w.P1, n, "wrong_patient");
        await RemoveOkAsync(w.Clerk, q, b, w.P1, n, "wrong_patient");
        Assert.Equal(0, await AuditAsync(w.S.Tenant, "questionnaire.misfiled_image_viewed"));
        Assert.Equal(HttpStatusCode.OK, (await MisfiledListAsync(w.Clerk)).StatusCode);
        Assert.Equal(2, await AuditAsync(w.S.Tenant, "questionnaire.misfiled_image_viewed"));
    }

    [Fact]
    [Trait("Req", "REQ-102")]
    [Trait("Hazard", "HZ-624")]
    public async Task An_answer_of_only_spaces_and_two_answers_of_the_same_standard_kind_are_refused_and_nothing_is_written()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, 1, null, Answer(w.Item["allergies"], "yes", "架空の薬A"));
        foreach (var blank in new[] { " ", "　", " \t" })
        {
            await AssertProblemAsync(await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["chief_complaint"], text: blank)]), HttpStatusCode.BadRequest, "questionnaire-answer-invalid");
        }

        // アレルギーの項目を使わなくして、新しい標準の項目に替えた後：持ち越した答えと新しい項目の答えは、一緒に入らない
        var off = await w.Admin.SendAsync(HttpMethod.Put, $"/api/admin/questionnaire-items/{w.Item["allergies"]}", new JsonObject { ["name"] = "アレルギー", ["displayOrder"] = 4, ["active"] = false, ["expectedRevision"] = 1 });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Admin.PostAsync("/api/admin/questionnaire-items/standard", new JsonObject())).StatusCode);
        var renewed = (string)(await JsonOf(await w.Clerk.GetAsync("/api/questionnaire-items")))!["items"]!.AsArray()
            .Single(i => (string?)i!["standardKind"] == "allergies" && (bool)i["active"]!)!["itemId"]!;
        Assert.NotEqual(w.Item["allergies"], renewed);
        await AssertProblemAsync(
            await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["allergies"], "yes", "架空の薬A"), Answer(renewed, "no")]), HttpStatusCode.BadRequest, "questionnaire-answer-invalid");
        Assert.Equal(n, await ChangeNumberAsync(q));
        await EntryOkAsync(w.Clerk, q, w.P1, n, null, Answer(renewed, "no"));
    }

    [Fact]
    [Trait("Req", "REQ-201")]
    [Trait("Hazard", "HZ-605")]
    public async Task Unlinking_from_the_encounter_it_was_already_unlinked_from_answers_unlinked_and_does_not_touch_the_new_encounter()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var n = await UnlinkOkAsync(w.Clerk, q, w.P1, 1);
        n = await RelinkOkAsync(w.Clerk, w.P2, q, n);
        await AssertProblemAsync(await UnlinkAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n), HttpStatusCode.Conflict, "questionnaire-unlinked");
        // 一度も結び付いていない患者・受付からは、取り違えとして拒む
        await AssertProblemAsync(await UnlinkAsync(w.Nurse, q, w.P3.PatientId, w.P3.EncounterId, n), HttpStatusCode.Conflict, "questionnaire-context-mismatch");
        Assert.Equal(q, (string?)(await ReadOkAsync(w.Clerk, w.P2)).Json["questionnaire"]!["questionnaireId"]);
        Assert.Equal(n, await ChangeNumberAsync(q));
    }

    /// <summary>
    /// 番号を読んだ後に確定した変更の行（同じ読みの途中で混ざりうる）は、その読みに出さない。DB の途中の状態は試験で安定して作れないので、行の選び方だけを確かめる。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-102")]
    [Trait("Hazard", "HZ-623")]
    public void Rows_committed_after_the_change_number_was_read_do_not_appear_in_the_same_read()
    {
        var by = Guid.NewGuid();
        var link = Guid.NewGuid();
        var at = DateTimeOffset.UnixEpoch;
        QuestionnaireViews.ImageRow Image(int change, int? removedAt) => new(
            Guid.NewGuid(), change, "questionnaire", "image/jpeg", 1, 1, 1, 1, by, at, false, removedAt is null ? null : "wrong_patient", removedAt is null ? null : "架空の理由",
            removedAt is null ? null : "awaiting_transfer", removedAt is null ? null : by, removedAt is null ? null : at, removedAt, removedAt is not null);

        var (changes, versions, images, confirmations) = QuestionnaireViews.AsOf(
            3,
            [new(3, "entry_saved", by, at, false), new(4, "entry_saved", by, at, false)],
            [new(Guid.NewGuid(), 1, 3, null, by, at, null), new(Guid.NewGuid(), 2, 4, null, by, at, null)],
            [Image(1, 2), Image(2, 5), Image(6, null)],
            [new(Guid.NewGuid(), link, 3, "nurse", by, at), new(Guid.NewGuid(), link, 4, "nurse", by, at)]);

        Assert.Equal([3], changes.Select(c => c.Number));
        Assert.Equal([1], versions.Select(v => v.Number));
        Assert.Equal([3], confirmations.Select(c => c.Through));
        Assert.Equal([1, 2], images.Select(i => i.ChangeNumber));
        Assert.Equal("wrong_patient", images[0].RemovalKind);
        Assert.Equal((null, null, null, null, null, null, false),
            (images[1].RemovalKind, images[1].RemovalReason, images[1].Disposition, images[1].RemovedBy, images[1].RemovedAt, images[1].RemovalChange, images[1].TransferredOut));
    }

    // ---- 6.2a 問診の作成と最初の画像の添付（1つの要求） ----

    private static Task<HttpResponseMessage> CreateWithImageAsync(Browser b, string encounterId, string patientId, byte[] bytes, Guid? requestId = null, string kind = "questionnaire", string contentType = "image/jpeg") =>
        b.SendAsync(HttpMethod.Post, $"{Enc}/{encounterId}/questionnaires/images?patientId={patientId}&kind={kind}&requestId={requestId ?? Guid.NewGuid()}", Raw(bytes, contentType));

    /// <summary>断られる画像：本物の PDF の頭、壊れた JPEG、横に長すぎる PNG、空、上限を超えるもの、宣言だけが違うもの。</summary>
    public static TheoryData<string, string, int, string> RefusedFirstImages => new()
    {
        { "pdf", "image/jpeg", 415, "questionnaire-image-format-unsupported" },
        { "text", "text/plain", 415, "questionnaire-image-format-unsupported" },
        { "truncated", "image/jpeg", 422, "questionnaire-image-unreadable" },
        { "wide", "image/png", 422, "questionnaire-image-dimensions-too-large" },
        { "empty", "image/jpeg", 400, "questionnaire-image-empty" },
        { "over-5-MiB", "image/jpeg", 413, "questionnaire-image-too-large" },
    };

    private static byte[] RefusedImage(string name) => name switch
    {
        "pdf" => Issue546ImageSamples.Pdf(),
        "text" => Issue546ImageSamples.Jpeg(),
        "truncated" => Issue546ImageSamples.Jpeg().AsSpan(0, Issue546ImageSamples.Jpeg().Length / 2).ToArray(),
        "wide" => Issue546ImageSamples.Png(width: 10_001, height: 1),
        "empty" => [],
        "over-5-MiB" => [.. Issue546ImageSamples.Jpeg(), .. new byte[5 * 1024 * 1024]],
        _ => throw new InvalidOperationException(name),
    };

    [Theory]
    [MemberData(nameof(RefusedFirstImages))]
    [Trait("Req", "REQ-102")]
    [Trait("Hazard", "HZ-610")]
    public async Task QI04_a_refused_first_image_leaves_no_questionnaire_and_the_encounter_can_still_be_cancelled(string sample, string contentType, int status, string code)
    {
        var w = await WorldAsync();
        var before = await FingerprintAsync(w.S.Tenant);
        await AssertProblemAsync(await CreateWithImageAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, RefusedImage(sample), contentType: contentType), (HttpStatusCode)status, code);

        Assert.Equal(before, await FingerprintAsync(w.S.Tenant));
        Assert.Null((await ReadOkAsync(w.Clerk, w.P1)).Json["questionnaire"]);
        // 宣言だけで断るもの（本文を読まない）は、今の添付の口と同じく記録しない
        Assert.Equal(sample == "text" ? 0 : 1, await CountAdminAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'questionnaire.image_rejected' AND outcome = 'denied' AND patient_id IS NULL AND target_type = 'encounter' AND target_id = @e",
            ("t", w.S.Tenant.Id), ("e", Guid.Parse(w.P1.EncounterId))));
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, "架空の理由")).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-102")]
    public async Task The_first_image_creates_the_questionnaire_and_the_image_together_and_sending_it_again_returns_the_same_pair()
    {
        var w = await WorldAsync();
        var bytes = Issue546ImageSamples.Jpeg();
        var requestId = Guid.NewGuid();
        var r = await CreateWithImageAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, bytes, requestId, "brought_document");
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var made = (await JsonOf(r))!;
        var (q, image) = ((string)made["questionnaireId"]!, (string)made["imageId"]!);
        Assert.Equal((2, 8, 8, "image/jpeg"), ((int)made["changeNumber"]!, (int)made["width"]!, (int)made["height"]!, (string?)made["mediaType"]));

        var read = (await ReadOkAsync(w.Clerk, w.P1)).Json["questionnaire"]!;
        Assert.Equal((q, 2, 1), ((string?)read["questionnaireId"], (int)read["changeNumber"]!, (int)read["linkNumber"]!));
        var only = Assert.Single(read["images"]!.AsArray())!;
        Assert.Equal((image, "brought_document"), ((string?)only["imageId"], (string?)only["kind"]));
        var history = (await JsonOf(await HistoryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId)))!;
        Assert.Equal([(1, "linked"), (2, "image_attached")], history["changes"]!.AsArray().Select(c => ((int)c!["changeNumber"]!, (string?)c["kind"])));
        Assert.Equal(Sha256(bytes), (await HashesAsync(image)).Original);
        Assert.Equal((1, 1), (await AuditAsync(w.S.Tenant, "questionnaire.created", w.P1.PatientId), await AuditAsync(w.S.Tenant, "questionnaire.image_attached", w.P1.PatientId)));

        // 送り直し：同じ組を返し、何も増えない。1つでも違えば 409 で、何も増えない（後の変更があっても同じ）
        await AttachOkAsync(w.Clerk, q, w.P1, 2);
        var before = await FingerprintAsync(w.S.Tenant);
        var again = await CreateWithImageAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, bytes, requestId, "brought_document");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var same = (await JsonOf(again))!;
        Assert.Equal((q, image, 2), ((string?)same["questionnaireId"], (string?)same["imageId"], (int)same["changeNumber"]!));
        foreach (var different in new[]
                 {
                     await CreateWithImageAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, Issue546ImageSamples.Png(), requestId, "brought_document", "image/png"),
                     await CreateWithImageAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, bytes, requestId),
                     await CreateWithImageAsync(w.Clerk, w.P2.EncounterId, w.P2.PatientId, bytes, requestId, "brought_document"),
                 })
        {
            await AssertProblemAsync(different, HttpStatusCode.Conflict, "request-id-reused");
        }

        Assert.Equal(before, await FingerprintAsync(w.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-102")]
    public async Task A_request_id_used_by_the_two_step_way_is_refused_by_the_one_step_way_and_nothing_is_written()
    {
        var w = await WorldAsync();
        var bytes = Issue546ImageSamples.Jpeg();
        var (forCreate, forImage) = (Guid.NewGuid(), Guid.NewGuid());
        var q = (string)(await JsonOf(await CreateQAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, forCreate)))!["questionnaireId"]!;
        Assert.Equal(HttpStatusCode.Created, (await AttachAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, 1, bytes, requestId: forImage)).StatusCode);
        var before = await FingerprintAsync(w.S.Tenant);
        foreach (var requestId in new[] { forCreate, forImage })
        {
            await AssertProblemAsync(await CreateWithImageAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, bytes, requestId), HttpStatusCode.Conflict, "request-id-reused");
        }

        Assert.Equal(before, await FingerprintAsync(w.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-201")]
    [Trait("Hazard", "HZ-006")]
    public async Task The_first_image_is_refused_for_another_patient_without_permission_on_a_cancelled_encounter_and_when_a_questionnaire_exists()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P2);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(w.Clerk, w.P3.EncounterId, w.P3.PatientId, "架空の理由")).StatusCode);
        var before = await FingerprintAsync(w.S.Tenant);
        var bytes = Issue546ImageSamples.Jpeg();

        await AssertProblemAsync(await CreateWithImageAsync(w.Clerk, w.P1.EncounterId, w.P2.PatientId, bytes), HttpStatusCode.Conflict, "questionnaire-context-mismatch");
        Assert.Equal(HttpStatusCode.NotFound, (await CreateWithImageAsync(w.Clerk, Guid.NewGuid().ToString(), w.P1.PatientId, bytes)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateWithImageAsync(w.Dietitian, w.P1.EncounterId, w.P1.PatientId, bytes)).StatusCode);
        await AssertProblemAsync(await CreateWithImageAsync(w.Clerk, w.P3.EncounterId, w.P3.PatientId, bytes), HttpStatusCode.Conflict, "encounter-cancelled");
        var exists = await CreateWithImageAsync(w.Clerk, w.P2.EncounterId, w.P2.PatientId, bytes);
        Assert.Equal((HttpStatusCode.Conflict, q), (exists.StatusCode, (string?)(await JsonOf(exists))!["questionnaireId"]));
        await AssertProblemAsync(await CreateWithImageAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, bytes, kind: "x"), HttpStatusCode.BadRequest, "questionnaire-image-query-invalid");
        Assert.Equal(before, await FingerprintAsync(w.S.Tenant));
        Assert.Equal(0, await AuditAsync(w.S.Tenant, "questionnaire.image_attached"));
    }

    [Fact]
    [Trait("Req", "REQ-102")]
    public async Task Two_first_images_sent_at_the_same_time_make_one_questionnaire()
    {
        var w = await WorldAsync();
        var both = await Task.WhenAll(
            CreateWithImageAsync(w.Clerk, w.P1.EncounterId, w.P1.PatientId, Issue546ImageSamples.Jpeg()),
            CreateWithImageAsync(w.Nurse, w.P1.EncounterId, w.P1.PatientId, Issue546ImageSamples.Jpeg()));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], both.Select(r => r.StatusCode).Order());
        await AssertProblemAsync(both.Single(r => r.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict, "encounter-has-questionnaire");
        Assert.Equal((1, 1), (await CountAdminAsync("SELECT count(*) FROM reception.questionnaire WHERE tenant_id = @t", ("t", w.S.Tenant.Id)), await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_image WHERE tenant_id = @t", ("t", w.S.Tenant.Id))));
    }
}
