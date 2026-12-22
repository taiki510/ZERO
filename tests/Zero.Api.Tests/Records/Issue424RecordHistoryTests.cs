using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 過去の記録の閲覧（#424、リスクA。REQ-302 の1・2・4・6、REQ-701、REQ-704）の試験。
/// 一覧は GET /api/record-history/{patientId}。設計は docs/specs/record-history.md。
/// P1・P1' は代表症例（docs/requirements/representative-cases.md）の同じ読みの架空の2人（Person(1)・Person(2)：カナが同じで生年月日が違う）。
/// </summary>
public sealed class Issue424RecordHistoryTests : RecordsTestBase
{
    private const string Hist = "/api/record-history";

    // #422（record-corrections.md 7.4）で、行に取消（voiding）と写した元（rewriteOf。記録の ID だけ）を足した。
    // #548（record-addenda.md 7.3）で、元の記録の行に追記（addenda）と除いた取消した追記の件数（voidedAddendumCount）を足した。
    // #535（record-quotations.md 7.3）で、引用の件数と「出所の確かめが要る引用があるか」（quotationCount・quotationSourceChanged）を足した。値は足していない。
    private static readonly string[] RowFields =
        ["addenda", "assessment", "author", "clinicalAt", "encounterId", "finalizedAt", "finalizedBy", "objective", "patientId", "plan", "profession", "quotationCount", "quotationSourceChanged", "recordId", "recordType", "rewriteOf", "status", "subjective", "versionId", "versionNumber", "voidedAddendumCount", "voiding"];

    private static Task<HttpResponseMessage> HistoryAsync(Browser browser, string patientId, string query = "") =>
        browser.GetAsync($"{Hist}/{patientId}{query}");

