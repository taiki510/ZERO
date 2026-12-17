using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;

namespace Zero.Modules.Reception;

/// <summary>
/// 予約の API（docs/specs/appointments.md 7.1・7.3・8節。#345）。
/// 口の権限は「予約の権限のどちらか」（appointment.manage.nutrition は医師・看護師・管理栄養士・医事職員が持つ）で求め、
/// appointment.manage を持たない職員（管理栄養士）は、栄養指導の予約だけを扱える（7.1節）。その 403 は拒否の記録を残し、中身を返さず、何も書かない。
/// 書き込みの口の確かめの順：認証 → 操作の権限（403）→ 入力の形（400）→ 予約があるか（404。別の医療機関の ID は存在しない ID と同じ本文）→
/// 種類による 403 → 患者の照らし（409 appointment-patient-mismatch）→ 二度押しの判定と expectedSequence の比べ → 状態による可否。
/// 作成は：入力の形（400）→ 種類による 403 → 冪等キーの照らし → 患者の実在（404）→ 診療科・担当医（422）→ 日時（422）→ 同一人物の疑いの印（409）→ 同じ日（409）。
/// 失敗の本文・ログに、メモ・理由の文・患者の氏名を写さない（8.3節）。
/// </summary>
internal static partial class AppointmentEndpoints
{
    private const int MemoMaxLength = 500;
    private const int ReasonMaxLength = 200;
    private const int PatientHistoryDays = 90;
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    private static readonly string[] ContentFields = ["serviceDate", "startTime", "durationMinutes", "departmentId", "attendingPhysician", "kind", "memo"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/appointments", ListAsync).RequireOperation(Operation.NutritionAppointmentManageView);
        api.MapGet("/patients/{patientId}/appointments", PatientAppointmentsAsync).RequireOperation(Operation.NutritionAppointmentManageView);
        api.MapGet("/appointments/{appointmentId}", GetAsync).RequireOperation(Operation.NutritionAppointmentManageView);
        api.MapPost("/appointments", CreateAsync).RequireOperation(Operation.NutritionAppointmentManage);
        api.MapPost("/appointments/{appointmentId}/change", ChangeAsync).RequireOperation(Operation.NutritionAppointmentManage);
        api.MapPost("/appointments/{appointmentId}/no-show", NoShowAsync).RequireOperation(Operation.NutritionAppointmentManage);
        api.MapPost("/appointments/{appointmentId}/revert-no-show", RevertNoShowAsync).RequireOperation(Operation.NutritionAppointmentManage);
        api.MapPost("/appointments/{appointmentId}/cancel", CancelAsync).RequireOperation(Operation.NutritionAppointmentManage);
    }

    [GeneratedRegex(@"^([01][0-9]|2[0-3]):[0-5][0-9]\z", RegexOptions.CultureInvariant)]
    private static partial Regex TimePattern();

    // ---- 共通 ----

