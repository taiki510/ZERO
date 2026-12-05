using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 予約の操作の順番を乱数（種を固定）で入れ替えても成り立つべきことの試験（docs/process/design-and-verification.md 3.5。#345、リスクA）。
/// T-1 が作る主な防御ごとに置く：
///  (A) 状態の履歴（HZ-201、REQ-101 の4・7）：どの順番でも、出来事の番号は1から欠けずに続き、前の「次」が後の「前」と一致し、
///      いまの状態の行は最後の出来事と一致し、状態だけの出来事は中身を前から写し、取り消しは終わりの状態のまま（6.2 の4、6.1）。
///  (B) 患者の取り違えの防止（7.1 の患者の照らし）：同じ読みの別の患者の画面からの書き込みは、どの順番でも 409 で何も書かない。予約の患者は変わらない。
///  (C) 医療機関の分離：別の医療機関の職員の書き込みは、どの順番でも 404 で何も変えない。
/// どの場合も 5xx を返さない。落ちたら、種と操作の列（種類と順番だけ。氏名などの値は出さない）を失敗の文に出す。
/// 予約から受付・受付の取消・記録の確定を混ぜる順番の試験は T-2（11.1 の T-2 の最後から2つ目）。
/// </summary>
[Trait("Issue", "345")]
public sealed class Issue345AppointmentOrderIndependenceTests : AppointmentTestBase
{
    public enum Focus { History, WrongPatient, OtherTenant }

    private sealed record Item(string Id, string PatientId);

    private async Task<long> ViolationsAsync(TestTenant tenant) => await CountAsync("""
        SELECT
          (SELECT count(*) FROM reception.appointment a
             WHERE a.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM reception.appointment_state s WHERE s.tenant_id = a.tenant_id AND s.appointment_id = a.id))
        + (SELECT count(*) FROM reception.appointment_state s WHERE s.tenant_id = @t AND (
             s.last_sequence <> (SELECT count(*) FROM reception.appointment_event e WHERE e.tenant_id = s.tenant_id AND e.appointment_id = s.appointment_id)
             OR s.status IS DISTINCT FROM (SELECT e.to_status FROM reception.appointment_event e
                  WHERE e.tenant_id = s.tenant_id AND e.appointment_id = s.appointment_id ORDER BY e.sequence DESC LIMIT 1)
             OR s.service_date IS DISTINCT FROM (SELECT e.service_date FROM reception.appointment_event e
                  WHERE e.tenant_id = s.tenant_id AND e.appointment_id = s.appointment_id ORDER BY e.sequence DESC LIMIT 1)))
        + (SELECT count(*) FROM reception.appointment_event e
             LEFT JOIN reception.appointment_event p ON p.tenant_id = e.tenant_id AND p.appointment_id = e.appointment_id AND p.sequence = e.sequence - 1
             WHERE e.tenant_id = @t AND (
               (e.sequence = 1 AND (e.from_status IS NOT NULL OR e.cause <> 'created' OR e.to_status <> 'booked'))
               OR (e.sequence > 1 AND (p.id IS NULL OR p.to_status IS DISTINCT FROM e.from_status OR p.to_status = 'cancelled' OR p.to_status = 'fulfilled'))
               OR (e.cause IN ('marked_noshow', 'noshow_reverted', 'cancelled') AND
                   (e.service_date, e.start_time, e.duration_minutes, e.department_id, e.attending_physician, e.kind, e.memo)
                   IS DISTINCT FROM (p.service_date, p.start_time, p.duration_minutes, p.department_id, p.attending_physician, p.kind, p.memo))))
        """, ("t", tenant.Id));

    private async Task<long> PatientChangedAsync(TestTenant tenant, IEnumerable<Item> items)
    {
        long changed = 0;
        foreach (var item in items)
            changed += await CountAsync("SELECT count(*) FROM reception.appointment WHERE tenant_id = @t AND id = @i AND patient_id <> @p",
                ("t", tenant.Id), ("i", Guid.Parse(item.Id)), ("p", Guid.Parse(item.PatientId)));
        return changed;
    }

