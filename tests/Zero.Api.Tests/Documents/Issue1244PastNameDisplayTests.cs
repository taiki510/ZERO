using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using S = Zero.Api.Tests.Records.Issue1244Support;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 過去の予診の版が、記録したときの項目の名前で読めること（#1244、リスクA。docs/specs/preinterview.md 17.6 の PI-23）の受入試験。実装より先に qa が書いた。
/// 名前の変更を試みて断られ、項目を使わなくして足し直しても、受付ごとの読み・版の一覧の全部の版・時系列・引用の候補・文書の候補（値の欄と測定値の一覧の欄）の
/// 5つの読みで、前の値の名前が変わらないことを、決まった並びと、乱数（種は固定）で並べた操作の両方で確かめる。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1244")]
public sealed class Issue1244PastNameDisplayTests : Issue550Base
{
    private const string Waist = "腹囲";
    private const string WaistStanding = "腹囲（立位）";

    /// <summary>場面：P1 の受付に、引用のための記録の下書きと、「腹囲」の値の欄を足した紹介状の下書きがある。Waist は「腹囲」の項目の ID。</summary>
    private sealed record Scene(QCtx Q, string WaistItem, S.Visit Visit, Draft Record, Doc Letter)
    {
        public string WeightItem => Q.Items[Weight];
        public Browser Admin => Q.V.Admin;
    }

    private async Task<Scene> SceneAsync()
    {
        var q = await QSetupAsync();
        var waist = await S.AddItemAsync(q.V.Admin, Waist);
        var template = await CreateTemplateOkAsync(q.V.Admin, "referral", "架空の紹介状",
            [.. ReferralFields(), With(F("waist", "value", "腹囲の欄"), ("unitText", "cm"), ("valueOrigin", "preinterview"), ("measurementItemId", waist))]);
        return new Scene(q, waist, new S.Visit(q.P1, q.E1, await AcceptedAtAsync(q.E1)), await NewDraftAsync(q.Doctor, q.P1, q.E1), await NewDocAsync(q.Doctor, q.E1, q.P1, template));
    }

    private static string[] Sort(IEnumerable<string> shown) => [.. shown.Order(StringComparer.Ordinal)];

    private static string Join(IEnumerable<string> shown) => string.Join("、", shown);

    /// <summary>引用の候補の測定値の「名前=値」。</summary>
    private static async Task<string[]> QuotableAsync(Scene s)
    {
        var json = await CandidatesAsync(s.Q.Doctor, s.Record);
        Assert.False((bool)json["preinterviewTruncated"]!);
        return Sort(json["preinterviewMeasurements"]!.AsArray().Select(m => $"{(string)m!["itemName"]!}={(string)m["value"]!}"));
    }

    /// <summary>文書の候補の「名前=値」。waist は「腹囲」の項目に結び付けた値の欄、measurements は測定値の一覧の欄。</summary>
    private static async Task<(string[] WaistField, string[] List)> InsertableAsync(Scene s)
    {
        var json = await CandidatesOfAsync(s.Q.Doctor, s.Letter);
        string[] Of(string field) => Sort(Objects(FieldIn(json, field)).Where(o => o.ContainsKey("insertable")).Select(o => $"{(string)o["itemName"]!}={(string)o["value"]!}"));
        return (Of("waist"), Of("measurements"));
    }

    // ---------- 決まった並び（設計メモ 17.6 の PI-23 の順） ----------

