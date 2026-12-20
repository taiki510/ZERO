using System.Net;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診（#546）の主な防御（どの患者の問診か、取り除いた別の患者の画像を出さない、確かめの状態）が、操作の順番を乱数で入れ替えても成り立つか（QI-21。design-and-verification.md 3.5）。
/// 実装前の受入テスト（qa が実装より先に書いた）。乱数の種は試験の引数（546・5463・54621）。落ちたときは種と操作の列（種類と番号だけ。値は出さない）を出す。
/// 試験の側に「期待の模型」（問診ごとの今の結び付けの患者、生きている画像、別の患者のものとして取り除いた画像、確かめた番号）を持ち、操作ごとに、
/// 3人の患者の受付の読み・画像の配信・DB の変更の番号を模型と照らす。
/// </summary>
public sealed class Issue546QuestionnaireOrderIndependenceTests : Issue546QuestionnaireTestBase
{
    private sealed class Model
    {
        public Person546? LinkedTo { get; set; }

        public List<string> LiveImages { get; } = [];

        public List<string> Misfiled { get; } = [];

        public bool HasEntry { get; set; }

        public int? ConfirmedThrough { get; set; }
    }

    [Theory]
    [InlineData(546)]
    [InlineData(5463)]
    [InlineData(54621)]
    [Trait("Req", "REQ-102-6")]
    [Trait("Req", "REQ-204-4")]
    public async Task QI21_random_sequences_of_questionnaire_operations_keep_content_on_the_linked_patient_only_and_never_serve_wrong_patient_images(int seed)
    {
        var w = await WorldAsync();
        Person546[] people = [w.P1, w.P2, w.P3];
        var models = new Dictionary<string, Model>(StringComparer.Ordinal);
        var transferred = new HashSet<string>(StringComparer.Ordinal);
        var random = new Random(seed);
        var trail = new List<string>();

        string Fail(string what) => $"種 {seed}、操作の列 [{string.Join(", ", trail)}]：{what}";
        Person546? FreePerson() => people.Where(p => models.Values.All(m => m.LinkedTo != p)).OrderBy(_ => random.Next()).FirstOrDefault();
        KeyValuePair<string, Model>? Linked() => models.Where(kv => kv.Value.LinkedTo is not null).OrderBy(_ => random.Next()).Cast<KeyValuePair<string, Model>?>().FirstOrDefault();

        for (var step = 0; step < 40; step++)
        {
            var op = random.Next(9);
            var linked = Linked();
            switch (op)
            {
                case 0 when FreePerson() is { } p:
                    var created = await CreateQOkAsync(w.Clerk, p);
                    models[created] = new Model { LinkedTo = p };
                    trail.Add("作成");
                    break;
                case 1 when linked is { } l && l.Value.LiveImages.Count < 10:
                    var (image, _) = await AttachOkAsync(w.Clerk, l.Key, l.Value.LinkedTo!, await ChangeNumberAsync(l.Key), Issue546ImageSamples.Jpeg(new() { Width = 8 + step }));
                    l.Value.LiveImages.Add(image);
                    trail.Add("添付");
                    break;
                case 2 when linked is { } l:
                    if (l.Value.ConfirmedThrough is null)
                    {
                        await EntryOkAsync(w.Clerk, l.Key, l.Value.LinkedTo!, await ChangeNumberAsync(l.Key), $"架空の申告{step}");
                    }
                    else
                    {
                        // 今の結び付けに確かめがあるので、理由なしは 400 で番号が進まない（6.4 の5。PR #933 の臨床安全 M1）。理由を付けて直す
                        var before = await ChangeNumberAsync(l.Key);
                        var refused = await EntryAsync(w.Clerk, l.Key, l.Value.LinkedTo!.PatientId, l.Value.LinkedTo.EncounterId, before, $"架空の申告{step}", []);
                        Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, Fail($"確かめの後の理由なしの入力が {(int)refused.StatusCode}"));
                        Assert.True(before == await ChangeNumberAsync(l.Key), Fail("確かめの後の理由なしの入力で番号が進んだ"));
                        await CorrectOkAsync(w.Clerk, l.Key, l.Value.LinkedTo!, before, $"架空の申告{step}");
                    }

                    l.Value.HasEntry = true;
                    trail.Add(l.Value.ConfirmedThrough is null ? "入力" : "入力（確かめの後。理由つき）");
                    break;
                case 3 when linked is { } l && (l.Value.HasEntry || l.Value.LiveImages.Count > 0):
                    var n = await ChangeNumberAsync(l.Key);
                    Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, l.Key, l.Value.LinkedTo!.PatientId, l.Value.LinkedTo.EncounterId, n)).StatusCode);
                    l.Value.ConfirmedThrough = n;
                    trail.Add("確かめ");
                    break;
                case 4 when linked is { } l && l.Value.LiveImages.Count > 0:
                    var target = l.Value.LiveImages[random.Next(l.Value.LiveImages.Count)];
                    var reason = new[] { "wrong_patient", "unreadable", "duplicate", "other" }[random.Next(4)];
                    await RemoveOkAsync(w.Clerk, l.Key, target, l.Value.LinkedTo!, await ChangeNumberAsync(l.Key), reason, reason == "other" ? "架空の理由" : null);
                    l.Value.LiveImages.Remove(target);
                    if (reason == "wrong_patient") l.Value.Misfiled.Add(target);
                    trail.Add($"取り除き（{reason}）");
                    break;
                case 5 when linked is { } l:
                    await UnlinkOkAsync(w.Clerk, l.Key, l.Value.LinkedTo!, await ChangeNumberAsync(l.Key));
                    l.Value.LinkedTo = null;
                    l.Value.ConfirmedThrough = null;
                    trail.Add("取消");
                    break;
                case 6 when models.FirstOrDefault(kv => kv.Value.LinkedTo is null) is { Key: not null } u && FreePerson() is { } p:
                    await RelinkOkAsync(w.Clerk, p, u.Key, await ChangeNumberAsync(u.Key));
                    u.Value.LinkedTo = p;
                    trail.Add("結び付け直し");
                    break;
                case 7 when linked is { } l && l.Value.LiveImages.Count < 10
                            && models.SelectMany(kv => kv.Value.Misfiled).FirstOrDefault(i => !transferred.Contains(i)) is { } source:
                    var moved = await TransferAsync(w.Clerk, l.Key, l.Value.LinkedTo!.PatientId, l.Value.LinkedTo.EncounterId, await ChangeNumberAsync(l.Key), source);
                    Assert.True(moved.StatusCode == HttpStatusCode.Created, Fail($"移しが {(int)moved.StatusCode}"));
                    transferred.Add(source);
                    l.Value.LiveImages.Add((string)(await JsonOf(moved))!["imageId"]!);
                    trail.Add("移し");
                    break;
                default:
                    // 別の患者の受付を開く（読むだけ）
                    var other = people[random.Next(people.Length)];
                    Assert.Equal(HttpStatusCode.OK, (await ReadAsync(w.Physician, other.EncounterId, other.PatientId)).StatusCode);
                    trail.Add("別の患者を開く");
                    break;
            }

            await CheckAsync(w, people, models, Fail);
        }
    }

    private async Task CheckAsync(World w, Person546[] people, Dictionary<string, Model> models, Func<string, string> fail)
    {
        foreach (var p in people)
        {
            var (read, raw) = await ReadOkAsync(w.Physician, p);
            var mine = models.SingleOrDefault(kv => kv.Value.LinkedTo == p);
            if (mine.Key is null)
            {
                Assert.True(read["questionnaire"] is null, fail("結び付いていない患者の読みに問診が出た"));
            }
            else
            {
                Assert.True((string?)read["questionnaire"]?["questionnaireId"] == mine.Key, fail("今の結び付けの問診が読みに出ない"));
                var images = read["questionnaire"]!["images"]!.AsArray().Select(i => (string)i!["imageId"]!).Order(StringComparer.Ordinal).ToArray();
                Assert.True(images.SequenceEqual(mine.Value.LiveImages.Order(StringComparer.Ordinal)), fail("読みの画像が模型と違う"));
                var n = await ChangeNumberAsync(mine.Key);
                var expected = mine.Value.ConfirmedThrough is null ? "unconfirmed" : mine.Value.ConfirmedThrough == n ? "confirmed" : "changed-after-confirmation";
                Assert.True((string?)read["questionnaire"]!["confirmation"]!["state"] == expected, fail($"確かめの状態が {expected} でない"));
                foreach (var misfiled in mine.Value.Misfiled)
                {
                    var served = await ContentAsync(w.Physician, mine.Key, misfiled, p.PatientId, p.EncounterId);
                    Assert.True(served.StatusCode == HttpStatusCode.Conflict, fail("別の患者のものとして取り除いた画像が配信された"));
                }
            }

            // ほかの問診の画像（生きているものも、取り除いたものも）の ID が、この患者の読みに出ない
            foreach (var (_, m) in models.Where(kv => kv.Key != mine.Key))
                foreach (var image in m.LiveImages.Concat(m.Misfiled))
                    Assert.False(raw.Contains(image, StringComparison.OrdinalIgnoreCase), fail("ほかの問診の画像がこの患者の読みに出た"));
        }

        // 変更の番号が問診ごとに飛ばない
        Assert.Equal(0L, await CountAdminAsync("""
            SELECT count(*) FROM (SELECT questionnaire_id, max(change_number) AS m, count(*) AS c FROM reception.questionnaire_change WHERE tenant_id = @t GROUP BY questionnaire_id) x WHERE m <> c
            """, ("t", w.Tenant.Id)));
    }
}
