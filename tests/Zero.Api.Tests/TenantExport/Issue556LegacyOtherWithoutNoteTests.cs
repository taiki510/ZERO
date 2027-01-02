using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Modules.CareSupport;
using Zero.Modules.Platform;
using Zero.Modules.Tenancy;
using static Zero.Api.Tests.TenantExport.CareExportCatalog;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// #556（PR #615）でメモ必須にした「その他」の閉じ方・取消・連絡について、前の API がメモなしで書いた行（前からある行）と、
/// それを含む書き出し（版11。#560）が、移行・取り込みで止まらないことを確かめる（PR #615 の臨床安全レビュー必須1。HZ-307 と同じ型）。
/// 設計メモ：care-followup.md 12.11 の7、tenant-export.md 17.11。
/// 前からある行は、通常の API ではもう作れないので、管理用の接続で care の表へ直接入れる（Issue560CareExportTests と同じ形）。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "556")]
public sealed class Issue556LegacyOtherWithoutNoteTests : TenantExportTestBase
{
    private const string PatientSystem = "https://example.invalid/fhir/sid/kakuu-patient-number";
    private const string TaskFile = "care/task.ndjson";
    private const string PreviousCareMigration = "20261210155050_EnrollmentIdentityBirthDate";

    private static string G(Guid id) => id.ToString("D");

    private static string At(int day, int hour = 9) => $"timestamptz '2026-06-{day:D2} {hour:D2}:00:00+00'";

    private sealed record LegacyRows(Guid TaskOther, Guid TaskCancelledOther, Guid AttemptOther);

    /// <summary>
    /// 前の API が書けた形の行：「その他」で閉じたメモのない作業（メモのない「その他」の連絡つき）と、「その他」で取り消したメモのない作業。
    /// 1つの登録・1回の抽出から作る。<paramref name="runBy"/> は抽出した職員、<paramref name="handler"/> は連絡・閉じる・取り消す職員。
    /// </summary>
    private static string LegacySql(Guid tenant, string patientNumber, Guid runBy, Guid handler, out LegacyRows rows)
    {
        var (run, enrollment) = (Guid.NewGuid(), Guid.NewGuid());
        rows = new LegacyRows(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var t = G(tenant);
        var sql = new StringBuilder();
        sql.AppendLine(CultureInfo.InvariantCulture, $"INSERT INTO care.extraction_run (id, tenant_id, run_at, as_of_date, run_by, overdue_days, since_last_visit_days, early_window_days, repick_after_close_days, failsafe_setting_keys, visit_classes, outcome, enrolled_count, created_count, already_open_count, suppressed_count, unreadable_count, out_of_scope_count, not_matching_count) VALUES ('{G(run)}', '{t}', {At(1)}, date '2026-06-01', '{G(runBy)}', 14, 42, 7, 30, '{{}}', '{{AMB}}', 'completed', 1, 2, 0, 0, 0, 0, 0);");
        sql.AppendLine(CultureInfo.InvariantCulture, $"INSERT INTO care.enrollment (id, tenant_id, patient_key_system, patient_key_value, program, status, primary_staff_id, started_at, started_by, ended_at, ended_by, end_reason, end_note, last_run_id, last_source_state, source_state_since_run_id, still_matching_closed_task_id, version, identity_birth_date) VALUES ('{G(enrollment)}', '{t}', '{PatientSystem}', '{patientNumber}', 'diabetes', 'active', NULL, {At(1, 8)}, '{G(runBy)}', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 1, date '1975-06-15');");
        void Open(Guid task, string fp)
        {
            sql.AppendLine(CultureInfo.InvariantCulture, $"INSERT INTO care.task (id, tenant_id, kind, enrollment_id, patient_key_system, patient_key_value, status, assignee_staff_id, created_at, created_by_run_id, fact_fingerprint, outcome, outcome_appointment_ref, cancel_reason, closed_at, closed_by, close_note, last_run_id, last_match_state, version) VALUES ('{G(task)}', '{t}', 'missed_visit_follow_up', '{G(enrollment)}', '{PatientSystem}', '{patientNumber}', 'open', '{G(handler)}', {At(1)}, '{G(run)}', '{fp}', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 1);");
            sql.AppendLine(CultureInfo.InvariantCulture, $"INSERT INTO care.task_trigger (tenant_id, task_id, seq, condition_kind, reference_basis, reference_ref, reference_date, threshold_days, elapsed_days, as_of_date) VALUES ('{t}', '{G(task)}', 1, 'since_last_visit', 'last_visit', 'enc-legacy-1', date '2026-04-20', 14, 43, date '2026-06-01');");
            sql.AppendLine(CultureInfo.InvariantCulture, $"INSERT INTO care.task_assignment (id, tenant_id, task_id, from_staff_id, to_staff_id, kind, memo, changed_at, changed_by) VALUES ('{G(Guid.NewGuid())}', '{t}', '{G(task)}', NULL, '{G(handler)}', 'auto', NULL, {At(1)}, '{G(runBy)}');");
        }

        // 開いた作業は同じ患者・種類で1つなので、1つ目を閉じてから2つ目を作る（通常の抽出と同じ順）。
        // 1つ目：方法も結果も「その他」でメモのない連絡（閉じる前に記録した）の後、「その他」でメモなしに閉じた
        Open(rows.TaskOther, "fp-legacy-other");
        sql.AppendLine(CultureInfo.InvariantCulture, $"INSERT INTO care.contact_attempt (id, tenant_id, task_id, entry_kind, client_request_id, attempted_at, method, result, note, entered_in_error_of, recorded_at, recorded_by) VALUES ('{G(rows.AttemptOther)}', '{t}', '{G(rows.TaskOther)}', 'attempt', '{G(Guid.NewGuid())}', {At(2, 10)}, 'other', 'other', NULL, NULL, {At(2, 11)}, '{G(handler)}');");
        sql.AppendLine(CultureInfo.InvariantCulture, $"UPDATE care.task SET status = 'done', outcome = 'other', closed_at = {At(3)}, closed_by = '{G(handler)}', close_note = NULL, version = 2 WHERE id = '{G(rows.TaskOther)}';");

        // 2つ目：「その他」でメモなしに取り消した
        Open(rows.TaskCancelledOther, "fp-legacy-cancel");
        sql.AppendLine(CultureInfo.InvariantCulture, $"UPDATE care.task SET status = 'cancelled', cancel_reason = 'other', closed_at = {At(3)}, closed_by = '{G(handler)}', close_note = NULL, version = 2 WHERE id = '{G(rows.TaskCancelledOther)}';");
        return sql.ToString();
    }

    private static Task<List<string>> LegacyFactsAsync(TestDatabase db, Guid tenant) =>
        TextsAsync(db, """
            SELECT 'task|' || id || '|' || status || '|' || coalesce(outcome, '-') || '|' || coalesce(cancel_reason, '-') || '|' || coalesce(close_note, 'NULL') FROM care.task WHERE tenant_id = @t
            UNION ALL
            SELECT 'contact|' || id || '|' || method || '|' || result || '|' || coalesce(note, 'NULL') FROM care.contact_attempt WHERE tenant_id = @t
            ORDER BY 1
            """, ("t", tenant));

    // ======================= (a) 移行 =======================

    [Fact]
    [Trait("Req", "#556-legacy-note")]
    [Trait("Hazard", "HZ-307")]
    public async Task Migration_PassesWithExistingOtherRowsWithoutNote_AndKeepsThemUnchanged_AndStillRefusesDeclinedWithoutNote()
    {
        // 前の版の care のスキーマで止めた、この試験だけの使い捨ての DB（lessons.md、PR #14）
        await using var database = new TestDatabase();
        await database.CreateAsync();
        await PlatformModule.MigrateAsync(database.OwnerConnectionString, Ct);
        await TenancyModule.MigrateAsync(database.OwnerConnectionString, Ct);
        var options = new DbContextOptionsBuilder<CareSupportDbContext>();
        CareSupportDbContext.Configure(options, database.OwnerConnectionString);
        await using (var db = new CareSupportDbContext(options.Options))
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousCareMigration, cancellationToken: Ct);
        }

