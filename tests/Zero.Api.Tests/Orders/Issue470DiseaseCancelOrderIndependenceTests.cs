using System.Net;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の取消の守りが、操作の順番に依らず成り立つことの試験（#470、リスクA。design-and-verification.md 3.5、diseases.md 15.12 の DZ-25 に足すもの）。
/// 種を固定した乱数で、P1・P1' の病名への操作（付ける・転帰・取消（正しい版・古い版・別の患者の版・別の患者の受付から）・取消の後の転帰）を並べ替え、
/// 次が毎回成り立つことを見る：
/// (1) 取消した病名に版が増えない、(2) 病名ごとの取消は高々1つで、取消した版はその病名の最新の版、
/// (3) P1' の病名・受付を指した失敗した操作で P1 の行（取消を含む）が増えない（逆も）、(4) 確定した版の指紋は変わらない、
/// (5) 取消した病名は今の病名の一覧に出ず、取消していない病名は出る。
/// 既存の #466 の順番の試験（Issue466DiseaseOrderIndependenceTests）の操作の列への追加は、実装の PR で行う（その試験の不変条件を 15.6 の形に直すため）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue470DiseaseCancelOrderIndependenceTests : Issue470DiseaseCancelBase
{
    [Theory]
    [Trait("Req", "REQ-406-2")]
    [Trait("Req", "REQ-406-3")]
    [Trait("Req", "REQ-406-4")]
    [Trait("Req", "REQ-406-6")]
    [Trait("Hazard", "HZ-125")]
    [InlineData(4701)]
    [InlineData(4702)]
    [InlineData(4703)]
    public async Task DZ25_REQ406_cancellation_invariants_hold_for_any_order_of_operations(int seed)
    {
        var random = new Random(seed);
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var patients = new[] { (P: p1, E: e1), (P: p2, E: e2) };
        // 病名ごとに：患者の番号、版の ID の列、取消したか
        var diseases = new List<(int Patient, string Id, string Code, List<string> Versions, bool Cancelled)>();
        var fingerprints = new Dictionary<string, string>();
        var names = new[] { T2dm, Htn, Dyslipidemia, Uri };

        for (var step = 0; step < 24; step++)
        {
            var op = random.Next(6);
            if (diseases.Count == 0 || op == 0)
            {
                var who = random.Next(2);
                var used = diseases.Where(x => x.Patient == who && !x.Cancelled).Count();
                if (used >= names.Length) continue;
                var code = names[(used + step) % names.Length];
                var response = await AddDiseaseAsync(s.Physician, patients[who].E, patients[who].P, Disease(Coded(m, code)),
                    acknowledgedDuplicateOf: diseases.Where(x => x.Patient == who && !x.Cancelled).Select(x => x.Id).ToArray());
                if (response.StatusCode == HttpStatusCode.Created)
                {
                    var json = (await JsonOf(response))!;
                    diseases.Add((who, (string)json["diseaseId"]!, code, [(string)json["versionId"]!], false));
                }

                continue;
            }

            var index = random.Next(diseases.Count);
            var target = diseases[index];
            var owner = patients[target.Patient];
            var other = patients[1 - target.Patient];
            var latest = target.Versions[^1];
            var p1Before = await CancellationRowsOfPatientAsync(p1);
            var p2Before = await CancellationRowsOfPatientAsync(p2);
            var rowsBefore = (await DiseaseRowsOfPatientAsync(p1), await DiseaseRowsOfPatientAsync(p2));

            switch (op)
            {
                case 1: // 正しい版で取消
                {
                    var response = await CancelDiseaseAsync(s.Physician, target.Id, owner.P, owner.E, latest, random.Next(2) == 0 ? "mixup" : "other");
                    if (target.Cancelled)
                    {
                        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                    }
                    else
                    {
                        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                        diseases[index] = target with { Cancelled = true };
                    }

                    break;
                }
                case 2: // 古い版で取消（版が1つなら別の患者の病名の版を使う）
                {
                    var stale = target.Versions.Count > 1 ? target.Versions[0] : diseases.FirstOrDefault(x => x.Patient != target.Patient).Versions?[0];
                    if (stale is null) break;
                    var response = await CancelDiseaseAsync(s.Physician, target.Id, owner.P, owner.E, stale);
                    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                    break;
                }
                case 3: // 別の患者の受付・患者から取消
                {
                    var response = await CancelDiseaseAsync(s.Physician, target.Id, random.Next(2) == 0 ? other.P : owner.P, other.E, latest);
                    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                    break;
                }
                default: // 転帰（取消の後なら 409 disease-cancelled）
                {
                    var response = await ChangeDiseaseAsync(s.Physician, target.Id,
                        ChangeBody(owner.P, owner.E, latest, "updated", Disease(Coded(m, target.Code), primary: random.Next(2) == 0, suspected: true)));
                    if (target.Cancelled)
                    {
                        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                        Assert.Equal(ProblemOf("disease-cancelled"), await ProblemTypeAsync(response));
                    }
                    else if (response.StatusCode == HttpStatusCode.Created)
                    {
                        target.Versions.Add((string)(await JsonOf(response))!["versionId"]!);
                    }

                    break;
                }
            }

            // (3) 失敗した操作が相手の患者の行を増やさない
            if (op is 2 or 3)
            {
                Assert.Equal(p1Before, await CancellationRowsOfPatientAsync(p1));
                Assert.Equal(p2Before, await CancellationRowsOfPatientAsync(p2));
                Assert.Equal(rowsBefore, (await DiseaseRowsOfPatientAsync(p1), await DiseaseRowsOfPatientAsync(p2)));
            }

            foreach (var d in diseases)
            foreach (var v in d.Versions)
                fingerprints.TryAdd(v, await DiseaseVersionFingerprintAsync(v));
        }

        foreach (var d in diseases)
        {
            // (1)(2)
            Assert.Equal(d.Versions.Count, await VersionsOfDiseaseAsync(d.Id));
            var row = await CancellationRowAsync(d.Id);
            Assert.Equal(d.Cancelled, row is not null);
            if (row is not null) Assert.Equal(Guid.Parse(d.Versions[^1]), row.CancelledVersionId);
            // (4)
            foreach (var v in d.Versions) Assert.Equal(fingerprints[v], await DiseaseVersionFingerprintAsync(v));
            // (5)
            var list = await ListDiseasesOkAsync(s.Physician, patients[d.Patient].E);
            Assert.Equal(!d.Cancelled, CurrentIds(list).Contains(d.Id));
            Assert.Equal(d.Cancelled, CancelledIds(list).Contains(d.Id));
        }
    }

    private Task<long> CancellationRowsOfPatientAsync(string patientId) =>
        CountAsync("SELECT count(*) FROM orders.disease_cancellation WHERE patient_id = @p", ("p", Guid.Parse(patientId)));
}
