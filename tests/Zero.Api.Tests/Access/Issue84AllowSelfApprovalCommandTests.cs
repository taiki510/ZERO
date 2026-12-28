using System.Globalization;
using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 運用者が兼務を許すコマンド `--allow-self-approval`（#84 の実装B。docs/specs/staff-administration.md 4.4・12節、SA-42・SA-43 の実装Bの分）。実装前の受入テスト。
/// 乗っ取った側がもう1人の管理者を止めてから運用者に頼んでも、二人の承認を外せないことを確かめる。
/// ここで確かめていないこと：`--disable-user` で無効にした後に通ること（ここでは、無効にした形を DB に作って代える。Issue84DisableAndReactivateCommandTests の SA43_* が見る）と、ほかのコマンド（実装Dの Issue84*Command*Tests）。
/// 推測：断る理由と案内は、ほかの運用者のコマンドと同じ出力（TryRunAsync に渡す書き込み先）に出る。すでに許しているときの答えは設計メモにないので、試さない。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84AllowSelfApprovalCommandTests : Issue84ApprovalTestBase
{
    private const string Command = "--allow-self-approval";
    private const string Why = "院長から電話。折り返して本人と確かめた（試験）";

    private Task<(int Exit, string Output)> RunAsync(TestTenant tenant, string? typed = null, params string[] options) =>
        TenantExportTestBase.RunAsync(Root.Database, (typed ?? tenant.Code) + "\n", [Command, tenant.Code, .. options.Length == 0 ? ["--reason", Why] : options]);

    private async Task AssertNotAllowedAsync(TestTenant tenant)
    {
        Assert.Equal((false, 0), await StaffApproval.PolicyAsync(Root, tenant.Id));
        Assert.Empty(await StaffApproval.PolicyChangesAsync(Root, tenant.Id));
        Assert.Equal(0, await AuditCountAsync(tenant, "approval_policy.changed"));
    }

    [Fact]
    [Trait("Req", "SA-42")]
    [Trait("Req", "SA-43")]
    public async Task SA42_SA43_the_operator_can_allow_the_dual_role_when_exactly_one_admin_counts_and_it_is_recorded_as_the_system()
    {
        var (tenant, admin, staff) = await OneAdminAsync();
        var other = await OneAdminAsync("kakuu-85", "架空八五医院");
        var target = await NurseAsync(tenant);

        var (exit, output) = await RunAsync(tenant);

        Assert.True(exit == 0, output);
        Assert.Equal((true, 1), await StaffApproval.PolicyAsync(Root, tenant.Id));
        Assert.Equal("false|true|1|operator|-|-|operator", Assert.Single(await StaffApproval.PolicyChangesAsync(Root, tenant.Id)));
        Assert.Equal(Why, await StaffUsage.ScalarAsync(Root, "SELECT reason FROM access.approval_policy_change WHERE tenant_id = @t", ("t", tenant.Id)));
        await AssertNotAllowedAsync(other.Tenant); // 別の医療機関の決まりは変わらない

        // 監査に system で残り、対象は変更の行。最後に連鎖の番号と日時を出す
        var chain = (string)(await StaffUsage.ScalarAsync(Root,
            """
            SELECT chain_seq::text FROM audit.audit_entry e JOIN access.approval_policy_change c ON c.id::text = e.target_id::text
            WHERE e.tenant_id = @t AND e.action = 'approval_policy.changed' AND e.actor_kind = 'system' AND e.actor_user_id IS NULL
            """, ("t", tenant.Id)))!;
        Assert.Matches($@"(?<!\d){chain}(?!\d)", output);
        Assert.Contains(staff.User.UserId, output, StringComparison.Ordinal); // 変える前に、対象の医療機関の管理者を出す
        Assert.Contains(staff.User.DisplayName, output, StringComparison.Ordinal);

        // この後は、守る変更も自分で承認できる（管理者が1人なので）
        using var promoted = await PutRolesNowAsync(admin, target, Role.Nurse, Role.Admin);
        Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
        Assert.Equal("self", Assert.Single(await RoleHistoryAsync(target)).ApprovalKind);
    }

    [Fact]
    [Trait("Req", "SA-42")]
    public async Task SA42_a_wrong_retyping_a_missing_or_bad_reason_or_an_unknown_clinic_changes_nothing()
    {
        var (tenant, _, _) = await OneAdminAsync();
        foreach (var typed in new[] { "kakuu-85", "", "はい" }) Assert.NotEqual(0, (await RunAsync(tenant, typed)).Exit);
        foreach (var options in new[] { new[] { "--reason", "" }, ["--reason", " "], ["--reason", new string('長', 501)], ["--reason"], ["--force"] })
            Assert.NotEqual(0, (await RunAsync(tenant, null, options)).Exit);
        Assert.NotEqual(0, (await TenantExportTestBase.RunAsync(Root.Database, tenant.Code + "\n", Command, tenant.Code)).Exit); // 理由がない
        Assert.NotEqual(0, (await TenantExportTestBase.RunAsync(Root.Database, "kakuu-99\n", Command, "kakuu-99", "--reason", Why)).Exit);
        await AssertNotAllowedAsync(tenant);
    }

    [Theory]
    [InlineData("usable")]
    [InlineData("suspended")]
    [InlineData("no-factor")]
    [InlineData("expired-password")] // 再設定して24時間待つだけで、1人の管理者が「ほかに管理者がいない」ことにできてはいけない（HZ-804 の決定）
    [Trait("Req", "SA-43")]
    [Trait("Req", "SA-13")]
    public async Task SA43_the_command_refuses_while_another_admin_still_counts_and_says_who_stopped_them(string state)
    {
        // 止めた・外したのは C（後で無効）。C は残っている管理者でないので、出力に C が出れば「誰が止めた・外したか」を出している
        var w = await TwoAdminsAsync();
        var (c, cStaff) = await LoggedInAsync(w.Tenant, "test-admin-03", Role.Admin);
        if (state == "suspended") await SuspendOkAsync(c, w.BStaff);
        if (state == "no-factor")
        {
            using var removed = await RemoveFactorAsync(c, w.BStaff);
            Assert.True(removed.IsSuccessStatusCode, $"2つ目の要素の解除が {(int)removed.StatusCode}");
        }

        if (state == "expired-password") await ExpireTemporaryPasswordAsync(c, w.BStaff, w.AStaff);
        await StaffUsage.DisableByOperatorInDbAsync(Root, cStaff.StaffId);

        var (exit, output) = await RunAsync(w.Tenant);

        Assert.NotEqual(0, exit);
        await AssertNotAllowedAsync(w.Tenant);
        Assert.Contains(w.AStaff.User.UserId, output, StringComparison.Ordinal); // 残っている「数える管理者」
        Assert.Contains(w.BStaff.User.UserId, output, StringComparison.Ordinal);
        if (state == "usable") return;
        if (state is "suspended" or "no-factor") // 12節が出すと決めているのは、停止と2つ目の要素の解除。再設定を出すかは書かれていない
        {
            Assert.Contains(cStaff.User.UserId, output, StringComparison.Ordinal);
            Assert.Contains(Clock.GetUtcNow().Year.ToString(CultureInfo.InvariantCulture), output, StringComparison.Ordinal); // いつ
        }

        // 戻らない人を無効に確定した後は、通る（コマンドで確定する道は実装D）
        await StaffUsage.DisableByOperatorInDbAsync(Root, w.BStaff.StaffId);
        Assert.Equal(0, (await RunAsync(w.Tenant)).Exit);
        Assert.Equal((true, 1), await StaffApproval.PolicyAsync(Root, w.Tenant.Id));
    }

    [Theory]
    [InlineData("suspended")]
    [InlineData("expired-password")]
    [Trait("Req", "SA-43")]
    public async Task SA43_the_command_refuses_when_the_only_counted_admin_cannot_be_used(string state)
    {
        // 残った1人は、停止中か、仮のパスワードの期限が切れている。使える人がいないのに兼務を許しても、だれも承認できない（先に --recover-admin で戻す）
        var w = await TwoAdminsAsync();
        if (state == "suspended") await SuspendOkAsync(w.A, w.BStaff);
        else await ExpireTemporaryPasswordAsync(w.A, w.BStaff, w.AStaff);
        await StaffUsage.DisableByOperatorInDbAsync(Root, w.AStaff.StaffId);
        Assert.NotEqual(0, (await RunAsync(w.Tenant)).Exit);
        await AssertNotAllowedAsync(w.Tenant);
    }
}
