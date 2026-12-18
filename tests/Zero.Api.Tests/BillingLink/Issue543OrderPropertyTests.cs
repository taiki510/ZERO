using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #543（M3-14、リスクA）の受入試験 LN-13：順番の試験（design-and-verification.md 3.5。billing-medical-data.md 12.13）。
/// 操作（当日の指示の取消、「次回の受診時」の指示の取消、栄養指導の記録の新しい確定・訂正・取消、送信、削除と新しい世代、「レセコンで直した」）を
/// 種を固定した乱数で並べて流し、操作ごとに次を確かめる。
/// (1) 印の lab_orders・nutrition が出る ⇔ 基準（最後の「直した」の写し、なければ最大の世代の明細）と、試験が数えた今の集まりが違う。
/// (2) 最大の世代の明細の版の集まり ＝ その世代を送った時点の集まり（後の取消・訂正で書き換わらない）。
/// (3) 「次回の受診時」の指示の版が、どの世代の明細にも入らない。
/// 落ちたら、種と操作の列（操作の種類と順番だけ。氏名などの値は出さない）を失敗の文に出す。
/// 当日の指示の確定は、送信の後に置けない（中途データを送ると受付が会計待ちに進み、診察終了の後は指示を作れない。指示メモ 6.2 の3）ので、
/// 列の前の準備（記録の確定の前）で、種から決めた数だけ確定する。実装より先に qa が書いた。
/// </summary>
public sealed class Issue543OrderPropertyTests : Issue543Base
{
    private static readonly string[] Codes = [Hba1c, Fpg, RandomGlucose, Hdl, Tg, Creatinine, UricAcid, UrineAlbumin];

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData(543)]
    [InlineData(5431)]
    [InlineData(54313)]
    public async Task LN13_in_any_order_of_cancels_nutrition_changes_sends_regenerations_and_fixes_the_mark_equals_the_difference_and_sent_items_never_change(int seed)
    {
        var random = new Random(seed);
        var sameDayCount = random.Next(1, 4);
        var nextVisitCount = random.Next(1, 3);
        var shuffled = Codes.OrderBy(_ => random.Next()).ToArray();
        var specs = shuffled.Take(sameDayCount).Select(c => Lab(SameDay, c))
            .Concat(new[] { Ldl }.Concat(shuffled.Skip(sameDayCount)).Take(nextVisitCount).Select(c => Lab(NextVisit, c))).ToArray();
        var r = await Ready543Async(labs: specs);

        var liveLabs = r.Labs.Where(l => l.Spec.Timing == SameDay).ToList();
        var liveNextVisit = r.Labs.Where(l => l.Spec.Timing == NextVisit).ToList();
        var nextVisitVersions = liveNextVisit.Select(l => Guid.Parse(l.VersionId!)).ToHashSet();
        var liveNg = new List<Ng543>();
        if (random.Next(2) == 0) liveNg.Add(await FinalizedNgAsync(r));

        var ops = new List<string>();
        string? md = null; // 最大の世代
        var sentAt = new Dictionary<string, (Guid[] Labs, Guid[] Nutrition)>(); // 世代ごとの、送った時点の集まり
        (Guid[] Labs, Guid[] Nutrition)? baseline = null;
        string Fail(string what) => $"種 {seed}、操作の列 [{string.Join(", ", ops)}]：{what}";
        Guid[] NowLabs() => liveLabs.Select(l => Guid.Parse(l.VersionId!)).Order().ToArray();
        Guid[] NowNg() => liveNg.Select(n => Guid.Parse(n.VersionId)).Order().ToArray();

        for (var step = 0; step < 14; step++)
        {
            var expectedParts = Expected();
            var candidates = new List<string> { "finalize_nutrition" };
            if (liveLabs.Count > 0) candidates.Add("cancel_same_day_lab");
            if (liveNextVisit.Count > 0) candidates.Add("cancel_next_visit_lab");
            if (liveNg.Count > 0) candidates.AddRange(["correct_nutrition", "void_nutrition"]);
            if (md is null) candidates.AddRange(["send", "send"]);
            if (md is not null && expectedParts.Length > 0) candidates.AddRange(["regenerate", "fix_at_receipt"]);
            var op = step == 13 && md is null ? "send" : candidates[random.Next(candidates.Count)];
            ops.Add(op);

            switch (op)
            {
                case "finalize_nutrition":
                    liveNg.Add(await FinalizedNgAsync(r));
                    break;
                case "cancel_same_day_lab":
                    {
                        var lab = liveLabs[random.Next(liveLabs.Count)];
                        await CancelLabOkAsync(r, lab);
                        liveLabs.Remove(lab);
                        break;
                    }

                case "cancel_next_visit_lab":
                    {
                        var lab = liveNextVisit[random.Next(liveNextVisit.Count)];
                        await CancelLabOkAsync(r, lab);
                        liveNextVisit.Remove(lab);
                        break;
                    }

                case "correct_nutrition":
                    {
                        var i = random.Next(liveNg.Count);
                        liveNg[i] = await CorrectNgAsync(r, liveNg[i], minutes: 31 + step);
                        break;
                    }

                case "void_nutrition":
                    {
                        var i = random.Next(liveNg.Count);
                        await VoidNgAsync(r, liveNg[i]);
                        liveNg.RemoveAt(i);
                        break;
                    }

                case "send":
                    md = await SendMdIdAsync(r.X);
                    sentAt[md] = (NowLabs(), NowNg());
                    baseline = sentAt[md];
                    break;
                case "regenerate":
                    {
                        var deleted = await DeleteMdAsync(r.X, md!);
                        Assert.True(deleted.StatusCode == HttpStatusCode.OK, Fail($"削除が {(int)deleted.StatusCode}: {await deleted.Content.ReadAsStringAsync(Ct)}"));
                        var replaced = await ReplaceMdAsync(r.X, md!);
                        Assert.True(replaced.StatusCode == HttpStatusCode.OK, Fail($"新しい世代が {(int)replaced.StatusCode}: {await replaced.Content.ReadAsStringAsync(Ct)}"));
                        md = await LatestMdAsync(r.EncounterId);
                        Assert.False(sentAt.ContainsKey(md!), Fail("新しい世代の行ができていない"));
                        sentAt[md!] = (NowLabs(), NowNg());
                        baseline = sentAt[md!];
                        break;
                    }

                case "fix_at_receipt":
                    await FixedAtReceiptOkAsync(r.X, md!);
                    baseline = (NowLabs(), NowNg());
                    break;
            }

            // 試験の数えと DB の今の集まりが同じ（場面の作り方の確かめ）
            var dbLabs = await CurrentSameDayVersionsAsync(r.EncounterId);
            var dbNg = await CurrentNutritionVersionsAsync(r.EncounterId);
            Assert.True(NowLabs().AsEnumerable().SequenceEqual(dbLabs), Fail("試験が数えた当日の指示と DB が違う"));
            Assert.True(NowNg().AsEnumerable().SequenceEqual(dbNg), Fail("試験が数えた栄養指導の記録と DB が違う"));

            if (md is null) continue;

            // (1) 印 ⇔ 基準と今の集まりの違い
            var parts = await ChangedPartsAsync(r.X);
            var want = Expected();
            Assert.True(want.Length == 0 ? parts is null : parts is not null && parts.SequenceEqual(want),
                Fail($"印：期待 {Show(want.Length == 0 ? null : want)}、実際 {Show(parts)}"));

            // (2) 最大の世代の明細 ＝ 送った時点の集まり
            var items = (await LabItemsAsync(md)).Select(x => x.VersionId).Distinct().Order().ToArray();
            var ngItems = (await NutritionItemsAsync(md)).Select(x => x.VersionId).Order().ToArray();
            Assert.True(items.SequenceEqual(sentAt[md].Labs), Fail("最大の世代の検査の明細が、送った時点の集まりと違う"));
            Assert.True(ngItems.SequenceEqual(sentAt[md].Nutrition), Fail("最大の世代の栄養指導の明細が、送った時点の集まりと違う"));

            // (3) 「次回の受診時」の指示は、どの世代にも入らない
            foreach (var generation in sentAt.Keys)
                Assert.DoesNotContain(await LabItemsAsync(generation), x => nextVisitVersions.Contains(x.VersionId));
        }

        Assert.NotNull(md);

        string[] Expected()
        {
            if (baseline is not { } b) return [];
            var list = new List<string>();
            if (!b.Labs.SequenceEqual(NowLabs())) list.Add(LabPart);
            if (!b.Nutrition.SequenceEqual(NowNg())) list.Add(NutritionPart);
            return [.. list.Order(StringComparer.Ordinal)];
        }
    }
}
