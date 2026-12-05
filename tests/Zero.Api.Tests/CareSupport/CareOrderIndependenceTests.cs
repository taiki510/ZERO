using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 操作の順番を乱数（種を固定）で入れ替えても成り立つべきことの試験（docs/process/design-and-verification.md 3.5）。
/// 主な防御ごとに、不変条件を1つのまとまりとして置く：
///  (A) 患者の取り違えの防止（別の患者の鍵での書き込みは、どの順番でも拒まれて何も書かない）。HZ-001・CASE-02-S2
///  (B) 閉じた作業の書き換えの禁止と、取り消した後も新しい作業を作れること。HZ-203・CASE-02-R8
///  (C) 医療機関の分離（別の医療機関の職員の操作は、どの順番でも 404 で何も変えない）。ADR-0004・0015
/// どの場合も共通の不変条件：5xx を返さない、患者ごとに開いた作業は高々1つ、担当の列は最後の割当と一致、作業の患者の鍵は台帳と同じ。
/// 実装より先に qa が書いた受入試験。実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "273")]
public sealed class CareOrderIndependenceTests : CareTestBase
{
    private sealed record Closed(string Status, string? Outcome, Guid? ClosedBy, string? CloseNote, int Version);

    private static readonly string[] Numbers = ["P-0002", "P-0003", "P-0004"];

    private enum Focus { WrongPatientKey, ClosedImmutable, OtherTenant }

