using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 文書を書く画面（#550 の E2a）の PR #1318 の最初のレビューの必須の指摘を守る、サーバーの側の試験（docs/specs/documents.md 6.4・20.5）：
/// 写した選択の欄が写したままかどうか（コード M1・臨床安全 S1）と、検査会社から届いた文字のままの差し込み（コード M2・臨床安全 S2）。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550WriteScreenFixTests : Issue550Base
{
    private const string Unchanged = "copiedUnchanged";

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-593")]
    public async Task DOC09_HZ593_a_copied_choice_field_tells_whether_it_is_still_as_copied_even_when_the_choices_were_reordered_and_until_it_is_finalized()
    {
        var w = await WorldAsync();
        var source = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Select("focus", "diet", "drug")));

        // 写す元の版の後に、様式の選択肢の並びが変わる（番号が変わり、符号は同じ）
        var reordered = CareFields(w.Q);
        With(reordered.Single(f => (string)f["fieldKey"]! == "focus"), ("choices", Choices(("exercise", "運動"), ("drug", "服薬"), ("diet", "食事"))));
        await ReadAsync(await w.Admin.PostAsync($"{Templates}/{w.Care}/versions", TemplateVersionBody(1, "架空の療養計画書（改定）", reordered)));

        async Task<(bool? Focus, bool? Goal)> ReadUnchangedAsync(Doc of)
        {
            var draft = (await GetDocAsync(w.Doctor, of))["draft"]!;
            Assert.False(FieldIn(draft, "main_disease").ContainsKey(Unchanged), "写していない欄に、写したままかどうかが付いた");
            return ((bool?)FieldIn(draft, "focus")[Unchanged], (bool?)FieldIn(draft, "goal")[Unchanged]);
        }

        var doc = await CopiedDraftAsync(w, source, keys: ["goal", "focus"]);
        Assert.Equal((true, true), await ReadUnchangedAsync(doc));

        // 選択を1つ足す・1つ外す・全部外すのどれも「直した」。文の欄は変わらない
        foreach (var changed in new string[][] { ["diet", "drug", "exercise"], ["diet"], [] })
        {
            doc = await SaveDocAsync(w.Doctor, (await LoadAsync(doc.Id)).Select("focus", changed));
            Assert.Equal((false, true), await ReadUnchangedAsync(doc));
        }

        // 元の選択に戻すと、写したまま。確定した版でも同じに読める
        doc = await SaveDocAsync(w.Doctor, (await LoadAsync(doc.Id)).Select("focus", "drug", "diet").Text("goal", "架空の今回の目標"));
        Assert.Equal((true, false), await ReadUnchangedAsync(doc));
        var version = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, (await LoadAsync(doc.Id)).Select("main_disease", "htn")));
        var final = VersionIn(await GetVersionAsync(w.Doctor, doc, version), version);
        Assert.Equal((true, false), ((bool?)FieldIn(final, "focus")[Unchanged], (bool?)FieldIn(final, "goal")[Unchanged]));
    }

    /// <summary>値の種類が「文字」の検査結果（lab-results-import.md 4節の T。全角も届いたとおりに保存される）を取り込み、P1 に結び付け、医師A が確認する。</summary>
    private async Task<string> ReviewedTextLabAsync(World w, string accession, string hba1c, string fpg)
    {
        var day = Yesterday(w.Q.C);
        string Row(string item, string name, string value, string unit) =>
            R(accession, "", "", w.Today, item: item, itemName: name, kind: "T", value: value, unit: unit, low: "", high: "", reported: day, collected: day);
        await ImportOkAsync(w.Clerk, Batch([Row("HBA1C", "HbA1c", hba1c, "%"), Row("FPG", "空腹時血糖", fpg, "mg/dL")]));
        var report = await ReportIdAsync(w.Q.C, accession);
        AssertSuccess(await LinkSeeingUnlinksAsync(w.Clerk, report, w.P1, await DemographicsVersionOfAsync(w.Clerk, w.P1), reviewer: w.Q.C.S.PhysicianStaff.StaffId));
        await ReviewCurrentOkAsync(w.Doctor, report, w.P1);
        return report;
    }

    /// <summary>画面が、届いた文字のまま送り返すこと（draftInput.ts）の前提：文字を直して送ると、別の値になるか、下書き全体が断られる。</summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-587")]
    [Trait("Hazard", "HZ-597")]
    public async Task DOC08_HZ587_a_lab_value_that_arrived_in_full_width_stays_inserted_with_its_date_while_other_fields_are_saved_and_finalized()
    {
        const string below = "＜０．５";
        const string negative = "（－）";
        var w = await WorldAsync();
        var report = await ReviewedTextLabAsync(w, "ZEN-1", below, negative);
        var doc = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", await LabAsync(report)).Source("fpg", await LabAsync(report, "FPG")));

        void Check(JsonNode content)
        {
            foreach (var (key, value) in new[] { ("hba1c", below), ("fpg", negative) })
            {
                var field = FieldIn(content, key);
                Assert.Equal(("inserted", value, null), ((string?)field["origin"], (string?)field["value"], (string?)field["valueDate"]));
                Assert.Equal(DaysFrom(w.Today, -1), (string?)field["source"]!["collectedOn"]);
            }
        }

        Check((await GetDocAsync(w.Doctor, doc))["draft"]!);

        // 欄には触らず、ほかの欄だけを保存する（LoadAsync は、保存されている文字のまま送り返す）
        doc = await SaveDocAsync(w.Doctor, doc.Text("goal", "架空の後から書いた目標"));
        Check((await GetDocAsync(w.Doctor, doc))["draft"]!);

        // 文字を直して送ると：通る形なら日付のない「手で直した」値になり、通らない形なら、ほかの欄も含めて何も保存されない
        await RefusedAsync(w, doc, 0, HttpStatusCode.BadRequest, "value-invalid", async () => await SaveRawAsync(w.Doctor, (await LoadAsync(doc.Id)).Value("fpg", "(-)").Text("goal", "架空の残らない目標")));
        doc = await SaveDocAsync(w.Doctor, (await LoadAsync(doc.Id)).Value("hba1c", "<0.5"));
        Assert.Equal("edited", (string?)FieldIn((await GetDocAsync(w.Doctor, doc))["draft"]!, "hba1c")["origin"]);

        doc = await SaveDocAsync(w.Doctor, doc.Value("hba1c", below));
        var version = await FinalizeDocAsync(w.Doctor, doc);
        Check(VersionIn(await GetVersionAsync(w.Doctor, doc, version), version));
    }
}
