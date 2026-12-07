using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.Patients.Background;

/// <summary>
/// アレルギー・既往歴・他院の処方薬の API（docs/specs/patient-background.md 5〜7節、ADR-0032）。
/// 判定の順（5.1節）：認証（401）→ 操作の権限（403）→ ID の形（400）→ 患者（404）→ 件・版・台帳の行（404）→ 入力（400）→
/// 作成・「なし」の分類が職種の範囲の外（403）→ patient-mismatch（409）→ 二重送信（200）→ 版の照らし（409 version-conflict）→ 状態による可否（409）→ 書き込み。
/// 書き込みの応答と 409 の本文は、件・版の ID、版の番号、種類、状態、時刻、職員だけ（内容を返さない）。応答・ログに入力の値を写さない。
/// </summary>
internal static partial class BackgroundEndpoints
{
    private const int MaxLedgerAttempts = 3;
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeZoneInfo ClinicTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    public static void Map(IEndpointRouteBuilder api)
    {
        var allergyRead = new[] { Operation.AllergyRecordView, Operation.FoodAllergyRecordView };
        var allergyWrite = new[] { Operation.AllergyRecord, Operation.FoodAllergyRecord };

        api.MapGet("/patients/{patientId}/allergies", (PatientId patientId, string? accessReason, string? include, HttpContext http, Deps d, CancellationToken ct) =>
            ReadAllergiesAsync(patientId, accessReason, include, refresh: false, http, d, ct)).RequireAnyOperation(allergyRead);
        api.MapGet("/patients/{patientId}/allergies/refresh", (PatientId patientId, string? accessReason, HttpContext http, Deps d, CancellationToken ct) =>
            ReadAllergiesAsync(patientId, accessReason, null, refresh: true, http, d, ct)).RequireAnyOperation(allergyRead).WithMetadata(DoesNotExtendSessionMetadata.Instance);
        api.MapGet("/patients/{patientId}/allergies/entries/{entryId:guid}", (PatientId patientId, Guid entryId, string? accessReason, Deps d, CancellationToken ct) =>
            ReadEntryAsync(patientId, entryId, accessReason, allergyPath: true, d, ct)).RequireAnyOperation(allergyRead);
        api.MapPost("/patients/{patientId}/allergies/entries", (PatientId patientId, JsonElement body, Deps d, CancellationToken ct) =>
            CreateAsync(patientId, body, null, d, ct)).RequireAnyOperation(allergyWrite);
        api.MapPost("/patients/{patientId}/allergies/entries/{entryId:guid}/versions", (PatientId patientId, Guid entryId, JsonElement body, Deps d, CancellationToken ct) =>
            EntryOperationAsync(patientId, entryId, body, EntryOp.Correct, allergyPath: true, d, ct)).RequireAnyOperation(allergyWrite);
        api.MapPost("/patients/{patientId}/allergies/entries/{entryId:guid}/retraction", (PatientId patientId, Guid entryId, JsonElement body, Deps d, CancellationToken ct) =>
            EntryOperationAsync(patientId, entryId, body, EntryOp.Retract, allergyPath: true, d, ct)).RequireAnyOperation(allergyWrite);
        api.MapPost("/patients/{patientId}/allergies/categories/{category}/none-confirmations", (PatientId patientId, string category, JsonElement body, Deps d, CancellationToken ct) =>
            NoneAsync(patientId, BackgroundSection.FromCategory(category), body, reconfirm: false, d, ct)).RequireAnyOperation(allergyWrite);

        api.MapGet("/patients/{patientId}/medical-background", (PatientId patientId, string? accessReason, string? include, HttpContext http, Deps d, CancellationToken ct) =>
            ReadMedicalAsync(patientId, accessReason, include, refresh: false, http, d, ct)).RequireOperation(Operation.AllergyRecordView);
        api.MapGet("/patients/{patientId}/medical-background/refresh", (PatientId patientId, string? accessReason, HttpContext http, Deps d, CancellationToken ct) =>
            ReadMedicalAsync(patientId, accessReason, null, refresh: true, http, d, ct)).RequireOperation(Operation.AllergyRecordView).WithMetadata(DoesNotExtendSessionMetadata.Instance);
        api.MapGet("/patients/{patientId}/medical-background/entries/{entryId:guid}", (PatientId patientId, Guid entryId, string? accessReason, Deps d, CancellationToken ct) =>
            ReadEntryAsync(patientId, entryId, accessReason, allergyPath: false, d, ct)).RequireOperation(Operation.AllergyRecordView);
        api.MapPost("/patients/{patientId}/medical-background/medical-history/entries", (PatientId patientId, JsonElement body, Deps d, CancellationToken ct) =>
            CreateAsync(patientId, body, BackgroundSection.MedicalHistory, d, ct)).RequireOperation(Operation.AllergyRecord);
        api.MapPost("/patients/{patientId}/medical-background/outside-medications/entries", (PatientId patientId, JsonElement body, Deps d, CancellationToken ct) =>
            CreateAsync(patientId, body, BackgroundSection.OutsideMedication, d, ct)).RequireOperation(Operation.AllergyRecord);
        foreach (var (suffix, op) in new[] { ("versions", EntryOp.Correct), ("retraction", EntryOp.Retract), ("discontinuation", EntryOp.Discontinue), ("reconfirmation", EntryOp.Reconfirm) })
        {
            api.MapPost($"/patients/{{patientId}}/medical-background/entries/{{entryId:guid}}/{suffix}", (PatientId patientId, Guid entryId, JsonElement body, Deps d, CancellationToken ct) =>
                EntryOperationAsync(patientId, entryId, body, op, allergyPath: false, d, ct)).RequireOperation(Operation.AllergyRecord);
        }

        api.MapPost("/patients/{patientId}/medical-background/sections/{section}/none-confirmations", (PatientId patientId, string section, JsonElement body, Deps d, CancellationToken ct) =>
            NoneAsync(patientId, MedicalSection(section), body, reconfirm: false, d, ct)).RequireOperation(Operation.AllergyRecord);
        api.MapPost("/patients/{patientId}/medical-background/sections/{section}/none-reconfirmations", (PatientId patientId, string section, JsonElement body, Deps d, CancellationToken ct) =>
            NoneAsync(patientId, MedicalSection(section), body, reconfirm: true, d, ct)).RequireOperation(Operation.AllergyRecord);
    }

