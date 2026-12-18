using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の記録（#538）の PR #926 の最初のレビューの直しを確かめる試験（実装者が足した。受入テストではない）。
/// - コード M1：記録の作成と依頼の受け付けが同時に送られ、受け付けが先にロックを取っても、記録の作成の時刻（created_at）は受け付けの時刻（accepted_at）
///   より前にならない（作成がやり直す。nutrition-records.md 6.1 の手順5）。前になると、取り込みの orders.nutrition_record_before_acceptance が
///   正しいデータを拒み、書き出しが戻せなくなる。
/// - コード M2・セキュリティ M1：未読の一覧は、識別情報を返すので、一覧を読んだ記録（record.nutrition_unread_viewed。患者IDなし）を1件残す（patients.md 5節）。
/// - コード R1・セキュリティ R1：既読・取消の確かめの患者の照合の 409 は、拒否の記録を残す（6.0・8節）。
/// </summary>
public sealed class Issue538NutritionReviewFixTests : Issue538NutritionRecordTestBase
{
    [Fact]
    [Trait("Req", "M3-09")]
    public async Task M1_a_record_creation_that_started_before_a_concurrent_acceptance_is_created_after_it_and_never_before_the_acceptance()
    {
        var c = await NgSetUpAsync();
        var other = await SameDayEncounterAsync(c.S, c.P1);

        // 作成は2つの受付を EncounterId の小さい順にロックする。記録の受付（パス）を小さい方、依頼の受付を大きい方にし、試験が小さい方のロックを持つ。
        // 作成は小さい方で待ち（このとき作成のトランザクションは始まっていて、created_at になる now() が決まっている）、
        // 受け付けは大きい方だけをロックするので先に終わる。放すと作成は「受け付け済み」を読む。
        var (small, large) = string.CompareOrdinal(c.E1, other) < 0 ? (c.E1, other) : (other, c.E1);
        var (requestId, versionId) = await FinalizedNrAsync(c.S.Physician, c.P1, large);

        Task<HttpResponseMessage> create;
        var holder = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await using (holder)
        {
            await holder.OpenAsync(Ct);
            var tx = await holder.BeginTransactionAsync(Ct);
            await using (var command = new NpgsqlCommand("SELECT 1 FROM reception.encounter_state WHERE encounter_id = @e FOR UPDATE", holder, tx))
            {
                command.Parameters.AddWithValue("e", Guid.Parse(small));
                Assert.NotNull(await command.ExecuteScalarAsync(Ct));
            }

            create = CreateNgAsync(c.Dietitian, small, c.P1, requestId);
            await WaitUntilBlockedAsync(holder, create);

            // 作成が待っている間に、別の管理栄養士が受け付ける（作成のトランザクションの始まりより後の時刻で記録される）
            var accepted = await AcceptNrAsync(c.Dietitian2, requestId, c.P1, versionId);
            Assert.True(accepted.StatusCode == HttpStatusCode.OK, $"受け付けが {(int)accepted.StatusCode}: {await accepted.Content.ReadAsStringAsync(Ct)}");
            Assert.False(create.IsCompleted, "作成がロックを待たずに終わった");
            await tx.RollbackAsync(Ct);
        }

        var created = await create;
        Assert.True(created.StatusCode == HttpStatusCode.Created, $"作成が {(int)created.StatusCode}: {await created.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(1, await CountNgRecordsAsync(c.S.Tenant));

        // 取り込みの規則（記録の作成の時点で受け付けてある）が、このデータで成り立つ
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM records.clinical_record r
            JOIN orders.nutrition_request_acceptance a ON a.tenant_id = r.tenant_id AND a.nutrition_request_id = r.nutrition_request_id
            WHERE r.tenant_id = @t AND a.accepted_at > r.created_at
            """, ("t", c.S.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "M3-09")]
    [Trait("Req", "REQ-702")]
    public async Task M2_reading_the_unread_list_leaves_one_list_viewed_entry_without_a_patient()
    {
        var c = await NgSetUpAsync();
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (recordId, _) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, requestId);
        var before = await UnreadViewedAsync(c.S.Tenant);

        Assert.NotNull(UnreadRow(await UnreadItemsAsync(c.S.Physician), recordId));

        Assert.Equal(before + 1, await UnreadViewedAsync(c.S.Tenant));
        Assert.Equal(0, await CountAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'record.nutrition_unread_viewed' AND patient_id IS NOT NULL",
            ("t", c.S.Tenant.Id)));

        // 読めない職種（医事職員の 403）は「読んだ」と残さない
        Assert.Equal(HttpStatusCode.Forbidden, (await UnreadAsync(c.S.Clerk)).StatusCode);
        Assert.Equal(before + 1, await UnreadViewedAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Req", "M3-09")]
    public async Task R1_marking_read_or_acknowledging_a_void_with_another_patient_leaves_a_denial_and_writes_nothing()
    {
        var c = await NgSetUpAsync();
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (recordId, versionId) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, requestId);

        var denials = await DenialsOfAsync(c.S.Tenant);
        await AssertProblemAsync(await MarkReadAsync(c.S.Physician, recordId, c.P2, versionId), HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.True(await DenialsOfAsync(c.S.Tenant) > denials, "既読の照合の 409 に拒否の記録がない");
        Assert.Equal(0, await CountReadsAsync(c.S.Tenant));

        Assert.Equal(HttpStatusCode.OK, (await MarkReadAsync(c.S.Physician, recordId, c.P1, versionId)).StatusCode);
        await VoidNgOkAsync(c.Dietitian, recordId, c.P1, c.E1, versionId);

        denials = await DenialsOfAsync(c.S.Tenant);
        await AssertProblemAsync(await AckVoidAsync(c.S.Physician, recordId, c.P2), HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.True(await DenialsOfAsync(c.S.Tenant) > denials, "取消の確かめの照合の 409 に拒否の記録がない");
        Assert.Equal(0, await CountVoidAcksAsync(c.S.Tenant));
    }

    private Task<long> UnreadViewedAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'record.nutrition_unread_viewed' AND outcome = 'succeeded'",
            ("t", tenant.Id));

    /// <summary>holder が持つロックを要求が待つまで待つ（上限15秒。固定の待ちで合否を決めない）。要求が先に終われば、ロックを待たずに進んだので落とす。</summary>
    private async Task WaitUntilBlockedAsync(NpgsqlConnection holder, Task watched)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            var blocked = await CountAsync(
                "SELECT count(*) FROM pg_stat_activity a WHERE a.datname = current_database() AND @p = ANY(pg_blocking_pids(a.pid))",
                ("p", holder.ProcessID));
            if (blocked >= 1) return;
            if (watched.IsCompleted)
                throw new Xunit.Sdk.XunitException("作成がロックを待たずに終わった（記録の受付の行をロックしていない）");
            if (DateTime.UtcNow > until)
                throw new Xunit.Sdk.XunitException("作成が記録の受付の行のロックを待っていない");
            await Task.Delay(20, Ct);
        }
    }
}
