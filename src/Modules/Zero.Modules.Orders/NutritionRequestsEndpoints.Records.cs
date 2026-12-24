using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 栄養指導の依頼と、結び付いた栄養指導の記録（#538、docs/specs/nutrition-records.md 6.5・6.8・7.5・7.6、ADR-0053）。記録は記録のモジュールの公開の読み
/// （<see cref="INutritionRecordFacts"/>）だけで知る（記録の表を直に読まない）。記録の中身（4欄）は返さない。
/// </summary>
internal static partial class NutritionRequestsEndpoints
{
    /// <summary>結び付けられる依頼の上限（7.6）。</summary>
    private const int LinkableLimit = 50;

    /// <summary>記録を書ける受付（linkable の encounters）と、知らせる取消した依頼（otherRequests.cancelledCount）をさかのぼる日数（7.6）。2つで同じ1つの定数にする。</summary>
    private const int LinkableDays = 14;

    private static void MapRecordLinks(IEndpointRouteBuilder api)
    {
        api.MapGet("/patients/{patientId}/nutrition-requests/linkable", LinkableAsync).RequireOperation(Operation.NutritionRecordWrite);
        api.MapPost("/nutrition-requests/{nutritionRequestId}/cancellation-acknowledgements", AcknowledgeCancellationAsync)
            .RequireOperation(Operation.NutritionRecordWrite);
    }

    // ---- 記録の要約 ----

    /// <summary>依頼ごとの記録の要約を1回で読む（依頼ごとに往復しない。6.8）。記録のない依頼は None。</summary>
    private static async Task<IReadOnlyDictionary<Guid, NutritionRequestRecordSummary>> RecordSummariesAsync(
        INutritionRecordFacts facts, IEnumerable<Guid> requests, NutritionSummaryViewer viewer, CancellationToken ct)
    {
        var refs = requests.Distinct().Select(NutritionRequestRef.From).ToList();
        var found = await facts.GetByRequestsAsync(refs, viewer, ct);
        return refs.ToDictionary(r => r.Value, r => found.TryGetValue(r, out var summary) ? summary : NutritionRequestRecordSummary.None);
    }

    private static IEnumerable<Guid> RecordAuthors(IEnumerable<NutritionRequestRecordSummary> summaries) =>
        summaries.SelectMany(s => s.Finalized.Select(f => f.Author.Value).Concat(s.LiveRecords.Select(l => l.Author.Value))
            .Concat(s.Voided.Select(v => v.Author.Value)).Concat(s.OtherDraftAuthors.Select(a => a.Value)));

    /// <summary>医師の依頼の一覧（7.5）の読む職員：既読の状態も自分の下書きも、今の職員のもの。</summary>
    private static NutritionSummaryViewer OwnRecordsViewer(StaffId staff) => new() { ReadStatesOf = staff, DraftsOf = staff };

    /// <summary>依頼を開く・結び付けられる依頼（7.6）の読む職員：自分の下書きだけを分け、既読の状態は返さない（readStateForViewer は null）。</summary>
    private static NutritionSummaryViewer OwnDraftsViewer(StaffId staff) => new() { DraftsOf = staff };

    /// <summary>自分の下書きの受付の診療日（records.myDrafts の serviceDate。7.7）。</summary>
    private static async Task<IReadOnlyDictionary<EncounterId, DateOnly>> DraftServiceDatesAsync(
        IEncounterDirectory encounters, IEnumerable<NutritionRequestRecordSummary> summaries, CancellationToken ct)
    {
        var dates = new Dictionary<EncounterId, DateOnly>();
        foreach (var id in summaries.SelectMany(s => s.MyDrafts).Select(d => d.EncounterId).Distinct())
        {
            dates[id] = (await encounters.GetAsync(id, ct) ?? throw new InvalidOperationException("栄養指導の記録の下書きの受付が見えません。")).ServiceDate;
        }

        return dates;
    }

