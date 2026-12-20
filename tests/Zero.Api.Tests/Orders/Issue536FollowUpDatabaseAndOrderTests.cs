using System.Globalization;
using System.Net;
using System.Text;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 対応の表の DB での最後の守り（LF-6・LF-10 の DB の側）と、主な防御が操作の順番を乱数（種を固定）で入れ替えても成り立つこと（LF-17。design-and-verification.md 3.5）。
/// #536、リスクA。実装より先に qa が書いた（実装前の受入テスト）。所有者の接続で、CHECK を満たす行を直接 INSERT し、トリガー（ZR007）・外部キー（23503）が拒むことを見る。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue536FollowUpDatabaseAndOrderTests : Issue536LabFollowUpTestBase
{
    private const string ForeignKey = "23503";
    private const string Check = "23514";

    private async Task<PostgresException?> TryOwnerAsync(Guid tenant, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException e)
        {
            return e;
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    private async Task AssertRejectedAsync(LfCtx f, string expected, string sql, params (string Name, object? Value)[] parameters)
    {
        var error = await TryOwnerAsync(f.S.Tenant.Id, sql, parameters);
        Assert.True(error is not null, $"拒まれなかった：{sql}");
        Assert.Equal(expected, error!.SqlState);
    }

    /// <summary>既にある指示の行を雛形に、記録の行を1つ足す（CHECK を満たす attempt・completion・retraction）。</summary>
    private const string InsertAction = """
        INSERT INTO orders.lab_followup_action (tenant_id, id, followup_id, patient_id, entry_kind, occurred_at, method, result, encounter_id, note, retracts_action_id, after_unlink, recorded_by, recorded_at, request_id)
        SELECT tenant_id, gen_random_uuid(), id, @p, @k, CASE WHEN @k = 'retraction' THEN NULL ELSE now() - interval '1 minute' END,
               CASE WHEN @k = 'retraction' THEN NULL ELSE 'phone' END, CASE WHEN @k = 'attempt' THEN 'reached' ELSE NULL END, NULL,
               CASE WHEN @k = 'retraction' THEN '架空の理由' ELSE NULL END, @x, @u, instructed_by, now(), gen_random_uuid()
        FROM orders.lab_followup WHERE id = @f
        """;

    private static (string, object?)[] ActionArgs(Guid followUp, string patient, string kind, Guid? retracts = null, bool? afterUnlink = null) =>
        [("f", followUp), ("p", Guid.Parse(patient)), ("k", kind), ("x", retracts), ("u", afterUnlink)];

    [Fact]
    [Trait("Req", "REQ-605-3")]
    [Trait("Req", "REQ-602-5")]
    [Trait("Hazard", "HZ-571")]
    [Trait("Hazard", "HZ-572")]
    public async Task LF6_db_triggers_reject_records_on_closed_withdrawn_or_unlinked_instructions_a_second_live_completion_and_after_unlink_mismatches()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "D6-1");
        var closed = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        await RecordOkAsync(q => CompleteAsync(f.Nurse, closed, f.C.P1, requestId: q));
        var withdrawn = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindGuide);
        Assert.Equal(HttpStatusCode.Created, (await WithdrawAsync(f.DoctorA, withdrawn, f.C.P1)).StatusCode);
        var live = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindClerk);
        var liveAttempt = await RecordOkAsync(q => AttemptAsync(f.Nurse, live, f.C.P1, "reached", 10, q));

        // 閉じた指示への試み・完了（完了が2つ生きる）、取り下げた指示への試み
        await AssertRejectedAsync(f, GuardSqlState, InsertAction, ActionArgs(closed, f.C.P1, "attempt"));
        await AssertRejectedAsync(f, GuardSqlState, InsertAction, ActionArgs(closed, f.C.P1, "completion"));
        await AssertRejectedAsync(f, GuardSqlState, InsertAction, ActionArgs(withdrawn, f.C.P1, "attempt"));
        // 取消のない指示に after_unlink = true の誤記の印
        await AssertRejectedAsync(f, GuardSqlState, InsertAction, ActionArgs(live, f.C.P1, "retraction", liveAttempt, true));
        // CHECK：attempt に after_unlink、retraction で after_unlink が NULL
        await AssertRejectedAsync(f, Check, InsertAction, ActionArgs(live, f.C.P1, "attempt", null, false));
        await AssertRejectedAsync(f, Check, InsertAction, ActionArgs(live, f.C.P1, "retraction", liveAttempt, null));

        // 取消の後：試み・完了・訂正の確かめ・取り込めていない訂正の確かめ・after_unlink = false の印を拒む
        await UnlinkLiveAsync(f, reportId, f.C.P1);
        await AssertRejectedAsync(f, GuardSqlState, InsertAction, ActionArgs(live, f.C.P1, "attempt"));
        await AssertRejectedAsync(f, GuardSqlState, InsertAction, ActionArgs(live, f.C.P1, "completion"));
        await AssertRejectedAsync(f, GuardSqlState, InsertAction, ActionArgs(live, f.C.P1, "retraction", liveAttempt, false));
        var correction = await ScalarAdminAsync("SELECT id FROM orders.lab_report_correction WHERE report_id = @r ORDER BY revision_no LIMIT 1", ("r", Guid.Parse(reportId)));
        if (correction is Guid correctionId)
            await AssertRejectedAsync(f, GuardSqlState, """
                INSERT INTO orders.lab_followup_correction_ack (tenant_id, followup_id, correction_id, report_id, patient_id, acked_by, acked_at, request_id)
                SELECT tenant_id, id, @c, report_id, patient_id, instructed_by, now(), gen_random_uuid() FROM orders.lab_followup WHERE id = @f
                """, ("c", correctionId), ("f", live));
        // 取消の後の after_unlink = true の印は通る（誤りを正しい記録のまま残さない）
        Assert.Null(await TryOwnerAsync(f.S.Tenant.Id, InsertAction, ActionArgs(live, f.C.P1, "retraction", liveAttempt, true)));
    }

    [Fact]
    [Trait("Req", "CASE-03-S1")]
    [Trait("Hazard", "HZ-570")]
    public async Task LF10_db_foreign_keys_reject_instructions_and_records_whose_patient_report_link_or_review_do_not_match()
    {
        var f = await LfSetupAsync();
        var r1 = await ReviewedReportAsync(f, "D10-1");
        var r2 = await ReviewedReportAsync(f, "D10-2", person: 2);
        var id = await InstructOkAsync(f.DoctorA, r1, f.C.P1, f.KindPhone);
        const string CloneFollowUp = """
            INSERT INTO orders.lab_followup (tenant_id, id, report_id, link_id, patient_id, review_id, kind_id, memo, instructed_by, instructed_at, request_id)
            SELECT tenant_id, gen_random_uuid(), @r, @l, @p, @v, @k, NULL, instructed_by, now(), gen_random_uuid() FROM orders.lab_followup WHERE id = @f
            """;
        var link1 = await LiveLinkIdAsync(r1);
        var link2 = await LiveLinkIdAsync(r2);
        var review1 = Guid.Parse(await LatestReviewIdAsync(r1));
        var review2 = Guid.Parse(await LatestReviewIdAsync(r2));
        // 結び付けと違う患者
        await AssertRejectedAsync(f, ForeignKey, CloneFollowUp, ("r", Guid.Parse(r1)), ("l", link1), ("p", Guid.Parse(f.C.P2)), ("v", review1), ("k", f.KindGuide), ("f", id));
        // 結び付けと違う報告
        await AssertRejectedAsync(f, ForeignKey, CloneFollowUp, ("r", Guid.Parse(r2)), ("l", link1), ("p", Guid.Parse(f.C.P1)), ("v", review1), ("k", f.KindGuide), ("f", id));
        // 別の結び付けの確認を根拠にする
        await AssertRejectedAsync(f, ForeignKey, CloneFollowUp, ("r", Guid.Parse(r1)), ("l", link1), ("p", Guid.Parse(f.C.P1)), ("v", review2), ("k", f.KindGuide), ("f", id));
        Assert.NotEqual(link1, link2);
        // 指示と違う患者の記録・取り下げ
        await AssertRejectedAsync(f, ForeignKey, InsertAction, ActionArgs(id, f.C.P2, "attempt"));
        await AssertRejectedAsync(f, ForeignKey, """
            INSERT INTO orders.lab_followup_withdrawal (tenant_id, followup_id, patient_id, reason, withdrawn_by, withdrawn_at, request_id)
            SELECT tenant_id, id, @p, '架空の理由', instructed_by, now(), gen_random_uuid() FROM orders.lab_followup WHERE id = @f
            """, ("p", Guid.Parse(f.C.P2)), ("f", id));
        // 取り消されていない結び付けを指す取消の確かめ
        await AssertRejectedAsync(f, ForeignKey, """
            INSERT INTO orders.lab_followup_unlink_ack (tenant_id, followup_id, link_id, patient_id, note, acked_by, acked_at, request_id)
            SELECT tenant_id, id, link_id, patient_id, NULL, instructed_by, now(), gen_random_uuid() FROM orders.lab_followup WHERE id = @f
            """, ("f", id));
    }

    // ---------- LF-17 ----------

    private enum Op
    {
        Instruct, AttemptReached, AttemptNotReached, Complete, RetractLast, Withdraw, ImportCorrection, ImportIdentityBlocked,
        ReReview, AckCorrection, AckBlocked, Unlink, Relink, WrongPatient, AckUnlink,
    }

    [Theory]
    [Trait("Req", "REQ-605-3")]
    [Trait("Req", "REQ-602-5")]
    [Trait("Req", "REQ-604-6")]
    [Trait("Hazard", "HZ-570")]
    [Trait("Hazard", "HZ-571")]
    [Trait("Hazard", "HZ-572")]
    [Trait("Hazard", "HZ-573")]
    [Trait("Hazard", "HZ-579")]
    [Trait("Hazard", "HZ-528")]
    [InlineData(536)]
    [InlineData(5361)]
    [InlineData(53611)]
    public async Task LF17_follow_up_defences_hold_in_any_order_of_instruct_record_correct_review_ack_unlink_and_relink(int seed)
    {
        var f = await LfSetupAsync();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var y = Yesterday(f.C);
        var reports = new List<(string Accession, string ReportId, int FilePerson)>();
        for (var i = 0; i < 2; i++)
        {
            var acc = $"OF{i}";
            var reportId = await ManualLinkedReportAsync(f.V, acc);
            await ReviewCurrentOkAsync(f.DoctorA, reportId, f.C.P1);
            reports.Add((acc, reportId, 1));
        }

        var followUps = new List<(Guid Id, string ReportId)>();
        var contactedAtUnlink = new HashSet<Guid>(); // 取消の時点で患者に伝えていた指示（S3）
        var recordsAtUnlink = new Dictionary<Guid, long>(); // 取消の時点の試み・完了の数
        var acked = new HashSet<Guid>();
        var value = 0;
        try
        {
            for (var step = 0; step < 40; step++)
            {
                var op = followUps.Count == 0 ? Op.Instruct : Enum.GetValues<Op>()[random.Next(Enum.GetValues<Op>().Length)];
                var pickReport = reports[random.Next(reports.Count)];
                var pick = followUps.Count == 0 ? default : followUps[random.Next(followUps.Count)];
                var pickPatient = pick.Id == Guid.Empty ? f.C.P1 : await FollowUpPatientAsync(pick.Id);
                log.AppendLine(CultureInfo.InvariantCulture, $"{step}: {op} {pickReport.Accession} {(pick.Id == Guid.Empty ? "-" : followUps.IndexOf(pick).ToString(CultureInfo.InvariantCulture))}");
                var at = 60 - step; // 試みの日時は手順ごとに新しくする
                switch (op)
                {
                    case Op.Instruct:
                    {
                        var live = await LivePatientAsync(pickReport.ReportId);
                        if (live is null) break;
                        var q = Guid.NewGuid();
                        var kinds = new[] { f.KindPhone, f.KindGuide, f.KindClerk, f.KindExplain };
                        var r = await InstructCurrentAsync(random.Next(2) == 0 ? f.DoctorA : f.DoctorC, pickReport.ReportId, live, kinds[random.Next(kinds.Length)], requestId: q);
                        if (r.StatusCode == HttpStatusCode.Created) followUps.Add((await FollowUpIdByRequestAsync(q), pickReport.ReportId));
                        else Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
                        break;
                    }

                    case Op.AttemptReached:
                    case Op.AttemptNotReached:
                        AssertStatusIn(await AttemptAsync(f.Nurse, pick.Id, pickPatient, op == Op.AttemptReached ? "reached" : "not_reached", at), HttpStatusCode.Created, HttpStatusCode.Conflict);
                        break;
                    case Op.Complete:
                    {
                        // S2・S4：完了を書いてよいのは、報告が確認済みで、訂正の印がなく、識別の欄の違う拒否がないときだけ
                        var d = await FollowUpDetailOkAsync(f.Nurse, pickPatient, pick.Id);
                        var r = await CompleteAsync(f.Nurse, pick.Id, pickPatient, minutesAgo: at);
                        if (r.StatusCode == HttpStatusCode.Created)
                        {
                            Assert.Null(d["correctionMark"]);
                            Assert.Equal(Reviewed, (string?)d["reportReviewState"]);
                            Assert.True(d["blockedCorrection"] is null || (!(bool)d["blockedCorrection"]!["identitySuspect"]! && (bool)d["blockedCorrection"]!["acknowledged"]!));
                        }
                        else
                        {
                            Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
                        }

                        break;
                    }

                    case Op.RetractLast:
                    {
                        var last = (Guid?)await ScalarAdminAsync("""
                            SELECT a.id FROM orders.lab_followup_action a WHERE a.followup_id = @f AND a.entry_kind <> 'retraction'
                              AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action x WHERE x.tenant_id = a.tenant_id AND x.retracts_action_id = a.id)
                            ORDER BY a.recorded_at DESC LIMIT 1
                            """, ("f", pick.Id));
                        if (last is Guid actionId) AssertStatusIn(await RetractAsync(f.DoctorA, pick.Id, pickPatient, actionId), HttpStatusCode.Created, HttpStatusCode.Conflict);
                        break;
                    }

                    case Op.Withdraw:
                        AssertStatusIn(await WithdrawAsync(f.DoctorA, pick.Id, pickPatient), HttpStatusCode.Created, HttpStatusCode.Conflict);
                        break;
                    case Op.ImportCorrection:
                        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, pickReport.Accession, pickReport.FilePerson, collected: y, reported: f.C.Today, viaOrder: false,
                            hba1c: string.Create(CultureInfo.InvariantCulture, $"{8 + (++value % 50) / 10m:0.0}"))));
                        break;
                    case Op.ImportIdentityBlocked:
                        Assert.Equal("report-identity-changed", CodeOf(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, pickReport.Accession, pickReport.FilePerson, collected: y, reported: f.C.Today,
                            viaOrder: false, number: f.C.N2, hba1c: string.Create(CultureInfo.InvariantCulture, $"{9 + (++value % 50) / 10m:0.0}"))))));
                        break;
                    case Op.ReReview:
                    {
                        var live = await LivePatientAsync(pickReport.ReportId);
                        if (live is not null) AssertStatusIn(await ReviewCurrentAsync(f.DoctorB, pickReport.ReportId, live), HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.Conflict);
                        break;
                    }

                    case Op.AckCorrection:
                        AssertStatusIn(await CorrectionAckAsync(f.DoctorA, pick.Id, pickPatient, pick.ReportId), HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.Conflict);
                        break;
                    case Op.AckBlocked:
                        AssertStatusIn(await FollowUpBlockedAckAsync(f.DoctorA, pick.Id, pickPatient, pick.ReportId), HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.Conflict);
                        break;
                    case Op.Unlink:
                    {
                        var live = await LivePatientAsync(pickReport.ReportId);
                        if (live is null) break;
                        foreach (var fu in followUps.Where(x => x.ReportId == pickReport.ReportId && !recordsAtUnlink.ContainsKey(x.Id)).ToArray())
                        {
                            recordsAtUnlink[fu.Id] = await CountAsync("SELECT count(*) FROM orders.lab_followup_action WHERE followup_id = @f AND entry_kind IN ('attempt', 'completion')", ("f", fu.Id));
                            if (await CountAsync("""
                                SELECT count(*) FROM orders.lab_followup_action a WHERE a.followup_id = @f
                                  AND (a.entry_kind = 'completion' OR (a.entry_kind = 'attempt' AND a.result = 'reached'))
                                  AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action x WHERE x.tenant_id = a.tenant_id AND x.retracts_action_id = a.id)
                                """, ("f", fu.Id)) > 0) contactedAtUnlink.Add(fu.Id);
                        }

                        await UnlinkLiveAsync(f, pickReport.ReportId, live);
                        break;
                    }

                    case Op.Relink:
                        if (await LivePatientAsync(pickReport.ReportId) is null) await RelinkAsync(f, pickReport.ReportId, random.Next(2) == 0 ? f.C.P1 : f.C.P2);
                        break;
                    case Op.WrongPatient:
                    {
                        var before = await LfRowsAsync(f.S.Tenant);
                        var wrong = pickPatient == f.C.P1 ? f.C.P2 : f.C.P1;
                        await AssertProblemAsync(await AttemptAsync(f.Nurse, pick.Id, wrong, "reached", at), HttpStatusCode.Conflict, "lab-result-context-mismatch");
                        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));
                        break;
                    }

                    case Op.AckUnlink:
                        if (recordsAtUnlink.ContainsKey(pick.Id) && (await FollowUpUnlinkAckAsync(f.DoctorA, pick.Id, pickPatient)).IsSuccessStatusCode) acked.Add(pick.Id);
                        break;
                }

                // 不変条件（操作ごと）
                Assert.Equal(0, await CountAsync("""
                    SELECT count(*) FROM orders.lab_followup x JOIN orders.lab_result_link l ON l.tenant_id = x.tenant_id AND l.id = x.link_id
                    WHERE x.tenant_id = @t AND (l.patient_id <> x.patient_id OR l.report_id <> x.report_id)
                    """, ("t", f.S.Tenant.Id)));
                Assert.Equal(0, await CountAsync("""
                    SELECT count(*) FROM orders.lab_followup_action a JOIN orders.lab_followup x ON x.tenant_id = a.tenant_id AND x.id = a.followup_id
                    WHERE a.tenant_id = @t AND a.patient_id <> x.patient_id
                    """, ("t", f.S.Tenant.Id)));
                Assert.Equal(0, await CountAsync("""
                    SELECT count(*) FROM (SELECT a.followup_id FROM orders.lab_followup_action a WHERE a.tenant_id = @t AND a.entry_kind = 'completion'
                      AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action x WHERE x.tenant_id = a.tenant_id AND x.retracts_action_id = a.id)
                      GROUP BY a.followup_id HAVING count(*) > 1) z
                    """, ("t", f.S.Tenant.Id)));
                foreach (var (id, reportId) in followUps)
                {
                    var patient = await FollowUpPatientAsync(id);
                    var detailResponse = await FollowUpDetailRawAsync(f.Nurse, patient, id);
                    Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
                    var detailRaw = await RawAsync(detailResponse);
                    var detail = (await JsonOf(await FollowUpDetailRawAsync(f.Nurse, patient, id)))!;
                    Assert.Equal(await ExpectedStateAsync(id), (string)detail["state"]!); // 状態は 6.1 の表と1つだけ一致する
                    if (recordsAtUnlink.TryGetValue(id, out var n))
                    {
                        // 取り消された結び付けの指示：取消の後の試み・完了がなく、印・確認の状態・値がない（S1）
                        Assert.Equal(n, await CountAsync("SELECT count(*) FROM orders.lab_followup_action WHERE followup_id = @f AND entry_kind IN ('attempt', 'completion')", ("f", id)));
                        Assert.Null(detail["correctionMark"]);
                        Assert.Null(detail["blockedCorrection"]);
                        Assert.Null(detail["reportReviewState"]);
                        foreach (var rid in await AllResultIdsAsync(reportId)) Assert.DoesNotContain(rid, detailRaw);
                        // 取消の時点で伝えていた指示は、確かめるまで知らせに contactedPatient = true で出続ける（S3）
                        if (contactedAtUnlink.Contains(id))
                        {
                            Assert.True((bool)detail["contactedPatient"]!);
                            if (!acked.Contains(id))
                            {
                                var notices = Items(await ListOkAsync(f.DoctorA, "all"), "unlinkNotices");
                                Assert.True(notices.Any(x => (string)x["followUpId"]! == id.ToString() && (bool)x["contactedPatient"]!), "取消の時点で伝えていた指示の知らせがない");
                            }
                        }
                    }
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{e.Message}\n{log}");
        }
    }

    private async Task<string> FollowUpPatientAsync(Guid followUpId) =>
        ((Guid)(await ScalarAdminAsync("SELECT patient_id FROM orders.lab_followup WHERE id = @f", ("f", followUpId)))!).ToString();

    private async Task<string?> LivePatientAsync(string reportId) =>
        ((Guid?)await ScalarAdminAsync("""
            SELECT l.patient_id FROM orders.lab_result_link l
            WHERE l.report_id = @r AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            """, ("r", Guid.Parse(reportId))))?.ToString();
}
