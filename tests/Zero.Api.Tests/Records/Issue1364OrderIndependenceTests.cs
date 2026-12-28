using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 操作の順番を乱数（種を固定）で入れ替えても、前の受診の読みがいつも正しい患者・正しい受診・今の版だけを返すこと（#1364、リスクA。design-and-verification.md 3.5）。
/// 同じ読みの2人の患者に、受付・確定・訂正・取消・下書き・受付の取消を並べ、応答を、試験が持つ「あるべき姿」と全部の受付で比べる。前提は <see cref="Issue1364TestBase"/>。
/// </summary>
[Trait("Issue", "1364")]
[Trait("Status", "Pending")]
public sealed class Issue1364OrderIndependenceTests : Issue1364TestBase
{
    private const int Steps = 45;

    private sealed class Item(string id, string version)
    {
        public string Id { get; } = id;
        public string Version { get; set; } = version;
        public int Number { get; set; } = 1;
        public bool Gone { get; set; }
    }

    private sealed class Visit(string id, int day)
    {
        public string Id { get; } = id;
        public int Day { get; } = day;
        public bool Cancelled { get; set; }
        public List<Item> Soaps { get; } = [];
        public List<Item> Rxs { get; } = [];
        public int SoapDrafts { get; set; }
        public int RxDrafts { get; set; }
        public bool Untouched => Soaps.Count + Rxs.Count + SoapDrafts + RxDrafts == 0;
    }

    /// <summary>患者の受付（作った順＝時刻の順）から、受付 self を開いたときの「あるべき姿」を文字にする。</summary>
    private static string Expected(List<Visit> visits, Visit self)
    {
        var at = visits.IndexOf(self);
        var before = visits.Take(at).Where(v => !v.Cancelled).Reverse().ToList();
        static string Items(IEnumerable<Item> items) => string.Join("+", items.Where(i => !i.Gone).Select(i => $"{i.Id}/{i.Version}/{i.Number}"));
        var lines = before.Select(v =>
            $"{v.Id} 記録[{Items(v.Soaps)}] 取消{v.Soaps.Count(i => i.Gone)} 下書き{v.SoapDrafts} 処方[{Items(v.Rxs)}] 取消{v.Rxs.Count(i => i.Gone)} 下書き{v.RxDrafts}").ToList();
        var earlier = before.Where(v => v.Day < self.Day).ToList();
        int? visitDay = earlier.Count == 0 ? null : earlier.Max(v => v.Day);
        lines.Add("前回 " + string.Join(",", earlier.Where(v => v.Day == visitDay).Select(v => v.Id).Order(StringComparer.Ordinal)));
        foreach (var (name, items, drafts) in new (string, Func<Visit, List<Item>>, Func<Visit, int>)[] { ("記録", v => v.Soaps, v => v.SoapDrafts), ("処方", v => v.Rxs, v => v.RxDrafts) })
        {
            var having = earlier.Where(v => items(v).Exists(i => !i.Gone)).ToList();
            int? day = having.Count == 0 ? null : having.Max(v => v.Day);
            var skipped = earlier.Count(v => v.Day < visitDay && (day is null || v.Day >= day) && !items(v).Exists(i => !i.Gone) && (items(v).Exists(i => i.Gone) || drafts(v) > 0));
            lines.Add($"前回の{name} {string.Join(",", having.Where(v => v.Day == day).Select(v => v.Id).Order(StringComparer.Ordinal))} 飛ばした受診 {(day == visitDay ? 0 : skipped)}");
        }

        lines.Add($"後の受診 {visits.Skip(at + 1).Any(v => !v.Cancelled)}");
        return string.Join("\n", lines);
    }

