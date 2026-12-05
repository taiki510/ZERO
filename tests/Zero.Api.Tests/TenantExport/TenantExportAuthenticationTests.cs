using System.Net;
using Npgsql;
using Zero.Api.Tests.Audit;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 取り込んだ利用者の認証の作り直しと、取り込んだ管理者を戻す手順（設計メモ 6.3節、13.1節。セキュリティのレビュー S-1）の受入試験（#274、リスクA）。
/// 実装より先に qa が書いた。実装前なので、すべて Status=Pending を付けている（外すのは実装の PR）。
/// 防止（authorization.md 7節。同じ管理者が同じ利用者の再設定と2つ目の要素の登録の両方を行うと、ほかに管理者がいれば 409）は、
/// 取り込んだ医療機関でも今と同じに働くこと、今ある医療機関で弱まらないことを確かめる。
/// 設計メモが決めていなくて推測した点：どちらの操作が 409 になるかは決まっていないので、「片方が 409 で、両方は通らない」を確かめる。
/// </summary>
public sealed class TenantExportAuthenticationTests : TenantExportTestBase
{
    private const string Pending = "Pending";

    private async Task<(TestTenant Tenant, TestStaff A, TestStaff? B, TestStaff P, TargetSite Target)> ImportLightAsync(int admins = 2)
    {
        var (tenant, a, b, p, _) = await SeedLightAsync(admins: admins);
        var (target, _) = await RoundTripAsync(tenant);
        return (tenant, a, b, p, target);
    }

    private static string UserOf(TestStaff staff) => staff.User.UserId;

    private static async Task<string?> CredentialStatusAsync(TargetSite target, TestTenant tenant, string loginId) =>
        (await TextsAsync(target.Database, "SELECT credential_status FROM access.user_account WHERE tenant_id = @t AND login_id = @l", ("t", tenant.Id), ("l", loginId))).Single();

