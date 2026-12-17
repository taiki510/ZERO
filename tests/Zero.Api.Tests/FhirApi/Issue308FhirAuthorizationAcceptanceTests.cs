using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 本体の標準 API の読みの基本形（#308、リスクA）の受入試験：認可と医療機関の分離（受入条件6。T-Z1〜T-Z11）、本体の側の監査（T-L3 のうち口の側）、
/// 操作の順番を乱数（種を固定）で入れ替えても、患者の取り違えと医療機関の混ざりが起きないこと（design-and-verification.md 3.5）。
/// 実装より先に qa が書いた（設計メモ docs/specs/fhir-read-api.md v0.3 の 4.2・4.3・7・8.1・11・12.1）。実装の PR（#308）で Status=Pending を外した。
/// </summary>
[Trait("Issue", "308")]
public sealed class Issue308FhirAuthorizationAcceptanceTests : FhirApiTestBase
{
    // ---------- 医療機関の分離（T-Z1） ----------

    [Fact]
    [Trait("Req", "T-Z1")]
    public async Task AC6_T_Z1_other_tenants_patient_is_the_same_404_as_a_missing_id_and_zero_results_in_searches()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pb = await RegisterOkAsync(b.Clerk, Person(1));
        var today = await ServerTodayAsync(b.Clerk);
        await TodayAppointmentAsync(b, pb.Id, today);
        await CreateOkAsync(b.Clerk, CreateBody(pb.Id, b));
        var pa = await RegisterOkAsync(a.Clerk, Person(9));

