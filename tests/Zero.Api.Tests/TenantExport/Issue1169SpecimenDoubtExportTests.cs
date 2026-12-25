using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// #1169（リスクA、HZ-572）の LF-27：同じ検体の疑いのある指示を含む書き出しが拒まれずに入り、取り込み先でも注意と完了の止めが同じになる。
/// 設計は docs/specs/lab-result-followups.md 6.6b の7（表・書き出しの形は変えない。疑いは、既に書き出している行から求まる）。実装より先に qa が、実装者とは独立に書いた。
/// 患者1：A1 の取消を医師がまだ確かめていない。完了した後に取り消された指示と、開いている指示。患者2：A2 の取消を、X2 を確認した医師が確かめた指示。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Req", "#1169")]
[Trait("Hazard", "HZ-572")]
public sealed class Issue1169SpecimenDoubtExportTests : Issue949FollowUpExportTestBase
{
    private sealed record View(string State, string Doubt);

    private static async Task<View> ViewAsync(Browser reader, string patientId, string followUp)
    {
        var detail = await OkJsonAsync(await reader.GetAsync($"/api/patients/{patientId}/lab-followups/{followUp}"));
        Assert.True(detail.AsObject().ContainsKey("specimenDoubt"), "詳細に specimenDoubt の項目がない");
        return new View((string)detail["state"]!, detail["specimenDoubt"]?.ToJsonString() ?? "null");
    }

    private static async Task<(string[] Ids, int Doubts)> OpenListAsync(Browser reader)
    {
        var list = await OkJsonAsync(await reader.GetAsync("/api/lab-followups?scope=all&include=open"));
        Assert.True(list.AsObject().ContainsKey("specimenDoubtCount"), "一覧に specimenDoubtCount がない");
        return (list["items"]!.AsArray().Select(i => (string)i!["followUpId"]!).ToArray(), (int)list["specimenDoubtCount"]!);
    }

    private static async Task AssertStoppedAsync(Browser by, string followUp, string patientId)
    {
        var response = await ActionRawAsync(by, followUp, patientId, "completion");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("lab-followup-specimen-doubt", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    private static async Task AckAsync(Browser doctor, string reportId, string patientId) =>
        await OkJsonAsync(await doctor.PostAsync($"/api/lab-reports/{reportId}/links/1/unlink-notices/ack", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId }));

    [Fact]
    public async Task LF27_unconfirmed_and_confirmed_doubts_and_one_raised_after_the_completion_survive_export_and_import_with_the_same_stop()
    {
        var g = await SeedGroundAsync();
        var doctor = g.S.Admin1; // 医師の職種も持つ管理者。取り込み先でログインできるのは、運用者が戻した管理者だけ
        foreach (var (accession, patient, order) in new[] { ("SPC-4101", g.P1, g.OrderA), ("SPC-7302", g.P1, g.OrderA), ("SPC-4201", g.P2, g.OrderB), ("SPC-7402", g.P2, g.OrderB) })
        {
            await ImportReportAsync(g, accession, patient, order, "7.40");
            Assert.Equal(patient, (await LiveLinkAsync(await ReportIdAsync(g, accession)))!.Value.Patient); // 前提：どれも生きている
        }

        var (a1, x1, a2, x2) = (await ReportIdAsync(g, "SPC-4101"), await ReportIdAsync(g, "SPC-7302"), await ReportIdAsync(g, "SPC-4201"), await ReportIdAsync(g, "SPC-7402"));
        await OkJsonAsync(await ReviewRawAsync(doctor, x1));
        await OkJsonAsync(await ReviewRawAsync(g.Instructor, x2));
        var done = await InstructAsync(doctor, x1, g.Phone);
        var open = await InstructAsync(doctor, x1, g.Guide);
        var confirmed = await InstructAsync(g.Instructor, x2, g.Phone);
        await CompleteAsync(g.Nurse, done, g.P1);
        await UnlinkAsync(g, a1);
        await UnlinkAsync(g, a2);
        await AckAsync(g.Instructor, a2, g.P2);

        const string Waiting = """{"confirmedByPhysician":false}""";
        const string Seen = """{"confirmedByPhysician":true}""";
        var expected = new[] { new View("completed", Waiting), new View("pending", Waiting), new View("pending", Seen) };
        async Task<View[]> ViewsAsync(Browser reader) => [await ViewAsync(reader, g.P1, done), await ViewAsync(reader, g.P1, open), await ViewAsync(reader, g.P2, confirmed)];
        Assert.Equal(expected, await ViewsAsync(doctor)); // 場面がそろったこと
        Assert.Equal([done, open, confirmed], (await OpenListAsync(doctor)).Ids);

        var (target, _) = await RoundTripAsync(g.S.Tenant); // 疑いのある完了を理由に拒まれない
        var (there, _) = await ReissueAndLoginAsync(target, g.S.Tenant, g.S.AdminStaff1.User.UserId, g.S.AdminStaff1.User.DisplayName);
        Assert.Equal(expected, await ViewsAsync(there));
        var list = await OpenListAsync(there);
        Assert.Equal([done, open, confirmed], list.Ids);
        Assert.Equal(2, list.Doubts);

        // 止めも、外し方も同じ
        await AssertStoppedAsync(there, open, g.P1);
        await OkJsonAsync(await ActionRawAsync(there, confirmed, g.P2, "completion"));
        await AckAsync(there, a1, g.P1);
        Assert.Equal(new View("pending", Seen), await ViewAsync(there, g.P1, open));
        await OkJsonAsync(await ActionRawAsync(there, open, g.P1, "completion"));
        var after = await OpenListAsync(there);
        Assert.Empty(after.Ids);
        Assert.Equal(0, after.Doubts);
    }
}
