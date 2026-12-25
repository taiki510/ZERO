using System.Net;
using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 引用の守りが、操作の順番を変えても成り立つか（#535、リスクA。docs/process/design-and-verification.md の 3.5、record-quotations.md 11.1 の QT-15）。実装より先に qa が書いた。
/// 同じ読みの P1・P1' の受付で、操作を System.Random(種) で選んで並べた列を API で流し、1つの操作ごとに DB で次を確かめる：
///  (a) 下書きと版のどの引用も、引用の患者＝記録の患者＝出所の患者（検査結果は、引用が指す結び付けの患者。取り消した結び付けでもよい）
///  (b) 確定した版の引用の行は、版ができた後に増えも減りも変わりもしない
///  (c) 確定した版の引用の組は、その版を確定した下書きの外していない引用の組と同じ
///  (d) 相手の出所・古い出所を足す保存は 409 で、どちらの患者の記録・引用の行も変えない
///  (e) どの応答も 5xx でない
/// 落ちたときは、種と操作の列（操作の種類と患者の印だけ）を失敗の文に出す。
/// </summary>
[Trait("Issue", "535")]
public sealed class Issue535QuotationOrderIndependenceTests : Issue535QuotationTestBase
{
    private const int Steps = 45;

    private enum Op
    {
        RecordPre, CorrectPre, VoidPre, ImportLab, CorrectLab, Unlink, Quote, QuoteAll, RemoveQuotes, QuoteOther, QuoteStale, Finalize, StartCorrection,
    }

    private sealed class LabReport(string accession, string report)
    {
        public string Accession { get; } = accession;
        public string Report { get; } = report;
        public int Version { get; set; } = 1;
        public bool Linked { get; set; } = true;
    }

    /// <summary>1人の患者の、試験が覚えている状態（DB の並びに頼らず、同じ種なら同じ列になるように）。</summary>
    private sealed class Person535(string mark, int number, string id, string encounter)
    {
        public string Mark { get; } = mark;
        public int Number { get; } = number;
        public string Id { get; } = id;
        public string Encounter { get; } = encounter;
        public List<Pre> Pres { get; } = [];
        public List<Src> Stale { get; } = [];
        public List<LabReport> Labs { get; } = [];
        public Draft? Draft { get; set; }
        public List<Src> Quoted { get; set; } = [];
        public string? Version { get; set; }
        public string? Record { get; set; }
    }

    [Theory]
    [Trait("Hazard", "HZ-103")]
    [Trait("Hazard", "HZ-133")]
    [Trait("Hazard", "HZ-528")]
    [InlineData(535)]
    [InlineData(5350)]
    [InlineData(53500)]
    public async Task QT15_HZ103_HZ133_HZ528_the_quotes_stay_with_their_patient_and_finalized_quotes_never_change_in_any_order(int seed)
    {
        var random = new Random(seed);
        var q = await QSetupAsync();
        var people = new[] { new Person535("P1", 1, q.P1, q.E1), new Person535("P1'", 2, q.P2, q.E2) };
        var log = new List<string>();
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        var (refused, finalizedWithQuotes) = (0, 0);

        for (var step = 0; step < Steps; step++)
        {
            var op = (Op)random.Next(Enum.GetValues<Op>().Length);
            var target = people[random.Next(2)];
            var other = people[0] == target ? people[1] : people[0];
            log.Add($"{step}:{op}:{target.Mark}");
            string? why;
            try
            {
                var before = op is Op.QuoteOther or Op.QuoteStale ? await RecordFingerprintAsync(q.P1) + await RecordFingerprintAsync(q.P2) : null;
                var outcome = await RunAsync(q, op, target, other, random, step);
                if (outcome == "refused")
                {
                    refused++;
                    if (before != await RecordFingerprintAsync(q.P1) + await RecordFingerprintAsync(q.P2)) throw new Xunit.Sdk.XunitException("(d) 拒んだ保存が行を変えた");
                }

                if (outcome == "finalized with quotes") finalizedWithQuotes++;
                why = await CheckAsync(q.Tenant, versions);
            }
            catch (Exception ex)
            {
                throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列 {string.Join(" ", log)}：{ex.GetType().Name} {(ex is Xunit.Sdk.XunitException ? ex.Message : "")}");
            }

            if (why is not null) throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列 {string.Join(" ", log)}：{why}");
        }

        // 列の最後に必ず1回ずつ通す（守りに当たる操作を1度も通らない列で「成り立った」と言わない）
        foreach (var person in people)
        {
            var other = people[0] == person ? people[1] : people[0];
            foreach (var op in new[] { Op.RecordPre, Op.ImportLab, Op.StartCorrection, Op.QuoteAll, Op.Finalize })
            {
                if (await RunAsync(q, op, person, other, random, Steps + person.Number) == "finalized with quotes") finalizedWithQuotes++;
            }
        }

        foreach (var person in people)
        {
            var other = people[0] == person ? people[1] : people[0];
            await RunAsync(q, Op.StartCorrection, person, other, random, 0);
            if (await RunAsync(q, Op.QuoteOther, person, other, random, 0) == "refused") refused++;
        }

        Assert.Null(await CheckAsync(q.Tenant, versions));
        Assert.True(finalizedWithQuotes >= 2 && refused >= 2, $"種 {seed}：引用つきの確定 {finalizedWithQuotes} 回、拒んだ保存 {refused} 回では、守りを通っていない");
    }

