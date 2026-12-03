using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Patients;

/// <summary>
/// #87 の受入試験のうち、記録の中身（誰が・いつ・どんな理由で）と、識別情報の4項目、印の付け外し、監査に書けないときを確かめる部分。
/// Issue87PatientsAcceptanceTests と同じクラス（partial）で、実装の PR で Status=Pending を外す。
/// 訂正・印・外すは、登録した職員（事務一）とは別の職員（事務二・医師）で行う。同じ職員だと、職員の取り違えを見分けられない（コード・臨床安全のレビューの必須2）。
/// 名前の REQ2xx_N は要求の受入条件の番号。Spec5_5 などは設計メモ docs/specs/patients.md の節。
/// </summary>
public sealed partial class Issue87PatientsAcceptanceTests
{
    private const string Clerk1Name = "架空 事務一";
    private const string Clerk2Name = "架空 事務二";

    private static string NewValueOf(string field) => field switch
    {
        "name" => "架空　次郎",
        "nameKana" => "カクウ　ジロウ",
        "birthDate" => "1980-04-05",
        "sex" => "female",
        _ => throw new ArgumentException(field),
    };

    /// <summary>識別情報の4項目のうち field だけを差し替えて訂正する。</summary>
    private static Task<HttpResponseMessage> CorrectFieldAsync(Browser browser, string patientId, JsonNode opened, string field, string? reason) =>
        CorrectAsync(browser, patientId, opened, reason: reason,
            name: field == "name" ? NewValueOf(field) : null,
            nameKana: field == "nameKana" ? NewValueOf(field) : null,
            birthDate: field == "birthDate" ? NewValueOf(field) : null,
            sex: field == "sex" ? NewValueOf(field) : null);

    // ---------- REQ-208 の1・2・4・5：訂正の記録と、識別情報の4項目 ----------

    [Fact]
    [Trait("Req", "REQ-208-1")]
    public async Task REQ208_1_contact_only_correction_needs_no_reason_and_keeps_the_previous_content_and_who_and_when()
    {
        var (tenant, clerk) = await SetUpAsync();
        var clerk2 = await LoginAsync(tenant, "test-user-02", Clerk2Name, Role.Clerk);
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk2, p.Id);

        var response = await CorrectAsync(clerk2, p.Id, opened, address: "架空県架空市9-9-9", phone: "000-0000-7777");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = (await JsonOf(response))!;
        Assert.Equal("contact_update", (string)json["demographicsVersion"]!["changeKind"]!);
        Assert.Equal(Clerk2Name, (string)json["demographicsVersion"]!["recordedBy"]!["displayName"]!);

