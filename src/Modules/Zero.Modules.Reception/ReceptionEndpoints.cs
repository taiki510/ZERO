using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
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
/// 受付の API（docs/specs/visit-flow.md 7.1節）。判定の順は、認証 → 操作の権限（403）→ 対象の取得（404。別の医療機関の ID は存在しない ID と
/// 1バイトも違わない応答）→ 入力の検査（400）→ 業務の判断（409）。失敗の本文・ログに要求の値（理由など）を写さない。
/// 書き込みの本文は操作の対象の患者 patientId を持ち、受付が属する患者と食い違えば 409 record-context-mismatch（本文に実際の患者を入れない）。
/// 手での状態の戻し・状態の直接の指定の口は作らない（M3）。
/// </summary>
internal static class ReceptionEndpoints
{
    private const int ReasonMaxLength = 200;

    public static void Map(IEndpointRouteBuilder api)
    {
        // 予約の権限のどちらか（appointment.manage.nutrition は appointment.manage を持つ職種がすべて持つ）。管理栄養士が栄養指導の予約を作る段で診療科の候補を読む（appointments.md 13.11 の11）。
        // 返すのは有効な診療科と医師の表示名だけで、患者の情報を含まない。予約の権限を持たない職種（管理者）は 403 のまま。
        api.MapGet("/reception/options", OptionsAsync).RequireOperation(Operation.NutritionAppointmentManage);
        api.MapPost("/encounters", CreateAsync).RequireOperation(Operation.AppointmentManage);
        api.MapGet("/encounters", ListAsync).RequireOperation(Operation.AppointmentManageView);
        api.MapGet("/encounters/{encounterId}", GetAsync).RequireOperation(Operation.AppointmentManageView);
        api.MapPost("/encounters/{encounterId}/start-examination", StartExaminationAsync).RequireOperation(Operation.PhysicianRecordWrite);
        api.MapPost("/encounters/{encounterId}/cancel", CancelAsync).RequireOperation(Operation.AppointmentManage);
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

    private static IResult Invalid(string field, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>本文の患者が受付の患者と食い違う（古い画面・別のタブ）。本文に受付の実際の患者（ID・氏名）を入れない（7節）。</summary>
    private static IResult ContextMismatch() =>
        Problem(StatusCodes.Status409Conflict, "record-context-mismatch", "開いている患者と受付の患者が違います。患者を開き直してください");

    private static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// 理由の文を整える（前後の空白を除く）。無い・空白だけ・200文字を超える・NUL を含むものは誤り（null）。誤りの文に入力の値を含めない。
    /// </summary>
    private static string? NormalizeReason(string? text, string field, Dictionary<string, string[]> errors)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            errors[field] = ["理由を入れてください"];
            return null;
        }

        if (trimmed.Length > ReasonMaxLength || trimmed.Contains('\0', StringComparison.Ordinal))
        {
            errors[field] = [$"理由は{ReasonMaxLength}文字以内で入れてください"];
            return null;
        }

        return trimmed;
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

    private static async Task<Func<StaffId, object>> StaffRefsAsync(IStaffDirectory staff, IEnumerable<StaffId> ids, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync(ids.Distinct().ToList(), ct);
        return id => new { staffId = id.Value, displayName = names.TryGetValue(id, out var name) ? name : null };
    }

    // ---- 選択肢 ----

    private static async Task<IResult> OptionsAsync(EncounterStore store, IStaffDirectory staff, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var departments = await store.Db.Departments.AsNoTracking().Where(d => d.Active)
            .OrderBy(d => d.DisplayOrder).ThenBy(d => d.Code)
            .Select(d => new { id = d.Id, code = d.Code, name = d.Name }).ToListAsync(ct);
        var physicians = await staff.ListActivePhysiciansAsync(ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { departments, physicians = physicians.Select(p => new { staffId = p.StaffId.Value, displayName = p.DisplayName }).ToList() });
    }

    // ---- 受付を作る ----

    private static async Task<IResult> CreateAsync(
        JsonElement body, HttpContext context, EncounterStore store, IPatientDirectory patients, IStaffDirectory staff, IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        var input = RequestBody.Read(body, "requestId", "patientId", "departmentId", "attendingPhysician", "visitKind", "sameDayReason", "identityLinkAcknowledged",
            "appointmentId", "revertNoShow");
        var patient = ReadPatientId(input);

        // 対象（患者）の取得を、入力の検査より先に行う（7節の判定の順）。別の医療機関の患者は存在しない患者と同じ 404。
        await unitOfWork.BeginAsync(ct);
        if (patient is { } p && !await patients.ExistsAsync(p, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (!Guid.TryParse(input.String("requestId", "受付の識別子が正しくありません"), out var requestId) || requestId == Guid.Empty)
        {
            input.Errors["requestId"] = ["受付の識別子が正しくありません"];
        }

        // 診療科・担当医：存在しない・別の医療機関・使えない（無効の診療科、医師でない職員）を同じ文にする（存在の手がかりを与えない。REQ-703 の2）。
        DepartmentId? department = null;
        if (DepartmentId.TryParse(input.String("departmentId", "診療科が見つからないか、使えません"), out var departmentId)
            && await store.Db.Departments.AsNoTracking().AnyAsync(d => d.Id == departmentId && d.Active, ct))
        {
            department = departmentId;
        }
        else
        {
            input.Errors["departmentId"] = ["診療科が見つからないか、使えません"];
        }

        StaffId? physician = null;
        if (StaffId.TryParse(input.String("attendingPhysician", "担当医が見つからないか、医師ではありません"), out var physicianId)
            && await staff.IsActivePhysicianAsync(physicianId, ct))
        {
            physician = physicianId;
        }
        else
        {
            input.Errors["attendingPhysician"] = ["担当医が見つからないか、医師ではありません"];
        }

        if (!VisitKinds.TryParse(input.String("visitKind", "来院の種類を選んでください"), out var visitKind))
        {
            input.Errors["visitKind"] = ["来院の種類を選んでください"];
        }

        string? sameDayReason = null;
        if (input.Has("sameDayReason"))
        {
            sameDayReason = NormalizeReason(input.String("sameDayReason", "理由は文字で入れてください"), "sameDayReason", input.Errors);
        }

        var acknowledged = input.Bool("identityLinkAcknowledged", "同一人物の疑いの確かめの形が正しくありません");

        // 予約から作る受付（appointments.md 6.3節、7.2節）。予約の有無・患者・日・状態は、ロックの後に確かめる。
        AppointmentId? appointment = null;
        if (input.Has("appointmentId"))
        {
            if (AppointmentId.TryParse(input.String("appointmentId", "予約の指定が正しくありません"), out var appointmentId))
            {
                appointment = appointmentId;
            }
            else
            {
                input.Errors["appointmentId"] = ["予約の指定が正しくありません"];
            }
        }

        var revertNoShow = input.Bool("revertNoShow", "来院せずを戻すかの形が正しくありません");
        if (input.ErrorResult() is { } invalid || patient is null || department is null || physician is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        var request = new EncounterCreationRequest(EncounterRequestId.From(requestId), patient.Value, department.Value, physician.Value, visitKind, sameDayReason, acknowledged, appointment, revertNoShow);
        return await CreateLockedAsync(request, context, store, patients, staff, unitOfWork, retried: false, ct);
    }

    /// <summary>
    /// 受付を作る中の処理（<see cref="EncounterCreation.CreateCoreAsync"/>。レセコンの受付から作る口と同じコード。billing-link-m3.md 6.4.1）を呼び、
    /// 結果を今の窓口の応答に読み替える。窓口の応答・符号・判定の順は変えない。
    /// </summary>
    private static async Task<IResult> CreateLockedAsync(
        EncounterCreationRequest request, HttpContext context, EncounterStore store, IPatientDirectory patients, IStaffDirectory staff, IUnitOfWork unitOfWork,
        bool retried, CancellationToken ct)
    {
        var outcome = await EncounterCreation.CreateCoreAsync(store, patients, staff, store.CurrentStaff, request, ct);
        switch (outcome)
        {
            case EncounterCreationOutcome.Created created:
                await unitOfWork.CommitAsync(ct);
                context.Response.Headers.Location = $"/api/encounters/{created.Encounter}";
                return Results.Json(new { encounterId = created.Encounter.Value, status = EncounterStatusCodes.Accepted }, statusCode: StatusCodes.Status201Created);
            case EncounterCreationOutcome.SameRequest same:
                // 同じ requestId・同じ中身：200（新しく作らない・監査を足さない）。書いたのはロックの行の回数だけなので残さない。
                var status = await store.Db.States.AsNoTracking().Where(s => s.EncounterId == same.Encounter).Select(s => s.Status).SingleAsync(ct);
                await unitOfWork.RollbackAsync(ct);
                return Results.Ok(new { encounterId = same.Encounter.Value, status });
            case EncounterCreationOutcome.RetryRequired when !retried:
                // 同じ requestId を別の患者で同時に送った（ロックの行が別々）。やり直して同じ鍵の結果を読み直す（6.0節）。
                await unitOfWork.RollbackAsync(ct);
                await unitOfWork.BeginAsync(ct);
                return await CreateLockedAsync(request, context, store, patients, staff, unitOfWork, retried: true, ct);
            case EncounterCreationOutcome.RetryRequired:
                throw new InvalidOperationException("受付の作成のやり直しでも一意制約に当たりました。");
            case EncounterCreationOutcome.Rejected rejected:
                await unitOfWork.RollbackAsync(ct);
                return RejectionResult(rejected);
            default:
                throw new InvalidOperationException("受付の作成の結果が想定外です。");
        }
    }

    /// <summary>受付を作れなかった理由を、窓口の応答（符号・状態・本文の項目）にする。レセコンの受付から作る口も同じ符号を使う（6.4.1 の手順10）。</summary>
    internal static IResult RejectionResult(EncounterCreationOutcome.Rejected rejected, IReadOnlyDictionary<string, object?>? more = null)
    {
        ArgumentNullException.ThrowIfNull(rejected);
        Dictionary<string, object?>? Extra()
        {
            if (rejected.Extra is null && more is null)
            {
                return null;
            }

            var extra = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (key, value) in rejected.Extra ?? new Dictionary<string, object?>())
            {
                extra[key] = value;
            }

            foreach (var (key, value) in more ?? new Dictionary<string, object?>())
            {
                extra[key] = value;
            }

            return extra;
        }

        return rejected.Reason switch
        {
            EncounterCreationRejection.RequestIdReused => Problem(StatusCodes.Status409Conflict, "request-id-reused", "この受付は既に別の内容で受け付けています"),
            EncounterCreationRejection.DepartmentUnavailable => Invalid("departmentId", "診療科が見つからないか、使えません"),
            EncounterCreationRejection.PhysicianUnavailable => Invalid("attendingPhysician", "担当医が見つからないか、医師ではありません"),
            EncounterCreationRejection.IdentityLinkAcknowledgementRequired => Problem(StatusCodes.Status409Conflict, "identity-link-acknowledgement-required",
                "同一人物の疑いの印がある患者です。どちらの患者で受け付けるか選んでください", Extra()),
            EncounterCreationRejection.SameDayEncounterExists => Problem(StatusCodes.Status409Conflict, "same-day-encounter-exists",
                "同じ日・同じ診療科の受付があります。続けるときは理由を入れてください", Extra()),
            // 存在しない予約と別の医療機関の予約は、同じ本文（予約IDを本文に入れない）。
            EncounterCreationRejection.AppointmentNotFound => Problem(StatusCodes.Status404NotFound, "appointment-not-found", "予約が見つかりません"),
            EncounterCreationRejection.AppointmentPatientMismatch => Problem(StatusCodes.Status409Conflict, "appointment-patient-mismatch", "開いている患者と予約の患者が違います。患者を開き直してください"),
            EncounterCreationRejection.AppointmentNotToday => Problem(StatusCodes.Status409Conflict, "appointment-not-today", "今日の予約ではないので、この予約から受け付けられません"),
            EncounterCreationRejection.AppointmentNoShow => Problem(StatusCodes.Status409Conflict, "appointment-noshow", "来院せずにした予約です。来院せずを戻して受け付けるか確かめてください"),
            EncounterCreationRejection.AppointmentAlreadyArrived => Problem(StatusCodes.Status409Conflict, "appointment-already-arrived", "この予約からは既に受け付けています", Extra()),
            EncounterCreationRejection.AppointmentCancelled => Problem(StatusCodes.Status409Conflict, "appointment-cancelled", "取り消した予約からは受け付けられません"),
            _ => throw new InvalidOperationException("受付を作れなかった理由が想定外です。"),
        };
    }

    // ---- 受付一覧 ----

    private static async Task<IResult> ListAsync(
        string? serviceDate, EncounterStore store, IPatientDirectory patients, IStaffDirectory staff, IEncounterBillingStatusSource billing,
        IEncounterRecordStateSource recordStates, IEncounterOrderStateSource orderStates, NextVisitFactsStore nextVisits, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var (now, today) = await store.ClockAsync(ct);

        // M2.5 は今日の受付だけ（過去の日の一覧を順に引き出せないようにする。visit-flow.md 7.1・8節）。
        if (serviceDate is not null
            && (!DateOnly.TryParseExact(serviceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var asked) || asked != today))
        {
            await unitOfWork.RollbackAsync(ct);
            return Invalid("serviceDate", "今日の受付だけを見られます");
        }

        var rows = await (from e in store.Db.Encounters.AsNoTracking()
                          join s in store.Db.States.AsNoTracking() on e.Id equals s.EncounterId
                          join d in store.Db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                          where e.ServiceDate == today
                          orderby e.AcceptedAt, e.Id
                          select new { e, s.Status, DepartmentCode = d.Code, DepartmentName = d.Name }).ToListAsync(ct);

        // 識別情報は患者ごとの今の版から、患者IDを鍵にして組み合わせる（受付の行に氏名を写していない。並び順で組み合わせない。HZ-010・HZ-108）。
        var banners = await patients.GetBannersAsync(rows.Select(r => r.e.PatientId).Distinct().ToList(), ct);
        var physicians = await StaffRefsAsync(staff, rows.Select(r => r.e.AttendingPhysician), ct);
        var summaries = rows.Select(r => new EncounterSummary(r.e.Id, r.e.PatientId, r.e.ServiceDate, r.e.AcceptedAt, r.e.DepartmentId, r.DepartmentCode, r.DepartmentName,
            r.e.AttendingPhysician, VisitKinds.Parse(r.e.VisitKind), EncounterStatusCodes.Parse(r.Status), r.e.AppointmentId)).ToList();
        var statuses = await billing.GetStatusesAsync(summaries, ct);
        var records = await recordStates.GetAsync(rows.Select(r => r.e.Id).ToList(), ct);
        var orders = await OrderStatesAsync(store, orderStates, summaries, ct);
        var insurance = await EncounterInsuranceReads.SummariesAsync(store.Db, rows.Select(r => r.e.Id).ToList(), ct);
        var nextAppointments = await NextAppointmentsAsync(nextVisits, summaries, ct);

        var items = rows.Select(r =>
        {
            var banner = banners.TryGetValue(r.e.PatientId, out var b)
                ? b
                : throw new InvalidOperationException("受付の患者の識別情報を読めませんでした。");
            var link = statuses.TryGetValue(r.e.Id, out var v) ? v : BillingLinkStatusView.NotSubmitted(false);
            return new
            {
                encounterId = r.e.Id.Value,
                status = r.Status,
                patientId = banner.PatientId.Value,
                patientNumber = banner.PatientNumber.ToString(),
                name = banner.Name,
                nameKana = banner.NameKana,
                birthDate = Iso(banner.BirthDate),
                age = banner.Age,
                sex = SexCode(banner.Sex),
                hasSameKana = banner.HasSameKana,
                hasActiveIdentityLink = banner.ActiveIdentityLinks.Count > 0,
                acceptedAt = r.e.AcceptedAt,
                department = new { id = r.e.DepartmentId.Value, code = r.DepartmentCode, name = r.DepartmentName },
                attendingPhysician = physicians(r.e.AttendingPhysician),
                visitKind = r.e.VisitKind,
                appointmentId = r.e.AppointmentId?.Value,
                billing = BillingJson(link),

                // 記録がすべて取消された「診察終了」「会計待ち」の受付の印（#422、record-corrections.md 7.5）。
                recordsAllVoided = r.Status is EncounterStatusCodes.ExaminationFinished or EncounterStatusCodes.AwaitingBilling or EncounterStatusCodes.Settled
                    && records.TryGetValue(r.e.Id, out var rs) && rs.AllVoided,

                // 「本日の検査あり」の数（REQ-410 の5、lab-orders-and-nutrition-requests.md 6.6）。検査の名前は返さない（医事職員も見る）。取消した受付は0。
                labDueCount = r.Status != EncounterStatusCodes.Cancelled && orders.TryGetValue(r.e.Id, out var ol) ? ol.LabDueCount : 0,

                // 次回の目安の要約・「次回の検査あり」・次の予約（#539、next-visit-guide.md 6.5）。メモの中身・検査の名前は返さない。取消した受付は出さない。
                nextVisitGuide = r.Status != EncounterStatusCodes.Cancelled && orders.TryGetValue(r.e.Id, out var og) ? NextVisitGuideJson(og.NextVisitGuide) : null,
                nextVisitLabCount = r.Status != EncounterStatusCodes.Cancelled && orders.TryGetValue(r.e.Id, out var on) ? on.NextVisitLabCount : 0,
                nextAppointment = nextAppointments.TryGetValue(r.e.Id, out var na) ? NextAppointmentJson(na) : null,

                // 処方の印（#540、prescriptions.md 15.7）：処方はすべて取消（診察終了・会計待ち）、処方の訂正中、処方箋の再発行が要る（M3-12 までは常に偽）。
                prescriptionsAllCancelled = r.Status is EncounterStatusCodes.ExaminationFinished or EncounterStatusCodes.AwaitingBilling
                    && orders.TryGetValue(r.e.Id, out var os) && os.AllCancelled,
                prescriptionCorrectionInProgress = orders.TryGetValue(r.e.Id, out var oc) && oc.HasOpenCorrectionDraft,
                prescriptionSlipReissueRequired = orders.TryGetValue(r.e.Id, out var op) && op.SlipReissueRequired,

                // 受付の資格確認のまとめと、保険が選ばれているか（#530、reception-insurance.md 6.3・6.4節）。Reception の表だけで決める（行ごとに Patients を呼ばない）。
                eligibility = EligibilityCodes.Summary(insurance[r.e.Id].Summary),
                insuranceSelected = insurance[r.e.Id].InsuranceSelected,
            };
        }).ToList();

        recorder.Record(new AuditEvent(AuditAction.ReceptionListViewed, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { serviceDate = Iso(today), serverNow = now, items });
    }

    /// <summary>
    /// 受付の集まりの指示の状態（受付一覧・受付の読み）。前回の受診日は Reception が1回の照会で決めて添える（ADR-0042 の決定2）。
    /// 処方の印（#540）は取消した受付にも出すので、取消した受付も渡す。取消した受付には前回の受診日を添えず、その「本日の検査あり」の数は呼ぶ側が使わない（6.6節）。
    /// </summary>
    private static async Task<IReadOnlyDictionary<EncounterId, EncounterOrderState>> OrderStatesAsync(
        EncounterStore store, IEncounterOrderStateSource orderStates, List<EncounterSummary> summaries, CancellationToken ct)
    {
        if (summaries.Count == 0)
        {
            return new Dictionary<EncounterId, EncounterOrderState>();
        }

        var live = summaries.Where(s => s.Status != EncounterStatus.Cancelled).ToList();
        var previous = live.Count == 0
            ? new Dictionary<EncounterId, DateOnly>()
            : await store.PreviousServiceDatesAsync(live.Select(s => (s.EncounterId, s.PatientId, s.ServiceDate)).ToList(), ct);
        return await orderStates.GetAsync(
            summaries.Select(s => new EncounterOrderStateQuery(s.EncounterId, s.PatientId, s.ServiceDate,
                s.Status != EncounterStatus.Cancelled && previous.TryGetValue(s.EncounterId, out var d) ? d : null)).ToList(), ct);
    }

    /// <summary>
    /// 受付ごとの次の予約（6.5）。取消した受付には出さない（渡さない）。行と患者の組は、その行の受付の患者で引き、受付の ID を鍵にする（NV-19。HZ-010）。
    /// </summary>
    private static Task<IReadOnlyDictionary<EncounterId, NextAppointmentFact>> NextAppointmentsAsync(
        NextVisitFactsStore nextVisits, List<EncounterSummary> summaries, CancellationToken ct) =>
        nextVisits.NextAppointmentsAsync(
            summaries.Where(s => s.Status != EncounterStatus.Cancelled).Select(s => (s.EncounterId, s.PatientId, s.ServiceDate)).ToList(), ct);

    private static object? NextVisitGuideJson(NextVisitGuideSummary? guide) => guide is null ? null : new
    {
        guideId = guide.GuideId.Value,
        versionNumber = guide.VersionNumber,
        basis = guide.Basis,
        intervalCount = guide.IntervalCount,
        targetDate = Iso(guide.TargetDate),
        hasMemo = guide.HasMemo,
    };

    private static object NextAppointmentJson(NextAppointmentFact appointment) => new
    {
        appointmentId = appointment.AppointmentId.Value,
        serviceDate = Iso(appointment.ServiceDate),
        startTime = appointment.StartTime.ToString("HH:mm", CultureInfo.InvariantCulture),
        kind = appointment.Kind,
        status = appointment.Status,
    };

    internal static string SexCode(Sex sex) => sex switch
    {
        Sex.Male => "male",
        Sex.Female => "female",
        Sex.Other => "other",
        Sex.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(sex), sex, null),
    };

    private static object BillingJson(BillingLinkStatusView view) => new
    {
        status = StatusCode(view.Status),
        differentItems = view.DifferentItems,
        previousAttemptNotDelivered = view.PreviousAttemptNotDelivered,
        rejectionCategory = view.RejectionCategory switch
        {
            null => null,
            BillingRejectionCategory.BusinessError => "business_error",
            BillingRejectionCategory.AuthFailure => "auth_failure",
            BillingRejectionCategory.OtherTerminalInUse => "other_terminal_in_use",
            _ => throw new ArgumentOutOfRangeException(nameof(view)),
        },
        needsInquiry = view.NeedsInquiry,
        sameDayVisitSubmittedElsewhere = view.SameDayVisitSubmittedElsewhere,

        // 会計連携の形と結び付けの有無、不明の原因（billing-link-m3-ui.md 6.1・10節の2・5）。
        mode = view.Mode == BillingLinkMode.ReceiptVisitLink ? "receipt_visit_link" : "submission",
        linked = view.Linked,
        unknownCause = view.UnknownCause,

        // 警告つき受理の符号・一部だけ登録の残った部分と、中途データの状態（billing-medical-data.md 6.3。来院の状態とまとめない）。
        warningCode = view.WarningCode,
        partialRegistered = view.PartialRegistered,
        medicalData = view.MedicalData is { } md ? MedicalDataJson(md) : null,

        // 送った後に変わった印と、レセコンの側の受付の取消の示し（billing-link-m3.md 12.3・12.6。#431）。
        changedAfterSubmission = view.ChangedAfterSubmission is { } changed ? new { parts = changed.Parts, lastChangedAt = changed.LastChangedAt } : null,
        receiptVisitCancellation = view.ReceiptVisitCancellation,
        visitCancellation = view.VisitCancellation,

        // 最新の会計の結果の照会（billing-link-m3.md 14.9。REQ-502 の3 の「会計確定済み」）。状態と照会日時だけで、金額・伝票番号は出さない。
        settlement = view.Settlement is { } settlement ? new { state = settlement.State, inquiredAt = settlement.InquiredAt } : null,

        // 自動の送り直し・確定と同時の送信の状態（billing-automation.md 9節。画面B の state と同じ形）。
        automaticResend = AutomaticResendJson(view.AutomaticResend),
        automaticSend = AutomaticSendJson(view.AutomaticSend),
    };

    /// <summary>自動の送り直しの状態の形（会計連携の画面B と同じ項目・同じ順。billing-automation.md 9節）。</summary>
    internal static object? AutomaticResendJson(BillingAutomaticResend? resend) => resend is null ? null : new
    {
        state = resend.State,
        used = resend.Used,
        max = resend.Max,
        nextAt = resend.NextAt,
        stopCode = resend.StopCode,
    };

    /// <summary>確定と同時の送信の状態の形（会計連携の画面B と同じ項目・同じ順）。</summary>
    internal static object? AutomaticSendJson(BillingAutomaticSend? send) => send is null ? null : new
    {
        state = send.State,
        blockedCode = send.BlockedCode,
        blockedKind = send.BlockedKind,
    };

    private static object MedicalDataJson(BillingLinkStatusView view) => new
    {
        status = StatusCode(view.Status),
        differentItems = view.DifferentItems,
        previousAttemptNotDelivered = view.PreviousAttemptNotDelivered,
        needsInquiry = view.NeedsInquiry,
        unknownCause = view.UnknownCause,
        warningCode = view.WarningCode,
        partialRegistered = view.PartialRegistered,
        awaitingBillingMark = view.AwaitingBillingMark,
        deletion = view.Deletion,
        automaticResend = AutomaticResendJson(view.AutomaticResend),
        automaticSend = AutomaticSendJson(view.AutomaticSend),
    };

    private static string StatusCode(BillingLinkStatus status) => status switch
    {
        BillingLinkStatus.NotSubmitted => "not_submitted",
        BillingLinkStatus.Sending => "sending",
        BillingLinkStatus.Accepted => "accepted",
        BillingLinkStatus.Rejected => "rejected",
        BillingLinkStatus.Unknown => "unknown",
        BillingLinkStatus.Conflict => "conflict",
        BillingLinkStatus.AcceptedWithWarning => "accepted_with_warning",
        BillingLinkStatus.Partial => "partial",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    // ---- 受付1件 ----

    private static async Task<IResult> GetAsync(
        EncounterId encounterId, EncounterStore store, IStaffDirectory staff, IEncounterOrderStateSource orderStates, IPatientInsuranceDirectory insurances,
        NextVisitFactsStore nextVisits, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var summary = await store.GetAsync(encounterId, ct);
        if (summary is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var physicians = await StaffRefsAsync(staff, [summary.AttendingPhysician], ct);
        var orders = await OrderStatesAsync(store, orderStates, [summary], ct);
        var (insuranceSelection, eligibilityChecks, eligibility) = await InsuranceOfAsync(store, staff, insurances, summary, ct);
        var nextAppointments = await NextAppointmentsAsync(nextVisits, [summary], ct);
        await unitOfWork.CommitAsync(ct);

        // 患者の識別情報は返さない（画面は GET /api/patients/{patientId} で開き、閲覧の記録はそこで残る。7.1節）。
        return Results.Ok(new
        {
            encounterId = summary.EncounterId.Value,
            patientId = summary.PatientId.Value,
            serviceDate = Iso(summary.ServiceDate),
            acceptedAt = summary.AcceptedAt,
            department = new { id = summary.DepartmentId.Value, code = summary.DepartmentCode, name = summary.DepartmentName },
            attendingPhysician = physicians(summary.AttendingPhysician),
            visitKind = VisitKinds.Code(summary.VisitKind),
            status = EncounterStatusCodes.Code(summary.Status),
            appointmentId = summary.AppointmentId?.Value,
            labDueCount = summary.Status != EncounterStatus.Cancelled && orders.TryGetValue(summary.EncounterId, out var os) ? os.LabDueCount : 0, // 数だけ（中身は GET /api/encounters/{id}/lab-orders/due を権限つきで。6.6）
            nextVisitGuide = summary.Status != EncounterStatus.Cancelled && orders.TryGetValue(summary.EncounterId, out var og) ? NextVisitGuideJson(og.NextVisitGuide) : null,
            nextVisitLabCount = summary.Status != EncounterStatus.Cancelled && orders.TryGetValue(summary.EncounterId, out var on) ? on.NextVisitLabCount : 0,
            nextAppointment = nextAppointments.TryGetValue(summary.EncounterId, out var na) ? NextAppointmentJson(na) : null,
            insuranceSelection,
            eligibilityChecks,
            eligibility,
        });
    }

    /// <summary>
    /// 受付1件の保険の選択・資格確認（#530、reception-insurance.md 6.4節）。保険の中身（番号など）は返さない。
    /// insurance.record.view を持たない職員には、選んだ件・版と資格確認の行を返さず（null）、まとめの符号だけを返す。
    /// </summary>
    private static async Task<(object? Selection, object? Checks, string Eligibility)> InsuranceOfAsync(
        EncounterStore store, IStaffDirectory staff, IPatientInsuranceDirectory insurances, EncounterSummary summary, CancellationToken ct)
    {
        var selections = await EncounterInsuranceReads.CurrentSelectionsAsync(store.Db, [summary.EncounterId], ct);
        var current = selections.TryGetValue(summary.EncounterId, out var s) ? s : null;
        var checks = (await EncounterInsuranceReads.ChecksAsync(store.Db, [summary.EncounterId], ct))[summary.EncounterId].ToList();
        var eligibility = EligibilityCodes.Summary(EncounterInsuranceReads.Decide(checks, current));
        if (!await staff.CanStaffPerformAsync(store.CurrentStaff, Operation.InsuranceRecordView, ct))
        {
            return (null, null, eligibility);
        }

        var names = await StaffRefsAsync(staff, checks.Select(c => c.CheckedBy).Concat(current is null ? [] : [current.Selection.SelectedBy]), ct);
        object? selection = null;
        if (current is not null)
        {
            var versionIds = current.Members.Select(m => InsuranceVersionId.From(m.InsuranceVersionId)).ToList();
            var verified = await insurances.CheckVersionsAsync(summary.PatientId, versionIds, ct);
            var members = new List<object>();
            foreach (var m in current.Members)
            {
                var versionId = InsuranceVersionId.From(m.InsuranceVersionId);
                var version = await insurances.GetVersionAsync(summary.PatientId, versionId, ct);
                var check = verified.TryGetValue(versionId, out var v) ? v : null;
                members.Add(new
                {
                    position = (int)m.Position,
                    kind = m.Kind,
                    insuranceId = m.InsuranceId,
                    insuranceVersionId = m.InsuranceVersionId,
                    validity = version is null ? null : EligibilityCodes.Validity(InsuranceValidity.On(version.ValidityPeriod, summary.ServiceDate)),
                    isCurrentVersion = check?.IsCurrent ?? false,
                    insuranceRetracted = check?.InsuranceRetracted ?? false,
                });
            }

            selection = new
            {
                encounterId = summary.EncounterId.Value,
                selectionId = current.Selection.Id,
                sequence = current.Selection.Sequence,
                selectedAt = current.Selection.SelectedAt,
                selectedBy = names(current.Selection.SelectedBy),
                members,
                eligibility,
            };
        }

        var rows = checks.Select(c => new
        {
            checkId = c.Id,
            sequence = c.Sequence,
            outcome = c.Outcome,
            method = c.Method,
            insuranceId = c.InsuranceId,
            targetKind = c.TargetKind,
            checkedAt = c.CheckedAt,
            checkedBy = names(c.CheckedBy),
            insuranceVerificationRecorded = c.PatientVerificationId is not null,
        }).ToList();
        return (selection, rows, eligibility);
    }

    // ---- 診察を始める（REQ-301 の2） ----

    private static async Task<IResult> StartExaminationAsync(
        EncounterId encounterId, JsonElement body, EncounterStore store, IStaffDirectory staff, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var locked = await store.LockRowsAsync(encounterId, ct);
        if (locked is not { } rows)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "patientId");
        var patient = ReadPatientId(input);
        if (input.ErrorResult() is { } invalid || patient is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (rows.Encounter.PatientId != patient.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return ContextMismatch();
        }

        var status = EncounterStatusCodes.Parse(rows.State.Status);
        if (status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です");
        }

        var startedNow = false;
        // 予診済みは「診察を始める前」の側（#531、preinterview.md 6.6）。
        if (status is EncounterStatus.Accepted or EncounterStatus.PreExamined)
        {
            await store.TransitionAsync(rows.Encounter.Id, rows.Encounter.PatientId, rows.State, EncounterStatus.InExamination, Causes.ExaminationStarted, null, null, ct);
            status = EncounterStatus.InExamination;
            startedNow = true;
        }

        // 診察を始めた医師と時刻（受付済みから確定で直に診察終了に進んだ受付では、その遷移がないので null。7.1節）。
        var started = await store.Db.StatusChanges.AsNoTracking()
            .Where(c => c.EncounterId == rows.Encounter.Id && c.Cause == Causes.ExaminationStarted)
            .Select(c => new { ChangedBy = c.ChangedBy!.Value, c.ChangedAt }).SingleOrDefaultAsync(ct); // 診察の開始は職員の遷移だけ（system は billing_submitted だけ。CHECK）
        var refs = started is null ? null : await StaffRefsAsync(staff, [started.ChangedBy], ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            encounterId = rows.Encounter.Id.Value,
            status = EncounterStatusCodes.Code(status),
            startedNow,
            startedBy = started is null ? null : refs!(started.ChangedBy),
            startedAt = started?.ChangedAt,
        });
    }

    // ---- 受付の取消（REQ-103 の5、6.4節） ----

    /// <summary>
    /// 登録されたすべての実装（記録の Records、処方の Orders。docs/specs/prescriptions.md 4.2節）に聞き、どれかが「ある」なら true。
    /// 下書き・破棄した処方も「ある」に数える（prescriptions.md 13節の10：取り消すと処方の行が取消の受付に残るため）。
    /// </summary>
    internal static async Task<bool> HasAnyRecordAsync(IEnumerable<IEncounterRecordPresence> sources, EncounterId encounter, CancellationToken ct) =>
        (await RemainingRecordKindsAsync(sources, encounter, ct)).Count > 0;

    /// <summary>生きている記録がある実装の種類の符号（重なりを除き、符号の順。#531、preinterview.md 6.7）。なければ空。</summary>
    internal static async Task<IReadOnlyList<string>> RemainingRecordKindsAsync(IEnumerable<IEncounterRecordPresence> sources, EncounterId encounter, CancellationToken ct)
    {
        var kinds = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (await source.HasAnyRecordAsync(encounter, ct))
            {
                kinds.Add(source.RecordKind);
            }
        }

        return [.. kinds];
    }

    private static async Task<IResult> CancelAsync(
        EncounterId encounterId, JsonElement body, EncounterStore store, [FromServices] IEnumerable<IEncounterRecordPresence> records,
        IEncounterReceiptCancellationCheck receipt, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        // 受付の行をロックしてから記録の有無を確かめる（記録の作成も同じ行をロックするので、取消と記録の作成が同時に来ても1件ずつ。6.4節）。
        var locked = await store.LockRowsAsync(encounterId, ct);
        if (locked is not { } rows)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "patientId", "reason");
        var patient = ReadPatientId(input);
        var reason = NormalizeReason(input.String("reason", "理由は文字で入れてください"), "reason", input.Errors);
        if (input.ErrorResult() is { } invalid || patient is null || reason is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (rows.Encounter.PatientId != patient.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return ContextMismatch();
        }

        var status = EncounterStatusCodes.Parse(rows.State.Status);
        if (status == EncounterStatus.Cancelled)
        {
            // 同じ理由・同じ職員の二度押しは変えずに成功。それ以外は 409（最初の理由・職員・時刻を残す。6.1節）。
            // 送り直しは予約に触れない。戻した予約の ID は、予約のいまの状態でなく、この受付を指す「受付の取消」の出来事から引く（appointments.md 6.4節）。
            var cancel = await store.Db.StatusChanges.AsNoTracking()
                .SingleAsync(c => c.EncounterId == rows.Encounter.Id && c.Cause == Causes.Cancelled, ct);
            var sameRequest = cancel.ChangedBy == store.CurrentStaff && string.Equals(cancel.Reason, reason, StringComparison.Ordinal);
            var restored = sameRequest && rows.Encounter.AppointmentId is { } linked
                ? await store.Appointments.RestoredByCancellingAsync(rows.Encounter.Id, linked, ct)
                : null;
            await unitOfWork.RollbackAsync(ct);
            return sameRequest
                ? CancelledResult(rows.Encounter.Id, restored)
                : Problem(StatusCodes.Status409Conflict, "encounter-already-cancelled", "この受付は既に取り消されています");
        }

        // 会計済みは、記録をすべて取消していても取り消さない（書き出しの遷移の一覧に settled → cancelled はない。戻すのは M3-16 の手での戻し。billing-link-m3.md 14.3）。
        if (status == EncounterStatus.Settled)
        {
            await unitOfWork.RollbackAsync(ct);
            return EncounterSettled();
        }

        // レセコンの側（billing-link-m3.md 12.6。#431）：#422 の仮の止め（会計待ちなら 409 encounter-billing-submitted）を、BillingLink の台帳の答えに置き換える。
        // 受付の行のロックの後、記録の有無の確かめの前に聞く（照会・削除が済むまで、ほかの判断をしない）。
        var answer = await receipt.CheckAsync(rows.Encounter.Id, ct);
        if (ReceiptCancellationProblem(answer) is { } stop)
        {
            await unitOfWork.RollbackAsync(ct);
            return stop;
        }

        // 「診察終了」でも、生きている記録・処方がなければ取り消せる（記録がすべて取消された受付。終わりの状態へ進む遷移で、後ろへは戻さない。ADR-0037 の決定3）。
        // 何が残っているかを示す（予診は医事職員が読めないので、画面は中身でなく種類だけを出す。#531、preinterview.md 6.7）。
        var remaining = await RemainingRecordKindsAsync(records, rows.Encounter.Id, ct);
        if (remaining.Count > 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "encounter-has-records", "記録がある受付は取り消せません", new() { ["remainingRecordKinds"] = remaining });
        }

        var returned = await EncounterCancellation.CancelCoreAsync(store, recorder, rows.Encounter, rows.State, reason, ct);
        await unitOfWork.CommitAsync(ct);
        return CancelledResult(rows.Encounter.Id, returned, answer == EncounterReceiptCancellationAnswer.ReceiptSystemOwned ? "at_receipt_required" : null);
    }

    /// <summary>会計済みの受付の取消の 409（billing-link-m3.md 14.3）。</summary>
    internal static IResult EncounterSettled() =>
        Problem(StatusCodes.Status409Conflict, "encounter-settled", "会計済みの受付は取り消せません");

    /// <summary>レセコンの側の答えの 409（12.6 の表）。取り消してよければ null。</summary>
    internal static IResult? ReceiptCancellationProblem(EncounterReceiptCancellationAnswer answer) => answer switch
    {
        EncounterReceiptCancellationAnswer.None or EncounterReceiptCancellationAnswer.ReceiptSystemOwned => null,
        EncounterReceiptCancellationAnswer.Unsettled => Problem(StatusCodes.Status409Conflict, "billing-state-unsettled",
            "会計連携の送信の結果を待っているか、結果が分かりません。先に照会してください"),
        EncounterReceiptCancellationAnswer.MedicalDataLive => Problem(StatusCodes.Status409Conflict, "medical-data-deletion-required",
            "レセコンに中途データがあります。先に中途データを削除してください"),
        EncounterReceiptCancellationAnswer.ZeroOwnedLive => Problem(StatusCodes.Status409Conflict, "receipt-visit-cancellation-required",
            "レセコンの受付が残っています。会計連携の画面からレセコンの受付を取り消してください"),
        EncounterReceiptCancellationAnswer.ReceiptVisitConflict => Problem(StatusCodes.Status409Conflict, "receipt-visit-conflict",
            "レセコンに内容の違う受付があります。レセコンの側を確かめ、照会し直してから取り消してください"),
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, null),
    };

    /// <summary>取消の応答。restoredAppointmentId は、この取消で予約済みに戻した予約（なければ null。画面が「予約を予約済みに戻しました」と知らせる。7.2節）。</summary>
    /// receiptVisitCancellation は、レセコンの側で受付の取消が要るとき "at_receipt_required"（receipt_system の結び付け。billing-link-m3.md 12.6）。
    private static IResult CancelledResult(EncounterId encounter, AppointmentId? restored, string? receiptVisitCancellation = null) =>
        Results.Ok(new { encounterId = encounter.Value, status = EncounterStatusCodes.Cancelled, restoredAppointmentId = restored?.Value, receiptVisitCancellation });
}
