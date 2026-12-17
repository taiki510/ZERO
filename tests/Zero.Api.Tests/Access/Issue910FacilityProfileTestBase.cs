using System.Collections;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Patients;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 医療機関の届け出た情報（#910、M3-12a、リスクA）の受入試験の共通部分。実装より先に、実装者とは独立にテスト担当が書いた。
/// 根拠は docs/specs/prescription-slips.md の 3.10・5.1・5.7・8.2・9.1・9.2・13節、PS-27・PS-29、ADR-0056 の決定4。
///
/// 実装の型はまだないので、HTTP の API・DB の表（access.facility_profile_version）と、反射で探す公開の口（IFacilityProfileDirectory）だけを使う。
/// 実装の PR で型ができたら、反射の部分を直接の呼び出しに置き換えてよい（名前の合わせ込み）。中身（確かめること）は変えない。
///
/// 設計メモにない点で推測したもの（実装で食い違えば、設計メモか試験のどちらかを直す。PR 本文にも書いた）：
/// <list type="bullet">
/// <item>F1 GET /api/facility-profile の応答と POST の 201 の本文の項目名は決まっていない。値は、応答の JSON の文字列の値をすべて集めて照らす
///   （<see cref="StringValuesOf"/>。項目名に頼らない）。版の番号だけは、DB（access.facility_profile_version.version）から読む。</item>
/// <item>F2 問題の本文の type は、ほかのモジュールと同じ urn:zero:problem:&lt;符号&gt; の形（末尾が符号）。</item>
/// <item>F3 監査の対象の種類（target_type）は、ほかの種類と同じ snake_case で facility_profile_version、target_id は版の行の id。</item>
/// <item>F4 名称の前後の空白：「前後の空白を除いて1〜100文字」（5.7）を、空白だけの名称を拒む・101文字を拒むで確かめる。保存の形（前後の空白を落とすか）は照らさない。</item>
/// <item>F5 IFacilityProfileDirectory は DI に登録され、呼ぶ側が作業の単位（IUnitOfWork）を始めてから呼ぶ（ほかの公開の読みの口と同じ）。</item>
/// <item>F6 書き出しのファイルは access/facility_profile_version.ndjson、項目名は列名のキャメルケース（ほかの表と同じ形）。</item>
/// </list>
/// 架空のデータだけを使う（名称は「架空甲内科」「架空乙内科」、医療機関コードは実在の割り当てにならない値）。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "910")]
public abstract class Issue910FacilityProfileTestBase : PatientsTestBase
{
    protected const string ProfileApi = "/api/facility-profile";
    protected const string VersionsApi = "/api/facility-profile/versions";
    protected const string Table = "access.facility_profile_version";

    /// <summary>A・B の職員と、A の医療機関の各職種。</summary>
    protected sealed record World(
        TestTenant A, Browser AdminA, TestStaff AdminAStaff, Browser Physician, Browser Nurse, Browser Dietitian, Browser Clerk,
        TestTenant B, Browser AdminB, TestStaff AdminBStaff);

