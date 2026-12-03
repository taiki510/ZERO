using System.Globalization;
using Hl7.Fhir.Model;
using Task = Hl7.Fhir.Model.Task;

namespace Zero.Experiments.E2;

/// <summary>実験の設定（settings.e2.json）。すべて架空の値で、製品の既定値ではない（ADR-0014）。</summary>
internal sealed record E2Settings(
    DateOnly ReferenceDate,
    TimeSpan Offset,
    int OverdueDays,
    int EarlyVisitDays,
    IReadOnlyList<string> VisitClasses,
    IReadOnlyList<string> AssigneePool,
    ulong Seed,
    int RandomPatients);

/// <summary>患者1人分の判定。値（氏名など）は持たず、ID と結果の種類だけを持つ。</summary>
internal sealed record Decision(string PatientId, Outcome Outcome, string? ScheduleReference, string? Owner, bool OwnerIsCareManager, bool FulfilledWithoutVisit);

/// <summary>
/// 「受診予定日を過ぎても受診のない患者を抽出し、担当に割り当てる」。入力は FHIR の Bundle だけで、ZERO の内部のテーブル・型を使わない。
/// 条件は事務的なもの（予定日・受診の有無・管理対象の登録・担当）に限り、病名・検査値・処方は読まない（ADR-0007）。
/// </summary>
internal static class PopulationManagement
{
    private static readonly HashSet<Appointment.AppointmentStatus> CountedAppointment =
    [
        Appointment.AppointmentStatus.Pending,
        Appointment.AppointmentStatus.Booked,
        Appointment.AppointmentStatus.Arrived,
        Appointment.AppointmentStatus.CheckedIn,
        Appointment.AppointmentStatus.Fulfilled,
        Appointment.AppointmentStatus.Noshow,
    ];

    private static readonly HashSet<Encounter.EncounterStatus> VisitStatus =
    [
        Encounter.EncounterStatus.Arrived,
        Encounter.EncounterStatus.Triaged,
        Encounter.EncounterStatus.InProgress,
        Encounter.EncounterStatus.Onleave,
        Encounter.EncounterStatus.Finished,
    ];

    private static readonly HashSet<Task.TaskStatus> NotCountedTask = [Task.TaskStatus.EnteredInError, Task.TaskStatus.Cancelled];

    private static readonly HashSet<Task.TaskStatus> OpenTask =
    [
        Task.TaskStatus.Draft, Task.TaskStatus.Requested, Task.TaskStatus.Received, Task.TaskStatus.Accepted,
        Task.TaskStatus.Ready, Task.TaskStatus.InProgress, Task.TaskStatus.OnHold,
    ];

    /// <summary>予定1件（A では Appointment、B では planned の Encounter）。</summary>
    private sealed record Schedule(string Reference, DateOnly LocalDate, bool Fulfilled);

