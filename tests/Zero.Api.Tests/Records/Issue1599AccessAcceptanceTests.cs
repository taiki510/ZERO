using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 確定していない記録の一覧（#1599）の、誰が何を読めるか・氏名などの伏せ方・医療機関の分離・監査・セッション（unfinalized-records.md 11節の UL-4〜UL-7・UL-10〜UL-12・UL-15）。
/// 推測した点は <see cref="Issue1599TestBase"/>。
/// </summary>
[Trait("Issue", "1599")]
[Trait("Status", "Pending")]
public sealed class Issue1599AccessAcceptanceTests : Issue1599TestBase
{
    private static readonly string[] Paths = [Mine, MineCount, All];

    // ---------- UL-4：自分の分に、同僚の下書きが出ない ----------

    [Fact]
    [Trait("Req", "REQ-325-2")]
    [Trait("Req", "REQ-302-4")]
    public async Task UL4_my_list_and_count_never_include_a_colleagues_draft_and_no_parameter_widens_them()
    {
        var w = await WorldAsync();
        var (mine, _) = await SoapDraftAsync(w, w.A, w.P1);
        var (theirs, theirEncounter) = await SoapDraftAsync(w, w.B, w.P2); // 同じ氏名の別の医師
        var (guidance, guidanceEncounter) = (await NutritionDraftAsync(w.D.Browser, await EncounterAsync(w, w.P1b), w.P1b.Id), w.P1b.Id);
        await AssertMineAsync(w.A.Browser, (mine, Soap, 1));
        await AssertMineAsync(w.B.Browser, (theirs, Soap, 1));
        await AssertMineAsync(w.Chief.Browser); // 管理者を兼ねる医師でも、自分の分は自分が書いたものだけ

        var (_, plain) = await ReadListAsync(w.A.Browser, Mine);
        var b = w.B.Staff.StaffId;
        foreach (var query in new[] { "", $"?staffId={b}", $"?author={b}", $"?authorId={b}", "?scope=all", "?all=true", $"?patientId={w.P2.Id}", $"?encounterId={theirEncounter}" })
        {
            var (_, raw) = await ReadListAsync(w.A.Browser, Mine + query);
            Assert.Equal(plain, raw);
            foreach (var value in new[] { theirs, w.P2.Id, w.P2.Name, w.P2.Kana, theirEncounter, b.ToString(), guidance.RecordId, guidanceEncounter, w.P1b.Name })
                Assert.DoesNotContain(value, raw, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, (int)(await ReadListAsync(w.A.Browser, MineCount + query)).Json["count"]!);
        }
    }

    // ---------- UL-5：職種の総当たり（7.1） ----------

