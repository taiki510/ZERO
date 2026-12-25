using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Zero.Kernel.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using ZeroAppointmentStatus = Zero.Modules.Reception.AppointmentStatus;
using ZeroEncounterStatus = Zero.Modules.Reception.EncounterStatus;

namespace Zero.Modules.FhirApi;

/// <summary>
/// 業務の型から FHIR R4 への変換（docs/specs/fhir-read-api.md 6節。ADR-0003）。FHIR の形を内部の型にしない。
/// 出さないもの：住所・郵便番号・電話番号・死亡・同一人物の疑いの印・版の一覧（Patient）、メモ・職員が書いた理由の文・出来事の一覧・作った職員・冪等キー（Appointment）、
/// 受付の理由・来院の種類（Encounter）。検査の名前・符号・検体・緊急の印・指示した医師・院内か外注か（ServiceRequest）、検査の名前・値・検査会社・受付番号（DiagnosticReport）、
/// メモとその有無・期間の指定・記録した医師・記録した時刻・取り除きの理由・版の番号（次回の目安の ServiceRequest）。Practitioner の参照は出さず、担当医は表示名だけ。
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

    // ---- 検査の指示 → ServiceRequest、結果の報告の有無 → DiagnosticReport（docs/specs/missed-lab-follow-up.md 4.2節、ADR-0060） ----

    /// <summary>LOINC の「Laboratory report」。報告の種類を表す（R4 で必須の code）。どの検査かは表さない。</summary>
    private const string LaboratoryReportLoinc = "11502-2";

    /// <summary>
    /// 検査の指示。要素は 4.2節の表のものだけ（参照の表示・符号の表示の文字も付けない）。日付のない指示（次回の受診時）は occurrence を出さない。
    /// </summary>
    public static ServiceRequest ToServiceRequest(StandardLabOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        var id = order.LabOrderId.Value.ToString();
        return new ServiceRequest
        {
            Id = id,
            Identifier = [new Identifier(ZeroFhirNamespaces.LabOrder, id)],
            Status = order.Cancelled ? RequestStatus.Revoked : RequestStatus.Active,
            Intent = RequestIntent.Order,
            Category = [Laboratory()],
            Subject = new ResourceReference("Patient/" + order.PatientId.Value),
            Encounter = new ResourceReference("Encounter/" + order.EncounterId.Value),
            AuthoredOn = DateTimeText(order.FinalizedAt),
            Occurrence = order.OccurrenceDate is { } on ? new FhirDateTime(on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : null,
        };
    }

    /// <summary>
    /// 次回の目安（docs/specs/next-visit-follow-up.md 4.2節、ADR-0064）。要素は 4.2節の表のものだけ。
    /// authoredOn は基準の日（受付の診療日。記録した時刻ではない）、occurrence は目安の日で、active のときだけ出す。
    /// </summary>
    public static ServiceRequest ToFollowUpRequest(StandardNextVisitGuide guide)
    {
        ArgumentNullException.ThrowIfNull(guide);
        var id = guide.GuideId.Value.ToString();
        return new ServiceRequest
        {
            Id = id,
            Identifier = [new Identifier(ZeroFhirNamespaces.NextVisitGuide, id)],
            Status = guide.Status switch
            {
                StandardNextVisitGuideStatus.Set => RequestStatus.Active,
                StandardNextVisitGuideStatus.Withdrawn => RequestStatus.Revoked,
                StandardNextVisitGuideStatus.EnteredInError => RequestStatus.EnteredInError,
                _ => throw new InvalidOperationException("次回の目安の状態が一覧にありません。"),
            },
            Intent = RequestIntent.Plan,
            Category = [new CodeableConcept { Coding = [new Coding(ZeroFhirNamespaces.AppointmentReason, ZeroFhirNamespaces.FollowUpCategoryCode)] }],
            Subject = new ResourceReference("Patient/" + guide.PatientId.Value),
            Encounter = new ResourceReference("Encounter/" + guide.EncounterId.Value),
            AuthoredOn = guide.BaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Occurrence = guide is { Status: StandardNextVisitGuideStatus.Set, TargetDate: { } target }
                ? new FhirDateTime(target.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                : null,
        };
    }

    /// <summary>結果の報告の有無。要素は 4.2節の表のものだけ。status は final（ZERO の報告は途中かどうかを持たない）。</summary>
    public static DiagnosticReport ToDiagnosticReport(StandardLabReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var id = report.LabReportId.Value.ToString();
        var resource = new DiagnosticReport
        {
            Id = id,
            Identifier = [new Identifier(ZeroFhirNamespaces.LabReport, id)],
            Status = DiagnosticReport.DiagnosticReportStatus.Final,
            Category = [Laboratory()],
            Code = new CodeableConcept { Coding = [new Coding("http://loinc.org", LaboratoryReportLoinc)] },
            Subject = new ResourceReference("Patient/" + report.PatientId.Value),
            Effective = new FhirDateTime(report.CollectedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        };
        if (report.LabOrderId is { } order)
        {
            resource.BasedOn = [new ResourceReference("ServiceRequest/" + order.Value)];
        }

        return resource;
    }

    private static CodeableConcept Laboratory() =>
        new() { Coding = [new Coding(ZeroFhirNamespaces.DiagnosticServiceSection, ZeroFhirNamespaces.LaboratoryCategoryCode)] };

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

    /// <summary>件数だけの検索の応答（FHIR R4 の _summary=count。ADR-0062）。entry も link も出さない（link には検索の値が入るため）。</summary>
    public static Bundle CountOnly(int total) => new() { Type = Bundle.BundleType.Searchset, Total = total };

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
        Date = "2026-12-25",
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
                        Documentation = $"読みの束。entry は Patient?identifier=・Patient/<id>・Appointment?patient=・Encounter?patient=・ServiceRequest?patient=&category=・DiagnosticReport?patient=&category= の GET だけで、1つの束に {FhirReadService.MaxBatchEntries} 個まで。超えると束全体を 422 にし、切り詰めない。",
                    },
                ],
                Resource =
                [
                    CapabilityResource("Patient", [CapabilityStatement.TypeRestfulInteraction.Read, CapabilityStatement.TypeRestfulInteraction.SearchType],
                        ("identifier", SearchParamType.Token), ("phonetic", SearchParamType.String), ("birthdate", SearchParamType.Date)),
                    CapabilityResource("Appointment", [CapabilityStatement.TypeRestfulInteraction.SearchType],
                        ("patient", SearchParamType.Reference), ("date", SearchParamType.Date), ("status", SearchParamType.Token)),
                    CapabilityResource("Encounter", [CapabilityStatement.TypeRestfulInteraction.SearchType],
                        ("patient", SearchParamType.Reference), ("date", SearchParamType.Date), ("status", SearchParamType.Token)),
                    CapabilityResource("ServiceRequest", [CapabilityStatement.TypeRestfulInteraction.SearchType],
                        ("patient", SearchParamType.Reference), ("category", SearchParamType.Token), ("authored", SearchParamType.Date), ("occurrence", SearchParamType.Date)),
                    CapabilityResource("DiagnosticReport", [CapabilityStatement.TypeRestfulInteraction.SearchType],
                        ("patient", SearchParamType.Reference), ("category", SearchParamType.Token), ("date", SearchParamType.Date)),
                ],
            },
        ],
    };

    private const string PatientCountDocumentation =
        "件数だけの検索（_summary=count が必須。患者の一覧は返さない）。phonetic は読みの全体が空白を除いて同じ、birthdate は日付だけ。両方を渡すと両方に当たる数。identifier とは組み合わせられず、束の entry にもできない。";

    private const string ServiceRequestCategoryDocumentation =
        "必須でちょうど1つ。検査の指示（v2-0074 の LAB）か、次回の目安（v2-0276 の FOLLOWUP）。互いの検索には混ざらない。FOLLOWUP では authored（目安を記録した受診の日）の下限だけを受け、occurrence と authored の上限は 400。";

    private static CapabilityStatement.ResourceComponent CapabilityResource(
        string type, CapabilityStatement.TypeRestfulInteraction[] interactions, params (string Name, SearchParamType Type)[] searchParams) => new()
    {
        TypeElement = new Code<ResourceType>(Enum.Parse<ResourceType>(type)),
        Interaction = interactions.Select(i => new CapabilityStatement.ResourceInteractionComponent { Code = i }).ToList(),
        SearchParam = searchParams.Select(p => new CapabilityStatement.SearchParamComponent
        {
            Name = p.Name,
            Type = p.Type,
            Documentation = p.Name switch
            {
                "phonetic" or "birthdate" => PatientCountDocumentation,
                "category" when type == "ServiceRequest" => ServiceRequestCategoryDocumentation,
                _ => null,
            },
        }).ToList(),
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
