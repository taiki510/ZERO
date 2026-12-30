using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 設定の画面（#550 の E2c）のために直した様式の口：一覧の「版を作った時刻」と、作成の送り直しで様式の名前も照らすこと。
/// 管理者が欄を直した後の、前回の計画の写し（docs/specs/documents.md 6.4・7.2・29節）。実装者が書いた。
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

    /// <summary>
    /// 管理者が欄の名前だけ・役割だけ・選んだ選択肢の言葉だけを直した次の版へは、前回の中身を写さず、写さなかった欄を返す。
    /// 符号と種類は同じなので、照らさないと「食事の目標」の文が「運動の目標」の欄に入る。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-584")]
    public async Task DOC09_HZ584_a_field_whose_name_role_or_chosen_wording_was_changed_by_the_administrator_is_not_copied_and_is_told()
    {
        var w = await WorldAsync();
        var plan = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Text("behavior", "間食は1日1回まで"));
        var source = await FinalizeDocAsync(w.Doctor, plan);

        // 名前だけ（behavior）・役割だけ（guidance。どちらも写せる役割）・選んだ「食事」の言葉だけ（focus）を、1つずつ変える。goal は変えない
        await NextTemplateAsync(w, 1, fields =>
        {
            One(fields, "behavior")["label"] = "運動の目標";
            One(fields, "guidance")["role"] = "behavior_goal";
            Choice(fields, "focus", "diet")["label"] = "飲酒";
        });
        var doc = await SaveDocAsync(w.Doctor, (await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care)).Text("behavior", "今回の運動の目標"));

        var json = await ReadAsync(await CopyRawAsync(w.Doctor, doc, source, ["goal", "behavior", "guidance", "focus"], "behavior"));

        Assert.Equal(["behavior", "focus", "guidance"], json["notCopied"]!.AsArray().Select(k => (string)k!).Order(StringComparer.Ordinal));
        var after = await LoadAsync(doc.Id);
        Assert.Equal(("架空の目標甲", "今回の運動の目標", ""), ((string)after["goal"]["text"]!, (string)after["behavior"]["text"]!, (string?)after["guidance"]["text"] ?? ""));
        Assert.Empty(after["focus"]["selected"]!.AsArray());
        Assert.Equal(source, (string?)(await DraftFieldAsync(doc, "goal"))["copied_from_version_id"]);
        foreach (var key in new[] { "behavior", "guidance", "focus" }) Assert.Null((string?)(await DraftFieldAsync(doc, key))["copied_from_version_id"]);

        // 1つも写せなければ、下書きは変わらない
        var none = await ReadAsync(await CopyRawAsync(w.Doctor, after, source, ["behavior", "guidance", "focus"], "behavior"));
        Assert.Equal(after.Revision, (int)none["revision"]!);
        Assert.Equal(3, none["notCopied"]!.AsArray().Count);
        Assert.Equal("今回の運動の目標", (string)(await LoadAsync(doc.Id))["behavior"]["text"]!);
    }

    /// <summary>意味の変わらない直し（並べ替え・必須・選んでいない選択肢の言葉）の後は、今までどおり写せる。</summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC09_a_new_template_version_with_the_same_names_roles_and_chosen_wording_still_takes_the_previous_plan()
    {
        var w = await WorldAsync();
        var (_, source) = await FinalPlanAsync(w);
        await NextTemplateAsync(w, 1, fields =>
        {
            One(fields, "guidance")["required"] = true;
            Choice(fields, "focus", "exercise")["label"] = "体を動かすこと";
            var goal = One(fields, "goal");
            fields.Remove(goal);
            fields.Insert(1, goal);
        });
        var doc = await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care);

        var json = await ReadAsync(await CopyRawAsync(w.Doctor, doc, source, ["goal", "guidance", "focus"]));

        Assert.Empty(json["notCopied"]!.AsArray());
        var after = await LoadAsync(doc.Id);
        Assert.Equal(("架空の目標甲", "架空の指導甲"), ((string)after["goal"]["text"]!, (string)after["guidance"]["text"]!));
        Assert.Equal(["diet"], after["focus"]["selected"]!.AsArray().Select(k => (string)k!));
    }

    private static JsonObject One(List<JsonObject> fields, string key) => fields.Single(f => (string)f["fieldKey"]! == key);

    private static JsonObject Choice(List<JsonObject> fields, string key, string choice) =>
        One(fields, key)["choices"]!.AsArray().Select(c => c!.AsObject()).Single(c => (string)c["choiceKey"]! == choice);

    /// <summary>療養計画書の様式を直して、次の版にする（管理者）。</summary>
    private static async Task NextTemplateAsync(World w, int expected, Action<List<JsonObject>> edit)
    {
        var fields = CareFields(w.Q).ToList();
        edit(fields);
        await ReadAsync(await w.Admin.PostAsync($"{Templates}/{w.Care}/versions", TemplateVersionBody(expected, "架空の療養計画書", fields)));
    }
}
