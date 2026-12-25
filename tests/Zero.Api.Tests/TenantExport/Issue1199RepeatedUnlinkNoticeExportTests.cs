using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 取消の知らせの相手に「同じ報告の、同じ患者への前の結び付けで確認・指示した医師」を足した（#1199、リスクA）後の、書き出しと取り込み。実装より先に qa が、実装者とは独立に書いた。
/// 決まりは docs/specs/documents.md 14節の4 と lab-results-import.md 6.4.1（取り込みの照らし orders.lab_result_ack_not_reviewer は、既読の口が受け付ける条件と同じにする）。
/// そろえなければ、正しい既読のある医療機関の書き出しが戻せない。緩めすぎれば、別の患者への結び付けにだけ関わった医師の既読が通る。
/// </summary>
[Trait("Issue", "1199")]
[Trait("Hazard", "HZ-528")]
public sealed class Issue1199RepeatedUnlinkNoticeExportTests : Issue949FollowUpExportTestBase
{
    private const string AckFile = "orders/lab_result_unlink_ack.ndjson";
    private const string NotReviewer = "orders.lab_result_ack_not_reviewer";

    private static readonly string[] Tables =
        ["orders.lab_report", "orders.lab_result_link", "orders.lab_result_unlink", "orders.lab_result_review", "orders.lab_result_review_item", "orders.lab_followup", "orders.lab_result_unlink_ack"];

    private static async Task AckAsync(Browser doctor, string reportId, int linkNo, string patientId) =>
        await OkJsonAsync(await doctor.PostAsync($"/api/lab-reports/{reportId}/links/{linkNo}/unlink-notices/ack", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId }));

    private static async Task<List<string>> SnapshotOfAsync(TestDatabase db, Guid tenantId)
    {
        var rows = new List<string>();
        foreach (var table in Tables)
            rows.AddRange((await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId))).Select(r => $"{table} {r}"));
        return rows;
    }

    /// <summary>前の結び付けだけに関わった医師の、2回目の取消の既読がある書き出しは、その後に結び付けがどう変わっても戻せる。</summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "#1199-3")]
    [InlineData("reviewed", "as-is")]
    [InlineData("instructed", "as-is")]
    [InlineData("reviewed", "linked-again-to-the-same-patient")]
    [InlineData("reviewed", "moved-to-another-patient")]
    public async Task An_ack_of_the_second_undo_by_the_doctor_of_the_first_link_survives_export_and_import(string involvement, string later)
    {
        var g = await SeedGroundAsync();
        await ImportReportAsync(g, "SPC-4101", g.P1, g.OrderA, "7.40");
        var a = await ReportIdAsync(g, "SPC-4101");
        await OkJsonAsync(await ReviewRawAsync(involvement == "reviewed" ? g.Instructor : g.Reviewer, a));
        if (involvement == "instructed") await InstructAsync(g.Instructor, a, g.Phone);
        await UnlinkAsync(g, a);
        await AckAsync(g.Instructor, a, 1, g.P1);
        await RelinkAsync(g, a, g.P1);
        await UnlinkAsync(g, a);
        await AckAsync(g.Instructor, a, 2, g.P1);
        if (later != "as-is") await RelinkAsync(g, a, later == "moved-to-another-patient" ? g.P2 : g.P1);

        var before = await SnapshotOfAsync(Root.Database, g.Tenant);
        Assert.Equal(2, before.Count(r => r.StartsWith("orders.lab_result_unlink_ack ", StringComparison.Ordinal))); // 場面がそろったこと
        var (target, folder) = await RoundTripAsync(g.S.Tenant);
        Assert.Equal(2, RowsOf(folder, AckFile).Count);
        Assert.Equal(before, await SnapshotOfAsync(target.Database, g.Tenant));
    }

    /// <summary>
    /// 緩めすぎの確かめ。患者1 → 患者2 → 患者1 の順に結び付けて取り消し、最後（結び付け3。誰も確認していない）の既読の職員を書き換えると、行と項目を示して拒む。
    /// 書き換える先は、どの結び付けにも関わらない医師と、患者2 への結び付け2だけを確認した医師。
    /// </summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "#1199-2")]
    [Trait("Req", "#1199-3")]
    [Trait("Hazard", "HZ-010")]
    [InlineData("not-involved")]
    [InlineData("reviewed-only-for-another-patient")]
    public async Task An_ack_rewritten_to_a_doctor_who_was_not_involved_for_that_patient_is_refused(string other)
    {
        var g = await SeedGroundAsync();
        var staff = await CreateStaffAsync(g.S.Tenant, "test-user-31", "架空 医師三", Role.Physician);
        var doctor = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await doctor.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        await ImportReportAsync(g, "SPC-4101", g.P1, g.OrderA, "7.40");
        var a = await ReportIdAsync(g, "SPC-4101");
        await OkJsonAsync(await ReviewRawAsync(g.Instructor, a));
        await UnlinkAsync(g, a);
        await RelinkAsync(g, a, g.P2);
        if (other == "reviewed-only-for-another-patient") await OkJsonAsync(await ReviewRawAsync(doctor, a));
        await UnlinkAsync(g, a);
        await RelinkAsync(g, a, g.P1);
        await UnlinkAsync(g, a);
        await AckAsync(g.Instructor, a, 3, g.P1);
        var folder = await ExportOkAsync(g.S.Tenant);

        // 書き換えない書き出しは入る（拒まれた理由が細工であることの確かめ）
        var (okExit, okOutput) = await ImportAsync(await NewTargetAsync(), folder);
        Assert.True(okExit == 0, $"書き換えていない書き出しが取り込めない：{okOutput}");

        var tampered = Clone(folder);
        Rewrite(tampered, AckFile, rows =>
        {
            Assert.Single(rows)["staffId"] = staff.StaffId.ToString();
            return rows;
        });
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, "その患者の結び付けに関わりのない医師の既読が取り込まれた");
        Assert.Contains($"規則 {NotReviewer} ", output, StringComparison.Ordinal);
        Assert.Contains($"{AckFile} の 1 行目", output, StringComparison.Ordinal);
        Assert.Contains("項目 staffId ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal);
        foreach (var table in Tables.Append("patients.patient"))
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", g.Tenant)));
        foreach (var value in new[] { staff.StaffId.ToString(), g.InstructorStaff.StaffId.ToString(), a, g.P1, g.P2, "SPC-", "架空 医師三", "カクウ" })
            Assert.DoesNotContain(value, output, StringComparison.OrdinalIgnoreCase);
    }
}
