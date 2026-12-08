using System.Reflection;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #427（BL-1）の受入試験：部品の口の型（設計メモ 5節）。<c>ReceiptPhysicianCode</c> は値を <c>ToString()</c> に出さず、形に合わない値と末尾の改行を拒む。
/// <c>ReceiptVisitSubmission</c> は <c>VisitTime</c>（TimeOnly）を持ち、医師コードを string でなく <c>ReceiptPhysicianCode</c> で持つ。
/// 実装の PR で Status=Pending を外す。既存の <c>BillingReflection.MakeSubmission</c> は、引数の String を null にして医師コードを作っているので、実装の PR で型に合わせて直す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue427TypesTests
{
    [Fact]
    [Trait("Req", "REQ-501-6")]
    [Trait("Hazard", "HZ-106")]
    public void REQ501_6_ReceiptPhysicianCode_does_not_show_its_value_in_ToString_and_keeps_it_in_Value()
    {
        var type = BillingReflection.Find("ReceiptPhysicianCode");

        var made = BillingReflection.Make(type, "D0001");

        Assert.DoesNotContain("D0001", made.ToString()!, StringComparison.Ordinal);
        Assert.Equal("D0001", BillingReflection.Flat(made));
        Assert.Contains("ReceiptPhysicianCode", made.ToString()!, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "REQ-501-6")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("D 001")]
    [InlineData("D0001\n")] // 末尾の改行（正規表現の $ は改行の前に合う。\z で縛る）
    [InlineData("D-0001")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")] // 21文字
    [InlineData("ＤＯＯＯ１")]
    public void REQ501_6_ReceiptPhysicianCode_refuses_values_that_do_not_fit_the_shape(string value)
    {
        Assert.Null(BillingReflection.TryMake(BillingReflection.Find("ReceiptPhysicianCode"), value));
    }

    [Theory]
    [Trait("Req", "REQ-501-6")]
    [InlineData("D")]
    [InlineData("d0001")]
    [InlineData("ABCDEFGHIJKLMNOPQRST")] // 20文字
    [InlineData("0123456789")]
    public void REQ501_6_ReceiptPhysicianCode_accepts_values_of_its_shape(string value)
    {
        Assert.NotNull(BillingReflection.TryMake(BillingReflection.Find("ReceiptPhysicianCode"), value));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public void REQ501_1_the_visit_submission_carries_a_TimeOnly_visit_time_and_a_typed_physician_code()
    {
        var submission = BillingReflection.Find("ReceiptVisitSubmission");
        var properties = submission.GetProperties(BindingFlags.Public | BindingFlags.Instance);

        var visitTime = Assert.Single(properties, p => p.Name == "VisitTime");
        Assert.Equal(typeof(TimeOnly), visitTime.PropertyType);

        var physician = properties.Where(p => p.PropertyType.Name == "ReceiptPhysicianCode").ToList();
        Assert.Single(physician); // 型つきで 1 つ（string? の PhysicianCode は残さない）
        Assert.DoesNotContain(properties, p => p.PropertyType == typeof(string) && p.Name.Contains("Physician", StringComparison.Ordinal));
        Assert.Null(Nullable.GetUnderlyingType(physician[0].PropertyType)); // null になれない（M3 の来院の送信は必ず医師コードを持つ）
    }

    [Fact]
    [Trait("Req", "REQ-501-6")]
    [Trait("Hazard", "HZ-106")]
    public void REQ501_6_the_visit_submission_ToString_does_not_show_the_physician_code_or_the_visit_time()
    {
        var submission = BillingReflection.Find("ReceiptVisitSubmission");
        var ctor = submission.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var tenant = Guid.Parse("0a427000-0000-4000-8000-000000000001");
        var args = ctor.GetParameters().Select(p => p.ParameterType.Name switch
        {
            "TenantId" => (object)new Zero.Kernel.Identifiers.TenantId(tenant),
            "BillingSubmissionId" => BillingReflection.MakeId(p.ParameterType, Guid.Parse("0a427000-0000-4000-8000-0000000000aa")),
            "Int32" => 1,
            "EncounterId" => BillingReflection.MakeId(p.ParameterType, Guid.NewGuid()),
            "ExternalPatientNumber" => BillingReflection.Make(p.ParameterType, "ZQ7731X"),
            "DateOnly" => new DateOnly(2026, 12, 4),
            "TimeOnly" => new TimeOnly(8, 55, 17),
            "ReceiptDepartmentCode" => BillingReflection.Make(p.ParameterType, "ZD7731Q"),
            "StaffId" => BillingReflection.MakeId(p.ParameterType, Guid.NewGuid()),
            "ReceiptPhysicianCode" => BillingReflection.Make(p.ParameterType, "D0001"),
            "ReceiptVisitKind" => Enum.Parse(p.ParameterType, "First"),
            _ => throw new Xunit.Sdk.XunitException($"ReceiptVisitSubmission の引数 {p.ParameterType.Name} を作れない（設計メモ 5節の並びと違う）。"),
        }).ToArray();

        var text = ctor.Invoke(args).ToString()!;

        Assert.DoesNotContain("D0001", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ZQ7731X", text, StringComparison.Ordinal);
        Assert.DoesNotContain("08:55", text, StringComparison.Ordinal);
        Assert.DoesNotContain("8:55", text, StringComparison.Ordinal);
    }
}
