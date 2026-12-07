namespace Zero.Kernel.Fhir;

/// <summary>
/// 本体の識別子とコードの名前空間（docs/specs/fhir-read-api.md 6.4節）。本体の FHIR の口（FhirApi）と、本体を連携元にする診療支援層が同じ値を使う。
/// <c>.invalid</c> は仮の値で、公開しない。製品の正規URLは #307 で決める。
/// </summary>
public static class ZeroFhirNamespaces
{
    /// <summary>Patient.identifier.system（患者番号。ADR-0022）。</summary>
    public const string PatientNumber = "https://zero-emr.invalid/fhir/sid/patient-number";

    /// <summary>Appointment.identifier.system（予約ID）。</summary>
    public const string Appointment = "https://zero-emr.invalid/fhir/sid/appointment";

    /// <summary>Encounter.identifier.system（受付ID）。</summary>
    public const string Encounter = "https://zero-emr.invalid/fhir/sid/encounter";

    /// <summary>Appointment.appointmentType の符号の体系（予約の種類）。</summary>
    public const string AppointmentKind = "https://zero-emr.invalid/fhir/CodeSystem/appointment-kind";

    /// <summary>serviceType の符号の体系（診療科。医療機関ごとのマスタの値）。</summary>
    public const string Department = "https://zero-emr.invalid/fhir/CodeSystem/department";
}
