using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Zero.Kernel.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using ZeroAppointmentStatus = Zero.Modules.Reception.AppointmentStatus;
using ZeroEncounterStatus = Zero.Modules.Reception.EncounterStatus;

namespace Zero.Modules.FhirApi;

/// <summary>
/// 業務の型から FHIR R4 への変換（docs/specs/fhir-read-api.md 6節。ADR-0003）。FHIR の形を内部の型にしない。
/// 出さないもの：住所・郵便番号・電話番号・死亡・同一人物の疑いの印・版の一覧（Patient）、メモ・職員が書いた理由の文・出来事の一覧・作った職員・冪等キー（Appointment）、
/// 受付の理由・来院の種類（Encounter）。Practitioner の参照は出さず、担当医は表示名だけ。
/// </summary>
internal static class FhirConversion
{
    public const string CancellationReasonSystem = "http://terminology.hl7.org/CodeSystem/appointment-cancellation-reason";
    public const string ActCodeSystem = "http://terminology.hl7.org/CodeSystem/v3-ActCode";
    public const string NameRepresentationExtension = "http://hl7.org/fhir/StructureDefinition/iso21090-EN-representation";

    private static readonly TimeSpan Japan = TimeSpan.FromHours(9);

    /// <summary>
    /// FHIR の JSON。日本語を \uXXXX に逃がさない（読み手が文字列で照らせるように。lessons「試験」の ToJsonString の項）。
    /// HTML で意味を持つ文字（&lt; &gt; &amp; など）は標準どおり逃がす。
    /// </summary>
    private static readonly JsonSerializerOptions Json = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) }.ForFhir(ModelInfo.ModelInspector);
        return options;
    }

    public static string Serialize(Resource resource) => JsonSerializer.Serialize(resource, resource.GetType(), Json);

    // ---- 6.1 患者 → Patient ----

    public static Patient ToPatient(PatientStandardIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var patient = new Patient
        {
            Id = identity.PatientId.Value.ToString(),
            Identifier = [new Identifier(ZeroFhirNamespaces.PatientNumber, identity.PatientNumber.ToString()) { Use = Identifier.IdentifierUse.Usual }],
            Active = true, // ZERO に「使われていない記録」の状態はない（統合 OQ-06 を作るときに false と link を出す）
            Name =
            [
                new HumanName { Use = HumanName.NameUse.Official, Text = identity.Name },
                new HumanName { Text = identity.NameKana, Extension = [new Extension(NameRepresentationExtension, new Code("SYL"))] },
            ],
            Gender = identity.Sex switch
            {
                Sex.Male => AdministrativeGender.Male,
                Sex.Female => AdministrativeGender.Female,
                Sex.Other => AdministrativeGender.Other,
                _ => AdministrativeGender.Unknown,
            },
            BirthDate = identity.BirthDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        patient.Meta = new Meta { VersionId = identity.Version.ToString(CultureInfo.InvariantCulture) };

        return patient;
    }

    // ---- 6.2 予約 → Appointment ----

    public static Appointment ToAppointment(AppointmentSnapshot a, IReadOnlyDictionary<StaffId, string> physicianNames)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(physicianNames);
        var start = new DateTimeOffset(a.ServiceDate.ToDateTime(a.StartTime), Japan);
        var id = a.AppointmentId.Value.ToString();
        var appointment = new Appointment
        {
            Id = id,
            Meta = new Meta
            {
                VersionId = a.LastSequence.ToString(CultureInfo.InvariantCulture),
                LastUpdated = a.LastChangedAt.ToOffset(Japan),
            },
            Identifier = [new Identifier(ZeroFhirNamespaces.Appointment, id)],
            Status = a.Status switch
            {
                // 1対1（appointments.md 6.1）。来院せずは noshow、取り消しは cancelled。混ぜない（HZ-201、#308 受入条件4）。
                ZeroAppointmentStatus.Booked => Appointment.AppointmentStatus.Booked,
                ZeroAppointmentStatus.Arrived => Appointment.AppointmentStatus.Arrived,
                ZeroAppointmentStatus.Fulfilled => Appointment.AppointmentStatus.Fulfilled,
                ZeroAppointmentStatus.NoShow => Appointment.AppointmentStatus.Noshow,
                ZeroAppointmentStatus.Cancelled => Appointment.AppointmentStatus.Cancelled,
                _ => throw new InvalidOperationException("予約の状態が一覧にありません。"),
            },
            ServiceType = [Department(a.DepartmentCode, a.DepartmentName)],
            AppointmentType = new CodeableConcept { Coding = [new Coding(ZeroFhirNamespaces.AppointmentKind, AppointmentKindCode(a.Kind))] },
            Start = start,
            End = start.AddMinutes(a.DurationMinutes),
            MinutesDuration = a.DurationMinutes,
            Created = DateTimeText(a.CreatedAt),
            Participant =
            [
                new Appointment.ParticipantComponent
                {
                    Actor = new ResourceReference("Patient/" + a.PatientId.Value),
                    Required = Appointment.ParticipantRequired.Required,
                    Status = ParticipationStatus.Accepted,
                },
            ],
        };
        if (a.Status == ZeroAppointmentStatus.Cancelled && a.CancelReasonKind is { } reason)
        {
            // 種類のコードと決まった表示だけ。職員が書いた理由の文は出さない（6.2節）。
            var (code, display) = CancelReason(reason);
            appointment.CancelationReason = new CodeableConcept { Coding = [new Coding(CancellationReasonSystem, code)], Text = display };
        }

        if (a.AttendingPhysician is { } physician && physicianNames.TryGetValue(physician, out var name))
        {
            appointment.Participant.Add(new Appointment.ParticipantComponent
            {
                Actor = new ResourceReference { Display = name },
                Status = ParticipationStatus.Accepted,
            });
        }

        return appointment;
    }

    // ---- 6.3 受付 → Encounter ----

    public static Encounter ToEncounter(EncounterSummary e, IReadOnlyDictionary<StaffId, string> physicianNames)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(physicianNames);
        var id = e.EncounterId.Value.ToString();
        var encounter = new Encounter
        {
            Id = id,
            Identifier = [new Identifier(ZeroFhirNamespaces.Encounter, id)],
            Status = e.Status switch
            {
                // 予診済みも来院済み・診察前（triaged は重症度の評価を意味するので使わない。#531、preinterview.md 6.6・16節の4）。
                ZeroEncounterStatus.Accepted or ZeroEncounterStatus.PreExamined => Encounter.EncounterStatus.Arrived,
                ZeroEncounterStatus.InExamination => Encounter.EncounterStatus.InProgress,
                // 診察が終われば受診は終わったものとし、会計は受診の状態に入れない（6.3節）。
                ZeroEncounterStatus.ExaminationFinished or ZeroEncounterStatus.AwaitingBilling or ZeroEncounterStatus.Settled => Encounter.EncounterStatus.Finished,
                // 受付の取消は受付の誤り（appointments.md 9.2）。
                ZeroEncounterStatus.Cancelled => Encounter.EncounterStatus.EnteredInError,
                _ => throw new InvalidOperationException("受付の状態が一覧にありません。"),
            },
            Class = new Coding(ActCodeSystem, "AMB"),
            Subject = new ResourceReference("Patient/" + e.PatientId.Value),
            ServiceType = Department(e.DepartmentCode, e.DepartmentName),
            Period = new Period { Start = DateTimeText(e.AcceptedAt) },
        };
        if (e.AppointmentId is { } appointment)
        {
            encounter.Appointment = [new ResourceReference("Appointment/" + appointment.Value)];
        }

        if (physicianNames.TryGetValue(e.AttendingPhysician, out var name))
        {
            encounter.Participant = [new Encounter.ParticipantComponent { Individual = new ResourceReference { Display = name } }];
        }

        return encounter;
    }

    // ---- 共通 ----

    public static Bundle SearchSet(IReadOnlyList<Resource> resources) => new()
    {
        Type = Bundle.BundleType.Searchset,
        Total = resources.Count,
        Entry = resources.Select(r => new Bundle.EntryComponent
        {
            FullUrl = $"{r.TypeName}/{r.Id}",
            Resource = r,
            Search = new Bundle.SearchComponent { Mode = Bundle.SearchEntryMode.Match },
        }).ToList(),
    };

    /// <summary>
    /// 読みの束の応答（FHIR R4 の batch-response。docs/specs/fhir-read-batch.md 5.1節）。entry の並びは要求の並びと同じ。
    /// 200 の entry は resource に、そうでない entry は response.outcome に OperationOutcome を入れる。
    /// </summary>
    public static Bundle BatchResponse(IReadOnlyList<(int Status, Resource Body)> entries) => new()
    {
        Type = Bundle.BundleType.BatchResponse,
        Entry = entries.Select(e => new Bundle.EntryComponent
        {
            Resource = e.Status == 200 ? e.Body : null,
            Response = new Bundle.ResponseComponent { Status = StatusText(e.Status), Outcome = e.Status == 200 ? null : e.Body },
        }).ToList(),
    };

    private static string StatusText(int status) => status switch
    {
        200 => "200 OK",
        400 => "400 Bad Request",
        403 => "403 Forbidden",
        404 => "404 Not Found",
        405 => "405 Method Not Allowed",
        422 => "422 Unprocessable Entity",
        _ => status.ToString(CultureInfo.InvariantCulture),
    };

    public static OperationOutcome Outcome(string issueCode, string message) => new()
    {
        Issue =
        [
            new OperationOutcome.IssueComponent
            {
                Severity = OperationOutcome.IssueSeverity.Error,
                Code = issueCode switch
                {
                    "invalid" => OperationOutcome.IssueType.Invalid,
                    "not-supported" => OperationOutcome.IssueType.NotSupported,
                    "forbidden" => OperationOutcome.IssueType.Forbidden,
                    "login" => OperationOutcome.IssueType.Login,
                    "too-costly" => OperationOutcome.IssueType.TooCostly,
                    "not-found" => OperationOutcome.IssueType.NotFound,
                    _ => OperationOutcome.IssueType.Transient,
                },
                Diagnostics = message,
            },
        ],
    };

    /// <summary>機能の宣言（5.1節の表の対話と検索の引数だけ）。</summary>
    public static CapabilityStatement Capability() => new()
    {
        Status = PublicationStatus.Active,
        Date = "2026-12-08",
        Kind = CapabilityStatementKind.Instance,
        FhirVersion = FHIRVersion.N4_0_1,
        Format = ["json"],
        Implementation = new CapabilityStatement.ImplementationComponent { Description = "ZERO 本体の標準 API の読みの基本形（同じプロセスの診療支援層向け）" },
        Rest =
        [
            new CapabilityStatement.RestComponent
            {
                Mode = CapabilityStatement.RestfulCapabilityMode.Server,
                // 読みの束（GET の entry だけ。docs/specs/fhir-read-batch.md 5.4節）。書き込みを含む束（transaction）は宣言しない。
                Interaction =
                [
                    new CapabilityStatement.SystemInteractionComponent
                    {
                        Code = CapabilityStatement.SystemRestfulInteraction.Batch,
                        Documentation = $"読みの束。entry は Patient?identifier=・Patient/<id>・Appointment?patient=・Encounter?patient= の GET だけで、1つの束に {FhirReadService.MaxBatchEntries} 個まで。超えると束全体を 422 にし、切り詰めない。",
                    },
                ],
                Resource =
                [
                    CapabilityResource("Patient", [CapabilityStatement.TypeRestfulInteraction.Read, CapabilityStatement.TypeRestfulInteraction.SearchType],
                        ("identifier", SearchParamType.Token)),
                    CapabilityResource("Appointment", [CapabilityStatement.TypeRestfulInteraction.SearchType],
                        ("patient", SearchParamType.Reference), ("date", SearchParamType.Date), ("status", SearchParamType.Token)),
                    CapabilityResource("Encounter", [CapabilityStatement.TypeRestfulInteraction.SearchType],
                        ("patient", SearchParamType.Reference), ("date", SearchParamType.Date), ("status", SearchParamType.Token)),
                ],
            },
        ],
    };

    private static CapabilityStatement.ResourceComponent CapabilityResource(
        string type, CapabilityStatement.TypeRestfulInteraction[] interactions, params (string Name, SearchParamType Type)[] searchParams) => new()
    {
        TypeElement = new Code<ResourceType>(Enum.Parse<ResourceType>(type)),
        Interaction = interactions.Select(i => new CapabilityStatement.ResourceInteractionComponent { Code = i }).ToList(),
        SearchParam = searchParams.Select(p => new CapabilityStatement.SearchParamComponent { Name = p.Name, Type = p.Type }).ToList(),
    };

    private static CodeableConcept Department(string code, string name) =>
        new() { Coding = [new Coding(ZeroFhirNamespaces.Department, code, name)] };

    private static string AppointmentKindCode(AppointmentKind kind) => kind switch
    {
        AppointmentKind.Consultation => "consultation",
        AppointmentKind.TestOnly => "test_only",
        AppointmentKind.NutritionGuidance => "nutrition_guidance",
        _ => throw new InvalidOperationException("予約の種類が一覧にありません。"),
    };

    private static (string Code, string Display) CancelReason(AppointmentCancelReasonKind kind) => kind switch
    {
        AppointmentCancelReasonKind.PatientRequest => ("pat", "患者の都合"),
        AppointmentCancelReasonKind.Clinic => ("prov", "医療機関の都合"),
        AppointmentCancelReasonKind.EnteredInError => ("oth-err", "誤って作った予約"),
        _ => ("other", "その他"),
    };

    /// <summary>日本時間（+09:00 付き）の dateTime の文字列（秒まで）。</summary>
    private static string DateTimeText(DateTimeOffset at) =>
        at.ToOffset(Japan).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
}
