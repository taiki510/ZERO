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
/// 台帳の登録と、登録の前の確かめ・台帳の検索の API（docs/specs/care-followup.md 6.5・8.1・8.2節）。患者の鍵は本文に入れ、URL に出さない（8.1節の注）。
/// 登録は2段：(1) POST /source-patients/lookup で連携元の患者の表示を見て、(2) POST /enrollments に、見た生年月日を confirmedBirthDate として送る。
/// サーバーは連携元を引き直し、鍵の患者がちょうど1人いて、使われていて死亡でなく、生年月日が一致するときだけ登録を作る（HZ-001・002）。
/// 確かめの画面ができるまで、POST /enrollments は画面から呼ばない（6.5節。試験と e2e の準備からだけ使う）。
/// </summary>
internal static class CareEnrollmentEndpoints
{
    private static readonly string Active = CareCodes.Code(EnrollmentStatus.Active);

    private static AuditTarget TargetOf(Guid enrollmentId) => new(AuditTargetType.CareEnrollment, new AuditTargetId(enrollmentId));

    /// <summary>患者の鍵の system が、いまの連携元の構成と同じか（違う鍵は受け付けない。5.1節）。</summary>
    private static bool SameSystem(CareSource source, SourcePatientKey key) =>
        string.Equals(source.Configuration.PatientIdentifierSystem, key.System, StringComparison.Ordinal);

