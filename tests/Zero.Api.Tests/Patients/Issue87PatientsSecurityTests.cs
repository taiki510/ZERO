using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Patients;

/// <summary>
/// #87 の受入試験のうち、認可（操作単位）・未認証・偽造リクエスト対策・閲覧の記録を通らない読み出しがないこと・医療機関の分離。
/// コード・臨床安全・セキュリティのレビュー（PR #218）の必須の指摘で足した。実装より先に、実装者とは別に書いた（実装の PR で Status=Pending を外す）。
/// 口ごとの表（PatientsTestBase.EndpointOf）で10の口をすべて数える。実際のエンドポイントがどの操作の方針に結び付くかは、OperationTableTests（表の判定）では確かめられない。
/// </summary>
public sealed class Issue87PatientsAuthorizationTests : PatientsTestBase
{
    /// <summary>設計メモ 5節の権限の表の「×」。看護師は register 系で既定の「△」（既定で×）。</summary>
    public static TheoryData<string, Role> Denied()
    {
        var data = new TheoryData<string, Role>();
        foreach (var name in new[] { "register", "correct", "acknowledge", "reviews", "reviews-count" })
            foreach (var role in new[] { Role.Dietitian, Role.Admin, Role.Nurse }) data.Add(name, role);
        foreach (var name in new[] { "link", "unlink", "links-list" })
            foreach (var role in new[] { Role.Dietitian, Role.Admin }) data.Add(name, role);
        foreach (var name in new[] { "search", "detail" }) data.Add(name, Role.Admin);
        return data;
    }

    /// <summary>何でも拒む実装を通さないための「○」。</summary>
    public static TheoryData<string, Role> Allowed()
    {
        var data = new TheoryData<string, Role>();
        foreach (var name in new[] { "register", "correct", "acknowledge", "reviews", "reviews-count" })
            foreach (var role in new[] { Role.Physician, Role.Clerk }) data.Add(name, role);
        foreach (var name in new[] { "link", "unlink", "links-list" })
            foreach (var role in new[] { Role.Physician, Role.Nurse, Role.Clerk }) data.Add(name, role);
        foreach (var name in new[] { "search", "detail" })
            foreach (var role in new[] { Role.Physician, Role.Nurse, Role.Dietitian, Role.Clerk }) data.Add(name, role);
        return data;
    }

    public static TheoryData<string> AllEndpoints()
    {
        var data = new TheoryData<string>();
        foreach (var name in new[] { "register", "search", "detail", "correct", "acknowledge", "reviews", "reviews-count", "link", "unlink", "links-list" }) data.Add(name);
        return data;
    }

