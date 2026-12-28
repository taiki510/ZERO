using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 運用者のコマンドが出した鍵と、知らせ（#84 の実装E。【相談への答え】（2026-12-28）の5、docs/specs/staff-administration.md 9節、SA-52、HZ-803）。実装前の受入テスト。
/// 取り込みの後の <c>--reissue-imported-admin</c> は、本人とほかの管理者に1件ずつ知らせる（運用者がだまされて別の人に渡しても、先に戻った管理者が気づける）。<c>--create-initial-admin</c> は知らせない。
/// 元は <c>access.auth_event</c> の行。ログインなど、ほかの種類の行は、知らせにも確かめる口にも出ない。
/// </summary>
[Trait("Issue", "84")]
[Trait("Req", "SA-52")]
[Trait("Status", "Pending")]
public sealed class Issue84ReissuedAdminNoticeTests : TenantExportTestBase
{
    private sealed record EventRow(string Id, string Action, string UserId, DateTimeOffset At);

    private static async Task<List<EventRow>> EventsAsync(TestDatabase db, Guid tenant) =>
    [
        .. (await TextsAsync(db,
            """
            SELECT concat_ws('|', e.id, e.action, u.login_id, to_char(e.occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'))
            FROM access.auth_event e JOIN access.user_account u ON u.tenant_id = e.tenant_id AND u.id = e.subject_user_id WHERE e.tenant_id = @t ORDER BY e.occurred_at, e.id
            """, ("t", tenant))).Select(r => r.Split('|')).Select(c => new EventRow(c[0], c[1], c[2], DateTimeOffset.Parse(c[3], CultureInfo.InvariantCulture))),
    ];

    private static Task<long> AcksAsync(TestDatabase db, Guid tenant) => CountAsync(db, "SELECT count(*) FROM access.user_notice_ack WHERE tenant_id = @t", ("t", tenant));

    private static void AssertReissued(Notice notice, string audience, TestStaff target, EventRow source)
    {
        Assert.Equal((Notice.AuthEvent, Notice.Reissued, audience, "operator", source.Id, source.At), (notice.Kind, notice.Action, notice.Audience, notice.ActorKind, notice.Id, notice.OccurredAt));
        StaffDirectoryApi.AssertPerson(target, notice.Json["target"], "戻した人");
        foreach (var field in new[] { "performedBy", "requestedBy", "approvedBy", "reason" }) Assert.True(notice.Json[field] is null, $"運用者が戻した知らせに {field} がある");
    }

    /// <summary>1件でも断られるものが混ざれば、一緒に送ったものも残らない。</summary>
    private static async Task AssertNotMineAsync(Browser browser, TestDatabase db, Guid tenant, params (string, string)[] items)
    {
        using var response = await StaffDirectoryApi.AckAsync(browser, items);
        Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{string.Join("・", items)} を確かめた記録が {(int)response.StatusCode}");
        Assert.Equal(0, await AcksAsync(db, tenant));
    }

    [Fact]
    [Trait("Hazard", "HZ-803")]
    public async Task SA52_an_imported_admin_brought_back_by_the_operator_is_one_item_for_that_admin_and_one_for_the_other_admins_and_never_the_key()
    {
        var (tenant, aStaff, second, _, _) = await SeedLightAsync();
        var bStaff = second!;
        var (target, _) = await RoundTripAsync(tenant);
        var (a, aUser) = await ReissueAndLoginAsync(target, tenant, aStaff.User.UserId, aStaff.User.DisplayName);
        var (b, bUser) = await ReissueAndLoginAsync(target, tenant, bStaff.User.UserId, bStaff.User.DisplayName);
        var events = await EventsAsync(target.Database, tenant.Id);
        var ofA = Assert.Single(events, e => e.Action == Notice.Reissued && e.UserId == aStaff.User.UserId);
        var ofB = Assert.Single(events, e => e.Action == Notice.Reissued && e.UserId == bStaff.User.UserId);

        foreach (var (browser, me, mine, other, others) in new[] { (a, aStaff, ofA, bStaff, ofB), (b, bStaff, ofB, aStaff, ofA) })
        {
            var notices = await StaffDirectoryApi.NoticesAsync(browser);
            Assert.Equal(2, notices.Count); // ログインや、鍵を出したことそのものは、別の項目にしない
            AssertReissued(Assert.Single(notices, n => n.Audience == Notice.Self), Notice.Self, me, mine);
            AssertReissued(Assert.Single(notices, n => n.Audience == Notice.Admins), Notice.Admins, other, others);
            Assert.Equal((2, 0), await StaffDirectoryApi.CountAsync(browser));
            var text = await StaffDirectoryApi.TextAsync(browser, StaffDirectoryApi.Notices);
            foreach (var secret in new[] { OperatorPassword, Base32Encode(aUser.SecondFactorSecret), Base32Encode(bUser.SecondFactorSecret) }) Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }

        var login = Assert.Single(events, e => e.Action == "login.succeeded" && e.UserId == aStaff.User.UserId);
        await AssertNotMineAsync(a, target.Database, tenant.Id, (Notice.AuthEvent, ofB.Id), (Notice.AuthEvent, login.Id));

        await StaffDirectoryApi.AckOkAsync(a, (Notice.AuthEvent, ofB.Id));
        Assert.Equal((1, 1L), ((await StaffDirectoryApi.CountAsync(a)).Unacknowledged, await AcksAsync(target.Database, tenant.Id)));
        Assert.Equal(2, (await StaffDirectoryApi.CountAsync(b)).Unacknowledged); // B の本人あては、確かめていないまま
    }

