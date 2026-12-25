using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Fhir;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 「次回の目安」による抽出（#561 M5-07、リスクA）の受入試験のうち、架空の連携元で規則を確かめるものの共通部分。
/// 実装より先に、実装者とは独立に qa が書いた（設計メモ docs/specs/next-visit-follow-up.md v0.3 の 5〜8節・9.1、ADR-0064）。
/// 実装の PR で Status=Pending を外す。まだない型は参照せず、HTTP（/api/care）と DB の表（care.*。設計メモ 6.1 の列名）だけを使う。
/// 実際の FHIR の口を通す試験（NB-1・3・4・5・6・7・12・13）は FhirApi/Issue561*.cs に置く。
///
/// 日付は設計メモ 5.7 の表のまま（基準の日 11/03、目安の日 12/01、N=14、作業は 12/16）。試験の時計は 2026-12-02 から始まるので、進めるか戻して合わせる。
///
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す）：
/// N1 目安の ServiceRequest の投入は、今の口（POST /api/dev/care-source/bundles）のまま。category・intent で検査の指示と見分ける（4.2）。
/// N2 詳細・一覧の理由の行（triggers[]）の項目名は、今の C1〜C3 と同じ（condition・basis・referenceRef・referenceDate・thresholdDays・elapsedDays）。
/// N3 抽出の応答の N の写しは nextVisitOverdueDays（列 next_visit_overdue_days の camelCase。7.3 は名前を決めていない）。
/// N4 GET /conditions の C4 の行の kind は next_visit_unbooked（condition_kind と同じ。今の3つと同じ作り）。
/// N5 詳細の nextVisitGuide は、C4 を使っていないとき・読めないときも、項目そのものはあり readable=false（7.3「読めない理由（使っていない・…）」）。理由の符号の値は決まっていないので、互いに違うことだけを見る。
/// N6 「受診を確かめた」が使えないときに閉じると 422 outcome-not-allowed（今の符号）。
/// 架空のデータだけを使う。
/// </summary>
public abstract class Issue561Base : Issue562Base
{
    protected const string GuideDays = "care.extraction.next_visit_overdue_days";
    protected const string OverdueDays = "care.extraction.overdue_days";
    protected const string SinceLastVisitDays = "care.extraction.since_last_visit_days";
    protected const string RepickDays = "care.extraction.repick_after_close_days";
    protected const string GuideCondition = "next_visit_unbooked";
    protected const string GuideBasis = "next_visit_guide";
    protected const string GuideSystem = ZeroFhirCanonical.SidBase + "next-visit-guide";
    protected const int N = 14;

    protected static readonly DateOnly Base = new(2026, 11, 3);
    protected static readonly DateOnly Target = new(2026, 12, 1);
    protected static readonly DateOnly PickDay = new(2026, 12, 16);

    /// <summary>日を進めるたびに職員が入り直すので、ログインの回数の制限（実時間の1分ごと。この試験の対象でない）を設定の範囲の上まで緩める。</summary>
    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000");
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    protected static DateOnly Dec(int day) => new(2026, 12, day);

    protected static DateOnly Jan(int day) => new(2027, 1, day);

    // ---- 架空の連携元のリソース（4.2 の要素だけ） ----

    /// <summary>次回の目安。target が null なら目安の日を出さない（active 以外はいつも出さない）。</summary>
    protected static JsonObject GuideResource(string id, int patient, DateOnly day, DateOnly? target, string status = "active", string? encounterId = null)
    {
        var resource = new JsonObject
        {
            ["resourceType"] = "ServiceRequest",
            ["id"] = id,
            ["identifier"] = new JsonArray(new JsonObject { ["system"] = GuideSystem, ["value"] = id }),
            ["status"] = status,
            ["intent"] = "plan",
            ["category"] = new JsonArray(new JsonObject
            {
                ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/v2-0276", ["code"] = "FOLLOWUP" }),
            }),
            ["subject"] = new JsonObject { ["reference"] = $"Patient/{Pt(patient)}" },
            ["encounter"] = new JsonObject { ["reference"] = $"Encounter/{encounterId ?? $"enc-{patient}-base"}" },
        };
        if (status == "active" && target is { } date) resource["occurrenceDateTime"] = D(date);
        resource["authoredOn"] = D(day);
        return resource;
    }

