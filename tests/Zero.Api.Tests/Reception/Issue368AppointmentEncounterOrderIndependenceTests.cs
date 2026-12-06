using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 予約と受付の操作の順番を乱数（種を固定）で入れ替えても成り立つべきことの試験（docs/process/design-and-verification.md 3.5。#368、リスクA。
/// 設計メモ appointments.md 11.1 の T-2 の「順番を変えても成り立つ試験」）。T-2 が作る主な防御ごとに置く：
///  (A) 予約と受付の食い違いの防止（HZ-204 (b)、6.2 の不変条件 1〜4）：予約の作成・変更・来院せず・戻し・取消、予約から受付、予約なしの受付、
///      受付の取消、診察の開始、記録の確定をどの順番で流しても、来院・受診済みの予約の受付は取り消されておらず、同じ予約を指す取り消されていない受付は多くても1つ、
///      予約済み・来院せず・取り消しの予約を指す取り消されていない受付はなく、出来事の並びは欠けない。
///  (B) 患者の取り違えの防止（HZ-204 (a)）：同じ読みの別の患者の画面からの「予約から受付」は、どの順番でも 409 appointment-patient-mismatch で何も書かない。
///      受付の患者と予約の患者は、どの順番でも一致する。
/// どの場合も 5xx を返さない。落ちたら、種と操作の列（種類と順番だけ。氏名などの値は出さない）を失敗の文に出す。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Issue", "368")]
[Trait("Status", "Pending")]
public sealed class Issue368AppointmentEncounterOrderIndependenceTests : Issue368Base
{
    public enum Focus { Invariants, WrongPatient }

    private sealed record Visit(string Id, string PatientId, bool Linked);

