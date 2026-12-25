using System.Globalization;
using System.Text;
using System.Text.Json;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Zero.CareSupport.Core;
using Zero.Contracts.FhirRead;
using Zero.Kernel.Fhir;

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
/// 結果に求めた患者でないリソースがあれば、黙って除かずに「連携元が読めない」（fhir-read-batch.md 8.2 の5、AC6）。
/// 1件のリソースの形の崩れは、その患者の記録の形の崩れ（既存の扱い）。
/// 束の読み（<see cref="FindPatientsAsync"/>・<see cref="ReadHistoriesAsync"/>）は、患者 <see cref="MaxPatientsPerBatch"/> 人ずつの束にして
/// <see cref="IFhirReadPort.ReadBatchAsync"/> を順に1つずつ呼ぶ（fhir-read-batch.md 8.1節）。束の応答は 8.2 の1〜5をすべて確かめる。
/// </summary>
public sealed class FhirRestClinicalSource : IClinicalSource
{
    /// <summary>1つの束に入れる患者の数（fhir-read-batch.md 8.1節）。履歴は1人につき予定と受診の2つの entry なので、束あたり最大 200（本体の上限 MaxBatchEntries と同じ）。</summary>
    public const int MaxPatientsPerBatch = 100;

    private static readonly string LabCategory = FhirSearchValues.Token(ZeroFhirNamespaces.DiagnosticServiceSection, ZeroFhirNamespaces.LaboratoryCategoryCode);

    private static readonly string FollowUpCategory = FhirSearchValues.Token(ZeroFhirNamespaces.AppointmentReason, ZeroFhirNamespaces.FollowUpCategoryCode);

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
        if (!SystemMatches(key))
        {
            return new SourcePatientLookup(SourceState.KeySystemMismatch, null);
        }