    /// <summary>応答を、<see cref="Expected"/> と同じ形の文字にする。</summary>
    private static string Actual(JsonNode json)
    {
        static string Items(JsonNode visit, string array, string id) =>
            string.Join("+", Arr(visit, array).Select(r => $"{(string)r[id]!}/{(string)r["versionId"]!}/{(int)r["versionNumber"]!}"));
        var lines = Arr(json, "visits").Select(v =>
            $"{(string)v["encounterId"]!} 記録[{Items(v, "records", "recordId")}] 取消{(int)v["voidedRecordCount"]!} 下書き{Arr(v, "recordDrafts").Length} " +
            $"処方[{Items(v, "prescriptions", "prescriptionId")}] 取消{(int)v["cancelledPrescriptionCount"]!} 下書き{Arr(v, "prescriptionDrafts").Length}").ToList();
        string Pointed(string part) => string.Join(",", Arr(json["previous"]![part]!, "encounterIds").Select(x => (string)x!).Order(StringComparer.Ordinal));
        lines.Add("前回 " + Pointed("visit"));
        lines.Add($"前回の記録 {Pointed("records")} 飛ばした受診 {Skipped(json, "records")}");
        lines.Add($"前回の処方 {Pointed("prescriptions")} 飛ばした受診 {Skipped(json, "prescriptions")}");
        lines.Add($"後の受診 {(bool)json["hasLaterVisits"]!}");
        return string.Join("\n", lines);
    }

    [Theory]
    [Trait("Req", "REQ-302-1")]
    [Trait("Hazard", "HZ-006")]
    [Trait("Hazard", "HZ-121")]
    [Trait("Hazard", "HZ-139")]
    [InlineData(1364)]
    [InlineData(20261229)]
    public async Task PV_in_any_order_of_operations_on_two_same_kana_patients_each_visit_shows_only_its_own_patients_earlier_visits_and_live_versions(int seed)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var patients = new List<(string Id, List<Visit> Visits)>();
        foreach (var person in new[] { 1, 2 }) patients.Add(((await RegisterOkAsync(s.Clerk, Person(person))).Id, []));
        var day = 0;
        var log = new List<string>();
        var done = new Dictionary<string, int>(StringComparer.Ordinal);

