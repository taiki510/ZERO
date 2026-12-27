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
/// 予診と測定の項目の API（docs/specs/preinterview.md 6・7節、ADR-0043）。予診は保存したときから記録で、下書きを持たない。
/// 判定の順：認証 → 入口の操作（どちらか）→ 対象（404）→ 本文の形（400）→ 照合（409 preinterview-context-mismatch。拒否の記録）→ 冪等キー →
/// 取消の受付（409）→ 項目の有無（400）→ 中身に要る操作（403。拒否の記録）→ 入力の確かめ（a）（400）→（b）範囲（422）。
/// 測定値に比較の印・計算値（BMI など）を付けない。範囲の写しと確かめの印は返さない（10節・3.3）。ログ・監査に値・聞き取り・理由を出さない。
/// </summary>
internal static partial class RecordsEndpoints
{
    /// <summary>測った日時が今より先でよい幅（端末の時計のずれ。6.2 の5）。</summary>
    private static readonly TimeSpan MeasuredAtFutureTolerance = TimeSpan.FromMinutes(5);

    private const int InterviewMaxLength = 2000;
    private const int PreinterviewReasonMaxLength = 200;
    private const int MeasurementsMax = 50;

    private static void MapPreinterviews(IEndpointRouteBuilder api)
    {
        api.MapGet("/measurement-items", ListMeasurementItemsAsync).RequireAnyOperation(Operation.PreinterviewHeightWeightRecordView, Operation.SettingsRead);
        api.MapPost("/admin/measurement-items", CreateMeasurementItemAsync).RequireOperation(Operation.SettingsUpdate);
        api.MapPost("/admin/measurement-items/standard", AddStandardMeasurementItemsAsync).RequireOperation(Operation.SettingsUpdate);
        api.MapPut("/admin/measurement-items/{itemId}", UpdateMeasurementItemAsync).RequireOperation(Operation.SettingsUpdate);

        api.MapPost("/encounters/{encounterId}/preinterviews", CreatePreinterviewAsync)
            .RequireAnyOperation(Operation.PreinterviewRecord, Operation.PreinterviewHeightWeightRecord);
        api.MapGet("/encounters/{encounterId}/preinterviews", ListPreinterviewsAsync)
            .RequireAnyOperation(Operation.PreinterviewRecordView, Operation.PreinterviewHeightWeightRecordView);
        api.MapPost("/preinterviews/{preinterviewId}/corrections", CorrectPreinterviewAsync)
            .RequireAnyOperation(Operation.PreinterviewRecord, Operation.PreinterviewHeightWeightRecord);
        api.MapPost("/preinterviews/{preinterviewId}/void", VoidPreinterviewAsync)
            .RequireAnyOperation(Operation.PreinterviewRecord, Operation.PreinterviewHeightWeightRecord);
        api.MapGet("/preinterviews/{preinterviewId}/versions", ListPreinterviewVersionsAsync)
            .RequireAnyOperation(Operation.PreinterviewRecordView, Operation.PreinterviewHeightWeightRecordView);
    }

    // ---- 共通 ----

    private static IResult PreinterviewBadRequest(string type, string title, Dictionary<string, object?>? extra = null) =>
        Problem(StatusCodes.Status400BadRequest, type, title, extra);

    /// <summary>
    /// 取り違えの未遂（本文の患者・受付が受付・予診と合わない）を、開いていたトランザクションを取り消した後の新しいトランザクションで、
    /// 拒否の記録と監査（authorization.denied）に残す（6.1、lab-orders-and-nutrition-requests.md 6.1 と同じ形）。患者は受付・予診の行の値。本文に実際の患者を入れない。
    /// </summary>
    private static async Task<IResult> PreinterviewMismatchAsync(
        IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, PatientId patient, AuditTarget target)
    {
        using (var timeout = new CancellationTokenSource(DenialRecordTimeout))
        {
            await unitOfWork.RollbackAsync(timeout.Token);
            await unitOfWork.BeginAsync(timeout.Token);
            await denials.RecordAsync("preinterview.context_mismatch", timeout.Token);
            recorder.Record(new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied) { Patient = patient, Target = target });
            await unitOfWork.CommitAsync(timeout.Token);
        }

