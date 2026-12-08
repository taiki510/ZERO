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
[Trait("Status", "Pending")]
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
    [Trait("Hazard", "HZ-108")]
    public async Task M3B13_the_list_records_a_view_for_each_zero_patient_shown_with_the_date_and_a_count_with_the_date_for_rows_without_a_patient()
    {
        var r = await ReadyAsync();
        // 監査の行の時刻の列（occurred_at）に日付が入っているので、今日ではなく過去の日で引き、日付が「見た日付」として残ることだけを見る（6.4.2：過去の日は引ける）
        var past = r.Today.AddDays(-3);
        var number1 = NewNumber();
        var p1 = await PatientAsync(r.S, 4, number1);
        _ = ReceiptSide(r.S.Tenant.Id, number1, past, p1.NameKana, p1.BirthDate, time: new TimeOnly(9, 30, 0));
        var number2 = NewNumber();
        var p2 = await PatientAsync(r.S, 2, number2);
        _ = ReceiptSide(r.S.Tenant.Id, number2, past, p2.NameKana, p2.BirthDate, time: new TimeOnly(10, 0, 0));
        _ = ReceiptSide(r.S.Tenant.Id, NewNumber(), past, "シケン　ミタイオウ", new DateOnly(1975, 5, 5), time: new TimeOnly(10, 30, 0)); // 対応のない行
        var notShown = await PatientAsync(r.S, 3, NewNumber()); // 一覧に出ない患者

        var before1 = await AuditRowsOfPatientAsync(r.S.Tenant, p1.PatientId);
        var before2 = await AuditRowsOfPatientAsync(r.S.Tenant, p2.PatientId);
        var before3 = await AuditRowsOfPatientAsync(r.S.Tenant, notShown.PatientId);
        var date = D(past);
        var withDateBefore = Convert.ToInt64(await ScalarAdminAsync(
            "SELECT count(*) FROM audit.audit_entry e WHERE e.tenant_id = @t AND row_to_json(e)::text LIKE '%' || @d || '%'", ("t", r.S.Tenant.Id), ("d", date)), System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(3, (await ReceiptItemsOkAsync(r.S.Clerk, past)).Count);

        Assert.True(await AuditRowsOfPatientAsync(r.S.Tenant, p1.PatientId) > before1, "示した ZERO の患者ごとに患者IDを閲覧の記録に残す");
        Assert.True(await AuditRowsOfPatientAsync(r.S.Tenant, p2.PatientId) > before2, "示した ZERO の患者ごとに患者IDを閲覧の記録に残す");
        Assert.Equal(before3, await AuditRowsOfPatientAsync(r.S.Tenant, notShown.PatientId));
        var withDateAfter = Convert.ToInt64(await ScalarAdminAsync(
            "SELECT count(*) FROM audit.audit_entry e WHERE e.tenant_id = @t AND row_to_json(e)::text LIKE '%' || @d || '%'", ("t", r.S.Tenant.Id), ("d", date)), System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(withDateAfter >= withDateBefore + 3, "患者ごとの2件と、対応のない行の件数の記録の1件に、見た日付が残る");
        // 監査の行に氏名カナ・生年月日・患者番号を写さない（患者IDで辿る）
        Assert.False(await AuditRowsContainAsync(r.S.Tenant, "ミタイオウ"));
    }
}