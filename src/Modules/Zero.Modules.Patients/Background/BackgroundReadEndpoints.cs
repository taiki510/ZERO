using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Audit;

namespace Zero.Modules.Patients.Background;

/// <summary>
/// 読む口（docs/specs/patient-background.md 7節）。患者情報を読む前に閲覧の記録（OpenAsync）を通し、読んだものの種類を対象に入れる。
/// 見える範囲の外の区分は、件の有無・件数・版も含めない（REQ-205 の13）。台帳と件の数が食い違えば、黙って状態を出さずに 500（REQ-205 の10）。
/// </summary>
internal static partial class BackgroundEndpoints
{
    private static readonly string[] MedicalSections = [BackgroundSection.MedicalHistory, BackgroundSection.OutsideMedication];

    private static string? CheckInclude(string? include) =>
        include is null or "" or "history" ? null : "追加で読むものの指定が正しくありません";

    /// <summary>
    /// 患者を開く判定（受付の有無と理由）と閲覧の記録。開けなければ応答を返す（null なら続けてよい）。
    /// </summary>
    private static async Task<IResult?> OpenAsync(Deps d, PatientId patient, string? accessReason, AuditTargetType target, Guid targetId, CancellationToken ct)
    {
        var visit = d.Services.GetService<IPatientVisitInfo>();
        var hasVisitToday = visit is not null && await visit.HasVisitTodayAsync(patient, ct);
        return await d.Access.OpenAsync(patient, hasVisitToday, accessReason, new AuditTarget(target, AuditTargetId.From(targetId)), ct) switch
        {
            PatientOpenDecision.ReasonRequired => Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください"),
            PatientOpenDecision.InvalidReason => Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] }),
            _ => null,
        };
    }

    /// <summary>自動の読み直しの印が合わない：403 refresh-not-opened。閲覧として残さず、拒否を記録する（対象はパスの患者の値、患者IDは空。7.1節）。</summary>
    private static async Task<IResult> RefreshDeniedAsync(Deps d, PatientId pathPatient)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await d.Recorder.RecordFailureAsync(
            new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied) { Target = AuditTarget.OfPatient(pathPatient) },
            timeout.Token);
        return Problem(StatusCodes.Status403Forbidden, "refresh-not-opened", "この患者を開き直してください");
    }

    private static IResult Unreadable(Deps d, string operation)
    {
        LogInconsistent(d.Logger, operation);
        return Problem(StatusCodes.Status500InternalServerError, "internal-error", "記録を読み込めませんでした");
    }

    [LoggerMessage(EventId = 8901, Level = LogLevel.Error, Message = "区分の台帳と件の数が食い違っています（操作 {Operation}）。状態を出さずに失敗にしました。")]
    private static partial void LogInconsistent(ILogger logger, string operation);

    [LoggerMessage(EventId = 8902, Level = LogLevel.Warning, Message = "同一人物の疑いの相手の区分の台帳と件の数が食い違っています（操作 {Operation}）。相手の印を読めないとして返しました。")]
    private static partial void LogPartnerInconsistent(ILogger logger, string operation);

    // ---- 7.1 アレルギー ----

    private static async Task<IResult> ReadAllergiesAsync(PatientId patientId, string? accessReason, string? include, bool refresh, HttpContext http, Deps d, CancellationToken ct)
    {
        if (refresh && !d.OpenToken.IsValid(http.Request.Headers[BackgroundOpenToken.Header].ToString(), patientId, BackgroundOpenToken.Allergies))
        {
            return await RefreshDeniedAsync(d, patientId);
        }

        await d.UnitOfWork.BeginAsync(ct);
        var patient = await d.Queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        if (CheckInclude(include) is { } message)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["include"] = [message] });
        }

        var id = patient.Id;
        var visible = await d.VisibleAllergyAsync(ct);
        if (await OpenAsync(d, id, accessReason, refresh ? AuditTargetType.PatientAllergiesRefresh : AuditTargetType.PatientAllergies, id.Value, ct) is { } denied)
        {
            return denied;
        }

        var snapshot = await BackgroundSnapshot.LoadAsync(d.Db, id, visible, ct);
        var sections = snapshot.Sections(visible);
        if (sections.Any(s => !s.Consistent))
        {
            await d.UnitOfWork.RollbackAsync(ct);
            return Unreadable(d, "allergies.read");
        }

        // 同一人物の疑いの印の相手（REQ-205 の7）。相手ごとに同じ形の1つの文で読み、見える範囲に有効な件があるかだけを返す。
        var links = await d.Queries.LinkedPatientsAsync([id], ct);
        var partners = links.TryGetValue(id, out var list) ? list.Select(l => l.Other).Distinct().ToList() : [];
        var numbers = await d.Db.Patients.AsNoTracking().Where(p => partners.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PatientNumber, ct);
        var linked = new List<object>();
        foreach (var partner in partners.Where(numbers.ContainsKey).OrderBy(p => numbers[p]))
        {
            var theirs = (await BackgroundSnapshot.LoadAsync(d.Db, partner, visible, ct)).Sections(visible);
            string scope;
            if (theirs.Any(s => !s.Consistent))
            {
                LogPartnerInconsistent(d.Logger, "allergies.read.linked");
                scope = "unreadable";
            }
            else
            {
                scope = theirs.Any(s => s.ActiveCount > 0) ? "present" : "not_present";
            }

            d.Recorder.Record(new AuditEvent(AuditAction.PatientLinkedAllergyChecked, AuditOutcome.Succeeded) { Patient = partner, Target = AuditTarget.OfPatient(partner) });
            linked.Add(new { patientId = partner.Value, patientNumber = numbers[partner].ToString(CultureInfo.InvariantCulture), allergyInVisibleScope = scope });
        }

        var staff = await d.Queries.StaffRefsAsync(StaffOf(snapshot), ct);
        var states = sections.Select(s => new CategoryState(BackgroundSection.Category(s.Section), s.State, s.EffectiveNone is { } n ? LocalDate(n.RecordedAt) : null)).ToList();
        var hidden = BackgroundSection.Allergies.Except(visible).Select(BackgroundSection.Category).ToArray();
        var summary = AllergySummaryRule.Summarize(states, hidden.Length > 0);
        var response = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["patientId"] = id.Value,
            ["readAt"] = d.Clock.GetUtcNow(),
            ["visibleCategories"] = visible.Select(BackgroundSection.Category).ToArray(),
            ["hiddenCategories"] = hidden,
            ["summary"] = new
            {
                overall = summary.Overall,
                presentCategories = summary.PresentCategories,
                unconfirmedCategories = summary.UnconfirmedCategories,
                noneConfirmedCategories = summary.NoneConfirmedCategories,
                oldestConfirmedOn = summary.OldestConfirmedOn is { } o ? Iso(o) : null,
            },
            ["categories"] = sections.Select(s => new
            {
                category = BackgroundSection.Category(s.Section),
                status = s.State,
                stateEventId = s.Head?.Id,
                stateVersion = s.Head?.StateVersion ?? 0,
                noneConfirmation = s.EffectiveNone is { } n ? NoneConfirmation(n, null, staff) : null,
                entries = s.Entries.Where(e => e.Status == EntryChange.Active).Select(e => AllergyItem(e, staff)).ToList(),
            }).ToList(),
            ["linkedPatients"] = linked,
            ["history"] = include == "history" ? History(sections, staff) : null,
            ["openToken"] = refresh ? null : d.OpenToken.Issue(id, BackgroundOpenToken.Allergies),
        };
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Ok(response);
    }

    private static IEnumerable<StaffId> StaffOf(BackgroundSnapshot s) =>
        s.Entries.Select(e => e.CreatedBy).Concat(s.Allergy.Select(v => v.RecordedBy)).Concat(s.History.Select(v => v.RecordedBy))
            .Concat(s.Outside.Select(v => v.RecordedBy)).Concat(s.Events.Select(e => e.RecordedBy));

    private static Dictionary<string, object?> NoneConfirmation(SectionEventRow confirmed, SectionEventRow? head, Func<StaffId, StaffRef> staff)
    {
        var item = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["stateEventId"] = confirmed.Id,
            ["confirmedAt"] = confirmed.RecordedAt,
            ["confirmedOn"] = Iso(LocalDate(confirmed.RecordedAt)),
            ["confirmedBy"] = staff(confirmed.RecordedBy),
            ["source"] = confirmed.Source,
        };
        if (head is not null)
        {
            item["lastCheckedAt"] = head.RecordedAt;
            item["lastCheckedOn"] = Iso(LocalDate(head.RecordedAt));
        }

        return item;
    }

    private static object AllergyItem(EntryView e, Func<StaffId, StaffRef> staff)
    {
        var v = (AllergyEntryVersionRow)e.Current;
        return new
        {
            entryId = e.Entry.Id, versionId = v.Id, version = v.Version, cause = v.Cause, symptom = v.Symptom,
            createdAt = e.Entry.CreatedAt, createdBy = staff(e.Entry.CreatedBy), recordedAt = v.RecordedAt, recordedBy = staff(v.RecordedBy),
        };
    }

    private static Dictionary<string, object?> Content(BackgroundEntryVersionRow v) => v switch
    {
        AllergyEntryVersionRow a => new(StringComparer.Ordinal) { ["cause"] = a.Cause, ["symptom"] = a.Symptom },
        MedicalHistoryEntryVersionRow m => new(StringComparer.Ordinal) { ["conditionName"] = m.ConditionName, ["period"] = m.Period, ["note"] = m.Note, ["source"] = m.Source },
        OutsideMedicationEntryVersionRow o => new(StringComparer.Ordinal)
        {
            ["drugName"] = o.DrugName, ["dosage"] = o.Dosage, ["prescriber"] = Prescriber(o), ["source"] = o.Source, ["endedPeriod"] = o.EndedPeriod,
        },
        _ => [],
    };

    private static object Prescriber(OutsideMedicationEntryVersionRow o) =>
        o.PrescriberKind == "institution" ? new { kind = o.PrescriberKind, name = o.PrescriberName } : new { kind = o.PrescriberKind, name = (string?)null };

    private static string SectionName(string section) => BackgroundSection.IsAllergy(section) ? BackgroundSection.Category(section) : section;

    /// <summary>include=history：見える区分の件の版（取り消しを含む全版）と台帳の行（効力を失った「なし」を含む）を新しい順に。</summary>
    private static List<Dictionary<string, object?>> History(IReadOnlyList<SectionView> sections, Func<StaffId, StaffRef> staff)
    {
        var rows = new List<(DateTimeOffset At, int Order, Dictionary<string, object?> Item)>();
        foreach (var s in sections)
        {
            var key = BackgroundSection.IsAllergy(s.Section) ? "category" : "section";
            foreach (var e in s.Entries)
            {
                foreach (var v in e.Versions)
                {
                    var item = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["kind"] = "entry_version", [key] = SectionName(s.Section), ["entryId"] = e.Entry.Id, ["versionId"] = v.Id, ["version"] = v.Version,
                        ["changeKind"] = v.ChangeKind, ["status"] = v.Status,
                    };
                    foreach (var (k, value) in Content(v))
                    {
                        item[k] = value;
                    }

                    item["retractionReason"] = v.RetractionReason;
                    item["recordedAt"] = v.RecordedAt;
                    item["recordedOn"] = Iso(LocalDate(v.RecordedAt));
                    item["recordedBy"] = staff(v.RecordedBy);
                    rows.Add((v.RecordedAt, v.Version, item));
                }
            }

            foreach (var ev in s.Events)
            {
                rows.Add((ev.RecordedAt, ev.StateVersion, new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["kind"] = "state_event", [key] = SectionName(s.Section), ["stateEventId"] = ev.Id, ["stateVersion"] = ev.StateVersion, ["eventKind"] = ev.EventKind,
                    ["entryId"] = ev.EntryId, ["source"] = ev.Source, ["activeEntriesAfter"] = ev.ActiveEntriesAfter,
                    ["recordedAt"] = ev.RecordedAt, ["recordedOn"] = Iso(LocalDate(ev.RecordedAt)), ["recordedBy"] = staff(ev.RecordedBy),
                }));
            }
        }

        return rows.OrderByDescending(r => r.At).ThenByDescending(r => r.Order).Select(r => r.Item).ToList();
    }

    // ---- 7.2 既往歴・他院の処方薬 ----

    private static async Task<IResult> ReadMedicalAsync(PatientId patientId, string? accessReason, string? include, bool refresh, HttpContext http, Deps d, CancellationToken ct)
    {
        if (refresh && !d.OpenToken.IsValid(http.Request.Headers[BackgroundOpenToken.Header].ToString(), patientId, BackgroundOpenToken.MedicalBackground))
        {
            return await RefreshDeniedAsync(d, patientId);
        }

        await d.UnitOfWork.BeginAsync(ct);
        var patient = await d.Queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        if (CheckInclude(include) is { } message)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["include"] = [message] });
        }

        var id = patient.Id;
        if (await OpenAsync(d, id, accessReason, refresh ? AuditTargetType.PatientMedicalBackgroundRefresh : AuditTargetType.PatientMedicalBackground, id.Value, ct) is { } denied)
        {
            return denied;
        }

        var snapshot = await BackgroundSnapshot.LoadAsync(d.Db, id, MedicalSections, ct);
        var sections = snapshot.Sections(MedicalSections);
        if (sections.Any(s => !s.Consistent))
        {
            await d.UnitOfWork.RollbackAsync(ct);
            return Unreadable(d, "medical_background.read");
        }

        var staff = await d.Queries.StaffRefsAsync(StaffOf(snapshot), ct);
        var history = sections[0];
        var outside = sections[1];
        var response = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["patientId"] = id.Value,
            ["readAt"] = d.Clock.GetUtcNow(),
            ["medicalHistory"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["status"] = history.State,
                ["stateEventId"] = history.Head?.Id,
                ["stateVersion"] = history.Head?.StateVersion ?? 0,
                ["noneConfirmation"] = history.EffectiveNone is { } hn ? NoneConfirmation(hn, history.Head, staff) : null,
                ["entries"] = history.Entries.Where(e => e.Status == EntryChange.Active).Select(e => MedicalItem(e, staff)).ToList(),
            },
            ["outsideMedications"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["status"] = outside.State == "present" ? "active_present" : outside.State,
                ["stateEventId"] = outside.Head?.Id,
                ["stateVersion"] = outside.Head?.StateVersion ?? 0,
                ["noneConfirmation"] = outside.EffectiveNone is { } on ? NoneConfirmation(on, outside.Head, staff) : null,
                ["activeEntries"] = outside.Entries.Where(e => e.Status == EntryChange.Active).Select(e => MedicalItem(e, staff)).ToList(),
                ["discontinuedEntries"] = outside.Entries.Where(e => e.Status == EntryChange.Discontinued).Select(e => MedicalItem(e, staff)).ToList(),
            },
            ["history"] = include == "history" ? History(sections, staff) : null,
            ["openToken"] = refresh ? null : d.OpenToken.Issue(id, BackgroundOpenToken.MedicalBackground),
        };
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Ok(response);
    }

    private static Dictionary<string, object?> MedicalItem(EntryView e, Func<StaffId, StaffRef> staff)
    {
        var v = e.Current;
        var item = new Dictionary<string, object?>(StringComparer.Ordinal) { ["entryId"] = e.Entry.Id, ["versionId"] = v.Id, ["version"] = v.Version };
        foreach (var (k, value) in Content(v))
        {
            if (k != "endedPeriod" || v.Status == EntryChange.Discontinued)
            {
                item[k] = value;
            }
        }

        item["createdAt"] = e.Entry.CreatedAt;
        item["createdBy"] = staff(e.Entry.CreatedBy);
        item["recordedAt"] = v.RecordedAt;
        item["recordedBy"] = staff(v.RecordedBy);
        if (v.Status == EntryChange.Discontinued)
        {
            var done = e.Versions.Last(x => x.ChangeKind == EntryChange.Discontinued);
            item["discontinuedAt"] = done.RecordedAt;
            item["discontinuedOn"] = Iso(LocalDate(done.RecordedAt));
            item["discontinuedBy"] = staff(done.RecordedBy);
        }
        else
        {
            var checkedAt = e.LastChecked.RecordedAt;
            item["lastCheckedAt"] = checkedAt;
            item["lastCheckedOn"] = Iso(LocalDate(checkedAt));
        }

        return item;
    }

    // ---- 7.3 件の内容と履歴 ----

    private static async Task<IResult> ReadEntryAsync(PatientId patientId, Guid entryId, string? accessReason, bool allergyPath, Deps d, CancellationToken ct)
    {
        await d.UnitOfWork.BeginAsync(ct);
        var patient = await d.Queries.FindPatientAsync(patientId, ct);
        if (patient is null)
        {
            return NotFoundResults.NotFound();
        }

        var id = patient.Id;
        var entry = await d.Db.BackgroundEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == entryId && e.PatientId == id, ct);
        if (entry is null || BackgroundSection.IsAllergy(entry.Section) != allergyPath)
        {
            return NotFoundResults.NotFound();
        }

        if (allergyPath && !(await d.VisibleAllergyAsync(ct)).Contains(entry.Section))
        {
            return await DenyAsync(d, entry.Id, notFound: true); // 範囲の外の件は、存在しない件と同じ 404（5.4節）
        }

        // 件を確かめた後に、件の患者で閲覧を記録する（範囲の外・他の患者の件のときは呼ばない。7.3節）。
        if (await OpenAsync(d, entry.PatientId, accessReason, AuditTargetType.BackgroundEntry, entry.Id, ct) is { } denied)
        {
            return denied;
        }

        var versions = await VersionsOfAsync(d, entry, ct);
        if (versions.Count == 0)
        {
            await d.UnitOfWork.RollbackAsync(ct);
            return Unreadable(d, "background_entry.read");
        }

        var staff = await d.Queries.StaffRefsAsync(versions.Select(v => v.RecordedBy).Append(entry.CreatedBy), ct);
        var key = allergyPath ? "category" : "section";
        var items = versions.OrderByDescending(v => v.Version).Select(v =>
        {
            var item = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["versionId"] = v.Id, ["version"] = v.Version, ["changeKind"] = v.ChangeKind, ["status"] = v.Status,
            };
            foreach (var (k, value) in Content(v))
            {
                item[k] = value;
            }

            item["retractionReason"] = v.RetractionReason;
            item["recordedAt"] = v.RecordedAt;
            item["recordedBy"] = staff(v.RecordedBy);
            return item;
        }).ToList();
        var response = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["patientId"] = entry.PatientId.Value,
            ["entryId"] = entry.Id,
            [key] = SectionName(entry.Section),
            ["createdAt"] = entry.CreatedAt,
            ["createdBy"] = staff(entry.CreatedBy),
            ["current"] = items[0],
            ["versions"] = items,
        };
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Ok(response);
    }
}
