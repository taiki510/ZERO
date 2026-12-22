using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 発行・再発行・交付・始末・出さないの記録・訂正・取消・日またぎの順番を入れ替えても成り立つことの受入試験（#541、リスクA。prescription-slips.md 12.1 の PS-40、design-and-verification.md 3.5）。
/// 実装より先に qa が書いた。
///
/// 同じ読みの2人の患者 P1・P1' の受付と処方に、乱数（種を固定）で選んだ操作を流し、操作ごとに次を確かめる。期待値は、管理用の接続で読んだ行から 4.3 の決まりをこの試験の中で当てて出す。
/// I1 発行は、作る直前にその処方の今の確定版を指し、取消・院内・訂正中でなく、出さないの記録がある版の最初の発行なら確かめの印つきの要求からだけ作られる。止まるべきでない発行は止まらない。
/// I2 current の紙は処方ごとに高々1枚。交付は、直前に current で訂正中でなかった紙にだけ付く。
/// I3 8.1 の紙ごとの状態と settlementRequired・newVersionPending が、4.3 の優先の順・条件と一致する。
/// I4 出さないの記録は、直前に刷り待ちだった今の確定版にだけ付く。
/// I5 今日の受付一覧の2つの印と、日をまたぐ一覧（8.3）の件が、処方ごとの印と一致する。
/// I6 相手の患者・受付を名指しした操作は 409 で、どの行も増えない。自分の操作で相手の患者の行が増えない。
/// I7 発行の送り直し（同じ requestId）が 200 で写しを返すのは、その紙が current で、処方に訂正の下書きがないときだけ。current でなければ 409 slip-not-current、current でも訂正中なら 409 correction-in-progress で、写しは返らず行も増えない。
/// 院内へ訂正した処方・取消した処方も、発行があれば 8.1 に出る（古い紙の始末を記録するため）。発行が1つもない院内・取消の処方は 8.1 に出ない。
/// 落ちたら、種と操作の列を出す（氏名などの値は出さない）。
/// </summary>
public sealed class Issue541SlipOrderIndependenceTests : Issue541SlipTestBase
{
    private enum Op
    {
        Issue, IssueCorrection, IssueCorrection2, Reissue, IssueAcknowledged, Resend, HandOver, HandOver2, Settle, Settle2, Waive, Waive2,
        StartCorrection, FinishCorrection, FinishCorrection2, DiscardCorrection, Cancel, NewPrescription,
        CrossIssue, CrossHandOver, CrossSettle, CrossWaive, NextDay,
    }

    /// <summary>今の紙を訂正中に送り直して止まった回数（空振りでないことの確かめ。試験ごとに新しいインスタンスなので0から始まる）。</summary>
    private int resentWhileCorrecting;

    private static readonly string[] SameVersionCauses = ["print_failed", "damaged", "lost"];

    /// <summary>流している処方（手元の値）。R.V は画面が見ている版（訂正を確定したら新しい版に替える）。</summary>
    private sealed class Held(RxOf r, int owner)
    {
        public RxOf R { get; set; } = r;
        public int Owner { get; } = owner;
        public Correcting? Open { get; set; }
        public (RxOf R, string? Cause, Guid RequestId, string SlipId)? LastIssue { get; set; }
    }

    private sealed record SlipRow(string Id, int Issue, int Version, bool Settled, bool Handed);

    private sealed record State(string VersionId, int Version, bool Outside, bool Cancelled, bool Correcting, List<SlipRow> Slips, HashSet<int> Waived)
    {
        /// <summary>4.3 の表を上から当てる。</summary>
        public string StatusOf(SlipRow s) =>
            s.Settled ? "settled" : Cancelled || s.Version != Version ? "outdated" : Slips.Any(x => x.Issue > s.Issue) ? "replaced" : "current";

        public bool SettlementRequired => Slips.Any(s => StatusOf(s) == "outdated");

        /// <summary>出さないの記録の条件を除いた刷り待ち（7.7 の4）。</summary>
        public bool PendingWithoutWaiver => !Cancelled && Outside && Slips.Count > 0 && Slips.MaxBy(s => s.Issue)!.Version < Version;

        public bool NewVersionPending => PendingWithoutWaiver && !Waived.Contains(Version);
    }

