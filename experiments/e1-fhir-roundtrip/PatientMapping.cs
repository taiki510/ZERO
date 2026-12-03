using System.Globalization;
using Hl7.Fhir.Model;

namespace Zero.Experiments.E1;

/// <summary>書き出しの範囲（往復の比べ方を3段にするため）。</summary>
internal enum ExportLevel
{
    /// <summary>A：JP_Patient を1件（今の版）だけ。JP Core の Patient にそのまま載る項目だけで、拡張は使わない。</summary>
    JpPatientOnly,

    /// <summary>B：A に加えて、過去の版も JP_Patient として並べ、版ごとに FHIR 本体の Provenance（来歴）を付ける。独自の拡張・コードは使わない。</summary>
    WithStandardHistory,

    /// <summary>C：B に加えて、ZERO 独自の拡張とコード体系（同一人物の疑いの印、版の種類）を使う。</summary>
    WithZeroExtensions,
}

/// <summary>ZERO の患者 ⇔ JP Core 1.2.0 の Patient（と FHIR 本体の Provenance）の変換。実験用で、製品の変換の設計ではない。</summary>
internal static class PatientMapping
{
    public const string JpPatientProfile = "http://jpfhir.jp/fhir/core/StructureDefinition/JP_Patient";
    public const string NameRepresentation = "http://hl7.org/fhir/StructureDefinition/iso21090-EN-representation";
    public const string DataOperation = "http://terminology.hl7.org/CodeSystem/v3-DataOperation";

    // 独自の拡張・コード体系の正規URL。実験なので、予約された .invalid のドメインを使う（実在の名前空間を名乗らない）。
    public const string ZeroBase = "http://zero-emr.invalid/fhir";
    public const string IdentityLinkExtension = ZeroBase + "/StructureDefinition/identity-link-suspicion";
    public const string ChangeKindSystem = ZeroBase + "/CodeSystem/demographics-change-kind";

    /// <summary>JP Core の患者IDの名前空間：urn:oid:1.2.392.100495.20.3.51. ＋ 1 ＋ 医療機関コード10桁（JP_Patient の identifier.system の説明）。</summary>
    public static string PatientIdentifierSystem(string institutionCode10) => "urn:oid:1.2.392.100495.20.3.51.1" + institutionCode10;

    // ---- 書き出し ----

    public static Bundle Export(ZeroPatient patient, ExportLevel level, string institutionCode10)
    {
        var bundle = new Bundle { Type = Bundle.BundleType.Collection };
        var versions = level == ExportLevel.JpPatientOnly ? [patient.Current] : patient.Versions;
        foreach (var version in versions)
        {
            var resource = ToPatient(patient, version, institutionCode10);
            if (level == ExportLevel.WithZeroExtensions && version.Version == patient.Current.Version)
            {
                foreach (var link in patient.IdentityLinks)
                {
                    resource.Extension.Add(ToLinkExtension(patient.Id, link));
                }
            }

            bundle.Entry.Add(new Bundle.EntryComponent { FullUrl = PatientUrl(patient.Id), Resource = resource });
        }

        if (level != ExportLevel.JpPatientOnly)
        {
            foreach (var version in patient.Versions)
            {
                var provenance = ToProvenance(patient.Id, version, level == ExportLevel.WithZeroExtensions);
                bundle.Entry.Add(new Bundle.EntryComponent { FullUrl = "urn:uuid:" + version.Id.ToString("D"), Resource = provenance });
            }
        }

        return bundle;
    }

    private static string PatientUrl(Guid id) => "http://zero-emr.invalid/fhir/Patient/" + id.ToString("D");

    private static Patient ToPatient(ZeroPatient patient, DemographicsVersion v, string institutionCode10)
    {
        var resource = new Patient
        {
            Id = patient.Id.ToString("D"),
            Meta = new Meta
            {
                Profile = [JpPatientProfile],
                VersionId = v.Version.ToString(CultureInfo.InvariantCulture),
                LastUpdated = v.RecordedAt,
            },
            Identifier =
            [
                new Identifier(PatientIdentifierSystem(institutionCode10), patient.PatientNumber.ToString(CultureInfo.InvariantCulture)),
            ],
            Name =
            [
                // ZERO は氏名を姓・名に分けて持たない（語の間を全角空白1つにした1つの文字列）。JP Core は「姓名に分割できない場合は text」とする。
                NameWith("IDE", v.Name),
                NameWith("SYL", v.NameKana),
            ],
            Gender = v.Sex switch
            {
                ZeroSex.Male => AdministrativeGender.Male,
                ZeroSex.Female => AdministrativeGender.Female,
                ZeroSex.Other => AdministrativeGender.Other,
                _ => AdministrativeGender.Unknown,
            },
            BirthDate = v.BirthDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };

        if (v.PostalCode is not null || v.Address is not null)
        {
            resource.Address.Add(new Address
            {
                // JP Core は郵便番号を「3桁-4桁」の半角8文字とする。ZERO は7桁の数字で持つ。
                PostalCode = v.PostalCode is null ? null : v.PostalCode[..3] + "-" + v.PostalCode[3..],
                Text = v.Address,
            });
        }

        if (v.Phone is not null)
        {
            // ZERO は電話の用途（自宅・携帯）を持たないので use は付けない。
            resource.Telecom.Add(new ContactPoint(ContactPoint.ContactPointSystem.Phone, null, v.Phone));
        }

        return resource;
    }

