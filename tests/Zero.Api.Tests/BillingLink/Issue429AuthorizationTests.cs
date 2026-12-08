using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #429（BL-3）の受入試験：6.4 の3つの口の権限と、一覧の閲覧の記録（設計メモ 6.4・6.4.1、受入条件10、M3B-13。REQ-701・REQ-702）。
/// 一覧・結び付けは billing.operate、作る口は billing.operate と appointment.manage の両方（appointment.manage は Reception の公開の口の中で、
/// 認証済みの職員について確かめる）。403 は拒否の記録を残し、部品を呼ばず、何も書かない。
/// 「billing.operate を持ち appointment.manage を持たない職員」は REQ-701 の今の表にないので、職員の権限を読む公開の口（IStaffDirectory）を
/// 試験のホストで包んで作る（<see cref="Issue429Base.WithoutAppointmentManage"/>）。
/// 実装の PR で Status=Pending を外す。
/// </summary>
public sealed class Issue429AuthorizationTests : Issue429Base
{
    private sealed record Ready(Setup S, Person429 P, DateOnly Today, string EncounterId, string VisitRef);

    private async Task<Ready> ReadyAsync()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var e = await EncounterAsync(s, p.PatientId);
        var visitRef = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate);
        return new Ready(s, p, today, e, visitRef);
    }

    [Theory]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-108")]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task M3B13_staff_without_billing_operate_get_403_on_the_list_link_and_create_with_denials_recorded_and_nothing_shown_or_written(Role role)
    {
        var r = await ReadyAsync();
        var user = await LoginAsync(r.S.Tenant, "test-user-16", "架空 職員", role);
        var before = await WrittenAsync(r.S.Tenant);
        var denials = await DenialsAsync(r.S.Tenant, "billing.operate");
        FailVisitList(r.S.Tenant.Id, r.Today); // 部品を呼べば 503 になる。403 が先

        var list = await ListReceiptVisitsAsync(user, r.Today);
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.DoesNotContain(r.P.NameKana, await list.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await LinkVisitAsync(user, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateFromReceiptAsync(user, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef))).StatusCode);

        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
        Assert.Equal(denials + 3, await DenialsAsync(r.S.Tenant, "billing.operate"));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B13_a_staff_with_billing_operate_but_without_appointment_manage_gets_403_on_create_with_a_denial_and_no_encounter_link_or_adapter_call()
    {
        var r = await ReadyAsync();
        var (clerk2, staff2) = await LoginStaffAsync(r.S.Tenant, "test-user-17", "架空 事務二", Role.Clerk);
        WithoutAppointmentManage.Add(staff2.StaffId);
        var before = await WrittenAsync(r.S.Tenant);
        var denials = await DenialsAsync(r.S.Tenant, "appointment.manage");
        FailVisitList(r.S.Tenant.Id, r.Today); // 部品を呼べば 503。403 は部品の前

        var response = await CreateFromReceiptAsync(clerk2, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
        Assert.Equal(denials + 1, await DenialsAsync(r.S.Tenant, "appointment.manage"));

        // 同じ職員でも、一覧と結び付け（billing.operate だけが要る）は 403 にならない
        FailVisitList(r.S.Tenant.Id, r.Today, restore: true);
        Assert.Equal(HttpStatusCode.OK, (await ListReceiptVisitsAsync(clerk2, r.Today)).StatusCode);
        await AssertStatusAsync(await LinkVisitAsync(clerk2, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B13_the_appointment_manage_check_uses_the_signed_in_staff_not_a_staff_id_in_the_body()
    {
        // 本文に別の職員（appointment.manage を持つ医事職員）の ID を入れても、確かめは認証済みの職員について行う
        var r = await ReadyAsync();
        var (clerk2, staff2) = await LoginStaffAsync(r.S.Tenant, "test-user-17", "架空 事務二", Role.Clerk);
        WithoutAppointmentManage.Add(staff2.StaffId);
        var written = await WrittenAsync(r.S.Tenant);
        var body = CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef);
        body["staffId"] = r.S.ClerkStaffId.ToString();
        body["caller"] = r.S.ClerkStaffId.ToString();
        var response = await CreateFromReceiptAsync(clerk2, body);
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest, $"本文の職員で確かめを越えない：{(int)response.StatusCode}");
        Assert.Equal(0, await VisitLinksAsync(r.S.Tenant));
        Assert.Equal(written, await WrittenAsync(r.S.Tenant)); // 結び付けの前に受付だけ作る作りも落とす（6.4.1）
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task M3B13_unauthenticated_requests_are_401_and_posts_without_the_forgery_token_are_400()
    {
        var r = await ReadyAsync();
        var anonymous = NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await ListReceiptVisitsAsync(anonymous, r.Today)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LinkVisitAsync(anonymous, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateFromReceiptAsync(anonymous, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef))).StatusCode);

        var link = await r.S.Clerk.SendAsync(HttpMethod.Post, $"{Enc}/{r.EncounterId}/receipt-visit-link",
            new JsonObject { ["patientId"] = r.P.PatientId, ["serviceDate"] = D(r.Today), ["externalVisitRef"] = r.VisitRef, ["identityConfirmed"] = true }, withAntiforgery: false);
        Assert.Equal(HttpStatusCode.BadRequest, link.StatusCode);
        var create = await r.S.Clerk.SendAsync(HttpMethod.Post, CreateFromReceipt, CreateFromBody(r.S, r.P.PatientId, r.Today, r.VisitRef), withAntiforgery: false);
        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
        Assert.Equal(0, await VisitLinksAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task M3B13_the_list_records_a_view_for_each_zero_patient_shown_with_the_date_and_a_count_with_the_date_for_rows_without_a_patient()
    {
        var r = await ReadyAsync();
        // 見た日付と件数は監査の表に列を足さず、監査の記録の target_id が指す billing_link.receipt_visit_list_view の行に置く（設計メモ 4.1・6.4。#429 の【設計判断】）。
        // 見た時刻（監査の occurred_at）と取り違えないよう、今日ではなく過去の日で引く（6.4.2：過去の日は引ける）
        var past = r.Today.AddDays(-3);
        var number1 = NewNumber();
        var p1 = await PatientAsync(r.S, 4, number1);
        _ = ReceiptSide(r.S.Tenant.Id, number1, past, p1.NameKana, p1.BirthDate, time: new TimeOnly(9, 30, 0));
        var number2 = NewNumber();
        var p2 = await PatientAsync(r.S, 2, number2);
        _ = ReceiptSide(r.S.Tenant.Id, number2, past, p2.NameKana, p2.BirthDate, time: new TimeOnly(10, 0, 0));
        _ = ReceiptSide(r.S.Tenant.Id, NewNumber(), past, "シケン　ミタイオウ", new DateOnly(1975, 5, 5), time: new TimeOnly(10, 30, 0)); // 対応のない行
        var notShown = await PatientAsync(r.S, 3, NewNumber()); // 一覧に出ない患者
        var before3 = await AuditRowsOfPatientAsync(r.S.Tenant, notShown.PatientId);
        Assert.Equal(0L, await ViewRowsOfDateAsync(r.S.Tenant, past));

        Assert.Equal(3, (await ReceiptItemsOkAsync(r.S.Clerk, past)).Count);

        // 表の行：1回の一覧に1行。日付は要求の日付、示した患者は2人、対応のない行は1件、絞り込みなし
        Assert.Equal(1L, await ViewRowsOfDateAsync(r.S.Tenant, past));
        var view = (Guid)(await ScalarAdminAsync(
            "SELECT id FROM billing_link.receipt_visit_list_view WHERE tenant_id = @t AND service_date = @d", ("t", r.S.Tenant.Id), ("d", past)))!;
        await AssertViewRowAsync(r.S.Tenant, view, past, patientFilter: null, shown: 2, unmatched: 1);

        // 監査から表へ：患者ごとの記録と患者なしの記録が、どれも同じ行を指す
        Assert.Equal(1L, await ListedAuditsAsync(r.S.Tenant, view, p1.PatientId));
        Assert.Equal(1L, await ListedAuditsAsync(r.S.Tenant, view, p2.PatientId));
        Assert.Equal(1L, await ListedAuditsAsync(r.S.Tenant, view, patientId: null));
        Assert.Equal(3L, await ListedAuditsAsync(r.S.Tenant, view));
        Assert.Equal(before3, await AuditRowsOfPatientAsync(r.S.Tenant, notShown.PatientId));

        // 表から監査へ（逆の向き）：患者の記録の target_id で引いた表の行の日付が、要求の日付
        Assert.Equal(past, (DateOnly)(await ScalarAdminAsync("""
            SELECT v.service_date FROM audit.audit_entry e
            JOIN billing_link.receipt_visit_list_view v ON v.tenant_id = e.tenant_id AND v.id = e.target_id
            WHERE e.tenant_id = @t AND e.action = 'billing_link.receipt_visits_listed' AND e.target_type = 'receipt_visit_list_view' AND e.patient_id = @p
            """, ("t", r.S.Tenant.Id), ("p", Guid.Parse(p2.PatientId))))!);

        // 患者の絞り込み：示した行はその患者の行だけなので、示した患者は1人、対応のない行は0件。絞り込みの患者が残る
        var filtered = await r.S.Clerk.GetAsync($"{ReceiptVisits}?date={D(past)}&patientId={p1.PatientId}");
        Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
        Assert.Equal(2L, await ViewRowsOfDateAsync(r.S.Tenant, past));
        var filteredView = (Guid)(await ScalarAdminAsync(
            "SELECT id FROM billing_link.receipt_visit_list_view WHERE tenant_id = @t AND service_date = @d AND id <> @v", ("t", r.S.Tenant.Id), ("d", past), ("v", view)))!;
        await AssertViewRowAsync(r.S.Tenant, filteredView, past, patientFilter: Guid.Parse(p1.PatientId), shown: 1, unmatched: 0);
        Assert.Equal(1L, await ListedAuditsAsync(r.S.Tenant, filteredView, p1.PatientId));
        Assert.Equal(0L, await ListedAuditsAsync(r.S.Tenant, filteredView, p2.PatientId));
        Assert.Equal(1L, await ListedAuditsAsync(r.S.Tenant, filteredView, patientId: null));

        // 監査の行にも表の行にも、氏名カナ・生年月日・患者番号を写さない（患者IDで辿る）
        Assert.False(await AuditRowsContainAsync(r.S.Tenant, "ミタイオウ"));
        Assert.Equal(0L, Convert.ToInt64(await ScalarAdminAsync(
            "SELECT count(*) FROM billing_link.receipt_visit_list_view v WHERE v.tenant_id = @t AND (row_to_json(v)::text LIKE '%' || @n1 || '%' OR row_to_json(v)::text LIKE '%' || @n2 || '%')",
            ("t", r.S.Tenant.Id), ("n1", number1), ("n2", number2)), System.Globalization.CultureInfo.InvariantCulture));
    }

    private async Task<long> ViewRowsOfDateAsync(TestTenant tenant, DateOnly date) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM billing_link.receipt_visit_list_view WHERE tenant_id = @t AND service_date = @d",
            ("t", tenant.Id), ("d", date)), System.Globalization.CultureInfo.InvariantCulture);

    private async Task AssertViewRowAsync(TestTenant tenant, Guid view, DateOnly date, Guid? patientFilter, int shown, int unmatched)
    {
        Assert.Equal(date, (DateOnly)(await ScalarAdminAsync("SELECT service_date FROM billing_link.receipt_visit_list_view WHERE tenant_id = @t AND id = @v", ("t", tenant.Id), ("v", view)))!);
        var filter = await ScalarAdminAsync("SELECT patient_filter_id FROM billing_link.receipt_visit_list_view WHERE tenant_id = @t AND id = @v", ("t", tenant.Id), ("v", view));
        Assert.Equal(patientFilter, filter is DBNull or null ? null : (Guid?)(Guid)filter);
        Assert.Equal(shown, (int)(await ScalarAdminAsync("SELECT shown_patient_count FROM billing_link.receipt_visit_list_view WHERE tenant_id = @t AND id = @v", ("t", tenant.Id), ("v", view)))!);
        Assert.Equal(unmatched, (int)(await ScalarAdminAsync("SELECT unmatched_row_count FROM billing_link.receipt_visit_list_view WHERE tenant_id = @t AND id = @v", ("t", tenant.Id), ("v", view)))!);
    }

    private async Task<long> ListedAuditsAsync(TestTenant tenant, Guid view) =>
        Convert.ToInt64(await ScalarAdminAsync("""
            SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'billing_link.receipt_visits_listed'
              AND target_type = 'receipt_visit_list_view' AND target_id = @v
            """, ("t", tenant.Id), ("v", view)), System.Globalization.CultureInfo.InvariantCulture);

    private async Task<long> ListedAuditsAsync(TestTenant tenant, Guid view, string? patientId) =>
        Convert.ToInt64(patientId is null
            ? await ScalarAdminAsync("""
                SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'billing_link.receipt_visits_listed'
                  AND target_type = 'receipt_visit_list_view' AND target_id = @v AND patient_id IS NULL
                """, ("t", tenant.Id), ("v", view))
            : await ScalarAdminAsync("""
                SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'billing_link.receipt_visits_listed'
                  AND target_type = 'receipt_visit_list_view' AND target_id = @v AND patient_id = @p
                """, ("t", tenant.Id), ("v", view), ("p", Guid.Parse(patientId))), System.Globalization.CultureInfo.InvariantCulture);
}
