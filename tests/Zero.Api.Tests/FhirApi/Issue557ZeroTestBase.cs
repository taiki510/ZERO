using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.CareSupport;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 台帳の登録と、登録の前の患者の確かめ（#557、リスクA）の受入試験のうち、連携元を本体（種類 zero）にして確かめるものの共通部分。
/// 患者は本体の登録の API、訂正は本体の訂正の API で作る（似た患者の数・確かめの後の訂正を、使う形のまま確かめるため）。
/// 実装より先に、実装者とは独立に qa が書いた（設計メモ docs/specs/care-enrollment.md v0.4、ADR-0062）。推測した点は Issue557Support.cs の頭。
/// 架空のデータだけを使う。
/// </summary>
public abstract class Issue557ZeroTestBase : Issue417BatchTestBase
{
    protected const string TenantA = "kakuu-01";
    protected const string TenantB = "kakuu-02";

    protected Issue557Hooks Hooks { get; } = new();

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting($"CareSupport:Sources:{TenantA}:Kind", "zero");
        builder.UseSetting($"CareSupport:Sources:{TenantB}:Kind", "zero");
        Hooks.Install(builder);
    }

    protected sealed record Clinic(TestTenant Tenant, Browser Clerk, Browser Nurse, TestStaff NurseStaff, Browser Physician, TestStaff PhysicianStaff);

    protected async Task<Clinic> ClinicAsync(string code = TenantA, string name = "架空第一クリニック", string prefix = "a")
    {
        var tenant = await CreateTenantAsync(code, name);
        var (clerk, _) = await LoginStaffAsync(tenant, $"test-{prefix}-clerk", "試験 事務", Role.Clerk);
        var (nurse, nurseStaff) = await LoginStaffAsync(tenant, $"test-{prefix}-nurse", "試験 看護師", Role.Nurse);
        var (physician, physicianStaff) = await LoginStaffAsync(tenant, $"test-{prefix}-physician", "試験 医師", Role.Physician);
        return new Clinic(tenant, clerk, nurse, nurseStaff, physician, physicianStaff);
    }

    protected static JsonObject PersonOf(string name, string kana, string birth, string sex = "male") => new()
    {
        ["name"] = name, ["nameKana"] = kana, ["birthDate"] = birth, ["sex"] = sex,
        ["postalCode"] = null, ["address"] = null, ["phone"] = null, ["duplicateDecision"] = null,
    };

    /// <summary>患者を登録する。似た患者の候補が出たら、見せられた候補の全員とは別の人として登録する。</summary>
    protected static async Task<Registered> RegisterPersonAsync(Browser clerk, string name, string kana, string birth, string sex = "male")
    {
        var response = await RegisterAsync(clerk, PersonOf(name, kana, birth, sex));
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var candidates = (await JsonOf(response))!["candidates"]!.AsArray().Select(c => (string)c!["patientId"]!).ToArray();
            return await RegisterOkAsync(clerk, PersonOf(name, kana, birth, sex), Decision(candidates));
        }

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = (await JsonOf(response))!;
        return new Registered((string)json["patientId"]!, (string)json["patientNumber"]!);
    }

    /// <summary>基本情報を訂正する（1項目だけ）。</summary>
    protected static async Task CorrectFieldAsync(Browser clerk, Registered p, string field, string value)
    {
        var opened = await OpenAsync(clerk, p.Id);
        var response = await CorrectAsync(clerk, p.Id, opened,
            name: field == "name" ? value : null, nameKana: field == "nameKana" ? value : null,
            birthDate: field == "birthDate" ? value : null, sex: field == "sex" ? value : null, reason: "試験の訂正（架空）");
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{field} の訂正が {(int)response.StatusCode}");
    }

    protected static JsonObject KeyOf(Registered p) => EnrollmentSteps.SourceKey(PatientNumberSystem, p.Number);

    /// <summary>画面の表示と同じく、7桁まで0で埋めた患者番号。</summary>
    protected static string Padded(Registered p)
    {
        var padded = p.Number.PadLeft(7, '0');
        Assert.NotEqual(p.Number, padded);
        return padded;
    }

    // ---- DB（管理用の接続） ----

    protected Task<long> EnrollmentsAsync(Clinic c, string? number = null, string? status = null) => CountAsync(
        "SELECT count(*) FROM care.enrollment WHERE tenant_id = @t AND (@n = '' OR patient_key_value = @n) AND (@s = '' OR status = @s)",
        ("t", c.Tenant.Id), ("n", number ?? ""), ("s", status ?? ""));

    /// <summary>拒んだ記録（care.patient_mismatch_rejected）の数。target を渡すと、その確かめの行を指すものだけ（E1・E2）。</summary>
    protected Task<long> RejectionsAsync(Clinic c, Guid? target = null) => CountAsync("""
        SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'care.patient_mismatch_rejected' AND outcome = 'denied'
          AND (@any OR (target_type = 'care_source_patient_lookup' AND target_id = @i))
        """, ("t", c.Tenant.Id), ("any", target is null), ("i", target ?? Guid.Empty));

    protected async Task<string> LookupColumnAsync(Guid lookup, string column) =>
        (string?)await ScalarAdminAsync($"SELECT coalesce({column}::text, '(null)') FROM care.source_patient_lookup WHERE id = @i", ("i", lookup)) ?? "(行なし)";

    protected async Task<string> EnrollmentColumnAsync(Guid enrollment, string column) =>
        (string?)await ScalarAdminAsync($"SELECT coalesce({column}::text, '(null)') FROM care.enrollment WHERE id = @i", ("i", enrollment)) ?? "(行なし)";

    /// <summary>確かめの行の時刻を過去にする（期限は DB の時計で比べるので、試験の時計では進められない。6.2 の5）。追記だけの守りは、この接続だけで止める。</summary>
    protected Task AgeLookupAsync(Guid lookup, TimeSpan age) => AdminBatchAsync($"""
        BEGIN;
        SET LOCAL session_replication_role = replica;
        UPDATE care.source_patient_lookup SET looked_up_at = now() - interval '{((int)age.TotalSeconds).ToString(CultureInfo.InvariantCulture)} seconds' WHERE id = '{lookup:D}';
        COMMIT;
        """);

    protected async Task AdminBatchAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>主担当の変更の行（版の順に「版|前|後|変えた職員」）。</summary>
    protected async Task<List<string>> PrimaryHistoryAsync(Guid enrollment)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT enrollment_version || '|' || coalesce(from_staff_id::text, '-') || '|' || coalesce(to_staff_id::text, '-') || '|' || changed_by
            FROM care.enrollment_primary_staff_change WHERE enrollment_id = @e ORDER BY enrollment_version
            """, connection);
        command.Parameters.AddWithValue("e", enrollment);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) rows.Add(reader.GetString(0));
        return rows;
    }

    protected async Task<HttpResponseMessage> EndAsync(Clinic c, Registered p, Guid enrollment, string reason = "transferred", string? note = null, Browser? by = null) =>
        await (by ?? c.Nurse).PostAsync($"/api/care/enrollments/{enrollment:D}/end", new JsonObject
        {
            ["patientKey"] = KeyOf(p), ["expectedVersion"] = int.Parse(await EnrollmentColumnAsync(enrollment, "version"), CultureInfo.InvariantCulture),
            ["reason"] = reason, ["note"] = note,
        });

    protected async Task EndOkAsync(Clinic c, Registered p, Guid enrollment) =>
        Assert.Equal(HttpStatusCode.OK, (await EndAsync(c, p, enrollment)).StatusCode);
}
