using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// O欄への引用の API（#535、docs/specs/record-quotations.md 6・7節、ADR-0052）。候補の読みと、下書きの保存・確定の中の引用の確かめ。
/// 出所を照らす患者は、いつも記録の行の患者（要求の患者は、開いている患者と記録の患者が同じかを照らすためだけに使う）。
/// 失敗の応答・ログ・監査に、値・項目の名前・送られた出所の ID・出所の患者を入れない（8節）。
/// </summary>
internal static partial class RecordsEndpoints
{
    private const int QuotationCandidatesDefaultLimit = 200;
    private const int QuotationCandidatesMaxLimit = 500;

    private static void MapQuotations(IEndpointRouteBuilder api) =>
        api.MapGet("/records/{recordId}/quotation-candidates", QuotationCandidatesAsync).RequireOperation(Operation.PhysicianRecordWrite);

    // ---- 共通 ----

    /// <summary>引用の取り違えの未遂・権限のない種類の引用（8節の record.quotation_denied）。要求のトランザクションは取り消す。</summary>
    private static Task<IResult> DenyQuotationAsync(IAuditRecorder recorder, ClinicalRecordRow record, IResult result) =>
        DenyAsync(recorder, AuditAction.RecordQuotationDenied, record, result);

    private static IResult QuotationNotOfPatient(IEnumerable<int> positions) =>
        Problem(StatusCodes.Status409Conflict, "quotation-source-not-of-patient", "この記録の患者の値でない引用が含まれているため、保存・確定しませんでした", new()
        {
            ["positions"] = positions.ToList(),
        });

    /// <summary>
    /// 検査結果の側を読めず、引用が今の値かを確かめられない。何も書かない（今の値と言えない引用を足さない・確定しない）。
    /// 4欄だけの保存（quotations を送らない保存）はできる（6.6）。
    /// </summary>
    private static IResult QuotationSourceUnreadable() =>
        Problem(StatusCodes.Status503ServiceUnavailable, "quotation-source-unreadable", "検査結果を読めないため、引用が今の値かを確かめられませんでした。しばらくしてからやり直してください");

    /// <summary>本文の quotations（出所の一覧。値は受けない）。項目がなければ null（引用を変えない）。形の誤りは <paramref name="input"/> の誤りに足す。</summary>
    private static List<QuotationSource>? ReadQuotations(RequestBody input)
    {
        if (input.Element("quotations") is not { } element)
        {
            return null;
        }

        const string Message = "引用の指定が正しくありません";
        if (element.ValueKind != JsonValueKind.Array)
        {
            input.Errors["quotations"] = [Message];
            return null;
        }

        var result = new List<QuotationSource>();
        foreach (var item in element.EnumerateArray())
        {
            var fields = RequestBody.Read(item, "sourceKind", "sourceId");
            var kind = fields.String("sourceKind", Message);
            var id = fields.String("sourceId", Message);
            if (fields.Errors.Count > 0 || !QuotationCodes.IsKind(kind) || !Guid.TryParse(id, out var source) || source == Guid.Empty)
            {
                input.Errors["quotations"] = [Message];
                return null;
            }

            result.Add(new QuotationSource(kind!, source));
        }

        return result;
    }

    /// <summary>一覧の形の決まり（6.2 の1）：100件まで、同じ出所は1回。</summary>
    private static IResult? CheckQuotationList(List<QuotationSource> wanted)
    {
        if (wanted.Count > QuotationCodes.MaxQuotations)
        {
            return QuotationTooMany();
        }

        return wanted.Distinct().Count() != wanted.Count
            ? Problem(StatusCodes.Status400BadRequest, "quotation-duplicated", "同じ値が2回引用されています")
            : null;
    }

    private static IResult QuotationTooMany() =>
        Problem(StatusCodes.Status400BadRequest, "quotation-too-many", $"1つの下書きに引用できるのは、外したものを含めて{QuotationCodes.MaxQuotations}件までです");

