using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 運用者がロックを解くコマンド `--unlock-user`（#84 の実装D。docs/specs/staff-administration.md 12節、SA-41、#162 の申し送り。
/// 接続元の決まりは docs/specs/authentication.md 12節）。実装前の受入テスト。
/// 攻撃が続いて院内の全員が入れないとき、記録の残る形で本人を入れられることを見る。架空のアドレス（文書用の範囲）だけを使う。
/// 最初の3つの試験は（医療機関、利用者ID）ごとの回数の制限（L2）に当たらない構成で、失敗のロックだけを見る。L2 は再起動の試験が既定の値で見る。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84UnlockUserCommandTests : Issue84OperatorTestBase
{
    private const string Clinic = "192.0.2.10";

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        SourceIpStartupFilter.Install(builder);
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    private async Task<(TestTenant Tenant, TestStaff Doctor)> LockedDoctorAsync(params Role[] roles)
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        await SetTenantSettingAsync(tenant, "auth.lockout_failure_count", "3");
        var doctor = await CreateStaffAsync(tenant, "test-doctor-01", "架空 医師一", roles.Length == 0 ? [Role.Physician] : roles);
        await AttackAsync(doctor.User, 1);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginFromAsync(doctor.User, Clinic)); // 正しくても入れない
        return (tenant, doctor);
    }

    /// <summary>2つの接続元から3回ずつ失敗し、なじみのない接続元の合計のロック（設定の2倍）を掛ける。</summary>
    private async Task AttackAsync(TestUser user, int round)
    {
        foreach (var source in new[] { $"198.51.100.{round * 2}", $"198.51.100.{(round * 2) + 1}" })
        {
            var browser = NewBrowser(source);
            for (var i = 0; i < 3; i++)
            {
                Clock.Advance(TimeSpan.FromSeconds(1));
                using var wrong = await browser.LoginAsync(user, Clock.GetUtcNow(), password: Wrong);
                Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            }
        }
    }

    private async Task<HttpStatusCode> LoginFromAsync(TestUser user, string source, Browser? browser = null)
    {
        Clock.Advance(TimeSpan.FromSeconds(30));
        using var response = await (browser ?? NewBrowser(source)).LoginAsync(user, Clock.GetUtcNow());
        return response.StatusCode;
    }

    private Task<(int Exit, string Output)> UnlockAsync(TestStaff target, params string[] options) =>
        StaffOperator.RunAsync(Root, "", [StaffOperator.Unlock, target.User.Tenant.Code, target.User.UserId, .. options, "--reason", StaffOperator.Reason]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // 唯一の管理者もロックされて、画面から誰も解けない（#162）
    [Trait("Req", "SA-41")]
    public async Task SA41_the_locked_person_can_log_in_with_the_same_password_and_key_and_everything_else_stays(bool admin)
    {
        var (_, doctor) = await LockedDoctorAsync(admin ? Role.Admin : Role.Physician);
        var credentials = await StaffUsage.CredentialsAsync(Root, doctor.StaffId);

        var (exit, output) = await UnlockAsync(doctor);

        Assert.True(exit == 0, output);
        Assert.True(credentials == await StaffUsage.CredentialsAsync(Root, doctor.StaffId), "解除だけで、資格情報かその版かセッションが変わった");
        Assert.Empty(await ChangesAsync(doctor));
        await StaffOperator.AssertActionAuditedAsync(Root, doctor, StaffOperator.Unlock, output);
        Assert.Matches("再起動|起動し直", output); // 動いているアプリの記憶（L2）には届かない、の案内
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(doctor.User, Clinic));
    }

    [Fact]
    [Trait("Req", "SA-41")]
    public async Task SA41_a_locked_source_that_had_succeeded_before_is_released_too()
    {
        // 本人が院内の端末で打ち間違えて、その接続元だけがロックされた
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var doctor = await CreateStaffAsync(tenant, "test-doctor-01", "架空 医師一", Role.Physician);
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(doctor.User, Clinic));
        for (var i = 0; i < 5; i++)
        {
            using var wrong = await NewBrowser(Clinic).LoginAsync(doctor.User, Clock.GetUtcNow(), password: Wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await LoginFromAsync(doctor.User, Clinic));

        var (exit, output) = await UnlockAsync(doctor);

        Assert.True(exit == 0, output);
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(doctor.User, Clinic));
    }

    [Theory]
    [InlineData("192.0.2.10", "192.0.2.10", "192.0.2.11")]
    [InlineData("2001:db8:1:2::10", "2001:db8:1:2:ffff::9", "2001:db8:1:3::10")] // IPv6 は上位64ビット（今の接続元の鍵と同じ）
    [InlineData("::ffff:192.0.2.10", "192.0.2.10", "192.0.2.11")]
    [Trait("Req", "SA-41")]
    public async Task SA41_the_trusted_source_gets_in_while_the_attack_goes_on_and_no_other_source_does(string trusted, string from, string elsewhere)
    {
        var (tenant, doctor) = await LockedDoctorAsync();
        var bystander = await CreateStaffAsync(tenant, "test-doctor-02", "架空 医師二", Role.Physician);

        var (exit, output) = await UnlockAsync(doctor, "--trust-source", trusted);

        Assert.True(exit == 0, output);
        for (var round = 2; round < 5; round++)
        {
            await AttackAsync(doctor.User, round);
            Assert.Equal(HttpStatusCode.Unauthorized, await LoginFromAsync(doctor.User, elsewhere)); // ロックは、また掛かっている
            Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(doctor.User, from));
        }

        // 認めたのは、この人だけ。同じ接続元の別の人を、なじみにしない
        await AttackAsync(bystander.User, 6);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginFromAsync(bystander.User, from));
        Assert.Equal(1L, await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM access.login_source_state WHERE last_success_at IS NOT NULL AND tenant_id = @t", ("t", tenant.Id)));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("192.0.2.10", "192.0.2.10/32")]
    [InlineData("2001:db8:1:2::10", "2001:db8:1:2::/64")]
    [InlineData("::ffff:192.0.2.10", "192.0.2.10/32")]
    [Trait("Req", "SA-41")]
    [Trait("Req", "SA-42")]
    public async Task SA41_trusting_a_source_is_audited_apart_from_the_release_and_the_address_is_kept_only_beside_the_reason(string? trusted, string? stored)
    {
        // だまされて攻撃者の接続元を認めたとき、監査の符号だけで見つけ、理由の行で、どこを認めたかが分かる（21.5節の1）
        var (tenant, doctor) = await LockedDoctorAsync();

        var (exit, output) = await UnlockAsync(doctor, trusted is null ? [] : ["--trust-source", trusted]);

        Assert.True(exit == 0, output);
        var row = await StaffOperator.AssertActionAuditedAsync(Root, doctor, StaffOperator.Unlock, output, trusted: stored);
        Assert.Equal((1L, trusted is null ? 0L : 1L), (await AuditCountAsync(tenant, StaffOperator.UnlockedAction), await AuditCountAsync(tenant, StaffOperator.SourceTrustedAction)));
        if (trusted is null) return;
        await StaffOperator.AssertAuditedAsync(Root, tenant, StaffOperator.SourceTrustedAction, row.Id, output); // 対象は同じ行。番号と日時は、2件とも出る
        foreach (var address in new[] { trusted, stored!, stored!.Split('/')[0] }) // 監査には入れない（画面の操作の行は、使った端末の接続元を持つので除く）
            Assert.Equal(0L, await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM audit.audit_entry x WHERE tenant_id = @t AND actor_kind = 'system' AND strpos(to_jsonb(x)::text, @m) > 0", ("t", tenant.Id), ("m", address)));
    }

    [Theory]
    [InlineData("suspended")]
    [InlineData("disabled")]
    [InlineData("nobody")]
    [InlineData("only-in-another-clinic")]
    [InlineData("a-range")]
    [InlineData("an-ipv6-range")]
    [InlineData("half-an-address")] // 古い書き方の省略として読むと、別のアドレスを認めてしまう
    [InlineData("not-an-address")]
    [InlineData("an-empty-address")]
    [InlineData("no-address")]
    [Trait("Req", "SA-41")]
    public async Task SA41_a_person_who_is_not_active_or_an_address_that_is_not_one_address_is_refused_and_nothing_changes(string mistake)
    {
        var (tenant, doctor) = await LockedDoctorAsync();
        var other = await CreateTenantAsync(OtherClinic, "架空八五医院");
        await CreateStaffAsync(other, "only.there", "架空 医師八五", Role.Physician);
        if (mistake is "suspended" or "disabled")
        {
            var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
            if (mistake == "suspended") await SuspendOkAsync(admin, doctor);
            else await DisableOkAsync(admin, doctor);
        }

        string[] options = mistake switch
        {
            "a-range" => ["--trust-source", "192.0.2.0/24"], "an-ipv6-range" => ["--trust-source", "2001:db8::/32"], "half-an-address" => ["--trust-source", "192.0.2"],
            "not-an-address" => ["--trust-source", "clinic.example"], "an-empty-address" => ["--trust-source", ""], "no-address" => ["--trust-source"], _ => ["--trust-source", Clinic],
        };
        var before = (await SnapshotAsync(tenant), await SnapshotAsync(other));

        var (exit, _) = await StaffOperator.RunAsync(Root, "",
            [StaffOperator.Unlock, tenant.Code, mistake switch { "nobody" => "nobody.at.all", "only-in-another-clinic" => "only.there", _ => doctor.User.UserId }, .. options, "--reason", StaffOperator.Reason]);

        Assert.Equal(1, exit);
        Assert.Equal(before, (await SnapshotAsync(tenant), await SnapshotAsync(other)));
    }

    [Fact]
    [Trait("Req", "SA-41")]
    public async Task SA41_after_the_application_is_restarted_the_trusted_source_is_not_held_back_by_the_limit_per_login_id()
    {
        // 攻撃者がログインIDごとの枠（L2）を埋め続けているとき。12節の「コマンドの後にアプリを起動し直す」のとおりにする。L2 は既定の値
        var (_, doctor) = await LockedDoctorAsync();
        var (exit, output) = await UnlockAsync(doctor, "--trust-source", Clinic);
        Assert.True(exit == 0, output);

        await using var restarted = Root.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(Clock);
            });
            SourceIpStartupFilter.Install(builder);
        });
        Browser From(string source)
        {
            var client = restarted.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
            client.DefaultRequestHeaders.Add(SourceIpStartupFilter.Header, source);
            return new Browser(client);
        }

        var limited = false;
        for (var i = 0; i < 60 && !limited; i++)
        {
            using var wrong = await From($"203.0.113.{i + 1}").LoginAsync(doctor.User, Clock.GetUtcNow(), password: Wrong);
            limited = wrong.StatusCode == HttpStatusCode.TooManyRequests;
        }

        Assert.True(limited, "ログインIDごとの制限に当たらなかった");
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(doctor.User, Clinic, From(Clinic)));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginFromAsync(doctor.User, "192.0.2.11", From("192.0.2.11")));
    }
}
