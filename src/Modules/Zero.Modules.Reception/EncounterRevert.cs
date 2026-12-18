using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.Reception;

/// <summary>受付の遷移の履歴から決まる事実（docs/specs/reception-list-remaining.md 4.2・4.5・7.1）。Reception の遷移の行だけで決める（他のモジュールを呼ばない）。</summary>
/// <param name="EverFinished">一度「診察終了」に進んだことがある（to_status = examination_finished の行がある）。</param>
/// <param name="LatestStartFrom">最も新しい examination_started の遷移の from_status（なければ null）。</param>
/// <param name="ManualRevertCount">手での戻しの行の数。</param>
/// <param name="LastManualRevert">最後の遷移が手での戻しのとき、その行（それ以外は null）。</param>
internal sealed record TransitionFacts(bool EverFinished, string? LatestStartFrom, int ManualRevertCount, StatusChangeRow? LastManualRevert)
{
    public static readonly TransitionFacts None = new(false, null, 0, null);
}

/// <summary>
/// 手での状態の戻しの表と確かめ（4.2・4.3、ADR-0055）。戻す先はサーバーが決め、一覧の表示（revert）と操作の確かめが同じ関数を使う。
/// </summary>
internal static class RevertRules
{
    public const int ReasonMaxLength = 200;

    /// <summary>今の状態から戻せる先になりうる値（4.2 の表。in_examination の戻す先は履歴で決まる）。表で戻せない状態は空。</summary>
    public static IReadOnlyList<string> PossibleTargets(string from) => from switch
    {
        EncounterStatusCodes.PreExamined => [EncounterStatusCodes.Accepted],
        EncounterStatusCodes.InExamination => [EncounterStatusCodes.Accepted, EncounterStatusCodes.PreExamined],
        EncounterStatusCodes.ExaminationFinished => [EncounterStatusCodes.InExamination],
        _ => [],
    };

    /// <summary>戻しに要る操作の権限（4.2。診察終了からは医師だけ）。</summary>
    public static Operation RequiredOperation(string from) =>
        from == EncounterStatusCodes.ExaminationFinished ? Operation.PhysicianRecordWrite : Operation.AppointmentManage;

    /// <summary>
    /// 表と履歴の条件（今日の受付であることと会計連携の止めは除く）で決まる戻す先。戻せなければ null。
    /// 診察中は、一度「診察終了」に進んだことがあれば戻せず、戻す先は最も新しい診察の開始の直前の状態。
    /// </summary>
    public static string? TargetOf(string status, TransitionFacts facts) => status switch
    {
        EncounterStatusCodes.PreExamined => EncounterStatusCodes.Accepted,
        EncounterStatusCodes.InExamination when !facts.EverFinished
            && facts.LatestStartFrom is EncounterStatusCodes.Accepted or EncounterStatusCodes.PreExamined => facts.LatestStartFrom,
        EncounterStatusCodes.ExaminationFinished => EncounterStatusCodes.InExamination,
        _ => null,
    };

    /// <summary>受付ごとの遷移の事実（行のない受付は <see cref="TransitionFacts.None"/>）。</summary>
    public static async Task<IReadOnlyDictionary<EncounterId, TransitionFacts>> FactsAsync(ReceptionDbContext db, IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        if (encounters.Count == 0)
        {
            return new Dictionary<EncounterId, TransitionFacts>();
        }

        var ids = encounters.Distinct().ToList();
        var rows = await db.StatusChanges.AsNoTracking().Where(c => ids.Contains(c.EncounterId)).OrderBy(c => c.Sequence).ToListAsync(ct);
        var result = new Dictionary<EncounterId, TransitionFacts>();
        foreach (var group in rows.GroupBy(r => r.EncounterId))
        {
            var ordered = group.OrderBy(r => r.Sequence).ToList();
            var last = ordered[^1];
            result[group.Key] = new TransitionFacts(
                ordered.Any(r => r.ToStatus == EncounterStatusCodes.ExaminationFinished),
                ordered.LastOrDefault(r => r.Cause == Causes.ExaminationStarted)?.FromStatus,
                ordered.Count(r => r.Cause == Causes.ManualRevert),
                last.Cause == Causes.ManualRevert ? last : null);
        }

        return result;
    }

    /// <summary>会計連携などの止め（登録されたすべての実装の答えを合わせる。5.2）。</summary>
    public static async Task<IReadOnlyDictionary<EncounterId, EncounterRevertBlocker>> BlockersAsync(
        IEnumerable<IEncounterRevertBlockers> sources, IReadOnlyCollection<EncounterSummary> encounters, CancellationToken ct)
    {
        var result = new Dictionary<EncounterId, EncounterRevertBlocker>();
        if (encounters.Count == 0)
        {
            return result;
        }

        foreach (var source in sources)
        {
            foreach (var (encounter, blocker) in await source.GetAsync(encounters, ct))
            {
                result.TryAdd(encounter, blocker);
            }
        }

        return result;
    }