        var after = await OpenAsync(clerk, p.Id, "versions");
        Assert.Equal("架空県架空市9-9-9", (string)after["address"]!);
        Assert.Equal(Clerk2Name, (string)after["demographicsVersion"]!["recordedBy"]!["displayName"]!); // 最後に変えた職員
        Assert.Equal(Clerk1Name, (string)after["registeredBy"]!["displayName"]!); // 登録した職員は変わらない
        var versions = after["versions"]!.AsArray();
        Assert.Equal(2, versions.Count);
        Assert.Equal("架空県架空市1-2-3", (string)versions[1]!["address"]!); // 前の内容が残る
        Assert.Equal("00000000001", (string)versions[1]!["phone"]!); // 電話番号の前の内容も残る（保存の形は数字だけ）
        Assert.Equal(Clerk2Name, (string)versions[0]!["recordedBy"]!["displayName"]!);
        Assert.Equal(Clerk1Name, (string)versions[1]!["recordedBy"]!["displayName"]!);
        Assert.Null(versions[0]!["reason"]); // 連絡先だけなら理由は任意（送っていない）
        var newer = DateTimeOffset.Parse((string)versions[0]!["recordedAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        var older = DateTimeOffset.Parse((string)versions[1]!["recordedAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(newer >= older);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("nameKana")]
    [InlineData("birthDate")]
    [InlineData("sex")]
    [Trait("Req", "REQ-208-2")]
    public async Task REQ208_2_each_identity_field_correction_without_a_reason_gives_400_and_adds_no_version(string field)
    {
        var (tenant, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        foreach (var reason in new string?[] { null, "", "   " })
        {
            var response = await CorrectFieldAsync(clerk, p.Id, opened, field, reason);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.NotNull((await JsonOf(response))!["errors"]!["reason"]);
        }

        Assert.Equal(1, await CountRowsAsync("patients.demographics_version", tenant));
        Assert.Equal(0, await ReviewCountAsync(clerk));
        var after = await OpenAsync(clerk, p.Id);
        Assert.Equal((string)opened[field]!, (string)after[field]!); // 値は変わっていない
    }

    [Theory]
    [InlineData("name")]
    [InlineData("nameKana")]
    [InlineData("birthDate")]
    [InlineData("sex")]
    [Trait("Req", "REQ-208-5")]
    public async Task REQ208_5_each_identity_field_correction_with_a_reason_is_an_identity_correction_and_waits_for_review(string field)
    {
        var (tenant, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        var response = await CorrectFieldAsync(clerk, p.Id, opened, field, "保険証で確認した");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("identity_correction", (string)(await JsonOf(response))!["demographicsVersion"]!["changeKind"]!);
        Assert.Equal(2, await CountRowsAsync("patients.demographics_version", tenant));
        Assert.Equal(1, await ReviewCountAsync(clerk)); // 確かめ待ちに出る（レセコンなどとの食い違いを医事職員が確かめる）
        var list = await clerk.GetAsync($"{Api}/correction-reviews");
        Assert.Contains(p.Id, await list.Content.ReadAsStringAsync(Ct));
        Assert.Equal(NewValueOf(field), (string)(await OpenAsync(clerk, p.Id))[field]!);
    }

    [Fact]
    [Trait("Req", "REQ-208-2")]
    public async Task REQ208_2_a_difference_of_normalization_only_is_not_a_change_so_it_needs_no_reason_and_adds_no_version()
    {
        // 半角カナを全角にしただけ・空白の数だけの違いは、識別情報の訂正にならない（設計メモ 9.1節の判定の補強）。理由なしで 400 にもならない
        var (tenant, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        var response = await CorrectAsync(clerk, p.Id, opened, nameKana: "ｶｸｳ　ﾀﾛｳ", name: "架空　　太郎");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await CountRowsAsync("patients.demographics_version", tenant));
        Assert.Equal(0, await ReviewCountAsync(clerk));

        // 半角の空白が2つ続く形も、保存の形（全角の空白1つ。設計メモ 4.3節）にそろうので、同じ値
        var halfWidth = await CorrectAsync(clerk, p.Id, opened, nameKana: "カクウ  タロウ", name: "架空  太郎");
        Assert.Equal(HttpStatusCode.OK, halfWidth.StatusCode);
        Assert.Equal(1, await CountRowsAsync("patients.demographics_version", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-201-1")]
    public async Task Spec4_3_registration_stores_name_and_kana_in_the_stored_form_with_one_full_width_space()
    {
        // 保存の形：続く空白は全角の空白1つ、半角カナは全角（設計メモ 4.3節の「値の決まり」）。ほかの試験の期待値はこの保存の形で書いてある
        var (_, clerk) = await SetUpAsync();
        var body = Person(1);
        body["name"] = "架空  太郎";
        body["nameKana"] = "ｶｸｳ  ﾀﾛｳ";
        var p = await RegisterOkAsync(clerk, body);
        var detail = await OpenAsync(clerk, p.Id);
        Assert.Equal("架空　太郎", (string)detail["name"]!);
        Assert.Equal("カクウ　タロウ", (string)detail["nameKana"]!);
    }

    [Fact]
    [Trait("Req", "REQ-208-4")]
    public async Task REQ208_4_the_versions_list_shows_what_changed_when_by_whom_and_why()
    {
        var (tenant, clerk) = await SetUpAsync();
        var clerk2 = await LoginAsync(tenant, "test-user-02", Clerk2Name, Role.Clerk);
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk2, p.Id);
        const string Reason = "本人の保険証で確認した（試験の理由）";
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk2, p.Id, opened, birthDate: "1980-04-05", reason: Reason)).StatusCode);

        var after = await OpenAsync(clerk, p.Id, "versions");
        var versions = after["versions"]!.AsArray();
        Assert.Equal(2, versions.Count);
        Assert.Equal(2, (int)versions[0]!["version"]!); // 新しい順
        Assert.Equal("identity_correction", (string)versions[0]!["changeKind"]!);
        Assert.Equal(["birthDate"], versions[0]!["changedFields"]!.AsArray().Select(f => (string)f!).ToArray());
        Assert.Equal(Reason, (string)versions[0]!["reason"]!);
        Assert.Equal(Clerk2Name, (string)versions[0]!["recordedBy"]!["displayName"]!);
        Assert.NotNull(versions[0]!["recordedAt"]);
        Assert.Equal("1980-04-02", (string)versions[1]!["birthDate"]!); // 前の内容
        Assert.Empty(versions[1]!["changedFields"]!.AsArray());
        Assert.Null(versions[1]!["reason"]);
        Assert.Equal(Clerk1Name, (string)versions[1]!["recordedBy"]!["displayName"]!);
        Assert.Equal("no_candidates", (string)versions[1]!["duplicateCheck"]!["result"]!);
        Assert.Null(versions[0]!["duplicateCheck"]); // 版1だけに付く
    }

    // ---------- REQ-202 の2：別人として登録した職員と日時 ----------

    [Fact]
    [Trait("Req", "REQ-202-2")]
    public async Task REQ202_2_the_staff_and_time_who_chose_register_as_distinct_are_kept_with_the_registration_version()
    {
        var (tenant, clerk) = await SetUpAsync();
        var clerk2 = await LoginAsync(tenant, "test-user-02", Clerk2Name, Role.Clerk);
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk2, SamePerson(1), Decision(a.Id)); // 選んだのは事務二
        var detail = await OpenAsync(clerk, b.Id, "versions");
        var v1 = detail["versions"]!.AsArray().Single(v => (int)v!["version"]! == 1)!;
        Assert.Equal(Clerk2Name, (string)v1["recordedBy"]!["displayName"]!);
        Assert.NotNull(v1["recordedAt"]);
        Assert.Equal(Clerk2Name, (string)detail["registeredBy"]!["displayName"]!);
        Assert.Equal("registered_as_distinct", (string)v1["duplicateCheck"]!["result"]!);
    }

    // ---------- REQ-209：印 ----------

    private async Task<(TestTenant Tenant, Browser Clerk, Browser Clerk2, Registered A, Registered B)> TwoLinkablePatientsAsync()
    {
        var (tenant, clerk) = await SetUpAsync();
        var clerk2 = await LoginAsync(tenant, "test-user-02", Clerk2Name, Role.Clerk);
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        return (tenant, clerk, clerk2, a, b);
    }

    [Fact]
    [Trait("Req", "REQ-209-1")]
    public async Task REQ209_1_a_link_keeps_the_staff_time_and_reason_of_the_one_who_added_it()
    {
        var (_, clerk, clerk2, a, b) = await TwoLinkablePatientsAsync();
        const string Reason = "同じ保険証の番号で別の番号に受付がある（試験の理由）";
        var response = await LinkAsync(clerk2, a.Id, b.Id, Reason);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(Clerk2Name, (string)(await JsonOf(response))!["createdBy"]!["displayName"]!);
        foreach (var id in new[] { a.Id, b.Id })
        {
            var link = (await OpenAsync(clerk, id))["identityLinks"]!.AsArray().Single()!;
            Assert.Equal(Reason, (string)link["reason"]!);
            Assert.Equal(Clerk2Name, (string)link["createdBy"]!["displayName"]!);
            Assert.NotNull(link["createdAt"]);
        }
    }

    [Fact]
    [Trait("Req", "REQ-209-2")]
    public async Task REQ209_2_a_link_is_visible_from_both_patients_with_the_other_patients_id_and_number()
    {
        var (_, clerk, _, a, b) = await TwoLinkablePatientsAsync();
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(clerk, a.Id, b.Id, "疑い")).StatusCode);
        var detailA = await OpenAsync(clerk, a.Id);
        var detailB = await OpenAsync(clerk, b.Id);
        var otherOfA = detailA["identityLinks"]!.AsArray().Single()!["otherPatient"]!;
        var otherOfB = detailB["identityLinks"]!.AsArray().Single()!["otherPatient"]!;
        Assert.Equal(b.Id, (string)otherOfA["patientId"]!);
        Assert.Equal(b.Number, (string)otherOfA["patientNumber"]!);
        Assert.Equal(a.Id, (string)otherOfB["patientId"]!);
        Assert.Equal(a.Number, (string)otherOfB["patientNumber"]!);
        var search = await SearchOkAsync(clerk, new JsonObject { ["patientNumber"] = a.Number });
        Assert.True((bool)search["results"]!.AsArray().Single()!["hasActiveIdentityLink"]!);
    }

    [Fact]
    [Trait("Req", "REQ-209-3")]
    public async Task REQ209_3_a_link_changes_neither_patient_nor_their_versions()
    {
        var (tenant, clerk, _, a, b) = await TwoLinkablePatientsAsync();
        var before = (await OpenAsync(clerk, a.Id)).ToJsonString();
        var versionsBefore = await CountRowsAsync("patients.demographics_version", tenant);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(clerk, a.Id, b.Id, "疑い")).StatusCode);
        Assert.Equal(versionsBefore, await CountRowsAsync("patients.demographics_version", tenant));
        Assert.Equal(2, await CountRowsAsync("patients.patient", tenant));
        var after = await OpenAsync(clerk, a.Id);
        Assert.Equal(a.Number, (string)after["patientNumber"]!);
        Assert.Equal((string)JsonNode.Parse(before)!["name"]!, (string)after["name"]!);
        Assert.Equal((string)JsonNode.Parse(before)!["address"]!, (string)after["address"]!);
    }

    [Fact]
    [Trait("Req", "REQ-209-6")]
    public async Task REQ209_6_removing_a_link_needs_a_reason_and_keeps_who_when_and_why_in_the_history_and_allows_linking_again()
    {
        var (tenant, clerk, _, a, b) = await TwoLinkablePatientsAsync();
        var physician = await LoginAsync(tenant, "test-user-03", "架空 医師", Role.Physician);
        const string LinkReason = "疑い（試験の理由）";
        const string RemovalReason = "別人と確認（生年月日の聞き取り・試験の理由）";
        var link = (await JsonOf(await LinkAsync(clerk, a.Id, b.Id, LinkReason)))!;
        var url = $"{Api}/{a.Id}/identity-links/{(string)link["linkId"]!}/removal";
        foreach (var empty in new[] { "", "   " })
        {
            var refused = await physician.PostAsync(url, new JsonObject { ["reason"] = empty });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.NotNull((await JsonOf(refused))!["errors"]!["reason"]);
        }

        Assert.Equal(0, await CountRowsAsync("patients.identity_link_removal", tenant));

        var removed = await physician.PostAsync(url, new JsonObject { ["reason"] = RemovalReason });
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal("架空 医師", (string)(await JsonOf(removed))!["removedBy"]!["displayName"]!);
        var twice = await clerk.PostAsync(url, new JsonObject { ["reason"] = "もう一度" });
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        var twiceText = await twice.Content.ReadAsStringAsync(Ct);
        Assert.Equal("urn:zero:problem:already-removed", (string)JsonNode.Parse(twiceText)!["type"]!);
        Assert.DoesNotContain("別人と確認", twiceText);
        Assert.Equal(1, await CountRowsAsync("patients.identity_link_removal", tenant));

        foreach (var id in new[] { a.Id, b.Id }) // どちらの患者からも、外した後も見られる
        {
            var detail = await OpenAsync(clerk, id, "identityLinkHistory");
            Assert.Empty(detail["identityLinks"]!.AsArray());
            var entry = detail["identityLinkHistory"]!.AsArray().Single()!;
            Assert.Equal(LinkReason, (string)entry["reason"]!);
            Assert.Equal(Clerk1Name, (string)entry["createdBy"]!["displayName"]!);
            var removal = entry["removal"]!;
            Assert.Equal(RemovalReason, (string)removal["reason"]!);
            Assert.Equal("架空 医師", (string)removal["removedBy"]!["displayName"]!);
            Assert.NotNull(removal["removedAt"]);
        }

        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(clerk, b.Id, a.Id, "やはり疑い")).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-209-7")]
    public async Task REQ209_7_a_patient_of_another_tenant_cannot_be_the_other_side_and_the_400_equals_the_one_for_a_nonexistent_id()
    {
        var (tenantA, clerkA) = await SetUpAsync();
        var tenantB = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var clerkB = await LoginAsync(tenantB, "test-user-21", "架空 事務三", Role.Clerk);
        var b1 = await RegisterOkAsync(clerkB, Person(9));
        var a1 = await RegisterOkAsync(clerkA, Person(1));
        var crossLink = await LinkAsync(clerkA, a1.Id, b1.Id, "越境");
        var missingLink = await LinkAsync(clerkA, a1.Id, Guid.NewGuid().ToString(), "越境");
        Assert.Equal(HttpStatusCode.BadRequest, crossLink.StatusCode);
        Assert.NotNull((await JsonOf(crossLink))!["errors"]!["otherPatientId"]);
        Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            await missingLink.Content.ReadAsStringAsync(Ct), await crossLink.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(0, await CountRowsAsync("patients.identity_link", tenantA));
        Assert.Equal(0, await CountRowsAsync("patients.identity_link", tenantB));
    }

    [Fact]
    public async Task Spec5_8_linking_the_same_two_patients_from_opposite_sides_at_once_leaves_one_link_and_one_409()
    {
        var (tenant, clerk, clerk2, a, b) = await TwoLinkablePatientsAsync();
        var responses = await Task.WhenAll(LinkAsync(clerk, a.Id, b.Id, "疑い"), LinkAsync(clerk2, b.Id, a.Id, "疑い（逆から）"));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await CountRowsAsync("patients.identity_link", tenant));
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.identity_link_added", a.Id));
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.identity_link_added", b.Id));
    }

    [Fact]
    public async Task Spec5_8_the_active_links_list_is_audited_as_a_search_and_carries_no_reasons()
    {
        var (tenant, clerk, _, a, b) = await TwoLinkablePatientsAsync();
        await LinkAsync(clerk, a.Id, b.Id, "疑いの理由");
        var before = await CountAuditAsync(tenant, "patient.searched", null);
        var list = await clerk.GetAsync($"{Api}/identity-links?offset=0&limit=100");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var text = await list.Content.ReadAsStringAsync(Ct);
        Assert.Equal(1, (int)JsonNode.Parse(text)!["total"]!);
        Assert.DoesNotContain("疑いの理由", text);
        Assert.Equal(before + 1, await CountAuditAsync(tenant, "patient.searched", null));
    }

    // ---------- 監査・ログ（REQ-704 の2、NFR-016）：理由・氏名・患者IDを残さない ----------

    [Fact]
    [Trait("Req", "REQ-704-2")]
    public async Task Spec8_reasons_names_and_patient_ids_are_in_neither_the_audit_rows_nor_the_log_through_correction_link_and_removal()
    {
        var (tenant, clerk, clerk2, a, b) = await TwoLinkablePatientsAsync();
        var opened = await OpenAsync(clerk2, a.Id);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk2, a.Id, opened, birthDate: "1980-04-05", reason: "秘匿理由甲")).StatusCode);
        var link = (await JsonOf(await LinkAsync(clerk2, a.Id, b.Id, "秘匿理由乙")))!;
        Assert.Equal(HttpStatusCode.OK, (await clerk2.PostAsync($"{Api}/{a.Id}/identity-links/{(string)link["linkId"]!}/removal", new JsonObject { ["reason"] = "秘匿理由丙" })).StatusCode);

        foreach (var text in new[] { "秘匿理由甲", "秘匿理由乙", "秘匿理由丙", "太郎", "カクウ", "架空県" })
            Assert.False(await AuditRowsContainAsync(tenant, text), $"監査の行に「{text}」がある");
        Assert.NotEmpty(Logs.Lines); // ログを集められていること（空のログで「出ていない」と誤らない）
        AssertLogsDoNotContain("秘匿理由", "太郎", "カクウ", "架空県", "000-0000-", a.Id, b.Id);
    }

    // ---------- 監査に書けないとき（NFR-016 の3、設計メモ 5節・6節） ----------

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Spec6_when_the_audit_cannot_be_written_opening_registering_and_correcting_give_503_without_patient_data_and_leave_no_rows()
    {
        var (tenant, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        var before = await WriteCountsAsync(tenant);

        HttpResponseMessage detail, register, correct;
        await using (await HoldAuditLockAsync(tenant))
        {
            detail = await clerk.GetAsync($"{Api}/{p.Id}");
            register = await RegisterAsync(clerk, Person(2));
            correct = await CorrectAsync(clerk, p.Id, opened, address: "架空県架空市9-9-9");
        }

        foreach (var response in new[] { detail, register, correct })
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            AssertNoPatientData(await response.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(before, await WriteCountsAsync(tenant)); // 業務の書き込みも、閲覧の記録も残らない
        Assert.Equal("架空県架空市1-2-3", (string)(await OpenAsync(clerk, p.Id))["address"]!);
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Spec6_when_the_audit_cannot_be_written_acknowledging_linking_and_unlinking_give_503_and_leave_no_rows()
    {
        var (tenant, clerk) = await SetUpAsync();
        var context = await PrepareEndpointContextAsync(tenant, clerk);
        var before = await WriteCountsAsync(tenant);
        var responses = new List<HttpResponseMessage>();
        await using (await HoldAuditLockAsync(tenant))
        {
            foreach (var name in new[] { "acknowledge", "link", "unlink" })
                responses.Add(await CallAsync(clerk, EndpointOf(name), context));
        }

        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            AssertNoPatientData(await response.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(before, await WriteCountsAsync(tenant)); // 確かめ終わり・印・外した記録のどれも残らない
    }
}
