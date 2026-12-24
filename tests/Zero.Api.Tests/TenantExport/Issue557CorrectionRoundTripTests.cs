using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.CareSupport.EnrollmentSteps;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 生年月日の訂正をはさんだ台帳の往復（#557、docs/specs/care-enrollment.md 8.4・8.5。実装前の確かめの推奨3。実装者の試験）。
/// 登録 → 生年月日の訂正 → 終える → 登録し直した台帳は、前の登録と今の登録で本人の照らしの値が違う。正しい書き出しなので、取り込みが拒まないこと。
/// </summary>
[Trait("Issue", "557")]
public sealed class Issue557CorrectionRoundTripTests : TenantExportTestBase
{
    private const string Code = "kakuu-01";
    private const string ZeroSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.SidBase + "patient-number";

    private static readonly Dictionary<string, string?> Sources = new() { [$"CareSupport:Sources:{Code}:Kind"] = "zero" };

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        foreach (var (name, value) in Sources) builder.UseSetting(name, value);
    }

    [Fact]
    [Trait("Req", "EN-17")]
    [Trait("Hazard", "HZ-313")]
    public async Task EN17_a_ledger_reenrolled_after_a_birth_date_correction_survives_a_round_trip()
    {
        var tenant = await CreateTenantAsync(Code, "架空第一クリニック");
        var staff = await CreateStaffAsync(tenant, "test-admin-01", "試験 管理者一", Role.Admin, Role.Physician);
        var clerkStaff = await CreateStaffAsync(tenant, "test-user-01", "架空 事務一", Role.Clerk);
        var (browser, clerk) = (NewBrowser(), NewBrowser());
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clerk.LoginAsync(clerkStaff.User, Clock.GetUtcNow())).StatusCode);
        var patient = await RegisterOkAsync(clerk, Person(1));
        var key = SourceKey(ZeroSystem, patient.Number);

        var before = await ConfirmAndEnrollAsync(browser, key, staff.StaffId);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk, patient.Id, await OpenAsync(clerk, patient.Id), birthDate: "1981-02-03", reason: "試験の訂正（架空）")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync($"/api/care/enrollments/{before:D}/end", new JsonObject
        {
            ["patientKey"] = key.DeepClone(), ["expectedVersion"] = 1, ["reason"] = "other", ["note"] = "生年月日の訂正のため（架空）",
        })).StatusCode);
        var after = await ConfirmAndEnrollAsync(browser, key);

        var target = await NewTargetAsync(Sources);
        await ImportOkAsync(target, await ExportOkAsync(tenant));

        const string Rows = "SELECT (to_jsonb(r) - 'tenant_id')::text FROM care.enrollment r WHERE tenant_id = @t ORDER BY id";
        var original = await TextsAsync(Root.Database, Rows, ("t", tenant.Id));
        Assert.Equal(2, original.Count);
        Assert.Equal(original, await TextsAsync(target.Database, Rows, ("t", tenant.Id)));
        // 場面が思ったとおり（前の登録と今の登録で、照らしの値が違う）
        Assert.Equal(1, await CountAsync(target.Database, """
            SELECT count(*) FROM care.enrollment a JOIN care.enrollment b ON b.tenant_id = a.tenant_id AND b.id = @b
            WHERE a.id = @a AND a.status = 'ended' AND b.status = 'active' AND b.identity_birth_date = DATE '1981-02-03' AND a.identity_birth_date <> b.identity_birth_date
            """, ("a", before), ("b", after)));
    }
}