    public static string BlockerCode(EncounterRevertBlocker blocker) => blocker switch
    {
        EncounterRevertBlocker.BillingActivity => "billingActivity",
        _ => throw new ArgumentOutOfRangeException(nameof(blocker), blocker, null),
    };

    /// <summary>応答の revert（7.1）。戻せなければ null。</summary>
    public static object? RevertJson(string? to, string status, EncounterRevertBlocker? blocker) => to is null
        ? null
        : new { to, operation = RequiredOperation(status).Id, blockedBy = blocker is { } b ? BlockerCode(b) : null };

    /// <summary>受付に残るもの（4.4。すべての実装の答えを種類・状態ごとに合わせ、件数が1以上のものだけ。種類・状態の順）。</summary>
    public static async Task<IReadOnlyList<object>> OpenWorkAsync(IEnumerable<IEncounterOpenWork> sources, EncounterId encounter, CancellationToken ct)
    {
        var counts = new SortedDictionary<(string Kind, string State), int>();
        foreach (var source in sources)
        {
            foreach (var item in await source.GetAsync(encounter, ct))
            {
                if (item.Count <= 0)
                {
                    continue;
                }

                var key = (item.Kind, item.State == EncounterOpenWorkState.Draft ? "draft" : "finalized");
                counts[key] = counts.TryGetValue(key, out var c) ? c + item.Count : item.Count;
            }
        }

        return counts.Select(kv => (object)new { kind = kv.Key.Kind, state = kv.Key.State, count = kv.Value }).ToList();
    }

    /// <summary>
    /// 戻しの理由を整える（7.2 の手順1）：前後の空白（全角を含む）を除いて1〜200文字（コードポイント）、制御文字・書式文字（Cc・Cf）を含まない。
    /// 誤りなら null。誤りの文に入力の値を含めない。
    /// </summary>
    public static string? NormalizeReason(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        var length = 0;
        foreach (var rune in trimmed.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format)
            {
                return null;
            }

            length++;
        }

        return length <= ReasonMaxLength ? trimmed : null;
    }
}

