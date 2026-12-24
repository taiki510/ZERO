using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 文書の守りが、操作の順番を変えても成り立つか（#550 の B。docs/process/design-and-verification.md の 3.5、docs/specs/documents.md 13.1 の DOC-29 のうち印刷・交付・氏名と生年月日の訂正を除く分）。実装より先に qa が書いた。
/// 同じ読みの P1・P1' の受付で、操作を System.Random(種) で選んで並べた列を API で流し、1つの操作ごとに DB で次を確かめる：
///  (a) 下書きと版のどの差し込みも、差し込みの患者＝文書の患者＝出所の患者（検査結果は、その報告の結び付け。取り消した結び付けでもよい）。写した元の版の患者も同じ
///  (b) 確定した版の行・欄・選択・差し込み（要約値を含む）は、版ができた後に増えも減りも変わりもしない
///  (c) 相手の値・相手の版・相手の患者として送った操作は 409 で、文書のどの行も変えない
///  (d) 生きている下書き（確定も破棄もしていない）は文書に1つまでで、取消した文書にはない
///  (e) どの応答も 5xx でない
/// 落ちたときは、種と操作の列（操作の種類と患者の印だけ）を失敗の文に出す。印刷・交付の「確定した版だけ」は C の受入試験で足す。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
public sealed class Issue550OrderIndependenceTests : Issue550Base
{
    private const int Steps = 45;

    private enum Op
    {
        RecordPre, CorrectPre, ImportLab, Unlink, Insert, InsertOther, SaveAsOther, Copy, CopyOther, Finalize, FinalizeAsOther, StartCorrection, Discard, Cancel,
    }

    /// <summary>1人の患者の、試験が覚えている状態（DB の並びに頼らず、同じ種なら同じ列になるように）。</summary>
    private sealed class Person550(string mark, int number, string id, string encounter)
    {
        public string Mark { get; } = mark;
        public int Number { get; } = number;
        public string Id { get; } = id;
        public string Encounter { get; } = encounter;
        public List<Pre> Pres { get; } = [];
        public List<string> Reports { get; } = [];
        /// <summary>書いている途中の文書（新しい文書か、訂正の途中）。</summary>
        public Doc? Open { get; set; }
        /// <summary>取消していない、確定した文書とその今の版（書いている途中のものを除く）。</summary>
        public List<(string Doc, string Version)> Finals { get; } = [];
    }