    [Theory]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-325-2")]
    [InlineData(true, false, Role.Physician)]
    [InlineData(true, false, Role.Dietitian)]
    [InlineData(false, false, Role.Nurse)]
    [InlineData(false, false, Role.Clerk)]
    [InlineData(false, true, Role.Admin)]
    [InlineData(true, true, Role.Physician, Role.Admin)]
    [InlineData(true, true, Role.Dietitian, Role.Admin)]
    [InlineData(false, true, Role.Nurse, Role.Admin)]
    [InlineData(false, true, Role.Clerk, Role.Admin)]
    [InlineData(true, false, Role.Physician, Role.Nurse, Role.Dietitian, Role.Clerk)]
    public async Task UL5_each_role_reads_only_the_lists_of_the_table_and_every_refusal_is_recorded_once_without_any_content(bool mine, bool all, params Role[] roles)
    {
        var w = await WorldAsync();
        var (record, encounter) = await SoapDraftAsync(w, w.A, w.P1);
        var person = await PersonAsync(w.Tenant, "test-user-50", "架空 職員五十", roles);

        foreach (var (path, allowed) in new[] { (Mine, mine), (MineCount, mine), (All, all) })
        {
            var denials = (await ReadDeniedRecordsAsync(w.Tenant)).Count;
            using var response = await person.Browser.GetAsync(path);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            var added = (await ReadDeniedRecordsAsync(w.Tenant)).Skip(denials).ToList();
            if (allowed)
            {
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} が {(int)response.StatusCode}");
                Assert.Empty(added);
                continue;
            }

            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{path} が 403 のはずが {(int)response.StatusCode}");
            var denied = Assert.Single(added);
            Assert.Equal(person.Staff.User.UserId, denied.Actor);
            if (path == All) Assert.Equal("record.unfinalized.read_all", denied.Operation); // 3.3
            foreach (var value in new[] { record, encounter, w.P1.Id, w.P1.Name, w.P1.Kana, w.P1.BirthDate, w.A.Staff.StaffId.ToString() })
                Assert.DoesNotContain(value, raw + denied.Body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public void UL5_the_operation_for_the_list_of_all_staff_is_a_reading_operation_of_its_own_without_a_view_pair()
    {
        var operation = Operation.Find("record.unfinalized.read_all");
        Assert.NotNull(operation);
        Assert.Equal("record.unfinalized", operation.InformationCategory);
        Assert.Equal(OperationAction.Read, operation.Action);
        Assert.Null(Operation.Find("record.unfinalized.read_all.view"));
        Assert.DoesNotContain("record.unfinalized.read_all", ReadPhysicianOnlyOperationIds());
    }

    // ---------- UL-15：未認証・ロック中 ----------

    [Fact]
    [Trait("Req", "NFR-001")]
    [Trait("Req", "NFR-012")]
    public async Task UL15_without_a_login_or_while_locked_no_list_and_no_count_is_returned_and_nothing_is_recorded_as_viewed()
    {
        var w = await WorldAsync();
        var (record, _) = await SoapDraftAsync(w, w.Chief, w.P1);
        foreach (var path in Paths) Assert.Equal(HttpStatusCode.OK, (await w.Chief.Browser.GetAsync(path)).StatusCode); // 照らし：ロックの前は3つとも読める
        var viewed = await CountAuditAsync(w.Tenant, MineViewed, null) + await CountAuditAsync(w.Tenant, AllViewed, null);

        var anonymous = NewBrowser();
        await anonymous.VisitAsync();
        using (var locked = await w.Chief.Browser.PostAsync(AuthApi.Lock)) Assert.True(locked.IsSuccessStatusCode);
        foreach (var path in Paths)
        {
            using var unauthenticated = await anonymous.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
            using var whileLocked = await w.Chief.Browser.GetAsync(path);
            Assert.True(whileLocked.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Locked, $"ロック中の {path} が {(int)whileLocked.StatusCode}");
            foreach (var response in new[] { unauthenticated, whileLocked })
            {
                var raw = await response.Content.ReadAsStringAsync(Ct);
                foreach (var value in new[] { record, w.P1.Id, w.P1.Name, "\"items\"", "\"count\"" }) Assert.DoesNotContain(value, raw, StringComparison.Ordinal);
            }
        }

        Assert.Equal(viewed, await CountAuditAsync(w.Tenant, MineViewed, null) + await CountAuditAsync(w.Tenant, AllViewed, null));
    }

    // ---------- UL-6・UL-7：管理者だけの職員には、氏名などを返さない（3.4・6.3） ----------

    private static void AssertWithheld(JsonNode json, string raw, World w, params string[] encounters)
    {
        Assert.True((bool)json["patientIdentityWithheld"]!);
        foreach (var row in json["items"]!.AsArray())
        {
            Assert.True(row!.AsObject().ContainsKey("patient")); // 伏せた行は、項目がないのでなく null
            Assert.Null(row["patient"]);
            Assert.False(string.IsNullOrEmpty((string?)row["patientNumber"]));
        }

        foreach (var patient in new[] { w.P1, w.P1b, w.P2 })
        {
            foreach (var value in new[] { patient.Id, patient.Name, patient.Name.Split('　')[1], patient.Kana, patient.Kana.Split('　')[1], patient.BirthDate })
                Assert.DoesNotContain(value, raw, StringComparison.OrdinalIgnoreCase);
        }

        // 年齢・性別・2つの印は値が短く、本文の部分一致では確かめられないので、項目の名前が本文のどこにもないことで見る
        foreach (var key in new[] { "patientId", "name", "nameKana", "birthDate", "age", "sex", "hasSameKana", "hasActiveIdentityLink", "encounterId" })
            Assert.DoesNotContain($"\"{key}\"", raw, StringComparison.Ordinal);
        foreach (var encounter in encounters) Assert.DoesNotContain(encounter, raw, StringComparison.OrdinalIgnoreCase); // 受付の ID も返さない
    }

    private static void AssertShown(JsonNode json, params (string RecordId, Patient Patient)[] expected)
    {
        Assert.False((bool)json["patientIdentityWithheld"]!);
        foreach (var (record, patient) in expected)
        {
            var row = RowOfRecord(json, record);
            Assert.Equal(patient.Number, (string?)row["patientNumber"]);
            Assert.Equal(patient.Id, (string?)row["patient"]!["patientId"]);
            Assert.Equal(patient.Name, (string?)row["patient"]!["name"]);
            Assert.Equal(patient.BirthDate, (string?)row["patient"]!["birthDate"]);
        }
    }

    [Fact]
    [Trait("Req", "REQ-325-2")]
    [Trait("Req", "REQ-701")]
    public async Task UL6_an_administrator_without_a_clinical_role_sees_every_row_by_patient_number_and_nothing_else_about_the_patient()
    {
        var w = await WorldAsync();
        var (r1, e1) = await SoapDraftAsync(w, w.A, w.P1);
        var (r2, e2) = await SoapDraftAsync(w, w.B, w.P1b);
        var e3 = await EncounterAsync(w, w.P2);
        var (r3, _) = await NutritionDraftAsync(w.D.Browser, e3, w.P2.Id);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(w.S.Clerk, w.P1.Id, w.P2.Id, "架空の理由：同じ人の疑い")).StatusCode);

        var (json, raw) = await ReadListAsync(w.Admin.Browser, All);
        Assert.Equal(Kinds((r1, Soap, 1), (r2, Soap, 1), (r3, Nutrition, 1)), Kinds(json));
        AssertWithheld(json, raw, w, e1, e2, e3);
        foreach (var (record, patient) in new[] { (r1, w.P1), (r2, w.P1b), (r3, w.P2) })
            Assert.Equal(patient.Number, (string?)RowOfRecord(json, record)["patientNumber"]); // 番号は、その記録の患者のもの

        // 空の一覧でも、伏せている応答だと分かる
        var empty = await WorldAsync("kakuu-02", "架空第二クリニック");
        var (none, _) = await ReadListAsync(empty.Admin.Browser, All);
        Assert.Empty(none["items"]!.AsArray());
        Assert.True((bool)none["patientIdentityWithheld"]!);
    }

