using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.TenantIsolation;
using static Zero.Api.Tests.CareSupport.EnrollmentSteps;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 台帳の登録の DB の守り（#557、docs/specs/care-enrollment.md 8.1〜8.3。EN-15）の受入試験。アプリの口を通らずに表へ書こうとしても、DB が守ること。
/// 拒まれた理由（SQLSTATE）まで照らす。不正な書き込みは、正しい組（対照）と1項目だけ違う形で試す。
/// 推測した点：主担当の履歴の UPDATE・DELETE を止めるトリガーの SQLSTATE は、care のほかのトリガーと同じく ZC で始まる（番号は決まっていない）。
/// confirmed_lookup_id の書き換えは、今の「誰の登録か」の守りと同じ ZC004（8.2 の「変更を拒む列に足す」）。
/// </summary>
[Trait("Issue", "557")]
[Trait("Req", "EN-15")]
[Trait("Status", "Pending")]
public sealed class Issue557DatabaseTests : Issue557ZeroTestBase
{
    private const string Unique = "23505";
    private const string ForeignKey = "23503";
    private const string Check = "23514";
    private const string Privilege = "42501";

    private async Task<string?> SqlStateAsync(string sql, bool asApp = false, params (string Name, object Value)[] parameters)
    {
        await using var connection = asApp ? await new IsolationDb(Root).OpenAppAsync() : new NpgsqlConnection(Root.Database.AdminConnectionString);
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }

    /// <summary>終えた登録を直に入れる（有効な登録の一意に当たらない形。確かめの行との組だけを試す）。</summary>
    private Task<string?> InsertEndedAsync(Clinic c, Registered patient, Guid lookup, Guid startedBy) => SqlStateAsync("""
        INSERT INTO care.enrollment (tenant_id, id, patient_key_system, patient_key_value, program, status, started_at, started_by, version, identity_birth_date,
                                     ended_at, ended_by, end_reason, confirmed_lookup_id)
        VALUES (@t, gen_random_uuid(), @s, @n, 'diabetes', 'ended', now(), @by, 2, DATE '1980-04-02', now(), @by, 'transferred', @l)
        """, false, ("t", c.Tenant.Id), ("s", PatientNumberSystem), ("n", patient.Number), ("by", startedBy), ("l", lookup));

    [Fact]
    [Trait("Hazard", "HZ-001")]
    public async Task EN15_db_refuses_an_enrollment_pointing_to_a_lookup_of_another_patient_staff_or_tenant_and_a_second_use()
    {
        var a = await ClinicAsync();
        var b = await ClinicAsync(TenantB, "架空第二クリニック", "b");
        var p = await RegisterPersonAsync(a.Clerk, "架空　太郎", "カクウ　タロウ", "1980-04-02");
        var q = await RegisterPersonAsync(a.Clerk, "試験　花子", "シケン　ハナコ", "1971-11-23", "female");
        var foreign = await RegisterPersonAsync(b.Clerk, "架空　太郎", "カクウ　タロウ", "1980-04-02");
        Assert.Equal(p.Number, foreign.Number);
        var ofP = IdOf(await UsableLookupAsync(a.Nurse, KeyOf(p)));
        var ofForeign = IdOf(await UsableLookupAsync(b.Nurse, KeyOf(foreign)));

        Assert.Equal(ForeignKey, await InsertEndedAsync(a, q, ofP, a.NurseStaff.StaffId)); // 別の患者
        Assert.Equal(ForeignKey, await InsertEndedAsync(a, p, ofP, a.PhysicianStaff.StaffId)); // 別の職員
        Assert.Equal(ForeignKey, await InsertEndedAsync(a, p, ofForeign, a.NurseStaff.StaffId)); // 別の医療機関（同じ番号）
        Assert.Equal(0, await EnrollmentsAsync(a));

        Assert.Null(await InsertEndedAsync(a, p, ofP, a.NurseStaff.StaffId)); // 対照：正しい組なら入る
        Assert.Equal(Unique, await InsertEndedAsync(a, p, ofP, a.NurseStaff.StaffId)); // 1つの確かめから登録は1つ
        Assert.Equal(1, await EnrollmentsAsync(a));
    }

    [Fact]
    [Trait("Hazard", "HZ-001")]
    public async Task EN15_db_refuses_to_change_or_clear_the_confirmed_lookup_of_an_enrollment()
    {
        var c = await ClinicAsync();
        var p = await RegisterPersonAsync(c.Clerk, "架空　太郎", "カクウ　タロウ", "1980-04-02");
        var id = await ConfirmAndEnrollAsync(c.Nurse, KeyOf(p));
        var another = IdOf(await UsableLookupAsync(c.Nurse, KeyOf(p))); // 同じ患者・同じ職員なので、外部キーでは止まらない
        var before = await EnrollmentColumnAsync(id, "confirmed_lookup_id");

        Assert.Equal("ZC004", await SqlStateAsync("UPDATE care.enrollment SET confirmed_lookup_id = @l WHERE id = @i", false, ("l", another), ("i", id)));
        Assert.Equal("ZC004", await SqlStateAsync("UPDATE care.enrollment SET confirmed_lookup_id = NULL WHERE id = @i", false, ("i", id)));

        Assert.Equal(before, await EnrollmentColumnAsync(id, "confirmed_lookup_id"));
        // 確かめの行は、登録が指している間は所有者でも消せない（NO ACTION）
        Assert.NotNull(await SqlStateAsync("DELETE FROM care.source_patient_lookup WHERE id = @l", false, ("l", Guid.Parse(before))));
    }

