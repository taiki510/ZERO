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

/// <summary>
/// 次回の目安の API と「目安はあるが予約がない」の一覧（docs/specs/next-visit-guide.md 6.1〜6.3・6.7・6.8・7.1節、#539、ADR-0051）。判定の順は検査の指示と同じ：
/// 認証 → 操作の権限（403）→ 対象の取得（404。別の医療機関の受付は存在しない受付と同じ応答）→ 入力の検査（400）→ 照合（409 next-visit-guide-context-mismatch）
/// → 冪等キー → 業務の判断（409）。目安の値は医師が決め、サーバーは期間から目安の日を計算するだけ（既定・候補を持たない。4.4・10節）。
/// メモ・取り除きの理由の文・患者の識別情報をログ・監査・失敗の本文に出さない（8.3節）。
/// </summary>
internal static class NextVisitGuidesEndpoints
{
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    /// <summary>メモの上限（DB の CHECK と同じ。書き出しの取り込みも同じ値で確かめる）。</summary>
    internal const int MemoMaxLength = 500;

    /// <summary>取り除きの理由の上限（DB の CHECK と同じ。書き出しの取り込みも同じ値で確かめる）。</summary>
    internal const int ReasonMaxLength = 200;

    /// <summary>目安の日の上限（基準の日から。入力の誤りを止めるためのもので、診療ルールではない。5.2節）。</summary>
    internal const int MaxDaysAhead = 731;

    internal const int MaxWeeks = 104;

    internal const int MaxMonths = 24;

    /// <summary>判定の文の符号の並び（7.1。画面はこの符号を文にして条件を見せる。REQ-605 の5）。</summary>
    private static readonly string[] Rules =
    [
        "latest_guide_per_patient", "same_day_set_over_withdrawn", "appointment_after_guide_visit_date",
        "noshow_counts_as_booked", "visited_appointment_not_counted", "any_appointment_kind",
    ];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/encounters/{encounterId}/next-visit-guide", ReadAsync).RequireOperation(Operation.AppointmentManageView);
        api.MapPut("/encounters/{encounterId}/next-visit-guide", RecordAsync).RequireOperation(Operation.OrderConfirm);
        api.MapPost("/encounters/{encounterId}/next-visit-guide/remove", RemoveAsync).RequireOperation(Operation.OrderConfirm);
        api.MapGet("/next-visit-guides/unbooked", UnbookedAsync).RequireOperation(Operation.AppointmentManageView);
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

    private static IResult Conflict(string type, string title, Dictionary<string, object?>? extra = null) => Problem(StatusCodes.Status409Conflict, type, title, extra);

    private static IResult Invalid(Dictionary<string, string[]> errors) =>
        Problem(StatusCodes.Status400BadRequest, "next-visit-guide-invalid", "次回の目安の入力が正しくありません", new() { ["errors"] = errors });

    private static IResult RequestIdReused() => Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Iso(DateOnly? date) => date is { } d ? Iso(d) : null;

