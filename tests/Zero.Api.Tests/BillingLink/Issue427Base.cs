using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携：医師・診療科の対応表と、来院の送信に受付時刻・医師コードを足す（#427、リスクA。BL-1）の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた。設計メモ：docs/specs/billing-link-m3.md の 4.1・4.2・5節・6.1・7.1（M3B-01〜03）、ADR-0035 の決定4。危険事象：HZ-106・HZ-107。
/// 設計メモが API の本文の形まで決めていないので、次のように推測した（実装のときに食い違えば、設計メモか試験のどちらかを直す。PR 本文にも挙げた）：
/// (1) POST /api/billing/physician-links の本文は {staffId, receiptPhysicianCode, reason}、POST /api/billing/department-links は {departmentId, receiptDepartmentCode, reason}。
///     reason は最初の対応づけでは省く（あっても無視してよい）、付け替え（その職員・診療科にすでに対応がある）では必須（なければ 400）。成功は 200 か 201。
/// (2) GET の応答は {items:[{staffId, receiptPhysicianCode, …}]}、診療科は {items:[{departmentId, receiptDepartmentCode, …}]}（配列名は items。患者の一覧などと同じ形）。
/// (3) 検証の失敗の状態：符号の形が悪い・付け替えの理由がない＝400、符号がすでに別の職員・診療科に使われている＝409、有効な医師でない職員・実在しない診療科・別の医療機関の職員や診療科＝400・404・409・422 のどれか（設計メモは問題の種類まで決めていない）。
/// 試験は、レセコンの診療科の符号に ZERO の符号と違う値（糖尿病内科 03 → 07）を使い、送る値が「対応表の値」であって ZERO の符号でないことを確かめる。
/// 実装の PR で Status=Pending を外す。既存の #246 の試験（FinalizedVisitAsync で対応づけなしに送る）は、実装の PR で対応づけを足す形に直す必要がある（BL-1 の変更で 409 になるため）。
/// </summary>
public abstract class Issue427Base : BillingLinkTestBase
{
    protected const string PhysicianLinks = "/api/billing/physician-links";
    protected const string DepartmentLinks = "/api/billing/department-links";

    /// <summary>レセコンの医師コード（実在しない形の架空の値）。</summary>
    protected const string DoctorCode1 = "D0001";
    protected const string DoctorCode2 = "D0002";

    /// <summary>ZERO の糖尿病内科（符号 03）に対応づけるレセコンの診療科コード。ZERO の符号と違う値にしてある。</summary>
    protected const string DiabetesReceiptCode = "07";
    protected const string InternalReceiptCode = "01";

    protected static readonly HttpStatusCode[] ValidationRefusals =
        [HttpStatusCode.BadRequest, HttpStatusCode.NotFound, HttpStatusCode.Conflict, HttpStatusCode.UnprocessableEntity];

    protected async Task<(Browser Browser, TestStaff Staff)> AdminAsync(Setup s) =>
        await LoginStaffAsync(s.Tenant, "test-user-21", "架空 管理者", Role.Admin);

    // expectedReceiptCode（#1641）は、画面と同じく「送る直前の今のコード」を入れる。古い値を送る場面は Issue1641MappingTests が確かめる。
    protected async Task<HttpResponseMessage> PostPhysicianLinkAsync(Browser browser, Guid staffId, string? code, string? reason = null) =>
        await browser.PostAsync(PhysicianLinks, new JsonObject
        {
            ["staffId"] = staffId.ToString(),
            ["receiptPhysicianCode"] = code,
            ["reason"] = reason,
            ["expectedReceiptCode"] = await AdminValueAsync<string?>("SELECT receipt_physician_code FROM billing_link.physician_link_current WHERE staff_id = @k", ("k", staffId)),
        });

    protected async Task<HttpResponseMessage> PostDepartmentLinkAsync(Browser browser, Guid departmentId, string? code, string? reason = null) =>
        await browser.PostAsync(DepartmentLinks, new JsonObject
        {
            ["departmentId"] = departmentId.ToString(),
            ["receiptDepartmentCode"] = code,
            ["reason"] = reason,
            ["expectedReceiptCode"] = await AdminValueAsync<string?>("SELECT receipt_department_code FROM billing_link.department_link_current WHERE department_id = @k", ("k", departmentId)),
        });