    [Theory]
    [Trait("Req", "REQ-511-1")]
    [Trait("Req", "REQ-511-3")]
    [Trait("Req", "REQ-511-4")]
    [Trait("Req", "REQ-511-5")]
    [Trait("Hazard", "HZ-560")]
    [Trait("Hazard", "HZ-561")]
    [Trait("Hazard", "HZ-562")]
    [InlineData(1245)]
    [InlineData(2727)]
    [InlineData(2907)]
    public async Task PS40_in_any_order_slips_point_to_the_current_version_states_and_marks_follow_the_rules_and_patients_never_cross(int seed)
    {
        var w = await WorldAsync();
        var visits = new[] { await VisitAsync(w, 1), await VisitAsync(w, 2) };
        var held = new List<Held>();
        for (var k = 0; k < 2; k++) held.Add(new Held(await FinalizedAsync(w, visits[k]), k));

        // 刷った後に院内へ訂正した処方を、始めから1つ入れておく（どの種でも、この形の I3・I5 と始末が流れの中に入る）
        var printed = await FinalizedAsync(w, visits[0]);
        await IssueOkAsync(w, printed);
        held.Add(new Held((await CorrectAsync(w, printed, "inside")).Next, 0));
        await CheckAsync(w, held, visits);

        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var done = new Dictionary<Op, int>();
        try
        {
            for (var step = 0; step < 120; step++)
            {
                var op = (Op)random.Next(Enum.GetValues<Op>().Length);
                if (op == Op.NextDay)
                {
                    if (random.Next(2) == 0) continue;
                    await AgeAsync(w.Tenant, 1);
                    for (var k = 0; k < 2; k++) visits[k] = await NewVisitAsync(w, visits[k]);
                    log.AppendLine(CultureInfo.InvariantCulture, $"{step}: 次の日");
                }
                else if (op == Op.NewPrescription)
                {
                    var k = random.Next(2);
                    held.Add(new Held(await FinalizedAsync(w, visits[k]), k));
                    log.AppendLine(CultureInfo.InvariantCulture, $"{step}: 新しい処方 #{held.Count - 1}");
                }
                else
                {
                    var index = random.Next(held.Count);
                    var h = held[index];
                    var before = await StateAsync(h.R.Rx);
                    var rowsOther = await SlipsOfPatientAsync(visits[1 - h.Owner].P);
                    var rows = await SlipRowsAsync(w.Tenant);
                    var status = await RunAsync(w, op, h, before, visits[1 - h.Owner], random, rows);
                    log.AppendLine(CultureInfo.InvariantCulture, $"{step}: {op} #{index}（{(h.Owner == 0 ? "P1" : "P1'")}）→ {(status is null ? "（対象なし）" : ((int)status).ToString(CultureInfo.InvariantCulture))}");
                    if (status is not null) done[op] = done.GetValueOrDefault(op) + 1;
                    Assert.Equal(rowsOther, await SlipsOfPatientAsync(visits[1 - h.Owner].P)); // I6
                }

                await CheckAsync(w, held, visits);
            }

            // 空振りでないこと：主な操作が、どの種でも1回は流れている（種は、発行・交付・始末・出さないの記録・訂正・取消・日またぎが受け付けられるものを、操作の列だけの模型で選んだ）
            foreach (var op in new[] { Op.StartCorrection, Op.CrossIssue }) Assert.True(done.GetValueOrDefault(op) > 0, $"{op} が一度も流れていない（種を替える）");
            // 訂正中の送り直し（I7）は、種 1245 の列に入る。ほかの種の列には入らない（破棄の後の送り直しは PS08_PS04_… が見る）
            if (seed == 1245) Assert.True(resentWhileCorrecting > 0, "訂正中の送り直しが一度も流れていない（種を替える）");
            var made = await SlipRowsAsync(w.Tenant);
            Assert.True(made[0] > 2 && made.All(n => n > 0), $"発行・交付・始末・出さないの記録のどれかがほとんど作られていない（{string.Join(",", made)}。種を替える）");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{e}");
        }
    }

    private static async Task<Visit> NewVisitAsync(World w, Visit previous)
    {
        var visit = previous with { E = await CreateOkAsync(w.Clerk, CreateBody(previous.P, w.S, visitKind: "return")) };
        await SelectAsync(w, visit, null, [], null);
        return visit;
    }

    private async Task<HttpStatusCode?> RunAsync(World w, Op op, Held h, State before, Visit other, Random random, long[] rows)
    {
        SlipRow? Pick() => before.Slips.Count == 0 ? null : before.Slips[random.Next(before.Slips.Count)];
        async Task<HttpStatusCode> RefusedAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.Conflict)
        {
            Assert.True(response.StatusCode == expected, $"{(int)expected} のはずが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
            Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
            return response.StatusCode;
        }

        async Task<HttpStatusCode> AcceptedAsync(HttpResponseMessage response, HttpStatusCode expected, int table)
        {
            Assert.True(response.StatusCode == expected, $"{(int)expected} のはずが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
            var after = await SlipRowsAsync(w.Tenant);
            Assert.Equal(rows.Select((n, i) => i == table ? n + 1 : n), after); // その表の行が1つだけ増える
            return response.StatusCode;
        }

        switch (op)
        {
            case Op.Issue:
            case Op.IssueCorrection:
            case Op.IssueCorrection2:
            case Op.Reissue:
            case Op.IssueAcknowledged:
            {
                var newVersion = before.Slips.Count > 0 && before.Slips.MaxBy(s => s.Issue)!.Version < before.Version;
                var cause = op switch
                {
                    Op.Issue => null,
                    Op.Reissue => SameVersionCauses[random.Next(SameVersionCauses.Length)],
                    Op.IssueAcknowledged => before.Slips.Count == 0 ? null : newVersion ? "correction" : "lost",
                    _ => "correction",
                };
                var acknowledged = op == Op.IssueAcknowledged;
                var requestId = Guid.NewGuid();
                var response = await IssueAsync(w.Clerk, h.R, cause, null, requestId, acknowledged ? true : null);
                // I1：止まるべき理由を、読んだ行から数える
                var waived = before.Waived.Contains(before.Version) && before.Slips.All(s => s.Version != before.Version);
                if (before.Cancelled || before.Correcting || !before.Outside || (waived && !acknowledged)) return await RefusedAsync(response);
                if (before.Slips.Count > 0 && cause is null) return await RefusedAsync(response);
                if ((before.Slips.Count == 0 && cause is not null) || (before.Slips.Count > 0 && (cause == "correction") != newVersion))
                    return await RefusedAsync(response, HttpStatusCode.BadRequest);
                await AcceptedAsync(response, HttpStatusCode.Created, 0);
                var body = (await JsonOf(response))!;
                var slip = (string)body["slipId"]!;
                Assert.Equal((h.R.Rx, h.R.At.P, h.R.At.E), ((string)body["prescriptionId"]!, (string)body["patientId"]!, (string)body["encounterId"]!));
                Assert.Equal(h.R.At.Number, (string)body["document"]!["patient"]!["patientNumber"]!);
                Assert.Equal((before.VersionId, h.R.At.P), (await SlipColumnAsync(slip, "version_id"), await SlipColumnAsync(slip, "patient_id")));
                h.LastIssue = (h.R, cause, requestId, slip);
                return response.StatusCode;
            }

            case Op.Resend:
            {
                if (h.LastIssue is not { } last) return null;
                var response = await IssueAsync(w.Clerk, last.R, last.Cause, null, last.RequestId, true);
                var current = before.Slips.Single(s => s.Id == last.SlipId) is { } row && before.StatusOf(row) == "current";
                // I7：今の紙でも、訂正の下書きがある間は写しを返さない（3.8・7.1 の手順3）。止めた理由と、写しが本文にないことまで見る
                if (!current || before.Correcting)
                {
                    var refused = await ProblemAsync(response, HttpStatusCode.Conflict, current ? "correction-in-progress" : "slip-not-current");
                    Assert.Null(refused["document"]);
                    if (current)
                    {
                        Assert.Equal(before.Slips.Single(s => s.Id == last.SlipId).Issue, (int?)refused["issueNumber"]); // 発行は済んでいると分かる
                        resentWhileCorrecting++;
                    }

                    return await RefusedAsync(response);
                }

                Assert.Equal(last.SlipId, (string)(await OkAsync(response, HttpStatusCode.OK))["slipId"]!);
                Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
                return response.StatusCode;
            }

            case Op.HandOver:
            case Op.HandOver2:
            {
                if (Pick() is not { } slip) return null;
                var response = await HandOverAsync(w.Clerk, slip.Id, h.R.At);
                // I2
                return before.StatusOf(slip) == "current" && !before.Correcting && !slip.Handed
                    ? await AcceptedAsync(response, HttpStatusCode.OK, 1) : await RefusedAsync(response);
            }

            case Op.Settle:
            case Op.Settle2:
            {
                if (Pick() is not { } slip) return null;
                var response = await SettleAsync(w.Clerk, slip.Id, h.R.At, random.Next(2) == 0 ? "retrieved" : "pharmacy_notified");
                if (slip.Settled) return await RefusedAsync(response);
                var status = await AcceptedAsync(response, HttpStatusCode.OK, 2);
                Assert.Equal(before.StatusOf(slip) == "current", (await JsonOf(response))!["currentSlipSettled"]!.GetValue<bool>());
                return status;
            }

            case Op.Waive:
            case Op.Waive2:
            {
                var response = await WaiveAsync(w.Physician, h.R);
                // I4
                return before.NewVersionPending && !before.Correcting
                    ? await AcceptedAsync(response, HttpStatusCode.OK, 3) : await RefusedAsync(response);
            }

            case Op.StartCorrection:
                if (h.Open is not null || before.Cancelled) return null;
                h.Open = await StartCorrectingAsync(w, h.R);
                return HttpStatusCode.Created;

            case Op.FinishCorrection:
            case Op.FinishCorrection2:
            {
                if (h.Open is not { } open) return null;
                var (next, response) = await FinishCorrectingAsync(w, h.R, open, random.Next(5) == 0 ? "inside" : "outside", StandardLine(w.M, 1, random.Next(1, 4).ToString(CultureInfo.InvariantCulture)));
                (h.R, h.Open) = (next, null);
                Assert.Equal(before.Slips.Any(s => before.StatusOf(s) is "current" or "replaced"), response["printedSlipAffected"]!.GetValue<bool>());
                return HttpStatusCode.OK;
            }

            case Op.DiscardCorrection:
                if (h.Open is not { } discarded) return null;
                await DiscardCorrectingAsync(w, h.R, discarded);
                h.Open = null;
                return HttpStatusCode.OK;

            case Op.Cancel:
            {
                if (h.Open is not null || before.Cancelled || random.Next(2) == 0) return null;
                var response = await CancelRxAsync(w, h.R);
                Assert.Equal(before.Slips.Any(s => before.StatusOf(s) is "current" or "replaced"), response["printedSlipAffected"]!.GetValue<bool>());
                return HttpStatusCode.OK;
            }

            // I6：相手の患者・受付を本文に入れて送る
            case Op.CrossIssue:
                return await RefusedAsync(await IssueAsync(w.Clerk, h.R with { At = other }, before.Slips.Count == 0 ? null : "lost"));
            case Op.CrossHandOver:
                return Pick() is { } wrongHandOver ? await RefusedAsync(await HandOverAsync(w.Clerk, wrongHandOver.Id, other)) : null;
            case Op.CrossSettle:
                return Pick() is { } wrongSettle ? await RefusedAsync(await SettleAsync(w.Clerk, wrongSettle.Id, other)) : null;
            case Op.CrossWaive:
                return await RefusedAsync(await WaiveAsync(w.Physician, h.R with { At = other }));
            default:
                throw new InvalidOperationException(op.ToString());
        }
    }

    // ---------- 操作の後の確かめ ----------

    private async Task CheckAsync(World w, List<Held> held, Visit[] today)
    {
        var states = new Dictionary<string, State>();
        foreach (var h in held) states[h.R.Rx] = await StateAsync(h.R.Rx);
        foreach (var s in states.Values) Assert.True(s.Slips.Count(x => s.StatusOf(x) == "current") <= 1, "current の紙が2枚以上ある"); // I2

        // I3：受付ごとの 8.1
        foreach (var encounter in held.GroupBy(h => h.R.At))
        {
            var list = await SlipsOfOkAsync(w.Clerk, encounter.Key.E);
            Assert.Equal(encounter.Key.P, (string)list["patientId"]!);
            foreach (var h in encounter)
            {
                var s = states[h.R.Rx];
                if (s.Slips.Count == 0 && (!s.Outside || s.Cancelled))
                {
                    Assert.DoesNotContain(h.R.Rx, list["prescriptions"]!.AsArray().Select(x => (string)x!["prescriptionId"]!));
                    continue;
                }

                var entry = RxEntry(list, h.R.Rx);
                Assert.Equal((s.VersionId, s.SettlementRequired, s.NewVersionPending),
                    ((string)entry["versionId"]!, entry["settlementRequired"]!.GetValue<bool>(), entry["newVersionPending"]!.GetValue<bool>()));
                Assert.Equal(s.Slips.OrderBy(x => x.Issue).Select(x => $"{x.Issue}:{s.StatusOf(x)}:{x.Handed}"),
                    entry["slips"]!.AsArray().OrderBy(x => (int)x!["issueNumber"]!).Select(x => $"{(int)x!["issueNumber"]!}:{(string)x["status"]!}:{x["handover"] is not null}"));
            }
        }

        // I5：日をまたぐ一覧と、今日の受付一覧
        var expected = held.Where(h => states[h.R.Rx].SettlementRequired || states[h.R.Rx].NewVersionPending)
            .Select(h => $"{h.R.Rx}:{h.R.At.P}:{states[h.R.Rx].SettlementRequired}:{states[h.R.Rx].NewVersionPending}").Order(StringComparer.Ordinal);
        Assert.Equal(expected, (await AttentionAsync(w.Clerk))
            .Select(x => $"{(string)x!["prescriptionId"]!}:{(string)x["patientId"]!}:{x["settlementRequired"]!.GetValue<bool>()}:{x["newVersionPending"]!.GetValue<bool>()}").Order(StringComparer.Ordinal));
        foreach (var at in today)
        {
            var own = held.Where(h => h.R.At == at).Select(h => states[h.R.Rx]).ToList();
            Assert.Equal((own.Any(s => s.SettlementRequired || s.NewVersionPending), own.Any(s => s.SettlementRequired)), await ListMarksAsync(w, at.E));
        }
    }

    private async Task<State> StateAsync(string rx)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        async Task<List<string[]>> Rows(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("r", Guid.Parse(rx));
            var result = new List<string[]>();
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct)) result.Add(reader.GetString(0).Split('|'));
            return result;
        }

