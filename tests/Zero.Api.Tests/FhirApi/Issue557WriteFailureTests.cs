using System.Net;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.CareSupport.EnrollmentSteps;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 台帳の登録の書き込みが途中で失敗した場合（#557、docs/specs/care-enrollment.md 6.2・9節。実装前の確かめの推奨2。実装者の試験）。
/// 登録の行を書いた後に主担当の履歴の行で失敗させ、どちらも残らないこと、確かめが使われたことにならず、同じ本文で後から登録できることを見る。
/// </summary>
[Trait("Issue", "557")]
public sealed class Issue557WriteFailureTests : Issue557ZeroTestBase
{
    [Fact]
    [Trait("Req", "EN-2")]
    [Trait("Hazard", "HZ-213")]
    public async Task S9_a_write_that_fails_halfway_leaves_no_enrollment_and_the_same_lookup_can_be_used_later()
    {
        var c = await ClinicAsync();
        var p = await RegisterPersonAsync(c.Clerk, "架空　太郎", "カクウ　タロウ", "1980-04-02");
        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(p));
        var body = BodyOf(lookup, primaryStaff: c.NurseStaff.StaffId);
        await AdminBatchAsync("ALTER TABLE care.enrollment_primary_staff_change ADD CONSTRAINT ck_test_refuse_all CHECK (false)");

        var failed = await SendEnrollAsync(c.Nurse, body);

        Assert.True((int)failed.StatusCode >= 500, $"書き込みの失敗が {(int)failed.StatusCode}"); // 画面は「登録できたか分かりません」に入れる（11.5）
        Assert.Equal(0, await EnrollmentsAsync(c));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'care.enrollment_created'", ("t", c.Tenant.Id)));

        await AdminBatchAsync("ALTER TABLE care.enrollment_primary_staff_change DROP CONSTRAINT ck_test_refuse_all");
        var id = await CreatedIdAsync(await SendEnrollAsync(c.Nurse, body));
        Assert.Equal(IdOf(lookup).ToString("D"), await EnrollmentColumnAsync(id, "confirmed_lookup_id"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'care.enrollment_created'", ("t", c.Tenant.Id)));
        Assert.Single(await PrimaryHistoryAsync(id));
    }
}