    /// <summary>
    /// 医師の依頼の一覧・依頼を開く・結び付けられる依頼の行の records（7.5・7.7 の形）。取消した記録（voided）は医師の一覧だけに返す（7.6 は返さない）。
    /// 4欄・取消の理由・取消した人と、同僚の下書きの記録 ID・受付・時刻は、どの行にも入れない。
    /// </summary>
    private static object RecordsJson(
        NutritionRequestRecordSummary summary, IReadOnlyDictionary<EncounterId, DateOnly> draftDates, Func<Guid, object> names, bool withVoided)
    {
        var finalized = summary.Finalized.Select(f => new
        {
            recordId = f.RecordId.Value,
            versionNumber = f.VersionNumber,
            author = names(f.Author.Value),
            finalizedAt = f.FinalizedAt,
            clinicalAt = f.ClinicalAt,
            readStateForViewer = f.ReadStateForViewer is { } state ? NutritionRecordReadStateCodes.Of(state) : null,
        }).ToList();
        var myDrafts = summary.MyDrafts.Select(d => new
        {
            recordId = d.RecordId.Value,
            encounterId = d.EncounterId.Value,
            serviceDate = Iso(draftDates[d.EncounterId]),
            versionNumber = d.VersionNumber,
        }).ToList();
        var otherDraftAuthors = summary.OtherDraftAuthors.Select(a => names(a.Value)).ToList();
        if (!withVoided)
        {
            return new { openDraftCount = summary.OpenDraftCount, finalized, myDrafts, otherDraftAuthors };
        }

        var voided = summary.Voided.Select(v => new
        {
            recordId = v.RecordId.Value,
            versionNumber = v.VersionNumber,
            author = names(v.Author.Value),
            voidedAt = v.VoidedAt,
            readStateForViewer = v.ReadStateForViewer is { } state ? NutritionRecordReadStateCodes.Of(state) : null,
        }).ToList();
        return new { openDraftCount = summary.OpenDraftCount, finalized, voided, myDrafts, otherDraftAuthors };
    }

    /// <summary>管理栄養士の一覧の行の record（6.8）：生きている確定した記録があれば finalized、下書きだけなら drafting、なければ none。</summary>
    private static object WorklistRecordJson(NutritionRequestRecordSummary summary) => new
    {
        state = summary.HasLiveFinalizedRecord ? "finalized" : summary.HasLiveRecord ? "drafting" : "none",
        finalizedCount = summary.Finalized.Count,
        lastFinalizedAt = summary.Finalized.Count == 0 ? (DateTimeOffset?)null : summary.Finalized.Max(f => f.FinalizedAt),
    };

    private static object? CancellationAckJson(NutritionCancellationAckRow? ack, Func<Guid, object> names) =>
        ack is null ? null : new { ackedBy = names(ack.AckedBy), ackedAt = ack.AckedAt };

    /// <summary>依頼の取消を止める 409（6.5）。本文は生きている記録の件数と、記録ごとの書き手・状態だけ（中身を返さない）。止めないなら null。</summary>
    private static async Task<IResult?> HasRecordsConflictAsync(
        NutritionRequestRow request, INutritionRecordFacts facts, IStaffDirectory staffDirectory, CancellationToken ct)
    {
        var summary = (await RecordSummariesAsync(facts, [request.Id], NutritionSummaryViewer.None, ct))[request.Id];
        if (!summary.HasLiveRecord)
        {
            return null;
        }

        var names = await StaffRefsAsync(staffDirectory, summary.LiveRecords.Select(l => l.Author.Value), ct);
        return Conflict("nutrition-request-has-records", "この依頼には栄養指導の記録があるため、取り消せません。管理栄養士が記録を破棄・取消してから取り消してください",
            new()
            {
                ["recordCount"] = summary.LiveRecords.Count,
                ["records"] = summary.LiveRecords.Select(l => new { author = names(l.Author.Value), state = l.State }).ToList(),
            });
    }

    // ---- 結び付けられる依頼（7.6） ----