    [Theory]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    [InlineData(368001, Focus.Invariants)]
    [InlineData(368002, Focus.Invariants)]
    [InlineData(368003, Focus.WrongPatient)]
    [InlineData(368004, Focus.Invariants)]
    [InlineData(368005, Focus.WrongPatient)]
    public async Task REQ101_8_HZ204_appointment_and_encounter_links_hold_in_any_order_of_operations(int seed, Focus focus)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var nurse = await LoginAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id)); // 同じ氏名・同じ読み
        var patients = new[] { p1.Id, p2.Id };
        var front = new[] { s.Clerk, nurse };
        var today = await ServerTodayAsync(s.Clerk);

        var appointments = new List<(string Id, string PatientId)>();
        var hour = 0;
        foreach (var patient in patients)
            for (var i = 0; i < 3; i++)
                appointments.Add((await SeedBookedAsync(s, patient, today, $"{hour++:D2}:00"), patient));
        appointments.Add((await SeedBookedAsync(s, p1.Id, today.AddDays(-1)), p1.Id)); // 今日でない予約（結び付けは 409 not-today）
        var encounters = new List<Visit>();
        var log = new List<string>();
        string Why() => $"種 {seed}・{focus}：{string.Join(" ", log)}";

        for (var step = 0; step < 60; step++)
        {
            var op = random.Next(focus == Focus.WrongPatient ? 11 : 10);
            var actor = front[random.Next(front.Length)];
            var (appointmentId, appointmentPatient) = appointments[random.Next(appointments.Count)];
            log.Add($"{step}:op{op}:a{appointments.FindIndex(a => a.Id == appointmentId)}");
            HttpResponseMessage response;
            switch (op)
            {
                case 0: // 予約から受付（正しい患者）。同じ読みの患者の疑いの印は認めて送る
                case 1:
                {
                    var revert = random.Next(2) == 0;
                    var body = ArriveBody(appointmentPatient, s, appointmentId, revert, acknowledged: true);
                    body["sameDayReason"] = "架空の理由";
                    response = await CreateAsync(actor, body);
                    if (response.StatusCode == HttpStatusCode.Created)
                        encounters.Add(new Visit((string)(await JsonOf(response))!["encounterId"]!, appointmentPatient, true));
                    break;
                }
                case 2: // 予約なしの受付
                {
                    var patient = patients[random.Next(patients.Length)];
                    var body = CreateBody(patient, s, acknowledged: true, sameDayReason: "架空の理由", department: random.Next(2) == 0 ? s.Internal : s.Diabetes);
                    response = await CreateAsync(actor, body);
                    if (response.StatusCode == HttpStatusCode.Created)
                        encounters.Add(new Visit((string)(await JsonOf(response))!["encounterId"]!, patient, false));
                    break;
                }
                case 3: // 受付の取消（同じ受付への送り直しも含む）
                    if (encounters.Count == 0) continue;
                    var cancelling = encounters[random.Next(encounters.Count)];
                    response = await CancelAsync(actor, cancelling.Id, cancelling.PatientId, "架空の理由");
                    break;
                case 4: // 診察の開始
                    if (encounters.Count == 0) continue;
                    var starting = encounters[random.Next(encounters.Count)];
                    response = await StartAsync(s.Physician, starting.Id, starting.PatientId);
                    break;
                case 5: // 記録の確定
                {
                    if (encounters.Count == 0) continue;
                    var finalizing = encounters[random.Next(encounters.Count)];
                    var draft = await s.Physician.PostAsync($"{Enc}/{finalizing.Id}/records", new JsonObject
                    {
                        ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = finalizing.PatientId, ["recordType"] = "physician_soap",
                    });
                    if (draft.StatusCode != HttpStatusCode.Created)
                    {
                        response = draft;
                        break;
                    }

                    var json = (await JsonOf(draft))!;
                    var recordId = (string)json["recordId"]!;
                    var accepted = (await GetEncounterAsync(s.Physician, finalizing.Id))["acceptedAt"]!.GetValue<DateTimeOffset>();
                    var saved = await s.Physician.SendAsync(HttpMethod.Put, $"/api/records/{recordId}/draft", new JsonObject
                    {
                        ["patientId"] = finalizing.PatientId, ["encounterId"] = finalizing.Id, ["expectedRevision"] = (int)json["revision"]!,
                        ["subjective"] = "架空の訴え", ["objective"] = "", ["assessment"] = "", ["plan"] = "", ["clinicalAt"] = accepted.ToString("O", Inv),
                    });
                    Assert.True((int)saved.StatusCode < 500, $"{(int)saved.StatusCode} {Why()}");
                    response = saved.StatusCode == HttpStatusCode.OK
                        ? await FinalizeRecordAsync(s.Physician, recordId, finalizing.PatientId, finalizing.Id, (int)(await JsonOf(saved))!["revision"]!)
                        : saved;
                    break;
                }
                case 6: // 来院せず
                    response = await NoShowAsync(actor, appointmentId, appointmentPatient, await LastSequenceInDbAsync(appointmentId));
                    break;
                case 7: // 来院せずを戻す
                    response = await RevertNoShowAsync(actor, appointmentId, appointmentPatient, await LastSequenceInDbAsync(appointmentId));
                    break;
                case 8: // 予約の取消（来院した予約は 409）。ときどき古い番号
                {
                    var current = await LastSequenceInDbAsync(appointmentId);
                    response = await CancelApptAsync(actor, appointmentId, appointmentPatient, random.Next(4) == 0 ? Math.Max(1, current - 1) : current,
                        random.Next(2) == 0 ? "patient_request" : "entered_in_error");
                    break;
                }
                case 9: // 予約の変更（来院した予約は 409）
                    response = await ChangeAsync(actor, appointmentId, appointmentPatient, await LastSequenceInDbAsync(appointmentId), new JsonObject { ["memo"] = $"架空のメモ{step}" });
                    break;
                default: // 別の患者の画面から予約から受付
                {
                    var wrong = patients.First(p => p != appointmentPatient);
                    var before = await AppointmentRowsSnapshotAsync(s.Tenant);
                    var encountersBefore = await CountEncountersAsync(s.Tenant);
                    response = await CreateAsync(actor, ArriveBody(wrong, s, appointmentId, revertNoShow: random.Next(2) == 0, acknowledged: true));
                    Assert.True(response.StatusCode == HttpStatusCode.Conflict && await ProblemTypeAsync(response) == "urn:zero:problem:appointment-patient-mismatch", Why());
                    Assert.True(before == await AppointmentRowsSnapshotAsync(s.Tenant), $"別の患者の画面から予約の行が変わった：{Why()}");
                    Assert.True(encountersBefore == await CountEncountersAsync(s.Tenant), $"別の患者の画面から受付ができた：{Why()}");
                    break;
                }
            }

            Assert.True((int)response.StatusCode < 500, $"{(int)response.StatusCode} {Why()}");
            Assert.True(await LinkViolationsAsync(s.Tenant) == 0, $"予約と受付の不変条件が破れた：{Why()}");
        }
    }
}
