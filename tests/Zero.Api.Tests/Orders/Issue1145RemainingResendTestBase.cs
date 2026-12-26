using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 結び付けを取り消しても、同じ検体かもしれない別の報告が前の患者に残ること（#1145、リスクA、HZ-528）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/lab-results-import.md 6.4.1・7.7 の「結び付けの形」・10.1 の LR-26〜LR-35。Orders の型は参照せず、HTTP の形と DB の表だけを使う。
///
/// 用語（設計メモと同じ）：A は取り消す（取り消した）報告、X は患者に結び付いて生きている別の報告。
/// 日付：受付の診療日を5日前（<see cref="RlCtx.D"/>）にずらしてから指示を作る。「指示だけが同じ」報告の採取日を、診療日より後・今日以前にするため（#1133 と同じ）。
/// 人：取り込むのは医事職員1（S.Clerk）、取り消すのは医事職員2。医事職員2は、X の取り込み・結び付け・確認に関わらない（LR-29 で応答に出ないことを見るため）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモかこのファイルのどちらかを直す）：
/// T1 sameSpecimenLinks・previousUnlinks・sameSpecimenUnlinked は、7.7 の links[] の1つごとの中に入る。前の2つは生きている結び付け・取り消した結び付けで、
///    設計メモが「並びを求める」とした所には必ず配列（空なら空の配列）で出る。取り消した結び付けの previousUnlinks・sameSpecimenUnlinked は、あるかないかを決めない。
/// T2 時系列は GET /api/record-history/{patientId}。報告の行は reportId を持つ物として、本文の中から探す。
/// T3 unlinkNotices[] の行は、今までどおり reportId・linkNo と患者を見分ける組を持つ。basis が remaining-report の行の reviewedAt の中身は決めない。
/// T4 A の知らせの remaining[] は、X が1件も残っていなければ空の配列。
/// </summary>
public abstract class Issue1145RemainingResendTestBase : Issue536LabFollowUpTestBase
{
    protected const string UnlinkReason = "架空：検体の取り違えと検査会社から連絡";
    protected const string PreviouslyUnlinked = "previously-unlinked";
    protected const string ByThisReport = "this-report";
    protected const string ByRemaining = "remaining-report";
    protected const string AccA = "SPC-4101";
    protected const string AccX = "SPC-7302";

    /// <summary>設計メモ 6.4.1 の API の1の項目。</summary>
    protected static readonly string[] SameSpecimenLinkFields =
        ["reportId", "linkNo", "sourceName", "accessionNo", "collectedOn", "sameCollectedOn", "sameOrder", "method", "linkedAt", "linkedBy", "byMe", "reviewState"];

    /// <summary>同 2（7.4 の sameSpecimenUnlinks[] と同じ項目に sameReport を足したもの）。</summary>
    protected static readonly string[] PreviousUnlinkFields =
        ["linkId", "sourceName", "accessionNo", "collectedOn", "sameCollectedOn", "sameOrder", "unlinkedAt", "unlinkedBy", "byMe", "reason", "nowLinkedToThisPatient", "sameReport"];

    /// <summary>同 4（1 から linkedBy・byMe を除き、reviewedByMe を足したもの）に、#1169 の concernsMe・toldPatient（lab-result-followups.md 6.6b の8）と、#550 の documentVersions・recordVersions（documents.md 7.4.4）を足したもの。</summary>
    protected static readonly string[] RemainingFields =
        ["reportId", "linkNo", "sourceName", "accessionNo", "collectedOn", "sameCollectedOn", "sameOrder", "method", "linkedAt", "reviewState", "reviewedByMe", "concernsMe", "toldPatient", "documentVersions", "recordVersions"];

    /// <summary>
    /// P1（指示 O1・O1b）と P1'（同じカナ。指示 O2）。医師A は指示の書き手、医師B・C・D はそうでない医師。Clerk2 は取り消しをする医事職員。D は指示の診療日（5日前）。
    /// </summary>
    protected sealed record RlCtx(LfCtx F, string O1b, string D, Browser Clerk2, TestStaff Clerk2Staff)
    {
        public LrCtx C => F.C;
        public Setup S => F.S;
        public string P1 => F.C.P1;
        public string P2 => F.C.P2;
        public string Day(int plus) => Iso(D, plus);
    }

    protected async Task<RlCtx> RlSetupAsync(string tenantCode = "kakuu-01", string tenantName = "架空第一クリニック")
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

