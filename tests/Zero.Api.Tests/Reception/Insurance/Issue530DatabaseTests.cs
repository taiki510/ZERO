using Npgsql;

namespace Zero.Api.Tests.Reception.Insurance;

/// <summary>
/// 受付の保険の選択・資格確認の3つの表（#530、リスクA。設計メモ 5節・11.1節）の、DB での守りの受入試験。実装より先に qa が書いた。
/// 実行用の接続（zero_app_login）で UPDATE・DELETE・TRUNCATE が拒まれること、所有者の接続でも CHECK・外部キーが拒むことを確かめる。
/// 性格の一覧（DatabasePrivilegeRules）への3つの表の追加は関門のファイルの変更で、実装の PR で行う（このPRでは触れない）。
/// </summary>
[Trait("Issue", "530")]
[Trait("Status", "Pending")]
public sealed class Issue530DatabaseTests : Issue530Base
{
    private async Task<(Ctx C, Guid SelectionId)> WithSelectionAsync()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var j = await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId));
        await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId));
        return (c, Guid.Parse((string)j["selectionId"]!));
    }

    [Theory]
    [Trait("Req", "REQ-703")]
    [InlineData("reception.encounter_insurance_selection")]
    [InlineData("reception.encounter_insurance_selection_member")]
    [InlineData("reception.encounter_eligibility_check")]
    public async Task Issue530_実行用の接続には3つの表のSELECTとINSERTだけがありUPDATEとDELETEとTRUNCATEがない(string table)
    {
        _ = await WithSelectionAsync();
        Assert.Equal(true, await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', '{table}', 'SELECT')"));
        Assert.Equal(true, await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', '{table}', 'INSERT')"));
        foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
            Assert.Equal(false, await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', '{table}', '{privilege}')"));
        Assert.Equal(false, await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app', '{table}', 'UPDATE')"));
    }

    [Theory]
    [Trait("Req", "REQ-703")]
    [InlineData("reception.encounter_insurance_selection")]
    [InlineData("reception.encounter_insurance_selection_member")]
    [InlineData("reception.encounter_eligibility_check")]
    public async Task Issue530_3つの表は行単位のセキュリティで医療機関ごとに分かれている(string table)
    {
        _ = await WithSelectionAsync();
        Assert.Equal(true, await ScalarAdminAsync($"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = '{table}'::regclass"));
        Assert.NotEqual(0L, await CountAsync($"SELECT count(*) FROM pg_policies WHERE schemaname || '.' || tablename = '{table}'"));
    }

    [Theory]
    [Trait("Req", "REQ-104-1")]
    [InlineData("verified-null-method", "'verified', NULL, gen_random_uuid(), 'medical'", "23514")]
    [InlineData("verified-null-insurance", "'verified', 'insurance_card', NULL, 'medical'", "23514")]
    [InlineData("target-null", "'not_verified', NULL, NULL, NULL", "23502")]
    [InlineData("target-unknown", "'not_verified', NULL, NULL, 'other'", "23514")]
    [InlineData("unknown-method", "'not_verified', 'fax', NULL, 'medical'", "23514")]
    [InlineData("unknown-outcome", "'maybe', NULL, NULL, 'medical'", "23514")]
    public async Task Issue530_資格確認の行のCHECKがNULLや知らない値を拒む(string label, string values, string sqlState)
    {
        var (c, _) = await WithSelectionAsync();
        var ex = await InsertCheckAsync(c, values, c.PatientId, 99);
        Assert.True(ex?.SqlState == sqlState, $"{label}: 期待 {sqlState}、実際 {ex?.SqlState ?? "拒まれなかった"}");
    }

    [Fact]
    [Trait("Req", "REQ-104-1")]
    public async Task Issue530_確認できなかった行からPatientsの確かめの記録を指すことは拒まれる()
    {
        var (c, _) = await WithSelectionAsync();
        var ex = await InsertCheckAsync(c, "'not_verified', NULL, NULL, 'medical'", c.PatientId, 99, verificationId: Guid.NewGuid());
        Assert.Equal("23514", ex?.SqlState);
    }

    [Fact]
    [Trait("Hazard", "HZ-143")]
    public async Task Issue530_受付の患者と違う患者の行は複合の外部キーで拒まれる()
    {
        var (c, selectionId) = await WithSelectionAsync();
        var (other, _) = await AddPatientWithEncounterAsync(c, 2);
        var check = await InsertCheckAsync(c, "'not_verified', NULL, NULL, 'medical'", other, 99);
        Assert.Equal("23503", check?.SqlState);
        var selection = await AdminExecAsync("""
            INSERT INTO reception.encounter_insurance_selection (id, tenant_id, encounter_id, patient_id, sequence, prev_sequence, request_id, selected_by)
            VALUES (gen_random_uuid(), @t, @e, @p, 2, 1, gen_random_uuid(), @s)
            """, ("t", c.S.Tenant.Id), ("e", Guid.Parse(c.EncounterId)), ("p", Guid.Parse(other)), ("s", c.S.ClerkStaffId));
        Assert.Equal("23503", selection?.SqlState);
        Assert.NotEqual(Guid.Empty, selectionId);
    }

    [Theory]
    [Trait("Req", "REQ-103-3")]
    [InlineData("0-public", 0, "public_expense", "23514")]
    [InlineData("1-medical", 1, "medical", "23514")]
    [InlineData("5-public", 5, "public_expense", "23514")]
    [InlineData("unknown-kind", 1, "other", "23514")]
    public async Task Issue530_選択の中身の位置と種類のCHECK(string label, int position, string kind, string sqlState)
    {
        var (c, selectionId) = await WithSelectionAsync();
        var ex = await AdminExecAsync("""
            INSERT INTO reception.encounter_insurance_selection_member (tenant_id, selection_id, patient_id, position, kind, insurance_id, insurance_version_id)
            VALUES (@t, @s, @p, @pos, @k, gen_random_uuid(), gen_random_uuid())
            """, ("t", c.S.Tenant.Id), ("s", selectionId), ("p", Guid.Parse(c.PatientId)), ("pos", (short)position), ("k", kind));
        Assert.True(ex?.SqlState == sqlState, $"{label}: 期待 {sqlState}、実際 {ex?.SqlState ?? "拒まれなかった"}");
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_選択のつながりは前の番号から1つずつで同じ受付の同じ番号を2回入れられない()
    {
        var (c, _) = await WithSelectionAsync();
        static string Insert(int sequence, string prev) => $"""
            INSERT INTO reception.encounter_insurance_selection (id, tenant_id, encounter_id, patient_id, sequence, prev_sequence, request_id, selected_by)
            VALUES (gen_random_uuid(), @t, @e, @p, {sequence}, {prev}, gen_random_uuid(), @s)
            """;
        (string, object)[] ps = [("t", c.S.Tenant.Id), ("e", Guid.Parse(c.EncounterId)), ("p", Guid.Parse(c.PatientId)), ("s", c.S.ClerkStaffId)];
        Assert.Equal("23505", (await AdminExecAsync(Insert(1, "NULL"), ps))?.SqlState); // 同じ番号
        Assert.Equal("23514", (await AdminExecAsync(Insert(3, "1"), ps))?.SqlState); // 前の番号が連続でない
        Assert.Equal("23514", (await AdminExecAsync(Insert(2, "NULL"), ps))?.SqlState); // 2件目で前がない
    }

    private async Task<PostgresException?> InsertCheckAsync(Ctx c, string outcomeMethodInsuranceKind, string patientId, int sequence, Guid? verificationId = null)
    {
        var sql = $"""
            INSERT INTO reception.encounter_eligibility_check (id, tenant_id, encounter_id, patient_id, sequence, outcome, method, insurance_id, target_kind, patient_verification_id, request_id, checked_by)
            VALUES (gen_random_uuid(), @t, @e, @p, {sequence}, {outcomeMethodInsuranceKind}, {(verificationId is null ? "NULL" : "@v")}, gen_random_uuid(), @s)
            """;
        return verificationId is null
            ? await AdminExecAsync(sql, ("t", c.S.Tenant.Id), ("e", Guid.Parse(c.EncounterId)), ("p", Guid.Parse(patientId)), ("s", c.S.ClerkStaffId))
            : await AdminExecAsync(sql, ("t", c.S.Tenant.Id), ("e", Guid.Parse(c.EncounterId)), ("p", Guid.Parse(patientId)), ("s", c.S.ClerkStaffId), ("v", verificationId.Value));
    }

    private Task<PostgresException?> AdminExecAsync(string sql, params (string Name, object Value)[] parameters) => AdminRunAsync(sql, parameters);

    private async Task<PostgresException?> AdminRunAsync(string sql, (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            return ex;
        }
    }
}
