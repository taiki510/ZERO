using System.Net;
using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 登録の前の確かめの監査に患者の鍵を載せる形（#308、#326 の対策1。T-L1・T-L2・T-S2）の受入試験。実装より先に qa が書いた
/// （設計メモ docs/specs/fhir-read-api.md v0.3 の 3.6・8.2・9・12.1）。実装前なので Status=Pending。
/// 連携元の種類によらず同じ形なので、架空の連携元（fixture）で確かめる。
/// 設計メモが決めていなくて推測した点：L1 監査の target_id は care.source_patient_lookup の id そのもの（uuid）。
/// </summary>
[Trait("Issue", "308")]
[Trait("Status", "Pending")]
public sealed class Issue308SourcePatientLookupAcceptanceTests : CareTestBase
{
    private async Task<List<Dictionary<string, object?>>> LookupRowsAsync(Ctx c)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT id, patient_key_system, patient_key_value, looked_up_by, looked_up_at, result FROM care.source_patient_lookup WHERE tenant_id = @t ORDER BY looked_up_at, id", connection);
        command.Parameters.AddWithValue("t", c.Tenant.Id);
        var rows = new List<Dictionary<string, object?>>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }

        return rows;
    }

    private Task<object?> LookupAuditTargetAsync(Ctx c, string outcome) =>
        Db("SELECT target_id FROM audit.audit_entry WHERE tenant_id = @t AND action = 'care.source_patient_looked_up' AND outcome = @o AND target_type = 'care_source_patient_lookup'",
            ("t", c.Tenant.Id), ("o", outcome));

    private async Task<HttpResponseMessage> LookupAsync(Ctx c, string number) =>
        await (await As(c.NurseA)).PostAsync($"{Care}/source-patients/lookup", new JsonObject { ["patientKey"] = Key(number) });

    [Fact]
    [Trait("Req", "T-L1")]
    public async Task AC6_T_L1_lookup_writes_one_lookup_row_and_the_audit_targets_that_row()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"));

        Assert.Equal(HttpStatusCode.OK, (await LookupAsync(c, "P-0002")).StatusCode);
        var missing = await LookupAsync(c, "P-0099");
        Assert.True(missing.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound, $"見つからない患者の確かめが {(int)missing.StatusCode}");

        var rows = await LookupRowsAsync(c);
        Assert.Equal(2, rows.Count);
        Assert.Equal(PatientSystem, rows[0]["patient_key_system"]);
        Assert.Equal("P-0002", rows[0]["patient_key_value"]);
        Assert.Equal(c.NurseA.StaffId, rows[0]["looked_up_by"]);
        Assert.Equal("readable", rows[0]["result"]);
        Assert.Equal("P-0099", rows[1]["patient_key_value"]);
        Assert.Equal("not_found", rows[1]["result"]);
        var targets = await Count("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'care.source_patient_looked_up' AND target_type = 'care_source_patient_lookup' AND target_id = ANY(@ids)",
            ("t", c.Tenant.Id), ("ids", rows.Select(r => (Guid)r["id"]!).ToArray()));
        Assert.Equal(2, targets);
    }

    [Fact]
    [Trait("Req", "T-L1")]
    public async Task AC6_T_L1_unreadable_source_still_leaves_a_source_unavailable_row_and_a_failed_audit()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"));
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = false })).IsSuccessStatusCode);

        var response = await LookupAsync(c, "P-0002");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var row = Assert.Single(await LookupRowsAsync(c));
        Assert.Equal("source_unavailable", row["result"]);
        Assert.Equal(row["id"], await LookupAuditTargetAsync(c, "failed"));
    }

    [Fact]
    [Trait("Req", "T-L1")]
    public async Task AC6_T_L1_unconfigured_source_leaves_a_not_configured_row_and_a_failed_audit()
    {
        var c = await SetUpCareAsync(UnconfiguredTenantCode, "架空第三クリニック", "c");

        var response = await LookupAsync(c, "P-0002");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var row = Assert.Single(await LookupRowsAsync(c));
        Assert.Equal("not_configured", row["result"]);
        Assert.Equal(row["id"], await LookupAuditTargetAsync(c, "failed"));
    }

    [Fact]
    [Trait("Req", "T-L2")]
    public async Task AC6_T_L2_from_patient_number_to_audit_and_from_audit_to_patient_number_and_no_identity_stored()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002", name: "架空　照合ＴＬ２", birth: "1961-02-03"), PatientResource("pt-3", "P-0003"));
        Assert.Equal(HttpStatusCode.OK, (await LookupAsync(c, "P-0002")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LookupAsync(c, "P-0003")).StatusCode);

        // 患者番号 → 監査
        var fromKey = await Count("""
            SELECT count(*) FROM care.source_patient_lookup l JOIN audit.audit_entry e ON e.tenant_id = l.tenant_id AND e.target_type = 'care_source_patient_lookup' AND e.target_id = l.id
            WHERE l.tenant_id = @t AND l.patient_key_system = @s AND l.patient_key_value = 'P-0002' AND e.action = 'care.source_patient_looked_up'
            """, ("t", c.Tenant.Id), ("s", PatientSystem));
        Assert.Equal(1, fromKey);
        // 監査 → 患者番号
        var keys = new List<string>();
        await using (var connection = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("""
                SELECT l.patient_key_value FROM audit.audit_entry e JOIN care.source_patient_lookup l ON l.tenant_id = e.tenant_id AND l.id = e.target_id
                WHERE e.tenant_id = @t AND e.action = 'care.source_patient_looked_up' ORDER BY e.chain_seq
                """, connection);
            command.Parameters.AddWithValue("t", c.Tenant.Id);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct)) keys.Add(reader.GetString(0));
        }

        Assert.Equal(["P-0002", "P-0003"], keys);
        // 氏名・生年月日は表にも監査にも入らない。監査に患者番号の平文も入らない
        foreach (var text in new[] { "照合ＴＬ２", "1961-02-03", "P-0002" })
        {
            Assert.Equal(0, await Count("SELECT count(*) FROM audit.audit_entry e WHERE e.tenant_id = @t AND row_to_json(e)::text LIKE '%' || @s || '%'", ("t", c.Tenant.Id), ("s", text)));
        }

        foreach (var text in new[] { "照合ＴＬ２", "1961-02-03" })
        {
            Assert.Equal(0, await Count("SELECT count(*) FROM care.source_patient_lookup l WHERE l.tenant_id = @t AND row_to_json(l)::text LIKE '%' || @s || '%'", ("t", c.Tenant.Id), ("s", text)));
        }
    }

    [Fact]
    [Trait("Req", "T-S2")]
    public async Task AC6_T_S2_app_role_cannot_update_delete_or_truncate_lookup_rows()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"));
        Assert.Equal(HttpStatusCode.OK, (await LookupAsync(c, "P-0002")).StatusCode);

        foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
        {
            var has = (bool)(await Db("SELECT has_table_privilege('zero_app', 'care.source_patient_lookup', @p)", ("p", privilege)))!;
            Assert.False(has, $"zero_app が {privilege} を持つ");
        }

        Assert.True((bool)(await Db("SELECT has_table_privilege('zero_app', 'care.source_patient_lookup', 'INSERT')"))!);
        Assert.True((bool)(await Db("SELECT has_table_privilege('zero_app', 'care.source_patient_lookup', 'SELECT')"))!);
        Assert.False((bool)(await Db("SELECT has_any_column_privilege('zero_app', 'care.source_patient_lookup', 'UPDATE')"))!);
        Assert.True((bool)(await Db("SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'care.source_patient_lookup'::regclass"))!);
    }
}
