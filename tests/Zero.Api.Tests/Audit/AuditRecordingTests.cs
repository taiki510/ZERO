using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Audit;

/// <summary>
/// 認証の出来事・管理の操作・拒否の記録と、記録の失敗の扱い（NFR-016 の1・3、NFR-018 の1、#86 への PM 追記）。実装より先に qa が書いた受入試験（PR #140）。#86 の実装で Pending の印を外した。
/// 実在するAPI（ログイン、ログアウト、パスワードの再設定、2つ目の要素、職種の変更）を通して記録を作る。
/// 記録の読み出しは audit.audit_entry を直接読む（設計メモ 3.1）。
/// </summary>
public sealed class AuditRecordingTests : AuditTestBase
{
    private static readonly IPAddress ClientAddress = IPAddress.Parse("203.0.113.7"); // 文書用の予約アドレス
    private static readonly IPAddress ForgedAddress = IPAddress.Parse("198.51.100.77");

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        // 接続してきた相手を 203.0.113.7 にし、信頼していない相手が X-Forwarded-For を付けた状況にする（設計メモ 3.1 の client_address）
        builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new ClientAddressFilter()));
    }

    private sealed class ClientAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = ClientAddress;
                context.Request.Headers["X-Forwarded-For"] = ForgedAddress.ToString();
                await nextMiddleware(context);
            });
            next(app);
        };
    }

    // ---- NFR-016 の1：ログイン・ログアウト・ログイン失敗が、利用者ID・時刻・接続元とともに記録される ----

    [Fact]
    [Trait("Req", "NFR-016-1")]
    public async Task Nfr016_1_Login_success_login_failure_and_logout_are_recorded_with_user_time_and_address()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var userGuid = await UserGuidAsync(user.UserId);
        var browser = NewBrowser();

        using (var failed = await NewBrowser().LoginAsync(user, Clock.GetUtcNow(), password: Wrong))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        using (var login = await browser.LoginAsync(user, Clock.GetUtcNow().AddSeconds(31)))
        {
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        }

        using (var logout = await browser.PostAsync(AuthApi.Logout))
        {
            Assert.True(logout.IsSuccessStatusCode);
        }

        var all = await ReadEntriesAsync(tenant);
        var failure = Assert.Single(all, e => e.Fields.Action == AuditActions.LoginFailed);
        var success = Assert.Single(all, e => e.Fields.Action == AuditActions.LoginSucceeded);
        var logoutEntry = Assert.Single(all, e => e.Fields.Action == AuditActions.Logout);

        Assert.Equal("auth", failure.Kind); // 認証前の出来事は auth の連鎖（設計メモ 3.1）
        Assert.Equal("failed", failure.Fields.Outcome);
        Assert.Equal(userGuid, failure.Fields.Actor); // 存在する利用者なら利用者のID
        Assert.Equal("auth", success.Kind);
        Assert.Equal("succeeded", success.Fields.Outcome);
        Assert.Equal(userGuid, success.Fields.Actor);
        Assert.Equal("audit", logoutEntry.Kind); // 認証後のログアウトは audit の連鎖
        Assert.Equal(userGuid, logoutEntry.Fields.Actor);
        Assert.All(new[] { failure, success, logoutEntry }, e => Assert.Equal(ClientAddress, e.Fields.Client)); // 接続元
        Assert.True(failure.Fields.At <= success.Fields.At && success.Fields.At <= logoutEntry.Fields.At); // 時刻
    }

    [Fact]
    [Trait("Req", "NFR-016-1")]
    public async Task Nfr016_1_Forwarded_header_from_an_untrusted_source_is_not_recorded_as_the_client_address()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");

        using (await NewBrowser().LoginAsync(user, Clock.GetUtcNow(), password: Wrong))
        {
        }

        var failure = Assert.Single(await EntriesOfActionAsync(tenant, AuditActions.LoginFailed));
        Assert.Equal(ClientAddress, failure.Fields.Client);
        Assert.NotEqual(ForgedAddress, failure.Fields.Client); // 信頼する中継から届いたものだけを使う
    }

    [Fact]
    [Trait("Req", "NFR-016-1")]
    public async Task Nfr016_1_Typed_login_id_that_does_not_exist_is_never_stored_in_the_audit_log()
    {
        // 利用者名の欄にパスワードを打ち込む誤りがあり、そのまま残すと消せない連鎖にパスワードが残る（設計メモ 4節）
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        const string Typed = "Kakuu-Pass-typed1";

        var browser = NewBrowser();
        await browser.VisitAsync(); // 偽造リクエスト対策のトークンを受け取る（ないとログインの前に 400 になり、記録の経路を通らない）
        using var response = await browser.PostAsync(AuthApi.Login, new { tenantCode = tenant.Code, userId = Typed, password = Wrong, secondFactorCode = "000000" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        var all = await ReadEntriesAsync(tenant);
        Assert.DoesNotContain(all, e => e.RowText.Contains(Typed, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(all, e => e.RowText.Contains(Wrong, StringComparison.Ordinal));
        Assert.DoesNotContain(all, e => e.RowText.Contains(user.Password, StringComparison.Ordinal));
    }

    // ---- NFR-018 の1：時刻は端末やアプリの時計ではなく、DBの時計で付ける ----

    [Fact]
    [Trait("Req", "NFR-018-1")]
    public async Task Nfr018_1_Audit_time_comes_from_the_database_clock_not_from_the_application_clock()
    {
        Clock.Advance(TimeSpan.FromDays(-3650)); // アプリの時計（TimeProvider）を10年前にずらす。TOTP もこの時計に合わせて作られる
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");

        using var login = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var success = Assert.Single(await EntriesOfActionAsync(tenant, AuditActions.LoginSucceeded));
        var databaseNow = await ScalarAdminAsync<DateTimeOffset>("SELECT clock_timestamp()");
        Assert.InRange((databaseNow - success.Fields.At).TotalSeconds, 0, 120); // DBの時計の少し前。ずらした時計の値ではない
    }

    // ---- #86 への PM 追記：再設定・2要素の再登録・ロック解除・管理者権限の付与は、操作者と対象を含めて残る ----

    [Fact]
    [Trait("Req", "NFR-016-2")]
    public async Task Pm_note_password_reset_by_admin_is_recorded_with_operator_and_target()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, adminStaff) = await LoggedInAdminAsync(tenant);
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");

        using var reset = await admin.PostAsync(AuthApi.AdminResetPassword(user.UserId), new { identityVerificationMethod = "窓口で確認" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);

        var entry = Assert.Single(await EntriesOfActionAsync(tenant, AuditActions.PasswordReset));
        Assert.Equal(await UserGuidAsync(adminStaff.User.UserId), entry.Fields.Actor);
        Assert.Equal(await UserGuidAsync(user.UserId), entry.Fields.Target);
        Assert.NotNull(entry.Fields.TargetType);
        Assert.Equal("succeeded", entry.Fields.Outcome);
        Assert.DoesNotContain("窓口で確認", entry.RowText, StringComparison.Ordinal); // 自由記述は入れない
    }

    [Theory]
    [Trait("Req", "NFR-016-2")]
    [InlineData("enrol")]
    [InlineData("replace")]
    [InlineData("remove")]
    public async Task Pm_note_second_factor_enrol_replace_and_remove_are_recorded_with_operator_and_target(string kind)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, adminStaff) = await LoggedInAdminAsync(tenant);
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎", enrolSecondFactor: kind != "enrol");
        var path = AuthApi.EnrollSecondFactor + "/" + user.UserId;

        using var response = kind == "remove" ? await admin.SendAsync(HttpMethod.Delete, path) : await admin.SendAsync(HttpMethod.Put, path, AuthApi.EnrollSecondFactorBody);
        Assert.True(response.IsSuccessStatusCode, $"{kind} が {(int)response.StatusCode}");

        var action = kind switch
        {
            "enrol" => AuditActions.SecondFactorEnrol,
            "replace" => AuditActions.SecondFactorReplace,
            _ => AuditActions.SecondFactorRemove,
        };
        var entry = Assert.Single(await EntriesOfActionAsync(tenant, action));
        Assert.Equal(await UserGuidAsync(adminStaff.User.UserId), entry.Fields.Actor);
        Assert.Equal(await UserGuidAsync(user.UserId), entry.Fields.Target);
        Assert.DoesNotContain("otpauth", entry.RowText, StringComparison.OrdinalIgnoreCase); // 新しい鍵は入れない
    }

    [Fact]
    [Trait("Req", "NFR-016-2")]
    public async Task Pm_note_unlocking_an_account_is_recorded_with_operator_and_target()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, adminStaff) = await LoggedInAdminAsync(tenant);
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        await SetTenantSettingAsync(tenant, "auth.lockout_failure_count", "3");
        for (var i = 0; i < 3; i++)
        {
            using var failed = await NewBrowser().LoginAsync(user, Clock.GetUtcNow().AddSeconds(31 * i), password: Wrong);
        }

        using var reset = await admin.PostAsync(AuthApi.AdminResetPassword(user.UserId), new { identityVerificationMethod = "窓口で確認" }); // 再設定でロックも解ける（authentication.md）

        Assert.NotEmpty(await EntriesOfActionAsync(tenant, "account.lockout"));
        var unlock = Assert.Single(await EntriesOfActionAsync(tenant, AuditActions.AccountUnlock));
        Assert.Equal(await UserGuidAsync(adminStaff.User.UserId), unlock.Fields.Actor);
        Assert.Equal(await UserGuidAsync(user.UserId), unlock.Fields.Target);
    }

    [Fact]
    [Trait("Req", "NFR-016-2")]
    public async Task Pm_note_granting_the_admin_role_is_recorded_with_operator_and_target()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, adminStaff) = await LoggedInAdminAsync(tenant);
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "試験 看護A", Role.Nurse);

        await PutRolesAsync(admin, nurse.StaffId, "試験のため", Role.Nurse, Role.Admin);

        var entry = Assert.Single(await EntriesOfActionAsync(tenant, AuditActions.StaffRolesChanged));
        Assert.Equal(await UserGuidAsync(adminStaff.User.UserId), entry.Fields.Actor);
        Assert.Equal(nurse.StaffId, entry.Fields.Target);
        Assert.Equal("succeeded", entry.Fields.Outcome);
        Assert.DoesNotContain("試験のため", entry.RowText, StringComparison.Ordinal); // 理由の自由記述は入れない（職種の変更の記録に残る）
    }

    // ---- NFR-016 の3：監査の記録に失敗したとき、その操作は完了しない ----

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Nfr016_3_Business_write_is_rolled_back_when_audit_write_fails()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(tenant);
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "試験 看護A", Role.Nurse);
        var rolesBefore = await CountStaffRoleRowsVisibleToAsync(tenant);
        await RevokeAppInsertOnAuditAsync(); // 実行用の利用者から監査の INSERT の権限を外す

        using var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(nurse.StaffId), RolesBody(NurseAndClerk));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode); // 権限不足は不具合。繰り返しても直らない（設計メモ 7節）
        Assert.Equal(rolesBefore, await CountStaffRoleRowsVisibleToAsync(tenant)); // 業務の書き込みが残らない
        Assert.Empty(await ReadRoleChangesAsync(tenant, nurse.StaffId)); // 職種の変更の記録も残らない
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Nfr016_3_Lock_timeout_returns_503_and_does_not_change_the_business_data()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(tenant);
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "試験 看護A", Role.Nurse);
        var rolesBefore = await CountStaffRoleRowsVisibleToAsync(tenant);

        // 別のトランザクションが、同じ医療機関の audit の連鎖のロックを持ったまま（設計メモ 4節のキー）
        await using var holder = await OpenAdminAsync();
        await using var transaction = await holder.BeginTransactionAsync(Ct);
        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@k1, @k2)", holder, transaction))
        {
            lockCommand.Parameters.AddWithValue("k1", ReferenceChain.LockKey1("audit"));
            lockCommand.Parameters.AddWithValue("k2", ReferenceChain.LockKey2(tenant.Id));
            await lockCommand.ExecuteNonQueryAsync(Ct);
        }

        using var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(nurse.StaffId), RolesBody(NurseAndClerk));
        await transaction.RollbackAsync(Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode); // lock_timeout の後（一時的な障害）
        Assert.Equal(rolesBefore, await CountStaffRoleRowsVisibleToAsync(tenant));
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Nfr016_3_Denied_operation_is_recorded_after_rollback()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (nurse, staff) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

        using var response = await CallAsync(nurse, "order.confirm"); // 看護師は医師だけの操作を拒まれる
        await AssertForbiddenAsync(response, "看護師の order.confirm");

        var entry = Assert.Single(await EntriesOfActionAsync(tenant, AuditActions.AuthorizationDenied));
        Assert.Equal("denied", entry.Fields.Outcome);
        Assert.Equal(await UserGuidAsync(staff.User.UserId), entry.Fields.Actor);
        Assert.DoesNotContain(FictionalPatientName, entry.RowText, StringComparison.Ordinal);
        Assert.DoesNotContain("order.confirm", ProbeHits); // 拒んだ操作の中身は動いていない
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Nfr016_3_Denied_access_to_other_tenant_data_is_recorded_in_the_actor_tenant_and_not_in_the_other()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var b = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var (nurseA, staffA) = await LoggedInAsync(a, "test-nurse-01", Role.Nurse);
        var nurseB = await CreateStaffAsync(b, "test-nurse-02", "試験 看護B", Role.Nurse);
        var beforeB = (await ReadEntriesAsync(b)).Count;

        // Aの看護師が、Bの職員を指して管理の操作を呼ぶ（看護師には許されない操作）
        using var response = await nurseA.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(nurseB.StaffId), RolesBody(NurseAndClerk));
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);

        var denied = Assert.Single(await EntriesOfActionAsync(a, AuditActions.AuthorizationDenied)); // Aの連鎖に入る
        Assert.Equal(await UserGuidAsync(staffA.User.UserId), denied.Fields.Actor);
        Assert.Equal(beforeB, (await ReadEntriesAsync(b)).Count); // Bの連鎖には何も増えない
        Assert.Empty(await EntriesOfActionAsync(b, AuditActions.AuthorizationDenied));
    }
}