        T Pick<T>(IReadOnlyList<T> list) => list[random.Next(list.Count)];
        string[] kinds = ["受付", "受付", "記録確定", "記録確定", "処方確定", "処方確定", "記録訂正", "処方訂正", "記録取消", "処方取消", "記録下書き", "処方下書き", "受付取消", "日を進める"];
        for (var step = 0; step < Steps; step++)
        {
            var which = random.Next(2);
            var (p, visits) = patients[which];
            var open = visits.Where(v => !v.Cancelled).ToList();
            var soaps = open.SelectMany(v => v.Soaps.Where(i => !i.Gone).Select(i => (Visit: v, Item: i))).ToList();
            // 記録の確定は、同じ受付に処方の下書き（新しいもの）があると止まり、自分の記録の下書きは受付に1件まで（今の口の決まり）
            var writable = open.Where(v => v.SoapDrafts == 0).ToList();
            var finalizable = writable.Where(v => v.RxDrafts == 0).ToList();
            var correctable = soaps.Where(x => x.Visit.RxDrafts == 0).ToList();
            var rxs = open.SelectMany(v => v.Rxs.Where(i => !i.Gone).Select(i => (Visit: v, Item: i))).ToList();
            // 同じ日の受付は診療科を分けた2つまで。当てはまる対象がない操作は、受付を作るか日を進める操作に替える（飛ばして数を減らさない）
            var today = visits.Where(v => v.Day == day).ToList();
            bool Possible(string k) => k switch
            {
                "受付" => today.Count < 2,
                "処方確定" or "処方下書き" => open.Count > 0,
                "記録確定" => finalizable.Count > 0,
                "記録下書き" => writable.Count > 0,
                "記録訂正" => correctable.Count > 0,
                "記録取消" => soaps.Count > 0,
                "処方訂正" or "処方取消" => rxs.Count > 0,
                "受付取消" => today.Exists(v => !v.Cancelled && v.Untouched),
                _ => true,
            };
            // どの操作も1回は行うように、まだ行っていない操作ができるなら、4回に1回はそこから選ぶ
            var untried = kinds.Distinct().Where(k => !done.ContainsKey(k) && Possible(k)).ToList();
            var kind = untried.Count > 0 && random.Next(4) == 0 ? Pick(untried) : Pick(kinds);
            if (!Possible(kind)) kind = today.Count < 2 ? "受付" : "日を進める";
            log.Add($"{kind}({which})");
            switch (kind)
            {
                case "受付":
                    visits.Add(new Visit(await VisitAsync(s, p, diabetes: today.Count == 1), day));
                    break;
                case "日を進める":
                    await AgeAsync(s.Tenant, 1);
                    day++;
                    break;
                case "受付取消":
                    var gone = today.First(v => !v.Cancelled && v.Untouched);
                    await CancelVisitAsync(s, gone.Id, p);
                    gone.Cancelled = true;
                    break;
                case "記録確定":
                    var e = Pick(finalizable);
                    var soap = await SoapAsync(s.Physician, p, e.Id, "架空の計画");
                    e.Soaps.Add(new Item(soap.RecordId, soap.VersionId));
                    break;
                case "記録下書き":
                    e = Pick(writable);
                    await SoapDraftAsync(s.Physician, p, e.Id, "架空の下書き");
                    e.SoapDrafts++;
                    break;
                case "記録訂正":
                    var (visit, item) = Pick(correctable);
                    item.Version = (await CorrectSoapAsync(s.Physician, new Soap(item.Id, item.Version, p, visit.Id), "架空の計画（訂正）")).VersionId;
                    item.Number++;
                    break;
                case "記録取消":
                    (visit, item) = Pick(soaps);
                    await VoidRecordAsync(s.Physician, new Soap(item.Id, item.Version, p, visit.Id));
                    item.Gone = true;
                    break;
                case "処方確定":
                    e = Pick(open);
                    var (rx, version) = await FinalizedRxAsync(s, m, p, e.Id);
                    e.Rxs.Add(new Item(rx, version));
                    break;
                case "処方下書き":
                    e = Pick(open);
                    await RxDraftAsync(s.Physician, m, p, e.Id);
                    e.RxDrafts++;
                    break;
                case "処方訂正":
                    (visit, item) = Pick(rxs);
                    item.Version = await CorrectOkAsync(s, m, item.Id, p, visit.Id, item.Version);
                    item.Number++;
                    break;
                case "処方取消":
                    (visit, item) = Pick(rxs);
                    await CancelRxOkAsync(s.Physician, item.Id, p, visit.Id, item.Version);
                    item.Gone = true;
                    break;
            }

            done[kind] = done.GetValueOrDefault(kind) + 1;
            if (visits.Count == 0) continue;
            await CheckAsync(p, visits, visits[^1]); // 操作のたびに、その患者のいちばん新しい受付から
        }

        // 終わりに、2人の患者のすべての受付から（取消した受付・前の日の受付からも）
        foreach (var (p, visits) in patients)
            foreach (var self in visits)
                await CheckAsync(p, visits, self);

        Assert.True(kinds.Distinct().All(done.ContainsKey), $"種 {seed} で一度も行わなかった操作がある：{string.Join("、", kinds.Distinct().Where(k => !done.ContainsKey(k)))}");
        Assert.All(patients, patient => Assert.InRange(patient.Visits.Count, 2, 20)); // 20件で切れる前の数（切り方は Issue1364PagingAcceptanceTests）

        async Task CheckAsync(string p, List<Visit> visits, Visit self)
        {
            var json = await PreviousOkAsync(s.Physician, self.Id, p);
            AssertEveryPatientIs(json, p);
            var (expected, actual) = (Expected(visits, self), Actual(json));
            Assert.True(expected == actual, $"種 {seed}、操作 {string.Join(" → ", log)}\n受付 {self.Id} から読んだとき\n--- あるべき\n{expected}\n--- 実際\n{actual}");
        }
    }
}
