using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Settings;
using Zero.Modules.Audit;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 安全設定（#84 の実装F）のうち、実装で決めたことの試験（docs/specs/staff-administration.md 21.7節の「実装で決めたこと」）。実装者が、受入テストのほかに足した。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84SecuritySettingsImplementationTests : Issue84SecuritySettingsTestBase
{
    private const string DetailNoRecord = "no_record";
    private const string DetailActorMismatch = "actor_mismatch";
    private const string DetailUnexpected = "unexpected_record";

    private static readonly string[] ClerkAndNurse = ["clerk", "nurse"];
    private static readonly string[] ClerkOnly = ["clerk"];

    private readonly Contributor _contributor = new();

    /// <summary>試験のアセンブリ（Zero.Api.Tests。先頭は <c>tests.</c>）が持つ、差の一覧に載せる項目。</summary>
    private sealed class Contributor : ISecurityReviewContributor
    {
        public List<ReviewItem> Items { get; } = [];

        public ValueTask<IReadOnlyList<ReviewItem>> GetReviewItemsAsync(CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<ReviewItem>>([.. Items]);
    }

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureServices(services => services.AddSingleton<ISecurityReviewContributor>(_contributor));
    }

    // ---- 権限の設定の申請 ----

    [Fact]
    [Trait("Req", "SA-62")]
    public async Task SA62_sending_the_same_change_again_returns_the_same_request_even_when_several_roles_are_asked()
    {
        // DB の jsonb は空白をそろえて返すので、保存した値と送った値を文字のまま比べると、同じ申請が「別の申請が承認待ち」になる
        var w = await TwoAdminsAsync();
        var id = await RequestSettingAsync(w.Tenant, w.A, SecuritySettings.DelegatedRecord, "nurse", "clerk");

        using (var again = await SecuritySettings.PutAsync(w.A, SecuritySettings.DelegatedRecord, ClerkAndNurse, 0)) Assert.Equal(id, await StaffApproval.AcceptedIdAsync(again));
        using (var other = await SecuritySettings.PutAsync(w.B, SecuritySettings.DelegatedRecord, ClerkAndNurse, 0)) await StaffUsage.AssertProblemAsync(other, HttpStatusCode.Conflict, "change-pending");
        using (var different = await SecuritySettings.PutAsync(w.A, SecuritySettings.DelegatedRecord, ClerkOnly, 0)) await StaffUsage.AssertProblemAsync(different, HttpStatusCode.Conflict, "change-pending");
    }

    [Fact]
    [Trait("Req", "SA-62")]
    [Trait("Req", "SA-11")]
    public async Task SA62_going_back_to_the_default_is_also_requested_and_the_requester_cannot_approve_it_alone()
    {
        var w = await TwoAdminsAsync();
        await ChangeSettingByTwoAsync(w.Tenant, w.A, w.B, SecuritySettings.Registration, "nurse");
        Guid id;
        using (var asked = await SecuritySettings.PutDefaultAsync(w.A, SecuritySettings.Registration, 1)) id = await StaffApproval.AcceptedIdAsync(asked);

        using (var shown = await w.B.GetAsync($"/api/admin/staff-changes/{id}"))
        {
            var change = JsonNode.Parse(await shown.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
            Assert.Equal(("[\"nurse\"]", "null"), (SecurityReview.Value(change["before"]), SecurityReview.Value(change["after"])));
        }

        using (var own = await StaffApproval.ApproveAsync(w.A, id)) await StaffUsage.AssertProblemAsync(own, HttpStatusCode.Conflict, "needs-another-admin"); // 6.4節の表
        Assert.Equal(1, await DeniedCountAsync(w.Tenant, "staff.approve", w.AStaff));
        Assert.Equal(1, await SecuritySettings.RevisionAsync(w.A, SecuritySettings.Registration));

        await ApproveOkAsync(w.B, id);

        var last = (await PermissionChangesAsync(w.Tenant))[^1];
        Assert.Equal(("[\"nurse\"]", null, 2L), (last.Old, last.New, last.Revision));
        var item = await SecuritySettings.ItemAsync(w.A, SecuritySettings.Registration);
        Assert.Equal(("default", "[]"), ((string?)item["source"], item["value"]!.ToJsonString()));
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(w.A));
    }

    // ---- 監査と合わない差の細目 ----

    [Theory]
    [InlineData("DELETE FROM audit.audit_entry", DetailNoRecord)]
    [InlineData("UPDATE audit.audit_entry SET actor_kind = 'staff', actor_user_id = @u", DetailActorMismatch)]
    [Trait("Req", "SA-61")]
    public async Task SA61_a_missing_audit_entry_and_an_entry_by_someone_else_can_be_told_apart(string damage, string detail)
    {
        var w = await ClinicAsync();
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 3);
        var id = Assert.Single(await AuthChangesAsync(w.Tenant)).Id;
        await TamperAsync(1, damage + " WHERE tenant_id = @t AND action = 'settings.changed' AND target_id::text = @g", ("t", w.Tenant.Id), ("g", id), ("u", await UserIdOf(w.CStaff)));

        var entry = SecurityReview.Only(await SecurityReview.DiffAsync(w.B), Difference.Unrecorded, SecuritySettings.LockoutCount);

        Assert.Equal(detail, (string?)entry["auditDetail"]);
        Assert.Equal(("5", "3"), (SecurityReview.Value(entry["before"]), SecurityReview.Value(entry["after"]))); // どの変更のことかが分かる
        StaffDirectoryApi.AssertPerson(w.AStaff, Assert.Single(entry["changes"]!.AsArray())!["requestedBy"], "履歴の上で変えた人");
    }

    [Fact]
    [Trait("Req", "SA-61")]
    public async Task SA61_a_trusted_source_erased_from_the_history_is_told_apart_from_a_missing_audit_entry()
    {
        var w = await ClinicAsync();
        var (exit, output) = await StaffOperator.RunAsync(Root, "", StaffOperator.Unlock, w.Tenant.Code, w.Doctor.User.UserId, "--trust-source", "192.0.2.10", "--reason", StaffOperator.Reason);
        Assert.True(exit == 0, output);
        await TamperAsync(1, "UPDATE access.operator_account_action SET trusted_source = NULL WHERE tenant_id = @t", ("t", w.Tenant.Id));

        Assert.Equal(DetailUnexpected, (string?)SecurityReview.Only(await SecurityReview.DiffAsync(w.A), Difference.Unrecorded, w.Doctor)["auditDetail"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "SA-61")]
    public async Task SA61_a_rejection_or_withdrawal_erased_from_the_database_is_a_missing_row(bool rejected)
    {
        // 決定が消えると、決まったはずの申請をもう一度承認できてしまう
        var w = await ClinicAsync();
        var id = await RequestSettingAsync(w.Tenant, w.A, SecuritySettings.Registration, "nurse");
        using (var closed = rejected ? await StaffApproval.RejectAsync(w.B, id) : await StaffApproval.WithdrawAsync(w.A, id)) Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(w.A)); // 対照
        await TamperAsync(1, "DELETE FROM access.staff_change_decision WHERE tenant_id = @t AND change_request_id = @r", ("t", w.Tenant.Id), ("r", id));

        var entry = SecurityReview.Only(await SecurityReview.DiffAsync(w.A), Difference.Unrecorded, SecuritySettings.Registration);

        Assert.Equal((Difference.MissingRow, null), ((string?)entry["unrecordedReason"], (string?)entry["auditDetail"]));
    }

    // ---- モジュールが返す項目 ----

    [Fact]
    [Trait("Req", "SA-61")]
    public async Task SA61_an_item_named_after_another_module_never_replaces_or_hides_that_modules_item()
    {
        var w = await ClinicAsync();
        _contributor.Items.Add(new ReviewItem("tests.item.1", "clinicalRule", Json("1")));
        await SecurityReview.ConfirmOkAsync(w.A);
        var hash = SecurityReview.HashOf(await SecurityReview.DiffAsync(w.A));

        _contributor.Items.Add(new ReviewItem(SecuritySettings.LockoutCount, "security", Json("99"))); // 認証の設定を名乗る
        _contributor.Items.Add(new ReviewItem("records.measurement_item.x", "clinicalRule", Json("2"))); // 別のモジュールの先頭
        _contributor.Items.Add(new ReviewItem("tests.item.1", "clinicalRule", Json("3"))); // 自分の中で重なる
        for (var i = 0; i < 2; i++) // 確かめても消えない（直すまで出る）
        {
            var diff = await SecurityReview.ConfirmOkAsync(w.A);
            Assert.Equal([SecuritySettings.LockoutCount, "records.measurement_item.x", "tests.item.1"], SecurityReview.Of(diff, Difference.Invalid).Select(e => (string)e["settingKey"]!).Order(StringComparer.Ordinal));
            Assert.Equal(hash, SecurityReview.HashOf(diff)); // 写しには入らない
            Assert.Equal("5", SecurityReview.CurrentSetting(diff, SecuritySettings.LockoutCount));
        }
    }

    [Fact]
    [Trait("Req", "SA-61")]
    public async Task SA61_the_lookup_of_audit_entries_refuses_every_target_other_than_staff_and_settings()
    {
        await using var scope = Root.Services.CreateAsyncScope();
        var lookup = scope.ServiceProvider.GetRequiredService<IAuditTrailLookup>();
        foreach (var type in new[] { AuditTargetType.Patient, AuditTargetType.Record, AuditTargetType.User, AuditTargetType.Staff })
            await Assert.ThrowsAsync<ArgumentException>(() => lookup.FindByTargetTypesAsync([AuditTargetType.SecurityReview, type], TestContext.Current.CancellationToken));
    }
}
