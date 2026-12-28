using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 今ログインできない医師と、検査結果の確認者（#84 の実装E。【相談への答え】（2026-12-28）の1、HZ-527、docs/specs/staff-administration.md 15節、lab-results-import.md 7.5、lab-results-review.md 3.3・6.6）。
/// 確認はログインできないと行えないので、利用状態が有効でも、未発行・再発行待ち・鍵なし・仮のパスワードの期限切れの医師は、新しく選べず、すでに確認者なら「使えない医師」として先に並ぶ。
/// 停止・無効の医師は <see cref="Issue84StoppedReviewerTests"/>。<c>Status=Pending</c> の付いた試験は、実装前の受入テスト。付いていない1つは、今も成り立っていて、実装の後も変わらないこと。
/// </summary>
[Trait("Issue", "84")]
[Trait("Req", "SA-7")]
[Trait("Hazard", "HZ-527")]
public sealed class Issue84ReviewerWhoCannotLogInTests : Issue534LabReviewTestBase
{
    private const string NotIssued = "not-issued";
    private const string OnlyAPassword = "only-a-password-was-issued";
    private const string AwaitingReissue = "awaiting-reissue";
    private const string FactorRemoved = "second-factor-removed";
    private const string TemporaryExpired = "temporary-password-expired";

    private static readonly object VerifiedBody = new { identityVerificationMethod = "窓口で職員証を確認（試験）" };

    /// <summary>使う人たち。時計を大きく進めると、みなログインし直す。</summary>
    private sealed record People(Browser Clerk, Browser DoctorA, Browser Admin);

    private static async Task OkAsync(Task<HttpResponseMessage> request, string what)
    {
        using var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"{what}が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
    }

    private static Task ResetAsync(Browser admin, TestStaff staff) => OkAsync(admin.PostAsync(AuthApi.AdminResetPassword(staff.User.UserId), VerifiedBody), "再設定");

    private static Task EnrolAsync(Browser admin, TestStaff staff) => OkAsync(admin.SendAsync(HttpMethod.Put, StaffUsage.SecondFactorPath(staff.User.UserId), VerifiedBody), "2つ目の要素の登録");

    private async Task<Browser> LoginAgainAsync(TestUser user)
    {
        var browser = NewBrowser();
        using var response = await browser.LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return browser;
    }

    /// <summary>医師を画面から登録する。職種は付くが、資格情報はまだない（管理者は1人なので、自分で承認できるようにしておく）。</summary>
    private async Task<TestStaff> RegisterPhysicianAsync(LvCtx v)
    {
        await StaffApproval.AllowSelfApprovalInDbAsync(Root, v.S.Tenant.Id);
        using var response = await StaffRegistration.SendAsync(v.Admin, StaffRegistration.Body("test-doctor-84", "架空 医師八四", Guid.NewGuid(), Role.Physician));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = Guid.Parse((string)(await JsonOf(response))!["staffId"]!);
        Assert.Equal("physician", (await StaffApproval.RolesAsync(Root, id)).Roles);
        return new TestStaff(new TestUser(v.S.Tenant, "test-doctor-84", "架空 医師八四", "", [], IsAdmin: false), id, [Role.Physician]);
    }

