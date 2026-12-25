using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 一覧・件数を絞る SQL（LabResultStore.FollowUpFlags）と、指示ごとの状態を決める1か所（LabFollowUpState。患者ごとの読み 7.2 が使う）が、いつも同じ答えになること。
/// 記録した職員の職種は、記録した時点のものを出すこと。取消の知らせの確かめの送り直しで、残っている記録が誰のものかを返すこと
/// （docs/specs/lab-result-followups.md 6.7・7.1・6.8・7.3・7.3a。#950 の実装のPRで足した）。
/// </summary>
public sealed class Issue950FollowUpListSqlTests : Issue536LabFollowUpTestBase
{
    private static readonly string[] ClerkNames = ["clerk"];

    private static string[] RolesOf(JsonNode? staff) => staff!["roles"]!.AsArray().Select(r => (string)r!).ToArray();

    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Hazard", "HZ-572")]
    public async Task Staff_in_the_list_the_notices_and_the_detail_carry_the_role_they_had_when_they_recorded_even_after_the_role_changes()
    {
        var f = await LfSetupAsync();
        var (caller, callerStaff) = await StaffOfAsync(f.S.Tenant, Role.Nurse, 47);
        var open = await InstructOkAsync(f.DoctorA, await ReviewedReportAsync(f, "F950R-1"), f.C.P1, f.KindPhone);
        await RecordOkAsync(q => AttemptAsync(caller, open, f.C.P1, "not_reached", 30, q));
        var report = await ReviewedReportAsync(f, "F950R-2");
        var unlinked = await InstructOkAsync(f.DoctorA, report, f.C.P1, f.KindPhone);
        var wrong = await RecordOkAsync(q => AttemptAsync(caller, unlinked, f.C.P1, "reached", 30, q));
        await UnlinkLiveAsync(f, report, f.C.P1);

        // 看護師として記録した後に、医事職員に変わる。変わった後に、取消の時点の記録へ誤記の印を付ける。
        // 試験のアプリの時計は始めた時刻で止まっているので、DB の時計（記録の日時）に合わせてから変える（本番はどちらも同じ時刻）
        Clock.Advance(DateTimeOffset.UtcNow - Clock.GetUtcNow());
        // 時計を進めると、開いていたセッションは無操作で終わる。管理者と、読む看護師は、進めた後にログインする
        var (admin, _) = await StaffOfAsync(f.S.Tenant, Role.Admin, 48);
        var (nurse, _) = await StaffOfAsync(f.S.Tenant, Role.Nurse, 49);
        var change = await admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(callerStaff.StaffId), new { roles = ClerkNames, reason = "試験のため" });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        // 職種を変えると、その職員のセッションは終わる。同じ利用者でログインし直す（同じ30秒の間の確認コードは使い回せないので、次のコードで）
        var again = NewBrowser();
        // ちょうど30秒後にする。31秒後だと、今が区切りの29秒目以降のとき2つ先のコードになり、受け付けの幅（前後1つ）から外れて401になる
        using var login = await again.LoginAsync(callerStaff.User, Clock.GetUtcNow().AddSeconds(30));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        await RecordOkAsync(q => RetractAsync(again, unlinked, f.C.P1, wrong, requestId: q));

        var list = await ListOkAsync(nurse);
        var row = RowOf(list, open)!;
        Assert.Equal(PhysicianNames, RolesOf(row["instructedBy"]));
        Assert.Equal(NurseNames, RolesOf(row["lastAttempt"]!["recordedBy"]));
        var notice = Assert.Single(Items(list, "unlinkNotices"));
        Assert.Equal(ClerkNames, RolesOf(notice["unlinkedBy"]));
        var record = Assert.Single(notice["recordsAtUnlink"]!.AsArray())!;
        Assert.Equal(NurseNames, RolesOf(record["recordedBy"]));
        Assert.Equal(ClerkNames, RolesOf(record["retraction"]!["recordedBy"])); // 同じ職員でも、印を付けた時点の職種
        Assert.Equal((string)record["recordedBy"]!["staffId"]!, (string)record["retraction"]!["recordedBy"]!["staffId"]!);

