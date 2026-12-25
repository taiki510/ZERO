using System.Collections.Concurrent;
using System.Text.Json;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Zero.CareSupport.Core;
using Zero.Kernel.Fhir;

namespace Zero.CareSupport.Fhir;

/// <summary>
/// 架空の連携元の置き場所（docs/specs/care-followup.md 4.3節）。医療機関ごとに1つ。アプリの中（メモリ）にだけ持ち、再起動で消える。
/// 構成の種類 fixture は Development・Testing の環境でだけ選べる（宿主のモジュールが起動時に確かめる）。
/// </summary>
public sealed class FixtureClinicalSourceStore
{
    private readonly ConcurrentDictionary<string, FixtureClinicalSource> _sources = new(StringComparer.Ordinal);

    /// <summary>医療機関（の構成の名前）ごとの架空の連携元。</summary>
    public FixtureClinicalSource For(string sourceName) => _sources.GetOrAdd(sourceName, _ => new FixtureClinicalSource());
}

/// <summary>
/// 架空の連携元（4.3節）。FHIR の Bundle（JSON）を厳しい読み方で読み直してから手元に持ち（E2 の 2.1 の (2)・(3)）、4.2節の検索を手元でまねる。
/// 試験と e2e から、リソースの追加・差し替え（同じ種類と論理IDのリソースは差し替える）と、連携元を読めない状態にすることができる。
/// 読めない状態：<c>available=false</c> なら、どの読みも失敗する。<c>failAfterReads=n</c> なら、口の呼び出しが n 回成功した後の呼び出しが失敗する
/// （数は <see cref="SetAvailability"/> のたびに 0 から数え直す。抽出の途中で読めなくなる場合を確かめるため。6.1 の4）。
/// </summary>
public sealed class FixtureClinicalSource : IClinicalSource
{
    /// <summary>受け付けるリソースの種類（4.2節の口が読むものだけ）。</summary>
    public static readonly IReadOnlySet<string> AcceptedTypes = new HashSet<string>(StringComparer.Ordinal) { "Patient", "Appointment", "Encounter", "ServiceRequest", "DiagnosticReport" };

