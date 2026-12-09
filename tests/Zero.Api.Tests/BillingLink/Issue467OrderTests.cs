using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #467（BL-4b）の受入試験：操作の順番を乱数（種を固定）で入れ替えても、主な防御が成り立つこと（docs/process/design-and-verification.md の3.5）。
/// 防御ごとに確かめる不変条件：
/// I1 確定した版だけ：送った病名の明細の版の集まり＝送った時点の ListAsync の集まり（その受付の病名ごとの最新の版）。版のない中身（未確定の代わり）は送らない（受入条件2、PM の申し送り (i)）。
/// I2 1回の送信：受付ごとに中途データの送信は1つ、相手に届く中途データも1つ。件数の列と明細の行の数が合う（受入条件3）。
/// I3 患者の取り違え：本文の患者が違う送信は 409 record-context-mismatch で、何も書かず相手にも届かない（HZ-106）。
/// 乱数の種は 467・4670・46700。病名の付け方・変え方の列と、送信・押し直し・取り違え・下見の列の両方を種で決める。
/// 落ちたら種と操作の列（種類と受付の番号だけ。氏名などは出さない）を出す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue467OrderTests : Issue467Base
{
    private sealed record Slot(Ready467 R, Guid Key, HashSet<string> UnfinalizedNames);

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Hazard", "HZ-111")]
    [InlineData(467)]
    [InlineData(4670)]
    [InlineData(46700)]
    public async Task Order_disease_edits_sends_repeats_swapped_patients_and_previews_in_any_order_keep_the_guards(int seed)
    {
        var random = new Random(seed);
        var log = new List<string>();
        var s = await SetUpReceptionAsync();
        var slots = new List<Slot>();
        for (var n = 0; n < 3; n++)
        {
            var names = new HashSet<string>();
            var slotNo = n;
            var withRx = n != 1; // 受付1 は病名だけ
            var ready = await Ready467Async(setup: s, person: n + 1, prescriptions: withRx ? m => [[OnceLine(m)]] : _ => [], diseases: _ => [],
                onEncounter: (ss, dm, pid, e, _) => EditDiseasesAsync(ss, dm, pid, e, random, log, slotNo, names));
            slots.Add(new Slot(ready, Guid.NewGuid(), names));
        }

        var sentKey = new Dictionary<int, Guid>(); // 受付の番号 → 受理された送信の鍵
        for (var step = 0; step < 18; step++)
        {
            var i = random.Next(slots.Count);
            var j = (i + 1 + random.Next(slots.Count - 1)) % slots.Count;
            var a = slots[i];
            var before = await MdWrittenAsync(s.Tenant);
            var diseaseRows = await DiseaseItemsAsync(s.Tenant);
            switch (random.Next(4))
            {
                case 0 or 1:
                {
                    // 0：受付の決まった鍵で送る（押し直し）、1：新しい鍵で送る（別の画面からの2回目）
                    var key = random.Next(2) == 0 ? a.Key : Guid.NewGuid();
                    log.Add($"send({i},{(key == a.Key ? "same-key" : "new-key")})");
                    var listed = await ListedVersionIdsAsync(s.Tenant, a.R.EncounterId);
                    var response = await SendMdAsync(a.R.R, key);
                    if (!sentKey.TryGetValue(i, out var accepted))
                    {
                        Assert.True(response.StatusCode == HttpStatusCode.OK, Trace(seed, log, $"{(int)response.StatusCode}"));
                        sentKey[i] = key;
                        var sentVersions = SentVersions(await DiseaseItemRowsAsync(a.R.EncounterId));
                        Assert.True(listed.AsEnumerable().SequenceEqual(sentVersions), Trace(seed, log, "I1：送った版の集まり≠送った時点の ListAsync"));
                    }
                    else
                    {
                        // 同じ鍵なら今の状態（200）、違う鍵なら 409。どちらも何も書かず、相手に2回目を送らない
                        var expected = accepted == key ? HttpStatusCode.OK : HttpStatusCode.Conflict;
                        Assert.True(response.StatusCode == expected, Trace(seed, log, $"I2：2回目が {(int)response.StatusCode}"));
                        var after = await MdWrittenAsync(s.Tenant);
                        Assert.True(before.AsEnumerable().SequenceEqual(after), Trace(seed, log, "I2：2回目で書いた"));
                        Assert.Equal(diseaseRows, await DiseaseItemsAsync(s.Tenant));
                    }

                    break;
                }

                case 2:
                {
                    log.Add($"send-swapped({i}->{j})");
                    var response = await SendMdAsync(a.R.S.Clerk, a.R.EncounterId, slots[j].R.PatientId);
                    await AssertStatusAsync(response, HttpStatusCode.Conflict, "record-context-mismatch");
                    var after = await MdWrittenAsync(s.Tenant);
                    Assert.True(before.AsEnumerable().SequenceEqual(after), Trace(seed, log, "I3：取り違えで書いた"));
                    Assert.Equal(diseaseRows, await DiseaseItemsAsync(s.Tenant));
                    break;
                }

                default:
                {
                    log.Add($"preview({i})");
                    var response = await PreviewAsync(a.R.S.Clerk, a.R.EncounterId);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    var text = await response.Content.ReadAsStringAsync(Ct);
                    foreach (var name in a.UnfinalizedNames) Assert.False(text.Contains(name, StringComparison.Ordinal), Trace(seed, log, "I1：下見に未確定の病名"));
                    var after = await MdWrittenAsync(s.Tenant);
                    Assert.True(before.AsEnumerable().SequenceEqual(after), Trace(seed, log, "下見が書いた"));
                    break;
                }
            }
        }

        // 終わりの不変条件
        var sent = sentKey.Keys;
        Assert.Equal(sent.Count, (int)await MdSubmissionsAsync(s.Tenant));
        Assert.Equal(sent.Count, Md().Received(s.Tenant.Id).Count);
        Assert.Equal(sent.Count, CallsOf("SubmitMedicalDataAsync"));
        foreach (var i in sent)
        {
            var slot = slots[i];
            var rows = await DiseaseItemRowsAsync(slot.R.EncounterId);
            var listedNow = await ListedVersionIdsAsync(s.Tenant, slot.R.EncounterId);
            Assert.True(listedNow.AsEnumerable().SequenceEqual(SentVersions(rows)), Trace(seed, log, $"I1：受付{i}"));
            var (drugs, diseases) = await ItemCountsAsync(slot.R.EncounterId);
            Assert.Equal(rows.Count, diseases);
            Assert.Equal(i == 1 ? 0 : 1, drugs);
            Assert.DoesNotContain(rows, x => x.Name is not null && slot.UnfinalizedNames.Contains(x.Name));
        }

        foreach (var received in Md().Received(s.Tenant.Id))
            foreach (var name in slots.SelectMany(x => x.UnfinalizedNames)) Assert.False(received.Contains(name), Trace(seed, log, "I1：未確定の病名が届いた"));
    }

    private static Guid[] SentVersions(IEnumerable<DiseaseItemRow> rows) => rows.Where(x => x.Generation == 1).Select(x => x.VersionId).Order().ToArray();

    /// <summary>受付の上で、病名を種で決めた順に付ける・変える・直す・未確定の中身を置く（最初の1つは必ず付ける）。</summary>
    private async Task EditDiseasesAsync(Setup s, DiseaseMaster dm, string patientId, string encounterId, Random random, List<string> log, int slot,
        HashSet<string> unfinalizedNames)
    {
        var codes = new List<string> { T2dm, Htn, Uri };
        var current = new List<(string DiseaseId, string VersionId, string Code, string StartedOn, bool Suspected)>();
        var steps = 3 + random.Next(4);
        for (var k = 0; k < steps; k++)
        {
            var op = k == 0 ? 0 : random.Next(4);
            if (op == 0 && codes.Count > 0)
            {
                var code = codes[random.Next(codes.Count)];
                codes.Remove(code);
                var started = $"2025-0{1 + random.Next(9)}-1{random.Next(10)}";
                var suspected = random.Next(2) == 0;
                var (d, v) = await AddDiseaseOkAsync(s, encounterId, patientId, DiseaseBody(Coded(dm, code), startedOn: started, suspected: suspected));
                current.Add((d, v, code, started, suspected));
                log.Add($"add({slot},{code})");
            }
            else if (op is 1 or 2 && current.Count > 0)
            {
                var x = random.Next(current.Count);
                var c = current[x];
                var corrected = op == 2;
                var started = corrected ? $"2024-1{k % 3}-0{1 + (k % 9)}" : c.StartedOn; // 受付の中で重ならない日（直す前と同じ値にしない）
                var suspected = corrected ? c.Suspected : !c.Suspected;
                var v = await ChangeDiseaseOkAsync(s, c.DiseaseId, patientId, encounterId, c.VersionId, corrected ? "corrected" : "updated",
                    DiseaseBody(Coded(dm, c.Code), startedOn: started, suspected: suspected));
                current[x] = (c.DiseaseId, v, c.Code, started, suspected);
                log.Add($"{(corrected ? "correct" : "update")}({slot},{c.Code})");
            }
            else
            {
                var name = $"架空の未確定病名{slot}-{k}";
                await PlaceUnfinalizedDiseaseAsync(s, patientId, encounterId, name);
                unfinalizedNames.Add(name);
                log.Add($"unfinalized({slot})");
            }
        }
    }

    private static string Trace(int seed, List<string> log, string what) => $"種 {seed}：{what}。操作の列：{string.Join(" → ", log)}";
}
