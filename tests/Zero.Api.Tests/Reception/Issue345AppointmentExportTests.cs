using Zero.Api.Tests.TenantExport;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 予約の表の書き出しと取り込み（docs/specs/appointments.md v0.5 の 5.3、11.1 の T-1 の最後。#345、リスクA）の受入試験。実装より先に qa が書いた。
/// 場面は TenantExportTestBase.SeedScenarioAsync（#345 で予約を足した：変更した予約済み・取り消し・来院せず・戻した予約）。
/// 設計メモが決めていなくて推測した点：ファイルの名前（reception/appointment.ndjson・reception/appointment_event.ndjson）と項目の名前は、
/// ほかの表と同じく、表の名前と列の名前を camelCase にしたもの。取り込みで拒むときの規則の符号は決まっていないので、終了コードと「何も入らない」だけを見る。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Issue", "345")]
[Trait("Status", "Pending")]
public sealed class Issue345AppointmentExportTests : TenantExportTestBase
{
    private static readonly string[] AppointmentTables = ["reception.appointment", "reception.appointment_event", "reception.appointment_state"];

    [Fact]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-201")]
    public async Task REQ101_4_appointments_and_their_events_are_exported_and_the_import_restores_them_with_the_state_rebuilt_from_the_last_event()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var original = await SnapshotAsync(Root.Database, s.Tenant.Id);

        var (target, folder) = await RoundTripAsync(s.Tenant);

        var appointments = RowsOf(folder, "reception/appointment.ndjson");
        Assert.Equal(s.AppointmentIds!.Order(StringComparer.Ordinal), appointments.Select(r => (string)r["id"]!).Order(StringComparer.Ordinal));
        var events = RowsOf(folder, "reception/appointment_event.ndjson");
        Assert.Equal(["cancelled", "changed", "created", "marked_noshow", "noshow_reverted"], events.Select(r => (string)r["cause"]!).Distinct().Order());
        Assert.False(File.Exists(Path.Combine(folder, "reception/appointment_state.ndjson"))); // いまの状態は作り直す（書き出さない）

        var restored = await SnapshotAsync(target.Database, s.Tenant.Id);
        foreach (var table in AppointmentTables)
            Assert.True(original[table].SequenceEqual(restored[table]), $"{table} の行が元と違う（元 {original[table].Count} 行、取り込み先 {restored[table].Count} 行）");
        Assert.Equal(["booked", "cancelled", "noshow"], (await TextsAsync(target.Database, "SELECT DISTINCT status FROM reception.appointment_state WHERE tenant_id = @t", ("t", s.Tenant.Id))).Order());
        // 作り直しの規則：予約ごとに、番号が最大の出来事から
        Assert.Equal(0, await CountAsync(target.Database, """
            SELECT count(*) FROM reception.appointment_state s
            JOIN LATERAL (SELECT * FROM reception.appointment_event e WHERE e.tenant_id = s.tenant_id AND e.appointment_id = s.appointment_id ORDER BY sequence DESC LIMIT 1) last ON true
            WHERE s.tenant_id = @t AND (s.status <> last.to_status OR s.last_sequence <> last.sequence OR s.service_date <> last.service_date)
            """, ("t", s.Tenant.Id)));
    }

    [Theory]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-201")]
    [InlineData("sequence-gap")]
    [InlineData("from-is-not-the-previous-to")]
    [InlineData("transition-not-in-the-table")]
    [InlineData("first-event-not-created")]
    [InlineData("appointment-of-an-unknown-patient")]
    [InlineData("event-of-an-unknown-appointment")]
    public async Task REQ101_4_import_rejects_a_file_with_a_broken_appointment_history_and_imports_nothing(string tamper)
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);
        var target = await NewTargetAsync();
        var tampered = Clone(folder);
        var reverted = s.AppointmentIds![3]; // created → marked_noshow → noshow_reverted
        const string Events = "reception/appointment_event.ndjson";

        switch (tamper)
        {
            case "sequence-gap":
                Rewrite(tampered, Events, rows => rows.Where(r => !((string)r["appointmentId"]! == reverted && (int)r["sequence"]! == 2)).ToList());
                break;
            case "from-is-not-the-previous-to":
                Rewrite(tampered, Events, rows =>
                {
                    var row = rows.Single(r => (string)r["appointmentId"]! == reverted && (int)r["sequence"]! == 3);
                    row["fromStatus"] = "booked";
                    row["cause"] = "changed"; // 組は 6.1 の表にあるが、前の出来事の次（noshow）と合わない
                    row["reason"] = null;
                    return rows;
                });
                break;
            case "transition-not-in-the-table":
                Rewrite(tampered, Events, rows =>
                {
                    var row = rows.Single(r => (string)r["appointmentId"]! == reverted && (int)r["sequence"]! == 2);
                    row["toStatus"] = "cancelled"; // 来院せずを取り消しに押し込む（HZ-201）
                    return rows;
                });
                break;
            case "first-event-not-created":
                Rewrite(tampered, Events, rows =>
                {
                    var row = rows.Single(r => (string)r["appointmentId"]! == reverted && (int)r["sequence"]! == 1);
                    row["cause"] = "marked_noshow";
                    row["toStatus"] = "noshow";
                    return rows;
                });
                break;
            case "appointment-of-an-unknown-patient":
                Rewrite(tampered, "reception/appointment.ndjson", rows => { rows[0]["patientId"] = Guid.NewGuid().ToString(); return rows; });
                break;
            default:
                Rewrite(tampered, Events, rows => { rows[0]["appointmentId"] = Guid.NewGuid().ToString(); return rows; });
                break;
        }

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        foreach (var table in AppointmentTables)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", s.Tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", s.Tenant.Id)));
        Assert.NotEqual(s.Tenant.Id, (await TenancyModule.FindActiveTenantAsync(target.Database.OwnerConnectionString, TenantCode.Parse(s.Tenant.Code), Ct))?.Value);
        foreach (var fragment in new[] { "来院時に空腹", "その他の事情", "遅れて来院", "太郎", "カクウ" })
            Assert.DoesNotContain(fragment, output, StringComparison.Ordinal); // 拒んだ理由にメモ・理由・氏名を出さない
    }
}
