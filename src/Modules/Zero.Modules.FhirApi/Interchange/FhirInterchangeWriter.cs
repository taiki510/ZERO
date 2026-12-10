using System.Globalization;
using System.Text;
using System.Text.Json;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Zero.Kernel.Fhir;
using Zero.Modules.Patients;
using Zero.Modules.Records;
using C = Zero.Modules.FhirApi.Interchange.FhirInterchangeConstants;

namespace Zero.Modules.FhirApi.Interchange;

/// <summary>JP-CLINS 向けの患者（5.5）の結果。書き出せないときは <see cref="Patient"/> が null で、<see cref="Problem"/> に理由の符号（値は入れない）。</summary>
internal sealed record JpClinsPatientResult(Patient? Patient, string? Problem);

/// <summary>
/// ZERO の患者・確定した記録 → FHIR R4 / JP Core 1.2.0 の変換（#307、docs/specs/fhir-interchange.md 5節、ADR-0040）。
/// 患者ごとに1つの Bundle（collection）を作る。entry の並びは「Patient（版 k）→ その版の Provenance」を版の昇順に、続けて記録ごとに
/// 「DocumentReference（版 k）→ その版の Provenance」を版の昇順に、取消した記録はその後に取消の Provenance（5.1）。
/// 取消した記録は S/O/A/P の本文（添付の data）を出さない（3.5 の甲2。HZ-311）。読み直しは <see cref="FhirInterchangeReader"/>。
/// </summary>
internal static class FhirInterchangeWriter
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    }.ForFhir(ModelInfo.ModelInspector);

    /// <summary>リソースを JSON にする（日本語はそのまま。ファイルに書く形）。</summary>
    public static string Serialize(Resource resource) => JsonSerializer.Serialize(resource, Json);

    /// <summary>
    /// 患者1人の Bundle を作る。<paramref name="records"/> はその患者の記録だけ（別の患者の記録があれば例外）。
    /// 記録は作成の順（同じ時刻なら記録IDの文字の順＝DB の uuid の順）に並べ直す。
    /// </summary>
    public static Bundle ToBundle(PatientInterchangeSnapshot patient, IReadOnlyList<RecordInterchangeSnapshot> records, DateTimeOffset timestamp)
    {
        ArgumentNullException.ThrowIfNull(patient);
        ArgumentNullException.ThrowIfNull(records);
        if (patient.Versions.Count == 0)
        {
            throw new ArgumentException("患者の版がありません。", nameof(patient));
        }

        if (records.Any(r => r.PatientId != patient.PatientId))
        {
            throw new ArgumentException("別の患者の記録が混ざっています。", nameof(records));
        }

        var bundle = new Bundle { Type = Bundle.BundleType.Collection, Timestamp = timestamp };
        var patientId = Id(patient.PatientId.Value);
        var current = patient.Versions[^1].Version;
        foreach (var version in patient.Versions)
        {
            var resource = ToPatient(patient, version, C.JpPatientProfile, halfWidthSpaces: false);
            if (version.Version == current)
            {
                foreach (var link in patient.Links)
                {
                    resource.Extension.Add(ToSuspicion(link));
                }
            }

            Add(bundle, resource, C.PatientUrl(patientId));
            Add(bundle, ToProvenance(patientId, version), C.FullUrl("Provenance", Id(version.VersionRowId)));
        }

        foreach (var record in records.OrderBy(r => r.CreatedAt).ThenBy(r => Id(r.RecordId.Value), StringComparer.Ordinal))
        {
            var recordId = Id(record.RecordId.Value);
            var last = record.Versions.Count == 0 ? 0 : record.Versions[^1].VersionNumber;
            foreach (var version in record.Versions)
            {
                Add(bundle, ToDocumentReference(record, version, last), C.FullUrl("DocumentReference", recordId));
                Add(bundle, ToRecordProvenance(record, version), C.FullUrl("Provenance", Id(C.RecordVersionProvenanceId(record.RecordId.Value, version.VersionNumber))));
            }

            if (record.Voiding is { } voiding)
            {
                Add(bundle, ToVoidingProvenance(record, voiding), C.FullUrl("Provenance", Id(C.RecordVoidingProvenanceId(record.RecordId.Value))));
            }
        }

        return bundle;
    }

    /// <summary>
    /// JP-CLINS 向けの患者（5.5。#73 が呼ぶ）。今の版の Patient だけを、氏名・カナの語の間の全角空白を半角空白にして出す。
    /// 過去の版・Provenance・独自の拡張（相手の患者IDを含む）は出さない。姓・名の分け目のない患者は書き出さずに <c>name-parts-missing</c> を返す
    /// （推し量って分けない。ADR-0029 の決定3）。
    /// </summary>
    public static JpClinsPatientResult ToJpClinsPatient(PatientInterchangeSnapshot patient)
    {
        ArgumentNullException.ThrowIfNull(patient);
        var current = patient.Versions[^1];
        if (current.NameParts is not { } name || current.NameKanaParts is not { } kana || !name.Matches(current.Name) || !kana.Matches(current.NameKana))
        {
            return new JpClinsPatientResult(null, C.NamePartsMissing);
        }

        return new JpClinsPatientResult(ToPatient(patient, current, C.JpPatientEcsProfile, halfWidthSpaces: true), null);
    }

    private static void Add(Bundle bundle, Resource resource, string fullUrl) =>
        bundle.Entry.Add(new Bundle.EntryComponent { FullUrl = fullUrl, Resource = resource });

    private static string Id(Guid value) => value.ToString("D", CultureInfo.InvariantCulture);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static ResourceReference Practitioner(Kernel.Identifiers.StaffId staff) => new("Practitioner/" + Id(staff.Value));

    // ---- 患者（5.1） ----

    private static Patient ToPatient(PatientInterchangeSnapshot patient, DemographicsVersionSnapshot v, string profile, bool halfWidthSpaces)
    {
        var resource = new Patient
        {
            Id = Id(patient.PatientId.Value),
            Meta = new Meta { Profile = [profile], VersionId = Number(v.Version), LastUpdated = v.RecordedAt },
            Identifier = [new Identifier(ZeroFhirNamespaces.PatientNumber, patient.PatientNumber.ToString()) { Use = Identifier.IdentifierUse.Usual }],
            Name = [ToName("IDE", v.Name, v.NameParts, halfWidthSpaces), ToName("SYL", v.NameKana, v.NameKanaParts, halfWidthSpaces)],
            Gender = v.Sex switch
            {
                Sex.Male => AdministrativeGender.Male,
                Sex.Female => AdministrativeGender.Female,
                Sex.Other => AdministrativeGender.Other,
                Sex.Unknown => AdministrativeGender.Unknown,
                _ => throw new ArgumentOutOfRangeException(nameof(v), "性別の値が一覧にありません。"),
            },
            BirthDate = v.BirthDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };

        if (v.PostalCode7 is not null || v.Address is not null)
        {
            // JP Core の説明文の形「3桁-4桁」（検証では見つからないので変換で固定する。E1 2.5）。
            resource.Address.Add(new Address { PostalCode = v.PostalCode7 is { } p ? p[..3] + "-" + p[3..] : null, Text = v.Address });
        }

        if (v.Phone is not null)
        {
            resource.Telecom.Add(new ContactPoint(ContactPoint.ContactPointSystem.Phone, null, v.Phone)); // ZERO は用途を持たないので use は付けない
        }

        return resource;
    }

    private static HumanName ToName(string representation, string text, PatientNameParts? parts, bool halfWidthSpaces)
    {
        string Space(string s) => halfWidthSpaces ? s.Replace('　', ' ') : s; // JP-CLINS（R1113）だけ半角。往復変換は保存の形（全角）のまま（ADR-0029 の決定4）
        var name = new HumanName { Use = HumanName.NameUse.Official, Text = Space(text) };
        name.Extension.Add(new Extension(C.NameRepresentation, new Code(representation)));
        if (parts is not null)
        {
            name.Family = Space(parts.Family);
            name.Given = [Space(parts.Given)];
        }

        return name;
    }

    private static Extension ToSuspicion(IdentityLinkSnapshot link)
    {
        var ext = new Extension { Url = ZeroFhirNamespaces.IdentityLinkSuspicion };
        ext.AddExtension("linkId", new Id(Id(link.LinkId)));
        ext.AddExtension("other", new ResourceReference("Patient/" + Id(link.Other.Value)));
        ext.AddExtension("generation", new PositiveInt(link.Generation));
        ext.AddExtension("reason", new FhirString(link.Reason));
        ext.AddExtension("created", new FhirDateTime(link.CreatedAt));
        ext.AddExtension("createdBy", Practitioner(link.CreatedBy));
        if (link.Removal is { } removal)
        {
            ext.AddExtension("removed", new FhirDateTime(removal.RemovedAt));
            ext.AddExtension("removalReason", new FhirString(removal.Reason));
            ext.AddExtension("removedBy", Practitioner(removal.RemovedBy));
        }

        return ext;
    }

    // ---- 患者の版の Provenance（5.2） ----

    private static Provenance ToProvenance(string patientId, DemographicsVersionSnapshot v)
    {
        var activity = new CodeableConcept(C.DataOperationSystem, v.ChangeKind == DemographicsChangeKind.Registration ? C.Create : C.Update);
        activity.Coding.Add(new Coding(ZeroFhirNamespaces.DemographicsChangeKind, ChangeKindCode(v.ChangeKind)));
        var provenance = new Provenance
        {
            Id = Id(v.VersionRowId),
            Target = [new ResourceReference("Patient/" + patientId + "/_history/" + Number(v.Version))],
            Recorded = v.RecordedAt,
            Activity = activity,
            Agent = [Agent(v.RecordedBy)],
        };
        if (v.Reason is not null)
        {
            provenance.Reason.Add(new CodeableConcept { Text = v.Reason });
        }

        return provenance;
    }

    internal static string ChangeKindCode(DemographicsChangeKind kind) => kind switch
    {
        DemographicsChangeKind.Registration => "registration",
        DemographicsChangeKind.ContactUpdate => "contact_update",
        DemographicsChangeKind.IdentityCorrection => "identity_correction",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static Provenance.AgentComponent Agent(Kernel.Identifiers.StaffId staff) => new()
    {
        Type = new CodeableConcept(C.ParticipantTypeSystem, "author"),
        Who = Practitioner(staff),
    };

    // ---- 確定した記録（5.3） ----

    private static DocumentReference ToDocumentReference(RecordInterchangeSnapshot record, RecordVersionSnapshot v, int lastVersion)
    {
        var recordId = Id(record.RecordId.Value);
        var voided = record.Voiding is not null;
        var doc = new DocumentReference
        {
            Id = recordId,
            Meta = new Meta { Profile = [C.JpDocumentReferenceProfile], VersionId = Number(v.VersionNumber) },
            // 取消した記録はすべての版を entered-in-error（院内の superseded にそろえない。5.3）。
            Status = voided ? DocumentReferenceStatus.EnteredInError : v.VersionNumber == lastVersion ? DocumentReferenceStatus.Current : DocumentReferenceStatus.Superseded,
            DocStatus = v.VersionNumber == 1 ? CompositionStatus.Final : CompositionStatus.Amended,
            Type = record.RecordType switch
            {
                ClinicalRecordType.PhysicianSoap => new CodeableConcept(C.LoincSystem, C.ProgressNoteCode, C.ProgressNoteDisplay),
                _ => throw new ArgumentOutOfRangeException(nameof(record), "記録の種類の符号を決めていません。"),
            },
            Subject = new ResourceReference("Patient/" + Id(record.PatientId.Value) + "/_history/" + Number(v.PatientDemographicsVersion)),
            Date = v.FinalizedAt,
            Author = [Practitioner(record.Author)],
            Authenticator = Practitioner(v.FinalizedBy),
            Context = new DocumentReference.ContextComponent
            {
                Encounter = [new ResourceReference("Encounter/" + Id(record.EncounterId.Value))],
                Period = new Period { StartElement = new FhirDateTime(v.ClinicalAt) },
            },
        };
        if (v.VersionNumber > 1)
        {
            doc.RelatesTo.Add(new DocumentReference.RelatesToComponent
            {
                Code = DocumentRelationshipType.Replaces,
                Target = new ResourceReference("DocumentReference/" + recordId + "/_history/" + Number(v.VersionNumber - 1)),
            });
        }

        string[] texts = [v.Subjective, v.Objective, v.Assessment, v.Plan];
        for (var i = 0; i < 4; i++)
        {
            var attachment = new Attachment
            {
                ContentType = C.SoapContentType,
                Title = C.SoapTitles[i],
                CreationElement = new FhirDateTime(record.CreatedAt),
            };

            // 取消した記録は本文を出さない（3.5 の甲2）。空の欄は data を付けない（base64Binary は空にできない）。
            if (!voided && texts[i].Length > 0)
            {
                attachment.Data = Encoding.UTF8.GetBytes(texts[i]);
            }

            doc.Content.Add(new DocumentReference.ContentComponent { Attachment = attachment });
        }

        return doc;
    }

    private static Provenance ToRecordProvenance(RecordInterchangeSnapshot record, RecordVersionSnapshot v)
    {
        var recordId = Id(record.RecordId.Value);
        var provenance = new Provenance
        {
            Id = Id(C.RecordVersionProvenanceId(record.RecordId.Value, v.VersionNumber)),
            Target = [new ResourceReference("DocumentReference/" + recordId + "/_history/" + Number(v.VersionNumber))],
            Recorded = v.FinalizedAt,
            Activity = new CodeableConcept(C.DataOperationSystem, v.VersionNumber == 1 ? C.Create : C.Update),
            Agent = [Agent(v.FinalizedBy)],
        };
        if (v.CorrectionReason is not null)
        {
            provenance.Reason.Add(new CodeableConcept { Text = v.CorrectionReason });
        }

        return provenance;
    }

    private static Provenance ToVoidingProvenance(RecordInterchangeSnapshot record, RecordVoidingSnapshot voiding) => new()
    {
        Id = Id(C.RecordVoidingProvenanceId(record.RecordId.Value)),
        Target = [new ResourceReference("DocumentReference/" + Id(record.RecordId.Value) + "/_history/" + Number(voiding.VoidedVersionNumber))],
        Recorded = voiding.VoidedAt,
        Activity = new CodeableConcept(C.DataOperationSystem, C.Nullify),
        Agent = [Agent(voiding.VoidedBy)],
        Reason = [new CodeableConcept { Text = voiding.Reason }],
    };
}
