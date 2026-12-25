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

    private static (int ChangeNumber, string? State, int Version, string? Allergies) Summary(JsonNode view) =>
        ((int)view["changeNumber"]!, (string?)view["confirmation"]!["state"], (int)view["entry"]!["versionNumber"]!, (string?)view["entry"]!["answers"]![0]!["presence"]);

    /// <summary>管理用の接続で、表を丸ごとロックしたトランザクションを始める（その表を読む文が待つ）。</summary>
    private async Task<(NpgsqlConnection Holder, NpgsqlTransaction Tx)> LockTableAsync(string table)
    {
        var holder = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await holder.OpenAsync(Ct);
        var tx = await holder.BeginTransactionAsync(Ct);
        var sql = table switch
        {
            "reception.questionnaire_image" => "LOCK TABLE reception.questionnaire_image IN ACCESS EXCLUSIVE MODE",
            "reception.questionnaire_answer" => "LOCK TABLE reception.questionnaire_answer IN ACCESS EXCLUSIVE MODE",
            _ => throw new InvalidOperationException(table),
        };
#pragma warning disable CA2100 // 上の switch の定数の文だけを流す
        await using var command = new NpgsqlCommand(sql, holder, tx);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(Ct);
        return (holder, tx);
    }

    /// <summary>holder が持つロックを要求が待つまで待つ（上限30秒。固定の待ちで合否を決めない）。要求が先に終われば落とす。</summary>
    private async Task WaitUntilBlockedByAsync(NpgsqlConnection holder, Task watched)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (await CountAdminAsync("SELECT count(*) FROM pg_stat_activity a WHERE a.datname = current_database() AND @p = ANY(pg_blocking_pids(a.pid))", ("p", holder.ProcessID)) == 0)
        {
            Assert.False(watched.IsCompleted, "要求がロックを待たずに終わった");
            Assert.True(DateTime.UtcNow < until, "要求がロックを待たない");
            await Task.Delay(20, Ct);
        }
    }
}
