using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 検査結果への対応の7表の書き出し・取り込み（#949）の、実装者の試験。受入試験（<see cref="Issue949FollowUpExportTests"/>。qa が実装より先に書いた）にないものだけを置く：
/// 古い版の取り込みの知らせ、正しい操作でできるのに拒みやすい並び（訂正を確かめた後の結び付けの取消、指示だけを出した医師の取消の既読、説明を記録した後の受付の取消）、
/// 実装のPRで足した規則（受診日、担当の職種、閉じていない指示の重なり、二重送信の鍵）。
/// </summary>
[Trait("Issue", "949")]
public sealed class Issue949FollowUpExportImplementationTests : Issue949FollowUpExportTestBase
{
    private const string NotInExportNotice = "orders.lab_followup が規則 orders.lab_followup_not_in_export に当たります";
    private const string NotOnVisitDay = "orders.lab_followup_not_on_visit_day";
    private const string MultipleOpen = "orders.lab_followup_multiple_open";

    /// <summary>
    /// 確認も指示もした医師ではなく、指示だけを出した医師が取消の知らせを確かめる場面（E-5。p2 の結び付け1）。訂正と取り込めていない訂正を確かめた後に結び付けを取り消し、
    /// p1 に結び付け直した後にも訂正と拒否が届く。
    /// </summary>
    private async Task<(Ground G, string Report, string FollowUp)> SeedAcksThenUnlinkAsync()
    {
        var g = await SeedGroundAsync();
        await ImportReportAsync(g, "E-5", g.P2, g.OrderB, "5.90");
        var report = await ReportIdAsync(g, "E-5");
        await OkJsonAsync(await ReviewRawAsync(g.Reviewer, report));
        var followUp = await InstructAsync(g.Instructor, report, g.Phone);
        await AttemptAsync(g.Nurse, followUp, g.P2, "reached", 5);
        await ImportReportAsync(g, "E-5", g.P2, g.OrderB, "6.10");
        await OkJsonAsync(await CorrectionAckRawAsync(g.Nurse, followUp, g.P2, report));
        await ImportReportAsync(g, "E-5", g.P2, g.OrderB, "6.30", otherKana: true);
        await OkJsonAsync(await BlockedAckRawAsync(g.Nurse, followUp, g.P2, report));
        await UnlinkAsync(g, report);
        await OkJsonAsync(await g.Instructor.PostAsync($"/api/lab-reports/{report}/links/1/unlink-notices/ack", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = g.P2 }));
        await RelinkAsync(g, report, g.P1);
        await ImportReportAsync(g, "E-5", g.P2, g.OrderB, "6.50");
        await ImportReportAsync(g, "E-5", g.P2, g.OrderB, "6.70", otherKana: true);