        var tenant = (await TenancyModule.CreateTenantAsync(database.OwnerConnectionString, TenantCode.Parse("kakuu-01"), "架空第一クリニック", Ct)).Value;
        var sql = LegacySql(tenant, "900001", Guid.NewGuid(), Guid.NewGuid(), out var rows);
        await ExecuteAsTenantAsync(database, tenant, sql);
        var before = await LegacyFactsAsync(database, tenant);
        Assert.Equal(3, before.Count);

        await CareSupportModule.MigrateAsync(database.OwnerConnectionString, Ct); // 落ちれば CHECK 違反で例外になる

        Assert.Equal(before, await LegacyFactsAsync(database, tenant)); // 前からある行は書き換えない（メモを作って書き足さない）
        Assert.Contains($"task|{G(rows.TaskOther)}|done|other|-|NULL", before);
        Assert.Contains($"contact|{G(rows.AttemptOther)}|other|other|NULL", before);
        Assert.Equal(1, await CountAsync(database, "SELECT count(*) FROM pg_constraint WHERE conname = 'ck_task_note_required'"));

        // 新しく足した「本人が受診を望まない」は、DB でもメモなしを拒む
        // （閉じた作業は書き換えられないので、同じ登録に開いた作業を作ってから、メモなしで閉じる）
        var fresh = Guid.NewGuid();
        await ExecuteAsTenantAsync(database, tenant, $"""
            INSERT INTO care.task (id, tenant_id, kind, enrollment_id, patient_key_system, patient_key_value, status, assignee_staff_id, created_at, created_by_run_id, fact_fingerprint, version)
            SELECT '{G(fresh)}', tenant_id, kind, enrollment_id, patient_key_system, patient_key_value, 'open', NULL, {At(4)}, created_by_run_id, 'fp-new-declined', 1
            FROM care.task WHERE id = '{G(rows.TaskOther)}';
            """);
        var error = await TryAsTenantAsync(database, tenant,
            $"UPDATE care.task SET status = 'done', outcome = 'declined', closed_at = {At(5)}, closed_by = closed_by_of.closed_by, close_note = NULL, version = 2 FROM (SELECT closed_by FROM care.task WHERE id = '{G(rows.TaskOther)}') closed_by_of WHERE care.task.id = '{G(fresh)}'");
        Assert.Equal("23514", error);
    }

    // ======================= (b) 取り込み =======================

    [Fact]
    [Trait("Req", "#556-legacy-note")]
    [Trait("Hazard", "HZ-307")]
    public async Task Import_AcceptsAnExportWithOtherRowsWithoutNote_AndKeepsThemUnchanged()
    {
        var (s, rows) = await SeedLegacyAsync();
        var folder = await ExportOkAsync(s.Tenant);
        Assert.Equal(41, (int?)ManifestOf(folder)["formatVersion"]); // #1629（検査の依頼番号）で版41、#1635（診療科の版番号と変更の記録）で版40、#84 の実装C（職員を登録した人）で版39、#84 の実装B（申請と決定、承認）で版38、#550 の D（記録の版の印刷）で版37、#84（利用状態と変更の履歴）で版36、#550 の C（文書の印刷・交付・渡し方・設定）で版35、#550（文書と様式）で版34、#561（次回の目安による抽出の列）で版33、#557（台帳の登録の確かめと主担当の履歴）で版32、#609（患者の背景）で版31、#562（検査漏れの列）で版30、#535 で版29（O欄への引用）、#547 で版28（記録のひな形）、#541 で版27（処方箋の発行・交付・始末・出さないの記録）、#949 で版26（検査結果への対応）、#543 で版25（会計連携の検査・栄養指導の明細）、#546 で版24（問診）、#911 で版23（処方の行の投与総量）、#538 で版22（栄養指導の記録）、#545 で版21（手での戻しと受付の設定）、#910 で版20（医療機関の届け出た情報）、#539 で版19（次回の目安）、#534 で版18（検査結果の訂正・確認）、#470 で版17（病名の取消）、#733 で版16（検査）、#548 で版15（記録の追記）、#530 で版14（受付の保険の選択と資格確認）。#612（保険）で版13に上がった（#540 で版12）。この試験の PR（#556）は版を上げない（tenant-export.md 17.11）
        Assert.Contains(RowsOf(folder, TaskFile), r => (string?)r["id"] == G(rows.TaskOther) && (string?)r["outcome"] == "other" && r["closeNote"] is null);
        var target = await NewTargetAsync();

        await ImportOkAsync(target, folder);

        Assert.Equal(await LegacyFactsAsync(Root.Database, s.Tenant.Id), await LegacyFactsAsync(target.Database, s.Tenant.Id));
        Assert.Contains($"task|{G(rows.TaskCancelledOther)}|cancelled|-|other|NULL", await LegacyFactsAsync(target.Database, s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "#556-legacy-note")]
    [Trait("Hazard", "HZ-307")]
    public async Task Import_RefusesDeclinedWithoutNoteByRuleCodeAndWritesNothing()
    {
        var (s, rows) = await SeedLegacyAsync();
        var tampered = Clone(await ExportOkAsync(s.Tenant));
        Rewrite(tampered, TaskFile, list => { list.Single(r => (string?)r["id"] == G(rows.TaskOther))["outcome"] = "declined"; return list; });
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, "メモのない declined を拒まなかった");
        Assert.True(output.Contains("規則 care.close_note_required ", StringComparison.Ordinal), $"規則の符号で拒まなかった（出力：{output}）");
        Assert.True(output.Contains(TaskFile, StringComparison.Ordinal), output);
        foreach (var fragment in new[] { "violates", "23514" })
            Assert.True(!output.Contains(fragment, StringComparison.Ordinal), $"出力に DB の例外が出た：{fragment}");
        foreach (var table in Tables)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table.Table} WHERE tenant_id = @t", ("t", s.Tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", s.Tenant.Id)));
    }

    private async Task<(Scenario S, LegacyRows Rows)> SeedLegacyAsync()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var number = (await TextsAsync(Root.Database, "SELECT patient_number::text FROM patients.patient WHERE id = @p", ("p", Guid.Parse(s.PatientIds[0])))).Single();
        await ExecAsync(Root.Database, LegacySql(s.Tenant.Id, number, s.AdminStaff1.StaffId, s.Setup.PhysicianStaff.StaffId, out var rows));
        return (s, rows);
    }

    private static async Task ExecuteAsTenantAsync(TestDatabase db, Guid tenant, string sql)
    {
        await using var connection = new NpgsqlConnection(db.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await TenantIsolation.IsolationDb.BeginForAsync(connection, tenant.ToString());
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private static async Task<string?> TryAsTenantAsync(TestDatabase db, Guid tenant, string sql)
    {
        try
        {
            await ExecuteAsTenantAsync(db, tenant, sql);
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }
}
