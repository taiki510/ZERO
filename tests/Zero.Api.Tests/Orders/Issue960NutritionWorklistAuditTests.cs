using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 管理栄養士の一覧（GET /api/nutrition-worklist）を読んだことを、患者IDのない監査で1件残す（#960。#752 と同じPRで入れた）。
/// 患者ごとの patient.viewed（中身を入れた行。Issue537NutritionWorklistAcceptanceTests）は今のまま。
/// </summary>
[Trait("Issue", "960")]
[Trait("Req", "NFR-027")]
public sealed class Issue960NutritionWorklistAuditTests : Issue538NutritionRecordTestBase
{
    private Task<long> ListReadsAsync(TestTenant tenant) => CountAsync(
        "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'nutrition_request.worklist_viewed' AND outcome = 'succeeded' AND patient_id IS NULL AND target_id IS NULL",
        ("t", tenant.Id));

    [Fact]
    public async Task Reading_the_worklist_leaves_one_list_record_each_time_even_when_no_patient_of_today_is_on_it()
    {
        var c = await NgSetUpAsync();
        var today = await ServerTodayAsync(c.S.Clerk);

        // 依頼も予約もない一覧でも1件
        Assert.Empty((await WorklistOkAsync(c.Dietitian))["requests"]!.AsArray());
        Assert.Equal(1, await ListReadsAsync(c.S.Tenant));

        // 今日の受付がある患者の依頼がある一覧：一覧の1件と、その患者の patient.viewed の1件
        await FinalizedNrAsync(c.S.Physician, c.P1, c.E1);
        var viewed = await CountPatientViewedOfWorklistAsync(c.S.Tenant, c.P1);
        await WorklistOkAsync(c.Dietitian);
        Assert.Equal(2, await ListReadsAsync(c.S.Tenant));
        Assert.Equal(viewed + 1, await CountPatientViewedOfWorklistAsync(c.S.Tenant, c.P1));

        // 日を変えて2回読むと2件
        await WorklistOkAsync(c.Dietitian, Iso(today.AddDays(-1)));
        await WorklistOkAsync(c.Dietitian, Iso(today.AddDays(1)));
        Assert.Equal(4, await ListReadsAsync(c.S.Tenant));
    }

    [Fact]
    public async Task A_refused_or_malformed_read_leaves_no_list_record()
    {
        var c = await NgSetUpAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await c.S.Clerk.GetAsync(Worklist)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.Dietitian.GetAsync(Worklist + "?date=2026-13-40")).StatusCode);
        Assert.Equal(0, await ListReadsAsync(c.S.Tenant));
    }
}