    private async Task<List<Src>> CurrentSourcesAsync(Person535 person)
    {
        var list = new List<Src>();
        foreach (var pre in person.Pres) list.Add(await MeasuredAsync(pre, Weight));
        foreach (var lab in person.Labs.Where(l => l.Linked)) list.Add(await LabValueAsync(lab.Report, version: lab.Version));
        return list;
    }

    private async Task<string> RunAsync(QCtx q, Op op, Person535 target, Person535 other, Random random, int step)
    {
        switch (op)
        {
            case Op.RecordPre:
                target.Pres.Add(await PreinterviewAsync(q, target.Id, target.Encounter, (Weight, $"{50 + random.Next(40)}.{random.Next(10)}")));
                return "";
            case Op.CorrectPre when target.Pres.Count > 0:
                {
                    var i = random.Next(target.Pres.Count);
                    target.Stale.Add(await MeasuredAsync(target.Pres[i], Weight));
                    target.Pres[i] = await CorrectPreAsync(q, target.Pres[i], (Weight, $"{50 + random.Next(40)}.{random.Next(10)}"));
                    return "";
                }
            case Op.VoidPre when target.Pres.Count > 0:
                {
                    var i = random.Next(target.Pres.Count);
                    target.Stale.Add(await MeasuredAsync(target.Pres[i], Weight));
                    await VoidPreAsync(q, target.Pres[i]);
                    target.Pres.RemoveAt(i);
                    return "";
                }
            case Op.ImportLab:
                {
                    var accession = $"R-{target.Number}-{step}";
                    target.Labs.Add(new LabReport(accession, await LabAsync(q, accession, target.Number, $"7.{random.Next(10)}0")));
                    return "";
                }
            case Op.CorrectLab when target.Labs.Any(l => l.Linked):
                {
                    var lab = target.Labs.First(l => l.Linked);
                    target.Stale.Add(await LabValueAsync(lab.Report, version: lab.Version));
                    await CorrectLabAsync(q, lab.Accession, target.Number, $"8.{lab.Version:D2}"); // 版ごとに違う値（同じ値だと訂正にならない）
                    lab.Version++;
                    return "";
                }
            case Op.Unlink when target.Labs.Any(l => l.Linked):
                {
                    var lab = target.Labs.Last(l => l.Linked);
                    target.Stale.Add(await LabValueAsync(lab.Report, version: lab.Version));
                    await UnlinkOkAsync(q, lab.Report, target.Id);
                    lab.Linked = false;
                    return "";
                }
            case Op.StartCorrection when target is { Draft: null, Version: not null, Record: not null }:
                target.Draft = await CorrectionDraftAsync(q.Doctor, new Draft(target.Record, target.Id, target.Encounter, 0), target.Version);
                target.Quoted = [.. (await DraftQuotesAsync(q.Doctor, target.Draft)).Select(x => new Src((string)x["sourceKind"]!, (string)x["sourceId"]!))];
                return "";
            case Op.Quote or Op.QuoteAll or Op.RemoveQuotes or Op.QuoteOther or Op.QuoteStale:
                return await QuoteOpAsync(q, op, target, other, random);
            case Op.Finalize when target.Draft is not null:
                {
                    using var response = await FinalizeAsync(q.Doctor, target.Draft.RecordId, target.Id, target.Encounter, target.Draft.Revision,
                        versionNumber: target.Draft.VersionNumber, attemptNumber: target.Draft.AttemptNumber);
                    AssertNotServerError(response);
                    if (response.StatusCode != HttpStatusCode.OK) return ""; // 出所が変わっていれば 409
                    (target.Version, target.Record) = ((string)(await JsonOf(response))!["versionId"]!, target.Draft.RecordId);
                    var count = target.Quoted.Count;
                    (target.Draft, target.Quoted) = (null, []);
                    return count > 0 ? "finalized with quotes" : "";
                }
            default:
                return "";
        }
    }

