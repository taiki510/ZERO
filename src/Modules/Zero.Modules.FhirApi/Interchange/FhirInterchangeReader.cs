using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Zero.Kernel.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using Zero.Modules.Records;
using C = Zero.Modules.FhirApi.Interchange.FhirInterchangeConstants;

namespace Zero.Modules.FhirApi.Interchange;

/// <summary>読み直しで見つけた問題の1件。値（氏名・住所など）は入れない（8節）。</summary>
/// <param name="Entry">Bundle の entry の番号（0から）。Bundle 全体の問題なら null。</param>
/// <param name="Location">FHIR の場所（例 <c>Patient.address.postalCode</c>）。</param>
/// <param name="Rule">規則の符号（例 <c>patient.postal_code_format</c>）。</param>
internal sealed record FhirInterchangeProblem(int? Entry, string Location, string Rule)
{
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{(Entry is { } e ? "entry[" + e + "] " : string.Empty)}{Location} {Rule}");
}

/// <summary>読み直しの結果。問題が1件でもあれば <see cref="Patient"/> は null、<see cref="Records"/> は空。</summary>
internal sealed record FhirInterchangeReadResult(
    PatientInterchangeSnapshot? Patient,
    IReadOnlyList<RecordInterchangeSnapshot> Records,
    IReadOnlyList<FhirInterchangeProblem> Problems);

/// <summary>
/// 厳しい読み直し（FHIR → ZERO の形。DB に書かない。#307、docs/specs/fhir-interchange.md 8節）。<see cref="FhirInterchangeWriter"/> が書いた形だけを受け、
/// 1つでも反すれば何も返さずに問題の一覧（entry の番号・FHIR の場所・規則の符号。値は入れない）を返す。
/// 値の決まりは Patients の検査の関数（<see cref="PatientStoredForm"/>）を通し、保存の形とちょうど同じ文字列だけを受ける（空白をそろえない）。
/// 例外は外に投げず、規則の符号に直す（例外の文言には元の値が入りうるので、どこにも出さない）。
/// 往復の比べは、書き出しと読み直しが同じように誤る不具合を見つけられないので、変換の正しさの根拠にしない（10節。根拠は T-P*・T-R*・T-L1）。
/// </summary>
internal static partial class FhirInterchangeReader
{
    private static readonly JsonSerializerOptions StrictFhir = new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly string[] RemovalParts = ["removed", "removalReason", "removedBy"];

    private static readonly HashSet<string> SuspicionParts = new(StringComparer.Ordinal)
    {
        "linkId", "other", "generation", "reason", "created", "createdBy", "removed", "removalReason", "removedBy",
    };

    /// <summary>Bundle の JSON を読み直す。</summary>
    public static FhirInterchangeReadResult Read(string bundleJson)
    {
        var problems = new List<FhirInterchangeProblem>();
        try
        {
            var result = ReadCore(bundleJson, problems);
            if (problems.Count == 0 && result is { } ok)
            {
                return new FhirInterchangeReadResult(ok.Patient, ok.Records, []);
            }
        }
        catch (Exception ex) when (ex is DeserializationFailedException or JsonException or FormatException or ArgumentException
                                       or InvalidOperationException or OverflowException or InvalidCastException or DecoderFallbackException)
        {
            // 文言（元の値を含みうる）は捨て、規則の符号だけを残す。
            problems.Add(new FhirInterchangeProblem(null, ex is DeserializationFailedException or JsonException ? "Bundle" : "Bundle.entry", ex is DeserializationFailedException or JsonException ? "fhir.strict_parse" : "reader.unexpected_value"));
        }

        if (problems.Count == 0)
        {
            problems.Add(new FhirInterchangeProblem(null, "Bundle", "reader.incomplete"));
        }

        return new FhirInterchangeReadResult(null, [], problems);
    }

    private sealed record Parsed(PatientInterchangeSnapshot Patient, IReadOnlyList<RecordInterchangeSnapshot> Records);

    private enum Kind
    {
        Patient,
        PatientProvenance,
        Document,
        DocumentProvenance,
        VoidingProvenance,
    }

    private sealed record Item(int Index, Kind Kind, Resource Resource, string Key, int Version);

