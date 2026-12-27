using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 2つ目の要素の登録・再登録に、本人確認の方法を求めて残すこと（#84 の実装C。docs/specs/staff-administration.md 5.8・8.2、SA-25）。実装前の受入テスト。
/// 本人を確かめずに鍵を付け替えると、その人になりすませる。方法のない要求では何も変わらず、通ったものは「だれが・だれの・何を・どう確かめて」が残ることを確かめる。
/// </summary>
[Trait("Issue", "84")]
[Trait("Req", "SA-25")]
[Trait("Status", "Pending")]
public sealed class Issue84SecondFactorVerificationTests : Issue84RegistrationTestBase
{
    private const string Method = "対面で職員証を確認（試験）";

    private static StringContent Json(string text) => new StringContent(text, Encoding.UTF8, "application/json");

    private Task<IReadOnlyList<SecondFactorChangeRow>> ChangesOfAsync(TestTenant tenant) => StaffRegistration.SecondFactorChangesAsync(Root, tenant.Id);

    [Fact]
    public async Task SA25_without_a_way_of_verification_the_factor_the_password_and_the_sessions_stay_as_they_were()
    {
        var w = await TwoAdminsAsync();
        var (nurseBrowser, nurse) = await LoggedInAsync(w.Tenant, "test-nurse-01", Role.Nurse);
        var fresh = await NurseAsync(w.Tenant, 2);
        using (var removed = await RemoveFactorAsync(w.A, fresh)) Assert.True(removed.IsSuccessStatusCode); // 鍵のない人（登録）と、ある人（再登録）の両方で見る
        var before = (await StaffUsage.CredentialsAsync(Root, nurse.StaffId), await StaffUsage.CredentialsAsync(Root, fresh.StaffId), await ChangesOfAsync(w.Tenant));
        Assert.Single(before.Item3);

        foreach (var target in new[] { nurse, fresh })
        {
            foreach (var (body, because) in new (string, string)[]
                     {
                         ("{}", "方法がない"), ("""{"identityVerificationMethod":null}""", "null"), ("""{"identityVerificationMethod":""}""", "空"),
                         ("""{"identityVerificationMethod":" 　 "}""", "空白だけ"), ($$"""{"identityVerificationMethod":"{{new string('長', 201)}}"}""", "201文字"),
                         ("""{"identityVerificationMethod":1}""", "数"), ("""{"identityVerificationMethod":"確認\u0000"}""", "NUL"),
                         ("""{"identityVerificationMethod":"確認\ud800"}""", "対にならないサロゲート"), ("[]", "配列"), ("null", "null の本文"),
                     })
            {
                using var response = await w.B.SendAsync(HttpMethod.Put, StaffUsage.SecondFactorPath(target.User.UserId), Json(body));
                var text = await response.Content.ReadAsStringAsync(Ct);
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{because}：400 のはずが {(int)response.StatusCode}");
                Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("otpauth", text, StringComparison.OrdinalIgnoreCase);
            }

            using var empty = await w.B.SendAsync(HttpMethod.Put, StaffUsage.SecondFactorPath(target.User.UserId)); // 本文そのものがない
            StaffUsage.AssertRefused(empty, "本文がない");
        }

        var after = (await StaffUsage.CredentialsAsync(Root, nurse.StaffId), await StaffUsage.CredentialsAsync(Root, fresh.StaffId), await ChangesOfAsync(w.Tenant));
        Assert.Equal((before.Item1, before.Item2), (after.Item1, after.Item2));
        Assert.Equal(before.Item3, after.Item3);
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(nurseBrowser)); // 入っている人が切れない
        await LoginAgainOkAsync(nurse.User); // 前の鍵のまま入れる
    }

    [Fact]
    public async Task SA25_enrolling_replacing_and_removing_each_leave_who_whom_what_and_how_without_the_key()
    {
        var w = await TwoAdminsAsync();
        var person = await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Nurse);
        var (a, b, user) = (await UserIdOf(w.AStaff), await UserIdOf(w.BStaff), await UserIdOf(person.Staff));
        var path = StaffUsage.SecondFactorPath(NewUser);

        var secrets = new List<string>();
        foreach (var (admin, method) in new[] { (w.A, Method), (w.B, $" {new string('長', 200)} ") }) // 200文字まで。前後の空白は除いて残す
        {
            using var enrolled = await admin.SendAsync(HttpMethod.Put, path, new { identityVerificationMethod = method });
            Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
            secrets.Add((string)(await JsonOf(enrolled))!["secret"]!);
        }

        using (var removed = await w.B.SendAsync(HttpMethod.Delete, path)) Assert.True(removed.IsSuccessStatusCode);
        using (var again = await w.B.SendAsync(HttpMethod.Delete, path)) Assert.True(again.IsSuccessStatusCode); // 外すものがないので、記録は増えない
        using (var enrolled = await w.B.SendAsync(HttpMethod.Put, path, new { identityVerificationMethod = Method })) Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);

        Assert.Equal(
            new SecondFactorChangeRow[]
            {
                new(user, StaffRegistration.Enrolled, a, Method), new(user, StaffRegistration.ReEnrolled, b, new string('長', 200)),
                new(user, StaffRegistration.Removed, b, null), new(user, StaffRegistration.Enrolled, b, Method),
            },
            await ChangesOfAsync(w.Tenant));

        // 鍵は、記録の行・監査・ログのどこにもない。本人確認の方法（自由記述）も、記録の行のほかには出ない
        var rows = (string)(await StaffUsage.ScalarAsync(Root, "SELECT coalesce(string_agg(to_jsonb(c)::text, ' '), '') FROM access.second_factor_change c WHERE tenant_id = @t", ("t", w.Tenant.Id)))!;
        var audits = (string)(await StaffUsage.ScalarAsync(Root, "SELECT coalesce(string_agg(to_jsonb(e)::text, ' '), '') FROM audit.audit_entry e WHERE tenant_id = @t", ("t", w.Tenant.Id)))!;
        foreach (var secret in secrets)
        {
            var hex = Convert.ToHexStringLower(TenantExport.TenantExportTestBase.Base32Decode(secret));
            foreach (var text in new[] { rows, audits, string.Join('\n', Logs.Lines) })
            {
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(hex, text, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.DoesNotContain(Method, audits, StringComparison.Ordinal);
        Assert.DoesNotContain(Logs.Lines, l => l.Contains(Method, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SA25_a_refused_operation_leaves_no_record_and_another_clinic_is_404_and_unchanged()
    {
        var w = await TwoAdminsAsync();
        var other = await TwoAdminsAsync("kakuu-85", "架空八五医院");
        var theirs = await CreateStaffAsync(other.Tenant, "their-nurse", "架空 看護五", Role.Nurse);
        var disabled = await NurseAsync(w.Tenant);
        await DisableOkAsync(w.A, disabled);
        var nurse = await NurseAsync(w.Tenant, 2);
        var before = (await StaffUsage.CredentialsAsync(Root, theirs.StaffId), await StaffUsage.CredentialsAsync(Root, disabled.StaffId));

        using (var foreign = await EnrolAsync(w.A, theirs))
        using (var missing = await w.A.SendAsync(HttpMethod.Put, StaffUsage.SecondFactorPath("nobody.at.all"), ResetBody))
        {
            Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (foreign.StatusCode, missing.StatusCode));
            Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await missing.Content.ReadAsStringAsync(Ct)));
        }

        using (var self = await EnrolAsync(w.A, w.AStaff)) await StaffUsage.AssertProblemAsync(self, HttpStatusCode.Conflict, SelfTarget);
        using (var gone = await EnrolAsync(w.A, disabled)) await StaffUsage.AssertProblemAsync(gone, HttpStatusCode.Conflict, UserDisabled);
        using (var reset = await ResetAsync(w.A, nurse)) Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        using (var both = await EnrolAsync(w.A, nurse)) await StaffUsage.AssertProblemAsync(both, HttpStatusCode.Conflict, NeedsAnotherAdmin);

        Assert.Empty(await ChangesOfAsync(w.Tenant));
        Assert.Empty(await ChangesOfAsync(other.Tenant));
        Assert.Equal(before, (await StaffUsage.CredentialsAsync(Root, theirs.StaffId), await StaffUsage.CredentialsAsync(Root, disabled.StaffId)));
        using (var ok = await EnrolAsync(w.B, nurse)) Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Single(await ChangesOfAsync(w.Tenant)); // 対照：通った操作は残る
        Assert.Empty(await ChangesOfAsync(other.Tenant));
    }

    [Theory]
    [InlineData("enrol")]
    [InlineData("remove")]
    public async Task SA25_when_the_audit_cannot_be_written_neither_the_factor_nor_the_record_changes(string what)
    {
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        var before = await StaffUsage.CredentialsAsync(Root, nurse.StaffId);
        await using (await HoldAuditLockAsync(w.Tenant))
        {
            using var failed = what == "enrol" ? await EnrolAsync(w.B, nurse) : await RemoveFactorAsync(w.B, nurse);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            Assert.DoesNotContain("secret", await failed.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(before, await StaffUsage.CredentialsAsync(Root, nurse.StaffId));
        Assert.Empty(await ChangesOfAsync(w.Tenant));
    }

    [Fact]
    public async Task SA25_a_verification_that_the_database_cannot_store_is_400_for_the_password_reset_too()
    {
        // 今ある再設定の口（実装Bで直した）と、同じ決まりであることの対照
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        foreach (var body in new[] { """{"identityVerificationMethod":"確認\u0000"}""", """{"identityVerificationMethod":"確認\ud800"}""" })
        {
            using var reset = await w.A.PostAsync(AuthApi.AdminResetPassword(nurse.User.UserId), Json(body));
            using var enrol = await w.A.SendAsync(HttpMethod.Put, StaffUsage.SecondFactorPath(nurse.User.UserId), Json(body));
            Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (reset.StatusCode, enrol.StatusCode));
        }
    }
}
