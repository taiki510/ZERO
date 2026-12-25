using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.CareSupport.Core;
using Zero.Kernel.Data;
using Zero.Kernel.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;

namespace Zero.Modules.CareSupport;

/// <summary>書き出し・取り込みの登録（運用者の手順が組み立てる。docs/specs/tenant-export.md 17.3節、ADR-0044）。</summary>
public static class CareSupportPortability
{
    /// <summary>
    /// 診療支援層の部分（care）を登録する。AddZeroKernel と Access の書き出し・取り込みの登録の後に呼ぶ。
    /// <paramref name="sources"/> は連携元の構成の節（<c>CareSupport:Sources</c>）だけを渡す（接続文字列などほかの構成を部品に見せない）。
    /// 取り込みの成功の出力の知らせ（17.6）に使うだけで、取り込みの中で連携元は読まない。
    /// </summary>
    public static IServiceCollection AddCareSupportPortability(this IServiceCollection services, IConfiguration sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        services.AddSingleton(CarePortableSourceSystems.Read(sources));
        services.AddScoped<ITenantPortableSection, CareSupportPortableSection>();
        return services;
    }
}

/// <summary>
/// 取り込み先の連携元の構成（医療機関コード → 患者番号の system）。知らせ（tenant-export.md 17.6）のためだけに読み、構成の正しさは確かめない
/// （起動の確かめは <see cref="CareSourceConfigurations.ReadAndValidate"/> が受け持つ）。system の書かれていない構成は null。
/// </summary>
internal sealed class CarePortableSourceSystems(IReadOnlyDictionary<string, string?> systems)
{
    public static CarePortableSourceSystems Read(IConfiguration sources)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var source in sources.GetChildren())
        {
            result[source.Key] = string.Equals(source["Kind"], CareSourceConfigurations.ZeroKind, StringComparison.Ordinal)
                ? ZeroFhirNamespaces.PatientNumber
                : source["PatientIdentifierSystem"];
        }

        return new CarePortableSourceSystems(result);
    }

    /// <summary>その医療機関コードの構成があるか（ある場合の system）。</summary>
    public bool TryGet(string tenantCode, out string? system) => systems.TryGetValue(tenantCode, out system);
}

