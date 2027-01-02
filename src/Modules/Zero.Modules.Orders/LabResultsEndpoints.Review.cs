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
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

// 検査結果の表示と医師の確認の API（docs/specs/lab-results-review.md 6・7節、#534、ADR-0050）。患者の結果の表（7.1）、未確認の一覧と件数（7.3・7.4）、
// 確認（7.5）、取消の知らせの既読（7.6）、取り込めていない訂正の知らせの既読（7.8）。判定の順は取り込みと同じ（認証 → 操作の権限 → 対象の取得 → 入力 → 照合 → 業務の判断）。
// 書き込みの 409 は中身を返さない。目標値・換算値・前回との差は返さない（6.2・6.3、CASE-01-S3）。
internal static partial class LabResultsEndpoints
{
    /// <summary>日本の日付（DB の now() から求めた日と比べる。日本は夏時間がない）。</summary>
    private static readonly TimeSpan Japan = TimeSpan.FromHours(9);

    private static void MapReview(IEndpointRouteBuilder api)
    {
        api.MapGet("/patients/{patientId}/lab-results", PatientLabResultsAsync).RequireOperation(Operation.RecordHistoryReadView);
        api.MapGet("/lab-reviews/pending", PendingAsync).RequireOperation(Operation.LabResultConfirmView);
        api.MapGet("/lab-reviews/pending/count", PendingCountAsync).RequireOperation(Operation.LabResultConfirmView);
        api.MapPost("/lab-reports/{reportId:guid}/reviews", ReviewAsync).RequireOperation(Operation.LabResultConfirm);
        api.MapPost("/lab-reports/{reportId:guid}/links/{linkNo}/unlink-notices/ack", UnlinkAckAsync).RequireOperation(Operation.LabResultConfirm);
        api.MapPost("/lab-reports/{reportId:guid}/blocked-corrections/{rejectionId:guid}/ack", BlockedAckAsync).RequireOperation(Operation.LabResultConfirm);
        MapFollowUps(api);
    }

    // ---- 共通の形 ----

    /// <summary>10進の文字（末尾の0を除き、指数表記にしない。6.3 の値の表示の桁）。</summary>
    private static string? DecimalText(decimal? value) =>
        value is { } v ? (v / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture) : null;

    private static decimal? Normalized(decimal? value) => value is { } v ? v / 1.000000000000000000000000000000000m : null;

    private static object? BlockedJson(LabBlockedMark? mark) =>
        mark is null ? null : new { latestRejectedAt = mark.LatestAt, reason = mark.LatestReason, count = mark.Count };

    internal static string CorrectionStateOf(short version, bool fromCorrection) =>
        version > 1 ? "corrected" : fromCorrection ? "added-by-correction" : "none";

    private static int DaysSince(DateOnly today, DateTimeOffset since) => today.DayNumber - DateOnly.FromDateTime(since.ToOffset(Japan).DateTime).DayNumber;

    /// <summary>
    /// 患者を見分ける組（7.3。受付一覧の行と同じ名前・同じ形で、行の中に平たく並べる）。患者 ID を鍵にして、行の中でだけ組む（並び順で組み合わせない。HZ-010）。
    /// 患者の表示がなければ、欠けた行を出さずに応答全体を失敗にする（例外の文に患者の情報を入れない）。
    /// </summary>
    private static Dictionary<string, object?> IdentitySet(IReadOnlyDictionary<PatientId, PatientBanner> banners, Guid patientId)
    {
        if (!banners.TryGetValue(PatientId.From(patientId), out var banner))
        {
            throw new InvalidOperationException("未確認の一覧の行に、患者の表示が見つかりません。");
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["patientId"] = patientId,
            ["patientNumber"] = banner.PatientNumber.ToString(),
            ["name"] = banner.Name,
            ["nameKana"] = banner.NameKana,
            ["birthDate"] = Iso(banner.BirthDate),
            ["age"] = banner.Age,
            ["sex"] = SexCode(banner.Sex),
            ["hasSameKana"] = banner.HasSameKana,
            ["hasActiveIdentityLink"] = banner.ActiveIdentityLinks.Count > 0,
        };
    }

    private static Dictionary<string, object?> With(Dictionary<string, object?> row, Dictionary<string, object?> more)
    {
        foreach (var (key, value) in more)
        {
            row[key] = value;
        }

        return row;
    }

    // ---- 患者の結果の表（7.1） ----

    private static bool TryReadDate(string? text, out DateOnly? date)
    {
        date = null;
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            date = parsed;
            return true;
        }