    protected static async Task AssertLinkedAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"対応づけが {(int)response.StatusCode}: {text}");
    }

    protected async Task LinkPhysicianOkAsync(Browser admin, Guid staffId, string code = DoctorCode1, string? reason = null) =>
        await AssertLinkedAsync(await PostPhysicianLinkAsync(admin, staffId, code, reason));

    protected async Task LinkDepartmentOkAsync(Browser admin, Guid departmentId, string code, string? reason = null) =>
        await AssertLinkedAsync(await PostDepartmentLinkAsync(admin, departmentId, code, reason));

    /// <summary>担当医と、内科（01）・糖尿病内科（07）の対応を全部つける。</summary>
    protected async Task LinkAllAsync(Setup s, Browser admin, string doctorCode = DoctorCode1)
    {
        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, doctorCode);
        await LinkDepartmentOkAsync(admin, s.Internal, InternalReceiptCode);
        await LinkDepartmentOkAsync(admin, s.Diabetes, DiabetesReceiptCode);
    }

    protected static async Task<JsonArray> ItemsAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"一覧が {(int)response.StatusCode}: {text}");
        return (JsonNode.Parse(text)!["items"] as JsonArray) ?? throw new Xunit.Sdk.XunitException($"応答に items の配列がない（試験の推測 (2)）：{text}");
    }

    /// <summary>所有者（管理用）の接続で 1 つの値を読む。</summary>
    protected async Task<T> AdminValueAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = await command.ExecuteScalarAsync(Ct);
        return result is null or DBNull ? default! : (T)Convert.ChangeType(result, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    protected async Task AdminRunAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    protected Task<long> LinkRowsAsync(TestTenant tenant, string table) => CountAsync(table, tenant);

    /// <summary>対応表の4つの表の行数（追記の表と、いまの対応の表）。何も書かれていないことを確かめる。</summary>
    protected async Task<long[]> LinkCountsAsync(TestTenant tenant) =>
    [
        await CountAsync("physician_link", tenant), await CountAsync("physician_link_current", tenant),
        await CountAsync("department_link", tenant), await CountAsync("department_link_current", tenant),
    ];

    protected async Task<long> AuditCountAsync(TestTenant tenant, string action) => await CountAuditAsync(tenant, action, null);

    /// <summary>受付の受付時刻（accepted_at）の東京の時刻（秒まで）。期待値は DB の値から出す（時計に頼らない）。</summary>
    protected async Task<TimeOnly> AcceptedTimeTokyoAsync(string encounterId)
    {
        var text = (string)(await ScalarAdminAsync(
            "SELECT to_char(accepted_at AT TIME ZONE 'Asia/Tokyo', 'HH24:MI:SS') FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(encounterId))))!;
        return TimeOnly.ParseExact(text, "HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>模擬の相手が受け取った来院を、項目の名前と値（値の型の中身まで開いたもの。TimeOnly は HH:mm:ss）の辞書にして返す。</summary>
    protected IReadOnlyList<IReadOnlyDictionary<string, string>> ReceivedItems(Guid tenant)
    {
        var adapterType = BillingReflection.Find("IReceiptSystemAdapter");
        var adapter = InnerAdapter ?? Services.GetService(adapterType) ?? throw new Xunit.Sdk.XunitException("IReceiptSystemAdapter が登録されていない。");
        var method = adapter.GetType().GetMethod("Received", BindingFlags.Public | BindingFlags.Instance, null, [typeof(TenantId)], null)
            ?? throw new Xunit.Sdk.XunitException("MockReceiptSystem に Received(TenantId) がない（設計メモ 10.1）。");
        var items = ((System.Collections.IEnumerable)method.Invoke(adapter, [new TenantId(tenant)])!).Cast<object>();
        return items.Select(item => (IReadOnlyDictionary<string, string>)item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .Select(p => (p.Name, Value: p.GetValue(item) is TimeOnly t ? t.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) : BillingReflection.Flat(p.GetValue(item))))
            .Where(x => x.Value is not null)
            .ToDictionary(x => x.Name, x => x.Value!)).ToList();
    }

    protected async Task<IReadOnlyDictionary<string, object?>> SubmissionRowAsync(string encounterId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT visit_time::text AS visit_time, physician_code, physician_link_id, department_link_id, department_id, owner, department_code, attending_physician FROM billing_link.submission WHERE encounter_id = @e AND kind = 'visit_registration' AND generation = 1",
            connection);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct), "送信の行がない");
        var row = new Dictionary<string, object?>();
        for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        return row;
    }

    /// <summary>送信が 409 で断られ、台帳にも模擬の相手にも何も残らないこと（部品も呼ばれない）。</summary>
    protected async Task AssertNothingWrittenAsync(TestTenant tenant, Guid mockTenant)
    {
        Assert.Equal(0, await SubmissionsAsync(tenant));
        Assert.Equal(0, await AttemptsAsync(tenant));
        Assert.Equal(0, await ResultsAsync(tenant));
        Assert.Equal(0, Mock().ReceivedCount(mockTenant));
        Assert.Equal(0, Mock().PendingCalls(mockTenant));
    }
}
