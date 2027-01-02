using System.Net;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Access;

/// <summary>職員の門と患者番号の門が、5.3 の状態の表の行ごとに表のとおりになること（BR-24。docs/specs/db-backup-restore.md。#1643）。送信の門は分1b。</summary>
public sealed class Issue1643DoorStateTests : RecoveryTestBase
{
    private const string Here = "(SELECT c.system_identifier, d.oid FROM pg_control_system() c, pg_database d WHERE d.datname = current_database())";

    /// <summary>始めからの環境の記録を崩して、表の行の状態を作る。職員の門・患者番号の門の順に、開くかどうか。</summary>
    [Theory]
    [InlineData("created", true, true)] // initial、この回の tenant_origin が created
    [InlineData("imported", true, false)] // 同 imported：患者番号だけは、この回の確かめが要る
    [InlineData("no-record", false, false)] // 環境の記録が1行もない
    [InlineData("table-missing", false, false)] // 表がない
    [InlineData("unreadable", false, false)] // アプリが環境の記録を読めない
    [InlineData("origin-unreadable", false, false)] // アプリが tenant_origin を読めない
    [InlineData("pair-unreadable", false, false)] // 今の組（クラスタの識別子）を読めない
    [InlineData("another-cluster", false, false)] // 別のクラスタの行だけ
    [InlineData("another-database", false, false)] // 同じクラスタの、別の DB の行だけ
    [InlineData("not-written-here", false, false)] // 組は合うが、ここで書いた行でない
    [InlineData("no-origin", false, false)] // tenant_origin がない
    [InlineData("origin-of-another-round", false, false)] // 前の回の tenant_origin だけ
    [InlineData("origin-of-another-clinic", false, false)] // 別の医療機関の tenant_origin だけ
    [Trait("Issue", "1643")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Status", "Pending")]
    public async Task BR24_each_row_of_the_state_table_without_recovery_opens_or_closes_the_two_doors(string state, bool staff, bool patients)
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        await site.CreateClinicAsync("kakuu-44", "架空四四医院"); // 隣の医療機関。自分の行を持つ
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: true, patients: true, "崩す前");
        await site.StopAppAsync();

        await site.ForceAsync(state switch
        {
            "created" => "SELECT 1",
            "imported" => $"UPDATE tenancy.tenant_origin SET origin = 'imported' WHERE tenant_id = '{clinic.Tenant.Id}'",
            "no-record" => "DELETE FROM platform.environment_event",
            "table-missing" => "DROP TABLE platform.environment_event CASCADE",
            "unreadable" => "REVOKE ALL ON platform.environment_event FROM zero_app, PUBLIC",
            "origin-unreadable" => "REVOKE ALL ON tenancy.tenant_origin FROM zero_app, PUBLIC",
            "pair-unreadable" => "REVOKE EXECUTE ON FUNCTION pg_control_system() FROM zero_app, PUBLIC",
            "another-cluster" => $"UPDATE platform.environment_event e SET system_identifier = h.system_identifier + 1, written_xid = pg_current_xact_id()::xid FROM {Here} h",
            "another-database" => $"UPDATE platform.environment_event e SET database_oid = h.oid::bigint + 1, written_xid = pg_current_xact_id()::xid FROM {Here} h",
            "not-written-here" => "UPDATE platform.environment_event SET note = '写し'", // 書き直すと xmin が変わり、written_xid と合わなくなる（写しを流し込んだ行と同じ形）
            "no-origin" => $"DELETE FROM tenancy.tenant_origin WHERE tenant_id = '{clinic.Tenant.Id}'",
            "origin-of-another-round" => $"""
                INSERT INTO platform.environment_event (id, seq, system_identifier, database_oid, written_xid, kind, recorded_at)
                SELECT gen_random_uuid(), 2, h.system_identifier, h.oid, pg_current_xact_id()::xid, 'initial', now() FROM {Here} h
                """,
            "origin-of-another-clinic" => $"DELETE FROM tenancy.tenant_origin WHERE tenant_id = '{clinic.Tenant.Id}'",
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
        });

        await RecoveryDoors.AssertBothAsync(site, clinic, staff, patients, state);
        // 門の状態が分からないだけで、500 や「接続できない」にはしない（画面は「確かめが終わっていない」と言う）。
        var reply = await site.LoginAsync(clinic.Physician.User);
        Assert.Equal(staff ? HttpStatusCode.OK : HttpStatusCode.Forbidden, reply.Status);
    }

    [Theory]
    [InlineData("created")]
    [InlineData("no-origin")]
    [InlineData("no-record")]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR24_outside_a_recovery_the_two_opening_commands_refuse_and_write_nothing(string state)
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var highest = await RecoveryDoors.RegisterOkAsync(await site.LoginOkAsync(clinic.Clerk.User), 1);
        await site.StopAppAsync();
        if (state == "no-origin") await site.ForceAsync("DELETE FROM tenancy.tenant_origin");
        if (state == "no-record") await site.ForceAsync("DELETE FROM platform.environment_event");
        var before = await site.SnapshotAsync(clinic.Tenant);

        var (open, openSays) = await RecoveryOperator.OpenAsync(site, clinic.Tenant, RecoveryOperator.SomeT());
        var (confirm, confirmSays) = await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, highest);

        Assert.NotEqual(0, open);
        Assert.NotEqual(0, confirm);
        Assert.Equal(before, await site.SnapshotAsync(clinic.Tenant));
        if (state != "created")
        {
            // 先に --begin-recovery が要ることを、運用者に言う（5.3）
            Assert.Contains(RecoveryOperator.Begin, openSays, StringComparison.Ordinal);
            Assert.Contains(RecoveryOperator.Begin, confirmSays, StringComparison.Ordinal);
        }

        await RecoveryDoors.AssertBothAsync(site, clinic, staff: state == "created", patients: state == "created", state + "：断られた後");
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR24_in_a_recovery_each_clinic_opens_only_with_its_own_confirmation_and_the_two_doors_open_independently()
    {
        var site = await InitialSiteAsync();
        var first = await site.CreateClinicAsync();
        var second = await site.CreateClinicAsync("kakuu-44", "架空四四医院");
        var number = await RecoveryDoors.RegisterOkAsync(await site.LoginOkAsync(first.Clerk.User), 1);
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);

        // 患者番号は、職員の門より先に開けてよい（6.1 の6）
        await RecoveryOperator.ConfirmOkAsync(site, first.Tenant, number);
        await RecoveryDoors.AssertBothAsync(site, first, staff: false, patients: true, "患者番号だけを確かめた");
        await RecoveryDoors.AssertBothAsync(site, second, staff: false, patients: false, "隣の医療機関が患者番号を確かめた");

        await RecoveryOperator.RecoverAdminOkAsync(site, second.Admin);
        await RecoveryOperator.OpenOkAsync(site, second.Tenant, t);
        await RecoveryDoors.AssertBothAsync(site, second, staff: true, patients: false, "職員の門だけを開けた");
        await RecoveryDoors.AssertBothAsync(site, first, staff: false, patients: true, "隣の医療機関が職員の門を開けた");
    }
}
