using System.Globalization;
using System.Text;
using Hl7.Fhir.Model;

namespace Zero.Experiments.E1;

/// <summary>
/// 短い記録（仮の型）⇔ JP Core 1.2.0 の JP_DocumentReference（暫定プロファイル）。JP Core 1.2.0 には経過記録・Composition の
/// プロファイルがないので、DocumentReference に SOAP の4欄を4つの添付として載せる。欄の見分けは添付の title に頼る（独自の決まり）。
/// </summary>
internal static class RecordMapping
{
    public const string JpDocumentReferenceProfile = "http://jpfhir.jp/fhir/core/StructureDefinition/JP_DocumentReference";

    private static readonly (string Title, Func<ZeroShortRecord, string> Get)[] Sections =
    [
        ("S", r => r.Subjective),
        ("O", r => r.Objective),
        ("A", r => r.Assessment),
        ("P", r => r.Plan),
    ];

    public static DocumentReference Export(ZeroShortRecord record)
    {
        var doc = new DocumentReference
        {
            Id = record.Id.ToString("D"),
            Meta = new Meta { Profile = [JpDocumentReferenceProfile], VersionId = record.RecordVersion.ToString(CultureInfo.InvariantCulture) },
            Status = DocumentReferenceStatus.Current,
            DocStatus = record.Confirmed ? CompositionStatus.Final : CompositionStatus.Preliminary,
            Type = new CodeableConcept("http://loinc.org", "11506-3", "Progress note"),

            // 確定時点の患者の版は、版を指す参照（Patient/{id}/_history/{版}）で表せる。
            Subject = new ResourceReference("Patient/" + record.PatientId.ToString("D") + "/_history/" + record.PatientDemographicsVersion.ToString(CultureInfo.InvariantCulture)),
            Author = [new ResourceReference("Practitioner/" + record.AuthorStaffId.ToString("D"))],
            Context = new DocumentReference.ContextComponent { Encounter = [new ResourceReference("Encounter/" + record.ReceptionId.ToString("D"))] },
        };
        if (record.ConfirmedAt is { } confirmedAt)
        {
            doc.DateElement = new Instant(confirmedAt);
        }

        if (record.ConfirmedBy is { } confirmedBy)
        {
            doc.Authenticator = new ResourceReference("Practitioner/" + confirmedBy.ToString("D"));
        }

        foreach (var (title, get) in Sections)
        {
            var text = get(record);
            var attachment = new Attachment
            {
                // JP の用語集（jpfhir-terminology.r4）の MimeType の一覧にある書き方に合わせる。一覧との完全一致で検査されるため、
                // "text/plain;charset=utf-8"（小文字）は誤りになる（報告の2.3節・2.5節）。
                ContentType = "text/plain;charset=UTF-8",
                Language = "ja",
                Title = title,
                CreationElement = new FhirDateTime(record.CreatedAt),
            };

            // FHIR の base64Binary は空にできない（要素は値か拡張を持つ）。空の欄は data を付けない。
            if (text.Length > 0)
            {
                attachment.Data = Encoding.UTF8.GetBytes(text);
            }

            doc.Content.Add(new DocumentReference.ContentComponent { Attachment = attachment });
        }

        return doc;
    }

    public static ImportedRecord Import(DocumentReference doc)
    {
        string? Section(string title)
        {
            var attachment = doc.Content.Select(c => c.Attachment).FirstOrDefault(a => a.Title == title);
            return attachment is null ? null : attachment.Data is null ? string.Empty : Encoding.UTF8.GetString(attachment.Data);
        }

        var subject = doc.Subject?.Reference;
        Guid? patient = null;
        int? patientVersion = null;
        if (subject is not null && subject.StartsWith("Patient/", StringComparison.Ordinal))
        {
            var parts = subject.Split('/');
            patient = Guid.Parse(parts[1]);
            if (parts.Length == 4 && parts[2] == "_history")
            {
                patientVersion = int.Parse(parts[3], CultureInfo.InvariantCulture);
            }
        }

        var encounter = doc.Context?.Encounter.FirstOrDefault()?.Reference;
        var creation = doc.Content.FirstOrDefault()?.Attachment.CreationElement;
        return new ImportedRecord(
            Guid.Parse(PatientMapping.Req(doc.Id)),
            doc.Meta?.VersionId is { } v ? int.Parse(v, CultureInfo.InvariantCulture) : null,
            patient,
            patientVersion,
            encounter is null ? null : Guid.Parse(encounter["Encounter/".Length..]),
            doc.DocStatus switch
            {
                CompositionStatus.Final => true,
                CompositionStatus.Preliminary => false,
                _ => null,
            },
            Section("S"),
            Section("O"),
            Section("A"),
            Section("P"),
            Staff(doc.Author.FirstOrDefault()),
            creation?.ToDateTimeOffset(TimeSpan.FromHours(9)),
            doc.DateElement?.Value,
            Staff(doc.Authenticator));
    }

    private static Guid? Staff(ResourceReference? reference) =>
        reference?.Reference is { } r && r.StartsWith("Practitioner/", StringComparison.Ordinal) ? Guid.Parse(r["Practitioner/".Length..]) : null;
}

internal sealed record ImportedRecord(
    Guid Id,
    int? RecordVersion,
    Guid? PatientId,
    int? PatientDemographicsVersion,
    Guid? ReceptionId,
    bool? Confirmed,
    string? Subjective,
    string? Objective,
    string? Assessment,
    string? Plan,
    Guid? AuthorStaffId,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? ConfirmedAt,
    Guid? ConfirmedBy);
