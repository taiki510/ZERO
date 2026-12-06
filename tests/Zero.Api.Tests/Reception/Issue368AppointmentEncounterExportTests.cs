using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.TenantExport;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 受付の「予約への結び付き」の書き出しと取り込み（docs/specs/appointments.md の 5.3、11.1 の T-2 の最後の項。#368、リスクA）の受入試験。
/// 実装より先に qa が書いた。場面は TenantExportTestBase.SeedScenarioAsync に、今日の予約から作った受付（来院）を足したもの。
/// 設計メモが決めていなくて推測した点：受付のファイル（reception/encounter.ndjson）の項目名は appointmentId（ほかの列と同じ camelCase）。
/// 取り込みで拒むときの規則の符号は決まっていないので、終了コードと「何も入らない」だけを見る（Issue345AppointmentExportTests と同じ）。
/// 実装の PR で Status=Pending を外す。実装の PR は、TenantExportRoundTripTests の「書き出す列の一覧」（reception/encounter.ndjson）に appointmentId を足す。
/// </summary>
[Trait("Issue", "368")]
[Trait("Status", "Pending")]
public sealed class Issue368AppointmentEncounterExportTests : TenantExportTestBase
{
    private const string EncounterFile = "reception/encounter.ndjson";
    private const string EventFile = "reception/appointment_event.ndjson";

    private sealed record Linked(Scenario S, string PatientId, string AppointmentId, string EncounterId, string OtherPatientId);

