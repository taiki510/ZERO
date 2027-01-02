using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 持ち主が receipt_system の医療機関の、レセコンの受付の一覧・既存の受付への結び付け・レセコンの受付から受付を作る口
/// （docs/specs/billing-link-m3.md 6.4・6.4.1・6.4.2。ADR-0035 決定2）。判定の順は、認証 → 操作の権限（403）→ 対象（404）→ 入力（400）→ 業務（409）。
/// 相手の読み直しはトランザクションの外で行い、相手の患者の識別情報（患者番号・氏名カナ・生年月日）はログ・監査に出さない（6.2）。
/// </summary>
internal sealed class ReceiptVisitOperations(
    SubmissionLedger ledger, AdapterInvoker invoker, BillingLinkSettingStore settings, IEncounterProgress progress, IEncounterDirectory encounters,
    IEncounterCreation creation, IPatientDirectory patients, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user, ITenantContext tenant,
    IStaffDirectory staff, IDepartmentDirectory departments)
{
    private const string Match = "match";
    private const string Mismatch = "mismatch";
    private const string NotComparable = "not_comparable";

    private StaffId Staff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が会計連携の操作を呼びました。");

    // ---- 一覧（6.4・6.4.2） ----

    public async Task<IResult> ListAsync(string? date, string? patientId, CancellationToken ct)
    {
        var today = await ledger.TodayAsync(ct);
        PatientId? onlyPatient = null;
        if (patientId is not null)
        {
            // 患者の絞り込み（画面の結び付けの流れ。PR #460 のセキュリティの推奨1）：形を検証し、医療機関の範囲で見えなければ 404。
            if (!PatientId.TryParse(patientId, out var parsed))
            {
                return await RollbackAsync(Invalid("patientId", "患者の指定が正しくありません"), ct);
            }

            if (!await patients.ExistsAsync(parsed, ct))
            {
                return await RollbackAsync(NotFoundResults.NotFound(), ct);
            }

            onlyPatient = parsed;
        }

        if (date is null || !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return await RollbackAsync(Invalid("date", "日付を YYYY-MM-DD の形で指定してください"), ct);
        }

        if (day > today)
        {
            return await RollbackAsync(Invalid("date", "未来の日のレセコンの受付は見られません"), ct);
        }

        if (await settings.ReadOwnerAsync(ct) != Owners.ReceiptSystem)
        {
            return await RollbackAsync(NotUsed(), ct);
        }

        await unitOfWork.RollbackAsync(ct);
        if (await invoker.ListAsync(new ReceiptVisitListQuery(tenant.Required, day)) is not ReceiptVisitListOutcome.Listed listed)
        {
            return ListUnavailable();
        }

        var numbers = listed.Items.Select(i => i.Patient.Value).Distinct(StringComparer.Ordinal).ToList();
        var byNumber = await ledger.FindPatientsByNumbersAsync(numbers, ct);
        var items = listed.Items.Where(i => onlyPatient is null || (byNumber.TryGetValue(i.Patient.Value, out var p) && p == onlyPatient.Value)).ToList();
        var shownPatients = items.Select(i => byNumber.TryGetValue(i.Patient.Value, out var p) ? p : (PatientId?)null).OfType<PatientId>().Distinct().ToList();
        var banners = await patients.GetBannersAsync(shownPatients, ct);
        var keys = await patients.GetIdentityKeysAsync(shownPatients, ct);
        var links = await ledger.VisitLinksOfDayAsync(day, ct);

        // 結び付けの候補と同じ患者のほかの受付（billing-link-m3-ui.md 10節の1。示した患者の、その日の取消でない受付だけ）と、
        // レセコンの診療科・医師コードの対応（3節の列）。どれも示した患者・その日の範囲で、閲覧の記録は下の患者ごとの記録が覆う。
        var dayEncounters = await encounters.ListOfPatientsOnDateAsync(shownPatients, day, ct);
        var (submittedSet, linkedSet) = await ledger.SubmittedOrLinkedAsync([.. dayEncounters.Select(e => e.EncounterId)], ct);
        var (departmentLinks, physicianLinks) = await ledger.CurrentCodeLinksAsync(ct);
        var departmentNames = (await departments.ListAsync(ct)).ToDictionary(d => d.DepartmentId, d => d.Name);
        var staffNames = await staff.GetDisplayNamesAsync(
            dayEncounters.Select(e => e.AttendingPhysician).Concat(physicianLinks.Values).Distinct().ToList(), ct);
        var encountersByPatient = dayEncounters.ToLookup(e => e.PatientId);

        var rows = items.Select(i =>
        {
            PatientBanner? banner = byNumber.TryGetValue(i.Patient.Value, out var p) && banners.TryGetValue(p, out var b) ? b : null;
            var key = banner is not null && keys.TryGetValue(banner.PatientId, out var k) ? k : null;
            links.TryGetValue(i.Ref.Value, out var link);
            var linked = link.Owner is not null;

            // 別の患者の受付に結び付いた行は、サーバーが比べた真偽だけを返す（相手の患者ID・受付ID・時刻は返さない。PR #460 のセキュリティの推奨2）。
            var linkedToThisPatient = linked && banner is not null && link.Patient == banner.PatientId;
            return new
            {
                externalVisitRef = i.Ref.Value,
                externalPatientNumber = i.Patient.Value,
                serviceDate = Iso(i.ServiceDate),
                receiptDepartmentCode = i.Department.Value,
                receiptPhysicianCode = i.Facts.Physician?.Value,
                visitTime = i.Facts.VisitTime?.ToString("HH:mm", CultureInfo.InvariantCulture),
                receiptIdentity = new { nameKana = i.PatientIdentity?.NameKana, birthDate = i.PatientIdentity?.BirthDate is { } bd ? Iso(bd) : null, sex = i.PatientIdentity?.Sex switch { ReceiptSex.Male => "male", ReceiptSex.Female => "female", _ => null } },
                zeroPatient = banner is null ? null : new
                {
                    patientId = banner.PatientId.Value,
                    patientNumber = banner.PatientNumber.ToString(),
                    name = banner.Name,
                    nameKana = banner.NameKana,
                    birthDate = Iso(banner.BirthDate),
                    hasSameKana = banner.HasSameKana,
                    hasActiveIdentityLink = banner.ActiveIdentityLinks.Count > 0,
                },
                receiptDepartment = new
                {
                    code = i.Department.Value,
                    departmentId = departmentLinks.TryGetValue(i.Department.Value, out var dep0) ? dep0.Value : (Guid?)null,
                    name = departmentLinks.TryGetValue(i.Department.Value, out var dep) && departmentNames.TryGetValue(dep, out var dn) ? dn : null,
                },
                receiptPhysician = i.Facts.Physician is { } pc
                    ? new
                    {
                        code = pc.Value,
                        staffId = physicianLinks.TryGetValue(pc.Value, out var ps) ? ps.Value : (Guid?)null,
                        displayName = physicianLinks.TryGetValue(pc.Value, out var ps2) && staffNames.TryGetValue(ps2, out var pn) ? pn : null,
                    }
                    : null,
                zeroEncounters = banner is null
                    ? null
                    : encountersByPatient[banner.PatientId].Select(e => new
                    {
                        encounterId = e.EncounterId.Value,
                        acceptedAt = e.AcceptedAt,
                        department = new { id = e.DepartmentId.Value, code = e.DepartmentCode, name = e.DepartmentName },
                        attendingPhysician = new { staffId = e.AttendingPhysician.Value, displayName = staffNames.TryGetValue(e.AttendingPhysician, out var an) ? an : null },
                        visitKind = e.VisitKind == VisitKind.First ? "first" : "return",
                        status = StatusCode(e.Status),
                        linked = linkedSet.Contains(e.EncounterId),
                        submitted = submittedSet.Contains(e.EncounterId),
                        sameDepartment = departmentLinks.TryGetValue(i.Department.Value, out var d2) && d2 == e.DepartmentId,
                    }).ToList(),
                identityMatch = IdentityMatch(i.PatientIdentity, key),
                linkedEncounterId = linkedToThisPatient ? link.Encounter.Value : (Guid?)null,
                linkedToOtherPatient = linked && !linkedToThisPatient,
            };
        }).ToList();

        // 閲覧の記録（6.4、#429 の【設計判断】）：見た日付と件数を追記だけの表に1行置き、監査はその行を対象として、
        // 示した ZERO の患者ごとに1件（患者ID）と、患者なしの1件（対応のない行の件数・0件の一覧を見たことは表の行にある）を毎回積む。
        // 件数は示した行のうちで数える（患者の絞り込みのときは、その患者の行だけが示した行）。表と監査は応答の前の1つのトランザクションで書く。
        var unmatched = items.Count(i => !byNumber.ContainsKey(i.Patient.Value));
        await unitOfWork.BeginAsync(ct);
        var view = await ledger.InsertReceiptVisitListViewAsync(day, onlyPatient, shownPatients.Count, unmatched, Staff, ct);
        var target = new AuditTarget(AuditTargetType.ReceiptVisitListView, new AuditTargetId(view));
        foreach (var shown in shownPatients)
        {
            recorder.Record(new AuditEvent(AuditAction.BillingLinkReceiptVisitsListed, AuditOutcome.Succeeded) { Patient = shown, Target = target });
        }

        recorder.Record(new AuditEvent(AuditAction.BillingLinkReceiptVisitsListed, AuditOutcome.Succeeded) { Target = target });

        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { date = Iso(day), items = rows });
    }

    // ---- 既存の受付への結び付け（6.4・6.4.2） ----

    public Task<IResult> LinkAsync(EncounterId encounterId, JsonElement body, CancellationToken ct) => LinkCoreAsync(encounterId, body, retried: false, ct);

    private async Task<IResult> LinkCoreAsync(EncounterId encounterId, JsonElement body, bool retried, CancellationToken ct)
    {
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "patientId", "serviceDate", "externalVisitRef", "identityConfirmed");
        var patient = ReadPatientId(input);
        var serviceDate = ReadDate(input, "serviceDate");
        var visitRef = ReadVisitRef(input);
        RequireConfirmed(input);
        if (input.ErrorResult() is { } invalid || patient is null || serviceDate is null || visitRef is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        if (await settings.ReadOwnerAsync(ct) != Owners.ReceiptSystem)
        {
            return await RollbackAsync(NotUsed(), ct);
        }

        // 1. 本文の患者と受付の患者が違えば止める（画面が別の患者を開いたまま残っている）。
        if (summary.PatientId != patient.Value)
        {
            return await RollbackAsync(ContextMismatch(), ct);
        }

        // 素早く断るロックなしの読み（手順3と同じ確かめをロックの後にもう一度行う）。
        if (await LinkRefusalAsync(summary, serviceDate.Value, visitRef.Value, ct) is { } early)
        {
            return await RollbackAsync(early, ct);
        }

        // 2. トランザクションの外で相手の受付を読み直し、識別情報を照らし合わせる（画面が送った値は使わない）。
        await unitOfWork.RollbackAsync(ct);
        var (row, unavailable) = await ReadReceiptVisitAsync(serviceDate.Value, visitRef.Value);
        if (unavailable is not null)
        {
            return unavailable;
        }

        if (await IdentityRefusalAsync(row!, summary.PatientId, ct) is { } identity)
        {
            return identity;
        }

        // 3. 受付をロックして、送信の行・結び付けを確かめ、患者番号・診療日・診療科が合うことを確かめて足す（ロックの順：encounter_state → visit_link → 監査）。
        var locked = await progress.LockAsync(encounterId, ct) ?? throw new InvalidOperationException("受付が見えなくなりました。");
        _ = locked;
        summary = await encounters.GetAsync(encounterId, ct) ?? throw new InvalidOperationException("受付が見えなくなりました。");
        if (await LinkRefusalAsync(summary, serviceDate.Value, visitRef.Value, ct) is { } refused)
        {
            return await RollbackAsync(refused, ct);
        }

        var current = await ledger.FindCurrentLinkAsync(summary.PatientId, ct);
        var department = await ledger.FindDepartmentLinkAsync(summary.DepartmentId, forUpdate: false, ct);
        if (current is null || department is null || current.Number.Value != row!.Patient.Value || row.ServiceDate != summary.ServiceDate
            || department.ReceiptCode != row.Department.Value)
        {
            return await RollbackAsync(Mismatch409(), ct);
        }

        var physicianDiffers = await PhysicianDiffersAsync(row, summary.AttendingPhysician, ct);
        try
        {
            await ledger.InsertReceiptSystemVisitLinkAsync(summary.EncounterId, summary.PatientId, current.LinkId, current.Number, row.ServiceDate, row.Department, row.Ref, Staff, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && !retried)
        {
            // 同じレセコンの受付を同時に別の受付へ結び付けた。やり直して 409 にする（エラーのログに出さない。visit-flow.md 6.0）。
            await unitOfWork.RollbackAsync(ct);
            return await LinkCoreAsync(encounterId, body, retried: true, ct);
        }

        RecordLinked(summary.PatientId, summary.EncounterId);
        var answer = await LinkAnswerAsync(summary.EncounterId, summary.PatientId, physicianDiffers, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(answer);
    }

    /// <summary>結び付けを止める理由（取り消した受付、送信の行がある、別のレセコンの受付に結び付いている、そのレセコンの受付が別の受付に結び付いている）。冪等の 200 もここで返す。</summary>
    private async Task<IResult?> LinkRefusalAsync(EncounterSummary summary, DateOnly serviceDate, ExternalVisitRef visitRef, CancellationToken ct)
    {
        if (summary.Status == EncounterStatus.Cancelled)
        {
            return Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です");
        }

        if (await ledger.FindVisitLinkOfEncounterAsync(summary.EncounterId, ct) is { } existing)
        {
            if (existing.ServiceDate == serviceDate && existing.ExternalVisitRef == visitRef.Value)
            {
                // 冪等：同じ中身なら同じ応答（何も足さない。医師の違いは読み直さないので分からない）。
                return Results.Ok(await LinkAnswerAsync(summary.EncounterId, summary.PatientId, null, ct));
            }

            return Problem(StatusCodes.Status409Conflict, "encounter-already-linked", "この受付は既に別のレセコンの受付に結び付いています");
        }

        // 1つの受付に来院の送信と結び付けを並べない（ADR-0035 決定2。どの状態でも、owner が何でも、M2.5 の行も）。
        if (await ledger.HasVisitRegistrationAsync(summary.EncounterId, ct))
        {
            return Problem(StatusCodes.Status409Conflict, "visit-registration-exists",
                "この受付は来院の送信があるので、レセコンの受付に結び付けられません。送信の画面から扱ってください");
        }

        if (await ledger.FindVisitLinkOfReceiptVisitAsync(serviceDate, visitRef, ct) is not null)
        {
            return Problem(StatusCodes.Status409Conflict, "receipt-visit-already-linked", "このレセコンの受付は既に別の受付に結び付いています");
        }

        return null;
    }

    private async Task<object> LinkAnswerAsync(EncounterId encounter, PatientId patient, bool? physicianDiffers, CancellationToken ct)
    {
        var banner = await patients.GetBannerAsync(patient, ct) ?? throw new InvalidOperationException("受付の患者が見えなくなりました。");
        return new
        {
            encounterId = encounter.Value,
            patient = new { patientId = banner.PatientId.Value, patientNumber = banner.PatientNumber.ToString(), name = banner.Name },
            physicianDiffers,
        };
    }

    // ---- レセコンの受付から受付を作る（6.4.1） ----

    public Task<IResult> CreateAsync(JsonElement body, CancellationToken ct) => CreateCoreAsync(body, retried: false, ct);

    private async Task<IResult> CreateCoreAsync(JsonElement body, bool retried, CancellationToken ct)
    {
        // 2. appointment.manage は Reception の口で、認証済みの職員について確かめる（本文の職員ではない）。部品を呼ぶ前、何も書く前。
        var grant = await creation.AuthorizeAsync(Staff, ct);
        if (grant is null)
        {
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "この操作の権限がありません");
        }

        var input = RequestBody.Read(body, "requestId", "serviceDate", "externalVisitRef", "patientId", "attendingPhysician", "visitKind", "appointmentId",
            "revertNoShow", "identityConfirmed", "identityLinkAcknowledged");
        var patient = ReadPatientId(input);

        // 3. 本文の患者が見えなければ 404、形の誤りは 400。
        if (patient is { } p && !await patients.ExistsAsync(p, ct))
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        if (!Guid.TryParse(input.String("requestId", "受付の識別子が正しくありません"), out var requestId) || requestId == Guid.Empty)
        {
            input.Errors["requestId"] = ["受付の識別子が正しくありません"];
        }

        var serviceDate = ReadDate(input, "serviceDate");
        var visitRef = ReadVisitRef(input);
        if (!StaffId.TryParse(input.String("attendingPhysician", "担当医が見つからないか、医師ではありません"), out var physician))
        {
            input.Errors["attendingPhysician"] = ["担当医が見つからないか、医師ではありません"];
        }

        VisitKind visitKind = VisitKind.First;
        switch (input.String("visitKind", "来院の種類を選んでください"))
        {
            case "first":
                visitKind = VisitKind.First;
                break;
            case "return":
                visitKind = VisitKind.Return;
                break;
            default:
                input.Errors["visitKind"] = ["来院の種類を選んでください"];
                break;
        }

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
        var acknowledged = input.Bool("identityLinkAcknowledged", "同一人物の疑いの確かめの形が正しくありません");
        RequireConfirmed(input);
        if (input.ErrorResult() is { } invalid || patient is null || serviceDate is null || visitRef is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        // 4. 冪等の確かめ（業務の 409 より先）。1回目が成功した後の送り直しは、設定・日付が変わっていても1回目の結果を返す（部品を呼ばない）。
        if (await creation.FindCreatedAsync(grant, EncounterRequestId.From(requestId), ct) is { } made)
        {
            return await SameRequestAsync(made.Encounter, made.Patient, patient.Value, serviceDate.Value, visitRef.Value, ct);
        }

        // 5. ロックなしの読み（素早く断る）。
        if (await settings.ReadOwnerAsync(ct) != Owners.ReceiptSystem)
        {
            return await RollbackAsync(NotUsed(), ct);
        }

        if (serviceDate.Value != await ledger.TodayAsync(ct))
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "receipt-visit-not-today",
                "今日でないレセコンの受付からは受付を作れません。既にある受付に結び付けてください"), ct);
        }

        if (await AlreadyLinkedAsync(serviceDate.Value, visitRef.Value, patient.Value, ct) is { } linkedElsewhere)
        {
            return await RollbackAsync(linkedElsewhere, ct);
        }

        // 6. トランザクションの外で相手の受付を読み直す。
        await unitOfWork.RollbackAsync(ct);
        var (row, unavailable) = await ReadReceiptVisitAsync(serviceDate.Value, visitRef.Value);
        if (unavailable is not null)
        {
            return unavailable;
        }

        // 7. 行の患者番号から患者の対応（今の値）を引き、患者を決める（本文から取らない）。
        var linkedPatient = await ledger.FindPatientByNumberAsync(row!.Patient, ct);
        if (linkedPatient is null)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "patient-link-missing",
                "このレセコンの患者番号は、ZERO の患者に対応づけられていません。先に患者の対応づけを行ってください"), ct);
        }

        var decided = linkedPatient.Value.Patient;
        if (decided != patient.Value)
        {
            return await RollbackAsync(ContextMismatch(), ct);
        }

        // 8. 患者の識別情報の照らし合わせ。
        if (await IdentityRefusalAsync(row, decided, ct) is { } identity)
        {
            return identity;
        }

        // 9. 診療科は対応から決める（本文から取らない）。医師の違いは止めずに示す。
        var department = await ledger.FindDepartmentByCodeAsync(row.Department, ct);
        if (department is null)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "department-link-missing",
                "このレセコンの診療科コードは、ZERO の診療科に対応づけられていません。管理者に対応づけを頼んでください"), ct);
        }

        var physicianDiffers = await PhysicianDiffersAsync(row, physician, ct);
        await unitOfWork.RollbackAsync(ct);

        // 10. トランザクション：受付を作り（Reception の規則を同じコードで通す）、結び付けを足す。どちらか一方だけが残ることはない。
        var request = new EncounterCreationRequest(EncounterRequestId.From(requestId), decided, department.Value, physician, visitKind, null, acknowledged, appointment, revertNoShow);
        var outcome = await creation.CreateAsync(grant, request, ct);
        switch (outcome)
        {
            case EncounterCreationOutcome.Rejected { Reason: EncounterCreationRejection.SameDayEncounterExists } sameDay:
                await unitOfWork.RollbackAsync(ct);
                return await SameDayAsync(sameDay, ct);
            case EncounterCreationOutcome.Rejected { Reason: EncounterCreationRejection.DepartmentUnavailable }:
                return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "department-unavailable",
                    "このレセコンの診療科に対応づけた ZERO の診療科は使えません。管理者に知らせてください"), ct);
            case EncounterCreationOutcome.Rejected rejected:
                return await RollbackAsync(EncounterCreationResults.ToResult(rejected), ct);
            case EncounterCreationOutcome.SameRequest same:
                await unitOfWork.RollbackAsync(ct);
                return await SameRequestAsync(same.Encounter, decided, patient.Value, serviceDate.Value, visitRef.Value, ct);
            case EncounterCreationOutcome.RetryRequired when !retried:
                await unitOfWork.RollbackAsync(ct);
                return await CreateCoreAsync(body, retried: true, ct);
            case EncounterCreationOutcome.Created created:
                // そのレセコンの受付がまだ結び付いていないことを読み直し、手順7で決めた患者の今の対応の行で結び付ける（番号から引き直さない。HZ-106・HZ-108）。
                if (await ledger.FindVisitLinkOfReceiptVisitAsync(serviceDate.Value, visitRef.Value, ct) is not null)
                {
                    await unitOfWork.RollbackAsync(ct);
                    return await AlreadyLinkedAsync(serviceDate.Value, visitRef.Value, patient.Value, ct) ?? Problem(StatusCodes.Status409Conflict,
                        "receipt-visit-already-linked", "このレセコンの受付は既に別の受付に結び付いています");
                }

                var current = await ledger.FindCurrentLinkAsync(decided, ct);
                if (current is null || current.Number.Value != row.Patient.Value)
                {
                    return await RollbackAsync(Mismatch409(), ct);
                }

                try
                {
                    await ledger.InsertReceiptSystemVisitLinkAsync(created.Encounter, decided, current.LinkId, current.Number, row.ServiceDate, row.Department, row.Ref, Staff, ct);
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && !retried)
                {
                    // 同じレセコンの受付を同時に結び付けた。取り消して1回だけやり直し、手順4・5の読みで返す（エラーのログに出さない）。
                    await unitOfWork.RollbackAsync(ct);
                    return await CreateCoreAsync(body, retried: true, ct);
                }

                RecordLinked(decided, created.Encounter);
                var answer = await CreatedAnswerAsync(created.Encounter, decided, physicianDiffers, appointment, ct);
                await unitOfWork.CommitAsync(ct);
                return Results.Json(answer, statusCode: StatusCodes.Status201Created);
            default:
                throw new InvalidOperationException("受付の作成の結果が想定外です。");
        }
    }

    /// <summary>同じ requestId の受付 E がある：E の患者が本文と同じで、E の結び付けが同じレセコンの受付なら 200（1回目と同じ形）。違えば 409 request-id-reused。</summary>
    private async Task<IResult> SameRequestAsync(EncounterId encounter, PatientId encounterPatient, PatientId bodyPatient, DateOnly serviceDate, ExternalVisitRef visitRef, CancellationToken ct)
    {
        var link = await ledger.FindVisitLinkOfEncounterAsync(encounter, ct);
        if (encounterPatient != bodyPatient || link is null || link.ServiceDate != serviceDate || link.ExternalVisitRef != visitRef.Value)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "request-id-reused", "この受付は既に別の内容で受け付けています"), ct);
        }

        var appointment = await encounters.GetAsync(encounter, ct);
        var answer = await CreatedAnswerAsync(encounter, encounterPatient, null, appointment?.AppointmentId, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(answer);
    }

    /// <summary>そのレセコンの受付がすでに結び付いていれば 409（結び付いた受付の患者が本文の患者と同じときだけ、その受付IDを返す）。</summary>
    private async Task<IResult?> AlreadyLinkedAsync(DateOnly serviceDate, ExternalVisitRef visitRef, PatientId bodyPatient, CancellationToken ct)
    {
        if (await ledger.FindVisitLinkOfReceiptVisitAsync(serviceDate, visitRef, ct) is not { } link)
        {
            return null;
        }

        var extra = link.Patient == bodyPatient ? new Dictionary<string, object?> { ["encounterId"] = link.Encounter.Value } : null;
        return Problem(StatusCodes.Status409Conflict, "receipt-visit-already-linked", "このレセコンの受付は既に受付に結び付いています", extra);
    }

    /// <summary>
    /// 同じ日・同じ診療科の受付があるとき（6.4.1。PR #459 の臨床安全の推奨2）：常に 409 same-day-encounter-exists で、既にある受付と、その受付に結び付けがあるかを返す。
    /// </summary>
    private async Task<IResult> SameDayAsync(EncounterCreationOutcome.Rejected rejected, CancellationToken ct)
    {
        var existing = rejected.Extra?.TryGetValue("existingEncounter", out var value) == true ? value : null;
        var existingId = existing?.GetType().GetProperty("encounterId")?.GetValue(existing) is Guid id ? EncounterId.From(id) : (EncounterId?)null;
        var linked = existingId is { } e && await ledger.HasVisitLinkAsync(e, ct);
        await unitOfWork.RollbackAsync(ct);
        return EncounterCreationResults.ToResult(rejected, new Dictionary<string, object?> { ["existingEncounterLinked"] = linked });
    }

    private async Task<object> CreatedAnswerAsync(EncounterId encounter, PatientId patient, bool? physicianDiffers, AppointmentId? appointment, CancellationToken ct)
    {
        var banner = await patients.GetBannerAsync(patient, ct) ?? throw new InvalidOperationException("受付の患者が見えなくなりました。");
        return new
        {
            encounterId = encounter.Value,
            patient = new { patientId = banner.PatientId.Value, patientNumber = banner.PatientNumber.ToString(), name = banner.Name },
            physicianDiffers,
            appointmentId = appointment?.Value,
        };
    }

    // ---- 共通 ----

    /// <summary>トランザクションの外で相手の一覧を読み、該当の行を取る。読めなければ 503、行がなければ（取り消された・ない）409 receipt-visit-not-found。</summary>
    private async Task<(ReceiptVisitListItem? Row, IResult? Stop)> ReadReceiptVisitAsync(DateOnly serviceDate, ExternalVisitRef visitRef)
    {
        if (await invoker.ListAsync(new ReceiptVisitListQuery(tenant.Required, serviceDate)) is not ReceiptVisitListOutcome.Listed listed)
        {
            return (null, ListUnavailable());
        }

        var row = listed.Items.FirstOrDefault(i => i.Ref.Value == visitRef.Value);
        return row is null
            ? (null, Problem(StatusCodes.Status409Conflict, "receipt-visit-not-found", "レセコンの受付が見つかりません（取り消された可能性があります）。一覧を読み直してください"))
            : (row, null);
    }

    /// <summary>
    /// 患者の識別情報の照らし合わせ（HZ-108）。合わない・比べられないときは 409 receipt-patient-identity-mismatch で止め、監査に患者IDを残す（別の短いトランザクション）。
    /// 職員の確かめでは越えられない。値はログ・監査・応答に出さない。
    /// </summary>
    private async Task<IResult?> IdentityRefusalAsync(ReceiptVisitListItem row, PatientId patient, CancellationToken ct)
    {
        var key = await patients.GetIdentityKeyAsync(patient, ct);
        var result = IdentityMatch(row.PatientIdentity, key);
        if (result == Match)
        {
            return null;
        }

        await unitOfWork.RollbackAsync(ct);
        await unitOfWork.BeginAsync(ct);
        recorder.Record(new AuditEvent(AuditAction.BillingLinkReceiptIdentityMismatch, AuditOutcome.Failed) { Patient = patient });
        await unitOfWork.CommitAsync(ct);
        return Problem(StatusCodes.Status409Conflict, "receipt-patient-identity-mismatch",
            "レセコンの受付の患者と、ZERO の患者の氏名カナ・生年月日が合いません（または比べられません）。患者の対応づけを確かめてください",
            new Dictionary<string, object?> { ["identityMatch"] = result });
    }

    /// <summary>生年月日とカナの読みの鍵と、性別を比べる（6.4、orca-adapter.md 4.1）。どちらかの側の値が欠ける・鍵が作れないときは not_comparable。</summary>
    internal static string IdentityMatch(ReceiptPatientIdentity? receipt, PatientIdentityKey? zero)
    {
        // 性別は、両方に男女があって違うときだけ効く（片方にないときは今までどおり。orca-adapter.md 4.1、#1636）。
        if (PatientComparison.SexDiffers(receipt?.Sex, zero?.Sex) is true)
        {
            return Mismatch;
        }

        if (receipt?.NameKana is not { } kana || receipt.BirthDate is not { } birth || zero?.Reading is not { } zeroReading || zero.BirthDate is not { } zeroBirth
            || !PatientReading.TryCreateKey(kana, out var receiptReading))
        {
            return NotComparable;
        }

        return PatientReading.SameReading(receiptReading, zeroReading) && birth == zeroBirth ? Match : Mismatch;
    }

    /// <summary>行の医師コードの対応（今の値）が担当医と違うか（対応がない、行に医師コードがないを含む）。</summary>
    private async Task<bool> PhysicianDiffersAsync(ReceiptVisitListItem row, StaffId attending, CancellationToken ct) =>
        row.Facts.Physician is not { } code || await ledger.FindPhysicianByCodeAsync(code, ct) != attending;

    private void RecordLinked(PatientId patient, EncounterId encounter) =>
        recorder.Record(new AuditEvent(AuditAction.BillingLinkReceiptVisitLinked, AuditOutcome.Succeeded)
        {
            Patient = patient,
            Target = new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(encounter.Value)),
        });

    private static void RequireConfirmed(RequestBody input)
    {
        // 画面を通らない呼び出しで確かめを省かせない（6.4）。
        if (!input.Has("identityConfirmed") || !input.Bool("identityConfirmed", "患者の確かめの形が正しくありません"))
        {
            input.Errors["identityConfirmed"] = ["レセコンの受付の患者と ZERO の患者を並べて確かめてください"];
        }
    }

    private static DateOnly? ReadDate(RequestBody input, string name)
    {
        if (DateOnly.TryParseExact(input.String(name, "日付の形が正しくありません"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        input.Errors[name] = ["日付を YYYY-MM-DD の形で指定してください"];
        return null;
    }

    private static ExternalVisitRef? ReadVisitRef(RequestBody input)
    {
        if (ExternalVisitRef.TryParse(input.String("externalVisitRef", "レセコンの受付の指定が正しくありません"), out var visitRef))
        {
            return visitRef;
        }

        input.Errors["externalVisitRef"] = ["レセコンの受付の指定が正しくありません"];
        return null;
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

    private async Task<IResult> RollbackAsync(IResult result, CancellationToken ct)
    {
        await unitOfWork.RollbackAsync(ct);
        return result;
    }

    private static IResult Invalid(string field, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult NotUsed() =>
        Problem(StatusCodes.Status409Conflict, "receipt-visit-link-not-used",
            "この医療機関は ZERO が受付を持つ設定なので、レセコンの受付の結び付けは使いません");

    private static IResult ListUnavailable() =>
        Problem(StatusCodes.Status503ServiceUnavailable, "receipt-visit-list-unavailable", "レセコンの受付の一覧を取得できませんでした。しばらくしてからやり直してください");

    private static IResult Mismatch409() =>
        Problem(StatusCodes.Status409Conflict, "receipt-visit-mismatch", "レセコンの受付の患者番号・診療日・診療科が、この受付と合いません");

    private static IResult ContextMismatch() =>
        Problem(StatusCodes.Status409Conflict, "record-context-mismatch", "開いている患者と、受付・レセコンの受付の患者が違います。開き直してください");

    /// <summary>受付の状態の符号（変換は Reception の1か所。#531、preinterview.md 6.6）。</summary>
    private static string StatusCode(EncounterStatus status) => EncounterStatusCodeNames.Of(status);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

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
}