    protected static JsonObject Appt(string id, int patient, DateOnly day, string status = "booked") => AppointmentResource(id, Pt(patient), status, day);

    protected static string ApptRef(string id) => $"APPT-{id}";

    // ---- 準備 ----

    protected Task UseC4Async(Ctx c, int? days = N) => SetDaysAsync(c, GuideDays, days);

    protected Task UseC1Async(Ctx c, int? days = N) => SetDaysAsync(c, OverdueDays, days);

    protected Task UseSinceLastVisitAsync(Ctx c, int? days) => SetDaysAsync(c, SinceLastVisitDays, days);

    /// <summary>保存された設定を、読めない値に書き換える（管理用の接続）。</summary>
    protected async Task BreakSettingAsync(Ctx c, string key) =>
        Assert.Equal(1L, await Count("WITH u AS (UPDATE care.setting SET value='{\"days\": 99999}'::jsonb WHERE tenant_id=@t AND key=@k RETURNING 1) SELECT count(*) FROM u", ("t", c.Tenant.Id), ("k", key)));

    /// <summary>試験の時計を、その日に合わせる（戻すこともできる。職員のログインは日ごとにやり直す）。</summary>
    protected void GoTo(DateOnly day)
    {
        AdvanceDays(day.DayNumber - Today().DayNumber);
        Assert.Equal(day, Today());
    }

    /// <summary>基準の日に受診し、その受診で目安が記録された患者（目安の参照は nv-{n}）。</summary>
    protected Task AddWithGuideAsync(Ctx c, int n, DateOnly? day = null, DateOnly? target = null) =>
        AddAsync(c, n, VisitResource($"enc-{n}-base", n, day ?? Base), GuideResource($"nv-{n}", n, day ?? Base, target ?? Target));

    protected sealed record Scene(Ctx C, Guid Task);