    private static string? MedicalSection(string section) => section switch
    {
        "medical-history" => BackgroundSection.MedicalHistory,
        "outside-medications" => BackgroundSection.OutsideMedication,
        _ => null,
    };

    /// <summary>口が使う部品（要求ごと）。</summary>
    internal sealed class Deps(
        PatientQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, IPatientAccessAudit access, ICurrentUser user, IStaffDirectory staffDirectory,
        BackgroundOpenToken openToken, TimeProvider clock, ILogger<Deps> logger, IServiceProvider services)
    {
        public PatientQueries Queries => queries;

        public PatientsDbContext Db => queries.Db;

        public IUnitOfWork UnitOfWork => unitOfWork;

        public IAuditRecorder Recorder => recorder;

        public IPatientAccessAudit Access => access;

        public BackgroundOpenToken OpenToken => openToken;

        public TimeProvider Clock => clock;

        public ILogger Logger => logger;

        public IServiceProvider Services => services;

        public StaffId Staff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者がアレルギー・既往の操作を呼びました。");

        public Task<bool> CanAsync(Operation operation, CancellationToken ct) => staffDirectory.CanStaffPerformAsync(Staff, operation, ct);

        /// <summary>職員が読める区分（アレルギーの3分類のうち。5.4節）。</summary>
        public async Task<string[]> VisibleAllergyAsync(CancellationToken ct)
        {
            var drugOther = await CanAsync(Operation.AllergyRecordView, ct);
            var food = await CanAsync(Operation.FoodAllergyRecordView, ct);
            return BackgroundSection.Allergies.Where(s => s == BackgroundSection.AllergyFood ? food : drugOther).ToArray();
        }

        /// <summary>職員がその区分を書けるか（5.4節。薬・その他・既往・他院の薬は allergy.record、食物は allergy.record.food）。</summary>
        public Task<bool> CanWriteAsync(string section, CancellationToken ct) =>
            CanAsync(section == BackgroundSection.AllergyFood ? Operation.FoodAllergyRecord : Operation.AllergyRecord, ct);
    }

