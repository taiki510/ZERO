using System.Globalization;
using System.Text;
using System.Text.Json;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Zero.CareSupport.Core;
using Zero.Contracts.FhirRead;

namespace Zero.CareSupport.Fhir;

/// <summary>
/// FHIR の検索の値を組み立てる唯一の関数（docs/specs/fhir-read-api.md 10.2節、#326 の対策3）。FHIR の検索の値で意味を持つ \ , | $ を \ で逃がす（\ を最初に）。
/// token（system|value）は、system と value に別々に逃がしをかけてから | でつなぐ。URL の符号化はしない（HTTP の運び方の実装の中だけで行う）。
/// </summary>
public static class FhirSearchValues
{
    public static string Escape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var result = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c is '\\' or ',' or '|' or '$')
            {
                result.Append('\\');
            }

            result.Append(c);
        }

        return result.ToString();
    }

    public static string Token(string system, string value) => Escape(system) + "|" + Escape(value);
}

/// <summary>
/// 連携元の口を FHIR の REST の読みで実装する（fhir-read-api.md 10.1節）。運び方は <see cref="IFhirReadPort"/>（同じプロセスでは本体の読みの口。
/// HTTP の連携元を作るときは、同じクラスに HTTP の実装を渡す）。応答の JSON は架空の連携元と同じく厳しい読み方で読み直す（care-followup.md 4.3節）。
/// 200 でない応答・読み直せない応答・続きのページ（Bundle.link の next）のある searchset は「連携元が読めない」（読めた分も使わない。6.1 の4）。
/// 1件のリソースの形の崩れは、その患者の記録の形の崩れ（既存の扱い）。
/// </summary>
public sealed class FhirRestClinicalSource : IClinicalSource
{
    private static readonly JsonSerializerOptions StrictFhir = new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector);

    private readonly IFhirReadPort _port;
    private readonly string _patientIdentifierSystem;

    public FhirRestClinicalSource(IFhirReadPort port, string patientIdentifierSystem)
    {
        ArgumentNullException.ThrowIfNull(port);
        ArgumentException.ThrowIfNullOrWhiteSpace(patientIdentifierSystem);
        _port = port;
        _patientIdentifierSystem = patientIdentifierSystem;
    }

    public async Task<SourcePatientLookup> FindPatientAsync(SourcePatientKey key, CancellationToken cancellationToken)
    {
        if (!string.Equals(key.System, _patientIdentifierSystem, StringComparison.Ordinal))
        {
            return new SourcePatientLookup(SourceState.KeySystemMismatch, null);
        }

        var bundle = await SearchAsync("Patient", [new("identifier", FhirSearchValues.Token(key.System, key.Value))], cancellationToken);
        var matches = Resources<Patient>(bundle).Where(p => FhirFacts.HasIdentifier(p, key)).ToList();
        if (matches.Count == 0)
        {
            return new SourcePatientLookup(SourceState.NotFound, null);
        }

        if (matches.Count > 1)
        {
            return new SourcePatientLookup(SourceState.Ambiguous, null);
        }

        SourcePatientRecord record;
        try
        {
            record = FhirFacts.ToRecord(matches[0], key);
        }
        catch (ClinicalSourceRecordMalformedException)
        {
            return new SourcePatientLookup(SourceState.Malformed, null);
        }

        var state = record.Facts.Deceased ? SourceState.Deceased : !record.Facts.Active ? SourceState.Inactive : SourceState.Readable;
        return new SourcePatientLookup(state, record);
    }

    public async Task<IReadOnlyList<AppointmentFact>> ReadAppointmentsAsync(SourcePatientHandle patient, DateOnly since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patient);
        var bundle = await SearchAsync("Appointment", PatientScoped(patient, since), cancellationToken);
        var reference = "Patient/" + patient.SourceId;
        return Resources<Appointment>(bundle)
            .Where(a => a.Participant.Any(p => string.Equals(p.Actor?.Reference, reference, StringComparison.Ordinal)))
            .Select(FhirFacts.ToFact).OfType<AppointmentFact>().Where(f => f.StartDate >= since).ToList();
    }

    public async Task<IReadOnlyList<EncounterFact>> ReadEncountersAsync(SourcePatientHandle patient, DateOnly since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patient);
        var bundle = await SearchAsync("Encounter", PatientScoped(patient, since), cancellationToken);
        var reference = "Patient/" + patient.SourceId;
        return Resources<Encounter>(bundle)
            .Where(e => string.Equals(e.Subject?.Reference, reference, StringComparison.Ordinal))
            .Select(FhirFacts.ToFact).OfType<EncounterFact>().Where(f => f.StartDate >= since).ToList();
    }

    private static List<KeyValuePair<string, string>> PatientScoped(SourcePatientHandle patient, DateOnly since) =>
    [
        new("patient", FhirSearchValues.Escape(patient.SourceId)),
        new("date", "ge" + since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
    ];

    private async Task<Bundle> SearchAsync(string resourceType, IReadOnlyList<KeyValuePair<string, string>> parameters, CancellationToken cancellationToken)
    {
        var response = await _port.ReadAsync(new FhirReadRequest(resourceType, null, parameters), cancellationToken);
        if (response.StatusCode != 200)
        {
            throw new ClinicalSourceUnavailableException("連携元が読みの要求に成功の応答を返しませんでした。");
        }

        Bundle? bundle;
        try
        {
            bundle = JsonSerializer.Deserialize<Bundle>(response.Json, StrictFhir);
        }
        catch (Exception ex) when (ex is DeserializationFailedException or JsonException or FormatException)
        {
            throw new ClinicalSourceUnavailableException("連携元の応答を FHIR の Bundle として読めません。", ex);
        }

        if (bundle is null || bundle.Type != Bundle.BundleType.Searchset)
        {
            throw new ClinicalSourceUnavailableException("連携元の応答が searchset の Bundle ではありません。");
        }

        // 続きのページがあれば読めないとする。続きを読まずに進むと、2ページ目にある最後の予定を見落として抽出から漏れるため（10.1節）。
        if (bundle.Link.Any(l => string.Equals(l.Relation, "next", StringComparison.Ordinal)))
        {
            throw new ClinicalSourceUnavailableException("連携元の検索の結果に続きのページがあります。");
        }

        if (bundle.Entry.Any(e => e.Resource is null || !string.Equals(e.Resource.TypeName, resourceType, StringComparison.Ordinal)))
        {
            throw new ClinicalSourceUnavailableException("連携元の検索の結果に、求めた種類でないリソースがあります。");
        }

        return bundle;
    }

    private static IEnumerable<T> Resources<T>(Bundle bundle)
        where T : Resource => bundle.Entry.Select(e => e.Resource).OfType<T>();
}