        // 場面がそろったこと：取り消した結び付けの指示に2つの確かめがあり、既読の医師はその結び付けを確認していない
        const string onUnlinked = " a JOIN orders.lab_followup x ON x.tenant_id = a.tenant_id AND x.id = a.followup_id JOIN orders.lab_result_unlink u ON u.tenant_id = x.tenant_id AND u.link_id = x.link_id WHERE a.tenant_id = @t";
        foreach (var table in new[] { "orders.lab_followup_correction_ack", "orders.lab_followup_blocked_ack" })
            Assert.Equal(1, await CountAsync(Root.Database, $"SELECT count(*) FROM {table}{onUnlinked}", ("t", g.Tenant)));
        Assert.Equal(1, await CountAsync(Root.Database, """
            SELECT count(*) FROM orders.lab_result_unlink_ack a WHERE a.tenant_id = @t
              AND NOT EXISTS (SELECT 1 FROM orders.lab_result_review r WHERE r.tenant_id = a.tenant_id AND r.link_id = a.link_id AND r.reviewed_by = a.staff_id)
            """, ("t", g.Tenant)));
        return (g, report, followUp);
    }

    // ---- 正しい操作でできた書き出しを拒まない（HZ-574：復元の道で記録が失われる） ----

    [Fact]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-574")]
    public async Task FollowUps_RoundTrip_AcksMadeBeforeTheLinkWasCancelledAndTheUnlinkNoticeAckOfAPhysicianWhoOnlyInstructedAreImported()
    {
        var (g, _, _) = await SeedAcksThenUnlinkAsync();
        var original = await FollowUpSnapshotAsync(Root.Database, g.Tenant);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, await ExportOkAsync(g.S.Tenant));
        Assert.True(exit == 0, $"正しい操作でできた書き出しが拒まれた：{output}");
        AssertSnapshotsEqual(original, await FollowUpSnapshotAsync(target.Database, g.Tenant), "確かめた後に結び付けを取り消した場面");
    }

    [Fact]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-574")]
    [Trait("Hazard", "HZ-578")]
    public async Task FollowUps_RoundTrip_AnExplanationAtAVisitThatWasCancelledAfterwardsIsImported()
    {
        var g = await SeedGroundAsync();
        await ImportReportAsync(g, "A-1", g.P1, g.OrderA, "7.40");
        var report = await ReportIdAsync(g, "A-1");
        await OkJsonAsync(await ReviewRawAsync(g.Reviewer, report));
        var visit = await CreateOkAsync(g.Clerk, CreateBody(g.P1, g.S.Setup, department: g.S.Setup.Diabetes, visitKind: "return", sameDayReason: "説明のための受付（試験）"));
        await InstructAsync(g.Instructor, report, g.Explain, null, visit);
        using (var cancelled = await CancelAsync(g.Clerk, visit, g.P1, "受付の誤り（試験）"))
            Assert.True(cancelled.StatusCode == HttpStatusCode.OK, $"受付を取り消せない：{(int)cancelled.StatusCode} {await cancelled.Content.ReadAsStringAsync(Ct)}");

        var original = await FollowUpSnapshotAsync(Root.Database, g.Tenant);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, await ExportOkAsync(g.S.Tenant));
        Assert.True(exit == 0, $"正しい操作でできた書き出しが拒まれた：{output}");
        AssertSnapshotsEqual(original, await FollowUpSnapshotAsync(target.Database, g.Tenant), "説明した受付を後で取り消した場面");
    }

    // ---- 古い版（受入条件3） ----

    [Fact]
    [Trait("Req", "#949-3")]
    [Trait("Hazard", "HZ-574")]
    [Trait("Hazard", "HZ-310")]
    public async Task FollowUps_Import_AVersion25ExportReportsThatFollowUpsAreNotInTheExportAndTheCurrentVersionDoesNot()
    {
        var (g, _, _) = await SeedAcksThenUnlinkAsync();
        var folder = await ExportOkAsync(g.S.Tenant);
        var (currentExit, currentOutput) = await ImportAsync(await NewTargetAsync(), folder);
        Assert.True(currentExit == 0, currentOutput);
        Assert.DoesNotContain("orders.lab_followup_not_in_export", currentOutput, StringComparison.Ordinal);

        // 版25：欠けることを項目の種類を名指しして知らせる。指示の行がないので、指示だけを出した医師の取消の既読は、確認した職員でなくても入る
        var old = Clone(folder);
        Issue345FormatVersionTests.MakeVersion25(old);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, old);
        Assert.True(exit == 0, $"版25の書き出しが取り込めない：{output}");
        Assert.Contains(NotInExportNotice, output, StringComparison.Ordinal);
        Assert.DoesNotContain("  orders.lab_followup\t", output, StringComparison.Ordinal); // なかった項目を「0 件」と出さない（#470）
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM orders.lab_result_unlink_ack WHERE tenant_id = @t", ("t", g.Tenant)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM orders.lab_followup WHERE tenant_id = @t", ("t", g.Tenant)));

        // 版25でも、既読の口の操作（lab_result.confirm）を持たない職員の既読は拒む
        var lying = Clone(old);
        Edit(lying, "orders/lab_result_unlink_ack.ndjson", _ => true, r => r["staffId"] = g.NurseStaff.StaffId.ToString());
        var (lyingExit, lyingOutput) = await ImportAsync(await NewTargetAsync(), lying);
        Assert.True(lyingExit != 0 && lyingOutput.Contains("規則 role.not_held_at_time ", StringComparison.Ordinal), $"看護師の取消の既読が拒まれなかった：{lyingOutput}");
    }

    [Fact]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-308")]
    public async Task FollowUps_Import_AnUnlinkNoticeAckByAPhysicianWhoNeitherReviewedNorInstructedIsRefused()
    {
        var (g, _, _) = await SeedAcksThenUnlinkAsync();
        var folder = await ExportOkAsync(g.S.Tenant);
        var line = Edit(folder, "orders/lab_result_unlink_ack.ndjson", _ => true, r => r["staffId"] = g.S.AdminStaff1.StaffId.ToString()); // 医師の職種も持つ管理者
        var (exit, output) = await ImportAsync(await NewTargetAsync(), folder);
        Assert.True(exit != 0, "確認も指示もしていない医師の既読が取り込まれた");
        Assert.Contains($"orders/lab_result_unlink_ack.ndjson の {line} 行目", output, StringComparison.Ordinal);
        Assert.Contains("規則 orders.lab_result_ack_not_reviewer ", output, StringComparison.Ordinal);
    }

    // ---- 細工を拒む（実装のPRで足した規則） ----

    [Fact]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-572")]
    [Trait("Hazard", "HZ-573")]
    [Trait("Hazard", "HZ-578")]
    [Trait("Hazard", "HZ-579")]
    public async Task FollowUps_Import_RefusesExplanationsOnAnotherDayAcksByANonAssigneeAndTwoNeverClosedInstructions()
    {
        var x = await SeedFxAsync();
        var g = x.G;
        var clerk = g.S.Setup.ClerkStaffId.ToString();
        var dietitian = (await CreateStaffAsync(g.S.Tenant, "test-user-31", "架空 管理栄養士", Role.Dietitian)).StaffId.ToString();
        await AssertEachTamperIsRefusedAsync(x,
        [
            Tampered("d1 受診時に説明の日時が、受付の診療日の前の日", NotOnVisitDay, ActionFile, Id(x.C3), r => r["occurredAt"] = Shift(r["occurredAt"], TimeSpan.FromDays(-1)), "occurredAt"),
            Tampered("d2 連絡の日時が、指示の1日前より前", "orders.time_out_of_order", ActionFile, Id(x.A1), r => r["occurredAt"] = Shift(r["occurredAt"], TimeSpan.FromDays(-3)), "occurredAt"),
            // 値も操作の権限も持つが、担当の職種でも医師でもない職員（管理栄養士）・担当が看護師の種類の医事職員
            Tampered("p1 管理栄養士が訂正を確かめた", Role_, CorrectionAckFile, Of(x.F1), r => r["ackedBy"] = dietitian, "ackedBy"),
            Tampered("p2 担当が看護師の種類の、取消の知らせを医事職員が確かめた", Role_, UnlinkAckFile, Of(x.G1), r => r["ackedBy"] = clerk, "ackedBy"),
            Tampered("p3 担当が看護師の種類の、取り込めていない訂正を医事職員が確かめた", Role_, BlockedAckFile, Of(x.F1), r => r["ackedBy"] = clerk, "ackedBy"),
            new("o1 取り下げの行を消し、同じ種類の一度も閉じていない指示を2つにした", MultipleOpen, f =>
            {
                Rewrite(f, WithdrawalFile, rows => rows.Where(r => !Of(x.F3)(r)).ToList());
                return ([FollowUpFile], null, "kindId");
            }),
            new("q1 同じ職員の2つの記録が、同じ二重送信の鍵を持つ", Duplicate, f =>
            {
                var other = (string)One(f, ActionFile, Id(x.C2))["requestId"]!; // A2 と同じ看護師の記録
                Edit(f, ActionFile, Id(x.A2), r => r["requestId"] = other);
                return ([ActionFile], null, "requestId");
            }),
        ]);
    }
}