        return Problem(StatusCodes.Status409Conflict, "preinterview-context-mismatch", "開いている患者・受付と予診の患者・受付が違います。受付一覧から開き直してください");
    }

    /// <summary>中身に要る操作がない（管理栄養士が血圧・聞き取りを送る、書いた職員でない、など）。拒否の記録を新しいトランザクションで残して 403。</summary>
    private static async Task<IResult> PreinterviewDenyAsync(
        IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, string operationCode, PatientId patient, AuditTarget? target, IResult? result = null)
    {
        using (var timeout = new CancellationTokenSource(DenialRecordTimeout))
        {
            await unitOfWork.RollbackAsync(timeout.Token);
            await unitOfWork.BeginAsync(timeout.Token);
            await denials.RecordAsync(operationCode, timeout.Token);
            recorder.Record(new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied) { Patient = patient, Target = target });
            await unitOfWork.CommitAsync(timeout.Token);
        }

        return result ?? Results.Problem(statusCode: StatusCodes.Status403Forbidden);
    }

    private static AuditTarget PreinterviewTarget(PreinterviewId id) => new(AuditTargetType.Preinterview, AuditTargetId.From(id.Value));

    private static AuditTarget PreinterviewVersionTarget(PreinterviewVersionId id) => new(AuditTargetType.PreinterviewVersion, AuditTargetId.From(id.Value));

    private static AuditTarget EncounterTarget(EncounterId id) => new(AuditTargetType.Encounter, AuditTargetId.From(id.Value));

    /// <summary>本文の測定値1つ（形だけを確かめたもの。値の確かめは項目を読んだ後）。</summary>
    private sealed record MeasurementInput(MeasurementItemId ItemId, string? Unit, JsonElement Value, bool ConfirmOutOfRange);

    /// <summary>予診の中身（本文の形を確かめたもの）。</summary>
    private sealed record PreinterviewInput(string? MeasuredAtText, string? Interview, IReadOnlyList<MeasurementInput> Measurements);

    /// <summary>測った日時・聞き取り・測定値の配列を読む（形だけ）。誤りは input.Errors に入れる。</summary>
    private static PreinterviewInput ReadPreinterviewContent(RequestBody input)
    {
        var measuredAt = input.String("measuredAt", "測った日時が正しくありません");
        if (measuredAt is null)
        {
            input.Errors.TryAdd("measuredAt", ["測った日時を入れてください"]);
        }

        string? interview = null;
        if (input.Has("interview"))
        {
            interview = input.String("interview", "聞き取りは文字で入れてください");
            if (interview is not null)
            {
                if (string.IsNullOrWhiteSpace(interview))
                {
                    interview = null; // 空白だけの聞き取りは「なし」と同じ（DB には NULL）
                }
                else if (interview.Length > InterviewMaxLength)
                {
                    input.Errors["interview"] = [$"{InterviewMaxLength}文字以内で入れてください"];
                }
                else if (interview.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
                {
                    input.Errors["interview"] = ["使えない文字が含まれています"];
                }
            }
        }

        var measurements = new List<MeasurementInput>();
        if (input.Element("measurements") is { } array)
        {
            if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > MeasurementsMax)
            {
                input.Errors["measurements"] = ["測定値の形が正しくありません"];
            }
            else
            {
                foreach (var element in array.EnumerateArray())
                {
                    if (ReadMeasurement(element) is { } m)
                    {
                        measurements.Add(m);
                    }
                    else
                    {
                        input.Errors["measurements"] = ["測定値の形が正しくありません"];
                    }
                }
            }
        }

        return new PreinterviewInput(measuredAt, interview, measurements);
    }

    private static MeasurementInput? ReadMeasurement(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var inner = RequestBody.Read(element, "itemId", "unit", "value", "confirmOutOfRange");
        var itemText = inner.String("itemId", "x");
        var unit = inner.String("unit", "x");
        var confirm = inner.Bool("confirmOutOfRange", "x");
        if (inner.Errors.Count > 0 || !MeasurementItemId.TryParse(itemText, out var itemId) || inner.Element("value") is not { } value)
        {
            return null;
        }

        return new MeasurementInput(itemId, unit, value, confirm);
    }

    /// <summary>入力の確かめ（a）の誤り（6.2 の5）。</summary>
    private static IResult? CheckMeasuredAt(string text, DateTimeOffset now, DateOnly serviceDate, out DateTimeOffset measuredAt)
    {
        measuredAt = default;
        if (!IsoDateTimeWithOffset().IsMatch(text) || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out measuredAt))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["measuredAt"] = ["測った日時が正しくありません"] });
        }

        if (measuredAt > now + MeasuredAtFutureTolerance)
        {
            return PreinterviewBadRequest("measured-at-in-future", "測った日時が今より先です");
        }

        if (RecordStore.ServiceDateOf(measuredAt) != serviceDate)
        {
            return PreinterviewBadRequest("measured-at-outside-service-date", "測った日時が受付の診療日と違います");
        }

        return null;
    }

    /// <summary>
    /// 本文の測定値の項目を、今の医療機関の項目の表から FOR SHARE で読む（同じトランザクションの間に範囲が変わらないようにする。6.2 の4）。
    /// 医療機関の項目にない ID があれば null（400 measurement-item-unknown）。
    /// </summary>
    private static async Task<Dictionary<MeasurementItemId, MeasurementItemRow>?> LockItemsAsync(RecordsDbContext db, IEnumerable<MeasurementItemId> ids, CancellationToken ct)
    {
        var wanted = ids.Select(i => i.Value).Distinct().ToArray();
        if (wanted.Length == 0)
        {
            return [];
        }

        var rows = await db.MeasurementItems.FromSql($"SELECT * FROM records.measurement_item WHERE id = ANY({wanted}) FOR SHARE").AsNoTracking().ToListAsync(ct);
        return rows.Count == wanted.Length ? rows.ToDictionary(r => r.Id) : null;
    }

    /// <summary>
    /// 中身に要る操作（6.2 の4、8節）：測定値が身長・体重の標準の項目だけで聞き取りがなければ preinterview.record.height_weight、それ以外は preinterview.record。
    /// </summary>
    private static Operation RequiredOperation(string? interview, IEnumerable<MeasurementItemRow> items) =>
        interview is null && items.All(i => MeasurementCodes.IsHeightOrWeight(i.StandardKind))
            ? Operation.PreinterviewHeightWeightRecord
            : Operation.PreinterviewRecord;

    /// <summary>確かめた測定値1つ（保存する形）。</summary>
    private sealed record CheckedMeasurement(MeasurementItemRow Item, decimal Value, bool OutOfRange);

    /// <summary>
    /// 入力の確かめ（a）の2（6.2 の5）：項目が有効（<paramref name="carriedOver"/> の項目は使わなくした後も可。6.3 の4）、単位が項目と同じ、値が正しい、同じ項目が2回ない、
    /// 測定値も聞き取りもない、を確かめる。誤りなら応答を返す。
    /// </summary>
    private static IResult? CheckMeasurements(
        PreinterviewInput content, Dictionary<MeasurementItemId, MeasurementItemRow> items, HashSet<MeasurementItemId> carriedOver, out List<CheckedMeasurement> result)
    {
        result = [];
        var seen = new HashSet<MeasurementItemId>();
        foreach (var m in content.Measurements)
        {
            var item = items[m.ItemId];
            var extra = new Dictionary<string, object?> { ["itemId"] = m.ItemId.Value };
            if (!item.Active && !carriedOver.Contains(m.ItemId))
            {
                return PreinterviewBadRequest("measurement-item-unknown", "使っていない測定の項目です", extra);
            }

            if (!seen.Add(m.ItemId))
            {
                return PreinterviewBadRequest("measurement-item-duplicated", "同じ測定の項目が2回あります", extra);
            }

            if (!string.Equals(m.Unit, item.Unit, StringComparison.Ordinal))
            {
                // 換算しない（REQ-106 の2）。DB の複合の外部キーも拒む。
                return PreinterviewBadRequest("measurement-unit-mismatch", "測定の項目の単位と違います", extra);
            }

            if (m.Value.ValueKind != JsonValueKind.Number || !MeasurementValue.TryParse(m.Value.GetRawText(), item.DecimalPlaces, out var value))
            {
                return PreinterviewBadRequest("measurement-value-invalid", "測定値が正しくありません（0以上、決まった小数の桁まで）", extra);
            }

            var outside = item.RangeLow is { } low && item.RangeHigh is { } high && (value.Value < low || value.Value > high);
            result.Add(new CheckedMeasurement(item, value.Value, outside));
        }

        if (result.Count == 0 && content.Interview is null)
        {
            return PreinterviewBadRequest("preinterview-empty", "測定値か聞き取りを入れてください");
        }

        return null;
    }

    /// <summary>入力の確かめ（b）（REQ-106 の3（b））：範囲の外で確かめのない測定値があれば 422。範囲の中の値に確かめが付いていても拒まない（印は値と範囲から決める）。</summary>
    private static IResult? CheckRanges(PreinterviewInput content, List<CheckedMeasurement> checkedMeasurements)
    {
        var unconfirmed = checkedMeasurements.Where(c => c.OutOfRange && !content.Measurements.Single(m => m.ItemId == c.Item.Id).ConfirmOutOfRange).ToList();
        if (unconfirmed.Count == 0)
        {
            return null;
        }

        return Problem(StatusCodes.Status422UnprocessableEntity, "out-of-range-unconfirmed", "範囲の外の値があります。値を確かめてから保存してください", new()
        {
            ["outOfRange"] = unconfirmed.Select(c => new
            {
                itemId = c.Item.Id.Value,
                value = MeasurementValue.Format(c.Value, c.Item.DecimalPlaces),
                rangeLow = MeasurementValue.Format(c.Item.RangeLow!.Value, c.Item.DecimalPlaces),
                rangeHigh = MeasurementValue.Format(c.Item.RangeHigh!.Value, c.Item.DecimalPlaces),
            }).ToList(),
        });
    }

    /// <summary>版と測定値の行を足す（範囲の写しは手順4で読んだ項目の行の値）。</summary>
    private static PreinterviewVersionRow AddVersion(
        RecordsDbContext db, PreinterviewRow preinterview, int versionNumber, DateTimeOffset measuredAt, string? interview, string? reason,
        List<CheckedMeasurement> measurements, StaffId staff, string profession, Guid requestId, DateTimeOffset now)
    {
        var version = new PreinterviewVersionRow
        {
            Id = PreinterviewVersionId.New(),
            PreinterviewId = preinterview.Id,
            PatientId = preinterview.PatientId,
            EncounterId = preinterview.EncounterId,
            VersionNumber = versionNumber,
            PreviousVersionNumber = versionNumber == 1 ? null : versionNumber - 1,
            MeasuredAt = measuredAt.ToUniversalTime(),
            Interview = interview,
            CorrectionReason = reason,
            RecordedAt = now,
            RecordedBy = staff,
            RecordedProfession = profession,
            RequestId = requestId,
        };
        db.PreinterviewVersions.Add(version);
        foreach (var m in measurements)
        {
            db.PreinterviewMeasurements.Add(new PreinterviewMeasurementRow
            {
                Id = Guid.NewGuid(),
                VersionId = version.Id,
                PatientId = preinterview.PatientId,
                ItemId = m.Item.Id,
                Unit = m.Item.Unit,
                DecimalPlaces = m.Item.DecimalPlaces,
                Value = m.Value,
                RangeLow = m.Item.RangeLow,
                RangeHigh = m.Item.RangeHigh,
                OutOfRangeConfirmed = m.OutOfRange,
            });
        }

        return version;
    }

    /// <summary>冪等キーの比べ：版の中身（測った日時・聞き取り・測定値の組）が本文と同じか。</summary>
    private static async Task<bool> SameContentAsync(PreinterviewStore store, PreinterviewVersionRow version, PreinterviewInput content, CancellationToken ct)
    {
        if (content.MeasuredAtText is null || !DateTimeOffset.TryParse(content.MeasuredAtText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            || at.ToUniversalTime() != version.MeasuredAt.ToUniversalTime() || !string.Equals(content.Interview, version.Interview, StringComparison.Ordinal))
        {
            return false;
        }

        var stored = (await store.MeasurementsAsync([version.Id], ct))[version.Id];
        if (stored.Count != content.Measurements.Count)
        {
            return false;
        }

        foreach (var m in content.Measurements)
        {
            var s = stored.SingleOrDefault(x => x.Row.ItemId == m.ItemId);
            if (s.Row is null || m.Value.ValueKind != JsonValueKind.Number
                || !MeasurementValue.TryParse(m.Value.GetRawText(), s.Row.DecimalPlaces, out var v) || v.Value != s.Row.Value
                || !string.Equals(m.Unit, s.Row.Unit, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string? ReadReason(RequestBody input)
    {
        var reason = input.String("reason", "理由は文字で入れてください")?.Trim();
        if (reason is not null && (reason.Length > PreinterviewReasonMaxLength || reason.Contains('\0', StringComparison.Ordinal)))
        {
            input.Errors["reason"] = [$"{PreinterviewReasonMaxLength}文字以内で入れてください"];
        }

        return string.IsNullOrWhiteSpace(reason) ? null : reason;
    }

    private static int ReadExpectedVersionNumber(RequestBody input)
    {
        if (input.Element("expectedVersionNumber") is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var n) && n >= 1)
        {
            return n;
        }

        input.Errors["expectedVersionNumber"] = ["版の指定が正しくありません"];
        return 0;
    }

    // ---- 作成（6.2） ----

    private static async Task<IResult> CreatePreinterviewAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, PreinterviewStore store, RecordStore records, IEncounterProgress progress,
        IEncounterDirectory encounters, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        // 1. 受付をロックする（同じ受付の予診・受付の取消・記録の確定と1件ずつ。ADR-0023 の決定5）。
        var locked = await progress.LockAsync(encounterId, ct);
        if (locked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "measuredAt", "interview", "measurements");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var content = ReadPreinterviewContent(input);
        if (input.ErrorResult() is { } invalid || patient is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (locked.PatientId != patient.Value)
        {
            return await PreinterviewMismatchAsync(unitOfWork, denials, recorder, locked.PatientId, EncounterTarget(encounterId));
        }

        // 2. 冪等キー（同じ職員・同じ requestId）。
        var staff = store.CurrentStaff;
        if (await store.Db.Preinterviews.AsNoTracking().SingleOrDefaultAsync(p => p.CreatedBy == staff && p.CreateRequestId == requestId, ct) is { } existing)
        {
            var first = await store.Db.PreinterviewVersions.AsNoTracking().SingleAsync(v => v.PreinterviewId == existing.Id && v.VersionNumber == 1, ct);
            var same = existing.EncounterId == encounterId && existing.PatientId == patient.Value && await SameContentAsync(store, first, content, ct);
            await unitOfWork.RollbackAsync(ct);
            return same
                ? Results.Ok(new { preinterviewId = existing.Id.Value, versionId = first.Id.Value, versionNumber = 1, encounterStatus = EncounterStatusCode(locked.Status) })
                : Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 3. 取消の受付には作らない。
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です");
        }

        // 4. 項目の有無と、中身に要る操作（入力の確かめより前。権限のない試みが 400・422 で先に返らないように）。
        var items = await LockItemsAsync(store.Db, content.Measurements.Select(m => m.ItemId), ct);
        if (items is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return PreinterviewBadRequest("measurement-item-unknown", "測定の項目がありません");
        }

        var required = RequiredOperation(content.Interview, items.Values);
        if (!await store.CanAsync(required, ct))
        {
            return await PreinterviewDenyAsync(unitOfWork, denials, recorder, required.Id, locked.PatientId, EncounterTarget(encounterId));
        }

        // 5・6. 入力の確かめ（a）（b）。
        var summary = await encounters.GetAsync(encounterId, ct) ?? throw new InvalidOperationException("ロックの下で受付が見えなくなりました。");
        var now = await records.NowAsync(ct);
        if (CheckMeasuredAt(content.MeasuredAtText!, now, summary.ServiceDate, out var measuredAt) is { } badTime)
        {
            await unitOfWork.RollbackAsync(ct);
            return badTime;
        }

        if (CheckMeasurements(content, items, new HashSet<MeasurementItemId>(), out var measurements) is { } badValue)
        {
            await unitOfWork.RollbackAsync(ct);
            return badValue;
        }

        if (CheckRanges(content, measurements) is { } outOfRange)
        {
            await unitOfWork.RollbackAsync(ct);
            return outOfRange;
        }

        // 7. 予診・版1・測定値。
        var preinterview = new PreinterviewRow
        {
            Id = PreinterviewId.New(),
            PatientId = locked.PatientId,
            EncounterId = encounterId,
            CreatedBy = staff,
            CreatedAt = now,
            CreateRequestId = requestId,
        };
        store.Db.Preinterviews.Add(preinterview);
        var version = AddVersion(store.Db, preinterview, 1, measuredAt, content.Interview, null, measurements, staff, await store.ProfessionAsync(ct), requestId, now);
        try
        {
            await store.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // 同じ requestId の作成が別々の受付に同時に届いた（受付のロックが別）。500 にせず 409 にする（6.2 の2、PI-16）。
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 8. 受付を「予診済み」に進める（受付済みのときだけ。6.6）。身長・体重だけの予診（管理栄養士・医師の測定）では進めない（16節の7 の案を採った）。
        var status = locked.Status;
        if (required == Operation.PreinterviewRecord)
        {
            var transition = await progress.PreinterviewRecordedAsync(locked, new PreinterviewVersionRef(version.Id.Value), ct);
            if (transition == EncounterTransitionResult.Cancelled)
            {
                await unitOfWork.RollbackAsync(ct);
                return Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です");
            }

            if (transition == EncounterTransitionResult.Advanced)
            {
                status = EncounterStatus.PreExamined;
            }
        }

        // 9. 監査（値・聞き取りは入れない）。
        recorder.Record(new AuditEvent(AuditAction.PreinterviewRecorded, AuditOutcome.Succeeded)
        {
            Patient = preinterview.PatientId,
            Target = PreinterviewVersionTarget(version.Id),
        });
        await unitOfWork.CommitAsync(ct);
        context.Response.Headers.Location = $"/api/encounters/{encounterId}/preinterviews";
        return Results.Json(
            new { preinterviewId = preinterview.Id.Value, versionId = version.Id.Value, versionNumber = 1, encounterStatus = EncounterStatusCode(status) },
            statusCode: StatusCodes.Status201Created);
    }

    // ---- 訂正（6.3）と取消（6.4） ----

    private static async Task<IResult> CorrectPreinterviewAsync(
        PreinterviewId preinterviewId, JsonElement body, PreinterviewStore store, RecordStore records, IEncounterProgress progress,
        IEncounterDirectory encounters, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var preinterview = await store.Db.Preinterviews.AsNoTracking().SingleOrDefaultAsync(p => p.Id == preinterviewId, ct);
        if (preinterview is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "expectedVersionNumber", "reason", "measuredAt", "interview", "measurements");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var expected = ReadExpectedVersionNumber(input);
        var reason = ReadReason(input);
        var content = ReadPreinterviewContent(input);
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (preinterview.PatientId != patient.Value || preinterview.EncounterId != encounter.Value)
        {
            return await PreinterviewMismatchAsync(unitOfWork, denials, recorder, preinterview.PatientId, PreinterviewTarget(preinterview.Id));
        }

        _ = await progress.LockAsync(preinterview.EncounterId, ct) ?? throw new InvalidOperationException("予診の受付が見えません。");
        var staff = store.CurrentStaff;
        if (await store.Db.PreinterviewVersions.AsNoTracking().SingleOrDefaultAsync(v => v.RecordedBy == staff && v.RequestId == requestId, ct) is { } done)
        {
            var same = done.PreinterviewId == preinterview.Id && done.VersionNumber > 1 && string.Equals(done.CorrectionReason, reason, StringComparison.Ordinal)
                && await SameContentAsync(store, done, content, ct);
            await unitOfWork.RollbackAsync(ct);
            return same
                ? Results.Ok(new { preinterviewId = preinterview.Id.Value, versionId = done.Id.Value, versionNumber = done.VersionNumber })
                : Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        if (await store.Db.PreinterviewVoidings.AsNoTracking().AnyAsync(v => v.PreinterviewId == preinterview.Id, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "preinterview-voided", "この予診は取り消されています");
        }

        if (preinterview.CreatedBy != staff)
        {
            return await PreinterviewDenyAsync(unitOfWork, denials, recorder, "preinterview.correct", preinterview.PatientId, PreinterviewTarget(preinterview.Id),
                Problem(StatusCodes.Status403Forbidden, "not-preinterview-author", "この予診は別の職員が記録したので、訂正・取消できません"));
        }

        var current = await store.CurrentVersionAsync(preinterview.Id, ct);
        if (current.VersionNumber != expected)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "version-not-latest", "ほかの訂正が先に保存されています", new() { ["currentVersionNumber"] = current.VersionNumber });
        }

        // 4. 権限を今の版と新しい中身の両方に当てる（入力の確かめより前）。
        var currentItems = (await store.MeasurementsAsync([current.Id], ct))[current.Id].Select(m => m.Item).ToList();
        var items = await LockItemsAsync(store.Db, content.Measurements.Select(m => m.ItemId), ct);
        if (items is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return PreinterviewBadRequest("measurement-item-unknown", "測定の項目がありません");
        }

        var required = RequiredOperation(current.Interview, currentItems) == Operation.PreinterviewRecord ? Operation.PreinterviewRecord
            : RequiredOperation(content.Interview, items.Values);
        if (!await store.CanAsync(required, ct))
        {
            return await PreinterviewDenyAsync(unitOfWork, denials, recorder, required.Id, preinterview.PatientId, PreinterviewTarget(preinterview.Id));
        }

        if (reason is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return PreinterviewBadRequest("correction-reason-required", "訂正の理由を入れてください");
        }

        var summary = await encounters.GetAsync(preinterview.EncounterId, ct) ?? throw new InvalidOperationException("予診の受付が見えません。");
        var now = await records.NowAsync(ct);
        var carried = currentItems.Select(i => i.Id).ToHashSet();
        if (CheckMeasuredAt(content.MeasuredAtText!, now, summary.ServiceDate, out var measuredAt) is { } badTime)
        {
            await unitOfWork.RollbackAsync(ct);
            return badTime;
        }

        if (CheckMeasurements(content, items, carried, out var measurements) is { } badValue)
        {
            await unitOfWork.RollbackAsync(ct);
            return badValue;
        }

        if (CheckRanges(content, measurements) is { } outOfRange)
        {
            await unitOfWork.RollbackAsync(ct);
            return outOfRange;
        }

        // 5. 新しい版（前の版は書き換えない）。受付の状態は変えない。
        var version = AddVersion(store.Db, preinterview, current.VersionNumber + 1, measuredAt, content.Interview, reason, measurements, staff,
            await store.ProfessionAsync(ct), requestId, now);
        await store.Db.SaveChangesAsync(ct);
        recorder.Record(new AuditEvent(AuditAction.PreinterviewCorrected, AuditOutcome.Succeeded)
        {
            Patient = preinterview.PatientId,
            Target = PreinterviewVersionTarget(version.Id),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { preinterviewId = preinterview.Id.Value, versionId = version.Id.Value, versionNumber = version.VersionNumber });
    }

    private static async Task<IResult> VoidPreinterviewAsync(
        PreinterviewId preinterviewId, JsonElement body, PreinterviewStore store, RecordStore records, IEncounterProgress progress,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var preinterview = await store.Db.Preinterviews.AsNoTracking().SingleOrDefaultAsync(p => p.Id == preinterviewId, ct);
        if (preinterview is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "expectedVersionNumber", "reason");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var expected = ReadExpectedVersionNumber(input);
        var reason = ReadReason(input);
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (preinterview.PatientId != patient.Value || preinterview.EncounterId != encounter.Value)
        {
            return await PreinterviewMismatchAsync(unitOfWork, denials, recorder, preinterview.PatientId, PreinterviewTarget(preinterview.Id));
        }

        _ = await progress.LockAsync(preinterview.EncounterId, ct) ?? throw new InvalidOperationException("予診の受付が見えません。");
        var staff = store.CurrentStaff;
        if (await store.Db.PreinterviewVoidings.AsNoTracking().SingleOrDefaultAsync(v => v.PreinterviewId == preinterview.Id, ct) is { } voided)
        {
            var same = voided.VoidedBy == staff && voided.RequestId == requestId;
            await unitOfWork.RollbackAsync(ct);
            return same
                ? Results.Ok(new { preinterviewId = preinterview.Id.Value, voidedAt = voided.VoidedAt })
                : Problem(StatusCodes.Status409Conflict, "preinterview-voided", "この予診は既に取り消されています");
        }

        if (preinterview.CreatedBy != staff)
        {
            return await PreinterviewDenyAsync(unitOfWork, denials, recorder, "preinterview.void", preinterview.PatientId, PreinterviewTarget(preinterview.Id),
                Problem(StatusCodes.Status403Forbidden, "not-preinterview-author", "この予診は別の職員が記録したので、訂正・取消できません"));
        }

        var current = await store.CurrentVersionAsync(preinterview.Id, ct);
        if (current.VersionNumber != expected)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "version-not-latest", "ほかの訂正が先に保存されています", new() { ["currentVersionNumber"] = current.VersionNumber });
        }

        var currentItems = (await store.MeasurementsAsync([current.Id], ct))[current.Id].Select(m => m.Item).ToList();
        var required = RequiredOperation(current.Interview, currentItems);
        if (!await store.CanAsync(required, ct))
        {
            return await PreinterviewDenyAsync(unitOfWork, denials, recorder, required.Id, preinterview.PatientId, PreinterviewTarget(preinterview.Id));
        }

        if (reason is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return PreinterviewBadRequest("void-reason-required", "取消の理由を入れてください");
        }

        var now = await records.NowAsync(ct);
        store.Db.PreinterviewVoidings.Add(new PreinterviewVoidingRow
        {
            Id = Guid.NewGuid(),
            PreinterviewId = preinterview.Id,
            PatientId = preinterview.PatientId,
            EncounterId = preinterview.EncounterId,
            Reason = reason,
            VoidedAt = now,
            VoidedBy = staff,
            RequestId = requestId,
        });
        await store.Db.SaveChangesAsync(ct);

        // 受付の状態は変えない（「予診済み」のまま。6.4 の4）。
        recorder.Record(new AuditEvent(AuditAction.PreinterviewVoided, AuditOutcome.Succeeded)
        {
            Patient = preinterview.PatientId,
            Target = PreinterviewTarget(preinterview.Id),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { preinterviewId = preinterview.Id.Value, voidedAt = now });
    }

    // ---- 読み（6.5・6.5.1。管理栄養士の絞り込みは 6.8） ----

    /// <summary>
    /// 版1つの応答の形。管理栄養士（<see cref="PreinterviewReadScope.HeightWeightOnly"/>）には身長・体重の標準の項目の測定値だけを返し、聞き取り・ほかの測定値・
    /// 訂正の理由の欄を外して <c>withheld = true</c> を付ける。範囲の写し・確かめの印・計算値は誰にも返さない（3.3・10節）。
    /// </summary>
    internal static Dictionary<string, object?> PreinterviewVersionJson(
        PreinterviewVersionRow v, List<(PreinterviewMeasurementRow Row, MeasurementItemRow Item)> measurements, PreinterviewReadScope scope, Func<StaffId, object> names)
    {
        var shown = scope == PreinterviewReadScope.Full ? measurements : measurements.Where(m => MeasurementCodes.IsHeightOrWeight(m.Item.StandardKind)).ToList();
        var json = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["versionId"] = v.Id.Value,
            ["versionNumber"] = v.VersionNumber,
            ["measuredAt"] = v.MeasuredAt,
            ["recordedAt"] = v.RecordedAt,
            ["recordedBy"] = names(v.RecordedBy),
            ["profession"] = v.RecordedProfession,
            ["measurements"] = shown.Select(m => new
            {
                measurementId = m.Row.Id,
                itemId = m.Item.Id.Value,
                itemName = m.Item.Name,
                standardKind = m.Item.StandardKind,
                unit = m.Row.Unit,
                value = MeasurementValue.Format(m.Row.Value, m.Row.DecimalPlaces),
            }).ToList(),
        };
        if (scope == PreinterviewReadScope.Full)
        {
            json["interview"] = v.Interview;
            json["correctionReason"] = v.CorrectionReason;
        }
        else
        {
            json["withheld"] = true;
        }

        return json;
    }

    internal static object? PreinterviewVoidingJson(PreinterviewVoidingRow? voiding, PreinterviewReadScope scope, Func<StaffId, object> names) =>
        voiding is null ? null
        : scope == PreinterviewReadScope.Full ? new { voidedAt = voiding.VoidedAt, voidedBy = names(voiding.VoidedBy), reason = voiding.Reason }
        : new { voidedAt = voiding.VoidedAt, voidedBy = names(voiding.VoidedBy) };

    private static async Task<IResult> ListPreinterviewsAsync(
        EncounterId encounterId, string? patientId, string? accessReason, PreinterviewStore store, RecordStore records, IEncounterDirectory encounters,
        IStaffDirectory staffDirectory, IPatientAccessAudit access, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        var now = await records.NowAsync(ct);
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (!PatientId.TryParse(patientId, out var patient))
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["patientId"] = ["患者の指定が正しくありません"] });
        }

        if (summary.PatientId != patient)
        {
            return await PreinterviewMismatchAsync(unitOfWork, denials, recorder, summary.PatientId, EncounterTarget(encounterId));
        }

        var hasVisitToday = summary.ServiceDate == RecordStore.ServiceDateOf(now) && summary.Status != EncounterStatus.Cancelled;
        switch (await access.OpenAsync(summary.PatientId, hasVisitToday, accessReason, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
        }

        var scope = await store.ReadScopeAsync(ct);
        var preinterviews = await store.Db.Preinterviews.AsNoTracking().Where(p => p.EncounterId == encounterId).ToListAsync(ct);
        var ids = preinterviews.Select(p => p.Id).ToList();
        var versions = await store.Db.PreinterviewVersions.AsNoTracking().Where(v => ids.Contains(v.PreinterviewId)).ToListAsync(ct);
        var current = versions.GroupBy(v => v.PreinterviewId).Select(g => g.MaxBy(v => v.VersionNumber)!).ToList();
        var measurements = await store.MeasurementsAsync(current.Select(v => v.Id).ToList(), ct);
        var voidings = await store.Db.PreinterviewVoidings.AsNoTracking().Where(x => ids.Contains(x.PreinterviewId)).ToListAsync(ct);
        var names = await StaffRefsAsync(staffDirectory, current.Select(v => v.RecordedBy).Concat(voidings.Select(x => x.VoidedBy)), ct);
        var rows = current
            .Where(v => scope == PreinterviewReadScope.Full || measurements[v.Id].Any(m => MeasurementCodes.IsHeightOrWeight(m.Item.StandardKind)))
            .OrderBy(v => v.MeasuredAt).ThenBy(v => v.PreinterviewId.Value)
            .Select(v =>
            {
                var json = PreinterviewVersionJson(v, measurements[v.Id], scope, names);
                json["preinterviewId"] = v.PreinterviewId.Value;
                json["voiding"] = PreinterviewVoidingJson(voidings.SingleOrDefault(x => x.PreinterviewId == v.PreinterviewId), scope, names);
                return json;
            }).ToList();
        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す
        return Results.Ok(new { patientId = summary.PatientId.Value, encounterId = encounterId.Value, preinterviews = rows });
    }

    private static async Task<IResult> ListPreinterviewVersionsAsync(
        PreinterviewId preinterviewId, string? patientId, string? encounterId, string? accessReason, PreinterviewStore store, RecordStore records,
        IEncounterDirectory encounters, IStaffDirectory staffDirectory, IPatientAccessAudit access, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct)
    {
        var now = await records.NowAsync(ct);
        var preinterview = await store.Db.Preinterviews.AsNoTracking().SingleOrDefaultAsync(p => p.Id == preinterviewId, ct);
        if (preinterview is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (!PatientId.TryParse(patientId, out var patient) || !EncounterId.TryParse(encounterId, out var encounter))
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["patientId"] = ["患者・受付の指定が正しくありません"] });
        }

        if (preinterview.PatientId != patient || preinterview.EncounterId != encounter)
        {
            return await PreinterviewMismatchAsync(unitOfWork, denials, recorder, preinterview.PatientId, PreinterviewTarget(preinterview.Id));
        }

        var scope = await store.ReadScopeAsync(ct);
        var versions = await store.Db.PreinterviewVersions.AsNoTracking().Where(v => v.PreinterviewId == preinterview.Id).OrderBy(v => v.VersionNumber).ToListAsync(ct);
        var measurements = await store.MeasurementsAsync(versions.Select(v => v.Id).ToList(), ct);
        if (scope != PreinterviewReadScope.Full && !versions.Any(v => measurements[v.Id].Any(m => MeasurementCodes.IsHeightOrWeight(m.Item.StandardKind))))
        {
            // 身長・体重の測定値を一度も持たない予診は、管理栄養士には存在しないときと同じ本文（6.8）。
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var summary = await encounters.GetAsync(preinterview.EncounterId, ct) ?? throw new InvalidOperationException("予診の受付が見えません。");
        var hasVisitToday = summary.ServiceDate == RecordStore.ServiceDateOf(now) && summary.Status != EncounterStatus.Cancelled;
        switch (await access.OpenAsync(preinterview.PatientId, hasVisitToday, accessReason, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
        }

        var voiding = await store.Db.PreinterviewVoidings.AsNoTracking().SingleOrDefaultAsync(x => x.PreinterviewId == preinterview.Id, ct);
        var names = await StaffRefsAsync(staffDirectory, versions.Select(v => v.RecordedBy).Concat(voiding is null ? [] : [voiding.VoidedBy]), ct);
        var rows = versions.Select(v => PreinterviewVersionJson(v, measurements[v.Id], scope, names)).ToList();
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            patientId = preinterview.PatientId.Value,
            encounterId = preinterview.EncounterId.Value,
            preinterviewId = preinterview.Id.Value,
            versions = rows,
            voiding = PreinterviewVoidingJson(voiding, scope, names),
        });
    }

    // ---- 測定の項目（7.1） ----

    private static Dictionary<string, object?> MeasurementItemJson(MeasurementItemRow i) => new()
    {
        ["itemId"] = i.Id.Value,
        ["code"] = i.Code,
        ["standardKind"] = i.StandardKind,
        ["name"] = i.Name,
        ["unit"] = i.Unit,
        ["decimalPlaces"] = i.DecimalPlaces,
        ["rangeLow"] = i.RangeLow is { } low ? MeasurementValue.Format(low, i.DecimalPlaces) : null,
        ["rangeHigh"] = i.RangeHigh is { } high ? MeasurementValue.Format(high, i.DecimalPlaces) : null,
        ["displayOrder"] = i.DisplayOrder,
        ["active"] = i.Active,
        ["revision"] = i.Revision,
    };

    /// <summary>
    /// 項目の一覧。設定を読める職員（settings.read）にだけ、最後に変えた職員と日時（lastChange）を付ける（17.5。履歴の行がない項目は null）。
    /// 予診の入力のために読む職員の応答には、欄ごと出さない。
    /// </summary>
    private static async Task<IResult> ListMeasurementItemsAsync(string? includeInactive, PreinterviewStore store, IStaffDirectory staffDirectory, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        bool all;
        switch (includeInactive)
        {
            case null or "false":
                all = false;
                break;
            case "true":
                all = true;
                break;
            default:
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["includeInactive"] = ["指定が正しくありません"] });
        }

        await unitOfWork.BeginAsync(ct);
        var items = await store.Db.MeasurementItems.AsNoTracking().Where(i => all || i.Active).OrderBy(i => i.DisplayOrder).ThenBy(i => i.Code).ToListAsync(ct);
        var rows = items.Select(MeasurementItemJson).ToList();
        if (await store.CanAsync(Operation.SettingsRead, ct))
        {
            var changes = store.Db.MeasurementItemChanges.AsNoTracking();
            var latest = (await changes.Where(c => !changes.Any(o => o.ItemId == c.ItemId && o.Revision > c.Revision))
                .Select(c => new { c.ItemId, c.ChangedAt, c.ChangedBy }).ToListAsync(ct)).ToLookup(c => c.ItemId);
            var names = await StaffRefsAsync(staffDirectory, latest.SelectMany(g => g.Select(c => c.ChangedBy)), ct);
            foreach (var (row, item) in rows.Zip(items))
            {
                row["lastChange"] = latest[item.Id].FirstOrDefault() is { } c ? new { changedAt = c.ChangedAt, changedBy = names(c.ChangedBy) } : null;
            }
        }

        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new { items = rows });
    }

    private static bool TryReadRange(RequestBody input, string name, int decimalPlaces, out decimal? value)
    {
        value = null;
        if (input.Element(name) is not { } element)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Number || !MeasurementValue.TryParse(element.GetRawText(), decimalPlaces, out var parsed))
        {
            input.Errors[name] = ["範囲の値が正しくありません（0以上、項目の小数の桁まで）"];
            return false;
        }

        value = parsed.Value;
        return true;
    }

    /// <summary>新しい項目の名前（17.3）。後から変えられないので、見えない文字・行の区切りを入口で断る。</summary>
    private static string? ReadNewItemName(RequestBody input)
    {
        var name = input.String("name", "名前は文字で入れてください")?.Trim();
        if (name is null || !MeasurementItemNames.IsValidNew(name))
        {
            input.Errors["name"] = ["名前は1〜40文字で、改行や見えない文字を使わずに入れてください"];
            return null;
        }

        return name;
    }

    /// <summary>
    /// 同じに見える名前の照らし（17.4）。相手は、使っているほかの項目と、標準の7つの名前。同じなら 409（相手が項目なら itemId を付ける）。
    /// 項目の勧告ロック（<see cref="RecordStore.LockMeasurementItemsAsync"/>）を取った後に呼ぶ。
    /// </summary>
    private static async Task<IResult?> CheckSameNameAsync(RecordsDbContext db, string name, MeasurementItemId? self, CancellationToken ct)
    {
        var key = MeasurementItemNames.LookKey(name);
        var inUse = await db.MeasurementItems.AsNoTracking().Where(i => i.Active).OrderBy(i => i.DisplayOrder).ThenBy(i => i.Code)
            .Select(i => new { i.Id, i.Name }).ToListAsync(ct);
        var same = inUse.FirstOrDefault(i => i.Id != self && MeasurementItemNames.LookKey(i.Name) == key);
        if (same is null && !MeasurementItemNames.LooksLikeStandard(name))
        {
            return null;
        }

        return Problem(StatusCodes.Status409Conflict, "measurement-item-name-exists", "同じ名前に見える測定の項目があります",
            same is null ? null : new() { ["itemId"] = same.Id.Value });
    }

    private static int ReadDisplayOrder(RequestBody input)
    {
        if (input.Element("displayOrder") is { ValueKind: JsonValueKind.Number } e && e.TryGetInt32(out var n) && n is >= 0 and <= 100000)
        {
            return n;
        }

        input.Errors["displayOrder"] = ["表示の順が正しくありません"];
        return 0;
    }

    private static void CheckRangePair(RequestBody input, decimal? low, decimal? high)
    {
        if ((low is null) != (high is null) || (low is { } l && high is { } h && l > h))
        {
            input.Errors["rangeLow"] = ["範囲は下限と上限の両方を、下限 ≦ 上限で入れてください（使わないなら両方を空に）"];
        }
    }

    private static async Task RecordItemChangeAsync(RecordsDbContext db, IAuditRecorder recorder, MeasurementItemRow item, string kind, StaffId staff, DateTimeOffset now, CancellationToken ct)
    {
        var change = new MeasurementItemChangeRow
        {
            Id = Guid.NewGuid(),
            ItemId = item.Id,
            Kind = kind,
            Name = item.Name,
            RangeLow = item.RangeLow,
            RangeHigh = item.RangeHigh,
            DisplayOrder = item.DisplayOrder,
            Active = item.Active,
            Revision = item.Revision,
            ChangedAt = now,
            ChangedBy = staff,
        };
        db.MeasurementItemChanges.Add(change);
        await db.SaveChangesAsync(ct);
        recorder.Record(new AuditEvent(AuditAction.MeasurementItemChanged, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.MeasurementItemChange, AuditTargetId.From(change.Id)),
        });
    }

    private static async Task<IResult> CreateMeasurementItemAsync(JsonElement body, RecordStore records, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "requestId", "code", "name", "standardKind", "unit", "decimalPlaces", "displayOrder", "rangeLow", "rangeHigh");
        _ = ReadRequestId(input);
        var code = input.String("code", "符号が正しくありません");
        if (code is null || code.Length is 0 or > 40 || !code.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
        {
            input.Errors["code"] = ["符号は英小文字・数字・下線の1〜40文字で入れてください"];
        }

        var name = ReadNewItemName(input);
        string? kindCode = null;
        StandardMeasurementKind? kind = null;
        if (input.Has("standardKind"))
        {
            kindCode = input.String("standardKind", "標準の種類が正しくありません");
            if (MeasurementCodes.TryParseKind(kindCode, out var k))
            {
                kind = k;
            }
            else
            {
                input.Errors["standardKind"] = ["標準の種類が正しくありません"];
            }
        }

        var unitCode = input.String("unit", "単位が正しくありません");
        if (!MeasurementCodes.TryParseUnit(unitCode, out var unit))
        {
            input.Errors["unit"] = ["単位が正しくありません"];
        }

        short places = 0;
        if (input.Element("decimalPlaces") is { ValueKind: JsonValueKind.Number } p && p.TryGetInt16(out var pl) && pl is >= 0 and <= 2)
        {
            places = pl;
        }
        else
        {
            input.Errors["decimalPlaces"] = ["小数の桁は0〜2で入れてください"];
        }

        if (kind is { } standard && input.Errors.Count == 0)
        {
            var (standardName, standardUnit, standardPlaces) = MeasurementCodes.Standard(standard);
            if (!string.Equals(name, standardName, StringComparison.Ordinal))
            {
                input.Errors["name"] = [$"この標準の種類の名前は「{standardName}」です"];
            }

            if (standardUnit != unit || standardPlaces != places)
            {
                input.Errors["unit"] = ["標準の種類の単位・小数の桁と違います"];
            }
        }

        var order = ReadDisplayOrder(input);
        TryReadRange(input, "rangeLow", places, out var low);
        TryReadRange(input, "rangeHigh", places, out var high);
        CheckRangePair(input, low, high);
        if (input.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        var now = await records.NowAsync(ct);
        await records.LockMeasurementItemsAsync(ct);

        // 符号の重なりを先に見る。応答が届かず送り直したときに、自分が足した項目と名前が重なったと答えないため（17.4）。
        if (await records.Db.MeasurementItems.AsNoTracking().SingleOrDefaultAsync(i => i.Code == code, ct) is { } existing)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "measurement-item-code-exists", "同じ符号の測定の項目があります", new() { ["itemId"] = existing.Id.Value });
        }

        if (kind is not null && await records.Db.MeasurementItems.AsNoTracking().AnyAsync(i => i.Active && i.StandardKind == kindCode, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "measurement-item-standard-kind-exists", "同じ標準の種類の有効な項目があります");
        }

        // 標準の項目には当てない（種類の重なりで守る。前からある同じ名前の独自の項目のために、標準の項目を足せなくしない）。
        if (kind is null && await CheckSameNameAsync(records.Db, name!, null, ct) is { } sameName)
        {
            await unitOfWork.RollbackAsync(ct);
            return sameName;
        }

        var item = new MeasurementItemRow
        {
            Id = MeasurementItemId.New(),
            Code = code!,
            StandardKind = kindCode,
            Name = name!,
            Unit = MeasurementCodes.Code(unit),
            DecimalPlaces = places,
            RangeLow = low,
            RangeHigh = high,
            DisplayOrder = order,
        };
        records.Db.MeasurementItems.Add(item);
        await records.Db.SaveChangesAsync(ct);
        await RecordItemChangeAsync(records.Db, recorder, item, "created", records.CurrentStaff, now, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Json(MeasurementItemJson(item), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> AddStandardMeasurementItemsAsync(RecordStore records, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        var now = await records.NowAsync(ct);
        await records.LockMeasurementItemsAsync(ct);
        var added = await AddStandardItemsAsync(records.Db, ct);
        foreach (var item in added)
        {
            await RecordItemChangeAsync(records.Db, recorder, item, "created", records.CurrentStaff, now, ct);
        }

        var items = await records.Db.MeasurementItems.AsNoTracking().Where(i => i.Active).OrderBy(i => i.DisplayOrder).ThenBy(i => i.Code).ToListAsync(ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { added = added.Count, items = items.Select(MeasurementItemJson).ToList() });
    }

    /// <summary>
    /// 有効な標準の項目がない種類だけを、範囲なしで足す（何度呼んでも同じ。7.1）。符号は種類の符号（使っていれば末尾に番号を足す）。
    /// 呼ぶ前に、項目の勧告ロック（<see cref="RecordStore.LockMeasurementItemsAsync(RecordsDbContext, TenantId, CancellationToken)"/>）を取る。
    /// 開発用の架空の医療機関の準備（--seed-dev-data）からも使う。
    /// </summary>
    internal static async Task<IReadOnlyList<MeasurementItemRow>> AddStandardItemsAsync(RecordsDbContext db, CancellationToken ct)
    {
        var existing = await db.MeasurementItems.AsNoTracking().ToListAsync(ct);
        var added = new List<MeasurementItemRow>();
        var order = 10;
        foreach (var kind in Enum.GetValues<StandardMeasurementKind>())
        {
            var kindCode = MeasurementCodes.Code(kind);
            if (existing.Any(i => i.Active && i.StandardKind == kindCode))
            {
                order += 10;
                continue;
            }

            var code = kindCode;
            for (var n = 2; existing.Any(i => i.Code == code) || added.Any(i => i.Code == code); n++)
            {
                code = kindCode + "_" + n.ToString(CultureInfo.InvariantCulture);
            }

            var (name, unit, places) = MeasurementCodes.Standard(kind);
            var item = new MeasurementItemRow
            {
                Id = MeasurementItemId.New(),
                Code = code,
                StandardKind = kindCode,
                Name = name,
                Unit = MeasurementCodes.Code(unit),
                DecimalPlaces = places,
                DisplayOrder = order,
            };
            db.MeasurementItems.Add(item);
            added.Add(item);
            order += 10;
        }

        await db.SaveChangesAsync(ct);
        return added;
    }

    private static async Task<IResult> UpdateMeasurementItemAsync(
        MeasurementItemId itemId, JsonElement body, RecordStore records, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        var now = await records.NowAsync(ct);
        await records.LockMeasurementItemsAsync(ct); // 順は「勧告ロック → 行」
        var item = await records.Db.MeasurementItems.FromSql($"SELECT * FROM records.measurement_item WHERE id = {itemId.Value} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (item is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 変えられない欄。本文は RequestBody を通して読む（UTF-8 として読めない項目の名前・値を 500 にしない）。
        var input = RequestBody.Read(body, "name", "displayOrder", "active", "rangeLow", "rangeHigh", "expectedRevision", "unit", "decimalPlaces", "code", "standardKind");
        if (input.Contains("unit") || input.Contains("decimalPlaces") || input.Contains("code") || input.Contains("standardKind"))
        {
            await unitOfWork.RollbackAsync(ct);
            return PreinterviewBadRequest("measurement-item-immutable-field", "単位・小数の桁・符号・標準の種類は変えられません。新しい項目を作ってください");
        }

        // 名前は、保存してあるものと文字がすべて同じときだけ通す（17.2、ADR-0066）。変えると、確定した過去の予診の表示も変わるため。
        // 前後の空白を削らず、長さ・文字も検査しない（#1244 の前にできた名前の項目も、読んだ名前のままなら範囲や「使わない」を変えられる）。
        var name = input.String("name", "名前は文字で入れてください");
        if (name is null)
        {
            input.Errors.TryAdd("name", ["名前を入れてください"]);
        }
        else if (!string.Equals(name, item.Name, StringComparison.Ordinal))
        {
            await unitOfWork.RollbackAsync(ct);
            return PreinterviewBadRequest("measurement-item-immutable-field", "名前は変えられません。新しい項目を作ってください", new() { ["field"] = "name" });
        }

        var order = ReadDisplayOrder(input);
        if (input.Element("active") is not { ValueKind: JsonValueKind.True or JsonValueKind.False })
        {
            input.Errors["active"] = ["有効かどうかを入れてください"];
        }

        var active = input.Bool("active", "有効かどうかを入れてください");
        TryReadRange(input, "rangeLow", item.DecimalPlaces, out var low);
        TryReadRange(input, "rangeHigh", item.DecimalPlaces, out var high);
        CheckRangePair(input, low, high);
        var expected = input.Element("expectedRevision") is { ValueKind: JsonValueKind.Number } r && r.TryGetInt32(out var rev) ? rev : 0;
        if (expected < 1)
        {
            input.Errors["expectedRevision"] = ["版の指定が正しくありません"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        if (item.Revision != expected)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "measurement-item-revision-conflict", "ほかの変更が先に保存されています", new() { ["revision"] = item.Revision });
        }

        if (active && !item.Active && item.StandardKind is { } kindCode
            && await records.Db.MeasurementItems.AsNoTracking().AnyAsync(i => i.Id != item.Id && i.Active && i.StandardKind == kindCode, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "measurement-item-standard-kind-exists", "同じ標準の種類の有効な項目があります");
        }

        if (active && !item.Active && MeasurementItemNames.NeedsNameCheck(item) && await CheckSameNameAsync(records.Db, item.Name, item.Id, ct) is { } sameName)
        {
            await unitOfWork.RollbackAsync(ct);
            return sameName;
        }

        // 受け取った名前は行に入れない（上で同じことを確かめただけ）。
        item.DisplayOrder = order;
        item.Active = active;
        item.RangeLow = low;
        item.RangeHigh = high;
        item.Revision++;
        await records.Db.SaveChangesAsync(ct);
        await RecordItemChangeAsync(records.Db, recorder, item, "updated", records.CurrentStaff, now, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(MeasurementItemJson(item));
    }
}