    [Theory]
    [Trait("Req", "REQ-320")]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-103")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-584")]
    [InlineData(550)]
    [InlineData(5500)]
    [InlineData(55000)]
    public async Task DOC29_HZ103_HZ583_HZ584_inserted_values_stay_with_their_patient_and_finalized_versions_never_change_in_any_order_without_printing_and_handover(int seed)
    {
        var random = new Random(seed);
        var w = await WorldAsync();
        var people = new[] { new Person550("P1", 1, w.P1, w.E1), new Person550("P1'", 2, w.P2, w.E2) };
        var log = new List<string>();
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        var refusals = new Dictionary<Op, int>();
        var finalized = 0;

        async Task StepAsync(Op op, Person550 target, int step)
        {
            log.Add($"{step}:{op}:{target.Mark}");
            try
            {
                var outcome = await RunAsync(w, op, target, people[0] == target ? people[1] : people[0], random, step);
                if (outcome == "refused") refusals[op] = refusals.GetValueOrDefault(op) + 1;
                if (outcome == "finalized") finalized++;
                if (await CheckAsync(w, versions) is { } why) throw new Xunit.Sdk.XunitException(why);
            }
            catch (Exception ex)
            {
                throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列 {string.Join(" ", log)}：{ex.GetType().Name} {(ex is Xunit.Sdk.XunitException ? ex.Message : "")}");
            }
        }

        for (var step = 0; step < Steps; step++) await StepAsync((Op)random.Next(Enum.GetValues<Op>().Length), people[random.Next(2)], step);

        // 列の最後に必ず1回ずつ通す（守りに当たる操作を1度も通らない列で「成り立った」と言わない）
        foreach (var person in people)
            foreach (var op in new[] { Op.RecordPre, Op.ImportLab, Op.Insert, Op.Finalize }) await StepAsync(op, person, Steps);
        foreach (var person in people)
            foreach (var op in new[] { Op.StartCorrection, Op.InsertOther, Op.SaveAsOther, Op.CopyOther, Op.FinalizeAsOther, Op.Insert, Op.Finalize }) await StepAsync(op, person, Steps + 1);

        Assert.True(finalized >= 4, $"種 {seed}：確定は {finalized} 回だけで、守りを通っていない");
        foreach (var op in new[] { Op.InsertOther, Op.SaveAsOther, Op.CopyOther, Op.FinalizeAsOther }) Assert.True(refusals.GetValueOrDefault(op) >= 2, $"種 {seed}：{op} を拒んだのは {refusals.GetValueOrDefault(op)} 回だけ");
    }

    private async Task<string> RunAsync(World w, Op op, Person550 target, Person550 other, Random random, int step)
    {
        switch (op)
        {
            case Op.RecordPre:
                target.Pres.Add(await PreinterviewAsync(w.Q, target.Id, target.Encounter, (Weight, $"{50 + random.Next(40)}.{random.Next(10)}")));
                return "";
            case Op.CorrectPre when target.Pres.Count > 0:
                {
                    var i = random.Next(target.Pres.Count);
                    target.Pres[i] = await CorrectPreAsync(w.Q, target.Pres[i], (Weight, $"{50 + random.Next(40)}.{random.Next(10)}"));
                    return "";
                }
            case Op.ImportLab:
                target.Reports.Add(await ReviewedLabAsync(w, $"D-{target.Number}-{step}", target.Number, $"7.{random.Next(10)}{random.Next(10)}"));
                return "";
            case Op.Unlink when target.Reports.Count > 0:
                {
                    var i = random.Next(target.Reports.Count);
                    await UnlinkOkAsync(w.Q, target.Reports[i], target.Id);
                    target.Reports.RemoveAt(i);
                    return "";
                }
            case Op.Insert:
                {
                    var doc = await OpenAsync(w, target);
                    Clear(doc);
                    if (target.Pres.Count > 0) doc.Source("weight", await PreAsync(target.Pres[random.Next(target.Pres.Count)], Weight));
                    if (target.Reports.Count > 0) doc.Source("hba1c", await LabAsync(target.Reports[random.Next(target.Reports.Count)]));
                    using var response = await SaveRawAsync(w.Doctor, doc);
                    Assert.True(response.StatusCode == HttpStatusCode.OK, $"自分の患者の今の値の保存が {(int)response.StatusCode}");
                    target.Open = await LoadAsync(doc.Id);
                    return "";
                }
            case Op.InsertOther when other.Pres.Count + other.Reports.Count > 0:
                {
                    var doc = await OpenAsync(w, target);
                    Clear(doc);
                    if (other.Pres.Count > 0) doc.Source("weight", await PreAsync(other.Pres[random.Next(other.Pres.Count)], Weight));
                    else doc.Source("hba1c", await LabAsync(other.Reports[random.Next(other.Reports.Count)]));
                    return await RefuseAsync(w, () => SaveRawAsync(w.Doctor, doc), () => Reload(target));
                }
            case Op.SaveAsOther:
                {
                    var doc = await OpenAsync(w, target);
                    return await RefuseAsync(w, () => SaveRawAsync(w.Doctor, doc.As(other.Id, other.Encounter)));
                }
            case Op.Copy when target.Finals.Count > 0 && target.Open is null or { Version: 1 }:
                {
                    if (target.Finals.Count == 0) return "";
                    var doc = await OpenAsync(w, target);
                    using var response = await CopyRawAsync(w.Doctor, doc, target.Finals[random.Next(target.Finals.Count)].Version, ["guidance"], "guidance");
                    Assert.True((int)response.StatusCode < 500, $"(e) 応答が {(int)response.StatusCode}");
                    target.Open = await LoadAsync(doc.Id);
                    return "";
                }
            case Op.CopyOther when other.Finals.Count > 0:
                {
                    var doc = await OpenAsync(w, target);
                    return await RefuseAsync(w, () => CopyRawAsync(w.Doctor, doc, other.Finals[random.Next(other.Finals.Count)].Version, ["guidance"], "guidance"));
                }
            case Op.FinalizeAsOther:
                {
                    var doc = await OpenAsync(w, target);
                    return await RefuseAsync(w, () => FinalizeRawAsync(w.Doctor, doc.As(other.Id, other.Encounter)));
                }
            case Op.Finalize when target.Open is not null: return await FinalizeOpenAsync(w, target);
            case Op.StartCorrection when target.Open is null && target.Finals.Count > 0:
                {
                    var i = random.Next(target.Finals.Count);
                    var (id, version) = target.Finals[i];
                    target.Finals.RemoveAt(i);
                    var started = await CorrectAsync(w.Doctor, await LoadAsync(id), version);
                    started.CorrectionReason = "架空の理由：順番の試験";
                    target.Open = await SaveDocAsync(w.Doctor, started.Text("goal", $"架空の目標{step}"));
                    return "";
                }
            case Op.Discard when target.Open is not null:
                {
                    var doc = target.Open;
                    await DiscardDocAsync(w.Doctor, doc);
                    target.Open = null;
                    // 訂正の下書きなら、もとの版が今の版に戻る
                    if (doc.Version > 1) target.Finals.Add((doc.Id, (string)(await ScalarAdminAsync("SELECT id::text FROM documents.document_version WHERE document_id = @d ORDER BY version_number DESC LIMIT 1", ("d", Guid.Parse(doc.Id))))!));
                    return "";
                }
            case Op.Cancel when target.Finals.Count > 1:
                {
                    var i = random.Next(target.Finals.Count);
                    await CancelDocAsync(w.Doctor, await LoadAsync(target.Finals[i].Doc), target.Finals[i].Version);
                    target.Finals.RemoveAt(i);
                    return "";
                }
            default:
                return "";
        }
    }

    private async Task Reload(Person550 person) => person.Open = await LoadAsync(person.Open!.Id);

    private async Task<Doc> OpenAsync(World w, Person550 person) => person.Open ??= await PlanAsync(w, null, person.Encounter, person.Id);

    private static void Clear(Doc doc)
    {
        foreach (var key in new[] { "weight", "hba1c" }) doc.Source(key, null);
    }

    private async Task<string> RefuseAsync(World w, Func<Task<HttpResponseMessage>> send, Func<Task>? then = null)
    {
        var before = await DocumentsFingerprintAsync(w.Tenant);
        using var response = await send();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"(c) 相手の患者を指す操作が {(int)response.StatusCode}");
        Assert.True(before == await DocumentsFingerprintAsync(w.Tenant), "(c) 拒んだ操作が文書の行を変えた");
        if (then is not null) await then();
        return "refused";
    }

    /// <summary>確定する。出所が変わっていれば差し込みを外して保存し直し、知らせがあれば確かめて、もう一度送る。</summary>
    private async Task<string> FinalizeOpenAsync(World w, Person550 person)
    {
        var doc = person.Open!;
        JsonArray? notices = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await FinalizeRawAsync(w.Doctor, doc, notices);
            Assert.True((int)response.StatusCode < 500, $"(e) 応答が {(int)response.StatusCode}");
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
            if (response.StatusCode == HttpStatusCode.OK)
            {
                person.Finals.Add((doc.Id, (string)json["versionId"]!));
                person.Open = null;
                return "finalized";
            }

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var code = ((string?)json["type"])?.Split(':')[^1]; // W1
            if (code == "document-notices-unacknowledged") notices = NoticesOf(json);
            else
            {
                Assert.Equal("document-source-changed", code);
                Clear(doc);
                doc = person.Open = await SaveDocAsync(w.Doctor, doc);
            }
        }

        throw new Xunit.Sdk.XunitException("差し込みを外し、知らせを確かめても確定できない");
    }

    private async Task<string?> CheckAsync(World w, Dictionary<string, string> versions)
    {
        foreach (var (table, document) in new[] { ("documents.draft_source", "x.document_id"), ("documents.version_source", "(SELECT v.document_id FROM documents.document_version v WHERE v.tenant_id = x.tenant_id AND v.id = x.version_id)") })
        {
            var wrong = await CountAsync($"""
                SELECT count(*) FROM {table} x JOIN documents.document d ON d.tenant_id = x.tenant_id AND d.id = {document}
                WHERE x.tenant_id = @t AND (x.patient_id <> d.patient_id
                  OR (x.source_kind = 'preinterview' AND NOT EXISTS (
                        SELECT 1 FROM records.preinterview_measurement m WHERE m.tenant_id = x.tenant_id AND m.id = x.source_id AND m.patient_id = d.patient_id))
                  OR (x.source_kind = 'lab_result' AND NOT EXISTS (
                        SELECT 1 FROM orders.lab_result v JOIN orders.lab_result_link l ON l.tenant_id = v.tenant_id AND l.report_id = v.report_id
                        WHERE v.tenant_id = x.tenant_id AND v.id = x.source_id AND l.patient_id = d.patient_id)))
                """, ("t", w.Tenant));
            if (wrong > 0) return $"(a) {table} に、文書の患者のものでない差し込みが {wrong} 行ある";
        }

        foreach (var table in new[] { "documents.draft_field", "documents.version_field" })
        {
            var wrong = await CountAsync($"""
                SELECT count(*) FROM {table} x JOIN documents.document_version v ON v.tenant_id = x.tenant_id AND v.id = x.copied_from_version_id
                WHERE x.tenant_id = @t AND v.patient_id <> x.patient_id
                """, ("t", w.Tenant));
            if (wrong > 0) return $"(a) {table} に、別の患者の版から写した欄が {wrong} 行ある";
        }

        if (await CountAsync("""
            SELECT (SELECT count(*) FROM documents.document_draft x JOIN documents.document d ON d.tenant_id = x.tenant_id AND d.id = x.document_id WHERE x.tenant_id = @t AND x.patient_id <> d.patient_id)
                 + (SELECT count(*) FROM documents.document_version x JOIN documents.document d ON d.tenant_id = x.tenant_id AND d.id = x.document_id WHERE x.tenant_id = @t AND x.patient_id <> d.patient_id)
            """, ("t", w.Tenant)) > 0) return "(a) 下書きか版の患者が、文書の患者と違う";

        var ids = JsonNode.Parse((string)(await ScalarAdminAsync("SELECT coalesce(json_agg(id::text), '[]')::text FROM documents.document_version WHERE tenant_id = @t", ("t", w.Tenant)))!)!
            .AsArray().Select(i => (string)i!).ToHashSet(StringComparer.Ordinal);
        if (versions.Keys.Any(v => !ids.Contains(v))) return "(b) 確定した版が消えた";
        foreach (var id in ids)
        {
            var print = await VersionPrintAsync(id);
            if (versions.TryGetValue(id, out var before) && before != print) return "(b) 確定した版が変わった";
            versions[id] = print;
        }

        var alive = await CountAsync("""
            SELECT count(*) FROM (
              SELECT x.document_id, count(*) AS n, bool_or(EXISTS (SELECT 1 FROM documents.document_cancellation c WHERE c.tenant_id = x.tenant_id AND c.document_id = x.document_id)) AS cancelled
              FROM documents.document_draft x
              WHERE x.tenant_id = @t AND x.finalized_version_id IS NULL AND NOT EXISTS (SELECT 1 FROM documents.draft_discard g WHERE g.tenant_id = x.tenant_id AND g.document_id = x.document_id
                AND g.version_number = x.version_number AND g.attempt_number = x.attempt_number)
              GROUP BY x.document_id) s WHERE s.n > 1 OR s.cancelled
            """, ("t", w.Tenant));
        return alive > 0 ? "(d) 生きている下書きが2つある文書か、取消したのに生きている下書きのある文書がある" : null;
    }
}