    private static IResult SystemMismatch() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["patientKey"] = ["連携元の患者番号の種類（system）と違います"] });

    private static object DisplayBody(SourcePatientDisplay display) => new
    {
        name = display.Name,
        kana = display.Kana,
        birthDate = display.BirthDate is { } birth ? CareInput.Iso(birth) : null,
        gender = display.Gender,
        patientNumber = display.Number,
    };

    // ---- 登録の前の確かめ（POST /source-patients/lookup） ----

    public static async Task<IResult> LookupAsync(JsonElement body, CareDb care, CareSourceResolver sources, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey");
        var key = CareInput.ReadPatientKey(input);
        if (input.ErrorResult() is not null || key is null)
        {
            return input.ErrorResult()!;
        }

        await care.UnitOfWork.BeginAsync(ct);
        var source = await sources.CurrentAsync(ct);
        await care.UnitOfWork.RollbackAsync(ct);
        if (source is null)
        {
            await RecordLookupAsync(care, audit, key.Value, SourcePatientLookupResults.NotConfigured, AuditOutcome.Failed);
            return CareInput.NotConfigured();
        }

        if (!SameSystem(source, key.Value))
        {
            await RecordLookupAsync(care, audit, key.Value, CareCodes.Code(SourceState.KeySystemMismatch), AuditOutcome.Failed);
            return SystemMismatch();
        }

        SourcePatientLookup lookup;
        try
        {
            lookup = await source.Source.FindPatientAsync(key.Value, ct);
        }
        catch (ClinicalSourceReadException)
        {
            // 連携元が読めなかったときも、引こうとしたことを残す（fhir-read-api.md 8.2節）。
            await RecordLookupAsync(care, audit, key.Value, SourcePatientLookupResults.SourceUnavailable, AuditOutcome.Failed);
            return CareInput.SourceUnavailable();
        }

        await care.UnitOfWork.BeginAsync(ct);
        var enrolled = await care.Db.Enrollments.AsNoTracking()
            .AnyAsync(e => e.Status == Active && e.PatientKeySystem == key.Value.System && e.PatientKeyValue == key.Value.Value, ct);
        AddLookup(care, audit, key.Value, CareCodes.Code(lookup.State), AuditOutcome.Succeeded);
        await care.Db.SaveChangesAsync(ct);
        await care.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            state = CareCodes.Code(lookup.State),
            exactlyOne = lookup.Patient is not null,
            patient = lookup.Patient is { } p ? DisplayBody(p.Display) : null,
            active = lookup.Patient?.Facts.Active,
            deceased = lookup.Patient?.Facts.Deceased,
            alreadyEnrolled = enrolled,
        });
    }

    /// <summary>
    /// 確かめの記録の行（care.source_patient_lookup）を積み、監査をその行を対象にして同じトランザクションで積む（fhir-read-api.md 3.6・8.2節、#326 の対策1）。
    /// 監査には患者の鍵を入れない（行を target_id で指すだけ）。
    /// </summary>
    private static void AddLookup(CareDb care, IAuditRecorder audit, SourcePatientKey key, string result, AuditOutcome outcome)
    {
        var row = new SourcePatientLookupRow
        {
            Id = Guid.CreateVersion7(), PatientKeySystem = key.System, PatientKeyValue = key.Value, LookedUpBy = care.CurrentStaff, Result = result,
        };
        care.Db.SourcePatientLookups.Add(row);
        audit.Record(new AuditEvent(AuditAction.CareSourcePatientLookedUp, outcome)
        {
            Target = new AuditTarget(AuditTargetType.CareSourcePatientLookup, new AuditTargetId(row.Id)),
        });
    }

    /// <summary>
    /// 失敗した確かめの記録を、自分のトランザクションで書く。要求の取り消しで記録を避けられないよう、要求の CancellationToken は渡さない（lessons #85）。
    /// </summary>
    private static async Task RecordLookupAsync(CareDb care, IAuditRecorder audit, SourcePatientKey key, string result, AuditOutcome outcome)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await care.UnitOfWork.BeginAsync(timeout.Token);
        AddLookup(care, audit, key, result, outcome);
        await care.Db.SaveChangesAsync(timeout.Token);
        await care.UnitOfWork.CommitAsync(timeout.Token);
    }

    // ---- 台帳の検索（POST /enrollments/search） ----

    public static async Task<IResult> SearchAsync(JsonElement body, CareDb care, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey");
        var key = CareInput.ReadPatientKey(input);
        if (input.ErrorResult() is not null || key is null)
        {
            return input.ErrorResult()!;
        }

        await care.UnitOfWork.BeginAsync(ct);
        var rows = await care.Db.Enrollments.AsNoTracking()
            .Where(e => e.PatientKeySystem == key.Value.System && e.PatientKeyValue == key.Value.Value)
            .OrderByDescending(e => e.StartedAt).ToListAsync(ct);
        var sinceRuns = rows.Select(r => r.SourceStateSinceRunId).OfType<Guid>().ToList();
        var sinceDates = await care.Db.ExtractionRuns.AsNoTracking().Where(r => sinceRuns.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.AsOfDate, ct);
        audit.Record(new AuditEvent(AuditAction.CareEnrollmentsSearched, AuditOutcome.Succeeded));
        await care.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            items = rows.Select(r => new
            {
                enrollmentId = r.Id,
                version = r.Version,
                program = r.Program,
                status = r.Status,
                primaryStaffId = r.PrimaryStaffId?.Value,
                startedAt = r.StartedAt,
                endedAt = r.EndedAt,
                endReason = r.EndReason,
                lastSourceState = r.LastSourceState,
                sourceStateSince = r.SourceStateSinceRunId is { } run && sinceDates.TryGetValue(run, out var date) ? CareInput.Iso(date) : null,
            }).ToList(),
        });
    }

    // ---- 登録（POST /enrollments） ----

    public static async Task<IResult> CreateAsync(
        JsonElement body, CareDb care, CareSourceResolver sources, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey", "confirmedBirthDate", "program", "primaryStaffId");
        var key = CareInput.ReadPatientKey(input);
        var confirmed = CareInput.ReadDate(input, "confirmedBirthDate", "確かめた生年月日（yyyy-MM-dd）を指定してください");
        var program = CareInput.ReadCode<CareProgram>(input, "program", "管理の種類を選んでください");
        var primary = CareInput.ReadGuid(input, "primaryStaffId", "主担当の職員の指定が正しくありません", required: false);
        if (input.ErrorResult() is not null || key is null)
        {
            return input.ErrorResult()!;
        }

        await care.UnitOfWork.BeginAsync(ct);
        var source = await sources.CurrentAsync(ct);
        var primaryStaff = primary is { } p ? new StaffId(p) : (StaffId?)null;
        var primaryValid = primaryStaff is not { } ps || await staff.CanStaffPerformAsync(ps, Operation.CareTaskHandle, ct);
        await care.UnitOfWork.RollbackAsync(ct);
        if (source is null)
        {
            return CareInput.NotConfigured();
        }

        if (!SameSystem(source, key.Value))
        {
            return SystemMismatch();
        }

        if (!primaryValid)
        {
            return CareInput.InvalidAssignee();
        }

        // 連携元を引き直す（(1) と (2) の間に連携元の患者が入れ替わった場合も、ここで止まる）。
        SourcePatientLookup lookup;
        try
        {
            lookup = await source.Source.FindPatientAsync(key.Value, ct);
        }
        catch (ClinicalSourceReadException)
        {
            return CareInput.SourceUnavailable();
        }

        if (lookup.State != SourceState.Readable || lookup.Patient is not { } patient || patient.Display.BirthDate != confirmed)
        {
            return CareInput.Problem(StatusCodes.Status409Conflict, "patient-confirmation-mismatch",
                "連携元の患者と、確かめた内容が一致しません（患者番号・生年月日を確かめてください。使われていない記録・死亡の記録は登録できません）");
        }

        await care.UnitOfWork.BeginAsync(ct);
        if (await care.Db.Enrollments.AsNoTracking().AnyAsync(e => e.Status == Active && e.PatientKeySystem == key.Value.System && e.PatientKeyValue == key.Value.Value
                && e.Program == CareCodes.Code(program!.Value), ct))
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return AlreadyEnrolled();
        }

        var row = new EnrollmentRow
        {
            Id = Guid.CreateVersion7(), PatientKeySystem = key.Value.System, PatientKeyValue = key.Value.Value, Program = CareCodes.Code(program!.Value), Status = Active,
            PrimaryStaffId = primaryStaff, StartedAt = care.Now(), StartedBy = care.CurrentStaff, Version = 1,

            // 本人の照らしの値（5.2・6.7節）。上で連携元の生年月日と一致を確かめた値。以後、連携元を読むたびにこれと比べる。
            IdentityBirthDate = confirmed,
        };
        care.Db.Enrollments.Add(row);
        audit.Record(new AuditEvent(AuditAction.CareEnrollmentCreated, AuditOutcome.Succeeded) { Target = TargetOf(row.Id) });
        try
        {
            await care.Db.SaveChangesAsync(ct);
            await care.UnitOfWork.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return AlreadyEnrolled();
        }

        return Results.Json(new { enrollmentId = row.Id, version = row.Version, status = row.Status, patient = DisplayBody(patient.Display) }, statusCode: StatusCodes.Status201Created);
    }

    private static IResult AlreadyEnrolled() =>
        CareInput.Problem(StatusCodes.Status409Conflict, "already-enrolled", "この患者は、すでに台帳に登録されています");

    /// <summary>台帳の登録への書き込みの前の共通の確かめ。成功なら、トランザクションを開いたまま、ロックした登録の行を返す。</summary>
    private static async Task<(EnrollmentRow? Row, IResult? Error)> PrepareAsync(
        CareDb care, IAuditRecorder audit, Guid enrollmentId, RequestBody input, SourcePatientKey? key, int? expectedVersion, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        await care.LockEnrollmentAsync(enrollmentId, ct);
        var row = await care.Db.Enrollments.AsNoTracking().SingleOrDefaultAsync(e => e.Id == enrollmentId, ct);
        if (row is null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return (null, CareInput.NotFound());
        }

        if (input.ErrorResult() is not null || key is null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return (null, input.ErrorResult() ?? Results.ValidationProblem(input.Errors));
        }

        if (!string.Equals(row.PatientKeySystem, key.Value.System, StringComparison.Ordinal) || !string.Equals(row.PatientKeyValue, key.Value.Value, StringComparison.Ordinal))
        {
            await audit.RecordFailureAsync(new AuditEvent(AuditAction.CarePatientMismatchRejected, AuditOutcome.Denied) { Target = TargetOf(row.Id) }, ct);
            return (null, CareInput.PatientMismatch());
        }

        if (row.Status != Active)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return (null, CareInput.Problem(StatusCodes.Status409Conflict, "enrollment-ended", "この台帳の登録はもう終わっています"));
        }

        if (expectedVersion != row.Version)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return (null, CareInput.VersionConflict());
        }

        return (row, null);
    }

    // ---- 主担当（POST /enrollments/{enrollmentId}/primary-staff） ----

    public static async Task<IResult> PrimaryStaffAsync(Guid enrollmentId, JsonElement body, CareDb care, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey", "expectedVersion", "staffId");
        var key = CareInput.ReadPatientKey(input);
        var version = CareInput.ReadInt(input, "expectedVersion", "読んだときの版（expectedVersion）を指定してください");
        var staffId = CareInput.ReadGuid(input, "staffId", "主担当の職員の指定が正しくありません", required: false);
        var (row, error) = await PrepareAsync(care, audit, enrollmentId, input, key, version, ct);
        if (row is null)
        {
            return error!;
        }

        var primary = staffId is { } s ? new StaffId(s) : (StaffId?)null;
        if (primary is { } p && !await staff.CanStaffPerformAsync(p, Operation.CareTaskHandle, ct))
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.InvalidAssignee();
        }

        var primaryValue = primary?.Value;
        await care.ExecuteAsync($"""
            UPDATE care.enrollment SET primary_staff_id = {primaryValue}, version = version + 1
            WHERE tenant_id = {care.Tenant} AND id = {enrollmentId} AND status = 'active' AND version = {row.Version}
            """, ct);
        audit.Record(new AuditEvent(AuditAction.CareEnrollmentPrimaryStaffChanged, AuditOutcome.Succeeded) { Target = TargetOf(enrollmentId) });
        await care.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new { enrollmentId, version = row.Version + 1, primaryStaffId = primaryValue });
    }

    // ---- 終える（POST /enrollments/{enrollmentId}/end） ----

    public static async Task<IResult> EndAsync(Guid enrollmentId, JsonElement body, CareDb care, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey", "expectedVersion", "reason", "note");
        var key = CareInput.ReadPatientKey(input);
        var version = CareInput.ReadInt(input, "expectedVersion", "読んだときの版（expectedVersion）を指定してください");
        var reason = CareInput.ReadCode<EnrollmentEndReason>(input, "reason", "終える理由を選んでください");
        var note = CareInput.ReadNote(input, "note", required: reason == EnrollmentEndReason.Other); // 理由が「その他」ならメモ必須（6.7節）
        var (row, error) = await PrepareAsync(care, audit, enrollmentId, input, key, version, ct);
        if (row is null)
        {
            return error!;
        }

        var reasonCode = CareCodes.Code(reason!.Value);
        await care.ExecuteAsync($"""
            UPDATE care.enrollment SET status = 'ended', ended_at = {care.Now()}, ended_by = {care.CurrentStaff.Value}, end_reason = {reasonCode}, end_note = {note},
                   version = version + 1
            WHERE tenant_id = {care.Tenant} AND id = {enrollmentId} AND status = 'active' AND version = {row.Version}
            """, ct);
        audit.Record(new AuditEvent(AuditAction.CareEnrollmentEnded, AuditOutcome.Succeeded) { Target = TargetOf(enrollmentId) });
        await care.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new { enrollmentId, version = row.Version + 1, status = "ended", reason = reasonCode });
    }
}