    private async Task<string> QuoteOpAsync(QCtx q, Op op, Person535 target, Person535 other, Random random)
    {
        if (target.Draft is null)
        {
            if (target.Version is not null) return ""; // 版があるときは訂正を始めてから
            target.Draft = await NewDraftAsync(q.Doctor, target.Id, target.Encounter);
        }

        var own = await CurrentSourcesAsync(target);
        var bad = op switch
        {
            Op.QuoteOther => await CurrentSourcesAsync(other),
            Op.QuoteStale => target.Stale.Where(s => !target.Quoted.Contains(s)).ToList(),
            _ => [],
        };
        if (op is Op.QuoteOther or Op.QuoteStale && bad.Count == 0) return "";
        List<Src> next = op switch
        {
            Op.RemoveQuotes => target.Quoted.Count == 0 ? [] : target.Quoted[..^1],
            Op.QuoteAll => own,
            _ => [.. target.Quoted.Concat(own.Count == 0 ? [] : [own[random.Next(own.Count)]]).Distinct()],
        };
        if (bad.Count > 0) next.Add(bad[random.Next(bad.Count)]);

        // 訂正の下書きの保存には訂正の理由が要る
        using var response = await SaveAsync(q.Doctor, target.Draft.RecordId, await QuoteBodyAsync(target.Draft, next, correctionReason: target.Version is null ? null : "試験の理由"));
        AssertNotServerError(response);
        if (bad.Count > 0)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            return "refused";
        }

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        target.Draft = target.Draft with { Revision = (int)(await JsonOf(response))!["revision"]! };
        target.Quoted = next;
        return "";
    }

    private static void AssertNotServerError(HttpResponseMessage response) => Assert.True((int)response.StatusCode < 500, $"(e) 応答が {(int)response.StatusCode}");

    private async Task<string?> CheckAsync(Guid tenant, Dictionary<string, string> versions)
    {
        foreach (var table in new[] { DraftTable, VersionTable })
        {
            var wrong = await CountAsync($"""
                SELECT count(*) FROM {table} x JOIN records.clinical_record r ON r.tenant_id = x.tenant_id AND r.id = x.record_id
                WHERE x.tenant_id = @t AND (x.patient_id <> r.patient_id
                  OR (x.source_kind = 'preinterview_measurement' AND NOT EXISTS (
                        SELECT 1 FROM records.preinterview_measurement m WHERE m.tenant_id = x.tenant_id AND m.id = x.source_id AND m.version_id = x.preinterview_version_id AND m.patient_id = r.patient_id))
                  OR (x.source_kind = 'lab_result' AND NOT EXISTS (
                        SELECT 1 FROM orders.lab_result v JOIN orders.lab_result_link l ON l.tenant_id = v.tenant_id AND l.report_id = v.report_id
                        WHERE v.tenant_id = x.tenant_id AND v.id = x.source_id AND v.report_id = x.lab_report_id AND l.id = x.lab_link_id AND l.patient_id = r.patient_id)))
                """, ("t", tenant));
            if (wrong > 0) return $"(a) {table} に、記録の患者のものでない引用が {wrong} 行ある";
        }

        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using (var command = new NpgsqlCommand($"""
            SELECT v.id::text, coalesce((SELECT string_agg(to_jsonb(x)::text, E'\n' ORDER BY x.position) FROM {VersionTable} x WHERE x.version_id = v.id), '')
            FROM records.record_version v WHERE v.tenant_id = @t
            """, connection))
        {
            command.Parameters.AddWithValue("t", tenant);
            var seen = 0;
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                seen++;
                var (id, rows) = (reader.GetString(0), reader.GetString(1));
                if (versions.TryGetValue(id, out var before) && before != rows) return "(b) 確定した版の引用が変わった";
                versions[id] = rows;
            }

            if (seen != versions.Count) return "(b) 確定した版が消えた";
        }

        var different = await CountAsync($"""
            SELECT count(*) FROM records.record_draft d WHERE d.tenant_id = @t AND d.finalized_version_id IS NOT NULL
              AND (SELECT coalesce(string_agg(x.id::text || x.source_id::text || x.value_text, ',' ORDER BY x.id), '') FROM {DraftTable} x
                   WHERE x.record_id = d.record_id AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number AND x.removed_revision IS NULL)
               <> (SELECT coalesce(string_agg(y.id::text || y.source_id::text || y.value_text, ',' ORDER BY y.id), '') FROM {VersionTable} y WHERE y.version_id = d.finalized_version_id)
            """, ("t", tenant));
        return different > 0 ? "(c) 版の引用の組が、確定した下書きの外していない引用と違う" : null;
    }
}