/// <summary>
/// 手での状態の戻し（<c>POST /api/encounters/{id}/status-reverts</c>。7.2）と状態の履歴（<c>GET /api/encounters/{id}/status-history</c>。7.3）。
/// 失敗の本文・ログに理由を写さない（8.3）。
/// </summary>
internal static class EncounterRevertEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/encounters/{encounterId}/status-reverts", RevertAsync).RequireAnyOperation(Operation.AppointmentManage, Operation.PhysicianRecordWrite);
        api.MapGet("/encounters/{encounterId}/status-history", HistoryAsync).RequireOperation(Operation.AppointmentManageView);
    }

    private static IResult NotDefined() =>
        ReceptionEndpoints.Problem(StatusCodes.Status400BadRequest, "revert-not-defined", "この状態からは戻せません");

    private static async Task<IResult> RevertAsync(
        EncounterId encounterId, JsonElement body, EncounterStore store, IStaffDirectory staff, IAuthorizationDenialLog denials,
        [FromServices] IEnumerable<IEncounterRevertBlockers> blockers, [FromServices] IEnumerable<IEncounterOpenWork> openWork,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        // 1. 入力の検査（400。何も書かない。拒否の記録も積まない）
        var input = RequestBody.Read(body, "requestId", "patientId", "fromStatus", "toStatus", "expectedSequence", "reason");
        if (!Guid.TryParse(input.String("requestId", "要求の識別子が正しくありません"), out var requestId) || requestId == Guid.Empty)
        {
            input.Errors["requestId"] = ["要求の識別子が正しくありません"];
        }

        var patient = ReceptionEndpoints.ReadPatientId(input);
        var from = input.String("fromStatus", "戻す前の状態が正しくありません");
        if (from is null || !EncounterStatusCodes.IsCode(from))
        {
            input.Errors["fromStatus"] = ["戻す前の状態が正しくありません"];
        }

        var to = input.String("toStatus", "戻す先の状態が正しくありません");
        if (to is null || !EncounterStatusCodes.IsCode(to))
        {
            input.Errors["toStatus"] = ["戻す先の状態が正しくありません"];
        }

        var expectedSequence = input.Int("expectedSequence", "状態の番号が正しくありません");
        if (expectedSequence is not > 0)
        {
            input.Errors["expectedSequence"] = ["状態の番号が正しくありません"];
        }

        var reason = RevertRules.NormalizeReason(input.String("reason", "理由は文字で入れてください"));
        if (reason is null)
        {
            input.Errors["reason"] = [$"理由を1〜{RevertRules.ReasonMaxLength}文字で入れてください（改行・制御文字は使えません）"];
        }

        if (input.ErrorResult() is { } invalid || patient is null || from is null || to is null || reason is null || expectedSequence is null)
        {
            return input.ErrorResult()!;
        }

        if (!RevertRules.PossibleTargets(from).Contains(to, StringComparer.Ordinal))
        {
            return NotDefined();
        }

        // 2. 表の権限（受付を読む前の判定。拒否の記録に患者IDを入れない）
        var operation = RevertRules.RequiredOperation(from);
        var actor = store.CurrentStaff;
        if (!await staff.CanStaffPerformAsync(actor, operation, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            await denials.RecordAsync(operation.Id, ct);
            await unitOfWork.CommitAsync(ct);
            return ReceptionEndpoints.Problem(StatusCodes.Status403Forbidden, "revert-not-permitted", "この状態から戻す権限がありません");
        }

        // 3. 受付の行をロックする（見えなければ 404。別の医療機関も同じ本文）
        var locked = await store.LockRowsAsync(encounterId, ct);
        if (locked is not { } rows)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 4. 操作の対象の患者
        if (rows.Encounter.PatientId != patient.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return ReceptionEndpoints.ContextMismatch();
        }

        // 5. 同じ職員の同じ requestId（送り直し）。日付の確かめより先（日をまたいだ送り直しも同じ結果）
        var earlier = await store.Db.StatusChanges.AsNoTracking().SingleOrDefaultAsync(c => c.ChangedBy == actor && c.RequestId == requestId, ct);
        if (earlier is not null)
        {
            var same = earlier.EncounterId == rows.Encounter.Id && earlier.FromStatus == from && earlier.ToStatus == to
                && string.Equals(earlier.Reason, reason, StringComparison.Ordinal);
            if (!same)
            {
                await unitOfWork.RollbackAsync(ct);
                return RequestIdReused();
            }

            var reply = await ReplyAsync(store, staff, openWork, rows.Encounter.Id, earlier, ct);
            await unitOfWork.RollbackAsync(ct);
            return reply;
        }

        // 5a. 今日の受付だけ（医療機関の地域の日付。DB の時刻から決める）
        var (_, today) = await store.ClockAsync(ct);
        if (rows.Encounter.ServiceDate != today)
        {
            await unitOfWork.RollbackAsync(ct);
            return ReceptionEndpoints.Problem(StatusCodes.Status409Conflict, "revert-not-today", "今日の受付だけを戻せます");
        }

        // 6. 画面が見た状態と番号
        if (rows.State.Status != from || rows.State.LastSequence != expectedSequence)
        {
            await unitOfWork.RollbackAsync(ct);
            return ReceptionEndpoints.Problem(StatusCodes.Status409Conflict, "encounter-status-changed", "受付の状態が変わっています。一覧を読み直してください",
                new() { ["status"] = rows.State.Status, ["statusSequence"] = rows.State.LastSequence });
        }

        // 7. 戻す先はサーバーが決める
        var facts = (await RevertRules.FactsAsync(store.Db, [rows.Encounter.Id], ct)).GetValueOrDefault(rows.Encounter.Id, TransitionFacts.None);
        if (from == EncounterStatusCodes.InExamination && facts.EverFinished)
        {
            await unitOfWork.RollbackAsync(ct);
            return ReceptionEndpoints.Problem(StatusCodes.Status409Conflict, "revert-not-allowed", "記録を確定したことのある受付は、診察の前へは戻せません");
        }

        var target = RevertRules.TargetOf(from, facts);
        if (target is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return ReceptionEndpoints.Problem(StatusCodes.Status409Conflict, "revert-not-allowed", "この受付は戻せません");
        }

        if (target != to)
        {
            await unitOfWork.RollbackAsync(ct);
            return ReceptionEndpoints.Problem(StatusCodes.Status409Conflict, "revert-target-changed", "戻す先が変わっています。一覧を読み直してください",
                new() { ["to"] = target });
        }

        // 8. 会計連携などの止め（ロックの下でやり直す）
        var summary = await store.GetAsync(rows.Encounter.Id, ct) ?? throw new InvalidOperationException("ロックした受付を読めませんでした。");
        var blocked = await RevertRules.BlockersAsync(blockers, [summary], ct);
        if (blocked.TryGetValue(rows.Encounter.Id, out var blocker))
        {
            await unitOfWork.RollbackAsync(ct);
            return ReceptionEndpoints.Problem(StatusCodes.Status409Conflict, "revert-blocked-by-billing",
                "会計連携の側で送信・照会・確定が始まっているので戻せません。記録・処方の訂正と会計連携の訂正の送信で直してください",
                new() { ["blockedBy"] = RevertRules.BlockerCode(blocker) });
        }

        // 9. 遷移の行といまの状態
        StatusChangeRow change;
        try
        {
            change = await store.TransitionAsync(rows.Encounter.Id, rows.Encounter.PatientId, rows.State, EncounterStatusCodes.Parse(target), Causes.ManualRevert,
                reason, null, ct, requestId: requestId);
        }
        catch (DbUpdateException ex) when (ReceptionEndpoints.IsUniqueViolation(ex))
        {
            // 同じ職員の同じ requestId を別の受付へ同時に送った（鍵は職員ごと）。
            await unitOfWork.RollbackAsync(ct);
            store.Db.ChangeTracker.Clear();
            return RequestIdReused();
        }

        // 10. 監査（書けなければ遷移もいまの状態の更新も残さない。ADR-0012）
        recorder.Record(new AuditEvent(AuditAction.ReceptionStatusReverted, AuditOutcome.Succeeded)
        {
            Patient = rows.Encounter.PatientId,
            Target = new AuditTarget(AuditTargetType.EncounterStatusChange, AuditTargetId.From(change.Id)),
        });
        var result = await ReplyAsync(store, staff, openWork, rows.Encounter.Id, change, ct);
        await unitOfWork.CommitAsync(ct);
        return result;
    }

    private static IResult RequestIdReused() =>
        ReceptionEndpoints.Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求の識別子は既に別の内容で使われています");

    /// <summary>戻しの応答（7.2）。いまの状態と、戻した後に受付に残るもの。患者の識別情報は返さない。</summary>
    private static async Task<IResult> ReplyAsync(
        EncounterStore store, IStaffDirectory staff, IEnumerable<IEncounterOpenWork> openWork, EncounterId encounter, StatusChangeRow change, CancellationToken ct)
    {
        var state = await store.Db.States.AsNoTracking().SingleAsync(s => s.EncounterId == encounter, ct);
        var revertedAt = await store.Db.StatusChanges.AsNoTracking().Where(c => c.Id == change.Id).Select(c => c.ChangedAt).SingleAsync(ct);
        var by = change.ChangedBy ?? throw new InvalidOperationException("手での戻しの行に職員がありません。");
        var refs = await ReceptionEndpoints.StaffRefsAsync(staff, [by], ct);
        var remaining = await RevertRules.OpenWorkAsync(openWork, encounter, ct);
        return Results.Ok(new
        {
            encounterId = encounter.Value,
            status = state.Status,
            statusSequence = state.LastSequence,
            revertedAt,
            revertedBy = refs(by),
            openWork = remaining,
        });
    }

    // ---- 状態の履歴（7.3） ----

    private static async Task<IResult> HistoryAsync(
        EncounterId encounterId, EncounterStore store, IStaffDirectory staff, ReceptionSettingStore settings, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var summary = await store.GetAsync(encounterId, ct);
        if (summary is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var rows = await store.Db.StatusChanges.AsNoTracking().Where(c => c.EncounterId == encounterId).OrderBy(c => c.Sequence).ToListAsync(ct);
        var refs = await ReceptionEndpoints.StaffRefsAsync(staff, rows.Where(r => r.ChangedBy is not null).Select(r => r.ChangedBy!.Value), ct);
        var labels = await settings.ReadLabelsAsync(ct);
        var transitions = rows.Select(r => new
        {
            sequence = r.Sequence,
            fromStatus = r.FromStatus,
            toStatus = r.ToStatus,
            cause = r.Cause,
            changedAt = r.ChangedAt,
            changedBy = r.ChangedBy is { } by ? refs(by) : new { kind = "system" },
            reason = r.Cause is Causes.Cancelled or Causes.ManualRevert ? r.Reason : null,
        }).ToList();

        // 理由は自由記述なので、閲覧の監査を積んでコミットした後に返す（8.2）。
        recorder.Record(new AuditEvent(AuditAction.ReceptionStatusHistoryViewed, AuditOutcome.Succeeded)
        {
            Patient = summary.PatientId,
            Target = new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(summary.EncounterId.Value)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            encounterId = summary.EncounterId.Value,
            patientId = summary.PatientId.Value,
            transitions,
            statusLabels = labels.Labels,
            statusLabelsSource = labels.Source,
        });
    }
}
