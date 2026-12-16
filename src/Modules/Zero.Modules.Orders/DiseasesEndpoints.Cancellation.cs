using System.Text.Json;
using Microsoft.AspNetCore.Http;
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
/// 病名の取消・取消の前の読み・看護師と管理栄養士の今の病名の読み（docs/specs/diseases.md 15.5、ADR-0048、#470。REQ-406・REQ-407）。
/// 取消は追記だけの表 orders.disease_cancellation に1行を足し、版・中身・修飾語・受付の状態は変えない。応答・409 は病名の中身と取消の理由を返さない。
/// </summary>
internal static partial class DiseasesEndpoints
{
    /// <summary>取消の区分（15.3。DB の CHECK と同じ）。</summary>
    private static readonly string[] CancelCauses = ["mixup", "other"];

    /// <summary>空白とみなす文字（全角の空白を含む。DB の CHECK の btrim と同じ集まり）。</summary>
    private static readonly char[] CancelReasonBlank = [' ', '\t', '\n', '\r', '\f', '\v', '　'];

    private const int MaxCancelReasonLength = 500;

    // ---- 取消（15.5.1） ----

    private static async Task<IResult> CancelAsync(
        DiseaseId diseaseId, JsonElement body, DiseaseStore store, IEncounterProgress progress, IDiseaseSubmissionFacts submissions, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        // 0. 本文の形（何も読まず、何も書かない）。
        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "versionId", "cause", "reason");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        EncounterId? encounter = EncounterId.TryParse(input.String("encounterId", "受付の指定が正しくありません"), out var e) ? e : null;
        if (encounter is null)
        {
            input.Errors["encounterId"] = ["受付の指定が正しくありません"];
        }

        DiseaseVersionId? versionId = DiseaseVersionId.TryParse(input.String("versionId", "版の指定が正しくありません"), out var v) ? v : null;
        if (versionId is null)
        {
            input.Errors["versionId"] = ["版の指定が正しくありません"];
        }

