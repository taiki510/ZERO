using System.Text.Json;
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
/// 受付で使う保険の選択と、受付ごとの資格確認の記録（docs/specs/reception-insurance.md 6・7節。#530）。
/// 判定の順は受付の既存の口（visit-flow.md 7節）にそろえる：認証 → 操作の権限（appointment.manage はエンドポイント、insurance.record.view はハンドラー。403）→
/// 受付のロック（404）→ 入力の検査（400）→ 本文の患者の照らし（409 record-context-mismatch）→ 二重送信 → 業務の判断（409）。
/// 保険は、受付の行から読んだ患者と組でだけ引く（本文の patientId は使わない。HZ-143）。失敗の本文・ログに保険の ID・番号を写さない。
/// </summary>
internal static class EncounterInsuranceEndpoints
{
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/encounters/{encounterId}/insurance-selections", SelectAsync).RequireOperation(Operation.AppointmentManage);
        api.MapPost("/encounters/{encounterId}/eligibility-checks", CheckAsync).RequireOperation(Operation.AppointmentManage);
    }

    /// <summary>エンドポイントの依存（引数を短くする）。</summary>
    internal sealed record Deps(
        EncounterStore Store, IPatientInsuranceDirectory Insurances, IPatientInsuranceVerificationRecorder Verifications, IStaffDirectory Staff,
        IAuthorizationDenialLog Denials, IAuditRecorder Recorder, IUnitOfWork UnitOfWork, TimeProvider Clock)
    {
        public ReceptionDbContext Db => Store.Db;
    }

    private static IResult Problem(int status, string type, string title) =>
        Results.Json(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "urn:zero:problem:" + type,
            ["title"] = title,
            ["status"] = status,
        }, contentType: "application/problem+json", statusCode: status);

    private static IResult Conflict(string type, string title) => Problem(StatusCodes.Status409Conflict, type, title);

    private static IResult ContextMismatch() => Conflict("record-context-mismatch", "開いている患者と受付の患者が違います。患者を開き直してください");

    private static IResult Cancelled() => Conflict("encounter-cancelled", "取り消された受付です");

    private static IResult RequestIdReused() => Conflict("request-id-reused", "この操作は既に別の内容で記録しています");

    private static IResult Retracted() => Conflict("insurance-retracted", "取り消された保険です。保険を読み直してください");

    private static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>
    /// 受付の保険（候補の保険を見る権限 insurance.record.view）を持つか。持たなければ、業務の作業の単位を取り消し、拒否の記録をそれだけのトランザクションで残して 403（6.1節の1）。
    /// </summary>
    private static async Task<IResult?> RequireInsuranceViewAsync(Deps d, CancellationToken ct)
    {
        await d.UnitOfWork.BeginAsync(ct);
        if (await d.Staff.CanStaffPerformAsync(d.Store.CurrentStaff, Operation.InsuranceRecordView, ct))
        {
            return null;
        }

        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await d.UnitOfWork.RollbackAsync(timeout.Token);
        await d.UnitOfWork.BeginAsync(timeout.Token);
        await d.Denials.RecordAsync(Operation.InsuranceRecordView.Id, timeout.Token);
        await d.UnitOfWork.CommitAsync(timeout.Token);
        return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "この操作の権限がありません");
    }

    /// <summary>
    /// 受付の患者のものでない保険（ない・別の患者・別の医療機関を区別しない）：何も書かず、拒否の記録と監査「拒否」（患者は受付の患者、対象は受付）を残して 409（6.1節の8、9.1節）。
    /// </summary>
    private static async Task<IResult> NotAvailableAsync(Deps d, AuditAction action, EncounterRow encounter)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await d.UnitOfWork.RollbackAsync(timeout.Token);
        await d.UnitOfWork.BeginAsync(timeout.Token);
        await d.Denials.RecordAsync("reception.insurance_not_available", timeout.Token);
        d.Recorder.Record(new AuditEvent(action, AuditOutcome.Denied)
        {
            Patient = encounter.PatientId,
            Target = new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(encounter.Id.Value)),
        });
        await d.UnitOfWork.CommitAsync(timeout.Token);
        return Conflict("insurance-not-available", "この患者の保険として見つかりません。保険を読み直してください");
    }

    private static async Task<IResult> RollbackAsync(Deps d, IResult result, CancellationToken ct)
    {
        await d.UnitOfWork.RollbackAsync(ct);
        return result;
    }

    private static DateOnly TodayInTokyo(TimeProvider clock) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Tokyo).DateTime);

    private static PatientId? ReadPatientId(RequestBody input)
    {
        if (PatientId.TryParse(input.String("patientId", "患者の指定が正しくありません"), out var patient))
        {
            return patient;
        }

        input.Errors["patientId"] = ["患者の指定が正しくありません"];
        return null;
    }

    private static Guid? ReadRequestId(RequestBody input)
    {
        if (Guid.TryParse(input.String("requestId", "要求の識別子が正しくありません"), out var requestId) && requestId != Guid.Empty)
        {
            return requestId;
        }

        input.Errors["requestId"] = ["要求の識別子が正しくありません"];
        return null;
    }

    // ---- 選ぶ・選び直す（6.1節） ----

    private static async Task<IResult> SelectAsync(EncounterId encounterId, JsonElement body,
        EncounterStore store, IPatientInsuranceDirectory insurances, IPatientInsuranceVerificationRecorder verifications, IStaffDirectory staff,
        IAuthorizationDenialLog denials, IAuditRecorder recorder, IUnitOfWork unitOfWork, TimeProvider clock, CancellationToken ct)
    {
        var d = new Deps(store, insurances, verifications, staff, denials, recorder, unitOfWork, clock);
        if (await RequireInsuranceViewAsync(d, ct) is { } forbidden)
        {
            return forbidden;
        }

        return await SelectCoreAsync(d, encounterId, body, retried: false, ct);
    }

    private static async Task<IResult> SelectCoreAsync(Deps d, EncounterId encounterId, JsonElement body, bool retried, CancellationToken ct)
    {
        var locked = await d.Store.LockRowsAsync(encounterId, ct);
        if (locked is not { } rows)
        {
            return await RollbackAsync(d, NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "patientId", "requestId", "expectedSelectionId", "medical", "publicExpenses");
        var patient = ReadPatientId(input);
        var requestId = ReadRequestId(input);
        EncounterInsuranceSelectionId? expected = null;
        if (input.Has("expectedSelectionId"))
        {
            if (Guid.TryParse(input.String("expectedSelectionId", "今の選択の指定が正しくありません"), out var e) && e != Guid.Empty)
            {
                expected = EncounterInsuranceSelectionId.From(e);
            }
            else
            {
                input.Errors["expectedSelectionId"] = ["今の選択の指定が正しくありません"];
            }
        }

        InsuranceVersionId? medical = null;
        if (input.Has("medical"))
        {
            if (InsuranceVersionId.TryParse(input.String("medical", "主保険の指定が正しくありません"), out var m))
            {
                medical = m;
            }
            else
            {
                input.Errors["medical"] = ["主保険の指定が正しくありません"];
            }
        }

        var publics = new List<InsuranceVersionId>();
        if (input.Element("publicExpenses") is { } list)
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > InsuranceSelectionPosition.MaxPublicExpenses)
            {
                input.Errors["publicExpenses"] = [$"公費は{InsuranceSelectionPosition.MaxPublicExpenses}つまで選べます"];
            }
            else
            {
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && InsuranceVersionId.TryParse(item.GetString(), out var p))
                    {
                        publics.Add(p);
                    }
                    else
                    {
                        input.Errors["publicExpenses"] = ["公費の指定が正しくありません"];
                        break;
                    }
                }
            }
        }

        var versions = (medical is { } mv ? new[] { mv } : []).Concat(publics).ToList();
        if (versions.Distinct().Count() != versions.Count)
        {
            input.Errors["publicExpenses"] = ["同じ保険を2回選んでいます"];
        }

        if (input.ErrorResult() is { } invalid || patient is null || requestId is null)
        {
            return await RollbackAsync(d, input.ErrorResult()!, ct);
        }

        if (rows.Encounter.PatientId != patient.Value)
        {
            return await RollbackAsync(d, ContextMismatch(), ct);
        }

        // 二重送信（ロックの下で判定する。同じ requestId が同時に届いても、先の要求の行を見て 200 にする）。
        if (await SameSelectionRequestAsync(d, rows.Encounter, requestId.Value, medical, publics, ct) is { } replay)
        {
            return replay;
        }

        if (EncounterStatusCodes.Parse(rows.State.Status) == EncounterStatus.Cancelled)
        {
            return await RollbackAsync(d, Cancelled(), ct);
        }

        // 7. 別の端末で先に選ばれていないか（ロックの後に読むので、同じ受付への同時の選択は片方だけが通る）。
        var current = await d.Db.InsuranceSelections.AsNoTracking().Where(s => s.EncounterId == rows.Encounter.Id)
            .OrderByDescending(s => s.Sequence).FirstOrDefaultAsync(ct);
        if (current?.Id != expected)
        {
            return await RollbackAsync(d, Conflict("insurance-selection-conflict", "別の端末で先に保険が選ばれました。読み直してください"), ct);
        }

        // 8. 版の確かめ（受付の行の患者で引く）。辞書にない版を、ほかの判定より先に拒む。
        var checks = await d.Insurances.CheckVersionsAsync(rows.Encounter.PatientId, versions, ct);
        if (versions.Any(v => !checks.ContainsKey(v)))
        {
            return await NotAvailableAsync(d, AuditAction.ReceptionInsuranceSelected, rows.Encounter);
        }

        if (versions.Any(v => checks[v].InsuranceRetracted))
        {
            return await RollbackAsync(d, Retracted(), ct);
        }

        if (versions.Any(v => !checks[v].IsCurrent))
        {
            return await RollbackAsync(d, Conflict("insurance-version-stale", "保険が直されています。保険を読み直して選び直してください"), ct);
        }

        if ((medical is { } mk && checks[mk].Kind != InsuranceKind.Medical) || publics.Any(p => checks[p].Kind != InsuranceKind.PublicExpense))
        {
            return await RollbackAsync(d, Conflict("insurance-kind-mismatch", "主保険と公費の選び方が違います"), ct);
        }

        if (versions.Select(v => checks[v].InsuranceId).Distinct().Count() != versions.Count)
        {
            return await RollbackAsync(d, Results.ValidationProblem(new Dictionary<string, string[]> { ["publicExpenses"] = ["同じ保険を2回選んでいます"] }), ct);
        }

        // 10. 選択の行と中身の行を足す。
        var selection = new InsuranceSelectionRow
        {
            Id = EncounterInsuranceSelectionId.From(Guid.NewGuid()),
            EncounterId = rows.Encounter.Id,
            PatientId = rows.Encounter.PatientId,
            Sequence = (current?.Sequence ?? 0) + 1,
            PrevSequence = current?.Sequence,
            RequestId = requestId.Value,
            SelectedBy = d.Store.CurrentStaff,
        };
        d.Db.InsuranceSelections.Add(selection);
        var members = Members(medical, publics, checks).Select(m => new InsuranceSelectionMemberRow
        {
            SelectionId = selection.Id,
            PatientId = rows.Encounter.PatientId,
            Position = m.Position,
            Kind = EligibilityCodes.Kind(m.Kind),
            InsuranceId = m.Insurance,
            InsuranceVersionId = m.Version,
        }).ToList();
        d.Db.InsuranceSelectionMembers.AddRange(members);
        d.Recorder.Record(new AuditEvent(AuditAction.ReceptionInsuranceSelected, AuditOutcome.Succeeded)
        {
            Patient = rows.Encounter.PatientId,
            Target = new AuditTarget(AuditTargetType.EncounterInsuranceSelection, AuditTargetId.From(selection.Id.Value)),
        });
        try
        {
            await d.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 11. 同じ requestId を別の受付で同時に送った（ロックの行が別々）。新しいトランザクションで二重送信の判定に読み替える。
            await d.UnitOfWork.RollbackAsync(ct);
            return await SelectCoreAsync(d, encounterId, body, retried: true, ct);
        }

        var response = await SelectionResponseAsync(d, rows.Encounter, selection, members, ct);
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Json(response, statusCode: StatusCodes.Status201Created);
    }

    private static IEnumerable<(InsuranceSelectionPosition Position, InsuranceKind Kind, InsuranceId Insurance, InsuranceVersionId Version)> Members(
        InsuranceVersionId? medical, List<InsuranceVersionId> publics, IReadOnlyDictionary<InsuranceVersionId, InsuranceVersionCheck> checks)
    {
        if (medical is { } m)
        {
            yield return (InsuranceSelectionPosition.Medical, InsuranceKind.Medical, checks[m].InsuranceId, m);
        }

        for (var i = 0; i < publics.Count; i++)
        {
            yield return (InsuranceSelectionPosition.PublicExpense(i + 1), InsuranceKind.PublicExpense, checks[publics[i]].InsuranceId, publics[i]);
        }
    }

    /// <summary>
    /// 同じ requestId の選択があれば：同じ受付・同じ職員・同じ中身（位置ごとの版）なら 200（足さない、監査も足さない）、どれかが違えば 409。なければ null。
    /// </summary>
    private static async Task<IResult?> SameSelectionRequestAsync(
        Deps d, EncounterRow encounter, Guid requestId, InsuranceVersionId? medical, List<InsuranceVersionId> publics, CancellationToken ct)
    {
        var existing = await d.Db.InsuranceSelections.AsNoTracking().SingleOrDefaultAsync(s => s.RequestId == requestId, ct);
        if (existing is null)
        {
            return null;
        }

        var members = await d.Db.InsuranceSelectionMembers.AsNoTracking().Where(m => m.SelectionId == existing.Id).OrderBy(m => m.Position).ToListAsync(ct);
        var asked = (medical is { } m ? new[] { (InsuranceSelectionPosition.Medical, Version: m) } : [])
            .Concat(publics.Select((p, i) => (InsuranceSelectionPosition.PublicExpense(i + 1), Version: p))).ToList();
        var same = existing.EncounterId == encounter.Id && existing.SelectedBy == d.Store.CurrentStaff
            && members.Select(x => (x.Position, x.InsuranceVersionId)).SequenceEqual(asked);
        if (!same)
        {
            return await RollbackAsync(d, RequestIdReused(), ct);
        }

        var response = await SelectionResponseAsync(d, encounter, existing, members, ct);
        await d.UnitOfWork.RollbackAsync(ct); // 書いたのはロックだけ
        return Results.Ok(response);
    }

    private static async Task<object> SelectionResponseAsync(
        Deps d, EncounterRow encounter, InsuranceSelectionRow selection, IReadOnlyList<InsuranceSelectionMemberRow> members, CancellationToken ct)
    {
        var names = await d.Staff.GetDisplayNamesAsync([selection.SelectedBy], ct);
        var items = new List<object>();
        foreach (var m in members.OrderBy(x => x.Position))
        {
            var version = await d.Insurances.GetVersionAsync(encounter.PatientId, m.InsuranceVersionId, ct)
                ?? throw new InvalidOperationException("選択の版が受付の患者の版として読めません。");
            items.Add(new
            {
                position = m.Position.Value,
                kind = m.Kind,
                insuranceId = m.InsuranceId.Value,
                insuranceVersionId = m.InsuranceVersionId.Value,
                validity = EligibilityCodes.Validity(InsuranceValidity.On(version.ValidityPeriod, encounter.ServiceDate)),
            });
        }

        var summary = await EncounterInsuranceReads.SummaryAsync(d.Db, encounter.Id, ct);
        return new
        {
            encounterId = encounter.Id.Value,
            selectionId = selection.Id.Value,
            sequence = selection.Sequence,
            selectedAt = selection.SelectedAt,
            selectedBy = new { staffId = selection.SelectedBy.Value, displayName = names.TryGetValue(selection.SelectedBy, out var n) ? n : null },
            members = items,
            eligibility = EligibilityCodes.Summary(summary),
        };
    }

    // ---- 資格確認を記録する（6.2節） ----

    private static async Task<IResult> CheckAsync(EncounterId encounterId, JsonElement body,
        EncounterStore store, IPatientInsuranceDirectory insurances, IPatientInsuranceVerificationRecorder verifications, IStaffDirectory staff,
        IAuthorizationDenialLog denials, IAuditRecorder recorder, IUnitOfWork unitOfWork, TimeProvider clock, CancellationToken ct)
    {
        var d = new Deps(store, insurances, verifications, staff, denials, recorder, unitOfWork, clock);
        if (await RequireInsuranceViewAsync(d, ct) is { } forbidden)
        {
            return forbidden;
        }

        return await CheckCoreAsync(d, encounterId, body, retried: false, ct);
    }

    private sealed record CheckRequest(Guid RequestId, EligibilityOutcome Outcome, string? Method, InsuranceId? Insurance, InsuranceKind? TargetKind);

    private static async Task<IResult> CheckCoreAsync(Deps d, EncounterId encounterId, JsonElement body, bool retried, CancellationToken ct)
    {
        var locked = await d.Store.LockRowsAsync(encounterId, ct);
        if (locked is not { } rows)
        {
            return await RollbackAsync(d, NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "patientId", "requestId", "outcome", "method", "insuranceId", "targetKind");
        var patient = ReadPatientId(input);
        var requestId = ReadRequestId(input);
        if (!EligibilityCodes.TryParseOutcome(input.String("outcome", "確認の結果を選んでください"), out var outcome))
        {
            input.Errors["outcome"] = ["確認の結果を選んでください"];
        }

        var method = input.String("method", "確認の方法が正しくありません");
        if (method is not null && !EligibilityCodes.Methods.ContainsKey(method))
        {
            input.Errors["method"] = ["確認の方法が正しくありません"];
        }

        InsuranceId? insurance = null;
        if (input.Has("insuranceId"))
        {
            if (InsuranceId.TryParse(input.String("insuranceId", "保険の指定が正しくありません"), out var i))
            {
                insurance = i;
            }
            else
            {
                input.Errors["insuranceId"] = ["保険の指定が正しくありません"];
            }
        }

        InsuranceKind? targetKind = null;
        if (input.Has("targetKind"))
        {
            if (EligibilityCodes.TryParseKind(input.String("targetKind", "主保険か公費かを選んでください"), out var k))
            {
                targetKind = k;
            }
            else
            {
                input.Errors["targetKind"] = ["主保険か公費かを選んでください"];
            }
        }

        if (!input.Errors.ContainsKey("outcome") && outcome == EligibilityOutcome.Verified && (method is null || !input.Has("insuranceId")))
        {
            input.Errors["outcome"] = ["確認できたときは、方法と保険を選んでください"];
        }

        // 種類は、保険を指さない「確認できなかった」のときだけ受け取る（保険を指すときはサーバーが件の種類を写す。2か所から受けない）。
        if (input.Has("insuranceId") && input.Has("targetKind"))
        {
            input.Errors["targetKind"] = ["保険を選んだときは、種類を送らないでください"];
        }
        else if (!input.Has("insuranceId") && !input.Has("targetKind") && !input.Errors.ContainsKey("targetKind"))
        {
            input.Errors["targetKind"] = ["主保険か公費かを選んでください"];
        }

        if (input.ErrorResult() is { } invalid || patient is null || requestId is null)
        {
            return await RollbackAsync(d, input.ErrorResult()!, ct);
        }

        if (rows.Encounter.PatientId != patient.Value)
        {
            return await RollbackAsync(d, ContextMismatch(), ct);
        }

        var request = new CheckRequest(requestId.Value, outcome, method, insurance, targetKind);
        if (await SameCheckRequestAsync(d, rows.Encounter, request, ct) is { } replay)
        {
            return replay;
        }

        if (EncounterStatusCodes.Parse(rows.State.Status) == EncounterStatus.Cancelled)
        {
            return await RollbackAsync(d, Cancelled(), ct);
        }

        // 6. 保険を指すなら、受付の患者と組で件を引く。
        InsuranceKind kind;
        string? validity = null;
        if (insurance is { } ins)
        {
            var found = await d.Insurances.GetAsync(rows.Encounter.PatientId, ins, ct);
            if (found is null)
            {
                return await NotAvailableAsync(d, AuditAction.ReceptionEligibilityChecked, rows.Encounter);
            }

            if (found.CurrentVersion.Retracted && outcome == EligibilityOutcome.Verified)
            {
                return await RollbackAsync(d, Retracted(), ct);
            }

            kind = found.Kind;
            validity = EligibilityCodes.Validity(InsuranceValidity.On(found.CurrentVersion.ValidityPeriod, rows.Encounter.ServiceDate));
        }
        else
        {
            kind = targetKind!.Value;
        }

        // 7. 確認できて、職員が insurance.record も持つときだけ、Patients の確かめの記録を同じトランザクションで足す（3.5節）。
        var checkId = EncounterEligibilityCheckId.From(Guid.NewGuid());
        Guid? patientVerification = null;
        if (outcome == EligibilityOutcome.Verified
            && await d.Staff.CanStaffPerformAsync(d.Store.CurrentStaff, Operation.InsuranceRecord, ct))
        {
            var result = await d.Verifications.RecordAsync(
                rows.Encounter.PatientId, insurance!.Value, TodayInTokyo(d.Clock), EligibilityCodes.Methods[method!], checkId.Value, ct);
            switch (result.Outcome)
            {
                case InsuranceVerificationOutcome.Recorded or InsuranceVerificationOutcome.AlreadyRecorded when result.VerificationId is { } id:
                    patientVerification = id;
                    break;
                case InsuranceVerificationOutcome.InsuranceRetracted:
                    // 6 と 7 の間に別の端末で取り消された（6 の読みはロックを取らない）。何も書かない。
                    return await RollbackAsync(d, Retracted(), ct);
                default:
                    // 起きないはずの結果（件は消えない、同じ時計の今日、今作った ID）。作業の単位を取り消して 500。
                    await d.UnitOfWork.RollbackAsync(ct);
                    throw new InvalidOperationException("保険の確かめの記録が想定外の結果を返しました。");
            }
        }

        var maxSequence = await d.Db.EligibilityChecks.AsNoTracking().Where(c => c.EncounterId == rows.Encounter.Id)
            .MaxAsync(c => (int?)c.Sequence, ct) ?? 0;
        var row = new EligibilityCheckRow
        {
            Id = checkId,
            EncounterId = rows.Encounter.Id,
            PatientId = rows.Encounter.PatientId,
            Sequence = maxSequence + 1,
            Outcome = EligibilityCodes.Outcome(outcome),
            Method = method,
            InsuranceId = insurance?.Value,
            TargetKind = EligibilityCodes.Kind(kind),
            PatientVerificationId = patientVerification,
            RequestId = requestId.Value,
            CheckedBy = d.Store.CurrentStaff,
        };
        d.Db.EligibilityChecks.Add(row);
        d.Recorder.Record(new AuditEvent(AuditAction.ReceptionEligibilityChecked, AuditOutcome.Succeeded)
        {
            Patient = rows.Encounter.PatientId,
            Target = new AuditTarget(AuditTargetType.EncounterEligibilityCheck, AuditTargetId.From(row.Id.Value)),
        });
        try
        {
            await d.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex) && !retried)
        {
            await d.UnitOfWork.RollbackAsync(ct);
            return await CheckCoreAsync(d, encounterId, body, retried: true, ct);
        }

        var response = await CheckResponseAsync(d, rows.Encounter, row, validity, ct);
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Json(response, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult?> SameCheckRequestAsync(Deps d, EncounterRow encounter, CheckRequest request, CancellationToken ct)
    {
        var existing = await d.Db.EligibilityChecks.AsNoTracking().SingleOrDefaultAsync(c => c.RequestId == request.RequestId, ct);
        if (existing is null)
        {
            return null;
        }

        var same = existing.EncounterId == encounter.Id && existing.CheckedBy == d.Store.CurrentStaff
            && existing.Outcome == EligibilityCodes.Outcome(request.Outcome)
            && string.Equals(existing.Method, request.Method, StringComparison.Ordinal)
            && existing.InsuranceId == request.Insurance?.Value
            && (request.Insurance is not null || existing.TargetKind == EligibilityCodes.Kind(request.TargetKind!.Value));
        if (!same)
        {
            return await RollbackAsync(d, RequestIdReused(), ct);
        }

        // 期間の判定は、そのときの件の今の版で計算し直す（行には持たない。3.4節）。
        string? validity = null;
        if (existing.InsuranceId is { } id && await d.Insurances.GetAsync(encounter.PatientId, InsuranceId.From(id), ct) is { } found)
        {
            validity = EligibilityCodes.Validity(InsuranceValidity.On(found.CurrentVersion.ValidityPeriod, encounter.ServiceDate));
        }

        var response = await CheckResponseAsync(d, encounter, existing, validity, ct);
        await d.UnitOfWork.RollbackAsync(ct);
        return Results.Ok(response);
    }

    private static async Task<object> CheckResponseAsync(Deps d, EncounterRow encounter, EligibilityCheckRow row, string? validity, CancellationToken ct)
    {
        var names = await d.Staff.GetDisplayNamesAsync([row.CheckedBy], ct);
        var summary = await EncounterInsuranceReads.SummaryAsync(d.Db, encounter.Id, ct);
        return new
        {
            encounterId = encounter.Id.Value,
            checkId = row.Id.Value,
            sequence = row.Sequence,
            outcome = row.Outcome,
            method = row.Method,
            insuranceId = row.InsuranceId,
            targetKind = row.TargetKind,
            checkedAt = row.CheckedAt,
            checkedBy = new { staffId = row.CheckedBy.Value, displayName = names.TryGetValue(row.CheckedBy, out var n) ? n : null },
            insuranceValidity = validity,
            insuranceVerificationRecorded = row.PatientVerificationId is not null,
            eligibility = EligibilityCodes.Summary(summary),
        };
    }
}

/// <summary>受付の保険の選択・資格確認の読み（受付一覧・受付1件・書き込みの応答。6.3・6.4節）。Reception の表だけを読む。</summary>
internal static class EncounterInsuranceReads
{
    internal sealed record CurrentSelection(InsuranceSelectionRow Selection, IReadOnlyList<InsuranceSelectionMemberRow> Members);

    /// <summary>受付ごとの今の選択（なければ辞書に入らない）。</summary>
    public static async Task<IReadOnlyDictionary<EncounterId, CurrentSelection>> CurrentSelectionsAsync(ReceptionDbContext db, IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        var ids = encounters.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<EncounterId, CurrentSelection>();
        }

        var all = db.InsuranceSelections.AsNoTracking();
        var selections = await all.Where(s => ids.Contains(s.EncounterId) && !all.Any(n => n.EncounterId == s.EncounterId && n.Sequence > s.Sequence)).ToListAsync(ct);
        var selectionIds = selections.Select(s => s.Id).ToList();
        var members = (await db.InsuranceSelectionMembers.AsNoTracking().Where(m => selectionIds.Contains(m.SelectionId)).ToListAsync(ct))
            .ToLookup(m => m.SelectionId);
        return selections.ToDictionary(s => s.EncounterId, s => new CurrentSelection(s, members[s.Id].OrderBy(m => m.Position).ToList()));
    }

    /// <summary>受付ごとの資格確認の行（番号の順）。</summary>
    public static async Task<ILookup<EncounterId, EligibilityCheckRow>> ChecksAsync(ReceptionDbContext db, IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        var ids = encounters.Distinct().ToList();
        var rows = ids.Count == 0 ? [] : await db.EligibilityChecks.AsNoTracking().Where(c => ids.Contains(c.EncounterId)).OrderBy(c => c.Sequence).ToListAsync(ct);
        return rows.ToLookup(r => r.EncounterId);
    }

    public static EncounterEligibilitySummary Decide(IEnumerable<EligibilityCheckRow> checks, CurrentSelection? selection) =>
        EligibilitySummaryRule.Decide(
            checks.Select(c => new EligibilityFact(c.Sequence, EligibilityCodes.ParseOutcome(c.Outcome), c.InsuranceId, EligibilityCodes.ParseKind(c.TargetKind))).ToList(),
            selection?.Members.Select(m => m.InsuranceId.Value).ToList());

    /// <summary>受付ごとのまとめと、今の選択に中身があるか（受付一覧）。</summary>
    public static async Task<IReadOnlyDictionary<EncounterId, (EncounterEligibilitySummary Summary, bool InsuranceSelected)>> SummariesAsync(
        ReceptionDbContext db, IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        var selections = await CurrentSelectionsAsync(db, encounters, ct);
        var checks = await ChecksAsync(db, encounters, ct);
        return encounters.Distinct().ToDictionary(e => e, e =>
        {
            var selection = selections.TryGetValue(e, out var s) ? s : null;
            return (Decide(checks[e], selection), selection is { Members.Count: > 0 });
        });
    }

    public static async Task<EncounterEligibilitySummary> SummaryAsync(ReceptionDbContext db, EncounterId encounter, CancellationToken ct) =>
        (await SummariesAsync(db, [encounter], ct))[encounter].Summary;
}
