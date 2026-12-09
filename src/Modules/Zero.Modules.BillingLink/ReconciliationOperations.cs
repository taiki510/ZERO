using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 台帳とレセコンの照合（docs/specs/billing-link-m3.md 13節、#432、REQ-504、ADR-0035・ADR-0006。危険事象 HZ-107・HZ-123・HZ-111）。
/// 照合は読むだけで、台帳・試行・結果・結び付けにも、相手の送信・取消にも書かない（見つけた食い違いをどうするかは職員が決める）。
/// 相手の呼び出し（受付の一覧・中途データの照会）はトランザクションの外で行う（ADR-0023 決定6）。読めなければ「照合できなかった」を残し、一致を作らない。
/// 判定の順は、認証 → 操作の権限（403。口の登録で確かめる）→ 対象（404）→ 入力（400）。相手の患者の識別情報・受付の識別子はログに出さない。
/// </summary>
internal sealed class ReconciliationOperations(
    ReconciliationStore store, SubmissionLedger ledger, EncounterLedgerReader snapshots, AdapterInvoker invoker, BillingLinkSettingStore settings,
    IEncounterDirectory encounters, IUnitOfWork unitOfWork, IAuditRecorder recorder, BillingActorContext actors, ITenantContext tenant)
{
    /// <summary>受け付ける最も古い日（打ち間違いの日付で相手に問い合わせない。13.5）。</summary>
    private static readonly DateOnly Earliest = new(2000, 1, 1);

    /// <summary>実行した主体（職員の要求では職員、定時の実行では scheduled。billing-automation.md 10.2）。</summary>
    private BillingActor Actor => actors.Current;

    // ---- 照合の実行（13.5） ----

    public async Task<IResult> RunAsync(JsonElement body, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "serviceDate");
        var text = input.String("serviceDate", "日付を YYYY-MM-DD の形で指定してください");
        if (input.ErrorResult() is { } invalid)
        {
            return await RollbackAsync(invalid, ct);
        }

        if (text is null || !DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return await RollbackAsync(Invalid("日付を YYYY-MM-DD の形で指定してください"), ct);
        }

        var today = await ledger.TodayAsync(ct);
        if (day < Earliest || day > today.AddDays(1))
        {
            return await RollbackAsync(Invalid("照合できる日付の範囲の外です（2000-01-01 から明日まで）"), ct);
        }

        await unitOfWork.RollbackAsync(ct);
        return await RunCoreAsync(day, ct);
    }

    /// <summary>
    /// 照合の手順の中心（13.6。読むだけで、台帳にも相手にも書かない）。職員の要求と照合の定時実行（billing-automation.md 10節）が共有する。
    /// 主体は <see cref="BillingActorContext"/> から取る。
    /// </summary>
    internal async Task<IResult> RunCoreAsync(DateOnly day, CancellationToken ct)
    {
        var owner = await settings.ReadOwnerAsync(ct);
        await unitOfWork.RollbackAsync(ct);

        // 1. レセコンの受付の一覧（トランザクションの外）。読めなければ「照合できなかった」。
        var outcome = await invoker.ListAsync(new ReceiptVisitListQuery(tenant.Required, day));
        if (outcome is not ReceiptVisitListOutcome.Listed listed)
        {
            var cause = outcome is ReceiptVisitListOutcome.Unknown unknown ? BillingStatusRules.CauseCode(unknown.Cause) : BillingStatusRules.CauseCode(UnknownCause.MalformedResponse);
            return await SaveCouldNotReconcileAsync(day, owner, cause, ct);
        }

        // 2. ZERO の側（台帳・結び付け・受付の状態）を、一覧の後に読む（一覧の前に受理した送信は、両方に出る）。
        var rows = await store.ReadLedgerAsync(day, ct);
        var ids = rows.Select(r => r.Encounter).ToList();
        var snaps = await snapshots.ReadAsync(ids, ct);
        // 受付の取消は、状態が Cancelled と読めたときだけ（読めなかった受付を取消の側に倒さない。取消の側に倒すと、
        // レセコンに受付がないときに「両方で取り消した」の一致になる。PR #482 の臨床安全の推奨3）。
        var cancelled = new HashSet<EncounterId>();
        foreach (var id in ids.Distinct())
        {
            if (await encounters.GetAsync(id, ct) is { Status: EncounterStatus.Cancelled })
            {
                cancelled.Add(id);
            }
        }

        var medicalTargets = rows.Where(r => r.LinkRef is not null && snaps[r.Encounter].LatestMedicalData is not null)
            .Select(r => (Row: r, Md: snaps[r.Encounter].LatestMedicalData!)).ToList();
        var medicalKeys = await store.ReadMedicalKeysAsync(medicalTargets.Select(m => m.Md.Id).ToList(), ct);
        var numbers = listed.Items.Select(i => i.Patient.Value).Distinct(StringComparer.Ordinal).ToList();
        var byNumber = await ledger.FindPatientsByNumbersAsync(numbers, ct);
        await unitOfWork.RollbackAsync(ct);

        // 3. 中途データ（最大の世代）の照会（トランザクションの外。13.4）。1つでも読めなければ「照合できなかった」。
        var medicalReasons = new Dictionary<EncounterId, IReadOnlyList<string>>();
        foreach (var (row, md) in medicalTargets)
        {
            var snap = snaps[row.Encounter];
            var key = medicalKeys[md.Id];
            var expectation = ReconciliationRules.Expect(snap.StateOf(md), snap.DeletionStatus(md), key.Reference);
            var fixedAtReceipt = snap.LatestResolutionOn(md.Id) is not null;
            IReadOnlyCollection<string> entries = [];
            if (expectation != MedicalExpectation.Unsettled)
            {
                if (!ExternalPatientNumber.TryParse(key.Number, out var number) || !ReceiptDepartmentCode.TryParse(key.Department, out var department))
                {
                    throw new InvalidOperationException("中途データの送信の行の患者番号・診療科の形が誤っています。");
                }

                var found = await invoker.ListMedicalDataAsync(new ReceiptMedicalDataQuery(tenant.Required, number, day, department));
                if (found is null)
                {
                    return await SaveCouldNotReconcileAsync(day, owner, ReconciliationOutcomes.MedicalDataListUnavailable, ct);
                }

                entries = found.Select(e => e.Reference.Value).ToList();
            }

            medicalReasons[row.Encounter] = ReconciliationRules.MedicalReasons(expectation, key.Reference, entries, fixedAtReceipt);
        }

        // 4. 分けて、実行と行と監査を1つのトランザクションで書く。
        var zero = rows.Select(r =>
        {
            var snap = snaps[r.Encounter];
            var state = snap.Visit is { } v ? snap.StateOf(v) : r.LinkOwner == Owners.ReceiptSystem ? "linked" : null;
            return new ReconZeroVisit(r.Encounter, r.Patient, r.SubmissionId, r.SubmissionNumber, r.SubmissionDepartment, r.PhysicianCode, r.VisitTime, r.LinkId, r.LinkRef,
                r.LinkOwner, r.LinkNumber, r.LinkDepartment, state, r.LastUnknownCause == BillingStatusRules.CauseCode(UnknownCause.EncounterAlreadyLinked),
                cancelled.Contains(r.Encounter))
            {
                MedicalReasons = medicalReasons.TryGetValue(r.Encounter, out var m) ? m : [],
            };
        }).ToList();
        var items = ReconciliationRules.Classify(zero, listed.Items, owner, byNumber);
        await unitOfWork.BeginAsync(ct);
        var run = await store.InsertAsync(day, owner, ReconciliationOutcomes.Completed, null, items, Actor, ct);
        RecordAudit(AuditAction.BillingLinkReconciled, run, items);
        await unitOfWork.CommitAsync(ct);
        return Results.Created($"/api/billing/reconciliations/{run.Id}", Json(run, items));
    }

    private async Task<IResult> SaveCouldNotReconcileAsync(DateOnly day, string owner, string cause, CancellationToken ct)
    {
        await unitOfWork.RollbackAsync(ct);
        await unitOfWork.BeginAsync(ct);
        var run = await store.InsertAsync(day, owner, ReconciliationOutcomes.CouldNotReconcile, cause, [], Actor, ct);
        RecordAudit(AuditAction.BillingLinkReconciled, run, []);
        await unitOfWork.CommitAsync(ct);
        return Results.Created($"/api/billing/reconciliations/{run.Id}", Json(run, []));
    }

    // ---- 結果を開く（13.5） ----

    public async Task<IResult> GetAsync(string runId, CancellationToken ct)
    {
        if (!Guid.TryParse(runId, out var id))
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        if (await store.ReadAsync(id, ct) is not { } found)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        RecordAudit(AuditAction.BillingLinkReconciliationViewed, found.Run, found.Items);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(Json(found.Run, found.Items));
    }

    /// <summary>行に出た ZERO の患者ごとに1行と、患者なしの1行（件数・照合できなかったことは実行の行にある）。レセコンの患者番号・受付の識別子は監査に写さない。</summary>
    private void RecordAudit(AuditAction action, ReconRun run, IReadOnlyList<ReconItem> items)
    {
        var target = new AuditTarget(AuditTargetType.ReconciliationRun, new AuditTargetId(run.Id));
        foreach (var patient in items.Select(i => i.Patient).OfType<PatientId>().Distinct())
        {
            recorder.Record(new AuditEvent(action, AuditOutcome.Succeeded) { Patient = patient, Target = target });
        }

        recorder.Record(new AuditEvent(action, AuditOutcome.Succeeded) { Target = target });
    }

    private static object Json(ReconRun run, IReadOnlyList<ReconItem> items) => new
    {
        runId = run.Id,
        serviceDate = run.ServiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        owner = run.Owner,
        outcome = run.Outcome,
        unknownCause = run.UnknownCause,
        reconciledAt = run.ReconciledAt,
        initiator = run.Initiator,
        reconciledBy = run.ReconciledBy?.Value,
        counts = new
        {
            match = items.Count(i => i.Kind == ReconciliationKinds.Match),
            mismatch = items.Count(i => i.Kind == ReconciliationKinds.Mismatch),
            zeroOnly = items.Count(i => i.Kind == ReconciliationKinds.ZeroOnly),
            receiptOnly = items.Count(i => i.Kind == ReconciliationKinds.ReceiptOnly),
        },
        items = items.Select(i => new
        {
            seq = i.Seq,
            kind = i.Kind,
            encounterId = i.Encounter?.Value,
            patientId = i.Patient?.Value,
            submissionId = i.SubmissionId,
            externalVisitRef = i.ExternalVisitRef,
            zeroVisitState = i.ZeroVisitState,
            zeroEncounterCancelled = i.ZeroEncounterCancelled,
            reasons = i.Reasons,
            ownerSplitSign = i.OwnerSplitSign,
            encounterAlreadyLinkedUnknown = i.EncounterAlreadyLinkedUnknown,
            receipt = i.ReceiptPatientNumber is null
                ? null
                : new
                {
                    patientNumber = i.ReceiptPatientNumber,
                    departmentCode = i.ReceiptDepartmentCode,
                    physicianCode = i.ReceiptPhysicianCode,
                    visitTime = i.ReceiptVisitTime?.ToString("HH:mm", CultureInfo.InvariantCulture),
                },
            relatedEncounterId = i.RelatedEncounter?.Value,
        }).ToList(),
    };

    private async Task<IResult> RollbackAsync(IResult result, CancellationToken ct)
    {
        await unitOfWork.RollbackAsync(ct);
        return result;
    }

    private static IResult Invalid(string message) => Results.ValidationProblem(new Dictionary<string, string[]> { ["serviceDate"] = [message] });
}
