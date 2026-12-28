using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 設定の画面（#550 の E2c）のために直した様式の口：一覧の「版を作った時刻」と、作成の送り直しで様式の名前も照らすこと
/// （docs/specs/documents.md 7.2・29節）。実装者が書いた。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550TemplateSettingsApiTests : Issue550Base
{
    private static JsonNode TemplateIn(JsonNode list, string id) => list["templates"]!.AsArray().Single(t => (string)t!["templateId"]! == id)!;

    [Fact]
    [Trait("Req", "REQ-330")]
    public async Task DOC22_the_template_list_shows_when_the_current_version_was_made()
    {
        var q = await QSetupAsync();
        var made = await ReadAsync(await q.V.Admin.PostAsync(Templates, TemplateBody("care_plan", "架空の様式", CareFields(q))));
        var id = (string)made["templateId"]!;
        async Task<DateTimeOffset> SavedAsync(string version) => await ScalarAdminAsync("SELECT created_at FROM documents.template_version WHERE id = @v", ("v", Guid.Parse(version))) switch
        {
            DateTime at => new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)),
            DateTimeOffset at => at,
            var other => throw new InvalidOperationException($"時刻でない：{other}"),
        };

        var first = (DateTimeOffset)TemplateIn(await ReadAsync(await q.V.Admin.GetAsync(Templates)), id)["versionCreatedAt"]!;
        Assert.Equal(await SavedAsync((string)made["versionId"]!), first);

        var added = await ReadAsync(await q.V.Admin.PostAsync($"{Templates}/{id}/versions", TemplateVersionBody(1, "改定", CareFields(q))));
        var after = TemplateIn(await ReadAsync(await q.V.Admin.GetAsync(Templates)), id);

        Assert.Equal(2, (int)after["versionNumber"]!);
        Assert.Equal(await SavedAsync((string)added["versionId"]!), (DateTimeOffset)after["versionCreatedAt"]!);
        Assert.True((DateTimeOffset)after["versionCreatedAt"]! > first, "版を足したのに、前の版の時刻のまま");
    }

    /// <summary>応答が届かなかった後に名前だけ直して同じ requestId で送ると、直した名前は残らない。200 を返すと、残っていない名前が保存されたと読まれる。</summary>
    [Fact]
    [Trait("Req", "REQ-330")]
    public async Task DOC23_reusing_the_request_of_a_new_template_with_another_name_is_a_409_and_the_first_name_stays()
    {
        var q = await QSetupAsync();
        var request = Guid.NewGuid();
        var id = (string)(await ReadAsync(await q.V.Admin.PostAsync(Templates, TemplateBody("care_plan", "架空の様式", CareFields(q), request))))["templateId"]!;

        // TemplateBody は紙の題にも名前を入れる。題の違いで断られないよう、様式の名前だけを変える
        var renamed = TemplateBody("care_plan", "架空の様式", CareFields(q), request);
        renamed["name"] = "架空の様式（直した名前）";
        await FailAsync(await q.V.Admin.PostAsync(Templates, renamed), HttpStatusCode.Conflict, "request-id-reused");

        var list = await ReadAsync(await q.V.Admin.GetAsync(Templates));
        Assert.Equal("架空の様式", (string)TemplateIn(list, id)["name"]!);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.template WHERE tenant_id = @t", ("t", q.Tenant)));
    }

    /// <summary>作った後に名前を直した様式へ、遅れて届いた元の作成の送り直しは、正しい送り直しなので今までどおり 200（断ると、できた様式を「できていない」と読まれる）。</summary>
    [Fact]
    [Trait("Req", "REQ-330")]
    public async Task DOC23_the_resent_request_of_a_new_template_still_answers_200_after_the_name_was_changed()
    {
        var q = await QSetupAsync();
        var request = Guid.NewGuid();
        var id = (string)(await ReadAsync(await q.V.Admin.PostAsync(Templates, TemplateBody("care_plan", "架空の様式", CareFields(q), request))))["templateId"]!;
        using (var renamed = await q.V.Admin.SendAsync(HttpMethod.Patch, $"{Templates}/{id}", new JsonObject { ["expectedRevision"] = 1, ["name"] = "架空の様式（新しい名前）" }))
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);

        using var again = await q.V.Admin.PostAsync(Templates, TemplateBody("care_plan", "架空の様式", CareFields(q), request));

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(id, (string)(await ReadAsync(again))["templateId"]!);
        Assert.Equal("架空の様式（新しい名前）", (string)TemplateIn(await ReadAsync(await q.V.Admin.GetAsync(Templates)), id)["name"]!);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.template WHERE tenant_id = @t", ("t", q.Tenant)));
    }
}
