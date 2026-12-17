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

// 照合できなかった一覧、並べ、手の結び付け・取消、報告の詳細（docs/specs/lab-results-import.md 6.3・6.4・7.3〜7.7）。
internal static partial class LabResultsEndpoints
{
    private static string? UnmatchedReasonOf(LabReportRow report, DateTimeOffset? unlinkedAt) => unlinkedAt is not null ? "unlinked" : report.UnmatchedReason;

    private static object SubjectJson(LabReportRow r) => new
    {
        name = r.SubjectName,
        nameKana = r.SubjectNameKana,
        birthDate = Iso(r.SubjectBirthDate),
        sex = r.SubjectSex,
        patientNumber = r.PatientNumberText,
        orderRef = r.OrderRefText,
    };

    // ---- 照合できなかった一覧（7.3） ----

    private static async Task<IResult> UnmatchedAsync(int? limit, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        if (limit is < 1 or > 500)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = ["件数の指定が正しくありません"] });
        }

        var (total, urgent, items) = await store.UnmatchedAsync(limit ?? 200, ct);
        recorder.Record(new AuditEvent(AuditAction.LabReportsUnmatchedViewed, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから返す（ADR-0012）
        return Results.Ok(new
        {
            totalCount = total,
            urgentCount = urgent,
            items = items.Select(i => new
            {
                reportId = i.Report.Id,
                sourceName = i.SourceName,
                accessionNo = i.Report.AccessionNo,
                subject = SubjectJson(i.Report),
                collectedOn = Iso(i.Report.CollectedOn),
                reportedOn = Iso(i.Report.ReportedOn),
                itemNames = i.ItemNames,
                hasUrgentFlag = i.HasUrgentFlag,
                hasAbnormalFlag = i.HasAbnormalFlag,
                reason = UnmatchedReasonOf(i.Report, i.UnlinkedAt),
                unlinkedAt = i.UnlinkedAt,
                importedAt = i.ImportedAt,
                blockedCorrection = BlockedJson(i.Blocked), // 取り込めていない訂正の印（lab-results-review.md 6.10 の2）
            }).ToList(),
        });
    }

    // ---- 並べ（7.4） ----

    private static async Task<IResult> PreviewAsync(
        Guid reportId, string? patientId, string? accessReason, HttpContext context, LabResultStore store, IPatientIdentityMatching patients, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var report = await store.ReportAsync(reportId, ct);
        if (report is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (!PatientId.TryParse(patientId, out var patient))
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["patientId"] = ["患者の指定が正しくありません"] });
        }

        if (!(await patients.GetCurrentAsync([patient], ct)).TryGetValue(patient, out var identity))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (await OpenPatientAsync(context, patient, accessReason, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        var differences = LabResultMatching.Differences(report, identity, null);
        var orders = await store.LinkableOrdersAsync(patient.Value, ct);
        var names = await StaffRefsAsync(staffDirectory, orders.Select(o => o.Author), ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            patientId = patient.Value,
            demographicsVersionId = identity.VersionId.Value,
            reportId = report.Id,
            patient = new
            {
                patientNumber = identity.PatientNumber.ToString(),
                name = identity.Name,
                nameKana = identity.NameKana,
                birthDate = Iso(identity.BirthDate),
                sex = SexCode(identity.Sex),
            },
            subject = SubjectJson(report),
            // 欄ごとの違いの印（6.3 の6と同じ規則。サーバーの判定と同じ1か所）。指示の欄は、選ぶ指示ごとに orders[].orderRefDiffers で示す。
            differences = new
            {
                patientNumber = differences.PatientNumber,
                birthDate = differences.BirthDate,
                sex = differences.Sex,
                kana = differences.Kana,
            },
            fileOrderRef = report.OrderRefText,
            orderRefDiffersWithoutOrder = differences.OrderRef,
            orders = orders.Select(o =>
            {
                var withOrder = LabResultMatching.Differences(report, identity, new LabResultMatching.ChosenOrder(LabOrderId.From(o.LabOrderId), o.ServiceDate));
                return new
                {
                    labOrderId = o.LabOrderId,
                    serviceDate = Iso(o.ServiceDate),
                    author = names(o.Author),
                    testNames = o.TestNames,
                    matchesFileOrderRef = report.OrderRefText is not null && !withOrder.OrderRef,
                    orderRefDiffers = withOrder.OrderRef,
                    // 採取日がこの指示の診療日より前（指示より前に採った検体。自動の照合の規則11と同じ境界。6.3 の6）。
                    collectedBeforeOrder = withOrder.CollectedOn,
                    identityDiffers = withOrder.Any,
                };
            }).ToList(),
        });
    }

    // ---- 手で結び付ける（6.3・7.5） ----

    private static Task<IResult> LinkAsync(
        Guid reportId, JsonElement body, LabResultStore store, IPatientIdentityMatching patients, IEncounterProgress progress, IStaffDirectory staffDirectory,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        LinkCoreAsync(reportId, body, store, patients, progress, staffDirectory, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> LinkCoreAsync(
        Guid reportId, JsonElement body, LabResultStore store, IPatientIdentityMatching patients, IEncounterProgress progress, IStaffDirectory staffDirectory,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 報告を読む（見えなければ 404）。入力を確かめる。
        var report = await store.ReportAsync(reportId, ct);
        if (report is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "expectedDemographicsVersionId", "labOrderId", "reviewerStaffId", "expectedLinkNo", "reason");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patientText = input.String("patientId", "患者の指定が正しくありません");
        if (!PatientId.TryParse(patientText, out var patient))
        {
            input.Errors["patientId"] = ["患者の指定が正しくありません"];
        }

        var versionText = input.String("expectedDemographicsVersionId", "並べた患者の版の指定が正しくありません");
        if (!DemographicsVersionId.TryParse(versionText, out var expectedVersion))
        {
            input.Errors["expectedDemographicsVersionId"] = ["並べた患者の版の指定が正しくありません"];
        }

        LabOrderId? orderId = null;
        if (input.Has("labOrderId"))
        {
            if (LabOrderId.TryParse(input.String("labOrderId", "検査の指示の指定が正しくありません"), out var parsedOrder))
            {
                orderId = parsedOrder;
            }
            else
            {
                input.Errors["labOrderId"] = ["検査の指示の指定が正しくありません"];
            }
        }

        Guid? reviewer = null;
        if (input.Has("reviewerStaffId"))
        {
            reviewer = ReadGuid(input, "reviewerStaffId", "確認する医師の指定が正しくありません");
        }

        var expectedLinkNo = input.Element("expectedLinkNo") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt16(out var no) && no >= 1 ? no : (short)0;
        if (expectedLinkNo == 0)
        {
            input.Errors["expectedLinkNo"] = ["結び付けの番号の指定が正しくありません"];
        }

        var reason = ReadReason(input, "理由を500文字以内で入れてください");
        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        if (orderId is not null && reviewer is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("reviewer-not-allowed", "検査の指示があるときは、確認する医師は指示した医師です（選べません）");
        }

        // 指示があれば指示の受付をロックし、報告の勧告ロックを取る。以下はロックの下で読み直して確かめる。
        if (orderId is { } chosen)
        {
            var preliminary = await store.OrderFactsAsync([chosen.Value], ct);
            if (!preliminary.TryGetValue(chosen.Value, out var facts))
            {
                await unitOfWork.RollbackAsync(ct);
                return NotFoundResults.NotFound();
            }

            _ = await progress.LockAsync(EncounterId.From(facts.EncounterId), ct);
        }

        await store.LockReportAsync(report.Id, ct);
        var staff = store.CurrentStaff.Value;

        // 2. 冪等キー：報告・患者・指示がすべて同じなら 200 で同じ結果、1つでも違えば 409（何も書かない。前の結び付けの中身は返さない）。
        if (await store.LinkByRequestAsync(staff, requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            return previous.ReportId == report.Id && previous.PatientId == patient.Value && previous.LabOrderId == orderId?.Value
                ? Results.Ok(new { reportId = previous.ReportId, linkNo = previous.LinkNo, patientId = previous.PatientId, identityDiffer = previous.IdentityDiffer })
                : Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 3. 番号と、生きている結び付け。
        var links = await store.LinksOfReportAsync(report.Id, ct);
        var unlinked = (await store.UnlinksOfReportAsync(report.Id, ct)).Select(u => u.LinkId).ToHashSet();
        var lastNo = links.Count == 0 ? 0 : links.Max(l => l.LinkNo);
        if (expectedLinkNo != lastNo + 1)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-report-link-conflict", "この報告は別の画面で結び付け・取消がされています。開き直してください");
        }

        if (links.Any(l => !unlinked.Contains(l.Id)))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-report-already-linked", "この報告は既に結び付いています");
        }

        // 4. 患者：並べた版が今の版で、その患者のものか。
        if (!(await patients.GetCurrentAsync([patient], ct)).TryGetValue(patient, out var identity))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (identity.VersionId != expectedVersion)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("patient-demographics-changed", "患者の基本情報が変わりました。並べ直してください");
        }

        // 5. 指示：患者が本文の患者と同じで、確定して取り消していないこと。確認する医師は指示の書き手。指示がなければ選んだ医師（使っている医師）。
        Guid reviewerStaff;
        LabResultMatching.ChosenOrder? chosenOrder = null;
        if (orderId is { } ordered)
        {
            var order = (await store.OrderFactsAsync([ordered.Value], ct)).GetValueOrDefault(ordered.Value);
            if (order is null)
            {
                await unitOfWork.RollbackAsync(ct);
                return NotFoundResults.NotFound();
            }

            if (order.PatientId != patient.Value)
            {
                return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabReportLinked, PatientId.From(order.PatientId), report.Id);
            }

            if (order.Cancelled || order.CurrentAuthor is null)
            {
                await unitOfWork.RollbackAsync(ct);
                return Conflict("lab-order-not-current", "確定していない・取り消された検査の指示には結び付けられません");
            }

            reviewerStaff = order.CurrentAuthor.Value;
            chosenOrder = new LabResultMatching.ChosenOrder(ordered, order.ServiceDate);
        }
        else if (reviewer is not { } chosenReviewer)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("reviewer-required", "指示のない結果は、確認する医師を選んでください");
        }
        else if (!await staffDirectory.IsActivePhysicianAsync(StaffId.From(chosenReviewer), ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("reviewer-not-physician", "確認する医師には、使っている医師を選んでください");
        }
        else
        {
            reviewerStaff = chosenReviewer;
        }

        // 6. 違いの判定（サーバーで決める。並べの印と同じ規則）。違えば理由が要る。
        var differences = LabResultMatching.Differences(report, identity, chosenOrder);
        if (differences.Any && reason is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("link-reason-required", "結果の側と選んだ患者・指示に違いがあります。確かめた理由を入れてください");
        }

        // 7. 結び付けを足す。
        try
        {
            await store.InsertLinksAsync(
                [new NewLabResultLink(report.Id, expectedLinkNo, patient.Value, orderId?.Value, reviewerStaff, "manual", identity.Version, differences.Any, reason, requestId)], ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            await unitOfWork.RollbackAsync(ct);
            return await LinkCoreAsync(reportId, body, store, patients, progress, staffDirectory, unitOfWork, recorder, denials, retried: true, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.LabReportLinked, AuditOutcome.Succeeded) { Patient = patient, Target = ReportTarget(report.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { reportId = report.Id, linkNo = expectedLinkNo, patientId = patient.Value, identityDiffer = differences.Any, differingFields = differences.Fields },
            statusCode: StatusCodes.Status201Created);
    }

    // ---- 結び付けの取消（6.4・7.6） ----

    private static Task<IResult> UnlinkAsync(
        Guid reportId, int linkNo, JsonElement body, LabResultStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct) =>
        UnlinkCoreAsync(reportId, linkNo, body, store, progress, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> UnlinkCoreAsync(
        Guid reportId, int linkNo, JsonElement body, LabResultStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 結び付けを読む（見えなければ 404）。
        var report = await store.ReportAsync(reportId, ct);
        var link = report is null ? null : (await store.LinksOfReportAsync(report.Id, ct)).FirstOrDefault(l => l.LinkNo == linkNo);
        if (report is null || link is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "reason");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        if (!PatientId.TryParse(input.String("patientId", "患者の指定が正しくありません"), out var patient))
        {
            input.Errors["patientId"] = ["患者の指定が正しくありません"];
        }

        var reason = ReadReason(input, "取消の理由を500文字以内で入れてください");
        if (reason is null && !input.Errors.ContainsKey("reason"))
        {
            input.Errors["reason"] = ["取消の理由を500文字以内で入れてください"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        if (link.LabOrderId is { } orderId && (await store.OrderFactsAsync([orderId], ct)).TryGetValue(orderId, out var facts))
        {
            _ = await progress.LockAsync(EncounterId.From(facts.EncounterId), ct);
        }

        await store.LockReportAsync(report.Id, ct);
        var staff = store.CurrentStaff.Value;

        // 2. 冪等キー：結び付けと患者が同じなら 200、違えば 409（何も書かない）。
        if (await store.UnlinkByRequestAsync(staff, requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            return previous.LinkId == link.Id && previous.PatientId == patient.Value
                ? Results.Ok(new { reportId = previous.ReportId, linkNo = link.LinkNo, unlinkedAt = previous.UnlinkedAt })
                : Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 3. 本文の患者が結び付けの患者でなければ 409（拒否の記録）。
        if (link.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabReportUnlinked, PatientId.From(link.PatientId), report.Id);
        }

        // 4. 既に取り消されている・今の結び付けでない。
        var links = await store.LinksOfReportAsync(report.Id, ct);
        var unlinked = (await store.UnlinksOfReportAsync(report.Id, ct)).Select(u => u.LinkId).ToHashSet();
        if (unlinked.Contains(link.Id))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("already-unlinked", "この結び付けは既に取り消されています");
        }

        if (links.Max(l => l.LinkNo) != link.LinkNo)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-report-link-conflict", "この報告は別の画面で結び付け・取消がされています。開き直してください");
        }

        // 5. 取消の行を足す。報告は照合できなかった一覧に「結び付けの取消」として戻る。
        try
        {
            await store.InsertUnlinkAsync(link, reason!, requestId, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            await unitOfWork.RollbackAsync(ct);
            return await UnlinkCoreAsync(reportId, linkNo, body, store, progress, unitOfWork, recorder, denials, retried: true, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.LabReportUnlinked, AuditOutcome.Succeeded) { Patient = patient, Target = ReportTarget(report.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { reportId = report.Id, linkNo = link.LinkNo });
    }

    // ---- 報告の詳細（7.7） ----

    private static async Task<IResult> DetailAsync(
        Guid reportId, string? accessReason, HttpContext context, LabResultStore store, IStaffDirectory staffDirectory, IPatientAccessAudit access,
        IPatientIdentityMatching patientVersions, IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, CancellationToken ct)
    {
        var report = await store.ReportAsync(reportId, ct);
        if (report is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var links = await store.LinksOfReportAsync(report.Id, ct);
        var unlinks = (await store.UnlinksOfReportAsync(report.Id, ct)).ToDictionary(u => u.LinkId);
        var live = links.FirstOrDefault(l => !unlinks.ContainsKey(l.Id));

        // 7.2 は lab_result.import.view（照合のため。医事職員を含む）か record_history.read（患者ごとの読み。管理栄養士を含む）のどちらかで読める（7節）。
        // record_history.read だけの職員（管理栄養士）は、患者の結果として読むので、生きている結び付けのある報告だけを読める。照合できなかった報告・取り消した
        // 報告は、今までどおり lab_result.import.view がないとして 403 にし、拒否を記録する（照合の画面の読みを広げない。LR-12）。
        var canSeeMatching = await staffDirectory.CanStaffPerformAsync(store.CurrentStaff, Operation.LabResultImportView, ct);
        if (live is null && !canSeeMatching)
        {
            using var timeout = new CancellationTokenSource(DenialRecordTimeout);
            await unitOfWork.RollbackAsync(timeout.Token);
            await unitOfWork.BeginAsync(timeout.Token);
            await denials.RecordAsync(Operation.LabResultImportView.Id, timeout.Token);
            // 認可の仕組み（OperationDenialRecorder）で拒んだときと同じく、監査にも拒否を残す（報告の ID・患者は入れない）。
            recorder.Record(new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied));
            await unitOfWork.CommitAsync(timeout.Token);
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden);
        }

        // record_history.read だけの職員（管理栄養士）は、患者の記録として今の結び付けの患者の結果を読むので、取り消した結び付け（前の患者の ID・取消の理由・
        // 違った欄・その結び付けでの確認）は返さず、前の患者の閲覧の記録も残さない（PR #874 のセキュリティの推奨 R5。7節）。照合を受け持つ職員（取り込みの閲覧）は、
        // 今までどおり結び付けの履歴をすべて読む。
        if (!canSeeMatching)
        {
            links = links.Where(l => l.Id == live!.Id).ToList();
        }

        // 履歴に出る患者（今の結び付けの患者と、取り消した結び付けの患者）のそれぞれについて閲覧の記録を積む（取り消した後も前の患者の ID を返すため）。
        foreach (var patient in links.Select(l => l.PatientId).Distinct())
        {
            if (await OpenPatientAsync(context, PatientId.From(patient), accessReason, access, unitOfWork, ct) is { } refused)
            {
                return refused;
            }
        }

        // lab-results-review.md 7.2：版の履歴・改訂・確認の履歴・取り込めていない訂正・指示の検査・違った欄・今の確認の状態を足す。
        var versions = await store.ResultVersionsOfReportAsync(report.Id, ct);
        var revisions = await store.RevisionsOfReportAsync(report.Id, ct);
        var reviews = await store.ReviewsOfReportAsync(report.Id, ct);
        var blocked = await store.BlockedCorrectionsOfReportAsync(report.Id, ct);
        var source = (await store.SourcesAsync(ct)).Single(s => s.Id == report.SourceId);
        var summary = live is null ? null : (await store.LiveReportSummariesAsync(null, report.Id, ct)).SingleOrDefault();
        var orderedTests = live?.LabOrderId is { } order ? await store.OrderedTestsAsync(order, ct) : [];
        // 違った欄（6.9）は結び付けごと（取り消した結び付けを含む）に求める。
        var linkDiffering = new Dictionary<Guid, IReadOnlyList<string>>();
        foreach (var l in links.Where(l => l.Method == "manual"))
        {
            var one = await DifferingFieldsAsync(store, patientVersions, [(l.ReportId, l.LabOrderId, l.PatientId, l.DemographicsVersion, l.Method)], ct);
            linkDiffering[l.Id] = one.GetValueOrDefault(l.ReportId) ?? [];
        }

        var revisionOf = revisions.Where(r => r.CorrectionId is not null).ToDictionary(r => r.CorrectionId!.Value, r => r.RevisionNo);
        var current = versions.GroupBy(v => v.ItemCode, StringComparer.Ordinal).Select(g => g.MaxBy(v => v.VersionNumber)!).ToList();
        var versionById = versions.ToDictionary(v => v.Id);
        var names = await StaffRefsAsync(staffDirectory,
            links.SelectMany(l => new[] { l.LinkedBy, l.ReviewerStaffId }).Concat(unlinks.Values.Select(u => u.UnlinkedBy)).Concat(reviews.Select(w => w.ReviewedBy)), ct);
        await unitOfWork.CommitAsync(ct);
        object ValueJson(LabResultVersionRow v) => new
        {
            resultId = v.Id,
            versionNumber = v.VersionNumber,
            revisionNo = v.CorrectionId is { } c ? revisionOf.GetValueOrDefault(c) : (short)1,
            itemCode = v.ItemCode,
            itemName = v.ItemName,
            valueKind = v.ValueKind,
            value = v.ValueText,
            valueText = v.ValueText,
            valueNumeric = Normalized(v.ValueNumeric),
            unit = v.Unit,
            referenceLow = DecimalText(v.ReferenceLow),
            referenceHigh = DecimalText(v.ReferenceHigh),
            referenceText = v.ReferenceText,
            labFlag = v.LabFlag,
            referenceComparison = LabReportCorrections.ReferenceComparison(v.ValueKind, v.ValueNumeric, v.ReferenceLow, v.ReferenceHigh),
            correctionState = CorrectionStateOf(v.VersionNumber, v.CorrectionId is not null),
        };
        return Results.Ok(new
        {
            patientId = live?.PatientId,
            reportId = report.Id,
            accessionNo = report.AccessionNo,
            source = new { sourceId = source.Id, code = source.Code, name = source.Name },
            subject = SubjectJson(report),
            collectedOn = Iso(report.CollectedOn),
            reportedOn = Iso(revisions[^1].ReportedOn),
            initialOutcome = report.InitialOutcome,
            unmatchedReason = report.UnmatchedReason,
            reviewState = summary?.ReviewState,
            correctionState = current.Any(v => v.CorrectionId is not null) ? "corrected" : "none",
            blockedCorrections = blocked.Select(b => new { rejectionId = b.RejectionId, rejectedAt = b.RejectedAt, reason = b.Reason }).ToList(),
            orderedTests,
            revisions = revisions.Select(r => new { revisionNo = r.RevisionNo, reportedOn = Iso(r.ReportedOn), importedAt = r.ImportedAt }).ToList(),
            items = current.Select(ValueJson).ToList(),
            results = current.Select(ValueJson).ToList(),
            history = versions.Select(ValueJson).ToList(),
            links = links.Select(l => new
            {
                linkNo = l.LinkNo,
                patientId = l.PatientId,
                labOrderId = l.LabOrderId,
                method = l.Method,
                identityDiffer = l.IdentityDiffer,
                differingFields = linkDiffering.GetValueOrDefault(l.Id) ?? [],
                reason = l.Reason,
                reviewer = names(l.ReviewerStaffId),
                linkedBy = names(l.LinkedBy),
                linkedAt = l.LinkedAt,
                unlink = unlinks.TryGetValue(l.Id, out var u) ? new { reason = u.Reason, unlinkedBy = names(u.UnlinkedBy), unlinkedAt = u.UnlinkedAt } : null,
                reviews = reviews.Where(w => w.LinkId == l.Id).Select(w => new
                {
                    reviewId = w.Id,
                    reviewedBy = names(w.ReviewedBy),
                    reviewedAt = w.ReviewedAt,
                    // 呼んだ職員の確認か（13.5 の 409 already-reviewed の文を「あなた」と「別の医師」で分けるため。画面は自分の職員 ID を持たない）。
                    byMe = w.ReviewedBy == store.CurrentStaff.Value,
                    items = w.ResultIds.Where(versionById.ContainsKey).Select(id => new
                    {
                        resultId = id,
                        itemCode = versionById[id].ItemCode,
                        versionNumber = versionById[id].VersionNumber,
                    }).ToList(),
                }).ToList(),
            }).ToList(),
        });
    }
}
