using System.Globalization;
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

namespace Zero.Modules.Orders;

// 検査結果への対応の指示と記録の API（docs/specs/lab-result-followups.md 6・7節、#536、ADR-0057）。判定の順は確認と同じ（認証 → 操作の権限 → 対象の取得 → 入力 →
// 報告の勧告ロック → 冪等キー → 患者の照合 → 状態 → 業務の判断）。冪等キーは状態より先に見る（取消の後の送り直しも 200）。書き込みの 409 は中身を返さない。
// 値から種類を決めない・勧めない（REQ-605 の1・6）。値の並べは record.history.read を持つ職員にだけ返す（6.6 の8）。
internal static partial class LabResultsEndpoints
{

    private static void MapFollowUps(IEndpointRouteBuilder api)
    {
        api.MapGet("/lab-followup-kinds", FollowUpKindsAsync).RequireOperation(Operation.LabResultConfirmView);
        api.MapGet("/admin/lab-followup-kinds", AdminFollowUpKindsAsync).RequireOperation(Operation.SettingsRead);
        api.MapPost("/admin/lab-followup-kinds", CreateFollowUpKindAsync).RequireOperation(Operation.SettingsUpdate);
        api.MapPut("/admin/lab-followup-kinds/{kindId:guid}", UpdateFollowUpKindAsync).RequireOperation(Operation.SettingsUpdate);
        api.MapPost("/lab-reports/{reportId:guid}/follow-ups", InstructAsync).RequireOperation(Operation.LabResultConfirm);
        api.MapPost("/lab-followups/{followUpId:guid}/actions", RecordFollowUpActionAsync).RequireOperation(Operation.LabResultRespond);
        api.MapPost("/lab-followups/{followUpId:guid}/withdrawal", WithdrawFollowUpAsync).RequireOperation(Operation.LabResultConfirm);
        api.MapPost("/lab-followups/{followUpId:guid}/correction-acks", CorrectionAckAsync).RequireOperation(Operation.LabResultRespond);
        api.MapPost("/lab-followups/{followUpId:guid}/blocked-correction-acks", FollowUpBlockedAckAsync).RequireOperation(Operation.LabResultRespond);
        api.MapPost("/lab-followups/{followUpId:guid}/unlink-acks", FollowUpUnlinkAckAsync).RequireOperation(Operation.LabResultRespond);
        api.MapGet("/lab-followups", FollowUpListAsync).RequireOperation(Operation.LabResultRespondView);
        api.MapGet("/lab-followups/count", FollowUpCountAsync).RequireOperation(Operation.LabResultRespondView);
        api.MapGet("/patients/{patientId}/lab-followups", PatientFollowUpsAsync).RequireOperation(Operation.LabResultRespondView);
        api.MapGet("/patients/{patientId}/lab-followups/{followUpId:guid}", FollowUpDetailAsync).RequireOperation(Operation.LabResultRespondView);
    }

    // ---- 共通 ----

    private static AuditTarget FollowUpTarget(Guid followUpId) => new(AuditTargetType.LabFollowUp, AuditTargetId.From(followUpId));

    private static IResult RequestIdReused() => Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");

    /// <summary>
    /// 受診時に説明の完了の日時（occurred_at）を、受付の診療日と照らす（設計メモ 14.2 の臨床安全 R2。6.2 の7・6.4 の3）。
    /// 今より後は 400 occurred-in-future（DB の CHECK に当てて 500 にしない）。日本の日付が受付の診療日と違えば 400 occurred-not-on-visit-day
    /// （「どの受診で説明したか」の記録が受付と食い違わないため）。日時を省いた指示の口は、DB の now() を入れるので照らさない。
    /// </summary>
    private static IResult? VisitTimeRefused(DateTimeOffset occurredAt, DateOnly serviceDate, DateTimeOffset now)
    {
        if (occurredAt > now)
        {
            return BadRequest("occurred-in-future", "日時が今より後になっています");
        }

        return LabFollowUpRules.IsOnVisitDay(occurredAt, serviceDate)
            ? null
            : BadRequest("occurred-not-on-visit-day", "説明した日時が、この受付の診療日ではありません");
    }

    /// <summary>開いていない指示への書き込みの 409（6.3 の4。状態で符号を分ける）。</summary>
    private static IResult NotOpen(string state) => state switch
    {
        LabFollowUpState.Completed => Conflict("lab-followup-completed", "この対応は対応済みです。読み直してください"),
        LabFollowUpState.Withdrawn => Conflict("lab-followup-withdrawn", "この対応の指示は取り下げられています。読み直してください"),
        _ => Conflict("lab-followup-stopped", "この結果の結び付けが取り消されたため、対応は中止されています。読み直してください"),
    };

    /// <summary>同じ検体の疑いを医師がまだ確かめていない間の、対応済みの止め（6.4 の7a・6.2 の7。#1169）。取り消された報告のことは返さない。</summary>
    private static IResult SpecimenDoubtRefused() =>
        Conflict("lab-followup-specimen-doubt", "同じ検体かもしれない別の結果の取消を、医師がまだ確かめていません。医師が確かめたと記録するまで、対応済みにできません");

    /// <summary>職員の職種（担当かどうかの判定。6.6 の4・6.6a の5・6.7）。いまの医療機関の、対応の記録の操作を持つ職員の一覧から引く。</summary>
    private static async Task<IReadOnlySet<string>> MyRolesAsync(IStaffDirectory staffDirectory, StaffId me, CancellationToken ct) =>
        (await staffDirectory.ListStaffWithOperationAsync(Operation.LabResultRespond, ct)).FirstOrDefault(s => s.StaffId == me)?.Roles.ToHashSet(StringComparer.Ordinal)
        ?? new HashSet<string>(StringComparer.Ordinal);

