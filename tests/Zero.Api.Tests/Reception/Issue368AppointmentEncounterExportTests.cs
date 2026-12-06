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
/// 6.2 の 1(c) に反する予約（来院・受診済みのまま、最後の出来事の受付が取り消し済み）は、v0.7（352周の決定）で拒まずに入れ、出力に予約のIDと規則の符号を出す形にした（5.3、14節の8）。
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
    [Trait("Hazard", "HZ-206")]
    public async Task REQ101_8_import_accepts_an_arrived_appointment_whose_last_event_points_to_a_cancelled_encounter_and_reports_only_its_id_and_the_rule_code()
    {
        // 受付を取り消した後で、予約の「受付の取消による戻し」の出来事だけを消したファイル：予約は来院のまま、最後の出来事の受付は取り消し済み（6.2 の 1(c) に反する）。
        // v0.7（352周の決定）：14節の8に揃え、取り込みはこの予約を拒まずに入れ、出力に予約のIDと規則の符号だけを出す（5.3）。
        // 正本でない予約1件のために、医療機関の全記録を戻せなくしないため。細工への守りは外部キー（患者の一致、予約から作った受付であること）で残る（ほかの試験）。
        var l = await SeedLinkedAsync(cancelTheEncounter: true);
        var tampered = Clone(await ExportOkAsync(l.S.Tenant));
        Rewrite(tampered, EventFile, rows => [.. rows.Where(r => !((string)r["appointmentId"]! == l.AppointmentId && (string)r["cause"]! == "encounter_cancelled"))]);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.Equal(0, exit);
        Assert.Equal(l.S.Tenant.Id, (await TenancyModule.FindActiveTenantAsync(target.Database.OwnerConnectionString, TenantCode.Parse(l.S.Tenant.Code), Ct))?.Value);
        // 予約はファイルのとおり（最後の出来事から作り直して来院）、受付は取り消しのまま。どちらも書き換えない
        Assert.Equal("arrived", (await TextsAsync(target.Database, "SELECT status FROM reception.appointment_state WHERE appointment_id = @a", ("a", Guid.Parse(l.AppointmentId)))).Single());
        Assert.Equal("cancelled", (await TextsAsync(target.Database, "SELECT status FROM reception.encounter_state WHERE encounter_id = @e", ("e", Guid.Parse(l.EncounterId)))).Single());
        Assert.Equal(RowsOf(tampered, EventFile).Count, await CountAsync(target.Database, "SELECT count(*) FROM reception.appointment_event WHERE tenant_id = @t", ("t", l.S.Tenant.Id)));
        AssertReportsTheInconsistencyWithoutPatientData(output, l, l.AppointmentId);
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    [Trait("Hazard", "HZ-206")]
    public async Task REQ101_8_an_inconsistency_left_by_cancelling_an_encounter_as_decided_is_exported_and_imported_as_is_and_reported()
    {
        // 通し：管理用の接続で想定外の状態にする → 受付を取り消す（14節の8のとおり通り、予約は変えない） → 書き出す → 取り込む。
        // 決定どおりに残した食い違いのために、復元・移行ができなくならないこと（PR #370 の臨床安全のレビューの必須1、352周の決定）。
        var l = await SeedLinkedAsync(cancelTheEncounter: false);
        // 業務の道では起きない食い違い（不具合・移行のずれの想定）：記録がないのに予約だけ「受診済み」
        const string Fulfil = """
            INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time,
                duration_minutes, department_id, attending_physician, kind, memo, encounter_id, changed_by)
            SELECT gen_random_uuid(), tenant_id, appointment_id, 3, 2, 'arrived', 'fulfilled', 'fulfilled', service_date, start_time,
                duration_minutes, department_id, attending_physician, kind, memo, encounter_id, changed_by
              FROM reception.appointment_event WHERE appointment_id = @a AND sequence = 2
            """;
        Assert.Equal(1, await ExecAsync(Root.Database, Fulfil, ("a", Guid.Parse(l.AppointmentId))));
        // いまの状態は、取り込みの作り直しの決まり（ADR-0028 の決定6：最後の出来事の状態・予約の日・番号・時刻）と同じ値にしておく。
        // そうしないと、正しい実装でも作り直した updated_at が元と合わず、下の比べが落ちる。
        const string FulfilState = """
            UPDATE reception.appointment_state s SET status = 'fulfilled', last_sequence = 3, updated_at = e.changed_at
              FROM reception.appointment_event e
             WHERE e.appointment_id = s.appointment_id AND e.sequence = 3 AND s.appointment_id = @a
            """;
        Assert.Equal(1, await ExecAsync(Root.Database, FulfilState, ("a", Guid.Parse(l.AppointmentId))));
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(l.S.Setup.Clerk, l.EncounterId, l.PatientId, "架空の理由")).StatusCode); // 6.4 の3：取消は通す
        Assert.Equal("fulfilled", (await TextsAsync(Root.Database, "SELECT status FROM reception.appointment_state WHERE appointment_id = @a", ("a", Guid.Parse(l.AppointmentId)))).Single());

        var folder = await ExportOkAsync(l.S.Tenant);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);

        Assert.Equal(0, exit);
        Assert.Equal(l.S.Tenant.Id, (await TenancyModule.FindActiveTenantAsync(target.Database.OwnerConnectionString, TenantCode.Parse(l.S.Tenant.Code), Ct))?.Value);
        var original = await SnapshotAsync(Root.Database, l.S.Tenant.Id);
        var restored = await SnapshotAsync(target.Database, l.S.Tenant.Id);
        foreach (var table in new[] { "reception.encounter", "reception.encounter_state", "reception.appointment", "reception.appointment_event", "reception.appointment_state" })
            Assert.True(original[table].SequenceEqual(restored[table]), $"{table} の行が元と違う"); // 食い違いを直さず、元のまま戻す
        AssertReportsTheInconsistencyWithoutPatientData(output, l, l.AppointmentId);
    }

    /// <summary>
    /// 6.2 の 1(c) に反する予約を入れたときの取り込みの出力（5.3）：予約のIDと規則の符号は出し、値・患者情報は出さない。
    /// 推測した点：規則の符号の文字列は設計メモ 5.3 の `reception.appointment_encounter_cancelled`。どの行に出すか（標準出力の形）は決まっていないので、出力のどこかに両方があることだけを見る。
    /// </summary>
    private static void AssertReportsTheInconsistencyWithoutPatientData(string output, Linked l, string appointmentId)
    {
        Assert.Contains(appointmentId, output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(InconsistencyRule, output, StringComparison.Ordinal);
        Assert.DoesNotContain(l.PatientId, output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("架空の理由", output, StringComparison.Ordinal); // 受付の取消の理由
        Assert.DoesNotContain("太郎", output, StringComparison.Ordinal);
        Assert.DoesNotContain("カクウ", output, StringComparison.Ordinal);
    }

    private const string InconsistencyRule = "reception.appointment_encounter_cancelled";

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
