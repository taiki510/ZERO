using System.Globalization;
using Hl7.Fhir.Model;
using Zero.CareSupport.Core;
using Zero.Kernel.Fhir;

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

    /// <summary>患者の読み（カナ）。</summary>
    public static string? KanaOf(Patient patient)
    {
        ArgumentNullException.ThrowIfNull(patient);
        return patient.Name.FirstOrDefault(n => n.Extension.Any(e => e.Value is Code { Value: "SYL" }))?.Text;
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
        var kana = KanaOf(patient);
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
        return new EncounterFact(RefOf(encounter.Identifier, encounter.Id), state, encounter.Class?.Code, JapanDate(start), start, appointments) { SourceId = encounter.Id };
    }

    /// <summary>
    /// 検査の指示の事実（docs/specs/missed-lab-follow-up.md 4.4）。active だけが生きていて、ほかの状態は「指示が終わった」。
    /// occurrence[x] が日時以外の形・日が分からない精度なら、いつの検査か決められないので、その患者の記録の形の崩れとする。
    /// </summary>
    public static LabOrderFact ToFact(ServiceRequest order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.Status is not { } status || order.AuthoredOnElement is not { } authored)
        {
            throw new ClinicalSourceRecordMalformedException("連携元の検査の指示に、状態か確定した日時がありません。");
        }

        DateOnly? occurrence = order.Occurrence switch
        {
            null => null,
            FhirDateTime at => DayOf(at),
            _ => throw new ClinicalSourceRecordMalformedException("連携元の検査の指示の日付が、日時の形ではありません。"),
        };
        var encounter = order.Encounter?.Reference is { } reference && reference.StartsWith("Encounter/", StringComparison.Ordinal) ? reference["Encounter/".Length..] : null;
        return new LabOrderFact(
            RefOf(order.Identifier, order.Id).Value, status == RequestStatus.Active ? LabOrderState.Active : LabOrderState.Ended, DayOf(authored), encounter, occurrence);
    }

    /// <summary>
    /// 1人の患者の次回の目安の事実（docs/specs/next-visit-follow-up.md 4.5節の読み替え）。基準の日が <paramref name="since"/> 以後のものを、参照の順で返す。
    /// 知らない状態・active なのに目安の日がない・基準の日がない・論理IDがない・違う目安が同じ参照を持つ、は、その患者の記録の形の崩れとする（「目安なし」と読むと、過ぎた患者を黙って落とす）。
    /// </summary>
    public static IReadOnlyList<NextVisitGuideFact> ToNextVisitGuides(IEnumerable<ServiceRequest> guides, DateOnly since)
    {
        ArgumentNullException.ThrowIfNull(guides);
        var facts = guides.Select(ToNextVisitGuide).Where(g => g.BaseDate >= since).OrderBy(g => g.Ref.Value, StringComparer.Ordinal).ToList();
        return facts.Select(g => g.Ref).Distinct().Count() == facts.Count
            ? facts
            : throw new ClinicalSourceRecordMalformedException("連携元の違う次回の目安が、同じ参照を持っています。");
    }

    private static NextVisitGuideFact ToNextVisitGuide(ServiceRequest guide)
    {
        if (string.IsNullOrEmpty(guide.Id) || guide.AuthoredOnElement is not { } authored)
        {
            throw new ClinicalSourceRecordMalformedException("連携元の次回の目安に、論理IDか基準の日がありません。");
        }

        var state = guide.Status switch
        {
            RequestStatus.Active => NextVisitGuideState.Set,
            RequestStatus.Revoked or RequestStatus.Completed => NextVisitGuideState.Withdrawn,
            RequestStatus.EnteredInError => NextVisitGuideState.EnteredInError,
            _ => throw new ClinicalSourceRecordMalformedException("連携元の次回の目安の状態が読めません。"),
        };
        DateOnly? target = (state, guide.Occurrence) switch
        {
            (NextVisitGuideState.Set, FhirDateTime at) => DayOf(at),
            (NextVisitGuideState.Set, _) => throw new ClinicalSourceRecordMalformedException("連携元の次回の目安に、目安の日がありません。"),
            _ => null,
        };
        return new NextVisitGuideFact(RefOf(guide.Identifier, guide.Id), state, DayOf(authored), target);
    }

    /// <summary>この category を持つか（同じ ServiceRequest で、検査の指示と次回の目安を見分ける）。</summary>
    public static bool HasCategory(ServiceRequest request, string system, string code)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Category.Any(c => c.Coding.Any(x => string.Equals(x.System, system, StringComparison.Ordinal) && string.Equals(x.Code, code, StringComparison.Ordinal)));
    }

    /// <summary>
    /// 届いたものがすべて次回の目安（category が FOLLOWUP で intent が plan）でなければ、連携元が読めない（next-visit-follow-up.md 4.5節の種類の照らし。検査の指示を目安と読み違えない）。
    /// </summary>
    public static void EnsureNextVisitGuides(IEnumerable<ServiceRequest> guides)
    {
        ArgumentNullException.ThrowIfNull(guides);
        if (guides.Any(g => g.Intent != RequestIntent.Plan || !HasCategory(g, ZeroFhirNamespaces.AppointmentReason, ZeroFhirNamespaces.FollowUpCategoryCode)))
        {
            throw new ClinicalSourceUnavailableException("連携元の次回の目安の検索の結果に、次回の目安でないものがあります。");
        }
    }

    /// <summary>
    /// 検査の結果の報告の事実（4.4）。結果のない状態（registered・cancelled・entered-in-error・unknown）の報告は空。
    /// 結び付いた指示ごとに1つ。指示への結び付けがなければ、指示の参照が null の事実を1つ。
    /// </summary>
    /// <param name="report">報告。</param>
    /// <param name="refOfOrder">指示の論理IDから参照を引く（読めた指示にないものは「id:」付きの論理IDにする）。</param>
    public static IReadOnlyList<LabReportFact> ToFacts(DiagnosticReport report, Func<string, string> refOfOrder)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(refOfOrder);
        switch (report.Status)
        {
            case DiagnosticReport.DiagnosticReportStatus.Partial:
            case DiagnosticReport.DiagnosticReportStatus.Preliminary:
            case DiagnosticReport.DiagnosticReportStatus.Final:
            case DiagnosticReport.DiagnosticReportStatus.Amended:
            case DiagnosticReport.DiagnosticReportStatus.Corrected:
            case DiagnosticReport.DiagnosticReportStatus.Appended:
                break;
            case null:
                throw new ClinicalSourceRecordMalformedException("連携元の検査の報告に状態がありません。");
            default:
                return [];
        }

        var collected = report.Effective switch
        {
            FhirDateTime at => DayOf(at),
            Period { StartElement: { } start } => DayOf(start),
            _ => throw new ClinicalSourceRecordMalformedException("連携元の検査の報告に、採取した日がありません。"),
        };
        var orders = report.BasedOn.Select(b => OrderIdOf(b.Reference)).OfType<string>().Select(refOfOrder).Distinct(StringComparer.Ordinal).ToList();
        return orders.Count == 0 ? [new LabReportFact(null, collected)] : orders.Select(o => new LabReportFact(o, collected)).ToList();
    }

    /// <summary>
    /// 報告の basedOn が指す指示の論理ID。指示でないもの（治療計画など。R4 の basedOn が指せるほかの種類）を指していれば null。
    /// 読めるのは「種類/論理ID」の形だけ。ほかの形（空、https:// や urn:uuid: の絶対参照、版つき、知らない種類）は、どの指示の結果か分からないので、
    /// その患者の記録の形の崩れとする。「指示なし」と読むと、結果のある指示を「結果なし」と拾う（HZ-223）。
    /// </summary>
    private static string? OrderIdOf(string? reference)
    {
        var parts = reference?.Split('/');
        if (parts is not [var type, var id] || id.Length is 0 or > 64 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.'))
        {
            throw new ClinicalSourceRecordMalformedException("連携元の検査の報告が、どの指示の結果か読めません。");
        }

        return type switch
        {
            "ServiceRequest" => id,
            "CarePlan" or "ImmunizationRecommendation" or "MedicationRequest" or "NutritionOrder" => null,
            _ => throw new ClinicalSourceRecordMalformedException("連携元の検査の報告が、どの指示の結果か読めません。"),
        };
    }

    /// <summary>FHIR の dateTime の、日本時間の日付。日まで書かれていない（年・年月だけの）値は読めない。</summary>
    private static DateOnly DayOf(FhirDateTime at)
    {
        if (DateOnly.TryParseExact(at.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return day;
        }

        return at.Value is { Length: > 10 } && at.TryToDateTimeOffset(TimeSpan.FromHours(9), out var time)
            ? JapanDate(time)
            : throw new ClinicalSourceRecordMalformedException("連携元の検査の記録か次回の目安の日付が読めません。");
    }

    private static SourceRef RefOf(List<Identifier> identifiers, string? id)
    {
        var value = identifiers.FirstOrDefault(i => !string.IsNullOrEmpty(i.Value))?.Value ?? (string.IsNullOrEmpty(id) ? null : "id:" + id);
        return SourceRef.TryCreate(value, out var sourceRef)
            ? sourceRef
            : throw new ClinicalSourceRecordMalformedException("連携元の予定・受診・検査・次回の目安の参照の形が正しくありません。");
    }
}
