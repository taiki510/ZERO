using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.CareSupport;

/// <summary>
/// 作業への書き込みの API（docs/specs/care-followup.md 8.2節）。判定の順は、認証 → 操作の権限（403）→ 対象の取得（404。別の医療機関の ID は
/// 存在しない ID と1バイトも違わない応答）→ 入力の検査（400）→ 患者の鍵の照らし（409 patient-mismatch。拒んだことを監査に残す）→ 閉じた作業（409）
/// → 版（409）→ 業務の判断。作業の行はロックしてから読む（同じ作業への書き込みを1つずつにする）。
/// </summary>
internal static class CareTaskEndpoints
{
    private static readonly string Open = CareCodes.Code(CareTaskStatus.Open);

    /// <summary>
    /// 書き込みの前の共通の確かめ。成功なら、作業の単位のトランザクションを開いたまま、ロックした作業の行を返す。失敗なら取り消して応答を返す。
    /// </summary>
    private static async Task<(TaskRow? Task, IResult? Error)> PrepareAsync(
        CareDb care, IAuditRecorder audit, IStaffDirectory staff, Guid taskId, RequestBody input, SourcePatientKey? key, bool allowClosed, int? expectedVersion,
        CancellationToken ct)
    {
        var unitOfWork = care.UnitOfWork;
        await unitOfWork.BeginAsync(ct);
        await care.LockTaskAsync(taskId, ct);
        var task = await care.Db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return (null, CareInput.NotFound());
        }

        if (input.ErrorResult() is not null || key is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return (null, input.ErrorResult() ?? Results.ValidationProblem(input.Errors));
        }

        if (!string.Equals(task.PatientKeySystem, key.Value.System, StringComparison.Ordinal) || !string.Equals(task.PatientKeyValue, key.Value.Value, StringComparison.Ordinal))
        {
            // 取り違えの防止（6.5節。CASE-02-S2、HZ-001）。拒んだことを監査に残す（本文に作業の実際の患者を入れない）。
            await CareInput.RecordPatientMismatchAsync(audit, new AuditTarget(AuditTargetType.CareTask, new AuditTargetId(task.Id)));
            return (null, CareInput.PatientMismatch());
        }

        if (!allowClosed && task.Status != Open)
        {
            await unitOfWork.RollbackAsync(ct);
            return (null, CareInput.TaskClosed());
        }

        if (expectedVersion is { } version && version != task.Version)
        {
            var lastChange = await LastChangeAsync(care, staff, task, ct);
            await unitOfWork.RollbackAsync(ct);
            return (null, CareInput.VersionConflict(lastChange));
        }

