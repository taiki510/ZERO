using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 「次回の目安」（#561、リスクA）：作業の詳細で、いまの目安を読む・出す範囲（#561 の【画面の設計】第1版 1節。PR #1175 のセキュリティ R1）。
/// 開いた作業と、登録が有効な患者の閉じた作業では読む。登録を終えた患者の閉じた作業では、連携元に読みを送らず、値も返さない。
/// 実際の標準の読み（FhirApi）を通し、送った読みと監査の行で見る。実装より先に、実装者とは独立に qa が書いた（実装前の受入テスト）。土台と推測は <see cref="Issue561ZeroTestBase"/>。
/// </summary>
[Trait("Issue", "561")]
public sealed class Issue561GuideScopeTests : Issue561ZeroTestBase
{
    private const string GuidesSearched = "fhir.follow_up_requests_searched";
    private static readonly string[] Values = ["state", "overdue", "baseDate", "targetDate", "category", "latestVisitAfterBase"];

    private sealed record Opened(Zc C, Pat P, Guid Task);

    /// <summary>目安を過ぎた患者1人の、開いた受診中断の作業。</summary>
    private async Task<Opened> OpenedAsync()
    {
        var c = await ZeroAsync();
        await UseGuideAsync(c);
        var p = await PatAsync(c, 1);
        await GuideAtAsync(c, p, -60, -20);
        await ExtractOkAsync(c.S.Clerk);
        return new Opened(c, p, (await OpenTaskAsync(c, p))!.Value);
    }

    private static async Task SendOkAsync(Browser browser, string path, JsonObject body)
    {
        var response = await browser.PostAsync($"{Care}/{path}", body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
    }

    private async Task CloseAsync(Opened x, string how)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var detail = await TaskDetailAsync(x.C.S.Physician, x.Task);
        var body = new JsonObject { ["patientKey"] = CareKey(x.P.Number), ["expectedVersion"] = (int)detail["version"]!, ["note"] = "架空のメモ" };
        body[how == "cancel" ? "reason" : "outcome"] = "other";
        await SendOkAsync(x.C.S.Physician, $"tasks/{x.Task}/{how}", body);
    }

