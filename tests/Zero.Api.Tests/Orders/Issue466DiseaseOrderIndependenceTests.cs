using System.Globalization;
using System.Net;
using System.Text;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の主な防御（患者・受付の照合、確定した版を書き換えない、版の列が枝分かれしない、診察終了の後に受付の送る内容が変わらない）が、操作の順番を乱数（種を固定）で
/// 入れ替えても成り立つことの試験（docs/process/design-and-verification.md の 3.5、docs/specs/diseases.md 11.1 の DZ-25）。#466、リスクA。実装より先に qa が書いた。実装前なので Status=Pending。
/// 同じ読みの P1・P1'（Person(1)・Person(2)）の受付を開き、付ける・転帰・変える・訂正・相手の受付や患者を名指しして送る・別の病名の版で送る・記録の確定・同時の変更を、
/// System.Random(種) の列で流す。毎回の操作の後に確かめる不変条件：
///  I1 相手を名指しした操作は 409 で、どの患者の病名・中身・修飾語・版の行も増えない。自分の患者の操作でも、相手の患者の行は増えない。
///     どの版も、版の受付の患者と同じ患者を持つ（管理用の接続で reception.encounter と突き合わせる）。
///  I2 一度確定した版の中身（版の指紋）は変わらない。
///  I3 病名ごとに今の版（後の版のない版）がちょうど1つ。
///  I4 examination_finished の受付の ListAsync が返す版の ID の集合と、各版の中身（IsCurrent を除く指紋）は、診察終了の時点から変わらない（4.4）。
/// 列には「記録の確定 → その受付に付ける（409）」と「診察終了した受付で付けた病名を、同じ患者の別の開いた受付で変える」を、種によらず必ず1回ずつ差し込む（11.1）。
/// 落ちたら種と操作の列（種類と順だけ。病名の文字は出さない）を出す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue466DiseaseOrderIndependenceTests : DiseasesTestBase
{
    private enum Op { AddOwn, OutcomeOwn, UpdateOwn, CorrectOwn, AddCross, ChangeCross, ChangeWithOtherDiseaseVersion, FinishRecord, AddOnFinished, ConcurrentChange }

    /// <summary>試験の中の病名の模型（今の版と、送る中身の元）。</summary>
    private sealed class Model
    {
        public required string DiseaseId { get; init; }
        public required int Patient { get; init; }
        public required string CreatedEncounter { get; init; }
        public required string CurrentVersion { get; set; }
        public required string Name { get; set; }
        public bool Primary { get; set; }
        public bool Ended { get; set; }

        public System.Text.Json.Nodes.JsonObject Body() =>
            Disease(Uncoded(Name), primary: Primary, outcome: Ended ? Outcome("cured", OutcomeDay) : Outcome());
    }

    [Theory]
    [Trait("Req", "REQ-401")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-103")]
    [InlineData(466)]
    [InlineData(4661)]
    [InlineData(46611)]
    public async Task DZ25_AC1_AC3_AC5_AC6_diseases_never_cross_patients_versions_never_change_or_branch_and_finished_encounters_keep_their_billing_list_in_any_order(int seed)
    {
        var (s, _, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var patients = new[] { p1, p2 };
        var open = new[] { new List<string> { e1 }, new List<string> { e2 } };
        var finished = new Dictionary<string, string[]>(); // 受付 → ListAsync の指紋（IsCurrent を除く）
        var finishedOf = new Dictionary<string, int>();     // 受付 → 患者（0・1）
        var diseases = new List<Model>();
        var fingerprints = new Dictionary<string, string>();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var counter = 0;
        const int Steps = 40;
        const int ForcedFinishThenAdd = 12;
        const int ForcedChangeAfterFinish = 25;

        string NewName() => $"架空の病名{counter++:D3}";

        async Task<string> OpenEncounterAsync(int k)
        {
            if (open[k].Count == 0) open[k].Add(await NextEncounterAsync(s, patients[k]));
            return open[k][^1];
        }

        async Task AddAsync(int k)
        {
            var encounter = await OpenEncounterAsync(k);
            var name = NewName();
            var (id, version) = await AddDiseaseOkAsync(s.Physician, encounter, patients[k], Disease(Uncoded(name)));
            diseases.Add(new Model { DiseaseId = id, Patient = k, CreatedEncounter = encounter, CurrentVersion = version, Name = name });
        }

        async Task ChangeAsync(Model d, string kind)
        {
            var encounter = await OpenEncounterAsync(d.Patient);
            switch (kind)
            {
                case "outcome": d.Ended = !d.Ended; break;
                case "updated": d.Primary = !d.Primary; break;
                default: d.Name = NewName(); break;
            }

            d.CurrentVersion = await ChangeDiseaseOkAsync(s.Physician, d.DiseaseId, patients[d.Patient], encounter, d.CurrentVersion, kind, d.Body(),
                kind == "corrected" ? "架空の訂正理由" : null);
        }

        async Task FinishAsync(int k)
        {
            var encounter = await OpenEncounterAsync(k);
            await FinishExaminationAsync(s, patients[k], encounter);
            open[k].Remove(encounter);
            finishedOf[encounter] = k;
            finished[encounter] = (await ListForBillingAsync(s.Tenant, encounter)).Select(x => x.FingerprintWithoutIsCurrent).ToArray();
        }

        async Task<(long, long, long, long)[]> SnapshotAsync() =>
            [await DiseaseRowsOfPatientAsync(p1), await DiseaseRowsOfPatientAsync(p2)];

        async Task ExpectMismatchAsync(Task<HttpResponseMessage> call)
        {
            var response = await call;
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(ProblemOf("disease-context-mismatch"), await ProblemTypeAsync(response));
        }

        try
        {
            for (var step = 0; step < Steps; step++)
            {
                var k = random.Next(2);
                var other = 1 - k;
                var before = await SnapshotAsync();
                Op op;
                if (step == ForcedFinishThenAdd)
                {
                    // 記録の確定 → その受付に付ける：409 encounter-examination-finished で何も増えない
                    log.AppendLine(CultureInfo.InvariantCulture, $"{step}: 差し込み FinishRecord→AddOnFinished k={k}");
                    if (!diseases.Any(d => d.Patient == k)) await AddAsync(k);
                    await FinishAsync(k);
                    before = await SnapshotAsync();
                    var target = finished.Keys.Last();
                    var add = await AddDiseaseAsync(s.Physician, target, patients[k], Disease(Uncoded(NewName())));
                    Assert.Equal(HttpStatusCode.Conflict, add.StatusCode);
                    Assert.Equal(ProblemOf("encounter-examination-finished"), await ProblemTypeAsync(add));
                    Assert.Equal(before, await SnapshotAsync());
                    await CheckAsync();
                    continue;
                }

                if (step == ForcedChangeAfterFinish)
                {
                    // 診察終了した受付で付けた病名を、同じ患者の別の開いた受付で変える（finished の ListAsync の集合と中身は変わらない）
                    var d = diseases.First(x => finished.ContainsKey(x.CreatedEncounter));
                    log.AppendLine(CultureInfo.InvariantCulture, $"{step}: 差し込み ChangeAfterFinish k={d.Patient}");
                    await ChangeAsync(d, "outcome");
                    await CheckAsync();
                    continue;
                }

                op = (Op)random.Next(Enum.GetValues<Op>().Length);
                var own = diseases.Where(d => d.Patient == k).ToList();
                if (own.Count == 0 && op is not (Op.AddOwn or Op.AddCross or Op.FinishRecord)) op = Op.AddOwn;
                var pick = own.Count == 0 ? null : own[random.Next(own.Count)];
                log.AppendLine(CultureInfo.InvariantCulture, $"{step}: {op} k={k}");
                var cross = false;
                switch (op)
                {
                    case Op.AddOwn:
                        await AddAsync(k);
                        break;
                    case Op.OutcomeOwn:
                        await ChangeAsync(pick!, "outcome");
                        break;
                    case Op.UpdateOwn:
                        await ChangeAsync(pick!, "updated");
                        break;
                    case Op.CorrectOwn:
                        await ChangeAsync(pick!, "corrected");
                        break;
                    case Op.AddCross:
                        cross = true;
                        await ExpectMismatchAsync(AddDiseaseAsync(s.Physician, await OpenEncounterAsync(k), patients[other], Disease(Uncoded(NewName()))));
                        break;
                    case Op.ChangeCross:
                    {
                        cross = true;
                        // 相手の受付・相手の患者の組で、自分の病名を変える（3通りのどれか）
                        var otherEncounter = await OpenEncounterAsync(other);
                        var ownEncounter = await OpenEncounterAsync(k);
                        var (patient, encounter) = random.Next(3) switch
                        {
                            0 => (patients[other], ownEncounter),
                            1 => (patients[k], otherEncounter),
                            _ => (patients[other], otherEncounter),
                        };
                        await ExpectMismatchAsync(ChangeDiseaseAsync(s.Physician, pick!.DiseaseId,
                            ChangeBody(patient, encounter, pick.CurrentVersion, "updated", Disease(Uncoded(pick.Name), primary: !pick.Primary, outcome: pick.Ended ? Outcome("cured", OutcomeDay) : Outcome()))));
                        break;
                    }

                    case Op.ChangeWithOtherDiseaseVersion:
                    {
                        var foreign = diseases.FirstOrDefault(d => d.DiseaseId != pick!.DiseaseId);
                        if (foreign is null) goto case Op.AddOwn;
                        cross = true;
                        await ExpectMismatchAsync(ChangeDiseaseAsync(s.Physician, pick!.DiseaseId,
                            ChangeBody(patients[k], await OpenEncounterAsync(k), foreign.CurrentVersion, "updated",
                                Disease(Uncoded(pick.Name), primary: !pick.Primary, outcome: pick.Ended ? Outcome("cured", OutcomeDay) : Outcome()))));
                        break;
                    }

                    case Op.FinishRecord:
                        await FinishAsync(k);
                        break;
                    case Op.AddOnFinished:
                    {
                        var target = finishedOf.Where(x => x.Value == k).Select(x => x.Key).FirstOrDefault();
                        if (target is null) goto case Op.AddOwn;
                        cross = true; // 何も増えないことを I1 と同じ形で見る
                        var add = await AddDiseaseAsync(s.Physician, target, patients[k], Disease(Uncoded(NewName())));
                        Assert.Equal(HttpStatusCode.Conflict, add.StatusCode);
                        Assert.Equal(ProblemOf("encounter-examination-finished"), await ProblemTypeAsync(add));
                        break;
                    }

                    case Op.ConcurrentChange:
                    {
                        var encounter = await OpenEncounterAsync(k);
                        var a = ChangeDiseaseAsync(s.Physician, pick!.DiseaseId, ChangeBody(patients[k], encounter, pick.CurrentVersion, "updated",
                            Disease(Uncoded(pick.Name), primary: !pick.Primary, outcome: pick.Ended ? Outcome("cured", OutcomeDay) : Outcome())));
                        var b = ChangeDiseaseAsync(s.Physician, pick.DiseaseId, ChangeBody(patients[k], encounter, pick.CurrentVersion, "outcome",
                            Disease(Uncoded(pick.Name), primary: pick.Primary, outcome: pick.Ended ? Outcome() : Outcome("cured", OutcomeDay))));
                        var results = await Task.WhenAll(a, b);
                        var winner = Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
                        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
                        if (ReferenceEquals(winner, results[0])) pick.Primary = !pick.Primary;
                        else pick.Ended = !pick.Ended;
                        pick.CurrentVersion = (string)(await JsonOf(winner))!["versionId"]!;
                        break;
                    }
                }

                if (cross) Assert.Equal(before, await SnapshotAsync());
                else
                {
                    var after = await SnapshotAsync();
                    Assert.Equal(before[other], after[other]); // 自分の操作で相手の行は増えない
                }

                await CheckAsync();
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{e.GetType().Name}: {e.Message}");
        }

        async Task CheckAsync()
        {
            // I1：版の受付の患者と版の患者が同じ
            Assert.Equal(0L, await CountAsync("""
                SELECT count(*) FROM orders.disease_version v JOIN reception.encounter e ON e.tenant_id = v.tenant_id AND e.id = v.encounter_id
                WHERE v.tenant_id = @t AND e.patient_id <> v.patient_id
                """, ("t", s.Tenant.Id)));
            // I2：確定した版の中身は変わらない
            var all = (string?)await ScalarAdminAsync("SELECT coalesce(string_agg(id::text, ',' ORDER BY id), '') FROM orders.disease_version WHERE tenant_id = @t", ("t", s.Tenant.Id)) ?? "";
            foreach (var id in all.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var fp = await DiseaseVersionFingerprintAsync(id);
                if (fingerprints.TryGetValue(id, out var known)) Assert.Equal(known, fp);
                else fingerprints[id] = fp;
            }

            Assert.Equal(fingerprints.Count, all.Split(',', StringSplitOptions.RemoveEmptyEntries).Length); // 版は消えない
            // I3：病名ごとに今の版がちょうど1つ
            Assert.Equal(0L, await CountAsync("""
                SELECT count(*) FROM orders.disease d
                WHERE d.tenant_id = @t AND (SELECT count(*) FROM orders.disease_version v
                                            WHERE v.tenant_id = d.tenant_id AND v.disease_id = d.id
                                              AND NOT EXISTS (SELECT 1 FROM orders.disease_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)) <> 1
                """, ("t", s.Tenant.Id)));
            Assert.Equal(diseases.Count, (int)await CountAsync("SELECT count(*) FROM orders.disease WHERE tenant_id = @t", ("t", s.Tenant.Id)));
            foreach (var d in diseases)
            {
                Assert.Equal(Guid.Parse(d.CurrentVersion), (Guid)(await ScalarAdminAsync("""
                    SELECT v.id FROM orders.disease_version v WHERE v.disease_id = @d
                      AND NOT EXISTS (SELECT 1 FROM orders.disease_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)
                    """, ("d", Guid.Parse(d.DiseaseId))))!);
            }

            // I4：診察終了の受付の送る内容は変わらない（IsCurrent は比べない）
            foreach (var (encounter, snapshot) in finished)
                Assert.Equal(snapshot, (await ListForBillingAsync(s.Tenant, encounter)).Select(x => x.FingerprintWithoutIsCurrent).ToArray());
        }
    }
}
