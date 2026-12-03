using System.Globalization;
using Hl7.Fhir.Model;
using Task = Hl7.Fhir.Model.Task;

namespace Zero.Experiments.E2;

/// <summary>受診予定日の表し方。</summary>
internal enum ScheduleForm
{
    /// <summary>A：FHIR 本体の Appointment（JP Core 1.2.0 にプロファイルなし）。受診は JP_Encounter で、Encounter.appointment で予定を参照する。</summary>
    Appointment,

    /// <summary>B：JP Core 1.2.0 にある JP_Encounter だけで表す。予定は status=planned の Encounter、来た予定はその Encounter が finished になる。</summary>
    PlannedEncounter,
}

/// <summary>
/// 架空の集団を FHIR R4（JP Core 1.2.0 の形）の Bundle（collection）に書き出す。抽出のプログラムは、この Bundle を JSON にしたものだけを読む。
/// JP Core にプロファイルがあるもの（Patient・Practitioner・Encounter）は JP Core のプロファイルを名乗り、ないもの（Appointment・EpisodeOfCare・Task）は FHIR 本体の定義で書く。
/// </summary>
internal static class FhirExport
{
    public const string JpPatient = "http://jpfhir.jp/fhir/core/StructureDefinition/JP_Patient";
    public const string JpPractitioner = "http://jpfhir.jp/fhir/core/StructureDefinition/JP_Practitioner";
    public const string JpEncounter = "http://jpfhir.jp/fhir/core/StructureDefinition/JP_Encounter";
    public const string NameRepresentation = "http://hl7.org/fhir/StructureDefinition/iso21090-EN-representation";
    public const string EpisodeTypeSystem = "http://terminology.hl7.org/CodeSystem/episodeofcare-type";
    public const string EncounterClassSystem = "http://terminology.hl7.org/CodeSystem/v3-ActCode";
    public const string TaskCodeSystem = "https://zero-emr.invalid/fhir/CodeSystem/population-task-code";
    public const string TaskCode = "missed-visit-follow-up";
    public const string TaskIdentifierSystem = "https://zero-emr.invalid/fhir/NamingSystem/population-task-for-schedule";
    private const string BaseUrl = "http://zero-emr.invalid/fhir/";

    public static string PatientIdentifierSystem => "urn:oid:1.2.392.100495.20.3.51.1" + FictionalPopulation.InstitutionCode10;

    public static DateTimeOffset LocalDateTime(DateOnly referenceDate, TimeSpan offset, int day, int hour, int minute) =>
        new(referenceDate.AddDays(day).ToDateTime(new TimeOnly(hour, minute)), offset);

    public static Bundle Export(IReadOnlyList<PatientSpec> patients, IReadOnlyList<StaffSpec> staff, ScheduleForm form, DateOnly referenceDate, TimeSpan offset)
    {
        var bundle = new Bundle { Type = Bundle.BundleType.Collection, Id = "e2-population-" + (form == ScheduleForm.Appointment ? "a" : "b") };
        void Add(Resource r) => bundle.Entry.Add(new Bundle.EntryComponent { FullUrl = BaseUrl + r.TypeName + "/" + r.Id, Resource = r });

        foreach (var s in staff)
        {
            var p = new Practitioner { Id = s.Id, Meta = new Meta { Profile = [JpPractitioner] }, Active = s.Active };
            p.Name.Add(Name(s.Name, "IDE"));
            p.Name.Add(Name(s.Kana, "SYL"));
            Add(p);
        }

        var number = 1000;
        foreach (var spec in patients)
        {
            number++;
            Add(ToPatient(spec, number));
            if (spec.Episode is { } episodeStatus)
            {
                var episode = new EpisodeOfCare
                {
                    Id = "eoc-" + spec.Id,
                    Status = episodeStatus,
                    Patient = new ResourceReference("Patient/" + spec.Id),
                    Period = new Period { StartElement = new FhirDateTime(LocalDateTime(referenceDate, offset, -400, 9, 0)) },
                };
                episode.Type.Add(new CodeableConcept(EpisodeTypeSystem, "diab", "Post coordinated diabetes program"));
                if (spec.CareManager is not null)
                {
                    episode.CareManager = new ResourceReference("Practitioner/" + spec.CareManager);
                }

                Add(episode);
            }

            for (var i = 0; i < spec.Schedules.Count; i++)
            {
                var sched = spec.Schedules[i];
                var linked = spec.Visits.FirstOrDefault(v => v.LinkedSchedule == i);
                if (form == ScheduleForm.Appointment)
                {
                    Add(ToAppointment(spec, i, sched, referenceDate, offset));
                }
                else if (sched.State != ScheduleState.Fulfilled)
                {
                    // B：来なかった予定は planned のまま、取り消し・来院せずは cancelled（Encounter.status に noshow はない）。
                    var status = sched.State == ScheduleState.Booked ? Encounter.EncounterStatus.Planned : Encounter.EncounterStatus.Cancelled;
                    Add(ToEncounter(spec.Id, ScheduleId(spec.Id, i), status, "AMB", LocalDateTime(referenceDate, offset, sched.Day, sched.Hour, sched.Minute), null));
                }
                else if (linked is null)
                {
                    // B：fulfilled の予定は、その Encounter が finished になったものとして書く（A では受診の記録がない食い違いの場合）。
                    Add(ToEncounter(spec.Id, ScheduleId(spec.Id, i), Encounter.EncounterStatus.Finished, "AMB", LocalDateTime(referenceDate, offset, sched.Day, sched.Hour, sched.Minute), null));
                }
            }

            for (var v = 0; v < spec.Visits.Count; v++)
            {
                var visit = spec.Visits[v];
                var start = LocalDateTime(referenceDate, offset, visit.Day, 10, 5);
                if (form == ScheduleForm.Appointment)
                {
                    var link = visit.LinkedSchedule is { } li ? "Appointment/" + ScheduleId(spec.Id, li) : null;
                    Add(ToEncounter(spec.Id, "enc-" + spec.Id + "-" + v.ToString(CultureInfo.InvariantCulture), visit.Status, visit.Class, start, link));
                }
                else
                {
                    // B：予定を果たした受診は、予定の Encounter そのもの（同じID）が finished になったものとして書く。
                    var id = visit.LinkedSchedule is { } li ? ScheduleId(spec.Id, li) : "enc-" + spec.Id + "-" + v.ToString(CultureInfo.InvariantCulture);
                    Add(ToEncounter(spec.Id, id, visit.Status, visit.Class, start, null));
                }
            }

            if (spec.ExistingTaskStatus is { } existingStatus)
            {
                var latest = spec.Schedules.Count - 1;
                var focus = (form == ScheduleForm.Appointment ? "Appointment/" : "Encounter/") + ScheduleId(spec.Id, latest);
                var task = NewTask(spec.Id, focus, FictionalPopulation.NurseB, LocalDateTime(referenceDate, offset, -7, 9, 0), 14);
                task.Id = "task-" + spec.Id + "-earlier";
                task.Status = existingStatus;
                Add(task);
            }
        }

        return bundle;
    }