    private async Task RunAsync(int seed, Focus focus)
    {
        var random = new Random(seed);
        var a = await SetUpCareAsync(TenantCode1, "架空第一クリニック", "a");
        var b = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        var d0 = Today();
        await PutSourceAsync(a,
            PatientResource("pt-2", "P-0002"), PatientResource("pt-3", "P-0003"), PatientResource("pt-4", "P-0004"),
            EncounterResource("enc-2", "pt-2", "finished", d0), EncounterResource("enc-3", "pt-3", "finished", d0), EncounterResource("enc-4", "pt-4", "finished", d0));
        await SetDaysAsync(a, "care.extraction.since_last_visit_days", 5);
        foreach (var number in Numbers) await EnrollOkAsync(a, number);
        var staff = new[] { a.NurseA, a.NurseB };
        var lastVisit = Numbers.ToDictionary(n => n, _ => d0);
        var closedSnapshots = new Dictionary<Guid, Closed>();
        var log = new List<string>();

        for (var step = 0; step < 40; step++)
        {
            var op = random.Next(10);
            var number = Numbers[random.Next(Numbers.Length)];
            var actor = staff[random.Next(staff.Length)];
            var open = await Db("SELECT id FROM care.task WHERE tenant_id=@t AND patient_key_value=@v AND status='open'", ("t", a.Tenant.Id), ("v", number)) as Guid?;
            log.Add($"{step}:op{op}:{number}");
            HttpResponseMessage? response = null;
            switch (op)
            {
                case 0 or 1:
                    AdvanceDays(random.Next(1, 4));
                    response = await ExtractAsync(a, actor);
                    Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, Why(seed, log));
                    break;
                case 2 when open is { } id:
                    response = await AssignAsync(a, id, number, staff[random.Next(staff.Length)], actor);
                    break;
                case 3 when open is { } id:
                    response = await ContactAsync(a, id, number, actor, random.Next(2) == 0 ? "reached" : "not_reached");
                    break;
                case 4 when open is { } id:
                    response = await CloseAsync(a, id, number, actor, "other");
                    break;
                case 5 when open is { } id:
                    response = await CancelTaskAsync(a, id, number, actor);
                    break;
                case 6:
                    lastVisit[number] = Today();
                    await PutSourceAsync(a, EncounterResource($"enc-x{step}", $"pt-{number[^1]}", "finished", Today()));
                    break;
                case 7 when focus == Focus.WrongPatientKey && open is { } id:
                    var other = Numbers.First(n => n != number);
                    var before = await TablesRowCountAsync(a);
                    response = await ContactAsync(a, id, other, actor);
                    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                    Assert.Equal(before, await TablesRowCountAsync(a));
                    break;
                case 8 when focus == Focus.OtherTenant && open is { } id:
                    var beforeTenant = await TablesRowCountAsync(a);
                    var version = await TaskVersionAsync(a, id);
                    response = await AssignAsync(b, id, number, b.NurseA, b.NurseA, expectedVersion: version);
                    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                    Assert.Equal(beforeTenant, await TablesRowCountAsync(a));
                    break;
                case 9 when focus == Focus.ClosedImmutable:
                    foreach (var (closedId, _) in closedSnapshots.Take(1))
                    {
                        var rejected = await ContactAsync(a, closedId, await ClosedPatient(a, closedId), actor);
                        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
                    }
                    break;
                default:
                    break;
            }
            if (response is not null) Assert.True((int)response.StatusCode < 500, $"{Why(seed, log)}：{(int)response.StatusCode}");
            await CheckInvariantsAsync(a, closedSnapshots, lastVisit, seed, log);
        }
    }

    private async Task<string> ClosedPatient(Ctx c, Guid taskId) =>
        (string)(await Db("SELECT patient_key_value FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)))!;

    private static string Why(int seed, List<string> log) => $"種 {seed}、操作の順番：{string.Join(" ", log)}";

    private async Task CheckInvariantsAsync(Ctx a, Dictionary<Guid, Closed> closedSnapshots, Dictionary<string, DateOnly> lastVisit, int seed, List<string> log)
    {
        var why = Why(seed, log);
        // 患者ごとに開いた作業は高々1つ
        Assert.Equal(0, await Count("""
            SELECT count(*) FROM (SELECT patient_key_value FROM care.task WHERE tenant_id=@t AND status='open' GROUP BY patient_key_system, patient_key_value, kind HAVING count(*) > 1) x
            """, ("t", a.Tenant.Id)));
        // 担当の列は最後の割当と一致する。割当のある開いた作業は、担当なしに戻らない
        Assert.Equal(0, await Count("""
            SELECT count(*) FROM care.task t
            WHERE t.tenant_id=@t AND EXISTS (SELECT 1 FROM care.task_assignment x WHERE x.tenant_id=t.tenant_id AND x.task_id=t.id)
              AND t.assignee_staff_id IS DISTINCT FROM (SELECT x.to_staff_id FROM care.task_assignment x WHERE x.tenant_id=t.tenant_id AND x.task_id=t.id ORDER BY x.changed_at DESC, x.id DESC LIMIT 1)
            """, ("t", a.Tenant.Id)));
        // 作業の患者の鍵は台帳と同じ
        Assert.Equal(0, await Count("""
            SELECT count(*) FROM care.task t JOIN care.enrollment e ON e.tenant_id=t.tenant_id AND e.id=t.enrollment_id
            WHERE t.tenant_id=@t AND (t.patient_key_value <> e.patient_key_value OR t.patient_key_system <> e.patient_key_system)
            """, ("t", a.Tenant.Id)));
        // 閉じた作業は、閉じたときの姿のまま（開き直さない・結果・メモ・閉じた職員・版を書き換えない）
        var rows = new List<(Guid Id, string Status, string? Outcome, Guid? By, string? Note, int Version)>();
        foreach (var number in Numbers)
        {
            var id = await Db("SELECT id FROM care.task WHERE tenant_id=@t AND patient_key_value=@v AND status <> 'open' ORDER BY created_at DESC LIMIT 1", ("t", a.Tenant.Id), ("v", number)) as Guid?;
            if (id is null) continue;
            rows.Add((id.Value,
                (string)(await Db("SELECT status FROM care.task WHERE id=@i", ("i", id.Value)))!,
                await Db("SELECT outcome FROM care.task WHERE id=@i", ("i", id.Value)) as string,
                await Db("SELECT closed_by FROM care.task WHERE id=@i", ("i", id.Value)) as Guid?,
                await Db("SELECT close_note FROM care.task WHERE id=@i", ("i", id.Value)) as string,
                await TaskVersionAsync(a, id.Value)));
        }
        foreach (var r in rows)
        {
            var snapshot = new Closed(r.Status, r.Outcome, r.By, r.Note, r.Version);
            if (closedSnapshots.TryGetValue(r.Id, out var before)) Assert.True(before == snapshot, $"閉じた作業が書き換わった：{why}");
            else closedSnapshots[r.Id] = snapshot;
        }
        // 取り消した後も、条件に当たり続けるなら次の抽出で新しい作業ができる（HZ-203）：直近の抽出の後に、取り消しの患者が開いた作業を持たないまま当たっていないこと
        foreach (var number in Numbers)
        {
            var latest = await Db("SELECT status FROM care.task WHERE tenant_id=@t AND patient_key_value=@v ORDER BY created_at DESC, id DESC LIMIT 1", ("t", a.Tenant.Id), ("v", number)) as string;
            var lastRun = await Db("SELECT as_of_date FROM care.extraction_run WHERE tenant_id=@t AND outcome='completed' ORDER BY run_at DESC LIMIT 1", ("t", a.Tenant.Id)) as DateTime?;
            if (latest == "cancelled" && lastRun is { } ran && DateOnly.FromDateTime(ran) == Today() && Today().DayNumber - lastVisit[number].DayNumber >= 5)
            {
                var cancelledAt = await Db("SELECT closed_at FROM care.task WHERE tenant_id=@t AND patient_key_value=@v AND status='cancelled' ORDER BY closed_at DESC LIMIT 1", ("t", a.Tenant.Id), ("v", number)) as DateTimeOffset?;
                var runAt = await Db("SELECT run_at FROM care.extraction_run WHERE tenant_id=@t AND outcome='completed' ORDER BY run_at DESC LIMIT 1", ("t", a.Tenant.Id)) as DateTimeOffset?;
                if (cancelledAt is { } c && runAt is { } r2 && r2 > c)
                    Assert.Fail($"取り消した作業の患者が、その後の抽出でも作業を持たない（HZ-203）：{why}");
            }
        }
    }

    [Theory]
    [InlineData(101)]
    [InlineData(202)]
    [InlineData(303)]
    public Task HZ001_random_operation_order_never_lets_another_patients_key_write(int seed) => RunAsync(seed, Focus.WrongPatientKey);

    [Theory]
    [InlineData(404)]
    [InlineData(505)]
    [InlineData(606)]
    public Task HZ203_random_operation_order_never_rewrites_a_closed_task_and_never_loses_a_matching_patient(int seed) => RunAsync(seed, Focus.ClosedImmutable);

    [Theory]
    [InlineData(707)]
    [InlineData(808)]
    public Task ADR0004_random_operation_order_never_lets_another_tenant_change_a_task(int seed) => RunAsync(seed, Focus.OtherTenant);
}
