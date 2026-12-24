using System.Net;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 患者の対応の並び（7.2）と詳細（7.4）を読んだときの閲覧の記録と、理由の要る場面（#1026 で実装者が足した。PR #940 のコード R6 の申し送り）。
/// 一覧（7.3）の知らせに出た前の患者の閲覧の記録は、Issue950FollowUpListTests の R6 の試験が確かめている。
/// </summary>
public sealed class Issue1026FollowUpReadAuditTests : Issue536LabFollowUpTestBase
{
    [Fact]
    [Trait("Req", "REQ-701-5")]
    [Trait("Hazard", "HZ-570")]
    public async Task Reading_a_patients_follow_ups_and_one_detail_each_record_one_view_of_that_patient_and_none_of_the_other()
    {
        var f = await LfSetupAsync();
        var id = await InstructOkAsync(f.DoctorA, await ReviewedReportAsync(f, "F1026-V"), f.C.P1, f.KindPhone);
        var (p1, p2) = (await ViewsAsync(f, f.C.P1), await ViewsAsync(f, f.C.P2));

        await PatientFollowUpsOkAsync(f.Nurse, f.C.P1);
        Assert.Equal((p1 + 1, p2), (await ViewsAsync(f, f.C.P1), await ViewsAsync(f, f.C.P2)));
        await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id);
        Assert.Equal((p1 + 2, p2), (await ViewsAsync(f, f.C.P1), await ViewsAsync(f, f.C.P2)));

        // 別の患者のパスで P1 の指示を読むと 404 で、中身を返さない
        Assert.Equal(HttpStatusCode.NotFound, (await FollowUpDetailRawAsync(f.Nurse, f.C.P2, id)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-701-5")]
    [Trait("Hazard", "HZ-101")]
    public async Task With_the_access_reason_setting_both_reads_of_a_patient_without_a_visit_today_need_a_reason_and_return_nothing_without_it()
    {
        const string memo = "理由がいる患者の対応のメモ";
        var f = await LfSetupAsync();
        var id = await InstructOkAsync(f.DoctorA, await ReviewedReportAsync(f, "F1026-A"), f.C.P1, f.KindPhone, memo);
        await ShiftEncounterDateAsync(f.C.E1, 1); // 前の日の受付
        await EnableAccessReasonRequiredAsync(f.S.Tenant);

        foreach (var path in new[] { $"/api/patients/{f.C.P1}/lab-followups", $"/api/patients/{f.C.P1}/lab-followups/{id}" })
        {
            var denied = await f.Nurse.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal(ProblemOf("access-reason-required"), await ProblemTypeAsync(denied));
            Assert.DoesNotContain(memo, await RawAsync(denied), StringComparison.Ordinal);

            var before = await ViewsWithReasonAsync(f);
            var ok = await f.Nurse.GetAsync($"{path}?accessReason=result_followup");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.Contains(memo, await RawAsync(ok), StringComparison.Ordinal); // 上の「出ない」が、値の誤りでないこと
            Assert.Equal(before + 1, await ViewsWithReasonAsync(f));
        }
    }

    private Task<long> ViewsAsync(LfCtx f, string patient) => CountAsync(
        "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'patient.viewed' AND outcome = 'succeeded' AND patient_id = @p",
        ("t", f.S.Tenant.Id), ("p", Guid.Parse(patient)));

    private Task<long> ViewsWithReasonAsync(LfCtx f) => CountAsync(
        "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'patient.viewed_without_appointment' AND outcome = 'succeeded' AND access_reason = 'result_followup' AND patient_id = @p",
        ("t", f.S.Tenant.Id), ("p", Guid.Parse(f.C.P1)));
}
