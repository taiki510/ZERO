using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 職員の登録の口（#84 の実装C。docs/specs/staff-administration.md 6.2〜6.4、SA-9・20・22 の登録の分、NFR-007 の1、NFR-010 の1）。実装前の受入テスト。
/// 登録しただけでは何もできないこと、二重に送っても1人しかできないこと、断られた登録で何も残らないこと、別の医療機関に触れないことを確かめる。
/// 登録した人が入れるまで（資格情報）は <see cref="Issue84RegistrationCredentialTests"/>。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84RegistrationTests : Issue84RegistrationTestBase
{
    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000"); // ログインの回数の制限は、この試験の対象でない
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    // ---- 登録と承認 ----

    [Fact]
    [Trait("Req", "SA-21")]
    [Trait("Req", "NFR-007-1")]
    [Trait("Req", "NFR-010-1")]
    public async Task SA21_a_registered_person_has_no_role_and_no_credentials_until_another_admin_approves_the_first_role()
    {
        var w = await TwoAdminsAsync();
        var requestId = Guid.NewGuid();

        using var response = await StaffRegistration.SendAsync(w.A, StaffRegistration.Body(NewUser, NewName, requestId, Role.Nurse, Role.Clerk));
        var (staffId, change) = await ReadCreatedAsync(response);

        var row = await RowAsync(w.Tenant, NewUser);
        Assert.Equal(
            new RegistrationRow(staffId, row.UserId, NewUser, NewName, "", 0, StaffRegistration.NotIssued, false, false, StaffUsage.Active, await UserIdOf(w.AStaff), requestId), row);
        var request = Assert.Single(await RequestsAsync(w.Tenant));
        Assert.Equal(("roles", (Guid?)staffId, "", (int?)0, "clerk,nurse", StaffRegistration.Reason), (request.Kind, request.StaffId, request.BaseRoles, request.BaseRolesRevision, request.RequestedRoles, request.Reason));
        Assert.Equal((request.Id, StaffApproval.Pending), (StaffApproval.IdOf(change), (string?)change["status"]));
        Assert.Equal(1, (int)JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["approversAvailable"]!); // 承認できる人（B）がいることが分かる
        Assert.Equal(1, await AuditRowsAsync(w.Tenant, RegisteredAction, await UserIdOf(w.AStaff), staffId));
        Assert.Equal(1, await AuditRowsAsync(w.Tenant, "staff.change_requested", await UserIdOf(w.AStaff), request.Id));

        // 登録した本人は承認できない。別の管理者には、だれを・だれが登録したかが、取り違えない形で見える
        var newcomer = new TestUser(w.Tenant, NewUser, NewName, "", [], false);
        await AssertApprovalRefusedAsync(w.Tenant, w.A, request.Id, NeedsAnotherAdmin);
        var detail = await StaffApproval.DetailAsync(w.B, request.Id);
        Assert.True(StaffApproval.ShowsPerson(detail, newcomer), "登録された人の利用者IDと氏名が、申請の応答に組で出ていない");
        Assert.True(StaffApproval.ShowsPerson(detail, w.AStaff.User), "登録した人の利用者IDと氏名が、申請の応答に組で出ていない");
        Assert.Equal("", (await RowAsync(w.Tenant, NewUser)).Roles);

        await ApproveOkAsync(w.B, request.Id);

        Assert.Equal(("clerk,nurse", 1), await StaffApproval.RolesAsync(Root, staffId));
        var history = Assert.Single(await StaffApproval.RoleHistoryAsync(Root, staffId));
        Assert.Equal(
            (await UserIdOf(w.AStaff), (Guid?)await UserIdOf(w.BStaff), "other_admin", (Guid?)request.Id, "", "clerk,nurse"),
            (history.ChangedBy, history.ApprovedBy, history.ApprovalKind, history.ChangeRequestId, history.Before, history.After));
        Assert.Equal(row with { Roles = "clerk,nurse", RolesRevision = 1 }, await RowAsync(w.Tenant, NewUser)); // 承認では、資格情報も登録した人も変わらない
    }

    [Fact]
    [Trait("Req", "SA-21")]
    public async Task SA21_after_a_rejection_a_withdrawal_or_an_expiry_the_person_stays_without_a_role_and_the_role_can_be_requested_again()
    {
        var w = await TwoAdminsAsync();
        var people = new List<Newcomer>();
        for (var i = 1; i <= 3; i++) people.Add(await RegisterOkAsync(w.Tenant, w.A, $"yamada.{i:00}", $"試験 太郎{i}", Role.Nurse));
        using (var rejected = await StaffApproval.RejectAsync(w.B, people[0].ChangeId)) Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        using (var withdrawn = await StaffApproval.WithdrawAsync(w.A, people[1].ChangeId)) Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
        Clock.Advance(StaffApproval.Lifetime + TimeSpan.FromMinutes(1));
        var (a, b) = (await LoginAgainOkAsync(w.AStaff.User), await LoginAgainOkAsync(w.BStaff.User));
        await AssertApprovalRefusedAsync(w.Tenant, b, people[2].ChangeId, StaffApproval.Expired);

        foreach (var person in people)
        {
            Assert.Equal(("", 0), await RolesOfAsync(person.Staff));
            await ApproveOkAsync(b, await RequestRolesAsync(a, person.Staff, Role.Clerk)); // 今ある職種の変更の口で出し直せる
            Assert.Equal(("clerk", 1), await RolesOfAsync(person.Staff));
        }
    }

    [Theory]
    [InlineData("suspended")]
    [InlineData("password-reset")]
    [InlineData("demoted")]
    [Trait("Req", "SA-14")]
    [Trait("Req", "SA-21")]
    public async Task SA14_the_first_role_is_not_approved_when_the_admin_who_registered_has_changed_since(string what)
    {
        var w = await TwoAdminsAsync();
        var c = await CreateStaffAsync(w.Tenant, "test-admin-03", "架空 管理三", Role.Admin);
        var person = await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Nurse);
        switch (what)
        {
            case "suspended": // 止めて、解いても戻らない
                await SuspendOkAsync(w.B, w.AStaff);
                await ResumeOkAsync(w.B, w.AStaff);
                break;
            case "password-reset":
                using (var reset = await ResetAsync(w.B, w.AStaff)) Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
                break;
            default:
                await ApproveOkAsync(await LoginAgainOkAsync(c.User), await RequestRolesAsync(w.B, w.AStaff, Role.Clerk));
                break;
        }

        await AssertApprovalRefusedAsync(w.Tenant, w.B, person.ChangeId, StaffApproval.RequesterChanged);

        Assert.Equal(("", 0), await RolesOfAsync(person.Staff));
        await ApproveOkAsync(await LoginAgainOkAsync(c.User), await RequestRolesAsync(w.B, person.Staff, Role.Nurse)); // 別の管理者が出し直せる
        Assert.Equal(("nurse", 1), await RolesOfAsync(person.Staff));
        Assert.Equal(await UserIdOf(w.AStaff), (await RowAsync(w.Tenant, NewUser)).RegisteredBy); // 登録した人は変わらない
    }

    /// <summary>兼務 × ほかの管理者の有無 × 守る変更（管理者を付ける）。4.4 の表のうち、登録で起きる組（SA-12）。</summary>
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    [Trait("Req", "SA-12")]
    [Trait("Req", "SA-21")]
    public async Task SA12_the_first_role_is_applied_at_once_only_when_the_dual_role_allows_it(bool dual, bool another, bool admin, bool applied)
    {
        var (tenant, a, aStaff) = await OneAdminAsync();
        if (another) await CreateStaffAsync(tenant, "test-admin-02", "架空 管理二", Role.Admin);
        if (dual) await AllowSelfApprovalAsync(tenant);
        var role = admin ? Role.Admin : Role.Nurse;

        using var response = await StaffRegistration.SendAsync(a, StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), role));
        var (staffId, change) = await ReadCreatedAsync(response);

        Assert.Equal(applied ? StaffApproval.Approved : StaffApproval.Pending, (string?)change["status"]);
        Assert.Equal(applied ? (RoleNames.Of(role), 1) : ("", 0), await StaffApproval.RolesAsync(Root, staffId));
        var history = await StaffApproval.RoleHistoryAsync(Root, staffId);
        Assert.Equal(applied ? 1 : 0, history.Count);
        if (applied) Assert.Equal(("self", (Guid?)await UserIdOf(aStaff), ""), (history[0].ApprovalKind, history[0].ApprovedBy, history[0].Before));
        else Assert.Equal(another ? 1 : 0, (int)JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["approversAvailable"]!); // 0 なら、承認できる人がいないと分かる
        Assert.Equal(StaffRegistration.NotIssued, (await RowAsync(tenant, NewUser)).CredentialStatus); // 職種が付いても、資格情報はない
    }

    // ---- 二重に送る ----

    [Theory]
    [InlineData("pending")]
    [InlineData("approved")]
    [InlineData("rejected")]
    [Trait("Req", "SA-22")]
    public async Task SA22_sending_the_same_registration_again_returns_the_same_person_and_adds_nothing(string state)
    {
        var w = await TwoAdminsAsync();
        var body = StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse, Role.Clerk);
        Guid staffId, changeId;
        using (var first = await StaffRegistration.SendAsync(w.A, body))
        {
            var (id, change) = await ReadCreatedAsync(first);
            (staffId, changeId) = (id, StaffApproval.IdOf(change));
        }

        if (state == "approved") await ApproveOkAsync(w.B, changeId);
        if (state == "rejected") (await StaffApproval.RejectAsync(w.B, changeId)).Dispose();
        var (counts, row) = (await CountsAsync(w.Tenant), await RowAsync(w.Tenant, NewUser));

        // 同じ中身。前後の空白・利用者IDの大文字・職種の並びは、整えた後で比べるので違いに数えない
        var retyped = body.With("userId", " Yamada.TARO ").With("displayName", $" {NewName}　").With("roles", new JsonArray("clerk", "nurse"));
        foreach (var again in new[] { body, body, retyped })
        {
            using var response = await StaffRegistration.SendAsync(w.A, again);
            var (id, change) = await ReadCreatedAsync(response, HttpStatusCode.OK);
            Assert.Equal((staffId, changeId, state), (id, StaffApproval.IdOf(change), (string)change["status"]!)); // 今の状態が返る
        }

        Assert.Equal((counts, row), (await CountsAsync(w.Tenant), await RowAsync(w.Tenant, NewUser)));
    }

    [Theory]
    [InlineData("userId")]
    [InlineData("displayName")]
    [InlineData("roles")]
    [InlineData("reason")]
    [InlineData("another-admin")]
    [Trait("Req", "SA-22")]
    public async Task SA22_the_same_request_id_with_other_contents_or_from_another_admin_is_refused(string different)
    {
        var w = await TwoAdminsAsync();
        var body = StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse);
        using (var first = await StaffRegistration.SendAsync(w.A, body)) await ReadCreatedAsync(first);
        var (counts, row) = (await CountsAsync(w.Tenant), await RowAsync(w.Tenant, NewUser));

        var changed = different switch
        {
            "userId" => body.With("userId", "yamada.hanako"),
            "displayName" => body.With("displayName", "試験 花子"),
            "roles" => body.With("roles", new JsonArray("admin")),
            "reason" => body.With("reason", "別の理由（試験）"),
            _ => body,
        };
        using var response = await StaffRegistration.SendAsync(different == "another-admin" ? w.B : w.A, changed);

        await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, RequestIdReused); // 利用者IDが同じでも、login-id-taken でなくこちらが先
        Assert.Equal((counts, row), (await CountsAsync(w.Tenant), await RowAsync(w.Tenant, NewUser)));
        Assert.Null(await StaffRegistration.FindAsync(Root, w.Tenant.Id, "yamada.hanako"));
    }

    [Fact]
    [Trait("Req", "SA-22")]
    public async Task SA22_a_login_id_in_use_is_refused_even_for_a_disabled_person_and_in_other_letter_case()
    {
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        var retired = await NurseAsync(w.Tenant, 2);
        await DisableOkAsync(w.A, retired);
        var before = (await RowAsync(w.Tenant, nurse.User.UserId), await RowAsync(w.Tenant, retired.User.UserId));
        var counts = await CountsAsync(w.Tenant);

        foreach (var taken in new[] { nurse.User.UserId, nurse.User.UserId.ToUpperInvariant(), retired.User.UserId, w.AStaff.User.UserId })
        {
            using var response = await StaffRegistration.SendAsync(w.A, StaffRegistration.Body(taken, NewName, Guid.NewGuid(), Role.Clerk));
            await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, LoginIdTaken);
        }

        Assert.Equal(counts, await CountsAsync(w.Tenant));
        Assert.Equal(before, (await RowAsync(w.Tenant, nurse.User.UserId), await RowAsync(w.Tenant, retired.User.UserId))); // 前からいる人は変わらない
        Assert.Equal(StaffUsage.Disabled, (await RowAsync(w.Tenant, retired.User.UserId)).UsageStatus);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "SA-22")]
    public async Task SA22_two_registrations_waiting_at_the_same_time_create_one_person(bool sameRequest)
    {
        var w = await TwoAdminsAsync();
        var body = StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse);
        var other = sameRequest ? body : body.With("requestId", Guid.NewGuid().ToString());
        await using var gate = await StaffOperationGate.HoldAsync(Root, w.Tenant.Id);
        var first = StaffRegistration.SendAsync(w.A, body);
        Assert.True(await gate.WaitForWaitersAsync(1, first), "登録が、医療機関ごとのロックを取らずに進んだ");
        var second = StaffRegistration.SendAsync(w.A, other);
        Assert.True(await gate.WaitForWaitersAsync(2, second), "2つ目の登録が、医療機関ごとのロックを取らずに進んだ");
        await gate.ReleaseAsync();

        var responses = await Task.WhenAll(first, second);
        var created = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        var late = Assert.Single(responses, r => r != created);
        var (staffId, _) = await ReadCreatedAsync(created);
        if (sameRequest) Assert.Equal(staffId, (await ReadCreatedAsync(late, HttpStatusCode.OK)).StaffId);
        else await StaffUsage.AssertProblemAsync(late, HttpStatusCode.Conflict, LoginIdTaken);
        Assert.Equal(staffId, (await RowAsync(w.Tenant, NewUser)).StaffId); // 1人だけ
        Assert.Single(await RequestsAsync(w.Tenant));
        Assert.Equal(1, await AuditCountAsync(w.Tenant, RegisteredAction));
        foreach (var response in responses) response.Dispose();
    }

    // ---- 形の誤り ----

    /// <summary>項目・送る値（<see cref="StaffRegistration.RawMark"/> を置き換える JSON の書き方）・何の誤りか。</summary>
    public static TheoryData<string, string, string> BadNames() => new()
    {
        { "displayName", "", "空" },
        { "displayName", "\\u3000 ", "空白だけ" },
        { "displayName", new string('長', 41), "41文字" },
        { "displayName", "試験\\u200b太郎", "幅のない空白" },
        { "displayName", "試験\\u200c太郎", "ZWNJ" },
        { "displayName", "試験\\u200d太郎", "ZWJ" },
        { "displayName", "試験\\u202e太郎", "文字の向きを変える" },
        { "displayName", "試験\\u2066太郎", "文字の向きを変える（囲む形）" },
        { "displayName", "試験\\u200f太郎", "右から左の印" },
        { "displayName", "\\ufeff試験太郎", "先頭の BOM" },
        { "displayName", "試験太郎\\u00ad", "末尾のソフトハイフン" },
        { "displayName", "試験\\n太郎", "改行" },
        { "displayName", "試験\\t太郎", "タブ" },
        { "displayName", "試験\\u0085太郎", "C1 の制御文字" },
        { "displayName", "試験\\u2028太郎", "行の区切り" },
        { "displayName", "試験\\u2029太郎", "段落の区切り" },
        { "displayName", "試験\\udb40\\udc41太郎", "補助面の見えない文字（タグ）" },
        { "displayName", "試験\\u0000太郎", "NUL" },
        { "displayName", "試験\\ud800太郎", "対にならないサロゲート" },
        { "reason", "", "空" },
        { "reason", " \\u3000", "空白だけ" },
        { "reason", new string('長', 501), "501文字" },
        { "reason", "採用\\u0000", "NUL" },
        { "reason", "採用\\ud800", "対にならないサロゲート" },
        { "userId", "", "空" },
        { "userId", "ya", "短すぎる" },
        { "userId", "山田", "使えない文字" },
        { "userId", "yamada\\u0000", "NUL" },
        { "userId", "yamada\\ud800", "対にならないサロゲート" },
        { "requestId", "", "空" },
        { "requestId", "1", "UUID でない" },
        { "requestId", "00000000-0000-0000-0000-000000000000", "空の UUID" },
    };

    [Theory]
    [MemberData(nameof(BadNames))]
    [Trait("Req", "SA-22")]
    [Trait("Req", "NFR-010-1")]
    public async Task SA22_a_value_that_cannot_be_seen_or_stored_is_refused_and_nothing_is_created(string field, string escaped, string because)
    {
        var w = await TwoAdminsAsync();
        var counts = await CountsAsync(w.Tenant);
        var body = StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse).With(field, StaffRegistration.RawMark);

        using var response = await w.A.PostAsync(StaffRegistration.Path, StaffRegistration.Raw(body, escaped));

        await StaffRegistration.AssertInvalidAsync(response, field, because);
        Assert.Equal(counts, await CountsAsync(w.Tenant));
        Assert.DoesNotContain(Logs.Lines, l => l.Contains("太郎", StringComparison.Ordinal)); // 断った値をログに出さない
    }

    [Fact]
    [Trait("Req", "SA-22")]
    public async Task SA22_missing_unknown_or_wrongly_typed_items_are_refused_and_nothing_is_created()
    {
        var w = await TwoAdminsAsync();
        var counts = await CountsAsync(w.Tenant);
        var good = StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse);
        foreach (var field in good.Select(p => p.Key).ToList())
        {
            var missing = good.DeepClone().AsObject();
            missing.Remove(field);
            foreach (var body in new[] { missing, good.With(field, null), good.With(field, 1), good.With(field, new JsonObject()) })
            {
                using var response = await StaffRegistration.SendAsync(w.A, body);
                await StaffRegistration.AssertInvalidAsync(response, field, $"{field} が正しくない");
            }
        }

        foreach (var roles in new JsonNode[] { new JsonArray(), new JsonArray("owner"), new JsonArray("nurse", 1), new JsonArray("nurse", null), "nurse" })
        {
            using var response = await StaffRegistration.SendAsync(w.A, good.With("roles", roles));
            await StaffRegistration.AssertInvalidAsync(response, "roles", $"職種が {roles.ToJsonString()}");
        }

        foreach (var (field, value) in new (string, JsonNode)[] { ("staffId", Missing.ToString()), ("registeredBy", Missing.ToString()), ("tenantId", w.Tenant.Id.ToString()), ("credentialStatus", "active"), ("password", "x") })
        {
            using var response = await StaffRegistration.SendAsync(w.A, good.With(field, value)); // 呼ぶ側が、登録した人や資格情報の状態を指せない
            await StaffRegistration.AssertInvalidAsync(response, field, $"知らない項目 {field}");
        }

        foreach (var raw in new[] { "[]", "null", "\"x\"" })
        {
            using var response = await w.A.PostAsync(StaffRegistration.Path, new StringContent(raw, System.Text.Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.Equal(counts, await CountsAsync(w.Tenant));
        using var accepted = await StaffRegistration.SendAsync(w.A, good); // 対照：崩していない本文は通る
        await ReadCreatedAsync(accepted);
    }

    [Theory]
    [InlineData("前後の空白は除く", "\\u3000 試験 太郎 \\u3000", "試験 太郎")]
    [InlineData("姓と名の間の全角の空白", "試験\\u3000太郎", "試験　太郎")]
    [InlineData("異体字の指定", "葛\\udb40\\udd00飾 試験", "葛\U000E0100飾 試験")]
    [InlineData("外国の人の氏名", "O'Test-Kakuu José", "O'Test-Kakuu José")]
    [Trait("Req", "SA-22")]
    public async Task SA22_names_that_people_really_have_are_accepted(string because, string escaped, string stored)
    {
        var w = await TwoAdminsAsync();
        var body = StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse).With("displayName", StaffRegistration.RawMark);
        using var response = await w.A.PostAsync(StaffRegistration.Path, StaffRegistration.Raw(body, escaped));
        await ReadCreatedAsync(response);
        Assert.True(stored == (await RowAsync(w.Tenant, NewUser)).DisplayName, because);
    }

    [Fact]
    [Trait("Req", "SA-22")]
    public async Task SA22_a_name_of_exactly_forty_characters_and_a_reason_of_five_hundred_are_accepted()
    {
        var w = await TwoAdminsAsync();
        var name = new string('長', 40);
        using var response = await StaffRegistration.SendAsync(
            w.A, StaffRegistration.Body(NewUser, name, Guid.NewGuid(), Role.Nurse).With("reason", new string('理', 500)));
        await ReadCreatedAsync(response);
        Assert.Equal(name, (await RowAsync(w.Tenant, NewUser)).DisplayName);

        var rare = string.Concat(Enumerable.Repeat("\U00020BB7", 40)); // 補助面の漢字（つちよし）も1文字と数える（21.3節）
        using (var forty = await StaffRegistration.SendAsync(w.A, StaffRegistration.Body("yoshida.one", rare, Guid.NewGuid(), Role.Nurse))) await ReadCreatedAsync(forty);
        using var fortyOne = await StaffRegistration.SendAsync(w.A, StaffRegistration.Body("yoshida.two", rare + "\U00020BB7", Guid.NewGuid(), Role.Nurse));
        await StaffRegistration.AssertInvalidAsync(fortyOne, "displayName", "補助面の漢字41文字");
    }

    // ---- 共有の利用者ID（NFR-010 の1） ----

    [Theory]
    [InlineData("admin")]
    [InlineData("administrator")]
    [InlineData("root")]
    [InlineData("guest")]
    [InlineData("user")]
    [InlineData("system")]
    [InlineData("operator")]
    [InlineData("support")]
    [InlineData("staff")]
    [InlineData("doctor")]
    [InlineData("nurse")]
    [InlineData("reception")]
    [Trait("Req", "SA-22")]
    [Trait("Req", "NFR-010-1")]
    public async Task SA22_a_login_id_that_suggests_sharing_is_refused_in_any_letter_case_and_with_a_number(string word)
    {
        var w = await TwoAdminsAsync();
        var counts = await CountsAsync(w.Tenant);
        foreach (var userId in new[] { word, word.ToUpperInvariant(), char.ToUpperInvariant(word[0]) + word[1..], word + "1", word + "01", word + "2026", $" {word} " })
        {
            using var response = await StaffRegistration.SendAsync(w.A, StaffRegistration.Body(userId, NewName, Guid.NewGuid(), Role.Nurse));
            await StaffRegistration.AssertInvalidAsync(response, "userId", $"「{userId}」");
        }

        Assert.Equal(counts, await CountsAsync(w.Tenant));
    }

    [Fact]
    [Trait("Req", "SA-22")]
    [Trait("Req", "NFR-010-1")]
    public async Task SA22_a_personal_login_id_that_only_contains_such_a_word_is_accepted()
    {
        var w = await TwoAdminsAsync();
        foreach (var userId in new[] { "yamada-admin", "admins", "admin-yamada", "staff.01", "nurse1a", "users", "1admin" })
        {
            using var response = await StaffRegistration.SendAsync(w.A, StaffRegistration.Body(userId, NewName, Guid.NewGuid(), Role.Nurse));
            await ReadCreatedAsync(response);
        }
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("Administrator")]
    [InlineData("root01")]
    [Trait("Req", "SA-22")]
    [Trait("Req", "NFR-010-1")]
    public async Task SA22_the_operator_command_for_the_first_admin_refuses_a_shared_login_id_too(string shared)
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");

        var (exit, output) = await TenantExportTestBase.RunAsync(Root.Database, Password + "\n", "--create-initial-admin", tenant.Code, shared, NewName);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain("otpauth", output, StringComparison.Ordinal);
        Assert.Equal(0L, await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", tenant.Id)));
        var (personal, _) = await TenantExportTestBase.RunAsync(Root.Database, Password + "\n", "--create-initial-admin", tenant.Code, "yamada-admin", NewName);
        Assert.Equal(0, personal); // 対照：個人の利用者IDなら作れる
    }

    // ---- 権限・未認証・医療機関の分離 ----

    [Fact]
    [Trait("Req", "SA-9")]
    [Trait("Req", "NFR-007-1")]
    public async Task SA9_only_an_unlocked_admin_can_register_and_each_refusal_of_a_member_is_recorded()
    {
        var w = await TwoAdminsAsync();
        var members = new List<(Browser Browser, TestStaff Staff)>();
        foreach (var role in new[] { Role.Physician, Role.Nurse, Role.Dietitian, Role.Clerk }) members.Add(await LoggedInAsync(w.Tenant, $"test-{RoleNames.Of(role)}-51", role));
        var counts = await CountsAsync(w.Tenant);
        var body = StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse);

        foreach (var (browser, staff) in members)
        {
            foreach (var sent in new[] { body, new JsonObject() }) // 形の誤りより、権限が先
            {
                using var response = await StaffRegistration.SendAsync(browser, sent);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            }

            Assert.Equal(2, await DeniedCountAsync(w.Tenant, ManageOperation, staff));
        }

        var stranger = NewBrowser();
        await stranger.VisitAsync();
        using (var anonymous = await StaffRegistration.SendAsync(stranger, body)) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using (var forged = await w.A.SendAsync(HttpMethod.Post, StaffRegistration.Path, body, withAntiforgery: false)) Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        (await w.B.PostAsync(AuthApi.Lock)).Dispose();
        using (var locked = await StaffRegistration.SendAsync(w.B, body)) StaffUsage.AssertRefused(locked, "ロック中の登録");

        Assert.Equal(counts, await CountsAsync(w.Tenant));
        Assert.Null(await StaffRegistration.FindAsync(Root, w.Tenant.Id, NewUser));
    }

    [Fact]
    [Trait("Req", "SA-9")]
    [Trait("Req", "NFR-007-1")]
    public async Task SA9_a_login_id_and_a_request_id_used_in_another_clinic_neither_collide_nor_leak_nor_change_that_clinic()
    {
        var w = await TwoAdminsAsync();
        var other = await TwoAdminsAsync("kakuu-85", "架空八五医院");
        var requestId = Guid.NewGuid();
        using (var theirs = await StaffRegistration.SendAsync(other.A, StaffRegistration.Body(NewUser, "架空 花子", requestId, Role.Physician))) await ReadCreatedAsync(theirs);
        var (counts, row) = (await CountsAsync(other.Tenant), await RowAsync(other.Tenant, NewUser));

        using var ours = await StaffRegistration.SendAsync(w.A, StaffRegistration.Body(NewUser, NewName, requestId, Role.Nurse));
        var text = await ours.Content.ReadAsStringAsync(Ct);
        var (staffId, _) = await ReadCreatedAsync(ours); // 409 なら、別の医療機関に同じ利用者IDがあると分かってしまう

        Assert.NotEqual(row.StaffId, staffId);
        Assert.DoesNotContain("架空 花子", text, StringComparison.Ordinal);
        Assert.Equal((NewName, (Guid?)await UserIdOf(w.AStaff)), ((await RowAsync(w.Tenant, NewUser)).DisplayName, (await RowAsync(w.Tenant, NewUser)).RegisteredBy));
        Assert.Equal((counts, row), (await CountsAsync(other.Tenant), await RowAsync(other.Tenant, NewUser)));

        // 相手の医療機関で登録された人には、存在しない人と同じ 404 で、何もできない
        var theirChange = Assert.Single(await RequestsAsync(other.Tenant)).Id;
        foreach (var send in new Func<Guid, Guid, Task<HttpResponseMessage>>[]
                 {
                     (_, s) => StaffApproval.PutRolesAsync(w.A, s, 0, StaffApproval.Reason, Role.Clerk), (_, s) => StaffUsage.SendAsync(w.A, s, StaffUsage.Suspended, 0),
                     (c, _) => StaffApproval.ApproveAsync(w.A, c), (c, _) => w.A.GetAsync(StaffApproval.DetailPath(c)),
                 })
        {
            using var foreign = await send(theirChange, row.StaffId);
            using var missing = await send(Missing, Missing);
            Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (foreign.StatusCode, missing.StatusCode));
            Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await missing.Content.ReadAsStringAsync(Ct)));
        }

        Assert.Equal((counts, row), (await CountsAsync(other.Tenant), await RowAsync(other.Tenant, NewUser)));
    }

    // ---- 途中で止まる・追い越される ----

    [Fact]
    [Trait("Req", "SA-31")]
    [Trait("Req", "NFR-007-1")]
    public async Task SA31_an_admin_suspended_while_the_registration_waits_registers_nobody()
    {
        var w = await TwoAdminsAsync();
        var counts = await CountsAsync(w.Tenant);
        await using var gate = await StaffOperationGate.HoldAsync(Root, w.Tenant.Id);
        var suspending = StaffUsage.SendAsync(w.B, w.AStaff.StaffId, StaffUsage.Suspended, 0);
        Assert.True(await gate.WaitForWaitersAsync(1, suspending), "停止がロックを取らずに進んだ");
        var registering = StaffRegistration.SendAsync(w.A, StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse));
        Assert.True(await gate.WaitForWaitersAsync(2, registering), "登録がロックを取らずに進んだ");
        await gate.ReleaseAsync();

        using (var suspended = await suspending) Assert.Equal(HttpStatusCode.OK, suspended.StatusCode);
        using (var refused = await registering) await StaffUsage.AssertProblemAsync(refused, HttpStatusCode.Forbidden, "not-allowed");

        Assert.Equal(1, await DeniedCountAsync(w.Tenant, ManageOperation, w.AStaff));
        Assert.Equal(counts, await CountsAsync(w.Tenant));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "NFR-007-1")]
    public async Task A_registration_that_cannot_be_audited_leaves_nothing_and_the_same_request_works_afterwards(bool dual)
    {
        // 兼務なら、登録・申請・決定・職種の適用が1つのトランザクションに並ぶ。どこかだけが残らないこと
        var (tenant, admin, _) = await OneAdminAsync();
        if (dual) await AllowSelfApprovalAsync(tenant);
        var counts = await CountsAsync(tenant);
        var body = StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse);
        await using (await HoldAuditLockAsync(tenant))
        {
            using var failed = await StaffRegistration.SendAsync(admin, body);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        }

        Assert.Equal(counts, await CountsAsync(tenant));

        using (var retried = await StaffRegistration.SendAsync(admin, body)) await ReadCreatedAsync(retried);
        using (var again = await StaffRegistration.SendAsync(admin, body)) await ReadCreatedAsync(again, HttpStatusCode.OK);
        Assert.Equal(dual ? "nurse" : "", (await RowAsync(tenant, NewUser)).Roles);
        Assert.Equal(1, await AuditCountAsync(tenant, RegisteredAction));
        Assert.Single(await RequestsAsync(tenant));
    }

    // ---- 登録した後の、利用状態の操作 ----

    [Fact]
    [Trait("Req", "SA-21")]
    public async Task SA21_a_person_registered_by_mistake_can_be_suspended_and_disabled_and_then_gets_no_role_and_no_credentials()
    {
        var w = await TwoAdminsAsync();
        var person = await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Nurse);

        await DisableOkAsync(w.A, person.Staff);

        await AssertApprovalRefusedAsync(w.Tenant, w.B, person.ChangeId, "staff-disabled");
        using (var reset = await ResetAsync(w.A, person.Staff)) await StaffUsage.AssertProblemAsync(reset, HttpStatusCode.Conflict, UserDisabled);
        using (var enrol = await EnrolAsync(w.B, person.Staff)) await StaffUsage.AssertProblemAsync(enrol, HttpStatusCode.Conflict, UserDisabled);
        var row = await RowAsync(w.Tenant, NewUser);
        Assert.Equal(("", StaffRegistration.NotIssued, false, false, StaffUsage.Disabled), (row.Roles, row.CredentialStatus, row.HasPassword, row.HasFactor, row.UsageStatus));
        using (var taken = await StaffRegistration.SendAsync(w.A, StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse)))
            await StaffUsage.AssertProblemAsync(taken, HttpStatusCode.Conflict, LoginIdTaken); // 登録し直すには別の利用者IDにする（22節の1）
        await RegisterOkAsync(w.Tenant, w.A, "yamada.taro2", NewName, Role.Nurse);
    }
}
