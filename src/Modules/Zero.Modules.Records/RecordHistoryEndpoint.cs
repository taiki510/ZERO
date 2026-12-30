using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;

namespace Zero.Modules.Records;

/// <summary>
/// 記録の種類（REQ-302 の1・2）。種類ごとに、書いた職員の職種が決まる（医師の SOAP は医師だけが書くので職種は医師。REQ-701）。
/// 看護記録・栄養指導の記録（M3）を足すときは、ここに行を足す。画面の「種類」「職種」の選択肢の符号もここから決まる。
/// </summary>
internal static class RecordKinds
{
    public const string Physician = "physician";
    public const string Nurse = "nurse";
    public const string Dietitian = "dietitian";

    /// <summary>いま作ってある記録の種類と、書く職種。</summary>
    public static readonly IReadOnlyDictionary<string, string> ProfessionByType = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [RecordCodes.PhysicianSoap] = Physician,
        [RecordCodes.NutritionGuidance] = Dietitian, // 栄養指導の記録（#538、nutrition-records.md 7.4）
    };

    /// <summary>絞り込みに使える職種の符号（まだ記録がない職種も受ける。結果は空になる）。</summary>
    public static readonly IReadOnlySet<string> Professions = new HashSet<string>(StringComparer.Ordinal) { Physician, Nurse, Dietitian };
}

/// <summary>
/// 患者の過去の記録の時系列（REQ-302 の1・2・4・6、#424。docs/specs/record-history.md）。受付をまたぎ、診療の日時の新しい順に並べる。
/// 読むだけで、記録・受付・予約を何も変えない。他のモジュールの記録は、各モジュールが公開する口を足して集める（設計メモ）。
/// </summary>
internal static partial class RecordsEndpoints
{
    /// <summary>1回に返す行の上限（超えたら truncated）。</summary>
    internal const int HistoryLimit = 200;

