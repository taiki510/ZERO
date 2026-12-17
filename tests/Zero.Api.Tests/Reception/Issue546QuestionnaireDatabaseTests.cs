using System.Net;
using Npgsql;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診（#546）の DB の守り（QI-05）。実行用の接続（zero_app_login。表の所有者ではない）で、アプリの確かめを通らない書き込みも DB が拒むことを確かめる。
/// 実装前の受入テスト（qa が実装より先に書いた）。設計メモ docs/specs/questionnaire-intake.md 5節。
/// 各場面は、正しい組（通る）と1か所だけ崩した組（拒まれる）を並べ、試験の SQL が別の理由で落ちていないことを確かめる。
/// SQLSTATE は、外部キーは 23503、CHECK は 23514、一意は 23505、NOT NULL は 23502、権限は 42501。所有者のトリガーの SQLSTATE は設計メモにないので、拒まれたこと（null でない）だけを見る。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue546QuestionnaireDatabaseTests : Issue546QuestionnaireTestBase
{
    private sealed record Q(World W, string Id, string Image, int Change);

    /// <summary>P1 の問診に画像1枚（変更 2）まで作る。</summary>
    private async Task<Q> OneAsync()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (image, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        return new Q(w, q, image, n);
    }

    private Task<string?> AppAsync(Q q, string sql, params (string Name, object? Value)[] extra) =>
        AppSqlStateAsync(q.W.Tenant.Id, sql,
        [
            ("t", q.W.Tenant.Id), ("q", Guid.Parse(q.Id)), ("img", Guid.Parse(q.Image)), ("by", q.W.S.ClerkStaffId), ("n", q.Change), ("next", q.Change + 1),
            ("e", Guid.Parse(q.W.P1.EncounterId)), ("p", Guid.Parse(q.W.P1.PatientId)), .. extra,
        ]);

    private const string NextChange = "INSERT INTO reception.questionnaire_change (tenant_id, questionnaire_id, change_number, previous_change_number, kind, changed_by) VALUES (@t, @q, @next, @n, @kind, @by);";

    [Fact]
    [Trait("Req", "REQ-102-1")]
    public async Task QI05_image_content_must_match_the_image_rows_size_and_hash_and_an_image_without_content_fails_at_commit()
    {
        var q = await OneAsync();
        var bytes = Issue546ImageSamples.Png();
        var sha = Sha256(bytes);
        string Image(string contentSql) => NextChange + """
            INSERT INTO reception.questionnaire_image (id, tenant_id, questionnaire_id, change_number, change_kind, kind, media_type, byte_size, width, height, orientation, sha256, original_sha256, attached_by, request_id)
            VALUES (@newimg, @t, @q, @next, 'image_attached', 'questionnaire', 'image/png', @size, 4, 4, 1, @sha, @sha, @by, gen_random_uuid());
            """ + contentSql + "UPDATE reception.questionnaire_state SET last_change_number = @next WHERE questionnaire_id = @q;";
        const string content = "INSERT INTO reception.questionnaire_image_content (tenant_id, image_id, byte_size, sha256, content) VALUES (@t, @newimg, @size, @sha, @bytes);";
        (string, object?)[] Args(byte[] body, byte[] hash, int size) => [("kind", "image_attached"), ("newimg", Guid.NewGuid()), ("size", size), ("sha", hash), ("bytes", body)];

        Assert.NotNull(await AppAsync(q, Image(content), Args([.. bytes, 0], sha, bytes.Length + 1))); // 大きさの違うバイト列（octet_length の CHECK か外部キー）
        Assert.NotNull(await AppAsync(q, Image(content), Args(Issue546ImageSamples.Jpeg(), sha, Issue546ImageSamples.Jpeg().Length))); // ハッシュの違うバイト列
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await AppAsync(q, Image(""), Args(bytes, sha, bytes.Length))); // 中身の行がない（コミットで拒む）
        Assert.Null(await AppAsync(q, Image(content), Args(bytes, sha, bytes.Length)));
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI05_change_numbers_cannot_skip_repeat_or_be_pointed_to_by_a_row_of_another_kind()
    {
        var q = await OneAsync();
        const string skip = "INSERT INTO reception.questionnaire_change (tenant_id, questionnaire_id, change_number, previous_change_number, kind, changed_by) VALUES (@t, @q, @next + 1, @n, 'entry_saved', @by);";
        const string repeat = "INSERT INTO reception.questionnaire_change (tenant_id, questionnaire_id, change_number, previous_change_number, kind, changed_by) VALUES (@t, @q, @n, @n - 1, 'entry_saved', @by);";
        const string firstNotLinked = "INSERT INTO reception.questionnaire (id, tenant_id, created_by, create_request_id) VALUES (@nq, @t, @by, gen_random_uuid()); INSERT INTO reception.questionnaire_change (tenant_id, questionnaire_id, change_number, previous_change_number, kind, changed_by) VALUES (@t, @nq, 1, NULL, 'entry_saved', @by);";
        // 入力の版が「画像の添付」の変更を指す
        const string wrongKind = NextChange + """
            INSERT INTO reception.questionnaire_entry_version (id, tenant_id, questionnaire_id, version_number, previous_version_number, change_number, change_kind, free_text, entered_by, request_id)
            VALUES (gen_random_uuid(), @t, @q, 1, NULL, @next, 'entry_saved', '架空', @by, gen_random_uuid());
            """;
        Assert.NotNull(await AppAsync(q, skip));
        Assert.NotNull(await AppAsync(q, repeat));
        Assert.NotNull(await AppAsync(q, firstNotLinked, ("nq", Guid.NewGuid())));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await AppAsync(q, wrongKind, ("kind", "image_attached")));
        Assert.Null(await AppAsync(q, wrongKind + "UPDATE reception.questionnaire_state SET last_change_number = @next WHERE questionnaire_id = @q;", ("kind", "entry_saved")));
    }

    [Fact]
    [Trait("Req", "REQ-102-2")]
    public async Task QI05_answers_must_match_their_items_kind_and_null_presence_or_text_is_refused()
    {
        var q = await OneAsync();
        var w = q.W;
        string Answer(string item, string kind, string presence, string text) => NextChange + $"""
            INSERT INTO reception.questionnaire_entry_version (id, tenant_id, questionnaire_id, version_number, previous_version_number, change_number, change_kind, entered_by, request_id)
            VALUES (@v, @t, @q, 1, NULL, @next, 'entry_saved', @by, gen_random_uuid());
            INSERT INTO reception.questionnaire_answer (id, tenant_id, entry_version_id, item_id, item_kind, item_name, presence, text)
            VALUES (gen_random_uuid(), @t, @v, '{item}', '{kind}', '架空の項目', {presence}, {text});
            UPDATE reception.questionnaire_state SET last_change_number = @next WHERE questionnaire_id = @q;
            """;
        (string, object?)[] Args() => [("kind", "entry_saved"), ("v", Guid.NewGuid())];
        var allergies = w.Item["allergies"];
        var onset = w.Item["onset"];
        Assert.NotNull(await AppAsync(q, Answer(allergies, "presence", "NULL", "NULL"), Args())); // presence が NULL の presence の答え
        Assert.NotNull(await AppAsync(q, Answer(onset, "text", "NULL", "NULL"), Args())); // text が NULL の text の答え
        Assert.NotNull(await AppAsync(q, Answer(onset, "text", "'yes'", "'架空'"), Args())); // text の答えに presence
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await AppAsync(q, Answer(onset, "presence", "'yes'", "NULL"), Args())); // 答えの形の違う項目
        Assert.NotNull(await AppAsync(q, Answer(allergies, "presence", "'maybe'", "NULL"), Args()));
        Assert.Null(await AppAsync(q, Answer(allergies, "presence", "'no'", "NULL"), Args()));
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI05_removal_reason_and_disposition_combinations_outside_the_rule_are_refused()
    {
        var q = await OneAsync();
        var sha = (await HashesAsync(q.Image)).Sha;
        string Removal(string reasonKind, string reason, string disposition) => NextChange + $"""
            INSERT INTO reception.questionnaire_image_removal (id, tenant_id, image_id, questionnaire_id, image_sha256, change_number, change_kind, reason_kind, reason, disposition, removed_by, request_id)
            VALUES (gen_random_uuid(), @t, @img, @q, @sha, @next, 'image_removed', {reasonKind}, {reason}, {disposition}, @by, gen_random_uuid());
            UPDATE reception.questionnaire_state SET last_change_number = @next WHERE questionnaire_id = @q;
            """;
        (string, object?)[] Args() => [("kind", "image_removed"), ("sha", sha)];
        Assert.NotNull(await AppAsync(q, Removal("NULL", "NULL", "NULL"), Args()));
        Assert.NotNull(await AppAsync(q, Removal("'wrong_patient'", "NULL", "NULL"), Args()));
        Assert.NotNull(await AppAsync(q, Removal("'unreadable'", "NULL", "'set_aside'"), Args()));
        Assert.NotNull(await AppAsync(q, Removal("'other'", "NULL", "NULL"), Args()));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await AppAsync(q, Removal("'duplicate'", "NULL", "NULL"), [("kind", "image_removed"), ("sha", new byte[32])])); // 画像と違うハッシュ
        Assert.Null(await AppAsync(q, Removal("'wrong_patient'", "NULL", "'awaiting_transfer'"), Args()));
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI05_a_transferred_image_must_come_from_a_wrong_patient_removal_with_the_same_hash_and_only_once()
    {
        var q = await OneAsync();
        var w = q.W;
        // P1 の画像（unreadable）と P1 の画像（wrong_patient）を用意する
        var (misfiled, n) = await AttachOkAsync(w.Clerk, q.Id, w.P1, q.Change, Issue546ImageSamples.Png());
        n = await RemoveOkAsync(w.Clerk, q.Id, misfiled, w.P1, n, "wrong_patient");
        await RemoveOkAsync(w.Clerk, q.Id, q.Image, w.P1, n, "unreadable");
        var q2 = await CreateQOkAsync(w.Clerk, w.P2);
        var target = new Q(w, q2, q.Image, 1);

        async Task<string?> TransferAsync(string fromImage, string? reason, byte[]? shaOverride = null)
        {
            var (sha, original) = await HashesAsync(fromImage);
            var bytes = await StoredBytesAsync(fromImage);
            var useSha = shaOverride ?? sha;
            var reasonSql = reason is null ? "NULL" : $"'{reason}'";
            return await AppAsync(target, NextChange + $"""
                INSERT INTO reception.questionnaire_image (id, tenant_id, questionnaire_id, change_number, change_kind, kind, media_type, byte_size, width, height, orientation, sha256, original_sha256,
                  transferred_from_image_id, transferred_from_reason, attached_by, request_id)
                VALUES (@ni, @t, @q, @next, 'image_attached', 'questionnaire', (SELECT media_type FROM reception.questionnaire_image WHERE id = @from), @size,
                  (SELECT width FROM reception.questionnaire_image WHERE id = @from), (SELECT height FROM reception.questionnaire_image WHERE id = @from), 1, @sha, @orig, @from, {reasonSql}, @by, gen_random_uuid());
                INSERT INTO reception.questionnaire_image_content (tenant_id, image_id, byte_size, sha256, content) VALUES (@t, @ni, @size, @sha, @bytes);
                UPDATE reception.questionnaire_state SET last_change_number = @next WHERE questionnaire_id = @q;
                """, ("kind", "image_attached"), ("ni", Guid.NewGuid()), ("from", Guid.Parse(fromImage)), ("size", bytes.Length), ("sha", useSha), ("orig", original), ("bytes", bytes));
        }

        Assert.NotNull(await TransferAsync(misfiled, null)); // 元の画像だけあって理由がない
        Assert.NotNull(await TransferAsync(q.Image, "wrong_patient")); // unreadable で取り除いた画像を元にする
        Assert.NotNull(await TransferAsync(misfiled, "wrong_patient", Sha256(Issue546ImageSamples.Jpeg()))); // ハッシュの違う画像
        Assert.Null(await TransferAsync(misfiled, "wrong_patient"));
        target = target with { Change = 2 };
        Assert.Equal(PostgresErrorCodes.UniqueViolation, await TransferAsync(misfiled, "wrong_patient")); // 同じ元からの2つ目
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI05_a_confirmation_of_an_unlinked_link_and_a_second_link_without_unlinking_the_first_are_refused()
    {
        var q = await OneAsync();
        var linkId = (Guid)(await ScalarAdminAsync("SELECT id FROM reception.questionnaire_link WHERE questionnaire_id = @q", ("q", Guid.Parse(q.Id))))!;
        const string confirm = "INSERT INTO reception.questionnaire_confirmation (id, tenant_id, questionnaire_id, link_id, encounter_id, patient_id, confirmed_through_change_number, confirmed_profession, confirmed_by, request_id) VALUES (gen_random_uuid(), @t, @q, @l, @e, @p, @n, 'clerk', @by, gen_random_uuid());";
        const string secondLink = NextChange + "INSERT INTO reception.questionnaire_link (id, tenant_id, questionnaire_id, link_number, change_number, change_kind, encounter_id, patient_id, linked_by, request_id) VALUES (gen_random_uuid(), @t, @q, 2, @next, 'linked', @e, @p, @by, gen_random_uuid()); UPDATE reception.questionnaire_state SET last_change_number = @next WHERE questionnaire_id = @q;";
        Assert.NotNull(await AppAsync(q, secondLink, ("kind", "linked")));
        Assert.NotNull(await AppAsync(q, confirm.Replace("@n,", "0,", StringComparison.Ordinal), ("l", linkId))); // 結び付けより前の番号
        Assert.NotNull(await AppAsync(q, confirm.Replace("'clerk'", "'dietitian'", StringComparison.Ordinal), ("l", linkId)));
        Assert.Null(await AppAsync(q, confirm, ("l", linkId)));

        await UnlinkOkAsync(q.W.Clerk, q.Id, q.W.P1, q.Change);
        Assert.NotNull(await AppAsync(q, confirm, ("l", linkId))); // 取り消した結び付けへの確かめ
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI05_updates_and_deletes_are_refused_except_state_plus_one_and_item_name_order_active_revision()
    {
        var q = await OneAsync();
        foreach (var table in QuestionnaireTables.Except(["questionnaire_state", "questionnaire_item"]))
        {
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppAsync(q, $"UPDATE reception.{table} SET tenant_id = tenant_id WHERE tenant_id = @t;"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppAsync(q, $"DELETE FROM reception.{table} WHERE tenant_id = @t;"));
        }

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppAsync(q, "DELETE FROM reception.questionnaire_state WHERE tenant_id = @t;"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppAsync(q, "DELETE FROM reception.questionnaire_item WHERE tenant_id = @t;"));
        Assert.NotNull(await AppAsync(q, "UPDATE reception.questionnaire_state SET last_change_number = 1 WHERE questionnaire_id = @q;")); // 戻す
        Assert.NotNull(await AppAsync(q, "UPDATE reception.questionnaire_item SET kind = 'presence' WHERE tenant_id = @t AND standard_kind = 'onset';"));
        Assert.NotNull(await AppAsync(q, "UPDATE reception.questionnaire_item SET code = 'x' WHERE tenant_id = @t AND standard_kind = 'onset';"));
        Assert.Null(await AppAsync(q, "UPDATE reception.questionnaire_item SET name = '架空の名前', revision = revision + 1 WHERE tenant_id = @t AND standard_kind = 'onset';"));
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(q.W.Physician, q.W.P1.EncounterId, q.W.P1.PatientId)).StatusCode);
    }
}