    /// <summary>
    /// 下書きへの引用の出し入れの確かめ（6.2 の2〜5）。拒むときは、要求のトランザクションを取り消した後の応答を返す（呼ぶ側はそのまま返す。何も書かない）。
    /// 確かめの順は、種類の権限 → 記録の患者の値か → 今の値か → 読めたか → 上限。
    /// </summary>
    private static async Task<(IResult? Refusal, QuotationChange? Change)> CheckQuotationsAsync(
        ClinicalRecordRow record, RecordDraftRow draft, List<QuotationSource> wanted, QuotationStore quotations, StaffId staff, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, CancellationToken ct)
    {
        var change = await quotations.CompareAsync(record, draft, wanted, ct);
        foreach (var kind in change.Added.Select(a => a.Source.Kind).Distinct())
        {
            if (!await quotations.CanReadKindAsync(kind, staff, ct))
            {
                return (await DenyQuotationAsync(recorder, record, Problem(StatusCodes.Status403Forbidden, "forbidden", "この種類の値を引用する権限がありません")), null);
            }
        }

        var foreign = change.InState(QuotationCodes.NotOfPatient).Select(a => a.Position).ToList();
        if (foreign.Count > 0)
        {
            return (await DenyQuotationAsync(recorder, record, QuotationNotOfPatient(foreign)), null);
        }

        var stale = change.InState(QuotationCodes.Superseded, QuotationCodes.Withdrawn).ToList();
        IResult? refusal = null;
        if (stale.Count > 0)
        {
            refusal = Problem(StatusCodes.Status409Conflict, "quotation-source-not-current", "引用しようとした値は、訂正または取消されています", new()
            {
                ["items"] = stale.Select(a => new { position = a.Position, state = a.State.State }).ToList(),
            });
        }
        else if (change.InState(QuotationCodes.Unknown).Any())
        {
            refusal = QuotationSourceUnreadable();
        }
        else if (change.LastPosition + change.Added.Count > QuotationCodes.MaxQuotations)
        {
            refusal = QuotationTooMany(); // 位置の番号は詰めない（外した引用の行が残る。5.1）
        }

        if (refusal is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return (refusal, null);
        }

        return (null, change);
    }

    /// <summary>
    /// 確定の前の照らし直し（6.3 の1〜3）。下書きの外していない引用が、すべて今も記録の患者の今の値であることを確かめる。拒むときは、要求のトランザクションを
    /// 取り消した後の応答を返す。
    /// </summary>
    private static async Task<IResult?> RecheckQuotationsAsync(
        ClinicalRecordRow record, IReadOnlyList<RecordDraftQuotationRow> live, QuotationStore quotations, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        if (live.Count == 0)
        {
            return null;
        }

        var states = await quotations.GetStatesAsync(record.PatientId, live.Select(q => q.Source).ToList(), ct);
        var foreign = live.Where(q => states[q.Source].State == QuotationCodes.NotOfPatient).Select(q => (int)q.Position).ToList();
        if (foreign.Count > 0)
        {
            return await DenyQuotationAsync(recorder, record, QuotationNotOfPatient(foreign));
        }

        var changed = live.Where(q => states[q.Source].State is QuotationCodes.Superseded or QuotationCodes.Withdrawn).ToList();
        if (changed.Count > 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "quotation-source-changed", "引用した値が、引用した後に訂正または取消されているため、確定できません", new()
            {
                ["items"] = changed.Select(q => new { quotationId = q.Id.Value, state = states[q.Source].State, currentSourceId = states[q.Source].CurrentSourceId }).ToList(),
            });
        }

        if (live.Any(q => states[q.Source].State != QuotationCodes.Current))
        {
            await unitOfWork.RollbackAsync(ct);
            return QuotationSourceUnreadable();
        }

