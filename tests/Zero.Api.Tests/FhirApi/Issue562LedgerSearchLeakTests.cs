using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 本体の検査の値・名前・単位・受付番号・符号が、継続管理の応答（台帳の検索を含む）と care の表に入らない（#562 の LM-4。実装者の試験）。
/// 台帳の読みは患者の鍵を URL に出さないため POST /enrollments/search だけなので、その口で見る。
/// マスタの名前と医師の目印は Issue562ZeroSourceTests.LM4_marked_… が受け持つ。
/// </summary>
[Trait("Issue", "562")]
public sealed class Issue562LedgerSearchLeakTests : Issue562ZeroTestBase
{
    [Fact]
    [Trait("Req", "LM-4")]
    [Trait("Hazard", "HZ-202")]
    public async Task Lab_values_names_units_accessions_and_codes_never_appear_in_the_ledger_search_the_task_or_the_care_tables()
    {
        var o = await OverdueSetupAsync();
        var c = o.C;
        await ExtractOkAsync(c);
        var task = (await OpenTaskAsync(c, c.N1))!.Value;
        await ImportOkAsync(c.S.Clerk, File([R("ACC-MEJIRUSHI", o.Order1, c.N1, c.Today, itemName: "メジルシ結果名", value: "97.53", unit: "mejirushi/L")]));
        await ExtractOkAsync(c);

        var bodies = new List<(string Where, string Text)>();
        foreach (var path in new[] { "/conditions", "/tasks?state=open", $"/tasks/{task}" })
        {
            var response = await c.S.Clerk.GetAsync(Care + path);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} が {(int)response.StatusCode}");
            bodies.Add((path, await response.Content.ReadAsStringAsync(Ct)));
        }

        var key = (string)(await ScalarAdminAsync("SELECT patient_key_system FROM care.task WHERE id = @i", ("i", task)))!;
        var search = await c.S.Clerk.PostAsync($"{Care}/enrollments/search", new JsonObject { ["patientKey"] = new JsonObject { ["system"] = key, ["value"] = c.N1 } });
        var ledger = await search.Content.ReadAsStringAsync(Ct);
        Assert.True(search.StatusCode == HttpStatusCode.OK, $"台帳の検索が {(int)search.StatusCode}");
        Assert.Contains("diabetes", ledger, StringComparison.Ordinal); // 対照：台帳の行が返っている
        bodies.Add(("/enrollments/search", ledger));
        var tables = ((string)(await ScalarAdminAsync("SELECT string_agg(tablename, ',') FROM pg_tables WHERE schemaname = 'care' AND tablename NOT LIKE '\\_\\_%'"))!).Split(',');
        foreach (var table in tables) bodies.Add(($"care.{table}", await ValueColumnsTextAsync($"care.{table}", "true")));

        Assert.Contains(o.Order1, bodies.Single(b => b.Where == "care.task_trigger").Text, StringComparison.Ordinal); // 対照：指示の参照は入っている
        foreach (var (where, text) in bodies)
            foreach (var mark in new[] { "メジルシ", "ACC-MEJIRUSHI", "mejirushi", "97.53", Hba1c, Fpg })
                Assert.False(text.Contains(mark, StringComparison.OrdinalIgnoreCase), $"{where} に、検査の中身 {mark} が出ている");
    }
}