    private static Parsed? ReadCore(string json, List<FhirInterchangeProblem> problems)
    {
        void Problem(int? entry, string location, string rule) => problems.Add(new FhirInterchangeProblem(entry, location, rule));

        if (JsonSerializer.Deserialize<Resource>(json, StrictFhir) is not Bundle bundle)
        {
            Problem(null, "Bundle", "bundle.not_bundle");
            return null;
        }

        if (bundle.Type != Bundle.BundleType.Collection)
        {
            Problem(null, "Bundle.type", "bundle.type");
        }

        // ---- entry を分ける ----
        var patients = bundle.Entry.Select((e, i) => (Resource: e.Resource as Patient, i)).Where(x => x.Resource is not null).Select(x => (Resource: x.Resource!, x.i)).ToList();
        if (patients.Count == 0)
        {
            Problem(null, "Bundle.entry", "bundle.patient_missing");
            return null;
        }

        var patientIdText = patients[0].Resource.Id;
        foreach (var (_, i) in patients.Where(x => x.Resource.Id != patientIdText))
        {
            Problem(i, "Patient.id", "patient.single_patient");
        }

        if (!Guid.TryParseExact(patientIdText, "D", out var patientGuid) || patientGuid == Guid.Empty || patientGuid.ToString("D") != patientIdText)
        {
            Problem(patients[0].i, "Patient.id", "patient.id_format");
            return null;
        }

        var patientId = PatientId.From(patientGuid);
        var items = new List<Item>();
        for (var i = 0; i < bundle.Entry.Count; i++)
        {
            var entry = bundle.Entry[i];
            var resource = entry.Resource;
            if (resource is null)
            {
                Problem(i, "Bundle.entry.resource", "bundle.resource_missing");
                continue;
            }

            if (resource is not (Patient or Provenance or DocumentReference))
            {
                Problem(i, "Bundle.entry.resource", "bundle.resource_type");
                continue;
            }

            if (entry.FullUrl != C.FullUrl(resource.TypeName, resource.Id ?? string.Empty) || entry.Request is not null || entry.Response is not null || entry.Search is not null)
            {
                Problem(i, "Bundle.entry.fullUrl", "bundle.full_url");
            }

            if (resource.Meta is { } meta && (meta.Tag.Count > 0 || meta.Security.Count > 0 || meta.Source is not null))
            {
                Problem(i, resource.TypeName + ".meta", "resource.meta_unexpected");
            }

            if (resource is DomainResource { Text: not null } or DomainResource { Contained.Count: > 0 } || resource.ImplicitRules is not null || resource.Language is not null)
            {
                Problem(i, resource.TypeName, "resource.unexpected_element");
            }

            switch (resource)
            {
                case Patient p:
                    items.Add(new Item(i, Kind.Patient, p, patientIdText, VersionOf(p, i, problems)));
                    break;
                case DocumentReference d:
                    items.Add(new Item(i, Kind.Document, d, d.Id ?? string.Empty, VersionOf(d, i, problems)));
                    break;
                case Provenance prov:
                    if (ClassifyProvenance(prov, patientIdText) is { } item)
                    {
                        items.Add(item with { Index = i });
                    }
                    else
                    {
                        Problem(i, "Provenance.target", "provenance.target");
                    }

                    break;
            }
        }

        if (problems.Count > 0)
        {
            return null;
        }

        // ---- 患者の版（5.1・5.2） ----
        var patientItems = items.Where(x => x.Kind == Kind.Patient).ToList();
        var patientProvenances = items.Where(x => x.Kind == Kind.PatientProvenance).ToList();
        var versionCount = patientItems.Count;
        if (!patientItems.Select(x => x.Version).Order().SequenceEqual(Enumerable.Range(1, versionCount)))
        {
            foreach (var x in patientItems)
            {
                Problem(x.Index, "Patient.meta.versionId", "patient.version_sequence");
            }
        }

        foreach (var x in patientProvenances.GroupBy(x => x.Version).Where(g => g.Count() > 1 || g.Key < 1 || g.Key > versionCount).SelectMany(g => g))
        {
            Problem(x.Index, "Provenance.target", "patient.provenance_per_version");
        }

        // 並び：Patient（版 k）→ その版の Provenance を版の昇順に（5.1）。そのあとに記録の組。
        for (var k = 1; k <= versionCount; k++)
        {
            var pi = (2 * k) - 2;
            if (pi + 1 >= items.Count || items[pi] is not { Kind: Kind.Patient } p || p.Version != k
                || items[pi + 1] is not { Kind: Kind.PatientProvenance } pp || pp.Version != k)
            {
                Problem(pi < items.Count ? items[pi].Index : null, "Bundle.entry", "bundle.entry_order");
                break;
            }
        }

        if (problems.Count > 0)
        {
            return null;
        }

        var versions = new List<DemographicsVersionSnapshot>();
        PatientNumber? number = null;
        List<IdentityLinkSnapshot> links = [];
        for (var k = 1; k <= versionCount; k++)
        {
            var p = items[(2 * k) - 2];
            var prov = items[(2 * k) - 1];
            var patient = (Patient)p.Resource;
            var version = ReadPatientVersion(patient, (Provenance)prov.Resource, k, p.Index, prov.Index, problems, ref number);
            if (version is not null)
            {
                versions.Add(version);
            }

            var suspicions = patient.Extension.Where(e => e.Url == ZeroFhirNamespaces.IdentityLinkSuspicion).ToList();
            if (k < versionCount && suspicions.Count > 0)
            {
                Problem(p.Index, "Patient.extension", "patient.suspicion_on_past_version"); // 印は版に属さない（5.1）
            }

            if (k == versionCount)
            {
                links = suspicions.Select(s => ReadSuspicion(s, patientId, p.Index, problems)).OfType<IdentityLinkSnapshot>().ToList();
                if (links.Select(l => l.LinkId).Distinct().Count() != links.Count)
                {
                    Problem(p.Index, "Patient.extension", "suspicion.duplicate_link");
                }
            }
        }

        // ---- 記録（5.3） ----
        var recordItems = items.Skip(2 * versionCount).ToList();
        var groups = new List<List<Item>>();
        foreach (var item in recordItems)
        {
            if (item.Kind is Kind.Patient or Kind.PatientProvenance)
            {
                Problem(item.Index, "Bundle.entry", "bundle.entry_order");
                continue;
            }

            if (groups.Count > 0 && groups[^1][0].Key == item.Key)
            {
                groups[^1].Add(item);
            }
            else
            {
                if (groups.Any(g => g[0].Key == item.Key))
                {
                    Problem(item.Index, "Bundle.entry", "bundle.entry_order"); // 同じ記録の組が離れている
                }

                groups.Add([item]);
            }
        }

        var records = new List<RecordInterchangeSnapshot>();
        foreach (var group in groups)
        {
            if (ReadRecord(group, patientId, versions, problems) is { } record)
            {
                records.Add(record);
            }
        }

        // 記録の組は作成の順（同じ時刻なら記録IDの文字の順）。
        for (var i = 1; i < records.Count; i++)
        {
            var a = records[i - 1];
            var b = records[i];
            var order = a.CreatedAt.CompareTo(b.CreatedAt);
            if (order > 0 || (order == 0 && string.CompareOrdinal(a.RecordId.Value.ToString("D"), b.RecordId.Value.ToString("D")) >= 0))
            {
                Problem(groups[i][0].Index, "Bundle.entry", "bundle.record_order");
            }
        }

        // 拡張と独自の system は最後に全体で確かめる（ほかの規則の問題も一緒に返すため）。
        WalkExtensionsAndSystems(bundle, problems);
        if (problems.Count > 0 || number is not { } patientNumber)
        {
            return null;
        }

        return new Parsed(new PatientInterchangeSnapshot(patientId, patientNumber, versions, links), records);
    }

