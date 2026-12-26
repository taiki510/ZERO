using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診の項目の設定（画面QS。#546。questionnaire-intake.md 7.1・17.19 の V-QS-10）の、口の側の権限。qa が書いた。
/// 左の列に出ないことの試験（画面）は、口を直接呼んだときに断ることの代わりにならない（PR #1218 のセキュリティ R1）。口は PR #933 で実装済みなので、Pending を付けない。
/// </summary>
public sealed class Issue546QuestionnaireItemPermissionTests : Issue546QuestionnaireTestBase
{
    private const string Items = "/api/admin/questionnaire-items";

    [Fact]
    [Trait("Req", "REQ-102-2")]
    public async Task VQS10_the_four_professions_other_than_the_administrator_are_refused_by_all_three_item_writes_and_nothing_is_written()
    {
        var w = await WorldAsync();
        var before = await FingerprintAsync(w.Tenant);
        var created = 0;
        JsonObject New() => new() { ["requestId"] = Guid.NewGuid().ToString(), ["code"] = $"item_try{++created}", ["name"] = $"架空の項目{created}", ["kind"] = "text", ["displayOrder"] = 10 };
        JsonObject Rename() => new() { ["name"] = "花粉症", ["displayOrder"] = 4, ["active"] = false, ["expectedRevision"] = 1 };

        foreach (var (who, browser) in new[] { ("医事職員", w.Clerk), ("医師", w.Physician), ("看護師", w.Nurse), ("管理栄養士", w.Dietitian) })
        {
            var responses = new[]
            {
                await browser.PostAsync(Items, New()),
                await browser.PostAsync($"{Items}/standard", new JsonObject()),
                await browser.SendAsync(HttpMethod.Put, $"{Items}/{w.Item["allergies"]}", Rename()),
            };
            Assert.All(responses, r => Assert.True(r.StatusCode == HttpStatusCode.Forbidden, $"{who}：{(int)r.StatusCode}"));
        }

        Assert.Equal(before, await FingerprintAsync(w.Tenant));
        Assert.Equal("アレルギー", (string)(await ScalarAdminAsync("SELECT name FROM reception.questionnaire_item WHERE id = @i AND active AND revision = 1", ("i", Guid.Parse(w.Item["allergies"]))))!);

        // 対：同じ本文は、管理者なら通る（403 が、本文の誤りや口の名前の誤りでないこと）
        Assert.Equal(HttpStatusCode.Created, (await w.Admin.PostAsync(Items, New())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Admin.PostAsync($"{Items}/standard", new JsonObject())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Admin.SendAsync(HttpMethod.Put, $"{Items}/{w.Item["allergies"]}", Rename())).StatusCode);
    }
}
