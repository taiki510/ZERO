using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 前に結び付けを取り消した検体が、別の受付番号で送り直されたとき（#1133、リスクA、HZ-528）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/lab-results-import.md 6.2 の12・6.2.1・6.3 の6・7.4・7.5・10.1 の LR-19〜LR-25。Orders の型は参照せず、HTTP の形と DB の表だけを使う。
///
/// 用語：A は前に結び付けを取り消した報告、X は後から別の受付番号で届いた報告。
/// 日付：受付の診療日を5日前（<see cref="SrCtx.D"/>）にずらしてから指示を作る。採取日が診療日より後の X（指示だけが同じ場合）を、今日より先の日付にせずに作るため。
///
/// 設計メモが決めていなくて推測した点：
/// S1 7.5 の本文の sameSpecimenUnlinkIds の書式の誤りの 400 は、符号を照らさない（状態だけ）。
/// S2 7.3 の行の理由は項目 reason（今の応答の形のまま。符号 previously-unlinked がそのまま出る）。
/// S3 7.4 の unlinkedBy は { staffId, displayName }。日時は DB の lab_result_unlink.unlinked_at と同じ時刻（文字の形は問わない）。
/// </summary>
public abstract class Issue1133SpecimenResendTestBase : Issue533LabResultTestBase
{
    protected const string UnlinkReason = "架空：検体の取り違えと検査会社から連絡";
    protected const string PreviouslyUnlinked = "previously-unlinked";
    protected const string UnlinksChanged = "same-specimen-unlinks-changed";
    protected const string WrongBirth = "1979-01-01"; // 患者と違う生年月日（demographics-mismatch にする）

    /// <summary>C は P1（O1）・P1'（O2）。O1b は P1 の別の指示。D は指示の診療日（5日前）。Nurse は医事職員と別の、取り消しをする職員。</summary>
    protected sealed record SrCtx(LrCtx C, string O1b, string D, Browser Nurse, TestStaff NurseStaff)
    {
        public Setup S => C.S;
        public string P1 => C.P1;
        public string P2 => C.P2;
        public string Day(int plus) => Iso(D, plus);
    }

    private int _batch;

    protected byte[] Batch(params string[] rows) => File(rows, batch: $"B-{1_133_000 + Interlocked.Increment(ref _batch)}");

    protected async Task<SrCtx> SrSetupAsync(string tenantCode = "kakuu-01", string tenantName = "架空第一クリニック")
    {
        var s = await SetUpReceptionAsync(tenantCode, tenantName);
        var m = await SeedLabMasterAsync(s.Tenant);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        await ShiftServiceDateAsync(e1, -5);
        await ShiftServiceDateAsync(e2, -5);
        var source = await SeedSourceAsync(s.Tenant, SourceCode);
        var (o1, v1) = await FinalizedLabAsync(s, m, p1.Id, e1);
        var (o2, v2) = await FinalizedLabAsync(s, m, p2.Id, e2);
        var (o1b, _) = await FinalizedLabAsync(s, m, p1.Id, e1);
        var c = new LrCtx(s, m, p1.Id, p1.Number, e1, p2.Id, p2.Number, e2, source, await TodayAsync(), o1, v1, o2, v2);
        var (nurse, nurseStaff) = await StaffOfAsync(s.Tenant, Role.Nurse, 61);
        return new SrCtx(c, o1b, await ServiceDateOfAsync(s.Clerk, e1), nurse, nurseStaff);
    }

    // ---------- 報告を作る ----------

    /// <summary>P1 の番号と O1 を書いた行（既定は診療日に採った HbA1c）。</summary>
    protected static string P1Row(SrCtx x, string accession, string? orderRef = null, string? collected = null, string? number = null, string? birth = null,
        string item = "HBA1C", string itemName = "HbA1c", string value = "7.40", string unit = "%") =>
        R(accession, orderRef ?? x.C.O1, number ?? x.C.N1, x.C.Today, item: item, itemName: itemName, value: value, unit: unit, collected: collected ?? x.D, birth: birth);

    protected static string P2Row(SrCtx x, string accession, string? orderRef = null, string? collected = null) =>
        R(accession, orderRef ?? x.C.O2, x.C.N2, x.C.Today, person: 2, collected: collected ?? x.D);

    /// <summary>1件の報告を取り込み、自動で結び付いたか（初めの状態）を確かめて報告 ID を返す。</summary>
    protected async Task<string> ImportOneAsync(SrCtx x, string accession, string row, bool linked)
    {
        var body = await ImportOkAsync(x.S.Clerk, Batch(row));
        Assert.Equal((linked ? 1 : 0, linked ? 0 : 1), ((int)body["linkedCount"]!, (int)body["unmatchedCount"]!));
        return await ReportIdAsync(x.C, accession);
    }

    /// <summary>A：P1 に自動で結び付け、看護師が取り消した報告（番号1）。</summary>
    protected async Task<string> UnlinkedAsync(SrCtx x, string accession = "SP-ORIG", string? collected = null, string? orderRef = null)
    {
        var a = await ImportOneAsync(x, accession, P1Row(x, accession, orderRef: orderRef, collected: collected), linked: true);
        AssertSuccess(await UnlinkAsync(x.Nurse, a, 1, x.P1, UnlinkReason));
        return a;
    }