    private static HumanName NameWith(string representation, string text)
    {
        var name = new HumanName { Use = HumanName.NameUse.Usual, Text = text };
        name.Extension.Add(new Extension(NameRepresentation, new Code(representation)));
        return name;
    }

    private static Provenance ToProvenance(Guid patientId, DemographicsVersion v, bool zeroCodes)
    {
        var activity = new CodeableConcept(DataOperation, v.ChangeKind == ChangeKind.Registration ? "CREATE" : "UPDATE");
        if (zeroCodes)
        {
            activity.Coding.Add(new Coding(ChangeKindSystem, ChangeKindCode(v.ChangeKind)));
        }

        var provenance = new Provenance
        {
            Id = v.Id.ToString("D"),
            Target = [new ResourceReference("Patient/" + patientId.ToString("D") + "/_history/" + v.Version.ToString(CultureInfo.InvariantCulture))],
            Recorded = v.RecordedAt,
            Activity = activity,
            Agent = [new Provenance.AgentComponent { Who = new ResourceReference("Practitioner/" + v.RecordedBy.ToString("D")) }],
        };
        if (v.Reason is not null)
        {
            provenance.Reason.Add(new CodeableConcept { Text = v.Reason });
        }

        return provenance;
    }

    private static string ChangeKindCode(ChangeKind kind) => kind switch
    {
        ChangeKind.Registration => "registration",
        ChangeKind.ContactUpdate => "contact_update",
        _ => "identity_correction",
    };

    private static Extension ToLinkExtension(Guid self, IdentityLink link)
    {
        var other = link.PatientLow == self ? link.PatientHigh : link.PatientLow;
        var ext = new Extension { Url = IdentityLinkExtension };
        ext.AddExtension("linkId", new Id(link.Id.ToString("D")));
        ext.AddExtension("other", new ResourceReference("Patient/" + other.ToString("D")));
        ext.AddExtension("generation", new PositiveInt(link.Generation));
        ext.AddExtension("reason", new FhirString(link.Reason));
        ext.AddExtension("created", new FhirDateTime(link.CreatedAt));
        ext.AddExtension("createdBy", new ResourceReference("Practitioner/" + link.CreatedBy.ToString("D")));
        if (link.Removal is { } removal)
        {
            ext.AddExtension("removed", new FhirDateTime(removal.RemovedAt));
            ext.AddExtension("removalReason", new FhirString(removal.Reason));
            ext.AddExtension("removedBy", new ResourceReference("Practitioner/" + removal.RemovedBy.ToString("D")));
        }

        return ext;
    }

    // ---- 取り込み（書き出したものから、分かる範囲で ZERO の値を組み立て直す。分からない項目は null） ----