        var cause = input.String("cause", "取消の区分の指定が正しくありません");
        var reason = input.String("reason", "取消の理由の指定が正しくありません");
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null || versionId is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult() ?? BadRequest("invalid-cancel", "取消の指定が正しくありません");
        }

        if (cause is null || !CancelCauses.Contains(cause, StringComparer.Ordinal))
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("invalid-cancel-cause", "取消の区分は mixup・other のどれかです");
        }

        if (reason is null || reason.Trim(CancelReasonBlank).Length == 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("cancel-reason-required", "取消の理由を書いてください");
        }

        if (reason.Length > MaxCancelReasonLength)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("cancel-reason-too-long", "取消の理由は500文字以内で書いてください");
        }

        // 1. 病名の行を読む（見えなければ 404）。本文の患者を病名の患者と照らす（6.1）。
        await unitOfWork.BeginAsync(ct);
        var disease = await store.DiseaseAsync(diseaseId.Value, ct);
        if (disease is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (disease.PatientId != patient.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, PatientId.From(disease.PatientId), DiseaseTarget(disease.Id));
        }

        // 2. 操作した受付の行だけをロックする（15.2）。見えなければ 404。受付の患者を本文の患者と照らす。
        var locked = await progress.LockAsync(encounter.Value, ct);
        if (locked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (locked.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, PatientId.From(disease.PatientId), DiseaseTarget(disease.Id));
        }

        // 3. 同じ職員の同じ requestId：同じ病名・受付・版・区分・理由なら1回目と同じ応答。違えば 409（1回目の ID を返さない。REQ-406 の5）。
        var staff = store.CurrentStaff.Value;
        if (await store.CancellationByRequestAsync(staff, requestId, ct) is { } done)
        {
            var same = done.DiseaseId == disease.Id && done.EncounterId == encounter.Value.Value && done.CancelledVersionId == versionId.Value.Value
                       && done.Cause == cause && done.Reason == reason;
            if (!same)
            {
                await unitOfWork.RollbackAsync(ct);
                return Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
            }

            var sentAgain = await SentEncountersAsync(store, submissions, disease.Id, ct);
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(CancelledBody(done, sentAgain.Count));
        }

        // 3a. 取消の受付からは取消さない。それ以外の状態（受付済み〜会計済み）は受ける（REQ-406 の7）。
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "取り消された受付です");
        }

        // 4. 患者の病名の勧告ロック（6.0）。5. 取消は病名ごとに一度だけ（取消の日時・職員を返さない）。
        await store.LockPatientDiseasesAsync(disease.PatientId, ct);
        if (await store.CancellationAsync(disease.Id, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("disease-already-cancelled", "この病名は既に取消されています。画面を開き直してください");
        }

        // 6. 本文の版：見えない・別の病名・別の患者の版なら取り違えの未遂。最新の版でなければ 409（今の版の ID と番号だけ。REQ-406 の4）。
        var version = await store.VersionAsync(versionId.Value.Value, ct);
        if (version is null || version.DiseaseId != disease.Id || version.PatientId != disease.PatientId)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, PatientId.From(disease.PatientId), DiseaseTarget(disease.Id));
        }

        var latest = await store.LatestVersionOfDiseaseAsync(disease.Id, ct);
        if (latest.Id != version.Id)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("disease-version-conflict", "この病名は別の画面で変えられています。開き直して確かめてください", new()
            {
                ["currentVersionId"] = latest.Id,
                ["currentVersionNumber"] = latest.VersionNumber,
            });
        }

        // 7. 取消の行を足す（版・中身・修飾語・受付の状態は変えない）。同じ requestId の同時の送信は一意の違反になるので、やり直さずに 409 にする。
        try
        {
            await store.InsertCancellationAsync(disease.Id, disease.PatientId, version, encounter.Value.Value, cause, reason, requestId, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        var saved = await store.CancellationAsync(disease.Id, ct) ?? throw new InvalidOperationException("足した病名の取消が見えません。");

        // 8. 取消で「送った後に変わった」の印が付く受付の数（REQ-406 の13・15）。
        var sent = await SentEncountersAsync(store, submissions, disease.Id, ct);

        // 9. 監査（病名・理由は入れない。REQ-406 の17）。
        recorder.Record(new AuditEvent(AuditAction.DiseaseCancelled, AuditOutcome.Succeeded) { Patient = PatientId.From(disease.PatientId), Target = DiseaseTarget(disease.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(CancelledBody(saved, sent.Count));
    }

    private static object CancelledBody(DiseaseCancellationRow row, int sentEncounterCount) => new
    {
        diseaseId = row.DiseaseId,
        cancelledAt = row.CancelledAt,
        cause = row.Cause,
        encounterId = row.EncounterId,
        sentEncounterCount,
    };

    /// <summary>この病名のすべての版で、送った受付を読む（BillingLink の口。15.4）。</summary>
    private static async Task<IReadOnlyList<EncounterId>> SentEncountersAsync(DiseaseStore store, IDiseaseSubmissionFacts submissions, Guid disease, CancellationToken ct)
    {
        var versions = await store.VersionsOfDiseaseAsync(disease, ct);
        return await submissions.ListSentEncountersAsync(versions.Select(x => DiseaseVersionId.From(x.Id)).ToList(), ct);
    }

    // ---- 取消の前の読み（15.5.2） ----

    private static async Task<IResult> PreviewAsync(
        DiseaseId diseaseId, string? encounterId, string? accessReason, DiseaseStore store, IEncounterDirectory encounters, IDiseaseSubmissionFacts submissions,
        IPatientAccessAudit access, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        // 1. encounterId は必須（省いた・空・形が違う・空の GUID は 400。中身を返さず、閲覧の記録を残さない）。
        if (!EncounterId.TryParse(encounterId, out var encounter))
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["encounterId"] = ["受付の指定が正しくありません"] });
        }

        // 2. 受付から患者を決める（見えなければ 404。取消の受付は 409）。
        await unitOfWork.BeginAsync(ct);
        var summary = await encounters.GetAsync(encounter, ct);
        if (summary is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (summary.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "取り消された受付です");
        }

        // 3. 病名を読む（見えなければ 404）。4. 病名の患者が受付の患者と違えば 409（中身を返さず、閲覧の記録を残さない）。
        var disease = await store.DiseaseAsync(diseaseId.Value, ct);
        if (disease is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (disease.PatientId != summary.PatientId.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, summary.PatientId, DiseaseTarget(disease.Id));
        }

        // 5. 取消した病名は 409（中身を返さない）。
        if (await store.CancellationAsync(disease.Id, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("disease-already-cancelled", "この病名は既に取消されています。画面を開き直してください");
        }

        // 6. 照らし合った後にだけ、受付の患者で閲覧の記録を通して返す。
        if (await OpenPatientAsync(summary, accessReason, store, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        var versions = await store.VersionsOfDiseaseAsync(disease.Id, ct);
        var latest = versions[^1];
        var content = (await store.ContentsAsync([latest.ContentId], ct))[latest.ContentId];
        var masters = await store.MasterNamesAsync([content], ct);
        var addable = await encounters.ListAddableOfPatientAsync(summary.PatientId, ct);
        var sent = await submissions.ListSentEncountersAsync(versions.Select(x => DiseaseVersionId.From(x.Id)).ToList(), ct);

        // 各受付の診療日（版の数は少ない）。見えない受付は起きないはずなので、示さずに止める（500）。
        var dates = new Dictionary<Guid, DateOnly> { [summary.EncounterId.Value] = summary.ServiceDate };
        foreach (var id in versions.Select(x => x.EncounterId).Append(disease.CreatedEncounterId).Concat(sent.Select(x => x.Value)).Distinct())
        {
            if (!dates.ContainsKey(id))
            {
                dates[id] = (await encounters.GetAsync(EncounterId.From(id), ct) ?? throw new InvalidOperationException("病名の版の受付が見えません。")).ServiceDate;
            }
        }

        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            encounterId = summary.EncounterId,
            patientId = summary.PatientId,
            encounter = new { serviceDate = summary.ServiceDate, acceptedAt = summary.AcceptedAt, status = StatusCode(summary.Status) },
            disease = new
            {
                diseaseId = disease.Id,
                versionId = latest.Id,
                versionNumber = latest.VersionNumber,
                displayName = masters.DisplayName(content),
                coded = content.Coded,
                startedOn = content.StartedOn,
                suspected = content.Suspected,
                primary = content.Primary,
                outcome = content.Outcome,
                outcomeOn = content.OutcomeOn,
            },
            createdEncounter = new
            {
                encounterId = disease.CreatedEncounterId,
                serviceDate = dates[disease.CreatedEncounterId],
                createdInThisEncounter = disease.CreatedEncounterId == summary.EncounterId.Value,
            },
            versions = versions.Select(x => new
            {
                versionNumber = x.VersionNumber,
                changeKind = x.ChangeKind,
                encounterId = x.EncounterId,
                serviceDate = dates[x.EncounterId],
                finalizedAt = x.FinalizedAt,
            }).ToList(),
            addableEncounters = addable.Select(x => new { encounterId = x.EncounterId, serviceDate = x.ServiceDate, status = StatusCode(x.Status) }).ToList(),
            sentEncounters = sent.Select(x => new { encounterId = x, serviceDate = dates[x.Value] }).ToList(),
        });
    }

    /// <summary>受付の状態の符号（Reception の DB の値と同じ）。</summary>
    private static string StatusCode(EncounterStatus status) => status switch
    {
        EncounterStatus.Accepted => "accepted",
        EncounterStatus.PreExamined => "pre_examined",
        EncounterStatus.InExamination => "in_examination",
        EncounterStatus.ExaminationFinished => "examination_finished",
        EncounterStatus.AwaitingBilling => "awaiting_billing",
        EncounterStatus.Settled => "settled",
        EncounterStatus.Cancelled => "cancelled",
        _ => throw new InvalidOperationException("知らない受付の状態です。"),
    };

    // ---- 看護師・管理栄養士の今の病名の読み（15.5.3） ----

    private static async Task<IResult> CurrentAsync(
        EncounterId encounterId, string? accessReason, DiseaseStore store, IEncounterDirectory encounters, IPatientAccessAudit access, IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        // 受付から患者を決める（パスに患者IDを取らない。REQ-407 の5）。閲覧の記録を書いてから返す。
        await unitOfWork.BeginAsync(ct);
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (await OpenPatientAsync(summary, accessReason, store, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        var versions = await store.CurrentVersionsOfPatientAsync(summary.PatientId.Value, ct);
        var contents = await store.ContentsAsync(versions.Select(x => x.ContentId).ToList(), ct);
        var masters = await store.MasterNamesAsync(contents.Values, ct);
        await unitOfWork.CommitAsync(ct);

        // 返すのは今の病名の表示に要る項目だけ（取消した病名・版の ID と番号・変わり方・確定した医師・訂正の印・マスタの符号は型に持たない。REQ-407 の2）。
        return Results.Ok(new
        {
            encounterId = summary.EncounterId,
            patientId = summary.PatientId,
            current = versions.Select(x =>
            {
                var c = contents[x.ContentId];
                return new
                {
                    diseaseId = x.DiseaseId,
                    displayName = masters.DisplayName(c),
                    coded = c.Coded,
                    startedOn = c.StartedOn,
                    suspected = c.Suspected,
                    primary = c.Primary,
                    outcome = c.Outcome,
                    outcomeOn = c.OutcomeOn,
                };
            }).ToList(),
        });
    }

    // ---- 医師の一覧・版の履歴の取消（15.5.4） ----

    private static object CancellationView(DiseaseCancellationRow row, Func<Guid, object> staff) => new
    {
        cancelledAt = row.CancelledAt,
        cancelledBy = staff(row.CancelledBy),
        cause = row.Cause,
        reason = row.Reason,
        cancelledVersionNumber = row.CancelledVersionNumber,
        encounterId = row.EncounterId,
    };

    /// <summary>患者の取消した病名（取消の日時の新しい順）。最新の版の表示に要る項目と取消の記録。</summary>
    private static async Task<List<object>> CancelledViewsAsync(DiseaseStore store, IStaffDirectory staffDirectory, Guid patient, CancellationToken ct)
    {
        var cancellations = await store.CancellationsOfPatientAsync(patient, ct);
        if (cancellations.Count == 0)
        {
            return [];
        }

        var latest = (await store.LatestVersionsOfDiseasesAsync(cancellations.Select(c => c.DiseaseId).ToList(), ct)).ToDictionary(x => x.DiseaseId);
        var contents = await store.ContentsAsync(latest.Values.Select(x => x.ContentId).ToList(), ct);
        var masters = await store.MasterNamesAsync(contents.Values, ct);
        var staff = await StaffRefsAsync(staffDirectory, cancellations.Select(c => c.CancelledBy), ct);
        return cancellations.Select(c =>
        {
            var version = latest[c.DiseaseId];
            var content = contents[version.ContentId];
            return (object)new
            {
                diseaseId = c.DiseaseId,
                versionNumber = version.VersionNumber,
                displayName = masters.DisplayName(content),
                startedOn = content.StartedOn,
                outcome = content.Outcome,
                outcomeOn = content.OutcomeOn,
                cancellation = CancellationView(c, staff),
            };
        }).ToList();
    }
}
