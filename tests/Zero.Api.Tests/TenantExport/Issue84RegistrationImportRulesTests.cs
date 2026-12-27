using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>職員の行を抜いた書き出しの取り込み（#84 の実装C。docs/specs/staff-administration.md 5.7・14節、NFR-007 の1）。受入テストは <see cref="Issue84RegistrationExportTests"/>。</summary>
[Trait("Issue", "84")]
[Trait("Req", "SA-20")]
[Trait("Req", "SA-70")]
[Trait("Req", "NFR-007-1")]
public sealed class Issue84RegistrationImportRulesTests : TenantExportTestBase
{
    private const string UserFile = "access/user.ndjson";
    private const string StaffFile = "access/staff.ndjson";

    /// <summary>
    /// 職員に結びつかない利用者のいる書き出しは、行を指して断り、何も入れない。出力に、その利用者と抜いた職員の ID・利用者ID・氏名を出さない。
    /// 抜くのは、ほかの行から指されていない職員：ほかの規則（申請や履歴の参照）でなく、この規則で止まることを見る。
    /// </summary>
    [Fact]
    public async Task An_export_with_a_user_who_has_no_member_of_staff_is_refused_and_nothing_is_written()
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        await CreateStaffAsync(tenant, "test-admin-01", "架空 管理一", Role.Admin);
        var nurse = await CreateStaffAsync(tenant, "zqnurse.hitori", "架空 看護ＺＱ", Role.Nurse);
        var folder = Clone(await ExportOkAsync(tenant));
        var user = (string)RowsOf(folder, StaffFile).Single(r => (string?)r["id"] == nurse.StaffId.ToString())["userId"]!;
        Rewrite(folder, StaffFile, rows => rows.Where(r => (string?)r["id"] != nurse.StaffId.ToString()).ToList());
        Assert.Contains(RowsOf(folder, UserFile), r => (string?)r["id"] == user);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, folder);

        Assert.Equal(1, exit);
        Assert.Contains("の項目 id が規則 access.user_without_staff に反しています", output, StringComparison.Ordinal);
        foreach (var secret in new[] { user, nurse.StaffId.ToString(), "zqnurse.hitori", "看護ＺＱ" }) Assert.DoesNotContain(secret, output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.staff WHERE tenant_id = @t", ("t", tenant.Id)));
    }
}
