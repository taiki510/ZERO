using System.Globalization;
using System.Text.Json.Nodes;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;
using Zero.Contracts.FhirRead;
using static Zero.Api.Tests.CareSupport.Issue417SourceBatchReflection;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 抽出の読みをまとめる束（#417 順2、リスクA）の受入試験のうち、連携元の口（FhirRestClinicalSource・FixtureClinicalSource）だけで確かめるもの。
/// 実装より先に、実装者とは別に qa が書いた（設計メモ docs/specs/fhir-read-batch.md v0.2 の 5.2・8.1・8.2・8.4、13.1 の T-BB2・T-BB3・T-BB6、AC5・AC6）。
/// 本体の口の代わりに、試験の中の偽の口（<see cref="FakeSourcePort"/>）を FhirRestClinicalSource に渡す（外の FHIR サーバーや本体の不具合の応答を作るため）。DB は使わない。
/// まだない束の読みは Issue417SourceBatchReflection で名前から引く。
/// 設計メモが決めていなくて推測した点：
/// S2 束の応答の entry の response.status は「200 OK」のように状態コードで始まる文字列（順1の試験の推測 B3 と同じ）。
/// 架空のデータだけ（「架空　太郎」、番号 P-xxxx、system は example.invalid）。
/// </summary>
[Trait("Issue", "417")]
[Trait("Status", "Pending")]
public sealed class Issue417SourceBatchAcceptanceTests
{
    private const string Sys = "https://example.invalid/fhir/sid/kakuu-patient-number";
    private const string OtherSystem = "https://example.invalid/fhir/sid/other-number";
    private static readonly DateOnly Since = new(2025, 10, 28);
    private static readonly DateOnly Day = new(2026, 11, 20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SourcePatientKey K(string number, string system = Sys) => SourcePatientKey.FromStored(system, number);

    private static string Num(int i) => $"P-{i:D4}";

    private static string Id(int i) => $"pt-{i}";

    /// <summary>n 人の患者を持つ偽の口。各患者は予定1件（予約）と受診1件（終了）を持つ（並びの入れ替えが中身で分かるように、空の entry を作らない）。</summary>
    private static FakeSourcePort PortWith(int n)
    {
        var port = new FakeSourcePort(Sys);
        for (var i = 1; i <= n; i++)
        {
            port.AddPatient(Id(i), Num(i));
            port.AddAppointment($"ap-{i}", Id(i), "booked", Day.AddDays(i % 30));
            port.AddEncounter($"enc-{i}", Id(i), "finished", Day.AddDays(-(i % 30)));
        }

        return port;
    }

    // ---------- T-BB3（AC5）：束の応答のずれは、すべて「連携元が読めない」 ----------

    public static TheoryData<string> PatientBatchMutations => ["one-entry-fewer", "one-entry-more", "two-entries-swapped", "foreign-patient-in-entry", "entry-422", "entry-404", "whole-503", "not-batch-response", "entry-with-next-page"];

    [Theory]
    [MemberData(nameof(PatientBatchMutations))]
    [Trait("Req", "T-BB3")]
    [Trait("Req", "AC5")]
    public async Task AC5_T_BB3_find_patients_throws_source_unavailable_when_the_batch_response_is_out_of_line(string mutation)
    {
        var port = PortWith(3);
        port.Mutation = mutation;
        var source = new FhirRestClinicalSource(port, Sys);

        await Assert.ThrowsAsync<ClinicalSourceUnavailableException>(() => FindPatientsAsync(source, [K(Num(1)), K(Num(2)), K(Num(3))], Ct));
        Assert.True(port.BatchCalls > 0, "束の読み（ReadBatchAsync）を呼んでいない");
    }

    public static TheoryData<string> HistoryBatchMutations =>
        ["one-entry-fewer", "one-entry-more", "two-entries-swapped", "foreign-encounter-in-entry", "foreign-appointment-in-entry", "entry-422", "entry-400", "whole-503", "not-batch-response", "entry-with-next-page", "entry-not-searchset"];

    [Theory]
    [MemberData(nameof(HistoryBatchMutations))]
    [Trait("Req", "T-BB3")]
    [Trait("Req", "AC5")]
    public async Task AC5_T_BB3_read_histories_throws_source_unavailable_when_the_batch_response_is_out_of_line(string mutation)
    {
        var port = PortWith(3);
        port.Mutation = mutation;
        var source = new FhirRestClinicalSource(port, Sys);

        await Assert.ThrowsAsync<ClinicalSourceUnavailableException>(() =>
            ReadHistoriesAsync(source, [new SourcePatientHandle(Id(1)), new SourcePatientHandle(Id(2)), new SourcePatientHandle(Id(3))], Since, Ct));
        Assert.True(port.BatchCalls > 0, "束の読み（ReadBatchAsync）を呼んでいない");
    }

    [Fact]
    [Trait("Req", "T-BB3")]
    [Trait("Req", "AC4")]
    public async Task AC4_T_BB3_one_failing_batch_out_of_three_makes_the_whole_read_unavailable_and_nothing_is_returned()
    {
        // 205人 → 100人ずつの束が3つ。2つ目だけを 503 にすると、読めた1つ目・3つ目の分も返さない（8.2・care-followup.md 6.1 の4）。
        var port = PortWith(205);
        port.FailBatchCall = 2;
        var source = new FhirRestClinicalSource(port, Sys);
        await Assert.ThrowsAsync<ClinicalSourceUnavailableException>(() => FindPatientsAsync(source, Enumerable.Range(1, 205).Select(i => K(Num(i))).ToList(), Ct));

        port = PortWith(205);
        port.FailBatchCall = 2;
        source = new FhirRestClinicalSource(port, Sys);
        await Assert.ThrowsAsync<ClinicalSourceUnavailableException>(() =>
            ReadHistoriesAsync(source, Enumerable.Range(1, 205).Select(i => new SourcePatientHandle(Id(i))).ToList(), Since, Ct));
    }

    // ---------- AC6：1件の読みでも、求めた患者でないリソースは黙って除かず「読めない」 ----------

    [Fact]
    [Trait("Req", "AC6")]
    [Trait("Req", "T-BB3")]
    public async Task AC6_single_read_of_appointments_with_another_patients_appointment_is_unavailable_not_silently_filtered()
    {
        var port = PortWith(2);
        port.Mutation = "foreign-appointment-in-entry";
        var source = new FhirRestClinicalSource(port, Sys);

        await Assert.ThrowsAsync<ClinicalSourceUnavailableException>(() => source.ReadAppointmentsAsync(new SourcePatientHandle(Id(1)), Since, Ct));
    }

    [Fact]
    [Trait("Req", "AC6")]
    [Trait("Req", "T-BB3")]
    public async Task AC6_single_read_of_encounters_with_another_patients_encounter_is_unavailable_not_silently_filtered()
    {
        var port = PortWith(2);
        port.Mutation = "foreign-encounter-in-entry";
        var source = new FhirRestClinicalSource(port, Sys);

        await Assert.ThrowsAsync<ClinicalSourceUnavailableException>(() => source.ReadEncountersAsync(new SourcePatientHandle(Id(1)), Since, Ct));
    }

    [Fact]
    [Trait("Req", "AC6")]
    [Trait("Req", "T-BB3")]
    public async Task AC6_single_patient_lookup_whose_result_has_a_patient_without_the_requested_identifier_is_unavailable()
    {
        var port = PortWith(2);
        port.Mutation = "foreign-patient-in-entry";
        var source = new FhirRestClinicalSource(port, Sys);

        await Assert.ThrowsAsync<ClinicalSourceUnavailableException>(() => source.FindPatientAsync(K(Num(1)), Ct));
    }

    [Fact]
    [Trait("Req", "AC6")]
    public async Task AC6_control_single_reads_without_foreign_resources_still_read_normally()
    {
        // 対照：ずれのない応答は今までどおり読める（上の3本が「何でも読めない」で通っていないことの確かめ）。
        var port = PortWith(2);
        var source = new FhirRestClinicalSource(port, Sys);
        Assert.Equal(SourceState.Readable, (await source.FindPatientAsync(K(Num(1)), Ct)).State);
        Assert.Single(await source.ReadAppointmentsAsync(new SourcePatientHandle(Id(1)), Since, Ct));
        Assert.Single(await source.ReadEncountersAsync(new SourcePatientHandle(Id(1)), Since, Ct));
    }

    // ---------- 8.1・8.4 の (1)：束の組み方と、元の並びへの戻し ----------

    [Fact]
    [Trait("Req", "T-BB7")]
    [Trait("Req", "AC1")]
    [Trait("Req", "AC9")]
    public async Task AC9_find_patients_returns_one_result_per_key_in_the_same_order_with_the_answered_key_across_batch_boundaries_and_skipped_systems()
    {
        // 250人。7人に1人は system が構成と違う（束に入れずに KeySystemMismatch）。束の境目と間引きの位置がずれても、
        // i 番目の結果は i 番目の鍵に答え、本人の handle を持つ（8.4 の (1)。H10）。
        var port = PortWith(250);
        var keys = Enumerable.Range(1, 250).Select(i => i % 7 == 0 ? K($"M-{i:D4}", OtherSystem) : K(Num(i))).ToList();
        var source = new FhirRestClinicalSource(port, Sys);

        var results = await FindPatientsAsync(source, keys, Ct);

        Assert.Equal(keys.Count, results.Count);
        for (var i = 0; i < keys.Count; i++)
        {
            Assert.Equal(keys[i], results[i].Key);
            if (keys[i].System == OtherSystem)
            {
                Assert.Equal(SourceState.KeySystemMismatch, results[i].Lookup.State);
                Assert.Null(results[i].Lookup.Patient);
            }
            else
            {
                Assert.Equal(SourceState.Readable, results[i].Lookup.State);
                Assert.Equal(Id(i + 1), results[i].Lookup.Patient!.Handle.SourceId);
                Assert.Equal(keys[i].Value, results[i].Lookup.Patient!.Display.Number);
            }
        }

        // 8.1：束だけで読み（1件の読みを呼ばない）、束は100人まで・Patient の番号の検索だけ、system の違う鍵は送らない。束は順に1つずつ。
        var sent = keys.Count(k => k.System == Sys);
        Assert.Equal(0, port.SingleCalls);
        Assert.Equal((sent + 99) / 100, port.BatchCalls);
        Assert.All(port.Batches, b => Assert.True(b.Count <= 100, $"束の entry が {b.Count} 個（100人まで）"));
        Assert.All(port.Batches.SelectMany(b => b), r => Assert.Equal("Patient", r.ResourceType));
        Assert.Equal(sent, port.Batches.Sum(b => b.Count));
        Assert.DoesNotContain(port.Batches.SelectMany(b => b).SelectMany(r => r.Parameters), p => p.Value.Contains("M-", StringComparison.Ordinal));
        Assert.Equal(1, port.MaxConcurrentBatches);
    }

    [Fact]
    [Trait("Req", "T-BB7")]
    [Trait("Req", "AC1")]
    [Trait("Req", "AC9")]
    public async Task AC9_read_histories_returns_one_result_per_patient_in_the_same_order_with_the_answered_patient_and_only_that_patients_facts()
    {
        var port = PortWith(205);
        var handles = Enumerable.Range(1, 205).Select(i => new SourcePatientHandle(Id(i))).ToList();
        var source = new FhirRestClinicalSource(port, Sys);

        var results = await ReadHistoriesAsync(source, handles, Since, Ct);

        Assert.Equal(handles.Count, results.Count);
        for (var i = 0; i < handles.Count; i++)
        {
            Assert.Equal(handles[i], results[i].Patient);
            Assert.False(results[i].Malformed);
            Assert.Equal($"APPT-ap-{i + 1}", Assert.Single(results[i].Appointments).Ref.Value);
            Assert.Equal($"ENC-enc-{i + 1}", Assert.Single(results[i].Encounters).Ref.Value);
        }

        // 8.1：100人ずつ（1人につき Appointment と Encounter の2つ。束あたり 200 まで）、date=ge<since>、1件の読みを呼ばない。
        Assert.Equal(0, port.SingleCalls);
        Assert.Equal(3, port.BatchCalls);
        Assert.All(port.Batches, b => Assert.True(b.Count <= 200, $"束の entry が {b.Count} 個（200まで）"));
        var all = port.Batches.SelectMany(b => b).ToList();
        Assert.Equal(205, all.Count(r => r.ResourceType == "Appointment"));
        Assert.Equal(205, all.Count(r => r.ResourceType == "Encounter"));
        Assert.All(all, r => Assert.Contains(r.Parameters, p => p.Key == "date" && p.Value == "ge" + Since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        Assert.Equal(1, port.MaxConcurrentBatches);
    }

    // ---------- T-BB6（6.1 の3）：1人の形の崩れはその人だけ Malformed ----------

    [Fact]
    [Trait("Req", "T-BB6")]
    public async Task T_BB6_one_patients_malformed_appointment_marks_only_that_history_malformed_and_the_others_are_read()
    {
        var port = PortWith(3);
        port.AddAppointment("ap-2-bad", Id(2), "noshow", Day, identifier: "APPT/2026/001"); // 参照の形に合わない業務上の識別子
        var source = new FhirRestClinicalSource(port, Sys);

        var results = await ReadHistoriesAsync(source, [new SourcePatientHandle(Id(1)), new SourcePatientHandle(Id(2)), new SourcePatientHandle(Id(3))], Since, Ct);

        Assert.Equal(3, results.Count);
        Assert.False(results[0].Malformed);
        Assert.True(results[1].Malformed);
        Assert.Equal(new SourcePatientHandle(Id(2)), results[1].Patient);
        Assert.False(results[2].Malformed);
        Assert.Single(results[2].Encounters);
    }

    [Fact]
    [Trait("Req", "T-BB6")]
    public async Task T_BB6_one_patient_resource_without_a_logical_id_marks_only_that_lookup_malformed()
    {
        var port = PortWith(3);
        port.DropPatientIdOf = Num(2);
        var source = new FhirRestClinicalSource(port, Sys);

        var results = await FindPatientsAsync(source, [K(Num(1)), K(Num(2)), K(Num(3))], Ct);

        Assert.Equal([SourceState.Readable, SourceState.Malformed, SourceState.Readable], results.Select(r => r.Lookup.State).ToArray());
        Assert.Equal(K(Num(2)), results[1].Key);
    }

    // ---------- T-BB2：束の結果は1人ずつの読みの結果と同じ ----------

    [Fact]
    [Trait("Req", "T-BB2")]
    public async Task T_BB2_fhir_rest_batch_reads_equal_one_by_one_reads_for_the_same_data()
    {
        var port = PortWith(120);
        port.AddPatient("pt-dup-a", Num(500));
        port.AddPatient("pt-dup-b", Num(500)); // 同じ番号が2人（Ambiguous）
        port.AddPatient("pt-inactive", Num(501), active: false);
        port.AddPatient("pt-deceased", Num(502), deceased: true);
        port.AddAppointment("ap-3-x", Id(3), "cancelled", Day.AddDays(3));
        port.AddEncounter("enc-3-x", Id(3), "cancelled", Day.AddDays(-3));
        var keys = Enumerable.Range(1, 120).Select(i => K(Num(i)))
            .Concat([K(Num(500)), K(Num(501)), K(Num(502)), K(Num(999)), K("X-1", OtherSystem)]).ToList();
        var source = new FhirRestClinicalSource(port, Sys);

        await AssertBatchEqualsOneByOneAsync(source, keys);
    }

    [Fact]
    [Trait("Req", "T-BB2")]
    public async Task T_BB2_fixture_batch_reads_equal_one_by_one_reads_for_the_same_data()
    {
        var fixture = new FixtureClinicalSource();
        var resources = new JsonArray();
        for (var i = 1; i <= 120; i++)
        {
            resources.Add(FakeSourcePort.PatientJson(Id(i), Num(i), Sys));
            resources.Add(FakeSourcePort.AppointmentJson($"ap-{i}", Id(i), i % 3 == 0 ? "cancelled" : "booked", Day.AddDays(i % 30), null));
            resources.Add(FakeSourcePort.EncounterJson($"enc-{i}", Id(i), "finished", Day.AddDays(-(i % 30))));
        }

        resources.Add(FakeSourcePort.PatientJson("pt-dup-a", Num(500), Sys));
        resources.Add(FakeSourcePort.PatientJson("pt-dup-b", Num(500), Sys));
        resources.Add(FakeSourcePort.PatientJson("pt-inactive", Num(501), Sys, active: false));
        resources.Add(FakeSourcePort.PatientJson("pt-deceased", Num(502), Sys, deceased: true));
        resources.Add(FakeSourcePort.AppointmentJson("ap-7-bad", Id(7), "noshow", Day, "APPT/2026/007"));
        var bundle = new JsonObject
        {
            ["resourceType"] = "Bundle", ["type"] = "collection",
            ["entry"] = new JsonArray(resources.Select(r => (JsonNode?)new JsonObject { ["resource"] = r!.DeepClone() }).ToArray()),
        };
        Assert.True(fixture.TryLoad(bundle.ToJsonString(), out _, out var error), error);
        var keys = Enumerable.Range(1, 120).Select(i => K(Num(i)))
            .Concat([K(Num(500)), K(Num(501)), K(Num(502)), K(Num(999)), K("X-1", OtherSystem)]).ToList();

        await AssertBatchEqualsOneByOneAsync(fixture, keys);
    }

    /// <summary>束の読み2つの結果が、同じ鍵・handle を1人ずつ今の口で読んだ結果と同じ（形の崩れは Malformed と、1件の読みの ClinicalSourceRecordMalformedException が対応）。</summary>
    private static async Task AssertBatchEqualsOneByOneAsync(IClinicalSource source, List<SourcePatientKey> keys)
    {
        var (oneByOne, batch) = await Issue417Ledger.CompareBatchWithOneByOneAsync(source, keys, Since, Ct);
        Assert.Equal(oneByOne.Count, batch.Count);
        for (var i = 0; i < oneByOne.Count; i++)
        {
            Assert.True(oneByOne[i] == batch[i], $"{i} 番目の結果が違う。束：{batch[i]} / 1人ずつ：{oneByOne[i]}");
        }
    }

    // ---------- 時間の上限と束の大きさの定数（8.1・8.3） ----------

    [Fact]
    [Trait("Req", "8.3")]
    public void Section8_3_the_whole_read_deadline_is_30_seconds_and_section8_1_batches_hold_100_patients()
    {
        var deadline = typeof(Zero.Modules.CareSupport.ExtractionService)
            .GetMember("SourceReadDeadline", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).SingleOrDefault();
        Assert.True(deadline is not null, "#417 の実装前：ExtractionService.SourceReadDeadline（抽出の読み全体の上限。8.3）がまだない");
        var value = deadline switch
        {
            System.Reflection.FieldInfo f => f.GetValue(null),
            System.Reflection.PropertyInfo p => p.GetValue(null),
            _ => null,
        };
        Assert.Equal(TimeSpan.FromSeconds(30), value);

        var perBatch = typeof(FhirRestClinicalSource).GetMember("MaxPatientsPerBatch", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).SingleOrDefault();
        Assert.True(perBatch is not null, "#417 の実装前：FhirRestClinicalSource.MaxPatientsPerBatch（8.1）がまだない");
        Assert.Equal(100, Convert.ToInt32(perBatch switch { System.Reflection.FieldInfo f => f.GetValue(null), System.Reflection.PropertyInfo p => p.GetValue(null), _ => null }, CultureInfo.InvariantCulture));
    }

    [Fact]
    [Trait("Req", "8.3")]
    public void Section8_3_care_followup_4_2_states_the_two_level_deadline_instead_of_the_single_10_second_limit()
    {
        // 設計メモ 15節の (2)・(3)：care-followup.md 4.2 の「読みに時間の上限（既定 10 秒…）」を、8.3 の2段（1回の口の呼び出し 10秒、抽出の読み全体 30秒）に直す。
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var text = File.ReadAllText(Path.Combine(dir!.FullName, "docs", "specs", "care-followup.md"));
        Assert.DoesNotContain("読みに時間の上限（既定 10 秒", text, StringComparison.Ordinal);
        Assert.Matches("30 ?秒", text);
        Assert.Contains("fhir-read-batch.md", text, StringComparison.Ordinal);
    }
}

/// <summary>
/// 試験の中の偽の本体の口。Patient?identifier=・Appointment?patient=・Encounter?patient= を手元のリソースで答え、束（batch-response）も1件の読みも返す。
/// Mutation で、本体や外の FHIR サーバーの不具合の応答（entry の過不足・入れ替え・別の患者のリソース・一部の失敗・束全体の失敗）を作る。
/// </summary>
internal sealed class FakeSourcePort(string system) : IFhirReadPort
{
    private readonly List<JsonObject> _patients = [];
    private readonly List<(string PatientId, JsonObject Resource)> _appointments = [];
    private readonly List<(string PatientId, JsonObject Resource)> _encounters = [];
    private int _inFlight;

    public string? Mutation { get; set; }

    /// <summary>この番号の束の呼び出し（1から数える）を 503 にする。</summary>
    public int? FailBatchCall { get; set; }

    /// <summary>この番号の Patient を、論理IDなしで返す（形の崩れ）。</summary>
    public string? DropPatientIdOf { get; set; }

    public int BatchCalls { get; private set; }

    public int SingleCalls { get; private set; }

    public int MaxConcurrentBatches { get; private set; }

    public List<IReadOnlyList<FhirReadRequest>> Batches { get; } = [];

    public void AddPatient(string id, string number, bool active = true, bool deceased = false) => _patients.Add(PatientJson(id, number, system, active, deceased));

    public void AddAppointment(string id, string patientId, string status, DateOnly day, string? identifier = null) =>
        _appointments.Add((patientId, AppointmentJson(id, patientId, status, day, identifier)));

    public void AddEncounter(string id, string patientId, string status, DateOnly day) => _encounters.Add((patientId, EncounterJson(id, patientId, status, day)));

    public static JsonObject PatientJson(string id, string number, string system, bool active = true, bool deceased = false)
    {
        var o = new JsonObject
        {
            ["resourceType"] = "Patient", ["id"] = id,
            ["identifier"] = new JsonArray(new JsonObject { ["system"] = system, ["value"] = number }),
            ["active"] = active, ["name"] = new JsonArray(new JsonObject { ["text"] = "架空　太郎" }), ["gender"] = "male", ["birthDate"] = "1975-06-15",
        };
        if (deceased) o["deceasedBoolean"] = true;
        return o;
    }

    public static JsonObject AppointmentJson(string id, string patientId, string status, DateOnly day, string? identifier) => new()
    {
        ["resourceType"] = "Appointment", ["id"] = id,
        ["identifier"] = new JsonArray(new JsonObject { ["system"] = "https://example.invalid/fhir/sid/kakuu-appointment", ["value"] = identifier ?? $"APPT-{id}" }),
        ["status"] = status,
        ["start"] = $"{day:yyyy-MM-dd}T10:00:00+09:00", ["end"] = $"{day:yyyy-MM-dd}T10:15:00+09:00",
        ["participant"] = new JsonArray(new JsonObject { ["actor"] = new JsonObject { ["reference"] = $"Patient/{patientId}" }, ["status"] = "accepted" }),
    };

    public static JsonObject EncounterJson(string id, string patientId, string status, DateOnly day) => new()
    {
        ["resourceType"] = "Encounter", ["id"] = id,
        ["identifier"] = new JsonArray(new JsonObject { ["system"] = "https://example.invalid/fhir/sid/kakuu-encounter", ["value"] = $"ENC-{id}" }),
        ["status"] = status,
        ["class"] = new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/v3-ActCode", ["code"] = "AMB" },
        ["subject"] = new JsonObject { ["reference"] = $"Patient/{patientId}" },
        ["period"] = new JsonObject { ["start"] = $"{day:yyyy-MM-dd}T09:30:00+09:00" },
    };

    public Task<FhirReadResponse> ReadAsync(FhirReadRequest request, CancellationToken cancellationToken)
    {
        SingleCalls++;
        var (status, body) = Answer(request);
        if (status == 200)
        {
            AddForeign(request, body);
        }

        return Task.FromResult(new FhirReadResponse(status, body.ToJsonString()));
    }

    public async Task<FhirReadResponse> ReadBatchAsync(IReadOnlyList<FhirReadRequest> entries, CancellationToken cancellationToken)
    {
        var now = Interlocked.Increment(ref _inFlight);
        MaxConcurrentBatches = Math.Max(MaxConcurrentBatches, now);
        try
        {
            await Task.Yield();
            BatchCalls++;
            Batches.Add(entries.ToList());
            if (FailBatchCall == BatchCalls || Mutation == "whole-503")
            {
                return new FhirReadResponse(503, Outcome("transient").ToJsonString());
            }

            var list = new List<JsonObject>();
            foreach (var entry in entries)
            {
                var (status, body) = Answer(entry);
                list.Add(status == 200
                    ? new JsonObject { ["resource"] = body, ["response"] = new JsonObject { ["status"] = "200 OK" } }
                    : new JsonObject { ["response"] = new JsonObject { ["status"] = $"{status} Error", ["outcome"] = body } });
            }

            Mutate(entries, list);
            var bundle = new JsonObject
            {
                ["resourceType"] = "Bundle",
                ["type"] = Mutation == "not-batch-response" ? "transaction-response" : "batch-response",
                ["entry"] = new JsonArray(list.Select(e => (JsonNode?)e).ToArray()),
            };
            return new FhirReadResponse(200, bundle.ToJsonString());
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    private void Mutate(IReadOnlyList<FhirReadRequest> entries, List<JsonObject> list)
    {
        switch (Mutation)
        {
            case "one-entry-fewer":
                list.RemoveAt(list.Count - 1);
                break;
            case "one-entry-more":
                list.Add((JsonObject)list[0].DeepClone());
                break;
            case "two-entries-swapped":
            {
                // 同じ種類の entry の、最初の2つを入れ替える（Patient なら患者1と2、履歴なら患者1と2の Appointment）
                var type = entries[0].ResourceType;
                var second = Enumerable.Range(1, entries.Count - 1).First(i => entries[i].ResourceType == type);
                (list[0], list[second]) = (list[second], list[0]);
                break;
            }

            case "entry-422":
                list[^1] = new JsonObject { ["response"] = new JsonObject { ["status"] = "422 Unprocessable Entity", ["outcome"] = Outcome("too-costly") } };
                break;
            case "entry-404":
                list[^1] = new JsonObject { ["response"] = new JsonObject { ["status"] = "404 Not Found", ["outcome"] = Outcome("not-found") } };
                break;
            case "entry-400":
                list[0] = new JsonObject { ["response"] = new JsonObject { ["status"] = "400 Bad Request", ["outcome"] = Outcome("invalid") } };
                break;
            case "entry-with-next-page":
                ((JsonObject)list[0]["resource"]!)["link"] = new JsonArray(new JsonObject { ["relation"] = "next", ["url"] = "https://example.invalid/fhir/next" });
                break;
            case "entry-not-searchset":
                ((JsonObject)list[0]["resource"]!)["type"] = "collection";
                break;
            default:
                for (var i = 0; i < entries.Count; i++)
                {
                    if (list[i]["resource"] is JsonObject body) AddForeign(entries[i], body);
                }

                break;
        }
    }

    /// <summary>別の患者のリソースを1件混ぜる（最初に当たった entry だけ）。</summary>
    private void AddForeign(FhirReadRequest request, JsonObject searchset)
    {
        var foreignPatient = Mutation == "foreign-patient-in-entry" && request.ResourceType == "Patient";
        var foreignAppointment = Mutation == "foreign-appointment-in-entry" && request.ResourceType == "Appointment";
        var foreignEncounter = Mutation == "foreign-encounter-in-entry" && request.ResourceType == "Encounter";
        if (!(foreignPatient || foreignAppointment || foreignEncounter) || _foreignAdded) return;
        _foreignAdded = true;
        var other = "pt-foreign";
        JsonObject resource = foreignPatient ? PatientJson(other, "P-9999", system)
            : foreignAppointment ? AppointmentJson("ap-foreign", other, "booked", new DateOnly(2026, 12, 20), null)
            : EncounterJson("enc-foreign", other, "finished", new DateOnly(2026, 11, 30));
        // 0件の検索は entry を持たない（FHIR では空の配列は不正）ので、無ければ作る
        var entries = searchset["entry"] as JsonArray ?? new JsonArray();
        searchset["entry"] = entries;
        entries.Add(new JsonObject { ["resource"] = resource });
    }

    private bool _foreignAdded;

    private (int Status, JsonObject Body) Answer(FhirReadRequest request)
    {
        var p = request.Parameters.ToDictionary(x => x.Key, x => x.Value);
        IEnumerable<JsonObject> found;
        switch (request.ResourceType)
        {
            case "Patient" when p.TryGetValue("identifier", out var token):
            {
                var bar = token.IndexOf('|', StringComparison.Ordinal);
                var (sys, value) = (token[..bar], token[(bar + 1)..]);
                found = _patients.Where(r => (string?)r["identifier"]![0]!["system"] == sys && (string?)r["identifier"]![0]!["value"] == value)
                    .Select(r =>
                    {
                        var copy = (JsonObject)r.DeepClone();
                        if ((string?)copy["identifier"]![0]!["value"] == DropPatientIdOf) copy.Remove("id");
                        return copy;
                    });
                break;
            }

            case "Appointment" when p.TryGetValue("patient", out var patient):
                found = _appointments.Where(a => a.PatientId == patient).Select(a => (JsonObject)a.Resource.DeepClone());
                break;
            case "Encounter" when p.TryGetValue("patient", out var patient):
                found = _encounters.Where(a => a.PatientId == patient).Select(a => (JsonObject)a.Resource.DeepClone());
                break;
            default:
                return (400, Outcome("invalid"));
        }

        var result = new JsonObject { ["resourceType"] = "Bundle", ["type"] = "searchset" };
        var hits = found.Select(r => (JsonNode?)new JsonObject { ["resource"] = r }).ToArray();
        if (hits.Length > 0) result["entry"] = new JsonArray(hits); // 0件のとき entry は省く（空の配列は FHIR の JSON として不正）
        return (200, result);
    }

    private static JsonObject Outcome(string code) => new()
    {
        ["resourceType"] = "OperationOutcome",
        ["issue"] = new JsonArray(new JsonObject { ["severity"] = "error", ["code"] = code }),
    };
}
