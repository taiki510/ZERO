using System.Net;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 誤って無効まで進めた診療中の医師を、運用者が戻すと、前のパスワードと鍵で入って書きかけの記録を確定できること（#84 の実装D。SA-44、HZ-802。
/// docs/specs/staff-administration.md 4.1・12節・15節）。実装前の受入テスト。断る条件は Access の Issue84DisableAndReactivateCommandTests が見る。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84ReactivatedPhysicianRecordTests : RecordsTestBase
{
    [Fact]
    [Trait("Req", "SA-44")]
    public async Task SA44_a_physician_disabled_by_mistake_during_a_visit_finishes_their_own_draft_after_the_operator_brings_them_back()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync(p: "書きかけの計画");
        var (admin, _) = await LoggedInAsync(s.Tenant, "test-admin-01", Role.Admin);
        var doctor = s.PhysicianStaff;
        await StaffUsage.DisableOkAsync(Root, admin, doctor.StaffId);
        using (var stopped = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision)) Assert.Equal(HttpStatusCode.Unauthorized, stopped.StatusCode);
        using (var asked = await StaffUsage.SendAsync(admin, doctor.StaffId, StaffUsage.Active, (await StaffUsage.StateAsync(Root, doctor.StaffId)).Revision))
        {
            // 兼務は許しておらず、別の管理者もいない。画面からは戻せない
            var change = await StaffApproval.AcceptedIdAsync(asked);
            using var refused = await StaffApproval.ApproveAsync(admin, change);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        }

        await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Reactivate, doctor);

        Clock.Advance(TimeSpan.FromSeconds(30));
        var back = NewBrowser();
        using (var login = await back.LoginAsync(doctor.User, Clock.GetUtcNow())) Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using (var finalized = await FinalizeAsync(back, recordId, patientId, encounterId, revision)) // 無効の間に、下書きの版は動いていない
            Assert.True(finalized.IsSuccessStatusCode, $"書きかけの記録の確定が {(int)finalized.StatusCode}：{await finalized.Content.ReadAsStringAsync(Ct)}");
        var version = Assert.Single((await ListRecordsOkAsync(back, encounterId))["finalizedVersions"]!.AsArray())!;
        Assert.Equal(doctor.StaffId.ToString(), (string?)version["author"]!["staffId"]); // 本人の名前で確定した
        Assert.Contains("書きかけの計画", await ListRecordsRawAsync(back, encounterId), StringComparison.Ordinal);
    }
}
