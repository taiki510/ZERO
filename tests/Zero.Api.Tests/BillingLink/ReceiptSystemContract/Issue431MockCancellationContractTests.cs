using System.Collections;

using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #431（BL-5）の受入試験：模擬の相手の受付の取消と中途データの削除の台本（設計メモ billing-link-m3.md 12.7 の組C の C16・C17。M3B-24）。
/// M4 の ORCA の部品も同じ台本を通す（12.7）。部品の口 <c>CancelVisitAsync(ReceiptVisitCancellation)</c> の値は、型で引数を合わせて作る
/// （並びは 12.7 の (Tenant, SubmissionId, AttemptNumber, Patient, ServiceDate, Department, Ref)。推測：名前でなく型で合わせる）。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue431MockCancellationContractTests : Issue431Base
{
    private async Task<object> CallAsync(string method, object argument)
    {
        var info = MockObject().GetType().GetMethod(method) ?? throw new Xunit.Sdk.XunitException($"模擬の相手に {method} がない（設計メモ 12.7）。");
        var task = (Task)info.Invoke(MockObject(), [argument, Ct])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    private static object Cancellation(Guid tenant, string number, DateOnly date, string department, string visitRef, int attempt = 1)
    {
        var type = BillingReflection.Find("ReceiptVisitCancellation");
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p =>
        {
            var t = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            return t.Name switch
            {
                "TenantId" => (object?)new TenantId(tenant),
                "BillingSubmissionId" => BillingReflection.MakeId(t, Guid.NewGuid()),
                "Int32" => attempt,
                "ExternalPatientNumber" => BillingReflection.Make(t, number),
                "DateOnly" => date,
                "ReceiptDepartmentCode" => BillingReflection.Make(t, department),
                "ExternalVisitRef" => BillingReflection.Make(t, visitRef),
                _ => throw new Xunit.Sdk.XunitException($"ReceiptVisitCancellation の引数 {t.Name} を作れない（12.7 の並びと違う）。"),
            };
        }).ToArray();
        return ctor.Invoke(args);
    }

    private async Task<(Ready431 R, string VisitRef)> AcceptedVisitAsync()
    {
        var r = await Ready431Async(prescriptions: _ => []);
        return (r, (string)(await VisitLinkRowAsync(r.EncounterId))!["external_visit_ref"]!);
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task C16_a_cancelled_visit_disappears_from_find_and_list_and_the_same_contents_are_accepted_under_a_new_reference()
    {
        var (r, visitRef) = await AcceptedVisitAsync();
        var mock = new MockHandle(MockObject()).Adapter;

        var cancelled = await CallAsync("CancelVisitAsync", Cancellation(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", visitRef));

        Assert.Equal("Cancelled", cancelled.GetType().Name);
        Assert.False((await mock.FindAsync(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", Ct)).IsFound);
        var listed = await M3Port.ListAsync(MockObject(), r.S.Tenant.Id, r.R.Today, Ct);
        Assert.DoesNotContain(listed.Items, i => i.Ref == visitRef);

        // 同じ内容をもう一度送ると、新しい識別子で受け付けられる（報告 2.4 の #8）
        var again = await mock.SubmitAsync(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", Ct);
        Assert.True(again.IsAccepted, again.ToString());
        Assert.NotEqual(visitRef, again.VisitRef);

        // 取り消した受付をもう一度取り消すと NotFound（ZERO は cancelled と読む）
        Assert.Equal("NotFound", (await CallAsync("CancelVisitAsync", Cancellation(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", visitRef, 2))).GetType().Name);
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task C16_a_visit_with_undeleted_medical_data_is_rejected_and_stays()
    {
        var (r, visitRef) = await AcceptedVisitAsync();
        Md().Place(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", "D0001", DateTimeOffset.UtcNow);

        var outcome = await CallAsync("CancelVisitAsync", Cancellation(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", visitRef));

        Assert.Equal("Rejected", outcome.GetType().Name);
        Assert.True((await new MockHandle(MockObject()).Adapter.FindAsync(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", Ct)).IsFound);
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    public async Task C16_another_clinics_cancellation_does_not_touch_this_clinics_visit()
    {
        var (r, visitRef) = await AcceptedVisitAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        var outcome = await CallAsync("CancelVisitAsync", Cancellation(other.Tenant.Id, r.R.Number, r.R.Today, "01", visitRef));

        Assert.Equal("NotFound", outcome.GetType().Name);
        Assert.True((await new MockHandle(MockObject()).Adapter.FindAsync(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", Ct)).IsFound);
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task C17_deleted_medical_data_disappears_from_find_and_a_billed_one_is_rejected()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var dataRef = (await MdLedgerAsync(md))[0].DataRef!;

        var query = BillingReflection.Find("ReceiptMedicalDataQuery");
        var ctor = query.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var listed = await CallAsync("FindMedicalDataAsync", ctor.Invoke(ctor.GetParameters().Select(p => p.ParameterType.Name switch
        {
            "TenantId" => (object?)new TenantId(r.S.Tenant.Id),
            "ExternalPatientNumber" => BillingReflection.Make(p.ParameterType, r.R.Number),
            "DateOnly" => r.R.Today,
            "ReceiptDepartmentCode" => BillingReflection.Make(p.ParameterType, "01"),
            var name => throw new Xunit.Sdk.XunitException($"ReceiptMedicalDataQuery の引数 {name} を作れない。"),
        }).ToArray()));
        var entries = (listed.GetType().GetProperties().Select(p => p.GetValue(listed)).OfType<IList>().FirstOrDefault() ?? Array.Empty<object>()).Cast<object>();
        Assert.DoesNotContain(entries, e => MdMock.Leaves(e).Contains(dataRef));

        // 新しい世代を送り、会計済みにすると、削除は Rejected（ZERO からは消せない）
        Assert.Equal("accepted", Status(await StateAsync(await ReplaceMdAsync(r, md), System.Net.HttpStatusCode.OK)));
        var g2 = (await MdGenerationsAsync(r.EncounterId))[1];
        Md().MarkBilled(r.S.Tenant.Id, (await MdLedgerAsync(g2))[0].DataRef!);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await DeleteMdAsync(r, g2)).StatusCode);
        Assert.Equal(("send", "rejected"), await LastAttemptAsync((await DeletionOfAsync(g2))!));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }
}
