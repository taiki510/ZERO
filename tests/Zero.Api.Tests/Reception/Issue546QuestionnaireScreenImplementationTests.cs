using System.Net;
using System.Text.Json.Nodes;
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
}
