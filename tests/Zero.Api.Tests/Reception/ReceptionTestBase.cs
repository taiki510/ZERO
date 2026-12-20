using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Patients;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 受付（#244、リスクA）の受入試験の共通部分。実装より先に qa が書いた（設計メモ docs/specs/visit-flow.md 5.1・6・7.1・8・9・11.1）。
/// モジュール Zero.Modules.Reception はまだないので、HTTP の形と DB の表（reception.*）だけを使う。
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す）：
/// 一覧の応答の配列名は items、1行の項目名は encounterId・status（符号）・patientId・patientNumber・name・nameKana・birthDate・age・sex・hasSameKana・
/// hasActiveIdentityLink（患者の検索の行と同じ名前）・acceptedAt・department{id,name}・attendingPhysician{staffId,displayName}・visitKind・billing{status,...}。
/// 受付1件の応答は同じ項目名（patientId・serviceDate・department{id,code,name}）。start-examination の応答は status・startedNow・startedBy{staffId,displayName}・startedAt。
/// 問題の本文の種類は urn:zero:problem:&lt;符号&gt;（visit-flow.md 7節）。診療科はテストの中で管理用の接続で入れる（--seed-dev-data の口は試験から使わない）。
/// </summary>
public abstract class ReceptionTestBase : PatientsTestBase
{
    protected const string Enc = "/api/encounters";

    protected sealed record Setup(TestTenant Tenant, Browser Clerk, Browser Physician, TestStaff PhysicianStaff, Guid Internal, Guid Diabetes, Guid ClerkStaffId);

    /// <summary>
    /// 受付の診療日はサーバーの「今日」（Asia/Tokyo）で決まる。受付を2つ作って記録を書き直す試験などが日本時間の0時をまたぐと、
    /// 診療日が食い違って 409 になる（#714。main の CI 50624930423、UTC 15:00:00 ちょうどに落ちた）。
    /// 0時の <see cref="MidnightGuardWindow"/> 前から0時までの間に準備へ入るときは、0時を過ぎるまで待つ（最長でも窓の長さ。実時計で見る。DB の now() も実時計）。
    /// </summary>
    private static readonly TimeSpan MidnightGuardWindow = TimeSpan.FromSeconds(90);

    protected static async Task WaitPastTokyoMidnightIfNearAsync()
    {
        var tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tokyo);
        var nextMidnight = new DateTimeOffset(now.Date.AddDays(1), now.Offset);
        var remaining = nextMidnight - now;
        if (remaining <= MidnightGuardWindow)
            await Task.Delay(remaining + TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
    }

    /// <summary>架空の医療機関に、診療科2つ（内科・糖尿病内科）、医事職員、医師を用意する。</summary>
    protected async Task<Setup> SetUpReceptionAsync(string code = "kakuu-01", string name = "架空第一クリニック")
    {
        await WaitPastTokyoMidnightIfNearAsync();
        var tenant = await CreateTenantAsync(code, name);
        var (clerk, clerkStaff) = await LoginStaffAsync(tenant, "test-user-01", "架空 事務一", Role.Clerk);
        var staff = await CreateStaffAsync(tenant, "test-user-11", "架空 医師一", Role.Physician);
        var physician = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await physician.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        var internalId = await SeedDepartmentAsync(tenant, "01", "内科", 1);
        var diabetesId = await SeedDepartmentAsync(tenant, "03", "糖尿病内科", 2);
        var setup = new Setup(tenant, clerk, physician, staff, internalId, diabetesId, clerkStaff.StaffId);
        await OnReceptionSetUpAsync(setup);
        return setup;
    }