    public static string ScheduleId(string patientId, int index) => "sched-" + patientId + "-" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>割当の作業。Task.identifier は予定ごとに1つの値にし、条件付きの作成（If-None-Exist）で二重に作らない。</summary>
    public static Task NewTask(string patientId, string focusReference, string owner, DateTimeOffset authoredOn, int overdueDays)
    {
        var task = new Task
        {
            Status = Task.TaskStatus.Requested,
            Intent = Task.TaskIntent.Order,
            Code = new CodeableConcept(TaskCodeSystem, TaskCode, "受診予定日を過ぎても受診のない患者への対応"),
            Focus = new ResourceReference(focusReference),
            For = new ResourceReference("Patient/" + patientId),
            Owner = new ResourceReference("Practitioner/" + owner),
            AuthoredOnElement = new FhirDateTime(authoredOn),
        };
        task.Identifier.Add(new Identifier(TaskIdentifierSystem, focusReference));
        task.ReasonCode = new CodeableConcept { Text = string.Create(CultureInfo.InvariantCulture, $"受診予定日から{overdueDays}日を超えて受診の記録がない（設定の値）") };
        return task;
    }

    private static Patient ToPatient(PatientSpec spec, int number)
    {
        var p = new Patient
        {
            Id = spec.Id,
            Meta = new Meta { Profile = [JpPatient] },
            Gender = number % 2 == 0 ? AdministrativeGender.Female : AdministrativeGender.Male,
            BirthDate = (1940 + (number % 40)).ToString(CultureInfo.InvariantCulture) + "-04-01",
        };
        p.Identifier.Add(new Identifier(PatientIdentifierSystem, number.ToString(CultureInfo.InvariantCulture)));
        var label = spec.Id[3..];
        p.Name.Add(Name("架空　患者" + label, "IDE"));
        p.Name.Add(Name("カクウ　カンジャ" + label, "SYL"));
        if (spec.Inactive)
        {
            p.Active = false;
        }

        if (spec.Deceased)
        {
            p.Deceased = new FhirBoolean(true);
        }

        return p;
    }

    private static Appointment ToAppointment(PatientSpec spec, int index, ScheduleSpec sched, DateOnly referenceDate, TimeSpan offset)
    {
        var start = LocalDateTime(referenceDate, offset, sched.Day, sched.Hour, sched.Minute);
        var a = new Appointment
        {
            Id = ScheduleId(spec.Id, index),
            Status = sched.State switch
            {
                ScheduleState.Booked => Appointment.AppointmentStatus.Booked,
                ScheduleState.Noshow => Appointment.AppointmentStatus.Noshow,
                ScheduleState.Cancelled => Appointment.AppointmentStatus.Cancelled,
                _ => Appointment.AppointmentStatus.Fulfilled,
            },
            Start = start,
            End = start.AddMinutes(15),
        };
        a.Participant.Add(new Appointment.ParticipantComponent
        {
            Actor = new ResourceReference("Patient/" + spec.Id),
            Status = ParticipationStatus.Accepted,
        });
        a.Participant.Add(new Appointment.ParticipantComponent
        {
            Actor = new ResourceReference("Practitioner/" + FictionalPopulation.Doctor),
            Status = ParticipationStatus.Accepted,
        });
        return a;
    }

    private static Encounter ToEncounter(string patientId, string id, Encounter.EncounterStatus status, string cls, DateTimeOffset start, string? appointment)
    {
        var e = new Encounter
        {
            Id = id,
            Meta = new Meta { Profile = [JpEncounter] },
            Status = status,
            Class = new Coding(EncounterClassSystem, cls),
            Subject = new ResourceReference("Patient/" + patientId),
            Period = new Period { StartElement = new FhirDateTime(start) },
        };
        if (status == Encounter.EncounterStatus.Finished)
        {
            e.Period.EndElement = new FhirDateTime(start.AddMinutes(10));
        }

        if (appointment is not null)
        {
            e.Appointment.Add(new ResourceReference(appointment));
        }

        return e;
    }

    private static HumanName Name(string text, string representation)
    {
        var name = new HumanName { Use = HumanName.NameUse.Usual, Text = text };
        name.Extension.Add(new Extension(NameRepresentation, new Code(representation)));
        return name;
    }
}
