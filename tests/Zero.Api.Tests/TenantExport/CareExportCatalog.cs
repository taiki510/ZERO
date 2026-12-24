namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 診療支援層（care）の表の割り当て（tenant-export.md 17.4。#560）。実装の定数は読まず、設計メモの表をそのまま写した。
/// Table = 表、ItemType = 項目の種類（null は書き出さず作り直す）、File = ファイル、OrderBy = 並べ方の鍵（DB の列名）。
/// </summary>
internal static class CareExportCatalog
{
    internal sealed record CareTable(string Table, string? ItemType, string? File, string OrderBy);

    internal static readonly CareTable[] Tables =
    [
        new("care.setting_change", "care.setting_change", "care/setting_change.ndjson", "key, revision"),
        new("care.setting", null, null, "key"),
        new("care.extraction_run", "care.extraction_run", "care/extraction_run.ndjson", "id"),
        new("care.enrollment", "care.enrollment", "care/enrollment.ndjson", "id"),
        new("care.task", "care.task", "care/task.ndjson", "id"),
        new("care.task_trigger", "care.task_trigger", "care/task_trigger.ndjson", "task_id, seq"),
        new("care.task_assignment", "care.task_assignment", "care/task_assignment.ndjson", "task_id, changed_at, id"),
        new("care.contact_attempt", "care.contact_attempt", "care/contact_attempt.ndjson", "task_id, recorded_at, id"),
        new("care.source_patient_lookup", "care.source_patient_lookup", "care/source_patient_lookup.ndjson", "id"),
        new("care.enrollment_primary_staff_change", "care.enrollment_primary_staff_change", "care/enrollment_primary_staff_change.ndjson", "id"), // #557（care-enrollment.md 8.4）
    ];

    internal static IEnumerable<CareTable> Exported => Tables.Where(t => t.File is not null);
}