    /// <summary>医師を、利用状態は有効のまま、ログインできない状態にする。登録したばかりの2つは新しい人、ほかは医師B。</summary>
    private async Task<(TestStaff Physician, People People)> CannotLogInAsync(LvCtx v, string why)
    {
        var (physician, people) = (v.DoctorBStaff, new People(v.S.Clerk, v.DoctorA, v.Admin));
        switch (why)
        {
            case NotIssued:
                physician = await RegisterPhysicianAsync(v);
                break;
            case OnlyAPassword:
                physician = await RegisterPhysicianAsync(v);
                await ResetAsync(v.Admin, physician);
                break;
            case AwaitingReissue: // 取り込んだ人の状態。1つの DB の中では API で作れない
                Assert.Equal(1, await StaffUsage.ExecAsync(Root,
                    """
                    UPDATE access.user_account SET credential_status = 'awaiting_reissue', password_hash = NULL, second_factor_secret = NULL, second_factor_enrolled_by = NULL
                    WHERE id = (SELECT user_id FROM access.staff WHERE id = @s)
                    """, ("s", physician.StaffId)));
                break;
            case FactorRemoved:
                await OkAsync(v.Admin.SendAsync(HttpMethod.Delete, StaffUsage.SecondFactorPath(physician.User.UserId)), "2つ目の要素の解除");
                break;
            case TemporaryExpired:
                await ResetAsync(v.Admin, physician);
                Clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1));
                var clerk = new TestUser(v.S.Tenant, "test-user-01", "架空 事務一", Password, SecretFor("test-user-01"), IsAdmin: false);
                people = new People(await LoginAgainAsync(clerk), await LoginAgainAsync(v.S.PhysicianStaff.User), await LoginAgainAsync(v.AdminStaff.User));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(why), why, null);
        }

        Assert.Equal(StaffUsage.Active, (await StaffUsage.StateAsync(Root, physician.StaffId)).Status); // 停止・無効とは別の理由で、使えない
        return (physician, people);
    }

    /// <summary>仮のパスワードと2つ目の要素を出し、ログインできるようにする。</summary>
    private static async Task CanLogInAgainAsync(People people, TestStaff physician)
    {
        await ResetAsync(people.Admin, physician);
        await EnrolAsync(people.Admin, physician);
    }

    /// <summary>指示のない報告を取り込む。まだだれにも結び付かない。</summary>
    private async Task<string> UnlinkedReportAsync(LvCtx v, Browser clerk, string accession)
    {
        var yesterday = Yesterday(v.C);
        await ImportOkAsync(clerk, Batch(TwoItems(v.C, accession, collected: yesterday, reported: yesterday, viaOrder: false)));
        var report = await ReportIdAsync(v.C, accession);
        Assert.Equal(0, await LiveLinksAsync(v.S.Tenant, report));
        return report;
    }

    private static async Task<HttpResponseMessage> LinkToReviewerAsync(LvCtx v, Browser clerk, string report, TestStaff reviewer) =>
        await LinkAsync(clerk, report, v.C.P1, await DemographicsVersionOfAsync(clerk, v.C.P1), 1, null, reviewer.StaffId);

    private static bool ReviewerActive(JsonNode list, string report) => (bool)Items(list).Single(i => (string)i["reportId"]! == report)["reviewerActive"]!;

    private static async Task<(int List, int Count)> InactiveCountsAsync(Browser physician) =>
        ((int)(await PendingOkAsync(physician, "all"))["reviewerInactiveCount"]!, (int)(await PendingCountOkAsync(physician))["reviewerInactive"]!);

    [Theory]
    [InlineData(NotIssued)]
    [InlineData(OnlyAPassword)]
    [InlineData(AwaitingReissue)]
    [InlineData(FactorRemoved)]
    [InlineData(TemporaryExpired)]
    [Trait("Req", "REQ-602-7")]
    [Trait("Status", "Pending")]
    public async Task SA7_a_physician_who_cannot_log_in_now_cannot_be_chosen_as_the_reviewer_until_the_credentials_are_complete(string why)
    {
        var v = await LvSetupAsync();
        var (physician, people) = await CannotLogInAsync(v, why);
        var report = await UnlinkedReportAsync(v, people.Clerk, "S84-CHOOSE");
        var before = await RowsAsync(v.S.Tenant);

        using (var refused = await LinkToReviewerAsync(v, people.Clerk, report, physician))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Equal(ProblemOf("reviewer-not-physician"), await ProblemTypeAsync(refused));
        }

        Assert.Equal(before, await RowsAsync(v.S.Tenant));
        Assert.Equal(0, await LiveLinksAsync(v.S.Tenant, report));

        await CanLogInAgainAsync(people, physician);
        AssertSuccess(await LinkToReviewerAsync(v, people.Clerk, report, physician));
        Assert.True(ReviewerActive(await PendingOkAsync(people.DoctorA, "all"), report));
    }

    [Theory]
    [InlineData(AwaitingReissue)]
    [InlineData(FactorRemoved)]
    [InlineData(TemporaryExpired)]
    [Trait("Req", "REQ-604-1")]
    [Trait("Status", "Pending")]
    public async Task SA7_LV10_reports_of_a_reviewer_who_can_no_longer_log_in_are_listed_first_counted_and_reviewable_by_another_physician(string why)
    {
        var v = await LvSetupAsync();
        var active = await LinkedReportAsync(v, "S84-ACT");
        await ShiftLinkedAtAsync(active, 3); // 古いほうを先に並べる条件より、使えない医師を先にする
        var (first, second) = (await UnlinkedReportAsync(v, v.S.Clerk, "S84-ONE"), await UnlinkedReportAsync(v, v.S.Clerk, "S84-TWO"));
        foreach (var report in new[] { first, second }) AssertSuccess(await LinkToReviewerAsync(v, v.S.Clerk, report, v.DoctorBStaff));
        Assert.Equal((0, 0), await InactiveCountsAsync(v.DoctorA)); // 対照

        var (_, people) = await CannotLogInAsync(v, why);

        var list = await PendingOkAsync(people.DoctorA, "all");
        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal), Items(list).Take(2).Select(i => (string)i["reportId"]!).Order(StringComparer.Ordinal));
        Assert.Equal((false, false, true), (ReviewerActive(list, first), ReviewerActive(list, second), ReviewerActive(list, active)));
        Assert.Equal((2, 2), await InactiveCountsAsync(people.DoctorA));
        await ReviewCurrentOkAsync(people.DoctorA, first, v.C.P1);
        Assert.Equal((1, 1), await InactiveCountsAsync(people.DoctorA));

        await CanLogInAgainAsync(people, v.DoctorBStaff);
        Assert.Equal((0, 0), await InactiveCountsAsync(people.DoctorA));
        Assert.True(ReviewerActive(await PendingOkAsync(people.DoctorA, "all"), second));
    }

    [Fact]
    [Trait("Req", "REQ-604-1")]
    [Trait("Status", "Pending")]
    public async Task SA7_a_result_with_an_order_is_linked_even_if_the_author_cannot_log_in_and_is_shown_as_having_no_usable_reviewer()
    {
        // 確認者は指示の書き手で、選べない。結び付けを止めると、結果がだれの一覧にも出ない
        var v = await LvSetupAsync();
        await OkAsync(v.Admin.SendAsync(HttpMethod.Delete, StaffUsage.SecondFactorPath(v.S.PhysicianStaff.User.UserId)), "2つ目の要素の解除");

        var byFile = await LinkedReportAsync(v, "S84-ORDER"); // 自動で結び付いたことまで確かめる
        var byHand = await UnlinkedReportAsync(v, v.S.Clerk, "S84-HAND");
        AssertSuccess(await LinkAsync(v.S.Clerk, byHand, v.C.P1, await DemographicsVersionOfAsync(v.S.Clerk, v.C.P1), 1, v.C.O1, reason: "伝票を確かめた（試験）"));

        var list = await PendingOkAsync(v.DoctorB, "all");
        Assert.Equal((false, false), (ReviewerActive(list, byFile), ReviewerActive(list, byHand)));
        Assert.Equal((2, 2), await InactiveCountsAsync(v.DoctorB));
        await ReviewCurrentOkAsync(v.DoctorB, byFile, v.C.P1);
        Assert.Equal((1, 1), await InactiveCountsAsync(v.DoctorB));
    }

    [Fact]
    [Trait("Req", "REQ-602-7")]
    public async Task SA7_a_physician_locked_out_by_wrong_passwords_or_given_a_fresh_temporary_password_can_still_be_chosen_as_the_reviewer()
    {
        // 失敗によるロックは短い。期限の内の仮のパスワードなら、本人がログインできる
        var v = await LvSetupAsync();
        for (var i = 0; i < 5; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            using var wrong = await NewBrowser().LoginAsync(v.DoctorBStaff.User, Clock.GetUtcNow(), password: Wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        Clock.Advance(TimeSpan.FromSeconds(30));
        using (var locked = await NewBrowser().LoginAsync(v.DoctorBStaff.User, Clock.GetUtcNow())) Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        var whileLocked = await UnlinkedReportAsync(v, v.S.Clerk, "S84-LOCKED");
        AssertSuccess(await LinkToReviewerAsync(v, v.S.Clerk, whileLocked, v.DoctorBStaff));

        await ResetAsync(v.Admin, v.DoctorBStaff);
        var temporary = await UnlinkedReportAsync(v, v.S.Clerk, "S84-TEMP");
        AssertSuccess(await LinkToReviewerAsync(v, v.S.Clerk, temporary, v.DoctorBStaff));

        var list = await PendingOkAsync(v.DoctorA, "all");
        Assert.Equal((true, true), (ReviewerActive(list, whileLocked), ReviewerActive(list, temporary)));
        Assert.Equal((0, 0), await InactiveCountsAsync(v.DoctorA));
    }
}