    private static DateOnly TokyoDate(DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Tokyo).DateTime);

    private static async Task<Func<Guid, object>> StaffRefsAsync(IStaffDirectory staff, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync(ids.Distinct().Select(StaffId.From).ToList(), ct);
        return id => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var name) ? name : null };
    }

    /// <summary>
    /// 取り違えの未遂（本文・問い合わせの患者が受付の患者と違う）を、開いていたトランザクションを取り消した後の新しいトランザクションで、
    /// 拒否の記録（access.authorization_denial）と監査（denied）に残す（6.1・8.2節）。患者は受付の行の値（本文の値ではない）。
    /// </summary>
    private static async Task<IResult> ContextMismatchAsync(
        IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, AuditAction action, PatientId patient, EncounterId encounter)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await unitOfWork.RollbackAsync(timeout.Token);
        await unitOfWork.BeginAsync(timeout.Token);
        await denials.RecordAsync("order.next_visit_guide_context_mismatch", timeout.Token);
        recorder.Record(new AuditEvent(action, AuditOutcome.Denied)
        {
            Patient = patient,
            Target = new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(encounter.Value)),
        });
        await unitOfWork.CommitAsync(timeout.Token);
        return Conflict("next-visit-guide-context-mismatch", "開いている患者と受付の患者が違います。患者を開き直してください");
    }

    private static PatientId? ReadPatientId(RequestBody input)
    {
        if (PatientId.TryParse(input.String("patientId", "患者の指定が正しくありません"), out var patient))
        {
            return patient;
        }

        input.Errors["patientId"] = ["患者の指定が正しくありません"];
        return null;
    }

    private static Guid ReadRequestId(RequestBody input)
    {
        if (Guid.TryParse(input.String("requestId", "要求の識別子が正しくありません"), out var value) && value != Guid.Empty)
        {
            return value;
        }

        input.Errors["requestId"] = ["要求の識別子が正しくありません"];
        return Guid.Empty;
    }

    /// <summary>今の版の番号の指定（目安がまだなければ null）。</summary>
    private static int? ReadExpectedVersion(RequestBody input)
    {
        if (input.Element("expectedVersionNumber") is not { } element)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var number) && number >= 1)
        {
            return number;
        }

        input.Errors["expectedVersionNumber"] = ["目安の版の指定が正しくありません"];
        return null;
    }

    /// <summary>
    /// 任意の文（メモ・理由）。null・欠けは null。文字列でない・空・上限を超える・制御文字（改行・CR・タブを除く）・対になっていないサロゲートは誤り
    /// （DB の CHECK は 1 文字以上）。誤りの文に入力の値を含めない。
    /// </summary>
    private static string? ReadOptionalText(RequestBody input, string name, int maxLength, string message)
    {
        if (input.Element(name) is not { } element)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String || input.String(name, message) is not { } text || text.Length == 0
            || !NutritionRequestsEndpoints.IsAcceptableText(text, maxLength))
        {
            input.Errors[name] = [message];
            return null;
        }

        return text;
    }

    private static object VersionJson(NextVisitGuideVersionRow v, Func<Guid, object> names) => new
    {
        guideId = v.GuideId,
        versionNumber = v.VersionNumber,
        kind = v.Kind,
        basis = v.Basis,
        intervalCount = v.IntervalCount,
        targetDate = Iso(v.TargetDate),
        memo = v.Memo,
        recordedBy = names(v.RecordedBy),
        recordedAt = v.RecordedAt,
        removalCause = v.RemovalCause,
        removalReason = v.RemovalReason,
    };

    /// <summary>409 next-visit-guide-changed の本文の今の版（メモは中身でなく有無だけ。6.2 の5）。</summary>
    private static async Task<IResult> ChangedAsync(NextVisitGuideVersionRow? current, IStaffDirectory staff, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        object? currentJson = null;
        if (current is not null)
        {
            var names = await StaffRefsAsync(staff, [current.RecordedBy], ct);
            currentJson = new
            {
                guideId = current.GuideId,
                versionNumber = current.VersionNumber,
                kind = current.Kind,
                basis = current.Basis,
                intervalCount = current.IntervalCount,
                targetDate = Iso(current.TargetDate),
                hasMemo = current.Memo is not null,
                removalCause = current.RemovalCause,
                recordedBy = names(current.RecordedBy),
                recordedAt = current.RecordedAt,
            };
        }

        await unitOfWork.RollbackAsync(ct);
        return Conflict("next-visit-guide-changed", "次回の目安が別の操作で変わりました。読み直してください",
            new() { ["currentVersionNumber"] = current?.VersionNumber, ["current"] = currentJson });
    }

    private static async Task<IResult> WrittenAsync(
        NextVisitGuideVersionRow version, int currentVersionNumber, bool changed, IStaffDirectory staff, CancellationToken ct)
    {
        var names = await StaffRefsAsync(staff, [version.RecordedBy], ct);
        return Results.Ok(new { guideId = version.GuideId, currentVersionNumber, version = VersionJson(version, names), changed });
    }

    // ---- 目安の読み（7.1） ----

    private static async Task<IResult> ReadAsync(
        EncounterId encounterId, string? patientId, NextVisitGuideStore store, IEncounterDirectory encounters, INextVisitFacts facts, IStaffDirectory staff,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var encounter = await encounters.GetAsync(encounterId, ct);
        if (encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (!PatientId.TryParse(patientId, out var patient))
        {
            await unitOfWork.RollbackAsync(ct);
            return Invalid(new() { ["patientId"] = ["患者の指定が正しくありません"] });
        }

        if (encounter.PatientId != patient)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.NextVisitGuideViewed, encounter.PatientId, encounterId);
        }

        // 絞りは照らした後の受付の患者（問い合わせの値をそのまま使わない。7.1 の「絞り」）。
        var owner = encounter.PatientId;
        var guide = await store.GuideOfEncounterAsync(encounterId, ct);
        var versions = guide is null ? [] : await store.VersionsAsync(guide.Id, ct);
        var labCounts = await store.NextVisitLabCountsAsync([encounterId], ct);

        // 前の目安（priorGuide）と後の目安の日（laterGuideBaseDate）：一覧と同じ選び方（6.7 の1）を、この受付を除き日を限って当てる。
        var candidates = await store.CandidatesOfPatientAsync(owner, ct);
        var live = await NextVisitGuideSelection.LiveWithdrawnEncountersAsync(facts, candidates, ct);
        var usable =NextVisitGuideSelection.WithoutCancelledEncounters(candidates, live).Where(c => c.PatientId == owner.Value).ToList();
        var prior = NextVisitGuideSelection.Choose(usable.Where(c => c.EncounterId != encounterId.Value && c.BaseDate <= encounter.ServiceDate));
        var later = usable.Where(c => c.BaseDate > encounter.ServiceDate).Select(c => (DateOnly?)c.BaseDate).Max();

        EncounterSummary? priorEncounter = null;
        if (prior.IsSet)
        {
            priorEncounter = await encounters.GetAsync(EncounterId.From(prior.Guide!.EncounterId), ct);
            if (priorEncounter is null || priorEncounter.PatientId != owner)
            {
                // 5.3 の1 により起きないはず。返さずに止める（ログには目安と受付の ID だけ。8.3）。
                throw new InvalidOperationException($"前の目安の受付が目安の患者と合いません（目安 {prior.Guide.GuideId}、受付 {prior.Guide.EncounterId}）。");
            }
        }

        var names = await StaffRefsAsync(staff, versions.Select(v => v.RecordedBy).Concat(prior.IsSet ? [prior.Guide!.RecordedBy] : []), ct);
        recorder.Record(new AuditEvent(AuditAction.NextVisitGuideViewed, AuditOutcome.Succeeded)
        {
            Patient = owner,
            Target = guide is null
                ? new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(encounterId.Value))
                : new AuditTarget(AuditTargetType.NextVisitGuide, AuditTargetId.From(guide.Id)),
        });
        await unitOfWork.CommitAsync(ct);

        object priorJson = prior switch
        {
            { IsSet: true } => new
            {
                kind = "set",
                encounterId = prior.Guide!.EncounterId,
                baseDate = Iso(prior.Guide.BaseDate),
                acceptedAt = priorEncounter!.AcceptedAt,
                departmentName = priorEncounter.DepartmentName,
                recordedBy = names(prior.Guide.RecordedBy),
                basis = prior.Guide.Basis,
                intervalCount = prior.Guide.IntervalCount,
                targetDate = Iso(prior.Guide.TargetDate),
                hasMemo = prior.Guide.HasMemo,
            },
            { IsWithdrawn: true } => new { kind = "withdrawn", encounterId = prior.Guide!.EncounterId, baseDate = Iso(prior.Guide.BaseDate) },
            _ => new { kind = "none" },
        };
        return Results.Ok(new
        {
            encounterId = encounterId.Value,
            baseDate = Iso(encounter.ServiceDate),
            guide = versions.Count == 0 ? null : VersionJson(versions[^1], names),

            // 今の版を記録したのが読んだ本人か。画面が「ほかの職員が変えました」と「あなたが先に変えています」を分ける（14.2。UI-6-7）。
            guideRecordedByMe = versions.Count > 0 && versions[^1].RecordedBy == store.CurrentStaff.Value,
            versions = versions.Select(v => VersionJson(v, names)).ToList(),
            nextVisitLabCount = labCounts.TryGetValue(encounterId, out var n) ? n : 0,
            priorGuide = priorJson,
            laterGuideBaseDate = Iso(later),
        });
    }

    // ---- 記録・変更（6.2） ----

    private sealed record GuideInput(Guid RequestId, PatientId Patient, int? ExpectedVersion, string Basis, DateOnly? TargetDate, int? IntervalCount, string? Memo);

    private static GuideInput? ReadGuideInput(RequestBody input)
    {
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var expected = ReadExpectedVersion(input);
        var basis = input.String("basis", "決め方が正しくありません");
        if (basis is not (NextVisitGuideCodes.Date or NextVisitGuideCodes.Weeks or NextVisitGuideCodes.Months))
        {
            input.Errors["basis"] = ["決め方は date・weeks・months のどれかにしてください"];
        }

        DateOnly? target = null;
        int? count = null;
        if (basis == NextVisitGuideCodes.Date)
        {
            if (!DateOnly.TryParseExact(input.String("targetDate", "目安の日が正しくありません"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                input.Errors["targetDate"] = ["目安の日が正しくありません（YYYY-MM-DD）"];
            }
            else
            {
                target = date;
            }

            if (input.Has("intervalCount"))
            {
                input.Errors["intervalCount"] = ["日付で決めるときは、期間の数を送らないでください"];
            }
        }
        else if (basis is NextVisitGuideCodes.Weeks or NextVisitGuideCodes.Months)
        {
            var max = basis == NextVisitGuideCodes.Weeks ? MaxWeeks : MaxMonths;
            if (input.Element("intervalCount") is { ValueKind: JsonValueKind.Number } element && element.TryGetInt32(out var n) && n >= 1 && n <= max)
            {
                count = n;
            }
            else
            {
                input.Errors["intervalCount"] = [$"期間の数は 1〜{max} にしてください"];
            }

            if (input.Has("targetDate"))
            {
                input.Errors["targetDate"] = ["期間で決めるときは、目安の日を送らないでください（サーバーが計算します）"];
            }
        }

        var memo = ReadOptionalText(input, "memo", MemoMaxLength, $"メモは 1〜{MemoMaxLength} 文字にしてください（改行・タブ以外の制御文字は使えません）");
        return input.Errors.Count > 0 || patient is null ? null : new GuideInput(requestId, patient.Value, expected, basis!, target, count, memo);
    }

    /// <summary>目安の日（6.2 の6）：日付はそのまま、週は基準の日＋7×数、月は月を足した日（月末に丸める。DB の CHECK と同じ値）。</summary>
    internal static DateOnly TargetDateOf(DateOnly baseDate, string basis, DateOnly? targetDate, int? count) => basis switch
    {
        NextVisitGuideCodes.Date => targetDate!.Value,
        NextVisitGuideCodes.Weeks => baseDate.AddDays(7 * count!.Value),
        NextVisitGuideCodes.Months => baseDate.AddMonths(count!.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(basis)),
    };

    private static bool SameContent(NextVisitGuideVersionRow v, GuideInput input, DateOnly target) =>
        v.IsSet && v.Basis == input.Basis && v.TargetDate == target && v.IntervalCount == input.IntervalCount && v.Memo == input.Memo;

    private static async Task<IResult> RecordAsync(
        EncounterId encounterId, JsonElement body, NextVisitGuideStore store, IEncounterProgress progress, IEncounterDirectory encounters, IStaffDirectory staff,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        // 1〜2. 受付をロックする（受付の取消・ほかの目安の保存と1件ずつ。5.3 の2）。見えなければ 404。入力の形。照合。
        await unitOfWork.BeginAsync(ct);
        var locked = await progress.LockAsync(encounterId, ct);
        if (locked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var body1 = RequestBody.Read(body, "requestId", "patientId", "expectedVersionNumber", "basis", "targetDate", "intervalCount", "memo");
        var input = ReadGuideInput(body1);
        if (input is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Invalid(body1.Errors);
        }

        if (locked.PatientId != input.Patient)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.NextVisitGuideRecorded, locked.PatientId, encounterId);
        }

        var encounter = await encounters.GetAsync(encounterId, ct) ?? throw new InvalidOperationException("ロックした受付が読めません。");
        var baseDate = encounter.ServiceDate;

        // 3. 冪等キー：同じ職員・同じ requestId の版があれば、受付・患者・中身を比べる（前の中身は返さない）。
        if (await store.VersionByRequestAsync(input.RequestId, ct) is { } existing)
        {
            var sameResend = existing.Guide.EncounterId == encounterId.Value && existing.Guide.PatientId == input.Patient.Value && existing.Version.IsSet
                && SameContent(existing.Version, input, existing.Version.TargetDate ?? default)
                && (input.Basis != NextVisitGuideCodes.Date || existing.Version.TargetDate == input.TargetDate);
            if (!sameResend)
            {
                await unitOfWork.RollbackAsync(ct);
                return RequestIdReused();
            }

            var all = await store.VersionsAsync(existing.Guide.Id, ct);
            await unitOfWork.RollbackAsync(ct);
            return await WrittenAsync(existing.Version, all[^1].VersionNumber, true, staff, ct);
        }

        // 4. 取消の受付には記録しない（ほかの状態は問わない。下書きがないので会計待ちの後でも医師が変えられる。3.2）。
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "この受付は取り消されています");
        }

        // 5. 版の番号の比べ。
        var guide = await store.GuideOfEncounterAsync(encounterId, ct);
        var versions = guide is null ? [] : await store.VersionsAsync(guide.Id, ct);
        var current = versions.Count == 0 ? null : versions[^1];
        if (input.ExpectedVersion != current?.VersionNumber)
        {
            return await ChangedAsync(current, staff, unitOfWork, ct);
        }

        // 6. 目安の日。基準の日は受付の診療日。
        var target = TargetDateOf(baseDate, input.Basis, input.TargetDate, input.IntervalCount);
        if (target <= baseDate)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status400BadRequest, "next-visit-guide-not-after-visit", "次回の目安の日は、受付の日より後の日にしてください");
        }

        if (target > baseDate.AddDays(MaxDaysAhead))
        {
            await unitOfWork.RollbackAsync(ct);
            return Invalid(new() { ["targetDate"] = [$"次回の目安の日は、受付の日から {MaxDaysAhead} 日以内にしてください"] });
        }

        // 7. 中身が今の版と同じなら何も書かない。
        if (current is not null && SameContent(current, input, target))
        {
            await unitOfWork.RollbackAsync(ct);
            return await WrittenAsync(current, current.VersionNumber, false, staff, ct);
        }

        // 8. 目安の行（なければ）と版を足す。
        var guideRow = guide ?? new NextVisitGuideRow(Guid.NewGuid(), encounterId.Value, locked.PatientId.Value, baseDate);
        var version = new NextVisitGuideVersionRow(Guid.NewGuid(), guideRow.Id, guideRow.PatientId, guideRow.ServiceDate, (current?.VersionNumber ?? 0) + 1,
            NextVisitGuideCodes.Set, input.Basis, input.IntervalCount, target, input.Memo, null, null, input.RequestId, default, store.CurrentStaff.Value);
        try
        {
            if (guide is null)
            {
                await store.InsertGuideAsync(guideRow, ct);
            }

            version = version with { RecordedAt = await store.InsertVersionAsync(version, current?.VersionNumber, current?.Kind, ct) };
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // 同時の保存（受付のロックで1件ずつになるので通常は起きない。最後の守りは版の番号の一意）。
            await unitOfWork.RollbackAsync(ct);
            return Conflict("next-visit-guide-changed", "次回の目安が別の操作で変わりました。読み直してください");
        }

        // 9. 監査（患者ID、対象は版）。
        recorder.Record(new AuditEvent(AuditAction.NextVisitGuideRecorded, AuditOutcome.Succeeded)
        {
            Patient = locked.PatientId,
            Target = new AuditTarget(AuditTargetType.NextVisitGuideVersion, AuditTargetId.From(version.Id)),
        });
        await unitOfWork.CommitAsync(ct);
        return await WrittenAsync(version, version.VersionNumber, true, staff, ct);
    }

    // ---- 取り除き（6.3） ----

    private static async Task<IResult> RemoveAsync(
        EncounterId encounterId, JsonElement body, NextVisitGuideStore store, IEncounterProgress progress, IStaffDirectory staff,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var locked = await progress.LockAsync(encounterId, ct);
        if (locked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "expectedVersionNumber", "cause", "reason");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var expected = ReadExpectedVersion(input);
        var cause = input.String("cause", "取り除く理由の種類が正しくありません");
        if (cause is not (NextVisitGuideCodes.Mixup or NextVisitGuideCodes.Withdrawn))
        {
            input.Errors["cause"] = ["取り除く理由の種類は mixup・withdrawn のどちらかにしてください"];
        }

        var reason = ReadOptionalText(input, "reason", ReasonMaxLength, $"理由は 1〜{ReasonMaxLength} 文字にしてください（改行・タブ以外の制御文字は使えません）");
        if (input.Errors.Count > 0 || patient is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Invalid(input.Errors);
        }

        if (locked.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.NextVisitGuideRemoved, locked.PatientId, encounterId);
        }

        if (await store.VersionByRequestAsync(requestId, ct) is { } existing)
        {
            var same = existing.Guide.EncounterId == encounterId.Value && existing.Guide.PatientId == patient.Value.Value
                && existing.Version.Kind == NextVisitGuideCodes.Removed && existing.Version.RemovalCause == cause && existing.Version.RemovalReason == reason;
            if (!same)
            {
                await unitOfWork.RollbackAsync(ct);
                return RequestIdReused();
            }

            var all = await store.VersionsAsync(existing.Guide.Id, ct);
            await unitOfWork.RollbackAsync(ct);
            return await WrittenAsync(existing.Version, all[^1].VersionNumber, true, staff, ct);
        }

        var guide = await store.GuideOfEncounterAsync(encounterId, ct);
        var versions = guide is null ? [] : await store.VersionsAsync(guide.Id, ct);
        var current = versions.Count == 0 ? null : versions[^1];
        if (expected != current?.VersionNumber)
        {
            return await ChangedAsync(current, staff, unitOfWork, ct);
        }

        // 今の版が「記録」でなければ取り除けない（取消の受付は 5.3 の2 により「記録」の目安を持たないので、ここで 409 になる）。
        if (guide is null || current is null || !current.IsSet)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("next-visit-guide-not-set", "取り除く次回の目安がありません");
        }

        var version = new NextVisitGuideVersionRow(Guid.NewGuid(), guide.Id, guide.PatientId, guide.ServiceDate, current.VersionNumber + 1, NextVisitGuideCodes.Removed,
            null, null, null, null, cause, reason, requestId, default, store.CurrentStaff.Value);
        try
        {
            version = version with { RecordedAt = await store.InsertVersionAsync(version, current.VersionNumber, current.Kind, ct) };
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("next-visit-guide-changed", "次回の目安が別の操作で変わりました。読み直してください");
        }

        recorder.Record(new AuditEvent(AuditAction.NextVisitGuideRemoved, AuditOutcome.Succeeded)
        {
            Patient = locked.PatientId,
            Target = new AuditTarget(AuditTargetType.NextVisitGuideVersion, AuditTargetId.From(version.Id)),
        });
        await unitOfWork.CommitAsync(ct);
        return await WrittenAsync(version, version.VersionNumber, true, staff, ct);
    }

    // ---- 一覧（6.8） ----

    private static string SexCode(Sex sex) => sex switch
    {
        Sex.Male => "male",
        Sex.Female => "female",
        Sex.Other => "other",
        Sex.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(sex), sex, null),
    };

    private static string SettingStateCode(OrdersSettingState state) => state switch
    {
        OrdersSettingState.Set => "set",
        OrdersSettingState.Unset => "unset",
        OrdersSettingState.Unreadable => "unreadable",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    private static async Task<IResult> UnbookedAsync(
        NextVisitGuideStore store, OrdersSettingStore settings, INextVisitFacts facts, IPatientDirectory patients, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var today = TokyoDate(await store.NowAsync(ct));

        // 6.7 の1：取り違えを除いた目安（1回の照会）から、今の版が「出さない」の目安の受付の取消を1回で読み、取り消した受付の目安を除いてから、患者ごとに選ぶ。
        var candidates = await store.AllCandidatesAsync(ct);
        var live = await NextVisitGuideSelection.LiveWithdrawnEncountersAsync(facts, candidates, ct);
        var chosen =NextVisitGuideSelection.WithoutCancelledEncounters(candidates, live)
            .GroupBy(c => c.PatientId)
            .Select(g => NextVisitGuideSelection.Choose(g))
            .Where(c => c.IsSet)
            .Select(c => c.Guide!)
            .ToList();

        // 6.7 の2：予約と受付の事実（1回）。患者IDを鍵にして組み合わせる（並びの位置で組まない。HZ-010）。
        var factOf = await facts.GetAsync(chosen.Select(c => new NextVisitFactQuery(PatientId.From(c.PatientId), c.BaseDate)).ToList(), ct);
        var listed = chosen.Where(c => factOf[PatientId.From(c.PatientId)].CountedAppointments == 0).ToList();
        var banners = await patients.GetBannersAsync(listed.Select(c => PatientId.From(c.PatientId)).ToList(), ct);
        var labCounts = await store.NextVisitLabCountsAsync(listed.Select(c => EncounterId.From(c.EncounterId)).ToList(), ct);
        var (days, state) = await settings.ReadOverdueAfterDaysAsync(ct);

        var rows = listed.Select(c =>
        {
            var patient = PatientId.From(c.PatientId);
            var banner = banners.TryGetValue(patient, out var b) ? b : throw new InvalidOperationException("一覧の患者の識別情報を読めませんでした。");
            var fact = factOf[patient];
            var target = c.TargetDate!.Value;
            var daysPast = today.DayNumber - target.DayNumber;
            var overdue = state == OrdersSettingState.Set && days is int d && daysPast >= d;
            return new
            {
                Overdue = overdue,
                Target = target,
                Number = banner.PatientNumber.ToString(),
                Json = new
                {
                    patientId = banner.PatientId.Value,
                    patientNumber = banner.PatientNumber.ToString(),
                    name = banner.Name,
                    nameKana = banner.NameKana,
                    birthDate = Iso(banner.BirthDate),
                    age = banner.Age,
                    sex = SexCode(banner.Sex),
                    hasSameKana = banner.HasSameKana,
                    hasActiveIdentityLink = banner.ActiveIdentityLinks.Count > 0,
                    encounterId = c.EncounterId,
                    baseDate = Iso(c.BaseDate),
                    targetDate = Iso(target),
                    basis = c.Basis,
                    intervalCount = c.IntervalCount,
                    hasMemo = c.HasMemo,
                    daysPastTarget = daysPast,
                    overdue,
                    category = fact.LatestCancellation is null ? "not_booked" : "cancelled",
                    latestCancellation = fact.LatestCancellation is { } x
                        ? new { appointmentId = x.AppointmentId.Value, appointmentDate = Iso(x.AppointmentDate), cancelledAt = x.CancelledAt, cancelReasonKind = x.CancelReasonKind }
                        : null,
                    latestVisitAfterGuide = Iso(fact.LatestVisitAfter),
                    nextVisitLabCount = labCounts.TryGetValue(EncounterId.From(c.EncounterId), out var n) ? n : 0,
                },
            };
        })
        .OrderByDescending(r => r.Overdue)
        .ThenBy(r => r.Target)
        .ThenBy(r => r.Number.Length)
        .ThenBy(r => r.Number, StringComparer.Ordinal)
        .ToList();

        recorder.Record(new AuditEvent(AuditAction.NextVisitGuideUnbookedListViewed, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            serverToday = Iso(today),
            condition = new { overdueAfterDays = state == OrdersSettingState.Set ? days : null, settingState = SettingStateCode(state), rules = Rules },
            total = rows.Count,
            overdueCount = rows.Count(r => r.Overdue),
            rows = rows.Select(r => r.Json).ToList(),
        });
    }
}
