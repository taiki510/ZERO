using System.Globalization;
using System.Net;
using System.Text;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 2つのタブの操作を乱数（種を固定）で入れ替えても、医師が見ていない訂正の下書きに保存・確定が届かないこと（#1071 の E1、HZ-136。
/// docs/process/design-and-verification.md の 3.5）。実装前の受入試験（Status=Pending）。
/// 同じ読みの患者 P1・P1' の処方を1つずつ置き、タブA・タブB がそれぞれ「最後に見た下書き（版・試み・revision・量）」を覚えたまま、読み直し・訂正の作成・
/// 保存・確定・破棄・相手の患者を名指しした確定を、乱数の順に行う。毎回の操作の後に確かめること：
///  N1 保存・確定が通るのは、そのタブが見ている下書きが、今の生きている下書きと同じときだけ（版・試み・revision）。違えば 409 で何も変わらない。
///  N2 確定した版の量は、確定したタブが見ていた量。
///  N3 相手の患者・受付を名指しした確定は 409 で何も変わらない。もう一方の患者の処方は変わらない。
/// 種は、番号の照合がないと見ていない下書きに届いて落ちること（照合を外した確かめ）を見て選んだ。落ちたら種と操作の列を出す（種類と番号だけ。氏名・薬名は出さない）。
/// </summary>
public sealed class Issue1071DraftNumbersOrderTests : Issue1071Base
{
    private enum Op { Reread, Start, Save, Save2, Finalize, Finalize2, Discard, FinalizeCross }

    private sealed record Seen(Correction Draft, string Amount);

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-136")]
    [InlineData(5)]
    [InlineData(9)]
    [InlineData(107111)]
    public async Task ORDER_two_tabs_never_save_or_finalize_a_correction_draft_they_have_not_seen(int seed)
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var patients = new[] { p1, p2 };
        var encounters = new[] { e1, e2 };
        var rxs = new string[2];
        var latest = new string[2];
        for (var i = 0; i < 2; i++) (rxs[i], latest[i]) = await FinalizedRxAsync(s, m, patients[i], encounters[i]);

        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var live = new Seen?[2];             // サーバーの生きている下書き（試験が持つ正しい答え）
        var tabs = new Seen?[2, 2];          // [タブ, 患者の側] が最後に見た下書き
        var refusedStale = 0;
        var accepted = 0;

        try
        {
            for (var step = 0; step < 80; step++)
            {
                var op = (Op)random.Next(Enum.GetValues<Op>().Length);
                var tab = random.Next(2);
                var side = random.Next(2);
                var other = 1 - side;
                var (rx, p, e) = (rxs[side], patients[side], encounters[side]);
                log.AppendLine(CultureInfo.InvariantCulture, $"{step}: タブ{tab} 側{side} {op}");
                var before = await StateOfAsync(s, rxs);
                var otherBefore = await StateOfOneAsync(rxs[other]);
                var seen = tabs[tab, side];

                switch (op)
                {
                    case Op.Reread:
                        tabs[tab, side] = live[side];
                        break;
                    case Op.Start when live[side] is null:
                        var started = await StartCorrectionOkAsync(s.Physician, rx, p, e, latest[side]);
                        live[side] = tabs[tab, side] = new Seen(started, "");
                        break;
                    case Op.Save or Op.Save2 when seen is not null:
                        var amount = random.Next(1, 30).ToString(CultureInfo.InvariantCulture);
                        var save = await SaveNumberedAsync(s.Physician, m, rx, p, e, seen.Draft, amount);
                        if (seen.Draft == live[side]?.Draft)
                        {
                            Assert.Equal(HttpStatusCode.OK, save.StatusCode);
                            live[side] = tabs[tab, side] = new Seen(seen.Draft with { Revision = (int)(await JsonOf(save))!["revision"]! }, amount);
                            accepted++;
                        }
                        else
                        {
                            Assert.Equal(HttpStatusCode.Conflict, save.StatusCode); // N1
                            Assert.Equal(before, await StateOfAsync(s, rxs));
                            refusedStale++;
                        }

                        break;
                    case Op.Finalize or Op.Finalize2 when seen is { Amount: not "" }:
                        var finalize = await FinalizeNumberedAsync(s.Physician, rx, p, e, seen.Draft);
                        if (seen.Draft == live[side]?.Draft)
                        {
                            Assert.Equal(HttpStatusCode.OK, finalize.StatusCode);
                            latest[side] = (string)(await JsonOf(finalize))!["versionId"]!;
                            var stored = (string)(await ScalarAdminAsync("""
                                SELECT l.dose_amount::text FROM orders.prescription_version v
                                JOIN orders.prescription_line l ON l.tenant_id = v.tenant_id AND l.content_id = v.content_id WHERE v.id = @v
                                """, ("v", Guid.Parse(latest[side]))))!;
                            Assert.Equal(decimal.Parse(seen.Amount, CultureInfo.InvariantCulture), decimal.Parse(stored, CultureInfo.InvariantCulture)); // N2
                            live[side] = tabs[tab, side] = null;
                            accepted++;
                        }
                        else
                        {
                            Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode); // N1
                            Assert.Equal(before, await StateOfAsync(s, rxs));
                            refusedStale++;
                        }

                        break;
                    case Op.Discard when live[side] is { } current:
                        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(s.Physician, rx, p, e, current.Draft)).StatusCode);
                        live[side] = tabs[tab, side] = null;
                        break;
                    case Op.FinalizeCross when live[side] is { } target:
                        var cross = await FinalizeNumberedAsync(s.Physician, rx, patients[other], encounters[other], target.Draft);
                        Assert.Equal(HttpStatusCode.Conflict, cross.StatusCode); // N3
                        Assert.Equal(before, await StateOfAsync(s, rxs));
                        break;
                    default:
                        break; // 下書きがなくて行えない操作は何もしない
                }

                Assert.Equal(otherBefore, await StateOfOneAsync(rxs[other])); // N3
            }

            Assert.True(accepted > 0 && refusedStale > 0, $"どちらかの場合を1度も通っていない（通った {accepted}、断った {refusedStale}）");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{ex}");
        }
    }

    private async Task<string> StateOfOneAsync(string rx) =>
        await CountAsync("SELECT count(*) FROM orders.prescription_version WHERE prescription_id = @r", ("r", Guid.Parse(rx))) + "|" +
        await ContentLinesFingerprintAsync(await DraftContentIdAsync(rx));
}