    public static IReadOnlyList<Decision> Run(Bundle input, ScheduleForm form, E2Settings settings, out Bundle writeBack)
    {
        var resources = input.Entry.Select(e => e.Resource).OfType<Resource>().ToList();
        var patients = resources.OfType<Patient>().Where(p => p.Id is not null).ToDictionary(p => p.Id!, StringComparer.Ordinal);
        var practitioners = resources.OfType<Practitioner>().Where(p => p.Id is not null).ToDictionary(p => p.Id!, StringComparer.Ordinal);
        var episodes = resources.OfType<EpisodeOfCare>()
            .Where(e => e.Status == EpisodeOfCare.EpisodeOfCareStatus.Active && e.Type.Any(t => t.Coding.Any(c => c.System == FhirExport.EpisodeTypeSystem && c.Code == "diab")))
            .ToList();
        var encounters = resources.OfType<Encounter>().ToList();
        var appointments = resources.OfType<Appointment>().ToList();
        var tasks = resources.OfType<Task>()
            .Where(t => t.Code?.Coding.Any(c => c.System == FhirExport.TaskCodeSystem && c.Code == FhirExport.TaskCode) == true)
            .ToList();

        var load = settings.AssigneePool.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        foreach (var t in tasks.Where(t => t.Status is { } s && OpenTask.Contains(s)))
        {
            var owner = Id(t.Owner);
            if (owner is not null && load.TryGetValue(owner, out var n))
            {
                load[owner] = n + 1;
            }
        }

        writeBack = new Bundle { Type = Bundle.BundleType.Transaction };
        var decisions = new List<Decision>();
        var inPopulation = new HashSet<string>(StringComparer.Ordinal);
        var authoredOn = new DateTimeOffset(settings.ReferenceDate.ToDateTime(new TimeOnly(9, 0)), settings.Offset);

        foreach (var episode in episodes.OrderBy(e => e.Id, StringComparer.Ordinal))
        {
            var patientId = Id(episode.Patient);
            if (patientId is null || !patients.TryGetValue(patientId, out var patient))
            {
                continue;
            }

            inPopulation.Add(patientId);
            if (patient.Active == false || patient.Deceased is FhirBoolean { Value: true } || patient.Deceased is FhirDateTime)
            {
                decisions.Add(new Decision(patientId, Outcome.Excluded, null, null, false, false));
                continue;
            }

            var schedules = form == ScheduleForm.Appointment
                ? appointments
                    .Where(a => a.Status is { } s && CountedAppointment.Contains(s) && a.Participant.Any(p => p.Actor?.Reference == "Patient/" + patientId) && a.Start is not null)
                    .Select(a => new Schedule("Appointment/" + a.Id, LocalDate(a.Start!.Value, settings.Offset), a.Status == Appointment.AppointmentStatus.Fulfilled))
                    .ToList()
                : encounters
                    .Where(e => e.Status == Encounter.EncounterStatus.Planned && e.Subject?.Reference == "Patient/" + patientId && e.Period?.StartElement is not null)
                    .Select(e => new Schedule("Encounter/" + e.Id, LocalDate(e.Period!.StartElement!.ToDateTimeOffset(settings.Offset), settings.Offset), false))
                    .ToList();

            if (schedules.Count == 0)
            {
                decisions.Add(new Decision(patientId, Outcome.NoSchedule, null, null, false, false));
                continue;
            }

            if (schedules.Any(s => s.LocalDate > settings.ReferenceDate))
            {
                decisions.Add(new Decision(patientId, Outcome.NotOverdue, null, null, false, false));
                continue;
            }

            var latest = schedules.OrderBy(s => s.LocalDate).ThenBy(s => s.Reference, StringComparer.Ordinal).Last();
            var daysPast = settings.ReferenceDate.DayNumber - latest.LocalDate.DayNumber;
            var earliestVisit = latest.LocalDate.AddDays(-settings.EarlyVisitDays);
            var visited = encounters.Any(e =>
                e.Subject?.Reference == "Patient/" + patientId
                && e.Status is { } s && VisitStatus.Contains(s)
                && e.Class?.System == FhirExport.EncounterClassSystem && e.Class.Code is { } cls && settings.VisitClasses.Contains(cls)
                && (e.Appointment.Any(r => r.Reference == latest.Reference)
                    || (e.Period?.StartElement is not null && LocalDate(e.Period!.StartElement!.ToDateTimeOffset(settings.Offset), settings.Offset) >= earliestVisit)));

            if (visited || daysPast <= settings.OverdueDays)
            {
                decisions.Add(new Decision(patientId, Outcome.NotOverdue, latest.Reference, null, false, false));
                continue;
            }

            var mismatch = latest.Fulfilled;
            var identifier = FhirExport.TaskIdentifierSystem + "|" + latest.Reference;
            var existing = tasks.FirstOrDefault(t => t.Status is { } s && !NotCountedTask.Contains(s)
                && t.Identifier.Any(i => i.System == FhirExport.TaskIdentifierSystem && i.Value == latest.Reference));
            if (existing is not null)
            {
                decisions.Add(new Decision(patientId, Outcome.AlreadyAssigned, latest.Reference, Id(existing.Owner), false, mismatch));
                continue;
            }

            var careManager = Id(episode.CareManager);
            string owner;
            bool isCareManager;
            if (careManager is not null && practitioners.TryGetValue(careManager, out var cm) && cm.Active == true)
            {
                owner = careManager;
                isCareManager = true;
            }
            else
            {
                // 主担当がいない・退職した：担当の候補のうち、持っている作業の少ない人（同数なら設定の並び順）。
                owner = settings.AssigneePool.OrderBy(id => load[id]).ThenBy(id => settings.AssigneePool.ToList().IndexOf(id)).First();
                isCareManager = false;
            }

            if (load.TryGetValue(owner, out var current))
            {
                load[owner] = current + 1;
            }

            var task = FhirExport.NewTask(patientId, latest.Reference, owner, authoredOn, settings.OverdueDays);
            writeBack.Entry.Add(new Bundle.EntryComponent
            {
                FullUrl = "urn:uuid:" + DeterministicGuid(latest.Reference).ToString("D"),
                Resource = task,
                Request = new Bundle.RequestComponent { Method = Bundle.HTTPVerb.POST, Url = "Task", IfNoneExist = "identifier=" + identifier },
            });
            decisions.Add(new Decision(patientId, Outcome.Assigned, latest.Reference, owner, isCareManager, mismatch));
        }

        foreach (var p in patients.Keys.Where(id => !inPopulation.Contains(id)).Order(StringComparer.Ordinal))
        {
            decisions.Add(new Decision(p, Outcome.Excluded, null, null, false, false));
        }

        return decisions;
    }