    [Theory]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-201")]
    [Trait("Hazard", "HZ-011")]
    [InlineData(345001, Focus.History)]
    [InlineData(345002, Focus.WrongPatient)]
    [InlineData(345003, Focus.OtherTenant)]
    [InlineData(345004, Focus.History)]
    public async Task REQ101_4_HZ201_appointment_history_patient_and_tenant_hold_in_any_order_of_operations(int seed, Focus focus)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var nurse = await LoginAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id)); // 同じ氏名・同じ読み
        var patients = new[] { p1.Id, p2.Id };
        var staff = new[] { s.Clerk, nurse, s.Physician };
        var today = await ServerTodayAsync(s.Clerk);
        var items = new List<Item>();
        foreach (var patient in patients)
        {
            items.Add(new Item(await SeedBookedAsync(s, patient, today.AddDays(-1), memo: "架空のメモ"), patient));
            items.Add(new Item(await SeedBookedAsync(s, patient, today, "00:00"), patient));
            items.Add(new Item((await CreateApptOkAsync(s.Clerk, ApptBody(patient, s, today.AddDays(5), sameDayAcknowledged: true))).Id, patient));
        }

        var cancelled = new HashSet<string>();
        var log = new List<string>();
        string Why() => $"種 {seed}・{focus}：{string.Join(" ", log)}";

        for (var step = 0; step < 50; step++)
        {
            var op = random.Next(focus == Focus.History ? 7 : 9);
            var item = items[random.Next(items.Count)];
            var actor = staff[random.Next(staff.Length)];
            var current = await LastSequenceInDbAsync(item.Id);
            var sequence = random.Next(4) == 0 ? Math.Max(1, current - random.Next(1, 3)) : current; // ときどき古い番号
            log.Add($"{step}:op{op}:a{items.IndexOf(item)}:{(sequence == current ? "now" : "old")}");
            HttpResponseMessage response;
            switch (op)
            {
                case 0:
                    var patient = patients[random.Next(patients.Length)];
                    var day = today.AddDays(random.Next(1, 4));
                    response = await CreateApptAsync(actor, ApptBody(patient, s, day, $"{random.Next(9, 17):D2}:00", sameDayAcknowledged: random.Next(2) == 0));
                    if (response.StatusCode == HttpStatusCode.Created) items.Add(new Item((string)(await JsonOf(response))!["appointmentId"]!, patient));
                    break;
                case 1:
                    response = await ChangeAsync(actor, item.Id, item.PatientId, sequence,
                        random.Next(2) == 0 ? new JsonObject { ["memo"] = $"架空のメモ{step}" } : new JsonObject { ["startTime"] = $"{random.Next(9, 17):D2}:30", ["durationMinutes"] = 30 });
                    break;
                case 2:
                    response = await NoShowAsync(actor, item.Id, item.PatientId, sequence);
                    break;
                case 3:
                    response = await RevertNoShowAsync(actor, item.Id, item.PatientId, sequence, random.Next(2) == 0 ? null : "架空の理由");
                    break;
                case 4:
                    response = await CancelApptAsync(actor, item.Id, item.PatientId, sequence, random.Next(2) == 0 ? "patient_request" : "entered_in_error");
                    break;
                case 5:
                    response = await GetApptAsync(actor, item.Id, item.PatientId);
                    Assert.True(response.StatusCode == HttpStatusCode.OK, Why());
                    break;
                case 6:
                    response = await ListApptAsync(actor, today.AddDays(random.Next(-1, 4)));
                    Assert.True(response.StatusCode == HttpStatusCode.OK, Why());
                    break;
                case 7 when focus == Focus.WrongPatient:
                {
                    var wrong = patients.First(p => p != item.PatientId);
                    var before = await AppointmentRowsSnapshotAsync(s.Tenant);
                    response = random.Next(4) switch
                    {
                        0 => await ChangeAsync(actor, item.Id, wrong, sequence, new JsonObject { ["memo"] = "架空の別の患者から" }),
                        1 => await NoShowAsync(actor, item.Id, wrong, sequence),
                        2 => await RevertNoShowAsync(actor, item.Id, wrong, sequence),
                        _ => await CancelApptAsync(actor, item.Id, wrong, sequence),
                    };
                    Assert.True(response.StatusCode == HttpStatusCode.Conflict && await ProblemTypeAsync(response) == "urn:zero:problem:appointment-patient-mismatch", Why());
                    Assert.True(before == await AppointmentRowsSnapshotAsync(s.Tenant), Why());
                    break;
                }
                case 7 or 8 when focus == Focus.OtherTenant:
                {
                    var before = await AppointmentRowsSnapshotAsync(s.Tenant);
                    response = random.Next(4) switch
                    {
                        0 => await ChangeAsync(other.Clerk, item.Id, item.PatientId, sequence, new JsonObject { ["memo"] = "架空の別の医療機関から" }),
                        1 => await NoShowAsync(other.Clerk, item.Id, item.PatientId, sequence),
                        2 => await GetApptAsync(other.Clerk, item.Id, item.PatientId),
                        _ => await CancelApptAsync(other.Clerk, item.Id, item.PatientId, sequence),
                    };
                    Assert.True(response.StatusCode == HttpStatusCode.NotFound, Why());
                    Assert.True(before == await AppointmentRowsSnapshotAsync(s.Tenant), Why());
                    break;
                }
                default:
                    response = await NoShowAsync(actor, item.Id, item.PatientId, sequence);
                    break;
            }

            Assert.True((int)response.StatusCode < 500, $"{(int)response.StatusCode} {Why()}");
            Assert.True(response.StatusCode is not HttpStatusCode.BadRequest and not HttpStatusCode.NotFound || op >= 7, $"{(int)response.StatusCode} {Why()}");
            Assert.True(await ViolationsAsync(s.Tenant) == 0, $"状態の履歴の不変条件が破れた：{Why()}");
            Assert.True(await PatientChangedAsync(s.Tenant, items) == 0, $"予約の患者が変わった：{Why()}");
            foreach (var id in cancelled) Assert.True(await StatusInDbAsync(id) == "cancelled", $"取り消しから動いた：{Why()}");
            foreach (var each in items)
                if (await StatusInDbAsync(each.Id) == "cancelled") cancelled.Add(each.Id);
        }

        Assert.Equal(0, await CountAppointmentsAsync(other.Tenant));
    }
}