    private static IResult HistoryInvalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static async Task<IResult> HistoryAsync(
        PatientId patientId, string? accessReason, string? profession, string? recordType, string? from, string? to, string? includeVoided,
        RecordStore store, QuotationStore quotations, IPatientDirectory patients, IPatientVisitInfo visit, IStaffDirectory staffDirectory, IPatientAccessAudit access,
        IUnitOfWork unitOfWork, [FromServices] IEnumerable<IPatientTimelineSource> sources, NutritionRecordStore nutrition, INutritionRequestLinks links, CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        if (!await patients.ExistsAsync(patientId, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 絞り込みの検査（入力の誤りは患者の情報を読む前に返す）。
        if (profession is not null && !RecordKinds.Professions.Contains(profession))
        {
            await unitOfWork.RollbackAsync(ct);
            return HistoryInvalid("profession", "職種の指定が正しくありません");
        }

        var sourceList = sources.ToList();
        if (recordType is not null && !RecordKinds.ProfessionByType.ContainsKey(recordType) && !sourceList.Any(x => x.ItemTypes.ContainsKey(recordType)))
        {
            await unitOfWork.RollbackAsync(ct);
            return HistoryInvalid("recordType", "記録の種類の指定が正しくありません");
        }

        // 取消した記録を出すか（既定は出さない。record-corrections.md 7.4、REQ-323 の2）。
        bool withVoided;
        switch (includeVoided)
        {
            case null or "false":
                withVoided = false;
                break;
            case "true":
                withVoided = true;
                break;
            default:
                await unitOfWork.RollbackAsync(ct);
                return HistoryInvalid("includeVoided", "取消を表示するかの指定が正しくありません");
        }

        DateOnly? fromDate = null;
        DateOnly? toDate = null;
        if (from is not null)
        {
            if (!DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var f))
            {
                await unitOfWork.RollbackAsync(ct);
                return HistoryInvalid("from", "期間の始まりの日付が正しくありません");
            }

            fromDate = f;
        }

        if (to is not null)
        {
            if (!DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            {
                await unitOfWork.RollbackAsync(ct);
                return HistoryInvalid("to", "期間の終わりの日付が正しくありません");
            }

            toDate = t;
        }

        if (fromDate is { } fd && toDate is { } td && fd > td)
        {
            await unitOfWork.RollbackAsync(ct);
            return HistoryInvalid("to", "期間の終わりは、始まりと同じかそれより後の日にしてください");
        }

        // 患者の情報を返すので、読む前に閲覧の記録を積む（REQ-704 の1。対象は「過去の記録の一覧」、IDは患者ID）。
        var hasVisitToday = await visit.HasVisitTodayAsync(patientId, ct);
        switch (await access.OpenAsync(patientId, hasVisitToday, accessReason,
                    new AuditTarget(AuditTargetType.PatientRecordHistory, AuditTargetId.From(patientId.Value)), ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return HistoryInvalid("accessReason", "開く理由の指定が正しくありません");
        }

        var staff = store.CurrentStaff;
        var records = await store.Db.Records.AsNoTracking().Where(r => r.PatientId == patientId).ToListAsync(ct);
        records = records.Where(r => RecordKinds.ProfessionByType.TryGetValue(r.RecordType, out var p)
            && (recordType is null || r.RecordType == recordType) && (profession is null || p == profession)).ToList();
        // 追記（record-addenda.md 7.3）は独立の行にせず（種類の表にないので上で除かれる）、絞り込んだ元の記録の行に入れ子で出す。
        // 期間・職種の絞り込みは元の行に当て、追記は元の行に付いて出る。追記の患者は元の患者と同じ（DB の外部キー）。
        var originalIds = records.Select(r => (RecordId?)r.Id).ToList();
        var addenda = await store.Db.Records.AsNoTracking()
            .Where(a => a.PatientId == patientId && a.RecordType == RecordCodes.PhysicianAddendum && originalIds.Contains(a.AddendumOfRecordId))
            .ToListAsync(ct);
        var ids = records.Select(r => r.Id).Concat(addenda.Select(a => a.Id)).ToList();
        var versions = await store.Db.Versions.AsNoTracking().Where(v => v.PatientId == patientId && ids.Contains(v.RecordId)).ToListAsync(ct);
        var drafts = await store.LiveDrafts.Where(d => d.PatientId == patientId && ids.Contains(d.RecordId)).ToListAsync(ct);
        var voidings = await store.Db.Voidings.AsNoTracking().Where(x => x.PatientId == patientId && ids.Contains(x.RecordId)).ToListAsync(ct);
        var names = await StaffRefsAsync(
            staffDirectory,
            records.Concat(addenda).Select(r => r.Author).Concat(drafts.Select(d => d.Author)).Concat(versions.SelectMany(v => new[] { v.Author, v.FinalizedBy }))
                .Concat(voidings.Select(x => x.VoidedBy)).Concat(records.Where(r => r.NutritionRequestedBy is not null).Select(r => r.NutritionRequestedBy!.Value)),
            ct);

        // 栄養指導の記録（nutrition-records.md 7.4、#1126 の A6）：依頼の確定の日時と、読んだ職員が依頼した医師の記録の読みの状態を、それぞれ1回で読む。
        var requestDates = await NutritionRequestDatesAsync(links, records, ct);
        var mineToRead = records.Where(r => r.NutritionRequestedBy == staff).Select(r => r.Id).ToList();
        var readStates = mineToRead.Count == 0 ? new Dictionary<RecordId, NutritionRecordReadState>() : await nutrition.ReadStatesAsync(mineToRead, staff, ct);

        // 引用は件数と、今の値と確かめられないものがあるかだけ（値は返さない。record-quotations.md 6.5）。自分の下書きと、各記録の最新の確定した版。
        var quoted = await quotations.ViewAsync(
            patientId, versions.GroupBy(v => v.RecordId).Select(g => g.MaxBy(v => v.VersionNumber)!.Id).ToList(), drafts.Where(d => d.Author == staff).ToList(), ct);

        var fromAt = fromDate is { } a ? RecordStore.StartOfServiceDate(a) : (DateTimeOffset?)null;
        var beforeAt = toDate is { } b ? RecordStore.StartOfServiceDate(b.AddDays(1)) : (DateTimeOffset?)null;
        bool InPeriod(DateTimeOffset at) => (fromAt is null || at >= fromAt) && (beforeAt is null || at < beforeAt);

        var rows = new List<(DateTimeOffset ClinicalAt, Guid Id, object Row)>();
        var otherDrafts = new List<object>();

        // 元の記録の行の addenda：確定した追記（includeVoided が偽なら取消した追記を除き、件数だけ voidedAddendumCount で返す）と、今の職員の追記の下書き。
        // 他の職員の追記の下書きは otherDrafts に元の記録の ID を添えて出す（中身・時刻を返さない）。
        (List<object> Rows, int VoidedCount) AddendaOf(ClinicalRecordRow original)
        {
            var (finalizedRows, voidedCount) = FinalizedAddendaOf(original.Id, addenda, versions, voidings, names, staff, withVoided, (row, _, latest) =>
            {
                var (count, changed) = quoted.SummaryOfVersion(latest.Id);
                row["quotationCount"] = count;
                row["quotationSourceChanged"] = changed;
            });
            foreach (var addendum in addenda.Where(a => a.AddendumOfRecordId == original.Id).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id.Value))
            {
                foreach (var d in drafts.Where(d => d.RecordId == addendum.Id && d.Author == staff))
                {
                    finalizedRows.Add(new
                    {
                        recordId = addendum.Id.Value,
                        status = "draft",
                        writtenByMe = true,
                        versionId = (Guid?)null,
                        versionNumber = d.VersionNumber,
                        attemptNumber = (int)d.AttemptNumber,
                        revision = d.Revision,
                        author = names(d.Author),
                        finalizedAt = (DateTimeOffset?)null,
                        finalizedBy = (object?)null,
                        addendumOfVersionNumber = addendum.AddendumOfVersionNumber,
                        clinicalAt = d.ClinicalAt,
                        subjective = d.Subjective,
                        objective = d.Objective,
                        assessment = d.Assessment,
                        plan = d.Plan,
                        quotationCount = quoted.SummaryOfDraft(d).Count,
                        quotationSourceChanged = quoted.SummaryOfDraft(d).SourceChanged,
                        correctionReason = d.CorrectionReason,
                        voiding = (object?)null,
                    });
                }
            }

            return (finalizedRows, voidedCount);
        }

        foreach (var addendum in addenda)
        {
            foreach (var d in drafts.Where(d => d.RecordId == addendum.Id && d.Author != staff))
            {
                var original = records.Single(r => r.Id == addendum.AddendumOfRecordId);
                if (voidings.Any(x => x.RecordId == original.Id) && !withVoided)
                {
                    continue;
                }

                otherDrafts.Add(new
                {
                    patientId = addendum.PatientId.Value,
                    recordId = addendum.Id.Value,
                    encounterId = addendum.EncounterId?.Value,
                    recordType = original.RecordType,
                    profession = RecordKinds.ProfessionByType[original.RecordType],
                    author = names(d.Author),
                    addendumOfRecordId = original.Id.Value,
                });
            }
        }

        foreach (var record in records)
        {
            var typeCode = record.RecordType;
            var professionCode = RecordKinds.ProfessionByType[typeCode];
            var voiding = voidings.SingleOrDefault(x => x.RecordId == record.Id);
            if (voiding is not null && !withVoided)
            {
                // 取消した記録は既定では出さない（別の患者の内容でありうるので、普通の記録として出さない。REQ-323 の2）。
                continue;
            }

            // 写した元は記録の ID だけ（写した元の患者は返さない。7.4）。
            var rewriteOf = record.RewriteOfRecordId is { } src ? new { recordId = src.Value } : null;
            var (addendaRows, voidedAddendumCount) = AddendaOf(record);
            if (versions.Where(v => v.RecordId == record.Id).MaxBy(v => v.VersionNumber) is { } v && InPeriod(v.ClinicalAt))
            {
                // 各記録の最新の確定した版だけ。versionNumber が2以上なら画面が「訂正あり（第N版）」を出し、古い版は版の一覧から開く（REQ-302 の3、#422）。
                rows.Add((v.ClinicalAt, record.Id.Value, WithNutritionReadState(WithNutritionFields(record, v.GuidanceMinutes, v.GuidanceForm, requestDates, names, new
                {
                    patientId = record.PatientId.Value,
                    recordId = record.Id.Value,
                    versionId = (Guid?)v.Id.Value,
                    versionNumber = v.VersionNumber,
                    encounterId = record.EncounterId?.Value,
                    recordType = typeCode,
                    profession = professionCode,
                    status = "finalized",
                    author = names(v.Author),
                    clinicalAt = v.ClinicalAt,
                    finalizedAt = (DateTimeOffset?)v.FinalizedAt,
                    finalizedBy = names(v.FinalizedBy),
                    subjective = v.Subjective,
                    objective = v.Objective,
                    assessment = v.Assessment,
                    plan = v.Plan,
                    quotationCount = quoted.SummaryOfVersion(v.Id).Count,
                    quotationSourceChanged = quoted.SummaryOfVersion(v.Id).SourceChanged,
                    voiding = voiding is null ? null : new { voidedBy = names(voiding.VoidedBy), voidedAt = voiding.VoidedAt, reason = voiding.Reason },
                    rewriteOf,
                    addenda = addendaRows,
                    voidedAddendumCount,
                }), readStates.TryGetValue(record.Id, out var readState) ? readState : null)));
            }

            foreach (var d in drafts.Where(d => d.RecordId == record.Id))
            {
                if (d.Author == staff)
                {
                    if (!InPeriod(d.ClinicalAt))
                    {
                        continue;
                    }

                    rows.Add((d.ClinicalAt, record.Id.Value, WithNutritionReadState(WithNutritionFields(record, d.GuidanceMinutes, d.GuidanceForm, requestDates, names, new
                    {
                        patientId = record.PatientId.Value,
                        recordId = record.Id.Value,
                        versionId = (Guid?)null,
                        versionNumber = d.VersionNumber,
                        encounterId = record.EncounterId?.Value,
                        recordType = typeCode,
                        profession = professionCode,
                        status = "draft",
                        author = names(d.Author),
                        clinicalAt = d.ClinicalAt,
                        finalizedAt = (DateTimeOffset?)null,
                        finalizedBy = (object?)null,
                        subjective = d.Subjective,
                        objective = d.Objective,
                        assessment = d.Assessment,
                        plan = d.Plan,
                        quotationCount = quoted.SummaryOfDraft(d).Count,
                        quotationSourceChanged = quoted.SummaryOfDraft(d).SourceChanged,
                        voiding = (object?)null,
                        rewriteOf,
                        addenda = new List<object>(),
                        voidedAddendumCount = 0,
                    }), null)));
                }
                else
                {
                    // 他の職員の下書きは「下書きあり（書き手）」だけ。中身・時刻を返さない（REQ-302 の4）。時刻がないので期間では絞らない。
                    otherDrafts.Add(new
                    {
                        patientId = record.PatientId.Value,
                        recordId = record.Id.Value,
                        encounterId = record.EncounterId?.Value,
                        recordType = typeCode,
                        profession = professionCode,
                        author = names(d.Author),
                        addendumOfRecordId = (Guid?)null,
                    });
                }
            }
        }

        // 他のモジュールの項目（処方など）は、各モジュールの口から集めて、同じ順に並べる（record-history.md 3節）。
        var other = new List<(DateTimeOffset ClinicalAt, IReadOnlyDictionary<string, object?> Row)>();
        var query = new PatientTimelineQuery(patientId, profession, recordType, fromAt, beforeAt, HistoryLimit + 1, withVoided);
        var omittedItemTypes = new List<string>();
        foreach (var source in sourceList)
        {
            if (!await source.CanReadAsync(ct))
            {
                // 権限のため除いた種類の名前だけを返す（中身・件数は返さない）。絞り込みに合う種類だけ。画面が「ない」と読ませないための注意に使う。
                omittedItemTypes.AddRange(source.ItemTypes
                    .Where(t => (recordType is null || t.Key == recordType) && (profession is null || t.Value == profession)).Select(t => t.Key));
                continue;
            }

            // 一部を除いて返す種類（管理栄養士の予診。preinterview.md 6.8）も名前だけ返す。
            omittedItemTypes.AddRange((await source.PartiallyOmittedItemTypesAsync(ct))
                .Where(t => (recordType is null || t == recordType) && (profession is null || source.ItemTypes.ContainsKey(t))));

            foreach (var item in await source.ListAsync(query, ct))
            {
                if (item.Patient != patientId)
                {
                    throw new InvalidOperationException("時系列の口が別の患者の項目を返しました。");
                }

                other.Add((item.At, item.Row));
            }
        }

        // 同じ時刻は、Records の記録（記録の ID の順）、他のモジュールの項目（口が返した順）の順（安定な並べ替え）。同じ受付の処方2件は時刻が同じになるので、
        // ID で並べ直さず口の順（最初に確定した順）を残す：訂正で入れ替わると、別の処方と取り違える（HZ-136、#1397）。
        var ordered = rows.OrderBy(r => r.Id).Select(r => (r.ClinicalAt, r.Row)).Concat(other.Select(o => (o.ClinicalAt, Row: (object)o.Row)))
            .OrderByDescending(r => r.ClinicalAt).ToList();
        var shown = ordered.Take(HistoryLimit).ToList();
        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            patientId = patientId.Value,
            records = shown.Where(r => r.Row is not IReadOnlyDictionary<string, object?>).Select(r => r.Row).ToList(),
            // 他のモジュールの項目は別の配列で返す（診療の日時の新しい順）。画面が records と合わせて並べる。
            otherItems = shown.Where(r => r.Row is IReadOnlyDictionary<string, object?>).Select(r => r.Row).ToList(),
            truncated = ordered.Count > HistoryLimit,
            omittedItemTypes,
            otherDrafts,
        });
    }
}
