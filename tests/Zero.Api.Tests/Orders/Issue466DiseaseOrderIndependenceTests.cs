using System.Globalization;
using System.Net;
using System.Text;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の主な防御（患者・受付の照合、確定した版を書き換えない、版の列が枝分かれしない、診察終了の後に受付の送る内容が変わらない）が、操作の順番を乱数（種を固定）で
/// 入れ替えても成り立つことの試験（docs/process/design-and-verification.md の 3.5、docs/specs/diseases.md 11.1 の DZ-25）。#466、リスクA。実装より先に qa が書いた。実装の PR（#466）で Status=Pending を外した。
/// 同じ読みの P1・P1'（Person(1)・Person(2)）の受付を開き、付ける・転帰・変える・訂正・相手の受付や患者を名指しして送る・別の病名の版で送る・記録の確定・同時の変更を、
/// System.Random(種) の列で流す。毎回の操作の後に確かめる不変条件：
///  I1 相手を名指しした操作は 409 で、どの患者の病名・中身・修飾語・版の行も増えない。自分の患者の操作でも、相手の患者の行は増えない。
///     どの版も、版の受付の患者と同じ患者を持つ（管理用の接続で reception.encounter と突き合わせる）。
///  I2 一度確定した版の中身（版の指紋）は変わらない。
///  I3 病名ごとに今の版（後の版のない版）がちょうど1つ。
///  I4 examination_finished の受付の ListAsync が返す版の集合 S は、診察終了の時点の S0 から取消した病名の版 C を除いたもの（S = S0 − C）で、
///     各版の中身（IsCurrent を除く指紋）は変わらない（4.4 を #470 で書き直した 15.6）。
///  I5 取消した病名に版が増えない。病名ごとの取消は高々1つ（#470。diseases.md 15.12 の DZ-25 に足したもの）。
/// 列には「記録の確定 → その受付に付ける（409）」と「診察終了した受付で付けた病名を、同じ患者の別の開いた受付で変える」を、種によらず必ず1回ずつ差し込む（11.1）。
/// #470 で操作の列に「取消（正しい版・古い版・別の患者の受付から）」を足し、「取消の後の転帰（409 disease-cancelled）」と
/// 「診察終了の受付の病名を、同じ患者の別の受付から取消す」を必ず1回ずつ差し込む。差し込みの前提（診察終了の受付で付けた、取消していない病名など）がなければ
/// その場で作り、黙って飛ばさない。終わりに、4つの差し込みがその種で起きたことを確かめる。
/// 落ちたら種と操作の列（種類と順だけ。病名の文字は出さない）を出す。
/// </summary>
public sealed class Issue466DiseaseOrderIndependenceTests : DiseasesTestBase
{
    private enum Op
    {
        AddOwn, OutcomeOwn, UpdateOwn, CorrectOwn, AddCross, ChangeCross, ChangeWithOtherDiseaseVersion, FinishRecord, AddOnFinished, ConcurrentChange,
        CancelOwn, CancelStale, CancelCross, // #470
    }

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

        public bool Cancelled { get; set; }

        public string? FirstVersion { get; set; }