    /// <summary>担当の職種か医師か（6.6a の5・6.7）。</summary>
    private static bool IsAssigneeOrPhysician(IReadOnlySet<string> roles, LabFollowUpFacts f) => LabFollowUpRules.IsAssigneeOrPhysician(roles, f.Kind.AssigneeRole);

    /// <summary>拒否（403）を、開いていたトランザクションを取り消した後の新しいトランザクションで、拒否の記録と監査（denied）に残す（8節）。</summary>
    private static async Task<IResult> FollowUpForbiddenAsync(IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, AuditAction action,
        LabFollowUpFacts f, string type, string title)
    {
        using (var timeout = new CancellationTokenSource(DenialRecordTimeout))
        {
            await unitOfWork.RollbackAsync(timeout.Token);
            await unitOfWork.BeginAsync(timeout.Token);
            await denials.RecordAsync("order.lab_followup_" + type.Replace('-', '_'), timeout.Token);
            recorder.Record(new AuditEvent(action, AuditOutcome.Denied) { Patient = PatientId.From(f.PatientId), Target = FollowUpTarget(f.Id) });
            await unitOfWork.CommitAsync(timeout.Token);
        }

        return Problem(StatusCodes.Status403Forbidden, type, title);
    }

    /// <summary>職員が手で入れる文字（メモ・記録のメモ・確かめのメモ）：1〜500文字、空白だけでない、改行・タブのほかの制御文字なし。null は「なし」。</summary>
    private static string? ReadFollowUpText(RequestBody input, string name, string message, bool required)
    {
        var text = input.String(name, message);
        if (text is null)
        {
            if (required)
            {
                input.Errors[name] = [message];
            }

            return null;
        }

        if (!LabFollowUpRules.IsValidText(text))
        {
            input.Errors[name] = [message];
            return null;
        }

        return text;
    }

