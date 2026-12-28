using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1382 の実装者の試験：レセコンの受付の取消が不明の間でも、中途データが受理・不明の受付の送り直しには、取消の状態でなく中途データの状態を答える
/// （billing-link-m3.md 12.13 の8）。409 visit-cancellation-unsettled に対する画面の文は「1つも送っていません」なので、ほかの職員が送った分がある受付で返すと、
/// 医事職員がレセコンに手で入れて二重になる（HZ-107）。受入試験は <see cref="Issue1382ResendWhileCancellingTests"/>。架空の値だけを使う。
/// </summary>
public sealed class Issue1382ResendOrderTests : Issue543ScreenBase
{
    [Theory]
    [Trait("Issue", "1382")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(false, "accepted", "already-accepted")]
    [InlineData(true, "unknown", "inquiry-required")]
    public async Task HZ107_while_the_cancellation_is_unknown_a_resend_of_medical_data_another_staff_already_sent_answers_the_state_of_the_medical_data(
        bool responseLost, string status, string code)
    {
        // 取消が拒まれる → 記録を作り直す → 中途データが拒まれる → 別の職員が送り直す（受理か不明）→ 取消を照会して不明 → 古い画面から送り直す
        var r = await Ready543Async(prescriptions: _ => []);
        await VoidRecordAsync(r.X, r.X.RecordVersionId);
        Respond("CancelVisitAsync", "Rejected", "90");
        await AssertStatusAsync(await CancelReceiptVisitAsync(r.X), HttpStatusCode.OK);
        var cancellation = (await CancellationOfAsync(r.EncounterId))!;
        await SecondRecordAsync(r.X);
        await FinalizedNgAsync(r);
        var md = await RejectedMdAsync(r);
        if (responseLost)
        {
            ForwardThenRespond("SubmitMedicalDataAsync", "Unknown", "Timeout", null);
        }

        Assert.Equal(status, Status(await StateAsync(await ResendMdAsync(r, md), HttpStatusCode.OK)));
        Respond("FindVisitAsync", "Unknown", "Timeout", null);
        await AssertStatusAsync(await InquireAsync(r.S.Clerk, cancellation, r.PatientId, r.EncounterId), HttpStatusCode.OK);
        Assert.Equal(("inquire", "unknown"), await LastAttemptAsync(cancellation));

        var before = await Written543Async(r.S.Tenant);
        await AssertRefusedAsync(await ResendMdAsync(r, md), code, r, before, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }
}
