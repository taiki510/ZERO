namespace Zero.Api.Tests;

/// <summary>
/// テストの準備（TestDatabase.RolesReady）が、開発用・CI用でないサーバーのロールを書き換えないこと（#105。PR #104 セキュリティレビュー推奨2）。
/// DBにはつながない。
/// </summary>
public sealed class TestDatabaseHostTests
{
    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("Host=localhost;Port=55432;Username=zero;Password=zero_dev")]
    [InlineData("Host=127.0.0.1;Username=zero")]
    [InlineData("Host=postgres;Username=zero")]
    [InlineData("Host=LOCALHOST;Username=zero")]
    [InlineData("Host=localhost:55432,127.0.0.1:5432;Username=zero")]
    public void NFR015_2_role_changes_are_allowed_on_the_development_and_ci_servers(string server)
    {
        TestDatabase.EnsureServerMayHaveItsRolesChanged(server, allowRoleChanges: null);
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("Host=db.example.invalid;Username=zero")]
    [InlineData("Host=10.0.0.5;Username=zero")]
    [InlineData("Host=localhost.example.invalid;Username=zero")]
    [InlineData("Host=localhost,db.example.invalid;Username=zero")] // 1つでも許していないホストがあれば止める
    [InlineData("Host=/var/run/postgresql;Username=zero")]
    [InlineData("Username=zero")]
    public void NFR015_2_role_changes_stop_on_any_other_server_without_the_explicit_permission(string server)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => TestDatabase.EnsureServerMayHaveItsRolesChanged(server, allowRoleChanges: null));
        Assert.Contains(TestDatabase.AllowRoleChangesVariable, ex.Message, StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(() => TestDatabase.EnsureServerMayHaveItsRolesChanged(server, allowRoleChanges: "true"));
        Assert.Throws<InvalidOperationException>(() => TestDatabase.EnsureServerMayHaveItsRolesChanged(server, allowRoleChanges: "0"));
        TestDatabase.EnsureServerMayHaveItsRolesChanged(server, allowRoleChanges: "1");
    }
}