    private static DateTimeOffset? ReadInstant(RequestBody input, string name, string message)
    {
        var text = input.String(name, message);
        if (text is null)
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) || !text.Contains('T', StringComparison.Ordinal))
        {
            input.Errors[name] = [message];
            return null;
        }

        // DB は時刻をマイクロ秒で持つので、冪等キーの比べと保存を同じ値にそろえる（100ナノ秒の端を落とす）。
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % 10), TimeSpan.Zero);
    }

    private static HashSet<Guid>? ReadIdSet(RequestBody input, string name, string message)
    {
        var set = new HashSet<Guid>();
        if (input.Element(name) is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() is > 0 and <= 200)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id) || !set.Add(id))
                {
                    input.Errors[name] = [message];
                    return null;
                }
            }

            return set;
        }

        input.Errors[name] = [message];
        return null;
    }

    private static PatientId ReadPatient(RequestBody input)
    {
        if (!PatientId.TryParse(input.String("patientId", "患者の指定が正しくありません"), out var patient))
        {
            input.Errors["patientId"] = ["患者の指定が正しくありません"];
        }

        return patient;
    }

    // ---- 種類（5.1・7.5） ----

    private static object KindJson(LabFollowUpKindRow k) => new
    {
        kindId = k.Id,
        code = k.Code,
        name = k.Name,
        handling = k.Handling,
        assigneeRole = k.AssigneeRole,
    };

    /// <summary>医師が選ぶ種類（使っているものを display_order の順に。値・検査会社の印で並べず、既定を置かない。6.2 の注）。</summary>
    private static async Task<IResult> FollowUpKindsAsync(LabResultStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var kinds = await store.FollowUpKindsAsync(activeOnly: true, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { items = kinds.Select(KindJson).ToList() });
    }

    private static async Task<IResult> AdminFollowUpKindsAsync(LabResultStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var kinds = await store.FollowUpKindsAsync(activeOnly: false, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            items = kinds.Select(k => new
            {
                kindId = k.Id, code = k.Code, name = k.Name, handling = k.Handling, assigneeRole = k.AssigneeRole, active = k.Active, displayOrder = k.DisplayOrder,
            }).ToList(),
        });
    }

    private static string? ReadKindName(RequestBody input)
    {
        const string message = "種類の名前を30文字以内で入れてください";
        var name = input.String("name", message);
        if (name is null || !LabFollowUpRules.IsValidKindName(name))
        {
            input.Errors["name"] = [message];
            return null;
        }

        return name;
    }

    private static short ReadDisplayOrder(RequestBody input)
    {
        if (input.Element("displayOrder") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt16(out var order) && order >= 1)
        {
            return order;
        }

        input.Errors["displayOrder"] = ["並びの指定が正しくありません"];
        return 0;
    }

    private static async Task<IResult> CreateFollowUpKindAsync(JsonElement body, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "requestId", "code", "name", "handling", "assigneeRole", "active", "displayOrder");
        _ = input.String("requestId", "要求の識別子が正しくありません");
        var code = input.String("code", "種類の符号は英小文字で始まる英小文字・数字・下線の2〜32文字です");
        if (code is null || !LabFollowUpRules.IsValidKindCode(code))
        {
            input.Errors["code"] = ["種類の符号は英小文字で始まる英小文字・数字・下線の2〜32文字です"];
        }

        var name = ReadKindName(input);
        var handling = input.String("handling", "扱いの指定が正しくありません");
        if (handling is not ("contact" or "explain_at_visit"))
        {
            input.Errors["handling"] = ["扱いの指定が正しくありません"];
        }

        var role = input.String("assigneeRole", "担当の職種の指定が正しくありません");
        if (role is null || !LabFollowUpRules.IsValidAssigneeRole(role, handling))
        {
            input.Errors["assigneeRole"] = ["担当の職種の指定が正しくありません（受診時に説明は医師の担当）"];
        }

        var active = ReadActive(input);
        var order = ReadDisplayOrder(input);
        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        if (await store.FollowUpKindCodeTakenAsync(code!, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-followup-kind-code-taken", "同じ符号の種類が登録されています");
        }

        var kind = new LabFollowUpKindRow(Guid.NewGuid(), code!, name!, handling!, role!, active, order);
        try
        {
            await store.InsertFollowUpKindAsync(kind, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-followup-kind-code-taken", "同じ符号の種類が登録されています");
        }

        recorder.Record(new AuditEvent(AuditAction.LabFollowUpKindCreated, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.LabFollowUpKind, AuditTargetId.From(kind.Id)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { kindId = kind.Id, code, name, handling, assigneeRole = role, active, displayOrder = order }, statusCode: StatusCodes.Status201Created);
    }

    /// <summary>画面が直し始めたときに見た値（name・active・displayOrder）。省くと黙った上書きが戻るので必須（7.5。#1670）。</summary>
    private static (string Name, bool Active, short DisplayOrder)? ReadExpectedKind(RequestBody input)
    {
        const string message = "変える前の値の指定が正しくありません";
        if (input.Element("expected") is { } element)
        {
            var expected = RequestBody.Read(element, "name", "active", "displayOrder");
            var name = expected.String("name", message);
            if (expected.Errors.Count == 0 && name is not null
                && expected.Element("active") is { ValueKind: JsonValueKind.True or JsonValueKind.False } active
                && expected.Element("displayOrder") is { ValueKind: JsonValueKind.Number } number && number.TryGetInt16(out var order))
            {
                return (name, active.GetBoolean(), order);
            }
        }

        input.Errors["expected"] = [message];
        return null;
    }

    /// <summary>
    /// 名前・active・並びだけを変える（符号・扱い・担当の職種は変えない。知らない項目は 400。5.1）。
    /// 行のロックの中で今の値を <c>expected</c> と比べ、違えば何も変えずに 409（別の職員の変更を黙って上書きしない。#1670）。
    /// </summary>
    private static async Task<IResult> UpdateFollowUpKindAsync(Guid kindId, JsonElement body, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var kind = await store.FollowUpKindAsync(kindId, forUpdate: true, ct);
        if (kind is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "name", "active", "displayOrder", "expected");
        _ = input.String("requestId", "要求の識別子が正しくありません");
        var name = ReadKindName(input);
        var active = ReadActive(input);
        var order = ReadDisplayOrder(input);
        var expected = ReadExpectedKind(input);
        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        if (expected != (kind.Name, kind.Active, kind.DisplayOrder))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-followup-kind-changed", "この種類は、開いた後に変更されています。読み直してください");
        }

        await store.UpdateFollowUpKindAsync(kindId, name!, active, order, ct);
        recorder.Record(new AuditEvent(AuditAction.LabFollowUpKindUpdated, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.LabFollowUpKind, AuditTargetId.From(kindId)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { kindId, code = kind.Code, name, handling = kind.Handling, assigneeRole = kind.AssigneeRole, active, displayOrder = order });
    }

    // ---- 指示（6.2） ----

    private static async Task<IResult> InstructAsync(
        Guid reportId, JsonElement body, LabResultStore store, IEncounterProgress progress, IEncounterDirectory encounters, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct)
    {
        // 1. 報告を読む（見えなければ 404）。入力の形を確かめる。
        var report = await store.ReportAsync(reportId, ct);
        if (report is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "linkNo", "reviewId", "resultIds", "kindId", "memo", "encounterId", "completeAtVisit", "occurredAt", "note");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patient = ReadPatient(input);
        var linkNo = input.Element("linkNo") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt16(out var no) && no >= 0 ? no : (short)-1;
        if (linkNo < 0)
        {
            input.Errors["linkNo"] = ["結び付けの番号の指定が正しくありません"];
        }

        var reviewId = ReadGuid(input, "reviewId", "確認の指定が正しくありません");
        var resultIds = ReadIdSet(input, "resultIds", "表示した値の指定が正しくありません");
        var kindId = ReadGuid(input, "kindId", "対応の種類を選んでください");
        var memo = ReadFollowUpText(input, "memo", "メモは500文字以内で入れてください", required: false);
        Guid? encounterId = null;
        if (input.Has("encounterId"))
        {
            encounterId = ReadGuid(input, "encounterId", "受付の指定が正しくありません");
        }

        var completeAtVisit = input.Element("completeAtVisit") is { ValueKind: JsonValueKind.True };
        if (input.Element("completeAtVisit") is { ValueKind: not (JsonValueKind.True or JsonValueKind.False) })
        {
            input.Errors["completeAtVisit"] = ["受診時に説明の指定が正しくありません"];
        }

        var occurredAt = ReadInstant(input, "occurredAt", "説明した日時の指定が正しくありません");
        var note = ReadFollowUpText(input, "note", "記録のメモは500文字以内で入れてください", required: false);
        if (!completeAtVisit && (occurredAt is not null || note is not null))
        {
            input.Errors["completeAtVisit"] = ["説明した日時・メモは、受診時に説明として記録するときだけ入れます"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        // 受付をロックする（受付 → 報告の順。ADR-0023 の決定5）。見えなければ 404。
        LockedEncounter? locked = null;
        if (encounterId is { } e)
        {
            locked = await progress.LockAsync(EncounterId.From(e), ct);
            if (locked is null)
            {
                await unitOfWork.RollbackAsync(ct);
                return NotFoundResults.NotFound();
            }
        }

        await store.LockReportAsync(report.Id, ct);
        var links = await store.LinksOfReportAsync(report.Id, ct);

        // 2. 冪等キー（状態の確かめより先）。
        if (await store.FollowUpByRequestAsync(requestId, ct) is { } previousRef)
        {
            var previous = (await store.FollowUpAsync(previousRef.Id, ct))!;
            var previousCompletion = previous.Actions.FirstOrDefault(a => a.EntryKind == "completion" && a.Method == "explained_at_visit" && a.RecordedBy == previous.InstructedBy
                && a.RequestId == previous.RequestId);
            var same = previous.ReportId == report.Id && previous.PatientId == patient.Value && previous.LinkNo == linkNo && previous.ReviewId == reviewId
                && previous.Kind.Id == kindId && previous.Memo == memo && (previousCompletion is not null) == completeAtVisit
                && (!completeAtVisit || previousCompletion!.EncounterId == encounterId);
            await unitOfWork.RollbackAsync(ct);
            return same ? Results.Ok(InstructedJson(previous)) : RequestIdReused();
        }

        // 3. 生きている結び付けと、画面が出した結び付けの番号。
        var unlinked = (await store.UnlinksOfReportAsync(report.Id, ct)).Select(u => u.LinkId).ToHashSet();
        var live = links.FirstOrDefault(l => !unlinked.Contains(l.Id));
        if (live is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-report-not-linked", "この検査結果は、患者に結び付いていません。開き直してください");
        }

        if (live.LinkNo != linkNo)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-report-link-conflict", "この検査結果の結び付けが変わりました。開き直してください");
        }

        // 4. 【患者の照合】画面の患者・受付の患者が、結び付けの患者か。取消した受付には記録しない。
        if (live.PatientId != patient.Value || (locked is not null && locked.PatientId.Value != live.PatientId))
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabFollowUpInstructed, PatientId.From(live.PatientId), report.Id);
        }

        if (locked is { Status: EncounterStatus.Cancelled })
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "この受付は取り消されています");
        }

        // 種類（見えない・使っていないものは 400）。受診時に説明は扱いが explain_at_visit の種類と受付が要る（6.2 の6）。
        var kind = await store.FollowUpKindAsync(kindId, forUpdate: false, ct);
        if (kind is not { Active: true })
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("followup-kind-invalid", "選んだ対応の種類は使えません。種類を選び直してください");
        }

        if (completeAtVisit && kind.Handling != "explain_at_visit")
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("complete-at-visit-not-allowed", "この種類は、受診時に説明として記録できません");
        }

        if (completeAtVisit && locked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("encounter-required", "受診時に説明として記録するには、診察中の受付から記録してください");
        }

        // 5. 確認済みの報告だけに、画面が出していた今の値と今の確認で指示する。同じ結び付け・同じ種類の開いた指示は1つ。
        var reviewState = (await store.LiveReportSummariesAsync(null, report.Id, ct)).Single().ReviewState;
        if (reviewState != "reviewed")
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-report-not-reviewed", "この検査結果は、医師の確認がまだです。先に確認してください");
        }

        var current = await store.CurrentResultIdsAsync(report.Id, ct);
        var basis = (await store.ReviewsOfReportAsync(report.Id, ct)).FirstOrDefault(w => w.Id == reviewId && w.LinkId == live.Id);
        if (!resultIds!.SetEquals(current) || basis is null || !current.All(basis.ResultIds.Contains))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-report-changed-since-view", "表示した後に、この検査結果が訂正されました。読み直してください");
        }

        var existing = await store.FollowUpFactsAsync(null, null, report.Id, ct);
        if (existing.Any(x => x.LinkId == live.Id && x.Kind.Id == kind.Id && LabFollowUpState.IsOpen(LabFollowUpState.Of(x))))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-followup-already-open", "同じ種類の対応が、まだ開いています");
        }

        // 7. 受診時に説明：今日の受付で、取り込めていない訂正の印と、医師がまだ確かめていない同じ検体の疑いがないこと（6.4 の7・7a と同じ止め）。
        if (completeAtVisit)
        {
            var encounter = await encounters.GetAsync(EncounterId.From(encounterId!.Value), ct) ?? throw new InvalidOperationException("ロックした受付が読めません。");
            if (encounter.ServiceDate != await store.ImportDateAsync(ct))
            {
                await unitOfWork.RollbackAsync(ct);
                return Conflict("encounter-not-today", "受診時に説明は、今日の受付で記録してください");
            }

            if (occurredAt is { } at && VisitTimeRefused(at, encounter.ServiceDate, await store.NowAsync(ct)) is { } badTime)
            {
                await unitOfWork.RollbackAsync(ct);
                return badTime;
            }

            if (await store.BlockedOfReportAsync(report.Id, ct) is not null)
            {
                var rejections = await store.BlockedCorrectionsOfReportAsync(report.Id, ct);
                await unitOfWork.RollbackAsync(ct);
                return rejections.Any(x => x.Reason == "identity-changed")
                    ? Conflict("lab-followup-identity-suspect", "検体の取り違えの疑いがあります。この結果を伝えないでください")
                    : Conflict("lab-followup-blocked-correction-unacknowledged", "取り込めていない訂正があります。先に指示だけを出し、確かめてから対応済みにしてください");
            }

            if ((await store.SpecimenDoubtsAsync([live.Id], ct)).Of(live.Id) == LabFollowUpDoubt.Unconfirmed)
            {
                await unitOfWork.RollbackAsync(ct);
                return SpecimenDoubtRefused();
            }
        }

        // 8. 指示の行（と受診時に説明の完了の行）を足す。
        var id = Guid.NewGuid();
        try
        {
            await store.InsertFollowUpAsync(id, live, reviewId, kind.Id, memo, requestId, ct);
            if (completeAtVisit)
            {
                await store.InsertFollowUpActionAsync(new LabFollowUpActionRow(Guid.NewGuid(), id, live.PatientId, "completion", occurredAt, "explained_at_visit", null,
                    encounterId, note, null, null, store.CurrentStaff.Value, default, requestId), ct);
            }
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            return RequestIdReused();
        }
        catch (PostgresException ex) when (ex.SqlState == OrdersModule.LabFollowUpGuardSqlState)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-followup-already-open", "同じ種類の対応が、まだ開いています");
        }

        recorder.Record(new AuditEvent(AuditAction.LabFollowUpInstructed, AuditOutcome.Succeeded) { Patient = patient, Target = FollowUpTarget(id) });
        if (completeAtVisit)
        {
            recorder.Record(new AuditEvent(AuditAction.LabFollowUpCompleted, AuditOutcome.Succeeded) { Patient = patient, Target = FollowUpTarget(id) });
        }

        var saved = (await store.FollowUpAsync(id, ct))!;
        await unitOfWork.CommitAsync(ct);
        return Results.Json(InstructedJson(saved), statusCode: StatusCodes.Status201Created);
    }

    private static object InstructedJson(LabFollowUpFacts f)
    {
        var completion = LabFollowUpState.LiveCompletion(f);
        return new
        {
            followUpId = f.Id,
            patientId = f.PatientId,
            state = LabFollowUpState.Of(f),
            instructedBy = f.InstructedBy,
            instructedAt = f.InstructedAt,
            completion = completion is null ? null : new { occurredAt = completion.OccurredAt, method = completion.Method, encounterId = completion.EncounterId },
        };
    }

    // ---- 対応の記録（6.3・6.4・6.5） ----

    private static async Task<IResult> RecordFollowUpActionAsync(
        Guid followUpId, JsonElement body, LabResultStore store, IEncounterProgress progress, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        if (await store.FollowUpReportAsync(followUpId, ct) is not { } reportId)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "entryKind", "occurredAt", "method", "result", "note", "encounterId", "retractsActionId");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patient = ReadPatient(input);
        var entryKind = input.String("entryKind", "記録の種類の指定が正しくありません");
        var occurredAt = ReadInstant(input, "occurredAt", "日時の指定が正しくありません");
        var method = input.String("method", "方法の指定が正しくありません");
        var result = input.String("result", "結果の指定が正しくありません");
        var note = ReadFollowUpText(input, "note", "メモ・理由は500文字以内で入れてください", required: entryKind == "retraction");
        Guid? encounterId = input.Has("encounterId") ? ReadGuid(input, "encounterId", "受付の指定が正しくありません") : null;
        Guid? retracts = input.Has("retractsActionId") ? ReadGuid(input, "retractsActionId", "打ち消す記録の指定が正しくありません") : null;
        switch (entryKind)
        {
            case "attempt":
                if (occurredAt is null || method is null || !LabFollowUpRules.Methods.Contains(method) || method == "explained_at_visit" || result is null
                    || !LabFollowUpRules.Results.Contains(result) || encounterId is not null || retracts is not null || ((method == "other" || result == "other") && note is null))
                {
                    input.Errors["entryKind"] = ["連絡の試みには、日時・方法・結果が要ります（その他はメモも）"];
                }

                break;
            case "completion":
                if (occurredAt is null || method is null || !LabFollowUpRules.Methods.Contains(method) || result is not null || retracts is not null
                    || (method == "explained_at_visit") != (encounterId is not null) || (method == "other" && note is null))
                {
                    input.Errors["entryKind"] = ["対応済みには、日時・方法が要ります（受診時に説明は受付、その他はメモも）"];
                }

                break;
            case "retraction":
                if (retracts is null || occurredAt is not null || method is not null || result is not null || encounterId is not null)
                {
                    input.Errors["entryKind"] = ["誤記の印には、打ち消す記録と理由が要ります"];
                }

                break;
            default:
                input.Errors["entryKind"] = ["記録の種類の指定が正しくありません"];
                break;
        }

        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        var me = store.CurrentStaff;
        var explained = entryKind == "completion" && method == "explained_at_visit";
        // 受診時に説明の完了は医師だけ（7.0）。拒んだことを、拒否の記録と監査（denied）に残す（8節。#1026）。
        if (explained && !await staffDirectory.CanStaffPerformAsync(me, Operation.LabResultConfirm, ct))
        {
            var refusedOn = (await store.FollowUpAsync(followUpId, ct))!;
            return await FollowUpForbiddenAsync(unitOfWork, denials, recorder, AuditAction.LabFollowUpCompleted, refusedOn, "forbidden", "受診時に説明の記録は医師だけができます");
        }

        LockedEncounter? locked = null;
        if (explained)
        {
            locked = await progress.LockAsync(EncounterId.From(encounterId!.Value), ct);
            if (locked is null)
            {
                await unitOfWork.RollbackAsync(ct);
                return NotFoundResults.NotFound();
            }
        }

        await store.LockReportAsync(reportId, ct);
        var f = (await store.FollowUpAsync(followUpId, ct))!;

        // 冪等キー（状態より先）。
        if (await store.ActionByRequestAsync(requestId, ct) is { } previous)
        {
            var same = previous.FollowUpId == f.Id && previous.PatientId == patient.Value && previous.EntryKind == entryKind && previous.Method == method
                && previous.Result == result && previous.Note == note && previous.EncounterId == encounterId && previous.RetractsActionId == retracts
                && previous.OccurredAt?.UtcTicks == occurredAt?.UtcTicks;
            await unitOfWork.RollbackAsync(ct);
            return same ? Results.Ok(ActionJson(f, previous.Id)) : RequestIdReused();
        }

        // 【患者の照合】
        var auditAction = entryKind switch
        {
            "completion" => AuditAction.LabFollowUpCompleted,
            "retraction" => AuditAction.LabFollowUpActionRetracted,
            _ => AuditAction.LabFollowUpActionRecorded,
        };
        if (f.PatientId != patient.Value || (locked is not null && locked.PatientId.Value != f.PatientId))
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, auditAction, PatientId.From(f.PatientId), f.ReportId);
        }

        var row = entryKind == "retraction"
            ? await RetractionRowAsync(f, retracts!.Value, note!, requestId, me, staffDirectory, ct)
            : await AttemptOrCompletionRowAsync(f, entryKind!, occurredAt!.Value, method!, result, note, encounterId, locked, requestId, store, encounters, ct);
        if (row.ForbiddenTitle is { } forbidden)
        {
            // 受診時に説明の完了に付ける誤記の印は医師だけ（6.5）。完了と同じく、拒んだことを残す（8節。#1026）。
            return await FollowUpForbiddenAsync(unitOfWork, denials, recorder, auditAction, f, "forbidden", forbidden);
        }

        if (row.Refused is { } refused)
        {
            await unitOfWork.RollbackAsync(ct);
            return refused;
        }

        await store.InsertFollowUpActionAsync(row.Row!, ct);
        recorder.Record(new AuditEvent(auditAction, AuditOutcome.Succeeded) { Patient = patient, Target = FollowUpTarget(f.Id) });
        var saved = (await store.FollowUpAsync(f.Id, ct))!;
        await unitOfWork.CommitAsync(ct);
        return Results.Json(ActionJson(saved, row.Row!.Id), statusCode: StatusCodes.Status201Created);
    }

    private static object ActionJson(LabFollowUpFacts f, Guid actionId) => new
    {
        actionId,
        followUpId = f.Id,
        state = LabFollowUpState.Of(f),
        attemptCount = LabFollowUpState.LiveAttempts(f).Count,
    };

    /// <summary>書く行か、断る応答。職種による拒否（403）は、呼ぶ側が拒否の記録と監査に残すので、文だけを返す。</summary>
    private sealed record ActionDecision(LabFollowUpActionRow? Row, IResult? Refused, string? ForbiddenTitle = null);

    private static async Task<ActionDecision> RetractionRowAsync(LabFollowUpFacts f, Guid retracts, string note, Guid requestId, StaffId me, IStaffDirectory staffDirectory,
        CancellationToken ct)
    {
        var target = f.Actions.FirstOrDefault(a => a.Id == retracts);
        if (target is null)
        {
            return new(null, NotFoundResults.NotFound());
        }

        if (target.EntryKind == "retraction")
        {
            return new(null, Problem(StatusCodes.Status422UnprocessableEntity, "not-an-action", "誤記の印には印を付けられません。同じ内容を記録し直してください"));
        }

        if (f.Actions.Any(a => a.RetractsActionId == retracts))
        {
            return new(null, Conflict("already-retracted", "この記録には既に誤記の印があります。読み直してください"));
        }

        if (target is { EntryKind: "completion", Method: "explained_at_visit" } && !await staffDirectory.CanStaffPerformAsync(me, Operation.LabResultConfirm, ct))
        {
            return new(null, null, ForbiddenTitle: "受診時に説明の記録の誤記の印は医師だけが付けられます");
        }

        return new(new LabFollowUpActionRow(Guid.NewGuid(), f.Id, f.PatientId, "retraction", null, null, null, null, note, retracts, f.Unlinked is not null, me.Value,
            default, requestId), null);
    }

    private static async Task<ActionDecision> AttemptOrCompletionRowAsync(LabFollowUpFacts f, string entryKind, DateTimeOffset occurredAt, string method, string? result,
        string? note, Guid? encounterId, LockedEncounter? locked, Guid requestId, LabResultStore store, IEncounterDirectory encounters, CancellationToken ct)
    {
        if (locked is not null)
        {
            if (locked.Status == EncounterStatus.Cancelled)
            {
                return new(null, Conflict("encounter-cancelled", "この受付は取り消されています"));
            }

            var encounter = await encounters.GetAsync(locked.EncounterId, ct) ?? throw new InvalidOperationException("ロックした受付が読めません。");
            if (encounter.ServiceDate != await store.ImportDateAsync(ct))
            {
                return new(null, Conflict("encounter-not-today", "受診時に説明は、今日の受付で記録してください"));
            }

            if (VisitTimeRefused(occurredAt, encounter.ServiceDate, await store.NowAsync(ct)) is { } badTime)
            {
                return new(null, badTime);
            }
        }

        // 状態が開いていなければ 409（6.3 の4）。
        var state = LabFollowUpState.Of(f);
        if (!LabFollowUpState.IsOpen(state))
        {
            return new(null, NotOpen(state));
        }

        // 日時：今より後・指示の1日前より前は 400（5.3）。
        var now = await store.NowAsync(ct);
        if (occurredAt > now)
        {
            return new(null, BadRequest("occurred-in-future", "日時が今より後になっています"));
        }

        if (LabFollowUpRules.IsBeforeInstruction(occurredAt, f.InstructedAt))
        {
            return new(null, BadRequest("occurred-before-instruction", "日時が指示より前になっています"));
        }

        if (entryKind == "completion")
        {
            // 5〜7a（6.4）。連絡の試みは止めない（6.4 の注）。
            if (LabFollowUpState.CorrectionMark(f) is not null)
            {
                return new(null, Conflict("lab-followup-correction-unacknowledged", "結果が訂正されました。訂正後の値を見たと記録してから対応済みにしてください"));
            }

            if (f.ReportReviewState != "reviewed")
            {
                return new(null, Conflict("lab-report-not-reviewed", "医師が訂正後の値をまだ確認していません。確認し直すまで対応済みにできません"));
            }

            if (LabFollowUpState.BlockedMark(f) is { } blocked)
            {
                if (blocked.IdentitySuspect)
                {
                    return new(null, Conflict("lab-followup-identity-suspect", "検体の取り違えの疑いがあります。この結果を伝えないでください"));
                }

                if (!blocked.Acknowledged)
                {
                    return new(null, Conflict("lab-followup-blocked-correction-unacknowledged", "取り込めていない訂正があります。確かめてから対応済みにしてください"));
                }
            }

            if (LabFollowUpState.DoubtMark(f) == LabFollowUpDoubt.Unconfirmed)
            {
                return new(null, SpecimenDoubtRefused());
            }
        }

        return new(new LabFollowUpActionRow(Guid.NewGuid(), f.Id, f.PatientId, entryKind, occurredAt, method, result, encounterId, note, null, null,
            store.CurrentStaff.Value, default, requestId), null);
    }

    // ---- 取り下げ（6.5） ----

    private static async Task<IResult> WithdrawFollowUpAsync(
        Guid followUpId, JsonElement body, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        if (await store.FollowUpReportAsync(followUpId, ct) is not { } reportId)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "reason");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patient = ReadPatient(input);
        var reason = ReadFollowUpText(input, "reason", "取り下げる理由を500文字以内で入れてください", required: true);
        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        await store.LockReportAsync(reportId, ct);
        var f = (await store.FollowUpAsync(followUpId, ct))!;
        if (await store.WithdrawalByRequestAsync(requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            return previous.FollowUpId == f.Id && previous.PatientId == patient.Value && previous.Reason == reason
                ? Results.Ok(new { followUpId = f.Id, state = LabFollowUpState.Of(f), withdrawnAt = previous.At })
                : RequestIdReused();
        }

        if (f.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabFollowUpWithdrawn, PatientId.From(f.PatientId), f.ReportId);
        }

        var state = LabFollowUpState.Of(f);
        if (!LabFollowUpState.IsOpen(state))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotOpen(state);
        }

        await store.InsertWithdrawalAsync(f.Id, f.PatientId, reason!, requestId, ct);
        recorder.Record(new AuditEvent(AuditAction.LabFollowUpWithdrawn, AuditOutcome.Succeeded) { Patient = patient, Target = FollowUpTarget(f.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { followUpId = f.Id, state = LabFollowUpState.Withdrawn }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 訂正の印の確かめ（6.6 の4） ----

    private static async Task<IResult> CorrectionAckAsync(
        Guid followUpId, JsonElement body, LabResultStore store, IStaffDirectory staffDirectory, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct)
    {
        if (await store.FollowUpReportAsync(followUpId, ct) is not { } reportId)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "correctionId", "resultIds");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patient = ReadPatient(input);
        var correctionId = ReadGuid(input, "correctionId", "訂正の指定が正しくありません");
        var resultIds = ReadIdSet(input, "resultIds", "表示した値の指定が正しくありません");
        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        await store.LockReportAsync(reportId, ct);
        var f = (await store.FollowUpAsync(followUpId, ct))!;
        if (await store.CorrectionAckByRequestAsync(requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            return previous.FollowUpId == f.Id && previous.CorrectionId == correctionId && previous.PatientId == patient.Value
                ? Results.Ok(new { followUpId = f.Id, correctionId })
                : RequestIdReused();
        }

        if (f.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabFollowUpCorrectionAcked, PatientId.From(f.PatientId), f.ReportId);
        }

        if (f.Unlinked is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-followup-link-unlinked", "この結果の結び付けは取り消されています。読み直してください");
        }

        // 値を読めない職員（医事職員）は、担当かどうかに関わらず確かめられない（6.6 の8）。値を読めるが担当でない職員は not-assignee。
        var me = store.CurrentStaff;
        if (!await staffDirectory.CanStaffPerformAsync(me, Operation.RecordHistoryRead, ct))
        {
            return await FollowUpForbiddenAsync(unitOfWork, denials, recorder, AuditAction.LabFollowUpCorrectionAcked, f, "cannot-read-values",
                "訂正後の値は、医事職員の画面には出ません。看護師か医師に、訂正後の値を見たと記録するよう頼んでください");
        }

        var roles = await MyRolesAsync(staffDirectory, me, ct);
        if (!LabFollowUpRules.MayAckCorrection(roles, f.Kind.AssigneeRole))
        {
            return await FollowUpForbiddenAsync(unitOfWork, denials, recorder, AuditAction.LabFollowUpCorrectionAcked, f, "not-assignee",
                "この対応の担当の職種か医師だけが記録できます");
        }

        var current = await store.CurrentResultIdsAsync(f.ReportId, ct);
        if (f.Correction?.CorrectionId != correctionId || !resultIds!.SetEquals(current))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-report-changed-since-view", "表示した後に、この検査結果が訂正されました。読み直してください");
        }

        if (await store.CorrectionAckedAsync(f.Id, correctionId, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { followUpId = f.Id, correctionId });
        }

        await store.InsertCorrectionAckAsync(f, correctionId, requestId, ct);
        recorder.Record(new AuditEvent(AuditAction.LabFollowUpCorrectionAcked, AuditOutcome.Succeeded) { Patient = patient, Target = FollowUpTarget(f.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { followUpId = f.Id, correctionId }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 取り込めていない訂正の確かめ（6.6a の5） ----

    private static async Task<IResult> FollowUpBlockedAckAsync(
        Guid followUpId, JsonElement body, LabResultStore store, IStaffDirectory staffDirectory, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct)
    {
        if (await store.FollowUpReportAsync(followUpId, ct) is not { } reportId)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "rejectionId");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patient = ReadPatient(input);
        var rejectionId = ReadGuid(input, "rejectionId", "取り込めていない訂正の指定が正しくありません");
        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        await store.LockReportAsync(reportId, ct);
        var f = (await store.FollowUpAsync(followUpId, ct))!;
        if (await store.FollowUpBlockedAckByRequestAsync(requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            return previous.FollowUpId == f.Id && previous.RejectionId == rejectionId && previous.PatientId == patient.Value
                ? Results.Ok(new { followUpId = f.Id, rejectionId })
                : RequestIdReused();
        }

        if (f.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabFollowUpBlockedCorrectionAcked, PatientId.From(f.PatientId), f.ReportId);
        }

        if (f.Unlinked is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-followup-link-unlinked", "この結果の結び付けは取り消されています。読み直してください");
        }

        if (!IsAssigneeOrPhysician(await MyRolesAsync(staffDirectory, store.CurrentStaff, ct), f))
        {
            return await FollowUpForbiddenAsync(unitOfWork, denials, recorder, AuditAction.LabFollowUpBlockedCorrectionAcked, f, "not-assignee",
                "この対応の担当の職種か医師だけが記録できます");
        }

        if (f.Blocked?.LatestRejectionId != rejectionId)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-report-changed-since-view", "表示した後に、取り込めていない訂正が変わりました。読み直してください");
        }

        if (f.Blocked.Acknowledged)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { followUpId = f.Id, rejectionId });
        }

        await store.InsertFollowUpBlockedAcksAsync(f, rejectionId, requestId, ct);
        recorder.Record(new AuditEvent(AuditAction.LabFollowUpBlockedCorrectionAcked, AuditOutcome.Succeeded) { Patient = patient, Target = FollowUpTarget(f.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { followUpId = f.Id, rejectionId }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 取消の知らせの確かめ（6.7） ----

    private static async Task<IResult> FollowUpUnlinkAckAsync(
        Guid followUpId, JsonElement body, LabResultStore store, IStaffDirectory staffDirectory, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct)
    {
        if (await store.FollowUpReportAsync(followUpId, ct) is not { } reportId)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "note");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patient = ReadPatient(input);
        var note = ReadFollowUpText(input, "note", "メモは500文字以内で入れてください", required: false);
        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        await store.LockReportAsync(reportId, ct);
        var f = (await store.FollowUpAsync(followUpId, ct))!;
        if (await store.FollowUpUnlinkAckByRequestAsync(requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            return previous.FollowUpId == f.Id && previous.PatientId == patient.Value ? Results.Ok(new { followUpId = f.Id, ackedBy = "this-request" }) : RequestIdReused();
        }

        if (f.Unlinked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (f.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabFollowUpUnlinkAcked, PatientId.From(f.PatientId), f.ReportId);
        }

        if (!IsAssigneeOrPhysician(await MyRolesAsync(staffDirectory, store.CurrentStaff, ct), f))
        {
            return await FollowUpForbiddenAsync(unitOfWork, denials, recorder, AuditAction.LabFollowUpUnlinkAcked, f, "not-assignee",
                "この対応の担当の職種か医師だけが記録できます");
        }

        if (f.UnlinkAck is { } earlier)
        {
            // 送り直しの前に別の操作が記録していた：今回のメモは残っていない。画面が「自分の記録が届いていた」と取り違えないよう、誰の記録かを返す（HZ-572）
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { followUpId = f.Id, ackedBy = earlier.By == store.CurrentStaff.Value ? "self-earlier" : "other-staff" });
        }

        try
        {
            await store.InsertFollowUpUnlinkAckAsync(f, note, requestId, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { followUpId = f.Id });
        }

        recorder.Record(new AuditEvent(AuditAction.LabFollowUpUnlinkAcked, AuditOutcome.Succeeded) { Patient = patient, Target = FollowUpTarget(f.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { followUpId = f.Id, ackedBy = "this-request" }, statusCode: StatusCodes.Status201Created);
    }
}