    private static IResult Problem(int status, string type, string title, Dictionary<string, object?>? extra = null, bool withStatus = true)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "urn:zero:problem:" + type,
            ["title"] = title,
        };
        if (withStatus)
        {
            body["status"] = status;
        }

        foreach (var (key, value) in extra ?? [])
        {
            body[key] = value;
        }

        return Results.Json(body, contentType: "application/problem+json", statusCode: status);
    }

    /// <summary>本文の患者が予約の患者と食い違う（別のタブ・別の患者の画面）。本文に予約の実際の患者・状態・番号を入れない（7.1節）。</summary>
    private static IResult PatientMismatch() =>
        Problem(StatusCodes.Status409Conflict, "appointment-patient-mismatch", "開いている患者と予約の患者が違います。患者を開き直してください");

    private static IResult Changed(AppointmentStateRow state) =>
        Problem(StatusCodes.Status409Conflict, "appointment-changed", "予約が別の操作で変わりました。読み直してください",
            new() { ["appointmentStatus"] = state.Status, ["lastSequence"] = state.LastSequence });

    private static IResult TransitionNotAllowed() =>
        Problem(StatusCodes.Status409Conflict, "appointment-transition-not-allowed", "今の予約の状態では、この操作はできません");

    private static IResult WriteResult(AppointmentId id, string status, int lastSequence) =>
        Results.Ok(new { appointmentId = id.Value, status, lastSequence });

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Hm(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>予約の日時（Asia/Tokyo の日付と時刻）が今より前か。</summary>
    private static bool InPast(DateOnly date, TimeOnly time, DateTimeOffset now) =>
        date.ToDateTime(time) < TimeZoneInfo.ConvertTime(now, Tokyo).DateTime;

    /// <summary>
    /// 予約の権限のうち appointment.manage を持つか（持たない職員は管理栄養士で、栄養指導の予約だけを扱える。7.1節）。
    /// 職種は口の権限と同じく DB から読む（AccessMiddleware と同じ値）。
    /// </summary>
    private static Task<bool> HasFullAccessAsync(IStaffDirectory staff, AppointmentStore store, Operation operation, CancellationToken ct) =>
        staff.CanStaffPerformAsync(store.CurrentStaff, operation, ct);

    /// <summary>種類による 403。開いていたトランザクションを取り消し、拒否の記録を新しいトランザクションで書く（ADR-0012 の決定1）。中身を返さない。</summary>
    private static async Task<IResult> DenyAsync(IAuditRecorder recorder, AppointmentId? appointment)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await recorder.RecordFailureAsync(
            new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied)
            {
                Target = appointment is { } id ? new AuditTarget(AuditTargetType.Appointment, AuditTargetId.From(id.Value)) : null,
            },
            timeout.Token);
        return Results.Problem(statusCode: StatusCodes.Status403Forbidden);
    }

    private static PatientId? ReadPatientId(RequestBody input)
    {
        var text = input.String("patientId", "患者の指定が正しくありません");
        if (PatientId.TryParse(text, out var patient))
        {
            return patient;
        }

        input.Errors["patientId"] = ["患者の指定が正しくありません"];
        return null;
    }

    private static int? ReadExpectedSequence(RequestBody input)
    {
        var value = input.Int("expectedSequence", "予約の番号が正しくありません");
        if (value is >= 1)
        {
            return value;
        }

        input.Errors["expectedSequence"] = ["予約の番号が正しくありません"];
        return null;
    }

    /// <summary>理由の文（任意）。前後の空白を除き、空・200文字を超える・NUL を含むものは誤り。誤りの文に入力の値を含めない。</summary>
    private static string? ReadReason(RequestBody input)
    {
        if (!input.Has("reason"))
        {
            return null;
        }

        var trimmed = input.String("reason", "理由は文字で入れてください")?.Trim();
        if (input.Errors.ContainsKey("reason"))
        {
            return null;
        }

        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > ReasonMaxLength || trimmed.Contains('\0', StringComparison.Ordinal))
        {
            input.Errors["reason"] = [$"理由は1〜{ReasonMaxLength}文字で入れてください"];
            return null;
        }

        return trimmed;
    }

    /// <summary>本文の中身の項目（作成ではすべて、変更では送ったものだけ）。形が正しくなければ input.Errors に足す。</summary>
    private sealed record ContentInput(
        DateOnly? ServiceDate, TimeOnly? StartTime, int? DurationMinutes, DepartmentId? Department, bool PhysicianSent, StaffId? Physician,
        string? Kind, bool MemoSent, string? Memo);

    private static ContentInput ReadContent(RequestBody input, bool required)
    {
        DateOnly? date = null;
        if (required || input.Sent("serviceDate"))
        {
            if (DateOnly.TryParseExact(input.String("serviceDate", "予約の日付が正しくありません"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            {
                date = d;
            }
            else
            {
                input.Errors["serviceDate"] = ["予約の日付が正しくありません"];
            }
        }

        TimeOnly? time = null;
        if (required || input.Sent("startTime"))
        {
            var text = input.String("startTime", "開始時刻が正しくありません");
            if (text is not null && TimePattern().IsMatch(text))
            {
                time = TimeOnly.ParseExact(text, "HH:mm", CultureInfo.InvariantCulture);
            }
            else
            {
                input.Errors["startTime"] = ["開始時刻が正しくありません（時:分）"];
            }
        }

        int? duration = null;
        if (required || input.Sent("durationMinutes"))
        {
            duration = input.Int("durationMinutes", "長さが正しくありません");
            if (duration is not (>= 5 and <= 480))
            {
                input.Errors["durationMinutes"] = ["長さは5〜480分で入れてください"];
                duration = null;
            }
        }

        DepartmentId? department = null;
        if (required || input.Sent("departmentId"))
        {
            if (DepartmentId.TryParse(input.String("departmentId", "診療科が正しくありません"), out var dep))
            {
                department = dep;
            }
            else
            {
                input.Errors["departmentId"] = ["診療科が正しくありません"];
            }
        }

        StaffId? physician = null;
        var physicianSent = input.Sent("attendingPhysician");
        if (input.Has("attendingPhysician"))
        {
            if (StaffId.TryParse(input.String("attendingPhysician", "担当医が正しくありません"), out var staffId))
            {
                physician = staffId;
            }
            else
            {
                input.Errors["attendingPhysician"] = ["担当医が正しくありません"];
            }
        }

        string? kind = null;
        if (required || input.Sent("kind"))
        {
            kind = input.String("kind", "予約の種類が正しくありません");
            if (!AppointmentCodes.TryParseKind(kind, out _))
            {
                input.Errors["kind"] = ["予約の種類が正しくありません"];
                kind = null;
            }
        }

        var memoSent = input.Sent("memo");
        string? memo = null;
        if (input.Has("memo"))
        {
            memo = input.String("memo", "メモは文字で入れてください")?.Trim();
            if (memo is not null && (memo.Length > MemoMaxLength || memo.Contains('\0', StringComparison.Ordinal)))
            {
                input.Errors["memo"] = [$"メモは{MemoMaxLength}文字以内で入れてください"];
                memo = null;
            }

            memo = string.IsNullOrEmpty(memo) ? null : memo; // 空のメモは「メモなし」
        }

        return new ContentInput(date, time, duration, department, physicianSent, physician, kind, memoSent, memo);
    }

    /// <summary>患者の識別情報（受付一覧と同じ項目。住所・電話番号は持たない。8.1節）を、応答の項目に足す。</summary>
    private static void AddIdentity(Dictionary<string, object?> json, PatientBanner banner)
    {
        json["patientId"] = banner.PatientId.Value;
        json["patientNumber"] = banner.PatientNumber.ToString();
        json["name"] = banner.Name;
        json["nameKana"] = banner.NameKana;
        json["birthDate"] = Iso(banner.BirthDate);
        json["age"] = banner.Age;
        json["sex"] = ReceptionEndpoints.SexCode(banner.Sex);
        json["hasSameKana"] = banner.HasSameKana;
        json["hasActiveIdentityLink"] = banner.ActiveIdentityLinks.Count > 0;
    }

    private static async Task<Func<StaffId?, object?>> StaffRefsAsync(IStaffDirectory staff, IEnumerable<StaffId?> ids, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync(ids.OfType<StaffId>().Distinct().ToList(), ct);
        return id => id is { } s ? new { staffId = s.Value, displayName = names.TryGetValue(s, out var name) ? name : null } : null;
    }

    // ---- 作成（7.1節） ----

    private sealed record CreateRequest(
        Guid RequestId, PatientId Patient, AppointmentStore.Content Content, bool SameDayAcknowledged, bool IdentityLinkAcknowledged, EncounterId? SourceEncounter);

    private static async Task<IResult> CreateAsync(
        JsonElement body, HttpContext context, AppointmentStore store, IPatientDirectory patients, IStaffDirectory staff, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, IEncounterDirectory encounters, CancellationToken ct)
    {
        var input = RequestBody.Read(body, ["requestId", "patientId", .. ContentFields, "sameDayAcknowledged", "identityLinkAcknowledged", "sourceEncounterId"]);
        if (!Guid.TryParse(input.String("requestId", "予約の識別子が正しくありません"), out var requestId) || requestId == Guid.Empty)
        {
            input.Errors["requestId"] = ["予約の識別子が正しくありません"];
        }

        var patient = ReadPatientId(input);
        var content = ReadContent(input, required: true);
        var sameDay = input.Bool("sameDayAcknowledged", "同じ日の予約の確かめの形が正しくありません");
        var acknowledged = input.Bool("identityLinkAcknowledged", "同一人物の疑いの確かめの形が正しくありません");

        // 目安から取る予約の、目安を記録した受付（任意。next-visit-guide.md 6.6）。保存しない。
        EncounterId? source = null;
        if (input.Has("sourceEncounterId"))
        {
            if (EncounterId.TryParse(input.String("sourceEncounterId", "目安の受付の指定が正しくありません"), out var sourceId))
            {
                source = sourceId;
            }
            else
            {
                input.Errors["sourceEncounterId"] = ["目安の受付の指定が正しくありません"];
            }
        }

        if (input.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        // 種類による 403（作成は予約を読まないので、本文の種類で決める。v0.5）
        if (content.Kind != AppointmentCodes.NutritionGuidance && !await HasFullAccessAsync(staff, store, Operation.AppointmentManage, ct))
        {
            return await DenyAsync(recorder, null);
        }

        var request = new CreateRequest(requestId, patient!.Value,
            new AppointmentStore.Content(content.ServiceDate!.Value, content.StartTime!.Value, content.DurationMinutes!.Value, content.Department!.Value,
                content.Physician, content.Kind!, content.Memo),
            sameDay, acknowledged, source);
        await unitOfWork.BeginAsync(ct);
        return await CreateCoreAsync(request, context, store, patients, staff, unitOfWork, encounters, recorder, retried: false, ct);
    }

    /// <summary>
    /// 目安の受付の照らし（next-visit-guide.md 6.6 の1〜4）。冪等キーの照らしより前に置き、送り直しでも今回の本文で確かめる（別の患者の受付を添えた送り直しを 200 にしない）。
    /// 通れば null。本文に受付・目安の中身・患者を入れない。
    /// </summary>
    private static async Task<IResult?> CheckSourceEncounterAsync(
        CreateRequest request, IEncounterDirectory encounters, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        if (request.SourceEncounter is not { } sourceId)
        {
            return null;
        }

        var source = await encounters.GetAsync(sourceId, ct);
        if (source is null)
        {
            // 別の医療機関の受付も実在しない受付と同じ本文（REQ-703）。
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status404NotFound, "source-encounter-not-found", "次回の目安の受付が見つかりません");
        }

        if (source.PatientId != request.Patient)
        {
            // 取り違えの未遂（HZ-204）：何も書かず、拒否の記録を新しいトランザクションで残す（患者は受付の行の値）。
            await unitOfWork.RollbackAsync(ct);
            using var timeout = new CancellationTokenSource(DenialRecordTimeout);
            await recorder.RecordFailureAsync(
                new AuditEvent(AuditAction.ReceptionAppointmentCreated, AuditOutcome.Denied)
                {
                    Patient = source.PatientId,
                    Target = new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(sourceId.Value)),
                },
                timeout.Token);
            return Problem(StatusCodes.Status409Conflict, "appointment-source-patient-mismatch",
                "次回の目安の受付の患者と、予約の患者が違います。受付一覧から選び直してください");
        }

        if (source.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "source-encounter-cancelled", "次回の目安の受付は取り消されています");
        }

        if (request.Content.ServiceDate <= source.ServiceDate)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status422UnprocessableEntity, "appointment-not-after-source-encounter", "次回の目安の受付の日より後の日にしてください");
        }

        return null;
    }

    private static async Task<IResult> CreateCoreAsync(
        CreateRequest request, HttpContext context, AppointmentStore store, IPatientDirectory patients, IStaffDirectory staff, IUnitOfWork unitOfWork,
        IEncounterDirectory encounters, IAuditRecorder recorder, bool retried, CancellationToken ct)
    {
        if (await CheckSourceEncounterAsync(request, encounters, unitOfWork, recorder, ct) is { } sourceRejected)
        {
            return sourceRejected;
        }

        // 冪等キーの照らしは、業務の確かめより先（送り直しが、1回目に自分が作った予約に当たって 409・422 にならないように。6.6節 v0.5）。
        if (await store.ByRequestIdAsync(store.CurrentStaff, request.RequestId, ct) is { } existing)
        {
            var same = existing.Appointment.PatientId == request.Patient && AppointmentStore.Content.Of(existing.First) == request.Content;
            if (!same)
            {
                await unitOfWork.RollbackAsync(ct);
                // 先に作った予約の ID だけを返す（状態・患者の識別情報は返さない。7.1・8.1節）。本文に状態の語を出さないため status の項目も置かない。
                return Problem(StatusCodes.Status409Conflict, "request-id-reused", "この予約は既に別の内容で作っています",
                    new() { ["appointmentId"] = existing.Appointment.Id.Value }, withStatus: false);
            }

            var resentBanner = await patients.GetBannerAsync(request.Patient, ct) ?? throw new InvalidOperationException("予約の患者が見えなくなりました。");
            await unitOfWork.RollbackAsync(ct); // 何も書かない（監査も足さない。8.1節）
            return Results.Ok(CreatedJson(existing.Appointment.Id, existing.State.Status, existing.State.LastSequence, resentBanner));
        }

        if (!await patients.ExistsAsync(request.Patient, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var content = request.Content;
        if (!await store.Db.Departments.AsNoTracking().AnyAsync(d => d.Id == content.Department && d.Active, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status422UnprocessableEntity, "department-not-active", "診療科が見つからないか、使えません");
        }

        if (content.Physician is { } physician && !await staff.IsActivePhysicianAsync(physician, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status422UnprocessableEntity, "physician-not-active", "担当医が見つからないか、医師ではありません");
        }

        var (now, _) = await store.ClockAsync(ct);
        if (InPast(content.ServiceDate, content.StartTime, now))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status422UnprocessableEntity, "appointment-in-past", "今より前の日時には予約できません");
        }

        // 同一人物の疑いの印（REQ-103 の7 と同じ）：示されたうえで「この患者で予約する」と選んだときだけ作る。409 は識別情報を返さない（8.1節）。
        var banner = await patients.GetBannerAsync(request.Patient, ct) ?? throw new InvalidOperationException("予約の患者が見えなくなりました。");
        var linked = banner.ActiveIdentityLinks.Count > 0;
        if (linked && !request.IdentityLinkAcknowledged)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "identity-link-acknowledgement-required", "同一人物の疑いの印がある患者です。この患者で予約するか確かめてください");
        }

        if (!request.SameDayAcknowledged && await SameDayConflictAsync(store, staff, request.Patient, content.ServiceDate, null, ct) is { } conflict)
        {
            // 同じ requestId の同時送信で、先の要求が冪等キーの照らしの後・ここの前にコミットすると、自分の先の予約に当たって 409 になる。
            // 409 を返す前に冪等キーを照らし直し（READ COMMITTED なので、この文はコミット済みの行を見る）、見えたら初めからやり直して送り直しの扱いにする（6.6節）。
            if (!retried && await store.ByRequestIdAsync(store.CurrentStaff, request.RequestId, ct) is not null)
            {
                await unitOfWork.RollbackAsync(ct);
                await unitOfWork.BeginAsync(ct);
                return await CreateCoreAsync(request, context, store, patients, staff, unitOfWork, encounters, recorder, retried: true, ct);
            }

            await unitOfWork.RollbackAsync(ct);
            return conflict;
        }

        AppointmentId id;
        try
        {
            id = await store.InsertAsync(request.Patient, linked && request.IdentityLinkAcknowledged, request.RequestId, content, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && !retried)
        {
            // 同じ requestId を同時に送った。やり直して同じ鍵の結果を読み直す（visit-flow.md 6.0 の最後の決まり）。
            await unitOfWork.RollbackAsync(ct);
            await unitOfWork.BeginAsync(ct);
            return await CreateCoreAsync(request, context, store, patients, staff, unitOfWork, encounters, recorder, retried: true, ct);
        }

        await unitOfWork.CommitAsync(ct);
        context.Response.Headers.Location = $"/api/appointments/{id}";
        return Results.Json(CreatedJson(id, AppointmentCodes.Booked, 1, banner), statusCode: StatusCodes.Status201Created);
    }

    /// <summary>作成の 201・送り直しの 200：予約ID・状態・番号と、予約した患者の識別情報（一覧の行と同じ項目。住所・電話番号は返さない。8.1節）。</summary>
    private static Dictionary<string, object?> CreatedJson(AppointmentId id, string status, int lastSequence, PatientBanner banner)
    {
        var json = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["appointmentId"] = id.Value,
            ["status"] = status,
            ["lastSequence"] = lastSequence,
        };
        AddIdentity(json, banner);
        return json;
    }

    /// <summary>
    /// 同じ患者・同じ日の、取り消し・来院せずでない予約があれば 409（ID・時刻・種類だけを返す。患者の識別情報は返さない。8.1節）。
    /// appointment.manage を持たない職員（管理栄養士）には、栄養指導の予約だけを数えて返す（一覧と同じく、ほかの種類はあることも知らせない。7.1節。#385）。
    /// 絞るかどうかは、作る予約の種類ではなく職員の権限で決める。
    /// </summary>
    private static async Task<IResult?> SameDayConflictAsync(
        AppointmentStore store, IStaffDirectory staff, PatientId patient, DateOnly date, AppointmentId? except, CancellationToken ct)
    {
        var nutritionOnly = !await HasFullAccessAsync(staff, store, Operation.AppointmentManage, ct);
        var sameDay = await store.SameDayAsync(patient, date, except, nutritionOnly, ct);
        return sameDay.Count == 0
            ? null
            : Problem(StatusCodes.Status409Conflict, "same-day-appointment-exists", "同じ患者の同じ日の予約があります。続けるときは確かめてください", new()
            {
                ["existingAppointments"] = sameDay.Select(a => new { appointmentId = a.Id.Value, startTime = Hm(a.StartTime), kind = a.Kind }).ToList(),
            });
    }

    // ---- 一覧（7.1節） ----

    /// <summary>一覧の1行（予約・いまの状態・最後の出来事・診療科）。初期化子で作る（EF がこの形の上に条件を重ねて SQL にできるように）。</summary>
    private sealed class Row
    {
        public required AppointmentRow Appointment { get; init; }

        public required AppointmentStateRow State { get; init; }

        public required AppointmentEventRow Last { get; init; }

        public required string DepartmentCode { get; init; }

        public required string DepartmentName { get; init; }
    }

    private static IQueryable<Row> Rows(AppointmentStore store) =>
        from a in store.Db.Appointments.AsNoTracking()
        join s in store.Db.AppointmentStates.AsNoTracking() on a.Id equals s.AppointmentId
        join e in store.Db.AppointmentEvents.AsNoTracking() on new { s.AppointmentId, Sequence = s.LastSequence } equals new { e.AppointmentId, e.Sequence }
        join d in store.Db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
        select new Row { Appointment = a, State = s, Last = e, DepartmentCode = d.Code, DepartmentName = d.Name };

    /// <summary>行の項目（識別情報を除く）。overdue は予約の日が今日より前で予約済みのもの（13節の見せ方の材料）。メモは有無だけ。</summary>
    private static Dictionary<string, object?> RowJson(Row r, DateOnly today, Func<StaffId?, object?> physicians, Mismatches mismatches) => new(StringComparer.Ordinal)
    {
        ["appointmentId"] = r.Appointment.Id.Value,
        ["patientId"] = r.Appointment.PatientId.Value,
        ["serviceDate"] = Iso(r.Last.ServiceDate),
        ["startTime"] = Hm(r.Last.StartTime),
        ["durationMinutes"] = r.Last.DurationMinutes,
        ["department"] = new { id = r.Last.DepartmentId.Value, code = r.DepartmentCode, name = r.DepartmentName },
        ["attendingPhysician"] = physicians(r.Last.AttendingPhysician),
        ["kind"] = r.Last.Kind,
        ["status"] = r.State.Status,
        ["overdue"] = r.State.Status == AppointmentCodes.Booked && r.State.ServiceDate < today,
        ["encounterId"] = r.Last.EncounterId,
        ["cancelReasonKind"] = r.State.Status == AppointmentCodes.Cancelled ? r.Last.CancelReasonKind : null,
        ["hasMemo"] = r.Last.Memo is not null,
        ["lastSequence"] = r.State.LastSequence,
        ["encounterMismatch"] = mismatches.Ids.Contains(r.Appointment.Id),
        ["mismatchEncounterId"] = mismatches.EncounterOf.TryGetValue(r.Appointment.Id, out var other) ? other : null,
    };

    /// <summary>
    /// 予約と受付が食い違う予約（HZ-206。13.11 の2・13.12）。6.2 の不変条件に反する組：
    /// (a) 予約が来院・受診済みで、最後の出来事の受付が取り消されている（6.2 の1(c)）。
    /// (b) 取り消していない受付がこの予約を指し、その受付が予約の最後の出来事の受付と違う（6.2 の2）か、予約が予約済み・来院せず・取り消し（6.2 の3）。
    /// 医療機関の絞り込みは外側の appointment_state に共通フィルタがかかり、内側は同じ tenant_id で結ぶ。期間では切らない（不具合で生じる組なので、黙って数えから消さない。13.11 の1・2）。
    /// </summary>
    private static IQueryable<AppointmentStateRow> MismatchedStates(AppointmentStore store) =>
        store.Db.AppointmentStates.FromSql($"""
            SELECT st.* FROM reception.appointment_state st
              JOIN reception.appointment_event ev
                ON ev.tenant_id = st.tenant_id AND ev.appointment_id = st.appointment_id AND ev.sequence = st.last_sequence
             WHERE (st.status IN ('arrived', 'fulfilled')
                    AND EXISTS (SELECT 1 FROM reception.encounter_state es
                                 WHERE es.tenant_id = st.tenant_id AND es.encounter_id = ev.encounter_id AND es.status = 'cancelled'))
                OR EXISTS (SELECT 1 FROM reception.encounter e
                             JOIN reception.encounter_state es ON es.tenant_id = e.tenant_id AND es.encounter_id = e.id
                            WHERE e.tenant_id = st.tenant_id AND e.appointment_id = st.appointment_id AND es.status <> 'cancelled'
                              AND (st.status IN ('booked', 'noshow', 'cancelled') OR ev.encounter_id IS DISTINCT FROM e.id))
            """).AsNoTracking();

    /// <summary>行に付ける食い違いの印と、(b) のときの食い違った受付（受付一覧で見る先）。</summary>
    private sealed record Mismatches(HashSet<AppointmentId> Ids, Dictionary<AppointmentId, Guid> EncounterOf)
    {
        public static readonly Mismatches None = new([], []);
    }

    private static async Task<Mismatches> MismatchesOfAsync(AppointmentStore store, IReadOnlyList<Row> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return Mismatches.None;
        }

        var listed = rows.Select(r => r.Appointment.Id).ToList();
        var ids = (await MismatchedStates(store).Where(m => listed.Contains(m.AppointmentId)).Select(m => m.AppointmentId).ToListAsync(ct)).ToHashSet();
        if (ids.Count == 0)
        {
            return new Mismatches(ids, []);
        }

        var mismatched = ids.Select(id => (AppointmentId?)id).ToList();
        var live = await (from e in store.Db.Encounters.AsNoTracking()
                          join s in store.Db.States.AsNoTracking() on e.Id equals s.EncounterId
                          where s.Status != EncounterStatusCodes.Cancelled && mismatched.Contains(e.AppointmentId)
                          select new { e.Id, e.AppointmentId, e.AcceptedAt }).ToListAsync(ct);
        var encounterOf = new Dictionary<AppointmentId, Guid>();
        foreach (var r in rows.Where(r => ids.Contains(r.Appointment.Id)))
        {
            // 最後の出来事の受付と違う、取り消していない受付（予約済み・来院せず・取り消しの予約では、指している受付そのもの）
            var other = live.Where(x => x.AppointmentId == r.Appointment.Id && x.Id.Value != r.Last.EncounterId).OrderBy(x => x.AcceptedAt).FirstOrDefault();
            if (other is not null)
            {
                encounterOf[r.Appointment.Id] = other.Id.Value;
            }
        }

        return new Mismatches(ids, encounterOf);
    }

    private const string OverdueView = "overdue";

    private static async Task<IResult> ListAsync(
        string? date, string? physician, string? view, AppointmentStore store, IPatientDirectory patients, IStaffDirectory staff, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        DateOnly? asked = null;
        if (date is not null)
        {
            if (DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            {
                asked = d;
            }
            else
            {
                errors["date"] = ["日付が正しくありません"];
            }
        }

        StaffId? byPhysician = null;
        if (physician is not null)
        {
            if (StaffId.TryParse(physician, out var p))
            {
                byPhysician = p;
            }
            else
            {
                errors["physician"] = ["担当医が正しくありません"];
            }
        }

        var overdueView = false;
        if (view is not null)
        {
            if (view == OverdueView)
            {
                overdueView = true;
            }
            else
            {
                errors["view"] = ["一覧の種類が正しくありません"];
            }
        }

        if (overdueView && date is not null)
        {
            errors["date"] = ["予約日を過ぎて未処理の一覧は、日付を指定できません"];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var (now, today) = await store.ClockAsync(ct);
        var day = asked ?? today;
        var onlyNutrition = !await HasFullAccessAsync(staff, store, Operation.AppointmentManageView, ct);
        var visible = Rows(store);
        if (onlyNutrition)
        {
            // 管理栄養士は栄養指導の行だけ（ほかの行は数えず、あることも知らせない。件数も同じ。7.1節・13.11 の1）
            visible = visible.Where(r => r.Last.Kind == AppointmentCodes.NutritionGuidance);
        }

        // 予約日を過ぎて未処理：予約の日が今日より前で予約済み。期間で切らない（黙って件数から消さない。13.11 の1、R4）
        var overdue = visible.Where(r => r.State.Status == AppointmentCodes.Booked && r.State.ServiceDate < today);
        var query = overdueView ? overdue : visible.Where(r => r.State.ServiceDate == day);
        if (!overdueView && byPhysician is { } ph)
        {
            query = query.Where(r => r.Last.AttendingPhysician == ph);
        }

        var rows = (await query.ToListAsync(ct)).OrderBy(r => r.Last.ServiceDate).ThenBy(r => r.Last.StartTime).ThenBy(r => r.Appointment.Id.Value).ToList();

        // 件数は、担当医で絞らない（絞ったまま「片付けるべき予約がない」と読み違えないため）。管理栄養士の絞り込みはかける。
        var overdueCount = await overdue.CountAsync(ct);
        var mismatched = MismatchedStates(store);
        var mismatchCount = await visible.Where(r => mismatched.Any(m => m.AppointmentId == r.Appointment.Id)).CountAsync(ct);
        var mismatches = await MismatchesOfAsync(store, rows, ct);

        // 識別情報は患者ごとの今の版から、患者IDを鍵にして組み合わせる（予約の行に氏名を写していない。並び順で組み合わせない。HZ-205）。
        var banners = await patients.GetBannersAsync(rows.Select(r => r.Appointment.PatientId).Distinct().ToList(), ct);
        var physicians = await StaffRefsAsync(staff, rows.Select(r => r.Last.AttendingPhysician), ct);
        var items = rows.Select(r =>
        {
            var banner = banners.TryGetValue(r.Appointment.PatientId, out var b) ? b : throw new InvalidOperationException("予約の患者の識別情報を読めませんでした。");
            var json = RowJson(r, today, physicians, mismatches);
            AddIdentity(json, banner);
            return json;
        }).ToList();

        // 監査は日ごと・overdue のどちらも同じ出来事（一覧の種類・日付は監査の項目にない。8.1 の残りの危険）
        recorder.Record(new AuditEvent(AuditAction.ReceptionAppointmentListViewed, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            serverToday = Iso(today),
            serverNow = now,
            view = overdueView ? OverdueView : "daily",
            date = overdueView ? null : Iso(day),
            overdueCount,
            mismatchCount,
            items,
        });
    }

    // ---- 患者ごとの予約（7.1節。識別情報は返さない） ----

    private static async Task<IResult> PatientAppointmentsAsync(
        PatientId patientId, string? from, string? to, AppointmentStore store, IPatientDirectory patients, IStaffDirectory staff, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        DateOnly? fromDate = null;
        DateOnly? toDate = null;
        if (from is not null)
        {
            if (DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var f)) fromDate = f;
            else errors["from"] = ["日付が正しくありません"];
        }

        if (to is not null)
        {
            if (DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) toDate = t;
            else errors["to"] = ["日付が正しくありません"];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        await unitOfWork.BeginAsync(ct);
        if (!await patients.ExistsAsync(patientId, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var (_, today) = await store.ClockAsync(ct);
        var start = fromDate ?? today.AddDays(-PatientHistoryDays);
        var onlyNutrition = !await HasFullAccessAsync(staff, store, Operation.AppointmentManageView, ct);
        var query = Rows(store).Where(r => r.Appointment.PatientId == patientId && r.State.ServiceDate >= start);
        if (toDate is { } end)
        {
            query = query.Where(r => r.State.ServiceDate <= end);
        }

        if (onlyNutrition)
        {
            query = query.Where(r => r.Last.Kind == AppointmentCodes.NutritionGuidance);
        }

        var rows = (await query.ToListAsync(ct)).OrderBy(r => r.Last.ServiceDate).ThenBy(r => r.Last.StartTime).ThenBy(r => r.Appointment.Id.Value).ToList();
        var physicians = await StaffRefsAsync(staff, rows.Select(r => r.Last.AttendingPhysician), ct);
        var mismatches = await MismatchesOfAsync(store, rows, ct);
        var items = rows.Select(r => RowJson(r, today, physicians, mismatches)).ToList();

        recorder.Record(new AuditEvent(AuditAction.ReceptionPatientAppointmentsViewed, AuditOutcome.Succeeded)
        {
            Patient = patientId,
            Target = AuditTarget.OfPatient(patientId),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { serverToday = Iso(today), items });
    }

    // ---- 1件の予約（7.1節。メモ・理由を返すので患者を照らす） ----

    private static async Task<IResult> GetAsync(
        AppointmentId appointmentId, string? patientId, AppointmentStore store, IStaffDirectory staff, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        if (!PatientId.TryParse(patientId, out var patient))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["patientId"] = ["患者の指定が正しくありません"] });
        }

        await unitOfWork.BeginAsync(ct);
        var row = await Rows(store).SingleOrDefaultAsync(r => r.Appointment.Id == appointmentId, ct);
        if (row is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (row.Last.Kind != AppointmentCodes.NutritionGuidance && !await HasFullAccessAsync(staff, store, Operation.AppointmentManageView, ct))
        {
            return await DenyAsync(recorder, appointmentId);
        }

        if (row.Appointment.PatientId != patient)
        {
            await unitOfWork.RollbackAsync(ct);
            return PatientMismatch();
        }

        var (_, today) = await store.ClockAsync(ct);
        var events = await (from e in store.Db.AppointmentEvents.AsNoTracking()
                            join d in store.Db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                            where e.AppointmentId == appointmentId
                            orderby e.Sequence
                            select new { e, d.Code, d.Name }).ToListAsync(ct);
        var refs = await StaffRefsAsync(staff, events.SelectMany(x => new[] { x.e.AttendingPhysician, (StaffId?)x.e.ChangedBy }), ct);
        var json = RowJson(row, today, refs, await MismatchesOfAsync(store, [row], ct));
        json["memo"] = row.Last.Memo;
        json["reason"] = row.Last.Reason;
        json["createdAt"] = row.Appointment.CreatedAt;
        json["events"] = events.Select(x => new
        {
            sequence = x.e.Sequence,
            cause = x.e.Cause,
            fromStatus = x.e.FromStatus,
            toStatus = x.e.ToStatus,
            serviceDate = Iso(x.e.ServiceDate),
            startTime = Hm(x.e.StartTime),
            durationMinutes = x.e.DurationMinutes,
            department = new { id = x.e.DepartmentId.Value, code = x.Code, name = x.Name },
            attendingPhysician = refs(x.e.AttendingPhysician),
            kind = x.e.Kind,
            memo = x.e.Memo,
            encounterId = x.e.EncounterId,
            cancelReasonKind = x.e.CancelReasonKind,
            reason = x.e.Reason,
            changedBy = refs(x.e.ChangedBy),
            changedAt = x.e.ChangedAt,
        }).ToList();

        recorder.Record(new AuditEvent(AuditAction.ReceptionAppointmentViewed, AuditOutcome.Succeeded)
        {
            Patient = row.Appointment.PatientId,
            Target = new AuditTarget(AuditTargetType.Appointment, AuditTargetId.From(appointmentId.Value)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(json);
    }

    // ---- 書き込みの口（変更・来院せず・戻し・取消） ----

    /// <summary>
    /// 予約をロックし、404・種類による 403・患者の照らしの順に確かめる（7.1節）。どれかで止まれば、その応答を返す（トランザクションは取り消し済み）。
    /// </summary>
    private static async Task<(IResult? Stop, AppointmentStore.Locked? Locked)> OpenAsync(
        AppointmentId appointmentId, PatientId patient, string? newKind, AppointmentStore store, IStaffDirectory staff, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var locked = await store.LockAsync(appointmentId, ct);
        if (locked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return (NotFoundResults.NotFound(), null);
        }

        // 種類による 403：予約の今の種類と、変更で送った種類のどちらかが栄養指導でなければ、appointment.manage が要る（v0.5）。
        var nutritionOnly = locked.Last.Kind == AppointmentCodes.NutritionGuidance && (newKind is null || newKind == AppointmentCodes.NutritionGuidance);
        if (!nutritionOnly && !await HasFullAccessAsync(staff, store, Operation.AppointmentManage, ct))
        {
            return (await DenyAsync(recorder, appointmentId), null);
        }

        if (locked.Appointment.PatientId != patient)
        {
            await unitOfWork.RollbackAsync(ct);
            return (PatientMismatch(), null);
        }

        return (null, locked);
    }

    /// <summary>
    /// 二度押し（6.1節の最後）：いまの状態が既に行き先で、最後の出来事が同じ種類・同じ職員で、送った番号のすぐ次の出来事がその操作なら、変えずに 200。
    /// </summary>
    private static bool IsDoublePress(AppointmentStore.Locked locked, string to, string cause, int expected, StaffId staff) =>
        locked.State.Status == to && locked.Last.Cause == cause && locked.Last.ChangedBy == staff && locked.State.LastSequence == expected + 1;

    private static async Task<IResult> StatusOperationAsync(
        AppointmentId appointmentId, RequestBody input, PatientId? patient, int? expected, string to, string cause, string? cancelReasonKind, string? reason,
        AppointmentStore store, IStaffDirectory staff, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        if (input.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        var (stop, locked) = await OpenAsync(appointmentId, patient!.Value, null, store, staff, unitOfWork, recorder, ct);
        if (stop is not null)
        {
            return stop;
        }

        var state = locked!.State;
        if (IsDoublePress(locked, to, cause, expected!.Value, store.CurrentStaff))
        {
            await unitOfWork.RollbackAsync(ct);
            return WriteResult(appointmentId, state.Status, state.LastSequence);
        }

        if (state.LastSequence != expected.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return Changed(state);
        }

        var from = AppointmentCodes.Transitions.SingleOrDefault(t => t.Cause == cause).From;
        if (state.Status != from)
        {
            await unitOfWork.RollbackAsync(ct);
            return cause == AppointmentCodes.Causes.Cancelled && state.Status == AppointmentCodes.Arrived
                ? Problem(StatusCodes.Status409Conflict, "appointment-arrived", "来院した予約は取り消せません。先に受付を取り消してください")
                : TransitionNotAllowed();
        }

        if (cause == AppointmentCodes.Causes.MarkedNoShow)
        {
            var (_, today) = await store.ClockAsync(ct);
            if (state.ServiceDate > today)
            {
                await unitOfWork.RollbackAsync(ct);
                return Problem(StatusCodes.Status422UnprocessableEntity, "appointment-not-yet-due", "予約の日より前は、来院せずにできません");
            }
        }

        // 状態だけの出来事：中身は前の行から写す（5.2節）。
        var sequence = await store.AppendAsync(locked, to, cause, AppointmentStore.Content.Of(locked.Last), cancelReasonKind, reason, ct);
        await unitOfWork.CommitAsync(ct);
        return WriteResult(appointmentId, to, sequence);
    }

    private static Task<IResult> NoShowAsync(
        AppointmentId appointmentId, JsonElement body, AppointmentStore store, IStaffDirectory staff, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientId", "expectedSequence");
        var patient = ReadPatientId(input);
        var expected = ReadExpectedSequence(input);
        return StatusOperationAsync(appointmentId, input, patient, expected, AppointmentCodes.NoShow, AppointmentCodes.Causes.MarkedNoShow, null, null,
            store, staff, unitOfWork, recorder, ct);
    }

    private static Task<IResult> RevertNoShowAsync(
        AppointmentId appointmentId, JsonElement body, AppointmentStore store, IStaffDirectory staff, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientId", "expectedSequence", "reason");
        var patient = ReadPatientId(input);
        var expected = ReadExpectedSequence(input);
        var reason = ReadReason(input);
        return StatusOperationAsync(appointmentId, input, patient, expected, AppointmentCodes.Booked, AppointmentCodes.Causes.NoShowReverted, null, reason,
            store, staff, unitOfWork, recorder, ct);
    }

    private static Task<IResult> CancelAsync(
        AppointmentId appointmentId, JsonElement body, AppointmentStore store, IStaffDirectory staff, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientId", "expectedSequence", "cancelReasonKind", "reason");
        var patient = ReadPatientId(input);
        var expected = ReadExpectedSequence(input);
        string? kindCode = null;
        if (AppointmentCodes.TryParseCancelReasonKind(input.String("cancelReasonKind", "取消の理由の種類を選んでください"), out var kind))
        {
            kindCode = AppointmentCodes.Code(kind);
        }
        else
        {
            input.Errors["cancelReasonKind"] = ["取消の理由の種類を選んでください"];
        }

        var reason = ReadReason(input);
        if (kind == AppointmentCancelReasonKind.Other && kindCode is not null && reason is null && !input.Errors.ContainsKey("reason"))
        {
            input.Errors["reason"] = ["その他の理由を入れてください"];
        }

        return StatusOperationAsync(appointmentId, input, patient, expected, AppointmentCodes.Cancelled, AppointmentCodes.Causes.Cancelled, kindCode, reason,
            store, staff, unitOfWork, recorder, ct);
    }

    private static async Task<IResult> ChangeAsync(
        AppointmentId appointmentId, JsonElement body, AppointmentStore store, IStaffDirectory staff, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var input = RequestBody.Read(body, ["patientId", "expectedSequence", .. ContentFields, "reason", "sameDayAcknowledged"]);
        var patient = ReadPatientId(input);
        var expected = ReadExpectedSequence(input);
        var content = ReadContent(input, required: false);
        var reason = ReadReason(input);
        var sameDay = input.Bool("sameDayAcknowledged", "同じ日の予約の確かめの形が正しくありません");
        if (!ContentFields.Any(input.Sent))
        {
            input.Errors["body"] = ["変える項目を送ってください"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        var (stop, locked) = await OpenAsync(appointmentId, patient!.Value, content.Kind, store, staff, unitOfWork, recorder, ct);
        if (stop is not null)
        {
            return stop;
        }

        var state = locked!.State;
        if (state.LastSequence != expected!.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return Changed(state);
        }

        if (state.Status != AppointmentCodes.Booked)
        {
            await unitOfWork.RollbackAsync(ct);
            return TransitionNotAllowed();
        }

        // 予約日を過ぎた予約は、どの項目も変えない（来なかった事実を変更で上書きしない。HZ-201）。来院せずにしてから新しい予約を作る。
        var (now, today) = await store.ClockAsync(ct);
        if (state.ServiceDate < today)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "appointment-overdue", "予約の日を過ぎた予約は変えられません。来院せずにしてから新しい予約を作ってください");
        }

        var old = AppointmentStore.Content.Of(locked.Last);
        var next = new AppointmentStore.Content(
            content.ServiceDate ?? old.ServiceDate, content.StartTime ?? old.StartTime, content.DurationMinutes ?? old.DurationMinutes,
            content.Department ?? old.Department, content.PhysicianSent ? content.Physician : old.Physician, content.Kind ?? old.Kind,
            content.MemoSent ? content.Memo : old.Memo);

        if (content.Department is { } department && !await store.Db.Departments.AsNoTracking().AnyAsync(d => d.Id == department && d.Active, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status422UnprocessableEntity, "department-not-active", "診療科が見つからないか、使えません");
        }

        if (content.Physician is { } physician && !await staff.IsActivePhysicianAsync(physician, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status422UnprocessableEntity, "physician-not-active", "担当医が見つからないか、医師ではありません");
        }

        // 日時を送ったときだけ判定する（送らなければ、今日の予約の時刻を過ぎてもメモ・担当医は直せる。7.1節）。
        if ((content.ServiceDate is not null || content.StartTime is not null) && InPast(next.ServiceDate, next.StartTime, now))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status422UnprocessableEntity, "appointment-in-past", "今より前の日時には予約できません");
        }

        if (next.ServiceDate != old.ServiceDate && !sameDay
            && await SameDayConflictAsync(store, staff, locked.Appointment.PatientId, next.ServiceDate, appointmentId, ct) is { } conflict)
        {
            await unitOfWork.RollbackAsync(ct);
            return conflict;
        }

        if (next == old)
        {
            // 中身が変わらない変更は出来事を足さない（履歴に空の変更を残さない）。
            await unitOfWork.RollbackAsync(ct);
            return WriteResult(appointmentId, state.Status, state.LastSequence);
        }

        var sequence = await store.AppendAsync(locked, AppointmentCodes.Booked, AppointmentCodes.Causes.Changed, next, null, reason, ct);
        await unitOfWork.CommitAsync(ct);
        return WriteResult(appointmentId, AppointmentCodes.Booked, sequence);
    }
}
