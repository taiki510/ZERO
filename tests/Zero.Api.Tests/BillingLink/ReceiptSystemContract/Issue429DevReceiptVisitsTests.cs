using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

using Zero.ReceiptSystem.Mock;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #429（BL-3）の受入試験：#428 から持ち越した「開発の初期データからレセコンの側の受付を作れること」（設計メモ 6.6 の1行目、M3B-16）。
/// 開発の環境（Development・LocalCompose）の組み立てでは、模擬の相手が、どの医療機関でも、ある日に初めて触れられたときに、
/// 患者番号 RS0001（識別情報が開発の手引きの患者と合う）と RS0002（合わない）の受付を置く。診療科 01、医師コード D0001、受付時刻は秒が0、
/// 受付の識別子は dev-RS0001-yyyyMMdd の形（アプリを起動し直しても同じ受付を指す）。Testing では置かない。
/// 設計メモが決めていなくて推測した点：識別子の yyyyMMdd は受付の診療日。RS0001・RS0002 の識別情報の値は手引きに書くもので、ここでは「両方の受付が識別情報を持つ」ことだけを見る。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue429DevReceiptVisitsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateOnly Day = new(2026, 12, 9);

    private static MockReceiptSystem Registered(string environmentName)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["BillingLink:Adapter"] = "mock" }).Build();
        var services = new ServiceCollection();
        services.AddReceiptSystemAdapter(configuration, new Environment(environmentName));
        return services.BuildServiceProvider().GetRequiredService<MockReceiptSystem>();
    }

    [Theory]
    [Trait("Req", "REQ-503-3")]
    [InlineData("Development")]
    [InlineData("LocalCompose")]
    public async Task M3B16_in_the_development_environments_the_mock_places_RS0001_and_RS0002_for_any_clinic_with_stable_references(string environmentName)
    {
        var mock = Registered(environmentName);
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();

        var listA = await M3Port.ListAsync(mock, tenantA, Day, Ct);
        Assert.True(listA.IsListed, listA.ToString());
        foreach (var number in new[] { "RS0001", "RS0002" })
        {
            var item = Assert.Single(listA.Items, i => i.Patient == number);
            Assert.Equal($"dev-{number}-{Day:yyyyMMdd}", item.Ref);
            Assert.Equal("01", item.Department);
            Assert.Equal("D0001", item.Facts?.Physician);
            Assert.Equal(0, item.Facts?.VisitTime?.Second);
            Assert.True(item.HasIdentity, $"{number} の受付は識別情報（氏名カナ・生年月日）を持つ");
        }

        // 2回目に触れても増えない。別の医療機関にも同じ受付が置かれる（医療機関ごとに分かれた記憶）
        Assert.Equal(listA.Items.Count, (await M3Port.ListAsync(mock, tenantA, Day, Ct)).Items.Count);
        var listB = await M3Port.ListAsync(mock, tenantB, Day, Ct);
        Assert.Equal(listA.Items.Select(i => i.Ref).Order(StringComparer.Ordinal), listB.Items.Select(i => i.Ref).Order(StringComparer.Ordinal));

        // 起動し直した（新しい模擬）でも同じ識別子
        var restarted = await M3Port.ListAsync(Registered(environmentName), tenantA, Day, Ct);
        Assert.Equal(listA.Items.Select(i => i.Ref).Order(StringComparer.Ordinal), restarted.Items.Select(i => i.Ref).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task M3B16_in_the_testing_environment_the_mock_places_no_receipt_side_visits()
    {
        var list = await M3Port.ListAsync(Registered("Testing"), Guid.NewGuid(), Day, Ct);
        Assert.True(list.IsListed, list.ToString());
        Assert.DoesNotContain(list.Items, i => i.Patient.StartsWith("RS", StringComparison.Ordinal));
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Zero.Api";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}