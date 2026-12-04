using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携の画面B（#289）に合わせて API に足した・直したところの試験。
/// - 送信で、対応の検索と送る中身の患者を、本文の patientId でなく受付の行の患者から取る（PR #287 の臨床安全の推奨1。HZ-106）。
/// - 対応の応答に、対応づけた職員の表示名を返す（visit-flow.md 14.8 の「対応づけ：氏名 日時」）。
/// </summary>
public sealed class Issue289BillingScreenApiTests : BillingLinkTestBase
{
    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task REQ501_1_a_screen_left_on_patient_a_cannot_send_patient_bs_encounter_while_a_is_not_yet_sent_and_nothing_reaches_the_mock()
    {
        // 患者A がまだ送られていない形（PR #287 の推奨1：A が送られていると、409 の種類が already-submitted などに変わって素通りの検査にならない）。
        var s = await SetUpReceptionAsync();
        var a = await FinalizedVisitAsync(s, 1, "ZQ1111A");
        var b = await FinalizedVisitAsync(s, 2, "ZQ2222B");

        var wrong = await SubmitAsync(s.Clerk, b.EncounterId, a.PatientId); // B の受付に、古い画面の A の患者
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        Assert.Equal(Problem("record-context-mismatch"), await ProblemTypeAsync(wrong));
        Assert.Equal(0, await SubmissionsAsync(s.Tenant));
        Assert.Equal(0, await AttemptsAsync(s.Tenant));
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));

        // 正しい本文で送れば、B の受付は B の番号で届く（A の番号は使わない）。
        await SubmitOkAsync(s.Clerk, b);
        var received = Assert.Single(Mock().Received(s.Tenant.Id));
        Assert.Contains(b.EncounterId, received);
        Assert.Contains("ZQ2222B", received);
        Assert.DoesNotContain("ZQ1111A", received);
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    public async Task REQ501_5_the_link_answer_carries_the_display_name_of_the_staff_who_linked_it_for_post_and_get()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Distinct(1));

        var created = await LinkReceiptAsync(s.Clerk, patient.Id, "ZQ7731X", patient.Number);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdBody = (await JsonOf(created))!;
        Assert.Equal(s.ClerkStaffId.ToString(), (string)createdBody["linkedBy"]!["staffId"]!);
        Assert.Equal("架空 事務一", (string)createdBody["linkedBy"]!["displayName"]!);

        foreach (var viewer in new[] { s.Clerk, s.Physician })
        {
            var read = (await JsonOf(await viewer.GetAsync($"/api/patients/{patient.Id}/receipt-system-link")))!;
            Assert.Equal("架空 事務一", (string)read["linkedBy"]!["displayName"]!);
            Assert.Equal("not_verified", (string)read["verification"]!);
        }
    }
}
