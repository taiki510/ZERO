using System.Reflection;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #428（BL-2、リスクA）の受入試験：レセコンの受付の患者の識別情報（氏名カナ・生年月日）を <c>ToString()</c> に出さない
/// （docs/specs/billing-link-m3.md 5節の <c>ReceiptPatientIdentity</c>「ToString() は値を伏せる」。CLAUDE.md「ログに患者情報を出さない」）。
/// 受入条件5 で初めて生まれる型なので、伏せる上書きのない record のまま入ると、一覧の行や結果を例外の文・ログに含めた時点で
/// 氏名カナと生年月日が出る（PR #457 のセキュリティの必須2）。既存の <c>Issue427TypesTests</c> の値の型を伏せる試験と同じ流儀。
/// 実装より先に qa が書いた（実装前なので全件失敗する。Status=Pending）。値は架空。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue428IdentityRedactionTests
{
    private const string Kana = "シケン タロウ";

    private static readonly DateOnly Birth = new(1960, 4, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>カナ・生年月日のどれかの形が文に出ていないこと。生年月日は年の4桁で見る（日付の書き方は文化で変わるため）。</summary>
    private static void AssertHidesIdentity(string? text, string what)
    {
        Assert.NotNull(text);
        Assert.DoesNotContain(Kana, text, StringComparison.Ordinal);
        Assert.DoesNotContain("シケン", text, StringComparison.Ordinal);
        Assert.DoesNotContain("タロウ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("1960", text, StringComparison.Ordinal);
        Assert.False(text.Contains("04-01", StringComparison.Ordinal) || text.Contains("04/01", StringComparison.Ordinal),
            $"{what} の ToString() に生年月日の月日が出た");
    }

    private static object MakeIdentity(string? kana, DateOnly? birth)
    {
        var type = BillingReflection.Find("ReceiptPatientIdentity");
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p => (Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType) switch
        {
            var t when t == typeof(string) => (object?)kana,
            var t when t == typeof(DateOnly) => birth,
            var t => throw new Xunit.Sdk.XunitException($"ReceiptPatientIdentity の引数 {t.Name} を作れない（billing-link-m3.md 5節は NameKana と BirthDate）。"),
        }).ToArray();
        return ctor.Invoke(args);
    }

    private static object MakeFacts()
    {
        var type = BillingReflection.Find("ReceiptVisitFacts");
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p => (Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType) switch
        {
            var t when t.Name == "ReceiptPhysicianCode" => BillingReflection.Make(t, "D0001"),
            var t when t.Name == "ReceiptDepartmentCode" => BillingReflection.Make(t, "01"),
            var t when t == typeof(TimeOnly) => (object?)new TimeOnly(9, 15, 0),
            var t => throw new Xunit.Sdk.XunitException($"ReceiptVisitFacts の引数 {t.Name} を作れない（billing-link-m3.md 5節）。"),
        }).ToArray();
        return ctor.Invoke(args);
    }

    private static object MakeListItem(object identity)
    {
        var type = BillingReflection.Find("ReceiptVisitListItem");
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p => (Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType) switch
        {
            var t when t.Name == "ExternalVisitRef" => BillingReflection.Make(t, "20261208-00001"),
            var t when t.Name == "ExternalPatientNumber" => BillingReflection.Make(t, "K00000428"),
            var t when t == typeof(DateOnly) => (object?)new DateOnly(2026, 12, 8),
            var t when t.Name == "ReceiptDepartmentCode" => BillingReflection.Make(t, "01"),
            var t when t.Name == "ReceiptVisitFacts" => MakeFacts(),
            var t when t.Name == "ReceiptPatientIdentity" => identity,
            var t => throw new Xunit.Sdk.XunitException($"ReceiptVisitListItem の引数 {t.Name} を作れない（billing-link-m3.md 5節の並びと違う）。"),
        }).ToArray();
        return ctor.Invoke(args);
    }

    private static object MakeListed(object item)
    {
        var outcome = BillingReflection.Find("ReceiptVisitListOutcome");
        var listed = outcome.Assembly.GetTypes().FirstOrDefault(t => t.Name == "Listed" && outcome.IsAssignableFrom(t))
            ?? throw new Xunit.Sdk.XunitException("ReceiptVisitListOutcome の Listed がない（billing-link-m3.md 5節）。");
        var ctor = listed.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var items = Array.CreateInstance(item.GetType(), 1);
        items.SetValue(item, 0);
        return ctor.Invoke([items]);
    }

    [Fact]
    [Trait("Req", "REQ-103-4")]
    [Trait("Hazard", "HZ-108")]
    public void AC5_the_patient_identity_does_not_show_the_name_kana_or_the_birth_date_in_ToString_but_keeps_them_as_values()
    {
        var identity = MakeIdentity(Kana, Birth);

        AssertHidesIdentity(identity.ToString(), "ReceiptPatientIdentity");
        var values = identity.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.GetValue(identity)).ToList();
        Assert.Contains(Kana, values);   // 伏せるのは ToString() だけで、値は 6.4 の照らし合わせに使えるまま
        Assert.Contains(Birth, values);
    }

    [Fact]
    [Trait("Req", "REQ-103-4")]
    [Trait("Hazard", "HZ-108")]
    public void AC5_a_list_item_and_the_listed_outcome_holding_a_patient_identity_do_not_show_the_name_kana_or_the_birth_date_in_ToString()
    {
        var item = MakeListItem(MakeIdentity(Kana, Birth));
        var listed = MakeListed(item);

        AssertHidesIdentity(item.ToString(), "ReceiptVisitListItem");
        AssertHidesIdentity(listed.ToString(), "ReceiptVisitListOutcome.Listed");
    }

    [Fact]
    [Trait("Req", "REQ-103-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task AC5_the_list_the_mock_returns_for_a_receipt_side_visit_does_not_show_the_name_kana_or_the_birth_date_in_ToString()
    {
        var adapter = MockFactory.Create();
        var means = new MockTestMeans(adapter);
        var tenant = new Guid(0x428, 0x5, 0, [0, 0, 0, 0, 0, 0, 0, 5]);
        means.Know(tenant, ["D0001"], ["01"]);
        _ = means.CreateReceiptSideVisit(tenant, new ReceiptSideVisit("K00000429", new DateOnly(2026, 12, 8), "01", new TimeOnly(9, 15, 0), "D0001", Kana, Birth));

        var outcome = await M3Port.CallAsync(adapter, "ListVisitsAsync", M3Port.MakeListQuery(tenant, new DateOnly(2026, 12, 8)), Ct);

        var view = ListView.From(outcome);
        var row = Assert.Single(view.Items);
        Assert.Equal((Kana, (DateOnly?)Birth), (row.NameKana, row.BirthDate)); // 値は一覧に載る（M3B12 の試験と同じ）
        AssertHidesIdentity(outcome.ToString(), "模擬の相手が返す一覧の結果");
    }
}