    [Fact]
    [Trait("Req", "PI-23")]
    [Trait("Hazard", "HZ-188")]
    [Trait("Req", "REQ-106")]
    public async Task PI23_past_versions_keep_the_name_in_every_reading_after_a_refused_rename_and_a_remade_item()
    {
        var s = await SceneAsync();
        var nurse = s.Q.Nurse;
        var first = await S.RecordAsync(nurse, s.Visit, (s.WaistItem, "cm", "85.0"), (s.WeightItem, "kg", "72.5"));
        first = await S.CorrectAsync(nurse, first, (s.WaistItem, "cm", "86.5"), (s.WeightItem, "kg", "72.5"));
        var voided = await S.RecordAsync(nurse, s.Visit, (s.WaistItem, "cm", "99.0"));
        await S.VoidAsync(nurse, voided);

        async Task CheckAsync(string when, string[][] versions, string[] waistField, string[] list, (S.Taken Taken, string[] Shown)? added = null)
        {
            // 全部の項目を読める職種（医師・看護師）のどちらでも同じ
            foreach (var reader in new[] { s.Q.Doctor, nurse })
            {
                var shown = await S.VersionsShownAsync(reader, first);
                Assert.Equal(Enumerable.Range(1, versions.Length), shown.Keys);
                for (var i = 0; i < versions.Length; i++) Assert.True(Sort(versions[i]).SequenceEqual(shown[i + 1]), $"{when}：版の一覧の第{i + 1}版が {Join(shown[i + 1])}");
                Assert.Equal([$"{Waist}=99.0"], (await S.VersionsShownAsync(reader, voided))[1]);
                foreach (var (what, byId) in new[] { ("受付ごとの読み", await S.EncounterShownAsync(reader, s.Visit)), ("時系列", await S.TimelineShownAsync(reader, s.Visit.PatientId)) })
                {
                    Assert.True(Sort(versions[^1]).SequenceEqual(byId[first.Id]), $"{when}：{what}が {Join(byId[first.Id])}");
                    Assert.True(byId[voided.Id] is [$"{Waist}=99.0"], $"{when}：{what}の取消した予診が {Join(byId[voided.Id])}");
                    if (added is { } a) Assert.True(Sort(a.Shown).SequenceEqual(byId[a.Taken.Id]), $"{when}：{what}の新しい予診が {Join(byId[a.Taken.Id])}");
                }
            }

            // 管理栄養士は標準の身長・体重だけを読む（設計メモ 6.8）：体重の行は同じ名前で出て、身長・体重のない予診は出ない（版の一覧は 404）
            var dietitian = s.Q.V.Dietitian;
            static string[] WeightOnly(string[] all) => [.. all.Where(v => v.StartsWith("体重=", StringComparison.Ordinal))];
            var narrow = await S.VersionsShownAsync(dietitian, first);
            Assert.Equal(Enumerable.Range(1, versions.Length), narrow.Keys);
            for (var i = 0; i < versions.Length; i++) Assert.True(WeightOnly(versions[i]).SequenceEqual(narrow[i + 1]), $"{when}：管理栄養士の版の一覧の第{i + 1}版が {Join(narrow[i + 1])}");
            await S.ExpectAsync(await dietitian.GetAsync($"/api/preinterviews/{voided.Id}/versions?patientId={voided.Visit.PatientId}&encounterId={voided.Visit.EncounterId}"), HttpStatusCode.NotFound, "管理栄養士が、腹囲だけの予診の版を読む");
            foreach (var (what, byId) in new[] { ("受付ごとの読み", await S.EncounterShownAsync(dietitian, s.Visit)), ("時系列", await S.TimelineShownAsync(dietitian, s.Visit.PatientId)) })
            {
                Assert.True(byId.Keys.SequenceEqual([first.Id]), $"{when}：管理栄養士の{what}に出た予診が {byId.Count} 件（1件目の予診だけのはず）");
                Assert.True(WeightOnly(versions[^1]).SequenceEqual(byId[first.Id]), $"{when}：管理栄養士の{what}が {Join(byId[first.Id])}");
            }

            Assert.Equal(list, await QuotableAsync(s));
            var insertable = await InsertableAsync(s);
            Assert.Equal(waistField, insertable.WaistField);
            Assert.Equal(list, insertable.List);
        }

        string[] v1 = [$"{Waist}=85.0", "体重=72.5"], v2 = [$"{Waist}=86.5", "体重=72.5"];
        await CheckAsync("名前の変更の前", [v1, v2], [$"{Waist}=86.5"], Sort(v2));

        // 名前の変更を試みて断られる
        await S.ExpectProblemAsync(await S.RenameAsync(s.Admin, s.WaistItem, WaistStanding), HttpStatusCode.BadRequest, S.ImmutableField, "名前の変更");
        await CheckAsync("断られた後", [v1, v2], [$"{Waist}=86.5"], Sort(v2));

        // 「腹囲」を使わなくして「腹囲（立位）」を足す
        await S.SetActiveAsync(s.Admin, s.WaistItem, false);
        var standing = await S.AddItemAsync(s.Admin, WaistStanding);
        await CheckAsync("足し直した後", [v1, v2], [$"{Waist}=86.5"], Sort(v2));

        // 使わない「腹囲」を持ち越した第3版と、新しい項目で測った予診
        first = await S.CorrectAsync(nurse, first, (s.WaistItem, "cm", "86.5"), (s.WeightItem, "kg", "72.9"));
        var fresh = await S.RecordAsync(nurse, s.Visit, (standing, "cm", "88.0"));
        string[] v3 = [$"{Waist}=86.5", "体重=72.9"], added = [$"{WaistStanding}=88.0"];
        await CheckAsync("新しい予診の後", [v1, v2, v3], [$"{Waist}=86.5"], Sort([.. v3, .. added]), (fresh, added));
        Assert.Equal((Waist, WaistStanding), (await S.StoredNameAsync(Root.Database, s.WaistItem), await S.StoredNameAsync(Root.Database, standing)));
    }

