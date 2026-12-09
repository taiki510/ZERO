using System.Collections;
using System.Reflection;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #467（BL-4b）の受入試験：模擬の相手と振る舞いの台本を病名に広げる（受入条件4。設計メモ billing-medical-data.md 5節・5.2、組C の C12・C15）。
/// #430 の台本の試験と同じく、API で送った実物の送信（ReceiptMedicalDataSubmission）を部品の包みで写し取り、それを模擬の相手に直接当てる。
/// 部品の口の送信の値は、5節のとおり病名を <c>Diseases</c>（<c>IReadOnlyList&lt;MedicalDataDiseaseItem&gt;</c>）で持つ。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue467MockDiseaseContractTests : Issue467Base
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

    private async Task<object> SubmitAsync(object submission)
    {
        var info = MockObject().GetType().GetMethod("SubmitMedicalDataAsync")!;
        var task = (Task)info.Invoke(MockObject(), [submission, Ct])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    private static IList ListOf(object submission, string name) =>
        (IList)(submission.GetType().GetProperty(name)?.GetValue(submission) ?? throw new Xunit.Sdk.XunitException($"ReceiptMedicalDataSubmission に {name} がない（設計メモ 5節）。"));

    private async Task<(Ready467 R, object Sent)> SentAsync(Func<Masters, System.Text.Json.Nodes.JsonObject[][]>? prescriptions = null)
    {
        var r = await Ready467Async(prescriptions: prescriptions, diseases: dm => [T2dmPrimary(dm), UncodedCured()]);
        await SendMdIdAsync(r);
        return (r, _captured ?? throw new Xunit.Sdk.XunitException("SubmitMedicalDataAsync が呼ばれていない"));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    public void BL4b_AC4_the_adapter_submission_carries_typed_disease_items_next_to_the_drug_items()
    {
        var submission = BillingReflection.Find("ReceiptMedicalDataSubmission");
        var diseases = submission.GetProperty("Diseases") ?? throw new Xunit.Sdk.XunitException("ReceiptMedicalDataSubmission に Diseases がない（設計メモ 5節）。");
        Assert.True(diseases.PropertyType.IsGenericType);
        var item = diseases.PropertyType.GetGenericArguments()[0];
        Assert.Equal("MedicalDataDiseaseItem", item.Name);
        Assert.True(item.IsPublic);
        Assert.NotNull(submission.GetProperty("Drugs")); // 1つの値に薬と病名を持つ（3節の1：別の送信にしない）
        // 傷病名コード・修飾語コードを素の string で持たない（CLAUDE.md：取り違えると危ない値は専用の型）
        foreach (var p in item.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name.Contains("Code", StringComparison.Ordinal)))
            Assert.NotEqual(typeof(string), p.PropertyType);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_AC4_C15_the_disease_items_arrive_at_the_mock_unchanged_in_the_same_record_as_the_drugs()
    {
        var (r, sent) = await SentAsync();
        var diseases = ListOf(sent, "Diseases").Cast<object>().Select(MdMock.Leaves).ToList();
        Assert.Equal(2, diseases.Count);
        Assert.Single(ListOf(sent, "Drugs"));
        Assert.Contains(diseases, x => x.Contains(T2dmClaim) && x.Contains("9101") && x.Contains("9103"));
        Assert.Contains(diseases, x => x.Contains(UncodedClaim) && x.Contains(UncodedName));

        var received = Assert.Single(Md().Received(r.S.Tenant.Id));
        foreach (var item in diseases)
            foreach (var value in item) Assert.Contains(value, received); // 傷病名コード・修飾語・開始日・疑い・主病・転帰を変えずに持つ
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL4b_AC4_C12_a_second_disease_only_medical_data_on_the_same_key_is_unknown_duplicate_suspected()
    {
        var (r, sent) = await SentAsync(_ => []);
        Assert.Empty(ListOf(sent, "Drugs"));

        var again = await SubmitAsync(sent);

        Assert.Equal("Unknown", again.GetType().Name);
        Assert.Contains("DuplicateSuspected", MdMock.Leaves(again));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    public async Task BL4b_AC4_a_medical_data_with_diseases_only_is_accepted_and_one_with_neither_drugs_nor_diseases_is_rejected_E02()
    {
        var (r, sent) = await SentAsync(_ => []);
        Assert.Single(Md().Received(r.S.Tenant.Id));

        var clone = sent.GetType().GetMethod("<Clone>$")!.Invoke(sent, null)!;
        var diseasesProperty = clone.GetType().GetProperty("Diseases")!;
        diseasesProperty.SetValue(clone, Activator.CreateInstance(typeof(List<>).MakeGenericType(diseasesProperty.PropertyType.GetGenericArguments()[0])));
        clone.GetType().GetProperty("Patient")?.SetValue(clone, BillingReflection.Make(BillingReflection.Find("ExternalPatientNumber"), NewNumber()));

        var empty = await SubmitAsync(clone);

        Assert.Equal("Rejected", empty.GetType().Name);
        Assert.Contains("E02", MdMock.Leaves(empty));
    }

    [Fact]
    [Trait("Req", "REQ-503-7")]
    public async Task BL4b_AC4_the_mock_fault_for_diseases_only_remaining_returns_partial_diseases_and_keeps_the_record()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var number = FaultNumber(s.Tenant.Id, "MedicalDataPartialDiseasesOnly", today); // 推測 (P3)
        var r = await Ready467Async(setup: s, number: number);

        var state = await SendMdOkAsync(r.R);

        Assert.Equal("partial", Status(state));
        Assert.Equal(["diseases"], ((System.Text.Json.Nodes.JsonArray?)state["partialRegistered"] ?? []).Select(x => (string?)x).ToArray());
        Assert.Equal(1, Md().LiveCount(s.Tenant.Id)); // 相手に一部が残っている（BL-5 の削除の相手になる。BL-4 の薬だけ残る形と同じ）
    }
}
