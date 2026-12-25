using Microsoft.AspNetCore.Http;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;

namespace Zero.Modules.Orders;

// 検査結果への対応の読み（docs/specs/lab-result-followups.md 6.8・6.9・7節、#536）。一覧（7.3）・件数（7.3a）・患者ごとの読み（7.2）・詳細（7.4）。
// どの読みも結果の値を持たない。値の並べは詳細だけにあり、結び付けが生きていて、読む職員が record.history.read を持つときだけ返す（6.6 の8・6.9。S1・M1）。
// 一覧の患者を見分ける組は確認メモ 7.3 と同じ（患者 ID をまとめて引き、患者 ID を鍵に行の中でだけ組む。欠けたら応答全体を失敗。HZ-010）。
internal static partial class LabResultsEndpoints
{
    private static Dictionary<string, object?>? EventJson(LabFollowUpEvent? e, StaffAt names, string atName, string byName, string reasonName) =>
        e is null ? null : new Dictionary<string, object?>(StringComparer.Ordinal) { [atName] = e.At, [byName] = names(e.By, e.At), [reasonName] = e.Reason };

    private static object? CorrectionMarkJson(LabFollowUpCorrection? c) =>
        c is null ? null : new { correctionId = c.CorrectionId, importedAt = c.ImportedAt, changedItemNames = c.ChangedItemNames };

    private static object? FollowUpBlockedJson(LabFollowUpBlocked? b) =>
        b is null
            ? null
            : new
            {
                latestRejectedAt = b.LatestAt, reason = b.Reason, count = b.Count, rejectionId = b.LatestRejectionId, identitySuspect = b.IdentitySuspect,
                acknowledged = b.Acknowledged,
            };

    /// <summary>
    /// 同じ検体の疑い（6.6b の2）。返すのは、医師が確かめたかの真偽だけ（取り消された報告のこと・理由・確かめた医師・ほかの患者のことは返さない）。疑いがなければ null
    /// （項目は必ず置く。画面は、項目のない応答を「疑いなし」と読まない）。
    /// </summary>
    private static object? DoubtJson(LabFollowUpDoubt doubt) =>
        doubt == LabFollowUpDoubt.None ? null : new { confirmedByPhysician = doubt == LabFollowUpDoubt.Confirmed };