    private static int VersionOf(Resource resource, int index, List<FhirInterchangeProblem> problems)
    {
        if (resource.Meta?.VersionId is { } text && VersionPattern().IsMatch(text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v >= 1)
        {
            return v;
        }

        problems.Add(new FhirInterchangeProblem(index, resource.TypeName + ".meta.versionId", "resource.version_format"));
        return 0;
    }

    private static Item? ClassifyProvenance(Provenance prov, string patientId)
    {
        if (prov.Target is not [{ Reference: { } target } only] || only.Identifier is not null || only.Display is not null)
        {
            return null;
        }

        var parts = target.Split('/');
        if (parts.Length != 4 || parts[2] != "_history" || !VersionPattern().IsMatch(parts[3])
            || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1)
        {
            return null;
        }

        if (parts[0] == "Patient")
        {
            return parts[1] == patientId ? new Item(0, Kind.PatientProvenance, prov, patientId, version) : null;
        }

        if (parts[0] == "DocumentReference" && Guid.TryParseExact(parts[1], "D", out var recordGuid) && recordGuid.ToString("D") == parts[1])
        {
            var voiding = prov.Id == C.RecordVoidingProvenanceId(recordGuid).ToString("D");
            return new Item(0, voiding ? Kind.VoidingProvenance : Kind.DocumentProvenance, prov, parts[1], version);
        }

        return null;
    }

    // ---- 患者の版 ----

    private static DemographicsVersionSnapshot? ReadPatientVersion(
        Patient p, Provenance prov, int k, int pi, int provIndex, List<FhirInterchangeProblem> problems, ref PatientNumber? number)
    {
        var before = problems.Count;
        void Problem(int entry, string location, string rule) => problems.Add(new FhirInterchangeProblem(entry, location, rule));

        if (p.Meta is not { } meta || meta.Profile.ToList() is not [C.JpPatientProfile])
        {
            Problem(pi, "Patient.meta.profile", "patient.profile");
        }

        if (p.Active is not null || p.Deceased is not null || p.MaritalStatus is not null || p.MultipleBirth is not null || p.Contact.Count > 0
            || p.Link.Count > 0 || p.Photo.Count > 0 || p.Communication.Count > 0 || p.GeneralPractitioner.Count > 0 || p.ManagingOrganization is not null)
        {
            Problem(pi, "Patient", "patient.unexpected_element");
        }

        // 患者番号：system が ZERO の名前空間のものがちょうど1つで、検査用の数字が合う。ほかの識別子は書かない。
        if (p.Identifier is not [{ System: ZeroFhirNamespaces.PatientNumber, Use: Identifier.IdentifierUse.Usual, Type: null, Period: null, Assigner: null } identifier]
            || !PatientStoredForm.TryParsePatientNumber(identifier.Value, out var parsedNumber))
        {
            Problem(pi, "Patient.identifier", "patient.patient_number");
        }
        else if (number is { } known && known != parsedNumber)
        {
            Problem(pi, "Patient.identifier", "patient.patient_number_changed");
        }
        else
        {
            number = parsedNumber;
        }

        // 氏名とカナ（保存の形とちょうど同じ文字列。空白をそろえない。8節）
        var name = ReadName(p, 0, "IDE", PatientStoredForm.IsName, pi, problems, out var nameParts);
        var kana = ReadName(p, 1, "SYL", PatientStoredForm.IsNameKana, pi, problems, out var kanaParts);
        if (p.Name.Count != 2)
        {
            Problem(pi, "Patient.name", "patient.name_count");
        }

        if ((nameParts is null) != (kanaParts is null))
        {
            Problem(pi, "Patient.name", "patient.name_parts_both_or_neither"); // ADR-0029
        }

        if (kana is not null && !PatientStoredForm.HasReadingKey(kana))
        {
            Problem(pi, "Patient.name", "patient.reading_key");
        }

        Sex? sex = p.Gender switch
        {
            AdministrativeGender.Male => Sex.Male,
            AdministrativeGender.Female => Sex.Female,
            AdministrativeGender.Other => Sex.Other,
            AdministrativeGender.Unknown => Sex.Unknown,
            _ => null,
        };
        if (sex is null)
        {
            Problem(pi, "Patient.gender", "patient.gender");
        }

        DateOnly birthDate = default;
        if (p.BirthDate is not { } birthText || !DatePattern().IsMatch(birthText)
            || !DateOnly.TryParseExact(birthText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out birthDate) || !PatientStoredForm.IsBirthDate(birthDate))
        {
            Problem(pi, "Patient.birthDate", "patient.birth_date");
        }

        string? postal = null;
        string? address = null;
        if (p.Address.Count > 1)
        {
            Problem(pi, "Patient.address", "patient.address_count");
        }
        else if (p.Address is [{ } a])
        {
            if (a.Use is not null || a.Type is not null || a.Line.Any() || a.City is not null || a.District is not null || a.State is not null || a.Country is not null || a.Period is not null
                || (a.PostalCode is null && a.Text is null))
            {
                Problem(pi, "Patient.address", "patient.address_shape");
            }

            if (a.PostalCode is { } pc)
            {
                // 「3桁-4桁」だけを受け、ハイフンを除いて保存の形（7桁）に戻す（5.1・8節）。
                if (PostalPattern().IsMatch(pc) && PatientStoredForm.IsPostalCode7(pc.Replace("-", string.Empty, StringComparison.Ordinal)))
                {
                    postal = pc.Replace("-", string.Empty, StringComparison.Ordinal);
                }
                else
                {
                    Problem(pi, "Patient.address.postalCode", "patient.postal_code_format");
                }
            }

            if (a.Text is { } t)
            {
                if (PatientStoredForm.IsAddress(t))
                {
                    address = t;
                }
                else
                {
                    Problem(pi, "Patient.address.text", "patient.address_text");
                }
            }
        }

        string? phone = null;
        if (p.Telecom.Count > 1)
        {
            Problem(pi, "Patient.telecom", "patient.telecom_count");
        }
        else if (p.Telecom is [{ } tc])
        {
            if (tc.System != ContactPoint.ContactPointSystem.Phone || tc.Use is not null || tc.Rank is not null || tc.Period is not null || !PatientStoredForm.IsPhone(tc.Value))
            {
                Problem(pi, "Patient.telecom", "patient.phone");
            }
            else
            {
                phone = tc.Value;
            }
        }

        if (p.Extension.Any(e => e.Url != ZeroFhirNamespaces.IdentityLinkSuspicion))
        {
            Problem(pi, "Patient.extension", "patient.unknown_extension"); // 知らない拡張は黙って捨てずに拒む（8節）
        }

        // ---- その版の Provenance ----
        var provenance = ReadProvenanceCommon(prov, provIndex, problems);
        if (prov.Id is not { } provId || !Guid.TryParseExact(provId, "D", out var versionRowId) || versionRowId == Guid.Empty || versionRowId.ToString("D") != provId)
        {
            Problem(provIndex, "Provenance.id", "provenance.id_format");
            versionRowId = Guid.Empty;
        }

        DemographicsChangeKind? kind = null;
        var codings = prov.Activity?.Coding ?? [];
        var operation = codings.Where(c => c.System == C.DataOperationSystem).ToList();
        var own = codings.Where(c => c.System == ZeroFhirNamespaces.DemographicsChangeKind).ToList();
        if (codings.Count != 2 || operation.Count != 1 || own.Count != 1 || prov.Activity?.Text is not null)
        {
            Problem(provIndex, "Provenance.activity", "patient.change_kind_codings");
        }
        else
        {
            kind = own[0].Code switch
            {
                "registration" => DemographicsChangeKind.Registration,
                "contact_update" => DemographicsChangeKind.ContactUpdate,
                "identity_correction" => DemographicsChangeKind.IdentityCorrection,
                _ => null,
            };

            // 版1 ⇔ 登録 ⇔ CREATE（DB の CHECK と同じ決まり。patients.md 4.3）
            var expectedOperation = kind == DemographicsChangeKind.Registration ? C.Create : C.Update;
            if (kind is null || (k == 1) != (kind == DemographicsChangeKind.Registration) || operation[0].Code != expectedOperation)
            {
                Problem(provIndex, "Provenance.activity", "patient.change_kind");
                kind = null;
            }
        }

        var reason = ReadReason(prov, provIndex, problems);
        if (kind == DemographicsChangeKind.IdentityCorrection && reason is null)
        {
            Problem(provIndex, "Provenance.reason", "patient.identity_correction_reason_required");
        }

        if (kind == DemographicsChangeKind.Registration && reason is not null)
        {
            Problem(provIndex, "Provenance.reason", "patient.registration_reason_not_allowed");
        }

        if (reason is not null && !PatientStoredForm.IsReason(reason))
        {
            Problem(provIndex, "Provenance.reason", "patient.reason_format");
        }

        if (provenance is { } pr && p.Meta?.LastUpdated != pr.Recorded)
        {
            Problem(pi, "Patient.meta.lastUpdated", "patient.last_updated"); // Provenance の recorded と同じ値（5.1）
        }

        if (problems.Count > before || provenance is not { } ok || name is null || kana is null || sex is null || kind is null)
        {
            return null;
        }

        return new DemographicsVersionSnapshot(versionRowId, k, kind.Value, name, kana, nameParts, kanaParts, birthDate, sex.Value, postal, address, phone, reason, ok.Recorded, ok.Agent);
    }

    private static string? ReadName(Patient p, int position, string representation, Func<string?, bool> isStored, int pi, List<FhirInterchangeProblem> problems, out PatientNameParts? parts)
    {
        parts = null;
        if (p.Name.Count <= position)
        {
            problems.Add(new FhirInterchangeProblem(pi, "Patient.name", "patient.name_missing"));
            return null;
        }

        var name = p.Name[position];
        var location = "Patient.name";
        if (name.Use != HumanName.NameUse.Official || name.Prefix.Any() || name.Suffix.Any() || name.Period is not null
            || name.Extension is not [{ Url: C.NameRepresentation, Value: Code { Value: var code } }] || code != representation)
        {
            problems.Add(new FhirInterchangeProblem(pi, location, "patient.name_shape"));
            return null;
        }

        if (!isStored(name.Text))
        {
            problems.Add(new FhirInterchangeProblem(pi, location, "patient.name_text"));
            return null;
        }

        var given = name.Given.ToList();
        if (name.Family is null && given.Count == 0)
        {
            return name.Text;
        }

        if (name.Family is not { } family || given is not [{ } g])
        {
            problems.Add(new FhirInterchangeProblem(pi, location, "patient.name_parts_shape"));
            return null;
        }

        var candidate = new PatientNameParts(family, g);
        if (!candidate.Matches(name.Text!))
        {
            problems.Add(new FhirInterchangeProblem(pi, location, "patient.name_parts_mismatch")); // 姓＋全角空白＋名＝1つの文字列（ADR-0029）
            return null;
        }

        parts = candidate;
        return name.Text;
    }

    private static IdentityLinkSnapshot? ReadSuspicion(Extension ext, PatientId self, int pi, List<FhirInterchangeProblem> problems)
    {
        const string location = "Patient.extension";
        void Problem(string rule) => problems.Add(new FhirInterchangeProblem(pi, location, rule));
        if (ext.Value is not null)
        {
            Problem("suspicion.value_not_allowed");
            return null;
        }

        var byUrl = new Dictionary<string, DataType?>(StringComparer.Ordinal);
        foreach (var part in ext.Extension)
        {
            if (part.Url is null || !SuspicionParts.Contains(part.Url) || byUrl.ContainsKey(part.Url) || part.Extension.Count > 0)
            {
                Problem("suspicion.unknown_or_duplicate_part");
                return null;
            }

            byUrl[part.Url] = part.Value;
        }

        T? Get<T>(string url)
            where T : DataType => byUrl.TryGetValue(url, out var v) ? v as T : null;

        var linkId = Get<Id>("linkId")?.Value;
        var other = ReadReference(Get<ResourceReference>("other"), "Patient");
        var generation = Get<PositiveInt>("generation")?.Value;
        var reason = Get<FhirString>("reason")?.Value;
        var created = ReadDateTime(Get<FhirDateTime>("created"));
        var createdBy = ReadReference(Get<ResourceReference>("createdBy"), "Practitioner");
        if (linkId is null || !Guid.TryParseExact(linkId, "D", out var linkGuid) || linkGuid.ToString("D") != linkId || other is not { } otherGuid || otherGuid == self.Value
            || generation is not ( >= 1) || reason is null || !PatientStoredForm.IsReason(reason) || created is not { } createdAt || createdBy is not { } createdByGuid)
        {
            Problem("suspicion.required_part");
            return null;
        }

        var removedPresent = RemovalParts.Count(byUrl.ContainsKey);
        IdentityLinkRemovalSnapshot? removal = null;
        if (removedPresent == 3)
        {
            var removedAt = ReadDateTime(Get<FhirDateTime>("removed"));
            var removalReason = Get<FhirString>("removalReason")?.Value;
            var removedBy = ReadReference(Get<ResourceReference>("removedBy"), "Practitioner");
            if (removedAt is not { } at || removalReason is null || !PatientStoredForm.IsReason(removalReason) || removedBy is not { } by)
            {
                Problem("suspicion.removal_part");
                return null;
            }

            removal = new IdentityLinkRemovalSnapshot(removalReason, at, StaffId.From(by));
        }
        else if (removedPresent != 0)
        {
            Problem("suspicion.removal_all_or_none"); // 外した記録の3つは全部あるか全部ないか（4.3）
            return null;
        }

        return new IdentityLinkSnapshot(linkGuid, PatientId.From(otherGuid), generation.Value, reason, createdAt, StaffId.From(createdByGuid), removal);
    }

    // ---- 記録 ----

    private static RecordInterchangeSnapshot? ReadRecord(List<Item> group, PatientId patientId, List<DemographicsVersionSnapshot> patientVersions, List<FhirInterchangeProblem> problems)
    {
        var before = problems.Count;
        void Problem(int entry, string location, string rule) => problems.Add(new FhirInterchangeProblem(entry, location, rule));
        var first = group[0].Index;
        var key = group[0].Key;
        if (!Guid.TryParseExact(key, "D", out var recordGuid) || recordGuid == Guid.Empty || recordGuid.ToString("D") != key)
        {
            Problem(first, "DocumentReference.id", "record.id_format");
            return null;
        }

        // 並び：DocumentReference（版 k）→ その版の Provenance を版の昇順に、取消の Provenance は最後（5.1）。
        var voidingItems = group.Where(x => x.Kind == Kind.VoidingProvenance).ToList();
        var body = voidingItems.Count == 0 ? group : group.Take(group.Count - 1).ToList();
        if (voidingItems.Count > 1 || (voidingItems.Count == 1 && group[^1].Kind != Kind.VoidingProvenance) || body.Count == 0 || body.Count % 2 != 0)
        {
            Problem(first, "Bundle.entry", "bundle.entry_order");
            return null;
        }

        var count = body.Count / 2;
        for (var k = 1; k <= count; k++)
        {
            var d = body[(2 * k) - 2];
            var dp = body[(2 * k) - 1];
            if (d.Kind != Kind.Document || dp.Kind != Kind.DocumentProvenance || dp.Version != d.Version)
            {
                Problem(d.Index, "Bundle.entry", "bundle.entry_order");
                return null;
            }

            if (d.Version != k)
            {
                Problem(d.Index, "DocumentReference.meta.versionId", "record.version_sequence");
                return null;
            }
        }

        var voidingItem = voidingItems.SingleOrDefault();
        var voided = voidingItem is not null;
        EncounterId? encounter = null;
        StaffId? author = null;
        DateTimeOffset? createdAt = null;
        var versions = new List<RecordVersionSnapshot>();
        for (var k = 1; k <= count; k++)
        {
            var di = body[(2 * k) - 2].Index;
            var pi = body[(2 * k) - 1].Index;
            var doc = (DocumentReference)body[(2 * k) - 2].Resource;
            var prov = (Provenance)body[(2 * k) - 1].Resource;

            if (doc.Meta?.Profile.ToList() is not [C.JpDocumentReferenceProfile])
            {
                Problem(di, "DocumentReference.meta.profile", "record.profile");
            }

            if (doc.MasterIdentifier is not null || doc.Identifier.Count > 0 || doc.Category.Count > 0 || doc.Custodian is not null || doc.Description is not null
                || doc.SecurityLabel.Count > 0 || doc.Context?.Event.Count > 0 || doc.Context?.FacilityType is not null || doc.Context?.PracticeSetting is not null
                || doc.Context?.SourcePatientInfo is not null || doc.Context?.Related.Count > 0)
            {
                Problem(di, "DocumentReference", "record.unexpected_element");
            }

            if (doc.Type?.Coding is not [{ System: C.LoincSystem, Code: C.ProgressNoteCode }])
            {
                Problem(di, "DocumentReference.type", "record.type");
            }

            // subject：Bundle の患者の、確定した時点の版（別の患者の記録を受け付けない。8節）
            var subject = doc.Subject?.Reference?.Split('/');
            if (subject is not ["Patient", var sid, "_history", var sv] || sid != patientId.Value.ToString("D") || !VersionPattern().IsMatch(sv)
                || !int.TryParse(sv, NumberStyles.None, CultureInfo.InvariantCulture, out var subjectVersion) || subjectVersion < 1 || subjectVersion > patientVersions.Count)
            {
                Problem(di, "DocumentReference.subject", "record.subject_patient");
                subjectVersion = 0;
            }

            var enc = doc.Context?.Encounter is [{ } encRef] ? ReadReference(encRef, "Encounter") : null;
            if (enc is not { } encGuid || (encounter is { } e && e.Value != encGuid))
            {
                Problem(di, "DocumentReference.context.encounter", "record.encounter");
            }
            else
            {
                encounter = EncounterId.From(encGuid);
            }

            var clinicalAt = ReadDateTime(doc.Context?.Period?.StartElement);
            if (clinicalAt is null || doc.Context?.Period?.End is not null)
            {
                Problem(di, "DocumentReference.context.period", "record.clinical_at");
            }

            var docAuthor = doc.Author is [{ } aRef] ? ReadReference(aRef, "Practitioner") : null;
            if (docAuthor is not { } authorGuid || (author is { } au && au.Value != authorGuid))
            {
                Problem(di, "DocumentReference.author", "record.author");
            }
            else
            {
                author = StaffId.From(authorGuid);
            }

            var finalizedBy = ReadReference(doc.Authenticator, "Practitioner");
            if (finalizedBy is null)
            {
                Problem(di, "DocumentReference.authenticator", "record.finalized_by");
            }

            if (doc.Date is null)
            {
                Problem(di, "DocumentReference.date", "record.finalized_at");
            }

            if (doc.DocStatus != (k == 1 ? CompositionStatus.Final : CompositionStatus.Amended))
            {
                Problem(di, "DocumentReference.docStatus", "record.doc_status");
            }

            var expectedStatus = voided ? DocumentReferenceStatus.EnteredInError : k == count ? DocumentReferenceStatus.Current : DocumentReferenceStatus.Superseded;
            if (doc.Status != expectedStatus)
            {
                Problem(di, "DocumentReference.status", "record.status"); // 取消の Provenance があるときだけ entered-in-error（5.3）
            }

            if (k == 1 ? doc.RelatesTo.Count != 0
                : doc.RelatesTo is not [{ Code: DocumentRelationshipType.Replaces, Target.Reference: { } rt }] || rt != "DocumentReference/" + key + "/_history/" + (k - 1).ToString(CultureInfo.InvariantCulture))
            {
                Problem(di, "DocumentReference.relatesTo", "record.relates_to");
            }

            var texts = ReadContent(doc, voided, di, problems, out var creation);
            if (creation is { } c)
            {
                if (createdAt is { } known && known != c)
                {
                    Problem(di, "DocumentReference.content.attachment.creation", "record.created_at");
                }

                createdAt = c;
            }

            // その版の Provenance：id は名前から作った値、recorded は確定日時、agent は確定者、activity は CREATE（版1）か UPDATE
            var provenance = ReadProvenanceCommon(prov, pi, problems);
            if (prov.Id != C.RecordVersionProvenanceId(recordGuid, k).ToString("D"))
            {
                Problem(pi, "Provenance.id", "record.provenance_id");
            }

            if (prov.Activity?.Coding is not [{ System: C.DataOperationSystem, Code: var op }] || op != (k == 1 ? C.Create : C.Update) || prov.Activity.Text is not null)
            {
                Problem(pi, "Provenance.activity", "record.provenance_activity");
            }

            if (provenance is { } pr && (pr.Recorded != doc.Date || finalizedBy is not { } fb || pr.Agent.Value != fb))
            {
                Problem(pi, "Provenance.agent", "record.provenance_matches_document");
            }

            var reason = ReadReason(prov, pi, problems);
            if ((k == 1) != (reason is null))
            {
                Problem(pi, "Provenance.reason", "record.correction_reason");
            }

            if (problems.Count == before && texts is not null && clinicalAt is { } ca && finalizedBy is { } fby && doc.Date is { } date)
            {
                versions.Add(new RecordVersionSnapshot(k, reason, texts[0], texts[1], texts[2], texts[3], ca, date, StaffId.From(fby), subjectVersion));
            }
        }

        RecordVoidingSnapshot? voiding = null;
        if (voidingItem is not null)
        {
            var prov = (Provenance)voidingItem.Resource;
            var vi = voidingItem.Index;
            var provenance = ReadProvenanceCommon(prov, vi, problems);
            if (voidingItem.Version != count)
            {
                Problem(vi, "Provenance.target", "record.voided_version"); // 取り消すのは確定した最新の版
            }

            if (prov.Activity?.Coding is not [{ System: C.DataOperationSystem, Code: C.Nullify }] || prov.Activity.Text is not null)
            {
                Problem(vi, "Provenance.activity", "record.voiding_activity");
            }

            var reason = ReadReason(prov, vi, problems);
            if (reason is null)
            {
                Problem(vi, "Provenance.reason", "record.voiding_reason");
            }

            if (provenance is { } pr && reason is not null)
            {
                voiding = new RecordVoidingSnapshot(voidingItem.Version, reason, pr.Recorded, pr.Agent);
            }
        }

        if (problems.Count > before || encounter is not { } encounterId || author is not { } authorId || createdAt is not { } created || versions.Count != count)
        {
            return null;
        }

        return new RecordInterchangeSnapshot(RecordId.From(recordGuid), patientId, encounterId, ClinicalRecordType.PhysicianSoap, authorId, created, versions, voiding);
    }

    private static string[]? ReadContent(DocumentReference doc, bool voided, int di, List<FhirInterchangeProblem> problems, out DateTimeOffset? creation)
    {
        creation = null;
        var before = problems.Count;
        if (doc.Content.Count != 4)
        {
            problems.Add(new FhirInterchangeProblem(di, "DocumentReference.content", "record.content_count"));
            return null;
        }

        var texts = new string[4];
        for (var i = 0; i < 4; i++)
        {
            var content = doc.Content[i];
            var a = content.Attachment;
            if (content.Format is not null || a is null)
            {
                problems.Add(new FhirInterchangeProblem(di, "DocumentReference.content", "record.content_shape"));
                continue;
            }

            if (a.Title != C.SoapTitles[i])
            {
                problems.Add(new FhirInterchangeProblem(di, "DocumentReference.content.attachment.title", "record.attachment_title"));
            }

            if (!string.Equals(a.ContentType, C.SoapContentType, StringComparison.Ordinal))
            {
                problems.Add(new FhirInterchangeProblem(di, "DocumentReference.content.attachment.contentType", "record.content_type"));
            }

            if (a.Language is not null || a.Url is not null || a.Size is not null || a.Hash is not null)
            {
                problems.Add(new FhirInterchangeProblem(di, "DocumentReference.content.attachment", "record.attachment_shape"));
            }

            var at = ReadDateTime(a.CreationElement);
            if (at is null || (creation is { } c && c != at))
            {
                problems.Add(new FhirInterchangeProblem(di, "DocumentReference.content.attachment.creation", "record.created_at"));
            }
            else
            {
                creation = at;
            }

            if (a.Data is null)
            {
                texts[i] = string.Empty;
            }
            else if (voided)
            {
                problems.Add(new FhirInterchangeProblem(di, "DocumentReference.content.attachment.data", "record.voided_body_present")); // 取消した記録は本文を出さない（3.5 の甲2）
            }
            else
            {
                try
                {
                    texts[i] = StrictUtf8.GetString(a.Data);
                    if (texts[i].Length == 0)
                    {
                        problems.Add(new FhirInterchangeProblem(di, "DocumentReference.content.attachment.data", "record.empty_data"));
                    }
                }
                catch (DecoderFallbackException)
                {
                    problems.Add(new FhirInterchangeProblem(di, "DocumentReference.content.attachment.data", "record.data_utf8"));
                }
            }
        }

        return problems.Count > before ? null : texts;
    }

    // ---- 共通 ----

    private sealed record ProvenanceCommon(DateTimeOffset Recorded, StaffId Agent);

    /// <summary>Provenance の共通の形：recorded があり、agent が1人（author の Practitioner）。ほかの要素は書かない。</summary>
    private static ProvenanceCommon? ReadProvenanceCommon(Provenance prov, int index, List<FhirInterchangeProblem> problems)
    {
        var before = problems.Count;
        if (prov.Occurred is not null || prov.Policy.Any() || prov.Location is not null || prov.Entity.Count > 0 || prov.Signature.Count > 0)
        {
            problems.Add(new FhirInterchangeProblem(index, "Provenance", "provenance.unexpected_element"));
        }

        if (prov.Recorded is not { } recorded)
        {
            problems.Add(new FhirInterchangeProblem(index, "Provenance.recorded", "provenance.recorded"));
            recorded = default;
        }

        Guid? agent = null;
        if (prov.Agent is not [{ Role.Count: 0, OnBehalfOf: null } a] || a.Type?.Coding is not [{ System: C.ParticipantTypeSystem, Code: "author" }]
            || (agent = ReadReference(a.Who, "Practitioner")) is null)
        {
            problems.Add(new FhirInterchangeProblem(index, "Provenance.agent", "provenance.agent"));
        }

        return problems.Count > before || agent is not { } staff ? null : new ProvenanceCommon(recorded, StaffId.From(staff));
    }

    /// <summary>理由（reason[0].text）。なければ null。text だけの1つを受ける。</summary>
    private static string? ReadReason(Provenance prov, int index, List<FhirInterchangeProblem> problems)
    {
        if (prov.Reason.Count == 0)
        {
            return null;
        }

        if (prov.Reason is not [{ Coding.Count: 0, Text: { Length: > 0 } text }])
        {
            problems.Add(new FhirInterchangeProblem(index, "Provenance.reason", "provenance.reason_shape"));
            return null;
        }

        return text;
    }

    /// <summary><c>{種類}/{Guid}</c> の参照の Guid（小文字の "D" の書式だけ）。</summary>
    private static Guid? ReadReference(ResourceReference? reference, string type)
    {
        if (reference is not { Reference: { } r, Identifier: null, Display: null } || !r.StartsWith(type + "/", StringComparison.Ordinal))
        {
            return null;
        }

        var id = r[(type.Length + 1)..];
        return Guid.TryParseExact(id, "D", out var g) && g != Guid.Empty && g.ToString("D") == id ? g : null;
    }

    /// <summary>日時（秒と時差まであるもの）。秒より下の桁は落とさずに読む。</summary>
    private static DateTimeOffset? ReadDateTime(FhirDateTime? value) =>
        value?.Value is { } text && DateTimePattern().IsMatch(text)
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;

    /// <summary>
    /// 拡張と、正規URLの土台で始まる system を、リソースの全体で確かめる（8節。知らない拡張・知らないコード体系は黙って捨てずに拒む）。
    /// 受けるのは、Patient の印の拡張（形は <see cref="ReadSuspicion"/> で確かめる）と、HumanName の氏名の表記の拡張だけ。modifierExtension は受けない。
    /// </summary>
    private static void WalkExtensionsAndSystems(Bundle bundle, List<FhirInterchangeProblem> problems)
    {
        for (var i = 0; i < bundle.Entry.Count; i++)
        {
            if (bundle.Entry[i].Resource is { } resource)
            {
                Walk(resource, null, i, resource.TypeName, problems);
            }
        }

        if (bundle.Identifier is not null || bundle.Link.Count > 0 || bundle.Signature is not null || bundle.Total is not null)
        {
            problems.Add(new FhirInterchangeProblem(null, "Bundle", "bundle.unexpected_element"));
        }
    }

    private static void Walk(Base node, Base? parent, int entry, string type, List<FhirInterchangeProblem> problems)
    {
        switch (node)
        {
            case Extension ext:
                var allowed = (parent is Patient && ext.Url == ZeroFhirNamespaces.IdentityLinkSuspicion)
                              || (parent is HumanName && ext.Url == C.NameRepresentation)
                              || (parent is Extension { Url: ZeroFhirNamespaces.IdentityLinkSuspicion } && ext.Url is { } partUrl && SuspicionParts.Contains(partUrl));
                if (!allowed)
                {
                    problems.Add(new FhirInterchangeProblem(entry, type + ".extension", "resource.unknown_extension"));
                    return;
                }

                break;
            case Coding { System: { } system } when system.StartsWith(ZeroFhirCanonical.Base, StringComparison.Ordinal) && system != ZeroFhirNamespaces.DemographicsChangeKind:
                problems.Add(new FhirInterchangeProblem(entry, type + ".system", "resource.unknown_code_system"));
                break;
            case Identifier { System: { } system } when system.StartsWith(ZeroFhirCanonical.Base, StringComparison.Ordinal) && system != ZeroFhirNamespaces.PatientNumber:
                problems.Add(new FhirInterchangeProblem(entry, type + ".identifier.system", "resource.unknown_identifier_system"));
                break;
        }

        if (node is DomainResource { ModifierExtension.Count: > 0 } || node is BackboneElement { ModifierExtension.Count: > 0 })
        {
            problems.Add(new FhirInterchangeProblem(entry, type + ".modifierExtension", "resource.modifier_extension"));
        }

        foreach (var (_, value) in node.EnumerateElements())
        {
            switch (value)
            {
                case Base child:
                    Walk(child, node, entry, type, problems);
                    break;
                case IEnumerable list and not string:
                    foreach (var item in list)
                    {
                        if (item is Base b)
                        {
                            Walk(b, node, entry, type, problems);
                        }
                    }

                    break;
            }
        }
    }

    [GeneratedRegex("^[1-9][0-9]{0,8}$")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$")]
    private static partial Regex DatePattern();

    [GeneratedRegex("^[0-9]{3}-[0-9]{4}$")]
    private static partial Regex PostalPattern();

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\\.[0-9]{1,7})?(Z|[+-][0-9]{2}:[0-9]{2})$")]
    private static partial Regex DateTimePattern();
}
