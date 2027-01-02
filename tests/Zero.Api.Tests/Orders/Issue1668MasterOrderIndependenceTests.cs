using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using static Zero.Api.Tests.Orders.MasterFiles;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 読み込み・切り替え・断られる操作・処方の確定を、乱数（種を固定）で入れ替えても成り立つこと（#1668 の実装A、リスクA。design-and-verification.md 3.5）。
/// 実装前の受入テスト（qa が実装より先に書いた）。操作ごとに、次を確かめる：
/// I1 確定した処方と、それが指すマスタの行の値は、確定したときのまま（HZ-116）。
/// I2 一度入った版の行は変わらず、消えない。
/// I3 版のある種類には、必ず今の版がある。今の版は、最初の読み込みと --use-master でだけ変わる。
/// I4 別の医療機関（同じ出典・版で、中身の違うマスタを持つ）の行は、1つも変わらない。
/// I5 監査は、成功した読み込みと切り替えの分だけ増える。
/// </summary>
[Trait("Issue", "1668")]
[Trait("Status", "Pending")]
public sealed class Issue1668MasterOrderIndependenceTests : Issue1668TestBase
{
    private const int Steps = 40;
    /// <summary>先に決まった並びで1回ずつ通してから、乱数で並べる（選ばれない操作があっても、どの操作も1回は成り立つ）。</summary>
    private static readonly string[] Opening = ["使えない処方", "読み込む", "確定する", "読み込む", "打ち直し違いの切り替え", "切り替える", "確定する", "中身の違う同じ版", "壊れたファイル", "読み込み直し"];

    private static readonly string[] Versions = ["2027.4.1", "2027.4.2", "2027.4.3"];

    /// <summary>版ごとに、含量（100・200・300 mg）と用法の回数が違う。</summary>
    private static JsonObject FileOf(int i, bool tampered = false) => File_(Versions[i],
        ("drugs", [Tablet("KY0001", "架空順番薬錠", tampered ? "999" : $"{(i + 1) * 100}")]), ("usages", [Usage("KV0001", "架空順番の用法", i + 1)]));

    [Theory]
    [InlineData(1668)]
    [InlineData(16681)]
    [InlineData(166811)]
    [Trait("Req", "REQ-402")]
    [Trait("Req", "NFR-015")]
    [Trait("Hazard", "HZ-116")]
    public async Task In_any_order_of_loads_switches_refusals_and_prescriptions_what_was_finalized_and_loaded_never_changes(int seed)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync();
        var other = await CreateTenantAsync("kakuu-03", "架空第三クリニック");
        await LoadJsonOkAsync(other, FileOf(0, tampered: true));
        var untouched = Of(await EverythingAsync(), other.Id);
        var patient = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var encounter = await CreateOkAsync(s.Clerk, CreateBody(patient, s));

        var loaded = new Dictionary<int, List<string>>();
        var current = new Dictionary<string, int>();
        List<string> finalized = [];
        var audits = 0;
        var done = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var log = new List<string>();

        var operations = Opening.Concat(Enumerable.Range(0, Steps).Select(_ => "乱数")).ToList();
        foreach (var planned in operations)
        {
            var operation = planned != "乱数" ? planned : random.Next(8) switch
            {
                0 => "読み込む", 1 or 2 => "切り替える", 3 or 4 => "確定する", 5 => "打ち直し違いの切り替え", 6 => "中身の違う同じ版", _ => random.Next(2) == 0 ? "壊れたファイル" : "読み込み直し",
            };
            log.Add(operation);
            try
            {
                if (!await TryAsync(operation)) continue;
                done[operation] = done.GetValueOrDefault(operation) + 1;
                await AssertInvariantsAsync();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Assert.Fail($"種 {seed}、{log.Count} 番目で落ちた。操作の列：{string.Join(" → ", log)}\n{ex.Message}");
            }
        }

        foreach (var operation in new[] { "読み込む", "切り替える", "確定する", "打ち直し違いの切り替え", "中身の違う同じ版", "壊れたファイル", "読み込み直し" })
            Assert.True(done.GetValueOrDefault(operation) >= 1, $"種 {seed}：「{operation}」が1回も成り立っていない");
        Assert.Equal(Versions.Length, loaded.Count);
        Assert.True(finalized.Count >= 2);

