using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 同じ検体かもしれない別の報告が残っている医師に、取り消した報告の知らせも出すようにした（#1145、リスクA）後の、書き出しと取り込み（LR-34）。
/// 実装より先に qa が、実装者とは独立に書いた。設計は docs/specs/lab-results-import.md 6.4.1 の「既読」と 10.1 の LR-34。
/// 既読（orders.lab_result_unlink_ack）の照らしは、API が受け付ける条件と同じにする。緩めなければ正しい書き出しが戻せず、緩めすぎれば関わりのない職員の既読が通る。
/// 共通の場面：A と、受付番号のほかは同じ X（送り直し）が患者1に結び付いている。医師B（X だけを確認）が、A の取消の知らせを確かめたと記録する。
/// </summary>
public sealed class Issue1145RemainingResendExportTests : Issue949FollowUpExportTestBase
{
    private const string AckFile = "orders/lab_result_unlink_ack.ndjson";
    private const string NotReviewer = "orders.lab_result_ack_not_reviewer";

    private static readonly string[] Tables =
    [
        "orders.lab_report", "orders.lab_result", "orders.lab_result_link", "orders.lab_result_unlink", "orders.lab_result_review", "orders.lab_result_review_item",
        "orders.lab_result_unlink_ack",
    ];

    private sealed record Scene(Ground G, string A, string X);

    /// <summary>医師B は g.Instructor。医師A（指示の書き手）は何も確認しない。</summary>
    private async Task<Scene> SceneAsync()
    {
        var g = await SeedGroundAsync();
        await ImportReportAsync(g, "SPC-4101", g.P1, g.OrderA, "7.40");
        await ImportReportAsync(g, "SPC-7302", g.P1, g.OrderA, "7.40");
        var (a, x) = (await ReportIdAsync(g, "SPC-4101"), await ReportIdAsync(g, "SPC-7302"));
        Assert.Equal((g.P1, g.P1), ((await LiveLinkAsync(a))!.Value.Patient, (await LiveLinkAsync(x))!.Value.Patient)); // 前提：どちらも生きている
        await OkJsonAsync(await ReviewRawAsync(g.Instructor, x));
        return new Scene(g, a, x);
    }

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