    public static ImportedPatient Import(Bundle bundle)
    {
        var patients = bundle.Entry.Select(e => e.Resource).OfType<Patient>()
            .OrderBy(p => int.Parse(Req(p.Meta?.VersionId), CultureInfo.InvariantCulture)).ToList();
        var provenances = bundle.Entry.Select(e => e.Resource).OfType<Provenance>().ToList();
        var current = patients[^1];

        var versions = new List<ImportedVersion>();
        foreach (var p in patients)
        {
            var number = int.Parse(Req(p.Meta?.VersionId), CultureInfo.InvariantCulture);
            var target = "Patient/" + p.Id + "/_history/" + number.ToString(CultureInfo.InvariantCulture);
            var prov = provenances.SingleOrDefault(x => x.Target.Any(t => t.Reference == target));
            versions.Add(new ImportedVersion(
                prov is null ? null : Guid.Parse(Req(prov.Id)),
                number,
                prov is null ? null : ChangeKindFrom(prov.Activity),
                NameText(p, "IDE"),
                NameText(p, "SYL"),
                p.BirthDate is null ? null : DateOnly.ParseExact(p.BirthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                SexFrom(p.Gender),
                p.Address.FirstOrDefault()?.PostalCode?.Replace("-", string.Empty, StringComparison.Ordinal),
                p.Address.FirstOrDefault()?.Text,
                p.Telecom.FirstOrDefault(t => t.System == ContactPoint.ContactPointSystem.Phone)?.Value,
                prov?.Reason.FirstOrDefault()?.Text,
                prov?.Recorded ?? p.Meta?.LastUpdated,
                prov is null ? null : StaffFrom(prov.Agent.FirstOrDefault()?.Who)));
        }

        var links = current.Extension.Where(e => e.Url == IdentityLinkExtension).Select(LinkFrom).ToList();
        var identifier = current.Identifier.FirstOrDefault(i => i.System?.StartsWith("urn:oid:1.2.392.100495.20.3.51.1", StringComparison.Ordinal) == true);
        return new ImportedPatient(
            Guid.Parse(Req(current.Id)),
            identifier?.Value is { } value && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && Damm.IsValid(n) ? n : null,
            versions,
            links);
    }

    /// <summary>あるはずの値（自分で書き出した形を読むので、なければ実験の誤り）。</summary>
    internal static string Req(string? value) => value ?? throw new InvalidOperationException("書き出したはずの値がありません。");

    private static string? NameText(Patient p, string representation) =>
        p.Name.FirstOrDefault(n => n.Extension.Any(e => e.Url == NameRepresentation && e.Value is Code c && c.Value == representation))?.Text;

    private static ZeroSex? SexFrom(AdministrativeGender? gender) => gender switch
    {
        AdministrativeGender.Male => ZeroSex.Male,
        AdministrativeGender.Female => ZeroSex.Female,
        AdministrativeGender.Other => ZeroSex.Other,
        AdministrativeGender.Unknown => ZeroSex.Unknown,
        _ => null,
    };

    private static ChangeKind? ChangeKindFrom(CodeableConcept? activity)
    {
        var zero = activity?.Coding.FirstOrDefault(c => c.System == ChangeKindSystem)?.Code;
        if (zero is not null)
        {
            return zero switch
            {
                "registration" => ChangeKind.Registration,
                "contact_update" => ChangeKind.ContactUpdate,
                "identity_correction" => ChangeKind.IdentityCorrection,
                _ => null,
            };
        }

        // 標準の CREATE は登録と分かる。UPDATE からは、連絡先の訂正か識別情報の訂正かは分からない。
        return activity?.Coding.Any(c => c.System == DataOperation && c.Code == "CREATE") == true ? ChangeKind.Registration : null;
    }

    private static Guid? StaffFrom(ResourceReference? reference) =>
        reference?.Reference is { } r && r.StartsWith("Practitioner/", StringComparison.Ordinal) ? Guid.Parse(r["Practitioner/".Length..]) : null;

    private static ImportedLink LinkFrom(Extension ext)
    {
        T? Value<T>(string url)
            where T : DataType => ext.GetExtension(url)?.Value as T;
        var removed = Value<FhirDateTime>("removed");
        return new ImportedLink(
            Guid.Parse(Req(Value<Id>("linkId")?.Value)),
            Guid.Parse(Req(Value<ResourceReference>("other")?.Reference)["Patient/".Length..]),
            Value<PositiveInt>("generation")!.Value!.Value,
            Req(Value<FhirString>("reason")?.Value),
            Value<FhirDateTime>("created")!.ToDateTimeOffset(TimeSpan.FromHours(9)),
            StaffFrom(Value<ResourceReference>("createdBy"))!.Value,
            removed?.ToDateTimeOffset(TimeSpan.FromHours(9)),
            Value<FhirString>("removalReason")?.Value,
            StaffFrom(Value<ResourceReference>("removedBy")));
    }
}

internal sealed record ImportedVersion(
    Guid? Id,
    int Version,
    ChangeKind? ChangeKind,
    string? Name,
    string? NameKana,
    DateOnly? BirthDate,
    ZeroSex? Sex,
    string? PostalCode,
    string? Address,
    string? Phone,
    string? Reason,
    DateTimeOffset? RecordedAt,
    Guid? RecordedBy);

internal sealed record ImportedLink(
    Guid Id,
    Guid Other,
    int Generation,
    string Reason,
    DateTimeOffset CreatedAt,
    Guid CreatedBy,
    DateTimeOffset? RemovedAt,
    string? RemovalReason,
    Guid? RemovedBy);

internal sealed record ImportedPatient(Guid Id, long? PatientNumber, IReadOnlyList<ImportedVersion> Versions, IReadOnlyList<ImportedLink> IdentityLinks)
{
    public ImportedVersion Current => Versions[^1];
}
