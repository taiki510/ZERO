using Microsoft.Extensions.Configuration;
using Zero.Api;

namespace Zero.Api.Tests.BillingLink;

/// <summary>#427（BL-1）の受入試験：開発の初期データ（<c>--seed-dev-data</c>）に医師2人の対応と診療科の対応が入る（通し試験 #247 が通るため）。他の試験と行を混ぜないよう別のクラスにした。</summary>
[Trait("Status", "Pending")]
public sealed class Issue427DevSeedTests : Issue427Base
{
    [Fact]
    [Trait("Req", "REQ-501-1")]
    public async Task development_seed_data_includes_two_physician_links_and_a_link_for_every_active_department()
    {
        _ = NewBrowser(); // 起動して移行を当てる
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = Root.Database.OwnerConnectionString }).Build();

        var exit = await OperatorCommands.TryRunAsync(["--seed-dev-data"], config, TestHostEnvironment.Testing, TextReader.Null, TextWriter.Null, Ct);

        Assert.Equal(0, exit);
        var physicians = await AdminValueAsync<long>("SELECT count(*) FROM billing_link.physician_link_current");
        var departments = await AdminValueAsync<long>("SELECT count(*) FROM billing_link.department_link_current");
        var activeDepartments = await AdminValueAsync<long>("SELECT count(*) FROM reception.department WHERE active");
        Assert.True(physicians >= 2, $"開発の初期データに医師の対応が {physicians} 件しかない（2人分が要る）");
        Assert.True(departments >= 1 && departments == activeDepartments, $"診療科の対応 {departments} 件、有効な診療科 {activeDepartments} 件");
    }
}
