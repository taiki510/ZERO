using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients.Background;

namespace Zero.Modules.Patients.Insurance;

/// <summary>
/// 保険の記録の API（docs/specs/insurance.md 5節）。
/// 判定の順（5.1節）：認証（401）→ 操作の権限（403）→ ID の形（400）→ 患者（404）→ 件・版（404）→ 入力（400）→ patient-mismatch（409）→
/// 二重送信（200 か 409 request-id-reused）→ 版の照らし（409 version-conflict）→ 状態による可否（409）→ 二重の記録の確かめ（409 insurance-duplicate）→ 書き込み。
/// 書き込みの応答と 409 の本文は、件・版の ID、版の番号、種類、状態、時刻、職員だけ（保険の番号・期間・理由を返さない。5.8節）。応答・ログに入力の値を写さない。
/// </summary>
internal static class InsuranceEndpoints
{
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeZoneInfo ClinicTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    private static readonly string[] ContentFields =
        ["insurerNumber", "insuredSymbol", "insuredNumber", "insuredBranch", "insuredRelationship", "payerNumber", "recipientNumber", "validFrom", "validTo"];

    private static readonly string[] MedicalOnlyFields = ["insurerNumber", "insuredSymbol", "insuredNumber", "insuredBranch", "insuredRelationship"];