    [Theory]
    [Trait("Req", "REQ-325-2")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    public async Task UL7_an_administrator_who_also_has_a_role_that_may_search_patients_sees_the_names_and_losing_either_role_takes_effect_at_the_next_request(Role clinical)
    {
        var w = await WorldAsync();
        var (r1, e1) = await SoapDraftAsync(w, w.A, w.P1);
        var (r2, e2) = await SoapDraftAsync(w, w.B, w.P1b);
        var both = await PersonAsync(w.Tenant, "test-user-51", "架空 兼務一", clinical, Role.Admin);
        AssertShown((await ReadListAsync(both.Browser, All)).Json, (r1, w.P1), (r2, w.P1b));

        // 診療の職種だけを外す：同じセッションの次の要求から、氏名などが伏せられる
        await PutRolesAsync(w.Admin.Browser, both.Staff.StaffId, "架空の理由：配置の変更", Role.Admin);
        var (json, raw) = await ReadListAsync(both.Browser, All);
        Assert.Equal(Kinds((r1, Soap, 1), (r2, Soap, 1)), Kinds(json));
        AssertWithheld(json, raw, w, e1, e2);

        // 診療の職種を戻し、管理者の職種だけを外す：次の要求から 403（管理者の職種の変更は、別の管理者の承認が要る）
        await PutRolesAsync(w.Admin.Browser, both.Staff.StaffId, "架空の理由：配置の変更", clinical, Role.Admin);
        AssertShown((await ReadListAsync(both.Browser, All)).Json, (r1, w.P1), (r2, w.P1b));
        await PutRolesApprovedAsync(w.Admin.Browser, w.Chief.Browser, both.Staff.StaffId, "架空の理由：配置の変更", clinical);
        using var refused = await both.Browser.GetAsync(All);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.DoesNotContain(r1, await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    // ---------- UL-10：別の医療機関（REQ-703、7.3） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task UL10_drafts_of_another_clinic_appear_in_neither_list_nor_the_count_while_both_clinics_have_drafts()
    {
        var w1 = await WorldAsync();
        var w2 = await WorldAsync("kakuu-02", "架空第二クリニック"); // 職員の利用者ID・氏名と患者の氏名は、2つの医療機関で同じ
        var (one, _) = await SoapDraftAsync(w1, w1.A, w1.P1);
        var (two, _) = await SoapDraftAsync(w2, w2.A, w2.P1);
        var (three, _) = await CorrectionDraftAsync(w2, w2.A, w2.P2);

        foreach (var (w, other, expected, foreign) in new[]
                 {
                     (w1, w2, new[] { (one, Soap, 1) }, new[] { two, three }),
                     (w2, w1, new[] { (two, Soap, 1), (three, Soap, 2) }, new[] { one }),
                 })
        {
            await AssertMineAsync(w.A.Browser, expected);
            await AssertAllAsync(w.Admin.Browser, expected);
            await AssertAllAsync(w.Chief.Browser, expected);
            string[] foreignIds = [.. foreign, other.P1.Id, other.P2.Id, other.A.Staff.StaffId.ToString()];
            foreach (var (browser, path) in new[] { (w.A.Browser, Mine), (w.Admin.Browser, All), (w.Chief.Browser, All) })
            {
                foreach (var query in new[] { "", $"?tenantId={other.Tenant.Id}", $"?tenant={other.Tenant.Code}" })
                {
                    var (_, raw) = await ReadListAsync(browser, path + query);
                    foreach (var id in foreignIds) Assert.DoesNotContain(id, raw, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }

    // ---------- UL-11：監査（8節、REQ-704・REQ-702） ----------

    private Task<long> AuditRowsAsync(TestTenant tenant) => CountAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>その符号の、患者IDのない・成功した・この職員の利用者の記録の数。</summary>
    private Task<long> ViewedByAsync(Person1599 person, string action) => CountAdminAsync(
        "SELECT count(*) FROM audit.audit_entry a JOIN access.staff s ON s.tenant_id = a.tenant_id AND s.user_id = a.actor_user_id " +
        "WHERE s.id = @s AND a.chain_kind = 'audit' AND a.action = @a AND a.outcome = 'succeeded' AND a.patient_id IS NULL",
        ("s", person.Staff.StaffId), ("a", action));

    [Fact]
    [Trait("Req", "REQ-704")]
    [Trait("Req", "REQ-702")]
    public async Task UL11_each_reading_of_a_list_leaves_exactly_one_record_of_its_own_kind_without_a_patient_even_when_empty_and_the_count_leaves_none()
    {
        var w = await WorldAsync();
        foreach (var empty in new[] { true, false })
        {
            if (!empty)
            {
                var (_, encounter) = await SoapDraftAsync(w, w.A, w.P1);
                await MoveToPastAsync(encounter, 5); // 前の日の患者でも「受付のない患者を開いた」にはしない
                await SoapDraftAsync(w, w.A, w.P2);
            }

            foreach (var (person, path, action, other) in new[]
                     {
                         (w.A, Mine, MineViewed, AllViewed), (w.D, Mine, MineViewed, AllViewed), (w.Admin, All, AllViewed, MineViewed), (w.Chief, All, AllViewed, MineViewed),
                     })
            {
                var (own, others, every) = (await ViewedByAsync(person, action), await ViewedByAsync(person, other), await AuditRowsAsync(w.Tenant));
                await ReadListAsync(person.Browser, path);
                Assert.Equal(own + 1, await ViewedByAsync(person, action));
                Assert.Equal(others, await ViewedByAsync(person, other));
                Assert.Equal(every + 1, await AuditRowsAsync(w.Tenant)); // 患者を開いた記録（patient.viewed など）は増えない
            }

            var beforeCount = await AuditRowsAsync(w.Tenant);
            foreach (var person in new[] { w.A, w.D, w.Chief }) await CountOfAsync(person.Browser);
            Assert.Equal(beforeCount, await AuditRowsAsync(w.Tenant));
        }
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task UL11_a_clinic_that_requires_a_reason_to_open_a_patient_can_still_open_the_lists()
    {
        var w = await WorldAsync();
        var (record, encounter) = await SoapDraftAsync(w, w.A, w.P1);
        await MoveToPastAsync(encounter, 5);
        await EnableAccessReasonRequiredAsync(w.Tenant);
        Assert.Equal(HttpStatusCode.Forbidden, (await ListRecordsAsync(w.A.Browser, encounter)).StatusCode); // 照らし：その患者の記録を開くには理由が要る
        await AssertMineAsync(w.A.Browser, (record, Soap, 1));
        await AssertAllAsync(w.Admin.Browser, (record, Soap, 1));
        await AssertAllAsync(w.Chief.Browser, (record, Soap, 1));
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task UL11_when_the_reading_cannot_be_recorded_the_lists_return_nothing_while_the_count_still_answers()
    {
        var w = await WorldAsync();
        var (record, encounter) = await SoapDraftAsync(w, w.A, w.P1);
        await using (await HoldAuditLockAsync(w.Tenant))
        {
            foreach (var (browser, path) in new[] { (w.A.Browser, Mine), (w.Chief.Browser, All) })
            {
                using var response = await browser.GetAsync(path);
                var raw = await response.Content.ReadAsStringAsync(Ct);
                Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{path} が 503 のはずが {(int)response.StatusCode}");
                foreach (var value in new[] { record, encounter, w.P1.Id, w.P1.Name, w.P1.Kana, "\"items\"" }) Assert.DoesNotContain(value, raw, StringComparison.Ordinal);
            }

            Assert.Equal(1, await CountOfAsync(w.A.Browser)); // 件数は監査を積まないので止まらない
        }

        Assert.Equal(0, await ViewedByAsync(w.A, MineViewed));
        Assert.Equal(0, await ViewedByAsync(w.Chief, AllViewed));
        await AssertMineAsync(w.A.Browser, (record, Soap, 1));
        Assert.Equal(1, await ViewedByAsync(w.A, MineViewed));
    }

    // ---------- UL-12：無操作の時刻（6.2・9節） ----------

    private async Task<string> LastActivityAsync(Person1599 person) => (string)(await ScalarAdminAsync(
        "SELECT max(x.last_activity_at)::text FROM access.session x JOIN access.staff s ON s.tenant_id = x.tenant_id AND s.user_id = x.user_id WHERE s.id = @s", ("s", person.Staff.StaffId)))!;

    [Fact]
    [Trait("Req", "NFR-012")]
    public async Task UL12_the_count_does_not_put_off_the_automatic_lock_while_opening_either_list_does()
    {
        var w = await WorldAsync();
        await SoapDraftAsync(w, w.A, w.P1);
        foreach (var (person, path) in new[] { (w.A, Mine), (w.Chief, All) })
        {
            Clock.Advance(TimeSpan.FromMinutes(1)); // 進めないと、時刻を延ばしていても同じ値で見分けられない
            var before = await LastActivityAsync(person);
            for (var i = 0; i < 3; i++) await CountOfAsync(person.Browser);
            Assert.Equal(before, await LastActivityAsync(person));
            await ReadListAsync(person.Browser, path);
            Assert.NotEqual(before, await LastActivityAsync(person));
        }
    }
}

/// <summary>
/// UL-14：一覧を足しても、受付ごとの記録の読みで見える他人の下書きは「書き手だけ」のまま（REQ-302 の4、7.2）。今の実装でも通る、変えてはいけないことの試験なので Pending を付けない。
/// </summary>
[Trait("Issue", "1599")]
public sealed class Issue1599OtherDraftsUnchangedTests : Issue1599TestBase
{
    [Fact]
    [Trait("Req", "REQ-302-4")]
    public async Task UL14_the_records_of_an_encounter_still_tell_only_the_author_of_another_persons_draft_even_to_a_physician_who_is_an_administrator()
    {
        var w = await WorldAsync();
        var (record, encounter) = await SoapDraftAsync(w, w.A, w.P1, await DbNowAsync(), "ひみつの目印");
        foreach (var viewer in new[] { w.B, w.Chief })
        {
            var raw = await ListRecordsRawAsync(viewer.Browser, encounter);
            var other = Assert.Single(JsonNode.Parse(raw)!["otherDrafts"]!.AsArray())!;
            Assert.Equal(["addendumOfRecordId", "author", "recordId"], Keys(other));
            Assert.Equal(["displayName", "staffId"], Keys(other["author"]!));
            Assert.Equal(record, (string?)other["recordId"]);
            Assert.Equal(w.A.Staff.StaffId.ToString(), (string?)other["author"]!["staffId"]);
            Assert.DoesNotContain("ひみつの目印", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("lastDraftedAt", raw, StringComparison.Ordinal);
        }
    }
}