    public static TheoryData<string> WriteEndpoints()
    {
        var data = new TheoryData<string>();
        foreach (var name in new[] { "register", "search", "correct", "acknowledge", "link", "unlink" }) data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Denied))]
    [Trait("Req", "REQ-701")]
    public async Task REQ701_a_role_without_the_operation_gets_403_with_no_patient_data_no_rows_no_view_audit_and_the_same_403_for_a_nonexistent_patient(string endpoint, Role role)
    {
        var (tenant, clerk) = await SetUpAsync();
        var context = await PrepareEndpointContextAsync(tenant, clerk);
        var staff = await LoginAsync(tenant, "test-user-31", "架空 職員", role);
        var target = EndpointOf(endpoint);
        var before = await WriteCountsAsync(tenant);

        var response = await CallAsync(staff, target, context);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        AssertNoPatientData(text);

        // 対象の有無に関係なく同じ 403（存在を推し量る手がかりにしない）
        var missing = await CallAsync(staff, target, context, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(text, await missing.Content.ReadAsStringAsync(Ct)));

        // 行が増えず、閲覧・検索の記録も残らない
        Assert.Equal(before, await WriteCountsAsync(tenant));
    }

    [Theory]
    [MemberData(nameof(Allowed))]
    [Trait("Req", "REQ-701")]
    public async Task REQ701_a_role_with_the_operation_succeeds(string endpoint, Role role)
    {
        var (tenant, clerk) = await SetUpAsync();
        var context = await PrepareEndpointContextAsync(tenant, clerk);
        var staff = await LoginAsync(tenant, "test-user-31", "架空 職員", role);
        var response = await CallAsync(staff, EndpointOf(endpoint), context);
        Assert.True(response.IsSuccessStatusCode, $"{endpoint} を {role} が呼んで {(int)response.StatusCode}");
    }

    [Theory]
    [MemberData(nameof(AllEndpoints))]
    [Trait("Req", "REQ-701")]
    public async Task REQ701_unauthenticated_requests_to_every_endpoint_get_401_and_no_patient_data(string endpoint)
    {
        var (tenant, clerk) = await SetUpAsync();
        var context = await PrepareEndpointContextAsync(tenant, clerk);
        var anonymous = NewBrowser();
        await anonymous.VisitAsync();
        var before = await WriteCountsAsync(tenant);
        var response = await CallAsync(anonymous, EndpointOf(endpoint), context);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        AssertNoPatientData(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(before, await WriteCountsAsync(tenant));
    }

    [Theory]
    [MemberData(nameof(WriteEndpoints))]
    public async Task Spec5_post_requests_without_the_anti_forgery_token_are_refused_and_add_no_rows(string endpoint)
    {
        var (tenant, clerk) = await SetUpAsync();
        var context = await PrepareEndpointContextAsync(tenant, clerk);
        var before = await WriteCountsAsync(tenant);
        var response = await CallAsync(clerk, EndpointOf(endpoint), context, withAntiforgery: false);
        Assert.True((int)response.StatusCode is 400 or 401 or 403, $"{endpoint}：{(int)response.StatusCode}");
        AssertNoPatientData(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(before, await WriteCountsAsync(tenant));
    }
}

/// <summary>閲覧の記録（IPatientAccessAudit.OpenAsync）を通らずに患者情報を返す口がないこと（設計メモ 5節・9.2節。セキュリティ・コードのレビューの必須1）。</summary>
public sealed class Issue87PatientsAccessReasonTests : PatientsTestBase
{
    [Fact]
    [Trait("Req", "REQ-702-2")]
    public async Task REQ702_2_when_a_reason_is_required_no_endpoint_but_the_detail_returns_patient_data_and_the_detail_gives_403_access_reason_required()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        var c = await RegisterOkAsync(clerk, Person(3));
        var openedA = await OpenAsync(clerk, a.Id);
        var openedB = await OpenAsync(clerk, b.Id);
        await EnableAccessReasonRequiredAsync(tenant); // 受付のない患者は、理由なしでは開けない設定
        var viewsBefore = (await CountAuditAsync(tenant, "patient.viewed", null, "succeeded"), await CountAuditAsync(tenant, "patient.viewed_without_appointment", null, "succeeded"));
        var deniedBefore = await CountAuditAsync(tenant, "patient.viewed_without_appointment", null, "denied");

        static async Task<string> CheckAsync(string label, HttpResponseMessage response, HttpStatusCode expected, bool identityRowAllowed = false)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == expected, $"{label}：{expected} のはずが {(int)response.StatusCode}");
            AssertNoPatientData(text, identityRowAllowed);
            return text;
        }

        // 登録（201・送り直しの 200・request-id-reused の 409・候補の 409・入力の 400）
        var requestId = Guid.NewGuid();
        await CheckAsync("登録 201", await RegisterAsync(clerk, Person(4), requestId), HttpStatusCode.Created);
        await CheckAsync("登録の送り直し 200", await RegisterAsync(clerk, Person(4), requestId), HttpStatusCode.OK);
        var changed = Person(4);
        changed["birthDate"] = "1990-01-01";
        await CheckAsync("request-id-reused 409", await RegisterAsync(clerk, changed, requestId), HttpStatusCode.Conflict);
        await CheckAsync("候補 409", await RegisterAsync(clerk, SamePerson(1)), HttpStatusCode.Conflict, identityRowAllowed: true);
        var future = Person(5);
        future["birthDate"] = "2999-01-01";
        await CheckAsync("登録 400", await RegisterAsync(clerk, future), HttpStatusCode.BadRequest);

        // 検索
        await CheckAsync("検索 200", await SearchAsync(clerk, new JsonObject { ["nameKanaPrefix"] = "カクウ" }), HttpStatusCode.OK, identityRowAllowed: true);
        await CheckAsync("検索 400", await SearchAsync(clerk, new JsonObject()), HttpStatusCode.BadRequest);

        // 訂正（201・409・404・400・200）
        var contact = await CorrectAsync(clerk, a.Id, openedA, address: "架空県架空市9-9-9");
        var v2 = (string)JsonNode.Parse(await CheckAsync("訂正 201", contact, HttpStatusCode.Created))!["demographicsVersion"]!["versionId"]!;
        await CheckAsync("訂正 409", await CorrectAsync(clerk, a.Id, openedA, address: "架空県別市5-5-5"), HttpStatusCode.Conflict);
        await CheckAsync("訂正 404（存在しない版）", await CorrectAsync(clerk, a.Id, openedA, expectedVersionId: Guid.NewGuid().ToString(), address: "架空県架空市9-9-9"), HttpStatusCode.NotFound);
        await CheckAsync("訂正 400（理由なし）", await CorrectAsync(clerk, a.Id, openedA, expectedVersionId: v2, birthDate: "1980-04-05"), HttpStatusCode.BadRequest);
        await CheckAsync("訂正 200（変更なし）", await CorrectAsync(clerk, a.Id, openedA, expectedVersionId: v2, address: "架空県架空市9-9-9"), HttpStatusCode.OK);

        // 確かめ待ち（一覧・件数・確かめ終わりの 201・200・409・404）
        var identity = await CorrectAsync(clerk, b.Id, openedB, birthDate: "1980-04-05", reason: "秘匿理由甲");
        var vb = (string)JsonNode.Parse(await CheckAsync("識別情報の訂正 201", identity, HttpStatusCode.Created))!["demographicsVersion"]!["versionId"]!;
        await CheckAsync("確かめ待ちの一覧 200", await clerk.GetAsync($"{Api}/correction-reviews"), HttpStatusCode.OK, identityRowAllowed: true);
        await CheckAsync("確かめ待ちの件数 200", await clerk.GetAsync($"{Api}/correction-reviews/count"), HttpStatusCode.OK);
        var ack = $"{Api}/{b.Id}/demographics-versions/{vb}/review-acknowledgement";
        await CheckAsync("確かめ終わり 201", await clerk.PostAsync(ack), HttpStatusCode.Created);
        await CheckAsync("確かめ終わり 200（二重）", await clerk.PostAsync(ack), HttpStatusCode.OK);
        await CheckAsync("確かめ終わり 409", await clerk.PostAsync($"{Api}/{a.Id}/demographics-versions/{v2}/review-acknowledgement"), HttpStatusCode.Conflict);
        await CheckAsync("確かめ終わり 404", await clerk.PostAsync($"{Api}/{a.Id}/demographics-versions/{Guid.NewGuid()}/review-acknowledgement"), HttpStatusCode.NotFound);

        // 印（付ける 201・409・400・404、外す 200・409・400・404、有効な印の一覧）
        var link = await LinkAsync(clerk, a.Id, b.Id, "秘匿理由乙");
        var linkId = (string)JsonNode.Parse(await CheckAsync("印 201", link, HttpStatusCode.Created))!["linkId"]!;
        await CheckAsync("印 409", await LinkAsync(clerk, b.Id, a.Id, "秘匿理由乙"), HttpStatusCode.Conflict);
        await CheckAsync("印 400（理由なし）", await LinkAsync(clerk, a.Id, c.Id, ""), HttpStatusCode.BadRequest);
        await CheckAsync("印 400（相手が存在しない）", await LinkAsync(clerk, a.Id, Guid.NewGuid().ToString(), "秘匿理由乙"), HttpStatusCode.BadRequest);
        await CheckAsync("印 404（患者が存在しない）", await LinkAsync(clerk, Guid.NewGuid().ToString(), c.Id, "秘匿理由乙"), HttpStatusCode.NotFound);
        await CheckAsync("有効な印の一覧 200", await clerk.GetAsync($"{Api}/identity-links?offset=0&limit=100"), HttpStatusCode.OK, identityRowAllowed: true);
        var removal = $"{Api}/{a.Id}/identity-links/{linkId}/removal";
        await CheckAsync("外す 400", await clerk.PostAsync(removal, new JsonObject { ["reason"] = "" }), HttpStatusCode.BadRequest);
        await CheckAsync("外す 404", await clerk.PostAsync($"{Api}/{a.Id}/identity-links/{Guid.NewGuid()}/removal", new JsonObject { ["reason"] = "秘匿理由丙" }), HttpStatusCode.NotFound);
        await CheckAsync("外す 200", await clerk.PostAsync(removal, new JsonObject { ["reason"] = "秘匿理由丙" }), HttpStatusCode.OK);
        await CheckAsync("外す 409", await clerk.PostAsync(removal, new JsonObject { ["reason"] = "秘匿理由丙" }), HttpStatusCode.Conflict);

        // 詳細：理由なしは 403 access-reason-required（include の有無によらない）。存在しない患者は 404、形の不正は 400
        foreach (var suffix in new[] { "", "?include=versions", "?include=versions,identityLinkHistory" })
        {
            var text = await CheckAsync($"詳細 403 {suffix}", await clerk.GetAsync($"{Api}/{a.Id}{suffix}"), HttpStatusCode.Forbidden);
            Assert.Equal("urn:zero:problem:access-reason-required", (string)JsonNode.Parse(text)!["type"]!);
        }

        await CheckAsync("詳細 404", await clerk.GetAsync($"{Api}/{Guid.NewGuid()}"), HttpStatusCode.NotFound);
        await CheckAsync("詳細 400", await clerk.GetAsync($"{Api}/not-a-guid"), HttpStatusCode.BadRequest);

        // 閲覧の記録（成功）が1件も増えていない（読んだ口がなかった）。理由のない詳細の3回は、IPatientAccessAudit が拒否（outcome = denied）として
        // 記録する（REQ-702 の2、#86 の既存の振る舞い）。実装の PR で、成功と拒否を分けて数えるように直した（拒否まで数えると 3 件ずれる）。
        Assert.Equal(viewsBefore, (await CountAuditAsync(tenant, "patient.viewed", null, "succeeded"), await CountAuditAsync(tenant, "patient.viewed_without_appointment", null, "succeeded")));
        Assert.Equal(deniedBefore + 3, await CountAuditAsync(tenant, "patient.viewed_without_appointment", null, "denied"));
    }

    [Fact]
    [Trait("Req", "REQ-702-2")]
    public async Task Spec5_the_registered_endpoints_under_api_patients_are_exactly_those_in_the_design_so_an_added_endpoint_cannot_skip_the_tests()
    {
        await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        string[] expected =
        [
            "POST api/patients",
            "POST api/patients/search",
            // 患者番号の門（#1643、db-backup-restore.md 6.3）。患者の情報を返さず、監査に残さない。試験は Access/Issue1643PatientNumberDoorTests.cs。
            "GET api/patients/registration-status",
            "GET api/patients/{}",
            "POST api/patients/{}/demographics-versions",
            "GET api/patients/correction-reviews",
            "GET api/patients/correction-reviews/count",
            "POST api/patients/{}/demographics-versions/{}/review-acknowledgement",
            "POST api/patients/{}/identity-links",
            "POST api/patients/{}/identity-links/{}/removal",
            "GET api/patients/identity-links",
            // 会計連携の患者の対応（#246、visit-flow.md 7.3）。BillingLink のモジュールが足す。試験は BillingLink/Issue246BillingLinkAcceptanceTests.cs。
            "GET api/patients/{}/receipt-system-link",
            "POST api/patients/{}/receipt-system-link",
            // 患者ごとの予約（#345、appointments.md 7.1）。Reception のモジュールが足す。患者の識別情報は返さない（8.1 の表に載せない口）。
            // 試験は Reception/Issue345AppointmentAcceptanceTests.cs（AUDIT_patients_appointments_…）。
            "GET api/patients/{}/appointments",
            // 患者ごとの今日の受付（#1302、patient-today-encounters.md 4・5節）。Reception のモジュールが足す。患者の識別情報は返さず、閲覧の記録（OpenAsync）を通す。
            // 試験は Reception/Issue1302TodayEncountersAcceptanceTests.cs と TenantIsolation/ReceptionCases.cs。
            "GET api/patients/{}/encounters/today",
            // アレルギー・既往歴・他院の処方薬（#89、patient-background.md 6・7節）。読む口は閲覧の記録（OpenAsync）を通す。
            // 試験は Patients/Background/（REQ205_*・REQ206_*・HZ402_*・HZ403_*・HZ408_*・ISO_*）。
            "GET api/patients/{}/allergies",
            "GET api/patients/{}/allergies/refresh",
            "GET api/patients/{}/allergies/entries/{}",
            "POST api/patients/{}/allergies/entries",
            "POST api/patients/{}/allergies/entries/{}/versions",
            "POST api/patients/{}/allergies/entries/{}/retraction",
            "POST api/patients/{}/allergies/categories/{}/none-confirmations",
            "GET api/patients/{}/medical-background",
            "GET api/patients/{}/medical-background/refresh",
            "GET api/patients/{}/medical-background/entries/{}",
            "POST api/patients/{}/medical-background/medical-history/entries",
            "POST api/patients/{}/medical-background/outside-medications/entries",
            "POST api/patients/{}/medical-background/entries/{}/versions",
            "POST api/patients/{}/medical-background/entries/{}/retraction",
            "POST api/patients/{}/medical-background/entries/{}/discontinuation",
            "POST api/patients/{}/medical-background/entries/{}/reconfirmation",
            "POST api/patients/{}/medical-background/sections/{}/none-confirmations",
            "POST api/patients/{}/medical-background/sections/{}/none-reconfirmations",
            // 保険の記録（#90、insurance.md 5節）
            "GET api/patients/{}/insurances",
            "POST api/patients/{}/insurances",
            "POST api/patients/{}/insurances/{}/versions",
            "POST api/patients/{}/insurances/{}/retraction",
            "POST api/patients/{}/insurances/{}/verifications",
            "POST api/patients/{}/insurances/{}/versions/{}/review-acknowledgement",
            // 保険の組合せ番号の対応（#611、insurance.md 9.5節）。BillingLink のモジュールが足す。組合せ番号のほかに保険の番号・氏名は返さない。
            // 試験は BillingLink/Issue611AcceptanceTests.cs・Issue611SafetyTests.cs・Issue611ImplementationTests.cs。
            // #550（文書）。受付が今日でなければ開く理由が要り、開いた記録を残す（documents.md 9.1）。試験は Documents/Issue550RoleAuditTests.cs（DOC33）と TenantIsolation/DocumentCases.cs。
            "GET api/patients/{}/document-counts", // 渡し忘れの件数だけ（#550 の C、documents.md 7.1・9.1）。理由と閲覧の記録は Issue550PrintRoleAuditTests
            "GET api/patients/{}/documents",
            "GET api/patients/{}/insurance-combination-links",
            "POST api/patients/{}/insurance-combination-links",
            "POST api/patients/{}/insurance-combination-links/{}/removal",
            // 患者の検査結果の表（#534、lab-results-review.md 7.1）。Orders のモジュールが足す。先頭に patientId を置き、閲覧の記録（OpenAsync）を通す。
            // 試験は Orders/Issue534DisplayAndCorrectionAcceptanceTests.cs（LV-1・LV-2 ほか）と TenantIsolation/OrdersCases.cs。
            "GET api/patients/{}/lab-results",
            // 患者ごとの、検査結果への対応の指示の読み（#536、lab-result-followups.md 7.2・7.4）。Orders のモジュールが足す。先頭に patientId を置き、閲覧の記録（OpenAsync）を通す。
            // 指示の患者がパスの患者でなければ 404。試験は Orders/Issue536*（LF-8・LF-13 ほか）と TenantIsolation/LabFollowUpCases.cs。
            "GET api/patients/{}/lab-followups",
            "GET api/patients/{}/lab-followups/{}",
            // 患者の、栄養指導の記録を結び付けられる依頼（#538、nutrition-records.md 7.6）。Orders のモジュールが足す。先頭に patientId を置き、閲覧の記録（OpenAsync）を通す。
            // 試験は Orders/Issue538NutritionRecordAcceptanceTests.cs（NG5_HZ010_linkable_…）と TenantIsolation/NutritionRecordCases.cs。
            "GET api/patients/{}/nutrition-requests/linkable",
            // 患者ごとの問診の一覧（#546、questionnaire-intake.md）。Reception のモジュールが足す。閲覧の記録（patient.viewed）を残す。
            // 試験は Reception/Issue546QuestionnaireImageTests.cs（QI-18）・Issue546QuestionnaireStateTests.cs（QI-16・QI-17）。
            "GET api/patients/{}/questionnaires",
            // 患者の処方箋の一覧（#996、prescription-slips.md 8.4）。Orders のモジュールが足す。先頭に patientId を置き、閲覧の記録（OpenAsync）を通す。
            // 試験は Orders/Issue996PatientSlipsTests.cs（PS49_…）と TenantIsolation/OrdersCases.cs。
            "GET api/patients/{}/prescription-slips",
        ];

        var actual = Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Select(e => (Pattern: Regex.Replace((e.RoutePattern.RawText ?? "").TrimStart('/'), @"\{[^}]*\}", "{}").ToLowerInvariant(),
                Methods: e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]))
            .Where(x => x.Pattern == "api/patients" || x.Pattern.StartsWith("api/patients/", StringComparison.Ordinal))
            .SelectMany(x => x.Methods.Select(method => $"{method.ToUpperInvariant()} {x.Pattern}"))
            .Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(expected.Order(StringComparer.Ordinal).ToArray(), actual);
    }
}