    /// <summary>C4 だけを使い、5.7 の表のとおり 12/16 に作業ができたところ（患者1）。before は、最初の抽出より前から連携元にある記録。</summary>
    protected async Task<Scene> PickedByGuideAsync(params JsonObject[] before)
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await UseC4Async(c);
        await AddWithGuideAsync(c, 1);
        foreach (var resource in before) await PutSourceAsync(c, resource);
        await RunAsync(c);
        var task = await OpenVisitTaskAsync(c, 1);
        Assert.Equal([new VisitReason(GuideCondition, GuideBasis, "nv-1", D(Target), N, 15)], await VisitReasonsAsync(task));
        return new Scene(c, task);
    }

    /// <summary>C1（14日）だけを使い、11/01 の予定に来院せず、11/15 に作業ができたところ（5.7 の18〜22・24 の始まり）。</summary>
    protected async Task<Scene> PickedByNoShowAsync()
    {
        var c = await SetUpCareAsync();
        GoTo(new DateOnly(2026, 11, 15));
        await UseC1Async(c);
        await AddAsync(c, 1, Appt("ap-0", 1, new DateOnly(2026, 11, 1), "noshow"));
        await RunAsync(c);
        var task = await OpenVisitTaskAsync(c, 1);
        Assert.Equal(["appointment_overdue"], (await VisitReasonsAsync(task)).Select(r => r.Condition));
        return new Scene(c, task);
    }

    // ---- 受診中断の作業の読み ----

    protected async Task<Guid> OpenVisitTaskAsync(Ctx c, int n)
    {
        var id = await OpenTaskOrNullAsync(c, n, VisitKind);
        Assert.True(id is not null, $"{No(n)} に開いた受診中断の作業がない");
        return id!.Value;
    }

    protected Task<long> VisitTaskCountAsync(Ctx c, int n) =>
        Count("SELECT count(*) FROM care.task WHERE tenant_id=@t AND patient_key_value=@v AND kind=@k", ("t", c.Tenant.Id), ("v", No(n)), ("k", VisitKind));

    protected sealed record VisitReason(string Condition, string Basis, string? Ref, string Date, int Threshold, int Elapsed);

    /// <summary>作業の理由の行（条件の名前の順）。目安の参照は、識別子の値か論理ID なので、末尾の nv-… だけに切る（試験の目安は2つを同じ値にしてある）。</summary>
    protected async Task<List<VisitReason>> VisitReasonsAsync(Guid task) =>
        (await QueryAsync("""
            SELECT jsonb_build_array(condition_kind, reference_basis, reference_ref, reference_date::text, threshold_days, elapsed_days)::text
            FROM care.task_trigger WHERE task_id=@i ORDER BY condition_kind
            """, ("i", task))).Select(r => JsonNode.Parse(r)!.AsArray()).Select(p =>
        {
            var reference = (string?)p[2];
            if (reference is not null && reference.LastIndexOf("nv-", StringComparison.Ordinal) is >= 0 and var at) reference = reference[at..];
            return new VisitReason((string)p[0]!, (string)p[1]!, reference, (string)p[3]!, (int)p[4]!, (int)p[5]!);
        }).ToList();

    /// <summary>いま有効な登録の「閉じた後も」の列（受診中断）が指す作業。</summary>
    protected async Task<Guid?> StillMatchingVisitAsync(Ctx c, int n) =>
        await Db("SELECT still_matching_closed_task_id FROM care.enrollment WHERE tenant_id=@t AND patient_key_value=@v AND status='active'",
            ("t", c.Tenant.Id), ("v", No(n))) as Guid?;

    protected sealed record VisitMarks(string? State, bool Found);

    protected async Task<VisitMarks> VisitMarksAsync(Guid task)
    {
        var row = JsonNode.Parse(await TaskRowAsync(task))!;
        return new VisitMarks((string?)row["last_match_state"], (bool)row["visit_or_booking_found"]!);
    }

    /// <summary>印・visit_or_booking_found と、「受診を確かめた」を使えるか（一覧と詳細の visitConfirmable が同じ答え）。</summary>
    protected async Task AssertMarksAsync(Ctx c, Guid task, string state, bool found, bool confirmable)
    {
        Assert.Equal(new VisitMarks(state, found), await VisitMarksAsync(task));
        Assert.Equal(confirmable, (bool)(await DetailAsync(c, task))["visitConfirmable"]!);
        Assert.Equal(confirmable, (bool)RowOf(await ListTasksAsync(c, c.NurseA), task)["visitConfirmable"]!);
    }

    /// <summary>「受診を確かめた」が 422 で拒まれ、作業の行が何も変わらない。</summary>
    protected async Task AssertCannotConfirmVisitAsync(Ctx c, Guid task, int n)
    {
        var before = await TaskRowAsync(task);
        await AssertOutcomeNotAllowedAsync(await CloseAsync(c, task, No(n), c.NurseA, "visit_confirmed"));
        Assert.Equal(before, await TaskRowAsync(task));
    }

    /// <summary>「受診を確かめた」を使えるなら使い、使えなければ 422 を確かめてから「その他」で閉じる。</summary>
    protected async Task CloseByConfirmableAsync(Ctx c, Guid task, int n, bool confirmable)
    {
        if (!confirmable) await AssertCannotConfirmVisitAsync(c, task, n);
        await CloseOkAsync(c, task, n, confirmable ? "visit_confirmed" : "other");
    }

    /// <summary>抽出しても作業を作らず、「閉じた後も」の欄は expected（null なら空）。</summary>
    protected async Task AssertNotPickedAsync(Ctx c, int n, Guid? expected)
    {
        await RunAsync(c);
        Assert.Null(await OpenTaskOrNullAsync(c, n, VisitKind));
        Assert.Equal(expected, await StillMatchingVisitAsync(c, n));
    }

    /// <summary>抽出すると新しい作業ができ、「閉じた後も」の欄は空になる。</summary>
    protected async Task<Guid> AssertPickedAsync(Ctx c, int n, params Guid[] before)
    {
        await RunAsync(c);
        var task = await OpenVisitTaskAsync(c, n);
        Assert.DoesNotContain(task, before);
        Assert.Null(await StillMatchingVisitAsync(c, n));
        return task;
    }
}