        async Task<bool> TryAsync(string operation)
        {
            using var folder = new MasterFolder();
            switch (operation)
            {
                case "使えない処方": // マスタのない医療機関では、処方の行を足せない
                    var (rx, revision) = await CreateRxOkAsync(s.Physician, encounter, patient);
                    var nowhere = new MasterIds(Guid.NewGuid(), Guid.NewGuid());
                    Assert.Equal(HttpStatusCode.Conflict, (await SaveRxAsync(s.Physician, rx, RxSaveBody(patient, encounter, revision, Line(nowhere, 1, "KY0001", Uniform("1"), "KV0001")))).StatusCode);
                    return true;
                case "読み込む":
                    var fresh = Enumerable.Range(0, Versions.Length).Where(i => !loaded.ContainsKey(i)).ToArray();
                    if (fresh.Length == 0) return false;
                    var next = fresh[random.Next(fresh.Length)];
                    var first = loaded.Count == 0;
                    await LoadJsonOkAsync(s.Tenant, FileOf(next));
                    loaded[next] = await BothRowsAsync(next);
                    if (first) (current["drug"], current["usage"]) = (next, next);
                    audits += first ? 4 : 2;
                    return true;
                case "切り替える":
                    var kind = random.Next(2) == 0 ? "drug" : "usage";
                    var targets = loaded.Keys.Where(i => i != current[kind]).Order().ToArray();
                    if (targets.Length == 0) return false;
                    var target = targets[random.Next(targets.Length)];
                    await UseOkAsync(s.Tenant, kind, Versions[target]);
                    current[kind] = target;
                    audits += 2;
                    return true;
                case "確定する":
                    await PrescribeWithCurrentAsync();
                    finalized = await FinalizedWithMasterRowsAsync(s.Tenant);
                    return true;
                case "打ち直し違いの切り替え":
                    if (loaded.Count < 2) return false;
                    var wrong = loaded.Keys.Where(i => i != current["drug"]).Order().First();
                    (await UseAsync(s.Tenant, "drug", Versions[wrong], new TypedLines(Versions[current["drug"]]))).AssertExit(1);
                    return true;
                case "中身の違う同じ版":
                    (await LoadAsync(s.Tenant, folder.Write("master.json", FileOf(loaded.Keys.Order().First(), tampered: true)), Versions[loaded.Keys.Order().First()])).AssertExit(1);
                    return true;
                case "壊れたファイル":
                    var broken = FileOf(random.Next(Versions.Length));
                    broken["drugs"]![0]!["strength"]!["amount"] = "1e3";
                    (await LoadAsync(s.Tenant, folder.Write("master.json", broken), (string)broken["version"]!)).AssertExit(1);
                    return true;
                default:
                    var again = loaded.Keys.Order().ToArray()[random.Next(loaded.Count)];
                    await LoadJsonOkAsync(s.Tenant, FileOf(again));
                    return true;
            }
        }

        async Task PrescribeWithCurrentAsync()
        {
            var m = new MasterIds(await ReleaseIdAsync(s.Tenant, "drug", Versions[current["drug"]]), await ReleaseIdAsync(s.Tenant, "usage", Versions[current["usage"]]));
            var (rx, revision) = await CreateRxOkAsync(s.Physician, encounter, patient);
            revision = await SaveRxOkAsync(s.Physician, rx, patient, encounter, revision, Line(m, 1, "KY0001", Uniform("1"), "KV0001", "28"));
            await FinalizeRxOkAsync(s.Physician, rx, patient, encounter, revision);
        }

        async Task<List<string>> BothRowsAsync(int i) =>
            [.. (await RowsAsync(await ReleaseIdAsync(s.Tenant, "drug", Versions[i]))).Concat(await RowsAsync(await ReleaseIdAsync(s.Tenant, "usage", Versions[i]))).Order(StringComparer.Ordinal)];

        async Task AssertInvariantsAsync()
        {
            Assert.Equal(finalized, await FinalizedWithMasterRowsAsync(s.Tenant)); // I1
            foreach (var (i, rows) in loaded) Assert.Equal(rows, await BothRowsAsync(i)); // I2
            Assert.Equal(loaded.Count * 2, (await ReleasesAsync(s.Tenant)).Count);
            Assert.Equal(current.ToDictionary(c => c.Key, c => $"{Source}|{Versions[c.Value]}"), await CurrentAsync(s.Tenant)); // I3
            await AssertEveryKindWithAReleaseHasACurrentOneAsync(log[^1]);
            TenantExport.Issue1634ImportRetryTestBase.AssertNothingChanged(untouched, Of(await EverythingAsync(), other.Id), log[^1]); // I4
            Assert.Equal(audits, (await MasterAuditAsync(s.Tenant)).Count); // I5
        }
    }
}