    private async Task EndAsync(Opened x)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var enrollment = (await TaskDetailAsync(x.C.S.Physician, x.Task))["enrollment"]!;
        await SendOkAsync(x.C.S.Physician, $"enrollments/{(string)enrollment["enrollmentId"]!}/end",
            new JsonObject { ["patientKey"] = CareKey(x.P.Number), ["expectedVersion"] = (int)enrollment["version"]!, ["reason"] = "transferred", ["note"] = "架空のメモ" });
    }

    private Task<long> AuditsAsync(Opened x) => CountAuditAsync(x.C.S.Tenant, GuidesSearched, null);

    /// <summary>読まない側：読みを送らず、監査も増えず、理由だけを返し、値は項目ごと null。本文の生の文字にも、目安の日と受診の日が目安の欄として出ない。</summary>
    private async Task AssertNotReadAsync(Opened x, Browser browser, string label)
    {
        var before = await AuditsAsync(x);
        Spy.Clear();
        var detail = await TaskDetailAsync(browser, x.Task);
        Assert.False(Spy.Requests.Any(IsGuideRead), $"{label}：目安の読みを連携元に送った");
        Assert.True(await AuditsAsync(x) == before, $"{label}：目安の検索の監査が増えた");
        var guide = detail["nextVisitGuide"] as JsonObject;
        Assert.True(guide is not null, $"{label}：項目 nextVisitGuide がない（読まない理由を出せない）");
        Assert.False((bool)guide!["readable"]!, label);
        Assert.True((string?)guide["unreadableReason"] == "enrollment-ended", $"{label}：理由が {(string?)guide["unreadableReason"]}");
        foreach (var field in Values) Assert.True(guide.ContainsKey(field) && guide[field] is null, $"{label}：{field} が null でない（か、項目がない）");
    }

    private async Task AssertReadAsync(Opened x, Browser browser, string label)
    {
        var before = await AuditsAsync(x);
        Spy.Clear();
        var guide = (await TaskDetailAsync(browser, x.Task))["nextVisitGuide"]!;
        Assert.True((bool)guide["readable"]!, $"{label}：読めない（{(string?)guide["unreadableReason"]}）");
        Assert.Equal(("unbooked", D(x.C.Day(-20))), ((string?)guide["state"], (string?)guide["targetDate"]));
        Assert.Single(Spy.Requests, IsGuideRead);
        Assert.True(await AuditsAsync(x) == before + 1, $"{label}：読んだのに、監査が1件増えていない");
    }

    /// <summary>1節の表の4行（開いている・閉じた × 登録が有効・終えた）。どの職種でも同じ。</summary>
    [Theory]
    [InlineData("close")]
    [InlineData("cancel")]
    [Trait("Req", "NB-4")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-301")]
    [Trait("Status", "Pending")]
    public async Task The_guide_is_read_for_every_open_task_and_for_a_closed_one_only_while_the_enrollment_is_active(string how)
    {
        var ending = await OpenedAsync();
        await AssertReadAsync(ending, ending.C.S.Clerk, "開いている・有効");
        await EndAsync(ending);
        await AssertReadAsync(ending, ending.C.S.Clerk, "開いている・終えた"); // 開いた作業は残り、これから電話する
        await CloseAsync(ending, how);
        await AssertNotReadAsync(ending, ending.C.S.Clerk, "閉じた・終えた");
        var (dietitian, _) = await RoleAsync(ending.C.S, Role.Dietitian, 45);
        await AssertNotReadAsync(ending, dietitian, "閉じた・終えた（管理栄養士）");
        await AssertNotReadAsync(ending, ending.C.S.Physician, "閉じた・終えた（医師）");
    }

    /// <summary>閉じた・有効では読み、その後に登録を終えると、同じ作業でも読まなくなる。</summary>
    [Fact]
    [Trait("Req", "NB-4")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-301")]
    [Trait("Status", "Pending")]
    public async Task A_closed_task_stops_showing_the_guide_when_the_enrollment_ends_later()
    {
        var x = await OpenedAsync();
        await CloseAsync(x, "close");
        await AssertReadAsync(x, x.C.S.Clerk, "閉じた・有効");
        await EndAsync(x);
        await AssertNotReadAsync(x, x.C.S.Clerk, "閉じた・終えた");
    }

    /// <summary>読まない理由は、ほかの理由より先に決まる（条件を使っていない・設定が読めない・連携元が読めない・死亡）。</summary>
    [Theory]
    [InlineData("使っていない")]
    [InlineData("設定が読めない")]
    [InlineData("連携元が止まっている")]
    [InlineData("死亡")]
    [Trait("Req", "NB-4")]
    [Trait("Req", "REQ-701")]
    [Trait("Status", "Pending")]
    public async Task The_ended_enrollment_is_the_reason_whatever_else_is_wrong(string scene)
    {
        var x = await OpenedAsync();
        await EndAsync(x);
        await CloseAsync(x, "close");
        switch (scene)
        {
            case "使っていない":
                await UseGuideAsync(x.C, null);
                break;
            case "設定が読めない":
                Assert.Equal(1, await CountAsync("WITH u AS (UPDATE care.setting SET value = '{\"days\": 99999}'::jsonb WHERE tenant_id = @t AND key = @k RETURNING 1) SELECT count(*) FROM u",
                    ("t", x.C.S.Tenant.Id), ("k", GuideDays)));
                break;
            case "連携元が止まっている":
                Spy.Fail = _ => true;
                break;
            default:
                Spy.Rewrite = (request, entry) =>
                {
                    if (request.ResourceType != "Patient") return;
                    var direct = entry["resource"] as JsonObject;
                    var found = (string?)direct?["resourceType"] == "Patient" ? [direct!] : ((entry["resource"]?["entry"] as JsonArray) ?? []).Select(e => e!["resource"]!.AsObject()).ToList();
                    foreach (var patient in found) patient["deceasedBoolean"] = true;
                };
                break;
        }

        await AssertNotReadAsync(x, x.C.S.Clerk, scene);
    }

    /// <summary>一度終えて登録し直した患者：前の登録の閉じた作業の詳細は、その作業の登録（終えた）で決まる。別の新しい登録が有効でも、前の作業からは読まない。新しい登録の作業では読む。</summary>
    [Fact]
    [Trait("Req", "NB-4")]
    [Trait("Req", "REQ-701")]
    [Trait("Status", "Pending")]
    public async Task A_closed_task_of_an_ended_enrollment_stays_hidden_after_the_patient_is_enrolled_again()
    {
        var x = await OpenedAsync();
        await CloseAsync(x, "close");
        await EndAsync(x);
        Clock.Advance(TimeSpan.FromSeconds(1));
        await EnrollAsync(x.C.S.Physician, x.P);
        await ExtractOkAsync(x.C.S.Clerk);
        var second = new Opened(x.C, x.P, (await OpenTaskAsync(x.C, x.P))!.Value);
        Assert.NotEqual(x.Task, second.Task);
        await AssertReadAsync(second, x.C.S.Clerk, "新しい登録の開いた作業");
        await AssertNotReadAsync(x, x.C.S.Clerk, "前の登録の閉じた作業");
    }
}
