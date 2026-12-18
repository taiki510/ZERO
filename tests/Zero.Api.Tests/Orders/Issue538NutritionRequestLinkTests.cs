using System.Net;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の記録と依頼の関係（#538）の受入試験：記録のある依頼の取消（NG-7。設計メモ 3.4・6.5、ADR-0053 の決定3）と、
/// 管理栄養士の一覧の閉じ方（NG-9。設計メモ 3.6・6.8、ADR-0053 の決定5）。実装より先に qa が書いた。
/// 同時の試験は、試験の中で受付の行のロックを持って両方の要求を待たせてから放す（ミリ秒の待ちで判定しない）。
/// </summary>
public sealed class Issue538NutritionRequestLinkTests : Issue538NutritionRecordTestBase
{
    // ---------- NG-7：生きている記録が結び付いた依頼は取消せない ----------

    [Fact]
    [Trait("Req", "M3-09")]
    public async Task NG7_a_request_with_a_live_draft_or_finalized_record_cannot_be_cancelled_and_can_after_discard_and_void()
    {
        var c = await NgSetUpAsync();
        var (requestId, versionId) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (finalized, finalizedVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, requestId, s: "架空の聞き取り：取消の本文に出ない文");
        var (draft, draftRevision) = await CreateNgOkAsync(c.Dietitian2, c.E1, c.P1, requestId);

        var refused = await CancelNrAsync(c.S.Physician, requestId, c.P1, c.E1, versionId);
        await AssertProblemAsync(refused, HttpStatusCode.Conflict, "nutrition-request-has-records");
        Assert.DoesNotContain("取消の本文に出ない文", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0, await CountNrCancellationsAsync(c.S.Tenant));

        // 確定した記録を取消しても、下書きが生きていれば取消せない
        await VoidNgOkAsync(c.Dietitian, finalized, c.P1, c.E1, finalizedVersion);
        await AssertProblemAsync(await CancelNrAsync(c.S.Physician, requestId, c.P1, c.E1, versionId), HttpStatusCode.Conflict, "nutrition-request-has-records");

        // 下書きを破棄すると取消せる
        Assert.Equal(HttpStatusCode.OK, (await DiscardNgAsync(c.Dietitian2, draft, c.P1, c.E1, 1, 1, draftRevision)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, requestId, c.P1, c.E1, versionId)).StatusCode);
        Assert.Equal(1, await CountNrCancellationsAsync(c.S.Tenant));
    }

    /// <summary>
    /// holder が持つロックを、直接か、待ち行列の前の要求を経て待っている接続が <paramref name="expected"/> 本になるまで待つ（上限15秒。固定の待ちで合否を決めない）。
    /// 2つ目の要求は holder でなく1つ目の要求の後ろで行のロックを待つことがある（pg_blocking_pids には holder でなく1つ目の要求が出る）ので、
    /// 待ちの鎖をたどって holder に行き着くものを数える。見張る要求のどれかが先に終われば、ロックを待たずに進んだので落とす。
    /// （実装前の受入テスト 26db356 は holder に直接止められたものだけを数えていて成り立たなかった。#538 の実装の PR で、テスト担当が直した）
    /// </summary>
    private async Task WaitUntilBlockedByAsync(NpgsqlConnection holder, int expected, params Task[] watched)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            var blocked = await CountAsync("""
                WITH RECURSIVE chain(pid) AS (
                    SELECT a.pid FROM pg_stat_activity a WHERE a.datname = current_database() AND @p = ANY(pg_blocking_pids(a.pid))
                    UNION
                    SELECT a.pid FROM pg_stat_activity a JOIN chain c ON c.pid = ANY(pg_blocking_pids(a.pid)) WHERE a.datname = current_database()
                )
                SELECT count(*) FROM chain
                """, ("p", holder.ProcessID));
            if (blocked >= expected) return;
            var finished = watched.FirstOrDefault(t => t.IsCompleted);
            if (finished is not null)
                throw new Xunit.Sdk.XunitException($"要求がロックを待たずに終わった（待っていたのは {blocked} 本。依頼の受付の行をロックしていない）");
            if (DateTime.UtcNow > until)
                throw new Xunit.Sdk.XunitException($"{expected} 件の要求が受付の行のロックを待っていない（待っていたのは {blocked} 本）");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>
    /// 受付の今の状態の行（reception.encounter_state。受付のロック IEncounterProgress.LockAsync が FOR UPDATE で取る行。#434 の試験と同じ）を、
    /// 管理用の接続で ID の順に FOR UPDATE で取り、トランザクションを返す（放すまで、その受付をロックする要求を待たせる）。
    /// （実装前の受入テスト 26db356 は reception.encounter の行を取っていて、要求は待たずに進んだ。#538 の実装の PR で、テスト担当が直した）
    /// </summary>
    private async Task<(NpgsqlConnection Connection, NpgsqlTransaction Tx)> HoldEncounterRowsAsync(params string[] encounterIds)
    {
        var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        var tx = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM (SELECT encounter_id FROM reception.encounter_state WHERE encounter_id = ANY(@e) ORDER BY encounter_id FOR UPDATE) x", connection, tx);
        command.Parameters.AddWithValue("e", encounterIds.Select(Guid.Parse).ToArray());
        Assert.Equal((long)encounterIds.Distinct().Count(), (long)(await command.ExecuteScalarAsync(Ct))!);
        return (connection, tx);
    }

    [Theory]
    [Trait("Req", "M3-09")]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task NG7_a_record_creation_and_a_request_cancellation_sent_together_end_with_exactly_one_of_them_and_never_a_cancelled_request_with_a_live_record(int round)
    {
        var c = await NgSetUpAsync();
        var (requestId, versionId) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var recordEncounter = await SameDayEncounterAsync(c.S, c.P1); // 記録の受付は依頼の受付と別

        var (holder, tx) = await HoldEncounterRowsAsync(c.E1);
        Task<HttpResponseMessage> create, cancel;
        await using (holder)
        {
            // round で送る順を変える（どちらが先に待ち行列に入っても成り立つ）
            if (round % 2 == 0)
            {
                create = CreateNgAsync(c.Dietitian, recordEncounter, c.P1, requestId);
                cancel = CancelNrAsync(c.S.Physician, requestId, c.P1, c.E1, versionId);
            }
            else
            {
                cancel = CancelNrAsync(c.S.Physician, requestId, c.P1, c.E1, versionId);
                create = CreateNgAsync(c.Dietitian, recordEncounter, c.P1, requestId);
            }

            await WaitUntilBlockedByAsync(holder, 2, create, cancel);
            await tx.RollbackAsync(Ct);
        }

        var created = await create;
        var cancelled = await cancel;
        if (created.StatusCode == HttpStatusCode.Created)
        {
            await AssertProblemAsync(cancelled, HttpStatusCode.Conflict, "nutrition-request-has-records");
            Assert.Equal(0, await CountNrCancellationsAsync(c.S.Tenant));
            Assert.Equal(1, await CountNgRecordsAsync(c.S.Tenant));
        }
        else
        {
            await AssertProblemAsync(created, HttpStatusCode.Conflict, "nutrition-request-cancelled");
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
            Assert.Equal(0, await CountNgRecordsAsync(c.S.Tenant));
        }

        // どちらでも「取消した依頼に生きた記録」は残らない
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM records.clinical_record r
            JOIN orders.nutrition_request_cancellation x ON x.tenant_id = r.tenant_id AND x.nutrition_request_id = r.nutrition_request_id
            WHERE r.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM records.record_voiding v WHERE v.record_id = r.id)
            """, ("t", c.S.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "M3-09")]
    public async Task NG7_two_creations_that_lock_the_same_two_encounters_in_opposite_path_order_both_succeed_without_a_deadlock()
    {
        var c = await NgSetUpAsync();
        var other = await SameDayEncounterAsync(c.S, c.P1);
        var (onE1, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：E1の依頼");
        var (onOther, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, other, "架空の目的：別の受付の依頼");

        var (holder, tx) = await HoldEncounterRowsAsync(c.E1, other);
        Task<HttpResponseMessage> x, y;
        await using (holder)
        {
            x = CreateNgAsync(c.Dietitian, other, c.P1, onE1);   // パスは other、依頼は E1
            y = CreateNgAsync(c.Dietitian2, c.E1, c.P1, onOther); // パスは E1、依頼は other
            await WaitUntilBlockedByAsync(holder, 2, x, y);
            await tx.RollbackAsync(Ct);
        }

        var results = await Task.WhenAll(x, y);
        foreach (var response in results)
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"作成が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(2, await CountNgRecordsAsync(c.S.Tenant));
    }

    // ---------- NG-9：管理栄養士の一覧の閉じ方（6.8） ----------

    [Fact]
    [Trait("Req", "M3-09")]
    [Trait("Req", "REQ-412-2")]
    public async Task NG9_an_accepted_request_without_a_finalized_record_stays_on_later_days_shows_drafting_and_leaves_after_a_finalized_record()
    {
        var c = await NgSetUpAsync();
        var today = await ServerTodayAsync(c.S.Clerk);
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);

        // (b) 受け付けた日の次の日・1週間後にも出る（記録なし）
        foreach (var day in new[] { today.AddDays(1), today.AddDays(7) })
        {
            var row = RequestRow(await WorklistOkAsync(c.Dietitian, Iso(day)), requestId);
            Assert.True(row is not null, $"{Iso(day)} の一覧に、記録のない受け付け済みの依頼がない");
            Assert.Equal("none", (string)row!["record"]!["state"]!);
            Assert.Null(row["cancellationAcknowledgement"]);
        }

        // 下書きを作ると「記録中」
        var (recordId, revision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, requestId);
        Assert.Equal("drafting", (string)RequestRow(await WorklistOkAsync(c.Dietitian, Iso(today.AddDays(1))), requestId)!["record"]!["state"]!);

        // 確定すると次の日から出ない。確定した日（今日）の一覧には「記録あり」で出る（(c)・(e)）
        revision = await SaveNgOkAsync(c.Dietitian, recordId, NgSaveBody(c.P1, c.E1, revision, await EncounterAcceptedAtAsync(c.E1)));
        await FinalizeNgOkAsync(c.Dietitian, recordId, c.P1, c.E1, revision);
        Assert.Null(RequestRow(await WorklistOkAsync(c.Dietitian, Iso(today.AddDays(1))), requestId));
        var todayRow = RequestRow(await WorklistOkAsync(c.Dietitian, Iso(today)), requestId)!;
        Assert.Equal("finalized", (string)todayRow["record"]!["state"]!);
        Assert.Equal(1, (int)todayRow["record"]!["finalizedCount"]!);
        Assert.NotNull(todayRow["record"]!["lastFinalizedAt"]);
    }

    [Fact]
    [Trait("Req", "M3-09")]
    public async Task NG9_a_request_cancelled_after_acceptance_stays_as_cancelled_on_later_days_until_a_dietitian_acknowledges_it()
    {
        var c = await NgSetUpAsync();
        var today = await ServerTodayAsync(c.S.Clerk);
        var (requestId, versionId) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (notCancelled, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：取消していない");
        var (unaccepted, unacceptedVersion) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "架空の目的：受け付けずに取消");
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, requestId, c.P1, c.E1, versionId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, unaccepted, c.P1, c.E1, unacceptedVersion)).StatusCode);

        foreach (var day in new[] { today.AddDays(1), today.AddDays(7) })
        {
            var row = RequestRow(await WorklistOkAsync(c.Dietitian, Iso(day)), requestId);
            Assert.True(row is not null, $"{Iso(day)} の一覧に、受け付けた後に取消した依頼がない");
            Assert.True((bool)row!["cancelled"]!);
            Assert.Null(row["cancellationAcknowledgement"]);
        }

        // 依頼を開くと取消と分かる（記録を書き始めない。7.6）
        var opened = await OkJsonAsync(await OpenNrAsync(c.Dietitian, requestId));
        Assert.True((bool)opened["cancelled"]!);

        // 医師の取消の確かめは 403、受け付けていない・取消していない依頼の確かめは 409
        Assert.Equal(HttpStatusCode.Forbidden, (await AckCancellationAsync(c.S.Physician, requestId, c.P1)).StatusCode);
        await AssertProblemAsync(await AckCancellationAsync(c.Dietitian, notCancelled, c.P1), HttpStatusCode.Conflict, "nutrition-request-not-cancelled-after-acceptance");
        await AssertProblemAsync(await AckCancellationAsync(c.Dietitian, unaccepted, c.P1), HttpStatusCode.Conflict, "nutrition-request-not-cancelled-after-acceptance");
        await AssertProblemAsync(await AckCancellationAsync(c.Dietitian, requestId, c.P2), HttpStatusCode.Conflict, "nutrition-request-context-mismatch");
        Assert.Equal(0, await CountCancellationAcksAsync(c.S.Tenant));

        // 受け付けていない別の管理栄養士が確かめても一覧から外れる（主キーは依頼ごと。5.5）
        Assert.Equal(HttpStatusCode.OK, (await AckCancellationAsync(c.Dietitian2, requestId, c.P1)).StatusCode);
        Assert.Null(RequestRow(await WorklistOkAsync(c.Dietitian, Iso(today.AddDays(1))), requestId));
        var opened2 = await OkJsonAsync(await OpenNrAsync(c.Dietitian, requestId));
        Assert.True((bool)opened2["cancelled"]!); // 確かめた後も開けば「取消」と読める
        Assert.NotNull(opened2["cancellationAcknowledgement"]);
        Assert.Equal(1, await CountCancellationAcksAsync(c.S.Tenant));
    }
}