    private static readonly string[] PublicExpenseOnlyFields = ["payerNumber", "recipientNumber"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/patients/{patientId}/insurances", (PatientId patientId, string? accessReason, string? include, Deps d, CancellationToken ct) =>
            ReadAsync(patientId, accessReason, include, d, ct)).RequireOperation(Operation.InsuranceRecordView);
        api.MapPost("/patients/{patientId}/insurances", (PatientId patientId, JsonElement body, Deps d, CancellationToken ct) =>
            CreateAsync(patientId, body, d, ct)).RequireOperation(Operation.InsuranceRecord);
        api.MapPost("/patients/{patientId}/insurances/{insuranceId:guid}/versions", (PatientId patientId, Guid insuranceId, JsonElement body, Deps d, CancellationToken ct) =>
            VersionOperationAsync(patientId, insuranceId, body, retract: false, d, ct)).RequireOperation(Operation.InsuranceRecord);
        api.MapPost("/patients/{patientId}/insurances/{insuranceId:guid}/retraction", (PatientId patientId, Guid insuranceId, JsonElement body, Deps d, CancellationToken ct) =>
            VersionOperationAsync(patientId, insuranceId, body, retract: true, d, ct)).RequireOperation(Operation.InsuranceRecord);
        api.MapPost("/patients/{patientId}/insurances/{insuranceId:guid}/verifications", (PatientId patientId, Guid insuranceId, JsonElement body, Deps d, CancellationToken ct) =>
            VerifyAsync(patientId, insuranceId, body, d, ct)).RequireOperation(Operation.InsuranceRecord);
        api.MapPost("/patients/{patientId}/insurances/{insuranceId:guid}/versions/{versionId:guid}/review-acknowledgement", (PatientId patientId, Guid insuranceId, Guid versionId, Deps d, CancellationToken ct) =>
            AcknowledgeAsync(patientId, insuranceId, versionId, d, ct)).RequireOperation(Operation.InsuranceRecord);
    }

    /// <summary>口が使う部品（要求ごと）。</summary>
    internal sealed class Deps(
        PatientQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, IPatientAccessAudit access, ICurrentUser user,
        IAuthorizationDenialLog denials, ITenantContext tenant, TimeProvider clock, IServiceProvider services)
    {
        public PatientQueries Queries => queries;

        public PatientsDbContext Db => queries.Db;

        public IUnitOfWork UnitOfWork => unitOfWork;

        public IAuditRecorder Recorder => recorder;

        public IPatientAccessAudit Access => access;

        public IAuthorizationDenialLog Denials => denials;

        public ITenantContext Tenant => tenant;

        public TimeProvider Clock => clock;

        public IServiceProvider Services => services;

        public StaffId Staff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が保険の操作を呼びました。");
    }

    // ---- 共通 ----

    private static IResult Problem(int status, string type, string title, Dictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "urn:zero:problem:" + type, ["title"] = title, ["status"] = status };
        foreach (var (key, value) in extra ?? [])
        {
            body[key] = value;
        }

        return Results.Json(body, contentType: "application/problem+json", statusCode: status);
    }

    internal static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), ClinicTimeZone).DateTime);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool IsRequestIdViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg && pg.ConstraintName?.Contains("request_id", StringComparison.Ordinal) == true;

    private static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>
    /// 本文の患者とパスの患者が違う：業務の作業の単位を取り消し、新しいトランザクションで拒否の記録（access.authorization_denial）と、
    /// 試みた操作の監査（結果「拒否」。患者はパスの患者）を残して 409（5.1節、7.3節）。
    /// </summary>
    private static async Task<IResult> PatientMismatchAsync(Deps d, AuditAction action, PatientId pathPatient, AuditTarget? target)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await d.UnitOfWork.RollbackAsync(timeout.Token);
        d.Db.ChangeTracker.Clear();
        await d.UnitOfWork.BeginAsync(timeout.Token);
        await d.Denials.RecordAsync("insurance.patient_mismatch", timeout.Token);
        d.Recorder.Record(new AuditEvent(action, AuditOutcome.Denied) { Patient = pathPatient, Target = target });
        await d.UnitOfWork.CommitAsync(timeout.Token);
        return Problem(StatusCodes.Status409Conflict, "patient-mismatch", "開いている患者と、記録しようとした患者が違います");
    }

    private static AuditTarget Target(AuditTargetType type, Guid id) => new(type, AuditTargetId.From(id));

    /// <summary>同じ患者の保険の書き込みを1件ずつにする勧告ロック（3.5節）。医療機関と患者は SQL のパラメータで渡す。</summary>
    private static Task<int> LockPatientAsync(Deps d, PatientId patient, CancellationToken ct)
    {
        var tenant = d.Tenant.Required.Value.ToString();
        var id = patient.Value.ToString();
        return d.Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended('patients.insurance:' || {tenant} || ':' || {id}, 0))", ct);
    }

    internal static Task<List<InsuranceVersionRow>> VersionsOfAsync(PatientsDbContext db, Guid insuranceId, PatientId patient, CancellationToken ct) =>
        db.InsuranceVersions.AsNoTracking().Where(v => v.InsuranceId == insuranceId && v.PatientId == patient).OrderBy(v => v.Version).ToListAsync(ct);

    /// <summary>患者の各件の今の版（version の最も大きい行）。</summary>
    internal static async Task<List<InsuranceVersionRow>> CurrentVersionsAsync(PatientsDbContext db, PatientId patient, CancellationToken ct)
    {
        var all = await db.InsuranceVersions.AsNoTracking().Where(v => v.PatientId == patient).ToListAsync(ct);
        return all.GroupBy(v => v.InsuranceId).Select(g => g.MaxBy(v => v.Version)!).ToList();
    }

    private static async Task<object> WriteResponseAsync(Deps d, InsuranceVersionRow v, CancellationToken ct)
    {
        var staff = await d.Queries.StaffRefsAsync([v.RecordedBy], ct);
        return new
        {
            patientId = v.PatientId,
            insuranceId = v.InsuranceId,
            version = new { versionId = v.Id, version = v.Version, changeKind = v.ChangeKind, status = v.Status, recordedAt = v.RecordedAt, recordedBy = staff(v.RecordedBy) },
        };
    }

    private static async Task<IResult> VersionConflictAsync(Deps d, InsuranceVersionRow current, CancellationToken ct)
    {
        var staff = await d.Queries.StaffRefsAsync([current.RecordedBy], ct);
        await d.UnitOfWork.RollbackAsync(ct);
        return Problem(StatusCodes.Status409Conflict, "version-conflict", "ほかの変更が先に保存されています", new()
        {
            ["versionId"] = current.Id, ["version"] = current.Version, ["changeKind"] = current.ChangeKind, ["status"] = current.Status,
            ["recordedAt"] = current.RecordedAt, ["recordedBy"] = staff(current.RecordedBy),
        });
    }

    private static IResult Retracted() => Problem(StatusCodes.Status409Conflict, "insurance-retracted", "この保険は取り消されています");

    private static IResult RequestIdReused() => Problem(StatusCodes.Status409Conflict, "request-id-reused", "この記録は既に別の内容で受け付けています");

    // ---- 入力（4.2節の値の決まり） ----

    /// <summary>種類に合わせて内容を読む。種類に合わない項目に値があれば 400。誤りは input.Errors に入れ、null を返す。</summary>
    private static InsuranceVersionRow? ReadContent(PatientBody input, string kind)
    {
        var foreign = kind == InsuranceCodes.Medical ? PublicExpenseOnlyFields : MedicalOnlyFields;
        foreach (var field in foreign.Where(input.Has))
        {
            input.Errors[field] = ["この種類の保険には入れられない項目です"];
        }

        var row = new InsuranceVersionRow { Kind = kind, ChangeKind = InsuranceCodes.Created, Status = InsuranceCodes.Active };
        if (kind == InsuranceCodes.Medical)
        {
            var insurer = input.String("insurerNumber", "保険者番号は文字で入れてください");
            if (!input.Errors.ContainsKey("insurerNumber"))
            {
                if (InsurerNumber.TryParse(insurer, out var number))
                {
                    row.InsurerNumber = number.Value;
                }
                else
                {
                    input.Errors["insurerNumber"] = ["保険者番号は6桁か8桁の数字で入れてください"];
                }
            }

            row.InsuredSymbol = BackgroundInput.Optional(input, "insuredSymbol", 40);
            row.InsuredNumber = BackgroundInput.Required(input, "insuredNumber", 40, "被保険者証の番号を入れてください");
            var branch = input.String("insuredBranch", "枝番は文字で入れてください");
            if (!input.Errors.ContainsKey("insuredBranch") && !string.IsNullOrWhiteSpace(branch))
            {
                var digits = InsuranceDigits.Normalize(branch);
                if (InsuranceDigits.IsDigits(digits, 2))
                {
                    row.InsuredBranch = digits;
                }
                else
                {
                    input.Errors["insuredBranch"] = ["枝番は2桁の数字で入れてください"];
                }
            }

            var relationship = input.String("insuredRelationship", "本人・家族の別を選んでください");
            if (relationship is "insured" or "dependent")
            {
                row.InsuredRelationship = relationship;
            }
            else
            {
                input.Errors["insuredRelationship"] = ["本人・家族の別を選んでください"];
            }
        }
        else
        {
            var payer = input.String("payerNumber", "公費負担者番号は文字で入れてください");
            if (!input.Errors.ContainsKey("payerNumber"))
            {
                if (PublicExpensePayerNumber.TryParse(payer, out var number))
                {
                    row.PayerNumber = number.Value;
                }
                else
                {
                    input.Errors["payerNumber"] = ["公費負担者番号は8桁の数字で入れてください"];
                }
            }

            var recipient = input.String("recipientNumber", "受給者番号は文字で入れてください");
            if (!input.Errors.ContainsKey("recipientNumber") && !string.IsNullOrWhiteSpace(recipient))
            {
                if (PublicExpenseRecipientNumber.TryParse(recipient, out var number))
                {
                    row.RecipientNumber = number.Value;
                }
                else
                {
                    input.Errors["recipientNumber"] = ["受給者番号は7桁の数字で入れてください"];
                }
            }
        }

        row.ValidFrom = ReadDate(input, "validFrom", "開始日の形が正しくありません");
        row.ValidTo = ReadDate(input, "validTo", "終了日の形が正しくありません");
        if (row.ValidFrom is { } from && row.ValidTo is { } to && from > to && !input.Errors.ContainsKey("validTo"))
        {
            input.Errors["validTo"] = ["終了日は開始日より後の日にしてください"];
        }

        return input.Errors.Count == 0 ? row : null;
    }

    /// <summary>日付（YYYY-MM-DD）。無い・null は null。暦にない日付・形の違いは誤り。</summary>
    private static DateOnly? ReadDate(PatientBody input, string field, string message)
    {
        var text = input.String(field, message);
        if (text is null)
        {
            return null;
        }

        if (text.Length == 10 && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        input.Errors[field] = [message];
        return null;
    }

    // ---- 5.2 件の記録 ----

    private static async Task<IResult> CreateAsync(PatientId patientId, JsonElement body, Deps d, CancellationToken ct)
    {
        await d.UnitOfWork.BeginAsync(ct);
        var patient = await d.Queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var id = patient.Id;
        var input = PatientBody.Read(body, ["patientId", "requestId", "kind", .. ContentFields]);
        var requestId = BackgroundInput.Id(input, "requestId", "記録の識別子が正しくありません");
        var bodyPatient = BackgroundInput.Patient(input);
        var kind = InsuranceCodes.KindFromApi(input.String("kind", "保険の種類を選んでください"));
        if (kind is null)
        {
            input.Errors["kind"] = ["保険の種類を選んでください"];
        }

        var content = kind is null ? null : ReadContent(input, kind);
        if (input.ErrorResult() is { } invalid || content is null || requestId is null || bodyPatient is null)
        {
            return input.ErrorResult()!;
        }

        if (bodyPatient.Value != id)
        {
            return await PatientMismatchAsync(d, AuditAction.PatientInsuranceRecorded, id, null);
        }

        var staff = d.Staff;
        if (await d.Db.Insurances.AsNoTracking().SingleOrDefaultAsync(e => e.RequestId == requestId.Value, ct) is { } existing)
        {
            return await SameCreateAsync(d, existing, id, content, staff, ct);
        }

        await LockPatientAsync(d, id, ct);

        // ロックの下で同じ requestId をもう一度探す（同時に届いた同じ要求の先の方がコミットしていれば、ここで見える。5.2節の手順3）。
        if (await d.Db.Insurances.AsNoTracking().SingleOrDefaultAsync(e => e.RequestId == requestId.Value, ct) is { } first)
        {
            return await SameCreateAsync(d, first, id, content, staff, ct);
        }

        if (await DuplicateOfAsync(d, id, content, null, ct) is { } duplicate)
        {
            await d.UnitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "insurance-duplicate", "同じ番号の保険が既に記録されています", new() { ["insuranceId"] = duplicate });
        }

        var insurance = new InsuranceRow { Id = Guid.NewGuid(), PatientId = id, Kind = kind!, RequestId = requestId.Value, CreatedBy = staff };
        content.Id = Guid.NewGuid();
        content.PatientId = id;
        content.InsuranceId = insurance.Id;
        content.Version = 1;
        content.RecordedBy = staff;
        d.Db.Insurances.Add(insurance);
        d.Db.InsuranceVersions.Add(content);
        try
        {
            await d.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsRequestIdViolation(ex))
        {
            // 手順3でも見えない時機の同じ requestId の同時送信：新しいトランザクションで送り直しと同じ扱いにする（5.2節の手順6）。
            await d.UnitOfWork.RollbackAsync(ct);
            d.Db.ChangeTracker.Clear();
            await d.UnitOfWork.BeginAsync(ct);
            var winner = await d.Db.Insurances.AsNoTracking().SingleAsync(e => e.RequestId == requestId.Value, ct);
            return await SameCreateAsync(d, winner, id, content, staff, ct);
        }

        d.Recorder.Record(new AuditEvent(AuditAction.PatientInsuranceRecorded, AuditOutcome.Succeeded)
        {
            Patient = insurance.PatientId, Target = Target(AuditTargetType.Insurance, insurance.Id),
        });
        var saved = await d.Db.InsuranceVersions.AsNoTracking().SingleAsync(v => v.Id == content.Id, ct);
        var response = await WriteResponseAsync(d, saved, ct);
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Json(response, statusCode: StatusCodes.Status201Created);
    }

    /// <summary>同じ requestId の件がある：同じ職員・同じ患者・同じ種類・版1と同じ中身なら 200（今の版を返す）、違えば 409 request-id-reused（5.2節の手順2）。</summary>
    private static async Task<IResult> SameCreateAsync(Deps d, InsuranceRow existing, PatientId patient, InsuranceVersionRow content, StaffId staff, CancellationToken ct)
    {
        var versions = await VersionsOfAsync(d.Db, existing.Id, existing.PatientId, ct);
        if (existing.PatientId == patient && existing.Kind == content.Kind && existing.CreatedBy == staff && versions.Count > 0 && versions[0].SameContent(content))
        {
            var meta = await WriteResponseAsync(d, versions[^1], ct);
            await d.UnitOfWork.RollbackAsync(ct);
            return Results.Ok(meta);
        }

        await d.UnitOfWork.RollbackAsync(ct);
        return RequestIdReused();
    }

    /// <summary>同じ患者に、同じ種類で番号が同じ有効な件があればその件の ID（自分の件を除く）。勧告ロックの下で呼ぶ（3.5節）。</summary>
    private static async Task<Guid?> DuplicateOfAsync(Deps d, PatientId patient, InsuranceVersionRow content, Guid? self, CancellationToken ct)
    {
        var current = await CurrentVersionsAsync(d.Db, patient, ct);
        return current.FirstOrDefault(v => v.Status == InsuranceCodes.Active && v.InsuranceId != self && v.SameNumbers(content))?.InsuranceId;
    }

    // ---- 5.3 直す・5.4 取り消す ----

    private static async Task<IResult> VersionOperationAsync(PatientId patientId, Guid insuranceId, JsonElement body, bool retract, Deps d, CancellationToken ct)
    {
        await d.UnitOfWork.BeginAsync(ct);
        var patient = await d.Queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var id = patient.Id;
        var insurance = await d.Db.Insurances.AsNoTracking().SingleOrDefaultAsync(e => e.Id == insuranceId && e.PatientId == id, ct);
        if (insurance is null)
        {
            return NotFoundResults.NotFound();
        }

        var input = retract
            ? PatientBody.Read(body, "patientId", "expectedVersionId", "reason")
            : PatientBody.Read(body, ["patientId", "expectedVersionId", "reason", .. ContentFields]);
        var expected = BackgroundInput.Id(input, "expectedVersionId", "版の指定が正しくありません");
        if (expected is null)
        {
            return input.ErrorResult()!;
        }

        var versions = await VersionsOfAsync(d.Db, insurance.Id, id, ct);
        var seen = versions.SingleOrDefault(v => v.Id == expected.Value);
        if (seen is null)
        {
            return NotFoundResults.NotFound();
        }

        var bodyPatient = BackgroundInput.Patient(input);
        InsuranceVersionRow? content = null;
        string? reason;
        if (retract)
        {
            reason = BackgroundInput.Reason(input);
        }
        else
        {
            content = ReadContent(input, insurance.Kind);
            reason = DemographicsInput.NormalizeReason(input.String("reason", "理由は文字で入れてください"), input.Errors, out _);
        }

        if (input.ErrorResult() is { } invalid || bodyPatient is null)
        {
            return input.ErrorResult()!;
        }

        var action = retract ? AuditAction.PatientInsuranceRetracted : AuditAction.PatientInsuranceUpdated;
        if (bodyPatient.Value != id)
        {
            return await PatientMismatchAsync(d, action, id, Target(AuditTargetType.Insurance, insurance.Id));
        }

        var staff = d.Staff;
        var current = versions[^1];
        if (retract)
        {
            if (current.Status == InsuranceCodes.Retracted)
            {
                // 二重送信：同じ職員が、見ていた版の次の版として取り消していれば 200（5.4節）。
                if (current.Version == seen.Version + 1 && current.ChangeKind == InsuranceCodes.Retracted && current.RecordedBy == staff)
                {
                    var meta = await WriteResponseAsync(d, current, ct);
                    await d.UnitOfWork.RollbackAsync(ct);
                    return Results.Ok(meta);
                }

                await d.UnitOfWork.RollbackAsync(ct);
                return Retracted();
            }

            if (current.Id != seen.Id)
            {
                return await VersionConflictAsync(d, current, ct);
            }
        }
        else
        {
            if (current.Status == InsuranceCodes.Retracted)
            {
                await d.UnitOfWork.RollbackAsync(ct);
                return Retracted();
            }

            if (current.Id == seen.Id && current.SameContent(content!))
            {
                var meta = await WriteResponseAsync(d, current, ct);
                await d.UnitOfWork.RollbackAsync(ct);
                return Results.Ok(meta); // 何も変わらない：版を足さない
            }

            if (current.Id != seen.Id)
            {
                // 二重送信：今の版が「見ていた版の次の版で、同じ職員が同じ中身で書いた updated」なら 200（5.3節の手順4）。
                if (current.Version == seen.Version + 1 && current.ChangeKind == InsuranceCodes.Updated && current.RecordedBy == staff && current.SameContent(content!))
                {
                    var meta = await WriteResponseAsync(d, current, ct);
                    await d.UnitOfWork.RollbackAsync(ct);
                    return Results.Ok(meta);
                }

                return await VersionConflictAsync(d, current, ct);
            }

            if (!current.SameNumbers(content!))
            {
                await LockPatientAsync(d, id, ct);
                if (await DuplicateOfAsync(d, id, content!, insurance.Id, ct) is { } duplicate)
                {
                    await d.UnitOfWork.RollbackAsync(ct);
                    return Problem(StatusCodes.Status409Conflict, "insurance-duplicate", "同じ番号の保険が既に記録されています", new() { ["insuranceId"] = duplicate });
                }
            }
        }

        var next = retract ? current.CopyContent() : content!;
        next.Id = Guid.NewGuid();
        next.PatientId = id;
        next.InsuranceId = insurance.Id;
        next.Kind = insurance.Kind;
        next.Version = current.Version + 1;
        next.PrevVersion = current.Version;
        next.PrevStatus = current.Status;
        next.ChangeKind = retract ? InsuranceCodes.Retracted : InsuranceCodes.Updated;
        next.Status = retract ? InsuranceCodes.Retracted : InsuranceCodes.Active;
        next.Reason = reason;
        next.RecordedBy = staff;
        d.Db.InsuranceVersions.Add(next);
        try
        {
            await d.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // 同じ件を同時に変えた：読み直した今の版で 409。
            await d.UnitOfWork.RollbackAsync(ct);
            d.Db.ChangeTracker.Clear();
            await d.UnitOfWork.BeginAsync(ct);
            var now = (await VersionsOfAsync(d.Db, insurance.Id, id, ct))[^1];
            return await VersionConflictAsync(d, now, ct);
        }

        d.Recorder.Record(new AuditEvent(action, AuditOutcome.Succeeded)
        {
            Patient = next.PatientId, Target = Target(AuditTargetType.InsuranceVersion, next.Id),
        });
        var saved = await d.Db.InsuranceVersions.AsNoTracking().SingleAsync(v => v.Id == next.Id, ct);
        var response = await WriteResponseAsync(d, saved, ct);
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Json(response, statusCode: StatusCodes.Status201Created);
    }

    // ---- 5.5 確かめの記録 ----

    private static async Task<IResult> VerifyAsync(PatientId patientId, Guid insuranceId, JsonElement body, Deps d, CancellationToken ct)
    {
        await d.UnitOfWork.BeginAsync(ct);
        var patient = await d.Queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var id = patient.Id;
        var insurance = await d.Db.Insurances.AsNoTracking().SingleOrDefaultAsync(e => e.Id == insuranceId && e.PatientId == id, ct);
        if (insurance is null)
        {
            return NotFoundResults.NotFound();
        }

        var input = PatientBody.Read(body, "patientId", "requestId", "verifiedOn", "method");
        var requestId = BackgroundInput.Id(input, "requestId", "記録の識別子が正しくありません");
        var bodyPatient = BackgroundInput.Patient(input);
        var verifiedOn = ReadDate(input, "verifiedOn", "確かめた日の形が正しくありません");
        if (verifiedOn is null && !input.Errors.ContainsKey("verifiedOn"))
        {
            input.Errors["verifiedOn"] = ["確かめた日を入れてください"];
        }
        else if (verifiedOn is { } day && day > Today(d.Clock))
        {
            input.Errors["verifiedOn"] = ["確かめた日に先の日付は入れられません"];
        }

        var method = input.String("method", "確かめた方法を選んでください");
        if (method is null || !InsuranceCodes.Methods.Contains(method, StringComparer.Ordinal))
        {
            input.Errors["method"] = ["確かめた方法を選んでください"];
        }

        if (input.ErrorResult() is { } invalid || bodyPatient is null || requestId is null)
        {
            return input.ErrorResult()!;
        }

        if (bodyPatient.Value != id)
        {
            return await PatientMismatchAsync(d, AuditAction.PatientInsuranceVerified, id, Target(AuditTargetType.Insurance, insurance.Id));
        }

        InsuranceVerificationWriter.Result result;
        try
        {
            result = await InsuranceVerificationWriter.WriteAsync(d.Db, d.Recorder, insurance, verifiedOn!.Value, method!, requestId.Value, d.Staff, ct);
        }
        catch (DbUpdateException ex) when (IsRequestIdViolation(ex))
        {
            return await AfterRequestIdRaceAsync(d, insurance, verifiedOn!.Value, method!, requestId.Value, ct);
        }

        switch (result.Outcome)
        {
            case InsuranceVerificationOutcome.AlreadyRecorded:
                await d.UnitOfWork.RollbackAsync(ct);
                return Results.Ok(new { verificationId = result.Row!.Id, recordedAt = result.Row.RecordedAt });
            case InsuranceVerificationOutcome.RequestIdReused:
                await d.UnitOfWork.RollbackAsync(ct);
                return RequestIdReused();
            case InsuranceVerificationOutcome.InsuranceRetracted:
                await d.UnitOfWork.RollbackAsync(ct);
                return Retracted();
            case InsuranceVerificationOutcome.Recorded:
                break;
            default:
                throw new InvalidOperationException("確かめの記録の結果が想定と違います。");
        }

        await d.UnitOfWork.CommitAsync(ct);
        return Results.Json(new { verificationId = result.Row!.Id, recordedAt = result.Row.RecordedAt }, statusCode: StatusCodes.Status201Created);
    }

    /// <summary>同じ requestId の同時送信でコミットが一意制約に当たった：新しいトランザクションで二重送信の判定に読み替える（5.5節）。</summary>
    private static async Task<IResult> AfterRequestIdRaceAsync(Deps d, InsuranceRow insurance, DateOnly verifiedOn, string method, Guid requestId, CancellationToken ct)
    {
        await d.UnitOfWork.RollbackAsync(ct);
        d.Db.ChangeTracker.Clear();
        await d.UnitOfWork.BeginAsync(ct);
        var existing = await d.Db.InsuranceVerifications.AsNoTracking().SingleAsync(v => v.RequestId == requestId, ct);
        await d.UnitOfWork.RollbackAsync(ct);
        return InsuranceVerificationWriter.SameRequest(existing, insurance, verifiedOn, method, d.Staff)
            ? Results.Ok(new { verificationId = existing.Id, recordedAt = existing.RecordedAt })
            : RequestIdReused();
    }

    // ---- 5.6 読む ----

    private static async Task<IResult> ReadAsync(PatientId patientId, string? accessReason, string? include, Deps d, CancellationToken ct)
    {
        await d.UnitOfWork.BeginAsync(ct);
        var patient = await d.Queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        if (include is not null and not "history")
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["include"] = ["含める項目の指定が正しくありません"] });
        }

        var id = patient.Id;
        var visit = d.Services.GetService<IPatientVisitInfo>();
        var hasVisitToday = visit is not null && await visit.HasVisitTodayAsync(id, ct);
        var decision = await d.Access.OpenAsync(id, hasVisitToday, accessReason, Target(AuditTargetType.PatientInsurances, id.Value), ct);
        if (decision == PatientOpenDecision.ReasonRequired)
        {
            return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
        }

        if (decision == PatientOpenDecision.InvalidReason)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
        }

        var history = include == "history";
        var insurances = await d.Db.Insurances.AsNoTracking().Where(e => e.PatientId == id).ToListAsync(ct);
        var versions = await d.Db.InsuranceVersions.AsNoTracking().Where(v => v.PatientId == id).ToListAsync(ct);
        var verifications = await d.Db.InsuranceVerifications.AsNoTracking().Where(v => v.PatientId == id).ToListAsync(ct);
        var versionIds = versions.Select(v => v.Id).ToList();
        var acks = await d.Db.InsuranceReviewAcknowledgements.AsNoTracking().Where(a => a.PatientId == id).ToDictionaryAsync(a => a.InsuranceVersionId, ct);
        var staff = await d.Queries.StaffRefsAsync(
            versions.Select(v => v.RecordedBy).Concat(verifications.Select(v => v.RecordedBy)).Concat(acks.Values.Select(a => a.AcknowledgedBy)), ct);

        object VersionJson(InsuranceVersionRow v, InsuranceVersionRow? before, bool withChanged) => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["versionId"] = v.Id, ["version"] = v.Version, ["changeKind"] = v.ChangeKind, ["status"] = v.Status,
            ["insurerNumber"] = v.InsurerNumber, ["insuredSymbol"] = v.InsuredSymbol, ["insuredNumber"] = v.InsuredNumber, ["insuredBranch"] = v.InsuredBranch,
            ["insuredRelationship"] = v.InsuredRelationship, ["payerNumber"] = v.PayerNumber, ["recipientNumber"] = v.RecipientNumber,
            ["validFrom"] = v.ValidFrom is { } f ? Iso(f) : null, ["validTo"] = v.ValidTo is { } t ? Iso(t) : null,
            ["reason"] = v.Reason, ["recordedAt"] = v.RecordedAt, ["recordedBy"] = staff(v.RecordedBy),
            ["reviewAcknowledgement"] = acks.TryGetValue(v.Id, out var ack) ? new { acknowledgedAt = ack.AcknowledgedAt, acknowledgedBy = staff(ack.AcknowledgedBy) } : null,
            ["changedFields"] = withChanged ? (before is null ? [] : v.ChangedFrom(before)) : null,
        };

        object VerificationJson(InsuranceVerificationRow v) =>
            new { verificationId = v.Id, verifiedOn = Iso(v.VerifiedOn), method = v.Method, recordedAt = v.RecordedAt, recordedBy = staff(v.RecordedBy) };

        var items = new List<object>();
        foreach (var insurance in insurances.OrderBy(e => e.Kind == InsuranceCodes.Medical ? 0 : 1).ThenBy(e => e.CreatedAt).ThenBy(e => e.Id))
        {
            var own = versions.Where(v => v.InsuranceId == insurance.Id).OrderBy(v => v.Version).ToList();
            var current = own[^1];
            if (!history && current.Status != InsuranceCodes.Active)
            {
                continue;
            }

            var checks = verifications.Where(v => v.InsuranceId == insurance.Id).OrderByDescending(v => v.VerifiedOn).ThenByDescending(v => v.RecordedAt).ToList();
            var currentJson = (Dictionary<string, object?>)VersionJson(current, null, withChanged: false);
            currentJson.Remove("changedFields");
            items.Add(new
            {
                insuranceId = insurance.Id,
                kind = insurance.Kind,
                currentVersion = currentJson,
                lastVerification = checks.Count == 0 ? null : VerificationJson(checks[0]),
                history = history
                    ? new
                    {
                        versions = own.OrderByDescending(v => v.Version).Select(v => VersionJson(v, own.SingleOrDefault(b => b.Version == v.Version - 1), withChanged: true)).ToList(),
                        verifications = checks.Select(VerificationJson).ToList(),
                    }
                    : null,
            });
        }

        var response = new { patientId = id, insurances = items };
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Ok(response);
    }

    // ---- 5.7 確かめ終わり ----

    private static async Task<IResult> AcknowledgeAsync(PatientId patientId, Guid insuranceId, Guid versionId, Deps d, CancellationToken ct)
    {
        await d.UnitOfWork.BeginAsync(ct);
        var patient = await d.Queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var id = patient.Id;
        var version = await d.Db.InsuranceVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId && v.InsuranceId == insuranceId && v.PatientId == id, ct);
        if (version is null)
        {
            return NotFoundResults.NotFound();
        }

        if (version.ChangeKind == InsuranceCodes.Created)
        {
            await d.UnitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "review-not-required", "この版は確かめの対象ではありません");
        }

        if (await AckOfAsync(d, version, ct) is { } existing)
        {
            var again = await AckResponseAsync(d, version, existing, ct);
            await d.UnitOfWork.RollbackAsync(ct);
            return Results.Ok(again);
        }

        var ack = new InsuranceReviewAcknowledgementRow
        {
            Id = Guid.NewGuid(), PatientId = id, InsuranceVersionId = version.Id, ChangeKind = version.ChangeKind, AcknowledgedBy = d.Staff,
        };
        d.Db.InsuranceReviewAcknowledgements.Add(ack);
        try
        {
            await d.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            await d.UnitOfWork.RollbackAsync(ct);
            d.Db.ChangeTracker.Clear();
            await d.UnitOfWork.BeginAsync(ct);
            var first = await AckResponseAsync(d, version, (await AckOfAsync(d, version, ct))!, ct);
            await d.UnitOfWork.RollbackAsync(ct);
            return Results.Ok(first);
        }

        d.Recorder.Record(new AuditEvent(AuditAction.PatientInsuranceReviewAcknowledged, AuditOutcome.Succeeded)
        {
            Patient = version.PatientId, Target = Target(AuditTargetType.InsuranceVersion, version.Id),
        });
        var response = await AckResponseAsync(d, version, (await AckOfAsync(d, version, ct))!, ct);
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Json(response, statusCode: StatusCodes.Status201Created);
    }

    private static Task<InsuranceReviewAcknowledgementRow?> AckOfAsync(Deps d, InsuranceVersionRow version, CancellationToken ct) =>
        d.Db.InsuranceReviewAcknowledgements.AsNoTracking().SingleOrDefaultAsync(a => a.InsuranceVersionId == version.Id && a.PatientId == version.PatientId, ct);

    private static async Task<object> AckResponseAsync(Deps d, InsuranceVersionRow version, InsuranceReviewAcknowledgementRow ack, CancellationToken ct)
    {
        var staff = await d.Queries.StaffRefsAsync([ack.AcknowledgedBy], ct);
        return new { versionId = version.Id, acknowledgedAt = ack.AcknowledgedAt, acknowledgedBy = staff(ack.AcknowledgedBy) };
    }
}

