using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Zero.Kernel.Identifiers;
using Zero.Modules.BillingLink;
using Zero.ReceiptSystem.Mock;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #428 の受入条件8 の補い（実装の PR で足した。PR #457 のレビューの申し送り）：試験用の手段の型 <see cref="MockReceiptSystemControl"/> は DI に登録しないが、
/// 製品のコードが直接 <c>new</c> して呼べば、DI を見る守り（<see cref="Issue428NoHttpSurfaceTests"/>）を抜けられる。製品のコード（src/）でこの型を使ってよいのは、
/// 模擬の相手のアセンブリ自身と、開発の環境の組み立て（どの医療機関でも知る符号を入れる <c>KnowForEveryTenant</c> だけ）であることを、ソースで見る。
/// あわせて、開発の環境の組み立てが入れる符号が、開発の初期データ（--seed-dev-data）の対応表の符号と同じで、試験の環境では入らないことを確かめる。
/// </summary>
public sealed class Issue428ControlUsageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-108")]
    public void AC8_product_code_uses_the_mock_control_only_in_the_mock_assembly_and_for_the_development_codes_of_the_registration()
    {
        var src = Path.Combine(RepositoryRoot(), "src");
        var users = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains(nameof(MockReceiptSystemControl), StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(src, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("Zero.ReceiptSystem.Mock/", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(["Zero.Api/ReceiptSystemAdapterRegistration.cs"], users);
        var registration = File.ReadAllText(Path.Combine(src, "Zero.Api", "ReceiptSystemAdapterRegistration.cs"));
        string[] forbidden = [".Know(", ".Arrange(", ".AddTwoVisitsOnSameKey(", ".CreateReceiptSideVisit(", ".FixReceiptSide(", ".CancelReceiptSide("];
        Assert.All(forbidden, call => Assert.DoesNotContain(call, registration, StringComparison.Ordinal));
        Assert.Contains(".KnowForEveryTenant(", registration, StringComparison.Ordinal);
    }

    private static MockReceiptSystem Registered(string environmentName)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["BillingLink:Adapter"] = "mock" }).Build();
        var services = new ServiceCollection();
        services.AddReceiptSystemAdapter(configuration, new Environment(environmentName));
        return services.BuildServiceProvider().GetRequiredService<MockReceiptSystem>();
    }

    private static ReceiptVisitSubmission Submission(Guid tenant, string physician, string department) =>
        (ReceiptVisitSubmission)M3Port.MakeSubmission(tenant, $"K{Guid.NewGuid():N}"[..12], new DateOnly(2026, 12, 8), department, new TimeOnly(9, 15, 0), physician);

    [Theory]
    [Trait("Req", "REQ-501-5")]
    [InlineData("Development")]
    [InlineData("LocalCompose")]
    public async Task AC1_in_the_development_environments_the_mock_knows_the_codes_the_development_seed_links_for_any_clinic(string environmentName)
    {
        var mock = Registered(environmentName);
        var tenant = Guid.NewGuid();

        foreach (var physician in DevelopmentSeed.BillingPhysicianCodes())
        {
            foreach (var department in DevelopmentSeed.BillingDepartmentCodes())
            {
                var outcome = await mock.SubmitVisitAsync(Submission(tenant, physician.Value, department.Value), Ct);
                Assert.IsType<ReceiptSubmitOutcome.Accepted>(outcome);
            }
        }

        var unknown = await mock.SubmitVisitAsync(Submission(tenant, "D9999", "01"), Ct);
        Assert.Equal("14", Assert.IsType<ReceiptSubmitOutcome.Rejected>(unknown).Code.Value); // 知らない医師コードは開発の環境でも拒む
        Assert.Equal(9, DevelopmentSeed.BillingPhysicianCodes().Count); // 医師の利用者（本体1・予備7・医師B）の数だけ（SeedBillingLinksAsync と同じ並び）
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    public async Task AC1_in_the_testing_environment_the_registration_puts_no_codes_in()
    {
        var mock = Registered("Testing");

        var outcome = await mock.SubmitVisitAsync(Submission(Guid.NewGuid(), "D0001", "01"), Ct);

        Assert.Equal("13", Assert.IsType<ReceiptSubmitOutcome.Rejected>(outcome).Code.Value); // 試験の工場が医療機関ごとに入れる
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC7_an_inquiry_with_a_known_reference_of_another_patient_in_the_same_clinic_is_not_found_as_that_visit()
    {
        // 同じ医療機関で、別の患者の受付の識別子を照会に使ったとき（PR #457 の臨床安全の推奨1）：Found で返すと、BL-3 の内容の比べ（医師・診療科・受付時刻）では
        // 患者の取り違えに気づけない。模擬は Found にせず Unknown（どの受付が ZERO の送信のものか言い切れない）を返す。決め方は architect と設計メモ 5節で決める（PR 本文）。
        var adapter = MockFactory.CreateKnowingTestCodes();
        var tenant = Guid.NewGuid();
        var sentA = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(tenant, "K42800001", new DateOnly(2026, 12, 8), "01", new TimeOnly(9, 15, 0), "D0001"), Ct);
        Assert.True(sentA.IsAccepted, sentA.ToString());

        var asB = await M3Port.FindAsync(adapter, M3Port.MakeQuery(tenant, "K42800002", new DateOnly(2026, 12, 8), "01", new TimeOnly(9, 15, 0), sentA.VisitRef), Ct);

        Assert.False(asB.IsFound, "別の患者の受付の識別子で照会して Found になった：" + asB);
        Assert.Equal(("Unknown", "AmbiguousMatch"), (asB.Kind, asB.Cause));
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Zero.Api";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
