using System.Globalization;
using Hl7.Fhir.Model;
using Zero.CareSupport.Core;

namespace Zero.CareSupport.Fhir;

/// <summary>
/// FHIR R4 のリソースを、Core に渡す事務的な事実に変える（docs/specs/care-followup.md 4.2節）。日時は日本時間の日付に直してから渡す（E2 の S20）。
/// 予定・受診の参照は、業務上の識別子の値があればそれ、なければ「id:」を頭に付けた論理ID。形が崩れたリソースは、その患者の記録の形の崩れ（<see cref="ClinicalSourceRecordMalformedException"/>）として扱う（連携元そのものの失敗にしない。6.1 の3）。
/// </summary>
public static class FhirFacts
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    /// <summary>日本時間の日付。</summary>
    public static DateOnly JapanDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Tokyo).DateTime);

    /// <summary>患者の業務上の識別子が鍵と一致するか。</summary>
    public static bool HasIdentifier(Patient patient, SourcePatientKey key)
    {
        ArgumentNullException.ThrowIfNull(patient);
        return patient.Identifier.Any(i => string.Equals(i.System, key.System, StringComparison.Ordinal) && string.Equals(i.Value, key.Value, StringComparison.Ordinal));
    }

    /// <summary>患者の記録を、表示と事実に変える。</summary>
    public static SourcePatientRecord ToRecord(Patient patient, SourcePatientKey key)
    {
        ArgumentNullException.ThrowIfNull(patient);
        if (string.IsNullOrEmpty(patient.Id))
        {
            throw new ClinicalSourceRecordMalformedException("連携元の患者に論理IDがありません。");
        }

        var deceased = patient.Deceased switch
        {
            FhirBoolean flag => flag.Value == true,
            FhirDateTime => true,
            _ => false,
        };
        DateOnly? birth = DateOnly.TryParseExact(patient.BirthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
        var name = patient.Name.FirstOrDefault(n => n.Extension.Count == 0)?.Text ?? patient.Name.FirstOrDefault()?.Text;
        var kana = patient.Name.FirstOrDefault(n => n.Extension.Any(e => e.Value is Code { Value: "SYL" }))?.Text;
        var phone = patient.Telecom.FirstOrDefault(t => t.System == ContactPoint.ContactPointSystem.Phone)?.Value;
        var display = new SourcePatientDisplay(name, kana, birth, patient.Gender?.ToString().ToLowerInvariant(), key.Value, phone);
        return new SourcePatientRecord(new SourcePatientHandle(patient.Id), display, new PatientFacts(patient.Active ?? true, deceased));
    }

    /// <summary>予定の事実。開始のない予定（日付で判定できない）は null。</summary>
    public static AppointmentFact? ToFact(Appointment appointment)
    {
        ArgumentNullException.ThrowIfNull(appointment);
        if (appointment.Start is not { } start || appointment.Status is not { } status)
        {
            return null;
        }

        var state = status switch
        {
            Appointment.AppointmentStatus.Proposed => AppointmentState.Proposed,
            Appointment.AppointmentStatus.Pending => AppointmentState.Pending,
            Appointment.AppointmentStatus.Booked => AppointmentState.Booked,
            Appointment.AppointmentStatus.Arrived => AppointmentState.Arrived,
            Appointment.AppointmentStatus.Fulfilled => AppointmentState.Fulfilled,
            Appointment.AppointmentStatus.Cancelled => AppointmentState.Cancelled,
            Appointment.AppointmentStatus.Noshow => AppointmentState.NoShow,
            Appointment.AppointmentStatus.EnteredInError => AppointmentState.EnteredInError,
            Appointment.AppointmentStatus.CheckedIn => AppointmentState.CheckedIn,
            Appointment.AppointmentStatus.Waitlist => AppointmentState.Waitlist,
            _ => throw new ClinicalSourceRecordMalformedException("連携元の予定の状態が読めません。"),
        };
        return new AppointmentFact(RefOf(appointment.Identifier, appointment.Id), appointment.Id ?? string.Empty, state, JapanDate(start), start, appointment.CancelationReason?.Text);
    }

    /// <summary>受診の事実。開始のない受診（日付で判定できない）は null。</summary>
    public static EncounterFact? ToFact(Encounter encounter)
    {
        ArgumentNullException.ThrowIfNull(encounter);
        if (encounter.Period?.StartElement?.ToDateTimeOffset(TimeSpan.FromHours(9)) is not { } start || encounter.Status is not { } status)
        {
            return null;
        }

        var state = status switch
        {
            Encounter.EncounterStatus.Planned => EncounterState.Planned,
            Encounter.EncounterStatus.Arrived => EncounterState.Arrived,
            Encounter.EncounterStatus.Triaged => EncounterState.Triaged,
            Encounter.EncounterStatus.InProgress => EncounterState.InProgress,
            Encounter.EncounterStatus.Onleave => EncounterState.OnLeave,
            Encounter.EncounterStatus.Finished => EncounterState.Finished,
            Encounter.EncounterStatus.Cancelled => EncounterState.Cancelled,
            Encounter.EncounterStatus.EnteredInError => EncounterState.EnteredInError,
            _ => EncounterState.Unknown,
        };
        var appointments = encounter.Appointment
            .Select(r => r.Reference)
            .Where(r => r is not null && r.StartsWith("Appointment/", StringComparison.Ordinal))
            .Select(r => r!["Appointment/".Length..])
            .ToList();
        return new EncounterFact(RefOf(encounter.Identifier, encounter.Id), state, encounter.Class?.Code, JapanDate(start), start, appointments);
    }

    private static SourceRef RefOf(List<Identifier> identifiers, string? id)
    {
        var value = identifiers.FirstOrDefault(i => !string.IsNullOrEmpty(i.Value))?.Value ?? (string.IsNullOrEmpty(id) ? null : "id:" + id);
        return SourceRef.TryCreate(value, out var sourceRef)
            ? sourceRef
            : throw new ClinicalSourceRecordMalformedException("連携元の予定・受診の参照の形が正しくありません。");
    }
}