    [Fact]
    [Trait("Hazard", "HZ-803")]
    [Trait("Req", "SA-50")]
    public async Task SA50_credentials_of_an_imported_admin_reissued_by_the_operator_do_not_keep_the_name_of_an_admin_who_started_earlier()
    {
        var (tenant, aStaff, second, _, _) = await SeedLightAsync();
        var bStaff = second!;
        var (target, _) = await RoundTripAsync(tenant);
        var (a, _) = await ReissueAndLoginAsync(target, tenant, aStaff.User.UserId, aStaff.User.DisplayName);
        using (var reset = await a.PostAsync(AuthApi.AdminResetPassword(bStaff.User.UserId), new { identityVerificationMethod = "窓口で確認（試験）" })) Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var half = (await StaffDirectoryApi.RowAsync(a, bStaff))["credentials"]!;
        StaffDirectoryApi.AssertPerson(aStaff, half["passwordIssued"]!["by"], "途中で仮のパスワードを出した人"); // 対照

        var (exit, output, _) = await ReissueAsync(target, tenant.Code, bStaff.User.UserId);
        Assert.True(exit == 0, output);

        var events = await EventsAsync(target.Database, tenant.Id);
        foreach (var staff in new[] { aStaff, bStaff })
        {
            var at = Assert.Single(events, e => e.Action == Notice.Reissued && e.UserId == staff.User.UserId).At;
            AssertIssuedByOperator((await StaffDirectoryApi.RowAsync(a, staff))["credentials"]!, at);
        }
    }

    [Fact]
    [Trait("Req", "SA-50")]
    public async Task SA52_making_the_first_admin_is_not_told_and_other_authentication_events_are_never_items()
    {
        const string Code = "kakuu-84";
        const string AdminId = "test-admin-01";
        const string AdminName = "試験 管理者一";
        var owner = Root.Database.OwnerConnectionString;
        var id = await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse(Code), "架空八四医院", Ct);
        var first = await AccessModule.CreateInitialAdminAsync(owner, id, TenantCode.Parse(Code), AdminId, AdminName, Password, Ct);
        var user = new TestUser(new TestTenant(id.Value, Code, "架空八四医院"), AdminId, AdminName, Password, Base32Decode(first.SecondFactorSecret), IsAdmin: true);
        var browser = NewBrowser();
        using (var login = await browser.LoginAsync(user, Clock.GetUtcNow())) Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        Assert.Empty(await StaffDirectoryApi.NoticesAsync(browser));
        Assert.Equal((0, 0), await StaffDirectoryApi.CountAsync(browser));

        var events = await EventsAsync(Root.Database, id.Value);
        Assert.Equal(["initial_admin.created", "login.succeeded"], events.Select(e => e.Action).Order(StringComparer.Ordinal));
        foreach (var row in events) await AssertNotMineAsync(browser, Root.Database, id.Value, (Notice.AuthEvent, row.Id));
        AssertIssuedByOperator(StaffDirectoryApi.Row(await StaffDirectoryApi.ListAsync(browser), AdminId)["credentials"]!, events.Single(e => e.Action == "initial_admin.created").At);
    }

    private static void AssertIssuedByOperator(JsonNode credentials, DateTimeOffset at)
    {
        foreach (var part in new[] { "passwordIssued", "secondFactorIssued" })
        {
            Assert.True(credentials[part] is not null, $"{part} がない");
            StaffDirectoryApi.AssertPerson(null, credentials[part]!["by"], part);
            Assert.Equal(at, credentials[part]!["at"]!.GetValue<DateTimeOffset>());
        }
    }
}