    /// <summary>
    /// 医療機関 A（管理者・医師・看護師・管理栄養士・医事職員）と B（管理者）を作る。医療機関の情報はまだ入れない。
    /// 管理者は管理者の職種だけ（設定の読み書きは管理者だけ。9.1）。
    /// </summary>
    protected async Task<World> WorldAsync()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (adminA, adminAStaff) = await LoginAsStaffAsync(a, "test-admin-01", "試験 管理者一", Role.Admin);
        var (physician, _) = await LoginAsStaffAsync(a, "test-user-11", "試験 医師一", Role.Physician);
        var (nurse, _) = await LoginAsStaffAsync(a, "test-user-21", "試験 看護一", Role.Nurse);
        var (dietitian, _) = await LoginAsStaffAsync(a, "test-user-31", "試験 栄養一", Role.Dietitian);
        var (clerk, _) = await LoginAsStaffAsync(a, "test-user-01", "試験 事務一", Role.Clerk);
        var b = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var (adminB, adminBStaff) = await LoginAsStaffAsync(b, "test-admin-02", "試験 管理者二", Role.Admin);
        return new World(a, adminA, adminAStaff, physician, nurse, dietitian, clerk, b, adminB, adminBStaff);
    }

    protected async Task<(Browser Browser, TestStaff Staff)> LoginAsStaffAsync(TestTenant tenant, string userId, string displayName, params Role[] roles)
    {
        var staff = await CreateStaffAsync(tenant, userId, displayName, roles);
        var browser = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        return (browser, staff);
    }

    /// <summary>届け出た情報の1つの版の値（API の本文の形。8.2）。</summary>
    protected sealed record Profile(string Name, string Address, string? Phone, string PrefectureCode, string InstitutionCode);

    /// <summary>医療機関 A の版 n の値。名称・所在地に「甲」と版の番号を山括弧で入れ、ほかの版・B の値と部分一致で重ならないようにする。</summary>
    protected static Profile ProfileA(int n) =>
        new($"架空甲内科〈{n}〉", $"架空県甲市架空町〈{n}〉番地", $"000-{1000 + n}-0001", "13", "0000001");

    /// <summary>医療機関 B の版 n の値（「乙」）。都道府県番号と医療機関コードも A と違う値にする。</summary>
    protected static Profile ProfileB(int n) =>
        new($"架空乙内科〈{n}〉", $"架空県乙市架空町〈{n}〉番地", $"000-{2000 + n}-0002", "27", "0000002");

    protected static JsonObject Body(Profile p, int expectedVersion, Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["expectedVersion"] = expectedVersion,
            ["name"] = p.Name,
            ["address"] = p.Address,
            ["prefectureCode"] = p.PrefectureCode,
            ["institutionCode"] = p.InstitutionCode,
        };
        if (p.Phone is not null) body["phone"] = p.Phone;
        return body;
    }

    protected static Task<HttpResponseMessage> RecordAsync(Browser browser, Profile p, int expectedVersion, Guid? requestId = null) =>
        browser.PostAsync(VersionsApi, Body(p, expectedVersion, requestId));

    protected static Task<HttpResponseMessage> RecordAsync(Browser browser, JsonObject body) => browser.PostAsync(VersionsApi, body);

    /// <summary>版を記録して 201 を確かめる。</summary>
    protected static async Task RecordOkAsync(Browser browser, Profile p, int expectedVersion, Guid? requestId = null)
    {
        var response = await RecordAsync(browser, p, expectedVersion, requestId);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"医療機関の情報の記録が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>GET /api/facility-profile の応答の文字列の値をすべて集めたもの（F1）。200 を確かめる。</summary>
    protected static async Task<string> CurrentTextAsync(Browser browser)
    {
        var response = await browser.GetAsync(ProfileApi);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"医療機関の情報の読みが {(int)response.StatusCode}");
        return StringValuesOf(await JsonOf(response));
    }

    /// <summary>JSON の文字列・数の値をすべて、改行で区切って集める（項目名は入れない。日本語が \uXXXX に書かれていても元の文字で比べられる）。</summary>
    protected static string StringValuesOf(JsonNode? node)
    {
        var values = new List<string>();
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var (_, v) in o) Walk(v);
                    break;
                case JsonArray a:
                    foreach (var v in a) Walk(v);
                    break;
                case JsonValue v:
                    values.Add(v.ToString());
                    break;
            }
        }

        Walk(node);
        return string.Join("\n", values);
    }

    /// <summary>その値の版の名称・所在地・電話・医療機関コードが、集めた文字にすべて現れる。</summary>
    protected static void AssertShows(string text, Profile p, string because)
    {
        Assert.True(text.Contains(p.Name, StringComparison.Ordinal), $"{because}：名称 {p.Name} が出ない");
        Assert.True(text.Contains(p.Address, StringComparison.Ordinal), $"{because}：所在地が出ない");
        if (p.Phone is not null) Assert.True(text.Contains(p.Phone, StringComparison.Ordinal), $"{because}：電話が出ない");
        Assert.True(text.Contains(p.PrefectureCode, StringComparison.Ordinal), $"{because}：都道府県番号が出ない");
        Assert.True(text.Contains(p.InstitutionCode, StringComparison.Ordinal), $"{because}：医療機関コードが出ない");
    }

    /// <summary>
    /// その値の版の名称・所在地・電話・医療機関コードが、集めた文字にどれも現れない。医療機関コード（7桁の数字）は、
    /// 行ごとに区切った値と完全一致で照らす（日付・ID の数字との部分一致で落ちないように。lessons「短い連番を部分一致で確かめない」）。
    /// </summary>
    protected static void AssertDoesNotShow(string text, Profile p, string because)
    {
        Assert.False(text.Contains(p.Name, StringComparison.Ordinal), $"{because}：名称 {p.Name} が出た");
        Assert.False(text.Contains(p.Address, StringComparison.Ordinal), $"{because}：所在地が出た");
        if (p.Phone is not null) Assert.False(text.Contains(p.Phone, StringComparison.Ordinal), $"{because}：電話が出た");
        Assert.DoesNotContain(p.InstitutionCode, text.Split('\n'));
    }

    protected static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{(int)status} {code} のはずが {(int)response.StatusCode}: {body}");
        var type = (string?)JsonNode.Parse(body)?["type"] ?? "";
        Assert.True(type.EndsWith(code, StringComparison.Ordinal), $"問題の符号が {code} でない：{type}");
    }

    /// <summary>管理用の接続（行単位のセキュリティを越える）で、その医療機関の版の行の数。</summary>
    protected Task<long> CountVersionsAsync(TestTenant tenant) =>
        CountAdminAsync($"SELECT count(*) FROM {Table} WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>管理用の接続（行単位のセキュリティを越える）で数を読む。</summary>
    protected async Task<long> CountAdminAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>管理用の接続で、その医療機関の版の行を、版の番号の順に、tenant_id を除く全部の列の文字列で読む（書き換わっていないことを比べる）。</summary>
    protected async Task<List<string>> VersionRowsAsync(TestTenant tenant)
    {
        var rows = new List<string>();
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT (to_jsonb(v) - 'tenant_id')::text FROM {Table} v WHERE tenant_id = @t ORDER BY version", connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) rows.Add(reader.GetString(0));
        return rows;
    }

    /// <summary>管理用の接続で、その医療機関の版 n の行の id。</summary>
    protected async Task<Guid> VersionIdAsync(TestTenant tenant, int version)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT id FROM {Table} WHERE tenant_id = @t AND version = @v", connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("v", version);
        return (Guid)(await command.ExecuteScalarAsync(Ct))!;
    }

    // ---- 公開の読みの口（IFacilityProfileDirectory。4.2）。型がまだないので反射で探す（実装の PR で直接の呼び出しにしてよい） ----

    protected static Type DirectoryType() =>
        typeof(AccessModule).Assembly.GetType("Zero.Modules.Access.IFacilityProfileDirectory")
        ?? throw new Xunit.Sdk.XunitException("Zero.Modules.Access.IFacilityProfileDirectory がない（設計メモ 4.2）。");

    /// <summary>
    /// 医療機関 tenant の文脈（ITenantContext と作業の単位。F5）で IFacilityProfileDirectory の口を呼び、戻り値を文字にする。
    /// null なら null を返す。値は、公開の性質を1段まで辿って ToString した文字を改行で集める（項目名・値の型に頼らない）。
    /// </summary>
    protected async Task<string?> CallDirectoryAsync(TestTenant tenant, string method, params object[] arguments)
    {
        var type = DirectoryType();
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        try
        {
            var directory = scope.ServiceProvider.GetRequiredService(type);
            var info = type.GetMethod(method) ?? throw new Xunit.Sdk.XunitException($"IFacilityProfileDirectory.{method} がない（設計メモ 4.2）。");
            var parameters = info.GetParameters();
            var args = new object?[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].ParameterType == typeof(CancellationToken)) args[i] = Ct;
                else if (arguments[i] is Guid id && parameters[i].ParameterType != typeof(Guid))
                    args[i] = Activator.CreateInstance(parameters[i].ParameterType, id); // FacilityProfileVersionId(Guid)
                else args[i] = arguments[i];
            }

            var task = (Task)info.Invoke(directory, args)!;
            await task;
            var result = task.GetType().GetProperty("Result")!.GetValue(task);
            return result is null ? null : TextOf(result);
        }
        finally
        {
            await unitOfWork.RollbackAsync(Ct);
        }
    }

    private static string TextOf(object value)
    {
        var values = new List<string>();
        foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0) continue;
            var v = property.GetValue(value);
            if (v is null) continue;
            values.Add(v.ToString() ?? "");
            if (v is string || v.GetType().IsPrimitive || v is IEnumerable) continue;
            foreach (var inner in v.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (inner.GetIndexParameters().Length > 0) continue;
                values.Add(inner.GetValue(v)?.ToString() ?? "");
            }
        }

        return string.Join("\n", values);
    }

    // ---- 実行用の接続（zero_app_login。表の所有者ではない）で、医療機関を設定して SQL を流す ----

    /// <summary>実行用の接続でトランザクションを始め、zero.tenant_id を設定して sql を流す。拒まれたら SQLSTATE を、通れば null を返す（取り消す）。</summary>
    protected async Task<string?> AppSqlStateAsync(Guid? tenant, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        if (tenant is { } t)
        {
            await using var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx);
            set.Parameters.AddWithValue("t", t.ToString());
            await set.ExecuteNonQueryAsync(Ct);
        }

        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            await tx.RollbackAsync(Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            return ex.SqlState;
        }
    }

    /// <summary>実行用の接続で、医療機関を設定して1つの値を読む。</summary>
    protected async Task<object?> AppScalarAsync(Guid? tenant, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        if (tenant is { } t)
        {
            await using var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx);
            set.Parameters.AddWithValue("t", t.ToString());
            await set.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new NpgsqlCommand(sql, connection, tx);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = await command.ExecuteScalarAsync(Ct);
        await tx.RollbackAsync(Ct);
        return result is DBNull ? null : result;
    }
}