    private static async Task<JsonNode> HistoryOkAsync(Browser browser, string patientId, string query = "")
    {
        var response = await HistoryAsync(browser, patientId, query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    /// <summary>受付を作り、その受付の記録を1件確定する（診療の日時は受付時刻。同じ患者の同じ日は診療科を変えて受け付ける）。</summary>
    private static async Task<(string RecordId, string EncounterId)> FinalizedAsync(Setup s, string patientId, string text, bool secondDepartment = false)
    {
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patientId, s, secondDepartment ? s.Diabetes : s.Internal));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveOkAsync(s.Physician, recordId, patientId, encounterId, revision, text);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision)).StatusCode);
        return (recordId, encounterId);
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Hazard", "HZ-006")]
    public async Task REQ302_1_history_of_each_patient_has_only_that_patients_records_across_encounters_newest_clinical_time_first()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2)); // P1'
        var (older, _) = await FinalizedAsync(s, p1.Id, "P1の古い記録");
        var (other, _) = await FinalizedAsync(s, p1b.Id, "P1'の記録");
        var (newer, _) = await FinalizedAsync(s, p1.Id, "P1の新しい記録", secondDepartment: true); // 診療の日時は受付時刻なので、後に受け付けたほうが新しい

        var h1 = await HistoryOkAsync(s.Physician, p1.Id);
        Assert.Equal(p1.Id, (string)h1["patientId"]!);
        var rows1 = h1["records"]!.AsArray();
        Assert.Equal([newer, older], rows1.Select(r => (string)r!["recordId"]!).ToArray());
        Assert.All(rows1, r => Assert.Equal(p1.Id, (string)r!["patientId"]!));
        Assert.All(rows1, r => Assert.Equal("finalized", (string)r!["status"]!));
        Assert.Equal("physician_soap", (string)rows1[0]!["recordType"]!);
        Assert.Equal("physician", (string)rows1[0]!["profession"]!);
        Assert.Equal("架空 医師一", (string)rows1[0]!["author"]!["displayName"]!);
        Assert.NotNull(rows1[0]!["versionId"]);
        Assert.NotNull(rows1[0]!["encounterId"]);
        Assert.NotEqual((string)rows1[0]!["encounterId"]!, (string)rows1[1]!["encounterId"]!); // 受付をまたぐ

        var h2 = await HistoryOkAsync(s.Physician, p1b.Id);
        Assert.Equal(p1b.Id, (string)h2["patientId"]!);
        var rows2 = h2["records"]!.AsArray();
        Assert.Equal([other], rows2.Select(r => (string)r!["recordId"]!).ToArray());
        Assert.All(rows2, r => Assert.Equal(p1b.Id, (string)r!["patientId"]!));
        // 漏れは生の本文で確かめる（ToJsonString は日本語を \uXXXX にするため、混ざっても落ちない。lessons.md の「試験」）
        var raw2 = await (await HistoryAsync(s.Physician, p1b.Id)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("P1'の記録", raw2, StringComparison.Ordinal);
        Assert.DoesNotContain("P1の", raw2, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-302-2")]
    public async Task REQ302_2_history_can_be_filtered_by_profession_record_type_and_period_and_bad_filters_are_400()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var now = DateTimeOffset.UtcNow;
        var (old, _) = await FinalizedAsync(s, p.Id, "十日前");
        var (recent, _) = await FinalizedAsync(s, p.Id, "一日前", secondDepartment: true);
        // 確定した版は追記だけで API からは変えられないので、診療の日時を管理者の接続で過去にする（期間の絞り込みを確かめるための準備）
        await ScalarAdminAsync("WITH u AS (UPDATE records.record_version SET clinical_at = @at WHERE record_id = @r RETURNING 1) SELECT count(*) FROM u", ("at", now.AddDays(-10)), ("r", Guid.Parse(old)));
        await ScalarAdminAsync("WITH u AS (UPDATE records.record_version SET clinical_at = @at WHERE record_id = @r RETURNING 1) SELECT count(*) FROM u", ("at", now.AddDays(-1)), ("r", Guid.Parse(recent)));

        var from = now.AddDays(-3).ToOffset(TimeSpan.FromHours(9)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var byPeriod = await HistoryOkAsync(s.Physician, p.Id, $"?from={from}");
        Assert.Equal([recent], byPeriod["records"]!.AsArray().Select(r => (string)r!["recordId"]!).ToArray());
        var none = await HistoryOkAsync(s.Physician, p.Id, "?to=2000-01-01");
        Assert.Empty(none["records"]!.AsArray());
        Assert.Equal(2, (await HistoryOkAsync(s.Physician, p.Id, "?profession=physician&recordType=physician_soap"))["records"]!.AsArray().Count);
        Assert.Empty((await HistoryOkAsync(s.Physician, p.Id, "?profession=nurse"))["records"]!.AsArray());

        foreach (var bad in new[] { "?profession=wizard", "?recordType=x", "?from=2026-13-01", "?to=yesterday", "?from=2026-12-02&to=2026-12-01" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await HistoryAsync(s.Physician, p.Id, bad)).StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "REQ-302-4")]
    public async Task REQ302_4_other_staffs_draft_is_shown_only_as_exists_with_author_and_own_draft_is_shown_with_content()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, encounterId, p.Id);
        await SaveOkAsync(s.Physician, recordId, p.Id, encounterId, revision, "秘匿の下書きS", "", "", "");
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-15", "架空 医師二", Role.Physician);

        var forOther = await HistoryAsync(second, p.Id);
        var text = await forOther.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("秘匿の下書き", text, StringComparison.Ordinal);
        var json = JsonNode.Parse(text)!;
        Assert.Empty(json["records"]!.AsArray());
        var other = Assert.Single(json["otherDrafts"]!.AsArray())!;
        Assert.Equal(recordId, (string)other["recordId"]!);
        Assert.Equal("架空 医師一", (string)other["author"]!["displayName"]!);
        Assert.Null(other["subjective"]);
        Assert.Null(other["clinicalAt"]);

        var mine = await HistoryOkAsync(s.Physician, p.Id);
        var own = Assert.Single(mine["records"]!.AsArray())!;
        Assert.Equal("draft", (string)own["status"]!);
        Assert.Equal("秘匿の下書きS", (string)own["subjective"]!);
        Assert.Null(own["versionId"]);
        Assert.Empty(mine["otherDrafts"]!.AsArray());
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task REQ701_nurse_and_dietitian_read_finalized_physician_records_clerk_and_admin_get_403()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var (recordId, _) = await FinalizedAsync(s, p.Id, "確定した記録");

        foreach (var (user, role) in new[] { ("test-user-21", Role.Nurse), ("test-user-22", Role.Dietitian) })
        {
            var (browser, _) = await LoginStaffAsync(s.Tenant, user, "架空 職員", role);
            var h = await HistoryOkAsync(browser, p.Id);
            Assert.Equal([recordId], h["records"]!.AsArray().Select(r => (string)r!["recordId"]!).ToArray());
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await HistoryAsync(s.Clerk, p.Id)).StatusCode);
        var (admin, _) = await LoginStaffAsync(s.Tenant, "test-user-23", "架空 管理者", Role.Admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await HistoryAsync(admin, p.Id)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    [Trait("Req", "REQ-302-6")]
    public async Task REQ704_viewing_history_is_audited_without_content_and_changes_no_record_or_encounter()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var (_, encounterId) = await FinalizedAsync(s, p.Id, "秘匿の確定SOAP");
        var statusBefore = await StatusOfAsync(s.Clerk, encounterId);
        var recordsBefore = await CountRecordsAsync(s.Tenant);
        var versionsBefore = await CountVersionsAsync(s.Tenant);
        var viewedBefore = await CountAuditAsync(s.Tenant, "patient.viewed", p.Id);

        var h = await HistoryOkAsync(s.Physician, p.Id);

        Assert.Equal(viewedBefore + 1, await CountAuditAsync(s.Tenant, "patient.viewed", p.Id));
        Assert.Equal(1L, await ScalarAdminAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'patient.viewed' AND target_type = 'patient_record_history' AND patient_id = @p",
            ("t", s.Tenant.Id), ("p", Guid.Parse(p.Id))));
        Assert.False(await AuditRowsContainAsync(s.Tenant, "秘匿の確定SOAP"));
        AssertLogsDoNotContain("秘匿の確定SOAP", "架空　太郎");
        Assert.Equal(statusBefore, await StatusOfAsync(s.Clerk, encounterId));
        Assert.Equal(recordsBefore, await CountRecordsAsync(s.Tenant));
        Assert.Equal(versionsBefore, await CountVersionsAsync(s.Tenant));
        // 表示は記録の内容を変えない：4欄はそのまま。比較・判断の項目を足さない
        var row = Assert.Single(h["records"]!.AsArray())!;
        Assert.Equal("秘匿の確定SOAP", (string)row["subjective"]!);
        Assert.Equal(RowFields, row.AsObject().Select(kv => kv.Key).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    [Trait("Req", "REQ-702-2")]
    [Trait("Req", "REQ-704")]
    public async Task REQ702_2_patient_without_visit_today_needs_a_reason_403_without_content_200_with_reason_audited_and_400_for_bad_reason()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var (recordId, encounterId) = await FinalizedAsync(s, p.Id, "秘匿の過去SOAP");
        // 受付を30日前の受付にして、今日の受付のない患者にする（準備。管理者の接続）
        Assert.Equal(1L, await ScalarAdminAsync(
            "WITH u AS (UPDATE reception.encounter SET service_date = service_date - 30 WHERE id = @e RETURNING 1) SELECT count(*) FROM u", ("e", Guid.Parse(encounterId))));
        await EnableAccessReasonRequiredAsync(s.Tenant);
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-24", "架空 看護師", Role.Nurse);
        const string Target = "AND target_type = 'patient_record_history' AND target_id = @p AND patient_id = @p";
        async Task<long> CountAsync(string action, string outcome) => Convert.ToInt64(
            await ScalarAdminAsync(
                $"SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome = @o {Target}",
                ("t", s.Tenant.Id), ("a", action), ("o", outcome), ("p", Guid.Parse(p.Id))),
            System.Globalization.CultureInfo.InvariantCulture);
        var deniedBefore = await CountAsync("patient.viewed_without_appointment", "denied");
        var viewedBefore = await CountAsync("patient.viewed_without_appointment", "succeeded");
        var viewedWithVisitBefore = await CountAsync("patient.viewed", "succeeded");

        // (a) 理由なし：403 access-reason-required。本文に記録の中身がなく、拒否の記録が残る
        var noReason = await HistoryAsync(nurse, p.Id);
        var noReasonText = await noReason.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.Forbidden, noReason.StatusCode);
        Assert.Equal("urn:zero:problem:access-reason-required", (string)JsonNode.Parse(noReasonText)!["type"]!);
        Assert.DoesNotContain("秘匿の過去SOAP", noReasonText, StringComparison.Ordinal);
        Assert.DoesNotContain(recordId, noReasonText, StringComparison.Ordinal);
        Assert.Equal(deniedBefore + 1, await CountAsync("patient.viewed_without_appointment", "denied"));
        Assert.Equal(viewedBefore, await CountAsync("patient.viewed_without_appointment", "succeeded"));

        // (c) 不正な理由：400。中身は返らず、閲覧の成功の記録も増えない
        var bad = await HistoryAsync(nurse, p.Id, "?accessReason=curiosity");
        var badText = await bad.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.DoesNotContain("秘匿の過去SOAP", badText, StringComparison.Ordinal);
        Assert.Equal(viewedBefore, await CountAsync("patient.viewed_without_appointment", "succeeded"));

        // (b) 正しい理由つき：200。受付なしの閲覧として、理由と対象（過去の記録の一覧・その患者）が1件残る
        var ok = await HistoryOkAsync(nurse, p.Id, "?accessReason=result_followup");
        Assert.Equal([recordId], ok["records"]!.AsArray().Select(r => (string)r!["recordId"]!).ToArray());
        Assert.Equal(viewedBefore + 1, await CountAsync("patient.viewed_without_appointment", "succeeded"));
        Assert.Equal(viewedWithVisitBefore, await CountAsync("patient.viewed", "succeeded"));
        Assert.Equal(1L, await ScalarAdminAsync(
            $"SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'patient.viewed_without_appointment' AND outcome = 'succeeded' AND access_reason = 'result_followup' {Target}",
            ("t", s.Tenant.Id), ("p", Guid.Parse(p.Id))));
        Assert.False(await AuditRowsContainAsync(s.Tenant, "秘匿の過去SOAP"));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task unknown_or_other_tenants_patient_is_404_with_the_same_body()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pa = await RegisterOkAsync(a.Clerk, Person(1));
        var other = await HistoryAsync(b.Physician, pa.Id);
        var missing = await HistoryAsync(b.Physician, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(Ct), await other.Content.ReadAsStringAsync(Ct));
    }
}