    private static readonly JsonSerializerOptions StrictFhir = new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector);

    private readonly Lock _lock = new();
    private readonly Dictionary<(string Type, string Id), Resource> _resources = [];
    private bool _available = true;
    private int? _failAfterReads;
    private int _reads;

    /// <summary>
    /// Bundle の JSON を厳しい読み方で読み、中のリソースを足す・差し替える。読めない・知らない種類・論理IDのないリソースがあれば、何も変えずに false。
    /// 誤りの文には入力の値を入れない。
    /// </summary>
    public bool TryLoad(string bundleJson, out int count, out string? error)
    {
        count = 0;
        Bundle? bundle;
        try
        {
            bundle = JsonSerializer.Deserialize<Bundle>(bundleJson, StrictFhir);
        }
        catch (Exception ex) when (ex is DeserializationFailedException or JsonException or FormatException)
        {
            error = "FHIR の Bundle として読めません（知らない要素・形の誤りを含む）。";
            return false;
        }

        var resources = bundle?.Entry.Select(e => e.Resource).ToList() ?? [];
        if (resources.Count == 0 || resources.Any(r => r is null || !AcceptedTypes.Contains(r.TypeName) || string.IsNullOrEmpty(r.Id)))
        {
            error = "Patient・Appointment・Encounter・ServiceRequest・DiagnosticReport（論理IDつき）だけを1件以上入れてください。";
            return false;
        }

        lock (_lock)
        {
            foreach (var resource in resources)
            {
                _resources[(resource!.TypeName, resource.Id!)] = resource;
            }
        }

        count = resources.Count;
        error = null;
        return true;
    }

    /// <summary>読めるかどうかを切り替える。数え直す。</summary>
    public void SetAvailability(bool available, int? failAfterReads)
    {
        lock (_lock)
        {
            _available = available;
            _failAfterReads = failAfterReads;
            _reads = 0;
        }
    }

    public Task<SourcePatientLookup> FindPatientAsync(SourcePatientKey key, CancellationToken cancellationToken)
    {
        List<Patient> matches;
        lock (_lock)
        {
            CountRead();
            matches = _resources.Values.OfType<Patient>().Where(p => FhirFacts.HasIdentifier(p, key)).ToList();
        }

        if (matches.Count == 0)
        {
            return System.Threading.Tasks.Task.FromResult(new SourcePatientLookup(SourceState.NotFound, null));
        }

        if (matches.Count > 1)
        {
            return System.Threading.Tasks.Task.FromResult(new SourcePatientLookup(SourceState.Ambiguous, null));
        }

        SourcePatientRecord record;
        try
        {
            record = FhirFacts.ToRecord(matches[0], key);
        }
        catch (ClinicalSourceRecordMalformedException)
        {
            return System.Threading.Tasks.Task.FromResult(new SourcePatientLookup(SourceState.Malformed, null));
        }

        var state = record.Facts.Deceased ? SourceState.Deceased : !record.Facts.Active ? SourceState.Inactive : SourceState.Readable;
        return System.Threading.Tasks.Task.FromResult(new SourcePatientLookup(state, record));
    }

    /// <summary>
    /// 件数だけの検索を手元でまねる（docs/specs/care-enrollment.md 5節）。本体と同じく、読みは全角のカタカナの全体を空白を除いて比べ、状態（使われていない・死亡）では絞らない。
    /// 読みを数えられる形にできなければ、本体が 400 を返すのと同じく「読めない」。
    /// </summary>
    public Task<int> CountSimilarPatientsAsync(string? kana, DateOnly? birthDate, CancellationToken cancellationToken)
    {
        if (kana is null && birthDate is null)
        {
            throw new ArgumentException("読みか生年月日のどちらかが要ります。", nameof(kana));
        }

        lock (_lock)
        {
            CountRead();
            string? key = null;
            if (kana is not null && !TryKanaKey(kana, out key))
            {
                throw new ClinicalSourceUnavailableException("架空の連携元が読みを数えられる形にできません。");
            }

            var birth = birthDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            return System.Threading.Tasks.Task.FromResult(_resources.Values.OfType<Patient>().Count(p =>
                (key is null || (TryKanaKey(FhirFacts.KanaOf(p), out var own) && own == key)) && (birth is null || p.BirthDate == birth)));
        }
    }

    private static bool TryKanaKey(string? kana, out string? key)
    {
        key = kana is null ? null : string.Concat(kana.Where(c => c is not (' ' or '\u3000')));
        return !string.IsNullOrEmpty(key) && key.All(c => c is (>= '\u30A1' and <= '\u30FA') or '\u30FC' or '\u30FB');
    }

    public Task<IReadOnlyList<AppointmentFact>> ReadAppointmentsAsync(SourcePatientHandle patient, DateOnly since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patient);
        List<Appointment> appointments;
        lock (_lock)
        {
            CountRead();
            var reference = "Patient/" + patient.SourceId;
            appointments = _resources.Values.OfType<Appointment>()
                .Where(a => a.Participant.Any(p => string.Equals(p.Actor?.Reference, reference, StringComparison.Ordinal)))
                .ToList();
        }

        IReadOnlyList<AppointmentFact> facts = appointments.Select(FhirFacts.ToFact).OfType<AppointmentFact>().Where(f => f.StartDate >= since).ToList();
        return System.Threading.Tasks.Task.FromResult(facts);
    }

    public Task<IReadOnlyList<EncounterFact>> ReadEncountersAsync(SourcePatientHandle patient, DateOnly since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patient);
        List<Encounter> encounters;
        lock (_lock)
        {
            CountRead();
            var reference = "Patient/" + patient.SourceId;
            encounters = _resources.Values.OfType<Encounter>().Where(e => string.Equals(e.Subject?.Reference, reference, StringComparison.Ordinal)).ToList();
        }

        IReadOnlyList<EncounterFact> facts = encounters.Select(FhirFacts.ToFact).OfType<EncounterFact>().Where(f => f.StartDate >= since).ToList();
        return System.Threading.Tasks.Task.FromResult(facts);
    }

    /// <summary>
    /// 束の患者の引き（fhir-read-batch.md 5.2節）。手元の Bundle を読むだけで速さは要らないので、1件の読みを並びの順に繰り返す。
    /// 読めない状態の数え方（failAfterReads）も、1件の読みと同じく鍵1つを1回と数える。
    /// </summary>
    public async Task<IReadOnlyList<SourcePatientKeyedLookup>> FindPatientsAsync(IReadOnlyList<SourcePatientKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var results = new List<SourcePatientKeyedLookup>(keys.Count);
        foreach (var key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(new SourcePatientKeyedLookup(key, await FindPatientAsync(key, cancellationToken)));
        }

        return results;
    }

    /// <summary>束の履歴の読み（5.2節）。1件の読みを並びの順に繰り返し、1人の形の崩れはその人だけを Malformed にする。</summary>
    public async Task<IReadOnlyList<SourcePatientHistory>> ReadHistoriesAsync(IReadOnlyList<SourcePatientHandle> patients, DateOnly since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        var results = new List<SourcePatientHistory>(patients.Count);
        foreach (var patient in patients)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var appointments = await ReadAppointmentsAsync(patient, since, cancellationToken);
                var encounters = await ReadEncountersAsync(patient, since, cancellationToken);
                results.Add(new SourcePatientHistory.Read(patient, appointments, encounters));
            }
            catch (ClinicalSourceRecordMalformedException)
            {
                results.Add(new SourcePatientHistory.Malformed(patient));
            }
        }

        return results;
    }

    /// <summary>
    /// 検査の指示と結果の有無の読み（docs/specs/missed-lab-follow-up.md 4.4）。本体の口と同じ2段：全員の指示（1人2件）を先に、生きている指示のある患者だけの報告（1人1件）を後に読む。
    /// 種類（category）と期間の絞り込みを手元でまねる。読めない状態の数え方も、本体への読みの要求1つを1回と数える。
    /// </summary>
    public System.Threading.Tasks.Task<IReadOnlyList<SourceLabHistory>> ReadLabHistoriesAsync(
        IReadOnlyList<SourcePatientHandle> patients, DateOnly since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        var orders = new LabOrderSet?[patients.Count];
        for (var i = 0; i < patients.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = ReadCategory<ServiceRequest>(patients[i], r => (r.Subject, r.Category), Laboratory, 2);
            try
            {
                orders[i] = LabOrderSet.Merge(read, since);
            }
            catch (ClinicalSourceRecordMalformedException)
            {
                orders[i] = null;
            }
        }

        var results = new List<SourceLabHistory>(patients.Count);
        for (var i = 0; i < patients.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (orders[i] is not { } own)
            {
                results.Add(new SourceLabHistory.Malformed(patients[i]));
                continue;
            }

            try
            {
                results.Add(own.With(patients[i], own.ReportsFrom is null ? null : ReadCategory<DiagnosticReport>(patients[i], r => (r.Subject, r.Category), Laboratory, 1)));
            }
            catch (ClinicalSourceRecordMalformedException)
            {
                results.Add(new SourceLabHistory.Malformed(patients[i]));
            }
        }

        return System.Threading.Tasks.Task.FromResult<IReadOnlyList<SourceLabHistory>>(results);
    }

    /// <summary>
    /// 次回の目安の読み（docs/specs/next-visit-follow-up.md 4.5節）。本体の口と同じ2段：全員の目安（1人1件）を先に、基にする目安が予定を読んだ範囲より古い患者だけの予定を後に読む。
    /// </summary>
    public async Task<IReadOnlyList<SourceNextVisitHistory>> ReadNextVisitGuidesAsync(
        IReadOnlyList<SourcePatientHandle> patients, DateOnly since, DateOnly appointmentsSince, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        var guides = new IReadOnlyList<NextVisitGuideFact>?[patients.Count];
        for (var i = 0; i < patients.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = ReadCategory<ServiceRequest>(patients[i], r => (r.Subject, r.Category), FollowUp, 1);
            FhirFacts.EnsureNextVisitGuides(read);
            try
            {
                guides[i] = FhirFacts.ToNextVisitGuides(read, since);
            }
            catch (ClinicalSourceRecordMalformedException)
            {
                guides[i] = null;
            }
        }

        var results = new List<SourceNextVisitHistory>(patients.Count);
        for (var i = 0; i < patients.Count; i++)
        {
            if (guides[i] is not { } own)
            {
                results.Add(new SourceNextVisitHistory.Malformed(patients[i]));
                continue;
            }

            try
            {
                var fromBase = NextVisitRules.Choose(own).Guide is { } guide && guide.BaseDate < appointmentsSince
                    ? await ReadAppointmentsAsync(patients[i], guide.BaseDate, cancellationToken)
                    : null;
                results.Add(new SourceNextVisitHistory.Read(patients[i], new NextVisitGuideFacts(own, fromBase)));
            }
            catch (ClinicalSourceRecordMalformedException)
            {
                results.Add(new SourceNextVisitHistory.Malformed(patients[i]));
            }
        }

        return results;
    }

    private static readonly (string System, string Code) Laboratory = (ZeroFhirNamespaces.DiagnosticServiceSection, ZeroFhirNamespaces.LaboratoryCategoryCode);
    private static readonly (string System, string Code) FollowUp = (ZeroFhirNamespaces.AppointmentReason, ZeroFhirNamespaces.FollowUpCategoryCode);

    private List<T> ReadCategory<T>(
        SourcePatientHandle patient, Func<T, (ResourceReference? Subject, List<CodeableConcept> Category)> of, (string System, string Code) kind, int reads)
        where T : Resource
    {
        var reference = "Patient/" + patient.SourceId;
        lock (_lock)
        {
            for (var n = 0; n < reads; n++)
            {
                CountRead();
            }

            return _resources.Values.OfType<T>().Where(r => of(r) is var (subject, category)
                && string.Equals(subject?.Reference, reference, StringComparison.Ordinal)
                && category.Any(c => c.Coding.Any(x => x.System == kind.System && x.Code == kind.Code))).ToList();
        }
    }

    /// <summary>口の呼び出しを1回数える。読めない状態なら失敗にする（呼び出しの数に入れない）。_lock の中で呼ぶ。</summary>
    private void CountRead()
    {
        if (!_available || (_failAfterReads is { } limit && _reads >= limit))
        {
            throw new ClinicalSourceUnavailableException("架空の連携元を読めない状態にしています。");
        }

        _reads++;
    }
}