        var response = await _port.ReadAsync(PatientRequest(key), cancellationToken);
        return LookupOf(SearchSetOf(response, "Patient"), key);
    }

    public async Task<int> CountSimilarPatientsAsync(string? kana, DateOnly? birthDate, CancellationToken cancellationToken)
    {
        if (kana is null && birthDate is null)
        {
            throw new ArgumentException("読みか生年月日のどちらかが要ります。", nameof(kana));
        }

        var parameters = new List<KeyValuePair<string, string>>(3);
        if (kana is not null)
        {
            parameters.Add(new("phonetic", FhirSearchValues.Escape(kana)));
        }

        if (birthDate is { } birth)
        {
            parameters.Add(new("birthdate", birth.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        parameters.Add(new("_summary", "count"));

        // 束には入れない（本体が束での件数の検索を断る。care-enrollment.md 5節）。
        var bundle = SearchSetOf(await _port.ReadAsync(new FhirReadRequest("Patient", null, parameters), cancellationToken), "Patient");
        if (bundle.Entry.Count != 0 || bundle.Total is not { } total || total < 0)
        {
            throw new ClinicalSourceUnavailableException("連携元の件数の検索の応答が、件数だけの形ではありません。");
        }

        return total;
    }

    public async Task<IReadOnlyList<AppointmentFact>> ReadAppointmentsAsync(SourcePatientHandle patient, DateOnly since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patient);
        var response = await _port.ReadAsync(PatientScoped("Appointment", patient, since), cancellationToken);
        return AppointmentsOf(SearchSetOf(response, "Appointment"), patient, since);
    }

    public async Task<IReadOnlyList<EncounterFact>> ReadEncountersAsync(SourcePatientHandle patient, DateOnly since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patient);
        var response = await _port.ReadAsync(PatientScoped("Encounter", patient, since), cancellationToken);
        return EncountersOf(SearchSetOf(response, "Encounter"), patient, since);
    }

    /// <summary>
    /// 束の患者の引き（fhir-read-batch.md 8.1節）。system が構成と違う鍵は束に入れずに KeySystemMismatch。残りを 100人ずつの束にする。
    /// 元の並びに戻した後、i 番目の結果が i 番目の鍵に答えていることを照らす（8.4 の (1)）。
    /// </summary>
    public async Task<IReadOnlyList<SourcePatientKeyedLookup>> FindPatientsAsync(IReadOnlyList<SourcePatientKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var results = new SourcePatientKeyedLookup?[keys.Count];
        var sent = new List<int>(keys.Count);
        for (var i = 0; i < keys.Count; i++)
        {
            if (SystemMatches(keys[i]))
            {
                sent.Add(i);
            }
            else
            {
                results[i] = new SourcePatientKeyedLookup(keys[i], new SourcePatientLookup(SourceState.KeySystemMismatch, null));
            }
        }

        foreach (var chunk in sent.Chunk(MaxPatientsPerBatch))
        {
            var requests = chunk.Select(i => PatientRequest(keys[i])).ToList();
            var bundles = await BatchAsync(requests, cancellationToken);
            for (var j = 0; j < chunk.Length; j++)
            {
                var key = keys[chunk[j]];
                results[chunk[j]] = new SourcePatientKeyedLookup(key, LookupOf(bundles[j], key));
            }
        }

        return EnsureAnswersKeys(keys, results);
    }

    /// <summary>
    /// 束の履歴の読み（8.1節）。100人ずつの束にし、1人につき予定と受診の2つの entry を並べる。1人の形の崩れはその人だけ Malformed。
    /// 元の並びに戻した後、i 番目の結果が i 番目の患者に答えていることを照らす（8.4 の (1)）。
    /// </summary>
    public async Task<IReadOnlyList<SourcePatientHistory>> ReadHistoriesAsync(IReadOnlyList<SourcePatientHandle> patients, DateOnly since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        var results = new SourcePatientHistory?[patients.Count];
        var indexes = Enumerable.Range(0, patients.Count).ToArray();
        foreach (var chunk in indexes.Chunk(MaxPatientsPerBatch))
        {
            var requests = new List<FhirReadRequest>(chunk.Length * 2);
            foreach (var i in chunk)
            {
                ArgumentNullException.ThrowIfNull(patients[i], nameof(patients));
                requests.Add(PatientScoped("Appointment", patients[i], since));
                requests.Add(PatientScoped("Encounter", patients[i], since));
            }

            var bundles = await BatchAsync(requests, cancellationToken);
            for (var j = 0; j < chunk.Length; j++)
            {
                var patient = patients[chunk[j]];
                SourcePatientHistory history;
                try
                {
                    // 8.2 の5（別の患者のリソース）は ClinicalSourceUnavailableException で、ここでは受けない（束全体が読めない）。
                    history = new SourcePatientHistory.Read(patient, AppointmentsOf(bundles[2 * j], patient, since), EncountersOf(bundles[(2 * j) + 1], patient, since));
                }
                catch (ClinicalSourceRecordMalformedException)
                {
                    history = new SourcePatientHistory.Malformed(patient);
                }

                results[chunk[j]] = history;
            }
        }

        return EnsureAnswersPatients(patients, results);
    }

    /// <summary>
    /// 検査の指示と結果の有無の読み（docs/specs/missed-lab-follow-up.md 4.4）。全員の指示を先に読み終えてから、生きている指示のある患者だけの報告を読む。
    /// どちらも100人ずつの束で、応答の確かめ（件数・位置・続きのページ・種類）は予定・受診と同じ関数を通す。
    /// </summary>
    public async Task<IReadOnlyList<SourceLabHistory>> ReadLabHistoriesAsync(IReadOnlyList<SourcePatientHandle> patients, DateOnly since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        var results = new SourceLabHistory?[patients.Count];
        var orders = new LabOrderSet?[patients.Count];
        foreach (var chunk in Enumerable.Range(0, patients.Count).Chunk(MaxPatientsPerBatch))
        {
            var requests = new List<FhirReadRequest>(chunk.Length * 2);
            foreach (var i in chunk)
            {
                ArgumentNullException.ThrowIfNull(patients[i], nameof(patients));
                requests.Add(LabScoped("ServiceRequest", patients[i], "authored", since));
                requests.Add(LabScoped("ServiceRequest", patients[i], "occurrence", since));
            }

            var bundles = await BatchAsync(requests, cancellationToken);
            for (var j = 0; j < chunk.Length; j++)
            {
                // 別の患者の指示が混ざっていれば、束全体が読めない（ClinicalSourceUnavailableException。ここでは受けない）。
                var patient = patients[chunk[j]];
                var authored = OrdersOf(bundles[2 * j], patient);
                var occurring = OrdersOf(bundles[(2 * j) + 1], patient);
                try
                {
                    orders[chunk[j]] = LabOrderSet.Merge(authored.Concat(occurring), since);
                }
                catch (ClinicalSourceRecordMalformedException)
                {
                    results[chunk[j]] = new SourceLabHistory.Malformed(patient);
                }
            }
        }

        foreach (var chunk in Enumerable.Range(0, patients.Count).Where(i => orders[i]?.ReportsFrom is not null).Chunk(MaxPatientsPerBatch))
        {
            var bundles = await BatchAsync(chunk.Select(i => LabScoped("DiagnosticReport", patients[i], "date", orders[i]!.ReportsFrom!.Value)).ToList(), cancellationToken);
            for (var j = 0; j < chunk.Length; j++)
            {
                var patient = patients[chunk[j]];
                var reports = ReportsOf(bundles[j], patient);
                try
                {
                    results[chunk[j]] = orders[chunk[j]]!.With(patient, reports);
                }
                catch (ClinicalSourceRecordMalformedException)
                {
                    results[chunk[j]] = new SourceLabHistory.Malformed(patient);
                }
            }
        }

        for (var i = 0; i < patients.Count; i++)
        {
            results[i] ??= orders[i]?.With(patients[i], null);
        }

        return EnsureAnswersPatients(patients, results);
    }

    /// <summary>
    /// 次回の目安の読み（docs/specs/next-visit-follow-up.md 4.5節）。全員の目安を読み終えてから、基にする目安が予定を読んだ範囲より古い患者だけの予定を、基準の日から読み直す。
    /// どちらも100人ずつの束で、応答の確かめは予定・受診・検査と同じ関数を通す（読み直した予定も、別の患者のものが混ざれば連携元が読めない）。
    /// </summary>
    public async Task<IReadOnlyList<SourceNextVisitHistory>> ReadNextVisitGuidesAsync(
        IReadOnlyList<SourcePatientHandle> patients, DateOnly since, DateOnly appointmentsSince, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        var results = new SourceNextVisitHistory?[patients.Count];
        var reread = new List<(int Index, IReadOnlyList<NextVisitGuideFact> Guides, DateOnly From)>();
        foreach (var chunk in Enumerable.Range(0, patients.Count).Chunk(MaxPatientsPerBatch))
        {
            var bundles = await BatchAsync(chunk.Select(i => CategoryScoped("ServiceRequest", patients[i], FollowUpCategory, "authored", since)).ToList(), cancellationToken);
            for (var j = 0; j < chunk.Length; j++)
            {
                var patient = patients[chunk[j]];
                var received = GuidesOf(bundles[j], patient);
                try
                {
                    var guides = FhirFacts.ToNextVisitGuides(received, since);
                    results[chunk[j]] = new SourceNextVisitHistory.Read(patient, new NextVisitGuideFacts(guides, null));
                    if (NextVisitRules.Choose(guides).Guide is { } guide && guide.BaseDate < appointmentsSince)
                    {
                        reread.Add((chunk[j], guides, guide.BaseDate));
                    }
                }
                catch (ClinicalSourceRecordMalformedException)
                {
                    results[chunk[j]] = new SourceNextVisitHistory.Malformed(patient);
                }
            }
        }

        foreach (var chunk in reread.Chunk(MaxPatientsPerBatch))
        {
            var bundles = await BatchAsync(chunk.Select(x => PatientScoped("Appointment", patients[x.Index], x.From)).ToList(), cancellationToken);
            for (var j = 0; j < chunk.Length; j++)
            {
                var (index, guides, from) = chunk[j];
                try
                {
                    results[index] = new SourceNextVisitHistory.Read(patients[index], new NextVisitGuideFacts(guides, AppointmentsOf(bundles[j], patients[index], from)));
                }
                catch (ClinicalSourceRecordMalformedException)
                {
                    results[index] = new SourceNextVisitHistory.Malformed(patients[index]);
                }
            }
        }

        return EnsureAnswersPatients(patients, results);
    }

    /// <summary>
    /// 8.4 の (1) の照らし（鍵）。並べ替えをした処理とは別に、要求と結果を同じ添字で読むだけで確かめる（位置の数え直しをしない）。
    /// 数が違う・結果がない・別の鍵に答えた結果があれば、連携元が読めないとする（HZ-208）。
    /// </summary>
    private static List<SourcePatientKeyedLookup> EnsureAnswersKeys(IReadOnlyList<SourcePatientKey> keys, SourcePatientKeyedLookup?[] results)
    {
        if (results.Length != keys.Count)
        {
            throw new ClinicalSourceUnavailableException("束の患者の引きの結果の数が、求めた鍵の数と合いません。");
        }

        var checkedResults = new List<SourcePatientKeyedLookup>(keys.Count);
        for (var i = 0; i < keys.Count; i++)
        {
            if (results[i] is not { } result || result.Key != keys[i])
            {
                throw new ClinicalSourceUnavailableException("束の患者の引きの結果が、求めた鍵に答えていません。");
            }

            checkedResults.Add(result);
        }

        return checkedResults;
    }

    /// <summary>8.4 の (1) の照らし（患者）。<see cref="EnsureAnswersKeys"/> と同じく、同じ添字で読むだけで確かめる。</summary>
    private static List<SourcePatientHistory> EnsureAnswersPatients(IReadOnlyList<SourcePatientHandle> patients, SourcePatientHistory?[] results)
    {
        if (results.Length != patients.Count)
        {
            throw new ClinicalSourceUnavailableException("束の履歴の読みの結果の数が、求めた患者の数と合いません。");
        }

        var checkedResults = new List<SourcePatientHistory>(patients.Count);
        for (var i = 0; i < patients.Count; i++)
        {
            if (results[i] is not { } result || result.Patient != patients[i])
            {
                throw new ClinicalSourceUnavailableException("束の履歴の読みの結果が、求めた患者に答えていません。");
            }

            checkedResults.Add(result);
        }

        return checkedResults;
    }

    /// <summary>検査の読みの、同じ照らし。</summary>
    private static List<SourceLabHistory> EnsureAnswersPatients(IReadOnlyList<SourcePatientHandle> patients, SourceLabHistory?[] results)
    {
        var checkedResults = new List<SourceLabHistory>(patients.Count);
        for (var i = 0; i < patients.Count; i++)
        {
            if (results[i] is not { } result || result.Patient != patients[i])
            {
                throw new ClinicalSourceUnavailableException("束の検査の読みの結果が、求めた患者に答えていません。");
            }

            checkedResults.Add(result);
        }

        return checkedResults;
    }

    /// <summary>次回の目安の読みの、同じ照らし。</summary>
    private static List<SourceNextVisitHistory> EnsureAnswersPatients(IReadOnlyList<SourcePatientHandle> patients, SourceNextVisitHistory?[] results)
    {
        var checkedResults = new List<SourceNextVisitHistory>(patients.Count);
        for (var i = 0; i < patients.Count; i++)
        {
            if (results[i] is not { } result || result.Patient != patients[i])
            {
                throw new ClinicalSourceUnavailableException("束の次回の目安の読みの結果が、求めた患者に答えていません。");
            }

            checkedResults.Add(result);
        }

        return checkedResults;
    }

    private bool SystemMatches(SourcePatientKey key) => string.Equals(key.System, _patientIdentifierSystem, StringComparison.Ordinal);

    private static FhirReadRequest PatientRequest(SourcePatientKey key) =>
        new("Patient", null, [new("identifier", FhirSearchValues.Token(key.System, key.Value))]);

    private static FhirReadRequest PatientScoped(string resourceType, SourcePatientHandle patient, DateOnly since) =>
        new(resourceType, null,
        [
            new("patient", FhirSearchValues.Escape(patient.SourceId)),
            new("date", "ge" + since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        ]);

    private static FhirReadRequest LabScoped(string resourceType, SourcePatientHandle patient, string dateParameter, DateOnly since) =>
        CategoryScoped(resourceType, patient, LabCategory, dateParameter, since);

    private static FhirReadRequest CategoryScoped(string resourceType, SourcePatientHandle patient, string category, string dateParameter, DateOnly since) =>
        new(resourceType, null,
        [
            new("patient", FhirSearchValues.Escape(patient.SourceId)),
            new("category", category),
            new(dateParameter, "ge" + since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        ]);

    /// <summary>
    /// 患者の検査の指示の検索の結果。すべての指示の subject がその患者でなければ、連携元が読めない（8.2 の5、AC6）。
    /// category が検査でないもの（次回の目安など）が混ざっていても同じ（目安を「結果のない検査」と読み違えない。next-visit-follow-up.md 4.5節）。
    /// </summary>
    private static List<ServiceRequest> OrdersOf(Bundle bundle, SourcePatientHandle patient)
    {
        var orders = Resources<ServiceRequest>(bundle).ToList();
        if (orders.Any(o => !IsOf(o.Subject, patient)))
        {
            throw new ClinicalSourceUnavailableException("連携元の検査の指示の検索の結果に、求めた患者のものでない指示があります。");
        }

        if (orders.Any(o => !FhirFacts.HasCategory(o, ZeroFhirNamespaces.DiagnosticServiceSection, ZeroFhirNamespaces.LaboratoryCategoryCode)))
        {
            throw new ClinicalSourceUnavailableException("連携元の検査の指示の検索の結果に、検査の指示でないものがあります。");
        }

        return orders;
    }

    /// <summary>患者の次回の目安の検索の結果。すべての subject がその患者で、すべてが次回の目安でなければ、連携元が読めない（8.2 の5、AC6、next-visit-follow-up.md 4.5節）。</summary>
    private static List<ServiceRequest> GuidesOf(Bundle bundle, SourcePatientHandle patient)
    {
        var guides = Resources<ServiceRequest>(bundle).ToList();
        if (guides.Any(g => !IsOf(g.Subject, patient)))
        {
            throw new ClinicalSourceUnavailableException("連携元の次回の目安の検索の結果に、求めた患者のものでない目安があります。");
        }

        FhirFacts.EnsureNextVisitGuides(guides);
        return guides;
    }

    /// <summary>患者の検査の報告の検索の結果。すべての報告の subject がその患者でなければ、連携元が読めない（8.2 の5、AC6）。</summary>
    private static List<DiagnosticReport> ReportsOf(Bundle bundle, SourcePatientHandle patient)
    {
        var reports = Resources<DiagnosticReport>(bundle).ToList();
        if (reports.Any(r => !IsOf(r.Subject, patient)))
        {
            throw new ClinicalSourceUnavailableException("連携元の検査の報告の検索の結果に、求めた患者のものでない報告があります。");
        }

        return reports;
    }

    private static bool IsOf(ResourceReference? subject, SourcePatientHandle patient) => string.Equals(subject?.Reference, "Patient/" + patient.SourceId, StringComparison.Ordinal);

    /// <summary>
    /// 患者の番号の検索の結果を読む。結果の Patient はすべて求めた鍵の識別子を持たなければならない（持たないものがあれば、黙って除かずに連携元が読めない。8.2 の5、AC6）。
    /// </summary>
    private static SourcePatientLookup LookupOf(Bundle bundle, SourcePatientKey key)
    {
        var matches = Resources<Patient>(bundle).ToList();
        if (matches.Any(p => !FhirFacts.HasIdentifier(p, key)))
        {
            throw new ClinicalSourceUnavailableException("連携元の患者の検索の結果に、求めた識別子を持たない患者があります。");
        }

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

    /// <summary>患者の予定の検索の結果を読む。すべての予定が participant.actor にその患者の参照を持たなければ、連携元が読めない（8.2 の5、AC6）。</summary>
    private static List<AppointmentFact> AppointmentsOf(Bundle bundle, SourcePatientHandle patient, DateOnly since)
    {
        var reference = "Patient/" + patient.SourceId;
        var appointments = Resources<Appointment>(bundle).ToList();
        if (appointments.Any(a => !a.Participant.Any(p => string.Equals(p.Actor?.Reference, reference, StringComparison.Ordinal))))
        {
            throw new ClinicalSourceUnavailableException("連携元の予定の検索の結果に、求めた患者のものでない予定があります。");
        }

        return appointments.Select(FhirFacts.ToFact).OfType<AppointmentFact>().Where(f => f.StartDate >= since).ToList();
    }

    /// <summary>患者の受診の検索の結果を読む。すべての受診の subject がその患者でなければ、連携元が読めない（8.2 の5、AC6）。</summary>
    private static List<EncounterFact> EncountersOf(Bundle bundle, SourcePatientHandle patient, DateOnly since)
    {
        var reference = "Patient/" + patient.SourceId;
        var encounters = Resources<Encounter>(bundle).ToList();
        if (encounters.Any(e => !string.Equals(e.Subject?.Reference, reference, StringComparison.Ordinal)))
        {
            throw new ClinicalSourceUnavailableException("連携元の受診の検索の結果に、求めた患者のものでない受診があります。");
        }

        return encounters.Select(FhirFacts.ToFact).OfType<EncounterFact>().Where(f => f.StartDate >= since).ToList();
    }

    /// <summary>
    /// 束を1回呼び、応答を確かめて entry ごとの searchset を要求の並びで返す（fhir-read-batch.md 8.2 の1〜4）。
    /// 1. 束全体が 200 で batch-response。2. entry の数が送った数とちょうど同じ（位置で対応させ、並べ替えない）。
    /// 3. すべての entry の response.status が 200。4. 各 entry の resource が求めた種類の searchset で、続きのページがない。1つでも合わなければ読めない。
    /// </summary>
    private async Task<List<Bundle>> BatchAsync(List<FhirReadRequest> requests, CancellationToken cancellationToken)
    {
        var response = await _port.ReadBatchAsync(requests, cancellationToken);
        if (response.StatusCode != 200)
        {
            throw new ClinicalSourceUnavailableException("連携元が読みの束に成功の応答を返しませんでした。");
        }

        var bundle = Parse(response.Json);
        if (bundle.Type != Bundle.BundleType.BatchResponse)
        {
            throw new ClinicalSourceUnavailableException("連携元の応答が batch-response の Bundle ではありません。");
        }

        if (bundle.Entry.Count != requests.Count)
        {
            throw new ClinicalSourceUnavailableException("連携元の束の応答の entry の数が、送った entry の数と合いません。");
        }

        var result = new List<Bundle>(requests.Count);
        for (var i = 0; i < requests.Count; i++)
        {
            var entry = bundle.Entry[i];
            var status = entry.Response?.Status;
            if (status is null || !(status == "200" || status.StartsWith("200 ", StringComparison.Ordinal)))
            {
                throw new ClinicalSourceUnavailableException("連携元の束の応答に、成功でない entry があります。");
            }

            if (entry.Resource is not Bundle searchSet)
            {
                throw new ClinicalSourceUnavailableException("連携元の束の応答の entry が searchset の Bundle ではありません。");
            }

            result.Add(EnsureSearchSet(searchSet, requests[i].ResourceType));
        }

        return result;
    }

    /// <summary>1件の読みの応答を確かめて searchset を返す（10.1節）。</summary>
    private static Bundle SearchSetOf(FhirReadResponse response, string resourceType)
    {
        if (response.StatusCode != 200)
        {
            throw new ClinicalSourceUnavailableException("連携元が読みの要求に成功の応答を返しませんでした。");
        }

        return EnsureSearchSet(Parse(response.Json), resourceType);
    }

    private static Bundle Parse(string json)
    {
        Bundle? bundle;
        try
        {
            bundle = JsonSerializer.Deserialize<Bundle>(json, StrictFhir);
        }
        catch (Exception ex) when (ex is DeserializationFailedException or JsonException or FormatException)
        {
            throw new ClinicalSourceUnavailableException("連携元の応答を FHIR の Bundle として読めません。", ex);
        }

        return bundle ?? throw new ClinicalSourceUnavailableException("連携元の応答が空です。");
    }

    private static Bundle EnsureSearchSet(Bundle bundle, string resourceType)
    {
        if (bundle.Type != Bundle.BundleType.Searchset)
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