        public System.Text.Json.Nodes.JsonObject Body() =>
            Disease(Uncoded(Name), primary: Primary, outcome: Ended ? Outcome("cured", OutcomeDay) : Outcome());
    }

    [Theory]
    [Trait("Req", "REQ-401")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-125")]
    [Trait("Hazard", "HZ-126")]
    [InlineData(466)]
    [InlineData(4661)]
    [InlineData(46611)]
    public async Task DZ25_AC1_AC3_AC5_AC6_diseases_never_cross_patients_versions_never_change_or_branch_and_finished_encounters_keep_their_billing_list_in_any_order(int seed)
    {
        var (s, _, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var patients = new[] { p1, p2 };
        var open = new[] { new List<string> { e1 }, new List<string> { e2 } };
        var finished = new Dictionary<string, (Guid Disease, string Fingerprint)[]>(); // 受付 → ListAsync の病名と指紋（IsCurrent を除く）
        var finishedOf = new Dictionary<string, int>();     // 受付 → 患者（0・1）
        var diseases = new List<Model>();
        var fingerprints = new Dictionary<string, string>();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var counter = 0;
        var forced = new HashSet<string>(); // 起きた差し込み（種によらず4つとも起きることを終わりに確かめる）
        const int Steps = 40;
        const int ForcedFinishThenAdd = 12;
        const int ForcedChangeAfterFinish = 25;
        const int ForcedCancelFinishedFromAnother = 30; // #470
        const int ForcedChangeAfterCancel = 33; // #470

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
            diseases.Add(new Model { DiseaseId = id, Patient = k, CreatedEncounter = encounter, CurrentVersion = version, Name = name, FirstVersion = version });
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
            finished[encounter] = (await ListForBillingAsync(s.Tenant, encounter)).Select(x => (x.DiseaseId, x.FingerprintWithoutIsCurrent)).ToArray();
        }

        // 診察終了の受付で付けた、取消していない病名を返す。なければ（種によっては、乱数の取消で全部取消された・まだ診察終了の受付で付けていない）、
        // 患者 k の開いた受付で病名を付けてその受付を診察終了にし、前提を作る。差し込みを黙って飛ばさないため（diseases.md 11.1・15.12 の DZ-25「必ず1回ずつ」）
        async Task<Model> FinishedDiseaseAsync(int k, int step, string label)
        {
            var found = diseases.FirstOrDefault(x => !x.Cancelled && finished.ContainsKey(x.CreatedEncounter));
            if (found is not null) return found;
            log.AppendLine(CultureInfo.InvariantCulture, $"{step}: 差し込み {label} の前提を作る（AddOwn→FinishRecord） k={k}");
            await AddAsync(k);
            var created = diseases[^1];
            await FinishAsync(k);
            Assert.True(finished.ContainsKey(created.CreatedEncounter));
            await CheckAsync();
            return created;
        }

        async Task CancelOkAsync(Model d, string encounter)
        {
            var response = await s.Physician.PostAsync($"{Dz}/{d.DiseaseId}/cancel", new System.Text.Json.Nodes.JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patients[d.Patient], ["encounterId"] = encounter, ["versionId"] = d.CurrentVersion,
                ["cause"] = "mixup", ["reason"] = "架空の取消理由",
            });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            d.Cancelled = true;
        }

        Task<HttpResponseMessage> CancelAsync(Model d, string patient, string encounter, string version) =>
            s.Physician.PostAsync($"{Dz}/{d.DiseaseId}/cancel", new System.Text.Json.Nodes.JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient, ["encounterId"] = encounter, ["versionId"] = version, ["cause"] = "other",
                ["reason"] = "架空の取消理由",
            });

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
                    forced.Add("FinishThenAdd");
                    await CheckAsync();
                    continue;
                }

                if (step == ForcedChangeAfterFinish)
                {
                    // 診察終了した受付で付けた病名を、同じ患者の別の開いた受付で変える（finished の ListAsync の集合と中身は変わらない）
                    var d = await FinishedDiseaseAsync(k, step, "ChangeAfterFinish");
                    log.AppendLine(CultureInfo.InvariantCulture, $"{step}: 差し込み ChangeAfterFinish k={d.Patient}");
                    await ChangeAsync(d, "outcome");
                    forced.Add("ChangeAfterFinish");
                    await CheckAsync();
                    continue;
                }

                if (step == ForcedCancelFinishedFromAnother)
                {
                    // 診察終了の受付で付けた病名を、同じ患者の別の開いた受付から取消す（S = S0 − C。#470）
                    var d = await FinishedDiseaseAsync(k, step, "CancelFinishedFromAnother");
                    log.AppendLine(CultureInfo.InvariantCulture, $"{step}: 差し込み CancelFinishedFromAnother k={d.Patient}");
                    var from = await OpenEncounterAsync(d.Patient);
                    Assert.NotEqual(d.CreatedEncounter, from); // 別の受付から取消す
                    await CancelOkAsync(d, from);
                    forced.Add("CancelFinishedFromAnother");
                    await CheckAsync();
                    continue;
                }

                if (step == ForcedChangeAfterCancel)
                {
                    // 取消の後の転帰は 409 disease-cancelled で、何も増えない（#470）
                    var d = diseases.FirstOrDefault(x => x.Cancelled);
                    if (d is null)
                    {
                        d = diseases.FirstOrDefault(x => x.Patient == k);
                        if (d is null)
                        {
                            await AddAsync(k);
                            d = diseases[^1];
                        }

                        await CancelOkAsync(d, await OpenEncounterAsync(d.Patient));
                    }

                    log.AppendLine(CultureInfo.InvariantCulture, $"{step}: 差し込み ChangeAfterCancel k={d.Patient}");
                    before = await SnapshotAsync();
                    var refused = await ChangeDiseaseAsync(s.Physician, d.DiseaseId, ChangeBody(patients[d.Patient], await OpenEncounterAsync(d.Patient), d.CurrentVersion,
                        "outcome", Disease(Uncoded(d.Name), primary: d.Primary, outcome: d.Ended ? Outcome() : Outcome("cured", OutcomeDay))));
                    Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
                    Assert.Equal(ProblemOf("disease-cancelled"), await ProblemTypeAsync(refused));
                    Assert.Equal(before, await SnapshotAsync());
                    forced.Add("ChangeAfterCancel");
                    await CheckAsync();
                    continue;
                }

                op = (Op)random.Next(Enum.GetValues<Op>().Length);
                var own = diseases.Where(d => d.Patient == k && !d.Cancelled).ToList();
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

                    case Op.CancelOwn:
                        await CancelOkAsync(pick!, await OpenEncounterAsync(k));
                        break;
                    case Op.CancelStale:
                    {
                        // 古い版（版が1つなら別の患者の病名の版）で取消す：409 で何も書かない
                        var stale = pick!.CurrentVersion != pick.FirstVersion ? pick.FirstVersion : diseases.FirstOrDefault(d => d.Patient != k)?.FirstVersion;
                        if (stale is null) goto case Op.AddOwn;
                        cross = true;
                        var response = await CancelAsync(pick, patients[k], await OpenEncounterAsync(k), stale);
                        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                        break;
                    }

                    case Op.CancelCross:
                    {
                        cross = true;
                        await ExpectMismatchAsync(CancelAsync(pick!, random.Next(2) == 0 ? patients[other] : patients[k], await OpenEncounterAsync(other), pick!.CurrentVersion));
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

            // 必ず1回ずつの差し込みが、この種で4つとも起きた
            Assert.Contains("FinishThenAdd", forced);
            Assert.Contains("ChangeAfterFinish", forced);
            Assert.Contains("CancelFinishedFromAnother", forced);
            Assert.Contains("ChangeAfterCancel", forced);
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

            // I4：診察終了の受付の送る内容は、診察終了の時点から取消した病名の版を除いたもの（S = S0 − C。IsCurrent は比べない）
            var cancelled = diseases.Where(d => d.Cancelled).Select(d => Guid.Parse(d.DiseaseId)).ToHashSet();
            foreach (var (encounter, snapshot) in finished)
                Assert.Equal(snapshot.Where(x => !cancelled.Contains(x.Disease)).Select(x => x.Fingerprint).ToArray(),
                    (await ListForBillingAsync(s.Tenant, encounter)).Select(x => x.FingerprintWithoutIsCurrent).ToArray());

            // I5：取消は病名ごとに高々1つで、取消した病名の行と一致する（取消した病名に版が増えないことは、上の I3 の今の版の照らしで見る）
            Assert.Equal(0L, await CountAsync("""
                SELECT count(*) FROM (SELECT disease_id FROM orders.disease_cancellation WHERE tenant_id = @t GROUP BY disease_id HAVING count(*) > 1) x
                """, ("t", s.Tenant.Id)));
            Assert.Equal(cancelled.Count, (int)await CountAsync("SELECT count(*) FROM orders.disease_cancellation WHERE tenant_id = @t", ("t", s.Tenant.Id)));
        }
    }
}