/// <summary>
/// 診療支援層の保存先（care。tenant-export.md 17節、ADR-0044）。台帳・作業・拾った理由・割当と引継ぎ・連絡の試み・抽出の実行・照会の記録・設定の変更の記録を
/// 書き出し、設定のいまの値（care.setting）は変更の記録から作り直す。患者の鍵は連携元の値のまま運び、取り込みで本体の患者と照らさない（17.2 の (2)）。
/// 取り込みでは DB のトリガー・権限を変えず、閉じた作業は開いたまま入れて子の行を入れてから閉じる（17.7）。そのためトリガーが効かない「閉じた後の追記」は
/// アプリで確かめる（17.5 の (B)）。値・患者の鍵は例外・出力に出さない。
/// </summary>
internal sealed class CareSupportPortableSection(
    IUnitOfWork unitOfWork, ITenantContext tenantContext, IPortableStaffCheck staffCheck, CarePortableSourceSystems sourceSystems)
    : ITenantPortableSection
{
    /// <summary>care を足した形の版（5.4節）。</summary>
    internal const int SinceVersion = 11;

    /// <summary>検査漏れの列を足した形の版（missed-lab-follow-up.md 6.1）。前の版は、使っていない・0件・印なしとして読む。</summary>
    internal const int LabSinceVersion = 30;

    /// <summary>確かめと登録の結び付け・似た患者の数・主担当の履歴を足した形の版（care-enrollment.md 8.4）。前の版は、列を null、履歴を0件として読む。</summary>
    internal const int ConfirmationSinceVersion = 32;

    /// <summary>次回の目安の列と値を足した形の版（next-visit-follow-up.md 6.2）。前の版は、使っていない・確かめていないとして読む。</summary>
    internal const int NextVisitSinceVersion = 33;

    public const string NotInExportRule = "care.not_in_export";
    public const string SourceNotConfiguredRule = "care.source_not_configured";
    public const string KeySystemDiffersRule = "care.key_system_differs";
    public const string SourceIdentityNotVerifiedRule = "care.source_identity_not_verified";

    internal static readonly PortableItemType SettingChange = new("care.setting_change", "care/setting_change.ndjson",
        ["id", "key", "revision", "oldValue", "value", "reason", "changedAt", "changedBy"], SinceVersion);

    internal static readonly PortableItemType ExtractionRun = new("care.extraction_run", "care/extraction_run.ndjson",
    [
        "id", "runAt", "asOfDate", "runBy", "overdueDays", "sinceLastVisitDays", "earlyWindowDays", "repickAfterCloseDays", "failsafeSettingKeys", "visitClasses",
        "outcome", "enrolledCount", "createdCount", "alreadyOpenCount", "suppressedCount", "unreadableCount", "outOfScopeCount", "notMatchingCount",
        "labOverdueDays", "labCreatedCount", "labAlreadyOpenCount", "labSuppressedCount", "labNotMatchingCount", "nextVisitOverdueDays",
    ], SinceVersion, new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["labOverdueDays"] = LabSinceVersion,
        ["labCreatedCount"] = LabSinceVersion,
        ["labAlreadyOpenCount"] = LabSinceVersion,
        ["labSuppressedCount"] = LabSinceVersion,
        ["labNotMatchingCount"] = LabSinceVersion,
        ["nextVisitOverdueDays"] = NextVisitSinceVersion,
    });

    internal static readonly PortableItemType Enrollment = new("care.enrollment", "care/enrollment.ndjson",
    [
        "id", "patientKeySystem", "patientKeyValue", "program", "status", "primaryStaffId", "startedAt", "startedBy", "endedAt", "endedBy", "endReason", "endNote",
        "lastRunId", "lastSourceState", "sourceStateSinceRunId", "stillMatchingClosedTaskId", "identityBirthDate", "version", "stillMatchingClosedLabTaskId",
        "confirmedLookupId",
    ], SinceVersion, new Dictionary<string, int>(StringComparer.Ordinal) { ["stillMatchingClosedLabTaskId"] = LabSinceVersion, ["confirmedLookupId"] = ConfirmationSinceVersion });

    internal static readonly PortableItemType EnrollmentPrimaryStaffChange = new("care.enrollment_primary_staff_change", "care/enrollment_primary_staff_change.ndjson",
        ["id", "enrollmentId", "enrollmentVersion", "fromStaffId", "toStaffId", "changedAt", "changedBy"], ConfirmationSinceVersion);

    internal static readonly PortableItemType Task = new("care.task", "care/task.ndjson",
    [
        "id", "kind", "enrollmentId", "patientKeySystem", "patientKeyValue", "status", "assigneeStaffId", "createdAt", "createdByRunId", "factFingerprint", "outcome",
        "outcomeAppointmentRef", "cancelReason", "closedAt", "closedBy", "closeNote", "lastRunId", "lastMatchState", "version", "labUncoveredCount", "labReasonsResolved",
        "visitOrBookingFound",
    ], SinceVersion, new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["labUncoveredCount"] = LabSinceVersion,
        ["labReasonsResolved"] = LabSinceVersion,
        ["visitOrBookingFound"] = NextVisitSinceVersion,
    });

    internal static readonly PortableItemType TaskTrigger = new("care.task_trigger", "care/task_trigger.ndjson",
        ["taskId", "seq", "conditionKind", "referenceBasis", "referenceRef", "referenceDate", "thresholdDays", "elapsedDays", "asOfDate"], SinceVersion);

    internal static readonly PortableItemType TaskAssignment = new("care.task_assignment", "care/task_assignment.ndjson",
        ["id", "taskId", "fromStaffId", "toStaffId", "kind", "memo", "changedAt", "changedBy"], SinceVersion);

    internal static readonly PortableItemType ContactAttempt = new("care.contact_attempt", "care/contact_attempt.ndjson",
        ["id", "taskId", "entryKind", "clientRequestId", "attemptedAt", "method", "result", "note", "enteredInErrorOf", "recordedAt", "recordedBy"], SinceVersion);

    internal static readonly PortableItemType SourcePatientLookup = new("care.source_patient_lookup", "care/source_patient_lookup.ndjson",
        ["id", "patientKeySystem", "patientKeyValue", "lookedUpBy", "lookedUpAt", "result", "sameKanaCount", "sameBirthDateCount", "sameKanaAndBirthDateCount"],
        SinceVersion, CareImportPlan.LookupCounts.ToDictionary(f => f, _ => ConfirmationSinceVersion, StringComparer.Ordinal));

    private readonly List<PortableNotice> _notices = [];

    public string Section => CareSupportModule.Schema;

    public IReadOnlyList<PortableItemType> ItemTypes { get; } =
        [SettingChange, ExtractionRun, Enrollment, Task, TaskTrigger, TaskAssignment, ContactAttempt, SourcePatientLookup, EnrollmentPrimaryStaffChange];

    public IReadOnlyList<PortableNotice> Notices => _notices;

    // ---- 書き出し（17.4。並べ方の鍵の昇順。care.setting は作り直すので書かない） ----

    public async System.Threading.Tasks.Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        // 設定の値は jsonb。書き出しの形には文字列（JSON の文字列表現）で書く。
        await Write(writer, SettingChange, """
            SELECT id, key, revision, old_value, value::text, reason, changed_at, changed_by
            FROM care.setting_change WHERE tenant_id = @tenant ORDER BY key, revision
            """, cancellationToken);
        await Write(writer, ExtractionRun, """
            SELECT id, run_at, as_of_date, run_by, overdue_days, since_last_visit_days, early_window_days, repick_after_close_days, failsafe_setting_keys, visit_classes,
                   outcome, enrolled_count, created_count, already_open_count, suppressed_count, unreadable_count, out_of_scope_count, not_matching_count,
                   lab_overdue_days, lab_created_count, lab_already_open_count, lab_suppressed_count, lab_not_matching_count, next_visit_overdue_days
            FROM care.extraction_run WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, Enrollment, """
            SELECT id, patient_key_system, patient_key_value, program, status, primary_staff_id, started_at, started_by, ended_at, ended_by, end_reason, end_note,
                   last_run_id, last_source_state, source_state_since_run_id, still_matching_closed_task_id, identity_birth_date, version, still_matching_closed_lab_task_id,
                   confirmed_lookup_id
            FROM care.enrollment WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, Task, """
            SELECT id, kind, enrollment_id, patient_key_system, patient_key_value, status, assignee_staff_id, created_at, created_by_run_id, fact_fingerprint, outcome,
                   outcome_appointment_ref, cancel_reason, closed_at, closed_by, close_note, last_run_id, last_match_state, version, lab_uncovered_count, lab_reasons_resolved,
                   visit_or_booking_found
            FROM care.task WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, TaskTrigger, """
            SELECT task_id, seq, condition_kind, reference_basis, reference_ref, reference_date, threshold_days, elapsed_days, as_of_date
            FROM care.task_trigger WHERE tenant_id = @tenant ORDER BY task_id, seq
            """, cancellationToken);
        await Write(writer, TaskAssignment, """
            SELECT id, task_id, from_staff_id, to_staff_id, kind, memo, changed_at, changed_by
            FROM care.task_assignment WHERE tenant_id = @tenant ORDER BY task_id, changed_at, id
            """, cancellationToken);
        await Write(writer, ContactAttempt, """
            SELECT id, task_id, entry_kind, client_request_id, attempted_at, method, result, note, entered_in_error_of, recorded_at, recorded_by
            FROM care.contact_attempt WHERE tenant_id = @tenant ORDER BY task_id, recorded_at, id
            """, cancellationToken);
        await Write(writer, SourcePatientLookup, """
            SELECT id, patient_key_system, patient_key_value, looked_up_by, looked_up_at, result, same_kana_count, same_birth_date_count, same_kana_and_birth_date_count
            FROM care.source_patient_lookup WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, EnrollmentPrimaryStaffChange, """
            SELECT id, enrollment_id, enrollment_version, from_staff_id, to_staff_id, changed_at, changed_by
            FROM care.enrollment_primary_staff_change WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
    }

    // ---- 取り込み（17.5・17.7） ----

    /// <summary>書き出しの中だけで決まる確かめ（鍵の形、(P) の参照と鍵の一致、(B) の履歴・時刻・設定の値）。DB には触れない。</summary>
    public System.Threading.Tasks.Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _ = CareImportPlan.Read(reader);
        return System.Threading.Tasks.Task.CompletedTask;
    }

    public async System.Threading.Tasks.Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _notices.Clear();
        var plan = CareImportPlan.Read(reader);

        // ---- (A) 職員の参照（行単位のセキュリティの内側。別の医療機関の職員は見えないので reference.missing） ----
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        var users = plan.SettingChanges.Select(r => r.Id<UserId>("changedBy")).ToList();
        var staffOf = await staffCheck.StaffOfUsersAsync(users, cancellationToken);
        foreach (var row in plan.SettingChanges)
        {
            if (!staffOf.TryGetValue(row.Id<UserId>("changedBy"), out var staff))
            {
                throw row.Violation("changedBy", "reference.missing");
            }

            staffUses.Add((row, "changedBy", new PortableStaffUse(staff, At(row.Timestamp("changedAt")), Operation.SettingsUpdate)));
        }

        foreach (var row in plan.Runs.Values)
        {
            staffUses.Add((row, "runBy", new PortableStaffUse(row.Id<StaffId>("runBy"), At(row.Timestamp("runAt")), Operation.CareExtractionRun)));
        }

        foreach (var row in plan.Lookups)
        {
            staffUses.Add((row, "lookedUpBy", new PortableStaffUse(row.Id<StaffId>("lookedUpBy"), At(row.Timestamp("lookedUpAt")), Operation.CareEnrollmentManage)));
        }

        foreach (var e in plan.Enrollments.Values)
        {
            var row = e.Row;
            staffUses.Add((row, "startedBy", new PortableStaffUse(row.Id<StaffId>("startedBy"), At(row.Timestamp("startedAt")), Operation.CareEnrollmentManage)));
            if (row.NullableId<StaffId>("endedBy") is { } endedBy)
            {
                staffUses.Add((row, "endedBy", new PortableStaffUse(endedBy, At(row.Timestamp("endedAt")), Operation.CareEnrollmentManage)));
            }

            // 主担当は実在だけ（決めた時点が残らない。辞めた主担当は一覧で「担当が無効」と出る。care-followup.md 6.6）。
            if (row.NullableId<StaffId>("primaryStaffId") is { } primary)
            {
                staffUses.Add((row, "primaryStaffId", new PortableStaffUse(primary, At(row.Timestamp("startedAt")), null)));
            }

            // 主担当の履歴（care-enrollment.md 8.4）：変えた職員はその時点で台帳を扱える職員。前後の主担当は実在だけ（後から職種が変わりうる）。
            foreach (var change in e.PrimaryStaffChanges)
            {
                var at = At(change.Timestamp("changedAt"));
                staffUses.Add((change, "changedBy", new PortableStaffUse(change.Id<StaffId>("changedBy"), at, Operation.CareEnrollmentManage)));
                foreach (var field in new[] { "fromStaffId", "toStaffId" })
                {
                    if (change.NullableId<StaffId>(field) is { } assigned)
                    {
                        staffUses.Add((change, field, new PortableStaffUse(assigned, at, null)));
                    }
                }
            }
        }

        foreach (var t in plan.Tasks.Values)
        {
            var row = t.Row;
            if (row.NullableId<StaffId>("assigneeStaffId") is { } assignee)
            {
                staffUses.Add((row, "assigneeStaffId", new PortableStaffUse(assignee, At(row.Timestamp("createdAt")), null)));
            }

            if (t.ClosedAt is { } closedAt)
            {
                staffUses.Add((row, "closedBy", new PortableStaffUse(row.Id<StaffId>("closedBy"), At(closedAt), Operation.CareTaskHandle)));
            }

            foreach (var a in t.Assignments)
            {
                var at = At(a.Timestamp("changedAt"));
                var auto = a.Text("kind") == "auto";
                staffUses.Add((a, "changedBy", new PortableStaffUse(a.Id<StaffId>("changedBy"), at, auto ? Operation.CareExtractionRun : Operation.CareTaskHandle)));
                staffUses.Add((a, "toStaffId", new PortableStaffUse(a.Id<StaffId>("toStaffId"), at, Operation.CareTaskHandle)));
                if (a.NullableId<StaffId>("fromStaffId") is { } from)
                {
                    staffUses.Add((a, "fromStaffId", new PortableStaffUse(from, at, null)));
                }
            }

            foreach (var c in t.Contacts)
            {
                staffUses.Add((c, "recordedBy", new PortableStaffUse(c.Id<StaffId>("recordedBy"), At(c.Timestamp("recordedAt")), Operation.CareTaskHandle)));
            }
        }

        await staffCheck.RequireAllAsync(staffUses, cancellationToken);

        // ---- 入れる（17.7。DB のトリガー・権限は変えない） ----
        // 1. 設定の変更の記録と、いまの値の作り直し（キーごとに revision が最大の行）。
        foreach (var row in plan.SettingChanges)
        {
            await Exec("""
                INSERT INTO care.setting_change (id, tenant_id, key, revision, old_value, value, reason, changed_by, changed_at)
                VALUES (@id, @tenant, @key, @revision, @old, @value::jsonb, @reason, @by, @at)
                """, cancellationToken, ("id", row.Uuid("id")), ("key", row.Text("key")), ("revision", row.Number("revision")), ("old", row.NullableText("oldValue")),
                ("value", row.NullableText("value")), ("reason", row.Text("reason")), ("by", row.Id<UserId>("changedBy").Value), ("at", row.Timestamp("changedAt")));
        }

        foreach (var latest in plan.SettingChanges.GroupBy(r => r.Text("key"), StringComparer.Ordinal).Select(g => g.MaxBy(r => r.Number("revision"))!))
        {
            await Exec("""
                INSERT INTO care.setting (tenant_id, key, value, revision, updated_at, updated_by)
                VALUES (@tenant, @key, @value::jsonb, @revision, @at, @by)
                """, cancellationToken, ("key", latest.Text("key")), ("value", latest.NullableText("value")), ("revision", latest.Number("revision")),
                ("at", latest.Timestamp("changedAt")), ("by", latest.Id<UserId>("changedBy").Value));
        }

        // 2. 抽出の実行と照会の記録。
        foreach (var row in plan.Runs.Values)
        {
            await Exec("""
                INSERT INTO care.extraction_run
                  (id, tenant_id, run_at, as_of_date, run_by, overdue_days, since_last_visit_days, early_window_days, repick_after_close_days, failsafe_setting_keys,
                   visit_classes, outcome, enrolled_count, created_count, already_open_count, suppressed_count, unreadable_count, out_of_scope_count, not_matching_count,
                   lab_overdue_days, lab_created_count, lab_already_open_count, lab_suppressed_count, lab_not_matching_count, next_visit_overdue_days)
                VALUES (@id, @tenant, @at, @asOf, @by, @overdue, @since, @early, @repick, @failsafe, @classes, @outcome, @enrolled, @created, @alreadyOpen, @suppressed,
                        @unreadable, @outOfScope, @notMatching, @labDays, @labCreated, @labOpen, @labSuppressed, @labNotMatching, @nextVisitDays)
                """, cancellationToken, ("id", row.Uuid("id")), ("at", row.Timestamp("runAt")), ("asOf", row.Date("asOfDate")), ("by", row.Id<StaffId>("runBy").Value),
                ("overdue", NullableNumber(row, "overdueDays")), ("since", NullableNumber(row, "sinceLastVisitDays")), ("early", NullableNumber(row, "earlyWindowDays")),
                ("repick", NullableNumber(row, "repickAfterCloseDays")), ("failsafe", row.TextArray("failsafeSettingKeys")), ("classes", row.TextArray("visitClasses")),
                ("outcome", row.Text("outcome")), ("enrolled", row.Number32("enrolledCount")), ("created", row.Number32("createdCount")),
                ("alreadyOpen", row.Number32("alreadyOpenCount")), ("suppressed", row.Number32("suppressedCount")), ("unreadable", row.Number32("unreadableCount")),
                ("outOfScope", row.Number32("outOfScopeCount")), ("notMatching", row.Number32("notMatchingCount")),
                ("labDays", NullableNumber(row, "labOverdueDays")), ("labCreated", CareImportPlan.LabCount(row, "labCreatedCount")),
                ("labOpen", CareImportPlan.LabCount(row, "labAlreadyOpenCount")), ("labSuppressed", CareImportPlan.LabCount(row, "labSuppressedCount")),
                ("labNotMatching", CareImportPlan.LabCount(row, "labNotMatchingCount")), ("nextVisitDays", NullableNumber(row, "nextVisitOverdueDays")));
        }

        foreach (var row in plan.Lookups)
        {
            await Exec("""
                INSERT INTO care.source_patient_lookup
                  (id, tenant_id, patient_key_system, patient_key_value, looked_up_by, looked_up_at, result, same_kana_count, same_birth_date_count, same_kana_and_birth_date_count)
                VALUES (@id, @tenant, @system, @value, @by, @at, @result, @kana, @birth, @both)
                """, cancellationToken, ("id", row.Uuid("id")), ("system", row.Text("patientKeySystem")), ("value", row.Text("patientKeyValue")),
                ("by", row.Id<StaffId>("lookedUpBy").Value), ("at", row.Timestamp("lookedUpAt")), ("result", row.Text("result")),
                ("kana", NullableNumber(row, "sameKanaCount")), ("birth", NullableNumber(row, "sameBirthDateCount")), ("both", NullableNumber(row, "sameKanaAndBirthDateCount")));
        }

        // 3. 台帳の登録と主担当の履歴（書き出しの状態のまま。登録は確かめの行を指すので、上の2の後。enrollment_guard は UPDATE だけを見る。実行・作業を指す外部キーは遅らせて照らす）。
        foreach (var e in plan.Enrollments.Values)
        {
            var row = e.Row;
            await Exec("""
                INSERT INTO care.enrollment
                  (id, tenant_id, patient_key_system, patient_key_value, program, status, primary_staff_id, started_at, started_by, ended_at, ended_by, end_reason, end_note,
                   last_run_id, last_source_state, source_state_since_run_id, still_matching_closed_task_id, identity_birth_date, version, still_matching_closed_lab_task_id,
                   confirmed_lookup_id)
                VALUES (@id, @tenant, @system, @value, @program, @status, @primary, @startedAt, @startedBy, @endedAt, @endedBy, @endReason, @endNote,
                        @lastRun, @lastState, @since, @stillMatching, @birthDate, @version, @stillMatchingLab, @confirmedLookup)
                """, cancellationToken, ("id", e.Id), ("system", e.Key.System), ("value", e.Key.Value), ("program", row.Text("program")), ("status", row.Text("status")),
                ("primary", row.NullableId<StaffId>("primaryStaffId")?.Value), ("startedAt", row.Timestamp("startedAt")), ("startedBy", row.Id<StaffId>("startedBy").Value),
                ("endedAt", row.NullableTimestamp("endedAt")), ("endedBy", row.NullableId<StaffId>("endedBy")?.Value), ("endReason", row.NullableText("endReason")),
                ("endNote", row.NullableText("endNote")), ("lastRun", row.NullableUuid("lastRunId")), ("lastState", row.NullableText("lastSourceState")),
                ("since", row.NullableUuid("sourceStateSinceRunId")), ("stillMatching", row.NullableUuid("stillMatchingClosedTaskId")),
                ("birthDate", row.IsNull("identityBirthDate") ? null : row.Date("identityBirthDate")), ("version", row.Number32("version")),
                ("stillMatchingLab", row.NullableUuid("stillMatchingClosedLabTaskId")), ("confirmedLookup", row.NullableUuid("confirmedLookupId")));

            foreach (var change in e.PrimaryStaffChanges)
            {
                await Exec("""
                    INSERT INTO care.enrollment_primary_staff_change (id, tenant_id, enrollment_id, enrollment_version, from_staff_id, to_staff_id, changed_at, changed_by)
                    VALUES (@id, @tenant, @enrollment, @version, @from, @to, @at, @by)
                    """, cancellationToken, ("id", change.Uuid("id")), ("enrollment", e.Id), ("version", change.Number32("enrollmentVersion")),
                    ("from", change.NullableId<StaffId>("fromStaffId")?.Value), ("to", change.NullableId<StaffId>("toStaffId")?.Value),
                    ("at", change.Timestamp("changedAt")), ("by", change.Id<StaffId>("changedBy").Value));
            }
        }

        // 4. 閉じた作業を1件ずつ（開いたまま入れ、子の行を入れてから閉じる）。5. 開いた作業と子の行。
        // 閉じた作業を先にするので、同じ患者の開いた作業と、一時的に開いた閉じた作業が重ならない（開いた作業は1つの部分一意）。
        foreach (var t in plan.Tasks.Values.Where(t => t.ClosedAt is not null).Concat(plan.Tasks.Values.Where(t => t.ClosedAt is null)))
        {
            await InsertTaskAsync(t, cancellationToken);
        }

        AddNotices(reader, plan);
    }

    private async System.Threading.Tasks.Task InsertTaskAsync(CareImportPlan.TaskEntry t, CancellationToken cancellationToken)
    {
        var row = t.Row;
        await Exec("""
            INSERT INTO care.task
              (id, tenant_id, kind, enrollment_id, patient_key_system, patient_key_value, status, assignee_staff_id, created_at, created_by_run_id, fact_fingerprint,
               outcome, outcome_appointment_ref, cancel_reason, closed_at, closed_by, close_note, last_run_id, last_match_state, version,
               lab_uncovered_count, lab_reasons_resolved, visit_or_booking_found)
            VALUES (@id, @tenant, @kind, @enrollment, @system, @value, 'open', @assignee, @createdAt, @createdBy, @fingerprint,
                    NULL, NULL, NULL, NULL, NULL, NULL, @lastRun, @lastState, @version, @labUncovered, @labResolved, @visitFound)
            """, cancellationToken, ("id", t.Id), ("kind", row.Text("kind")), ("enrollment", t.EnrollmentId), ("system", t.Key.System), ("value", t.Key.Value),
            ("assignee", row.NullableId<StaffId>("assigneeStaffId")?.Value), ("createdAt", row.Timestamp("createdAt")), ("createdBy", row.Uuid("createdByRunId")),
            ("fingerprint", row.NullableText("factFingerprint")), ("lastRun", row.NullableUuid("lastRunId")), ("lastState", row.NullableText("lastMatchState")),
            ("version", row.Number32("version")), ("labUncovered", CareImportPlan.LabCount(row, "labUncoveredCount")), ("labResolved", CareImportPlan.LabReasonsResolved(row)),
            ("visitFound", CareImportPlan.VisitOrBookingFound(row)));

        foreach (var trigger in t.Triggers)
        {
            await Exec("""
                INSERT INTO care.task_trigger
                  (tenant_id, task_id, seq, condition_kind, reference_basis, reference_ref, reference_date, threshold_days, elapsed_days, as_of_date)
                VALUES (@tenant, @task, @seq, @condition, @basis, @ref, @refDate, @threshold, @elapsed, @asOf)
                """, cancellationToken, ("task", t.Id), ("seq", trigger.Number32("seq")), ("condition", trigger.Text("conditionKind")),
                ("basis", trigger.Text("referenceBasis")), ("ref", trigger.NullableText("referenceRef")), ("refDate", trigger.Date("referenceDate")),
                ("threshold", trigger.Number32("thresholdDays")), ("elapsed", trigger.Number32("elapsedDays")), ("asOf", trigger.Date("asOfDate")));
        }

        foreach (var a in t.Assignments)
        {
            await Exec("""
                INSERT INTO care.task_assignment (id, tenant_id, task_id, from_staff_id, to_staff_id, kind, memo, changed_at, changed_by)
                VALUES (@id, @tenant, @task, @from, @to, @kind, @memo, @at, @by)
                """, cancellationToken, ("id", a.Uuid("id")), ("task", t.Id), ("from", a.NullableId<StaffId>("fromStaffId")?.Value), ("to", a.Id<StaffId>("toStaffId").Value),
                ("kind", a.Text("kind")), ("memo", a.NullableText("memo")), ("at", a.Timestamp("changedAt")), ("by", a.Id<StaffId>("changedBy").Value));
        }

        // 連絡の試みを先に、誤記の印を後に（印は同じ作業の試みを指す）。それぞれ記録した順。
        foreach (var c in t.Contacts.OrderBy(c => c.Text("entryKind") == "attempt" ? 0 : 1).ThenBy(c => c.Timestamp("recordedAt")).ThenBy(c => c.Uuid("id")))
        {
            await Exec("""
                INSERT INTO care.contact_attempt
                  (id, tenant_id, task_id, entry_kind, client_request_id, attempted_at, method, result, note, entered_in_error_of, recorded_at, recorded_by)
                VALUES (@id, @tenant, @task, @kind, @request, @attemptedAt, @method, @result, @note, @errorOf, @at, @by)
                """, cancellationToken, ("id", c.Uuid("id")), ("task", t.Id), ("kind", c.Text("entryKind")), ("request", c.Uuid("clientRequestId")),
                ("attemptedAt", c.NullableTimestamp("attemptedAt")), ("method", c.NullableText("method")), ("result", c.NullableText("result")),
                ("note", c.NullableText("note")), ("errorOf", c.NullableUuid("enteredInErrorOf")), ("at", c.Timestamp("recordedAt")), ("by", c.Id<StaffId>("recordedBy").Value));
        }

        if (t.ClosedAt is { } closedAt)
        {
            // task_guard が許す、開いた作業を閉じる更新（誰の作業か・作ったときの記録は変えない）。
            await Exec("""
                UPDATE care.task SET status = @status, outcome = @outcome, outcome_appointment_ref = @appointment, cancel_reason = @cancel, closed_at = @closedAt,
                                     closed_by = @closedBy, close_note = @note
                WHERE tenant_id = @tenant AND id = @id AND status = 'open'
                """, cancellationToken, ("id", t.Id), ("status", row.Text("status")), ("outcome", row.NullableText("outcome")),
                ("appointment", row.NullableText("outcomeAppointmentRef")), ("cancel", row.NullableText("cancelReason")), ("closedAt", closedAt),
                ("closedBy", row.Id<StaffId>("closedBy").Value), ("note", row.NullableText("closeNote")));
        }
    }

    /// <summary>取り込みの成功の出力に足す知らせ（17.6）。件数と規則の符号だけで、鍵の値・system は出さない。</summary>
    private void AddNotices(IPortableReader reader, CareImportPlan plan)
    {
        var version = reader.ManifestEntry("formatVersion") is JsonValue v && v.TryGetValue<int>(out var n) ? n : PortableFolderReader.CurrentVersion;
        if (version < SinceVersion)
        {
            // 古い目録からは、元に継続管理の記録があったかは分からないので、いつも出す（15.5 の orders.not_in_export と同じ考え方）。
            _notices.Add(new PortableNotice(Enrollment.Name, null, NotInExportRule));
            return;
        }

        var active = plan.Enrollments.Values.Where(e => e.Row.Text("status") == "active").ToList();
        if (active.Count == 0)
        {
            return;
        }

        var code = reader.ManifestEntry("tenant")?["code"] is JsonValue c && c.TryGetValue<string>(out var text) ? text : null;
        if (code is null || !sourceSystems.TryGet(code, out var system))
        {
            _notices.Add(new PortableNotice(Enrollment.Name, null, SourceNotConfiguredRule, active.Count));
        }
        else
        {
            var differs = active.Count(e => !string.Equals(e.Key.System, system, StringComparison.Ordinal));
            if (differs > 0)
            {
                _notices.Add(new PortableNotice(Enrollment.Name, null, KeySystemDiffersRule, differs));
            }
        }

        // 上の2つが出ないことは、鍵が同じ人を指すことを意味しない（17.2 の (2) の最後）。有効な登録があるときいつも出す。
        _notices.Add(new PortableNotice(Enrollment.Name, null, SourceIdentityNotVerifiedRule, active.Count));
    }

    private static int? NullableNumber(PortableRow row, string field) => row.IsNull(field) ? null : row.Number32(field);

    private static DateTimeOffset At(DateTime utc) => new(utc, TimeSpan.Zero);

    private System.Threading.Tasks.Task Write(IPortableWriter writer, PortableItemType itemType, string sql, CancellationToken cancellationToken) =>
        PortableSql.WriteAsync(unitOfWork, tenantContext, writer, itemType, sql, cancellationToken);

    private System.Threading.Tasks.Task Exec(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        PortableSql.ExecuteAsync(unitOfWork, tenantContext, sql, cancellationToken, parameters);
}

/// <summary>
/// 取り込む care の行を読み、書き出しの中だけで決まる決まり（tenant-export.md 17.5 の (P) と (B)）を確かめた結果。反していれば
/// <see cref="PortableImportException"/>（ファイル・行・項目・規則の符号だけ。値は出さない）。
/// 確かめの順は、行そのものの形 → 作業と登録の結び付き（鍵・重なり）→ 子の行（拾った理由・割当・連絡）→ 設定、とする
/// （細工が複数の規則に当たるときに、主の規則を先に出す）。
/// </summary>
internal sealed class CareImportPlan
{
    private static readonly HashSet<string> TaskStatuses = new(StringComparer.Ordinal) { "open", "done", "cancelled" };
    private static readonly HashSet<string> EnrollmentStatuses = new(StringComparer.Ordinal) { "active", "ended" };
    private static readonly HashSet<string> AssignmentKinds = new(StringComparer.Ordinal) { "assign", "handoff", "auto" };
    private static readonly string[] LabRunCounts = ["labCreatedCount", "labAlreadyOpenCount", "labSuppressedCount", "labNotMatchingCount"];
    private static readonly string LabTask = CareCodes.Code(CareTaskKind.MissedLabFollowUp);
    private static readonly string VisitTask = CareCodes.Code(CareTaskKind.MissedVisitFollowUp);
    private static readonly HashSet<string> EntryKinds = new(StringComparer.Ordinal) { "attempt", "retraction" };

    private CareImportPlan()
    {
    }

    /// <summary>似た患者の数の項目（care-enrollment.md 8.1）。</summary>
    internal static readonly string[] LookupCounts = ["sameKanaCount", "sameBirthDateCount", "sameKanaAndBirthDateCount"];

    internal sealed record EnrollmentEntry(PortableRow Row, Guid Id, SourcePatientKey Key)
    {
        /// <summary>主担当の履歴（登録の版の順）。</summary>
        public List<PortableRow> PrimaryStaffChanges { get; } = [];
    }

    internal sealed class TaskEntry(PortableRow row, Guid id, Guid enrollmentId, SourcePatientKey key, DateTime? closedAt)
    {
        public PortableRow Row { get; } = row;

        public Guid Id { get; } = id;

        public Guid EnrollmentId { get; } = enrollmentId;

        public SourcePatientKey Key { get; } = key;

        /// <summary>閉じた作業（done・cancelled）の閉じた日時。開いた作業は null。</summary>
        public DateTime? ClosedAt { get; } = closedAt;

        public List<PortableRow> Triggers { get; } = [];

        /// <summary>割当の履歴（changedAt・id の順）。</summary>
        public List<PortableRow> Assignments { get; } = [];

        public List<PortableRow> Contacts { get; } = [];
    }

    public List<PortableRow> SettingChanges { get; } = [];

    public Dictionary<Guid, PortableRow> Runs { get; } = [];

    public List<PortableRow> Lookups { get; } = [];

    public Dictionary<Guid, EnrollmentEntry> Enrollments { get; } = [];

    public Dictionary<Guid, TaskEntry> Tasks { get; } = [];

    public static CareImportPlan Read(IPortableReader reader)
    {
        var plan = new CareImportPlan();
        plan.ReadRuns(reader);
        plan.ReadLookups(reader);
        plan.ReadEnrollments(reader);
        plan.CheckConfirmations();
        plan.ReadPrimaryStaffChanges(reader);
        plan.ReadTasks(reader);
        plan.CheckStillMatching();
        plan.ReadTriggers(reader);
        plan.ReadAssignments(reader);
        plan.ReadContacts(reader);
        plan.ReadSettingChanges(reader);
        return plan;
    }

    private void ReadRuns(IPortableReader reader)
    {
        foreach (var row in reader.Rows(CareSupportPortableSection.ExtractionRun))
        {
            if (!Runs.TryAdd(row.Uuid("id"), row))
            {
                throw row.Violation("id", "value.duplicate");
            }

            var outcome = Code(row, "outcome", "completed", "source_failed");

            // 検査漏れの日数と件数（ck_extraction_run_lab と同じ決まり。missed-lab-follow-up.md 6.1）。使っていない・読めなかった実行の件数は0。
            int? days = row.IsNull("labOverdueDays") ? null : row.Number32("labOverdueDays");
            if (days is < 1 or > LabRules.MaxDays)
            {
                throw row.Violation("labOverdueDays", "value.out_of_range");
            }

            foreach (var field in LabRunCounts)
            {
                var count = LabCount(row, field);
                if (count < 0 || (count > 0 && (days is null || outcome != "completed")))
                {
                    throw row.Violation(field, "value.invalid");
                }
            }

            // 次回の目安の日数（ck_extraction_run_next_visit と同じ決まり。next-visit-follow-up.md 6.2）。
            if (!row.IsNull("nextVisitOverdueDays") && row.Number32("nextVisitOverdueDays") is < 1 or > ExtractionRules.MaxDays)
            {
                throw row.Violation("nextVisitOverdueDays", "value.out_of_range");
            }
        }
    }

    /// <summary>検査漏れの件数の項目。版29以下の書き出しにはなく、0として読む。</summary>
    internal static int LabCount(PortableRow row, string field) => row.IsNull(field) ? 0 : row.Number32(field);

    /// <summary>「理由の指示はすべて済んだ」の印。版29以下の書き出しにはなく、なしとして読む。</summary>
    internal static bool LabReasonsResolved(PortableRow row) => !row.IsNull("labReasonsResolved") && row.Bool("labReasonsResolved");

    /// <summary>「先の予定か、作業の後の受診がある」の値。版32以下の書き出しにはなく、確かめていないとして読む。</summary>
    internal static bool VisitOrBookingFound(PortableRow row) => !row.IsNull("visitOrBookingFound") && row.Bool("visitOrBookingFound");

    private void ReadLookups(IPortableReader reader)
    {
        var ids = new HashSet<Guid>();
        foreach (var row in reader.Rows(CareSupportPortableSection.SourcePatientLookup))
        {
            if (!ids.Add(row.Uuid("id")))
            {
                throw row.Violation("id", "value.duplicate");
            }

            _ = KeyOf(row);

            // 似た患者の数は0以上で、患者をちょうど1人読めたときだけ持つ（表の CHECK と同じ決まりを、先に符号で止める）。
            var readable = row.Text("result") == CareCodes.Code(SourceState.Readable);
            foreach (var field in LookupCounts.Where(f => !row.IsNull(f)))
            {
                if (!readable || row.Number32(field) < 0)
                {
                    throw row.Violation(field, "value.invalid");
                }
            }

            Lookups.Add(row);
        }
    }

    /// <summary>
    /// 登録が指す確かめ（care-enrollment.md 8.4）：書き出しの中にあり、同じ患者・同じ職員の、読めた確かめで、1つの確かめを2つの登録が指さない。
    /// 確かめと登録の時刻の前後・30分の期限は確かめない（確かめの時刻は DB、登録の時刻はアプリの時計で付くので、正しいデータでも逆になりうる）。
    /// </summary>
    private void CheckConfirmations()
    {
        var lookups = Lookups.ToDictionary(l => l.Uuid("id"));
        var used = new HashSet<Guid>();
        foreach (var e in Enrollments.Values)
        {
            if (e.Row.NullableUuid("confirmedLookupId") is not { } id)
            {
                continue;
            }

            if (!lookups.TryGetValue(id, out var lookup))
            {
                throw e.Row.Violation("confirmedLookupId", "reference.missing");
            }

            if (KeyOf(lookup) != e.Key || lookup.Id<StaffId>("lookedUpBy") != e.Row.Id<StaffId>("startedBy") || lookup.Text("result") != CareCodes.Code(SourceState.Readable))
            {
                throw e.Row.Violation("confirmedLookupId", "care.confirmation_mismatch");
            }

            if (!used.Add(id))
            {
                throw e.Row.Violation("confirmedLookupId", "value.duplicate");
            }
        }
    }

    /// <summary>
    /// 主担当の履歴（8.4）：版の順に続き（前の行の「後」が次の行の「前」）、最後の「後」がいまの主担当と同じで、版が登録の版を超えない。版1の行に「前」はない。
    /// 確かめを指す登録には必ず版1の行がある（履歴を消した細工を止める）。確かめを指さない、前からある登録は、履歴がないか途中から持つ（最初の行の「前」は照らさない）。
    /// </summary>
    private void ReadPrimaryStaffChanges(IPortableReader reader)
    {
        var ids = new HashSet<Guid>();
        foreach (var row in reader.Rows(CareSupportPortableSection.EnrollmentPrimaryStaffChange))
        {
            if (!ids.Add(row.Uuid("id")))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (!Enrollments.TryGetValue(row.Uuid("enrollmentId"), out var enrollment))
            {
                throw row.Violation("enrollmentId", "reference.missing");
            }

            enrollment.PrimaryStaffChanges.Add(row);
        }

        const string Broken = "care.primary_staff_history_mismatch";
        foreach (var e in Enrollments.Values)
        {
            var changes = e.PrimaryStaffChanges;
            changes.Sort((a, b) => a.Number32("enrollmentVersion").CompareTo(b.Number32("enrollmentVersion")));
            for (var i = 0; i < changes.Count; i++)
            {
                var (row, version) = (changes[i], changes[i].Number32("enrollmentVersion"));
                var (from, to) = (row.NullableId<StaffId>("fromStaffId"), row.NullableId<StaffId>("toStaffId"));
                if (version < 1 || version > e.Row.Number32("version") || (i > 0 && version == changes[i - 1].Number32("enrollmentVersion")))
                {
                    throw row.Violation("enrollmentVersion", Broken);
                }

                if (version == 1 ? from is not null : from == to || (i > 0 && from != changes[i - 1].NullableId<StaffId>("toStaffId")))
                {
                    throw row.Violation("fromStaffId", Broken);
                }
            }

            if (changes.Count > 0 && changes[^1].NullableId<StaffId>("toStaffId") != e.Row.NullableId<StaffId>("primaryStaffId"))
            {
                throw e.Row.Violation("primaryStaffId", Broken);
            }

            if (!e.Row.IsNull("confirmedLookupId") && (changes.Count == 0 || changes[0].Number32("enrollmentVersion") != 1))
            {
                throw e.Row.Violation("confirmedLookupId", Broken);
            }
        }
    }

    private void ReadEnrollments(IPortableReader reader)
    {
        var active = new HashSet<(string, string, string)>();
        foreach (var row in reader.Rows(CareSupportPortableSection.Enrollment))
        {
            var id = row.Uuid("id");
            var key = KeyOf(row);
            var status = Code(row, "status", [.. EnrollmentStatuses]);
            RequireRun(row, "lastRunId", nullable: true);
            RequireRun(row, "sourceStateSinceRunId", nullable: true);
            if (!Enrollments.TryAdd(id, new EnrollmentEntry(row, id, key)))
            {
                throw row.Violation("id", "value.duplicate");
            }

            // 同じ鍵・同じ管理の種類の有効な登録は1つ（DB の部分一意を、先に符号で止める）。
            if (status == "active" && !active.Add((key.System, key.Value, row.Text("program"))))
            {
                throw row.Violation("patientKeyValue", "value.duplicate");
            }
        }
    }

    private void ReadTasks(IPortableReader reader)
    {
        var rows = reader.Rows(CareSupportPortableSection.Task);
        var entries = new List<TaskEntry>();
        foreach (var row in rows)
        {
            var id = row.Uuid("id");
            var key = KeyOf(row);
            var status = Code(row, "status", [.. TaskStatuses]);
            var enrollmentId = row.Uuid("enrollmentId");
            if (!Enrollments.TryGetValue(enrollmentId, out var enrollment))
            {
                throw row.Violation("enrollmentId", "reference.missing");
            }

            // 作業の鍵は、作業が指す登録の鍵と同じ（HZ-313。DB の複合の外部キーの前に、符号で止める）。
            if (enrollment.Key != key)
            {
                throw row.Violation("patientKeyValue", "care.task_patient_key_mismatch");
            }

            RequireRun(row, "createdByRunId", nullable: false);
            RequireRun(row, "lastRunId", nullable: true);
            var closedAt = row.NullableTimestamp("closedAt");
            if ((status == "open") != (closedAt is null))
            {
                throw row.Violation("closedAt", "value.invalid");
            }

            // 「本人が受診を望まない」で閉じた作業はメモがある（DB の CHECK ck_task_note_required の前に、符号で止める）。
            // 「その他」の閉じ方・取消・連絡のメモは確かめない。前の API はメモなしで受け付けていたので、前の書き出しはそうした行を正しく含みうる（17.11）。
            if (row.NullableText("outcome") == "declined" && row.NullableText("closeNote") is null)
            {
                throw row.Violation("closeNote", "care.close_note_required");
            }

            CheckKind(row);

            var entry = new TaskEntry(row, id, enrollmentId, key, closedAt);
            if (!Tasks.TryAdd(id, entry))
            {
                throw row.Violation("id", "value.duplicate");
            }

            entries.Add(entry);
        }

        // 同じ鍵・同じ種類の開いた作業は1つ。
        var open = new HashSet<(string, string, string)>();
        foreach (var entry in entries.Where(e => e.ClosedAt is null))
        {
            if (!open.Add((entry.Key.System, entry.Key.Value, entry.Row.Text("kind"))))
            {
                throw entry.Row.Violation("patientKeyValue", "value.duplicate");
            }
        }
    }

    /// <summary>
    /// 作業の種類と、指紋・閉じ方・検査漏れの印の組（DB の CHECK ck_task_fingerprint・ck_task_outcome_kind・ck_task_lab_state の前に、符号で止める。
    /// missed-lab-follow-up.md 6.1）。
    /// </summary>
    private static void CheckKind(PortableRow row)
    {
        var lab = Code(row, "kind", VisitTask, LabTask) == LabTask;
        if (lab != row.IsNull("factFingerprint"))
        {
            throw row.Violation("factFingerprint", "value.invalid");
        }

        var outcome = row.NullableText("outcome");
        var resolved = LabReasonsResolved(row);
        if (outcome == (lab ? CareCodes.Code(TaskOutcome.VisitConfirmed) : CareCodes.Code(TaskOutcome.LabResolved)))
        {
            throw row.Violation("outcome", "value.invalid");
        }

        var uncovered = LabCount(row, "labUncoveredCount");
        if (uncovered < 0 || (!lab && uncovered != 0))
        {
            throw row.Violation("labUncoveredCount", "value.invalid");
        }

        // 印は、検査漏れの作業で、最後の抽出が「もう当たらない」としたときだけ付く。「結果を確かめた」で閉じた作業には必ずある（HZ-223）。
        if ((resolved && (!lab || row.NullableText("lastMatchState") != CareCodes.Code(MatchState.NoLongerMatching)))
            || (!resolved && outcome == CareCodes.Code(TaskOutcome.LabResolved)))
        {
            throw row.Violation("labReasonsResolved", "value.invalid");
        }

        // 「先の予定か、作業の後の受診がある」は、受診中断の作業で、最後の抽出が判定できたときだけ（ck_task_visit_found。next-visit-follow-up.md 6.1）。
        if (VisitOrBookingFound(row)
            && (lab || row.NullableText("lastMatchState") is not { } state || (state != CareCodes.Code(MatchState.Matching) && state != CareCodes.Code(MatchState.NoLongerMatching))))
        {
            throw row.Violation("visitOrBookingFound", "value.invalid");
        }
    }

    /// <summary>「閉じた後も条件に当たり続けている」の作業は、この登録の閉じた（対応済みの）、その列の種類の作業。この登録のものであることは DB の外部キーが2つ目の守り（#1019）、対応済みであることはアプリだけの守り。</summary>
    private void CheckStillMatching()
    {
        foreach (var e in Enrollments.Values)
        {
            foreach (var (field, kind) in new[] { ("stillMatchingClosedTaskId", VisitTask), ("stillMatchingClosedLabTaskId", LabTask) })
            {
                if (e.Row.NullableUuid(field) is { } taskId
                    && (!Tasks.TryGetValue(taskId, out var task) || task.EnrollmentId != e.Id || task.Row.Text("status") != "done" || task.Row.Text("kind") != kind))
                {
                    throw e.Row.Violation(field, "care.still_matching_task_mismatch");
                }
            }
        }
    }

    private void ReadTriggers(IPortableReader reader)
    {
        foreach (var row in reader.Rows(CareSupportPortableSection.TaskTrigger))
        {
            var task = RequireTask(row);

            // 拾った理由の基準日は、作業を作った実行の基準日と同じ。
            if (row.Date("asOfDate") != Runs[task.Row.Uuid("createdByRunId")].Date("asOfDate"))
            {
                throw row.Violation("asOfDate", "care.trigger_mismatch");
            }

            // 検査漏れの作業の理由は検査漏れの条件だけ、受診中断の作業の理由は受診中断の条件だけ（基準との組は ck_task_trigger_lab_basis）。
            var labTask = task.Row.Text("kind") == LabTask;
            if ((row.Text("conditionKind") == CareCodes.Code(ConditionKind.LabOrderWithoutResult)) != labTask
                || (row.Text("referenceBasis") == CareCodes.Code(ReferenceBasis.LabOrder)) != labTask)
            {
                throw row.Violation("conditionKind", "care.trigger_mismatch");
            }

            // 次回の目安の条件と基準は必ず組で、参照があり、作業に1行まで（ck_task_trigger_guide_basis・ck_task_trigger_reference・ux_task_trigger_next_visit。
            // next-visit-follow-up.md 6.2）。目安が本体にあるか・時刻の前後は照らさない（連携元は別の電子カルテでもありうる。正しい書き出しを拒まない）。
            var guide = IsGuideReason(row);
            if (guide != (row.Text("referenceBasis") == CareCodes.Code(ReferenceBasis.NextVisitGuide)))
            {
                throw row.Violation("referenceBasis", "care.trigger_mismatch");
            }

            if (guide && (row.IsNull("referenceRef") || task.Triggers.Exists(IsGuideReason)))
            {
                throw row.Violation("referenceRef", "care.trigger_mismatch");
            }

            // 検査漏れの理由は、指示ごとに1行（ux_task_trigger_lab_order）。
            if (labTask && task.Triggers.Exists(t => t.NullableText("referenceRef") == row.NullableText("referenceRef")))
            {
                throw row.Violation("referenceRef", "care.trigger_mismatch");
            }

            task.Triggers.Add(row);
        }

        foreach (var task in Tasks.Values)
        {
            // 拾った理由は1行以上で、seq が1から欠けずに続く。
            if (task.Triggers.Count == 0)
            {
                throw task.Row.Violation("id", "care.trigger_mismatch");
            }

            // 次回の目安で拾った作業を「受診を確かめた」で閉じられるのは、先の予定か受診を確かめたときだけ（5.5。DB の CHECK には置けない2つの表の決まり）。
            // 目安の理由がない作業には確かめない（前からある正しいデータを拒まない）。
            if (task.Row.NullableText("outcome") == CareCodes.Code(TaskOutcome.VisitConfirmed) && !VisitOrBookingFound(task.Row) && task.Triggers.Exists(IsGuideReason))
            {
                throw task.Row.Violation("visitOrBookingFound", "value.invalid");
            }

            task.Triggers.Sort((a, b) => a.Number32("seq").CompareTo(b.Number32("seq")));
            for (var i = 0; i < task.Triggers.Count; i++)
            {
                if (task.Triggers[i].Number32("seq") != i + 1)
                {
                    throw task.Triggers[i].Violation("seq", "care.trigger_mismatch");
                }
            }
        }
    }

    private static bool IsGuideReason(PortableRow row) => row.Text("conditionKind") == CareCodes.Code(ConditionKind.NextVisitUnbooked);

    private void ReadAssignments(IPortableReader reader)
    {
        var ids = new HashSet<Guid>();
        foreach (var row in reader.Rows(CareSupportPortableSection.TaskAssignment))
        {
            if (!ids.Add(row.Uuid("id")))
            {
                throw row.Violation("id", "value.duplicate");
            }

            Code(row, "kind", [.. AssignmentKinds]);
            RequireTask(row).Assignments.Add(row);
        }

        foreach (var task in Tasks.Values)
        {
            task.Assignments.Sort((a, b) => a.Timestamp("changedAt") != b.Timestamp("changedAt")
                ? a.Timestamp("changedAt").CompareTo(b.Timestamp("changedAt"))
                : a.Uuid("id").CompareTo(b.Uuid("id")));
            StaffId? current = null;
            foreach (var row in task.Assignments)
            {
                // 閉じた作業は割当・引継ぎを受け付けない（通常の書き込みは WHERE status='open'）。
                if (task.ClosedAt is { } closedAt && row.Timestamp("changedAt") > closedAt)
                {
                    throw row.Violation("changedAt", "care.assignment_after_close");
                }

                // 最初の行は前の担当がない（assign・auto）。2行目からは引継ぎで、前の担当は前の行の担当。
                var kind = row.Text("kind");
                var from = row.NullableId<StaffId>("fromStaffId");
                var consistent = current is null
                    ? from is null && kind is "assign" or "auto"
                    : kind == "handoff" && from == current;
                if (!consistent)
                {
                    throw row.Violation("fromStaffId", "care.assignment_history_inconsistent");
                }

                current = row.Id<StaffId>("toStaffId");
            }

            // 作業の担当は、割当の履歴の最後の担当（行がなければ担当なし）。
            if (task.Row.NullableId<StaffId>("assigneeStaffId") != current)
            {
                throw task.Row.Violation("assigneeStaffId", "care.assignment_history_inconsistent");
            }
        }
    }

    private void ReadContacts(IPortableReader reader)
    {
        var rows = new Dictionary<Guid, (PortableRow Row, Guid Task, string Kind)>();
        var requests = new HashSet<Guid>();
        var retracted = new HashSet<Guid>();
        foreach (var row in reader.Rows(CareSupportPortableSection.ContactAttempt))
        {
            var task = RequireTask(row);
            var kind = Code(row, "entryKind", [.. EntryKinds]);
            if (!rows.TryAdd(row.Uuid("id"), (row, task.Id, kind)))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (!requests.Add(row.Uuid("clientRequestId")))
            {
                throw row.Violation("clientRequestId", "value.duplicate");
            }

            // 閉じた作業には連絡の試みを追記できない。取り込みは子の行を閉じる前に入れるのでトリガー（ZC005）が効かない。アプリで確かめる。
            if (kind == "attempt" && task.ClosedAt is { } closedAt && row.Timestamp("recordedAt") > closedAt)
            {
                throw row.Violation("recordedAt", "care.attempt_after_close");
            }

            task.Contacts.Add(row);
        }

        foreach (var (_, entry) in rows.Where(r => r.Value.Kind == "retraction"))
        {
            var row = entry.Row;
            var target = row.NullableUuid("enteredInErrorOf");

            // 誤記の印は、同じ作業の行を指す（別の作業の行・ない行は reference.missing）。印の行には印を付けない。
            if (target is not { } targetId || !rows.TryGetValue(targetId, out var attempt) || attempt.Task != entry.Task)
            {
                throw row.Violation("enteredInErrorOf", "reference.missing");
            }

            if (attempt.Kind != "attempt")
            {
                throw row.Violation("enteredInErrorOf", "care.retraction_of_retraction");
            }

            if (!retracted.Add(targetId))
            {
                throw row.Violation("enteredInErrorOf", "value.duplicate");
            }

            // 印は、印を付けた試みを記録した後に付ける（閉じた後でもよい）。
            if (row.Timestamp("recordedAt") < attempt.Row.Timestamp("recordedAt"))
            {
                throw row.Violation("recordedAt", "care.time_out_of_order");
            }
        }
    }

    private void ReadSettingChanges(IPortableReader reader)
    {
        var ids = new HashSet<Guid>();
        var rows = reader.Rows(CareSupportPortableSection.SettingChange);
        foreach (var row in rows)
        {
            if (!ids.Add(row.Uuid("id")))
            {
                throw row.Violation("id", "value.duplicate");
            }

            // 値は、取り込み先のいまの定義で読み直す。読めなければ拒む（取り込み先で黙って FailSafe に倒れないため。care-followup.md 7.1）。
            var key = row.Text("key");
            if (!CareSettingKeys.IsKnown(key))
            {
                throw row.Violation("key", "care.setting_invalid");
            }

            if (!SettingValueReadable(key, row.NullableText("value")))
            {
                throw row.Violation("value", "care.setting_invalid");
            }

            SettingChanges.Add(row);
        }

        // キーごとに revision が1から欠けずに続き、oldValue は前の行の value（最初の行は null）。
        foreach (var group in SettingChanges.GroupBy(r => r.Text("key"), StringComparer.Ordinal))
        {
            string? previous = null;
            var expected = 1L;
            foreach (var row in group.OrderBy(r => r.Number("revision")))
            {
                if (row.Number("revision") != expected || !SameJson(row.NullableText("oldValue"), previous))
                {
                    throw row.Violation("revision", "care.setting_history_inconsistent");
                }

                previous = row.NullableText("value");
                expected++;
            }
        }
    }

    private static bool SettingValueReadable(string key, string? stored)
    {
        if (stored is null)
        {
            return true; // 既定に戻した変更
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            return CareSettingKeys.DayRanges.ContainsKey(key)
                ? CareSettingKeys.TryParseDays(key, document.RootElement, out _, out _)
                : CareSettingKeys.TryParseVisitClasses(document.RootElement, out _, out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool SameJson(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(a), JsonNode.Parse(b));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static SourcePatientKey KeyOf(PortableRow row) =>
        SourcePatientKey.TryCreate(row.Text("patientKeySystem"), row.Text("patientKeyValue"), out var key)
            ? key
            : throw row.Violation("patientKeyValue", "value.invalid");

    private static string Code(PortableRow row, string field, params string[] allowed)
    {
        var value = row.Text(field);
        return allowed.Contains(value, StringComparer.Ordinal) ? value : throw row.Violation(field, "value.invalid");
    }

    private void RequireRun(PortableRow row, string field, bool nullable)
    {
        var run = nullable ? row.NullableUuid(field) : row.Uuid(field);
        if (run is { } id && !Runs.ContainsKey(id))
        {
            throw row.Violation(field, "reference.missing");
        }
    }

    private TaskEntry RequireTask(PortableRow row) =>
        Tasks.TryGetValue(row.Uuid("taskId"), out var task) ? task : throw row.Violation("taskId", "reference.missing");
}