    private static async Task<(HttpStatusCode Reset, HttpStatusCode Enrol, string? ResetCode, byte[]? Secret)> ResetAndEnrolAsync(Browser admin, string userId)
    {
        using var reset = await admin.PostAsync(AuthApi.AdminResetPassword(userId), new { identityVerificationMethod = "窓口で確認（試験）" });
        using var enrol = await admin.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + userId, new { });
        var code = reset.IsSuccessStatusCode ? (await JsonOf(reset))?["resetCode"]?.GetValue<string>() : null;
        var secret = enrol.IsSuccessStatusCode ? Base32Decode((string)(await JsonOf(enrol))!["secret"]!) : null;
        return (reset.StatusCode, enrol.StatusCode, code, secret);
    }

    private static void AssertExactlyOneIsRefusedWith409((HttpStatusCode Reset, HttpStatusCode Enrol, string? ResetCode, byte[]? Secret) result)
    {
        Assert.True(result.Reset == HttpStatusCode.Conflict || result.Enrol == HttpStatusCode.Conflict, $"同じ管理者が両方を行えてしまった（再設定 {(int)result.Reset}、登録 {(int)result.Enrol}）");
        Assert.False(result.Reset == HttpStatusCode.OK && result.Enrol == HttpStatusCode.OK);
    }

    // ---- 取り込んだ利用者 ----

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.1")]
    public async Task Import_CreatesImportedUsersAwaitingReissueAndTheyCannotLogIn()
    {
        var (tenant, a, _, p, target) = await ImportLightAsync();

        // 状態：再発行を待つ。パスワードのハッシュ値・二要素の秘密・一時パスワードの印は作らない
        var rows = await TextsAsync(target.Database,
            "SELECT credential_status || '|' || (password_hash IS NULL) || '|' || (second_factor_secret IS NULL) || '|' || (temporary_until IS NULL) || '|' || unfamiliar_failure_count FROM access.user_account WHERE tenant_id = @t",
            ("t", tenant.Id));
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Equal("awaiting_reissue|true|true|true|0", r)); // PostgreSQL の boolean を text にすると true / false になる

        // ログイン：元のパスワードとワンタイムコードでも 401。応答は、利用者がいないときと区別できない
        var browser = target.NewBrowser();
        using var unknown = await browser.LoginAsync(a.User with { UserId = "test-nobody-99" }, Clock.GetUtcNow());
        var unknownBody = WithoutTrace(await unknown.Content.ReadAsStringAsync(Ct));
        foreach (var user in new[] { a.User, p.User })
        {
            for (var attempt = 0; attempt < 8; attempt++) // 失敗は数えない（数える対象のパスワードがない）ので、止まらない
            {
                using var response = await target.NewBrowser().LoginAsync(user, Clock.GetUtcNow().AddSeconds(31 * attempt));
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.Equal(unknownBody, WithoutTrace(await response.Content.ReadAsStringAsync(Ct)));
                Assert.DoesNotContain(AuthApi.SessionCookie, response.Headers.TryGetValues("Set-Cookie", out var cookies) ? string.Join(";", cookies) : "", StringComparison.Ordinal);
            }
        }

        Assert.All(await TextsAsync(target.Database, "SELECT unfamiliar_failure_count || '|' || coalesce(unfamiliar_locked_until::text,'-') FROM access.user_account WHERE tenant_id = @t", ("t", tenant.Id)),
            r => Assert.Equal("0|-", r));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.session WHERE tenant_id = @t", ("t", tenant.Id)));
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-4.1")]
    public async Task Import_DoesNotCarrySessionsOrPasswordResetRecordsToTheTarget()
    {
        var (tenant, a, _, p, _) = await SeedLightAsync();
        using (var login = await NewBrowser().LoginAsync(a.User, Clock.GetUtcNow())) Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Clock.Advance(TimeSpan.FromSeconds(31)); // 同じワンタイムコードは2回使えない（再利用の防止）
        var admin = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await admin.LoginAsync(a.User, Clock.GetUtcNow())).StatusCode);
        using (var reset = await admin.PostAsync(AuthApi.AdminResetPassword(UserOf(p)), new { identityVerificationMethod = "窓口で確認（試験）" })) Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.True(await CountAsync(Root.Database, "SELECT count(*) FROM access.session WHERE tenant_id = @t", ("t", tenant.Id)) > 0);
        Assert.True(await CountAsync(Root.Database, "SELECT count(*) FROM access.password_reset WHERE tenant_id = @t", ("t", tenant.Id)) > 0);

        var (target, _) = await RoundTripAsync(tenant);

        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.session WHERE tenant_id = @t", ("t", tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.password_reset WHERE tenant_id = @t", ("t", tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t AND temporary_until IS NOT NULL", ("t", tenant.Id)));
    }

    // ---- 取り込んだ管理者を戻す運用者の口（6.3.2） ----

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.2")]
    public async Task ReissueImportedAdmin_SucceedsOncePerImportedAdmin()
    {
        var (tenant, a, b, _, target) = await ImportLightAsync();

        var (exitA, outputA, secretA) = await ReissueAsync(target, tenant.Code, UserOf(a));
        var (exitB, _, secretB) = await ReissueAsync(target, tenant.Code, UserOf(b!)); // A が active になった後でも B を戻せる
        Assert.Equal(0, exitA);
        Assert.Equal(0, exitB);
        Assert.Contains("--rm", outputA, StringComparison.Ordinal); // 鍵はコンテナの記録に残るので、その注意を出す（--create-initial-admin と同じ）
        Assert.DoesNotContain(OperatorPassword, outputA, StringComparison.Ordinal);
        Assert.Equal("active", await CredentialStatusAsync(target, tenant, UserOf(a)));
        Assert.Equal("active", await CredentialStatusAsync(target, tenant, UserOf(b!)));
        var before = await TextsAsync(target.Database, "SELECT password_hash || coalesce(encode(second_factor_secret,'hex'),'') FROM access.user_account WHERE tenant_id = @t AND login_id = @l", ("t", tenant.Id), ("l", UserOf(a)));

        // 同じ利用者への2回目は失敗し、何も変えない
        var (again, outputAgain, secretAgain) = await ReissueAsync(target, tenant.Code, UserOf(a), "Kakuu-Pass-Other2026y");
        Assert.NotEqual(0, again);
        Assert.Null(secretAgain);
        Assert.DoesNotContain("otpauth://", outputAgain, StringComparison.Ordinal);
        Assert.Equal(before, await TextsAsync(target.Database, "SELECT password_hash || coalesce(encode(second_factor_secret,'hex'),'') FROM access.user_account WHERE tenant_id = @t AND login_id = @l", ("t", tenant.Id), ("l", UserOf(a))));

        // 設定したパスワードと鍵でログインできる。新しいパスワードを決め直させる印は付けない
        using var login = await target.NewBrowser().LoginAsync(new TestUser(tenant, UserOf(a), a.User.DisplayName, OperatorPassword, secretA!, true), Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.NotEqual(Convert.ToHexStringLower(secretA!), Convert.ToHexStringLower(secretB!)); // 利用者ごとに別の鍵
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.2")]
    public async Task ReissueImportedAdmin_OnlyOneOfTwoConcurrentCallsForTheSameUserSucceeds()
    {
        var (tenant, a, _, _, target) = await ImportLightAsync();

        var results = await Task.WhenAll(
            ReissueAsync(target, tenant.Code, UserOf(a), OperatorPassword),
            ReissueAsync(target, tenant.Code, UserOf(a), "Kakuu-Pass-Other2026y"));

        Assert.Equal(1, results.Count(r => r.Exit == 0));
        var winner = results.Single(r => r.Exit == 0);
        var password = results[0].Exit == 0 ? OperatorPassword : "Kakuu-Pass-Other2026y";
        using var login = await target.NewBrowser().LoginAsync(new TestUser(tenant, UserOf(a), a.User.DisplayName, password, winner.Secret!, true), Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode); // 勝った側のパスワードと鍵が、そろって保存されている
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM access.auth_event WHERE tenant_id = @t AND action = 'imported_admin.reissued'", ("t", tenant.Id)));
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.2")]
    public async Task ReissueImportedAdmin_FailsOnATenantWithoutImportedUsersAndChangesNothing()
    {
        var (tenant, _, _, _, target) = await ImportLightAsync(); // 取り込み先を移行済みにするために取り込む。通常の医療機関は別に作る
        var owner = target.Database.OwnerConnectionString;
        var normalId = await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-05"), "架空第五クリニック", Ct);
        var initial = await AccessModule.CreateInitialAdminAsync(owner, normalId, TenantCode.Parse("kakuu-05"), "test-admin-51", "試験 管理者五", Password, Ct);
        await AccessOperator.CreateUserAsync(owner, normalId, LoginId.Parse("test-user-61"), "架空 医師五", Password, [StaffRole.Physician], SecretFor("test-user-61"), requireNoUsers: false, Clock, Ct);
        var before = await TextsAsync(target.Database, "SELECT login_id || credential_status || password_hash || coalesce(encode(second_factor_secret,'hex'),'') FROM access.user_account WHERE tenant_id = @t ORDER BY 1", ("t", normalId.Value));

        foreach (var userId in new[] { "test-admin-51", "test-user-61" })
        {
            var (exit, output, secret) = await ReissueAsync(target, "kakuu-05", userId);
            Assert.NotEqual(0, exit);
            Assert.Null(secret);
            Assert.DoesNotContain("test-admin-52", output, StringComparison.Ordinal);
        }

        Assert.Equal(before, await TextsAsync(target.Database, "SELECT login_id || credential_status || password_hash || coalesce(encode(second_factor_secret,'hex'),'') FROM access.user_account WHERE tenant_id = @t ORDER BY 1", ("t", normalId.Value)));
        var admin = new TestUser(new TestTenant(normalId.Value, "kakuu-05", "架空第五クリニック"), "test-admin-51", "試験 管理者五", Password, Base32Decode(initial.SecondFactorSecret), true);
        using var login = await target.NewBrowser().LoginAsync(admin, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode); // 元のパスワードと鍵のまま
        Assert.NotEqual(Guid.Empty, tenant.Id);
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.2")]
    public async Task ReissueImportedAdmin_RejectsAUserWithoutTheAdminRoleAndAnUnknownUserOrTenant()
    {
        var (tenant, a, _, p, target) = await ImportLightAsync();

        var (exitPhysician, _, secret) = await ReissueAsync(target, tenant.Code, UserOf(p));
        var (exitUnknownUser, _, _) = await ReissueAsync(target, tenant.Code, "test-nobody-99");
        var (exitUnknownTenant, _, _) = await ReissueAsync(target, "kakuu-99", UserOf(a));

        Assert.NotEqual(0, exitPhysician);
        Assert.Null(secret);
        Assert.NotEqual(0, exitUnknownUser);
        Assert.NotEqual(0, exitUnknownTenant);
        Assert.Equal("awaiting_reissue", await CredentialStatusAsync(target, tenant, UserOf(p))); // 何も変わらない
        Assert.Equal("awaiting_reissue", await CredentialStatusAsync(target, tenant, UserOf(a)));
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.2")]
    public async Task ReissueImportedAdmin_RejectsAWeakPasswordWithoutChangingAnything()
    {
        var (tenant, a, _, _, target) = await ImportLightAsync();

        foreach (var weak in new[] { "", "short1A", "password1234", $"{UserOf(a)}Aa9xyz" })
        {
            var (exit, output, secret) = await ReissueAsync(target, tenant.Code, UserOf(a), weak);
            Assert.NotEqual(0, exit);
            Assert.Null(secret);
            Assert.DoesNotContain(weak.Length > 0 ? weak : "\u0001", output, StringComparison.Ordinal);
        }

        Assert.Equal("awaiting_reissue", await CredentialStatusAsync(target, tenant, UserOf(a)));
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.2")]
    public async Task ReissueImportedAdmin_ReplacesAPartialReissueSoTheTemporaryPasswordStopsWorking()
    {
        var (tenant, a, b, _, target) = await ImportLightAsync();
        var (adminA, _) = await ReissueAndLoginAsync(target, tenant, UserOf(a), a.User.DisplayName);
        using var reset = await adminA.PostAsync(AuthApi.AdminResetPassword(UserOf(b!)), new { identityVerificationMethod = "窓口で確認（試験）" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode); // B は仮のパスワードだけを持つ。再発行の途中なので、再発行を待つ状態のまま
        var temporary = (await JsonOf(reset))!["resetCode"]!.GetValue<string>();
        Assert.Equal("awaiting_reissue", await CredentialStatusAsync(target, tenant, UserOf(b!)));

        var (exit, _, secret) = await ReissueAsync(target, tenant.Code, UserOf(b!));

        Assert.Equal(0, exit);
        var user = new TestUser(tenant, UserOf(b!), b!.User.DisplayName, OperatorPassword, secret!, true);
        using var withTemporary = await target.NewBrowser().LoginAsync(user, Clock.GetUtcNow(), password: temporary);
        Assert.Equal(HttpStatusCode.Unauthorized, withTemporary.StatusCode);
        using var withOperatorPassword = await target.NewBrowser().LoginAsync(user, Clock.GetUtcNow().AddSeconds(31));
        Assert.Equal(HttpStatusCode.OK, withOperatorPassword.StatusCode); // 新しいパスワードを決め直させる印は付けない
        // PostgreSQL の boolean を text にすると true / false になる
        Assert.Equal(["true|true|true"], await TextsAsync(target.Database,
            "SELECT (temporary_until IS NULL) || '|' || (temporary_issued_by IS NULL) || '|' || (NOT must_change_password) FROM access.user_account WHERE tenant_id = @t AND login_id = @l", ("t", tenant.Id), ("l", UserOf(b!))));
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.2")]
    public async Task ReissueImportedAdmin_RecordsTheOperationInTheAuditChainAndPrintsTheChainNumberWithoutAnySecret()
    {
        var (tenant, a, _, _, target) = await ImportLightAsync();

        var (exit, output, secret) = await ReissueAsync(target, tenant.Code, UserOf(a));

        Assert.Equal(0, exit);
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM access.auth_event WHERE tenant_id = @t AND action = 'imported_admin.reissued'", ("t", tenant.Id)));
        var entry = await TextsAsync(target.Database,
            "SELECT chain_seq || '|' || actor_kind || '|' || outcome FROM audit.audit_entry WHERE tenant_id = @t AND action = 'imported_admin.reissued'", ("t", tenant.Id));
        Assert.Single(entry);
        var parts = entry[0].Split('|');
        Assert.True(long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture) >= 2, "取り込みの記録（番号1）の後に並ぶ");
        Assert.Equal("system", parts[1]);
        Assert.Equal("succeeded", parts[2]);
        // 運用の記録と突き合わせられるように、連鎖の番号と記録の日時を出す。秘密は出さない
        Assert.Matches($@"(^|\D){parts[0]}(\D|$)", output);
        Assert.Matches(@"\d{4}-\d\d-\d\d", output);
        Assert.DoesNotContain(OperatorPassword, output, StringComparison.Ordinal);
        Assert.Single(output.Split('\n'), l => l.Contains(Base32Encode(secret!), StringComparison.Ordinal)); // 鍵は otpauth の1行にだけ出る
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND row_to_json(audit_entry)::text LIKE '%' || @p || '%'", ("t", tenant.Id), ("p", OperatorPassword)));
    }

    // ---- 取り込んだ医療機関でも防止が今と同じに働くこと（6.3.3。セキュリティのレビュー S-1） ----

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.3-S1")]
    public async Task TwoPersonRule_AnImportedAdminCannotRestoreAnotherImportedAdminAlone()
    {
        var (tenant, a, b, _, target) = await ImportLightAsync();
        var (adminA, _) = await ReissueAndLoginAsync(target, tenant, UserOf(a), a.User.DisplayName); // B はまだ戻っていない

        var result = await ResetAndEnrolAsync(adminA, UserOf(b!));

        AssertExactlyOneIsRefusedWith409(result);
        Assert.Equal("awaiting_reissue", await CredentialStatusAsync(target, tenant, UserOf(b!)));
        var user = new TestUser(tenant, UserOf(b!), b!.User.DisplayName, result.ResetCode ?? Password, result.Secret ?? SecretFor(UserOf(b!)), true);
        using var login = await target.NewBrowser().LoginAsync(user, Clock.GetUtcNow());
        Assert.NotEqual(HttpStatusCode.OK, login.StatusCode); // B はログインできない
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.3-S1")]
    public async Task TwoPersonRule_AnImportedAdminCannotRestoreANonAdminAloneWhileAnotherImportedAdminAwaits()
    {
        var (tenant, a, _, p, target) = await ImportLightAsync();
        var (adminA, _) = await ReissueAndLoginAsync(target, tenant, UserOf(a), a.User.DisplayName); // B はまだ戻っていない。B も「ほかの管理者」に数えられる

        var result = await ResetAndEnrolAsync(adminA, UserOf(p));

        AssertExactlyOneIsRefusedWith409(result);
        Assert.Equal("awaiting_reissue", await CredentialStatusAsync(target, tenant, UserOf(p)));
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.3-S1")]
    public async Task TwoPersonRule_AppliesAfterAllImportedAdminsAreRestored()
    {
        var (tenant, a, b, p, target) = await ImportLightAsync();
        var (adminA, _) = await ReissueAndLoginAsync(target, tenant, UserOf(a), a.User.DisplayName);
        var (adminB, _) = await ReissueAndLoginAsync(target, tenant, UserOf(b!), b!.User.DisplayName);

        using var reset = await adminA.PostAsync(AuthApi.AdminResetPassword(UserOf(p)), new { identityVerificationMethod = "窓口で確認（試験）" });
        using var enrolByTheSame = await adminA.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + UserOf(p), new { });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, enrolByTheSame.StatusCode); // A 1人で両方を行うと片方が 409
        Assert.Equal("awaiting_reissue", await CredentialStatusAsync(target, tenant, UserOf(p)));

        using var enrolByTheOther = await adminB.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + UserOf(p), new { }); // A が再設定、B が登録と分ければ通る
        Assert.Equal(HttpStatusCode.OK, enrolByTheOther.StatusCode);
        Assert.Equal("active", await CredentialStatusAsync(target, tenant, UserOf(p)));
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.3")]
    public async Task ImportedTenantWithASingleAdmin_AdminRestoresANonAdminAloneAndItIsRecorded()
    {
        var (tenant, a, _, p, target) = await ImportLightAsync(admins: 1);
        var (adminA, _) = await ReissueAndLoginAsync(target, tenant, UserOf(a), a.User.DisplayName);

        var result = await ResetAndEnrolAsync(adminA, UserOf(p));

        Assert.Equal(HttpStatusCode.OK, result.Reset); // 管理者が1人の医療機関と同じ扱い（止めずに記録する）
        Assert.Equal(HttpStatusCode.OK, result.Enrol);
        Assert.Equal("active", await CredentialStatusAsync(target, tenant, UserOf(p)));
        using var screening = await adminA.GetAsync(AuditApi.Screening + "?rule=reset_and_enrol");
        Assert.Equal(HttpStatusCode.OK, screening.StatusCode);
        Assert.True(((await JsonOf(screening))?["items"]?.AsArray().Count ?? 0) >= 2, "reset_and_enrol の抽出に、再設定と登録の両方が出る");
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.3")]
    public async Task Import_RejectsAnExportWhoseOnlyAdminsLostTheAdminRoleAndNeverLeavesATenantNobodyCanLogInTo()
    {
        var (tenant, _, _, _, _) = await SeedLightAsync();
        var folder = await ExportOkAsync(tenant);
        var target = await NewTargetAsync();
        var noAdmin = Clone(folder);
        Rewrite(noAdmin, "access/staff.ndjson", rows =>
        {
            foreach (var r in rows) r["roles"] = new System.Text.Json.Nodes.JsonArray([.. r["roles"]!.AsArray().Where(x => (string?)x != "admin").Select(x => (System.Text.Json.Nodes.JsonNode?)System.Text.Json.Nodes.JsonValue.Create((string?)x))]);
            return rows;
        });

        var (exit, _) = await ImportAsync(target, noAdmin);

        Assert.NotEqual(0, exit);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", tenant.Id)));
    }

    // ---- 今ある医療機関の防止が弱まらないこと（判定は変えないが、退行を見つける試験） ----

    private async Task<(Browser A, TestStaff AdminA, TestStaff AdminB, TestStaff P, TestTenant Tenant)> TwoAdminsAsync(bool secondAdminEnrolled = true)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var a = await CreateStaffAsync(tenant, "test-admin-01", "試験 管理者一", Role.Admin);
        TestStaff b;
        if (secondAdminEnrolled)
        {
            b = await CreateStaffAsync(tenant, "test-admin-02", "試験 管理者二", Role.Admin);
        }
        else
        {
            var user = await CreateUserAsync(tenant, "test-admin-02", "試験 管理者二", isAdmin: true, enrolSecondFactor: false);
            b = new TestStaff(user, Guid.Empty, [Role.Admin]);
        }

        var p = await CreateStaffAsync(tenant, "test-user-11", "架空 医師一", Role.Physician);
        var browser = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(a.User, Clock.GetUtcNow())).StatusCode);
        return (browser, a, b, p, tenant);
    }

    [Fact]
    [Trait("Req", "#274-6.3.3-S1")]
    public async Task TwoPersonRule_StillAppliesAfterAnotherAdminsSecondFactorIsRemoved()
    {
        var (adminA, _, b, p, _) = await TwoAdminsAsync();
        using (var removal = await adminA.SendAsync(HttpMethod.Delete, AuthApi.EnrollSecondFactor + "/" + UserOf(b)))
            Assert.True(removal.IsSuccessStatusCode);

        AssertExactlyOneIsRefusedWith409(await ResetAndEnrolAsync(adminA, UserOf(p)));
    }

    [Fact]
    [Trait("Req", "#274-6.3.3-S1")]
    public async Task TwoPersonRule_StillAppliesWhileAnotherAdminHasNotEnrolledASecondFactor()
    {
        var (adminA, _, _, p, _) = await TwoAdminsAsync(secondAdminEnrolled: false);

        AssertExactlyOneIsRefusedWith409(await ResetAndEnrolAsync(adminA, UserOf(p)));
    }

    [Fact]
    [Trait("Req", "#274-6.3.3-S1")]
    public async Task TwoPersonRule_StillAppliesWhileAnotherAdminIsOnATemporaryPassword()
    {
        var (adminA, _, b, p, _) = await TwoAdminsAsync();
        using (var reset = await adminA.PostAsync(AuthApi.AdminResetPassword(UserOf(b)), new { identityVerificationMethod = "窓口で確認（試験）" }))
            Assert.Equal(HttpStatusCode.OK, reset.StatusCode); // B は仮のパスワードの途中

        AssertExactlyOneIsRefusedWith409(await ResetAndEnrolAsync(adminA, UserOf(p)));
    }

    [Fact]
    [Trait("Req", "#274-6.3.3-S1")]
    public async Task TwoPersonRule_AnAdminCannotRestoreAnotherActiveAdminAlone()
    {
        var (adminA, _, b, _, _) = await TwoAdminsAsync();

        AssertExactlyOneIsRefusedWith409(await ResetAndEnrolAsync(adminA, UserOf(b)));
    }

    // ---- DB の制約と、再発行された医師の使い始め ----

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.1")]
    public async Task CredentialStatus_CannotStayAwaitingReissueWithBothCredentials()
    {
        var (tenant, a, _, _, target) = await ImportLightAsync();
        var owner = target.Database.OwnerConnectionString;
        var normalId = await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-05"), "架空第五クリニック", Ct);
        await AccessModule.CreateInitialAdminAsync(owner, normalId, TenantCode.Parse("kakuu-05"), "test-admin-51", "試験 管理者五", Password, Ct);
        var active = (await TextsAsync(target.Database, "SELECT id::text FROM access.user_account WHERE tenant_id = @t", ("t", normalId.Value))).Single();
        var imported = (await TextsAsync(target.Database, "SELECT id::text FROM access.user_account WHERE tenant_id = @t AND login_id = @l", ("t", tenant.Id), ("l", UserOf(a)))).Single();

        // 再発行を待つ状態のまま、パスワードと鍵の両方を持つ行は書けない
        var both = await Assert.ThrowsAnyAsync<PostgresException>(() => ExecAsync(target.Database,
            "UPDATE access.user_account t SET password_hash = s.password_hash, second_factor_secret = s.second_factor_secret FROM access.user_account s WHERE s.id = @s AND t.id = @i",
            ("s", Guid.Parse(active)), ("i", Guid.Parse(imported))));
        Assert.Equal("23514", both.SqlState);
        // 有効な状態で、パスワードのない行も書けない
        var noPassword = await Assert.ThrowsAnyAsync<PostgresException>(() => ExecAsync(target.Database,
            "UPDATE access.user_account SET credential_status = 'active' WHERE id = @i", ("i", Guid.Parse(imported))));
        Assert.Equal("23514", noPassword.SqlState);
        // 状態の値は2つだけ
        var unknown = await Assert.ThrowsAnyAsync<PostgresException>(() => ExecAsync(target.Database,
            "UPDATE access.user_account SET credential_status = 'locked' WHERE id = @i", ("i", Guid.Parse(imported))));
        Assert.Equal("23514", unknown.SqlState);
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-6.3.3")]
    public async Task ImportedPhysician_ReissuedByAdmin_CanLogInAndSetANewPassword()
    {
        var (tenant, a, b, p, target) = await ImportLightAsync();
        var (adminA, _) = await ReissueAndLoginAsync(target, tenant, UserOf(a), a.User.DisplayName);
        var (adminB, _) = await ReissueAndLoginAsync(target, tenant, UserOf(b!), b!.User.DisplayName);

        using var reset = await adminA.PostAsync(AuthApi.AdminResetPassword(UserOf(p)), new { identityVerificationMethod = "窓口で確認（試験）" }); // 二要素認証の鍵のない利用者への再設定
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var code = (await JsonOf(reset))!["resetCode"]!.GetValue<string>();
        using var enrol = await adminB.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + UserOf(p), new { }); // 別の管理者が登録
        Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
        var user = new TestUser(tenant, UserOf(p), p.User.DisplayName, code, Base32Decode((string)(await JsonOf(enrol))!["secret"]!), false);

        var physician = target.NewBrowser();
        using (var first = await physician.LoginAsync(user, Clock.GetUtcNow())) // 仮のパスワードでのログイン：新しいパスワードが要る
        {
            Assert.Equal(HttpStatusCode.Forbidden, first.StatusCode);
            Assert.Equal(true, (await JsonOf(first))?["passwordChangeRequired"]?.GetValue<bool>());
        }

        using (var choose = await physician.PostAsync(AuthApi.ChangePassword, new { currentPassword = code, newPassword = NewOne }))
            Assert.Equal(HttpStatusCode.NoContent, choose.StatusCode);
        await AssertWorkspaceAsync(await physician.GetAsync(AuthApi.Session), user);
        using var later = await target.NewBrowser().LoginAsync(user, Clock.GetUtcNow().AddSeconds(31), password: NewOne);
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        using var oldCode = await target.NewBrowser().LoginAsync(user, Clock.GetUtcNow().AddSeconds(62), password: code);
        Assert.Equal(HttpStatusCode.Unauthorized, oldCode.StatusCode);
    }
}