        return (task, null);
    }

    /// <summary>
    /// 409 version-conflict に添える「最後に変えた職員・日時・自分か」（12.11 の3、UI-6-7）。作業の版を進めるのは割当・引継ぎと閉じる・取り消すだけなので、
    /// その2つの最後のものを返す。ここに来るのは、操作の権限があり（403 でない）、同じ医療機関の作業が見つかり（404 でない）、患者の鍵も合った要求だけ。
    /// </summary>
    private static async Task<object?> LastChangeAsync(CareDb care, IStaffDirectory staff, TaskRow task, CancellationToken ct)
    {
        var assignment = await care.Db.TaskAssignments.AsNoTracking().Where(a => a.TaskId == task.Id)
            .OrderByDescending(a => a.ChangedAt).ThenByDescending(a => a.Id).FirstOrDefaultAsync(ct);
        (StaffId By, DateTimeOffset At, string Kind)? last = assignment is null ? null : (assignment.ChangedBy, assignment.ChangedAt, assignment.Kind);
        if (task.ClosedAt is { } closedAt && task.ClosedBy is { } closedBy && (last is null || closedAt >= last.Value.At))
        {
            last = (closedBy, closedAt, task.Status == "cancelled" ? "cancelled" : "closed");
        }

        if (last is not { } change)
        {
            return null;
        }

        var names = await staff.GetDisplayNamesAsync([change.By], ct);
        return new { displayName = names.GetValueOrDefault(change.By), changedAt = change.At, isCurrentUser = change.By == care.CurrentStaff, kind = change.Kind };
    }

    private static AuditTarget TargetOf(Guid taskId) => new(AuditTargetType.CareTask, new AuditTargetId(taskId));

    // ---- 割当・引継ぎ（POST /tasks/{taskId}/assignment） ----

    public static async Task<IResult> AssignAsync(Guid taskId, JsonElement body, CareDb care, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey", "expectedVersion", "toStaffId", "memo");
        var key = CareInput.ReadPatientKey(input);
        var version = CareInput.ReadInt(input, "expectedVersion", "読んだときの版（expectedVersion）を指定してください");
        var to = CareInput.ReadGuid(input, "toStaffId", "担当にする職員の指定が正しくありません");
        var memo = CareInput.ReadNote(input, "memo");
        var (task, error) = await PrepareAsync(care, audit, staff, taskId, input, key, allowClosed: false, version, ct);
        if (task is null)
        {
            return error!;
        }

        var toStaff = new StaffId(to!.Value);
        if (!await staff.CanStaffPerformAsync(toStaff, Operation.CareTaskHandle, ct))
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.InvalidAssignee();
        }

        if (task.AssigneeStaffId == toStaff)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.Problem(StatusCodes.Status409Conflict, "already-assignee", "その職員はすでにこの作業の担当です");
        }

        var kind = task.AssigneeStaffId is null ? AssignmentKind.Assign : AssignmentKind.Handoff;
        var latest = await care.Db.TaskAssignments.AsNoTracking().Where(a => a.TaskId == taskId).MaxAsync(a => (DateTimeOffset?)a.ChangedAt, ct);
        var changedAt = CareDb.After(latest, care.Now());
        care.Db.TaskAssignments.Add(new TaskAssignmentRow
        {
            Id = Guid.CreateVersion7(), TaskId = taskId, FromStaffId = task.AssigneeStaffId, ToStaffId = toStaff, Kind = CareCodes.Code(kind), Memo = memo,
            ChangedAt = changedAt, ChangedBy = care.CurrentStaff,
        });
        await care.Db.SaveChangesAsync(ct);
        var updated = await care.ExecuteAsync($"""
            UPDATE care.task SET assignee_staff_id = {toStaff.Value}, version = version + 1
            WHERE tenant_id = {care.Tenant} AND id = {taskId} AND status = 'open' AND version = {task.Version}
            """, ct);
        if (updated != 1)
        {
            throw new InvalidOperationException("ロックした作業の行を更新できませんでした（起きないはずの食い違い）。");
        }

        audit.Record(new AuditEvent(kind == AssignmentKind.Assign ? AuditAction.CareTaskAssigned : AuditAction.CareTaskHandedOff, AuditOutcome.Succeeded) { Target = TargetOf(taskId) });
        await care.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new { taskId, version = task.Version + 1, assigneeStaffId = toStaff.Value, kind = CareCodes.Code(kind) });
    }

    // ---- 連絡の試み（POST /tasks/{taskId}/contacts） ----

    public static async Task<IResult> ContactAsync(Guid taskId, JsonElement body, CareDb care, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey", "clientRequestId", "attemptedAt", "method", "result", "note");
        var key = CareInput.ReadPatientKey(input);
        var requestId = CareInput.ReadGuid(input, "clientRequestId", "送信の識別子（clientRequestId）が正しくありません");
        var attemptedAt = CareInput.ReadDateTime(input, "attemptedAt", "試みた日時（オフセットつき）が正しくありません");
        var method = CareInput.ReadCode<ContactMethod>(input, "method", "連絡の方法を選んでください");
        var result = CareInput.ReadCode<ContactResult>(input, "result", "連絡の結果を選んでください");

        // 方法か結果が「その他」ならメモ必須（12.11 の7、REQ-807 の4）。DB の CHECK にはしない（前からある行を止めない。tenant-export.md 17.11）。
        var note = CareInput.ReadNote(input, "note", required: method == ContactMethod.Other || result == ContactResult.Other);
        var (task, error) = await PrepareAsync(care, audit, staff, taskId, input, key, allowClosed: true, expectedVersion: null, ct);
        if (task is null)
        {
            return error!;
        }

        var methodCode = CareCodes.Code(method!.Value);
        var resultCode = CareCodes.Code(result!.Value);

        // 二重送信（8.2節）：前の記録の作業・種類・中身がすべて同じときだけ、前の結果を返す。違えば何も書かずに 409（別の患者の記録を返さない）。
        var existing = await care.Db.ContactAttempts.AsNoTracking().SingleOrDefaultAsync(c => c.ClientRequestId == requestId!.Value, ct);
        if (existing is not null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            var same = existing.TaskId == taskId && existing.EntryKind == "attempt" && existing.AttemptedAt == attemptedAt
                && existing.Method == methodCode && existing.Result == resultCode && string.Equals(existing.Note, note, StringComparison.Ordinal);
            return same ? Results.Ok(AttemptBody(existing)) : ClientRequestIdReused();
        }

        if (task.Status != Open)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.TaskClosed();
        }

        var now = care.Now();
        if (attemptedAt > now)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.Problem(StatusCodes.Status422UnprocessableEntity, "attempted-at-in-future", "試みた日時が、いまより後になっています");
        }

        var row = new ContactAttemptRow
        {
            Id = Guid.CreateVersion7(), TaskId = taskId, EntryKind = "attempt", ClientRequestId = requestId!.Value, AttemptedAt = attemptedAt, Method = methodCode,
            Result = resultCode, Note = note, RecordedAt = now, RecordedBy = care.CurrentStaff,
        };
        care.Db.ContactAttempts.Add(row);
        audit.Record(new AuditEvent(AuditAction.CareContactRecorded, AuditOutcome.Succeeded) { Target = TargetOf(taskId) });
        return await SaveCreatedAsync(care, row, ct);
    }

    // ---- 誤記の印（POST /tasks/{taskId}/contacts/{attemptId}/retraction） ----

    public static async Task<IResult> RetractAsync(Guid taskId, Guid attemptId, JsonElement body, CareDb care, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey", "clientRequestId", "reason");
        var key = CareInput.ReadPatientKey(input);
        var requestId = CareInput.ReadGuid(input, "clientRequestId", "送信の識別子（clientRequestId）が正しくありません");
        var reason = CareInput.ReadNote(input, "reason", required: true);
        var (task, error) = await PrepareAsync(care, audit, staff, taskId, input, key, allowClosed: true, expectedVersion: null, ct);
        if (task is null)
        {
            return error!;
        }

        var existing = await care.Db.ContactAttempts.AsNoTracking().SingleOrDefaultAsync(c => c.ClientRequestId == requestId!.Value, ct);
        if (existing is not null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            var same = existing.TaskId == taskId && existing.EntryKind == "retraction" && existing.EnteredInErrorOf == attemptId
                && string.Equals(existing.Note, reason, StringComparison.Ordinal);
            return same ? Results.Ok(AttemptBody(existing)) : ClientRequestIdReused();
        }

        // 同じ作業の行しか指せない（別の作業・別の医療機関・存在しないは 404。5.2節の複合の外部キーと同じ守り）。
        var target = await care.Db.ContactAttempts.AsNoTracking().SingleOrDefaultAsync(c => c.TaskId == taskId && c.Id == attemptId, ct);
        if (target is null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.NotFound();
        }

        if (target.EntryKind != "attempt")
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.Problem(StatusCodes.Status422UnprocessableEntity, "not-an-attempt", "誤記の印には印を付けられません。同じ試みをもう一度記録し直してください");
        }

        if (await care.Db.ContactAttempts.AsNoTracking().AnyAsync(c => c.EnteredInErrorOf == attemptId, ct))
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.Problem(StatusCodes.Status409Conflict, "already-retracted", "この試みには、すでに誤記の印が付いています");
        }

        // 閉じた作業にも付けられる。作業の行（状態・結果・版）は変えない（5.2節）。
        var row = new ContactAttemptRow
        {
            Id = Guid.CreateVersion7(), TaskId = taskId, EntryKind = "retraction", ClientRequestId = requestId!.Value, EnteredInErrorOf = attemptId, Note = reason,
            RecordedAt = care.Now(), RecordedBy = care.CurrentStaff,
        };
        care.Db.ContactAttempts.Add(row);
        audit.Record(new AuditEvent(AuditAction.CareContactRetracted, AuditOutcome.Succeeded) { Target = TargetOf(taskId) });
        return await SaveCreatedAsync(care, row, ct);
    }

    private static IResult ClientRequestIdReused() =>
        CareInput.Problem(StatusCodes.Status409Conflict, "client-request-id-reused", "同じ送信の識別子で、違う内容が送られました。画面を開き直してください（何も保存していません）");

    private static object AttemptBody(ContactAttemptRow row) => new
    {
        attemptId = row.Id,
        taskId = row.TaskId,
        entryKind = row.EntryKind,
        attemptedAt = row.AttemptedAt,
        method = row.Method,
        result = row.Result,
        enteredInErrorOf = row.EnteredInErrorOf,
        recordedAt = row.RecordedAt,
    };

    private static async Task<IResult> SaveCreatedAsync(CareDb care, ContactAttemptRow row, CancellationToken ct)
    {
        try
        {
            await care.Db.SaveChangesAsync(ct);
            await care.UnitOfWork.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // 同じ送信の識別子が同時に送られた、または同じ試みに同時に印が付けられた。
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.Problem(StatusCodes.Status409Conflict, "concurrent-write", "同時に同じ記録が送られました。作業を開き直してください");
        }

        return Results.Json(AttemptBody(row), statusCode: StatusCodes.Status201Created);
    }

    // ---- 閉じる（POST /tasks/{taskId}/close） ----

    /// <summary>
    /// 作業を閉じる。本文の endEnrollment（{ expectedVersion }）があれば、同じトランザクションで台帳の登録も「他院へ移った」で終える（12.11 の6）。
    /// 台帳も終える要求は、ほかのどの確かめよりも先に care.enrollment.manage を確かめ、持たなければ 403 で何も書かない（409 で他人の変更を教えない。12.14 の12(a)）。
    /// 閉じ方の条件（visit_confirmed・lab_resolved・unreachable）とメモの必須もここで確かめる（12.11 の7。画面で押せなくするのは補助）。
    /// </summary>
    public static async Task<IResult> CloseAsync(
        Guid taskId, JsonElement body, CareDb care, CareSourceResolver sources, CareSettingStore settingsStore, IStaffDirectory staff, IAuthorizationDenialLog denials,
        IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey", "expectedVersion", "outcome", "appointmentRef", "note", "endEnrollment");
        if (input.Has("endEnrollment") && !await CanEndEnrollmentAsync(care, staff, denials, audit, ct))
        {
            return CareInput.Problem(StatusCodes.Status403Forbidden, "forbidden", "台帳の登録を終えるのは医師・看護師です（何も変えていません）");
        }

        var key = CareInput.ReadPatientKey(input);
        var version = CareInput.ReadInt(input, "expectedVersion", "読んだときの版（expectedVersion）を指定してください");
        var outcome = CareInput.ReadCode<TaskOutcome>(input, "outcome", "閉じたときの結果を選んでください");
        var note = CareInput.ReadNote(input, "note", required: outcome is TaskOutcome.Declined or TaskOutcome.Other);
        var endEnrollmentVersion = ReadEndEnrollment(input, outcome);
        var refText = input.String("appointmentRef", "予定の参照が正しくありません");
        SourceRef? appointmentRef = null;
        if (outcome == TaskOutcome.AppointmentBooked)
        {
            if (SourceRef.TryCreate(refText, out var parsed))
            {
                appointmentRef = parsed;
            }
            else
            {
                input.Errors["appointmentRef"] = ["「対応済み（予約あり）」で閉じるときは、取った予約を指定してください"];
            }
        }
        else if (refText is not null)
        {
            input.Errors["appointmentRef"] = ["予約の指定は「対応済み（予約あり）」のときだけです"];
        }

        var (task, error) = await PrepareAsync(care, audit, staff, taskId, input, key, allowClosed: false, version, ct);
        if (task is null)
        {
            return error!;
        }

        if (appointmentRef is { } appointment)
        {
            // 予定の参照は、連携元で同じ患者の、予約として有効な、今日以後の予定のときだけ受け付ける（6.5節）。連携元の読みはトランザクションの外。
            // 連携元の患者が、台帳に登録したときの本人と確かめられるときだけ受け付ける（6.7節の本人の照らし。#587）。
            var source = await sources.CurrentAsync(ct);
            var identityBirthDate = await care.Db.Enrollments.AsNoTracking().Where(e => e.Id == task.EnrollmentId).Select(e => e.IdentityBirthDate).SingleOrDefaultAsync(ct);
            await care.UnitOfWork.RollbackAsync(ct);
            if (source is null)
            {
                return CareInput.NotConfigured();
            }

            var check = await CheckAppointmentAsync(source, key!.Value, identityBirthDate, appointment, care.Today(), ct);
            if (check is not null)
            {
                return check;
            }

            (task, error) = await PrepareAsync(care, audit, staff, taskId, input, key, allowClosed: false, version, ct);
            if (task is null)
            {
                return error!;
            }
        }

        if (await OutcomeNotAllowedAsync(care, settingsStore, task, outcome!.Value, ct) is { } notAllowed)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return notAllowed;
        }

        EnrollmentRow? enrollment = null;
        if (endEnrollmentVersion is { } expectedEnrollmentVersion)
        {
            // 作業と台帳は複合の外部キーで同じ患者（5.2節）なので、患者の鍵の照らしは上の作業に対する1回で足りる。
            await care.LockEnrollmentAsync(task.EnrollmentId, ct);
            enrollment = await care.Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == task.EnrollmentId, ct);
            if (enrollment.Status != CareCodes.Code(EnrollmentStatus.Active))
            {
                await care.UnitOfWork.RollbackAsync(ct);
                return CareInput.Problem(StatusCodes.Status409Conflict, "enrollment-not-active", "台帳の登録は、すでに終わっています（作業も閉じていません）");
            }

            if (enrollment.Version != expectedEnrollmentVersion)
            {
                await care.UnitOfWork.RollbackAsync(ct);
                return CareInput.Problem(StatusCodes.Status409Conflict, "enrollment-version-conflict", "台帳の登録が、読んだ後に変わりました（作業も台帳も変えていません）。読み直してください");
            }
        }

        var now = await ClosedAtAsync(care, taskId, ct);
        var outcomeCode = CareCodes.Code(outcome.Value);
        var refValue = appointmentRef?.Value;
        var updated = await care.ExecuteAsync($"""
            UPDATE care.task SET status = 'done', outcome = {outcomeCode}, outcome_appointment_ref = {refValue},
                   closed_at = {now}, closed_by = {care.CurrentStaff.Value}, close_note = {note}, version = version + 1
            WHERE tenant_id = {care.Tenant} AND id = {taskId} AND status = 'open' AND version = {task.Version}
            """, ct);
        if (updated != 1)
        {
            throw new InvalidOperationException("ロックした作業の行を更新できませんでした（起きないはずの食い違い）。");
        }

        audit.Record(new AuditEvent(AuditAction.CareTaskClosed, AuditOutcome.Succeeded) { Target = TargetOf(taskId) });
        if (enrollment is not null)
        {
            var reasonCode = CareCodes.Code(EnrollmentEndReason.Transferred);
            var ended = await care.ExecuteAsync($"""
                UPDATE care.enrollment SET status = 'ended', ended_at = {now}, ended_by = {care.CurrentStaff.Value}, end_reason = {reasonCode}, end_note = {note},
                       version = version + 1
                WHERE tenant_id = {care.Tenant} AND id = {enrollment.Id} AND status = 'active' AND version = {enrollment.Version}
                """, ct);
            if (ended != 1)
            {
                throw new InvalidOperationException("ロックした台帳の行を更新できませんでした（起きないはずの食い違い）。");
            }

            audit.Record(new AuditEvent(AuditAction.CareEnrollmentEnded, AuditOutcome.Succeeded) { Target = new AuditTarget(AuditTargetType.CareEnrollment, new AuditTargetId(enrollment.Id)) });
        }

        await care.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new { taskId, version = task.Version + 1, status = "done", outcome = outcomeCode, appointmentRef = refValue, enrollmentEnded = enrollment is not null });
    }

    /// <summary>本文の endEnrollment（{ expectedVersion }）。受け付けるのは「他院へ移った」で閉じるときだけ（それ以外は 400。12.11 の6）。</summary>
    private static int? ReadEndEnrollment(RequestBody input, TaskOutcome? outcome)
    {
        if (input.Element("endEnrollment") is not { } element)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.Object || element.EnumerateObject().Any(p => p.Name != "expectedVersion")
            || !element.TryGetProperty("expectedVersion", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var value))
        {
            input.Errors["endEnrollment"] = ["台帳の登録の版（endEnrollment.expectedVersion）を指定してください"];
            return null;
        }

        if (outcome is not null and not TaskOutcome.Transferred)
        {
            input.Errors["endEnrollment"] = ["台帳の登録も終えられるのは「他院へ移った」で閉じるときだけです"];
            return null;
        }

        return value;
    }

    /// <summary>台帳も終える権限（care.enrollment.manage）。持たなければ、拒んだことを拒否の記録と監査に残して false（REQ-701 の5）。</summary>
    private static async Task<bool> CanEndEnrollmentAsync(CareDb care, IStaffDirectory staff, IAuthorizationDenialLog denials, IAuditRecorder audit, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        var allowed = await staff.CanStaffPerformAsync(care.CurrentStaff, Operation.CareEnrollmentManage, ct);
        await care.UnitOfWork.RollbackAsync(ct);
        if (allowed)
        {
            return true;
        }

        await care.UnitOfWork.BeginAsync(ct);
        await denials.RecordAsync(Operation.CareEnrollmentManage.Id, ct);
        audit.Record(new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied));
        await care.UnitOfWork.CommitAsync(ct);
        return false;
    }

    /// <summary>
    /// 閉じ方の条件（12.11 の7、REQ-809 の1、HZ-219、missed-lab-follow-up.md 5.5、next-visit-follow-up.md 5.5）。満たさなければ 422 outcome-not-allowed。
    /// 種類の違う閉じ方は、印が付いていても通さない（HZ-230）。DB の CHECK（ck_task_outcome_kind・ck_task_lab_state）が2つ目の守り。
    /// </summary>
    private static async Task<IResult?> OutcomeNotAllowedAsync(CareDb care, CareSettingStore settingsStore, TaskRow task, TaskOutcome outcome, CancellationToken ct)
    {
        var kind = CareCodes.Parse<CareTaskKind>(task.Kind);
        if (outcome == TaskOutcome.VisitConfirmed && kind != CareTaskKind.MissedVisitFollowUp)
        {
            return CareInput.Problem(StatusCodes.Status422UnprocessableEntity, "outcome-not-allowed", "「受診を確かめた」は、受診中断の作業でだけ選べます");
        }

        if (outcome == TaskOutcome.LabResolved)
        {
            if (kind != CareTaskKind.MissedLabFollowUp)
            {
                return CareInput.Problem(StatusCodes.Status422UnprocessableEntity, "outcome-not-allowed", "「結果を確かめた」は、検査の結果なしの作業でだけ選べます");
            }

            // 使わない設定に戻した・設定が読めないときの印は前の抽出のもので、いま確かめられない（5.5）。
            var (settings, _) = await settingsStore.ReadExtractionSettingsAsync(ct);
            if (settings.LabOverdueDays is null || !task.LabReasonsResolved)
            {
                return CareInput.Problem(StatusCodes.Status422UnprocessableEntity, "outcome-not-allowed",
                    "「結果を確かめた」は、「検査の結果なし」の条件を使っていて、作業の指示がすべて済んだと抽出で確かめたときだけ選べます");
            }

            // 作業の台帳の登録が終わっていれば、印の後に結び付けが取り消されても拾い直されない（HZ-231）。確かめてから閉じるまでに終わらないよう、行をロックして読む
            // （順は作業 → 台帳。「他院へ移った」と台帳を一緒に終えるときと同じ）。
            await care.LockEnrollmentAsync(task.EnrollmentId, ct);
            var enrollmentStatus = await care.Db.Enrollments.AsNoTracking().Where(e => e.Id == task.EnrollmentId).Select(e => e.Status).SingleAsync(ct);
            if (enrollmentStatus != CareCodes.Code(EnrollmentStatus.Active))
            {
                return CareInput.Problem(StatusCodes.Status422UnprocessableEntity, "outcome-not-allowed", "「結果を確かめた」は、台帳の登録が有効なときだけ選べます");
            }
        }

        if (outcome == TaskOutcome.VisitConfirmed)
        {
            // 次回の目安で拾った作業は、目安が変わった・取り除かれただけでも「条件に当たらなくなった」になるので、印だけでは受診を確かめたことにならない（5.5 の表）。
            // 作業の行はロックしてある。一覧・詳細の visitConfirmable と同じ関数で決める。
            var guideCode = CareCodes.Code(ConditionKind.NextVisitUnbooked);
            var hasGuideReason = await care.Db.TaskTriggers.AsNoTracking().AnyAsync(t => t.TaskId == task.Id && t.ConditionKind == guideCode, ct);
            if (!CareReadEndpoints.VisitConfirmable(task, hasGuideReason))
            {
                return CareInput.Problem(StatusCodes.Status422UnprocessableEntity, "outcome-not-allowed", hasGuideReason
                    ? "「受診を確かめた」は、先の予約か、作業の後の受診があると抽出で確かめたときだけ選べます"
                    : "「受診を確かめた」は、作業に「条件に当たらなくなった」の印があるときだけ選べます");
            }
        }

        if (outcome == TaskOutcome.Unreachable)
        {
            var attempts = await care.Db.ContactAttempts.AsNoTracking().Where(c => c.TaskId == task.Id).Select(c => new { c.Id, c.EntryKind, c.EnteredInErrorOf }).ToListAsync(ct);
            var retracted = attempts.Where(a => a.EntryKind == "retraction").Select(a => a.EnteredInErrorOf).ToHashSet();
            if (!attempts.Any(a => a.EntryKind == "attempt" && !retracted.Contains(a.Id)))
            {
                return CareInput.Problem(StatusCodes.Status422UnprocessableEntity, "outcome-not-allowed",
                    "「連絡がつかない」は、誤記の印の付いていない連絡の記録が1件以上あるときだけ選べます");
            }
        }

        return null;
    }

    /// <summary>
    /// 「対応済み（予約あり）」の予定の照らし（6.5節）。連携元の患者が登録のときの本人と確かめられない（生年月日が違う・確かめの記録がない。6.7節）ときは、
    /// 予定を読まずに 409 patient-identity-unconfirmed で拒む。鍵が別の人を指しているときに、その人の予定を作業の患者の予約として結び付けないため（#587）。
    /// 設計メモは書き込みを止めるかを決めていないので、結び付けを残すこの道だけを止める側に倒した（「その他」で閉じる道と連絡の記録は残す）。
    /// </summary>
    private static async Task<IResult?> CheckAppointmentAsync(
        CareSource source, SourcePatientKey key, DateOnly? identityBirthDate, SourceRef appointment, DateOnly today, CancellationToken ct)
    {
        try
        {
            var lookup = await source.Source.FindPatientAsync(key, ct);
            if (lookup.Patient is { } read && IdentityRules.IsIdentityFailure(IdentityRules.Check(lookup.State, identityBirthDate, read.Display.BirthDate)))
            {
                return CareInput.Problem(StatusCodes.Status409Conflict, "patient-identity-unconfirmed",
                    "連携元の患者が、台帳に登録したときの本人と確かめられないため、予約を結び付けられません。連携元で患者を確かめてください（「その他」で閉じることはできます）");
            }

            var appointments = lookup.Patient is { } patient
                ? await source.Source.ReadAppointmentsAsync(patient.Handle, today.AddDays(-ExtractionRules.LookbackDays), ct)
                : [];
            var found = appointments.FirstOrDefault(a => a.Ref == appointment);
            if (found is null)
            {
                return CareInput.Problem(StatusCodes.Status409Conflict, "appointment-not-for-patient", "指定した予約は、この作業の患者の予約として見つかりません");
            }

            if (found.State is not (AppointmentState.Pending or AppointmentState.Booked) || found.StartDate < today)
            {
                return CareInput.Problem(StatusCodes.Status422UnprocessableEntity, "appointment-not-bookable", "指定した予約は、今日以後の有効な予約ではありません");
            }

            return null;
        }
        catch (ClinicalSourceReadException)
        {
            return CareInput.SourceUnavailable();
        }
    }

    // ---- 取消（POST /tasks/{taskId}/cancel） ----

    public static async Task<IResult> CancelAsync(Guid taskId, JsonElement body, CareDb care, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey", "expectedVersion", "reason", "note");
        var key = CareInput.ReadPatientKey(input);
        var version = CareInput.ReadInt(input, "expectedVersion", "読んだときの版（expectedVersion）を指定してください");
        var reason = CareInput.ReadCode<TaskCancelReason>(input, "reason", "取消の理由を選んでください");
        var note = CareInput.ReadNote(input, "note", required: reason == TaskCancelReason.Other); // 「その他」はメモ必須（12.11 の7、REQ-809 の2）
        var (task, error) = await PrepareAsync(care, audit, staff, taskId, input, key, allowClosed: false, version, ct);
        if (task is null)
        {
            return error!;
        }

        var reasonCode = CareCodes.Code(reason!.Value);
        var closedAt = await ClosedAtAsync(care, taskId, ct);
        var updated = await care.ExecuteAsync($"""
            UPDATE care.task SET status = 'cancelled', cancel_reason = {reasonCode},
                   closed_at = {closedAt}, closed_by = {care.CurrentStaff.Value}, close_note = {note}, version = version + 1
            WHERE tenant_id = {care.Tenant} AND id = {taskId} AND status = 'open' AND version = {task.Version}
            """, ct);
        if (updated != 1)
        {
            throw new InvalidOperationException("ロックした作業の行を更新できませんでした（起きないはずの食い違い）。");
        }

        audit.Record(new AuditEvent(AuditAction.CareTaskCancelled, AuditOutcome.Succeeded) { Target = TargetOf(taskId) });
        await care.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new { taskId, version = task.Version + 1, status = "cancelled", reason = reasonCode });
    }

    /// <summary>
    /// 閉じた日時。割当の時刻は同じ作業の前の行より必ず後にする（<see cref="CareDb.After"/>）ので、同じ時刻の続けての操作では「いま」より後になりうる。
    /// 閉じた日時を、閉じる前の割当・連絡の試みの時刻より後にそろえる（取り込みは「閉じた後の追記」を時刻で確かめる。tenant-export.md 17.5 の (B)、#560）。
    /// 呼ぶ側が作業の行をロックしている。
    /// </summary>
    private static async Task<DateTimeOffset> ClosedAtAsync(CareDb care, Guid taskId, CancellationToken ct)
    {
        var assigned = await care.Db.TaskAssignments.AsNoTracking().Where(a => a.TaskId == taskId).MaxAsync(a => (DateTimeOffset?)a.ChangedAt, ct);
        var contacted = await care.Db.ContactAttempts.AsNoTracking().Where(c => c.TaskId == taskId && c.EntryKind == "attempt").MaxAsync(c => (DateTimeOffset?)c.RecordedAt, ct);
        var latest = assigned is { } a && (contacted is not { } c || a >= c) ? assigned : contacted;
        return CareDb.After(latest, care.Now());
    }
}
