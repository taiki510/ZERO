using System.Net;

namespace Zero.Api.Tests.Patients.Insurance;

/// <summary>
/// 患者の取り違えの防御（HZ-013）を、操作の順番を乱数で変えても成り立つかで確かめる（docs/process/design-and-verification.md 3.5）。
/// 2人の患者と2人の医事職員で、記録・直す・取り消す・確かめを、パスの患者と本文の患者を乱数で選んで並べる。操作ごとに、
/// 期待する応答（件の持ち主でないパスは 404、本文とパスが違えば 409、それ以外は 201）と、両方の患者の有効な保険の一覧が
/// 模型と一致することを確かめる。落ちたら、種と操作の列（種類と番号だけ。値は出さない）を出す。
/// </summary>
public sealed class Issue90InsuranceOrderTests : Issue90InsuranceTestBase
{
    [Theory]
    [Trait("Req", "NFR-027-3")]
    [Trait("Hazard", "HZ-013")]
    [InlineData(90001)]
    [InlineData(90002)]
    public async Task Issue90_HZ013_操作の順番を乱数で変えても保険は記録した患者だけに付き別の患者の操作は何も書かない(int seed)
    {
        var (_, s) = await SetUpStaffAsync();
        string[] patients = [await NewPatientAsync(s.Clerk, 1), await NewPatientAsync(s.Clerk, 2)];
        var clerks = new[] { s.Clerk, s.Clerk2 };
        var random = new Random(seed);
        var owner = new Dictionary<string, int>(); // 件 → 持ち主の患者の番号
        var current = new Dictionary<string, string>(); // 有効な件 → 今の版
        var log = new List<string>();
        var counter = 0;

        for (var step = 0; step < 30; step++)
        {
            var op = current.Count == 0 ? 0 : random.Next(4);
            var path = random.Next(2);
            var bodyPatient = random.Next(10) < 3 ? 1 - path : path; // 3割で本文の患者を取り違える
            var clerk = clerks[random.Next(2)];
            HttpResponseMessage response;
            HttpStatusCode expected;
            string? target = null;
            if (op == 0)
            {
                counter++;
                response = await RecordAsync(clerk, patients[path], Medical(insurer: InsurerNumber(10 + counter)), bodyPatientId: patients[bodyPatient]);
                expected = path == bodyPatient ? HttpStatusCode.Created : HttpStatusCode.Conflict;
            }
            else
            {
                target = current.Keys.OrderBy(k => k, StringComparer.Ordinal).ElementAt(random.Next(current.Count));
                var mine = owner[target] == path;
                expected = !mine ? HttpStatusCode.NotFound : path != bodyPatient ? HttpStatusCode.Conflict : HttpStatusCode.Created;
                response = op switch
                {
                    1 => await UpdateAsync(clerk, patients[path], target, AsUpdate(Medical(insurer: InsurerNumber(50 + step), number: $"{step}"), patients[bodyPatient], current[target])),
                    2 => await RetractAsync(clerk, patients[path], target, current[target], bodyPatientId: patients[bodyPatient]),
                    _ => await VerifyAsync(clerk, patients[path], target, Iso(Today), bodyPatientId: patients[bodyPatient]),
                };
            }

            log.Add($"{step}:op{op}/path{path}/body{bodyPatient}/expect{(int)expected}");
            Assert.True(response.StatusCode == expected, $"種 {seed}、操作の列 {string.Join(" ", log)}：{(int)response.StatusCode}");

            if (response.StatusCode == HttpStatusCode.Created && op is 0 or 1 or 2)
            {
                var json = (await JsonOf(response))!;
                var id = (string)json["insuranceId"]!;
                var version = (string)json["version"]!["versionId"]!;
                if (op == 0)
                {
                    owner[id] = path;
                }

                if (op == 2)
                {
                    current.Remove(id);
                }
                else
                {
                    current[id] = version;
                }
            }

            for (var p = 0; p < 2; p++)
            {
                var listed = (await ReadAsync(s.Clerk, patients[p]))["insurances"]!.AsArray().Select(i => (string)i!["insuranceId"]!).Order(StringComparer.Ordinal).ToArray();
                var model = current.Keys.Where(k => owner[k] == p).Order(StringComparer.Ordinal).ToArray();
                Assert.True(model.SequenceEqual(listed), $"種 {seed}、操作の列 {string.Join(" ", log)}：患者{p} の一覧が模型と違う");
            }
        }

        Assert.Contains(log, l => l.Contains("/expect404", StringComparison.Ordinal)); // 取り違えの場面を少なくとも1回は通した
        Assert.Contains(log, l => l.Contains("/expect409", StringComparison.Ordinal));
    }
}