    private enum EntryOp
    {
        Correct,
        Retract,
        Discontinue,
        Reconfirm,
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

    private static DateOnly LocalDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, ClinicTimeZone).DateTime);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>一意制約の違反の種類（どの表の制約か）。</summary>
    private static string? UniqueViolationTable(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg ? pg.TableName + (pg.ConstraintName?.Contains("request_id", StringComparison.Ordinal) == true ? ":request_id" : "") : null;

    /// <summary>書き込みの拒否（範囲の外の分類の作成・「なし」は 403、範囲の外の件を指す操作は 404）。拒否は新しいトランザクションで記録する（ADR-0012）。</summary>
    private static async Task<IResult> DenyAsync(Deps d, Guid? entryId, bool notFound)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await d.Recorder.RecordFailureAsync(
            new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied)
            {
                Target = entryId is { } id ? new AuditTarget(AuditTargetType.BackgroundEntry, AuditTargetId.From(id)) : null,
            },
            timeout.Token);
        return notFound ? NotFoundResults.NotFound() : Results.Problem(statusCode: StatusCodes.Status403Forbidden);
    }

    private static async Task<object> EntryVersionMetaAsync(Deps d, BackgroundEntryVersionRow v, CancellationToken ct)
    {
        var staff = await d.Queries.StaffRefsAsync([v.RecordedBy], ct);
        return new { entryId = v.EntryId, versionId = v.Id, version = v.Version, changeKind = v.ChangeKind, status = v.Status, recordedAt = v.RecordedAt, recordedBy = staff(v.RecordedBy) };
    }

    private static async Task<IResult> EntryConflictAsync(Deps d, BackgroundEntryVersionRow current, CancellationToken ct)
    {
        var staff = await d.Queries.StaffRefsAsync([current.RecordedBy], ct);
        return Problem(StatusCodes.Status409Conflict, "version-conflict", "ほかの変更が先に保存されています", new()
        {
            ["versionId"] = current.Id, ["version"] = current.Version, ["changeKind"] = current.ChangeKind, ["status"] = current.Status,
            ["recordedAt"] = current.RecordedAt, ["recordedBy"] = staff(current.RecordedBy),
        });
    }

    private static async Task<IResult> StateConflictAsync(Deps d, SectionEventRow? head, CancellationToken ct)
    {
        var staff = head is null ? null : await d.Queries.StaffRefsAsync([head.RecordedBy], ct);
        return Problem(StatusCodes.Status409Conflict, "version-conflict", "ほかの変更が先に保存されています", new()
        {
            ["stateEventId"] = head?.Id, ["stateVersion"] = head?.StateVersion ?? 0, ["eventKind"] = head?.EventKind,
            ["recordedAt"] = head?.RecordedAt, ["recordedBy"] = head is null ? null : staff!(head.RecordedBy),
        });
    }

    private static Task<SectionEventRow?> HeadAsync(Deps d, PatientId patient, string section, CancellationToken ct) =>
        d.Db.SectionEvents.AsNoTracking().Where(e => e.PatientId == patient && e.Section == section).OrderByDescending(e => e.StateVersion).FirstOrDefaultAsync(ct);

    private static SectionEventRow NextEvent(PatientId patient, string section, SectionEventRow? head, string kind, Guid? entryId, int after, string? source, StaffId staff) => new()
    {
        Id = Guid.NewGuid(), PatientId = patient, Section = section, StateVersion = (head?.StateVersion ?? 0) + 1, EventKind = kind, EntryId = entryId,
        PrevStateVersion = head?.StateVersion, PrevEventKind = head?.EventKind, ActiveEntriesBefore = head?.ActiveEntriesAfter, ActiveEntriesAfter = after,
        Source = source, RecordedBy = staff,
    };

    private static void AddVersion(PatientsDbContext db, BackgroundEntryVersionRow v)
    {
        switch (v)
        {
            case AllergyEntryVersionRow a: db.AllergyVersions.Add(a); break;
            case MedicalHistoryEntryVersionRow m: db.MedicalHistoryVersions.Add(m); break;
            case OutsideMedicationEntryVersionRow o: db.OutsideMedicationVersions.Add(o); break;
            default: throw new InvalidOperationException("知らない件の版です。");
        }
    }

    private static async Task<List<BackgroundEntryVersionRow>> VersionsOfAsync(Deps d, BackgroundEntryRow entry, CancellationToken ct)
    {
        IQueryable<BackgroundEntryVersionRow> q = entry.Section switch
        {
            BackgroundSection.MedicalHistory => d.Db.MedicalHistoryVersions.AsNoTracking(),
            BackgroundSection.OutsideMedication => d.Db.OutsideMedicationVersions.AsNoTracking(),
            _ => d.Db.AllergyVersions.AsNoTracking(),
        };
        return await q.Where(v => v.EntryId == entry.Id && v.PatientId == entry.PatientId).OrderBy(v => v.Version).ToListAsync(ct);
    }

    /// <summary>台帳の一意制約の違反で、トランザクションをやり直す合図。</summary>
    private static readonly IResult RetryLedger = Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    private static async Task<IResult> WithLedgerRetryAsync(Deps d, Func<Task<IResult>> attempt, CancellationToken ct)
    {
        for (var i = 0; i < MaxLedgerAttempts; i++)
        {
            var result = await attempt();
            if (!ReferenceEquals(result, RetryLedger))
            {
                return result;
            }

            await d.UnitOfWork.RollbackAsync(ct);
        }

        return Problem(StatusCodes.Status503ServiceUnavailable, "temporarily-unavailable", "混み合っています。もう一度お試しください");
    }

    // ---- 6.1 件の作成 ----

    private static Task<IResult> CreateAsync(PatientId patientId, JsonElement body, string? fixedSection, Deps d, CancellationToken ct) =>
        WithLedgerRetryAsync(d, () => CreateOnceAsync(patientId, body, fixedSection, d, ct), ct);

    private static async Task<IResult> CreateOnceAsync(PatientId patientId, JsonElement body, string? fixedSection, Deps d, CancellationToken ct)
    {
        await d.UnitOfWork.BeginAsync(ct);
        var patient = await d.Queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var input = fixedSection switch
        {
            BackgroundSection.MedicalHistory => PatientBody.Read(body, "requestId", "patientId", "conditionName", "period", "note", "source"),
            BackgroundSection.OutsideMedication => PatientBody.Read(body, "requestId", "patientId", "drugName", "dosage", "prescriber", "source"),
            _ => PatientBody.Read(body, "requestId", "patientId", "category", "cause", "symptom"),
        };
        var requestId = BackgroundInput.Id(input, "requestId", "記録の識別子が正しくありません");
        var bodyPatient = BackgroundInput.Patient(input);
        var section = fixedSection ?? BackgroundSection.FromCategory(input.String("category", "分類を選んでください"));
        if (section is null)
        {
            input.Errors["category"] = ["分類を選んでください"];
        }

        var content = section is null ? null : BackgroundInput.Content(input, section);
        if (input.ErrorResult() is { } invalid || content is null || section is null || requestId is null || bodyPatient is null)
        {
            return input.ErrorResult()!;
        }

        if (fixedSection is null && !await d.CanWriteAsync(section, ct))
        {
            return await DenyAsync(d, null, notFound: false);
        }

        var id = patient.Id;
        if (bodyPatient.Value != id)
        {
            return Problem(StatusCodes.Status409Conflict, "patient-mismatch", "開いている患者と、記録しようとした患者が違います");
        }

        var staff = d.Staff;
        if (await d.Db.BackgroundEntries.AsNoTracking().SingleOrDefaultAsync(e => e.RequestId == requestId.Value, ct) is { } existing)
        {
            return await SameCreateAsync(d, existing, id, section, content, staff, ct);
        }

        var head = await HeadAsync(d, id, section, ct);
        var entry = new BackgroundEntryRow { Id = Guid.NewGuid(), PatientId = id, Section = section, RequestId = requestId.Value, CreatedBy = staff };
        content.Id = Guid.NewGuid();
        content.PatientId = id;
        content.EntryId = entry.Id;
        content.Version = 1;
        content.RecordedBy = staff;
        var ledger = NextEvent(id, section, head, SectionEventKind.EntryCreated, entry.Id, (head?.ActiveEntriesAfter ?? 0) + 1, null, staff);
        d.Db.BackgroundEntries.Add(entry);
        AddVersion(d.Db, content);
        d.Db.SectionEvents.Add(ledger);
        try
        {
            await d.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolationTable(ex) is { } table)
        {
            await d.UnitOfWork.RollbackAsync(ct);
            if (table == "background_entry:request_id")
            {
                // 同じ requestId が同時に届いた：先の件を、送り直しと同じ扱いで返す。
                await d.UnitOfWork.BeginAsync(ct);
                var first = await d.Db.BackgroundEntries.AsNoTracking().SingleAsync(e => e.RequestId == requestId.Value, ct);
                return await SameCreateAsync(d, first, id, section, content, staff, ct);
            }

            return RetryLedger;
        }

        d.Recorder.Record(new AuditEvent(AuditAction.PatientBackgroundEntryCreated, AuditOutcome.Succeeded)
        {
            Patient = entry.PatientId, Target = new AuditTarget(AuditTargetType.BackgroundEntry, AuditTargetId.From(entry.Id)),
        });
        var meta = await EntryVersionMetaAsync(d, content, ct);
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Json(WithState(meta, ledger), statusCode: StatusCodes.Status201Created);
    }

    /// <summary>応答と同じ名前の付け方（camelCase）。辞書に移すときに、入れ子の項目（recordedBy）の名前が変わらないようにする。</summary>
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static Dictionary<string, object?> WithState(object meta, SectionEventRow ledger)
    {
        var dict = JsonSerializer.SerializeToNode(meta, WebJson)!.AsObject().ToDictionary(p => p.Key, p => (object?)p.Value?.DeepClone(), StringComparer.Ordinal);
        dict["stateEventId"] = ledger.Id;
        dict["stateVersion"] = ledger.StateVersion;
        return dict;
    }

    /// <summary>同じ requestId の件がある：同じ職員・同じ患者・同じ分類・版1と同じ中身なら 200（今の版を返す）、違えば 409 request-id-reused（6.1節）。</summary>
    private static async Task<IResult> SameCreateAsync(Deps d, BackgroundEntryRow existing, PatientId patient, string section, BackgroundEntryVersionRow content, StaffId staff, CancellationToken ct)
    {
        var versions = await VersionsOfAsync(d, existing, ct);
        if (existing.PatientId == patient && existing.Section == section && existing.CreatedBy == staff && versions.Count > 0 && versions[0].SameContent(content))
        {
            var meta = await EntryVersionMetaAsync(d, versions[^1], ct);
            await d.UnitOfWork.RollbackAsync(ct);
            return Results.Ok(meta);
        }

        await d.UnitOfWork.RollbackAsync(ct);
        return Problem(StatusCodes.Status409Conflict, "request-id-reused", "この記録は既に別の内容で受け付けています");
    }

    // ---- 6.2・6.3・6.5（件）・6.6 件を指す操作 ----

    private static Task<IResult> EntryOperationAsync(PatientId patientId, Guid entryId, JsonElement body, EntryOp op, bool allergyPath, Deps d, CancellationToken ct) =>
        WithLedgerRetryAsync(d, () => EntryOperationOnceAsync(patientId, entryId, body, op, allergyPath, d, ct), ct);

    private static async Task<IResult> EntryOperationOnceAsync(PatientId patientId, Guid entryId, JsonElement body, EntryOp op, bool allergyPath, Deps d, CancellationToken ct)
    {
        await d.UnitOfWork.BeginAsync(ct);
        var patient = await d.Queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var id = patient.Id;
        var entry = await d.Db.BackgroundEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == entryId && e.PatientId == id, ct);
        if (entry is null || BackgroundSection.IsAllergy(entry.Section) != allergyPath
            || (op == EntryOp.Discontinue && entry.Section != BackgroundSection.OutsideMedication))
        {
            return NotFoundResults.NotFound();
        }

        if (allergyPath && !await d.CanWriteAsync(entry.Section, ct))
        {
            return await DenyAsync(d, entry.Id, notFound: true); // 範囲の外の件は、存在しない件と同じ 404（5.4節）
        }

        var input = op switch
        {
            EntryOp.Correct when allergyPath => PatientBody.Read(body, "patientId", "expectedVersionId", "category", "cause", "symptom"),
            EntryOp.Correct => PatientBody.Read(body, "patientId", "expectedVersionId", "section", "conditionName", "period", "note", "drugName", "dosage", "prescriber", "source"),
            EntryOp.Retract => PatientBody.Read(body, "patientId", "expectedVersionId", "reason"),
            EntryOp.Discontinue => PatientBody.Read(body, "patientId", "expectedVersionId", "endedPeriod"),
            _ => PatientBody.Read(body, "patientId", "expectedVersionId"),
        };
        var expected = BackgroundInput.Id(input, "expectedVersionId", "版の指定が正しくありません");
        if (expected is null)
        {
            return input.ErrorResult()!;
        }

        var versions = await VersionsOfAsync(d, entry, ct);
        var seen = versions.SingleOrDefault(v => v.Id == expected.Value);
        if (seen is null || versions.Count == 0)
        {
            return NotFoundResults.NotFound();
        }

        var bodyPatient = BackgroundInput.Patient(input);
        BackgroundEntryVersionRow? content = null;
        string? reason = null, endedPeriod = null, bodySection = null;
        switch (op)
        {
            case EntryOp.Correct:
                bodySection = allergyPath
                    ? BackgroundSection.FromCategory(input.String("category", "分類を選んでください"))
                    : input.String("section", "区分の指定が正しくありません") is { } s && s is BackgroundSection.MedicalHistory or BackgroundSection.OutsideMedication ? s : null;
                if (bodySection is null)
                {
                    input.Errors[allergyPath ? "category" : "section"] = [allergyPath ? "分類を選んでください" : "区分の指定が正しくありません"];
                }
                else
                {
                    var unused = bodySection == BackgroundSection.MedicalHistory ? new[] { "drugName", "dosage", "prescriber" }
                        : bodySection == BackgroundSection.OutsideMedication ? new[] { "conditionName", "period", "note" } : [];
                    foreach (var field in unused.Where(input.Has))
                    {
                        input.Errors[field] = ["知らない項目です"];
                    }

                    content = BackgroundInput.Content(input, bodySection);
                }

                break;
            case EntryOp.Retract:
                reason = BackgroundInput.Reason(input);
                break;
            case EntryOp.Discontinue:
                endedPeriod = BackgroundInput.Optional(input, "endedPeriod", 100);
                break;
        }

        if (input.ErrorResult() is { } invalid || bodyPatient is null)
        {
            return input.ErrorResult()!;
        }

        if (bodyPatient.Value != id)
        {
            return Problem(StatusCodes.Status409Conflict, "patient-mismatch", "開いている患者と、記録しようとした患者が違います");
        }

        var staff = d.Staff;
        var current = versions[^1];
        var nextKind = op switch
        {
            EntryOp.Correct => EntryChange.Corrected,
            EntryOp.Retract => EntryChange.Retracted,
            EntryOp.Discontinue => EntryChange.Discontinued,
            _ => EntryChange.Reconfirmed,
        };
        if (current.Id != seen.Id)
        {
            // 二重送信：今の版が「見ていた版の次の版で、同じ職員が同じ操作（訂正なら同じ中身）で書いたもの」なら、今の版を返す。
            var duplicate = current.Version == seen.Version + 1 && current.ChangeKind == nextKind && current.RecordedBy == staff
                && (op != EntryOp.Correct || (bodySection == entry.Section && current.SameContent(content!)));
            if (duplicate)
            {
                var meta = await EntryVersionMetaAsync(d, current, ct);
                await d.UnitOfWork.RollbackAsync(ct);
                return Results.Ok(meta);
            }

            return await EntryConflictAsync(d, current, ct);
        }

        if (op == EntryOp.Correct && bodySection != entry.Section)
        {
            return Problem(StatusCodes.Status409Conflict, "background-section-immutable", "分類は変えられません。取り消して正しい分類で記録し直してください");
        }

        if (current.Status == EntryChange.Retracted)
        {
            return Problem(StatusCodes.Status409Conflict, "background-entry-retracted", "この記録は取り消されています");
        }

        if (current.Status == EntryChange.Discontinued && op is EntryOp.Discontinue or EntryOp.Reconfirm)
        {
            return Problem(StatusCodes.Status409Conflict, "background-entry-discontinued", "この薬は服用終了になっています");
        }

        if (op == EntryOp.Correct && current.SameContent(content!))
        {
            var meta = await EntryVersionMetaAsync(d, current, ct);
            await d.UnitOfWork.RollbackAsync(ct);
            return Results.Ok(meta); // 何も変わらない：版を足さない
        }

        var next = op == EntryOp.Correct ? content! : current.CopyContent();
        next.Id = Guid.NewGuid();
        next.PatientId = id;
        next.EntryId = entry.Id;
        next.Section = entry.Section;
        next.Version = current.Version + 1;
        next.PrevVersion = current.Version;
        next.PrevStatus = current.Status;
        next.ChangeKind = nextKind;
        next.RecordedBy = staff;
        next.Status = op switch
        {
            EntryOp.Retract => EntryChange.Retracted,
            EntryOp.Discontinue => EntryChange.Discontinued,
            _ => current.Status,
        };
        next.RetractionReason = reason;
        if (next is OutsideMedicationEntryVersionRow outside)
        {
            outside.EndedPeriod = op == EntryOp.Discontinue ? endedPeriod : ((OutsideMedicationEntryVersionRow)current).EndedPeriod;
        }

        SectionEventRow? ledger = null;
        if (op is EntryOp.Retract or EntryOp.Discontinue)
        {
            var head = await HeadAsync(d, id, entry.Section, ct);
            var wasActive = current.Status == EntryChange.Active;
            var kind = op == EntryOp.Discontinue ? SectionEventKind.EntryDiscontinued : wasActive ? SectionEventKind.EntryRetracted : SectionEventKind.DiscontinuedEntryRetracted;
            var before = head?.ActiveEntriesAfter ?? 0;
            ledger = NextEvent(id, entry.Section, head, kind, entry.Id, wasActive ? before - 1 : before, null, staff);
            d.Db.SectionEvents.Add(ledger);
        }

        AddVersion(d.Db, next);
        try
        {
            await d.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolationTable(ex) is { } table)
        {
            await d.UnitOfWork.RollbackAsync(ct);
            if (table == "background_section_event")
            {
                return RetryLedger;
            }

            // 同じ件を同時に変えた：読み直した今の版で 409。
            await d.UnitOfWork.BeginAsync(ct);
            var now = (await VersionsOfAsync(d, entry, ct))[^1];
            return await EntryConflictAsync(d, now, ct);
        }

        var action = op switch
        {
            EntryOp.Correct => AuditAction.PatientBackgroundEntryCorrected,
            EntryOp.Retract => AuditAction.PatientBackgroundEntryRetracted,
            EntryOp.Discontinue => AuditAction.PatientBackgroundEntryDiscontinued,
            _ => AuditAction.PatientBackgroundEntryReconfirmed,
        };
        d.Recorder.Record(new AuditEvent(action, AuditOutcome.Succeeded)
        {
            Patient = next.PatientId, Target = new AuditTarget(AuditTargetType.BackgroundEntry, AuditTargetId.From(next.EntryId)),
        });
        var response = await EntryVersionMetaAsync(d, next, ct);
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Json(ledger is null ? response : WithState(response, ledger), statusCode: StatusCodes.Status201Created);
    }

    // ---- 6.4・6.5（なし） ----

    private static async Task<IResult> NoneAsync(PatientId patientId, string? section, JsonElement body, bool reconfirm, Deps d, CancellationToken ct)
    {
        await d.UnitOfWork.BeginAsync(ct);
        var patient = await d.Queries.FindPatientAsync(patientId, ct);
        if (patient is null || section is null)
        {
            return NotFoundResults.NotFound();
        }

        var id = patient.Id;
        var input = reconfirm ? PatientBody.Read(body, "patientId", "expectedStateEventId") : PatientBody.Read(body, "patientId", "expectedStateEventId", "source");
        var expectedId = BackgroundInput.Id(input, "expectedStateEventId", "状態の版の指定が正しくありません", required: false);
        if (input.Errors.ContainsKey("expectedStateEventId"))
        {
            return input.ErrorResult()!;
        }

        SectionEventRow? expected = null;
        if (expectedId is { } eid)
        {
            expected = await d.Db.SectionEvents.AsNoTracking().SingleOrDefaultAsync(e => e.Id == eid && e.PatientId == id && e.Section == section, ct);
            if (expected is null)
            {
                return NotFoundResults.NotFound();
            }
        }

        var bodyPatient = BackgroundInput.Patient(input);
        var source = reconfirm ? null : BackgroundInput.Source(input, section);
        if (input.ErrorResult() is { } invalid || bodyPatient is null)
        {
            return input.ErrorResult()!;
        }

        if (BackgroundSection.IsAllergy(section) && !await d.CanWriteAsync(section, ct))
        {
            return await DenyAsync(d, null, notFound: false);
        }

        if (bodyPatient.Value != id)
        {
            return Problem(StatusCodes.Status409Conflict, "patient-mismatch", "開いている患者と、記録しようとした患者が違います");
        }

        var staff = d.Staff;
        var head = await HeadAsync(d, id, section, ct);
        var kind = reconfirm ? SectionEventKind.NoneReconfirmed : SectionEventKind.NoneConfirmed;
        if (head?.Id != expected?.Id)
        {
            // 二重送信：先頭が「見ていた行の次の行で、同じ職員が同じ出どころで書いた同じ種類の行」なら 200。
            if (head is not null && head.StateVersion == (expected?.StateVersion ?? 0) + 1 && head.EventKind == kind && head.RecordedBy == staff && head.Source == source)
            {
                var meta = await StateMetaAsync(d, head, ct);
                await d.UnitOfWork.RollbackAsync(ct);
                return Results.Ok(meta);
            }

            return await StateConflictAsync(d, head, ct);
        }

        if (reconfirm && (head is null || !SectionEventKind.IsNone(head.EventKind)))
        {
            return Problem(StatusCodes.Status409Conflict, "none-confirmation-not-effective", "「なし（確認済み）」の記録が効力を持っていません");
        }

        if (!reconfirm && (head?.ActiveEntriesAfter ?? 0) > 0)
        {
            return Problem(StatusCodes.Status409Conflict, "background-entries-exist", "この分類には記録があるので「なし」にできません");
        }

        var ledger = NextEvent(id, section, head, kind, null, 0, source, staff);
        d.Db.SectionEvents.Add(ledger);
        try
        {
            await d.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolationTable(ex) is not null)
        {
            await d.UnitOfWork.RollbackAsync(ct);
            await d.UnitOfWork.BeginAsync(ct);
            return await StateConflictAsync(d, await HeadAsync(d, id, section, ct), ct);
        }

        d.Recorder.Record(new AuditEvent(reconfirm ? AuditAction.PatientBackgroundNoneReconfirmed : AuditAction.PatientBackgroundNoneConfirmed, AuditOutcome.Succeeded)
        {
            Patient = ledger.PatientId, Target = new AuditTarget(AuditTargetType.BackgroundSectionEvent, AuditTargetId.From(ledger.Id)),
        });
        var response = await StateMetaAsync(d, ledger, ct);
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Json(response, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<object> StateMetaAsync(Deps d, SectionEventRow e, CancellationToken ct)
    {
        var staff = await d.Queries.StaffRefsAsync([e.RecordedBy], ct);
        return new { stateEventId = e.Id, stateVersion = e.StateVersion, eventKind = e.EventKind, recordedAt = e.RecordedAt, recordedBy = staff(e.RecordedBy) };
    }
}
