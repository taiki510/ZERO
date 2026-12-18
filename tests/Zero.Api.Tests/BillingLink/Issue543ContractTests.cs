using System.Collections;
using System.Reflection;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #543（M3-14、リスクA）の受入試験 LN-11：組C の C15（検査・栄養指導の明細も送った値のまま届く。栄養指導の明細に算定の項目がない）と
/// C18（検査か栄養指導だけの中途データ（薬・病名なし）を受け付ける）。billing-medical-data.md 12.9。
/// API で送った実物の送信（ReceiptMedicalDataSubmission）を部品の包みで写し取り、模擬の相手に直接当てる（#430・#467 の台本の試験と同じ形）。
/// 項目の名前（Labs・Nutrition）と型の名前（MedicalDataLabItem・MedicalDataNutritionItem）は推測 (5)。実装より先に qa が書いた。
/// </summary>
public sealed class Issue543ContractTests : Issue543Base
{
    private object? _captured;

    private void Capture() =>
        Next("SubmitMedicalDataAsync", (method, args, inner) =>
        {
            _captured ??= args[0];
            try
            {
                return method.Invoke(inner, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        });

    private async Task<object> SubmitDirectAsync(object submission)
    {
        var info = MockObject().GetType().GetMethod("SubmitMedicalDataAsync")!;
        var task = (Task)info.Invoke(MockObject(), [submission, Ct])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    private static IList ListOf(object submission, string name) =>
        (IList)(submission.GetType().GetProperty(name)?.GetValue(submission) ?? throw new Xunit.Sdk.XunitException($"ReceiptMedicalDataSubmission に {name} がない（12.9。推測 (5)）。"));

    private static void EmptyOut(object submission, string name)
    {
        var property = submission.GetType().GetProperty(name)!;
        property.SetValue(submission, Activator.CreateInstance(typeof(List<>).MakeGenericType(property.PropertyType.GetGenericArguments()[0])));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    public void LN11_the_adapter_submission_carries_typed_lab_and_nutrition_items_and_the_nutrition_item_has_no_claim_or_content_member()
    {
        var submission = BillingReflection.Find("ReceiptMedicalDataSubmission");
        foreach (var (name, type) in new[] { ("Labs", "MedicalDataLabItem"), ("Nutrition", "MedicalDataNutritionItem") })
        {
            var property = submission.GetProperty(name) ?? throw new Xunit.Sdk.XunitException($"ReceiptMedicalDataSubmission に {name} がない（12.9）。");
            Assert.True(property.PropertyType.IsGenericType, $"{name} が一覧の型でない");
            var item = property.PropertyType.GetGenericArguments()[0];
            Assert.Equal(type, item.Name);
            Assert.True(item.IsPublic);
        }

        Assert.NotNull(submission.GetProperty("Drugs")); // 1つの値に薬・病名・検査・栄養指導を持つ（別の送信にしない）
        Assert.NotNull(submission.GetProperty("Diseases"));
        var nutrition = submission.GetProperty("Nutrition")!.PropertyType.GetGenericArguments()[0];
        var forbidden = new[] { "Subjective", "Objective", "Assessment", "Plan", "Claim", "Fee", "Point", "Body", "Content", "Note" };
        var found = nutrition.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Where(n => forbidden.Any(f => n.Contains(f, StringComparison.Ordinal))).ToList();
        Assert.True(found.Count == 0, $"栄養指導の明細に記録の中身・算定の項目がある（12.4・12.9）：{string.Join(",", found)}");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-531")]
    public async Task LN11_C15_lab_and_nutrition_items_arrive_at_the_mock_as_sent_in_the_same_record_as_the_drugs()
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c, Fpg), Lab(SameDay, Ldl) with { Destination = "inside" }]);
        await FinalizedNgAsync(r);
        Capture();
        await SendMdIdAsync(r.X);
        var sent = _captured ?? throw new Xunit.Sdk.XunitException("SubmitMedicalDataAsync が呼ばれていない");

        var labs = ListOf(sent, "Labs").Cast<object>().Select(MdMock.Leaves).ToList();
        var nutrition = ListOf(sent, "Nutrition").Cast<object>().Select(MdMock.Leaves).ToList();
        Assert.Equal(3, labs.Count);
        Assert.Single(nutrition);
        Assert.Single(ListOf(sent, "Drugs"));
        foreach (var (code, destination) in new[] { (Hba1c, "outside"), (Fpg, "outside"), (Ldl, "inside") })
        {
            var claim = (await ClaimCodeOfAsync(r.LabOf(code).Release, code))!;
            Assert.True(labs.Any(x => x.Contains(claim) && x.Any(v => v.Contains(destination, StringComparison.OrdinalIgnoreCase))),
                $"{code}：請求用コード {claim} と {destination} を持つ明細がない（部品の値。12.9）");
        }

        var received = Assert.Single(ReceivedRaw(r.S.Tenant.Id));
        var receivedLabs = ReceivedItemsOf(received, "Labs");
        var receivedNutrition = ReceivedItemsOf(received, "Nutrition");
        Assert.Equal(labs.Select(x => string.Join("|", x)).Order(StringComparer.Ordinal), receivedLabs.Select(x => string.Join("|", x)).Order(StringComparer.Ordinal));
        Assert.Equal(nutrition.Select(x => string.Join("|", x)).Order(StringComparer.Ordinal), receivedNutrition.Select(x => string.Join("|", x)).Order(StringComparer.Ordinal));
        var leaves = string.Join("\n", MdMock.Leaves(received));
        foreach (var ng in new[] { NgS, NgO, NgA, NgP })
            Assert.DoesNotContain(ng, leaves, StringComparison.Ordinal); // 4欄の中身は相手に届かない
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [InlineData("labs_only")]
    [InlineData("nutrition_only")]
    public async Task LN11_C18_a_medical_data_with_only_labs_or_only_nutrition_is_accepted_by_the_mock_and_one_with_nothing_is_rejected(string kind)
    {
        var labsOnly = kind == "labs_only";
        var r = await Ready543Async(ReceiptSystemOwner, prescriptions: _ => [], labs: labsOnly ? [Lab(SameDay, Hba1c)] : []);
        if (!labsOnly) await FinalizedNgAsync(r);
        Capture();
        await SendMdIdAsync(r.X);
        var sent = _captured ?? throw new Xunit.Sdk.XunitException("SubmitMedicalDataAsync が呼ばれていない");
        Assert.Empty(ListOf(sent, "Drugs"));
        Assert.Empty(ListOf(sent, "Diseases"));
        Assert.Single(ReceivedRaw(r.S.Tenant.Id));

        // 同じ形の別の患者の件を、模擬の相手に直接当てる（API の 409 medical-data-empty の前の、相手の側の約束）
        var clone = sent.GetType().GetMethod("<Clone>$")!.Invoke(sent, null)!;
        clone.GetType().GetProperty("Patient")?.SetValue(clone, BillingReflection.Make(BillingReflection.Find("ExternalPatientNumber"), NewNumber()));
        clone.GetType().GetProperty("IdempotencyKey")?.SetValue(clone, Guid.NewGuid());
        var accepted = await SubmitDirectAsync(clone);
        Assert.Equal("Accepted", accepted.GetType().Name);

        var empty = sent.GetType().GetMethod("<Clone>$")!.Invoke(sent, null)!;
        empty.GetType().GetProperty("Patient")?.SetValue(empty, BillingReflection.Make(BillingReflection.Find("ExternalPatientNumber"), NewNumber()));
        empty.GetType().GetProperty("IdempotencyKey")?.SetValue(empty, Guid.NewGuid());
        EmptyOut(empty, "Labs");
        EmptyOut(empty, "Nutrition");
        var rejected = await SubmitDirectAsync(empty);
        Assert.Equal("Rejected", rejected.GetType().Name);
        Assert.Contains("E02", MdMock.Leaves(rejected));
    }
}