    private static async Task<IResult> LinkableAsync(
        string patientId, string? accessReason, NutritionRequestStore store, IPatientDirectory patients, IPatientVisitInfo visits, IEncounterDirectory encounters,
        IStaffDirectory staffDirectory, IPatientAccessAudit access, INutritionRecordFacts recordFacts, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        if (!PatientId.TryParse(patientId, out var patient) || !await patients.ExistsAsync(patient, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 依頼の中身を返すので、読む前に閲覧の記録を積む（依頼メモ 6.8 の6 と同じ。今日の受付がなく理由が要る設定なら 403）。
        var hasVisitToday = await visits.HasVisitTodayAsync(patient, ct);
        if (await OpenPatientAsync(patient, hasVisitToday, accessReason, null, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        // 患者の条件は SQL に入れる（ほかの患者の依頼を読まない。HZ-010）。
        var versions = await store.LinkableVersionsAsync(patient.Value, LinkableLimit, ct);
        var ids = versions.Select(v => v.NutritionRequestId).ToList();
        var requests = (await store.RequestsAsync(ids, ct)).ToDictionary(r => r.Id);
        var acceptances = (await store.AcceptancesAsync(ids, ct)).ToDictionary(a => a.NutritionRequestId);
        var recordSummaries = await RecordSummariesAsync(recordFacts, ids, OwnDraftsViewer(store.CurrentStaff), ct);
        var draftDates = await DraftServiceDatesAsync(encounters, recordSummaries.Values, ct);
        var serviceDates = new Dictionary<Guid, DateOnly?>();
        foreach (var request in requests.Values)
        {
            if (request.PatientId != patient.Value)
            {
                throw new InvalidOperationException("結び付けられる依頼に、別の患者の依頼が混ざりました（起きないはずの読み）。");
            }

            serviceDates[request.Id] = (await encounters.GetAsync(EncounterId.From(request.EncounterId), ct))?.ServiceDate;
        }

        // 画面が、書く受付を選ばせ、結び付けられない依頼を知らせ、自分の書きかけを先に出すための項目（7.6、#1126 の A2・A3・A8）。
        // どの照会も患者の条件を SQL に入れ、返った行の患者も照らす（同じ読みの別の患者の受付・書きかけを混ぜない。HZ-010）。
        var now = await store.NowAsync(ct);
        var today = TokyoDate(now);
        var since = today.AddDays(-LinkableDays);
        var recent = await encounters.ListOfPatientAsync(patient, since, today, ct);
        var (notAcceptedCount, cancelledCount) = await store.OtherRequestCountsAsync(patient.Value, since, ct);
        var openDrafts = await recordFacts.ListOpenDraftsOfPatientAsync(patient, store.CurrentStaff, ct);
        var draftEncounters = new Dictionary<EncounterId, EncounterSummary>();
        foreach (var id in openDrafts.Select(d => d.EncounterId).Distinct())
        {
            draftEncounters[id] = await encounters.GetAsync(id, ct) ?? throw new InvalidOperationException("栄養指導の記録の下書きの受付が見えません。");
        }

        if (recent.Concat(draftEncounters.Values).Any(e => e.PatientId != patient) || openDrafts.Any(d => d.PatientId != patient))
        {
            throw new InvalidOperationException("受付か書きかけに、別の患者のものが混ざりました（起きないはずの読み）。");
        }

        var draftRequestDates = (await store.LatestVersionsAsync(openDrafts.Where(d => d.Request is not null).Select(d => d.Request!.Value.Value).ToList(), ct))
            .ToDictionary(v => v.NutritionRequestId, v => v.FinalizedAt);

        var names = await StaffRefsAsync(staffDirectory, versions.Select(v => v.Author).Concat(acceptances.Values.Select(a => a.AcceptedBy))
            .Concat(RecordAuthors(recordSummaries.Values)).Concat(recent.Concat(draftEncounters.Values).Select(e => e.AttendingPhysician.Value))
            .Concat(openDrafts.Where(d => d.RequestedBy is not null).Select(d => d.RequestedBy!.Value.Value)), ct);
        object EncounterJson(EncounterSummary e) => NutritionEncounterView.Of(e, names(e.AttendingPhysician.Value));
        var items = versions.Select(v => new
        {
            nutritionRequestId = v.NutritionRequestId,
            versionId = v.Id,
            requestedBy = names(v.Author),
            finalizedAt = v.FinalizedAt,
            serviceDate = serviceDates.GetValueOrDefault(v.NutritionRequestId) is { } d ? Iso(d) : null,
            purpose = v.Text.Purpose,
            requestedGuidance = v.Text.RequestedGuidance,
            cautions = v.Text.Cautions,
            acceptance = AcceptanceJson(acceptances.GetValueOrDefault(v.NutritionRequestId), names),
            records = RecordsJson(recordSummaries[v.NutritionRequestId], draftDates, names, withVoided: false),
        }).ToList();
        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            patientId = patient.Value,
            serverNow = now,
            encounters = recent.Select(EncounterJson).ToList(),
            otherRequests = new { notAcceptedCount, cancelledCount },
            myOpenDrafts = openDrafts.Select(d => new
            {
                recordId = d.RecordId.Value,
                encounter = EncounterJson(draftEncounters[d.EncounterId]),
                versionNumber = d.VersionNumber,
                draftStartedAt = d.DraftStartedAt,
                lastDraftedAt = d.LastDraftedAt,
                nutritionRequest = d.Request is { } request && d.RequestedBy is { } by
                    ? new
                    {
                        nutritionRequestId = request.Value,
                        requestedBy = names(by.Value),
                        finalizedAt = draftRequestDates.TryGetValue(request.Value, out var at) ? at : (DateTimeOffset?)null,
                    }
                    : null,
            }).ToList(),
            items,
        });
    }

    // ---- 取消の確かめ（6.8） ----

    private static Task<IResult> AcknowledgeCancellationAsync(
        NutritionRequestId nutritionRequestId, JsonElement body, NutritionRequestStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, IStaffDirectory staffDirectory, CancellationToken ct) =>
        AcknowledgeCancellationCoreAsync(nutritionRequestId, body, store, unitOfWork, recorder, denials, staffDirectory, retried: false, ct);

    private static async Task<IResult> AcknowledgeCancellationCoreAsync(
        NutritionRequestId nutritionRequestId, JsonElement body, NutritionRequestStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, IStaffDirectory staffDirectory, bool retried, CancellationToken ct)
    {
        // 1. 依頼を読む（見えなければ 404）。本文の患者と照らす（受付をまたぐ一覧から開くので受付は求めない）。
        //    ロックは取らない（取消・受け付けの行は追記だけで戻らないので、確かめた後に条件が崩れない。6.8）。
        var request = await store.RequestAsync(nutritionRequestId.Value, ct);
        if (request is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patient = ReadPatientId(input);
        if (input.ErrorResult() is { } invalid || patient is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (request.PatientId != patient.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.NutritionRequestCancellationAcknowledged,
                PatientId.From(request.PatientId), RequestTarget(request.Id));
        }

        // 2. 冪等キー：同じ職員・同じ requestId の行の依頼・患者が同じなら同じ結果、違えば 409（前の確かめの依頼・患者を返さない）。
        var staff = store.CurrentStaff;
        if (await store.CancellationAckByRequestAsync(staff.Value, requestId, ct) is { } previous)
        {
            var same = previous.NutritionRequestId == request.Id && previous.PatientId == request.PatientId;
            var previousJson = same ? await AckedJsonAsync(previous, staffDirectory, ct) : null;
            await unitOfWork.RollbackAsync(ct);
            return previousJson is null ? RequestIdReused() : Results.Ok(previousJson);
        }

        // 3. 受け付けてから取消した依頼だけ（DB の外部キーも両方を求める）。
        if (await store.CancellationAsync(request.Id, ct) is null || await store.AcceptanceAsync(request.Id, ct) is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("nutrition-request-not-cancelled-after-acceptance", "受け付けた後に取り消された依頼ではありません");
        }

        // 4. 既に確かめてあれば前の結果（確かめは依頼ごとに1つ。どの管理栄養士が確かめても一覧から外れる。5.5）。
        if (await store.CancellationAckAsync(request.Id, ct) is { } acked)
        {
            var ackedJson = await AckedJsonAsync(acked, staffDirectory, ct);
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(ackedJson);
        }

        try
        {
            await store.InsertCancellationAckAsync(request, requestId, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 同時に確かめた。戻して1からやり直す（2か4で前の結果になる）。
            await unitOfWork.RollbackAsync(ct);
            return await AcknowledgeCancellationCoreAsync(nutritionRequestId, body, store, unitOfWork, recorder, denials, staffDirectory, retried: true, ct);
        }

        var saved = await store.CancellationAckAsync(request.Id, ct) ?? throw new InvalidOperationException("取消の確かめの行が見えません。");
        var savedJson = await AckedJsonAsync(saved, staffDirectory, ct);
        recorder.Record(new AuditEvent(AuditAction.NutritionRequestCancellationAcknowledged, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(request.PatientId),
            Target = RequestTarget(request.Id),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(savedJson);
    }

    /// <summary>取消の確かめの 200 の本文（7.6節）。別の職員が先に確かめていても 200 なので、確かめた人を行の値で返す（画面が今の職員だと決めつけない。HZ-516）。</summary>
    private static async Task<object> AckedJsonAsync(NutritionCancellationAckRow ack, IStaffDirectory staffDirectory, CancellationToken ct)
    {
        var names = await StaffRefsAsync(staffDirectory, [ack.AckedBy], ct);
        return new { nutritionRequestId = ack.NutritionRequestId, ackedBy = names(ack.AckedBy), ackedAt = ack.AckedAt };
    }
}
