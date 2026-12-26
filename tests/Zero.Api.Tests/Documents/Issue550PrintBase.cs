using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 文書の印刷・交付・見直しの時期（#550、M3-20b の C、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/documents.md（5.6 の表、6.3 の「続きへ必ず進める」、6.7 の紙が外に出たか、6.8〜6.10、7.1・7.3、8〜11節、13.1、22節）。記録の版の印刷（7.4、DOC-28）は D なので含めない。
///
/// 設計メモが決めていなくて推測した点（名前の合わせ込みは、このファイルの定数と補助関数だけで済むようにした）：
/// P1 渡し方の口の応答は、code・label・active・displayOrder と ID（<see cref="MethodIdName"/>）を持つ入れ物の並び。PATCH は変える項目だけを受ける。
/// P2 版ごとの交付の状態の項目名は <see cref="HandoverStateName"/>。値は 6.10 の表のとおり。
/// P3 患者の一覧の REQ-333 の経過は、先頭の <see cref="ReviewName"/>。中身は months・days・highlight（設定を読めないときは settingUnreadable: true）。交付の記録がなければ null。
/// P4 409 version-not-printed の「最後に刷った版の番号」は <see cref="LastPrintedName"/>（一度も刷っていなければ null か、項目なし）。
/// P5 交付の 201 の本文は決まっていないので、行は DB から読む。
/// P6 今日・交付した日は DB の時刻（日本の日付）で決まる（受付の診療日と同じ）。
/// P7 印刷の判定が受ける「下書きの handout」は、確定した版がない文書に、見つからない版の ID を送ったもの。
/// </summary>
public abstract class Issue550PrintBase : Issue550Base
{
    protected const string Methods = "/api/document-handover-methods";
    protected const string MethodIdName = "methodId";
    protected const string HandoverStateName = "handoverState";
    protected const string ReviewName = "carePlanReview";
    protected const string LastPrintedName = "lastPrintedVersionNumber";
    protected const string ReviewSetting = "documents.care_plan.review_highlight_after_months";

    // 紙の数（設計メモ 22.4）。実際のプリンターで見て直すときは、ここだけを変える。
    protected const int PageLines = 40;
    protected const int ValueWidth = 34;
    protected const int LabelWidth = 12;

    protected const string CopyUnlinked = "copy-unlinked-unacknowledged";
    protected const string Unreviewed = "lab-result-unreviewed";
    protected const string SourceChanged = "document-source-changed";
    protected const string NameChanged = "patient-demographics-changed";
    protected const string BirthChanged = "patient-birth-date-changed";
    protected const string NoticesOpen = "document-notices-unacknowledged";
    protected const string Unreadable = "document-source-unreadable";

    /// <summary>印刷・交付の表（追記だけ）。</summary>
    protected static readonly string[] OutputTables = ["documents.document_print", "documents.document_handover"];

    /// <summary>止めたときに、どの職種の応答にも現れてはいけない言葉（6.8「符号だけを返す」）。</summary>
    private static readonly string[] HiddenInRefusals =
        ["\"paper\"", "\"pages\"", "fieldKey", "observedId", "sourceId", "sourceState", "unlinked\"", "superseded", "withdrawn", "\"notices\"", "linkReviewMissing", "\"versionId\"", "架空の", "太郎"];

    // ---------- 印刷 ----------

