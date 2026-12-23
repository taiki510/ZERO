using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 下見の、受入試験の外で実装が決めたこと（#543・#1039。実装者が書いた）：画面に符号を出さないための表示名（<c>unitLabel</c>・<c>usageName</c>）と、
/// 下見の閲覧の記録の種類が受付の日で分かれること（今日の受付か、そうでないか）。架空の値だけを使う。
/// </summary>
public sealed class Issue543PreviewDetailTests : Issue543ScreenBase
{
    [Fact]
    [Trait("Issue", "543")]
    public async Task The_preview_returns_the_unit_and_usage_names_of_the_master_version_so_that_no_code_is_shown_to_staff()
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
        await FinalizedNgAsync(r);

        var preview = await PreviewOkAsync(r.S.Clerk, r.EncounterId);

        var drugs = preview["drugs"]!.AsArray();
        Assert.NotEmpty(drugs);
        foreach (var drug in drugs)
        {
            var row = await RowsAdminAsync("""
                SELECT u.unit_label, g.name AS usage_name
                FROM orders.prescription_version v
                JOIN orders.prescription_line l ON l.tenant_id = v.tenant_id AND l.content_id = v.content_id AND l.line_no = @n
                JOIN orders.drug_unit u ON u.release_id = l.drug_release_id AND u.drug_code = l.drug_code AND u.unit_code = @u
                JOIN orders.usage g ON g.release_id = l.usage_release_id AND g.code = l.usage_code
                WHERE v.id = @v
                """, ("v", Guid.Parse((string)drug!["versionId"]!)), ("n", (short)(int)drug["lineNo"]!), ("u", (string)drug["unit"]!));
            var expected = Assert.Single(row);
            Assert.Equal((string)expected["unit_label"]!, (string?)drug["unitLabel"]);
            Assert.Equal((string)expected["usage_name"]!, (string?)drug["usageName"]);
            Assert.NotEqual((string?)drug["unit"], (string?)drug["unitLabel"]); // 符号のままでない
        }
    }

    [Theory]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-702-1")]
    [Trait("Req", "REQ-702-3")]
    [InlineData(true, "patient.viewed_without_appointment")]
    [InlineData(false, "patient.viewed")]
    public async Task With_the_default_setting_the_preview_leaves_one_view_record_whose_kind_follows_the_day_of_the_encounter(bool past, string action)
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
        if (past)
            Assert.Equal(1, await ExecAdminAsync("UPDATE reception.encounter SET service_date = service_date - 30 WHERE id = @e", ("e", Guid.Parse(r.EncounterId))));
        var before = await ViewsAsync(r);

        await PreviewOkAsync(r.S.Clerk, r.EncounterId);

        var added = (await ViewsAsync(r)).Skip(before.Count).ToList();
        Assert.Equal([$"{action}:succeeded:encounter:{r.EncounterId}"], added);
    }

    private async Task<List<string>> ViewsAsync(Ready543 r) =>
        (await RowsAdminAsync("""
            SELECT action || ':' || outcome || ':' || target_type || ':' || target_id AS v FROM audit.audit_entry
            WHERE tenant_id = @t AND patient_id = @p AND action LIKE 'patient.viewed%' ORDER BY chain_seq
            """, ("t", r.S.Tenant.Id), ("p", Guid.Parse(r.PatientId)))).Select(x => (string)x["v"]!).ToList();
}
