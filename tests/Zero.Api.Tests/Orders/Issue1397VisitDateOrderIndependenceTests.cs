using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using static Zero.Api.Tests.Orders.Issue1397Support;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 操作の順番を乱数（種を固定）で入れ替えても、過去の記録と写す元の一覧の処方が、いつも自分の受診のものとして新しい受診の順に並ぶこと（#1397、リスクA。design-and-verification.md 3.5）。
/// 同じ読みの2人の患者に、受診・処方の確定・前の受付への処方・訂正・訂正の途中・取消を混ぜる。落ちたときは種と操作の列を出す（患者の情報は出さない）。
/// </summary>
[Trait("Issue", "1397")]
public sealed class Issue1397VisitDateOrderIndependenceTests : Issue540Base
{
    private sealed class Order(int patient, string encounterId, string id, string versionId)
    {
        public int Patient => patient;
        public string EncounterId => encounterId;
        public string Id => id;
        public string VersionId { get; set; } = versionId;
        public int VersionNumber { get; set; } = 1;
        public Correction? Open { get; set; }
        public bool Cancelled { get; set; }
    }

    private const int Steps = 24;

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-302-1")]
    [Trait("Req", "REQ-403-1")]
    [Trait("Hazard", "HZ-113")]
    [InlineData(1397)]
    [InlineData(20261228)]
    public async Task RD1_in_any_order_of_operations_every_prescription_is_listed_under_its_own_visit_newest_visit_first(int seed)
    {
        var random = new Random(seed);
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        string[] patients = [p1, p2];
        List<string>[] visits = [[e1], [e2]]; // 患者ごとの受付（古い順）
        var all = new List<Order>();
        var log = new List<string>();
        var done = new Dictionary<string, int>(StringComparer.Ordinal);

        // 始めの形：2人とも、最初の受付に処方が1つある
        for (var i = 0; i < 2; i++)
        {
            var (id, v) = await FinalizedRxAsync(s, m, patients[i], visits[i][0], Amount());
            all.Add(new Order(i, visits[i][0], id, v));
        }

        for (var step = 0; step < Steps; step++)
        {
            var who = random.Next(2);
            var alive = all.Where(r => r.Patient == who && !r.Cancelled).ToList();
            var op = random.Next(10) switch { 0 or 1 => "visit", 2 => "late", 3 or 4 or 5 => "correct", 6 => "start", 7 => "cancel", _ => "prescribe" };
            log.Add($"{step}:{op}@{who}");
            if (op is "correct" or "start" or "cancel" && alive.Count == 0)
            {
                continue;
            }

            var target = alive.Count == 0 ? null : alive[random.Next(alive.Count)];
            switch (op)
            {
                case "visit": // 日がたって、次の受診
                    await AgeAsync(Root.Database.AdminConnectionString, s.Tenant, random.Next(1, 20), Ct);
                    visits[who].Add(await CreateOkAsync(s.Clerk, CreateBody(patients[who], s)));
                    break;
                case "prescribe" or "late": // 最後の受付に書く、または前のどれかの受付に後から書く
                    var at = op == "prescribe" ? visits[who][^1] : visits[who][random.Next(visits[who].Count)];
                    var (id, v) = await FinalizedRxAsync(s, m, patients[who], at, Amount());
                    all.Add(new Order(who, at, id, v));
                    break;
                case "start" when target!.Open is null: // 訂正の途中のまま置く
                    target.Open = await StartCorrectionOkAsync(s.Physician, target.Id, patients[who], target.EncounterId, target.VersionId);
                    break;
                case "start":
                    continue;
                case "correct":
                    var c = target!.Open ?? await StartCorrectionOkAsync(s.Physician, target.Id, patients[who], target.EncounterId, target.VersionId);
                    var saved = await SaveRxAsync(s.Physician, target.Id, CorrectionSaveBody(patients[who], target.EncounterId, c.Revision, ReasonOk, StandardLine(m, 1, Amount())));
                    Assert.True(saved.StatusCode == HttpStatusCode.OK, Where($"訂正の保存が {(int)saved.StatusCode}"));
                    target.VersionId = await FinalizeRxOkAsync(s.Physician, target.Id, patients[who], target.EncounterId, (int)(await JsonOf(saved))!["revision"]!);
                    (target.VersionNumber, target.Open) = (target.VersionNumber + 1, null);
                    break;
                case "cancel" when target!.Open is null:
                    await CancelRxOkAsync(s.Physician, target.Id, patients[who], target.EncounterId, target.VersionId);
                    target.Cancelled = true;
                    break;
                default:
                    continue;
            }

            done[op] = done.GetValueOrDefault(op) + 1;
            for (var i = 0; i < 2; i++) await CheckAsync(i);
        }

        // 飛ばされるだけの操作がないこと（種を変えたら、ここで気づく）
        Assert.Equal(["cancel", "correct", "late", "prescribe", "start", "visit"], done.Keys.Order(StringComparer.Ordinal));

        string Amount() => random.Next(1, 9).ToString(CultureInfo.InvariantCulture);
        string Where(string what) => $"種 {seed}、操作 {string.Join(' ', log)}：{what}";

        async Task CheckAsync(int patient)
        {
            var encounters = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
            foreach (var e in visits[patient]) encounters[e] = await GetEncounterAsync(s.Clerk, e);
            var mine = all.Where(r => r.Patient == patient).ToList();

            var rows = Rows(await HistoryAsync(s.Physician, patients[patient], Ct, "?includeVoided=true"), "prescription");
            Check(rows, mine, "過去の記録（取消を含む）");
            foreach (var row in rows)
            {
                var expected = encounters[(string)row["encounterId"]!];
                Assert.True((string?)row["department"]?["id"] == (string)expected["department"]!["id"]!, Where("過去の記録の診療科が受付と違う"));
                Assert.True(row["acceptedAt"]?.GetValue<DateTimeOffset>() == expected["acceptedAt"]!.GetValue<DateTimeOffset>(), Where("過去の記録の受付の時刻が受付と違う"));
            }

            var sources = (await FixAsync(s.Physician, SourceItems(await SourcesOkAsync(s.Physician, visits[patient][^1])), Ct)).Select(x => x.Row).ToArray();
            Check(sources, mine.Where(r => !r.Cancelled).ToList(), "写す元");

            void Check(JsonNode[] actual, List<Order> expected, string list)
            {
                Assert.True(expected.Select(r => r.Id).Order().SequenceEqual(actual.Select(r => (string)r["prescriptionId"]!).Order()), Where($"{list}の処方が、その患者の処方と違う"));
                foreach (var row in actual)
                {
                    var rx = expected.Single(r => r.Id == (string)row["prescriptionId"]!);
                    Assert.True(rx.VersionId == (string)row["versionId"]! && rx.VersionNumber == (int)row["versionNumber"]!, Where($"{list}の版が今の版と違う"));
                    Assert.True((string?)row["serviceDate"] == (string)encounters[rx.EncounterId]["serviceDate"]!, Where($"{list}の受診の日が、その処方の受付と違う"));
                }

                var days = actual.Select(r => (string)r["serviceDate"]!).ToArray();
                Assert.True(days.SequenceEqual(days.OrderDescending(StringComparer.Ordinal)), Where($"{list}が受診の新しい順でない：{string.Join(' ', days)}"));
            }
        }
    }
}