        return null;
    }

    // ---- 引用の候補（7.1） ----

    private static async Task<IResult> QuotationCandidatesAsync(
        RecordId recordId, string? patientId, string? encounterId, string? from, string? before, string? limit, string? accessReason, RecordStore store,
        QuotationStore quotations, IEncounterDirectory encounters, IStaffDirectory staffDirectory, IPatientAccessAudit access, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var record = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        if (record is null || !RecordApi.Physician.Owns(record))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var errors = new Dictionary<string, string[]>();
        if (!PatientId.TryParse(patientId, out var patient))
        {
            errors["patientId"] = ["患者の指定が正しくありません"];
        }

        if (!EncounterId.TryParse(encounterId, out var encounter))
        {
            errors["encounterId"] = ["受付の指定が正しくありません"];
        }

        var fromDate = ReadQueryDate(from, "from", errors);
        var beforeDate = ReadQueryDate(before, "before", errors);
        var max = QuotationCandidatesDefaultLimit;
        if (limit is not null && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out max) || max is < 1 or > QuotationCandidatesMaxLimit))
        {
            errors["limit"] = [$"件数は1〜{QuotationCandidatesMaxLimit}で指定してください"];
        }

        if (errors.Count > 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(errors);
        }

        // 開いている患者・受付と記録の患者・受付が違う（取り違えの未遂。6.0）。閲覧でも拒否の記録を残し、値を返さない。
        if (record.PatientId != patient || record.EncounterId != encounter)
        {
            return await DenyQuotationAsync(recorder, record, ContextMismatch());
        }

        var summary = await encounters.GetAsync(encounter, ct) ?? throw new InvalidOperationException("記録の受付が見えません。");
        var hasVisitToday = summary.ServiceDate == RecordStore.ServiceDateOf(now) && summary.Status != EncounterStatus.Cancelled;
        switch (await access.OpenAsync(record.PatientId, hasVisitToday, accessReason, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
        }

        // この記録の書きかけの下書きに、もう引用している出所（二重に押させない）。
        var draft = await store.LiveDrafts.Where(d => d.RecordId == record.Id).OrderByDescending(d => d.VersionNumber).ThenByDescending(d => d.AttemptNumber)
            .FirstOrDefaultAsync(ct);
        var quoted = draft is null ? [] : (await quotations.LiveOfDraftAsync(draft, ct)).Select(q => q.Source).ToHashSet();

        // 種類の読みの操作がなければ null（空と分ける。拒否の記録は残さない。7.1）。
        var staff = store.CurrentStaff;
        List<object>? measurements = null;
        var measurementsTruncated = false;
        if (await quotations.CanReadKindAsync(QuotationCodes.PreinterviewMeasurement, staff, ct))
        {
            var (items, truncated) = await quotations.ListMeasurementsAsync(record.PatientId, fromDate, beforeDate, max, ct);
            var names = await StaffRefsAsync(staffDirectory, items.Select(m => m.RecordedBy), ct);
            measurements = [.. items.Select(m => (object)new
            {
                sourceKind = QuotationCodes.PreinterviewMeasurement,
                sourceId = m.MeasurementId,
                preinterviewId = m.PreinterviewId.Value,
                versionId = m.VersionId.Value,
                versionNumber = m.VersionNumber,
                encounterId = m.EncounterId.Value,
                sameEncounter = m.EncounterId == encounter,
                standardKind = m.StandardKind,
                itemName = m.ItemName,
                value = m.Value,
                unit = MeasurementCodes.Code(m.Unit),
                measuredAt = m.MeasuredAt,
                recordedBy = names(m.RecordedBy),
                quoted = quoted.Contains(new QuotationSource(QuotationCodes.PreinterviewMeasurement, m.MeasurementId)),
            })];
            measurementsTruncated = truncated;
        }

        List<object>? labs = null;
        var labTruncated = false;
        if (await quotations.CanReadKindAsync(QuotationCodes.LabResult, staff, ct))
        {
            if (await quotations.ListLabValuesAsync(record.PatientId, fromDate, beforeDate, max, ct) is not { } page)
            {
                // 読めなかったものを空の配列にしない（「ない」と読ませない）。
                await unitOfWork.RollbackAsync(ct);
                return QuotationSourceUnreadable();
            }

            labs = [.. page.Values.Select(v => (object)new
            {
                sourceKind = QuotationCodes.LabResult,
                sourceId = v.ResultId.Value,
                reportId = v.ReportId.Value,
                linkNo = v.LinkNo,
                versionNumber = v.VersionNumber,
                itemCode = v.ItemCode,
                itemName = v.ItemName,
                valueText = v.ValueText,
                unit = v.Unit,
                collectedOn = v.CollectedOn,
                reportedOn = v.ReportedOn,
                sourceName = v.SourceName,
                labFlag = v.LabFlag.Length == 0 ? null : v.LabFlag,
                referenceComparison = v.ReferenceComparison,
                correctionState = v.CorrectionState,
                blockedCorrection = v.BlockedCorrection,
                reviewState = v.ReviewState,
                quoted = quoted.Contains(new QuotationSource(QuotationCodes.LabResult, v.ResultId.Value)),
            })];
            labTruncated = page.Truncated;
        }

        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            patientId = record.PatientId.Value,
            preinterviewMeasurements = measurements,
            labValues = labs,
            preinterviewTruncated = measurementsTruncated,
            labTruncated,
        });
    }

    private static DateOnly? ReadQueryDate(string? text, string name, Dictionary<string, string[]> errors)
    {
        if (text is null)
        {
            return null;
        }

        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        errors[name] = ["期間の日付が正しくありません"];
        return null;
    }
}