    /// <summary>
    /// FHIR サーバーの条件付きの作成（If-None-Exist）を手元でまねる。一致0件なら作る、1件なら何もしない（200）、2件以上なら 412。
    /// 返り値は、作った件数・作らなかった件数・412 の件数。
    /// </summary>
    public static (int Created, int Ignored, int PreconditionFailed) ApplyConditionalCreates(Bundle store, Bundle transaction)
    {
        int created = 0, ignored = 0, failed = 0;
        foreach (var entry in transaction.Entry)
        {
            var criteria = entry.Request?.IfNoneExist ?? throw new InvalidOperationException("If-None-Exist がありません。");
            var value = criteria["identifier=".Length..];
            var system = value[..value.IndexOf('|', StringComparison.Ordinal)];
            var code = value[(value.IndexOf('|', StringComparison.Ordinal) + 1)..];
            var matches = store.Entry.Select(e => e.Resource).OfType<Task>().Count(t => t.Identifier.Any(i => i.System == system && i.Value == code));
            if (matches == 0)
            {
                var task = (Task)(entry.Resource ?? throw new InvalidOperationException("中身がありません。")).DeepCopy();
                task.Id = "task-new-" + created.ToString(CultureInfo.InvariantCulture);
                store.Entry.Add(new Bundle.EntryComponent { FullUrl = "http://zero-emr.invalid/fhir/Task/" + task.Id, Resource = task });
                created++;
            }
            else if (matches == 1)
            {
                ignored++;
            }
            else
            {
                failed++;
            }
        }

        return (created, ignored, failed);
    }

    private static DateOnly LocalDate(DateTimeOffset instant, TimeSpan offset) => DateOnly.FromDateTime(instant.ToOffset(offset).DateTime);

    private static string? Id(ResourceReference? reference)
    {
        var r = reference?.Reference;
        if (r is null)
        {
            return null;
        }

        var slash = r.LastIndexOf('/');
        return slash < 0 ? r : r[(slash + 1)..];
    }

    private static Guid DeterministicGuid(string text)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return new Guid(hash.AsSpan(0, 16));
    }
}
