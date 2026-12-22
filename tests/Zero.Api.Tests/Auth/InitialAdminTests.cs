using System.Net;
using Microsoft.Extensions.Configuration;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// NFR-060 の1（アプリの最初の起動時に、初期の管理者の資格情報を設定しないと使い始められない。既定のパスワードを持つ利用者を同梱しない）。
/// NFR-060 の2（本番の構成で開発用のDB資格情報を使えない）は DevelopmentCredentialGuardTests。
/// 初期の管理者は、医療機関の作成と同じく運用者のコマンド（--create-initial-admin）で作り、HTTP の入口を持たない
/// （tenant-isolation.md 3.4節、authentication.md 7.6節）。qa の受入テスト（PR #115）は HTTP の入口（/api/setup/*）を仮定していたので、
/// 入口を運用者のコマンドに替え、確かめる中身（一度だけ、同時でも1人、弱いパスワードの拒否、パスワードが出ない）は同じにした。
/// </summary>
public sealed class InitialAdminTests : AuthTestBase
{
    private Task<AccessModule.InitialAdmin> CreateInitialAdminAsync(TestTenant tenant, string userId, string password) =>
        AccessModule.CreateInitialAdminAsync(Root.Database.OwnerConnectionString, new TenantId(tenant.Id), TenantCode.Parse(tenant.Code), userId, "試験 管理者", password, Ct);

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_a_fresh_installation_ships_no_user_at_all()
    {
        _ = NewBrowser(); // アプリを起動する（移行は当て済み）

        Assert.Equal(0, await CountUsersAsync());
    }

    [Theory]
    [InlineData("admin", "admin")]
    [InlineData("admin", "password")]
    [InlineData("administrator", "Administrator1")]
    [InlineData("test-admin-01", "changeme")]
    [InlineData("root", "root")]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_no_default_credentials_work_on_a_fresh_installation(string userId, string password)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var browser = NewBrowser();
        await browser.VisitAsync();

        using var response = await browser.PostAsync(AuthApi.Login, new { tenantCode = tenant.Code, userId, password, secondFactorCode = "000000" });
        using var session = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_until_the_operator_creates_the_first_admin_there_is_no_http_way_in_and_the_work_screens_stay_closed()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var browser = NewBrowser();
        await browser.VisitAsync();

        // HTTP で初期の管理者を作る入口はない（あれば、医療機関を作った直後に外から管理者を取られうる）。
        using var setup = await browser.PostAsync("/api/setup/initial-admin", new { tenantCode = tenant.Code, userId = "test-admin-01", displayName = "試験 乗っ取り", password = Password });
        Assert.False(setup.IsSuccessStatusCode);
        Assert.Equal(0, await CountUsersAsync());

        using var session = await browser.GetAsync(AuthApi.Session);
        Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        foreach (var (method, pattern) in BusinessEndpoints())
        {
            using var response = await browser.SendAsync(MethodOf(method), Concretize(pattern), method is "GET" or "HEAD" ? null : new { });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ab1xyz9")]
    [InlineData("password1")]
    [InlineData("test-admin-01Aa9")]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_the_first_admin_cannot_be_created_with_a_weak_or_empty_password(string password)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");

        await Assert.ThrowsAsync<ArgumentException>(() => CreateInitialAdminAsync(tenant, "test-admin-01", password));

        Assert.Equal(0, await CountUsersAsync());
    }

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_setting_the_first_admin_works_once_and_a_second_call_cannot_replace_or_add_an_admin()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var created = await CreateInitialAdminAsync(tenant, "test-admin-01", Password);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateInitialAdminAsync(tenant, "test-admin-02", "Intruder-Pass-1x"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateInitialAdminAsync(tenant, "test-admin-01", "Intruder-Pass-1x"));
        Assert.Equal(1, await CountUsersAsync());

        // 作った管理者は、設定したパスワードと、表示された鍵を登録した認証アプリのコードでログインでき、管理者の権限を持つ。
        var admin = new TestUser(tenant, "test-admin-01", "試験 管理者", Password, Base32(created.SecondFactorSecret), IsAdmin: true);
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(admin, Clock.GetUtcNow());
        var session = await JsonOf(await browser.GetAsync(AuthApi.Session));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal("test-admin-01", session?["userId"]?.GetValue<string>());
        Assert.Contains(AccessModule.AdminPermission, session!["permissions"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.StartsWith("otpauth://totp/", created.OtpAuthUri, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_two_setup_requests_sent_at_the_same_time_create_exactly_one_admin()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");

        var attempts = await Task.WhenAll(Enumerable.Range(0, 5).Select(async i =>
        {
            try
            {
                await CreateInitialAdminAsync(tenant, $"test-admin-0{i + 1}", Password);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }));

        Assert.Equal(1, attempts.Count(ok => ok));
        Assert.Equal(1, await CountUsersAsync());
    }

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_the_first_admin_password_is_not_in_the_reply_or_the_logs()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");

        var created = await CreateInitialAdminAsync(tenant, "test-admin-01", Password);

        Assert.DoesNotContain(Password, created.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Logs.Lines, l => l.Contains(Password, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_the_operator_command_reads_the_password_from_standard_input_and_works_once()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = Root.Database.OwnerConnectionString })
            .Build();
        string[] Command(string userId) => ["--create-initial-admin", tenant.Code, userId, "試験 管理者"];

        Assert.Equal(1, await OperatorCommands.TryRunAsync(["--create-initial-admin", tenant.Code, "test-admin-01"], configuration, TestHostEnvironment.Testing, TextReader.Null, Ct)); // 値が足りない
        Assert.Equal(1, await OperatorCommands.TryRunAsync(Command("test-admin-01"), configuration, TestHostEnvironment.Testing, new StringReader("short1\n"), Ct)); // 弱い
        Assert.Equal(1, await OperatorCommands.TryRunAsync(["--create-initial-admin", "no-such-clinic", "test-admin-01", "試験 管理者"], configuration, TestHostEnvironment.Testing, new StringReader(Password + "\n"), Ct));
        Assert.Equal(0, await CountUsersAsync());

        Assert.Equal(0, await OperatorCommands.TryRunAsync(Command("test-admin-01"), configuration, TestHostEnvironment.Testing, new StringReader(Password + "\n"), Ct));
        Assert.Equal(1, await OperatorCommands.TryRunAsync(Command("test-admin-02"), configuration, TestHostEnvironment.Testing, new StringReader(Password + "\n"), Ct)); // 二度目
        Assert.Equal(1, await CountUsersAsync());
    }

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_the_operator_command_output_shows_the_second_factor_key_once_but_never_the_password()
    {
        // 所有者の接続で動くこの経路はアプリのログに書かないので、ログではなく、コマンドの出力そのものを照らす（コードレビュー推奨6）。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = Root.Database.OwnerConnectionString })
            .Build();
        var output = new StringWriter();

        var exit = await OperatorCommands.TryRunAsync(
            ["--create-initial-admin", tenant.Code, "test-admin-01", "試験 管理者"], configuration, TestHostEnvironment.Testing, new StringReader(Password + "\n"), output, Ct);

        var text = output.ToString();
        Assert.Equal(0, exit);
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        Assert.Single(text.Split('\n'), line => line.StartsWith("otpauth://totp/", StringComparison.Ordinal));
        Assert.Contains("--rm", text, StringComparison.Ordinal); // 鍵がコンテナの記録に残ることへの注意
    }

    private static byte[] Base32(string text)
    {
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in text)
        {
            buffer = (buffer << 5) | Alphabet.IndexOf(c, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }

        return [.. bytes];
    }
}