    // ---------- 順番を変えても（docs/process/design-and-verification.md 3.5） ----------

    private const int Steps = 40;
    private const int MaxPreinterviews = 7;

    private enum Op { Record, Correct, Void, Rename, Range, Deactivate, Activate, Add }

    private sealed class Item(string id, string name)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public bool Active { get; set; } = true;
    }

    /// <summary>試験が覚えている予診：記録したときに画面に出ていた名前と値を、版ごとに持つ。</summary>
    private sealed class Remembered(S.Taken taken)
    {
        public S.Taken Taken { get; set; } = taken;
        public List<List<(Item Item, string Value)>> Versions { get; } = [];
        public bool Voided { get; set; }
        public string[] Shown(int version) => Sort(Versions[version - 1].Select(v => $"{v.Item.Name}={v.Value}"));
        public string[] Current => Shown(Versions.Count);
    }

    /// <summary>
    /// 予診の記録・訂正・取消と、項目の名前の変更の試み・範囲の変更・使う／使わない・足すを、乱数で並べて流す。1つの操作ごとに、5つの読みのすべてで、
    /// どの版の名前も「記録したときの名前」のままであることと、名前の変更がどの項目でも断られ、名前が変わっていないことを確かめる。
    /// </summary>
    [Theory]
    [Trait("Req", "PI-23")]
    [Trait("Hazard", "HZ-188")]
    [InlineData(1244)]
    [InlineData(12440)]
    public async Task PI23_every_version_keeps_the_name_it_was_recorded_with_in_any_order_of_item_and_preinterview_operations(int seed)
    {
        var random = new Random(seed);
        var s = await SceneAsync();
        var weight = new Item(s.WeightItem, "体重");
        var items = new List<Item> { new(s.WaistItem, Waist) };
        var pres = new List<Remembered>();
        var done = Enum.GetValues<Op>().ToDictionary(op => op, _ => 0);
        var refusedSameName = 0;
        var log = new List<string>();
        string Value() => ((600 + random.Next(500)) / 10m).ToString("F1", CultureInfo.InvariantCulture);
        T? Pick<T>(IEnumerable<T> from) where T : class => from.ToList() is { Count: > 0 } list ? list[random.Next(list.Count)] : null;
        (string, string, string)[] Sent(List<(Item Item, string Value)> values) => [.. values.Select(v => (v.Item.Id, v.Item == weight ? "kg" : "cm", v.Value))];

        async Task<bool> RunAsync(Op op)
        {
            switch (op)
            {
                case Op.Record:
                {
                    if (pres.Count >= MaxPreinterviews) return false;
                    var values = items.Where(i => i.Active && random.Next(4) > 0).Append(weight).Select(i => (i, Value())).ToList();
                    pres.Add(new Remembered(await S.RecordAsync(s.Q.Nurse, s.Visit, Sent(values))) { Versions = { values } });
                    return true;
                }
                case Op.Correct:
                {
                    if (Pick(pres.Where(p => !p.Voided)) is not { } pre) return false;
                    // 使わない項目の値は持ち越し、使う項目は測り直す。まだない項目を1つ足すこともある
                    var values = pre.Versions[^1].Select(v => v.Item.Active ? (v.Item, Value()) : v).ToList();
                    if (Pick(items.Where(i => i.Active && values.All(v => v.Item != i))) is { } more) values.Add((more, Value()));
                    pre.Taken = await S.CorrectAsync(s.Q.Nurse, pre.Taken, Sent(values));
                    pre.Versions.Add(values);
                    return true;
                }
                case Op.Void:
                {
                    if (pres.Count(p => !p.Voided) < 2 || Pick(pres.Where(p => !p.Voided)) is not { } pre) return false;
                    await S.VoidAsync(s.Q.Nurse, pre.Taken);
                    return pre.Voided = true;
                }
                case Op.Rename:
                {
                    var item = Pick(items.Append(weight))!;
                    var name = Pick(new[] { Waist, WaistStanding, "着衣の体重", item.Name + " ", item.Name + S.Invisible }.Where(n => n != item.Name))!;
                    await S.ExpectProblemAsync(await S.RenameAsync(s.Admin, item.Id, name), HttpStatusCode.BadRequest, S.ImmutableField, $"「{item.Name}」を「{name}」に変える");
                    return true;
                }
                case Op.Range:
                {
                    var item = Pick(items.Append(weight))!;
                    await S.ExpectAsync(await S.ChangeAsync(s.Admin, item.Id, b => (b["rangeLow"], b["rangeHigh"], b["displayOrder"]) = (random.Next(1, 50), 300, random.Next(1, 99))), HttpStatusCode.OK, "範囲");
                    return true;
                }
                case Op.Deactivate:
                {
                    if (Pick(items.Where(i => i.Active)) is not { } item) return false;
                    await S.SetActiveAsync(s.Admin, item.Id, false);
                    item.Active = false;
                    return true;
                }
                case Op.Activate:
                {
                    if (Pick(items.Where(i => !i.Active)) is not { } item) return false;
                    if (items.Any(i => i.Active && i.Name == item.Name))
                    {
                        await S.ExpectProblemAsync(await S.ChangeAsync(s.Admin, item.Id, b => b["active"] = true), HttpStatusCode.Conflict, S.NameExists, "同じ名前の項目がある「使う」");
                        refusedSameName++;
                        return false;
                    }

                    await S.SetActiveAsync(s.Admin, item.Id, true);
                    return item.Active = true;
                }
                default:
                {
                    var name = Pick([Waist, WaistStanding, "足囲"])!;
                    if (items.Any(i => i.Active && i.Name == name))
                    {
                        await S.ExpectProblemAsync(await s.Admin.PostAsync(S.AdminItems, S.ItemBody(name)), HttpStatusCode.Conflict, S.NameExists, "同じ名前を足す");
                        refusedSameName++;
                        return false;
                    }

                    items.Add(new Item(await S.AddItemAsync(s.Admin, name), name));
                    return true;
                }
            }
        }

        async Task CheckAsync()
        {
            foreach (var item in items.Append(weight))
                Assert.True(await S.StoredNameAsync(Root.Database, item.Id) == item.Name, $"項目「{item.Name}」の名前が変わった");
            foreach (var pre in pres)
            {
                var shown = await S.VersionsShownAsync(s.Q.Doctor, pre.Taken);
                Assert.Equal(pre.Versions.Count, shown.Count);
                foreach (var (number, names) in shown) Assert.True(pre.Shown(number).SequenceEqual(names), $"版の一覧の第{number}版が {Join(names)}（{Join(pre.Shown(number))} のはず）");
            }

            foreach (var (what, byId) in new[] { ("受付ごとの読み", await S.EncounterShownAsync(s.Q.Doctor, s.Visit)), ("時系列", await S.TimelineShownAsync(s.Q.Doctor, s.Visit.PatientId)) })
            {
                Assert.Equal(pres.Count, byId.Count);
                foreach (var pre in pres) Assert.True(pre.Current.SequenceEqual(byId[pre.Taken.Id]), $"{what}が {Join(byId[pre.Taken.Id])}（{Join(pre.Current)} のはず）");
            }

            var live = pres.Where(p => !p.Voided).ToList();
            var all = Sort(live.SelectMany(p => p.Current));
            Assert.Equal(all, await QuotableAsync(s));
            var insertable = await InsertableAsync(s);
            Assert.Equal(all, insertable.List);
            Assert.Equal(Sort(live.SelectMany(p => p.Versions[^1]).Where(v => v.Item.Id == s.WaistItem).Select(v => $"{Waist}={v.Value}")), insertable.WaistField);
        }

        // 最後に、守りに当たる順番を必ず1度通す（足す → 測る → 使わなくする → 名前を変えてみる → 持ち越して訂正する）
        Op[] tail = [Op.Record, Op.Record, Op.Correct, Op.Range, Op.Deactivate, Op.Rename, Op.Correct, Op.Add, Op.Activate, Op.Void];
        foreach (var op in Enumerable.Range(0, Steps).Select(_ => (Op)random.Next(done.Count)).Concat(tail))
        {
            log.Add(op.ToString());
            try
            {
                if (await RunAsync(op)) done[op]++;
                await CheckAsync();
            }
            catch (Exception ex)
            {
                throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列 {string.Join(" ", log)}：{(ex is Xunit.Sdk.XunitException ? ex.Message : ex.ToString())}");
            }
        }

        Assert.True(done.Values.All(n => n > 0) && refusedSameName > 0,
            $"種 {seed}：1度も成功していない操作がある（{string.Join("・", done.Select(d => $"{d.Key} {d.Value}"))}・同じ名前の断り {refusedSameName}）");
        Assert.True(pres.Any(p => p.Versions.Count > 1 && p.Versions[^1].Any(v => !v.Item.Active)), $"種 {seed}：使わない項目を持ち越した訂正が1度もない");
    }
}