        var detail = await FollowUpDetailOkAsync(nurse, f.C.P1, open);
        Assert.Equal(NurseNames, RolesOf(Assert.Single(detail["actions"]!.AsArray())!["recordedBy"]));
    }

    [Fact]
    [Trait("Req", "REQ-602-5")]
    [Trait("Hazard", "HZ-572")]
    public async Task Resending_an_unlink_ack_says_whose_record_remains_so_another_nurses_record_is_not_reported_as_mine()
    {
        var f = await LfSetupAsync();
        var (nurseB, _) = await StaffOfAsync(f.S.Tenant, Role.Nurse, 50);
        async Task<Guid> UnlinkedAsync(string accession)
        {
            var report = await ReviewedReportAsync(f, accession);
            var id = await InstructOkAsync(f.DoctorA, report, f.C.P1, f.KindPhone);
            await UnlinkLiveAsync(f, report, f.C.P1);
            return id;
        }

        async Task AckAsync(Browser by, Guid id, Guid request, string note, HttpStatusCode status, string ackedBy)
        {
            var answer = await FollowUpUnlinkAckAsync(by, id, f.C.P1, note, request);
            Assert.Equal(status, answer.StatusCode);
            Assert.Equal(ackedBy, (string)JsonNode.Parse(await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["ackedBy"]!);
        }

        async Task<long> NotesAsync(Guid id, string note) =>
            await CountAsync("SELECT count(*) FROM orders.lab_followup_unlink_ack WHERE followup_id = @f AND note = @n", ("f", id), ("n", note));

        // 自分の最初の送信が届いていた：送り直しは、この操作の記録と返す
        var (reached, requestA) = (await UnlinkedAsync("F950A-1"), Guid.NewGuid());
        await AckAsync(f.Nurse, reached, requestA, "看護師Aのメモ", HttpStatusCode.Created, "this-request");
        await AckAsync(f.Nurse, reached, requestA, "看護師Aのメモ", HttpStatusCode.OK, "this-request");
        // 同じ職員が別の窓から：自分の先の記録
        await AckAsync(f.Nurse, reached, Guid.NewGuid(), "2つ目の窓のメモ", HttpStatusCode.OK, "self-earlier");
        Assert.Equal(1, await NotesAsync(reached, "看護師Aのメモ"));

        // 最初の送信が届かず、その間に別の看護師が記録した：送り直しは、別の職員の記録と返し、メモは別の看護師のものだけが残る
        var lost = await UnlinkedAsync("F950A-2");
        await AckAsync(nurseB, lost, Guid.NewGuid(), "看護師Bのメモ", HttpStatusCode.Created, "this-request");
        await AckAsync(f.Nurse, lost, Guid.NewGuid(), "看護師Aのメモ", HttpStatusCode.OK, "other-staff");
        Assert.Equal(1, await NotesAsync(lost, "看護師Bのメモ"));
        Assert.Equal(0, await NotesAsync(lost, "看護師Aのメモ"));
    }

    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Hazard", "HZ-574")]
    [Trait("Hazard", "HZ-572")]
    public async Task Seed_951_with_corrections_rejections_retractions_and_acks_in_any_order_the_list_and_the_counts_equal_the_state_of_each_instruction()
    {
        // 主な防御の、順番を変えた確かめ（design-and-verification.md 3.5）。種 951。SQL の絞り込みと、患者ごとの読みの状態（LabFollowUpState）を操作ごとに比べる
        var random = new Random(951);
        var f = await LfSetupAsync();
        var all = new List<(string Report, string Accession, Guid Id)>();
        var actions = new List<(Guid FollowUp, Guid Action)>();
        var ops = new List<string>();
        for (var i = 0; i < 40; i++)
        {
            var op = all.Count < 3 ? 0 : random.Next(12);
            var target = all.Count == 0 ? default : all[random.Next(all.Count)];
            switch (op)
            {
                case 0 or 10:
                    var accession = $"F951S-{i}";
                    var report = await ReviewedReportAsync(f, accession);
                    all.Add((report, accession, await InstructOkAsync(f.DoctorA, report, f.C.P1, random.Next(3) == 0 ? f.KindClerk : f.KindPhone)));
                    ops.Add($"指示 {i}");
                    break;
                case 1 or 2:
                    var requestId = Guid.NewGuid();
                    var sent = op == 1
                        ? await AttemptAsync(f.DoctorA, target.Id, f.C.P1, random.Next(2) == 0 ? "reached" : "not_reached", requestId: requestId)
                        : await CompleteAsync(f.DoctorA, target.Id, f.C.P1, requestId: requestId);
                    if (sent.StatusCode == HttpStatusCode.Created)
                    {
                        actions.Add((target.Id, await ActionIdByRequestAsync(requestId)));
                    }

                    ops.Add($"{(op == 1 ? "試み" : "完了")} {sent.StatusCode}");
                    break;
                case 3:
                    ops.Add($"取り下げ {(await WithdrawAsync(f.DoctorA, target.Id, f.C.P1)).StatusCode}");
                    break;
                case 4:
                    if (await CountAsync("SELECT count(*) FROM orders.lab_result_unlink u JOIN orders.lab_result_link l ON l.tenant_id = u.tenant_id AND l.id = u.link_id WHERE l.report_id = @r",
                        ("r", Guid.Parse(target.Report))) == 0)
                    {
                        await UnlinkLiveAsync(f, target.Report, f.C.P1);
                        ops.Add("結び付けの取消");
                    }

                    break;
                case 5:
                    var unlinked = FollowUpsIn(await PatientFollowUpsOkAsync(f.DoctorA, f.C.P1)).Where(x => x["linkUnlinked"] is not null).ToList();
                    if (unlinked.Count > 0)
                    {
                        ops.Add($"知らせの確かめ {(await FollowUpUnlinkAckAsync(f.DoctorA, Guid.Parse((string)unlinked[random.Next(unlinked.Count)]["followUpId"]!), f.C.P1)).StatusCode}");
                    }

                    break;
                case 6:
                    ops.Add($"訂正 {(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, target.Accession, hba1c: $"8.{10 + i}")))).Status}");
                    break;
                case 7 or 11:
                    ops.Add($"取り込めていない訂正 {(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, target.Accession, number: f.C.N2)))).Status}");
                    break;
                case 8:
                    // 印の付いた指示から選ぶ（印のない指示を確かめても 409 になるだけで、場面が進まない）
                    var marked = FollowUpsIn(await PatientFollowUpsOkAsync(f.DoctorA, f.C.P1)).Where(x => x["correctionMark"] is not null || x["blockedCorrection"] is not null).ToList();
                    if (marked.Count > 0)
                    {
                        var x = marked[random.Next(marked.Count)];
                        var (id, of) = (Guid.Parse((string)x["followUpId"]!), (string)x["reportId"]!);
                        ops.Add($"訂正の確かめ {(await CorrectionAckAsync(f.DoctorA, id, f.C.P1, of)).StatusCode}");
                        ops.Add($"取り込めていない訂正の確かめ {(await FollowUpBlockedAckAsync(f.DoctorA, id, f.C.P1, of)).StatusCode}");
                    }

                    break;
                default:
                    if (actions.Count > 0)
                    {
                        var (followUp, action) = actions[random.Next(actions.Count)];
                        ops.Add($"誤記の印 {(await RetractAsync(f.DoctorA, followUp, f.C.P1, action)).StatusCode}");
                    }

                    break;
            }

            await AssertListsEqualStatesAsync(f, $"種 951、操作の列：{string.Join(" → ", ops)}");
        }

        // 列が場面を通っていること（印・知らせ・誤記の印のない列では、何も確かめていないのと同じ）
        foreach (var scene in new[] { "訂正の確かめ Created", "取り込めていない訂正の確かめ Created", "誤記の印 Created", "結び付けの取消", "取り下げ Created", "知らせの確かめ Created" })
        {
            Assert.True(ops.Any(o => o.StartsWith(scene, StringComparison.Ordinal)), $"「{scene}」を通っていない：{string.Join(" → ", ops)}");
        }

        Assert.True(await CountAsync("SELECT count(*) FROM orders.lab_result_import_rejection_report WHERE tenant_id = @t", ("t", f.S.Tenant.Id)) > 0);
    }

    private static async Task AssertListsEqualStatesAsync(LfCtx f, string trail)
    {
        var states = FollowUpsIn(await PatientFollowUpsOkAsync(f.DoctorA, f.C.P1)).ToList();
        static bool Marked(JsonObject x) => x["correctionMark"] is not null;
        static bool Blocked(JsonObject x) => x["blockedCorrection"] is { } b && !(bool)b["acknowledged"]!;
        static bool Doubtful(JsonObject x) => x["specimenDoubt"] is { } d && !(bool)d["confirmedByPhysician"]!; // 6.6b。ほかの報告の取消で付く（#1169）
        static bool First(JsonObject x) => Marked(x) || Blocked(x) || Doubtful(x);
        static string At(JsonObject x) => ((DateTimeOffset)x["instructedAt"]!).UtcDateTime.ToString("o");
        static bool Open(JsonObject x) => (string)x["state"]! is StatePending or StateUnreached || ((string)x["state"]! != StateWithdrawn && First(x));
        static bool Closed(JsonObject x) => (string)x["state"]! is StateCompleted or StateWithdrawn || ((string)x["state"]! == StateStopped && x["unlinkAcked"] is not null);
        static bool Notice(JsonObject x) => x["linkUnlinked"] is not null && x["unlinkAcked"] is null && ((string)x["state"]! == StateStopped || (bool)x["contactedPatient"]!);
        static string[] Ids(IEnumerable<JsonObject> rows) => rows.Select(x => (string)x["followUpId"]!).ToArray();

        foreach (var (browser, role) in new[] { (f.Nurse, "nurse"), (f.Clerk, "clerk") })
        {
            var mine = states.Where(x => (string)x["assigneeRole"]! == role).ToList();
            var open = mine.Where(Open).OrderByDescending(First).ThenBy(At, StringComparer.Ordinal).ToList();
            var list = await ListOkAsync(browser);
            Assert.True(Ids(open).SequenceEqual(Items(list).Select(i => (string)i["followUpId"]!)), trail);
            Assert.True(Ids(mine.Where(Notice)).Order(StringComparer.Ordinal).SequenceEqual(Items(list, "unlinkNotices").Select(i => (string)i["followUpId"]!).Order(StringComparer.Ordinal)), trail);
            Assert.True(((int)list["totalCount"]!, (int)list["correctionMarkCount"]!, (int)list["blockedCorrectionCount"]!, (int)list["specimenDoubtCount"]!)
                == (open.Count, open.Count(Marked), open.Count(Blocked), open.Count(Doubtful)), trail);
            var closed = await ListOkAsync(browser, include: "closed");
            Assert.True(Ids(mine.Where(Closed).OrderBy(At, StringComparer.Ordinal)).SequenceEqual(Items(closed).Select(i => (string)i["followUpId"]!)), trail);
            var count = await CountOkAsync(browser);
            Assert.True(((int)count["role"]!, (int)count["all"]!, (int)count["correctionMarks"]!, (int)count["blockedCorrections"]!, (int)count["unlinkNotices"]!)
                == (open.Count, states.Count(Open), open.Count(Marked), open.Count(Blocked), mine.Count(Notice)), trail);
        }

        Assert.True((int)(await CountOkAsync(f.DoctorA))["instructed"]! == states.Count(Open), trail); // すべて医師Aの指示
    }
}
