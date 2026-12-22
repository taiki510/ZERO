using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Zero.Api.Tests.Auth;
using Zero.Modules.Access;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.DevApp;

/// <summary>
/// #164（作業コピーごとに、架空データ入りでアプリを起動する）の受入条件のうち、アプリの側で確かめられるもの。
/// AC1：ログインできる架空の利用者と架空の医療機関が入る。AC4：パスワードと2つ目の要素は開発専用の値で、gitleaks の決まり
/// （Kakuu-Pass-&lt;英数字&gt;）に合い、本番の構成では使えない。起動・ポート・止める・消す（AC2・AC3）は scripts/test-dev-app.sh。
/// </summary>
public sealed partial class DevelopmentSeedTests : AuthTestBase
{
    private static readonly string[] Seed = [DevelopmentSeed.Command];

    /// <summary>ログインできる架空の利用者（AllUsers）のほかに、患者の生成器の登録者「架空 データ生成」（dev-generator。#91）が1人入る。</summary>
    private const int GeneratorUsers = 1;

    private static IConfiguration OwnerConfig(string connectionString) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = connectionString })
            .Build();

    private static TestUser DevUser((string LoginId, string DisplayName, StaffRole Role) user) =>
        new(new TestTenant(Guid.Empty, DevelopmentSeed.TenantCodeText, DevelopmentSeed.TenantDisplayName),
            user.LoginId, user.DisplayName, DevelopmentSeed.Password, DevelopmentSeed.SecondFactorSecret(), user.Role == StaffRole.Admin);

    private Task<int?> RunSeedAsync(IHostEnvironment environment, TextWriter? output = null) =>
        OperatorCommands.TryRunAsync(Seed, OwnerConfig(Root.Database.OwnerConnectionString), environment, TextReader.Null, output ?? TextWriter.Null, Ct);

    [Fact]
    [Trait("Req", "#164-AC1")]
    public async Task Issue164_AC1_seed_adds_a_fictional_clinic_and_one_user_per_role_who_can_log_in()
    {
        _ = NewBrowser(); // アプリを起動する（移行は当て済み）

        Assert.Equal(0, await RunSeedAsync(TestHostEnvironment.Testing));

        Assert.Equal(DevelopmentSeed.AllUsers.Count + GeneratorUsers, await CountUsersAsync());
        foreach (var user in DevelopmentSeed.AllUsers.Select(DevUser))
        {
            var browser = NewBrowser();
            using var response = await browser.LoginAsync(user, Clock.GetUtcNow());
            await AssertWorkspaceAsync(response, user);
        }
    }

    [Fact]
    [Trait("Req", "#164-AC1")]
    public async Task Issue164_AC1_running_the_seed_again_on_the_same_database_changes_nothing()
    {
        _ = NewBrowser();
        Assert.Equal(0, await RunSeedAsync(TestHostEnvironment.Testing));

        var output = new StringWriter();
        Assert.Equal(0, await RunSeedAsync(TestHostEnvironment.Testing, output));

        Assert.Equal(DevelopmentSeed.AllUsers.Count + GeneratorUsers, await CountUsersAsync());
        Assert.Contains("すでに入っています", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "#396-AC1")]
    public async Task Issue396_AC1_seed_adds_a_fictional_second_physician_who_is_a_separate_staff_member_of_the_same_clinic()
    {
        _ = NewBrowser();
        Assert.Equal(0, await RunSeedAsync(TestHostEnvironment.Testing));

        // 医師B は架空の名前（「架空」で始まる）で、医師A（dev-doctor）と別の職員として、同じ医療機関に医師の職種だけで入る。
        var doctorB = Assert.Single(DevelopmentSeed.CaseUsers);
        Assert.Equal(("dev-doctor-b", StaffRole.Physician), (doctorB.LoginId, doctorB.Role));
        Assert.StartsWith("架空 ", doctorB.DisplayName, StringComparison.Ordinal);
        Assert.DoesNotContain(DevelopmentSeed.Users.Concat(DevelopmentSeed.ExtraUsers), u => u.LoginId == doctorB.LoginId || u.DisplayName == doctorB.DisplayName);

        await using var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(
            """
            SELECT string_agg(u.login_id || ':' || u.display_name || ':' || array_to_string(s.roles, '+') || ':' || t.code, ',' ORDER BY u.login_id),
                   count(DISTINCT s.id), count(DISTINCT u.tenant_id)
            FROM access.user_account u
            JOIN access.staff s ON s.tenant_id = u.tenant_id AND s.user_id = u.id
            JOIN tenancy.tenant t ON t.id = u.tenant_id
            WHERE u.login_id IN ('dev-doctor', 'dev-doctor-b')
            """, admin);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal($"dev-doctor:架空 医師:physician:{DevelopmentSeed.TenantCodeText},dev-doctor-b:架空 医師B:physician:{DevelopmentSeed.TenantCodeText}", reader.GetString(0));
        Assert.Equal(2L, reader.GetInt64(1)); // 医師Aと医師Bは別の職員（操作の記録で分けられる）
        Assert.Equal(1L, reader.GetInt64(2));

        // 医師B でログインでき、医師の職場の画面に入れる。
        var browser = NewBrowser();
        var user = DevUser(doctorB);
        using var response = await browser.LoginAsync(user, Clock.GetUtcNow());
        await AssertWorkspaceAsync(response, user);
    }

    [Fact]
    [Trait("Req", "#244-seed")]
    public async Task Issue244_seed_adds_the_fictional_departments_once_and_running_again_adds_none()
    {
        _ = NewBrowser();
        Assert.Equal(0, await RunSeedAsync(TestHostEnvironment.Testing));
        Assert.Equal(0, await RunSeedAsync(TestHostEnvironment.Testing));

        await using var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("SELECT string_agg(code || ':' || name || ':' || active, ',' ORDER BY display_order) FROM reception.department", admin);
        Assert.Equal("01:内科:true,03:糖尿病内科:true", (string?)await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    [Trait("Req", "#180-guard")]
    public async Task Issue180_seed_is_refused_when_the_database_has_another_clinic()
    {
        _ = NewBrowser();
        await TenancyModule.CreateTenantAsync(Root.Database.OwnerConnectionString, TenantCode.Parse("other-clinic"), "別の架空医療機関", Ct);

        Assert.Equal(1, await RunSeedAsync(TestHostEnvironment.Testing));
        Assert.Equal(0, await CountUsersAsync());
    }

    [Fact]
    [Trait("Req", "#180-complete")]
    public async Task Issue180_seed_after_a_partial_failure_adds_only_what_is_missing()
    {
        _ = NewBrowser();
        var owner = Root.Database.OwnerConnectionString;
        var tenant = await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse(DevelopmentSeed.TenantCodeText), DevelopmentSeed.TenantDisplayName, Ct);
        var first = DevelopmentSeed.Users[0];
        await AccessModule.CreateDevelopmentUserAsync(owner, tenant, first.LoginId, first.DisplayName, DevelopmentSeed.Password, [first.Role], DevelopmentSeed.SecondFactorSecret(), Ct);

        var output = new StringWriter();
        Assert.Equal(0, await RunSeedAsync(TestHostEnvironment.Testing, output));

        Assert.Equal(DevelopmentSeed.AllUsers.Count + GeneratorUsers, await CountUsersAsync());
        Assert.DoesNotContain("すでに入っています", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("LocalComposeProd")]
    [Trait("Req", "#164-AC4")]
    public async Task Issue164_AC4_seed_is_refused_outside_development_and_testing_before_touching_the_database(string environment)
    {
        _ = NewBrowser();

        // 所有者の接続は開発用の値（zero_owner_dev）。本番の環境名では、開発用の資格情報の確かめ（NFR-060 の2）か、
        // この手順の確かめのどちらかが止める。どちらで止まっても、DBには何も入らない。
        Assert.Equal(1, await RunSeedAsync(new TestHostEnvironment(environment)));
        Assert.Equal(0, await CountUsersAsync());

        var ex = Assert.Throws<InvalidOperationException>(() =>
            DevelopmentSeed.EnsureAllowed(OwnerConfig("Host=127.0.0.1;Port=1;Username=zero_owner;Password=Kakuu-Prod-Pass-01"), new TestHostEnvironment(environment)));
        Assert.Contains("開発・試験の構成でだけ", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Host=127.0.0.1;Port=1;Username=zero_owner;Password=Kakuu-Prod-Pass-01")]
    [InlineData("Host=127.0.0.1;Port=1;Username=zero_owner")]
    [InlineData("")]
    [Trait("Req", "#164-AC4")]
    public async Task Issue164_AC4_seed_is_refused_for_a_database_not_made_with_the_development_credentials(string connectionString)
    {
        // 環境名を誤って Development にした本番のDB（開発用の値では作れない。NFR-060 の2）にも入れない。接続先は存在しないポートで、
        // 確かめが先に止めるので接続の失敗まで進まない（終了コード1）。
        Assert.Equal(1, await OperatorCommands.TryRunAsync(Seed, OwnerConfig(connectionString), new TestHostEnvironment("Development"), TextReader.Null, TextWriter.Null, Ct));
        Assert.Throws<InvalidOperationException>(() => DevelopmentSeed.EnsureAllowed(OwnerConfig(connectionString), new TestHostEnvironment("Development")));
    }

    [Fact]
    [Trait("Req", "#164-AC4")]
    public void Issue164_AC4_development_password_and_second_factor_follow_the_secret_scanning_rule()
    {
        // .gitleaks.toml の許可の形と同じ。2つ目の要素の鍵は、その文字列の ASCII の20バイト（OneTimeCode.SecretLength）。
        Assert.Matches(KakuuPass(), DevelopmentSeed.Password);
        Assert.Matches(KakuuPass(), DevelopmentSeed.SecondFactorText);
        Assert.Equal(OneTimeCode.SecretLength, DevelopmentSeed.SecondFactorSecret().Length);
    }

    [Fact]
    [Trait("Req", "#164-AC4")]
    public void Issue164_AC4_the_script_and_the_skill_carry_the_same_development_values()
    {
        // 値を変えたのに片方を直し忘れると、起動はできてもログインできない（担当が理由を探して時間を使う）。
        var root = RepositoryRoot();
        var script = File.ReadAllText(Path.Combine(root, "scripts", "dev-app.sh"));
        Assert.Contains($"readonly DEV_TENANT=\"{DevelopmentSeed.TenantCodeText}\"", script, StringComparison.Ordinal);
        Assert.Contains($"readonly DEV_PASSWORD=\"{DevelopmentSeed.Password}\"", script, StringComparison.Ordinal);
        Assert.Contains($"readonly DEV_SECOND_FACTOR_TEXT=\"{DevelopmentSeed.SecondFactorText}\"", script, StringComparison.Ordinal);
        Assert.Contains($"readonly DEV_USERS=\"{string.Join(' ', DevelopmentSeed.Users.Select(u => u.LoginId))}\"", script, StringComparison.Ordinal);

        var skill = File.ReadAllText(Path.Combine(root, ".claude", "skills", "dev-app", "SKILL.md"));
        Assert.Contains(DevelopmentSeed.TenantCodeText, skill, StringComparison.Ordinal);
        Assert.Contains(DevelopmentSeed.Password, skill, StringComparison.Ordinal);
        Assert.All(DevelopmentSeed.Users, u => Assert.Contains(u.LoginId, skill, StringComparison.Ordinal));
        Assert.DoesNotContain("disable-model-invocation", skill, StringComparison.Ordinal); // 担当が必要なときに読めるように（#164 の受入条件）
    }

    [Fact]
    [Trait("Req", "#164-AC1")]
    public async Task Issue164_AC1_the_one_time_code_from_the_script_is_accepted_by_the_server_check()
    {
        // scripts/dev-app.sh code の計算（python3）が、サーバーの確かめ（OneTimeCode.Verify）と同じ結果になること。
        var start = new ProcessStartInfo("bash", [Path.Combine(RepositoryRoot(), "scripts", "dev-app.sh"), "code"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var code = (await process.StandardOutput.ReadToEndAsync(Ct)).Trim();
        await process.WaitForExitAsync(Ct);

        Assert.Equal(0, process.ExitCode);
        Assert.NotNull(OneTimeCode.Verify(DevelopmentSeed.SecondFactorSecret(), code, DateTimeOffset.UtcNow));
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
    }

    [GeneratedRegex("^Kakuu-Pass-[A-Za-z0-9]+$")]
    private static partial Regex KakuuPass();
}
