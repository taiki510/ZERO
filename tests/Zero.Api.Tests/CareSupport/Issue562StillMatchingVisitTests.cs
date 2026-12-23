using Npgsql;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 「閉じた後も」の受診中断の列を、別の医療機関・別の患者・前の登録の作業に向けることを、DB が拒む（#1019 の PR #1050 のセキュリティの推奨 R1）。
/// 検査漏れの列は Issue562DatabaseTests.LM7_db_… が同じ形で確かめる。実装者の試験。
/// </summary>
[Trait("Issue", "562")]
public sealed class Issue562StillMatchingVisitTests : Issue562Base
{
    [Fact]
    [Trait("Req", "LM-7")]
    [Trait("Hazard", "HZ-302")]
    [Trait("Hazard", "HZ-313")]
    public async Task Db_refuses_a_still_matching_missed_visit_mark_that_points_to_another_tenant_patient_or_enrollment()
    {
        var a = await SetUpCareAsync();
        var b = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        foreach (var x in new[] { a, b })
        {
            await UseC2Async(x, 42);
            await PutSourceAsync(x, PatientResource(Pt(1), No(1)), VisitResource("enc-1", 1, Today().AddDays(-50)), PatientResource(Pt(2), No(2)), VisitResource("enc-2", 2, Today().AddDays(-50)));
            await EnrollOkAsync(x, No(1));
            await EnrollOkAsync(x, No(2));
            await RunAsync(x);
        }

        async Task<Guid> OpenVisitAsync(Ctx x, int n) => (await OpenTaskOrNullAsync(x, n, VisitKind))!.Value;
        var previous = await OpenVisitAsync(a, 1);
        var otherPatient = await OpenVisitAsync(a, 2);
        var otherTenant = await OpenVisitAsync(b, 1);
        await CloseAndEndOkAsync(a, previous, 1);
        Clock.Advance(TimeSpan.FromSeconds(1));
        await EnrollOkAsync(a, No(1));
        await RunAsync(a);
        var own = await OpenVisitAsync(a, 1);
        await CloseOkAsync(a, own, 1);

        Assert.Null(await PointAsync(a, own)); // 対照：自分の登録の作業なら書ける
        foreach (var task in new[] { previous, otherPatient, otherTenant }) Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await PointAsync(a, task));
    }

    private async Task<string?> PointAsync(Ctx c, Guid task)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("UPDATE care.enrollment SET still_matching_closed_task_id = @k WHERE tenant_id = @t AND patient_key_value = @v AND status = 'active'", connection);
        command.Parameters.AddWithValue("k", task);
        command.Parameters.AddWithValue("t", c.Tenant.Id);
        command.Parameters.AddWithValue("v", No(1));
        try
        {
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }
}
