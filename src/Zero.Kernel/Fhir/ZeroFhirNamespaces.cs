namespace Zero.Kernel.Fhir;

/// <summary>
/// 本体の識別子とコードの名前空間（docs/specs/fhir-read-api.md 6.4節、docs/specs/fhir-interchange.md 4.2）。本体の FHIR の口（FhirApi）と、本体を連携元にする診療支援層が同じ値を使う。
/// 値はすべて <see cref="ZeroFhirCanonical.Base"/> から組み立てる（#307 で正規URLを1か所にした。値〈パスの形〉は変えていない）。
/// </summary>
public static class ZeroFhirNamespaces
{
    /// <summary>Patient.identifier.system（患者番号。ADR-0022）。</summary>
    public const string PatientNumber = ZeroFhirCanonical.SidBase + "patient-number";

    /// <summary>Appointment.identifier.system（予約ID）。</summary>
    public const string Appointment = ZeroFhirCanonical.SidBase + "appointment";

    /// <summary>Encounter.identifier.system（受付ID）。</summary>
    public const string Encounter = ZeroFhirCanonical.SidBase + "encounter";

    /// <summary>ServiceRequest.identifier.system（検査の指示のID。docs/specs/missed-lab-follow-up.md 4.2）。</summary>
    public const string LabOrder = ZeroFhirCanonical.SidBase + "lab-order";

    /// <summary>DiagnosticReport.identifier.system（検査結果の報告のID。同 4.2）。</summary>
    public const string LabReport = ZeroFhirCanonical.SidBase + "lab-report";

    /// <summary>ServiceRequest.identifier.system（次回の目安のID。docs/specs/next-visit-follow-up.md 4.2）。</summary>
    public const string NextVisitGuide = ZeroFhirCanonical.SidBase + "next-visit-guide";

    /// <summary>次回の目安の ServiceRequest.category の符号の体系（HL7 v2 の予約の理由の表。本体の名前空間ではない）。符号は <see cref="FollowUpCategoryCode"/> だけを使う（同 4.2）。</summary>
    public const string AppointmentReason = "http://terminology.hl7.org/CodeSystem/v2-0276";

    /// <summary>再診（A follow up visit from a previous appointment）の符号。</summary>
    public const string FollowUpCategoryCode = "FOLLOWUP";

    /// <summary>
    /// ServiceRequest・DiagnosticReport の category の符号の体系（HL7 v2 の検査部門の表。本体の名前空間ではない）。符号は <see cref="LaboratoryCategoryCode"/> だけを使う（同 4.2）。
    /// </summary>
    public const string DiagnosticServiceSection = "http://terminology.hl7.org/CodeSystem/v2-0074";

    /// <summary>検査（Laboratory）の符号。</summary>
    public const string LaboratoryCategoryCode = "LAB";

    /// <summary>Appointment.appointmentType の符号の体系（予約の種類）。</summary>
    public const string AppointmentKind = ZeroFhirCanonical.CodeSystemBase + "appointment-kind";

    /// <summary>serviceType の符号の体系（診療科。医療機関ごとのマスタの値）。</summary>
    public const string Department = ZeroFhirCanonical.CodeSystemBase + "department";

    /// <summary>基本情報の版の種類のコード体系（独自の定義の1つ目。fhir-interchange.md 4.3）。</summary>
    public const string DemographicsChangeKind = ZeroFhirCanonical.CodeSystemBase + "demographics-change-kind";

    /// <summary>同一人物の疑いの印の拡張（独自の定義の2つ目。fhir-interchange.md 4.3）。</summary>
    public const string IdentityLinkSuspicion = ZeroFhirCanonical.StructureDefinitionBase + "identity-link-suspicion";
}
