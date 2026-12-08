using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 抽出の読みをまとめる batch の口（#417 順1、リスクA）の受入試験：同値の約束（T-BA1・AC3・AC8）、別の医療機関（T-BA1a）、監査（T-BA2）、認可と拒否の記録（T-BA3）、
/// 束の大きさの上限（T-BA4）、監査が書けないとき（T-BA5）、範囲ごとの分割と件数の上限（T-BA6）、機能の宣言（T-BA7）、
/// 操作の順番を乱数（種を固定）で入れ替えても、entry と患者・医療機関が取り違えられないこと（design-and-verification.md 3.5）。
/// 実装より先に qa が書いた（設計メモ docs/specs/fhir-read-batch.md v0.2 の 5〜7・11・12・13.1）。実装前なので Status=Pending（実装の PR で外す）。
/// 型・メソッドは反射で引く（FhirBatchReflection）。構造の試験（T-BA8・T-S3）は Issue417BatchStructureAcceptanceTests。
/// </summary>
[Trait("Issue", "417")]
public sealed class Issue417BatchAcceptanceTests : Issue417BatchTestBase
{
    private const string PendingReason = "Pending";

    /// <summary>種類の混ざった束（予定と受診を同じ束に。5.3）。ある・ない・検査用の数字の誤り・別の患者・status・date の範囲が entry で違う・同じ患者の重複を含む。</summary>
    private async Task<(Setup S, List<BatchEntry> Entries)> MixedScenarioAsync()
    {
        var s = await SetUpReceptionAsync();
        var patients = await RegisterManyAsync(s.Clerk, 2);
        var (p1, p2) = (patients[0], patients[1]);
        var today = await ServerTodayAsync(s.Clerk);
        await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(2), "09:00"));
        await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(3), "10:00", kind: "test_only"));
        var toCancel = await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(4), "11:00"));
        Assert.True((await CancelApptAsync(s.Clerk, toCancel.Id, p1.Id, toCancel.LastSequence)).IsSuccessStatusCode);
        await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var last = p1.Number[^1];
        var wrong = p1.Number[..^1] + (last == '9' ? '0' : (char)(last + 1)); // 検査用の数字の誤り
        var entries = new List<BatchEntry>
        {
            PatientByNumberEntry(p1.Number),
            PatientByNumberEntry("99999999"),
            PatientByNumberEntry(wrong),
            PatientByNumberEntry(p2.Number),
            PatientEntry(p1.Id),
            PatientEntry(Guid.NewGuid().ToString()),
            AppointmentEntry(p1.Id),
            AppointmentEntry(p1.Id, P("date", $"ge{Iso(today.AddDays(3))}")),
            AppointmentEntry(p1.Id, P("date", $"le{Iso(today.AddDays(2))}")),
            AppointmentEntry(p1.Id, P("status", "booked")),
            AppointmentEntry(p1.Id, P("status", "cancelled")),
            AppointmentEntry(p2.Id),
            AppointmentEntry(Guid.NewGuid().ToString()),
            EncounterEntry(p1.Id),
            EncounterEntry(p1.Id, P("date", $"ge{Iso(today)}")),
            EncounterEntry(p2.Id),
            AppointmentEntry(p1.Id), // 同じ患者の entry が2つ
        };
        return (s, entries);
    }

    // ---------- 同値の約束（T-BA1・AC3・AC8） ----------

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA1")]
    public async Task AC8_T_BA1_every_entry_of_a_mixed_batch_has_the_same_status_and_body_as_the_same_request_read_one_by_one()
    {
        var (s, entries) = await MixedScenarioAsync();

        var batch = await BatchAsync(s.Clerk, entries.ToArray());

        Assert.Equal(200, batch.Status);
        Assert.Equal("batch-response", (string?)batch.Node["type"]);
        var results = batch.Entries;
        Assert.Equal(entries.Count, results.Count); // 切り詰めず、数が合う（5.1・H3）
        for (var i = 0; i < entries.Count; i++)
        {
            var single = await SingleAsync(s.Clerk, entries[i]);
            AssertSameAsSingle(results[i], single, $"entry {i}（{entries[i].ResourceType}）");
        }

        // 実際に読めていること（全部が空・全部が 404 で同値に見えるだけの試験にしない）
        Assert.Single(results[0].Resources);
        Assert.Empty(results[1].Resources);
        Assert.Equal(200, results[4].Status);
        Assert.Equal(404, results[5].Status);
        Assert.True(results[6].Resources.Count >= 3);
        Assert.True(results[7].Resources.Count < results[6].Resources.Count); // 範囲の狭い entry が広い entry より少ない
        Assert.Single(results[13].Resources);
    }

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA1")]
    public async Task AC8_T_BA1_entries_that_the_single_read_refuses_for_arguments_or_kind_are_refused_the_same_way_and_record_nothing()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var entries = new[]
        {
            new BatchEntry("Observation", null, [P("patient", p1.Id)]), // 基本形にない種類
            new BatchEntry("Appointment", null, [P("patient", p1.Id), P("foo", "bar")]), // 知らない引数
            new BatchEntry("Appointment", null, [P("patient", p1.Id), P("patient", Guid.NewGuid().ToString())]), // patient は1つ
            new BatchEntry("Appointment", null, []), // patient がない
            new BatchEntry("Encounter", null, [P("patient", "not-a-guid")]),
        };
        var before = await FhirAuditRowsAsync(s.Tenant);
        var deniedBefore = await CountDenialRowsAsync(s.Tenant);
        var singles = new List<FhirResult>();
        foreach (var e in entries) singles.Add(await SingleAsync(s.Clerk, e));
        var afterSingles = await FhirAuditRowsAsync(s.Tenant);

        var batch = await BatchAsync(s.Clerk, entries);

        Assert.Equal(200, batch.Status);
        Assert.Equal(entries.Length, batch.Entries.Count);
        for (var i = 0; i < entries.Length; i++)
        {
            Assert.NotEqual(200, singles[i].Status); // 前提：どれも1件の読みで拒まれる
            AssertSameAsSingle(batch.Entries[i], singles[i], $"entry {i}");
        }

        Assert.Equal(Added(before, afterSingles), Added(afterSingles, await FhirAuditRowsAsync(s.Tenant))); // 記録の残り方も同じ（記録しない）
        Assert.Equal(deniedBefore, await CountDenialRowsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA1")]
    [Trait("Req", "AC3")]
    public async Task AC3_T_BA1_the_fhir_audit_set_of_a_batch_equals_the_set_of_reading_the_same_requests_one_by_one()
    {
        var (s, entries) = await MixedScenarioAsync();
        var start = await FhirAuditRowsAsync(s.Tenant);
        foreach (var e in entries) await SingleAsync(s.Clerk, e);
        var afterSingles = await FhirAuditRowsAsync(s.Tenant);

        var batch = await BatchAsync(s.Clerk, entries.ToArray());
        Assert.Equal(200, batch.Status);
        var afterBatch = await FhirAuditRowsAsync(s.Tenant);

        var singlesSet = Added(start, afterSingles).Order(StringComparer.Ordinal).ToList();
        var batchSet = Added(afterSingles, afterBatch).Order(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(singlesSet);
        Assert.Equal(singlesSet, batchSet); // 種類・成否・患者の集合が同じ。件数も同じ（entry ごとに1件。束で1件にまとめない。H7）
        // fhir.patient_searched の0件（番号が合わない・いない）を除き、成功の記録はすべて患者IDを持つ
        Assert.All(Added(afterSingles, afterBatch).Where(r => r.Contains("|succeeded|", StringComparison.Ordinal) && !r.StartsWith("fhir.patient_searched|", StringComparison.Ordinal)),
            r => Assert.DoesNotContain("|-", r, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA2")]
    public async Task AC3_T_BA2_successful_audit_of_a_batch_is_one_record_per_entry_in_the_order_of_the_entries_and_has_the_patient()
    {
        var s = await SetUpReceptionAsync();
        var patients = await RegisterManyAsync(s.Clerk, 3);
        var entries = new[]
        {
            AppointmentEntry(patients[2].Id),
            EncounterEntry(patients[0].Id),
            PatientEntry(patients[1].Id),
            AppointmentEntry(patients[0].Id),
            EncounterEntry(patients[2].Id),
        };
        var before = await FhirAuditRowsAsync(s.Tenant);

        var batch = await BatchAsync(s.Clerk, entries);

        Assert.Equal(200, batch.Status);
        string[] expected =
        [
            $"fhir.appointments_searched|succeeded|{patients[2].Id}",
            $"fhir.encounters_searched|succeeded|{patients[0].Id}",
            $"fhir.patient_read|succeeded|{patients[1].Id}",
            $"fhir.appointments_searched|succeeded|{patients[0].Id}",
            $"fhir.encounters_searched|succeeded|{patients[2].Id}",
        ];
        Assert.Equal(expected, Added(before, await FhirAuditRowsAsync(s.Tenant))); // entry の並びの順に連続して並ぶ（7節）
    }

    // ---------- 別の医療機関（T-BA1a。AC8。#308 の T-Z1 と同じ場面） ----------

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA1a")]
    public async Task AC8_T_BA1a_other_tenants_patient_with_appointment_and_encounter_and_the_same_patient_number_never_appears_in_a_batch()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pb = await RegisterOkAsync(b.Clerk, Person(1));
        var today = await ServerTodayAsync(b.Clerk);
        await TodayAppointmentAsync(b, pb.Id, today); // B の患者は予約を持つ
        await CreateOkAsync(b.Clerk, CreateBody(pb.Id, b)); // 受付（診察）も持つ
        var pa = await RegisterOkAsync(a.Clerk, Person(9));
        Assert.Equal(pb.Number, pa.Number); // 番号は医療機関ごとの連番なので重なる（ADR-0022）
        var missing = Guid.NewGuid().ToString();
        var auditBefore = await FhirAuditRowsAsync(a.Tenant);

        var batch = await BatchAsync(a.Clerk,
            PatientByNumberEntry(pa.Number), // 共通の番号
            PatientEntry(pb.Id),
            AppointmentEntry(pb.Id),
            EncounterEntry(pb.Id),
            AppointmentEntry(pa.Id),
            PatientEntry(missing),
            AppointmentEntry(missing),
            EncounterEntry(missing));

        Assert.Equal(200, batch.Status);
        var r = batch.Entries;
        Assert.Equal(8, r.Count);
        Assert.Equal(200, r[0].Status);
        Assert.Equal(pa.Id, (string?)Assert.Single(r[0].Resources)["id"]); // 番号の entry は A 自身の患者だけ
        Assert.Equal(404, r[1].Status);
        Assert.Equal(404, r[5].Status);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(r[5].Outcome!.ToJsonString(), r[1].Outcome!.ToJsonString())); // 「いない患者」と同じ本文
        foreach (var (other, missingEntry) in new[] { (2, 6), (3, 7) })
        {
            Assert.Equal(200, r[other].Status);
            Assert.Empty(r[other].Resources);
            Assert.True(JsonNode.DeepEquals(Normalize(r[missingEntry].Resource!), Normalize(r[other].Resource!)), "0件の本文が「いない患者」と同じでない");
        }

        Assert.Equal(200, r[4].Status);
        Assert.Empty(r[4].Resources);
        // 応答の生の本文に B の患者の ID・氏名が出ない
        Assert.DoesNotContain(pb.Id, batch.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("架空　太郎", batch.Json, StringComparison.Ordinal);
        // A の監査に pb がない。B の fhir.* の監査は0件
        var added = Added(auditBefore, await FhirAuditRowsAsync(a.Tenant));
        Assert.NotEmpty(added);
        Assert.All(added, row => Assert.DoesNotContain(pb.Id, row, StringComparison.Ordinal));
        Assert.False(await DenialOrAuditRowsContainAsync(a.Tenant, pb.Id));
        Assert.Equal(0, await CountAllFhirAuditAsync(b.Tenant));
        Assert.Equal(0, await CountDenialRowsAsync(b.Tenant));
    }

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA1a")]
    public async Task AC8_T_BA1a_when_a_limited_client_is_refused_the_denial_record_and_the_denied_audit_never_carry_the_other_tenants_patient()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pb = await RegisterOkAsync(b.Clerk, Person(1));
        var today = await ServerTodayAsync(b.Clerk);
        await TodayAppointmentAsync(b, pb.Id, today);
        await CreateOkAsync(b.Clerk, CreateBody(pb.Id, b));
        var pa = await RegisterOkAsync(a.Clerk, Person(9));
        string[] patientOnly = ["system/Patient.rs"]; // 予定・受診の範囲がない
        var deniedBefore = await CountDenialRowsAsync(a.Tenant);

        var batch = await BatchModeAsync(a.Clerk, "service", patientOnly,
            [AppointmentEntry(pb.Id), EncounterEntry(pb.Id), AppointmentEntry(pa.Id), PatientEntry(pa.Id)]);

        Assert.Equal(200, batch.Status);
        Assert.Equal([403, 403, 403, 200], batch.Entries.Select(e => e.Status));
        Assert.Equal(deniedBefore + 3, await CountDenialRowsAsync(a.Tenant)); // 拒んだ entry ごとに1件（pb の分も。いない患者と同じ扱い）
        Assert.False(await DenialOrAuditRowsContainAsync(a.Tenant, pb.Id)); // 患者の欄に pb が入らない（ExistingAsync の束の版）
        Assert.DoesNotContain(pb.Id, batch.Json, StringComparison.Ordinal);
        Assert.Equal(0, await CountAllFhirAuditAsync(b.Tenant));
        Assert.Equal(0, await CountDenialRowsAsync(b.Tenant));
        Assert.Equal(1, await CountFhirAuditAsync(a.Tenant, "fhir.appointments_searched", pa.Id, "denied"));
    }

    // ---------- 認可と拒否の記録（T-BA3） ----------

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA3")]
    public async Task AC8_T_BA3_staff_without_the_care_operation_gets_403_for_every_entry_with_a_denial_record_per_entry()
    {
        var s = await SetUpReceptionAsync();
        var staffs = await CareStaffsAsync(s);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var deniedBefore = await CountDenialRowsAsync(s.Tenant);

        var batch = await BatchAsync(staffs.Admin, PatientByNumberEntry(p1.Number), PatientEntry(p1.Id), AppointmentEntry(p1.Id), EncounterEntry(p1.Id));

        Assert.Equal(200, batch.Status);
        Assert.Equal(4, batch.Entries.Count);
        Assert.All(batch.Entries, e =>
        {
            Assert.Equal(403, e.Status);
            Assert.Equal("forbidden", e.IssueCode);
            Assert.DoesNotContain("架空　太郎", e.Json, StringComparison.Ordinal);
            Assert.DoesNotContain(p1.Number, e.Json, StringComparison.Ordinal);
        });
        Assert.Equal(deniedBefore + 4, await CountDenialRowsAsync(s.Tenant)); // entry ごとの拒否の記録（1件の読みと同じ）
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.patient_read", p1.Id, "denied"));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.appointments_searched", p1.Id, "denied"));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.encounters_searched", p1.Id, "denied"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'fhir.%' AND outcome = 'succeeded'", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA3")]
    public async Task AC8_T_BA3_client_with_only_the_patient_scope_gets_200_for_patient_entries_and_403_for_appointment_and_encounter_entries_of_the_same_batch()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        string[] patientOnly = ["system/Patient.rs"];
        var deniedBefore = await CountDenialRowsAsync(s.Tenant);

        var batch = await BatchModeAsync(s.Clerk, "service", patientOnly,
            [PatientByNumberEntry(p1.Number), AppointmentEntry(p1.Id), PatientEntry(p1.Id), EncounterEntry(p1.Id)]);

        Assert.Equal(200, batch.Status);
        Assert.Equal([200, 403, 200, 403], batch.Entries.Select(e => e.Status));
        Assert.Single(batch.Entries[0].Resources);
        Assert.Equal(deniedBefore + 2, await CountDenialRowsAsync(s.Tenant));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.appointments_searched", p1.Id, "denied"));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.encounters_searched", p1.Id, "denied"));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.patient_read", p1.Id, "succeeded"));
        // 拒んだ entry は1件の読みと同じ本文
        var single = await FhirModeAsync(s.Clerk, "service", "Appointment", null, patientOnly, P("patient", p1.Id));
        AssertSameAsSingle(batch.Entries[1], single, "拒んだ予定の entry");
    }

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA3")]
    public async Task AC8_T_BA3_denial_records_stay_even_when_the_callers_cancellation_token_is_already_cancelled_and_no_patient_data_is_returned()
    {
        var s = await SetUpReceptionAsync();
        var staffs = await CareStaffsAsync(s);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var before = await CountDenialRowsAsync(s.Tenant);

        var denied = await BatchModeAsync(staffs.Admin, "port-cancelled", null, [PatientEntry(p1.Id), AppointmentEntry(p1.Id), EncounterEntry(p1.Id)]);

        Assert.True(denied.Status is 200 or 499, $"想定外の状態 {denied.Status}"); // 取り消されたら何も返さない（499）。返っても 403 だけ
        if (denied.Status == 200) Assert.All(denied.Entries, e => Assert.Equal(403, e.Status));
        Assert.Equal(before + 3, await CountDenialRowsAsync(s.Tenant)); // 拒否の記録は呼んだ側の取り消しで消えない（6.3 の6）
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.patient_read", p1.Id, "denied"));

        var allowed = await BatchModeAsync(s.Clerk, "port-cancelled", null, [PatientEntry(p1.Id)]);
        Assert.NotEqual(200, allowed.Status); // 取り消した呼び出しは患者の情報を受け取らない
        Assert.DoesNotContain("架空", allowed.Json, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA3")]
    public async Task AC8_T_BA3_call_without_a_staff_user_is_401_login_and_reads_nothing()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        await using (var scope = Services.CreateAsyncScope())
        {
            var port = scope.ServiceProvider.GetRequiredService(FhirReadReflection.PortType);
            var (status, json) = await FhirBatchReflection.ReadBatchViaPortAsync(port, [FhirReadReflection.NewRequest("Appointment", null, [new("patient", p1.Id)])], Ct); // 医療機関も職員もなし
            Assert.Equal(401, status);
            Assert.DoesNotContain("架空", json, StringComparison.Ordinal);
            Assert.Null(JsonNode.Parse(json)!["entry"]);
        }

        Assert.Equal(0, await CountAllFhirAuditAsync(s.Tenant));
    }

    // ---------- 束の大きさの上限（T-BA4） ----------

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA4")]
    public async Task AC8_T_BA4_zero_entries_is_400_and_201_entries_is_422_without_reading_or_auditing_and_200_entries_pass()
    {
        var s = await SetUpReceptionAsync();
        var before = await FhirAuditRowsAsync(s.Tenant);
        static BatchEntry Miss(int i) => PatientByNumberEntry($"9999{i:D4}");

        var empty = await BatchAsync(s.Clerk);
        Assert.Equal(400, empty.Status);
        Assert.Equal("invalid", empty.IssueCode);
        Assert.Empty(empty.Entries);

        var over = await BatchAsync(s.Clerk, Enumerable.Range(0, 201).Select(Miss).ToArray());
        Assert.Equal(422, over.Status);
        Assert.Equal("too-costly", over.IssueCode);
        Assert.Empty(over.Entries); // 切り詰めて返さない（H3）

        Assert.Equal(before, await FhirAuditRowsAsync(s.Tenant)); // どの entry も読まれず、監査も残らない

        var exact = await BatchAsync(s.Clerk, Enumerable.Range(0, 200).Select(Miss).ToArray());
        Assert.Equal(200, exact.Status);
        Assert.Equal(200, exact.Entries.Count);
        Assert.All(exact.Entries, e => Assert.Equal(200, e.Status));
        Assert.Equal(200, Added(before, await FhirAuditRowsAsync(s.Tenant)).Count); // 200個はちょうど通る。entry ごとに1件
    }

    // ---------- 監査が書けないとき（T-BA5。H6） ----------

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA5")]
    public async Task AC8_T_BA5_when_the_audit_cannot_be_written_the_whole_batch_is_503_with_no_entry_and_no_success_audit()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var before = await FhirAuditRowsAsync(s.Tenant);

        BatchResult result;
        await using (await HoldAuditLockAsync(s.Tenant))
        {
            result = await BatchAsync(s.Clerk, PatientEntry(p1.Id), AppointmentEntry(p1.Id), EncounterEntry(p1.Id));
        }

        Assert.Equal(503, result.Status);
        Assert.Equal("transient", result.IssueCode);
        Assert.Empty(result.Entries);
        Assert.DoesNotContain("架空", result.Json, StringComparison.Ordinal);
        Assert.Equal(before, await FhirAuditRowsAsync(s.Tenant)); // 読めた分の成功の監査も残らない
    }

    // ---------- 範囲ごとの分割と件数の上限（T-BA6。H11） ----------

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA6")]
    public async Task AC8_T_BA6_only_the_patient_with_501_appointments_is_422_with_failed_audit_and_the_other_entries_of_the_batch_are_200()
    {
        var s = await SetUpReceptionAsync();
        var patients = await RegisterManyAsync(s.Clerk, 3);
        var (heavy, edge, light) = (patients[0], patients[1], patients[2]);
        var today = await ServerTodayAsync(s.Clerk);
        await SeedManyBookedAsync(s, heavy.Id, today.AddDays(1), 501);
        await SeedManyBookedAsync(s, edge.Id, today.AddDays(1), 500);
        await SeedBookedAsync(s, light.Id, today.AddDays(1));
        var entries = new[] { AppointmentEntry(light.Id), AppointmentEntry(heavy.Id), AppointmentEntry(edge.Id), PatientEntry(heavy.Id), AppointmentEntry(light.Id) };
        var before = await FhirAuditRowsAsync(s.Tenant);

        var batch = await BatchAsync(s.Clerk, entries);

        Assert.Equal(200, batch.Status);
        Assert.Equal([200, 422, 200, 200, 200], batch.Entries.Select(e => e.Status));
        Assert.Equal("too-costly", batch.Entries[1].IssueCode);
        Assert.Null(batch.Entries[1].Resource); // 切り詰めた中身を返さない
        Assert.Equal(500, batch.Entries[2].Resources.Count); // ちょうど 500 件は通る
        Assert.Single(batch.Entries[0].Resources);
        var added = Added(before, await FhirAuditRowsAsync(s.Tenant));
        Assert.Contains($"fhir.appointments_searched|failed|{heavy.Id}", added);
        Assert.Equal(1, added.Count(r => r.Contains("|failed|", StringComparison.Ordinal)));
        for (var i = 0; i < entries.Length; i++)
            AssertSameAsSingle(batch.Entries[i], await SingleAsync(s.Clerk, entries[i]), $"entry {i}");
    }

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA6")]
    public async Task AC8_T_BA6_appointments_with_different_date_ranges_in_one_batch_are_counted_per_range_not_cut_by_the_widest_range()
    {
        var s = await SetUpReceptionAsync();
        var patients = await RegisterManyAsync(s.Clerk, 2);
        var (p, q) = (patients[0], patients[1]);
        var today = await ServerTodayAsync(s.Clerk);
        var wide = (Name: "date", Value: $"ge{Iso(today)}");
        var narrow = (Name: "date", Value: $"ge{Iso(today.AddDays(100))}");
        // P：広い範囲に 600 件、そのうち新しい側の狭い範囲に 300 件（古い順に 501 件で切ると新しい側の行が落ちる形）
        await SeedManyBookedAsync(s, p.Id, today.AddDays(1), 300);
        await SeedManyBookedAsync(s, p.Id, today.AddDays(101), 300);
        // Q：広い範囲では 501 件、狭い範囲では 251 件（広い範囲でまとめて読むと狭い entry が誤って 422 になる形）
        await SeedManyBookedAsync(s, q.Id, today.AddDays(1), 250);
        await SeedManyBookedAsync(s, q.Id, today.AddDays(101), 251);
        var entries = new[] { AppointmentEntry(q.Id, narrow), AppointmentEntry(p.Id, wide), AppointmentEntry(p.Id, narrow), AppointmentEntry(q.Id, wide) };

        var batch = await BatchAsync(s.Clerk, entries);

        Assert.Equal(200, batch.Status);
        Assert.Equal([200, 422, 200, 422], batch.Entries.Select(e => e.Status));
        Assert.Equal(251, batch.Entries[0].Resources.Count); // Q の狭い entry は誤って 422 にならない
        Assert.Equal(300, batch.Entries[2].Resources.Count); // P の狭い entry は 300 件すべて（黙って欠けない）
        for (var i = 0; i < entries.Length; i++)
            AssertSameAsSingle(batch.Entries[i], await SingleAsync(s.Clerk, entries[i]), $"entry {i}");
    }

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA6")]
    public async Task AC8_T_BA6_encounters_with_different_date_ranges_in_one_batch_are_counted_per_range_too()
    {
        var s = await SetUpReceptionAsync();
        var patients = await RegisterManyAsync(s.Clerk, 2);
        var (p, q) = (patients[0], patients[1]);
        var today = await ServerTodayAsync(s.Clerk);
        var wide = (Name: "date", Value: $"ge{Iso(today.AddDays(-400))}");
        var narrow = (Name: "date", Value: $"ge{Iso(today.AddDays(-200))}");
        await SeedManyEncountersAsync(s, p.Id, today.AddDays(-399), 300); // 古い側
        await SeedManyEncountersAsync(s, p.Id, today.AddDays(-199), 300); // 新しい側（狭い範囲）
        await SeedManyEncountersAsync(s, q.Id, today.AddDays(-399), 250);
        await SeedManyEncountersAsync(s, q.Id, today.AddDays(-199), 251);
        var entries = new[] { EncounterEntry(q.Id, narrow), EncounterEntry(p.Id, wide), EncounterEntry(p.Id, narrow), EncounterEntry(q.Id, wide) };

        var batch = await BatchAsync(s.Clerk, entries);

        Assert.Equal(200, batch.Status);
        Assert.Equal([200, 422, 200, 422], batch.Entries.Select(e => e.Status));
        Assert.Equal(251, batch.Entries[0].Resources.Count);
        Assert.Equal(300, batch.Entries[2].Resources.Count);
        for (var i = 0; i < entries.Length; i++)
            AssertSameAsSingle(batch.Entries[i], await SingleAsync(s.Clerk, entries[i]), $"entry {i}");
    }

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA6")]
    public async Task AC8_T_BA6_entries_with_the_same_range_but_different_status_use_the_limit_before_the_status_filter()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        await SeedManyBookedAsync(s, p.Id, today.AddDays(1), 501); // status で絞ると 0件の entry でも、上限の判定は絞る前の件数（fhir-read-api.md 16節）
        var entries = new[] { AppointmentEntry(p.Id, P("status", "cancelled")), AppointmentEntry(p.Id, P("status", "booked")) };

        var batch = await BatchAsync(s.Clerk, entries);

        Assert.Equal(200, batch.Status);
        for (var i = 0; i < entries.Length; i++)
            AssertSameAsSingle(batch.Entries[i], await SingleAsync(s.Clerk, entries[i]), $"entry {i}");
        Assert.Equal([422, 422], batch.Entries.Select(e => e.Status));
    }

    // ---------- 機能の宣言（T-BA7） ----------

    [Fact]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA7")]
    public async Task AC8_T_BA7_metadata_declares_batch_but_not_transaction_and_a_metadata_entry_in_a_batch_is_400()
    {
        var s = await SetUpReceptionAsync();

        var metadata = await FhirAsync(s.Clerk, "metadata", null);
        Assert.Equal(200, metadata.Status);
        var codes = metadata.Node["rest"]!.AsArray().SelectMany(r => r!["interaction"]?.AsArray() ?? []).Select(i => (string?)i!["code"]).ToList();
        Assert.Contains("batch", codes);
        Assert.DoesNotContain("transaction", codes);
        Assert.Contains("200", metadata.Json, StringComparison.Ordinal); // 説明に上限の 200 を書く

        var batch = await BatchAsync(s.Clerk, new BatchEntry("metadata", null, []), PatientByNumberEntry("99999999"));
        Assert.Equal(200, batch.Status);
        Assert.Equal(400, batch.Entries[0].Status);
        Assert.Equal(200, batch.Entries[1].Status); // ほかの entry は進む
    }

    // ---------- 順番を入れ替えても成り立つこと（design-and-verification.md 3.5。H1） ----------

    [Theory]
    [Trait("Status", PendingReason)]
    [Trait("Req", "T-BA1")]
    [Trait("Req", "T-BA1a")]
    [InlineData(417001)]
    [InlineData(417002)]
    [InlineData(417003)]
    public async Task AC8_random_batches_never_mix_entries_patients_or_tenants_and_each_entry_answers_its_own_request(int seed)
    {
        var random = new Random(seed);
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var aPatients = await RegisterManyAsync(a.Clerk, 3);
        var bPatients = await RegisterManyAsync(b.Clerk, 2, firstPerson: 1); // A の最初の患者と同じ番号・同じ生年月日になる
        var today = await ServerTodayAsync(a.Clerk);
        var day = today.AddDays(-1);
        var appointmentCounts = new Dictionary<string, int>();
        foreach (var p in aPatients)
        {
            var count = random.Next(0, 4);
            appointmentCounts[p.Id] = count;
            for (var i = 0; i < count; i++) await SeedBookedAsync(a, p.Id, day, $"{9 + i:D2}:00");
        }

        foreach (var p in bPatients) await SeedBookedAsync(b, p.Id, day, "09:00");
        var auditBefore = await FhirAuditRowsAsync(a.Tenant);
        var missing = Guid.NewGuid().ToString();

        for (var round = 0; round < 3; round++)
        {
            var entries = new List<BatchEntry>();
            var length = random.Next(6, 30);
            for (var i = 0; i < length; i++)
            {
                var pick = random.Next(5);
                var ap = aPatients[random.Next(aPatients.Count)];
                var bp = bPatients[random.Next(bPatients.Count)];
                entries.Add(pick switch
                {
                    0 => AppointmentEntry(ap.Id, P("date", $"ge{Iso(day)}")),
                    1 => AppointmentEntry(bp.Id, P("date", $"ge{Iso(day)}")), // 別の医療機関の患者
                    2 => PatientEntry(random.Next(2) == 0 ? ap.Id : bp.Id),
                    3 => PatientByNumberEntry(aPatients[random.Next(aPatients.Count)].Number),
                    _ => EncounterEntry(random.Next(3) == 0 ? missing : ap.Id),
                });
            }

            var batch = await BatchAsync(a.Clerk, entries.ToArray());

            Assert.Equal(200, batch.Status);
            Assert.Equal(entries.Count, batch.Entries.Count);
            for (var i = 0; i < entries.Count; i++)
            {
                var (entry, result) = (entries[i], batch.Entries[i]);
                var idValue = entry.Id ?? entry.Parameters.FirstOrDefault(x => x.Name == "patient").Value;
                var mineId = aPatients.Any(p => p.Id == idValue) ? idValue : null;
                switch (entry.ResourceType)
                {
                    case "Appointment":
                        Assert.Equal(200, result.Status);
                        Assert.Equal(mineId is null ? 0 : appointmentCounts[mineId], result.Resources.Count);
                        Assert.All(result.Resources, r => Assert.Contains($"Patient/{idValue}", r.ToJsonString(), StringComparison.Ordinal));
                        break;
                    case "Patient" when entry.Id is not null:
                        Assert.Equal(mineId is null ? 404 : 200, result.Status);
                        if (mineId is not null) Assert.Equal(mineId, (string?)result.Resource!["id"]);
                        break;
                    case "Patient":
                        var number = entry.Parameters[0].Value.Split('|')[1];
                        Assert.Equal(aPatients.Single(p => p.Number == number).Id, (string?)Assert.Single(result.Resources)["id"]);
                        break;
                    default:
                        Assert.Equal(200, result.Status);
                        Assert.Empty(result.Resources);
                        break;
                }

                foreach (var bp in bPatients) Assert.DoesNotContain(bp.Id, result.Json, StringComparison.Ordinal);
            }
        }

        Assert.All(Added(auditBefore, await FhirAuditRowsAsync(a.Tenant)), row => Assert.All(bPatients, bp => Assert.DoesNotContain(bp.Id, row, StringComparison.Ordinal)));
        Assert.Equal(0, await CountAllFhirAuditAsync(b.Tenant));
    }
}
