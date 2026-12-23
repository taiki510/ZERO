using System.Net;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1026（検査結果への対応の画面：患者を開いた側。リスクA）の受入試験のうち、API の分（PR #940 の申し送り：コード R1・臨床安全 R1）。
/// 実装より先に qa が、実装者とは独立に書いた（実装前の受入テスト）。
/// 設計は docs/specs/lab-result-followups.md の 6.4・6.5・7.0（受診時に説明の完了と、その誤記の印は医師だけ）と 8節（拒否は、拒否の記録と監査に残す）。
/// 403 になること自体は LF6 の試験（Issue536FollowUpAcceptanceTests）が確かめている。ここでは、拒んだことが残ることを見る。
/// </summary>
public sealed class Issue1026FollowUpDenialAcceptanceTests : Issue536LabFollowUpTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-5")]
    [Trait("Hazard", "HZ-571")]
    public async Task A_nurses_or_clerks_explained_at_visit_completion_is_403_writes_no_record_and_leaves_one_denial_and_one_denied_audit_row(bool clerk)
    {
        var f = await LfSetupAsync();
        var id = await InstructOkAsync(f.DoctorA, await ReviewedReportAsync(f, "F1026-C"), f.C.P1, f.KindExplain);
        var rows = await LfRowsAsync(f.S.Tenant);
        var denials = await DenialRowsAsync(f.S.Tenant.Id);
        var audits = await LfAuditCountAsync(f.S.Tenant, "lab_followup.completed", "denied");

        var response = await CompleteAsync(clerk ? f.Clerk : f.Nurse, id, f.C.P1, "explained_at_visit", encounterId: f.C.E1);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(rows, await LfRowsAsync(f.S.Tenant));
        Assert.Equal(StatePending, await StateOfAsync(f.Nurse, f.C.P1, id));
        Assert.Equal(denials + 1, await DenialRowsAsync(f.S.Tenant.Id));
        Assert.Equal(audits + 1, await LfAuditCountAsync(f.S.Tenant, "lab_followup.completed", "denied"));
        Assert.Equal(0, await LfAuditCountAsync(f.S.Tenant, "lab_followup.completed"));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-5")]
    [Trait("Hazard", "HZ-571")]
    public async Task A_nurses_retraction_of_an_explained_at_visit_completion_is_403_keeps_it_completed_and_leaves_one_denial_and_one_denied_audit_row()
    {
        var f = await LfSetupAsync();
        var id = await InstructOkAsync(f.DoctorA, await ReviewedReportAsync(f, "F1026-R"), f.C.P1, f.KindExplain);
        var done = await RecordOkAsync(q => CompleteAsync(f.DoctorA, id, f.C.P1, "explained_at_visit", encounterId: f.C.E1, requestId: q));
        var rows = await LfRowsAsync(f.S.Tenant);
        var denials = await DenialRowsAsync(f.S.Tenant.Id);

        var response = await RetractAsync(f.Nurse, id, f.C.P1, done);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(rows, await LfRowsAsync(f.S.Tenant));
        Assert.Equal(StateCompleted, await StateOfAsync(f.Nurse, f.C.P1, id));
        Assert.Equal(denials + 1, await DenialRowsAsync(f.S.Tenant.Id));
        Assert.Equal(1, await LfAuditCountAsync(f.S.Tenant, "lab_followup.action_retracted", "denied"));
        Assert.Equal(0, await LfAuditCountAsync(f.S.Tenant, "lab_followup.action_retracted"));
    }

    private Task<long> DenialRowsAsync(Guid tenant) => CountAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t", ("t", tenant));
}