/// <summary>確かめの記録の書き込み（5.5節と IPatientInsuranceVerificationRecorder で共通）。呼ぶ側のトランザクションに乗り、コミットしない。</summary>
internal static class InsuranceVerificationWriter
{
    internal sealed record Result(InsuranceVerificationOutcome Outcome, InsuranceVerificationRow? Row);

    public static bool SameRequest(InsuranceVerificationRow existing, InsuranceRow insurance, DateOnly verifiedOn, string method, StaffId staff) =>
        existing.PatientId == insurance.PatientId && existing.InsuranceId == insurance.Id && existing.VerifiedOn == verifiedOn
        && existing.Method == method && existing.RecordedBy == staff;

    /// <summary>
    /// 二重送信の判定（取り消し済みの判定より先）→ 取り消し済み → 行を足して監査を積む。保存（SaveChanges）までして、コミットは呼ぶ側。
    /// 同じ requestId の同時送信は、保存で一意制約の違反（DbUpdateException）になる。
    /// </summary>
    public static async Task<Result> WriteAsync(
        PatientsDbContext db, IAuditRecorder recorder, InsuranceRow insurance, DateOnly verifiedOn, string method, Guid requestId, StaffId staff, CancellationToken ct)
    {
        if (await db.InsuranceVerifications.AsNoTracking().SingleOrDefaultAsync(v => v.RequestId == requestId, ct) is { } existing)
        {
            return SameRequest(existing, insurance, verifiedOn, method, staff)
                ? new Result(InsuranceVerificationOutcome.AlreadyRecorded, existing)
                : new Result(InsuranceVerificationOutcome.RequestIdReused, null);
        }

        var current = (await InsuranceEndpoints.VersionsOfAsync(db, insurance.Id, insurance.PatientId, ct))[^1];
        if (current.Status == InsuranceCodes.Retracted)
        {
            return new Result(InsuranceVerificationOutcome.InsuranceRetracted, null);
        }

        var row = new InsuranceVerificationRow
        {
            Id = Guid.NewGuid(), PatientId = insurance.PatientId, InsuranceId = insurance.Id, VerifiedOn = verifiedOn, Method = method, RequestId = requestId, RecordedBy = staff,
        };
        db.InsuranceVerifications.Add(row);
        await db.SaveChangesAsync(ct);
        recorder.Record(new AuditEvent(AuditAction.PatientInsuranceVerified, AuditOutcome.Succeeded)
        {
            Patient = row.PatientId, Target = new AuditTarget(AuditTargetType.InsuranceVerification, AuditTargetId.From(row.Id)),
        });
        var saved = await db.InsuranceVerifications.AsNoTracking().SingleAsync(v => v.Id == row.Id, ct);
        return new Result(InsuranceVerificationOutcome.Recorded, saved);
    }
}
