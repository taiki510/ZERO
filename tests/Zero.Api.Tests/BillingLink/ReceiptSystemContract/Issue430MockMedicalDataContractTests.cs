using System.Collections;
using System.Reflection;

using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #430（BL-4）の受入試験：模擬の相手の中途データの台本（設計メモ billing-medical-data.md 5節・5.2 の組C の C12〜C15。MD-13）。受入条件7。
/// 明細（量の型）を試験で組み立てると Orders の型の作り方に寄るので、API で送った実物の送信（ReceiptMedicalDataSubmission）を部品の包みで写し取り、
/// それを模擬の相手に直接当てる。照会・削除の値は、型で引数を合わせて作る（推測：引数の並びは 5節のとおり）。
/// M4 の ORCA の部品も同じ台本を通す（C15 の「表せない明細は item-not-representable」は ORCA の部品の受入条件。模擬はすべて表せる）。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue430MockMedicalDataContractTests : Issue430Base
{
    private object? _captured;

    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior => (method, args, inner) =>
    {
        if (method.Name == "SubmitMedicalDataAsync") _captured ??= args[0];
        try
        {
            return method.Invoke(inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    };

    private static object? PropertyOf(object item, string typeName) =>
        item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(p => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType).Name == typeName)?.GetValue(item);

    private async Task<object> CallAsync(string method, object argument)
    {
        var info = MockObject().GetType().GetMethod(method) ?? throw new Xunit.Sdk.XunitException($"模擬の相手に {method} がない（設計メモ 5節）。");
        var task = (Task)info.Invoke(MockObject(), [argument, Ct])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    /// <summary>型で引数を合わせて、5節の値（照会・削除）を作る。値は写し取った送信から取る。</summary>
    private static object Make(string typeName, object submission, Guid? tenant = null, string? dataRef = null)
    {
        var type = BillingReflection.Find(typeName);
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p => (Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType).Name switch
        {
            "TenantId" => tenant is null ? PropertyOf(submission, "TenantId") : new TenantId(tenant.Value),
            "ExternalMedicalDataRef" => BillingReflection.Make(Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType, dataRef!),
            "Int32" => (object?)2,
            var name => PropertyOf(submission, name) ?? throw new Xunit.Sdk.XunitException($"{typeName} の引数 {name} を送信から取れない（5節の並びと違う）。"),
        }).ToArray();
        return ctor.Invoke(args);
    }

    private static IList Entries(object listed) =>
        listed.GetType().GetProperties().Select(p => p.GetValue(listed)).OfType<IList>().FirstOrDefault()
        ?? throw new Xunit.Sdk.XunitException($"照会の結果 {listed.GetType().Name} に一覧がない。");

    private async Task<(Ready R, object Sent, string DataRef)> SentAsync()
    {
        var r = await ReadyAsync(prescriptions: m => [[OnceLine(m, 1), TimedLine(m, 2)]]);
        var state = await SendMdOkAsync(r);
        Assert.Equal("accepted", Status(state));
        var dataRef = (await MdLedgerAsync(SubmissionIdOf(state)))[0].DataRef!;
        return (r, _captured ?? throw new Xunit.Sdk.XunitException("SubmitMedicalDataAsync が呼ばれていない"), dataRef);
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task C12_the_second_medical_data_on_the_same_key_is_unknown_duplicate_suspected()
    {
        var (r, sent, _) = await SentAsync();
        var again = await CallAsync("SubmitMedicalDataAsync", sent);
        Assert.Equal("Unknown", again.GetType().Name);
        Assert.Contains("DuplicateSuspected", MdMock.Leaves(again));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task C13_find_returns_every_medical_data_of_the_key_including_billed_and_hand_entered_ones_and_nothing_of_another_clinic()
    {
        var (r, sent, dataRef) = await SentAsync();
        var hand = Md().Place(r.S.Tenant.Id, r.Number, r.Today, "01", "D0002", DateTimeOffset.UtcNow);
        Md().MarkBilled(r.S.Tenant.Id, hand);
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        var listed = await CallAsync("FindMedicalDataAsync", Make("ReceiptMedicalDataQuery", sent));
        Assert.Equal("Listed", listed.GetType().Name);
        var entries = Entries(listed).Cast<object>().Select(MdMock.Leaves).ToList();
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.Contains(dataRef) && e.Contains("D0001"));
        Assert.Contains(entries, e => e.Contains(hand) && e.Contains("D0002") && e.Contains("True")); // 会計済みも返す

        var ofOther = await CallAsync("FindMedicalDataAsync", Make("ReceiptMedicalDataQuery", sent, other.Tenant.Id));
        Assert.Empty(Entries(ofOther));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    public async Task C14_after_delete_the_same_key_can_be_sent_again_and_a_billed_one_cannot_be_deleted()
    {
        var (r, sent, dataRef) = await SentAsync();
        var deleted = await CallAsync("DeleteMedicalDataAsync", Make("ReceiptMedicalDataDeletion", sent, dataRef: dataRef));
        Assert.Equal("Deleted", deleted.GetType().Name);
        Assert.Equal(0, Md().LiveCount(r.S.Tenant.Id));
        Assert.Equal("NotFound", (await CallAsync("DeleteMedicalDataAsync", Make("ReceiptMedicalDataDeletion", sent, dataRef: dataRef))).GetType().Name);

        var resent = await CallAsync("SubmitMedicalDataAsync", sent);
        Assert.Equal("Accepted", resent.GetType().Name);
        var newRef = BillingReflection.Flat(PropertyOf(resent, "ExternalMedicalDataRef"))!;
        Assert.NotEqual(dataRef, newRef);

        Md().MarkBilled(r.S.Tenant.Id, newRef);
        Assert.Equal("Rejected", (await CallAsync("DeleteMedicalDataAsync", Make("ReceiptMedicalDataDeletion", sent, dataRef: newRef))).GetType().Name);
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-501-8")]
    [Trait("Hazard", "HZ-111")]
    public async Task C15_the_drug_items_arrive_with_the_dose_types_unchanged_and_an_empty_medical_data_is_rejected_E02()
    {
        var (r, sent, _) = await SentAsync();
        var drugs = (IEnumerable)sent.GetType().GetProperties().First(p => p.Name == "Drugs").GetValue(sent)!;
        var sentItems = drugs.Cast<object>().Select(MdMock.Leaves).ToList();
        Assert.Equal(2, sentItems.Count);
        var received = Assert.Single(Md().Received(r.S.Tenant.Id));
        foreach (var item in sentItems)
            foreach (var value in item) Assert.Contains(value, received); // 基準・単位・時点ごとの量を変えずに持つ

        // 明細が空の送信は Rejected（E02）。ZERO が空の中途データを送らないことの守りが外れたら気づくため
        var clone = sent.GetType().GetMethod("<Clone>$")!.Invoke(sent, null)!;
        var drugsProperty = clone.GetType().GetProperty("Drugs")!;
        drugsProperty.SetValue(clone, Activator.CreateInstance(typeof(List<>).MakeGenericType(drugsProperty.PropertyType.GetGenericArguments()[0])));
        clone.GetType().GetProperty("Patient")?.SetValue(clone, BillingReflection.Make(BillingReflection.Find("ExternalPatientNumber"), NewNumber()));
        var empty = await CallAsync("SubmitMedicalDataAsync", clone);
        Assert.Equal("Rejected", empty.GetType().Name);
        Assert.Contains("E02", MdMock.Leaves(empty));
    }
}