    [Fact]
    public async Task EN15_primary_staff_history_is_append_only_for_the_owner_and_for_the_app_role()
    {
        var c = await ClinicAsync();
        var p = await RegisterPersonAsync(c.Clerk, "架空　太郎", "カクウ　タロウ", "1980-04-02");
        var id = await ConfirmAndEnrollAsync(c.Nurse, KeyOf(p), c.NurseStaff.StaffId);
        var before = await PrimaryHistoryAsync(id);
        const string Table = "care.enrollment_primary_staff_change";

        foreach (var sql in new[] { $"UPDATE {Table} SET changed_at = changed_at WHERE enrollment_id = @e", $"DELETE FROM {Table} WHERE enrollment_id = @e" })
        {
            var state = await SqlStateAsync(sql, false, ("e", id));
            Assert.True(state?.StartsWith("ZC", StringComparison.Ordinal) == true, $"{sql.Split(' ')[0]} がトリガーで止まらない（{state ?? "通った"}）");
        }

        Assert.Equal(Privilege, await SqlStateAsync($"UPDATE {Table} SET changed_at = changed_at", true));
        Assert.Equal(Privilege, await SqlStateAsync($"DELETE FROM {Table}", true));
        Assert.Equal(Privilege, await SqlStateAsync($"TRUNCATE {Table}", true));
        Assert.False((bool)(await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app', '{Table}', 'UPDATE')"))!);
        Assert.True((bool)(await ScalarAdminAsync($"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = '{Table}'::regclass"))!);
        Assert.Equal(before, await PrimaryHistoryAsync(id));
        Assert.Equal([$"1|-|{c.NurseStaff.StaffId}|{c.NurseStaff.StaffId}"], before);
    }

    [Fact]
    public async Task EN15_db_checks_the_shape_of_primary_staff_history_rows()
    {
        var c = await ClinicAsync();
        var p = await RegisterPersonAsync(c.Clerk, "架空　太郎", "カクウ　タロウ", "1980-04-02");
        var id = await ConfirmAndEnrollAsync(c.Nurse, KeyOf(p));
        var (n, d) = (c.NurseStaff.StaffId, c.PhysicianStaff.StaffId);
        Task<string?> InsertAsync(int version, Guid? from, Guid? to, Guid? enrollment = null) => SqlStateAsync($"""
            INSERT INTO care.enrollment_primary_staff_change (id, tenant_id, enrollment_id, enrollment_version, from_staff_id, to_staff_id, changed_at, changed_by)
            VALUES (gen_random_uuid(), @t, @e, {version}, {Literal(from)}, {Literal(to)}, now(), @by)
            """, false, ("t", c.Tenant.Id), ("e", enrollment ?? id), ("by", n));

        Assert.Equal(Check, await InsertAsync(0, null, n)); // 版は1から
        Assert.Equal(Check, await InsertAsync(1, n, d)); // 版1に「前」はない
        Assert.Equal(Check, await InsertAsync(2, n, n)); // 変わらない変更
        Assert.Equal(Check, await InsertAsync(2, null, null));
        Assert.Equal(Unique, await InsertAsync(1, null, n)); // 同じ版の行は1つ
        Assert.Equal(ForeignKey, await InsertAsync(2, null, n, Guid.NewGuid())); // ない登録
        Assert.Null(await InsertAsync(2, null, n)); // 対照
    }

    private static string Literal(Guid? id) => id is { } value ? $"'{value:D}'" : "NULL";

    [Fact]
    public async Task EN15_db_refuses_negative_counts_and_counts_on_a_lookup_that_did_not_read_the_patient()
    {
        var c = await ClinicAsync();
        Task<string?> InsertAsync(string result, string counts) => SqlStateAsync($"""
            INSERT INTO care.source_patient_lookup (tenant_id, id, patient_key_system, patient_key_value, looked_up_by, looked_up_at, result,
                                                    same_kana_count, same_birth_date_count, same_kana_and_birth_date_count)
            VALUES (@t, gen_random_uuid(), @s, '101', @by, now(), '{result}', {counts})
            """, false, ("t", c.Tenant.Id), ("s", PatientNumberSystem), ("by", c.NurseStaff.StaffId));

        foreach (var counts in new[] { "-1, 0, 0", "0, -1, 0", "0, 0, -1" }) Assert.Equal(Check, await InsertAsync("readable", counts));
        foreach (var counts in new[] { "0, NULL, NULL", "NULL, 0, NULL", "NULL, NULL, 0" }) Assert.Equal(Check, await InsertAsync("not_found", counts));
        Assert.Null(await InsertAsync("readable", "2, NULL, 0"));
        Assert.Null(await InsertAsync("not_found", "NULL, NULL, NULL"));
    }

    /// <summary>履歴の表も、アプリの接続からは、いまの医療機関の行だけが見える（行単位のセキュリティ）。</summary>
    [Fact]
    public async Task EN15_app_role_without_a_tenant_sees_no_primary_staff_history()
    {
        var c = await ClinicAsync();
        await ConfirmAndEnrollAsync(c.Nurse, KeyOf(await RegisterPersonAsync(c.Clerk, "架空　太郎", "カクウ　タロウ", "1980-04-02")));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM care.enrollment_primary_staff_change"));

        await using var connection = await new IsolationDb(Root).OpenAppAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM care.enrollment_primary_staff_change", connection);
        long seen;
        try
        {
            seen = (long)(await command.ExecuteScalarAsync(Ct))!;
        }
        catch (PostgresException)
        {
            seen = 0; // 医療機関を決めていない接続の読みを、例外で止める形でもよい
        }

        Assert.Equal(0, seen);
    }
}