    // ---------- 並べ（7.4）と手の結び付け（7.5） ----------

    protected static async Task<HttpResponseMessage> PreviewRawAsync(Browser browser, string reportId, string patientId)
    {
        var response = await browser.GetAsync($"{Reports}/{reportId}/link-preview?patientId={patientId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }

    protected static async Task<JsonNode[]> SameSpecimenAsync(Browser browser, string reportId, string patientId)
    {
        var json = (await JsonOf(await PreviewRawAsync(browser, reportId, patientId)))!;
        Assert.Equal(patientId, (string)json["patientId"]!);
        Assert.True(json["sameSpecimenUnlinks"] is JsonArray, "7.4 の応答に sameSpecimenUnlinks の並びがない");
        return json["sameSpecimenUnlinks"]!.AsArray().Select(n => n!).ToArray();
    }

    protected static async Task<string[]> SameSpecimenIdsAsync(Browser browser, string reportId, string patientId) =>
        (await SameSpecimenAsync(browser, reportId, patientId)).Select(n => (string)n["linkId"]!).ToArray();

    /// <summary>手の結び付けの本文。指示を選ばず、確認する医師を選ぶ形が既定。sameSpecimenUnlinkIds は <paramref name="unlinkIds"/> が null なら項目ごと省く。</summary>
    protected static async Task<JsonObject> LinkBodyAsync(SrCtx x, string patientId, string? reason, string[]? unlinkIds, int linkNo = 1, string? labOrderId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["expectedDemographicsVersionId"] = await DemographicsVersionOfAsync(x.S.Clerk, patientId),
            ["expectedLinkNo"] = linkNo,
            ["labOrderId"] = labOrderId,
            ["reason"] = reason,
        };
        if (labOrderId is null) body["reviewerStaffId"] = x.S.PhysicianStaff.StaffId.ToString();
        if (unlinkIds is not null) body["sameSpecimenUnlinkIds"] = new JsonArray(unlinkIds.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());
        return body;
    }

    protected static Task<HttpResponseMessage> PostLinkAsync(Browser browser, string reportId, JsonObject body) =>
        browser.PostAsync($"{Reports}/{reportId}/links", body.DeepClone());

    protected static async Task<HttpResponseMessage> LinkSentAsync(SrCtx x, string reportId, string patientId, string? reason, string[]? unlinkIds, int linkNo = 1, string? labOrderId = null) =>
        await PostLinkAsync(x.S.Clerk, reportId, await LinkBodyAsync(x, patientId, reason, unlinkIds, linkNo, labOrderId));

    /// <summary>並べを読み、出た取消をそのまま知らせたものとして結び付ける（正しい画面の動き）。</summary>
    protected static async Task LinkSeenAsync(SrCtx x, string reportId, string patientId, string? reason, int linkNo = 1, string? labOrderId = null)
    {
        var ids = await SameSpecimenIdsAsync(x.S.Clerk, reportId, patientId);
        AssertSuccess(await LinkSentAsync(x, reportId, patientId, reason, ids, linkNo, labOrderId));
    }

    // ---------- DB から読む ----------

    protected async Task<string> LinkIdAsync(string reportId, int linkNo) =>
        (await ScalarAdminAsync("SELECT id::text FROM orders.lab_result_link WHERE report_id = @r AND link_no = @n", ("r", Guid.Parse(reportId)), ("n", linkNo)))?.ToString()
        ?? throw new InvalidOperationException($"結び付けの番号 {linkNo} がない");

    protected Task<long> LinkCountAsync(string reportId) => CountAsync("SELECT count(*) FROM orders.lab_result_link WHERE report_id = @r", ("r", Guid.Parse(reportId)));

    /// <summary>
    /// 何も書かれていないことを比べる数：結び付け・取消などの行（Rows）、結び付けた監査（Audits。拒否を除く）、結び付けを拒んだ監査（Denied）。
    /// 拒否の監査が増えてよいのは、照合の 409（lab-result-context-mismatch）だけ（設計メモ 6.3 の5・8節）。ほかの 409・400 では、どれも増えない。
    /// </summary>
    protected async Task<(Rows Rows, long Audits, long Denied)> WrittenAsync(SrCtx x)
    {
        var denied = await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'lab_report.linked' AND outcome = 'denied'",
            ("t", x.S.Tenant.Id));
        return (await RowsAsync(x.S.Tenant), await AuditCountAsync(x.S.Tenant, "lab_report.linked") - denied, denied);
    }

    /// <summary>409 same-specimen-unlinks-changed で、応答に取消の中身・受付番号・ID がなく、何も書かれていない。</summary>
    protected async Task AssertUnlinksChangedAsync(SrCtx x, HttpResponseMessage response, (Rows, long, long) before, params string[] secrets)
    {
        await AssertProblemAsync(response, HttpStatusCode.Conflict, UnlinksChanged);
        var body = await response.Content.ReadAsStringAsync(Ct);
        foreach (var secret in secrets.Append(UnlinkReason).Append("検体の取り違え")) Assert.DoesNotContain(secret, body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await WrittenAsync(x));
    }

    protected static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
