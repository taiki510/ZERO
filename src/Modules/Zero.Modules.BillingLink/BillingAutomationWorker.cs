using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 「他端末使用中」の自動の送り直し（docs/specs/billing-automation.md 7節、REQ-503 の2）と、医師の確定と同時の送信（8節、REQ-501 の2）の背景の処理。
/// どちらも職員の操作と同じ手順の中心（<see cref="BillingOperations"/>・<see cref="MedicalDataOperations"/>）を、自動の主体で呼ぶ（ADR-0038 決定3）。
/// 手順の中の確かめ（409・503）は1つも飛ばさず、結果を「止まった」「待つ」「次の一回り」に読み替えるだけ。「不明」は送り直さず、照会もしない（受入条件5・6）。
/// </summary>
internal sealed class BillingAutomationWorker(IServiceScopeFactory scopes, BillingAutomationOptions options, ILogger<BillingAutomationWorker> logger)
    : TenantRoundWorker(scopes, options, logger, options.Tick, "resend_and_send_on_finalize")
{
    private readonly Dictionary<TenantId, (DateTimeOffset At, Guid Id)> _resendCursor = [];
    private readonly Dictionary<TenantId, (DateTimeOffset At, Guid Id)> _jobCursor = [];
    private readonly Lock _cursorLock = new();

    protected override async Task RunTenantCoreAsync(IServiceProvider services, TenantId tenant, DateTimeOffset? dbNow, CancellationToken cancellationToken)
    {
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var store = services.GetRequiredService<BillingAutomationStore>();
        var settings = services.GetRequiredService<BillingLinkSettingStore>();

        // 設定と時刻は、一回りのはじめにその医療機関のトランザクションで読む（4節・6.4）。途中で設定が変わっても、この一回りは読んだ値で進める。
        var now = dbNow ?? await store.DbNowAsync(cancellationToken);
        var automation = await settings.ReadAutomationAsync(cancellationToken);
        var owner = await settings.ReadOwnerAsync(cancellationToken);
        await unitOfWork.RollbackAsync(cancellationToken);

        var budget = new Budget(Options.MaxItemsPerTenant);
        await ResendAsync(services, tenant, now, automation, budget, cancellationToken);
        await SendOnFinalizeAsync(services, tenant, now, automation, owner, budget, cancellationToken);
    }

    /// <summary>1つの医療機関の一回りで、手順の中心を呼ぶ件数の残り（5節の4）。</summary>
    private sealed class Budget(int left)
    {
        public bool TryTake()
        {
            if (left <= 0)
            {
                return false;
            }

            left--;
            return true;
        }
    }

    // ---- 「他端末使用中」の自動の送り直し（7節） ----

    private async Task ResendAsync(IServiceProvider services, TenantId tenant, DateTimeOffset now, AutomationSettings settings, Budget budget, CancellationToken ct)
    {
        if (settings.ResendMax < 1)
        {
            return;
        }

        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var store = services.GetRequiredService<BillingAutomationStore>();
        var candidates = await store.BusyCandidatesAsync(now - BillingAutomation.BusyResultLifetime, ct);
        await unitOfWork.RollbackAsync(ct);

        // 7.1・7.2：止まった記録がなく、回数が残り、間隔が過ぎたもの。
        var due = candidates
            .Where(c => c.StopCode is null && c.Used < settings.ResendMax && c.LastFinishedAt.AddSeconds(settings.ResendIntervalSeconds) <= now)
            .ToList();
        (DateTimeOffset, Guid)? cursor;
        lock (_cursorLock)
        {
            cursor = _resendCursor.TryGetValue(tenant, out var c) ? c : null;
        }

        foreach (var candidate in Rotate(due, c => (c.LastFinishedAt, c.Submission.Value), cursor))
        {
            if (!budget.TryTake())
            {
                break;
            }

            // 順に回す位置は、手順の中心を呼ぶ前に進める（毎回例外を投げる候補があっても、次の一回りはその次から始まる。15.1 の (1)）。
            lock (_cursorLock)
            {
                _resendCursor[tenant] = (candidate.LastFinishedAt, candidate.Submission.Value);
            }

            await ResendOneAsync(services, candidate, ct);
        }
    }

    private static async Task ResendOneAsync(IServiceProvider services, BusySubmission candidate, CancellationToken ct)
    {
        var actors = services.GetRequiredService<BillingActorContext>();
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        actors.UseAutomatic(BillingActorKinds.AutoTerminalBusyResend, new ResendExpectation(candidate.Submission, candidate.LastAttemptNumber));
        IResult result;
        try
        {
            // 照らし合わせの患者・受付は台帳の送信の行の値（6.1。受付の要約から取り直さない）。試行の鍵は送信と次の番号から決まる値（6.2）。
            var body = BillingAutomation.Body(
                ("attemptKey", BillingAutomation.ResendAttemptKey(candidate.Submission, candidate.LastAttemptNumber + 1)),
                ("patientId", candidate.Patient.Value),
                ("encounterId", candidate.Encounter.Value));
            result = await services.GetRequiredService<BillingOperations>().ResendAsync(
                candidate.Submission, body, services.GetRequiredService<MedicalDataOperations>(), services.GetRequiredService<CorrectionOperations>(), ct);
        }
        catch (CommitOutcomeUnknownException)
        {
            // コミットの結果が分からない（7.3）：何も書かない。次の一回りで台帳を読み直す（試行が残っていれば最後の試行が変わっているので手を引く）。
            await RollbackQuietlyAsync(unitOfWork);
            return;
        }
        finally
        {
            actors.Clear();
        }

        var (status, code) = BillingAutomation.Read(result);
        if (status == StatusCodes.Status409Conflict && code is { } stop && stop != BillingOperations.PreconditionChangedCode)
        {
            // 7.3：前提の確かめ直し以外の 409 は、止まった記録を1行足す。この送信の自動の送り直しは、職員が次の試行をするまで止まる。
            var store = services.GetRequiredService<BillingAutomationStore>();
            await store.InsertStopAsync(candidate.Submission, candidate.LastAttemptNumber, stop, ct);
            RecordMismatchIfAny(services, stop, candidate.Patient, candidate.Encounter);
            await unitOfWork.CommitAsync(ct);
        }

        // 200（部品を呼び、結果を書いた）・前提が変わった・503 などは何も書かない（次の一回りで読み直す）。
    }

    // ---- 医師の確定と同時の送信（8節） ----

    private async Task SendOnFinalizeAsync(
        IServiceProvider services, TenantId tenant, DateTimeOffset now, AutomationSettings settings, string owner, Budget budget, CancellationToken ct)
    {
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var store = services.GetRequiredService<BillingAutomationStore>();
        var open = await store.OpenJobsAsync(ct);
        await unitOfWork.RollbackAsync(ct);

        // 8.3 の1：職員の操作に戻したら、終わりのない仕事をすべて withdrawn で終える（pending のまま残さない）。
        if (settings.SendTrigger != SendTriggers.OnPhysicianFinalize || settings.OnFinalizeSince is not { } switchedAt)
        {
            await EndAllAsync(unitOfWork, store, open, AutoSendOutcomes.Withdrawn, ct);
            return;
        }

        // 8.3 の2：見つける（確定のトランザクションには何も足さない。8.1）。今日より前の受付も、送らずに次の段で終えるために見つける。
        var today = BillingAutomation.TokyoDate(now);
        await DetectAsync(services, today, switchedAt, owner, ct);
        var found = await store.OpenJobsAsync(ct);
        await unitOfWork.RollbackAsync(ct);

        // 8.3 の4：今日より前の仕事は送らずに終える。
        foreach (var past in found.Where(j => j.ServiceDate < today))
        {
            await EndPastAsync(unitOfWork, store, past, ct);
        }

        // 8.3 の3：進める（今日の終わりのない仕事）。
        var jobs = found.Where(j => j.ServiceDate == today).ToList();
        (DateTimeOffset, Guid)? cursor;
        lock (_cursorLock)
        {
            cursor = _jobCursor.TryGetValue(tenant, out var c) ? c : null;
        }

        foreach (var job in Rotate(jobs, j => (j.DetectedAt, j.Id), cursor))
        {
            await ProgressAsync(services, tenant, job, owner, budget, ct);
        }
    }

    private static async Task EndAllAsync(IUnitOfWork unitOfWork, BillingAutomationStore store, IReadOnlyList<AutoSendJob> jobs, string outcome, CancellationToken ct)
    {
        if (jobs.Count == 0)
        {
            return;
        }

        foreach (var job in jobs)
        {
            await store.InsertOutcomeAsync(job.Id, outcome, null, null, ct);
        }

        await unitOfWork.CommitAsync(ct);
    }

    /// <summary>
    /// 今日より前の仕事を、送らずに終える（8.3 の4）。中途データの送信が既にあれば、送った主体のとおり submitted・superseded
    /// （送ってあるのに「手で送る」意味の expired を出さない。#1061）。なければ、その日のうちに送れなかったので expired。
    /// </summary>
    private static async Task EndPastAsync(IUnitOfWork unitOfWork, BillingAutomationStore store, AutoSendJob job, CancellationToken ct)
    {
        var facts = await store.FactsAsync(job.Encounter, ct);
        await EndAsync(unitOfWork, store, job, OutcomeOfExisting(facts, job) ?? AutoSendOutcomes.Expired, null, null, ct);
    }

    /// <summary>8.3 の3 の a：中途データの送信（世代1）が既にあるときの終わり。仕事の鍵なら submitted、別の鍵（職員の送信）なら superseded。なければ null。</summary>
    private static string? OutcomeOfExisting(AutoSendFacts facts, AutoSendJob job) =>
        facts.MedicalDataKey is not { } key ? null : key == job.MedicalDataKey ? AutoSendOutcomes.Submitted : AutoSendOutcomes.Superseded;

    private static async Task DetectAsync(IServiceProvider services, DateOnly today, DateTimeOffset switchedAt, string owner, CancellationToken ct)
    {
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var store = services.GetRequiredService<BillingAutomationStore>();
        var encounters = services.GetRequiredService<IEncounterDirectory>();
        var progress = services.GetRequiredService<IEncounterProgress>();
        var recorder = services.GetRequiredService<IAuditRecorder>();

        // 設定を変えた時刻より後に確定した受付を、今日と、今日より前の決めた日数について読む（8.1）。毎回この範囲を読み切る（件数の上限を置かない）。
        var found = await encounters.ListRecordFinalizedSinceAsync(today.AddDays(-BillingAutomation.DetectionDaysBack), today, switchedAt, ct);
        var existing = await store.EncountersWithJobsAsync([.. found.Select(f => f.EncounterId)], ct);
        await unitOfWork.RollbackAsync(ct);

        foreach (var summary in found.Where(f => !existing.Contains(f.EncounterId)))
        {
            // 受付ごとに1つのトランザクション：受付の行をロック → 診察終了より後で取消でないことを確かめ直す → 仕事の行 → 監査 → コミット。
            // 職員が先に送った・会計済みにした受付も外さない（外すと、中途データが黙って抜ける。#1061、HZ-107）。
            var locked = await progress.LockAsync(summary.EncounterId, ct);
            if (locked is null || locked.Status is not (EncounterStatus.ExaminationFinished or EncounterStatus.AwaitingBilling or EncounterStatus.Settled))
            {
                await unitOfWork.RollbackAsync(ct);
                continue;
            }

            var job = await store.InsertJobAsync(summary.EncounterId, locked.PatientId, summary.ServiceDate, owner, ct);
            if (job is not { } id)
            {
                await unitOfWork.RollbackAsync(ct); // ほかの一回りが先に作った
                continue;
            }

            recorder.Record(new AuditEvent(AuditAction.BillingLinkAutoSendRequested, AuditOutcome.Succeeded)
            {
                Patient = locked.PatientId,
                Target = new AuditTarget(AuditTargetType.AutoSendRequest, new AuditTargetId(id)),
            });
            await unitOfWork.CommitAsync(ct);
        }
    }

    private async Task ProgressAsync(IServiceProvider services, TenantId tenant, AutoSendJob job, string owner, Budget budget, CancellationToken ct)
    {
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var store = services.GetRequiredService<BillingAutomationStore>();
        var facts = await store.FactsAsync(job.Encounter, ct);
        await unitOfWork.RollbackAsync(ct);

        // a. 中途データの送信（世代1）が既にある：仕事の鍵なら submitted、別の鍵（職員の送信）なら superseded。
        if (OutcomeOfExisting(facts, job) is { } ended)
        {
            await EndAsync(unitOfWork, store, job, ended, null, null, ct);
            return;
        }

        // b. 結び付けがある：中途データ（持ち主を問わない）。c. 結び付けがなく、今の持ち主が zero で来院の送信がない：来院。d. ほかは待つ。
        var medical = facts.Linked;
        if (!medical && !(owner == Owners.Zero && !facts.VisitSubmitted))
        {
            return;
        }

        if (!budget.TryTake())
        {
            return;
        }

        lock (_cursorLock)
        {
            _jobCursor[tenant] = (job.DetectedAt, job.Id);
        }

        var actors = services.GetRequiredService<BillingActorContext>();
        actors.UseAutomatic(BillingActorKinds.AutoOnFinalize);
        IResult result;
        try
        {
            // 照らし合わせの患者は仕事の行の値（6.1。受付の要約から取り直さない）。冪等キーは仕事の行の鍵（6.2）。
            if (medical)
            {
                var body = BillingAutomation.Body(("idempotencyKey", job.MedicalDataKey), ("patientId", job.Patient.Value));
                result = await services.GetRequiredService<MedicalDataOperations>().SubmitAsync(job.Encounter, body, MedicalDataSender.Automatic, ct);
            }
            else
            {
                var body = BillingAutomation.Body(("idempotencyKey", job.VisitKey), ("patientId", job.Patient.Value));
                result = await services.GetRequiredService<BillingOperations>().SubmitAsync(job.Encounter, body, ct);
            }
        }
        catch (CommitOutcomeUnknownException)
        {
            // 8.4：終えない。次の一回りで同じ鍵で入り直す。
            await RollbackQuietlyAsync(unitOfWork);
            return;
        }
        finally
        {
            actors.Clear();
        }

        // 8.4 の表。
        var (status, code) = BillingAutomation.Read(result);
        if (status == StatusCodes.Status200OK)
        {
            if (medical)
            {
                await EndAsync(unitOfWork, store, job, AutoSendOutcomes.Submitted, null, null, ct);
            }

            return; // 来院は終えない（次の一回りで読み直す）
        }

        if (status != StatusCodes.Status409Conflict && status != StatusCodes.Status404NotFound && status != StatusCodes.Status400BadRequest)
        {
            return; // 503 など：次の一回りで同じ鍵で入り直す
        }

        switch (medical, code)
        {
            case (true, "already-submitted"):
                await EndAsync(unitOfWork, store, job, AutoSendOutcomes.Superseded, null, null, ct);
                break;
            case (false, "already-submitted"):
            case (true, "visit-link-missing"):
                break; // 終えない
            default:
                // 止めた理由の行と、患者の違いの監査を、1つのトランザクションで書く。
                await store.InsertOutcomeAsync(job.Id, AutoSendOutcomes.Blocked, code ?? "unexpected-result",
                    medical ? SubmissionKinds.MedicalData : SubmissionKinds.VisitRegistration, ct);
                RecordMismatchIfAny(services, code, job.Patient, job.Encounter);
                await unitOfWork.CommitAsync(ct);
                break;
        }
    }

    /// <summary>
    /// 患者の違いで止めた仕事を終わらせるときに、監査を1件残す（orca-adapter.md 4.2）。止めた行と同じトランザクションで書く（仕事はそこで終わるので、一回りごとに増えない）。
    /// </summary>
    private static void RecordMismatchIfAny(IServiceProvider services, string? code, PatientId patient, EncounterId encounter)
    {
        if (code == ReceiptPatientCheck.MismatchCode)
        {
            ReceiptPatientCheck.RecordMismatch(services.GetRequiredService<IAuditRecorder>(), patient, encounter);
        }
    }

    private static async Task EndAsync(
        IUnitOfWork unitOfWork, BillingAutomationStore store, AutoSendJob job, string outcome, string? code, string? kind, CancellationToken ct)
    {
        await store.InsertOutcomeAsync(job.Id, outcome, code, kind, ct);
        await unitOfWork.CommitAsync(ct);
    }
}

