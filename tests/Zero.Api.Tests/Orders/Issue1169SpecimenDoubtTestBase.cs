using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 同じ検体かもしれない別の報告が取り消されたことを、対応の担当に注意で出し、医師が確かめるまで対応済みにさせないこと（#1169、リスクA、HZ-572）の受入試験の共通部分。
/// 実装より先に qa が、実装者とは独立に書いた（実装前の受入テスト）。
/// 設計は docs/specs/lab-result-followups.md の 6.2 の7・6.4 の7a・6.6b・6.8・7.1・7.3・10.1 の LF-20〜LF-28。Orders の型は参照せず、HTTP の形と DB の表だけを使う。
///
/// 用語（設計メモと同じ）：X は対応の指示がある報告、A は取り消される別の報告。どちらも P1 に結び付く。疑いは X の指示の specimenDoubt（null／false＝医師がまだ確かめていない／true＝確かめたと記録した）。
/// 人：医師A は検査の指示の書き手（S.Physician）、医師B・C・D はそうでない医師。A の結び付けを取り消すのは医事職員2（Clerk2。ほかの操作には関わらない）。
/// 日付：D は検査の指示の診療日（5日前）。報告の採取日は D からの日数で書く。受診時の説明には、今日の受付を新しく作る（<see cref="VisitTodayAsync"/>）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモかこのファイルのどちらかを直す）：
/// D1 specimenDoubt の項目は、疑いがないときも null として必ず応答にある（9節の「項目がない応答を疑いなしと出さない」から）。
/// D2 include=closed の件数（specimenDoubtCount）が何を数えるかは決めない。照らすのは include=open だけ。
/// </summary>
public abstract class Issue1169SpecimenDoubtTestBase : Issue1145RemainingResendTestBase
{
    protected const string DoubtProblem = "lab-followup-specimen-doubt";

    /// <summary>#1145 の準備（種類は「電話で連絡」だけ）に、受診時に説明・受診の案内・医事職員の電話の種類を足したもの。</summary>
    protected async Task<RlCtx> SdSetupAsync(string tenantCode = "kakuu-01", string tenantName = "架空第一クリニック")
    {
        var x = await RlSetupAsync(tenantCode, tenantName);
        var explain = await SeedKindAsync(x.S.Tenant, "explain_at_visit", "受診時に説明", "explain_at_visit", "physician", 2);
        var guide = await SeedKindAsync(x.S.Tenant, "visit_guidance", "受診の案内", "contact", "nurse", 3);
        var clerk = await SeedKindAsync(x.S.Tenant, "clerk_phone", "受付から電話", "contact", "clerk", 4);
        return x with { F = x.F with { KindExplain = explain, KindGuide = guide, KindClerk = clerk } };
    }

    protected static Task<string> VisitTodayAsync(RlCtx x) => CreateOkAsync(x.S.Clerk, CreateBody(x.P1, x.S));

    /// <summary>A と X が P1 に結び付き、医師B が X だけを確認して、看護師の種類「電話で連絡」を指示した状態。</summary>
    protected async Task<(string A, string X, Guid Id)> InstructedPairAsync(RlCtx x, Guid? kind = null)
    {
        var (a, resent) = await PairAsync(x);
        return (a, resent, await ReviewAndInstructAsync(x, x.F.DoctorB, resent, kind));
    }

    protected async Task<Guid> ReviewAndInstructAsync(RlCtx x, Browser doctor, string reportId, Guid? kind = null)
    {
        await ReviewCurrentOkAsync(doctor, reportId, x.P1);
        return await InstructOkAsync(doctor, reportId, x.P1, kind ?? x.F.KindPhone);
    }

    /// <summary>A と同じ検体と見なされない報告（採取日も指示も違う）を取り込む。既定の A は O1・診療日の採取。</summary>
    protected Task<string> ImportUnrelatedAsync(RlCtx x, string accession = "SPU-9001", int day = 3) => ImportOneAsync(x, accession, Row1(x, accession, orderRef: x.O1b, day: day));

    protected static async Task AckAsync(RlCtx x, Browser doctor, string reportId, int linkNo = 1) => AssertSuccess(await UnlinkAckAsync(doctor, reportId, linkNo, x.P1));

    // ---------- 疑いの読み ----------

