using System.Net;
using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// #587 の実装で足した守りの試験（受入試験 <see cref="Issue587IdentityBirthDateAcceptanceTests"/> の外。#596 の臨床安全レビューの推奨1・2）。
/// 1. 本人の照らしに合わない作業を「対応済み（予約あり）」で閉じるのを、サーバーが 409 patient-identity-unconfirmed で止める。
///    鍵が別の人を指しているとき、6.5節の「予定の患者が作業の患者と同じ鍵の患者」の照らしは通ってしまい、別の人の予定を作業の患者の予約として結び付けるため。
///    設計メモ（care-followup.md 6.5・6.7）は決めていないので、実装で止める側に倒した（PR 本文の判断）。「その他」で閉じる道は残す。
/// 2. care.enrollment.identity_birth_date は、DB のトリガー（enrollment_guard）が書き換えを拒む（NULL から値への書き換えも）。
/// </summary>
[Trait("Issue", "587")]
public sealed class Issue587IdentityBirthDateImplementationTests : CareTestBase
{
    private const string Number = "P-0002";
    private const string GuardState = "ZC004";

    private async Task MakeLegacyAsync(Ctx c, string number) =>
        await Db("""
            BEGIN;
            SET LOCAL session_replication_role = replica;
            UPDATE care.enrollment SET identity_birth_date = NULL WHERE tenant_id=@t AND patient_key_value=@v AND status='active';
            COMMIT;
            """, ("t", c.Tenant.Id), ("v", number));

    private async Task<string?> SqlStateAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        try
        {
            await Db(sql, parameters);
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }

    /// <summary>連携元の同じ番号の患者（pt-2）に、今日より後の有効な予約を置く。照らしが合えば 6.5節の条件をすべて満たす予約。</summary>
    private async Task PutBookableAppointmentAsync(Ctx c, JsonObject patient) =>
        await PutSourceAsync(c, patient, AppointmentResource("ap-new", "pt-2", "booked", Today().AddDays(7)));

    private async Task AssertCloseWithAppointmentRejectedAsync(Ctx c, Guid taskId)
    {
        var version = await TaskVersionAsync(c, taskId);
        var response = await CloseAsync(c, taskId, Number, c.NurseA, "appointment_booked", appointmentRef: "APPT-ap-new");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.EndsWith("patient-identity-unconfirmed", await ProblemCodeAsync(response), StringComparison.Ordinal);
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(version, await TaskVersionAsync(c, taskId));
        Assert.Null(await Db("SELECT outcome_appointment_ref FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));

        // 「その他」で閉じる道は残す（6.5節。職員が連携元で確かめた後に閉じられる）
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, Number, c.NurseA, "other")).StatusCode);
    }

    [Fact]
    public async Task Close_with_appointment_is_rejected_when_source_patient_birth_date_differs_from_identity_birth_date()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var other = PatientResource("pt-2", Number, name: "別人　試験花子", birth: "1982-11-03");
        await PutBookableAppointmentAsync(c, other);
        await AssertCloseWithAppointmentRejectedAsync(c, taskId);
    }

    [Fact]
    public async Task Close_with_appointment_is_rejected_when_source_patient_has_no_birth_date()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var other = PatientResource("pt-2", Number, name: "別人　試験花子");
        other.Remove("birthDate");
        await PutBookableAppointmentAsync(c, other);
        await AssertCloseWithAppointmentRejectedAsync(c, taskId);
    }

    [Fact]
    public async Task Close_with_appointment_is_rejected_for_legacy_enrollment_without_identity_birth_date()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        await MakeLegacyAsync(c, Number);
        await PutBookableAppointmentAsync(c, PatientResource("pt-2", Number)); // 本人のままでも、確かめの記録がない
        await AssertCloseWithAppointmentRejectedAsync(c, taskId);
    }

    [Fact]
    public async Task Close_with_appointment_is_accepted_when_identity_matches()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        await PutBookableAppointmentAsync(c, PatientResource("pt-2", Number));
        var response = await CloseAsync(c, taskId, Number, c.NurseA, "appointment_booked", appointmentRef: "APPT-ap-new");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("APPT-ap-new", await Db("SELECT outcome_appointment_ref FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
    }

    [Fact]
    public async Task Db_refuses_to_rewrite_identity_birth_date_including_backfilling_a_legacy_enrollment()
    {
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        const string Where = "WHERE tenant_id=@t AND patient_key_value=@v AND status='active'";
        (string, object?)[] args = [("t", c.Tenant.Id), ("v", Number)];

        Assert.Equal(GuardState, await SqlStateAsync($"UPDATE care.enrollment SET identity_birth_date = DATE '1982-11-03' {Where}", args));
        Assert.Equal(GuardState, await SqlStateAsync($"UPDATE care.enrollment SET identity_birth_date = NULL {Where}", args));
        Assert.Equal(new DateOnly(1975, 6, 15), DateOnly.FromDateTime((DateTime)(await Db($"SELECT identity_birth_date::timestamp FROM care.enrollment {Where}", args))!));

        // 古い登録（NULL）へ遡って埋めることも拒む（tenant-export.md 17.2 の (3)）
        await MakeLegacyAsync(c, Number);
        Assert.Equal(GuardState, await SqlStateAsync($"UPDATE care.enrollment SET identity_birth_date = DATE '1975-06-15' {Where}", args));
        Assert.Null(await Db($"SELECT identity_birth_date FROM care.enrollment {Where}", args));

        // ほかの列の更新（抽出の状態・主担当・終える）は今までどおりできる
        Assert.Null(await SqlStateAsync($"UPDATE care.enrollment SET primary_staff_id = @s {Where}", [.. args, ("s", c.NurseB.StaffId)]));
    }
}