        var head = (await Rows("""
            SELECT v.id::text || '|' || v.version_number || '|' || (c.dispensing = 'outside')
                || '|' || EXISTS (SELECT 1 FROM orders.prescription_cancellation x WHERE x.tenant_id = v.tenant_id AND x.prescription_id = v.prescription_id)
                || '|' || EXISTS (SELECT 1 FROM orders.prescription_draft d WHERE d.tenant_id = v.tenant_id AND d.prescription_id = v.prescription_id
                                  AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL AND d.version_number > 1)
            FROM orders.prescription_version v JOIN orders.prescription_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            WHERE v.prescription_id = @r ORDER BY v.version_number DESC LIMIT 1
            """)).Single();
        var slips = await Rows("""
            SELECT s.id::text || '|' || s.issue_number || '|' || s.version_number
                || '|' || EXISTS (SELECT 1 FROM orders.prescription_slip_settlement x WHERE x.tenant_id = s.tenant_id AND x.slip_id = s.id)
                || '|' || EXISTS (SELECT 1 FROM orders.prescription_slip_handover x WHERE x.tenant_id = s.tenant_id AND x.slip_id = s.id)
            FROM orders.prescription_slip s WHERE s.prescription_id = @r ORDER BY s.issue_number
            """);
        var waived = await Rows("SELECT version_number::text FROM orders.prescription_slip_waiver WHERE prescription_id = @r");
        return new State(head[0], int.Parse(head[1], CultureInfo.InvariantCulture), head[2] == "true", head[3] == "true", head[4] == "true",
            [.. slips.Select(s => new SlipRow(s[0], int.Parse(s[1], CultureInfo.InvariantCulture), int.Parse(s[2], CultureInfo.InvariantCulture), s[3] == "true", s[4] == "true"))],
            [.. waived.Select(x => int.Parse(x[0], CultureInfo.InvariantCulture))]);
    }
}