        var (doctorB, doctorBStaff) = await StaffOfAsync(s.Tenant, Role.Physician, 41);
        var (nurse, _) = await StaffOfAsync(s.Tenant, Role.Nurse, 42);
        var (dietitian, _) = await StaffOfAsync(s.Tenant, Role.Dietitian, 43);
        var (admin, adminStaff) = await StaffOfAsync(s.Tenant, Role.Admin, 44);
        var (doctorC, doctorCStaff) = await StaffOfAsync(s.Tenant, Role.Physician, 45);
        var (doctorD, _) = await StaffOfAsync(s.Tenant, Role.Physician, 46);
        var (clerk2, clerk2Staff) = await StaffOfAsync(s.Tenant, Role.Clerk, 47);
        var phone = await SeedKindAsync(s.Tenant, "phone", "電話で連絡", "contact", "nurse", 1);
        var v = new LvCtx(c, doctorB, doctorBStaff, nurse, dietitian, admin, adminStaff);
        var f = new LfCtx(v, doctorC, doctorCStaff, doctorD, Guid.Empty, phone, Guid.Empty, Guid.Empty);
        return new RlCtx(f, o1b, await ServiceDateOfAsync(s.Clerk, e1), clerk2, clerk2Staff);
    }

    // ---------- 報告を作る ----------

    /// <summary>P1 の番号と O1 を書いた行（既定は診療日に採った HbA1c）。</summary>
    protected static string Row1(RlCtx x, string accession, string? orderRef = null, int day = 0, string? birth = null, string value = "7.40", string flag = "",
        string item = "HBA1C", string itemName = "HbA1c", string kind = "N", string? reported = null, string name = "架空　太郎") =>
        kind == "N"
            ? R(accession, orderRef ?? x.C.O1, x.C.N1, x.C.Today, item: item, itemName: itemName, value: value, flag: flag, collected: x.Day(day), reported: reported, birth: birth, name: name)
            : R(accession, orderRef ?? x.C.O1, x.C.N1, x.C.Today, item: item, itemName: itemName, kind: kind, value: value, unit: "", low: "", high: "", flag: flag, collected: x.Day(day), reported: reported, birth: birth, name: name);

    protected static string Row2(RlCtx x, string accession, int day = 0) => R(accession, x.C.O2, x.C.N2, x.C.Today, person: 2, collected: x.Day(day));

    /// <summary>1件の報告を取り込み、自動で結び付いたか（初めの状態）を確かめて報告 ID を返す。</summary>
    protected async Task<string> ImportOneAsync(RlCtx x, string accession, string row, bool linked = true)
    {
        var body = await ImportOkAsync(x.S.Clerk, Batch(row));
        Assert.Equal((linked ? 1 : 0, linked ? 0 : 1), ((int)body["linkedCount"]!, (int)body["unmatchedCount"]!));
        return await ReportIdAsync(x.C, accession);
    }

    /// <summary>共通の準備：A と、受付番号のほかは同じ送り直し X が、どちらも P1 に自動で結び付いている。</summary>
    protected async Task<(string A, string X)> PairAsync(RlCtx x)
    {
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        return (a, await ImportOneAsync(x, AccX, Row1(x, AccX)));
    }

    /// <summary>医事職員2が、生きている結び付けを取り消す。</summary>
    protected async Task UndoAsync(RlCtx x, string reportId, string patientId, string reason = UnlinkReason) =>
        AssertSuccess(await UnlinkAsync(x.Clerk2, reportId, await LiveLinkNoAsync(reportId), patientId, reason));

    /// <summary>医事職員1が、並べに出た取消を読んだうえで、理由つきで手で結び付ける（指示を選ばなければ、確認する医師は医師A）。</summary>
    protected async Task LinkByHandAsync(RlCtx x, string reportId, string patientId, string? labOrderId = null, string reason = "検査会社に確かめた（試験）")
    {
        var next = (int)await CountAsync("SELECT count(*) FROM orders.lab_result_link WHERE report_id = @r", ("r", Guid.Parse(reportId))) + 1;
        AssertSuccess(await LinkSeeingUnlinksAsync(x.S.Clerk, reportId, patientId, await DemographicsVersionOfAsync(x.S.Clerk, patientId), next, labOrderId,
            labOrderId is null ? x.F.V.DoctorAId : null, reason));
    }

    // ---------- 7.7 ----------

    protected static JsonNode LinkOf(JsonNode detail, int linkNo) => Items(detail, "links").Single(l => (int)l["linkNo"]! == linkNo);

    protected static JsonNode LiveLinkOf(JsonNode detail) => Items(detail, "links").Single(l => l["unlink"] is null);

    /// <summary>並びを読む。項目がないのを「空」と読まない。</summary>
    protected static JsonNode[] ArrayOf(JsonNode node, string name)
    {
        Assert.True(node[name] is JsonArray, $"応答に {name} の並びがない");
        return node[name]!.AsArray().Select(n => n!).ToArray();
    }

    protected static bool FlagOf(JsonNode node, string name = "sameSpecimenUnlinked")
    {
        Assert.True(node[name]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False, $"応答に真偽の {name} がない");
        return (bool)node[name]!;
    }

    /// <summary>取り消した（取り消す）結び付けの、同じ患者に残る報告の ID。</summary>
    protected static async Task<string[]> RemainingIdsAsync(Browser browser, string reportId, int linkNo) =>
        IdsOf(ArrayOf(LinkOf(await DetailOkAsync(browser, reportId), linkNo), "sameSpecimenLinks"));

    protected static string[] IdsOf(IEnumerable<JsonNode> rows) => rows.Select(r => (string)r["reportId"]!).ToArray();

    /// <summary>生きている結び付けの、前の取消の並び。</summary>
    protected static async Task<JsonNode[]> PreviousAsync(Browser browser, string reportId) =>
        ArrayOf(LiveLinkOf(await DetailOkAsync(browser, reportId)), "previousUnlinks");

    protected static void AssertFields(string[] expected, JsonNode row, string where) =>
        Assert.True(expected.Order(StringComparer.Ordinal).SequenceEqual(row.AsObject().Select(kv => kv.Key).Order(StringComparer.Ordinal)),
            $"{where} の項目が設計メモと違う：{string.Join("・", row.AsObject().Select(kv => kv.Key))}");

    protected async Task<string> LinkIdAsync(string reportId, int linkNo) =>
        (await ScalarAdminAsync("SELECT id::text FROM orders.lab_result_link WHERE report_id = @r AND link_no = @n", ("r", Guid.Parse(reportId)), ("n", linkNo)))?.ToString()
        ?? throw new InvalidOperationException($"結び付けの番号 {linkNo} がない");

    /// <summary>本文の中の、reportId がその報告である物（いちばん外側）をすべて拾う（T2）。</summary>
    private static JsonObject[] RowsOfReport(JsonNode? node, string reportId) => node switch
    {
        JsonObject o when (o["reportId"] as JsonValue)?.ToString() == reportId => [o],
        JsonObject o => o.SelectMany(kv => RowsOfReport(kv.Value, reportId)).ToArray(),
        JsonArray a => a.SelectMany(n => RowsOfReport(n, reportId)).ToArray(),
        _ => [],
    };

    /// <summary>
    /// 値・行を読む場所のすべて（6.4.1 の表の4）で、その報告の印が expected であること：7.7 の生きている結び付け、7.1 の報告と各点、7.3 の行（scope=all。未確認のときだけ出る）、時系列の行。
    /// </summary>
    protected static async Task AssertMarkEverywhereAsync(Browser reader, string reportId, string patientId, bool expected, bool pendingList = true)
    {
        Assert.True(FlagOf(LiveLinkOf(await DetailOkAsync(reader, reportId))) == expected, $"7.7 の結び付けの印が {expected} でない");
        var table = await LabResultsOkAsync(reader, patientId);
        var report = ReportOf(table, reportId);
        Assert.True(report is not null, "7.1 に報告がない");
        Assert.True(FlagOf(report!) == expected, $"7.1 の報告の印が {expected} でない");
        var points = PointsOf(table).Where(p => (string)p["reportId"]! == reportId).ToArray();
        Assert.NotEmpty(points);
        Assert.All(points, p => Assert.True(FlagOf(p) == expected, $"7.1 の点の印が {expected} でない"));
        var history = await HistoryRawAsync(reader, patientId);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        var rows = RowsOfReport(await JsonOf(history), reportId);
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.True(FlagOf(r) == expected, $"時系列の行の印が {expected} でない"));
        if (!pendingList) return;
        var pending = Items(await PendingOkAsync(reader, "all")).Where(i => (string)i["reportId"]! == reportId).ToArray();
        Assert.Single(pending);
        Assert.True(FlagOf(pending[0]) == expected, $"7.3 の行の印が {expected} でない");
    }

    // ---------- 取消の知らせ（7.3・7.4・7.6） ----------

    /// <summary>自分の取消の知らせ。件数（7.4）が一覧と同じであることも、読むたびに照らす。</summary>
    protected static async Task<JsonNode[]> NoticesAsync(Browser doctor)
    {
        var notices = Items(await PendingOkAsync(doctor), "unlinkNotices");
        Assert.Equal(notices.Length, (int)(await PendingCountOkAsync(doctor))["unlinkNotices"]!);
        return notices;
    }

    protected static async Task<JsonNode> NoticeAsync(Browser doctor, string reportId) =>
        Assert.Single(await NoticesAsync(doctor), n => (string)n["reportId"]! == reportId);

    protected static async Task AssertNoNoticeAsync(Browser doctor, string reportId) =>
        Assert.DoesNotContain(await NoticesAsync(doctor), n => (string)n["reportId"]! == reportId);

    /// <summary>知らせの中身（根拠・残っている報告・今その患者に結び付いているか）と、患者が前の患者 P1 であること。</summary>
    protected static async Task AssertNoticeAsync(RlCtx x, Browser doctor, string reportId, string basis, bool nowLinked, params string[] remaining)
    {
        var notice = await NoticeAsync(doctor, reportId);
        Assert.Equal((x.P1, x.C.N1), ((string)notice["patientId"]!, (string)notice["patientNumber"]!));
        Assert.Equal(basis, (string)notice["basis"]!);
        Assert.Equal(nowLinked, FlagOf(notice, "nowLinkedToThisPatient"));
        Assert.Equal(remaining, IdsOf(ArrayOf(notice, "remaining")));
    }

    protected Task<long> AckRowsAsync(RlCtx x) => CountAsync("SELECT count(*) FROM orders.lab_result_unlink_ack WHERE tenant_id = @t", ("t", x.S.Tenant.Id));

    protected static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
