using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診（#546）の受入試験のうち、患者の識別（どの患者・どの受付の問診か）に当たるもの：QI-01・QI-02・QI-03・QI-22・QI-25・QI-26・QI-28。
/// 実装前の受入テスト（qa が実装より先に書いた）。設計メモ docs/specs/questionnaire-intake.md 6.1・6.6・6.7・6.9・6.10・7.3・7.5・7.6。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue546QuestionnaireIdentityTests : Issue546QuestionnaireTestBase
{
    // ---- QI-01：作成・結び付け直しの照合 ----

    [Fact]
    [Trait("Req", "REQ-102-1")]
    [Trait("Req", "REQ-204-4")]
    public async Task QI01_creating_or_relinking_on_P1s_encounter_with_P2s_patientId_is_409_writes_nothing_and_is_recorded_as_a_denial()
    {
        var w = await WorldAsync();
        var before = await FingerprintAsync(w.Tenant);
        var denials = await DenialsAsync(w.Tenant);

        await AssertProblemAsync(await CreateQAsync(w.Clerk, w.P1.EncounterId, w.P2.PatientId), HttpStatusCode.Conflict, "questionnaire-context-mismatch");
        Assert.Equal(before, await FingerprintAsync(w.Tenant));
        Assert.True(await DenialsAsync(w.Tenant) > denials, "作成の照合の拒否が記録されていない");

        // 結び付け直し：P2 の問診を取り消して、P1 の受付に P2 の patientId で結び付けようとする
        var q = await CreateQOkAsync(w.Clerk, w.P2);
        var n = await UnlinkOkAsync(w.Clerk, q, w.P2, 1);
        before = await FingerprintAsync(w.Tenant);
        denials = await DenialsAsync(w.Tenant);
        await AssertProblemAsync(await RelinkAsync(w.Clerk, w.P1.EncounterId, w.P2.PatientId, q, n), HttpStatusCode.Conflict, "questionnaire-context-mismatch");
        Assert.Equal(before, await FingerprintAsync(w.Tenant));
        Assert.True(await DenialsAsync(w.Tenant) > denials, "結び付け直しの照合の拒否が記録されていない");
        Assert.Equal(n, await ChangeNumberAsync(q));
    }

    [Fact]
    [Trait("Req", "REQ-102-1")]
    public async Task QI01_the_database_rejects_a_link_row_whose_patient_differs_from_the_encounters_patient()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var n = await UnlinkOkAsync(w.Clerk, q, w.P1, 1);
        // 変更の行（linked）は正しく足し、結び付けの行だけ受付と違う患者（P2）にする。正しい患者（P1）なら通ることも並べて確かめる（試験の SQL が別の理由で落ちていないこと）
        const string sql = """
            INSERT INTO reception.questionnaire_change (tenant_id, questionnaire_id, change_number, previous_change_number, kind, changed_by)
            VALUES (@t, @q, @c, @p, 'linked', @by);
            INSERT INTO reception.questionnaire_link (id, tenant_id, questionnaire_id, link_number, change_number, change_kind, encounter_id, patient_id, linked_by, request_id)
            VALUES (gen_random_uuid(), @t, @q, 2, @c, 'linked', @e, @patient, @by, gen_random_uuid());
            UPDATE reception.questionnaire_state SET last_change_number = @c WHERE questionnaire_id = @q;
            """;
        (string, object?)[] Args(string patient) =>
        [
            ("t", w.Tenant.Id), ("q", Guid.Parse(q)), ("c", n + 1), ("p", n), ("by", w.S.ClerkStaffId), ("e", Guid.Parse(w.P1.EncounterId)), ("patient", Guid.Parse(patient)),
        ];
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await AppSqlStateAsync(w.Tenant.Id, sql, Args(w.P2.PatientId)));
        Assert.Null(await AppSqlStateAsync(w.Tenant.Id, sql, Args(w.P1.PatientId)));
    }

    // ---- QI-02：問診をパスに持つ操作の照合 ----

    public static TheoryData<string, string> Mismatches => new()
    {
        { "attach", "patient" }, { "attach", "encounter" },
        { "entry", "patient" }, { "entry", "encounter" },
        { "confirm", "patient" }, { "confirm", "encounter" },
        { "remove", "patient" }, { "remove", "encounter" },
        { "unlink", "patient" }, { "unlink", "encounter" },
        { "transfer", "patient" }, { "transfer", "encounter" },
        { "content", "patient" }, { "content", "encounter" },
        { "history", "patient" }, { "history", "encounter" },
    };

    [Theory]
    [MemberData(nameof(Mismatches))]
    [Trait("Req", "REQ-204-4")]
    [Trait("Req", "REQ-102")]
    public async Task QI02_each_operation_on_P1s_questionnaire_with_P2s_patient_or_encounter_is_409_writes_nothing_returns_no_bytes_and_is_recorded(string operation, string wrong)
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (image, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, n, "架空の自由記述", Answer(w.Item["chief_complaint"], text: "架空の主訴"));
        // 移す操作は、移す先（P1 の問診）の照合を見る。移す元は P3 の問診で wrong_patient として取り除いた画像
        var q3 = await CreateQOkAsync(w.Clerk, w.P3);
        var (misfiled, n3) = await AttachOkAsync(w.Clerk, q3, w.P3, 1);
        await RemoveOkAsync(w.Clerk, q3, misfiled, w.P3, n3, "wrong_patient");

        var patientId = wrong == "patient" ? w.P2.PatientId : w.P1.PatientId;
        var encounterId = wrong == "encounter" ? w.P2.EncounterId : w.P1.EncounterId;
        var before = await FingerprintAsync(w.Tenant);
        var denials = await DenialsAsync(w.Tenant);
        var viewed = await AuditAsync(w.Tenant, "questionnaire.image_viewed");

        var r = operation switch
        {
            "attach" => await AttachAsync(w.Clerk, q, patientId, encounterId, n, Issue546ImageSamples.Jpeg()),
            "entry" => await EntryAsync(w.Clerk, q, patientId, encounterId, n, "直し", [Answer(w.Item["chief_complaint"], text: "直した主訴")]),
            "confirm" => await ConfirmAsync(w.Nurse, q, patientId, encounterId, n),
            "remove" => await RemoveAsync(w.Clerk, q, image, patientId, encounterId, n, "unreadable"),
            "unlink" => await UnlinkAsync(w.Clerk, q, patientId, encounterId, n),
            "transfer" => await TransferAsync(w.Clerk, q, patientId, encounterId, n, misfiled),
            "content" => await ContentAsync(w.Clerk, q, image, patientId, encounterId),
            "history" => await HistoryAsync(w.Clerk, q, patientId, encounterId),
            _ => throw new InvalidOperationException(operation),
        };

        await AssertProblemAsync(r, HttpStatusCode.Conflict, "questionnaire-context-mismatch");
        var body = await r.Content.ReadAsByteArrayAsync(Ct);
        Assert.False(body.AsSpan().IndexOf(Issue546ImageSamples.Jpeg().AsSpan(0, 4)) >= 0, "照合で拒んだ応答に画像のバイト列がある");
        Assert.DoesNotContain("架空の自由記述", System.Text.Encoding.UTF8.GetString(body), StringComparison.Ordinal);
        Assert.Equal(before, await FingerprintAsync(w.Tenant));
        Assert.Equal(n, await ChangeNumberAsync(q));
        Assert.True(await DenialsAsync(w.Tenant) > denials, $"{operation} の照合の拒否が記録されていない");
        Assert.Equal(viewed, await AuditAsync(w.Tenant, "questionnaire.image_viewed"));
    }

    // ---- QI-03：結び付けの取消と結び付け直し ----

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI03_unlinking_from_P1_leaves_the_fact_and_reason_hides_the_content_from_P1_and_relinking_to_P2_shows_it_unconfirmed_without_P1s_ids()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (image, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, n, "架空の申告の文", Answer(w.Item["allergies"], presence: "yes", text: "架空の薬A"));
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);

        // 理由なし・空白だけは 400 で、何も書かない
        var before = await FingerprintAsync(w.Tenant);
        await AssertProblemAsync(await UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, reason: null), HttpStatusCode.BadRequest, "unlink-reason-required");
        await AssertProblemAsync(await UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, reason: "　 "), HttpStatusCode.BadRequest, "unlink-reason-required");
        await AssertProblemAsync(await UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, disposition: null), HttpStatusCode.BadRequest, "unlink-reason-required");
        Assert.Equal(before, await FingerprintAsync(w.Tenant));

        var unlinked = await UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, reason: "架空の取消の理由");
        Assert.Equal(HttpStatusCode.Created, unlinked.StatusCode);
        n = (int)(await JsonOf(unlinked))!["changeNumber"]!;
        Assert.Equal("架空の取消の理由", (string)(await ScalarAdminAsync("SELECT reason FROM reception.questionnaire_unlink WHERE questionnaire_id = @q", ("q", Guid.Parse(q))))!);
        Assert.Equal(w.S.ClerkStaffId, (Guid)(await ScalarAdminAsync("SELECT unlinked_by FROM reception.questionnaire_unlink WHERE questionnaire_id = @q", ("q", Guid.Parse(q))))!);
        Assert.NotNull(await ScalarAdminAsync("SELECT unlinked_at FROM reception.questionnaire_unlink WHERE questionnaire_id = @q", ("q", Guid.Parse(q))));

        // P1 の受付の読み：中身なし、取り消した問診だけ
        var (p1, p1Raw) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Null(p1["questionnaire"]);
        var gone = p1["unlinkedFromThisEncounter"]!.AsArray().Single()!;
        Assert.Equal(q, (string)gone["questionnaireId"]!);
        Assert.Equal("架空の取消の理由", (string)gone["reason"]!);
        Assert.NotNull(gone["unlinkedAt"]);
        Assert.NotNull(gone["unlinkedBy"]);
        Assert.DoesNotContain("架空の申告の文", p1Raw, StringComparison.Ordinal);
        Assert.DoesNotContain("架空の薬A", p1Raw, StringComparison.Ordinal);
        AssertNoId(p1Raw, image, "取り消した問診の画像");

        // P1 の患者ごとの一覧に出ない、P1 の照合で画像を読むと 409（今の結び付けがない）
        var list = await PatientListAsync(w.Physician, w.P1.PatientId);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        AssertNoId(await list.Content.ReadAsStringAsync(Ct), q, "取り消した問診");
        var content = await ContentAsync(w.Physician, q, image, w.P1.PatientId, w.P1.EncounterId);
        Assert.Equal(HttpStatusCode.Conflict, content.StatusCode);
        Assert.Equal(Urn("questionnaire-unlinked"), await TypeOfAsync(content));

        // P2 の受付に結び付け直す：同じ画像・入力が出て、確かめは unconfirmed から
        n = await RelinkOkAsync(w.Clerk, w.P2, q, n);
        var (p2, p2Raw) = await ReadOkAsync(w.Physician, w.P2);
        var p2q = p2["questionnaire"]!;
        Assert.Equal(q, (string)p2q["questionnaireId"]!);
        Assert.Equal(2, (int)p2q["linkNumber"]!);
        Assert.Equal(image, (string)p2q["images"]!.AsArray().Single()!["imageId"]!);
        Assert.Contains("架空の申告の文", p2Raw, StringComparison.Ordinal);
        Assert.Equal("unconfirmed", (string)p2q["confirmation"]!["state"]!);
        AssertNoId(p2Raw, w.P1.PatientId, "前の結び付けの患者");
        AssertNoId(p2Raw, w.P1.EncounterId, "前の結び付けの受付");

        var history = await HistoryAsync(w.Physician, q, w.P2.PatientId, w.P2.EncounterId);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        var historyRaw = await history.Content.ReadAsStringAsync(Ct);
        Assert.Contains("架空の取消の理由", historyRaw, StringComparison.Ordinal);
        AssertNoId(historyRaw, w.P1.PatientId, "前の結び付けの患者");
        AssertNoId(historyRaw, w.P1.EncounterId, "前の結び付けの受付");
        Assert.Equal(n, await ChangeNumberAsync(q));
    }

    // ---- QI-22：別の患者のものとして取り除いた画像 ----

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI22_a_wrong_patient_image_is_never_served_on_P1s_side_even_after_relinking_and_unreadable_ones_still_are()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (keep, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1, Issue546ImageSamples.Jpeg(new() { Width = 9 }));
        var (misfiled, n2) = await AttachOkAsync(w.Clerk, q, w.P1, n, Issue546ImageSamples.Jpeg(new() { Width = 10 }));
        var (bad, n3) = await AttachOkAsync(w.Clerk, q, w.P1, n2, Issue546ImageSamples.Png());
        n = await RemoveOkAsync(w.Clerk, q, misfiled, w.P1, n3, "wrong_patient", "架空の取り除きの補足");
        n = await RemoveOkAsync(w.Clerk, q, bad, w.P1, n, "unreadable");

        var viewed = await AuditAsync(w.Tenant, "questionnaire.image_viewed");
        var r = await ContentAsync(w.Physician, q, misfiled, w.P1.PatientId, w.P1.EncounterId);
        await AssertProblemAsync(r, HttpStatusCode.Conflict, "questionnaire-image-misfiled");
        Assert.Equal(viewed, await AuditAsync(w.Tenant, "questionnaire.image_viewed"));

        // unreadable で取り除いた画像は、P1 の照合で返る（履歴で見る）
        var unreadable = await ContentAsync(w.Physician, q, bad, w.P1.PatientId, w.P1.EncounterId);
        Assert.Equal(HttpStatusCode.OK, unreadable.StatusCode);
        Assert.Equal(await StoredBytesAsync(bad), await unreadable.Content.ReadAsByteArrayAsync(Ct));

        var (p1, _) = await ReadOkAsync(w.Physician, w.P1);
        var images = p1["questionnaire"]!["images"]!.AsArray().Select(i => (string)i!["imageId"]!).ToArray();
        Assert.Equal([keep], images);
        Assert.Equal(1, (int)p1["questionnaire"]!["misfiledImageCount"]!);
        var history = await HistoryAsync(w.Physician, q, w.P1.PatientId, w.P1.EncounterId);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        Assert.Contains("wrong_patient", await history.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // P1 の問診を取り消して P3 に結び付け直しても、P3 の照合でも 409
        n = await UnlinkOkAsync(w.Clerk, q, w.P1, n);
        n = await RelinkOkAsync(w.Clerk, w.P3, q, n);
        await AssertProblemAsync(await ContentAsync(w.Physician, q, misfiled, w.P3.PatientId, w.P3.EncounterId), HttpStatusCode.Conflict, "questionnaire-image-misfiled");
        Assert.Equal(viewed + 1, await AuditAsync(w.Tenant, "questionnaire.image_viewed")); // 増えたのは unreadable の画像を読んだ1回だけ

        // 7.6 の一覧に出て、元の問診・受付・患者が応答にない
        var misList = await MisfiledListAsync(w.Clerk);
        Assert.Equal(HttpStatusCode.OK, misList.StatusCode);
        var misRaw = await misList.Content.ReadAsStringAsync(Ct);
        Assert.Contains(misfiled, misRaw, StringComparison.OrdinalIgnoreCase);
        foreach (var id in new[] { q, w.P1.PatientId, w.P1.EncounterId, w.P3.PatientId, w.P3.EncounterId }) AssertNoId(misRaw, id, "元の問診・受付・患者");
        Assert.DoesNotContain("serviceDate", misRaw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI22_transferring_a_wrong_patient_image_to_P2_shows_the_same_bytes_only_on_P2_leaves_P1_unchanged_and_cannot_be_repeated()
    {
        var w = await WorldAsync();
        var q1 = await CreateQOkAsync(w.Clerk, w.P1);
        var original = Issue546ImageSamples.Jpeg(new() { Width = 12 });
        var (keep, n1) = await AttachOkAsync(w.Clerk, q1, w.P1, 1);
        var (misfiled, n1b) = await AttachOkAsync(w.Clerk, q1, w.P1, n1, original);
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q1, w.P1.PatientId, w.P1.EncounterId, n1b)).StatusCode);
        n1 = await RemoveOkAsync(w.Clerk, q1, misfiled, w.P1, n1b, "wrong_patient");
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q1, w.P1.PatientId, w.P1.EncounterId, n1)).StatusCode);
        var storedSha = (await HashesAsync(misfiled)).Sha;

        var q2 = await CreateQOkAsync(w.Clerk, w.P2);
        var (_, n2) = await AttachOkAsync(w.Clerk, q2, w.P2, 1);
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q2, w.P2.PatientId, w.P2.EncounterId, n2)).StatusCode);

        // 移す先の照合の食い違いは 409 で何も書かない
        var before = await FingerprintAsync(w.Tenant);
        await AssertProblemAsync(await TransferAsync(w.Clerk, q2, w.P1.PatientId, w.P2.EncounterId, n2, misfiled), HttpStatusCode.Conflict, "questionnaire-context-mismatch");
        Assert.Equal(before, await FingerprintAsync(w.Tenant));

        var moved = await TransferAsync(w.Clerk, q2, w.P2.PatientId, w.P2.EncounterId, n2, misfiled);
        Assert.Equal(HttpStatusCode.Created, moved.StatusCode);
        var movedJson = (await JsonOf(moved))!;
        var newImage = (string)movedJson["imageId"]!;
        n2 = (int)movedJson["changeNumber"]!;

        // P2 の読みに出て、配信したバイト列の SHA-256 が元の保存と同じ。P2 の確かめは外れる
        var (p2, p2Raw) = await ReadOkAsync(w.Physician, w.P2);
        var row = p2["questionnaire"]!["images"]!.AsArray().Single(i => (string)i!["imageId"]! == newImage)!;
        Assert.True((bool)row["transferredFromAnotherQuestionnaire"]!);
        Assert.Equal("changed-after-confirmation", (string)p2["questionnaire"]!["confirmation"]!["state"]!);
        foreach (var id in new[] { q1, misfiled, w.P1.PatientId, w.P1.EncounterId }) AssertNoId(p2Raw, id, "移す元");
        var served = await ContentAsync(w.Physician, q2, newImage, w.P2.PatientId, w.P2.EncounterId);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal(storedSha, Sha256(await served.Content.ReadAsByteArrayAsync(Ct)));
        var history2 = await HistoryAsync(w.Physician, q2, w.P2.PatientId, w.P2.EncounterId);
        var history2Raw = await history2.Content.ReadAsStringAsync(Ct);
        foreach (var id in new[] { q1, misfiled, w.P1.PatientId, w.P1.EncounterId }) AssertNoId(history2Raw, id, "移す元（P2 の履歴）");

        // P1 は変わらない：変更の番号・確かめの状態、読みに出ず、配信は 409、履歴は transferred だけで移す先を出さない
        Assert.Equal(n1, await ChangeNumberAsync(q1));
        var (p1, p1Raw) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal("confirmed", (string)p1["questionnaire"]!["confirmation"]!["state"]!);
        Assert.Equal([keep], p1["questionnaire"]!["images"]!.AsArray().Select(i => (string)i!["imageId"]!).ToArray());
        AssertNoId(p1Raw, newImage, "移した先の画像");
        await AssertProblemAsync(await ContentAsync(w.Physician, q1, misfiled, w.P1.PatientId, w.P1.EncounterId), HttpStatusCode.Conflict, "questionnaire-image-misfiled");
        var history1 = await HistoryAsync(w.Physician, q1, w.P1.PatientId, w.P1.EncounterId);
        var history1Raw = await history1.Content.ReadAsStringAsync(Ct);
        Assert.Contains("\"transferred\":true", history1Raw.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
        foreach (var id in new[] { q2, newImage, w.P2.PatientId, w.P2.EncounterId }) AssertNoId(history1Raw, id, "移した先");

        // 7.6 の一覧から消え、もう一度移すと 409
        AssertNoId(await (await MisfiledListAsync(w.Clerk, includeSetAside: true)).Content.ReadAsStringAsync(Ct), misfiled, "移した画像");
        var q3 = await CreateQOkAsync(w.Clerk, w.P3);
        await AssertProblemAsync(await TransferAsync(w.Clerk, q3, w.P3.PatientId, w.P3.EncounterId, 1, misfiled), HttpStatusCode.Conflict, "questionnaire-image-already-transferred");
        Assert.Equal(1, await ChangeNumberAsync(q3));
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI22_only_wrong_patient_images_of_this_clinic_can_be_transferred_and_two_transfers_at_once_end_with_one()
    {
        var w = await WorldAsync();
        var other = await WorldAsync("kakuu-02", "架空第二クリニック");
        var q1 = await CreateQOkAsync(w.Clerk, w.P1);
        var (unreadable, n1) = await AttachOkAsync(w.Clerk, q1, w.P1, 1);
        var (misfiled, n1b) = await AttachOkAsync(w.Clerk, q1, w.P1, n1, Issue546ImageSamples.Png());
        n1 = await RemoveOkAsync(w.Clerk, q1, unreadable, w.P1, n1b, "unreadable");
        await RemoveOkAsync(w.Clerk, q1, misfiled, w.P1, n1, "wrong_patient");
        var qo = await CreateQOkAsync(other.Clerk, other.P1);
        var (otherImage, no) = await AttachOkAsync(other.Clerk, qo, other.P1, 1);
        await RemoveOkAsync(other.Clerk, qo, otherImage, other.P1, no, "wrong_patient");

        var q2 = await CreateQOkAsync(w.Clerk, w.P2);
        var r1 = await TransferAsync(w.Clerk, q2, w.P2.PatientId, w.P2.EncounterId, 1, unreadable);
        var r2 = await TransferAsync(w.Clerk, q2, w.P2.PatientId, w.P2.EncounterId, 1, otherImage);
        var r3 = await TransferAsync(w.Clerk, q2, w.P2.PatientId, w.P2.EncounterId, 1, Guid.NewGuid().ToString());
        foreach (var r in new[] { r1, r2, r3 }) Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        var b1 = await r1.Content.ReadAsStringAsync(Ct);
        var b2 = await r2.Content.ReadAsStringAsync(Ct);
        var b3 = await r3.Content.ReadAsStringAsync(Ct);
        Assert.Equal(Urn("questionnaire-misfiled-image-not-found"), (string?)JsonNode.Parse(b3)?["type"]);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(b1, b3), "unreadable の画像の 404 が存在しない ID と違う本文");
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(b2, b3), "別の医療機関の画像の 404 が存在しない ID と違う本文");

        // 同時に2つの受付（P2・P3）へ移す：片方だけが入り、もう片方は 409（500 にならない）
        var q3 = await CreateQOkAsync(w.Clerk, w.P3);
        var results = await Task.WhenAll(
            TransferAsync(w.Clerk, q2, w.P2.PatientId, w.P2.EncounterId, 1, misfiled),
            TransferAsync(w.Clerk, q3, w.P3.PatientId, w.P3.EncounterId, 1, misfiled));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        var loser = Assert.Single(results, r => r.StatusCode != HttpStatusCode.Created);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "questionnaire-image-already-transferred");
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_image WHERE transferred_from_image_id = @i", ("i", Guid.Parse(misfiled))));
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI22_a_wrong_patient_image_can_be_moved_back_into_the_questionnaire_it_was_removed_from()
    {
        var w = await WorldAsync();
        var q1 = await CreateQOkAsync(w.Clerk, w.P1);
        var (image, n) = await AttachOkAsync(w.Clerk, q1, w.P1, 1);
        n = await RemoveOkAsync(w.Clerk, q1, image, w.P1, n, "wrong_patient");
        var back = await TransferAsync(w.Clerk, q1, w.P1.PatientId, w.P1.EncounterId, n, image);
        Assert.Equal(HttpStatusCode.Created, back.StatusCode);
        var newImage = (string)(await JsonOf(back))!["imageId"]!;
        var (p1, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal([newImage], p1["questionnaire"]!["images"]!.AsArray().Select(i => (string)i!["imageId"]!).ToArray());
        Assert.Equal(HttpStatusCode.OK, (await ContentAsync(w.Physician, q1, newImage, w.P1.PatientId, w.P1.EncounterId)).StatusCode);
    }

    // ---- QI-25：結び付いていない問診の結び付け直し（サーバーが照らせないこと） ----

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI25_relinking_an_unlinked_questionnaire_to_another_patients_encounter_with_that_patients_id_is_allowed_and_starts_unconfirmed()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);
        n = await UnlinkOkAsync(w.Clerk, q, w.P1, n);
        // 先の受付の患者と本文の patientId が違えば 409（QI-01）。同じなら、別の患者でもサーバーは照らせずに通す
        await AssertProblemAsync(await RelinkAsync(w.Clerk, w.P3.EncounterId, w.P2.PatientId, q, n), HttpStatusCode.Conflict, "questionnaire-context-mismatch");
        n = await RelinkOkAsync(w.Clerk, w.P3, q, n);
        var (p3, _) = await ReadOkAsync(w.Physician, w.P3);
        Assert.Equal("unconfirmed", (string)p3["questionnaire"]!["confirmation"]!["state"]!);
        Assert.Equal(1L, await AuditAsync(w.Tenant, "questionnaire.linked", w.P3.PatientId));
    }

    // ---- QI-26：画像の中身の口での、パスの問診と画像の結び付き ----

    [Fact]
    [Trait("Req", "REQ-204-4")]
    [Trait("Req", "REQ-102")]
    public async Task QI26_reading_P2s_image_id_through_P1s_questionnaire_path_is_the_same_404_as_a_missing_id_and_no_view_is_recorded()
    {
        var w = await WorldAsync();
        var other = await WorldAsync("kakuu-02", "架空第二クリニック");
        var q1 = await CreateQOkAsync(w.Clerk, w.P1);
        await AttachOkAsync(w.Clerk, q1, w.P1, 1);
        var q2 = await CreateQOkAsync(w.Clerk, w.P2);
        var p2Bytes = Issue546ImageSamples.Jpeg(new() { Width = 13, Comment = true });
        var (p2Image, _) = await AttachOkAsync(w.Clerk, q2, w.P2, 1, p2Bytes);
        var qo = await CreateQOkAsync(other.Clerk, other.P1);
        var (otherImage, _) = await AttachOkAsync(other.Clerk, qo, other.P1, 1);
        var stored = await StoredBytesAsync(p2Image);
        var viewed = await AuditAsync(w.Tenant, "questionnaire.image_viewed");

        // (a) P1 の照合のまま、P2 の画像の ID
        var a = await ContentAsync(w.Physician, q1, p2Image, w.P1.PatientId, w.P1.EncounterId);
        // (d) 別の医療機関の画像の ID、存在しない ID
        var d = await ContentAsync(w.Physician, q1, otherImage, w.P1.PatientId, w.P1.EncounterId);
        var missing = await ContentAsync(w.Physician, q1, Guid.NewGuid().ToString(), w.P1.PatientId, w.P1.EncounterId);
        foreach (var r in new[] { a, d, missing }) Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        var aBody = await a.Content.ReadAsByteArrayAsync(Ct);
        Assert.False(aBody.AsSpan().IndexOf(stored.AsSpan(0, Math.Min(64, stored.Length))) >= 0, "P2 の画像のバイト列が返った");
        var missingBody = await missing.Content.ReadAsStringAsync(Ct);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(System.Text.Encoding.UTF8.GetString(aBody), missingBody), "(a) の 404 が存在しない ID と違う本文");
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await d.Content.ReadAsStringAsync(Ct), missingBody), "(d) の 404 が存在しない ID と違う本文");
        Assert.Equal(viewed, await AuditAsync(w.Tenant, "questionnaire.image_viewed"));
        Assert.Equal(0L, await AuditAsync(w.Tenant, "questionnaire.image_viewed", w.P2.PatientId));
    }

    [Fact]
    [Trait("Req", "REQ-204-4")]
    [Trait("Req", "REQ-102-6")]
    public async Task QI26_the_unlinked_content_route_serves_neither_a_linked_questionnaire_nor_another_questionnaires_image_and_records_no_view()
    {
        var w = await WorldAsync();
        var qLinked = await CreateQOkAsync(w.Clerk, w.P2);
        var (linkedImage, nl) = await AttachOkAsync(w.Clerk, qLinked, w.P2, 1);
        var (linkedMisfiled, nl2) = await AttachOkAsync(w.Clerk, qLinked, w.P2, nl, Issue546ImageSamples.Png());
        await RemoveOkAsync(w.Clerk, qLinked, linkedMisfiled, w.P2, nl2, "wrong_patient");

        var qUnlinked = await CreateQOkAsync(w.Clerk, w.P1);
        var (ownImage, n) = await AttachOkAsync(w.Clerk, qUnlinked, w.P1, 1);
        await UnlinkOkAsync(w.Clerk, qUnlinked, w.P1, n);
        var viewed = await AuditAsync(w.Tenant, "questionnaire.unlinked_viewed");
        var missing = await UnlinkedContentAsync(w.Clerk, qUnlinked, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var missingBody = await missing.Content.ReadAsStringAsync(Ct);
        viewed = await AuditAsync(w.Tenant, "questionnaire.unlinked_viewed");

        // (b) 結び付いていない問診のパスに、結び付いている問診の画像（wrong_patient で取り除いたものも）
        foreach (var image in new[] { linkedImage, linkedMisfiled })
        {
            var r = await UnlinkedContentAsync(w.Clerk, qUnlinked, image);
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await r.Content.ReadAsStringAsync(Ct), missingBody), "(b) の 404 が存在しない ID と違う本文");
        }

        // (c) 結び付いている問診のパスで 7.5 の口
        foreach (var r in new[] { await UnlinkedContentAsync(w.Clerk, qLinked, linkedImage), await UnlinkedDetailAsync(w.Clerk, qLinked) })
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal(viewed, await AuditAsync(w.Tenant, "questionnaire.unlinked_viewed"));

        // 自分の画像は読め、閲覧が患者IDなしで残る
        var own = await UnlinkedContentAsync(w.Clerk, qUnlinked, ownImage);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(viewed + 1, await AuditAsync(w.Tenant, "questionnaire.unlinked_viewed"));
        Assert.Equal(0L, await CountAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'questionnaire.unlinked_viewed' AND patient_id IS NOT NULL", ("t", w.Tenant.Id)));
    }

    // ---- QI-28：結び付いていない問診の口 ----

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI28_the_unlinked_list_and_detail_hide_the_previous_patient_set_aside_is_hidden_by_default_and_relinking_removes_it()
    {
        var w = await WorldAsync();
        var q1 = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n1) = await AttachOkAsync(w.Clerk, q1, w.P1, 1);
        var (misfiled, n1b) = await AttachOkAsync(w.Clerk, q1, w.P1, n1, Issue546ImageSamples.Png());
        n1 = await RemoveOkAsync(w.Clerk, q1, misfiled, w.P1, n1b, "wrong_patient");
        n1 = await UnlinkOkAsync(w.Clerk, q1, w.P1, n1);
        var q2 = await CreateQOkAsync(w.Clerk, w.P2);
        var setAside = await UnlinkAsync(w.Clerk, q2, w.P2.PatientId, w.P2.EncounterId, 1, disposition: "set_aside");
        Assert.Equal(HttpStatusCode.Created, setAside.StatusCode);
        var viewed = await AuditAsync(w.Tenant, "questionnaire.unlinked_viewed");

        var list = await UnlinkedListAsync(w.Clerk);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var raw = await list.Content.ReadAsStringAsync(Ct);
        Assert.Contains(q1, raw, StringComparison.OrdinalIgnoreCase);
        AssertNoId(raw, q2, "置いておくにした問診（既定の表示）");
        Assert.Contains(q2, await (await UnlinkedListAsync(w.Clerk, includeSetAside: true)).Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        var detail = await UnlinkedDetailAsync(w.Clerk, q1);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var detailRaw = await detail.Content.ReadAsStringAsync(Ct);
        foreach (var text in new[] { raw, detailRaw })
        {
            foreach (var id in new[] { w.P1.PatientId, w.P1.EncounterId, w.P2.PatientId, w.P2.EncounterId }) AssertNoId(text, id, "前の患者・受付");
            Assert.DoesNotContain("serviceDate", text, StringComparison.Ordinal);
        }

        await AssertProblemAsync(await UnlinkedContentAsync(w.Clerk, q1, misfiled), HttpStatusCode.Conflict, "questionnaire-image-misfiled");
        Assert.True(await AuditAsync(w.Tenant, "questionnaire.unlinked_viewed") >= viewed + 3, "一覧・中身の閲覧が残っていない");
        Assert.Equal(0L, await CountAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'questionnaire.unlinked_viewed' AND patient_id IS NOT NULL", ("t", w.Tenant.Id)));

        // 管理栄養士は 403
        Assert.Equal(HttpStatusCode.Forbidden, (await UnlinkedListAsync(w.Dietitian)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UnlinkedDetailAsync(w.Dietitian, q1)).StatusCode);

        // 結び付け直すと一覧から消える
        await RelinkOkAsync(w.Clerk, w.P3, q1, n1);
        AssertNoId(await (await UnlinkedListAsync(w.Clerk, includeSetAside: true)).Content.ReadAsStringAsync(Ct), q1, "結び付け直した問診");
    }
}
