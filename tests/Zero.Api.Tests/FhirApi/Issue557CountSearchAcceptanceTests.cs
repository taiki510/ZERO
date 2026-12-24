using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.CareSupport.EnrollmentSteps;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 標準の読みの口に足す、件数だけの患者の検索（#557、ADR-0062、docs/specs/care-enrollment.md 5節。EN-13・EN-8）の受入試験。
/// 推測した点：束に入れた件数の検索は、束全体の 400 か、その entry の 400 のどちらか（設計メモは「受け付けない」とだけ書く）。
/// metadata の引数の名前は CapabilityStatement の rest[0].resource[type=Patient].searchParam[].name。
/// </summary>
[Trait("Issue", "557")]
[Trait("Req", "EN-13")]
[Trait("Status", "Pending")]
public sealed class Issue557CountSearchAcceptanceTests : Issue557ZeroTestBase
{
    private const string Kana = "カクウ　タロウ";
    private const string Birth = "1980-04-02";

    private static readonly (string, string) CountOnly = P("_summary", "count");

    private static Task<FhirResult> CountAsync(Browser browser, params (string Name, string Value)[] parameters) =>
        FhirAsync(browser, "Patient", null, [.. parameters, CountOnly]);

    private static void AssertTotal(int expected, FhirResult result)
    {
        Assert.True(result.Status == 200, $"{result.Status}：{result.Json}");
        Assert.Equal(["resourceType", "total", "type"], result.Node.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal)); // entry も link も出さない
        Assert.Equal("Bundle", (string?)result.Node["resourceType"]);
        Assert.Equal("searchset", (string?)result.Node["type"]);
        Assert.Equal(expected, (int?)result.Node["total"]);
    }

    [Fact]
    [Trait("Req", "EN-8")]
    public async Task EN13_EN8_count_search_returns_only_the_total_of_the_current_versions_in_this_tenant()
    {
        var a = await ClinicAsync();
        var b = await ClinicAsync(TenantB, "架空第二クリニック", "b");
        await RegisterPersonAsync(a.Clerk, "架空　太郎", Kana, Birth);
        await RegisterPersonAsync(a.Clerk, "別人　一", "カクウタロウ", "1990-01-15");
        await RegisterPersonAsync(a.Clerk, "別人　二", "ベツジン　ニ", Birth);
        var corrected = await RegisterPersonAsync(a.Clerk, "別人　三", Kana, Birth);
        await CorrectFieldAsync(a.Clerk, corrected, "nameKana", "ベツジン　サン");
        await RegisterPersonAsync(b.Clerk, "別人　四", Kana, Birth);

        AssertTotal(2, await CountAsync(a.Nurse, P("phonetic", Kana)));
        AssertTotal(2, await CountAsync(a.Nurse, P("phonetic", "カクウタロウ"))); // 空白の有無を区別しない
        AssertTotal(3, await CountAsync(a.Nurse, P("birthdate", Birth)));
        AssertTotal(1, await CountAsync(a.Nurse, P("phonetic", Kana), P("birthdate", Birth)));
        AssertTotal(0, await CountAsync(a.Nurse, P("phonetic", "カクウ"))); // 読みの一部だけでは当たらない
        AssertTotal(0, await CountAsync(a.Nurse, P("birthdate", "2001-01-01")));
        AssertTotal(1, await CountAsync(b.Nurse, P("phonetic", Kana)));
    }

    [Fact]
    public async Task EN13_searches_that_are_not_count_only_or_have_unknown_combinations_are_400()
    {
        var c = await ClinicAsync();
        var p = await RegisterPersonAsync(c.Clerk, "架空　太郎", Kana, Birth);
        AssertTotal(1, await CountAsync(c.Nurse, P("phonetic", Kana))); // 対照：受ける形なら数える
        var identifier = P("identifier", $"{PatientNumberSystem}|{p.Number}");
        (string, string)[][] refused =
        [
            [P("phonetic", Kana)],
            [P("birthdate", Birth)],
            [P("phonetic", Kana), P("birthdate", Birth)],
            [P("phonetic", Kana), P("_summary", "true")],
            [P("phonetic", Kana), P("_summary", "false")],
            [P("phonetic", Kana), CountOnly, CountOnly],
            [CountOnly],
            [identifier, CountOnly],
            [identifier, P("phonetic", Kana), CountOnly],
            [identifier, P("birthdate", Birth), CountOnly],
            [P("name", Kana), CountOnly],
            [P("phonetic", Kana), P("phonetic", Kana), CountOnly],
            [P("birthdate", Birth), P("birthdate", Birth), CountOnly],
            [P("birthdate", "ge" + Birth), CountOnly],
            [P("birthdate", "1980"), CountOnly],
            [P("birthdate", "1980-04"), CountOnly],
            [P("birthdate", "1980-02-30"), CountOnly],
            [P("birthdate", ""), CountOnly],
            [P("phonetic", $"{Kana},カクウ　ジロウ"), CountOnly],
            [P("phonetic", Kana), P("gender", "male"), CountOnly],
        ];
        for (var i = 0; i < refused.Length; i++)
        {
            var result = await FhirAsync(c.Nurse, "Patient", null, refused[i]);
            Assert.True(result.Status == 400, $"{i + 1} 番目の組（{string.Join('&', refused[i].Select(x => x.Item1))}）が {result.Status}：{result.Json}");
            Assert.Equal("invalid", result.IssueCode);
            Assert.DoesNotContain(Strings(result.Node), s => s.Contains("カクウ", StringComparison.Ordinal) || s.Contains(Birth, StringComparison.Ordinal));
        }

        // ほかの種類の検索に付けた _summary も 400（件数だけの読みが、患者のほかへ広がらない）
        foreach (var type in new[] { "Appointment", "Encounter" })
            Assert.Equal(400, (await FhirAsync(c.Nurse, type, null, P("patient", p.Id), CountOnly)).Status);
        Assert.Single((await PatientByNumberAsync(c.Nurse, p.Number)).Resources); // 対照：今までの番号の検索は変わらない
    }

    /// <summary>「数えられない」を0件と返すと、「似た患者がいない」に見える（5節）。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("　")]
    [InlineData("ｶｸｳ ﾀﾛｳ")]
    [InlineData("かくう　たろう")]
    [InlineData("架空　太郎")]
    [InlineData("KAKUU TARO")]
    [Trait("Hazard", "HZ-215")]
    public async Task EN13_a_phonetic_value_without_a_reading_key_is_400_not_zero_and_the_message_does_not_repeat_it(string value)
    {
        var c = await ClinicAsync();
        await RegisterPersonAsync(c.Clerk, "架空　太郎", Kana, Birth);

        AssertTotal(1, await CountAsync(c.Nurse, P("phonetic", Kana))); // 対照：鍵を作れる読みなら数える
        var result = await CountAsync(c.Nurse, P("phonetic", value));

        Assert.Equal(400, result.Status);
        Assert.Null(result.Node["total"]);
        if (!string.IsNullOrWhiteSpace(value)) Assert.DoesNotContain(Strings(result.Node), s => s.Contains(value, StringComparison.Ordinal));
        AssertLogsDoNotContain(string.IsNullOrWhiteSpace(value) ? Kana : value);
    }

    [Fact]
    public async Task EN13_count_search_is_audited_without_values_and_shares_the_correlation_id_with_the_lookup()
    {
        var c = await ClinicAsync();
        var p = await RegisterPersonAsync(c.Clerk, "架空　太郎", "カクウ　ソウカン", "1957-08-29");
        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(p));

        var counted = await CountAuditAsync(c.Tenant, "fhir.patient_counted", null, "succeeded");
        Assert.Equal(3, counted); // 読み・生年月日・両方の3回（6.1）
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'fhir.patient_counted' AND patient_id IS NOT NULL", ("t", c.Tenant.Id)));
        // 件数の検索 → 同じ要求の確かめの監査 → 確かめの行（9節の残る危険のたどり方）
        Assert.Equal(3, await CountAsync("""
            SELECT count(*) FROM audit.audit_entry f JOIN audit.audit_entry l ON l.tenant_id = f.tenant_id AND l.correlation_id = f.correlation_id
              AND l.action = 'care.source_patient_looked_up' AND l.target_id = @i
            WHERE f.tenant_id = @t AND f.action = 'fhir.patient_counted' AND f.correlation_id IS NOT NULL
            """, ("t", c.Tenant.Id), ("i", IdOf(lookup))));
        foreach (var fragment in new[] { "ソウカン", "1957-08-29" })
        {
            Assert.False(await AuditRowsContainAsync(c.Tenant, fragment));
            AssertLogsDoNotContain(fragment);
        }
    }

    [Fact]
    public async Task EN13_batch_does_not_accept_a_count_search()
    {
        var c = await ClinicAsync();
        var p = await RegisterPersonAsync(c.Clerk, "架空　太郎", Kana, Birth);
        AssertTotal(1, await CountAsync(c.Nurse, P("phonetic", Kana))); // 対照：束でなければ数える
        var result = await BatchAsync(c.Nurse, PatientByNumberEntry(p.Number), new BatchEntry("Patient", null, [P("phonetic", Kana), CountOnly]));

        if (result.Status == 200) Assert.Equal(400, result.Entries[1].Status);
        else Assert.Equal(400, result.Status);
        Assert.Equal(1, await CountAuditAsync(c.Tenant, "fhir.patient_counted", null, "succeeded")); // 対照の1件だけ
    }

    [Fact]
    public async Task EN13_count_search_needs_the_search_scope_and_the_staff_operation()
    {
        var c = await ClinicAsync();
        await RegisterPersonAsync(c.Clerk, "架空　太郎", Kana, Birth);
        (string, string)[] search = [P("phonetic", Kana), CountOnly];

        Assert.Equal(200, (await FhirModeAsync(c.Nurse, "service", "Patient", null, ["system/Patient.rs"], search)).Status);
        Assert.Equal(403, (await FhirModeAsync(c.Nurse, "service", "Patient", null, ["system/Patient.r"], search)).Status);
        Assert.Equal(403, (await FhirModeAsync(c.Nurse, "service", "Patient", null, ["system/Encounter.rs"], search)).Status);

        var (admin, _) = await LoginStaffAsync(c.Tenant, "test-a-admin", "試験 管理者", Role.Admin); // care.* の操作を持たない
        var denied = await FhirAsync(admin, "Patient", null, search);
        Assert.Equal(403, denied.Status);
        Assert.Null(denied.Node["total"]);
    }

    [Fact]
    public async Task EN13_metadata_lists_phonetic_and_birthdate_for_patient()
    {
        var c = await ClinicAsync();
        var metadata = await FhirAsync(c.Nurse, "metadata", null);
        Assert.Equal(200, metadata.Status);
        var patient = metadata.Node["rest"]![0]!["resource"]!.AsArray().Single(r => (string?)r!["type"] == "Patient")!;
        var names = patient["searchParam"]!.AsArray().Select(s => (string?)s!["name"]).ToList();
        Assert.Contains("phonetic", names);
        Assert.Contains("birthdate", names);
        Assert.Contains("identifier", names);
        Assert.DoesNotContain("name", names);
    }
}
