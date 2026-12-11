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

namespace Zero.Modules.Patients;

/// <summary>
/// 患者の API（docs/specs/patients.md 5節）。判定の順は、認証 → 操作の権限（403）→ 対象の取得（404）→ 入力の検査（400）→ 業務の判断（409）。
/// 患者情報を返す応答は、監査ログのコミットの後にだけ返す。応答・失敗の本文・ログに要求の値を写さない。
/// 基本情報の項目を返すのは詳細（5.4節、閲覧の記録 OpenAsync の後）と、識別情報の行の一覧（検索・候補・確かめ待ち・有効な印）だけ。
/// </summary>
internal static class PatientEndpoints
{
    private const int SearchLimit = 50;
    private const int ReviewLimit = 200;
    private const int CandidateIdsLimit = 50;

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/patients", RegisterAsync).RequireOperation(Operation.PatientRegister);
        api.MapPost("/patients/search", SearchAsync).RequireOperation(Operation.PatientBasicRead);
        api.MapGet("/patients/correction-reviews", ReviewsAsync).RequireOperation(Operation.PatientRegisterView);
        api.MapGet("/patients/correction-reviews/count", ReviewCountAsync).RequireOperation(Operation.PatientRegisterView);
        api.MapGet("/patients/identity-links", ActiveLinksAsync).RequireOperation(Operation.PatientDuplicateFlagView);
        api.MapGet("/patients/{patientId}", DetailAsync).RequireOperation(Operation.PatientBasicRead);
        api.MapPost("/patients/{patientId}/demographics-versions", CorrectAsync).RequireOperation(Operation.PatientRegister);
        api.MapPost("/patients/{patientId}/demographics-versions/{versionId}/review-acknowledgement", AcknowledgeAsync).RequireOperation(Operation.PatientRegister);
        api.MapPost("/patients/{patientId}/identity-links", LinkAsync).RequireOperation(Operation.PatientDuplicateFlag);
        api.MapPost("/patients/{patientId}/identity-links/{linkId}/removal", UnlinkAsync).RequireOperation(Operation.PatientDuplicateFlag);
    }

    // ---- 共通 ----

    private static IResult Problem(int status, string type, string title, Dictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "urn:zero:problem:" + type,
            ["title"] = title,
            ["status"] = status,
        };
        foreach (var (key, value) in extra ?? [])
        {
            body[key] = value;
        }

        return Results.Json(body, contentType: "application/problem+json", statusCode: status);
    }

    private static IResult Invalid(string field, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static StaffId CurrentStaff(ICurrentUser user) =>
        user.StaffId ?? throw new InvalidOperationException("職員でない利用者が患者の操作を呼びました。");

    private static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static object VersionMeta(DemographicsVersionRow v, Func<StaffId, StaffRef> staff) => new
    {
        versionId = v.Id,
        version = v.Version,
        changeKind = v.ChangeKind,
        recordedAt = v.RecordedAt,
        recordedBy = staff(v.RecordedBy),
    };

    private static NewPatient ReadDemographics(PatientBody body)
    {
        const string text = "文字で入れてください";
        return new NewPatient(
            body.String("name", "氏名を入れてください"),
            body.String("nameKana", "カナを入れてください"),
            body.String("birthDate", "生年月日を正しい日付で入れてください"),
            body.String("sex", "性別を選んでください"),
            body.String("postalCode", "郵便番号は7桁の数字で入れてください"),
            body.String("address", text),
            body.String("phone", "電話番号は数字で入れてください"));
    }

    // ---- 5.1 登録 ----

    private static async Task<IResult> RegisterAsync(
        JsonElement body, HttpContext context, PatientQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user, ITenantContext tenant,
        IServiceProvider services, CancellationToken ct)
    {
        var input = PatientBody.Read(body, "requestId", "name", "nameKana", "birthDate", "sex", "postalCode", "address", "phone", "duplicateDecision");
        var requestIdText = input.String("requestId", "登録の識別子が正しくありません");
        if (!Guid.TryParse(requestIdText, out var requestId) || requestId == Guid.Empty)
        {
            input.Errors["requestId"] = ["登録の識別子が正しくありません"];
        }

        var demographics = DemographicsInput.Validate(ReadDemographics(input), queries.Today, input.Errors);
        HashSet<PatientId>? decided = null;
        if (input.Element("duplicateDecision") is { } decision)
        {
            decided = ReadDecision(decision);
            if (decided is null)
            {
                input.Errors["duplicateDecision"] = ["別人として登録するときの形が正しくありません"];
            }
        }

        if (input.ErrorResult() is { } invalid || demographics is null)
        {
            return input.ErrorResult()!;
        }

        var staff = CurrentStaff(user);
        await unitOfWork.BeginAsync(ct);
        if (await ByRequestIdAsync(queries, requestId, ct) is { } existing)
        {
            return await SameRequestAsync(queries, existing, demographics, staff, ct);
        }

        // 手順3：ロックの前の確かめ。候補があり、見せた候補のすべてを含む「別人として登録」がなければ、何も登録しない。
        var candidates = await queries.CandidatesAsync(demographics.NameKanaKey, demographics.BirthDate, null, ct);
        if (candidates.Count > 0 && (decided is null || !candidates.All(decided.Contains)))
        {
            // 同じ requestId の同時の要求が、手順2と手順3の照会のあいだにコミットすると、その患者が候補に見える（READ COMMITTED は
            // 照会ごとに見え方が新しくなる）。候補を返す前に同じ requestId をもう一度探し、あれば手順2と同じ扱いにする（#380 の CI で見つけた競合）。
            if (await ByRequestIdAsync(queries, requestId, ct) is { } registeredMeanwhile)
            {
                return await SameRequestAsync(queries, registeredMeanwhile, demographics, staff, ct);
            }

            var conflict = await CandidatesProblemAsync(queries, candidates, services, ct);
            recorder.Record(new AuditEvent(AuditAction.PatientSearched, AuditOutcome.Succeeded));
            await unitOfWork.CommitAsync(ct);
            return conflict;
        }

        // 手順4：連番の行をロックして本体を得る。ここから同じ医療機関の登録は1件ずつになる。
        // 医療機関はいまの医療機関（ITenantContext）から取り、パラメータで渡す。行単位のセキュリティの WITH CHECK も、別の医療機関の行を拒む。
        var tenantId = tenant.Required.Value;
        var numberBody = await queries.Db.Database.SqlQuery<long>($"""
            INSERT INTO patients.patient_number_counter (tenant_id, last_body)
            VALUES ({tenantId}, 1)
            ON CONFLICT (tenant_id) DO UPDATE SET last_body = patients.patient_number_counter.last_body + 1
            RETURNING last_body AS "Value"
            """).ToListAsync(ct);

        // 手順5：ロックの下でもう一度確かめる（同じ requestId の同時の要求、待つ間に登録された候補）。
        if (await ByRequestIdAsync(queries, requestId, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return await AgainAsync(queries, unitOfWork, requestId, demographics, staff, ct);
        }

        candidates = await queries.CandidatesAsync(demographics.NameKanaKey, demographics.BirthDate, null, ct);
        if (candidates.Count > 0 && (decided is null || !candidates.All(decided.Contains)))
        {
            var conflict = await CandidatesProblemAsync(queries, candidates, services, ct);
            await recorder.RecordFailureAsync(new AuditEvent(AuditAction.PatientSearched, AuditOutcome.Succeeded), CancellationToken.None);
            return conflict;
        }

        // 手順6：患者・版1・見せた候補を書く。
        var patient = new PatientRow
        {
            Id = PatientId.New(),
            PatientNumber = PatientNumber.FromBody(numberBody.Single()).Value,
            RegistrationRequestId = requestId,
            DuplicateCheck = candidates.Count == 0 ? "no_candidates" : "registered_as_distinct",
            RegisteredBy = staff,
        };
        var version = NewVersion(patient.Id, 1, PatientChangeKind.Registration, demographics, null, staff);
        queries.Db.Patients.Add(patient);
        queries.Db.Versions.Add(version);
        foreach (var candidate in candidates)
        {
            queries.Db.DismissedCandidates.Add(new DismissedCandidateRow { PatientId = patient.Id, CandidatePatientId = candidate });
        }

        try
        {
            await queries.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // 手順8：手順5でも見えない時機の同時送信。手順2と同じ扱いに読み替える。
            await unitOfWork.RollbackAsync(ct);
            return await AgainAsync(queries, unitOfWork, requestId, demographics, staff, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.PatientRegistered, AuditOutcome.Succeeded) { Patient = patient.Id, Target = AuditTarget.OfPatient(patient.Id) });
        await unitOfWork.CommitAsync(ct);
        context.Response.Headers.Location = $"/api/patients/{patient.Id}";
        return Results.Json(RegistrationResponse(patient, version), statusCode: StatusCodes.Status201Created);
    }

    private static HashSet<PatientId>? ReadDecision(JsonElement decision)
    {
        if (decision.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            return ReadDecisionItems(decision);
        }
        catch (InvalidOperationException)
        {
            return null; // UTF-8 として読めない文字列（#221）は形の誤りと同じに扱う
        }
    }

    private static HashSet<PatientId>? ReadDecisionItems(JsonElement decision)
    {
        var ids = new HashSet<PatientId>();
        var sawKind = false;
        var sawIds = false;
        foreach (var property in decision.EnumerateObject())
        {
            switch (property.Name)
            {
                case "kind" when property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() == "register_as_distinct":
                    sawKind = true;
                    break;
                case "candidatePatientIds" when property.Value.ValueKind == JsonValueKind.Array && property.Value.GetArrayLength() <= CandidateIdsLimit:
                    foreach (var item in property.Value.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String || !PatientId.TryParse(item.GetString(), out var id))
                        {
                            return null;
                        }

                        ids.Add(id);
                    }

                    sawIds = true;
                    break;
                default:
                    return null;
            }
        }

        return sawKind && sawIds ? ids : null;
    }

    private static Task<PatientRow?> ByRequestIdAsync(PatientQueries queries, Guid requestId, CancellationToken ct) =>
        queries.Db.Patients.AsNoTracking().SingleOrDefaultAsync(p => p.RegistrationRequestId == requestId, ct);

    private static async Task<IResult> AgainAsync(PatientQueries queries, IUnitOfWork unitOfWork, Guid requestId, Demographics demographics, StaffId staff, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var existing = await ByRequestIdAsync(queries, requestId, ct)
            ?? throw new InvalidOperationException("同じ登録の識別子の患者が見つかりません。");
        return await SameRequestAsync(queries, existing, demographics, staff, ct);
    }

    /// <summary>手順2：同じ requestId の患者がいる。中身と職員が同じなら 200（監査は足さない）、違えば 409 request-id-reused。</summary>
    private static async Task<IResult> SameRequestAsync(PatientQueries queries, PatientRow existing, Demographics demographics, StaffId staff, CancellationToken ct)
    {
        var first = await queries.Db.Versions.AsNoTracking().SingleAsync(v => v.PatientId == existing.Id && v.Version == 1, ct);
        var stored = PatientQueries.ToDemographics(first);
        if (existing.RegisteredBy == staff && stored.SameIdentity(demographics) && stored.SameContact(demographics))
        {
            return Results.Ok(RegistrationResponse(existing, first));
        }

        object? registered = existing.RegisteredBy == staff
            ? new { patientId = existing.Id.Value, patientNumber = existing.PatientNumber.ToString(CultureInfo.InvariantCulture) }
            : null;
        return Problem(StatusCodes.Status409Conflict, "request-id-reused", "この登録は既に別の内容で受け付けています", new() { ["registeredPatient"] = registered });
    }

    private static object RegistrationResponse(PatientRow patient, DemographicsVersionRow version) => new
    {
        patientId = patient.Id.Value,
        patientNumber = patient.PatientNumber.ToString(CultureInfo.InvariantCulture),
        demographicsVersionId = version.Id,
        demographicsVersion = version.Version,
    };

    private static DemographicsVersionRow NewVersion(PatientId patient, int number, string kind, Demographics d, string? reason, StaffId staff) => new()
    {
        Id = Guid.NewGuid(),
        PatientId = patient,
        Version = number,
        ChangeKind = kind,
        Name = d.Name,
        NameKana = d.NameKana,
        NameKanaKey = d.NameKanaKey,
        BirthDate = d.BirthDate,
        Sex = SexCodes.Code(d.Sex),
        PostalCode = d.PostalCode,
        Address = d.Address,
        Phone = d.Phone,
        Reason = reason,
        RecordedBy = staff,
    };

    private static async Task<IResult> CandidatesProblemAsync(PatientQueries queries, List<PatientId> candidates, IServiceProvider services, CancellationToken ct)
    {
        var shown = candidates.Take(SearchLimit).ToList();
        var rows = await queries.IdentityRowsAsync(shown, ct);
        var visit = services.GetService<IPatientVisitInfo>();
        var lastVisits = visit is null ? null : await visit.GetLastVisitDatesAsync(shown, ct);
        var items = shown.Where(rows.ContainsKey).Select(id =>
        {
            var r = rows[id];
            return new
            {
                r.PatientId, r.PatientNumber, r.Name, r.NameKana, r.BirthDate, r.Age, r.Sex, r.HasActiveIdentityLink,
                lastVisitDate = lastVisits is not null && lastVisits.TryGetValue(id, out var last) && last is { } d ? Iso(d) : null,
            };
        }).ToList();
        return Problem(StatusCodes.Status409Conflict, "duplicate-candidates", "同じ読みと生年月日の患者がいます", new()
        {
            ["visitInfoAvailable"] = visit is not null,
            ["candidates"] = items,
            ["truncated"] = candidates.Count > SearchLimit,
        });
    }

    // ---- 5.3 検索 ----

    private static async Task<IResult> SearchAsync(JsonElement body, PatientQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        var input = PatientBody.Read(body, "patientNumber", "nameKanaPrefix", "nameKanaExact", "birthDate", "phone");
        var numberText = input.String("patientNumber", "患者IDに誤りがあります。もう一度確かめてください");
        var prefixText = input.String("nameKanaPrefix", "カタカナで入れてください");
        var exactText = input.String("nameKanaExact", "カタカナで入れてください");
        var birthText = input.String("birthDate", "生年月日を正しい日付で入れてください");
        var phoneText = input.String("phone", "電話番号は数字で入れてください");
        long? number = null;
        if (!string.IsNullOrWhiteSpace(numberText))
        {
            if (PatientNumber.TryParse(numberText, out var parsed))
            {
                number = parsed.Value;
            }
            else
            {
                input.Errors["patientNumber"] = ["患者IDに誤りがあります。もう一度確かめてください"];
            }
        }

        string? prefix = null, exact = null;
        if (!string.IsNullOrEmpty(prefixText) && DemographicsInput.NormalizeKana(prefixText, "nameKanaPrefix", input.Errors) is { } p)
        {
            prefix = DemographicsInput.KanaKey(p);
        }

        if (!string.IsNullOrEmpty(exactText) && DemographicsInput.NormalizeKana(exactText, "nameKanaExact", input.Errors) is { } e)
        {
            exact = DemographicsInput.KanaKey(e);
        }

        if (!string.IsNullOrEmpty(prefixText) && !string.IsNullOrEmpty(exactText))
        {
            input.Errors["nameKanaExact"] = ["カナの先頭と完全一致は同時に指定できません"];
        }

        DateOnly? birth = string.IsNullOrEmpty(birthText) ? null : DemographicsInput.ParseBirthDate(birthText, DateOnly.MaxValue, input.Errors);
        var phone = string.IsNullOrEmpty(phoneText) ? null : DemographicsInput.NormalizePhone(phoneText, "phone", input.Errors);
        if (input.Errors.Count == 0 && number is null && prefix is null && exact is null && birth is null && phone is null)
        {
            input.Errors["search"] = ["探す条件を1つ以上入れてください"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        await unitOfWork.BeginAsync(ct);
        var query = from v in queries.Current
                    join pt in queries.Db.Patients.AsNoTracking() on v.PatientId equals pt.Id
                    select new { v, pt.PatientNumber };
        if (number is { } n) query = query.Where(x => x.PatientNumber == n);
        if (prefix is { } kp) query = query.Where(x => x.v.NameKanaKey.StartsWith(kp));
        if (exact is { } ke) query = query.Where(x => x.v.NameKanaKey == ke);
        if (birth is { } b) query = query.Where(x => x.v.BirthDate == b);
        if (phone is { } ph) query = query.Where(x => x.v.Phone == ph);
        var found = await query.OrderBy(x => x.v.NameKanaKey).ThenBy(x => x.v.BirthDate).ThenBy(x => x.v.PatientId)
            .Select(x => x.v.PatientId).Take(SearchLimit + 1).ToListAsync(ct);
        var shown = found.Take(SearchLimit).ToList();
        var rows = await queries.IdentityRowsAsync(shown, ct);
        recorder.Record(new AuditEvent(AuditAction.PatientSearched, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { results = shown.Where(rows.ContainsKey).Select(id => rows[id]).ToList(), truncated = found.Count > SearchLimit });
    }

    // ---- 5.4 詳細 ----

    private static readonly string[] Includes = ["versions", "identityLinkHistory"];

    private static async Task<IResult> DetailAsync(
        PatientId patientId, string? accessReason, string? include, PatientQueries queries, IUnitOfWork unitOfWork, IPatientAccessAudit access, IServiceProvider services, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var patient = await queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var includes = (include ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (includes.Any(i => !Includes.Contains(i, StringComparer.Ordinal)))
        {
            return Invalid("include", "追加で読むものの指定が正しくありません");
        }

        var visit = services.GetService<IPatientVisitInfo>();
        var hasVisitToday = visit is not null && await visit.HasVisitTodayAsync(patient.Id, ct);
        switch (await access.OpenAsync(patient.Id, hasVisitToday, accessReason, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                return Invalid("accessReason", "開く理由の指定が正しくありません");
        }

        // ここから患者情報を読む（閲覧の記録はコミットの直前に書かれる）。患者IDは読んだ行の値を使う。
        var id = patient.Id;
        var versions = await queries.Db.Versions.AsNoTracking().Where(v => v.PatientId == id).OrderBy(v => v.Version).ToListAsync(ct);
        var current = versions[^1];
        var acks = await queries.Db.ReviewAcknowledgements.AsNoTracking().Where(a => a.PatientId == id).ToListAsync(ct);
        var allLinks = await queries.Db.IdentityLinks.AsNoTracking().Where(l => l.PatientLow == id || l.PatientHigh == id).ToListAsync(ct);
        var linkIds = allLinks.Select(l => l.Id).ToList();
        var removals = await queries.Db.IdentityLinkRemovals.AsNoTracking().Where(r => linkIds.Contains(r.LinkId)).ToListAsync(ct);
        var active = allLinks.Where(l => !removals.Any(r => r.LinkId == l.Id)
            && !allLinks.Any(n => n.PatientLow == l.PatientLow && n.PatientHigh == l.PatientHigh && n.Generation > l.Generation)).ToList();
        var others = allLinks.Select(l => l.PatientLow == id ? l.PatientHigh : l.PatientLow).Distinct().ToList();
        var otherRows = await (from v in queries.Current
                               join p in queries.Db.Patients.AsNoTracking() on v.PatientId equals p.Id
                               where others.Contains(v.PatientId)
                               select new { v, p.PatientNumber }).ToListAsync(ct);
        var dismissed = includes.Contains("versions")
            ? await (from d in queries.Db.DismissedCandidates.AsNoTracking()
                     join p in queries.Db.Patients.AsNoTracking() on d.CandidatePatientId equals p.Id
                     where d.PatientId == id
                     select new { p.Id, p.PatientNumber }).ToListAsync(ct)
            : [];
        var dismissedItems = dismissed.Select(d => new { patientId = d.Id.Value, patientNumber = d.PatientNumber.ToString(CultureInfo.InvariantCulture) }).ToList();
        var hasSameKana = await queries.Current.AnyAsync(v => v.NameKanaKey == current.NameKanaKey && v.PatientId != id, ct);
        var staffIds = versions.Select(v => v.RecordedBy).Append(patient.RegisteredBy)
            .Concat(acks.Select(a => a.AcknowledgedBy)).Concat(allLinks.Select(l => l.CreatedBy)).Concat(removals.Select(r => r.RemovedBy));
        var staff = await queries.StaffRefsAsync(staffIds, ct);
        var today = queries.Today;

        object LinkItem(IdentityLinkRow l)
        {
            var otherId = l.PatientLow == id ? l.PatientHigh : l.PatientLow;
            var o = otherRows.SingleOrDefault(x => x.v.PatientId == otherId);
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["linkId"] = l.Id,
                ["otherPatient"] = o is null ? null : new
                {
                    patientId = otherId.Value, patientNumber = o.PatientNumber.ToString(CultureInfo.InvariantCulture),
                    name = o.v.Name, nameKana = o.v.NameKana, birthDate = Iso(o.v.BirthDate), sex = o.v.Sex,
                },
                ["reason"] = l.Reason,
                ["createdAt"] = l.CreatedAt,
                ["createdBy"] = staff(l.CreatedBy),
            };
        }

        List<Dictionary<string, object?>>? versionItems = null;
        if (includes.Contains("versions"))
        {
            versionItems = [];
            for (var i = versions.Count - 1; i >= 0; i--)
            {
                var v = versions[i];
                var d = PatientQueries.ToDemographics(v);
                var item = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["versionId"] = v.Id,
                    ["version"] = v.Version,
                    ["changeKind"] = v.ChangeKind,
                    ["name"] = v.Name,
                    ["nameKana"] = v.NameKana,
                    ["birthDate"] = Iso(v.BirthDate),
                    ["sex"] = v.Sex,
                    ["postalCode"] = v.PostalCode,
                    ["address"] = v.Address,
                    ["phone"] = v.Phone,
                    ["changedFields"] = i == 0 ? new List<string>() : d.ChangedFrom(PatientQueries.ToDemographics(versions[i - 1])),
                    ["reason"] = v.Reason,
                    ["recordedAt"] = v.RecordedAt,
                    ["recordedBy"] = staff(v.RecordedBy),
                };
                if (v.ChangeKind == PatientChangeKind.IdentityCorrection)
                {
                    var ack = acks.SingleOrDefault(a => a.Version == v.Version);
                    item["reviewAcknowledgement"] = ack is null ? null : new { acknowledgedAt = ack.AcknowledgedAt, acknowledgedBy = staff(ack.AcknowledgedBy) };
                }

                if (v.Version == 1)
                {
                    item["duplicateCheck"] = new { result = patient.DuplicateCheck, dismissedCandidates = dismissedItems };
                }

                versionItems.Add(item);
            }
        }

        List<object>? history = null;
        if (includes.Contains("identityLinkHistory"))
        {
            history = allLinks.OrderByDescending(l => l.CreatedAt).ThenByDescending(l => l.Generation).Select(l =>
            {
                var item = (Dictionary<string, object?>)LinkItem(l);
                var removal = removals.SingleOrDefault(r => r.LinkId == l.Id);
                item["removal"] = removal is null ? null : new { reason = removal.Reason, removedAt = removal.RemovedAt, removedBy = staff(removal.RemovedBy) };
                return (object)item;
            }).ToList();
        }

        var lastVisit = visit is null ? null : await visit.GetLastVisitDatesAsync([id], ct);
        var response = new
        {
            patientId = id.Value,
            patientNumber = patient.PatientNumber.ToString(CultureInfo.InvariantCulture),
            demographicsVersion = VersionMeta(current, staff),
            name = current.Name,
            nameKana = current.NameKana,
            birthDate = Iso(current.BirthDate),
            age = DemographicsInput.Age(current.BirthDate, today),
            sex = current.Sex,
            postalCode = current.PostalCode,
            address = current.Address,
            phone = current.Phone,
            hasSameKana,
            registeredAt = patient.RegisteredAt,
            registeredBy = staff(patient.RegisteredBy),
            identityLinks = active.OrderByDescending(l => l.CreatedAt).Select(LinkItem).ToList(),
            pendingCorrectionReview = versions.Any(v => v.ChangeKind == PatientChangeKind.IdentityCorrection && !acks.Any(a => a.Version == v.Version)),
            visitInfoAvailable = visit is not null,
            lastVisitDate = lastVisit is not null && lastVisit.TryGetValue(id, out var lv) && lv is { } lvd ? Iso(lvd) : null,
            versions = versionItems,
            identityLinkHistory = history,
        };
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(response);
    }

    // ---- 5.5 訂正 ----

    private static async Task<IResult> CorrectAsync(
        PatientId patientId, JsonElement body, PatientQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var patient = await queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var input = PatientBody.Read(body, "expectedVersionId", "name", "nameKana", "birthDate", "sex", "postalCode", "address", "phone", "reason");
        var expectedText = input.String("expectedVersionId", "版の指定が正しくありません");
        if (!Guid.TryParse(expectedText, out var expectedId) || expectedId == Guid.Empty)
        {
            return input.Errors.Count > 0 ? input.ErrorResult()! : Invalid("expectedVersionId", "版の指定が正しくありません");
        }

        // 期待の版は、行の ID で指し、その行がパスの患者のものでなければ、行がないときと同じ 404（NFR-027 の3）。
        var id = patient.Id;
        if (!await queries.Db.Versions.AnyAsync(v => v.Id == expectedId && v.PatientId == id, ct))
        {
            return NotFoundResults.NotFound();
        }

        var demographics = DemographicsInput.Validate(ReadDemographics(input), queries.Today, input.Errors);
        var reason = DemographicsInput.NormalizeReason(input.String("reason", "理由は文字で入れてください"), input.Errors, out _);
        if (input.ErrorResult() is { } invalid || demographics is null)
        {
            return input.ErrorResult()!;
        }

        var staff = CurrentStaff(user);
        var current = (await queries.CurrentOfAsync(id, ct))!;
        var currentDemographics = PatientQueries.ToDemographics(current);
        var sameIdentity = currentDemographics.SameIdentity(demographics);
        var unchanged = sameIdentity && currentDemographics.SameContact(demographics);
        if (unchanged)
        {
            // 何も変わらない、または済んだ訂正の送り直し：今の版を返し、版を足さない。
            return Results.Ok(await CorrectionResponseAsync(queries, current, null, ct));
        }

        if (current.Id != expectedId)
        {
            return await VersionConflictAsync(queries, current, ct);
        }

        var kind = sameIdentity ? PatientChangeKind.ContactUpdate : PatientChangeKind.IdentityCorrection;
        if (kind == PatientChangeKind.IdentityCorrection && reason is null)
        {
            return Invalid("reason", "氏名・カナ・生年月日・性別を直すときは理由を入れてください");
        }

        var added = NewVersion(id, current.Version + 1, kind, demographics, reason, staff);
        queries.Db.Versions.Add(added);
        try
        {
            await queries.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            await unitOfWork.BeginAsync(ct);
            return await VersionConflictAsync(queries, (await queries.CurrentOfAsync(id, ct))!, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.PatientDemographicsCorrected, AuditOutcome.Succeeded)
        {
            Patient = added.PatientId, Target = new AuditTarget(AuditTargetType.PatientDemographicsVersion, AuditTargetId.From(added.Id)),
        });
        int? sameCount = kind == PatientChangeKind.IdentityCorrection
            ? (await queries.CandidatesAsync(added.NameKanaKey, added.BirthDate, id, ct)).Count
            : null;
        var response = await CorrectionResponseAsync(queries, added, sameCount, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Json(response, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<object> CorrectionResponseAsync(PatientQueries queries, DemographicsVersionRow version, int? sameCount, CancellationToken ct)
    {
        var staff = await queries.StaffRefsAsync([version.RecordedBy], ct);
        return new { patientId = version.PatientId.Value, demographicsVersion = VersionMeta(version, staff), sameKanaAndBirthDatePatientCount = sameCount };
    }

    private static async Task<IResult> VersionConflictAsync(PatientQueries queries, DemographicsVersionRow current, CancellationToken ct)
    {
        var staff = await queries.StaffRefsAsync([current.RecordedBy], ct);
        return Problem(StatusCodes.Status409Conflict, "version-conflict", "ほかの変更が先に保存されています", new()
        {
            ["versionId"] = current.Id,
            ["version"] = current.Version,
            ["changeKind"] = current.ChangeKind,
            ["recordedAt"] = current.RecordedAt,
            ["recordedBy"] = staff(current.RecordedBy),
        });
    }

    // ---- 5.7 確かめ待ち ----

    private static IQueryable<DemographicsVersionRow> Pending(PatientsDbContext db) =>
        db.Versions.AsNoTracking().Where(v => v.ChangeKind == PatientChangeKind.IdentityCorrection
            && !db.ReviewAcknowledgements.Any(a => a.PatientId == v.PatientId && a.Version == v.Version));

    /// <summary>保険の確かめ待ち（直した・取り消した版のうち、確かめ終わりのないもの。insurance.md 4.4・5.7節）。</summary>
    private static IQueryable<Insurance.InsuranceVersionRow> PendingInsurance(PatientsDbContext db) =>
        db.InsuranceVersions.AsNoTracking().Where(v => (v.ChangeKind == Insurance.InsuranceCodes.Updated || v.ChangeKind == Insurance.InsuranceCodes.Retracted)
            && !db.InsuranceReviewAcknowledgements.Any(a => a.InsuranceVersionId == v.Id && a.PatientId == v.PatientId));

    private static async Task<IResult> ReviewCountAsync(PatientQueries queries, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var count = await Pending(queries.Db).CountAsync(ct) + await PendingInsurance(queries.Db).CountAsync(ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { count });
    }

    private static async Task<IResult> ReviewsAsync(PatientQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var pending = await Pending(queries.Db).OrderBy(v => v.RecordedAt).ThenBy(v => v.Version).Take(ReviewLimit + 1).ToListAsync(ct);
        var pendingInsurance = await PendingInsurance(queries.Db).OrderBy(v => v.RecordedAt).ThenBy(v => v.Version).Take(ReviewLimit + 1).ToListAsync(ct);

        // 基本情報の行と保険の行を合わせて古い順に並べ、合わせて最大200件（insurance.md 5.7節）。
        var merged = pending.Select(v => (v.RecordedAt, Demographics: (DemographicsVersionRow?)v, Insurance: (Insurance.InsuranceVersionRow?)null))
            .Concat(pendingInsurance.Select(v => (v.RecordedAt, Demographics: (DemographicsVersionRow?)null, Insurance: (Insurance.InsuranceVersionRow?)v)))
            .OrderBy(x => x.RecordedAt).ToList();
        var shownAll = merged.Take(ReviewLimit).ToList();
        var shown = shownAll.Where(x => x.Demographics is not null).Select(x => x.Demographics!).ToList();
        var shownInsurance = shownAll.Where(x => x.Insurance is not null).Select(x => x.Insurance!).ToList();
        var patientIds = shown.Select(v => v.PatientId).Concat(shownInsurance.Select(v => v.PatientId)).Distinct().ToList();
        var demographicsPatients = shown.Select(v => v.PatientId).Distinct().ToList();
        var previous = await queries.Db.Versions.AsNoTracking().Where(v => demographicsPatients.Contains(v.PatientId)).ToListAsync(ct);
        var insuranceIds = shownInsurance.Select(v => v.InsuranceId).Distinct().ToList();
        var previousInsurance = await queries.Db.InsuranceVersions.AsNoTracking().Where(v => insuranceIds.Contains(v.InsuranceId)).ToListAsync(ct);
        var rows = await queries.IdentityRowsAsync(patientIds, ct);
        var staff = await queries.StaffRefsAsync(shown.Select(v => v.RecordedBy).Concat(shownInsurance.Select(v => v.RecordedBy)), ct);
        var items = new List<object>();
        foreach (var entry in shownAll)
        {
            if (entry.Demographics is { } v && rows.TryGetValue(v.PatientId, out var row))
            {
                var before = previous.Single(p => p.PatientId == v.PatientId && p.Version == v.Version - 1);
                items.Add(new
                {
                    kind = "demographics",
                    patient = row,
                    versionId = v.Id,
                    version = v.Version,
                    changedFields = PatientQueries.ToDemographics(v).ChangedFrom(PatientQueries.ToDemographics(before)),
                    recordedAt = v.RecordedAt,
                    recordedBy = staff(v.RecordedBy),
                });
            }
            else if (entry.Insurance is { } iv && rows.TryGetValue(iv.PatientId, out var insuredRow))
            {
                // 保険の番号は返さない（見るときは保険の読みの口で開く。閲覧の記録が残る。5.7節）。
                var before = previousInsurance.Single(p => p.InsuranceId == iv.InsuranceId && p.Version == iv.Version - 1);
                items.Add(new
                {
                    kind = "insurance",
                    patient = insuredRow,
                    insuranceId = iv.InsuranceId,
                    versionId = iv.Id,
                    version = iv.Version,
                    changeKind = iv.ChangeKind,
                    changedFields = iv.ChangedFrom(before),
                    recordedAt = iv.RecordedAt,
                    recordedBy = staff(iv.RecordedBy),
                });
            }
        }

        recorder.Record(new AuditEvent(AuditAction.PatientSearched, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { items, truncated = merged.Count > ReviewLimit });
    }

    private static async Task<IResult> AcknowledgeAsync(
        PatientId patientId, Guid versionId, PatientQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var patient = await queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var id = patient.Id;
        var version = await queries.Db.Versions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId && v.PatientId == id, ct);
        if (version is null)
        {
            return NotFoundResults.NotFound();
        }

        if (version.ChangeKind != PatientChangeKind.IdentityCorrection)
        {
            return Problem(StatusCodes.Status409Conflict, "review-not-required", "この版は確かめの対象ではありません");
        }

        var existing = await AckOfAsync(queries, version, ct);
        if (existing is not null)
        {
            return Results.Ok(await AckResponseAsync(queries, version, existing, ct));
        }

        var ack = new ReviewAcknowledgementRow { Id = Guid.NewGuid(), PatientId = version.PatientId, Version = version.Version, AcknowledgedBy = CurrentStaff(user) };
        queries.Db.ReviewAcknowledgements.Add(ack);
        try
        {
            await queries.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            await unitOfWork.BeginAsync(ct);
            return Results.Ok(await AckResponseAsync(queries, version, (await AckOfAsync(queries, version, ct))!, ct));
        }

        recorder.Record(new AuditEvent(AuditAction.PatientCorrectionReviewAcknowledged, AuditOutcome.Succeeded)
        {
            Patient = version.PatientId, Target = new AuditTarget(AuditTargetType.PatientDemographicsVersion, AuditTargetId.From(version.Id)),
        });
        var saved = (await AckOfAsync(queries, version, ct))!;
        var response = await AckResponseAsync(queries, version, saved, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Json(response, statusCode: StatusCodes.Status201Created);
    }

    private static Task<ReviewAcknowledgementRow?> AckOfAsync(PatientQueries queries, DemographicsVersionRow version, CancellationToken ct) =>
        queries.Db.ReviewAcknowledgements.AsNoTracking().SingleOrDefaultAsync(a => a.PatientId == version.PatientId && a.Version == version.Version, ct);

    private static async Task<object> AckResponseAsync(PatientQueries queries, DemographicsVersionRow version, ReviewAcknowledgementRow ack, CancellationToken ct)
    {
        var staff = await queries.StaffRefsAsync([ack.AcknowledgedBy], ct);
        return new { versionId = version.Id, acknowledgedAt = ack.AcknowledgedAt, acknowledgedBy = staff(ack.AcknowledgedBy) };
    }

    // ---- 5.8 同一人物の疑いの印 ----

    private static async Task<IResult> LinkAsync(
        PatientId patientId, JsonElement body, PatientQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var patient = await queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var input = PatientBody.Read(body, "otherPatientId", "reason");
        var otherText = input.String("otherPatientId", "存在しません");
        var reason = DemographicsInput.NormalizeReason(input.String("reason", "理由を入れてください"), input.Errors, out var badReason);
        if (reason is null && !badReason)
        {
            input.Errors["reason"] = ["理由を入れてください"];
        }

        var id = patient.Id;
        var hasOther = PatientId.TryParse(otherText, out var other);
        if (!hasOther && !input.Errors.ContainsKey("otherPatientId"))
        {
            input.Errors["otherPatientId"] = ["存在しません"];
        }
        else if (hasOther && other == id)
        {
            input.Errors["otherPatientId"] = ["同じ患者には付けられません"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        if (await queries.FindPatientAsync(other, ct) is null)
        {
            return NotFoundResults.ReferenceNotFound("otherPatientId");
        }

        var (low, high) = PatientPair.Order(id, other);
        var latest = await LatestLinkAsync(queries, low, high, ct);
        if (latest is not null && !await queries.Db.IdentityLinkRemovals.AnyAsync(r => r.LinkId == latest.Id, ct))
        {
            return await AlreadyLinkedAsync(queries, latest, id, ct);
        }

        var link = new IdentityLinkRow
        {
            Id = Guid.NewGuid(), PatientLow = low, PatientHigh = high, Generation = (latest?.Generation ?? 0) + 1, Reason = reason!, CreatedBy = CurrentStaff(user),
        };
        queries.Db.IdentityLinks.Add(link);
        try
        {
            await queries.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            await unitOfWork.BeginAsync(ct);
            return await AlreadyLinkedAsync(queries, (await LatestLinkAsync(queries, low, high, ct))!, id, ct);
        }

        var target = new AuditTarget(AuditTargetType.IdentityLink, AuditTargetId.From(link.Id));
        recorder.Record(new AuditEvent(AuditAction.PatientIdentityLinkAdded, AuditOutcome.Succeeded) { Patient = link.PatientLow, Target = target });
        recorder.Record(new AuditEvent(AuditAction.PatientIdentityLinkAdded, AuditOutcome.Succeeded) { Patient = link.PatientHigh, Target = target });
        var saved = await queries.Db.IdentityLinks.AsNoTracking().SingleAsync(l => l.Id == link.Id, ct);
        var response = await LinkSummaryAsync(queries, saved, id, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Json(response, statusCode: StatusCodes.Status201Created);
    }

    private static Task<IdentityLinkRow?> LatestLinkAsync(PatientQueries queries, PatientId low, PatientId high, CancellationToken ct) =>
        queries.Db.IdentityLinks.AsNoTracking().Where(l => l.PatientLow == low && l.PatientHigh == high).OrderByDescending(l => l.Generation).FirstOrDefaultAsync(ct);

    private static async Task<IResult> AlreadyLinkedAsync(PatientQueries queries, IdentityLinkRow link, PatientId self, CancellationToken ct)
    {
        var summary = await LinkSummaryAsync(queries, link, self, ct);
        return Problem(StatusCodes.Status409Conflict, "already-linked", "既に同一人物の疑いの印が付いています", new() { ["link"] = summary });
    }

    private static async Task<object> LinkSummaryAsync(PatientQueries queries, IdentityLinkRow link, PatientId self, CancellationToken ct)
    {
        var staff = await queries.StaffRefsAsync([link.CreatedBy], ct);
        var other = link.PatientLow == self ? link.PatientHigh : link.PatientLow;
        return new { linkId = link.Id, patientId = self.Value, otherPatientId = other.Value, createdAt = link.CreatedAt, createdBy = staff(link.CreatedBy) };
    }

    private static async Task<IResult> UnlinkAsync(
        PatientId patientId, Guid linkId, JsonElement body, PatientQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var patient = await queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var id = patient.Id;
        var link = await queries.Db.IdentityLinks.AsNoTracking().SingleOrDefaultAsync(l => l.Id == linkId && (l.PatientLow == id || l.PatientHigh == id), ct);
        if (link is null)
        {
            return NotFoundResults.NotFound();
        }

        var input = PatientBody.Read(body, "reason");
        var reason = DemographicsInput.NormalizeReason(input.String("reason", "理由を入れてください"), input.Errors, out var badReason);
        if (reason is null && !badReason)
        {
            input.Errors["reason"] = ["理由を入れてください"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        if (await RemovalOfAsync(queries, link.Id, ct) is { } existing)
        {
            return await AlreadyRemovedAsync(queries, existing, ct);
        }

        var removal = new IdentityLinkRemovalRow
        {
            LinkId = link.Id, PatientLow = link.PatientLow, PatientHigh = link.PatientHigh, Reason = reason!, RemovedBy = CurrentStaff(user),
        };
        queries.Db.IdentityLinkRemovals.Add(removal);
        try
        {
            await queries.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            await unitOfWork.BeginAsync(ct);
            return await AlreadyRemovedAsync(queries, (await RemovalOfAsync(queries, link.Id, ct))!, ct);
        }

        var target = new AuditTarget(AuditTargetType.IdentityLink, AuditTargetId.From(link.Id));
        recorder.Record(new AuditEvent(AuditAction.PatientIdentityLinkRemoved, AuditOutcome.Succeeded) { Patient = removal.PatientLow, Target = target });
        recorder.Record(new AuditEvent(AuditAction.PatientIdentityLinkRemoved, AuditOutcome.Succeeded) { Patient = removal.PatientHigh, Target = target });
        var response = await RemovalSummaryAsync(queries, (await RemovalOfAsync(queries, link.Id, ct))!, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(response);
    }

    private static Task<IdentityLinkRemovalRow?> RemovalOfAsync(PatientQueries queries, Guid linkId, CancellationToken ct) =>
        queries.Db.IdentityLinkRemovals.AsNoTracking().SingleOrDefaultAsync(r => r.LinkId == linkId, ct);

    private static async Task<object> RemovalSummaryAsync(PatientQueries queries, IdentityLinkRemovalRow removal, CancellationToken ct)
    {
        var staff = await queries.StaffRefsAsync([removal.RemovedBy], ct);
        return new { linkId = removal.LinkId, removedAt = removal.RemovedAt, removedBy = staff(removal.RemovedBy) };
    }

    private static async Task<IResult> AlreadyRemovedAsync(PatientQueries queries, IdentityLinkRemovalRow removal, CancellationToken ct) =>
        Problem(StatusCodes.Status409Conflict, "already-removed", "この印は既に外されています", new() { ["removal"] = await RemovalSummaryAsync(queries, removal, ct) });

    private static async Task<IResult> ActiveLinksAsync(int? offset, int? limit, PatientQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        var skip = offset ?? 0;
        var take = limit ?? 100;
        if (skip < 0)
        {
            return Invalid("offset", "0 以上で指定してください");
        }

        if (take is < 1 or > 500)
        {
            return Invalid("limit", "1〜500 で指定してください");
        }

        await unitOfWork.BeginAsync(ct);
        var active = queries.ActiveLinks;
        var total = await active.CountAsync(ct);
        var page = await active.OrderByDescending(l => l.CreatedAt).ThenBy(l => l.Id).Skip(skip).Take(take).ToListAsync(ct);
        var rows = await queries.IdentityRowsAsync(page.SelectMany(l => new[] { l.PatientLow, l.PatientHigh }).ToList(), ct);
        var staff = await queries.StaffRefsAsync(page.Select(l => l.CreatedBy), ct);
        var items = page.Select(l => new
        {
            linkId = l.Id,
            createdAt = l.CreatedAt,
            createdBy = staff(l.CreatedBy),
            patients = new[] { l.PatientLow, l.PatientHigh }.Where(rows.ContainsKey).Select(p => rows[p]).ToList(),
        }).ToList();
        recorder.Record(new AuditEvent(AuditAction.PatientSearched, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { items, total, offset = skip, limit = take });
    }
}