/// <summary>医療機関の分離（REQ-703、NFR-015 の1）。別の医療機関の患者は、読み書きとも届かず、存在しないIDと同じ応答になる。</summary>
public sealed class Issue87PatientsIsolationTests : PatientsTestBase
{
    private sealed record Two(TestTenant TenantA, Browser ClerkA, TestTenant TenantB, Browser ClerkB, Registered A1, Registered B1, Registered B2, string VersionOfB1, string LinkOfB);

    /// <summary>
    /// A に a1。B に b1（目印のカナ）・b2（Person(9)）。b1 には識別情報の訂正（確かめ待ち）と、b1 と b2 の印がある。
    /// 「別の医療機関だから 404」だけを確かめるため、B の実在する版・印の ID を管理用の接続で読んで使う。
    /// </summary>
    private async Task<Two> SetUpTwoAsync()
    {
        var (tenantA, clerkA) = await SetUpAsync();
        var tenantB = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var clerkB = await LoginAsync(tenantB, "test-user-21", "架空 事務三", Role.Clerk);
        var b1 = await RegisterOkAsync(clerkB, new JsonObject
        {
            ["name"] = "架空 ビー", ["nameKana"] = "カクウビーイチロウ", ["birthDate"] = "1975-05-05", ["sex"] = "male", ["phone"] = "000-0000-5555",
        });
        var b2 = await RegisterOkAsync(clerkB, Person(9));
        var opened = await OpenAsync(clerkB, b1.Id);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerkB, b1.Id, opened, birthDate: "1975-05-06", reason: "試験の訂正")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(clerkB, b1.Id, b2.Id, "試験の印")).StatusCode);
        var a1 = await RegisterOkAsync(clerkA, Person(1));
        return new Two(tenantA, clerkA, tenantB, clerkB, a1, b1, b2, await CurrentVersionIdAsync(tenantB, b1.Id), await LinkIdOfAsync(tenantB, b1.Id));
    }

    private static async Task AssertSameAsNotFoundAsync(HttpResponseMessage crossTenant, HttpResponseMessage nonexistent)
    {
        Assert.Equal(HttpStatusCode.NotFound, nonexistent.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, crossTenant.StatusCode);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            await nonexistent.Content.ReadAsStringAsync(Ct), await crossTenant.Content.ReadAsStringAsync(Ct)));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task ISO_reads_other_tenants_patients_are_invisible_to_open_search_candidates_review_counts_and_the_links_list()
    {
        var t = await SetUpTwoAsync();

        // 開く（include つきも）：存在しないIDと同じ 404
        foreach (var suffix in new[] { "", "?include=versions,identityLinkHistory" })
            await AssertSameAsNotFoundAsync(await t.ClerkA.GetAsync($"{Api}/{t.B1.Id}{suffix}"), await t.ClerkA.GetAsync($"{Api}/{Guid.NewGuid()}{suffix}"));

        // 検索：番号・カナ・生年月日・電話番号のどれでも、200 で、B の患者が出ない（500 や空の本文で通らない）
        foreach (var condition in new[]
        {
            new JsonObject { ["patientNumber"] = t.B1.Number },
            new JsonObject { ["nameKanaPrefix"] = "カクウビー" },
            new JsonObject { ["birthDate"] = "1975-05-06" },
            new JsonObject { ["phone"] = "00000005555" },
        })
        {
            var searchResponse = await SearchAsync(t.ClerkA, condition);
            Assert.Equal(HttpStatusCode.OK, searchResponse.StatusCode);
            var text = await searchResponse.Content.ReadAsStringAsync(Ct); // 生の本文（JsonNode.ToJsonString は日本語を \uXXXX にするため、日本語の確かめが効かない）
            var results = JsonNode.Parse(text)!;
            Assert.DoesNotContain("カクウビー", text);
            Assert.DoesNotContain(t.B1.Id, text);
            Assert.DoesNotContain(results["results"]!.AsArray(), r => (string)r!["patientId"]! == t.B1.Id);
        }

        // 登録の候補：B の b2（Person(9)）と同じカナ・生年月日でも、A では候補にならず登録できる。見せた候補に B を入れても、記録に残らない
        var shown = Person(9);
        shown["duplicateDecision"] = Decision(t.B2.Id);
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(t.ClerkA, shown)).StatusCode);
        Assert.Equal(0, await CountRowsAsync("patients.registration_dismissed_candidate", t.TenantA));

        // 確かめ待ちの件数・一覧、有効な印の一覧に B の分が出ない（件数の口は、目印の文字列では漏れが見つからない）
        Assert.Equal(1, await ReviewCountAsync(t.ClerkB));
        Assert.Equal(0, await ReviewCountAsync(t.ClerkA));
        var reviewsResponse = await t.ClerkA.GetAsync($"{Api}/correction-reviews");
        Assert.Equal(HttpStatusCode.OK, reviewsResponse.StatusCode); // 500 や 403 でも「B が出ない」が通らないように
        var reviews = await reviewsResponse.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(t.B1.Id, reviews);
        Assert.DoesNotContain("カクウビー", reviews);
        var links = await t.ClerkA.GetAsync($"{Api}/identity-links?offset=0&limit=100");
        Assert.Equal(HttpStatusCode.OK, links.StatusCode);
        var linksJson = JsonNode.Parse(await links.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(0, (int)linksJson["total"]!);
        Assert.DoesNotContain(t.B1.Id, linksJson.ToJsonString());
        var linksOfB = JsonNode.Parse(await (await t.ClerkB.GetAsync($"{Api}/identity-links?offset=0&limit=100")).Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(1, (int)linksOfB["total"]!);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task ISO_writes_correction_acknowledgement_link_and_removal_through_other_tenants_ids_give_404_and_change_nothing()
    {
        var t = await SetUpTwoAsync();
        var opened = await OpenAsync(t.ClerkA, t.A1.Id);
        var before = await WriteCountsAsync(t.TenantB);

        // 訂正：B の患者のパスに、B の実在する今の版を指す（版が絶対に合うので、404 の理由は医療機関の分離だけ）
        await AssertSameAsNotFoundAsync(
            await CorrectAsync(t.ClerkA, t.B1.Id, opened, expectedVersionId: t.VersionOfB1, address: "架空県越境市1-1"),
            await CorrectAsync(t.ClerkA, Guid.NewGuid().ToString(), opened, expectedVersionId: t.VersionOfB1, address: "架空県越境市1-1"));

        // 確かめ終わり：B の識別情報の訂正の版（実在）を、B の患者のパスで
        var ack = $"{Api}/{t.B1.Id}/demographics-versions/{t.VersionOfB1}/review-acknowledgement";
        await AssertSameAsNotFoundAsync(await t.ClerkA.PostAsync(ack),
            await t.ClerkA.PostAsync($"{Api}/{Guid.NewGuid()}/demographics-versions/{t.VersionOfB1}/review-acknowledgement"));

        // 印を付ける：B の患者をパスにする（相手は A の患者）
        await AssertSameAsNotFoundAsync(
            await LinkAsync(t.ClerkA, t.B1.Id, t.A1.Id, "越境"),
            await LinkAsync(t.ClerkA, Guid.NewGuid().ToString(), t.A1.Id, "越境"));

        // 印を外す：B の患者・B の印（実在）で。A の患者のパスに B の印の ID を入れても 404
        var body = new JsonObject { ["reason"] = "越境" };
        await AssertSameAsNotFoundAsync(
            await t.ClerkA.PostAsync($"{Api}/{t.B1.Id}/identity-links/{t.LinkOfB}/removal", body),
            await t.ClerkA.PostAsync($"{Api}/{Guid.NewGuid()}/identity-links/{t.LinkOfB}/removal", body));
        await AssertSameAsNotFoundAsync(
            await t.ClerkA.PostAsync($"{Api}/{t.A1.Id}/identity-links/{t.LinkOfB}/removal", body),
            await t.ClerkA.PostAsync($"{Api}/{t.A1.Id}/identity-links/{Guid.NewGuid()}/removal", body));

        Assert.Equal(before, await WriteCountsAsync(t.TenantB)); // B の版・確かめ・印・外した記録は増えていない
        Assert.Equal(1, await ReviewCountAsync(t.ClerkB)); // B の確かめ待ちは残っている
        Assert.Equal(0, await CountRowsAsync("patients.identity_link", t.TenantA));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task ISO_a_request_id_used_in_another_tenant_does_not_return_that_tenants_patient()
    {
        var (_, clerkA) = await SetUpAsync();
        var tenantB = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var clerkB = await LoginAsync(tenantB, "test-user-21", "架空 事務三", Role.Clerk);
        var requestId = Guid.NewGuid();
        var b = await RegisterOkAsync(clerkB, Person(1), requestId: requestId);
        var response = await RegisterAsync(clerkA, Person(2), requestId); // 別の医療機関で同じ requestId。中身も違う
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(b.Id, text);
        Assert.NotEqual(b.Id, (string)JsonNode.Parse(text)!["patientId"]!);
    }
}