    protected static JsonObject PrintBody(Doc doc, string versionId, string kind = "handout", string? purpose = null, string? demographics = null, string[]? unlinked = null, Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["patientId"] = doc.PatientId, ["encounterId"] = doc.EncounterId, ["versionId"] = versionId, ["printKind"] = kind,
        };
        if (purpose is not null) body["purpose"] = purpose;
        if (demographics is not null) body["acknowledgedDemographicsVersionId"] = demographics;
        if (unlinked is not null) body["acknowledgedUnlinkedSourceIds"] = new JsonArray(unlinked.Select(i => (JsonNode?)i).ToArray());
        return body;
    }

    protected static Task<HttpResponseMessage> PrintRawAsync(Browser browser, Doc doc, string versionId, string? demographics = null, Guid? requestId = null) =>
        browser.PostAsync($"{Docs}/{doc.Id}/prints", PrintBody(doc, versionId, demographics: demographics, requestId: requestId));

    protected static Task<HttpResponseMessage> CopyPrintRawAsync(Browser browser, Doc doc, string versionId, string purpose = "referral", string[]? unlinked = null, Guid? requestId = null) =>
        browser.PostAsync($"{Docs}/{doc.Id}/prints", PrintBody(doc, versionId, "copy", purpose, null, unlinked, requestId));

    /// <summary>刷れたことを確かめ、応答（printId・printNumber・printedAt・paper）を返す。</summary>
    protected static async Task<JsonNode> PrintedAsync(HttpResponseMessage response)
    {
        var json = await ReadAsync(response);
        foreach (var name in new[] { "printId", "printNumber", "printedAt", "paper" }) Assert.True(json[name] is not null, $"印刷の応答に {name} がない");
        return json;
    }

    protected static async Task<JsonNode> PrintOkAsync(Browser browser, Doc doc, string versionId, string? demographics = null, Guid? requestId = null) =>
        await PrintedAsync(await PrintRawAsync(browser, doc, versionId, demographics, requestId));

    protected static async Task<JsonNode> CopyPrintOkAsync(Browser browser, Doc doc, string versionId, string purpose = "referral", string[]? unlinked = null, Guid? requestId = null) =>
        await PrintedAsync(await CopyPrintRawAsync(browser, doc, versionId, purpose, unlinked, requestId));

    // ---------- 紙 ----------

    protected static JsonObject[] PagesOf(JsonNode response) => [.. response["paper"]!["pages"]!.AsArray().Select(p => p!.AsObject())];

    /// <summary>紙の本文の1段。</summary>
    protected sealed record PaperLine(string Label, string Text, bool IsState);

    protected static PaperLine[] LinesOf(JsonNode response) =>
        [.. PagesOf(response).SelectMany(p => p["lines"]!.AsArray()).Select(l => new PaperLine((string)l!["label"]!, (string)l["text"]!, (bool)l["isState"]!))];

    /// <summary>全ページの本文を、段の切れ目なしでつないだ文字（長い文が欠けずに並ぶことを照らす）。</summary>
    protected static string BodyOf(JsonNode response) => string.Concat(LinesOf(response).Select(l => l.Text));

    /// <summary>写しの欄の状態の段（刷る順）。</summary>
    protected static string[] StatesOf(JsonNode response) => [.. LinesOf(response).Where(l => l.IsState).Select(l => l.Text)];

    /// <summary>その文字を含む段の、次の段が状態の段ならその文。違えば null。</summary>
    protected static string? StateAfter(JsonNode response, string text)
    {
        var lines = LinesOf(response);
        var at = Array.FindIndex(lines, l => l.Text.Contains(text, StringComparison.Ordinal));
        Assert.True(at >= 0, $"紙に「{text}」の段がない");
        return at + 1 < lines.Length && lines[at + 1].IsState ? lines[at + 1].Text : null;
    }

    /// <summary>設計メモ 20.11 の字の数え方（全角1、半角 0.7、M・W・m・w・@・% は1）。</summary>
    protected static double WidthOf(string text) => text.Sum(c => c < 0x80 && "MWmw@%".IndexOf(c, StringComparison.Ordinal) < 0 ? 0.7 : 1.0);

    protected static string SlashDate(string day) => day.Replace('-', '/');

    // ---------- 交付 ----------

    protected static async Task<JsonObject[]> MethodsAsync(Browser browser) =>
        [.. Objects(await ReadAsync(await browser.GetAsync(Methods))).Where(o => o.ContainsKey("code") && o.ContainsKey("label"))];

    protected static async Task<string> MethodIdAsync(Browser browser, string code = "in_person") =>
        (string)(await MethodsAsync(browser)).Single(m => (string?)m["code"] == code)[MethodIdName]!;

    protected static Task<HttpResponseMessage> PatchMethodAsync(World w, string methodId, params (string Name, JsonNode? Value)[] changes) =>
        w.Admin.SendAsync(HttpMethod.Patch, $"{Methods}/{methodId}", With([], changes));

    protected static JsonObject HandoverBody(Doc doc, string versionId, string methodId, string? encounterId, bool? notPrinted = null, string? demographics = null, Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["patientId"] = doc.PatientId, ["encounterId"] = doc.EncounterId, ["versionId"] = versionId, ["methodId"] = methodId,
            ["handoverEncounterId"] = encounterId,
        };
        if (notPrinted is { } ack) body["notPrintedAcknowledged"] = ack;
        if (demographics is not null) body["acknowledgedDemographicsVersionId"] = demographics;
        return body;
    }

    /// <summary>今日の受付（既定は文書の患者の最初の受付）で、窓口で手渡しとして記録する。</summary>
    protected static async Task<HttpResponseMessage> HandOverRawAsync(World w, Browser browser, Doc doc, string versionId, bool? notPrinted = null, string? demographics = null, Guid? requestId = null, string? encounterId = null) =>
        await browser.PostAsync($"{Docs}/{doc.Id}/handovers",
            HandoverBody(doc, versionId, await MethodIdAsync(w.Clerk), encounterId ?? (doc.PatientId == w.P1 ? w.E1 : w.E2), notPrinted, demographics, requestId));

    protected static async Task HandOverOkAsync(World w, Browser browser, Doc doc, string versionId, bool? notPrinted = null, string? demographics = null, Guid? requestId = null, string? encounterId = null) =>
        await ReadAsync(await HandOverRawAsync(w, browser, doc, versionId, notPrinted, demographics, requestId, encounterId));

    /// <summary>医事職員が刷って渡す。</summary>
    protected static async Task PrintAndHandOverAsync(World w, Doc doc, string versionId, string? encounterId = null)
    {
        await PrintOkAsync(w.Clerk, doc, versionId);
        await HandOverOkAsync(w, w.Clerk, doc, versionId, encounterId: encounterId);
    }

    protected async Task<JsonObject[]> OutputRowsAsync(string table, string versionId) =>
        [.. JsonNode.Parse((string)(await ScalarAdminAsync($"SELECT coalesce(json_agg(to_jsonb(x) ORDER BY to_jsonb(x)->>'printed_at', to_jsonb(x)->>'handed_at'), '[]')::text FROM documents.{table} x WHERE x.version_id = @v", ("v", Guid.Parse(versionId))))!)!
            .AsArray().Select(r => r!.AsObject())];

    protected Task<JsonObject[]> PrintRowsAsync(string versionId) => OutputRowsAsync("document_print", versionId);

    protected Task<JsonObject[]> HandoverRowsAsync(string versionId) => OutputRowsAsync("document_handover", versionId);

    /// <summary>交付の時刻を過去に置く（追記だけの表なので、管理用の接続で、トリガーを止めて直す。見直しの時期の場面の準備だけに使う）。</summary>
    protected Task SetHandedAtAsync(string versionId, DateTimeOffset at) => ExecAdminAsync(
        "SET session_replication_role = replica; UPDATE documents.document_handover SET handed_at = @a WHERE version_id = @v", ("a", at.ToUniversalTime()), ("v", Guid.Parse(versionId)));

    protected static DateTimeOffset TokyoTime(string day, int hour = 12, int minute = 0) =>
        new(DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(9));

    // ---------- 止まること ----------

    protected async Task<(long Handout, long Copy, long Handover)> OutputAuditsAsync(World w) =>
        (await DoneAsync(w, "document.printed"), await DoneAsync(w, "output.printed"), await DoneAsync(w, "document.handed_over"));

    /// <summary>
    /// 印刷・交付が止まることの確かめの形：状態と符号、応答は符号だけ（紙・欄・状態・ID・氏名がない）、文書・印刷・交付のどの行も変わらず、「刷った」「渡した」の操作の記録も増えない。
    /// 操作は関数で受け取る（始まった要求を渡すと、前の数と競合するため）。
    /// </summary>
    protected async Task<JsonNode> StoppedAsync(World w, string code, Func<Task<HttpResponseMessage>> action, HttpStatusCode? status = null)
    {
        string[] tables = [.. DocumentTables, .. OutputTables];
        var (rows, audits) = (await DocumentsFingerprintAsync(w.Tenant, tables), await OutputAuditsAsync(w));
        var expected = status ?? (code == Unreadable ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Conflict);
        var (raw, json) = await FailAsync(await action(), expected, code);
        foreach (var word in HiddenInRefusals) Assert.False(Regex.Unescape(raw).Contains(word, StringComparison.Ordinal), $"{code} の応答に {word} がある：{raw}");
        Assert.True(rows == await DocumentsFingerprintAsync(w.Tenant, tables), $"{code} で止めたのに、行が変わった");
        Assert.Equal(audits, await OutputAuditsAsync(w));
        return json;
    }

    /// <summary>患者の一覧の、その版の行。</summary>
    protected static async Task<JsonObject> RowAsync(Browser browser, Doc doc, string versionId) => VersionIn(DocRowIn(await PatientDocsAsync(browser, doc.PatientId), doc.Id), versionId);

    protected static async Task<string?> BlockAsync(World w, Doc doc, string versionId, Browser? browser = null) => BlockOf(await RowAsync(browser ?? w.Clerk, doc, versionId));

    /// <summary>その版は渡せない：一覧の符号、渡すための印刷、交付が同じ符号で止まり、医師でない職員が文書を開いても紙の中身がない。</summary>
    protected async Task CannotHandOutAsync(World w, Doc doc, string versionId, string code)
    {
        Assert.Equal(code, await BlockAsync(w, doc, versionId));
        foreach (var browser in new[] { w.Clerk, w.Doctor })
        {
            await StoppedAsync(w, code, () => PrintRawAsync(browser, doc, versionId));
            await StoppedAsync(w, code, () => HandOverRawAsync(w, browser, doc, versionId, notPrinted: true));
        }

        AssertNoPaper(await GetDocAsync(w.Clerk, doc));
    }

    protected static void AssertNoPaper(JsonNode json) => Assert.DoesNotContain(Objects(json), o => o["pages"] is JsonArray);

    // ---------- 患者・結び付け ----------

    /// <summary>医事職員が患者の基本情報を直し、直した後の版の ID を返す。</summary>
    protected async Task<string> ChangePatientAsync(World w, string? name = null, string? birthDate = null, string? address = null, string? patientId = null)
    {
        var patient = patientId ?? w.P1;
        AssertSuccess(await CorrectAsync(w.Clerk, patient, await OpenAsync(w.Clerk, patient), name: name, birthDate: birthDate, address: address, reason: "架空の理由：登録の直し"));
        return await CurrentVersionIdAsync(w.Q.S.Tenant, patient);
    }

    protected async Task<int> DemographicsNumberAsync(string versionId) =>
        (int)await CountAsync("SELECT version FROM patients.demographics_version WHERE id = @i", ("i", Guid.Parse(versionId)));

    /// <summary>確かめた印の版が、氏名は確定の時点と違い、生年月日は同じか（11節の X8）。</summary>
    protected async Task<bool> RegistrationHoldsAsync(string versionId, int? acknowledged) =>
        acknowledged is { } number && await CountAsync("""
            SELECT count(*) FROM documents.document_version v
            JOIN patients.demographics_version f ON f.tenant_id = v.tenant_id AND f.patient_id = v.patient_id AND f.version = v.patient_demographics_version
            JOIN patients.demographics_version a ON a.tenant_id = v.tenant_id AND a.patient_id = v.patient_id AND a.version = @n
            WHERE v.id = @v AND a.name <> f.name AND a.birth_date = f.birth_date
            """, ("v", Guid.Parse(versionId)), ("n", number)) == 1;

    /// <summary>結び付けを取り消して、医師A が知らせを既読にし、同じ患者へ結び付け直す（確認はしない）。linkNo は取り消す結び付けの番号。</summary>
    protected async Task RelinkUnreviewedAsync(World w, string report, int linkNo = 1, bool acknowledge = true)
    {
        await UnlinkOkAsync(w.Q, report, w.P1);
        if (acknowledge) AssertSuccess(await UnlinkAckAsync(w.Doctor, report, linkNo, w.P1));
        await LinkAgainAsync(w, report, linkNo + 1);
    }

    /// <summary>
    /// 画面と同じ手順で結び付け直す。同じ採取日の別の報告に取消がある患者では、その取消を読んだ印を付けて送る（付けなければ 409。#1133。守りそのものは Issue1133 の試験が確かめる）。
    /// </summary>
    protected static async Task LinkAgainAsync(World w, string report, int linkNo, string? patientId = null) =>
        AssertSuccess(await LinkSeeingUnlinksAsync(w.Clerk, report, patientId ?? w.P1, await DemographicsVersionOfAsync(w.Clerk, patientId ?? w.P1), linkNo,
            reviewer: w.Q.C.S.PhysicianStaff.StaffId, reason: "結び直し（試験の理由）"));

    /// <summary>取消の知らせ（その報告・その結び付け）の documentVersions[]。browser はその結び付けを確認した医師。</summary>
    protected static async Task<JsonObject[]> UnlinkedDocumentsAsync(Browser browser, string report)
    {
        var notice = Items(await PendingOkAsync(browser), "unlinkNotices").Single(n => (string)n["reportId"]! == report);
        return [.. (notice["documentVersions"] as JsonArray ?? throw new Xunit.Sdk.XunitException("取消の知らせに documentVersions がない")).Select(x => x!.AsObject())];
    }

    // ---------- 文書 ----------

    /// <summary>検査結果（HbA1c）だけを差し込んで確定した療養計画書。</summary>
    protected async Task<(Doc Doc, string Version)> LabPlanAsync(World w, params (string Field, Src Source)[] sources)
    {
        var doc = await PlanAsync(w);
        foreach (var (field, source) in sources) doc.Source(field, source);
        doc = await SaveDocAsync(w.Doctor, doc);
        return (doc, await FinalizeDocAsync(w.Doctor, doc));
    }

    /// <summary>訂正を1回通す。edit で下書きを変え、理由を付けて確定する。</summary>
    protected async Task<string> NextVersionAsync(World w, Doc doc, string baseVersion, Func<Doc, Doc>? edit = null, Browser? doctor = null)
    {
        var browser = doctor ?? w.Doctor;
        var draft = await CorrectAsync(browser, doc, baseVersion);
        draft.CorrectionReason = "架空の理由：直し";
        return await FinalizeDocAsync(browser, await SaveDocAsync(browser, edit is null ? draft : edit(draft)));
    }

    /// <summary>版の差し込みの行の ID（写しの確かめで送るもの）。</summary>
    protected async Task<string> SourceRowAsync(string versionId, string sourceId) =>
        (string?)await ScalarAdminAsync("SELECT id::text FROM documents.version_source WHERE version_id = @v AND source_id = @s", ("v", Guid.Parse(versionId)), ("s", Guid.Parse(sourceId)))
        ?? throw new InvalidOperationException("その差し込みの行がない");
}