    /// <summary>「既読の時点では当たっていた」書き出しは、その後に結び付けがどう変わっても戻せる。</summary>
    [Theory]
    [InlineData("as-is")]
    [InlineData("remaining-unlinked-later")]
    [InlineData("undone-report-linked-again")]
    [InlineData("both-moved-to-another-patient")]
    [Trait("Req", "#1145")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Status", "Pending")]
    public async Task LR34_an_ack_by_the_doctor_who_reviewed_only_the_remaining_report_survives_export_and_import(string later)
    {
        var s = await SceneAsync();
        await UnlinkAsync(s.G, s.A);
        await AckAsync(s.G.Instructor, s.A, 1, s.G.P1);
        if (later is "remaining-unlinked-later" or "both-moved-to-another-patient") await UnlinkAsync(s.G, s.X);
        if (later is "undone-report-linked-again") await RelinkAsync(s.G, s.A, s.G.P1);
        if (later is "both-moved-to-another-patient")
        {
            await RelinkAsync(s.G, s.A, s.G.P2);
            await RelinkAsync(s.G, s.X, s.G.P2);
        }

        var before = await SnapshotOfAsync(Root.Database, s.G.Tenant);
        Assert.Single(before, r => r.StartsWith("orders.lab_result_unlink_ack ", StringComparison.Ordinal)); // 場面がそろったこと
        var (target, folder) = await RoundTripAsync(s.G.S.Tenant);
        Assert.Equal(s.G.InstructorStaff.StaffId.ToString(), (string?)Assert.Single(RowsOf(folder, AckFile))["staffId"]);
        Assert.Equal(before, await SnapshotOfAsync(target.Database, s.G.Tenant));
    }

    /// <summary>
    /// 緩めすぎの確かめ。既読の職員を、A にも X にも関わらない医師、または A と同じ検体と見なせない報告だけを確認した医師に書き換えると、行と項目を示して拒む。
    /// 当たらない報告は2つ：患者1の、採取日も指示も違う報告と、別の患者（患者2）の、採取日が同じ報告。
    /// </summary>
    [Theory]
    [InlineData("not-involved")]
    [InlineData("same-patient-another-day-and-order")]
    [InlineData("same-day-another-patient")]
    [Trait("Req", "#1145")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Status", "Pending")]
    public async Task LR34_an_ack_rewritten_to_a_doctor_who_has_nothing_to_do_with_either_report_is_refused(string other)
    {
        var s = await SceneAsync();
        var g = s.G;
        var staff = await CreateStaffAsync(g.S.Tenant, "test-user-31", "架空 医師三", Role.Physician);
        var doctor = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await doctor.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        if (other == "same-patient-another-day-and-order")
        {
            await ImportAnotherDayAsync(g, "SPC-5550");
            var unrelated = await ReportIdAsync(g, "SPC-5550");
            if (await LiveLinkAsync(unrelated) is null) await RelinkAsync(g, unrelated, g.P1); // 指示のない報告を患者1に手で結び付ける
            await OkJsonAsync(await ReviewRawAsync(doctor, unrelated));
        }
        else if (other == "same-day-another-patient")
        {
            await ImportReportAsync(g, "SPC-5551", g.P2, g.OrderB, "7.40");
            var unrelated = await ReportIdAsync(g, "SPC-5551");
            if (await LiveLinkAsync(unrelated) is null) await RelinkAsync(g, unrelated, g.P2);
            Assert.Equal(g.P2, (await LiveLinkAsync(unrelated))!.Value.Patient);
            Assert.Single(await TextsAsync(Root.Database, "SELECT DISTINCT collected_on::text FROM orders.lab_report WHERE tenant_id = @t", ("t", g.Tenant))); // 前提：採取日は同じ
            await OkJsonAsync(await ReviewRawAsync(doctor, unrelated));
        }

        await UnlinkAsync(g, s.A);
        await AckAsync(g.Instructor, s.A, 1, g.P1);
        var folder = await ExportOkAsync(g.S.Tenant);

        // 書き換えない書き出しは入る（拒まれた理由が細工であることの確かめ）
        var untouched = await NewTargetAsync();
        var (okExit, okOutput) = await ImportAsync(untouched, folder);
        Assert.True(okExit == 0, $"書き換えていない書き出しが取り込めない：{okOutput}");

        var tampered = Clone(folder);
        Rewrite(tampered, AckFile, rows =>
        {
            Assert.Single(rows)["staffId"] = staff.StaffId.ToString();
            return rows;
        });
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, "関わりのない医師の既読が取り込まれた");
        Assert.Contains($"規則 {NotReviewer} ", output, StringComparison.Ordinal);
        Assert.Contains($"{AckFile} の 1 行目", output, StringComparison.Ordinal);
        Assert.Contains("項目 staffId ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal);
        foreach (var table in Tables.Append("patients.patient"))
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", g.Tenant)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", g.Tenant)));
        foreach (var value in new[] { staff.StaffId.ToString(), g.InstructorStaff.StaffId.ToString(), s.A, s.X, g.P1, g.P2, "SPC-", "架空 医師三", "カクウ" })
            Assert.DoesNotContain(value, output, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>患者1の、指示の番号のない、採取日が3日前の報告。</summary>
    private async Task ImportAnotherDayAsync(Ground g, string accession)
    {
        var db = Root.Database;
        var number = (await TextsAsync(db, "SELECT patient_number::text FROM patients.patient WHERE id = @p", ("p", Guid.Parse(g.P1)))).Single();
        var birth = (await TextsAsync(db, "SELECT birth_date::text FROM patients.demographics_version WHERE patient_id = @p ORDER BY version DESC LIMIT 1", ("p", Guid.Parse(g.P1)))).Single();
        var collected = (await TextsAsync(db, "SELECT (service_date - 3)::text FROM orders.lab_order WHERE id = @o", ("o", Guid.Parse(g.OrderA)))).Single();
        var row = string.Join(',', "R", accession, "", number, "架空　太郎", "カクウ　タロウ", birth, "M", collected, collected, "HBA1C", "HbA1c", "N", "7.10", "%", "4.6", "6.2", "", "");
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(Guid.NewGuid().ToString()), "requestId");
        var part = new ByteArrayContent(new UTF8Encoding(false).GetBytes(string.Create(CultureInfo.InvariantCulture, $"H,ZLR,1,LABX,B-9001,2026-12-12T09:00:00+09:00\n{row}\nT,1\n")));
        part.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(part, "file", "result-B-9001.csv");
        await OkJsonAsync(await g.Clerk.SendAsync(HttpMethod.Post, "/api/lab-result-imports", content));
    }
}
