using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 画面の実装（#532）で足した読みの項目の試験。
/// 1. 受付ごとの一覧の finalized・due の authoredByMe（画面が［取消にする］を指示した医師にだけ出すための補助。lab-orders-ui.md 6節・6.1。許可は取消の 403）。
/// 2. 時系列の検査の指示の行（docs/specs/lab-orders-ui.md 10節・12節の問い1の答え）。
/// 行の検査に検体（specimen）を足し、取消の帯のために取消の理由（cancellation.reason）を足した。
/// 取消の理由は、時系列で検査の指示を読める職員（医師・看護師）に届き、処方の取消の理由より読める範囲が広い。医事職員・管理栄養士には理由つきの行が返らないことを確かめる。
/// </summary>
public sealed class Issue532LabUiReadTests : Issue532LabTestBase
{
    private const string Reason = "別の患者の指示だった（試験の理由）";

    private static async Task<HttpResponseMessage> HistoryAsync(Browser browser, string patientId, string query = "") =>
        await browser.GetAsync($"/api/record-history/{patientId}{query}");

    private static async Task<JsonArray> LabRowsAsync(Browser browser, string patientId, string query = "")
    {
        var response = await HistoryAsync(browser, patientId, query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return new JsonArray((await JsonOf(response))!["otherItems"]!.AsArray()
            .Where(r => (string?)r!["recordType"] == "lab-order").Select(r => r!.DeepClone()).ToArray());
    }

    [Fact]
    [Trait("Req", "REQ-410-3")]
    public async Task LO9_timeline_lab_order_items_carry_the_specimen_of_the_master()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Hba1c), LabItem(c.M, 2, Urine)));
        await FinalizeLabOkAsync(c.S.Physician, id, c.P1, c.E1, revision);

        var row = Assert.Single(await LabRowsAsync(c.S.Physician, c.P1))!;
        var items = row["items"]!.AsArray();
        Assert.Equal(["HbA1c:blood", "尿一般:urine"], items.Select(i => $"{(string)i!["name"]!}:{(string?)i["specimen"]}").ToArray());
    }

    [Fact]
    [Trait("Req", "REQ-410-3")]
    [Trait("Hazard", "HZ-139")]
    public async Task LO9_cancelled_lab_order_in_timeline_carries_the_reason_for_physicians_and_nurses_but_clerks_and_dietitians_get_no_row_with_it()
    {
        var c = await TwoLabPatientsAsync();
        var (id, version) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, id, c.P1, c.E1, version, reason: Reason)).StatusCode);

        // 医師：取消を表示したときだけ、区分と理由つきで出る
        Assert.Empty(await LabRowsAsync(c.S.Physician, c.P1));
        var row = Assert.Single(await LabRowsAsync(c.S.Physician, c.P1, "?includeVoided=true"))!;
        Assert.Equal("cancelled", (string)row["status"]!);
        Assert.Equal("mixup", (string)row["cancellation"]!["cause"]!);
        Assert.Equal(Reason, (string)row["cancellation"]!["reason"]!);

        // 看護師：検査の指示を読める（specimen.collect.view）ので、理由も届く（処方の取消の理由より読める範囲が広い。PR 本文に書く）
        var (nurse, _) = await StaffOfAsync(c.S.Tenant, Role.Nurse, 61);
        var nurseRow = Assert.Single(await LabRowsAsync(nurse, c.P1, "?includeVoided=true"))!;
        Assert.Equal(Reason, (string)nurseRow["cancellation"]!["reason"]!);

        // 管理栄養士：時系列は読めるが、検査の指示の行は返らない。理由の文字も本文に出ない
        var (dietitian, _) = await StaffOfAsync(c.S.Tenant, Role.Dietitian, 62);
        var dietitianResponse = await HistoryAsync(dietitian, c.P1, "?includeVoided=true");
        Assert.Equal(HttpStatusCode.OK, dietitianResponse.StatusCode);
        var dietitianText = await dietitianResponse.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(Reason, dietitianText, StringComparison.Ordinal);
        Assert.DoesNotContain(id, dietitianText, StringComparison.Ordinal);

        // 医事職員：時系列そのものを読めない（403）。理由の文字も本文に出ない
        var clerkResponse = await HistoryAsync(c.S.Clerk, c.P1, "?includeVoided=true");
        Assert.Equal(HttpStatusCode.Forbidden, clerkResponse.StatusCode);
        Assert.DoesNotContain(Reason, await clerkResponse.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-410-3")]
    public async Task LU6_list_marks_finalized_and_due_orders_authored_by_the_current_physician_only()
    {
        var c = await TwoLabPatientsAsync();
        var previous = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S, c.S.Diabetes));
        await ShiftServiceDateAsync(previous, -28);
        var (dueId, _) = await FinalizedLabAsync(c.S, c.M, c.P1, previous); // 前の受付で出した「次回の受診時」の指示（E1 に当たる）
        var (hereId, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, timing: "same_day");

        var mine = await ListLabOkAsync(c.S.Physician, c.E1);
        Assert.True((bool)Assert.Single(mine["finalized"]!.AsArray(), f => (string)f!["labOrderId"]! == hereId)!["authoredByMe"]!);
        Assert.True((bool)Assert.Single(mine["due"]!.AsArray(), f => (string)f!["labOrderId"]! == dueId)!["authoredByMe"]!);

        var (other, _) = await StaffOfAsync(c.S.Tenant, Role.Physician, 63);
        var theirs = await ListLabOkAsync(other, c.E1);
        Assert.False((bool)theirs["finalized"]!.AsArray().Single()!["authoredByMe"]!);
        Assert.False((bool)theirs["due"]!.AsArray().Single()!["authoredByMe"]!);
    }
}