    /// <summary>
    /// 会計連携の医師・診療科の対応表（#427）に、準備の医師（D0001）と内科・糖尿病内科（符号は ZERO と同じ 01・03）を入れる（来院の送信は対応がないと 409）。
    /// 試験の準備：所有者の接続で、対応の記録といまの対応を入れる（API の確かめは #427 の受入試験が持つ）。
    /// </summary>
    protected async Task LinkReceiptCodesForBillingAsync(Setup setup, Guid? linkedBy = null)
    {
        ArgumentNullException.ThrowIfNull(setup);
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            WITH p AS (
              INSERT INTO billing_link.physician_link (id, tenant_id, staff_id, receipt_physician_code, linked_by)
              VALUES (gen_random_uuid(), @t, @s, 'D0001', @by) RETURNING id, tenant_id, staff_id, receipt_physician_code),
            pc AS (
              INSERT INTO billing_link.physician_link_current (tenant_id, staff_id, link_id, receipt_physician_code)
              SELECT tenant_id, staff_id, id, receipt_physician_code FROM p),
            d AS (
              INSERT INTO billing_link.department_link (id, tenant_id, department_id, receipt_department_code, linked_by)
              VALUES (gen_random_uuid(), @t, @internal, '01', @by), (gen_random_uuid(), @t, @diabetes, '03', @by)
              RETURNING id, tenant_id, department_id, receipt_department_code)
            INSERT INTO billing_link.department_link_current (tenant_id, department_id, link_id, receipt_department_code)
            SELECT tenant_id, department_id, id, receipt_department_code FROM d
            """, connection);
        command.Parameters.AddWithValue("t", setup.Tenant.Id);
        command.Parameters.AddWithValue("s", setup.PhysicianStaff.StaffId);
        command.Parameters.AddWithValue("by", linkedBy ?? setup.ClerkStaffId); // 書き出し・取り込みの試験は、対応表の権限を持つ管理者にする（#433。取り込みが時点の権限を確かめる）
        command.Parameters.AddWithValue("internal", setup.Internal);
        command.Parameters.AddWithValue("diabetes", setup.Diabetes);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>準備の後に足すもの（会計連携の試験が、医師・診療科の対応表を入れるため。#427）。既定は何もしない。</summary>
    protected virtual Task OnReceptionSetUpAsync(Setup setup) => Task.CompletedTask;

    /// <summary>職員を作ってログインしたブラウザと、職員（StaffId を値で照らすため）を返す。</summary>
    protected async Task<(Browser Browser, TestStaff Staff)> LoginStaffAsync(TestTenant tenant, string userId, string displayName, params Role[] roles)
    {
        var staff = await CreateStaffAsync(tenant, userId, displayName, roles);
        var browser = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        return (browser, staff);
    }

    /// <summary>患者の年齢（満年齢）。サーバーの「今日」（Asia/Tokyo）で数える。</summary>
    protected static int AgeOn(DateOnly birth, DateOnly today) => today.Year - birth.Year - (today < birth.AddYears(today.Year - birth.Year) ? 1 : 0);

    /// <summary>
    /// サーバーの時計（試験のホストでは固定の FakeClock。DI の TimeProvider）の、東京の今日。
    /// 年齢は PatientBanner が TimeProvider から数えるので、期待値も実際の時計ではなくこちらから出す。
    /// DB の now() で決まる診療日（lastVisitDate）の期待値には使わない。
    /// </summary>
    protected DateOnly ServerClockTokyoToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);

    protected async Task<Guid> SeedDepartmentAsync(TestTenant tenant, string code, string name, int order, bool active = true)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "INSERT INTO reception.department (id, tenant_id, code, name, display_order, active) VALUES (@i, @t, @c, @n, @o, @a)", connection);
        command.Parameters.AddWithValue("i", id);
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("c", code);
        command.Parameters.AddWithValue("n", name);
        command.Parameters.AddWithValue("o", order);
        command.Parameters.AddWithValue("a", active);
        await command.ExecuteNonQueryAsync(Ct);
        return id;
    }

    protected static JsonObject CreateBody(string patientId, Setup s, Guid? department = null, string visitKind = "first",
        string? sameDayReason = null, bool acknowledged = false, Guid? requestId = null, Guid? physician = null) => new()
    {
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
        ["patientId"] = patientId,
        ["departmentId"] = (department ?? s.Internal).ToString(),
        ["attendingPhysician"] = (physician ?? s.PhysicianStaff.StaffId).ToString(),
        ["visitKind"] = visitKind,
        ["sameDayReason"] = sameDayReason,
        ["identityLinkAcknowledged"] = acknowledged,
    };

    protected static Task<HttpResponseMessage> CreateAsync(Browser browser, JsonObject body) => browser.PostAsync(Enc, body);

    protected static async Task<string> CreateOkAsync(Browser browser, JsonObject body)
    {
        var response = await CreateAsync(browser, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (string)(await JsonOf(response))!["encounterId"]!;
    }

    protected static async Task<JsonNode> GetEncounterAsync(Browser browser, string encounterId)
    {
        var response = await browser.GetAsync($"{Enc}/{encounterId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static async Task<JsonNode> ListAsync(Browser browser)
    {
        var response = await browser.GetAsync(Enc);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static JsonNode? RowOf(JsonNode list, string encounterId) =>
        list["items"]!.AsArray().FirstOrDefault(r => (string?)r!["encounterId"] == encounterId);

    protected static Task<HttpResponseMessage> StartAsync(Browser browser, string encounterId, string patientId) =>
        browser.PostAsync($"{Enc}/{encounterId}/start-examination", new JsonObject { ["patientId"] = patientId });

    protected static Task<HttpResponseMessage> CancelAsync(Browser browser, string encounterId, string patientId, string? reason) =>
        browser.PostAsync($"{Enc}/{encounterId}/cancel", new JsonObject { ["patientId"] = patientId, ["reason"] = reason });

    protected static async Task<string> ProblemTypeAsync(HttpResponseMessage response) => (string?)(await JsonOf(response))?["type"] ?? "";

    /// <summary>管理用の接続で1つの値を読む（行単位のセキュリティを越える）。</summary>
    protected async Task<object?> ScalarAdminAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = await command.ExecuteScalarAsync(Ct);
        return result is DBNull ? null : result;
    }

    protected async Task<long> CountEncountersAsync(TestTenant tenant) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", tenant.Id)), System.Globalization.CultureInfo.InvariantCulture);
}
