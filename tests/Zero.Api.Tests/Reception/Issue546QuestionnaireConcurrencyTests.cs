using System.Net;
using System.Text.Json.Nodes;

using Npgsql;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診の同時の試験（#546。設計メモ docs/specs/questionnaire-intake.md 16節の12、HZ-611・HZ-623）。
/// 時間に頼らず順番を固定する：管理用の接続がロックを持ち、要求がそのロックを待ち始めたことを pg_blocking_pids で確かめてから、次の書き込みをコミットする。
/// サーバー側の lock_timeout（5秒）があるので、ロックを持つ間にする操作は1つだけにする。出てくる患者・画像はすべて架空。
/// </summary>
[Trait("Issue", "546")]
public sealed class Issue546QuestionnaireConcurrencyTests : Issue546QuestionnaireTestBase
{
    // ---- HZ-611：診察の開始・記録の確定と、問診の変更が同時に来る ----

    [Theory]
    [InlineData("entry", "in_examination", "after-examination-started")]
    [InlineData("image", "in_examination", "after-examination-started")]
    [InlineData("first-image", "in_examination", "after-examination-started")]
    [InlineData("entry", "examination_finished", "after-examination-finished")]
    [InlineData("image", "examination_finished", "after-examination-finished")]
    [Trait("Req", "REQ-102")]
    [Trait("Hazard", "HZ-611")]
    public async Task HZ611_a_change_that_began_before_the_transition_but_committed_after_it_is_marked_as_after_it(string write, string transition, string expected)
    {
        var w = await WorldAsync();
        var q = write == "first-image" ? null : await CreateQOkAsync(w.Clerk, w.P1);
        if (transition == "examination_finished")
        {
            var started = await w.Physician.PostAsync($"{Enc}/{w.P1.EncounterId}/start-examination", new JsonObject { ["patientId"] = w.P1.PatientId });
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        }

        await using var holder = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await holder.OpenAsync(Ct);
        await using var tx = await holder.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand("SELECT status FROM reception.encounter_state WHERE encounter_id = @e FOR UPDATE", holder, tx))
        {
            hold.Parameters.AddWithValue("e", Guid.Parse(w.P1.EncounterId));
            Assert.NotNull(await hold.ExecuteScalarAsync(Ct));
        }

        // 問診の書き込みを先に始め、受付の行のロックで待たせる（この要求のトランザクションの now() は、下の遷移の時刻より前になる）
        var sending = write switch
        {
            "entry" => EntryAsync(w.Clerk, q!, w.P1.PatientId, w.P1.EncounterId, 1, null, [Answer(w.Item["allergies"], "yes", "架空の薬A")]),
            "image" => AttachAsync(w.Clerk, q!, w.P1.PatientId, w.P1.EncounterId, 1, Issue546ImageSamples.Jpeg()),
            _ => w.Clerk.SendAsync(HttpMethod.Post, $"{Enc}/{w.P1.EncounterId}/questionnaires/images?patientId={w.P1.PatientId}&kind=questionnaire&requestId={Guid.NewGuid()}",
                Raw(Issue546ImageSamples.Jpeg(), "image/jpeg")),
        };
        await WaitUntilBlockedByAsync(holder, sending);

        // 待たせている間に、受付の遷移を先にコミットする（診察の開始・記録の確定が先に終わった順番）。時刻は、この文を実行した時刻にする
        await using (var move = new NpgsqlCommand("""
            WITH last AS (SELECT sequence, to_status FROM reception.encounter_status_change WHERE tenant_id = @t AND encounter_id = @e ORDER BY sequence DESC LIMIT 1),
            ins AS (
              INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, source_id, changed_at, changed_by)
              SELECT gen_random_uuid(), @t, @e, sequence + 1, to_status, @to, @cause, NULL, @source, clock_timestamp(), @by FROM last
              RETURNING sequence, changed_at)
            UPDATE reception.encounter_state st SET status = @to, last_sequence = ins.sequence, updated_at = ins.changed_at
            FROM ins WHERE st.tenant_id = @t AND st.encounter_id = @e
            """, holder, tx))
        {
            var finalizing = transition == "examination_finished";
            move.Parameters.AddWithValue("t", w.Tenant.Id);
            move.Parameters.AddWithValue("e", Guid.Parse(w.P1.EncounterId));
            move.Parameters.AddWithValue("to", transition);
            move.Parameters.AddWithValue("cause", finalizing ? "record_finalized" : "examination_started");
            move.Parameters.Add(new NpgsqlParameter("source", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = finalizing ? Guid.NewGuid() : DBNull.Value });
            move.Parameters.AddWithValue("by", w.S.PhysicianStaff.StaffId);
            Assert.Equal(1, await move.ExecuteNonQueryAsync(Ct));
        }