        var otherTenant = await FhirAsync(a.Clerk, "Patient", pb.Id);
        var missing = await FhirAsync(a.Clerk, "Patient", Guid.NewGuid().ToString());
        Assert.Equal(404, otherTenant.Status);
        Assert.Equal(404, missing.Status);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(missing.Json, otherTenant.Json), $"{missing.Json} / {otherTenant.Json}");

        // 患者番号は医療機関ごとの連番なので、A と B の最初の患者は同じ番号になる（ADR-0022）。番号が重なっていても、
        // A で B の患者の番号を引いて返るのは A 自身の患者だけで、B の患者（ID・内容）は返らない。
        Assert.Equal(pb.Number, pa.Number);
        var byNumber = await PatientByNumberAsync(a.Clerk, pb.Number);
        Assert.Equal(200, byNumber.Status);
        Assert.Equal(pa.Id, (string?)Assert.Single(byNumber.Resources)["id"]);
        Assert.DoesNotContain(pb.Id, byNumber.Json, StringComparison.Ordinal);
        var appointments = await AppointmentsAsync(a.Clerk, pb.Id);
        Assert.Equal(200, appointments.Status);
        Assert.Empty(appointments.Resources);
        var encounters = await EncountersAsync(a.Clerk, pb.Id);
        Assert.Equal(200, encounters.Status);
        Assert.Empty(encounters.Resources);
        Assert.DoesNotContain("架空　太郎", otherTenant.Json + appointments.Json + encounters.Json, StringComparison.Ordinal);

        // 拒んだときも記録の差で他の医療機関の患者の有無を見せない：A の監査に B の患者IDは入らない（8.1）
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND patient_id = @p", ("t", a.Tenant.Id), ("p", Guid.Parse(pb.Id))));
        Assert.Equal(0, await CountAllFhirAuditAsync(b.Tenant));
    }

    [Fact]
    [Trait("Req", "T-Z1")]
    public async Task AC6_T_Z1_same_patient_number_in_two_tenants_returns_only_the_callers_patient()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pa = await RegisterOkAsync(a.Clerk, Person(1));
        var pb = await RegisterOkAsync(b.Clerk, Person(2));
        Assert.Equal(pa.Number, pb.Number); // 番号は医療機関ごとに振るので、最初の患者は同じ番号になる（ADR-0022）

        var fromA = await PatientByNumberAsync(a.Clerk, pa.Number);
        var fromB = await PatientByNumberAsync(b.Clerk, pb.Number);

        Assert.Equal(pa.Id, (string?)Assert.Single(fromA.Resources)["id"]);
        Assert.Equal(pb.Id, (string?)Assert.Single(fromB.Resources)["id"]);
    }

    // ---------- 職員の確かめ（T-Z2・T-Z3・T-Z4） ----------

    [Fact]
    [Trait("Req", "T-Z2")]
    public async Task AC6_T_Z2_staff_without_any_care_operation_gets_403_and_a_denial_record_for_every_read()
    {
        var s = await SetUpReceptionAsync();
        var staffs = await CareStaffsAsync(s);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var deniedBefore = await CountDenialRowsAsync(s.Tenant);

        var reads = new[]
        {
            await PatientByNumberAsync(staffs.Admin, p1.Number),
            await FhirAsync(staffs.Admin, "Patient", p1.Id),
            await AppointmentsAsync(staffs.Admin, p1.Id),
            await EncountersAsync(staffs.Admin, p1.Id),
        };

        foreach (var read in reads)
        {
            Assert.Equal(403, read.Status);
            Assert.Equal("forbidden", read.IssueCode);
            Assert.DoesNotContain("架空　太郎", read.Json, StringComparison.Ordinal);
            IdentifierNoise.AssertNumberNotShown(p1.Number, read.Json); // 本文の日付・時刻・GUID と重なっても落ちない（#705）
        }

        Assert.Equal(deniedBefore + 4, await CountDenialRowsAsync(s.Tenant));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.patient_read", p1.Id, "denied"));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.appointments_searched", p1.Id, "denied"));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.encounters_searched", p1.Id, "denied"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'fhir.%' AND outcome = 'succeeded'", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "T-Z2")]
    public async Task AC6_T_Z2_dietitian_with_care_task_read_but_not_enrollment_manage_can_read()
    {
        var s = await SetUpReceptionAsync();
        var staffs = await CareStaffsAsync(s);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        Assert.Equal(200, (await PatientByNumberAsync(staffs.Dietitian, p1.Number)).Status);
        Assert.Equal(200, (await FhirAsync(staffs.Dietitian, "Patient", p1.Id)).Status);
        Assert.Equal(200, (await AppointmentsAsync(staffs.Dietitian, p1.Id)).Status);
        Assert.Equal(200, (await EncountersAsync(staffs.Dietitian, p1.Id)).Status);
    }

    [Fact]
    [Trait("Req", "T-Z3")]
    public async Task AC6_T_Z3_dietitian_and_clerk_see_the_same_appointments_including_kinds_hidden_from_the_dietitians_appointment_screen()
    {
        var s = await SetUpReceptionAsync();
        var staffs = await CareStaffsAsync(s);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(3), kind: "consultation"));
        await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(4), kind: "test_only"));
        await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(5), kind: "nutrition_guidance"));

        var byClerk = await AppointmentsAsync(staffs.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));
        var byDietitian = await AppointmentsAsync(staffs.Dietitian, p1.Id, P("date", $"ge{Iso(today)}"));

        Assert.Equal(3, byClerk.Resources.Count);
        Assert.Equal(byClerk.Resources.Select(r => r.ToJsonString()), byDietitian.Resources.Select(r => r.ToJsonString()));
    }

    [Fact]
    [Trait("Req", "T-Z4")]
    public async Task AC6_T_Z4_call_without_a_staff_user_is_401_login_and_reads_nothing()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        // 要求のスコープの外（夜間の自動の抽出のような、職員のいない呼び出し）。医療機関だけを設定して呼ぶ
        await using (var scope = Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(s.Tenant.Id), Ct);
            var port = scope.ServiceProvider.GetRequiredService(FhirReadReflection.PortType);
            var (status, json) = await FhirReadReflection.ReadViaPortAsync(port, FhirReadReflection.NewRequest("Patient", p1.Id, []), Ct);
            Assert.Equal(401, status);
            Assert.Contains("\"login\"", json, StringComparison.Ordinal);
            Assert.DoesNotContain("架空", json, StringComparison.Ordinal);
        }

        // 医療機関も未設定
        await using (var scope = Services.CreateAsyncScope())
        {
            var port = scope.ServiceProvider.GetRequiredService(FhirReadReflection.PortType);
            var (status, json) = await FhirReadReflection.ReadViaPortAsync(port, FhirReadReflection.NewRequest("Appointment", null, [new("patient", p1.Id)]), Ct);
            Assert.Equal(401, status);
            Assert.DoesNotContain("架空", json, StringComparison.Ordinal);
        }

        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'fhir.%' AND outcome = 'succeeded'", ("t", s.Tenant.Id)));
    }

    // ---------- 患者の取り違え（T-Z7） ----------

    [Fact]
    [Trait("Req", "T-Z7")]
    public async Task AC6_T_Z7_same_name_patients_never_return_each_others_records()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id)); // 同じ氏名・同じ読み・別の生年月日
        var today = await ServerTodayAsync(s.Clerk);
        var a1 = await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(2)));
        var a2 = await CreateApptOkAsync(s.Clerk, ApptBody(p2.Id, s, today.AddDays(2), "10:30"));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s, s.Diabetes));

        Assert.Equal(p1.Id, (string?)Assert.Single((await PatientByNumberAsync(s.Clerk, p1.Number)).Resources)["id"]);
        Assert.Equal(p2.Id, (string?)Assert.Single((await PatientByNumberAsync(s.Clerk, p2.Number)).Resources)["id"]);
        Assert.Equal("1980-04-03", (string?)(await FhirAsync(s.Clerk, "Patient", p2.Id)).Node["birthDate"]);
        Assert.Equal([a1.Id], (await AppointmentsAsync(s.Clerk, p1.Id)).Resources.Select(r => (string)r["id"]!));
        Assert.Equal([a2.Id], (await AppointmentsAsync(s.Clerk, p2.Id)).Resources.Select(r => (string)r["id"]!));
        Assert.Equal([e1], (await EncountersAsync(s.Clerk, p1.Id)).Resources.Select(r => (string)r["id"]!));
        Assert.Equal([e2], (await EncountersAsync(s.Clerk, p2.Id)).Resources.Select(r => (string)r["id"]!));
        foreach (var appointment in (await AppointmentsAsync(s.Clerk, p2.Id)).Resources)
            Assert.DoesNotContain(p1.Id, appointment.ToJsonString(), StringComparison.Ordinal);
    }

    // ---------- 出さない項目（T-Z6） ----------

    [Fact]
    [Trait("Req", "T-Z6")]
    public async Task AC6_T_Z6_patient_never_carries_address_telecom_deceased_or_link()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        Assert.True((await LinkAsync(s.Clerk, p1.Id, p2.Id, "架空の同一人物の疑いＬＮＫ")).IsSuccessStatusCode); // 同一人物の疑いの印を付けた状態で

        var read = await FhirAsync(s.Clerk, "Patient", p1.Id);
        var search = await PatientByNumberAsync(s.Clerk, p1.Number);
        Assert.Equal(200, read.Status);
        Assert.Equal(200, search.Status);
        foreach (var patient in new[] { read.Node, Assert.Single(search.Resources) })
        {
            foreach (var field in new[] { "address", "telecom", "deceasedBoolean", "deceasedDateTime", "link", "contact" })
                Assert.Null(patient[field]);
        }

        foreach (var json in new[] { read.Json, search.Json })
        {
            foreach (var text in new[] { "架空県", "架空市", "1000001", "000-0000-0001", "ＬＮＫ", p2.Id })
                Assert.DoesNotContain(text, json, StringComparison.Ordinal);
        }
    }

    // ---------- 呼んだ側のトランザクションと取り消し（T-Z8・T-Z11） ----------

    [Fact]
    [Trait("Req", "T-Z8")]
    public async Task AC6_T_Z8_read_and_audit_commit_in_their_own_transaction_even_if_the_caller_rolls_back()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        var result = await FhirModeAsync(s.Clerk, "port-in-caller-transaction", "Appointment", null, null, P("patient", p1.Id));

        Assert.Equal(200, result.Status);
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.appointments_searched", p1.Id, "succeeded"));
    }

    [Fact]
    [Trait("Req", "T-Z11")]
    public async Task AC6_T_Z11_denial_is_recorded_even_when_the_callers_cancellation_token_is_already_cancelled()
    {
        var s = await SetUpReceptionAsync();
        var staffs = await CareStaffsAsync(s);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var before = await CountDenialRowsAsync(s.Tenant);

        var result = await FhirModeAsync(staffs.Admin, "port-cancelled", "Patient", p1.Id, null);

        Assert.True(result.Status is 403 or 499, $"想定外の状態 {result.Status}");
        Assert.Equal(before + 1, await CountDenialRowsAsync(s.Tenant));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.patient_read", p1.Id, "denied"));
    }

    [Fact]
    [Trait("Req", "T-Z11")]
    public async Task AC6_T_Z11_a_cancelled_caller_gets_no_patient_data()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        var result = await FhirModeAsync(s.Clerk, "port-cancelled", "Patient", p1.Id, null);

        Assert.NotEqual(200, result.Status);
        Assert.DoesNotContain("架空", result.Json, StringComparison.Ordinal);
    }

    // ---------- クライアントの範囲（T-Z9・T-Z10） ----------

    [Fact]
    [Trait("Req", "T-Z9")]
    public async Task AC6_T_Z9_client_with_only_patient_scope_cannot_search_appointments_or_encounters_and_is_recorded_as_denied()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        string[] patientOnly = ["system/Patient.rs"];
        var before = await CountDenialRowsAsync(s.Tenant);

        var byNumber = await FhirModeAsync(s.Clerk, "service", "Patient", null, patientOnly, P("identifier", $"{PatientNumberSystem}|{p1.Number}"));
        var appointments = await FhirModeAsync(s.Clerk, "service", "Appointment", null, patientOnly, P("patient", p1.Id));
        var encounters = await FhirModeAsync(s.Clerk, "service", "Encounter", null, patientOnly, P("patient", p1.Id));

        Assert.Equal(200, byNumber.Status);
        Assert.Single(byNumber.Resources);
        Assert.Equal(403, appointments.Status);
        Assert.Equal("forbidden", appointments.IssueCode);
        Assert.Equal(403, encounters.Status);
        Assert.Equal(before + 2, await CountDenialRowsAsync(s.Tenant));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.appointments_searched", p1.Id, "denied"));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.encounters_searched", p1.Id, "denied"));
    }

    [Fact]
    [Trait("Req", "T-Z9")]
    public async Task AC6_T_Z9_client_with_search_only_scope_cannot_read_patient_by_id()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        string[] searchOnly = ["system/Patient.s"];

        Assert.Equal(403, (await FhirModeAsync(s.Clerk, "service", "Patient", p1.Id, searchOnly)).Status);
        Assert.Equal(200, (await FhirModeAsync(s.Clerk, "service", "Patient", null, searchOnly, P("identifier", $"{PatientNumberSystem}|{p1.Number}"))).Status);
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.patient_read", p1.Id, "denied"));
    }

    [Fact]
    [Trait("Req", "T-Z10")]
    public async Task AC6_T_Z10_port_from_di_is_judged_as_the_builtin_zero_care_support_client()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        string[] searchOnly = ["system/Patient.s"];

        var viaService = await FhirModeAsync(s.Clerk, "service", "Patient", p1.Id, searchOnly);
        var viaPort = await FhirAsync(s.Clerk, "Patient", p1.Id);
        var viaPortAppointments = await AppointmentsAsync(s.Clerk, p1.Id);

        Assert.Equal(403, viaService.Status);
        Assert.Equal(200, viaPort.Status); // 内蔵のクライアントは system/Patient.rs を持つ
        Assert.Equal(200, viaPortAppointments.Status);
    }

    // ---------- 本体の側の監査（T-L3 のうち口の側。8.1） ----------

    [Fact]
    [Trait("Req", "T-L3")]
    public async Task AC6_T_L3_each_read_writes_one_fhir_audit_with_the_patient_and_zero_result_searches_too()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterWithLongNumberAsync(s, Person(1)); // 短い番号は監査の行の GUID・時刻の中に偶然現れるので、長い番号にする

        await PatientByNumberAsync(s.Clerk, p1.Number);
        await FhirAsync(s.Clerk, "Patient", p1.Id);
        var noAppointments = await AppointmentsAsync(s.Clerk, p1.Id);
        var noEncounters = await EncountersAsync(s.Clerk, p1.Id);
        await PatientByNumberAsync(s.Clerk, "99999999");
        await FhirAsync(s.Clerk, "metadata", null);

        Assert.Empty(noAppointments.Resources);
        Assert.Empty(noEncounters.Resources);
        Assert.Equal(2, await CountFhirAuditAsync(s.Tenant, "fhir.patient_read", p1.Id, "succeeded"));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.appointments_searched", p1.Id, "succeeded"));
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.encounters_searched", p1.Id, "succeeded"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'fhir.patient_searched' AND patient_id IS NULL", ("t", s.Tenant.Id)));
        Assert.Equal(5, await CountAllFhirAuditAsync(s.Tenant)); // metadata は記録しない
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'fhir.%' AND (actor_kind <> 'staff' OR target_type IS NOT NULL OR target_id IS NOT NULL)", ("t", s.Tenant.Id)));
        Assert.False(await AuditRowsContainStandaloneAsync(s.Tenant, p1.Number)); // 番号は識別子として独立した形で照合する（部分一致にしない）
        Assert.False(await AuditRowsContainAsync(s.Tenant, PatientNumberSystem));
    }

    [Fact]
    [Trait("Req", "T-L3")]
    public async Task AC6_T_L3_when_the_audit_cannot_be_written_the_read_returns_503_and_no_patient_data()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        FhirResult result;
        await using (await HoldAuditLockAsync(s.Tenant))
        {
            result = await FhirAsync(s.Clerk, "Patient", p1.Id);
        }

        Assert.Equal(503, result.Status);
        Assert.Equal("transient", result.IssueCode);
        Assert.DoesNotContain("架空", result.Json, StringComparison.Ordinal);
    }

    // ---------- 順番を入れ替えても成り立つこと（design-and-verification.md 3.5） ----------

    [Theory]
    [Trait("Req", "T-Z1")]
    [Trait("Req", "T-Z7")]
    [InlineData(308001)]
    [InlineData(308002)]
    [InlineData(308003)]
    public async Task AC6_random_order_of_operations_never_mixes_patients_or_tenants_in_any_read(int seed)
    {
        var random = new Random(seed);
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var today = await ServerTodayAsync(a.Clerk);
        var patients = new List<(Setup S, Registered P)>
        {
            (a, await RegisterOkAsync(a.Clerk, Person(1))),
            (b, await RegisterOkAsync(b.Clerk, Person(3))),
        };
        patients.Insert(1, (a, await RegisterOkAsync(a.Clerk, Person(2), Decision(patients[0].P.Id)))); // 同姓同名・同じ読みの別の患者
        var day = today.AddDays(-1); // 来院せずにできる過去の日（Issue368 と同じ）
        var expected = new Dictionary<string, Dictionary<string, string>>(); // 患者 → 予約ID → 期待する FHIR の status
        foreach (var (_, p) in patients) expected[p.Id] = [];

        for (var step = 0; step < 16; step++)
        {
            var (s, p) = patients[random.Next(patients.Count)];
            var mine = expected[p.Id];
            switch (random.Next(4))
            {
                case 0:
                {
                    var id = await SeedBookedAsync(s, p.Id, day, $"{random.Next(8, 18):D2}:{random.Next(0, 4) * 15:D2}");
                    mine[id] = "booked";
                    break;
                }

                case 1 when mine.ContainsValue("booked"):
                {
                    var id = mine.First(kv => kv.Value == "booked").Key;
                    Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, id, p.Id, await LastSequenceInDbAsync(id))).StatusCode);
                    mine[id] = "noshow";
                    break;
                }

                case 2 when mine.ContainsValue("booked"):
                {
                    var id = mine.Last(kv => kv.Value == "booked").Key;
                    Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, id, p.Id, await LastSequenceInDbAsync(id))).StatusCode);
                    mine[id] = "cancelled";
                    break;
                }

                case 3 when mine.ContainsValue("noshow"):
                {
                    var id = mine.First(kv => kv.Value == "noshow").Key;
                    Assert.Equal(HttpStatusCode.OK, (await RevertNoShowAsync(s.Clerk, id, p.Id, await LastSequenceInDbAsync(id), "架空の戻し")).StatusCode);
                    mine[id] = "booked";
                    break;
                }

                default:
                    break;
            }

            // 毎回、ランダムな読み手で全患者を読み、取り違えと混ざりがないこと
            foreach (var (reader, readerPatient) in patients.OrderBy(_ => random.Next()))
            {
                var result = await AppointmentsAsync(reader.Clerk, readerPatient.Id, P("date", $"ge{Iso(day)}"));
                Assert.Equal(200, result.Status);
                var got = result.Resources.ToDictionary(r => (string)r["id"]!, r => (string)r["status"]!);
                Assert.Equal(expected[readerPatient.Id].OrderBy(kv => kv.Key, StringComparer.Ordinal), got.OrderBy(kv => kv.Key, StringComparer.Ordinal));
                foreach (var r in result.Resources)
                    Assert.Contains($"Patient/{readerPatient.Id}", r.ToJsonString(), StringComparison.Ordinal);
                var otherTenant = reader.Tenant.Id == a.Tenant.Id ? b : a;
                Assert.Empty((await AppointmentsAsync(otherTenant.Clerk, readerPatient.Id)).Resources); // 別の医療機関からは見えない
            }
        }
    }
}
