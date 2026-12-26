using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 渡すとき・写しを刷るときの守りが、操作の順番を変えても成り立つか（#550 の C。docs/process/design-and-verification.md の 3.5、docs/specs/documents.md 13.1 の DOC-29 の後の3つ、22.3 の K2）の受入試験。実装より先に qa が書いた。
/// 操作を System.Random(種) で選んで並べた列を API で流し、印刷・送り直し・写し・交付のたびに、通るか止まるかを、試験が操作の記録から自分で求めた答えと比べる
/// （サーバーの handoutBlock・sourceState・linkReviewMissing には頼らない。止まるべきものが通ることと、渡せるものが止まり続けることの両方を落とす）：
///  (a) 渡すための印刷・その送り直し・交付が通るのは、取消していない文書の今の確定版で、訂正の下書きがなく、生年月日が確定の時点と同じで、差し込みの出所がすべて今の値で、
///      検査結果の値を今の結び付けで確認した医師がいて、確かめていない知らせがなく、氏名が違うなら今の登録と同じ氏名・生年月日の版の ID を付けた（送り直しは、行に残っている）ときだけ
///  (b) 氏名の確かめで通った行には、その版の番号が残り、要らなかった行は NULL
///  (c) 写しの印刷が通るのは、刷る版の差し込みのうち結び付けの生きている検査結果のすべてに、今の結び付けで確認した医師がいて、別の患者の値だった行をちょうど送ったときだけ
///  (d) 止まった操作は印刷・交付の行を作らず、P1' の患者・受付として送った操作はいつも 409
///  (e) 確定した版の中身と要約値は、列の終わりまで変わらない。どの応答も 5xx でない
/// 前回の写し（写した元の変化の知らせ）はこの列に入れない（B の列 <see cref="Issue550OrderIndependenceTests"/> と DOC-18 の個別の試験で見る）。知らせは「取り込めていない訂正」で作る。
/// 落ちたときは、種と操作の列（操作の種類だけ）を失敗の文に出す。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550PrintOrderTests : Issue550PrintBase
{
    private const int Steps = 70;

    private enum Op
    {
        RecordPre, CorrectPre, ImportLab, CorrectLab, Block, Unlink, Relink, Review, NewPlan, StartCorrection, FinishCorrection, Discard, Cancel, Acknowledge, Rename, ChangeBirth,
        Handout, Handout2, Resend, Copy, HandOver, HandOver2, AsOther,
    }

    private sealed class LabReport(string report, string accession, string value)
    {
        public string Report { get; } = report;
        public string Accession { get; } = accession;
        public string Value { get; set; } = value;
        public int ValueVersion { get; set; } = 1;
        public bool Linked { get; set; } = true;
        public int LinkNo { get; set; } = 1;
        /// <summary>今の結び付けで、医師が確認した HbA1c の値の ID。</summary>
        public HashSet<string> Reviewed { get; } = [value];
        /// <summary>取り込めていない訂正のうち、最も新しいものの中身。</summary>
        public string? Blocked { get; set; }
        public bool Insertable => Linked && Reviewed.Contains(Value);
    }

    private sealed record Registration(string Id, string Name, string Birth);

    private sealed class Version(Document document, string id, Registration at, string? weight, LabReport? lab, string? labValue)
    {
        public Document Document { get; } = document;
        public string Id { get; } = id;
        public Registration At { get; } = at;
        public string? Weight { get; } = weight;
        public LabReport? Lab { get; } = lab;
        public string? LabValue { get; } = labValue;
        public HashSet<string> Acknowledged { get; } = [];
        public string Print { get; set; } = "";
    }

    private sealed class Document(Doc doc)
    {
        public Doc Doc { get; set; } = doc;
        public List<Version> Versions { get; } = [];
        public bool Cancelled { get; set; }
        public Doc? Correction { get; set; }
    }

    private sealed record Printed(Guid Request, Version Version, Registration? Acknowledged);

    private sealed class Model(Registration now)
    {
        public Registration Now { get; set; } = now;
        public List<Registration> Registrations { get; } = [now];
        public List<Pre> Pres { get; } = [];
        public HashSet<string> CurrentWeights { get; } = [];
        public List<LabReport> Labs { get; } = [];
        public List<Document> Documents { get; } = [];
        public List<Printed> Handouts { get; } = [];
        public Dictionary<string, int> Seen { get; } = new(StringComparer.Ordinal);
        public long Rows { get; set; }

        /// <summary>渡してはいけない理由（なければ空）。操作の記録だけから求める。</summary>
        public string[] ReasonsToStop(Version v)
        {
            var reasons = new List<string>();
            if (v.Document.Cancelled) reasons.Add("取消");
            if (v != v.Document.Versions[^1]) reasons.Add("古い版");
            if (v.Document.Correction is not null) reasons.Add("訂正中");
            if (v.At.Birth != Now.Birth) reasons.Add("生年月日");
            if (v.Weight is not null && !CurrentWeights.Contains(v.Weight)) reasons.Add("予診の変化");
            if (v.Lab is { } lab)
            {
                if (!lab.Linked || lab.Value != v.LabValue) reasons.Add("検査結果の変化");
                else if (!lab.Reviewed.Contains(v.LabValue!)) reasons.Add("結び直しの未確認");
                if (lab.Blocked is { } blocked && !v.Acknowledged.Contains(blocked)) reasons.Add("知らせ");
            }

            return [.. reasons];
        }

        public void Saw(string what) => Seen[what] = Seen.GetValueOrDefault(what) + 1;
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-585")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-590")]
    [Trait("Hazard", "HZ-591")]
    [InlineData(5501)]
    [InlineData(55010)]
    [InlineData(550100)]
    [InlineData(5501000)]
    public async Task DOC29_K2_a_document_leaves_the_clinic_only_when_every_condition_holds_at_that_moment_in_any_order_of_operations_without_copied_goals(int seed)
    {
        var random = new Random(seed);
        var w = await WorldAsync();
        var m = new Model(new Registration(await CurrentVersionIdAsync(w.Q.S.Tenant, w.P1), "架空　太郎", "1980-04-02"));
        var log = new List<string>();

        async Task StepAsync(Op op)
        {
            log.Add(op.ToString());
            try
            {
                await RunAsync(w, m, op, random, log.Count);
                var rows = await CountAsync("SELECT (SELECT count(*) FROM documents.document_print WHERE tenant_id = @t) + (SELECT count(*) FROM documents.document_handover WHERE tenant_id = @t)", ("t", w.Tenant));
                Assert.True(rows == m.Rows, $"(d) 印刷・交付の行が {rows}（{m.Rows} のはず）");
            }
            catch (Exception ex)
            {
                throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列 {string.Join(" ", log)}：{ex.GetType().Name} {(ex is Xunit.Sdk.XunitException ? ex.Message : "")}");
            }
        }

        foreach (var op in new[] { Op.RecordPre, Op.ImportLab, Op.NewPlan }) await StepAsync(op);
        for (var step = 0; step < Steps; step++) await StepAsync((Op)random.Next(Enum.GetValues<Op>().Length));

        // 列の最後に、渡せる状態と止まるべき状態を必ず1回ずつ通す（守りに当たらない列で「成り立った」と言わない）
        if (m.Documents.FirstOrDefault(d => d.Correction is not null) is not null) await StepAsync(Op.Discard);
        foreach (var op in new[]
                 {
                     Op.RecordPre, Op.ImportLab, Op.NewPlan, Op.Handout, Op.HandOver, Op.Copy, Op.Unlink, Op.Handout, Op.Copy, Op.Relink, Op.Handout, Op.HandOver, Op.Copy, Op.Review, Op.Handout, Op.HandOver, Op.Copy,
                     Op.Block, Op.Handout, Op.Acknowledge, Op.Handout, Op.Rename, Op.Handout, Op.Handout2, Op.HandOver2, Op.ChangeBirth, Op.Handout2, Op.ChangeBirth, Op.Handout2,
                     Op.StartCorrection, Op.Handout2, Op.Discard, Op.CorrectPre, Op.Handout2, Op.HandOver2, Op.Cancel, Op.Handout2, Op.AsOther,
                 })
            await StepAsync(op);

        foreach (var version in m.Documents.SelectMany(d => d.Versions)) Assert.True(version.Print == await VersionPrintAsync(version.Id), $"種 {seed}：(e) 確定した版の中身が変わった");
        foreach (var needed in new[] { "渡せた：印刷", "渡せた：交付", "刷れた：写し", "止まった：写し", "止まった：結び直しの未確認", "止まった：検査結果の変化", "止まった：予診の変化", "止まった：知らせ", "止まった：生年月日", "止まった：訂正中", "止まった：取消", "止まった：氏名" })
            Assert.True(m.Seen.GetValueOrDefault(needed) > 0, $"種 {seed}：「{needed}」の場面が1回もない（空振り。{string.Join("、", m.Seen.Select(s => $"{s.Key} {s.Value}"))}）");
    }

    private async Task RunAsync(World w, Model m, Op op, Random random, int step)
    {
        T Pick<T>(IReadOnlyList<T> of) => step > Steps + 3 ? of[^1] : of[random.Next(of.Count)]; // 最後の決まった列では、いちばん新しいものを使う
        var versions = m.Documents.SelectMany(d => d.Versions).ToList();
        var correcting = m.Documents.FirstOrDefault(d => d.Correction is not null);
        switch (op)
        {
            case Op.RecordPre:
                {
                    var pre = await PreinterviewAsync(w.Q, w.P1, w.E1, (Weight, $"{50 + random.Next(40)}.{random.Next(10)}"));
                    m.Pres.Add(pre);
                    m.CurrentWeights.Add((await PreAsync(pre, Weight)).Id);
                    return;
                }
            case Op.CorrectPre when m.Pres.Count > 0:
                {
                    var i = m.Pres.IndexOf(Pick(m.Pres));
                    m.CurrentWeights.Remove((await PreAsync(m.Pres[i], Weight)).Id);
                    m.Pres[i] = await CorrectPreAsync(w.Q, m.Pres[i], (Weight, $"{50 + random.Next(40)}.{random.Next(10)}"));
                    m.CurrentWeights.Add((await PreAsync(m.Pres[i], Weight)).Id);
                    return;
                }
            case Op.ImportLab:
                {
                    var accession = $"PO-{step}";
                    var report = await ReviewedLabAsync(w, accession, 1, $"7.{random.Next(10)}{random.Next(10)}");
                    m.Labs.Add(new LabReport(report, accession, (await LabAsync(report)).Id));
                    return;
                }
            case Op.CorrectLab when m.Labs.Where(l => l is { Linked: true, Blocked: null }).ToList() is { Count: > 0 } labs:
                {
                    var lab = Pick(labs);
                    lab.ValueVersion++;
                    await CorrectLabAsync(w.Q, lab.Accession, hba1c: $"8.{lab.ValueVersion % 10}{lab.ValueVersion / 10}");
                    lab.Value = (await LabAsync(lab.Report, version: lab.ValueVersion)).Id;
                    return;
                }
            case Op.Block when m.Labs.Where(l => l.Linked).ToList() is { Count: > 0 } labs:
                {
                    var (lab, value) = (Pick(labs), step > Steps + 3 ? "9.70" : random.Next(2) == 0 ? "9.90" : "9.80");
                    await BlockedCorrectionAsync(w, lab.Accession, value);
                    lab.Blocked = value;
                    return;
                }
            case Op.Unlink when m.Labs.Where(l => l.Linked).ToList() is { Count: > 0 } labs:
                {
                    var lab = Pick(labs);
                    await UnlinkOkAsync(w.Q, lab.Report, w.P1);
                    lab.Linked = false;
                    lab.Reviewed.Clear();
                    return;
                }
            case Op.Relink when m.Labs.Where(l => !l.Linked).ToList() is { Count: > 0 } labs:
                {
                    var lab = Pick(labs);
                    await LinkAgainAsync(w, lab.Report, ++lab.LinkNo);
                    lab.Linked = true;
                    return;
                }
            case Op.Review when m.Labs.Where(l => l.Linked && !l.Reviewed.Contains(l.Value)).ToList() is { Count: > 0 } labs:
                {
                    var lab = Pick(labs);
                    await ReviewCurrentOkAsync(random.Next(2) == 0 ? w.Doctor : w.DoctorB, lab.Report, w.P1);
                    lab.Reviewed.Add(lab.Value);
                    return;
                }
            case Op.NewPlan when correcting is null:
                {
                    var doc = new Document(await PlanAsync(w, goal: $"架空の目標{step}"));
                    m.Documents.Add(doc);
                    await FinalizeAsync(w, m, doc, doc.Doc, random, step > Steps + 3);
                    return;
                }
            case Op.StartCorrection when correcting is null && m.Documents.Where(d => !d.Cancelled).ToList() is { Count: > 0 } documents:
                {
                    var doc = Pick(documents);
                    doc.Correction = await CorrectAsync(w.Doctor, doc.Doc, doc.Versions[^1].Id);
                    return;
                }
            case Op.FinishCorrection when correcting is not null:
                correcting.Correction!.CorrectionReason = "架空の理由：順番の試験";
                await FinalizeAsync(w, m, correcting, correcting.Correction, random, false);
                correcting.Correction = null;
                return;
            case Op.Discard when correcting is not null:
                await DiscardDocAsync(w.Doctor, correcting.Correction!);
                correcting.Correction = null;
                return;
            case Op.Cancel when m.Documents.Where(d => d is { Cancelled: false, Correction: null }).ToList() is { Count: > 1 } documents:
                {
                    var doc = Pick(documents);
                    await CancelDocAsync(w.Doctor, doc.Doc, doc.Versions[^1].Id);
                    doc.Cancelled = true;
                    return;
                }
            // 結び付けを取り消した値には、取り込めていない訂正の知らせが出ない（6.7）ので、確かめるものがない。結び付け直せば、また出る
            case Op.Acknowledge when versions.Where(v => v == v.Document.Versions[^1] && v.Document is { Cancelled: false, Correction: null } && v.Lab is { Linked: true, Blocked: { } b } && !v.Acknowledged.Contains(b)).ToList() is { Count: > 0 } open:
                {
                    var v = Pick(open);
                    await ReadAsync(await AcknowledgeRawAsync(w.Doctor, v.Document.Doc, v.Id, NoticesOf(await RowAsync(w.Doctor, v.Document.Doc, v.Id))));
                    v.Acknowledged.Add(v.Lab!.Blocked!);
                    return;
                }
            case Op.Rename:
                await RegisterAsync(w, m, m.Now.Name == "架空　太郎" ? "架空　花太郎" : "架空　太郎", null);
                return;
            case Op.ChangeBirth:
                await RegisterAsync(w, m, null, m.Now.Birth == "1980-04-02" ? "1980-04-20" : "1980-04-02");
                return;
            case Op.Handout or Op.Handout2 when versions.Count > 0:
                {
                    var (v, seen) = (Pick(versions), Acknowledge(m, op == Op.Handout2, random, step));
                    var request = Guid.NewGuid();
                    if (await PassedAsync(m, v, seen, await PrintRawAsync(w.Clerk, v.Document.Doc, v.Id, seen?.Id, request), "印刷"))
                    {
                        var needed = v.At.Name != m.Now.Name;
                        m.Handouts.Add(new Printed(request, v, needed ? seen : null));
                        await CheckRowAsync(v, needed ? seen : null, (await PrintRowsAsync(v.Id)).Single(r => Guid.Parse((string)r["request_id"]!) == request));
                    }

                    return;
                }
            case Op.Resend when m.Handouts.Count > 0:
                {
                    var printed = Pick(m.Handouts);
                    // 送り直しでは、本文の印でなく、行に残した版が効く
                    var now = printed.Version.At.Name != m.Now.Name ? m.Now : null;
                    var rows = m.Rows;
                    await PassedAsync(m, printed.Version, printed.Acknowledged, await PrintRawAsync(w.Clerk, printed.Version.Document.Doc, printed.Version.Id, now?.Id, printed.Request), "印刷");
                    m.Rows = rows; // 行は増えない
                    return;
                }
            case Op.HandOver or Op.HandOver2 when versions.Count > 0:
                {
                    var (v, seen) = (Pick(versions), Acknowledge(m, op == Op.HandOver2, random, step));
                    var request = Guid.NewGuid();
                    if (await PassedAsync(m, v, seen, await HandOverRawAsync(w, w.Clerk, v.Document.Doc, v.Id, notPrinted: true, demographics: seen?.Id, requestId: request), "交付"))
                        await CheckRowAsync(v, v.At.Name != m.Now.Name ? seen : null, (await HandoverRowsAsync(v.Id)).Single(r => Guid.Parse((string)r["request_id"]!) == request));
                    return;
                }
            case Op.Copy when versions.Count > 0:
                {
                    var v = Pick(versions);
                    var unlinked = v.Lab is { Linked: false } ? new[] { await SourceRowAsync(v.Id, v.LabValue!) } : null;
                    // 訂正された値も、今の結び付けに確認が1つあれば刷れる
                    var stops = v.Lab is { Linked: true } lab && (lab.Value == v.LabValue ? !lab.Reviewed.Contains(v.LabValue!) : lab.Reviewed.Count == 0);
                    if (unlinked is not null)
                    {
                        using var blind = await CopyPrintRawAsync(w.Doctor, v.Document.Doc, v.Id);
                        Assert.True(blind.StatusCode == HttpStatusCode.Conflict, $"(c) 別の患者の値を確かめない写しが {(int)blind.StatusCode}");
                    }

                    using var response = await CopyPrintRawAsync(w.Doctor, v.Document.Doc, v.Id, unlinked: unlinked);
                    Assert.True(response.StatusCode == (stops ? HttpStatusCode.Conflict : HttpStatusCode.Created), $"(c) 写しが {(int)response.StatusCode}（{(stops ? "結び直しの未確認で止まる" : "刷れる")}はず）");
                    if (!stops) m.Rows++;
                    m.Saw(stops ? "止まった：写し" : "刷れた：写し");
                    return;
                }
            case Op.AsOther when versions.Count > 0:
                {
                    var v = Pick(versions);
                    foreach (var response in new[]
                             {
                                 await PrintRawAsync(w.Clerk, v.Document.Doc.As(w.P2, w.E2), v.Id), await CopyPrintRawAsync(w.Doctor, v.Document.Doc.As(w.P2, w.E2), v.Id),
                                 await HandOverRawAsync(w, w.Clerk, v.Document.Doc.As(w.P2, w.E2), v.Id, notPrinted: true),
                             })
                        await FailAsync(response, HttpStatusCode.Conflict, "document-context-mismatch");
                    return;
                }
            default:
                return;
        }
    }

    /// <summary>送る確かめの印：なし・今の登録・前の登録のどれか（sure なら今の登録。最後の決まった列では、sure でなければ印なし）。</summary>
    private static Registration? Acknowledge(Model m, bool sure, Random random, int step) => sure ? m.Now : step > Steps + 3 ? null : random.Next(3) switch { 0 => null, 1 => m.Now, _ => m.Registrations[random.Next(m.Registrations.Count)] };

    /// <summary>通ったかを、操作の記録から求めた答えと比べる。seen は、送った（送り直しなら、行に残した）登録。</summary>
    private static async Task<bool> PassedAsync(Model m, Version v, Registration? seen, HttpResponseMessage response, string what)
    {
        using (response)
        {
            var reasons = m.ReasonsToStop(v);
            var nameStops = reasons.Length == 0 && v.At.Name != m.Now.Name && !(seen is not null && seen.Name == m.Now.Name && seen.Birth == m.Now.Birth);
            var passes = reasons.Length == 0 && !nameStops;
            var raw = response.IsSuccessStatusCode ? "" : (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))?["type"];
            Assert.True(passes ? response.IsSuccessStatusCode : response.StatusCode == HttpStatusCode.Conflict,
                $"(a) {what}が {(int)response.StatusCode} {raw}（{(passes ? "通る" : $"止まる。理由 {string.Join("・", nameStops ? ["氏名"] : reasons)}")} はず）");
            foreach (var reason in nameStops ? ["氏名"] : reasons) m.Saw($"止まった：{reason}");
            if (passes)
            {
                m.Rows++;
                m.Saw($"渡せた：{what}");
            }

            return passes;
        }
    }

    private async Task CheckRowAsync(Version v, Registration? acknowledged, JsonObject row)
    {
        var number = (int?)row["acknowledged_demographics_version"];
        Assert.True(acknowledged is null ? number is null : number == await DemographicsNumberAsync(acknowledged.Id), "(b) 行に残った確かめの版が、送ったものと違う");
        Assert.True(acknowledged is null || await RegistrationHoldsAsync(v.Id, number), "(b) 残った確かめの版が、氏名が違い生年月日が同じ版でない");
    }

    private async Task RegisterAsync(World w, Model m, string? name, string? birth)
    {
        var id = await ChangePatientAsync(w, name, birth);
        m.Now = new Registration(id, name ?? m.Now.Name, birth ?? m.Now.Birth);
        m.Registrations.Add(m.Now);
    }

    /// <summary>今差し込める予診・検査結果（なければ外す）を差し込んで保存し、知らせがあれば確かめて確定する。</summary>
    private async Task FinalizeAsync(World w, Model m, Document document, Doc draft, Random random, bool newest)
    {
        var pre = m.Pres.Count == 0 ? null : newest ? m.Pres[^1] : m.Pres[random.Next(m.Pres.Count)];
        var labs = m.Labs.Where(l => l.Insertable).ToList();
        var lab = labs.Count == 0 ? null : newest ? labs[^1] : labs[random.Next(labs.Count)];
        var weight = pre is null ? null : await PreAsync(pre, Weight);
        draft.Source("weight", weight).Source("hba1c", lab is null ? null : new Src(LabSourceKind, lab.Value));
        var doc = await SaveDocAsync(w.Doctor, draft);
        var response = await FinalizeRawAsync(w.Doctor, doc);
        if (lab?.Blocked is not null)
            response = await FinalizeRawAsync(w.Doctor, doc, NoticesOf((await FailAsync(response, HttpStatusCode.Conflict, NoticesOpen)).Json));
        var id = (string)(await ReadAsync(response))["versionId"]!;
        var version = new Version(document, id, m.Now, weight?.Id, lab, lab?.Value) { Print = await VersionPrintAsync(id) };
        if (lab?.Blocked is { } blocked) version.Acknowledged.Add(blocked);
        document.Versions.Add(version);
        document.Doc = doc;
    }
}
