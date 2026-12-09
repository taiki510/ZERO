using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Data;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 受付の状態の連動の口（visit-flow.md 4.2 の IEncounterProgress、6.1 の遷移の表）の受入試験（#244、リスクA、REQ-105 の2）。
/// 記録の確定（#245）・送信（#246）の API はまだ無いので、試験のホストに探り口（/api/test-reception/progress/…）を足し、
/// 実装の IEncounterProgress を同じ作業の単位（IUnitOfWork）の中で呼ぶ。監査の受入試験（AuditTestSupport の探り口）と同じ形。
/// Reception の型（IEncounterProgress・EncounterId・LockedEncounter）は Assembly.Load で名前から引く。
/// 設計メモが決めていなくて推測した点：EncounterId は Guid を1つ取る構築子を持つ。LockAsync が null を返したら 404。
/// 結果の型（EncounterTransitionResult）の形は決まっていないので、状態・遷移の行・監査の件数だけで確かめる。
/// 実装の PR（#244）で Status=Pending を外した。
/// </summary>
public sealed class Issue244ReceptionTransitionTests : ReceptionTestBase
{
    protected override void ConfigureHost(IWebHostBuilder builder) =>
        builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new ProgressProbeFilter()));

    private sealed class ProgressProbeFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapPost("/api/test-reception/progress/{op}/{encounterId}", ProbeAsync));
        };
    }

    private static Type ReceptionType(string name) => Assembly.Load("Zero.Modules.Reception").GetTypes().Single(t => t.Name == name);

    private static async Task<object?> CallAsync(object target, Type iface, string method, params object?[] args)
    {
        var task = (Task)iface.GetMethod(method)!.Invoke(target, args)!;
        await task;
        return task.GetType().GetProperty("Result")?.GetValue(task);
    }

    /// <summary>op：record-finalized（確定による遷移）、billing-submitted（送信による遷移）、stale-lock（前のトランザクションの手形で確定）。</summary>
    private static async Task<IResult> ProbeAsync(string op, string encounterId, Guid? source, HttpContext http, CancellationToken ct)
    {
        var progressType = ReceptionType("IEncounterProgress");
        var id = Activator.CreateInstance(ReceptionType("EncounterId"), Guid.Parse(encounterId));
        var progress = http.RequestServices.GetRequiredService(progressType);
        var unit = http.RequestServices.GetRequiredService<IUnitOfWork>();
        var sourceId = source ?? Guid.NewGuid();
        try
        {
            await unit.BeginAsync(ct);
            var locked = await CallAsync(progress, progressType, "LockAsync", id, ct);
            if (locked is null) return Results.NotFound();
            if (op == "stale-lock")
            {
                await unit.CommitAsync(ct);
                await unit.BeginAsync(ct); // 別のトランザクション
            }

            object? result;
            if (op == "billing-submitted")
            {
                // #434 で送信による遷移は主体を引数で受ける（billing-automation.md 8.2）。職員の要求の中なので、ログインした職員を主体にする。
                var staff = http.RequestServices.GetRequiredService<Zero.Kernel.Tenancy.ICurrentUser>().StaffId;
                var actor = ReceptionType("EncounterTransitionActor").GetMethod("Staff")!.Invoke(null, [staff!.Value]);
                result = await CallAsync(progress, progressType, "BillingSubmittedAsync", locked, sourceId, actor, ct);
            }
            else
            {
                result = await CallAsync(progress, progressType, "RecordFinalizedAsync", locked, sourceId, ct);
            }
            await unit.CommitAsync(ct);
            return Results.Ok(new { threw = false, result = result?.ToString() });
        }
        catch (Exception ex)
        {
            var inner = ex is TargetInvocationException { InnerException: { } i } ? i : ex;
            return Results.Json(new { threw = true, type = inner.GetType().Name }, statusCode: 200);
        }
    }

    private static async Task<(bool Threw, string Body)> ProgressAsync(Browser browser, string op, string encounterId, Guid? source = null)
    {
        var response = await browser.PostAsync($"/api/test-reception/progress/{op}/{encounterId}" + (source is null ? "" : $"?source={source}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        return ((bool)json["threw"]!, await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>
    /// 拒んだ理由を照らす（#257 のコードレビューの推奨1）。結果の値（例外でないとき）か、例外の型の名前。反射の呼び出しの失敗
    /// （ArgumentException・MissingMethodException など）や作業の単位の失敗で「拒んだ」ことにしない。
    /// </summary>
    private static async Task<string> OutcomeAsync(Browser browser, string op, string encounterId)
    {
        var (threw, body) = await ProgressAsync(browser, op, encounterId);
        var json = System.Text.Json.Nodes.JsonNode.Parse(body)!;
        return threw ? "threw:" + (string)json["type"]! : "result:" + (string?)json["result"];
    }

    private async Task<(Setup S, string Id, string PatientId)> NewEncounterAsync()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        return (s, await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s)), patient.Id);
    }

    private async Task<string> StatusOfAsync(string id) => (string)(await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @i", ("i", Guid.Parse(id))))!;

    private async Task<long> RowsOfAsync(string id) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i", ("i", Guid.Parse(id))), System.Globalization.CultureInfo.InvariantCulture);

    private async Task ToStateAsync(Setup s, string id, string patientId, string target)
    {
        // 受付済み → 診察中 → 診察終了 → 会計待ち を、定めた操作だけで進める
        if (target == "accepted") return;
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, id, patientId)).StatusCode);
        if (target == "in_examination") return;
        await ProgressAsync(s.Physician, "record-finalized", id);
        if (target == "examination_finished") return;
        await ProgressAsync(s.Clerk, "billing-submitted", id);
        Assert.Equal("awaiting_billing", await StatusOfAsync(id));
    }

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    [InlineData("accepted")]
    [InlineData("in_examination")]
    public async Task REQ105_2_record_finalized_moves_accepted_or_in_examination_to_examination_finished_with_cause_and_source_and_audit(string from)
    {
        var (s, id, patientId) = await NewEncounterAsync();
        await ToStateAsync(s, id, patientId, from);
        var rows = await RowsOfAsync(id);
        var source = Guid.NewGuid();
        var audits = await CountAuditAsync(s.Tenant, "reception.status_changed", patientId);

        var (threw, body) = await ProgressAsync(s.Physician, "record-finalized", id, source);

        Assert.False(threw, body);
        Assert.Equal("examination_finished", await StatusOfAsync(id));
        Assert.Equal(rows + 1, await RowsOfAsync(id));
        var e = Guid.Parse(id);
        Assert.Equal("record_finalized", await ScalarAdminAsync("SELECT cause FROM reception.encounter_status_change WHERE encounter_id = @i ORDER BY sequence DESC LIMIT 1", ("i", e)));
        Assert.Equal(source, await ScalarAdminAsync("SELECT source_id FROM reception.encounter_status_change WHERE encounter_id = @i ORDER BY sequence DESC LIMIT 1", ("i", e)));
        Assert.Equal(s.PhysicianStaff.StaffId, await ScalarAdminAsync("SELECT changed_by FROM reception.encounter_status_change WHERE encounter_id = @i ORDER BY sequence DESC LIMIT 1", ("i", e)));
        Assert.Equal(audits + 1, await CountAuditAsync(s.Tenant, "reception.status_changed", patientId)); // 遷移ごとに監査が1件
    }

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    [InlineData("examination_finished")]
    [InlineData("awaiting_billing")]
    public async Task REQ105_2_record_finalized_when_already_ahead_succeeds_without_changing_anything(string from)
    {
        var (s, id, patientId) = await NewEncounterAsync();
        await ToStateAsync(s, id, patientId, from);
        var rows = await RowsOfAsync(id);
        var audits = await CountAuditAsync(s.Tenant, "reception.status_changed", patientId);

        var (threw, body) = await ProgressAsync(s.Physician, "record-finalized", id);

        Assert.False(threw, body); // 2件目の記録・会計待ちの後の確定でも失敗しない
        Assert.Equal(from, await StatusOfAsync(id));
        Assert.Equal(rows, await RowsOfAsync(id));
        Assert.Equal(audits, await CountAuditAsync(s.Tenant, "reception.status_changed", patientId));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    public async Task REQ105_2_record_finalized_does_not_move_a_cancelled_encounter()
    {
        var (s, id, patientId) = await NewEncounterAsync();
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, id, patientId, "架空の理由")).StatusCode);
        var rows = await RowsOfAsync(id);

        // 拒む：例外ではなく「取り消された受付」の結果を返す（呼ぶ側の記録の確定が 409 にする。visit-flow.md 4.2・6.1節）
        Assert.Equal("result:Cancelled", await OutcomeAsync(s.Physician, "record-finalized", id));

        Assert.Equal("cancelled", await StatusOfAsync(id));
        Assert.Equal(rows, await RowsOfAsync(id));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    public async Task REQ105_2_billing_submitted_moves_examination_finished_to_awaiting_billing_and_a_resend_changes_nothing()
    {
        var (s, id, patientId) = await NewEncounterAsync();
        await ToStateAsync(s, id, patientId, "examination_finished");
        var submission = Guid.NewGuid();

        var (threw, body) = await ProgressAsync(s.Clerk, "billing-submitted", id, submission);
        Assert.False(threw, body);
        Assert.Equal("awaiting_billing", await StatusOfAsync(id));
        var e = Guid.Parse(id);
        Assert.Equal("billing_submitted", await ScalarAdminAsync("SELECT cause FROM reception.encounter_status_change WHERE encounter_id = @i ORDER BY sequence DESC LIMIT 1", ("i", e)));
        Assert.Equal(submission, await ScalarAdminAsync("SELECT source_id FROM reception.encounter_status_change WHERE encounter_id = @i ORDER BY sequence DESC LIMIT 1", ("i", e)));
        var rows = await RowsOfAsync(id);

        var (threwAgain, bodyAgain) = await ProgressAsync(s.Clerk, "billing-submitted", id); // 送り直し・照会
        Assert.False(threwAgain, bodyAgain);
        Assert.Equal("awaiting_billing", await StatusOfAsync(id));
        Assert.Equal(rows, await RowsOfAsync(id));
    }

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    [InlineData("accepted")]
    [InlineData("in_examination")]
    public async Task REQ105_2_billing_submitted_cannot_skip_ahead_from_before_examination_finished(string from)
    {
        var (s, id, patientId) = await NewEncounterAsync();
        await ToStateAsync(s, id, patientId, from);
        var rows = await RowsOfAsync(id);

        // 拒む：遷移の表にない飛び越しは、決まった型の例外（反射の失敗などの別の例外では通さない）
        Assert.Equal("threw:EncounterTransitionNotAllowedException", await OutcomeAsync(s.Clerk, "billing-submitted", id));

        Assert.Equal(from, await StatusOfAsync(id));
        Assert.Equal(rows, await RowsOfAsync(id));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    public async Task REQ105_2_billing_submitted_does_not_move_a_cancelled_encounter()
    {
        var (s, id, patientId) = await NewEncounterAsync();
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, id, patientId, "架空の理由")).StatusCode);
        var rows = await RowsOfAsync(id);

        Assert.Equal("result:Cancelled", await OutcomeAsync(s.Clerk, "billing-submitted", id)); // 拒む（呼ぶ側の送信が 409 encounter-cancelled にする）

        Assert.Equal("cancelled", await StatusOfAsync(id));
        Assert.Equal(rows, await RowsOfAsync(id));
    }

    [Theory]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-105")]
    [InlineData("awaiting_billing")]
    public async Task REQ103_5_an_awaiting_billing_encounter_with_nothing_at_the_receipt_system_and_no_records_can_be_cancelled(string from)
    {
        // #422（ADR-0037 の決定3、record-corrections.md 6.6）で、「診察終了」は生きている記録・処方がなければ取り消せるようになった
        // （記録がすべて取消された受付）。この試験の「診察終了」は探り口で記録なしに作るので、取り消せないことは確かめられない。
        // 「診察終了」で生きている記録があれば 409、なければ取り消せることは Issue422EncounterAndBillingTests が確かめる。
        // 会計連携へ送った後（会計待ち）の止めは、#431（billing-link-m3.md 12.6・12.8）で、状態でなく会計連携の台帳の答え（IEncounterReceiptCancellationCheck）に置き換えた。
        // この試験の「会計待ち」は探り口で台帳の行なしに作るので、レセコンに何もない（答え None）と読まれ、記録・処方がなければ取り消せる。
        // レセコンの受付・中途データ・送信中があれば止まることは Issue431VisitCancellationTests が確かめる（期待の置き換え。#431 の PR に理由を書いた）。
        // 名前は #431 で中身（取り消せる）に合わせて替えた（旧名 REQ103_5_after_examination_finished_the_encounter_cannot_be_cancelled。PR #478 のコードレビューの必須1）。
        var (s, id, patientId) = await NewEncounterAsync();
        await ToStateAsync(s, id, patientId, from);

        var response = await CancelAsync(s.Clerk, id, patientId, "架空の理由：取り消したい");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("cancelled", await StatusOfAsync(id));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    public async Task REQ105_2_a_lock_taken_in_an_earlier_transaction_cannot_be_used_in_a_later_one()
    {
        var (s, id, _) = await NewEncounterAsync();
        var rows = await RowsOfAsync(id);

        // 前のトランザクションで取ったロックを、ロックの切れた後で使わせない（4.2）。LockAsync の失敗・反射の失敗ではなく、手形の確かめで止まったことまで照らす
        Assert.Equal("threw:EncounterLockNotHeldException", await OutcomeAsync(s.Physician, "stale-lock", id));
        Assert.Equal("accepted", await StatusOfAsync(id));
        Assert.Equal(rows, await RowsOfAsync(id));

        // 同じ手順で、ロックを取ったトランザクションのまま渡せば進む（止まったのは手形の確かめのためで、探り口の不具合ではない）
        Assert.Equal("result:Advanced", await OutcomeAsync(s.Physician, "record-finalized", id));
        Assert.Equal("examination_finished", await StatusOfAsync(id));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task ISO_another_clinic_cannot_lock_an_encounter_so_it_cannot_be_moved()
    {
        var (a, id, _) = await NewEncounterAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        var response = await b.Physician.PostAsync($"/api/test-reception/progress/record-finalized/{id}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode); // 見えない受付は null
        Assert.Equal("accepted", await StatusOfAsync(id));
        Assert.Equal(1, await CountEncountersAsync(a.Tenant));
    }
}