        return false;
    }

    private static async Task<IResult> PatientLabResultsAsync(
        string patientId, string? from, string? before, string? accessReason, HttpContext context, LabResultStore store, IPatientDirectory patients,
        IPatientIdentityMatching patientVersions, IStaffDirectory staffDirectory, IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct); // 患者の読みも、作業の単位のトランザクション（医療機関の分け）の中で行う
        if (!PatientId.TryParse(patientId, out var patient) || !await patients.ExistsAsync(patient, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (!TryReadDate(from, out var fromDate) || !TryReadDate(before, out var beforeDate))
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["from"] = ["期間の指定が正しくありません（yyyy-MM-dd）"] });
        }

        if (await OpenPatientAsync(context, patient, accessReason, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        var values = await store.CurrentPatientLabValuesAsync(patient.Value, fromDate, beforeDate, ct);
        var summaries = await store.LiveReportSummariesAsync(patient.Value, null, ct);
        var pendingCount = summaries.Count(s => s.ReviewState != "reviewed");
        var inPeriod = summaries.Where(s => (fromDate is null || s.CollectedOn >= fromDate) && (beforeDate is null || s.CollectedOn < beforeDate)).ToList();
        var differing = await DifferingFieldsAsync(store, patientVersions, inPeriod.Select(s => (s.ReportId, s.LabOrderId, s.PatientId, s.DemographicsVersion, s.Method)), ct);
        var names = await StaffRefsAsync(staffDirectory, inPeriod.Select(s => s.ReviewerStaffId).Concat(inPeriod.Select(s => s.LastReviewedBy).OfType<Guid>()), ct);
        var followUps = await FollowUpSummariesOfPatientAsync(store, staffDirectory, patient.Value, ct); // 報告ごとの指示の要約（#536。結果への対応の設計メモ 6.9）
        await unitOfWork.CommitAsync(ct);

        var summaryOf = summaries.ToDictionary(s => s.ReportId);
        var keys = values.Select(v => (v.SourceId, v.ItemCode, v.Unit)).Distinct().ToList();
        var series = values
            .GroupBy(v => (v.SourceId, v.ItemCode, v.Unit))
            // 系列の並び（13.6・13.7。architect の答え PR #874 issuecomment-7799956304）：期間の中で最も新しい報告にある系列をその報告の項目の順に先に、
            // その報告にない系列は、その系列の最も新しい報告の新しい順、その中ではその報告の項目の順。最後は符号・単位・検査会社で決まった順にする。
            // values は採取日・報告日の新しい順、受付番号・報告・項目の順に並んでいるので、g.First() がその系列の最も新しい報告の値。
            .OrderByDescending(g => g.First().CollectedOn).ThenByDescending(g => g.First().ReportedOn).ThenBy(g => g.First().AccessionNo, StringComparer.Ordinal)
            .ThenBy(g => g.First().ReportId).ThenBy(g => g.First().ItemNo)
            .ThenBy(g => g.Key.ItemCode, StringComparer.Ordinal).ThenBy(g => g.Key.Unit, StringComparer.Ordinal).ThenBy(g => g.Key.SourceId)
            .Select(g =>
            {
                var newest = g.First(); // 採取日の新しい順に並んでいる（6.1。名前は採取日のいちばん新しい値の名前）
                return new
                {
                    sourceId = g.Key.SourceId,
                    sourceCode = newest.SourceCode,
                    sourceName = newest.SourceName,
                    itemCode = g.Key.ItemCode,
                    unit = g.Key.Unit,
                    itemName = newest.ItemName,
                    valueKind = newest.ValueKind,
                    otherUnitSeries = keys.Where(k => k.SourceId == g.Key.SourceId && k.ItemCode == g.Key.ItemCode && k.Unit != g.Key.Unit)
                        .Select(k => new { sourceId = k.SourceId, itemCode = k.ItemCode, unit = k.Unit }).ToList(),
                    points = g.Select(v => PointJson(v, summaryOf.GetValueOrDefault(v.ReportId))).ToList(),
                };
            }).ToList();

        return Results.Ok(new
        {
            patientId = patient.Value,
            pendingCount,
            series,
            reports = inPeriod.Select(s => new
            {
                reportId = s.ReportId,
                accessionNo = s.AccessionNo,
                collectedOn = Iso(s.CollectedOn),
                reportedOn = Iso(s.ReportedOn),
                source = new { sourceId = s.SourceId, code = s.SourceCode, name = s.SourceName },
                itemNames = s.ItemNames,
                link = new
                {
                    linkNo = s.LinkNo,
                    method = s.Method,
                    identityDiffer = s.IdentityDiffer,
                    differingFields = differing.GetValueOrDefault(s.ReportId) ?? [],
                    labOrderId = s.LabOrderId,
                    reviewer = names(s.ReviewerStaffId),
                },
                reviewState = s.ReviewState,
                correctionState = s.Corrected ? "corrected" : "none",
                blockedCorrection = BlockedJson(s.Blocked),
                sameSpecimenUnlinked = s.SameSpecimenUnlinked,
                lastReview = s.LastReviewedBy is { } by ? new { reviewedBy = names(by), reviewedAt = s.LastReviewedAt } : null,
                hasUrgentFlag = s.HasUrgentFlag,
                hasAbnormalFlag = s.HasAbnormalFlag,
                hasOutOfReference = s.HasOutOfReference,
                followUps = followUps[s.LinkId].ToList(),
            }).ToList(),
        });
    }

    private static object PointJson(PatientLabValue v, LiveReportSummary? summary) => new
    {
        resultId = v.ResultId,
        versionNumber = v.VersionNumber,
        reportId = v.ReportId,
        linkId = v.LinkId,
        linkNo = v.LinkNo,
        collectedOn = Iso(v.CollectedOn),
        reportedOn = Iso(v.ReportedOn),
        sourceId = v.SourceId,
        sourceCode = v.SourceCode,
        sourceName = v.SourceName,
        itemCode = v.ItemCode,
        itemName = v.ItemName,
        valueKind = v.ValueKind,
        valueText = v.ValueText, // 届いた文字のまま（6.3 の値の表示の桁。数から作り直さない）
        valueNumeric = Normalized(v.ValueNumeric), // グラフの点の位置と比べにだけ使う
        unit = v.Unit,
        referenceLow = DecimalText(v.ReferenceLow),
        referenceHigh = DecimalText(v.ReferenceHigh),
        referenceText = v.ReferenceText,
        labFlag = v.LabFlag, // 検査会社の印（届いたとおり。比べと別の項目。6.2）
        referenceComparison = LabReportCorrections.ReferenceComparison(v.ValueKind, v.ValueNumeric, v.ReferenceLow, v.ReferenceHigh),
        correctionState = CorrectionStateOf(v.VersionNumber, v.FromCorrection),
        blockedCorrection = BlockedJson(summary?.Blocked),
        sameSpecimenUnlinked = summary?.SameSpecimenUnlinked ?? false,
    };

    /// <summary>
    /// 違った欄（6.9）：手の結び付けの、結び付けたときの患者の版・指示の診療日に対して、照合の規則（LabResultMatching.Differences）を計算し直す。
    /// 自動の結び付けは空。報告 ID ごとの欄の名前の一覧。
    /// </summary>
    private static async Task<Dictionary<Guid, IReadOnlyList<string>>> DifferingFieldsAsync(LabResultStore store, IPatientIdentityMatching patientVersions,
        IEnumerable<(Guid ReportId, Guid? LabOrderId, Guid PatientId, int Version, string Method)> links, CancellationToken ct)
    {
        var manual = links.Where(l => l.Method == "manual").ToList();
        var result = new Dictionary<Guid, IReadOnlyList<string>>();
        if (manual.Count == 0)
        {
            return result;
        }

        var identities = await patientVersions.GetByVersionsAsync(manual.Select(l => (PatientId.From(l.PatientId), l.Version)).Distinct().ToList(), ct);
        var orders = await store.OrderFactsAsync(manual.Select(l => l.LabOrderId).OfType<Guid>().Distinct().ToList(), ct);
        foreach (var l in manual)
        {
            var report = await store.ReportAsync(l.ReportId, ct);
            if (report is null || !identities.TryGetValue((PatientId.From(l.PatientId), l.Version), out var identity))
            {
                continue;
            }

            LabResultMatching.ChosenOrder? chosen = l.LabOrderId is { } o && orders.TryGetValue(o, out var facts)
                ? new LabResultMatching.ChosenOrder(LabOrderId.From(o), facts.ServiceDate)
                : null;
            result[l.ReportId] = LabResultMatching.Differences(report, identity, chosen).Fields;
        }

        return result;
    }

    // ---- 未確認の一覧と件数（6.6・7.3・7.4） ----

    private sealed record PendingRow(LiveReportSummary Summary, DateTimeOffset PendingSince, bool ReviewerActive);

    private sealed record PendingLists(List<PendingRow> Mine, List<PendingRow> All, List<UnlinkNoticeRow> UnlinkNotices, List<LiveReportSummary> BlockedNotices,
        DateOnly Today);

    private static async Task<PendingLists> ReadPendingAsync(LabResultStore store, IStaffDirectory staffDirectory, CancellationToken ct)
    {
        var me = store.CurrentStaff.Value;
        var today = await store.ImportDateAsync(ct);
        var summaries = await store.LiveReportSummariesAsync(null, null, ct);
        // 確認する医師が確認できるか：操作を持ち、今ログインできる（登録しただけの医師・仮のパスワードの期限が切れた医師は、確認できない。staff-administration.md 15節）。
        var reviewerIds = summaries.Select(s => StaffId.From(s.ReviewerStaffId)).Distinct().ToList();
        var allowed = await staffDirectory.GetStaffOperationStatesAsync(reviewerIds, Operation.LabResultConfirm, ct);
        var canLogIn = await staffDirectory.GetLoginStatesAsync(reviewerIds, ct);
        PendingRow Row(LiveReportSummary s) => new(s, s.ReviewState == "reviewed" && s.Blocked is { } b ? b.LatestAt : s.PendingSince,
            allowed.GetValueOrDefault(StaffId.From(s.ReviewerStaffId)) && canLogIn.GetValueOrDefault(StaffId.From(s.ReviewerStaffId)));
        var mine = summaries.Where(s => s.ReviewState != "reviewed" && (s.ReviewerStaffId == me || s.ReviewedByMe)).Select(Row)
            .OrderByDescending(r => r.Summary.HasUrgentFlag).ThenBy(r => r.PendingSince).ThenBy(r => r.Summary.ReportId).ToList();
        var all = summaries.Where(s => s.ReviewState != "reviewed" || s.Blocked is not null).Select(Row)
            .OrderByDescending(r => r.Summary.HasUrgentFlag).ThenBy(r => r.ReviewerActive).ThenByDescending(r => r.Summary.Blocked is not null)
            .ThenBy(r => r.PendingSince).ThenBy(r => r.Summary.ReportId).ToList();
        var unlinkNotices = await store.UnlinkNoticesForMeAsync(ct);
        var blockedNotices = summaries.Where(s => s.UnackedBlockedForMe is not null && (s.ReviewerStaffId == me || s.ReviewedByMe)).ToList();
        return new PendingLists(mine, all, unlinkNotices, blockedNotices, today);
    }

    private static async Task<IResult> PendingAsync(
        string? scope, int? limit, LabResultStore store, OrdersSettingStore settings, IPatientDirectory patients, IStaffDirectory staffDirectory, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, ILabResultDocumentUses documentUses, IRecordVersionLabUses recordUses, CancellationToken ct)
    {
        scope ??= "mine";
        if (scope is not ("mine" or "all") || limit is < 1 or > 500)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["scope"] = ["一覧の指定が正しくありません"] });
        }

        var lists = await ReadPendingAsync(store, staffDirectory, ct);
        var rows = scope == "mine" ? lists.Mine : lists.All;
        var page = rows.Take(limit ?? 200).ToList();
        var unlinkNotices = scope == "mine" ? lists.UnlinkNotices : [];
        var blockedNotices = scope == "mine" ? lists.BlockedNotices : [];
        var patientIds = page.Select(r => r.Summary.PatientId).Concat(unlinkNotices.Select(n => n.PatientId)).Concat(blockedNotices.Select(n => n.PatientId))
            .Distinct().Select(PatientId.From).ToList();
        var banners = await patients.GetBannersAsync(patientIds, ct);
        // 取り消した結び付けの値と、残っている報告の値を使った、文書の版（documents.md 6.7・7.4.4）と記録の版（同 7.4.4）。#550。
        // 医師だけが読むこの口にだけ足す（結果への対応の一覧・報告の詳細と共通の RemainingJson には足さない）。
        var remainingLinks = unlinkNotices.SelectMany(n => n.Remaining).Select(x => x.Row.Link).DistinctBy(l => l.LinkId).ToList();
        var documents = (await documentUses.ListAsync(
            unlinkNotices.Select(n => new NoticedLabLink(new LabResultLinkRef(n.LinkId), new LabReportRef(n.ReportId), PatientId.From(n.PatientId), n.UnlinkedAt))
                .Concat(remainingLinks.Select(l => new NoticedLabLink(new LabResultLinkRef(l.LinkId), new LabReportRef(l.ReportId), PatientId.From(l.PatientId), null))).ToList(), ct)).ToLookup(d => d.LinkId.Value);
        var versionList = await recordUses.ListAsync(unlinkNotices.Select(n => n.Link).Concat(remainingLinks)
            .Select(l => (PatientId.From(l.PatientId), new LabReportRef(l.ReportId))).Distinct().ToList(), ct);
        var recordVersions = versionList.ToLookup(v => (v.PatientId.Value, v.ReportId.Value));
        var printedLinkNumbers = await store.LinkNumbersAsync(versionList.SelectMany(v => v.Prints).Select(p => p.LinkId.Value).Distinct().ToList(), ct);
        var names = await StaffRefsAsync(staffDirectory, page.Select(r => r.Summary.ReviewerStaffId).Concat(unlinkNotices.Select(n => n.UnlinkedBy))
            .Concat(documents.SelectMany(g => g).Select(d => d.FinalizedBy).OfType<StaffId>().Concat(versionList.Select(v => v.FinalizedBy)).Select(s => s.Value)), ct);
        // 取り消した結び付けを指す指示（#536。結果への対応の設計メモ 6.7）：知らせに、指示ごとの状態と、取消の時点で患者に伝えていたか（contactedPatient）を添える
        // 同じ患者に残っている報告を指す指示（#1169。同 6.6b の8）：患者に伝えた記録があるかを添える
        var noticeFollowUps = (await store.FollowUpsOfLinksAsync(unlinkNotices.SelectMany(n => n.Remaining.Select(x => x.Row.Link.ReportId).Append(n.ReportId)).ToList(), ct))
            .ToLookup(x => x.LinkId);
        // 目立たせる日数（5.6）。既定は値なし＝目立たせない。保存値が読めなければ値なしに倒し、出どころ failSafe を応答に出す（ADR-0014。画面が読めないことを示す）。
        var (highlightAfterDays, highlightSource) = await settings.ReadHighlightAfterDaysAsync(ct);
        var items = page.Select(r =>
        {
            var s = r.Summary;
            var days = DaysSince(lists.Today, r.PendingSince);
            var row = With(IdentitySet(banners, s.PatientId), new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["reportId"] = s.ReportId,
                ["linkNo"] = s.LinkNo,
                ["itemNames"] = s.ItemNames,
                ["collectedOn"] = Iso(s.CollectedOn),
                ["reportedOn"] = Iso(s.ReportedOn),
                ["sourceName"] = s.SourceName,
                ["hasOutOfReference"] = s.HasOutOfReference,
                ["hasUrgentFlag"] = s.HasUrgentFlag,
                ["hasAbnormalFlag"] = s.HasAbnormalFlag,
                ["reviewState"] = s.ReviewState,
                ["correctionState"] = s.Corrected ? "corrected" : "none",
                ["blockedCorrection"] = BlockedJson(s.Blocked),
                ["sameSpecimenUnlinked"] = s.SameSpecimenUnlinked,
                ["pendingSince"] = r.PendingSince,
                ["pendingDays"] = days,
                ["overdue"] = highlightAfterDays is { } limitDays && days >= limitDays,
                ["reviewer"] = names(s.ReviewerStaffId),
                ["reviewedByMe"] = s.ReviewedByMe,
            });
            if (scope == "all")
            {
                row["reviewerActive"] = r.ReviewerActive;
            }

            return row;
        }).ToList();

        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["totalCount"] = rows.Count,
            ["urgentCount"] = rows.Count(r => r.Summary.HasUrgentFlag),
            ["highlightAfterDays"] = highlightAfterDays,
            ["highlightAfterDaysSource"] = OrdersSettingKeys.SourceName(highlightSource),
            ["items"] = items,
        };
        if (scope == "all")
        {
            body["reviewerInactiveCount"] = rows.Count(r => !r.ReviewerActive);
            body["blockedCorrectionCount"] = rows.Count(r => r.Summary.Blocked is not null);
        }
        else
        {
            body["unlinkNotices"] = unlinkNotices.Select(n => With(IdentitySet(banners, n.PatientId), new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["reportId"] = n.ReportId,
                ["linkNo"] = n.LinkNo,
                ["collectedOn"] = Iso(n.CollectedOn),
                ["itemNames"] = n.ItemNames,
                ["reviewedAt"] = n.ReviewedAt,
                ["unlinkedAt"] = n.UnlinkedAt,
                ["unlinkedBy"] = names(n.UnlinkedBy),
                ["unlinkReason"] = n.Reason,
                // 同じ検体かもしれないのに同じ患者に残っている報告と、どちらの報告の側の知らせか、結び付け直されているか（取り込みメモ 6.4.1。#1145）
                ["basis"] = n.ByThisReport ? "this-report" : "remaining-report",
                // なぜ自分に出ているか（documents.md 7.4.4）。刷っただけの医師に「確認か指示をした」と書かせない。
                ["myInvolvement"] = new[] { n.ReviewedOrInstructed ? "reviewed-or-instructed" : null, n.Printed ? "record-printed" : null }.OfType<string>().ToList(),
                ["nowLinkedToThisPatient"] = n.NowLinkedToThisPatient,
                ["remaining"] = n.Remaining.Select(x => With(RemainingJson(x), new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["reviewedByMe"] = x.Row.ReviewedByMe,
                    // 読んでいる医師の記録が、この報告への対応の止めを外すか（今の結び付けを確認したか対応を指示した。6.6b の1と同じ条件）
                    ["concernsMe"] = x.Row.ReviewedByMe || x.Row.InstructedByMe,
                    // 今の結び付けの指示（取り下げたものを含む）のどれかに、患者に伝えた記録があるか
                    ["toldPatient"] = noticeFollowUps[x.Row.Link.LinkId].Any(f => LabFollowUpState.ToldPatient(f).Told),
                    ["documentVersions"] = documents[x.Row.Link.LinkId].Select(d => DocumentVersionJson(d, names)).ToList(),
                    ["recordVersions"] = UnlinkNoticeVersions.OfRemaining(recordVersions[(n.PatientId, x.Row.Link.ReportId)], store.CurrentStaff)
                        .Select(v => RecordVersionJson(v, names)).ToList(),
                })).ToList(),
                ["followUps"] = noticeFollowUps[n.LinkId].Select(x => new
                {
                    followUpId = x.Id, code = x.Kind.Code, name = x.Kind.Name, assigneeRole = x.Kind.AssigneeRole, state = LabFollowUpState.Of(x),
                    contactedPatient = LabFollowUpState.ContactedPatient(x),
                }).ToList(),
                ["documentVersions"] = documents[n.LinkId].Select(d => DocumentVersionJson(d, names)).ToList(),
                ["recordVersions"] = UnlinkNoticeVersions.OfUnlinked(n, recordVersions[(n.PatientId, n.ReportId)], printedLinkNumbers, store.CurrentStaff)
                    .Select(v => RecordVersionJson(v, names)).ToList(),
            })).ToList();
            body["blockedCorrectionNotices"] = blockedNotices.Select(s => With(IdentitySet(banners, s.PatientId), new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["reportId"] = s.ReportId,
                ["rejectionId"] = s.UnackedBlockedForMe!.LatestRejectionId,
                ["linkNo"] = s.LinkNo,
                ["collectedOn"] = Iso(s.CollectedOn),
                ["sourceName"] = s.SourceName,
                ["rejectedAt"] = s.UnackedBlockedForMe.LatestAt,
                ["reason"] = s.UnackedBlockedForMe.LatestReason,
                ["reviewState"] = s.ReviewState,
                ["reviewedByMe"] = s.ReviewedByMe,
            })).ToList();
        }

        // 一覧の読みは複数の患者を出すので件数と scope だけの監査。知らせは前の患者・今の患者を出すので、出た患者ごとに閲覧の記録（7.3 の注）。
        recorder.Record(new AuditEvent(AuditAction.LabReviewsPendingViewed, AuditOutcome.Succeeded));
        foreach (var patient in unlinkNotices.Select(n => n.PatientId).Concat(blockedNotices.Select(n => n.PatientId)).Distinct())
        {
            recorder.Record(new AuditEvent(AuditAction.PatientViewed, AuditOutcome.Succeeded) { Patient = PatientId.From(patient) });
        }

        await unitOfWork.CommitAsync(ct);
        return Results.Ok(body);
    }

    /// <summary>取消の知らせに出す文書の版（documents.md 6.7）。紙が外に出たかは、渡すための印刷・交付・写しを、分けて返す。</summary>
    private static object DocumentVersionJson(LabResultDocumentUse d, Func<Guid, object> names) => new
    {
        documentId = d.DocumentId, kind = d.Kind, versionNumber = d.VersionNumber, finalizedBy = d.FinalizedBy is { } by ? names(by.Value) : null,
        isCurrent = d.IsCurrent, cancelled = d.Cancelled, draft = d.Draft,
        handoutPrinted = d.HandoutPrinted, handedOver = d.LastHandedOverOn is not null, lastHandedOverOn = d.LastHandedOverOn is { } on ? Iso(on) : null,
        copies = d.Copies.Select(c => new { purpose = c.Purpose, lastPrintedOn = Iso(c.LastPrintedOn) }).ToList(),
    };

    /// <summary>取消の知らせに出す記録の版（documents.md 7.4.4）。値・4欄・理由は入れない。</summary>
    private static object RecordVersionJson(NoticedRecordVersion noticed, Func<Guid, object> names)
    {
        var v = noticed.Version;
        return new
        {
            recordId = v.RecordId.Value, versionId = v.VersionId.Value, versionNumber = v.VersionNumber, recordType = v.RecordType, serviceDate = Iso(v.ServiceDate),
            finalizedBy = names(v.FinalizedBy.Value), isCurrent = v.IsCurrent, voided = v.Voided,
            copies = noticed.Copies.Select(c => new { purpose = c.Purpose, lastPrintedOn = Iso(c.LastPrintedOn), myLastPrintedOn = c.MyLastPrintedOn is { } mine ? Iso(mine) : null }).ToList(),
        };
    }

    private static async Task<IResult> PendingCountAsync(LabResultStore store, IStaffDirectory staffDirectory, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var lists = await ReadPendingAsync(store, staffDirectory, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            mine = lists.Mine.Count,
            all = lists.All.Count,
            reviewerInactive = lists.All.Count(r => !r.ReviewerActive),
            unlinkNotices = lists.UnlinkNotices.Count,
            blockedCorrectionNotices = lists.BlockedNotices.Count,
        });
    }

    // ---- 確認（6.5・7.5） ----

    private static Task<IResult> ReviewAsync(
        Guid reportId, JsonElement body, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        ReviewCoreAsync(reportId, body, store, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> ReviewCoreAsync(
        Guid reportId, JsonElement body, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, bool retried,
        CancellationToken ct)
    {
        // 1. 報告を読む（見えなければ 404）。入力を確かめる（知らない項目は 400。確認した医師は本文で名乗らせない）。
        var report = await store.ReportAsync(reportId, ct);
        if (report is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "linkNo", "resultIds");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        if (!PatientId.TryParse(input.String("patientId", "患者の指定が正しくありません"), out var patient))
        {
            input.Errors["patientId"] = ["患者の指定が正しくありません"];
        }

        // 0 は「画面に生きている結び付けがなかった」番号として受け、下の 3 で 409（結び付けの番号は1から。0 と一致する結び付けはない）。負の数・数でないものは 400。
        var linkNo = input.Element("linkNo") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt16(out var no) && no >= 0 ? no : (short)-1;
        if (linkNo < 0)
        {
            input.Errors["linkNo"] = ["結び付けの番号の指定が正しくありません"];
        }

        var resultIds = new HashSet<Guid>();
        if (input.Element("resultIds") is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() is > 0 and <= 200)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id) || !resultIds.Add(id))
                {
                    input.Errors["resultIds"] = ["確認する値の指定が正しくありません"];
                    break;
                }
            }
        }
        else
        {
            input.Errors["resultIds"] = ["確認する値の指定が正しくありません"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        // 報告の勧告ロック（訂正の取り込み・手の結び付け・取消と並ぶ）。以下はロックの下で読み直して確かめる。
        await store.LockReportAsync(report.Id, ct);
        var staff = store.CurrentStaff.Value;
        var links = await store.LinksOfReportAsync(report.Id, ct);
        var unlinked = (await store.UnlinksOfReportAsync(report.Id, ct)).Select(u => u.LinkId).ToHashSet();
        var live = links.FirstOrDefault(l => !unlinked.Contains(l.Id));

        // 2. 冪等キー：報告・患者・結び付け・値の集合がすべて同じなら 200 で同じ結果、1つでも違えば 409（何も書かない。前の確認の中身は返さない）。
        if (await store.ReviewByRequestAsync(staff, requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            var previousLinkNo = links.FirstOrDefault(l => l.Id == previous.LinkId)?.LinkNo;
            return previous.ReportId == report.Id && previous.PatientId == patient.Value && previousLinkNo == linkNo && previous.ResultIds.ToHashSet().SetEquals(resultIds)
                ? Results.Ok(new { reviewId = previous.Id, reviewedBy = previous.ReviewedBy, reviewedAt = previous.ReviewedAt })
                : Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 3. 生きている結び付けと、画面が出した結び付けの番号。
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

        // 4. 共通の【患者の照合】：画面の患者が、結び付けの患者か（拒否の記録と監査 denied。何も書かない）。
        if (live.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabReportReviewed, PatientId.From(live.PatientId), report.Id);
        }

        // 5. 画面が出した値が、報告の今の値と同じ集合か（出した後に訂正が届いたなら、医師が見ていない値を確認済みにしない）。
        var current = await store.CurrentResultIdsAsync(report.Id, ct);
        if (!resultIds.SetEquals(current))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-report-changed-since-view", "表示した後に、この検査結果が訂正されました。読み直してください");
        }

        // 6. その結び付けで、今の値がすべて既に確認されていれば 409。
        var reviewed = (await store.ReviewsOfReportAsync(report.Id, ct)).Where(w => w.LinkId == live.Id).SelectMany(w => w.ResultIds).ToHashSet();
        if (current.All(reviewed.Contains))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("already-reviewed", "この検査結果は既に確認済みです。読み直してください");
        }

        // 7. 確認の行と、今の値ごとの確認の項目の行を書く。値の表には触れない（REQ-604 の4）。
        (Guid Id, DateTimeOffset At) saved;
        try
        {
            saved = await store.InsertReviewAsync(live, current, requestId, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            await unitOfWork.RollbackAsync(ct);
            return await ReviewCoreAsync(reportId, body, store, unitOfWork, recorder, denials, retried: true, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.LabReportReviewed, AuditOutcome.Succeeded) { Patient = patient, Target = ReportTarget(report.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { reviewId = saved.Id, reviewedBy = staff, reviewedAt = saved.At }, statusCode: StatusCodes.Status201Created);
    }

    private static IResult NotReviewer() => Problem(StatusCodes.Status403Forbidden, "not-reviewer", "この検査結果を確認した医師・確認する医師だけが記録できます");

    // ---- 取消の知らせの既読（6.7・7.6） ----

    private static async Task<IResult> UnlinkAckAsync(
        Guid reportId, int linkNo, JsonElement body, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials,
        CancellationToken ct)
    {
        var report = await store.ReportAsync(reportId, ct);
        var link = report is null ? null : (await store.LinksOfReportAsync(report.Id, ct)).FirstOrDefault(l => l.LinkNo == linkNo);
        var unlink = link is null ? null : (await store.UnlinksOfReportAsync(report!.Id, ct)).FirstOrDefault(u => u.LinkId == link.Id);
        if (report is null || link is null || unlink is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        if (!PatientId.TryParse(input.String("patientId", "患者の指定が正しくありません"), out var patient))
        {
            input.Errors["patientId"] = ["患者の指定が正しくありません"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        if (await store.UnlinkAckByRequestAsync(requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            return previous.LinkId == link.Id && previous.PatientId == patient.Value
                ? Results.Ok(new { reportId = report.Id, linkNo = link.LinkNo, ackedAt = previous.AckedAt })
                : Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        if (unlink.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabReportUnlinkNoticeAcked, PatientId.From(unlink.PatientId), report.Id);
        }

        // 確認した医師に加えて、対応を指示した医師も既読にできる（#536。結果への対応の設計メモ 6.7。知らせは指示した医師にも出る）。
        // 同じ検体かもしれない別の報告の側で確認・指示した医師も、その報告が後で取り消されていても通す（取り込みメモ 6.4.1。#1145）。
        // 同じ報告の、同じ患者への前の結び付けで確認・指示した医師も通す（同。#1199）。どちらも、記録の版を刷った医師を含む（documents.md 7.4.4。#550）。
        var facts = new LabResultMatching.LinkFacts(link.Id, report.Id, link.LinkNo, link.PatientId, link.LabOrderId, report.CollectedOn, report.FileOrder.Order);
        if (!LabResultMatching.ConcernsUnlink(facts, (await store.LinksInvolvingMeAsync([link.PatientId], ct)).Select(l => l.Link)))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotReviewer();
        }

        if (await store.UnlinkAckedAtAsync(link.Id, ct) is { } acked)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { reportId = report.Id, linkNo = link.LinkNo, ackedAt = acked });
        }

        DateTimeOffset at;
        try
        {
            at = await store.InsertUnlinkAckAsync(link.Id, unlink.PatientId, requestId, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            // 同時の二重送信：先に書いた側の結果に合わせる。
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { reportId = report.Id, linkNo = link.LinkNo });
        }

        recorder.Record(new AuditEvent(AuditAction.LabReportUnlinkNoticeAcked, AuditOutcome.Succeeded) { Patient = patient, Target = ReportTarget(report.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { reportId = report.Id, linkNo = link.LinkNo, ackedAt = at }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 取り込めていない訂正の知らせの既読（6.10 の4・7.8） ----

    private static async Task<IResult> BlockedAckAsync(
        Guid reportId, Guid rejectionId, JsonElement body, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials,
        CancellationToken ct)
    {
        var report = await store.ReportAsync(reportId, ct);
        if (report is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        if (!PatientId.TryParse(input.String("patientId", "患者の指定が正しくありません"), out var patient))
        {
            input.Errors["patientId"] = ["患者の指定が正しくありません"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        await store.LockReportAsync(report.Id, ct);
        var sha = await store.RejectionReportShaAsync(rejectionId, report.Id, ct);
        if (sha is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (await store.BlockedAckByRequestAsync(requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            return previous.RejectionId == rejectionId && previous.ReportId == report.Id
                ? Results.Ok(new { reportId = report.Id, rejectionId, ackedAt = previous.AckedAt })
                : Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        var links = await store.LinksOfReportAsync(report.Id, ct);
        var unlinked = (await store.UnlinksOfReportAsync(report.Id, ct)).Select(u => u.LinkId).ToHashSet();
        var live = links.FirstOrDefault(l => !unlinked.Contains(l.Id));
        if (live is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-report-not-linked", "この検査結果は、患者に結び付いていません。開き直してください");
        }

        if (live.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabReportBlockedCorrectionAcked, PatientId.From(live.PatientId), report.Id);
        }

        if (live.ReviewerStaffId != store.CurrentStaff.Value && !await store.ReviewedLinkAsync(live.Id, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotReviewer();
        }

        if (await store.BlockedAckedAtAsync(report.Id, sha, ct) is { } acked)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { reportId = report.Id, rejectionId, ackedAt = acked });
        }

        var at = await store.InsertBlockedAckAsync(rejectionId, report.Id, live, requestId, ct);
        recorder.Record(new AuditEvent(AuditAction.LabReportBlockedCorrectionAcked, AuditOutcome.Succeeded) { Patient = patient, Target = ReportTarget(report.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { reportId = report.Id, rejectionId, ackedAt = at }, statusCode: StatusCodes.Status201Created);
    }
}
