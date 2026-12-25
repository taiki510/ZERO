using System.Globalization;
using System.Net;
using System.Text;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 2つのタブの操作を乱数（種を固定）で入れ替えても、画面で見ていない下書きに保存・確定が届かないこと（#1183、HZ-104。docs/process/design-and-verification.md の 3.5）。
/// 実装前の受入試験（実装の PR で Pending を外す）。
/// 同じ読みの患者2人の記録を1つずつ置き、タブA・タブB がそれぞれ「最後に見た下書き」を覚えたまま、読み直し・訂正・保存・確定・破棄・相手の患者を名指しした確定を
/// 乱数の順に行う。1つの操作ごとに確かめること：
///  (a) 保存・確定が通るのは、そのタブが見ている下書き（版・試み・revision）が、今の生きている下書きと同じときだけ。違えば 409 で何も変わらない
///  (b) 確定した版の文は、確定したタブが見ていた文
///  (c) 相手の患者・受付を名指しした確定は 409 で何も変わらない
/// 落ちたときは、種と操作の列（種類と番号だけ）を出す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue1183OrderIndependenceTests : Issue1183TestBase
{
    private const int Steps = 60;

    private enum Op
    {
        Reread,
        Correct,
        Save,
        Finalize,
        Discard,
        FinalizeOther,
    }

    [Theory]
    [Trait("Req", "REQ-320-5")]
    [Trait("Req", "REQ-321-1")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap, 1183)]
    [InlineData(Soap, 11830)]
    [InlineData(Addendum, 1183)]
    [InlineData(Addendum, 11830)]
    [InlineData(Nutrition, 1183)]
    [InlineData(Nutrition, 11830)]
    public async Task HZ104_two_tabs_never_save_or_finalize_a_draft_they_have_not_seen_in_any_order(string kind, int seed)
    {
        var s = await SetUpReceptionAsync();
        var author = await AuthorOfAsync(kind, s);
        var docs = new[] { await NewDocAsync(kind, s, author, person: 1), await NewDocAsync(kind, s, author, person: 2) };
        var live = new Seen?[] { await SeeAsync(docs[0]), await SeeAsync(docs[1]) }; // サーバーの生きている下書き（試験が持つ正しい答え）
        var latest = new string?[2]; // 最新の確定した版
        var tabs = new Seen?[2, 2]; // [タブ, 記録] が最後に見た下書き
        for (var tab = 0; tab < 2; tab++)
            for (var side = 0; side < 2; side++) tabs[tab, side] = live[side];

        var random = new Random(seed);
        var log = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"種 {seed}："));
        var (accepted, refused, sameRevision) = (0, 0, 0);
        try
        {
            for (var step = 0; step < Steps; step++)
            {
                var (tab, side) = (random.Next(2), random.Next(2));
                var (doc, other) = (docs[side], docs[1 - side]);
                var seen = tabs[tab, side];
                var op = Choose(random, live[side], seen);
                log.Append(CultureInfo.InvariantCulture, $" {step}:{op}:タブ{tab}:記録{side}");
                var before = await StateAsync(s);
                switch (op)
                {
                    case Op.Reread:
                        Assert.Equal(live[side], await SeeOrNullAsync(doc)); // 試験の答えとサーバーが食い違っていないこと
                        tabs[tab, side] = live[side];
                        break;

                    case Op.Correct:
                        live[side] = tabs[tab, side] = await CorrectAsync(doc, latest[side]!);
                        break;

                    case Op.Discard:
                        await ThrowAwayAsync(doc, live[side]!);
                        live[side] = tabs[tab, side] = null;
                        break;

                    case Op.FinalizeOther:
                        var crossed = FinalizeBodyOf(doc, live[side]!);
                        (crossed["patientId"], crossed["encounterId"]) = (other.PatientId, other.EncounterId);
                        await AssertProblemAsync(await PostFinalizeAsync(doc, crossed), HttpStatusCode.Conflict, "record-context-mismatch"); // (c)
                        Assert.Equal(before, await StateAsync(s));
                        break;

                    case Op.Save or Op.Finalize:
                        var saving = op == Op.Save;
                        var text = string.Create(CultureInfo.InvariantCulture, $"操作{step}の文");
                        var response = saving ? await PutDraftAsync(doc, await SaveBodyOfAsync(doc, seen!, text, ReasonOfB)) : await PostFinalizeAsync(doc, FinalizeBodyOf(doc, seen!));
                        if (seen != live[side])
                        {
                            Assert.Equal(before, await StateAsync(s)); // (a)
                            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                            refused++;
                            if (live[side]?.Revision == seen!.Revision) sameRevision++;
                            break;
                        }

                        var body = await OkAsync(response);
                        accepted++;
                        if (saving)
                        {
                            live[side] = tabs[tab, side] = seen! with { Revision = (int)body["revision"]!, Text = text, Reason = seen!.VersionNumber > 1 ? ReasonOfB : null };
                            break;
                        }

                        latest[side] = (string)body["versionId"]!;
                        Assert.Equal(seen!.VersionNumber, (int)body["versionNumber"]!);
                        Assert.Equal(seen.Text, await TextOfVersionAsync(latest[side]!)); // (b)
                        live[side] = tabs[tab, side] = null;
                        break;

                    default:
                        throw new InvalidOperationException(op.ToString());
                }
            }

            // 種の選び方の確かめ：通った場合と、revision だけが同じ別の下書きに送って断られた場合（#1183 の穴）の両方を通っている
            Assert.True(accepted > 0 && sameRevision > 0, $"通った {accepted}、断られた {refused}（うち revision が同じ別の下書き {sameRevision}）");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{ex}");
        }
    }

    /// <summary>今その記録に行える操作から選ぶ（前の下書きを見ているタブの保存・確定が多くなるように重みを付ける）。</summary>
    private static Op Choose(Random random, Seen? live, Seen? seen)
    {
        var ops = new List<Op> { Op.Reread };
        if (live is null) ops.AddRange([Op.Correct, Op.Correct, Op.Correct]);
        else ops.Add(Op.FinalizeOther);
        if (live is { VersionNumber: > 1 }) ops.Add(Op.Discard);
        if (seen is not null) ops.AddRange([Op.Save, Op.Save, Op.Save]);
        if (seen is { Revision: > 1 }) ops.AddRange([Op.Finalize, Op.Finalize]); // まだ何も書いていない下書きの確定は、番号と関係なく 400
        return ops[random.Next(ops.Count)];
    }
}