    /// <summary>
    /// 指示の中身（7.1）。結び付けが取り消された指示では、訂正の印・取り込めていない訂正の印・同じ検体の疑い・報告の確認の状態を null にする（6.6 の3・6.9）。
    /// 結果の値・値の ID は持たない（詳細の値の並べは <see cref="FollowUpDetailAsync"/> が足す）。
    /// </summary>
    private static Dictionary<string, object?> FollowUpJson(LabFollowUpFacts f, StaffAt names)
    {
        var state = LabFollowUpState.Of(f);
        var last = LabFollowUpState.LiveAttempts(f).FirstOrDefault();
        var completion = LabFollowUpState.LiveCompletion(f);
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["followUpId"] = f.Id,
            ["patientId"] = f.PatientId,
            ["reportId"] = f.ReportId,
            ["linkNo"] = f.LinkNo,
            ["reviewId"] = f.ReviewId,
            ["kindId"] = f.Kind.Id,
            ["code"] = f.Kind.Code,
            ["name"] = f.Kind.Name,
            ["handling"] = f.Kind.Handling,
            ["assigneeRole"] = f.Kind.AssigneeRole,
            ["memo"] = f.Memo,
            ["instructedBy"] = names(f.InstructedBy, f.InstructedAt),
            ["instructedAt"] = f.InstructedAt,
            ["collectedOn"] = Iso(f.CollectedOn),
            ["sourceName"] = f.SourceName,
            ["itemNames"] = f.ItemNames,
            ["state"] = state,
            ["attemptCount"] = LabFollowUpState.LiveAttempts(f).Count,
            ["lastAttempt"] = last is null ? null : new { occurredAt = last.OccurredAt, method = last.Method, result = last.Result, recordedBy = names(last.RecordedBy, last.RecordedAt) },
            ["completion"] = completion is null
                ? null
                : new { occurredAt = completion.OccurredAt, method = completion.Method, encounterId = completion.EncounterId, recordedBy = names(completion.RecordedBy, completion.RecordedAt) },
            ["withdrawal"] = EventJson(f.Withdrawal, names, "withdrawnAt", "withdrawnBy", "reason"),
            ["linkUnlinked"] = EventJson(f.Unlinked, names, "unlinkedAt", "unlinkedBy", "reason"),
            ["correctionMark"] = CorrectionMarkJson(LabFollowUpState.CorrectionMark(f)),
            ["blockedCorrection"] = FollowUpBlockedJson(LabFollowUpState.BlockedMark(f)),
            ["specimenDoubt"] = DoubtJson(LabFollowUpState.DoubtMark(f)),
            ["reportReviewState"] = f.Unlinked is null ? f.ReportReviewState : null,
            ["contactedPatient"] = LabFollowUpState.ContactedPatient(f),
            ["unlinkAcked"] = EventJson(f.UnlinkAck, names, "ackedAt", "ackedBy", "note"),
        };
    }

    /// <summary>患者に伝えたか（14.2 の臨床安全 R5。確認し直しの窓の「患者に伝えたか」の列）。</summary>
    private static void AddTold(Dictionary<string, object?> row, LabFollowUpFacts f)
    {
        var (told, latest) = LabFollowUpState.ToldPatient(f);
        row["toldPatient"] = told;
        row["toldAt"] = latest?.OccurredAt;
        row["toldMethod"] = latest?.Method;
    }

    private static IEnumerable<(Guid Staff, DateTimeOffset At)> StaffOf(IEnumerable<LabFollowUpFacts> facts) =>
        facts.SelectMany(f => new[] { (f.InstructedBy, f.InstructedAt) }.Concat(f.Actions.Select(a => (a.RecordedBy, a.RecordedAt)))
            .Concat(new[] { f.Withdrawal, f.Unlinked, f.UnlinkAck }.OfType<LabFollowUpEvent>().Select(e => (e.By, e.At))));

    /// <summary>その日時にその操作をした職員の参照（氏名と、その時点の職種）。</summary>
    private delegate object StaffAt(Guid staff, DateTimeOffset at);

    /// <summary>
    /// 対応の読みの職員の参照（7.1。#950）：氏名に、指示・記録・取消などをした時点の職種（roles）を添える。職種を変えた後に今の職種を出すと、
    /// 「誰が連絡したか」を読み違える。いまの医療機関の職員でなければ氏名は null、職種は空。
    /// </summary>
    private static async Task<StaffAt> FollowUpStaffAsync(IStaffDirectory staff, IEnumerable<(Guid Staff, DateTimeOffset At)> uses, CancellationToken ct)
    {
        var distinct = uses.Distinct().ToList();
        var names = await staff.GetDisplayNamesAsync(distinct.Select(u => u.Staff).Distinct().Select(StaffId.From).ToList(), ct);
        var rolesAt = await staff.GetRolesAtAsync(distinct.Select(u => (StaffId.From(u.Staff), u.At)).ToList(), ct);
        var roles = distinct.Zip(rolesAt).ToDictionary(x => x.First, x => x.Second);
        return (id, at) => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var name) ? name : null, roles = roles[(id, at)] };
    }

    /// <summary>対応の記録の全件（誤記の印の付いた行は、印の理由・職員・日時と after_unlink つき）。誤記の印の行そのものは、打ち消した行の中に並べる。</summary>
    private static List<object> ActionsJson(LabFollowUpFacts f, StaffAt names, IEnumerable<LabFollowUpActionRow>? only = null)
    {
        var retractions = f.Actions.Where(a => a.EntryKind == "retraction" && a.RetractsActionId is not null).ToDictionary(a => a.RetractsActionId!.Value);
        return (only ?? f.Actions.Where(a => a.EntryKind != "retraction")).Select(a =>
        {
            var x = retractions.GetValueOrDefault(a.Id);
            return (object)new
            {
                actionId = a.Id,
                entryKind = a.EntryKind,
                occurredAt = a.OccurredAt,
                method = a.Method,
                result = a.Result,
                encounterId = a.EncounterId,
                note = a.Note,
                recordedBy = names(a.RecordedBy, a.RecordedAt),
                recordedAt = a.RecordedAt,
                retraction = x is null ? null : new { note = x.Note, recordedBy = names(x.RecordedBy, x.RecordedAt), recordedAt = x.RecordedAt, afterUnlink = x.AfterUnlink },
            };
        }).ToList();
    }

    // ---- 患者ごとの読み（6.9・7.2） ----

    private static bool InInclude(string state, string include) => include switch
    {
        "open" => LabFollowUpState.IsOpen(state),
        "closed" => !LabFollowUpState.IsOpen(state),
        _ => true,
    };

    private static async Task<IResult> PatientFollowUpsAsync(
        string patientId, string? include, string? accessReason, HttpContext context, LabResultStore store, IPatientDirectory patients, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        if (!PatientId.TryParse(patientId, out var patient) || !await patients.ExistsAsync(patient, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        include = string.IsNullOrEmpty(include) ? "all" : include;
        if (include is not ("all" or "open" or "closed"))
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["include"] = ["絞り込みの指定が正しくありません"] });
        }

        if (await OpenPatientAsync(context, patient, accessReason, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        var facts = await store.FollowUpFactsAsync(null, patient.Value, null, ct);
        var names = await FollowUpStaffAsync(staffDirectory, StaffOf(facts), ct);
        await unitOfWork.CommitAsync(ct);
        var open = facts.Where(f => LabFollowUpState.IsOpen(LabFollowUpState.Of(f))).ToList();
        return Results.Ok(new
        {
            patientId = patient.Value,
            openCount = open.Count,
            openExplainAtVisitCount = open.Count(f => f.Kind.Handling == "explain_at_visit"),
            reports = facts.Where(f => InInclude(LabFollowUpState.Of(f), include)).GroupBy(f => f.ReportId).Select(g => new
            {
                reportId = g.Key,
                collectedOn = Iso(g.First().CollectedOn),
                sourceName = g.First().SourceName,
                itemNames = g.First().ItemNames,
                followUps = g.Select(f => FollowUpJson(f, names)).ToList(),
            }).ToList(),
        });
    }

    /// <summary>患者の結果の表（確認メモ 7.1）の reports[] に足す、生きている結び付けの指示の要約（6.9。X.参照の「対応」）。値を持たない。</summary>
    /// <remarks>メモ・指示した医師・日時（14.2 の画面 R6）と、患者に伝えたか（14.2 の臨床安全 R5）を含む。職員の名前を引くので、呼ぶ側のトランザクションの中で呼ぶ。</remarks>
    private static async Task<ILookup<Guid, object>> FollowUpSummariesOfPatientAsync(LabResultStore store, IStaffDirectory staffDirectory, Guid patient, CancellationToken ct)
    {
        var facts = (await store.FollowUpFactsAsync(null, patient, null, ct)).Where(f => f.Unlinked is null).ToList();
        var names = await FollowUpStaffAsync(staffDirectory, facts.Select(f => (f.InstructedBy, f.InstructedAt)), ct);
        return facts.ToLookup(f => f.LinkId, f =>
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["followUpId"] = f.Id,
                ["code"] = f.Kind.Code,
                ["name"] = f.Kind.Name,
                ["handling"] = f.Kind.Handling,
                ["memo"] = f.Memo,
                ["instructedBy"] = names(f.InstructedBy, f.InstructedAt),
                ["instructedAt"] = f.InstructedAt,
                ["state"] = LabFollowUpState.Of(f),
                ["attemptCount"] = LabFollowUpState.LiveAttempts(f).Count,
                ["hasCorrectionMark"] = LabFollowUpState.CorrectionMark(f) is not null,
                ["hasBlockedCorrection"] = LabFollowUpState.BlockedMark(f) is not null,
                ["specimenDoubt"] = DoubtJson(LabFollowUpState.DoubtMark(f)),
            };
            AddTold(row, f);
            return (object)row;
        });
    }

    // ---- 詳細（7.4） ----

    private static async Task<IResult> FollowUpDetailAsync(
        string patientId, Guid followUpId, string? accessReason, HttpContext context, LabResultStore store, IStaffDirectory staffDirectory, IPatientAccessAudit access,
        IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var f = PatientId.TryParse(patientId, out var patient) ? await store.FollowUpAsync(followUpId, ct) : null;
        if (f is null || f.PatientId != patient.Value)
        {
            // 別の患者の指示を、開いている患者の画面に出さない（7.4）。
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (await OpenPatientAsync(context, patient, accessReason, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        var canReadValues = await staffDirectory.CanStaffPerformAsync(store.CurrentStaff, Operation.RecordHistoryRead, ct);
        var pairs = f.Unlinked is null && canReadValues && f.Correction is { ChangedItemNames.Count: > 0 }
            ? await store.FollowUpValuePairsAsync(f.ReportId, f.ReviewId, ct)
            : [];
        // 訂正の印の確かめ（6.6 の4）が送る resultIds の出どころ：報告の今の値の ID の全部（値は含めない）。値の並べ（pairs）は変わった項目だけなので、
        // 画面がそこから ID を作ると、一部の項目だけが訂正された報告で必ず 409 になる（PR #940 のコード M1・臨床安全 S1）。値の並べを返す職員にだけ返す。
        List<Guid> currentResultIds = pairs.Count == 0 ? [] : await store.CurrentResultIdsAsync(f.ReportId, ct);
        var names = await FollowUpStaffAsync(staffDirectory, StaffOf([f]), ct);
        await unitOfWork.CommitAsync(ct);

        var body = FollowUpJson(f, names);
        AddTold(body, f);
        body["actions"] = ActionsJson(f, names);
        body["correctionValuesWithheld"] = !canReadValues;
        body["correctionValues"] = pairs.Count == 0
            ? null
            : new
            {
                items = pairs.Select(p => new
                {
                    itemCode = p.ItemCode, itemName = p.ItemName, beforeResultId = p.BeforeResultId, beforeValue = p.BeforeValue, resultId = p.AfterResultId,
                    afterValue = p.AfterValue, unit = p.Unit, referenceText = p.ReferenceText, labFlag = p.LabFlag,
                }).ToList(),
                currentResultIds = currentResultIds.Order().ToList(),
            };
        return Results.Ok(body);
    }

    // ---- 一覧と件数（6.8・7.3・7.3a） ----

    private static Dictionary<string, object?> ListRow(Dictionary<string, object?> row)
    {
        row["kindName"] = row["name"];
        row.Remove("name");
        return row;
    }

    private static async Task<IResult> FollowUpListAsync(
        string? scope, string? include, int? limit, LabResultStore store, IPatientDirectory patients, IStaffDirectory staffDirectory, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, CancellationToken ct)
    {
        scope ??= "role";
        include ??= "open";
        var me = store.CurrentStaff;
        var roles = await MyRolesAsync(staffDirectory, me, ct);
        if (scope is not ("role" or "instructed" or "all") || include is not ("open" or "closed") || limit is < 1 or > 500
            || (scope == "instructed" && !roles.Contains("physician")))
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["scope"] = ["一覧の指定が正しくありません"] });
        }

        // 出す行と件数は SQL の側で決め、出す行の中身だけを読む（PR #940 のコード R2・R3）。取消の知らせは、開いているものの一覧にだけ付け、limit で切らない。
        // 同じ検体の疑いは1回だけ求め、並び・件数・行の注意に同じ表を使う（6.6b の4）。
        var doubts = await store.SpecimenDoubtsAsync(ct);
        var selected = await store.FollowUpPageAsync(scope, include == "open", limit ?? 200, roles, doubts, ct);
        var page = await store.FollowUpFactsAsync(selected.Ids, doubts, ct);
        var notices = include == "open" ? await store.FollowUpFactsAsync(await store.FollowUpUnlinkNoticeIdsAsync(scope, roles, ct), doubts, ct) : [];
        var banners = await patients.GetBannersAsync(page.Select(f => f.PatientId).Concat(notices.Select(n => n.PatientId)).Distinct().Select(PatientId.From).ToList(), ct);
        var names = await FollowUpStaffAsync(staffDirectory, StaffOf(page.Concat(notices)), ct);
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["totalCount"] = selected.Total,
            ["correctionMarkCount"] = selected.CorrectionMarks,
            ["blockedCorrectionCount"] = selected.BlockedCorrections,
            ["specimenDoubtCount"] = selected.SpecimenDoubts,
            ["unlinkNoticeCount"] = notices.Count,
            // 一覧の行の name・nameKana などは患者を見分ける組（受付一覧と同じ名前。HZ-010）。種類の名前は kindName にする（組を最後に重ねて、名前の重なりで患者の名前を消さない）
            ["items"] = page.Select(f => With(ListRow(FollowUpJson(f, names)), IdentitySet(banners, f.PatientId))).ToList(),
            ["unlinkNotices"] = notices.Select(f => With(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["followUpId"] = f.Id,
                ["reportId"] = f.ReportId,
                ["linkNo"] = f.LinkNo,
                ["collectedOn"] = Iso(f.CollectedOn),
                ["itemNames"] = f.ItemNames,
                ["code"] = f.Kind.Code,
                ["kindName"] = f.Kind.Name,
                ["assigneeRole"] = f.Kind.AssigneeRole,
                ["instructedBy"] = names(f.InstructedBy, f.InstructedAt),
                ["instructedAt"] = f.InstructedAt,
                ["state"] = LabFollowUpState.Of(f),
                ["contactedPatient"] = LabFollowUpState.ContactedPatient(f),
                ["recordsAtUnlink"] = ActionsJson(f, names, LabFollowUpState.RecordsAtUnlink(f)),
                ["unlinkedAt"] = f.Unlinked!.At,
                ["unlinkedBy"] = names(f.Unlinked.By, f.Unlinked.At),
                ["unlinkReason"] = f.Unlinked.Reason,
            }, IdentitySet(banners, f.PatientId))).ToList(),
        };

        // 一覧の読みは複数の患者を出すので件数と scope だけの監査。取消の知らせに出た前の患者ごとに閲覧の記録（7.3 の注）。
        recorder.Record(new AuditEvent(AuditAction.LabFollowUpsViewed, AuditOutcome.Succeeded));
        foreach (var patient in notices.Select(n => n.PatientId).Distinct())
        {
            recorder.Record(new AuditEvent(AuditAction.PatientViewed, AuditOutcome.Succeeded) { Patient = PatientId.From(patient) });
        }

        await unitOfWork.CommitAsync(ct);
        return Results.Ok(body);
    }

    private static async Task<IResult> FollowUpCountAsync(LabResultStore store, IStaffDirectory staffDirectory, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var me = store.CurrentStaff;
        var roles = await MyRolesAsync(staffDirectory, me, ct);
        var counts = await store.FollowUpCountsAsync(roles, await store.SpecimenDoubtsAsync(ct), ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            role = counts.Role,
            instructed = roles.Contains("physician") ? counts.Instructed : 0,
            all = counts.All,
            correctionMarks = counts.CorrectionMarks,
            blockedCorrections = counts.BlockedCorrections,
            unlinkNotices = counts.UnlinkNotices,
        });
    }
}
