using System.Net;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 受付の担当医の候補で、同じ氏名の医師を利用者ID で見分けられること（#1451。危険事象の一覧 HZ-805 の残り、docs/specs/staff-administration.md 21.8）の、候補を返す口の側。
/// 実装前の受入テスト。画面の側は web/src/reception/namesakePhysician.acceptance.test.tsx と web/src/billing/namesakePhysician.acceptance.test.tsx。
/// 項目名は、職員の利用者ID を返すほかの口（会計連携の医師の対応の一覧、職員の一覧）と同じ userId と置いた。
/// 候補の口に触れる既存の試験（管理者の 403、未認証の 401、別の医療機関の医師での受付の拒否）は Issue244ReceptionAcceptanceTests にある。
/// </summary>
[Trait("Issue", "1451")]
[Trait("Hazard", "HZ-805")]
[Trait("Status", "Pending")]
public sealed class Issue1451NamesakePhysicianAcceptanceTests : ReceptionTestBase
{
    /// <summary>準備の医師（test-user-11）と同じ氏名で、登録し直した医師。</summary>
    private const string Namesake = "架空 医師一";
    private const string NamesakeUserId = "test-doctor-1451";

    [Fact]
    public async Task AC1_each_candidate_carries_its_own_user_id_and_the_chosen_one_of_two_namesakes_becomes_the_attending_physician()
    {
        var s = await SetUpReceptionAsync();
        var first = s.PhysicianStaff;
        var second = await CreateStaffAsync(s.Tenant, NamesakeUserId, Namesake, Role.Physician);
        var other = await CreateStaffAsync(s.Tenant, "test-doctor-other", "架空 医師二", Role.Physician);
        Assert.Equal(first.User.DisplayName, second.User.DisplayName); // 場面の前提：氏名だけでは見分けられない

        var candidates = await CandidatesAsync(s.Clerk);

        // 職員ID と利用者ID の組が入れ替わらない（入れ替わると、見分けて選んでも別の医師になる）
        var expected = new[] { first, second, other }.Select(p => (p.StaffId, Name: p.User.DisplayName, (string?)p.User.UserId)).OrderBy(p => p.StaffId);
        Assert.Equal(expected, candidates.OrderBy(p => p.StaffId));

        // 利用者ID を手がかりに選んだ職員が、受付の担当医になる（2人とも）
        foreach (var (userId, person) in new[] { (first.User.UserId, 1), (NamesakeUserId, 2) })
        {
            var chosen = Assert.Single(candidates, c => c.UserId == userId).StaffId;
            var (patient, _) = await RegisterOkAsync(s.Clerk, Person(person));
            var visit = await GetEncounterAsync(s.Clerk, await CreateOkAsync(s.Clerk, CreateBody(patient, s, physician: chosen)));
            Assert.Equal((userId == NamesakeUserId ? second : first).StaffId.ToString(), (string?)visit["attendingPhysician"]!["staffId"]);
        }
    }

    [Fact]
    public async Task AC1_when_one_of_two_namesakes_is_suspended_only_the_other_remains_with_its_own_user_id()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await LoginStaffAsync(s.Tenant, "test-admin-01", "架空 管理一", Role.Admin);
        var second = await CreateStaffAsync(s.Tenant, NamesakeUserId, Namesake, Role.Physician);
        Assert.Equal(2, (await CandidatesAsync(s.Clerk)).Count(c => c.Name == Namesake));

        await StaffUsage.SuspendOkAsync(Root, admin, s.PhysicianStaff.StaffId);

        Assert.Equal((second.StaffId, Namesake, (string?)NamesakeUserId), Assert.Single(await CandidatesAsync(s.Clerk)));
        Assert.DoesNotContain(s.PhysicianStaff.User.UserId, await RawAsync(s.Clerk), StringComparison.Ordinal); // 候補から外れた人の利用者ID も出ない
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task ISO_a_namesake_of_another_tenant_and_a_non_physician_namesake_give_neither_a_candidate_nor_a_user_id()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var foreign = await CreateStaffAsync(b.Tenant, "test-foreign-1451", Namesake, Role.Physician);
        await CreateStaffAsync(a.Tenant, "test-nurse-1451", Namesake, Role.Nurse);

        // 対照：B では見える（場面の値が実際に登録されている）
        Assert.Contains((foreign.StaffId, Namesake, (string?)"test-foreign-1451"), await CandidatesAsync(b.Clerk));

        Assert.Equal((a.PhysicianStaff.StaffId, Namesake, (string?)a.PhysicianStaff.User.UserId), Assert.Single(await CandidatesAsync(a.Clerk)));
        var raw = await RawAsync(a.Clerk);
        Assert.DoesNotContain("test-foreign-1451", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("test-nurse-1451", raw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task AC1_user_ids_of_candidates_are_not_given_without_the_permission_or_a_login()
    {
        var s = await SetUpReceptionAsync();
        var admin = await LoginAsync(s.Tenant, "test-admin-01", "架空 管理一", Role.Admin);
        var ids = new[] { s.PhysicianStaff.User.UserId, NamesakeUserId };
        await CreateStaffAsync(s.Tenant, NamesakeUserId, Namesake, Role.Physician);
        var allowed = await RawAsync(s.Clerk); // 対照：権限のある職種には出る
        Assert.All(ids, id => Assert.Contains(id, allowed, StringComparison.Ordinal));

        foreach (var (browser, status) in new[] { (admin, HttpStatusCode.Forbidden), (NewBrowser(), HttpStatusCode.Unauthorized) })
        {
            using var response = await browser.GetAsync("/api/reception/options");
            Assert.Equal(status, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.All(ids, id => Assert.DoesNotContain(id, body, StringComparison.Ordinal));
        }
    }

    private static async Task<IReadOnlyList<(Guid StaffId, string Name, string? UserId)>> CandidatesAsync(Browser browser)
    {
        using var response = await browser.GetAsync("/api/reception/options");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!["physicians"]!.AsArray()
            .Select(p => (Guid.Parse((string)p!["staffId"]!), (string)p["displayName"]!, (string?)p["userId"])).ToList();
    }

    private static async Task<string> RawAsync(Browser browser)
    {
        using var response = await browser.GetAsync("/api/reception/options");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Ct);
    }
}