    /// <summary>specimenDoubt を読む。項目がないのを「疑いなし」と読まない。あるときの項目は confirmedByPhysician の真偽1つだけ（6.6b の2）。</summary>
    protected static bool? DoubtOf(JsonNode? followUp, string where)
    {
        Assert.True(followUp is JsonObject, $"{where} に指示がない");
        var o = followUp!.AsObject();
        Assert.True(o.ContainsKey("specimenDoubt"), $"{where} の指示に specimenDoubt の項目がない");
        if (o["specimenDoubt"] is not { } doubt) return null;
        var fields = Assert.IsType<JsonObject>(doubt);
        Assert.True(fields.Count == 1 && fields.ContainsKey("confirmedByPhysician"), $"{where} の specimenDoubt の項目が confirmedByPhysician だけでない：{string.Join("・", fields.Select(kv => kv.Key))}");
        Assert.True(fields["confirmedByPhysician"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False, $"{where} の confirmedByPhysician が真偽でない");
        return (bool)fields["confirmedByPhysician"]!;
    }

    protected static int DoubtCountOf(JsonNode list)
    {
        Assert.True(list["specimenDoubtCount"]?.GetValueKind() == JsonValueKind.Number, "一覧の応答に specimenDoubtCount がない");
        return (int)list["specimenDoubtCount"]!;
    }

    /// <summary>
    /// 疑いを出す4つの場所で同じ値になること：詳細（7.4）と患者ごとの読み（7.2）は看護師・医事職員・管理栄養士・医師、
    /// 一覧（7.3。scope=all。open・closed のどちらかに出る行の全部）は看護師・医事職員・医師、患者の結果の表（7.1 の followUps[]）は看護師・管理栄養士・医師。
    /// X の結び付けが取り消された指示（結果の表に報告が出ない）は inLabResults を偽にする。
    /// </summary>
    protected static async Task AssertDoubtEverywhereAsync(RlCtx x, string reportId, Guid id, bool? expected, bool inLabResults = true)
    {
        var readers = new (string Name, Browser Browser)[] { ("看護師", x.F.Nurse), ("医事職員", x.F.Clerk), ("管理栄養士", x.F.Dietitian), ("医師", x.F.DoctorA) };
        foreach (var (name, browser) in readers)
        {
            AssertDoubt(expected, DoubtOf(await FollowUpDetailOkAsync(browser, x.P1, id), $"詳細（{name}）"), $"詳細（{name}）");
            AssertDoubt(expected, DoubtOf(FollowUpIn(await PatientFollowUpsOkAsync(browser, x.P1), id), $"患者ごとの読み（{name}）"), $"患者ごとの読み（{name}）");
            if (inLabResults && name != "医事職員")
            {
                var report = ReportOf(await LabResultsOkAsync(browser, x.P1), reportId);
                AssertDoubt(expected, DoubtOf(FollowUpIn(report, id), $"結果の表（{name}）"), $"結果の表（{name}）");
            }

            if (name == "管理栄養士") continue; // 一覧の行き先を持たない職種（13節）。読めるかは決めない
            var rows = new[] { await ListOkAsync(browser, "all"), await ListOkAsync(browser, "all", "closed") }.Select(l => RowOf(l, id)).OfType<JsonNode>().ToArray();
            Assert.NotEmpty(rows); // 開いたものか閉じたもののどちらかには必ずある
            foreach (var row in rows) AssertDoubt(expected, DoubtOf(row, $"一覧（{name}）"), $"一覧（{name}）");
        }
    }

    private static void AssertDoubt(bool? expected, bool? actual, string where) =>
        Assert.True(expected == actual, $"{where} の疑い：期待 {Show(expected)}、応答 {Show(actual)}");

    protected static string Show(bool? doubt) => doubt switch { null => "null", false => "確かめ待ち", true => "確かめた" };

    // ---------- 一覧と件数 ----------

    protected static string[] FollowUpIdsOf(JsonNode list) => Items(list).Select(i => (string)i["followUpId"]!).ToArray();

    protected static string[] Ids(params Guid[] ids) => ids.Select(i => i.ToString()).ToArray();

    /// <summary>担当の一覧（既定の scope=role・include=open）の並びと、確かめ待ちの件数と、左の列の件数（7.3a の role・all）が一覧と同じこと。</summary>
    protected static async Task AssertOpenListAsync(Browser reader, int doubts, params Guid[] expected)
    {
        var list = await ListOkAsync(reader);
        Assert.Equal(Ids(expected), FollowUpIdsOf(list));
        Assert.Equal(expected.Length, (int)list["totalCount"]!);
        Assert.Equal(doubts, DoubtCountOf(list));
        var count = await CountOkAsync(reader);
        Assert.Equal(expected.Length, (int)count["role"]!);
        Assert.Equal((int)(await ListOkAsync(reader, "all"))["totalCount"]!, (int)count["all"]!);
    }

    // ---------- 完了の止め ----------

    /// <summary>
    /// 疑いで断られ、指示・記録・取り下げの行も、成功の監査も増えず、応答に A のこと・患者のことが出ないこと（受入条件3・4。7.5 の「書き込みの 409 は中身を返さない」）。
    /// </summary>
    protected async Task AssertStoppedByDoubtAsync(RlCtx x, string undoneReportId, Func<Task<HttpResponseMessage>> send)
    {
        var rows = await LfRowsAsync(x.S.Tenant);
        var audits = await FollowUpAuditsAsync(x);
        var response = await send();
        var raw = await RawAsync(response);
        await AssertProblemAsync(response, HttpStatusCode.Conflict, DoubtProblem);
        Assert.Equal(rows, await LfRowsAsync(x.S.Tenant));
        Assert.Equal(audits, await FollowUpAuditsAsync(x));
        foreach (var secret in new[] { undoneReportId, AccA, UnlinkReason, x.D, x.C.N1, "架空　太郎" }) Assert.DoesNotContain(secret, raw, StringComparison.Ordinal);
    }

    /// <summary>対応の書き込みの、成功の監査の行の数。</summary>
    protected Task<long> FollowUpAuditsAsync(RlCtx x) =>
        CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action LIKE 'lab\\_followup.%' AND outcome = 'succeeded'", ("t", x.S.Tenant.Id));

    protected static async Task AssertCreatedAsync(HttpResponseMessage response) =>
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"201 でない：{(int)response.StatusCode} {await RawAsync(response)}");
}