        await tx.CommitAsync(Ct);

        var response = await sending;
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var (json, _) = await ReadOkAsync(w.Physician, w.P1);
        Assert.Equal(expected, (string?)json["questionnaire"]!["changeTiming"]);
    }

    // ---- HZ-623：読みの途中に、書き込みがコミットされる ----

    [Fact]
    [Trait("Req", "REQ-102")]
    [Trait("Hazard", "HZ-623")]
    public async Task HZ623_an_entry_committed_in_the_middle_of_the_encounter_read_does_not_appear_as_confirmed()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, 1, null, Answer(w.Item["allergies"], "yes", "架空の薬A"));
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);

        // 読みは、変更の番号を読んだ後、変更の一覧（画像の表を見る）で待つ。入力の保存は画像の表を使わないので、その間にコミットできる
        var (holder, tx) = await LockTableAsync("reception.questionnaire_image");
        await using var _ = holder;
        await using var __ = tx;
        var reading = ReadAsync(w.Physician, w.P1.EncounterId, w.P1.PatientId);
        await WaitUntilBlockedByAsync(holder, reading);
        var saved = await EntryAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, null, [Answer(w.Item["allergies"], "no")], correctionReason: CorrectionReason);
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        Assert.False(reading.IsCompleted, "読みが、書き込みのコミットより前に終わった（途中のコミットになっていない）");
        await tx.RollbackAsync(Ct);

        var response = await reading;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = (await JsonOf(response))!["questionnaire"]!;
        Assert.Equal((n, "confirmed", 1, "yes"), Summary(view));
        Assert.Equal("entry_saved", (string?)view["lastChangeKind"]);

        // 次の読みでは、番号・状態・版がそろって新しくなる
        var next = (await ReadOkAsync(w.Physician, w.P1)).Json["questionnaire"]!;
        Assert.Equal((n + 1, "changed-after-confirmation", 2, "no"), Summary(next));
    }

    [Fact]
    [Trait("Req", "REQ-102")]
    [Trait("Hazard", "HZ-623")]
    public async Task HZ623_an_image_committed_in_the_middle_of_the_history_read_does_not_appear_in_that_history()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, 1, null, Answer(w.Item["allergies"], "yes"));

        // 履歴は、変更と版を読んだ後、答えの表で待つ。画像の添付は答えの表を使わないので、その間にコミットできる
        var (holder, tx) = await LockTableAsync("reception.questionnaire_answer");
        await using var _ = holder;
        await using var __ = tx;
        var reading = HistoryAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId);
        await WaitUntilBlockedByAsync(holder, reading);
        await AttachOkAsync(w.Clerk, q, w.P1, n);
        Assert.False(reading.IsCompleted, "履歴の読みが、添付のコミットより前に終わった");
        await tx.RollbackAsync(Ct);

        var response = await reading;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var history = (await JsonOf(response))!;
        Assert.Equal(n, (int)history["changeNumber"]!);
        Assert.Equal([1, 2], history["changes"]!.AsArray().Select(c => (int)c!["changeNumber"]!));
        Assert.Empty(history["images"]!.AsArray());
    }

    // ---- HZ-605・HZ-623：読みの途中に「取消 → 別の患者への結び付け直し → 入力」が全部コミットされる（PR #1213 のセキュリティ P1） ----

    [Theory]
    [InlineData("questionnaire")]
    [InlineData("questionnaire/refresh")]
    [Trait("Req", "REQ-102")]
    [Trait("Hazard", "HZ-605")]
    [Trait("Hazard", "HZ-623")]
    public async Task HZ605_the_link_and_the_change_number_are_read_together_so_an_entry_written_for_another_patient_never_appears(string route)
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, 1, null, Answer(w.Item["allergies"], "yes", "春子の架空薬A"));
        var token = (string)(await ReadOkAsync(w.Physician, w.P1)).Json["openToken"]!;

        // 変更の番号の表を丸ごとロックする：番号を結び付けと別の文で読んでいると、結び付け（P1）を読んだ後、番号を読むところで待つ
        var (holder, tx) = await LockTableAsync("reception.questionnaire_state");
        await using var _ = holder;
        await using var __ = tx;
        var path = $"{Enc}/{w.P1.EncounterId}/{route}?patientId={w.P1.PatientId}";
        var reading = route == "questionnaire" ? w.Physician.GetAsync(path) : w.Physician.SendWithHeaderAsync(HttpMethod.Get, path, null, "X-Zero-Open-Token", token);
        await WaitUntilBlockedByAsync(holder, reading);

        // その間に、P1 からの取消・P2 への結び付け直し・P2 の受付での入力が、全部コミットされる（番号の表のロックを持つ接続から直に書く）
        await using (var move = new NpgsqlCommand("""
            INSERT INTO reception.questionnaire_change (tenant_id, questionnaire_id, change_number, previous_change_number, kind, changed_by, changed_at) VALUES
              (@t, @q, @n + 1, @n, 'unlinked', @by, clock_timestamp()), (@t, @q, @n + 2, @n + 1, 'linked', @by, clock_timestamp()), (@t, @q, @n + 3, @n + 2, 'entry_saved', @by, clock_timestamp());
            INSERT INTO reception.questionnaire_unlink (id, tenant_id, link_id, questionnaire_id, encounter_id, patient_id, change_number, change_kind, reason, disposition, unlinked_by, request_id)
              SELECT gen_random_uuid(), tenant_id, id, questionnaire_id, encounter_id, patient_id, @n + 1, 'unlinked', '別の患者の受付に添付したため', 'awaiting_relink', @by, gen_random_uuid()
              FROM reception.questionnaire_link WHERE tenant_id = @t AND questionnaire_id = @q;
            INSERT INTO reception.questionnaire_link (id, tenant_id, questionnaire_id, link_number, change_number, change_kind, encounter_id, patient_id, linked_by, request_id)
              VALUES (gen_random_uuid(), @t, @q, 2, @n + 2, 'linked', @e2, @p2, @by, gen_random_uuid());
            INSERT INTO reception.questionnaire_entry_version (id, tenant_id, questionnaire_id, version_number, previous_version_number, change_number, change_kind, free_text, entered_by, request_id)
              VALUES (gen_random_uuid(), @t, @q, 2, 1, @n + 3, 'entry_saved', '栄子の架空の自由記述', @by, gen_random_uuid());
            UPDATE reception.questionnaire_state SET last_change_number = @n + 1 WHERE tenant_id = @t AND questionnaire_id = @q;
            UPDATE reception.questionnaire_state SET last_change_number = @n + 2 WHERE tenant_id = @t AND questionnaire_id = @q;
            UPDATE reception.questionnaire_state SET last_change_number = @n + 3 WHERE tenant_id = @t AND questionnaire_id = @q;
            """, holder, tx))
        {
            move.Parameters.AddWithValue("t", w.Tenant.Id);
            move.Parameters.AddWithValue("q", Guid.Parse(q));
            move.Parameters.AddWithValue("n", n);
            move.Parameters.AddWithValue("e2", Guid.Parse(w.P2.EncounterId));
            move.Parameters.AddWithValue("p2", Guid.Parse(w.P2.PatientId));
            move.Parameters.AddWithValue("by", w.NurseStaff.StaffId);
            await move.ExecuteNonQueryAsync(Ct);
        }

        Assert.False(reading.IsCompleted, "読みが、書き込みのコミットより前に終わった（途中のコミットになっていない）");
        await tx.CommitAsync(Ct);

        var response = await reading;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("栄子の架空の自由記述", raw, StringComparison.Ordinal);

        // 用意が正しいこと：P2 の受付では、書いた版が読める。P1 の受付には、もう問診がない
        Assert.Contains("栄子の架空の自由記述", (await ReadOkAsync(w.Physician, w.P2)).Raw, StringComparison.Ordinal);
        Assert.Null((await ReadOkAsync(w.Physician, w.P1)).Json["questionnaire"]);
    }

    [Fact]
    [Trait("Req", "REQ-102")]
    [Trait("Hazard", "HZ-605")]
    [Trait("Hazard", "HZ-623")]
    public async Task HZ605_a_relink_to_another_patient_committed_in_the_middle_of_the_reads_is_left_out_of_the_encounter_read_and_the_history()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, 1, null, Answer(w.Item["allergies"], "yes", "春子の架空薬A"));

        // どちらの読みも、結び付け（P1）を読んだ後、変更の一覧（画像の表を見る）で待つ
        var (holder, tx) = await LockTableAsync("reception.questionnaire_image");
        await using var _ = holder;
        await using var __ = tx;
        var reading = ReadAsync(w.Physician, w.P1.EncounterId, w.P1.PatientId);
        await WaitUntilBlockedByAsync(holder, reading);
        var history = HistoryAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId);
        await WaitUntilBlockedByAsync(holder, history, waiting: 2);

        var unlinked = await UnlinkOkAsync(w.Nurse, q, w.P1, n);
        var linked = await RelinkOkAsync(w.Nurse, w.P2, q, unlinked);
        await EntryOkAsync(w.Clerk, q, w.P2, linked, "栄子の架空の自由記述", Answer(w.Item["allergies"], "no"));
        Assert.False(reading.IsCompleted || history.IsCompleted, "読みが、書き込みのコミットより前に終わった");
        await tx.RollbackAsync(Ct);

        var response = await reading;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = (await JsonOf(response))!["questionnaire"]!;
        Assert.Equal((n, "unconfirmed", 1, "yes"), Summary(view));

        var past = await history;
        Assert.Equal(HttpStatusCode.OK, past.StatusCode);
        var raw = await past.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("栄子の架空の自由記述", raw, StringComparison.Ordinal);
        var json = JsonNode.Parse(raw)!;
        Assert.Equal(n, (int)json["changeNumber"]!);
        Assert.Equal(1, (int)Assert.Single(json["entries"]!.AsArray())!["versionNumber"]!);
        var link = Assert.Single(json["links"]!.AsArray())!;
        Assert.Equal((1, true, null), ((int)link["linkNumber"]!, (bool)link["samePatient"]!, (string?)link["unlinkedAt"]));
    }

    [Fact]
    [Trait("Req", "REQ-102")]
    [Trait("Hazard", "HZ-605")]
    public async Task HZ605_an_image_attached_for_the_new_patient_in_the_middle_of_the_unlinked_read_does_not_appear_without_an_owner()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, 1, null, Answer(w.Item["allergies"], "yes"));
        var unlinked = await UnlinkOkAsync(w.Nurse, q, w.P1, n);

        // 結び付いていないことと版を読んだ後、答えの表で待つ。結び付け直しと画像の添付は答えの表を使わない
        var (holder, tx) = await LockTableAsync("reception.questionnaire_answer");
        await using var _ = holder;
        await using var __ = tx;
        var reading = UnlinkedDetailAsync(w.Nurse, q);
        await WaitUntilBlockedByAsync(holder, reading);
        var linked = await RelinkOkAsync(w.Nurse, w.P2, q, unlinked);
        await AttachOkAsync(w.Clerk, q, w.P2, linked);
        Assert.False(reading.IsCompleted, "読みが、書き込みのコミットより前に終わった");
        await tx.RollbackAsync(Ct);

        var response = await reading;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        Assert.Equal(unlinked, (int)json["changeNumber"]!);
        Assert.Empty(json["images"]!.AsArray());
        Assert.Equal("別の患者の受付に添付したため", (string?)json["reason"]);
    }

    private static (int ChangeNumber, string? State, int Version, string? Allergies) Summary(JsonNode view) =>
        ((int)view["changeNumber"]!, (string?)view["confirmation"]!["state"], (int)view["entry"]!["versionNumber"]!, (string?)view["entry"]!["answers"]![0]!["presence"]);

    /// <summary>管理用の接続で、表を丸ごとロックしたトランザクションを始める（その表を読む文が待つ）。</summary>
    private async Task<(NpgsqlConnection Holder, NpgsqlTransaction Tx)> LockTableAsync(string table)
    {
        var holder = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await holder.OpenAsync(Ct);
        var tx = await holder.BeginTransactionAsync(Ct);
        await using var command = table switch
        {
            "reception.questionnaire_image" => new NpgsqlCommand("LOCK TABLE reception.questionnaire_image IN ACCESS EXCLUSIVE MODE", holder, tx),
            "reception.questionnaire_answer" => new NpgsqlCommand("LOCK TABLE reception.questionnaire_answer IN ACCESS EXCLUSIVE MODE", holder, tx),
            "reception.questionnaire_state" => new NpgsqlCommand("LOCK TABLE reception.questionnaire_state IN ACCESS EXCLUSIVE MODE", holder, tx),
            _ => throw new InvalidOperationException(table),
        };
        await command.ExecuteNonQueryAsync(Ct);
        return (holder, tx);
    }

    /// <summary>holder が持つロックを要求が（waiting 個）待つまで待つ（上限30秒。固定の待ちで合否を決めない）。要求が先に終われば落とす。</summary>
    private async Task WaitUntilBlockedByAsync(NpgsqlConnection holder, Task watched, int waiting = 1)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (await CountAdminAsync("SELECT count(*) FROM pg_stat_activity a WHERE a.datname = current_database() AND @p = ANY(pg_blocking_pids(a.pid))", ("p", holder.ProcessID)) < waiting)
        {
            Assert.False(watched.IsCompleted, "要求がロックを待たずに終わった");
            Assert.True(DateTime.UtcNow < until, "要求がロックを待たない");
            await Task.Delay(20, Ct);
        }
    }
}