    /// <summary>場面に、今日の予約（患者5）から作った受付を足す。取り消す場合は、受付を取り消して予約を「予約済み」に戻す（6.4）。</summary>
    private async Task<Linked> SeedLinkedAsync(bool cancelTheEncounter)
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var clerk = s.Setup.Clerk;
        var patient = await RegisterOkAsync(clerk, Person(5));
        using var list = await clerk.GetAsync("/api/appointments");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var today = DateOnly.ParseExact((string)(await JsonOf(list))!["serverToday"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        var id = Guid.NewGuid();
        const string Seed = """
            WITH a AS (INSERT INTO reception.appointment (id, tenant_id, patient_id, created_by, identity_link_acknowledged, create_request_id)
                       VALUES (@i, @t, @p, @by, false, gen_random_uuid()) RETURNING id),
                 e AS (INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time,
                                                               duration_minutes, department_id, attending_physician, kind, memo, changed_by)
                       SELECT gen_random_uuid(), @t, a.id, 1, NULL, NULL, 'booked', 'created', @d, '00:00', 15, @dep, @ph, 'consultation', NULL, @by FROM a RETURNING appointment_id)
            INSERT INTO reception.appointment_state (tenant_id, appointment_id, status, service_date, last_sequence, updated_at) SELECT @t, appointment_id, 'booked', @d, 1, now() FROM e
            """;
        Assert.Equal(1, await ExecAsync(Root.Database, Seed, ("i", id), ("t", s.Tenant.Id), ("p", Guid.Parse(patient.Id)), ("by", s.Setup.ClerkStaffId), ("d", today),
            ("dep", s.Setup.Internal), ("ph", s.Setup.PhysicianStaff.StaffId)));

        var body = CreateBody(patient.Id, s.Setup);
        body["appointmentId"] = id.ToString();
        body["revertNoShow"] = false;
        var encounterId = await CreateOkAsync(clerk, body);
        if (cancelTheEncounter) Assert.Equal(HttpStatusCode.OK, (await CancelAsync(clerk, encounterId, patient.Id, "架空の理由")).StatusCode);
        return new Linked(s, patient.Id, id.ToString(), encounterId, s.PatientIds[0]);
    }

    private async Task<TargetSite> AssertRejectedAndNothingImportedAsync(Linked l, string tampered)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        foreach (var table in new[] { "reception.appointment", "reception.appointment_event", "reception.appointment_state", "reception.encounter", "reception.encounter_state" })
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", l.S.Tenant.Id)));
        Assert.NotEqual(l.S.Tenant.Id, (await TenancyModule.FindActiveTenantAsync(target.Database.OwnerConnectionString, TenantCode.Parse(l.S.Tenant.Code), Ct))?.Value);
        Assert.DoesNotContain("架空の理由", output, StringComparison.Ordinal); // 拒んだ理由に受付の取消の理由・氏名を出さない
        Assert.DoesNotContain("太郎", output, StringComparison.Ordinal);
        return target;
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_the_encounters_appointmentId_is_exported_and_the_import_restores_the_link_and_the_arrived_state()
    {
        var l = await SeedLinkedAsync(cancelTheEncounter: false);

        var (target, folder) = await RoundTripAsync(l.S.Tenant);

        var rows = RowsOf(folder, EncounterFile);
        Assert.Equal(l.AppointmentId, (string?)rows.Single(r => (string)r["id"]! == l.EncounterId)["appointmentId"]);
        Assert.Equal(rows.Count - 1, rows.Count(r => r["appointmentId"] is null)); // 予約なしの受付は NULL のまま
        Assert.Equal(l.AppointmentId, (await TextsAsync(target.Database, "SELECT appointment_id::text FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(l.EncounterId)))).Single());
        Assert.Equal("arrived", (await TextsAsync(target.Database, "SELECT status FROM reception.appointment_state WHERE appointment_id = @a", ("a", Guid.Parse(l.AppointmentId)))).Single());
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t AND appointment_id IS NOT NULL", ("t", l.S.Tenant.Id)));
        // 受付の取消で戻した予約も、取り込みで元と同じ（受付の取消 → 予約済みの流れの出来事が残る）
        var original = await SnapshotAsync(Root.Database, l.S.Tenant.Id);
        var restored = await SnapshotAsync(target.Database, l.S.Tenant.Id);
        foreach (var table in new[] { "reception.encounter", "reception.appointment", "reception.appointment_event", "reception.appointment_state" })
            Assert.True(original[table].SequenceEqual(restored[table]), $"{table} の行が元と違う");
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_the_import_restores_an_appointment_returned_to_booked_by_cancelling_its_encounter()
    {
        var l = await SeedLinkedAsync(cancelTheEncounter: true);

        var (target, folder) = await RoundTripAsync(l.S.Tenant);

        Assert.Contains("encounter_cancelled", RowsOf(folder, EventFile).Select(r => (string)r["cause"]!));
        Assert.Equal("booked", (await TextsAsync(target.Database, "SELECT status FROM reception.appointment_state WHERE appointment_id = @a", ("a", Guid.Parse(l.AppointmentId)))).Single());
        Assert.Equal("cancelled", (await TextsAsync(target.Database, "SELECT status FROM reception.encounter_state WHERE encounter_id = @e", ("e", Guid.Parse(l.EncounterId)))).Single());
        var original = await SnapshotAsync(Root.Database, l.S.Tenant.Id);
        var restored = await SnapshotAsync(target.Database, l.S.Tenant.Id);
        foreach (var table in new[] { "reception.encounter", "reception.appointment_event", "reception.appointment_state" })
            Assert.True(original[table].SequenceEqual(restored[table]), $"{table} の行が元と違う");
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_import_rejects_a_file_whose_encounter_belongs_to_another_patient_than_its_appointment_and_imports_nothing()
    {
        var l = await SeedLinkedAsync(cancelTheEncounter: false);
        var tampered = Clone(await ExportOkAsync(l.S.Tenant));
        Rewrite(tampered, EncounterFile, rows =>
        {
            rows.Single(r => (string)r["id"]! == l.EncounterId)["patientId"] = l.OtherPatientId; // 実在する別の患者（同じ読み）の受付にする
            return rows;
        });

        await AssertRejectedAndNothingImportedAsync(l, tampered);
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_import_rejects_a_file_whose_encounter_points_to_an_unknown_appointment_and_imports_nothing()
    {
        var l = await SeedLinkedAsync(cancelTheEncounter: false);
        var tampered = Clone(await ExportOkAsync(l.S.Tenant));
        Rewrite(tampered, EncounterFile, rows =>
        {
            rows.Single(r => (string)r["id"]! == l.EncounterId)["appointmentId"] = Guid.NewGuid().ToString();
            return rows;
        });

        await AssertRejectedAndNothingImportedAsync(l, tampered);
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_import_rejects_an_arrived_appointment_whose_last_event_points_to_a_cancelled_encounter_and_imports_nothing()
    {
        // 受付を取り消した後で、予約の「受付の取消による戻し」の出来事だけを消したファイル：予約は来院のまま、最後の出来事の受付は取り消し済み（6.2 の 1(c)）。
        // DB の制約では守れず、取り込みの確かめだけが頼り。
        var l = await SeedLinkedAsync(cancelTheEncounter: true);
        var tampered = Clone(await ExportOkAsync(l.S.Tenant));
        Rewrite(tampered, EventFile, rows => [.. rows.Where(r => !((string)r["appointmentId"]! == l.AppointmentId && (string)r["cause"]! == "encounter_cancelled"))]);

        await AssertRejectedAndNothingImportedAsync(l, tampered);
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_import_rejects_an_arrived_appointment_whose_event_points_to_an_encounter_of_another_appointment_and_imports_nothing()
    {
        var l = await SeedLinkedAsync(cancelTheEncounter: false);
        var tampered = Clone(await ExportOkAsync(l.S.Tenant));
        var other = RowsOf(tampered, EncounterFile).First(r => (string)r["id"]! != l.EncounterId)["id"]!.GetValue<string>(); // 予約から作っていない受付
        Rewrite(tampered, EventFile, rows =>
        {
            rows.Single(r => (string)r["appointmentId"]! == l.AppointmentId && (string)r["cause"]! == "arrived")["encounterId"] = other;
            return rows;
        });

        await AssertRejectedAndNothingImportedAsync(l, tampered);
    }
}
