using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Zero.Api.Tests.Auth;

/// <summary>NFR-060 の2：本番の構成では、deploy/compose.yaml の開発用DBの資格情報が使えない（起動・運用者の手順を止める）。</summary>
public sealed partial class DevelopmentCredentialGuardTests
{
    private static IConfiguration Config(params (string Name, string Value)[] connectionStrings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(connectionStrings.Select(c => new KeyValuePair<string, string?>($"ConnectionStrings:{c.Name}", c.Value)))
            .Build();

    [Theory]
    [InlineData("Zero", "Host=db;Database=zero;Username=zero_app_login;Password=zero_app_dev")]
    [InlineData("ZeroMigration", "Host=db;Database=zero;Username=zero_owner;Password=zero_owner_dev")]
    [InlineData("ZeroAdmin", "Host=db;Database=zero;Username=zero;Password=zero_dev")]
    [InlineData("Zero", "Host=db;Database=zero;Username=zero_app_login;Password= zero_app_dev ")]
    [Trait("Req", "NFR-060-2")]
    public void NFR060_2_production_refuses_to_start_with_a_development_database_password(string name, string connectionString)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            DevelopmentCredentialGuard.EnsureNotUsed(Config((name, connectionString)), new TestHostEnvironment("Production")));

        Assert.Contains($"ConnectionStrings:{name}", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("_dev", ex.Message.Replace("ASPNETCORE_ENVIRONMENT=Development", "", StringComparison.Ordinal), StringComparison.Ordinal); // 値そのものは出さない
    }

    [Fact]
    [Trait("Req", "NFR-060-2")]
    public void NFR060_2_any_environment_other_than_development_and_testing_counts_as_production()
    {
        var config = Config(("Zero", "Host=db;Username=zero_app_login;Password=zero_app_dev"));

        Assert.Throws<InvalidOperationException>(() => DevelopmentCredentialGuard.EnsureNotUsed(config, new TestHostEnvironment("Staging")));
        DevelopmentCredentialGuard.EnsureNotUsed(config, new TestHostEnvironment("Development"));
        DevelopmentCredentialGuard.EnsureNotUsed(config, TestHostEnvironment.Testing);
    }

    [Fact]
    [Trait("Req", "NFR-060-2")]
    public void NFR060_2_the_local_compose_environment_allows_the_development_passwords_but_keeps_the_database_role_guard()
    {
        // 手元の compose は専用の環境名で動かす（authentication.md 10節）。開発用DBのパスワードは通すが、
        // 実行用の起動に移行用・管理用の接続文字列が紛れ込んだら止める確かめ（ADR-0013）は本番と同じに効く（コードレビュー必須2）。
        var compose = new TestHostEnvironment(DevelopmentCredentialGuard.LocalComposeEnvironment);
        DevelopmentCredentialGuard.EnsureNotUsed(Config(("Zero", "Host=db;Username=zero_app_login;Password=zero_app_dev")), compose);

        foreach (var extra in new[] { "ZeroMigration", "ZeroAdmin" })
        {
            var config = Config(("Zero", "Host=db;Username=zero_app_login;Password=zero_app_dev"), (extra, "Host=db;Username=zero_owner;Password=zero_owner_dev"));
            var ex = Assert.Throws<InvalidOperationException>(() => DatabaseRoleGuard.EnsureNoExtraCredentials(config, compose));
            Assert.Contains($"ConnectionStrings:{extra}", ex.Message, StringComparison.Ordinal);
        }

        // 名前の大文字小文字を変えても同じ環境（ASP.NET Core の環境名の比較は大文字小文字を区別しない）。それ以外の似た名前は本番扱い。
        DevelopmentCredentialGuard.EnsureNotUsed(Config(("Zero", "Password=zero_app_dev")), new TestHostEnvironment("localcompose"));
        Assert.Throws<InvalidOperationException>(() =>
            DevelopmentCredentialGuard.EnsureNotUsed(Config(("Zero", "Password=zero_app_dev")), new TestHostEnvironment("LocalComposeProd")));
    }

    [Fact]
    [Trait("Req", "NFR-060-2")]
    public void NFR060_2_the_bootstrap_role_passwords_are_checked_too_and_other_passwords_pass()
    {
        var production = new TestHostEnvironment("Production");
        Assert.Throws<InvalidOperationException>(() =>
            DevelopmentCredentialGuard.EnsureNotUsed(Config(), production, ("ZERO_DB_OWNER_PASSWORD", "zero_owner_dev")));

        DevelopmentCredentialGuard.EnsureNotUsed(
            Config(("Zero", "Host=db;Username=zero_app_login;Password=Kakuu-Prod-Pass-01")), production, ("ZERO_DB_APP_PASSWORD", "Kakuu-Prod-Pass-02"));
    }

    [Fact]
    [Trait("Req", "NFR-060-2")]
    public async Task NFR060_2_operator_commands_in_production_stop_before_touching_the_database_with_development_passwords()
    {
        var config = Config(("ZeroMigration", "Host=127.0.0.1;Port=1;Username=zero_owner;Password=zero_owner_dev"));

        // 接続先は存在しないポート。確かめが先に止めるので、接続の失敗まで進まない（終了コード1と、確かめの文言）。
        var error = new StringWriter();
        var original = Console.Error;
        Console.SetError(error);
        try
        {
            Assert.Equal(1, await OperatorCommands.TryRunAsync(["--migrate"], config, new TestHostEnvironment("Production"), TextReader.Null, TestContext.Current.CancellationToken));
        }
        finally
        {
            Console.SetError(original);
        }

        Assert.Contains("NFR-060 の2", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NFR-060-2")]
    public void NFR060_2_the_list_of_development_passwords_matches_deploy_compose_yaml()
    {
        // compose.yaml の値を変えたのに一覧を直し忘れると、確かめが素通りになる。
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "CLAUDE.md"))) root = root.Parent;
        var compose = File.ReadAllText(Path.Combine(root!.FullName, "deploy", "compose.yaml"));

        var found = PasswordInCompose().Matches(compose).Select(m => m.Groups["value"].Value.Trim('"', ' ')).ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(found);
        Assert.Equal(found.Order(StringComparer.Ordinal), DevelopmentCredentialGuard.DevelopmentPasswords.Order(StringComparer.Ordinal));
    }

    [GeneratedRegex(@"(?:Password=|POSTGRES_PASSWORD:\s*|ZERO_DB_[A-Z]+_PASSWORD:\s*)(?<value>""?[A-Za-z0-9_]+)")]
    private static partial Regex PasswordInCompose();
}