/// <summary>
/// 照合の定時実行（docs/specs/billing-automation.md 10節、REQ-504 の4）。設定の時刻を過ぎたら、その日の照合を手での照合と同じ手順の中心で1回実行する
/// （読むだけ。実行した主体は scheduled）。照合できなかったら1時間後に試し直し、同じ日に3回で止める。
/// </summary>
internal sealed class ScheduledReconciliationWorker(IServiceScopeFactory scopes, BillingAutomationOptions options, ILogger<ScheduledReconciliationWorker> logger)
    : TenantRoundWorker(scopes, options, logger, options.ReconciliationTick, "scheduled_reconciliation")
{
    internal const int MaxRunsPerDay = 3;

    internal static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    protected override async Task RunTenantCoreAsync(IServiceProvider services, TenantId tenant, DateTimeOffset? dbNow, CancellationToken cancellationToken)
    {
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var settings = services.GetRequiredService<BillingLinkSettingStore>();
        var runs = services.GetRequiredService<ReconciliationStore>();
        var now = dbNow ?? await services.GetRequiredService<BillingAutomationStore>().DbNowAsync(cancellationToken);
        var automation = await settings.ReadAutomationAsync(cancellationToken);
        if (!automation.ReconciliationSchedule || BillingAutomation.TokyoMinutes(now) < automation.ReconciliationMinutes)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return;
        }

        // 10.1 の2：今日の定時の実行が、済んだ・3回に達した・1時間以内、のどれでもないときだけ。
        var today = BillingAutomation.TokyoDate(now);
        var (count, completed, lastAt) = await runs.ScheduledRunsAsync(today, cancellationToken);
        await unitOfWork.RollbackAsync(cancellationToken);
        if (completed || count >= MaxRunsPerDay || (lastAt is { } last && last > now - RetryAfter))
        {
            return;
        }

        var actors = services.GetRequiredService<BillingActorContext>();
        actors.UseAutomatic(BillingActorKinds.Scheduled);
        try
        {
            _ = await services.GetRequiredService<ReconciliationOperations>().RunCoreAsync(today, cancellationToken);
        }
        finally
        {
            actors.Clear();
        }
    }
}
