using System.Net;
using System.Reflection;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #429（BL-3）の受入試験：主な防御を、操作の順番を入れ替えても成り立つかで確かめる（docs/process/design-and-verification.md の 3.5。受入条件8、M3B-07）。
/// 防御：(1) 1つの受付に来院の送信と結び付けを並べない、(2) 結び付けは両向きに1つ、(3) 結び付けの患者は受付の患者と同じ、
/// (4) owner = zero の結び付けは受理か一致した照会の試行を指す、(5) どの操作も 5xx にならない。
/// 並びの1つ（送る前の確かめの後・トランザクション1の前に結び付けが入る）は、部品の一覧の呼び出しの後に差し込んで決まった順で作る（ロックの後の確かめを外す変異で落ちる）。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue429OrderTests : Issue429Base
{
    private Func<Task>? _afterList;

    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior => (method, args, inner) =>
    {
        if (method.Name == "ListVisitsAsync" && _afterList is { } hook)
        {
            _afterList = null;
            return typeof(Issue429OrderTests).GetMethod(nameof(AfterAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, [method, args, inner, hook]);
        }

        return method.Invoke(inner, args);
    };

    private static async Task<T> AfterAsync<T>(MethodInfo method, object?[] args, object? inner, Func<Task> hook)
    {
        var result = await (Task<T>)method.Invoke(inner, args)!;
        await hook();
        return result;
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B07_a_link_made_after_the_pre_send_check_and_before_transaction_1_stops_the_first_send_with_409_and_nothing_reaches_the_other_side()
    {
        var s = await SetUpReceptionAsync();
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var v = await FinalizedVisitAsync(s, 1, number, existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
        var today = await DbTodayAsync();
        HttpResponseMessage? linkResponse = null;
        _afterList = async () =>
        {
            await SetOwnerAsync(s, ReceiptSystemOwner);
            var visitRef = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate);
            linkResponse = await LinkVisitAsync(s.Clerk, v.EncounterId, p.PatientId, today, visitRef);
            await SetOwnerAsync(s, ZeroOwner);
        };

        var send = await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId);

        Assert.NotNull(linkResponse);
        Assert.Equal(HttpStatusCode.OK, linkResponse!.StatusCode);
        await AssertStatusAsync(send, HttpStatusCode.Conflict, "visit-registration-not-used");
        Assert.Equal(0, await SubmissionsAsync(s.Tenant));
        Assert.Equal(0, Received(s.Tenant.Id));
        Assert.Equal(1, await VisitLinksOfAsync(v.EncounterId));
    }

    [Theory]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Hazard", "HZ-108")]
    [InlineData(429)]
    [InlineData(4290)]
    [InlineData(42900)]
    public async Task HZ107_HZ108_in_any_order_of_owner_switches_receipt_side_visits_links_creates_sends_and_resends_the_link_defenses_hold(int seed)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var people = new List<(Person429 P, string Number, string Encounter)>();
        for (var i = 0; i < 4; i++)
        {
            var number = i == 0 ? "99003" : NewNumber(); // 0 番目は拒否になる番号（送り直しを混ぜる）
            var p = await PatientAsync(s, i + 1, number);
            var v = await FinalizedVisitAsync(s, i + 1, number, existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
            people.Add((p, number, v.EncounterId));
        }

        var receiptVisits = new List<(string Ref, int Person)>();
        var submissions = new Dictionary<string, string>(); // encounter → submissionId
        var steps = new List<string>();

        for (var step = 0; step < 30; step++)
        {
            var who = random.Next(people.Count);
            var (p, number, encounter) = people[who];
            HttpResponseMessage? response = null;
            switch (random.Next(6))
            {
                case 0:
                    await SetOwnerAsync(s, random.Next(2) == 0 ? ZeroOwner : ReceiptSystemOwner);
                    steps.Add("owner");
                    break;
                case 1:
                    try
                    {
                        var dept = random.Next(2) == 0 ? "01" : "03";
                        receiptVisits.Add((ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate, dept, time: new TimeOnly(8 + step / 4, step % 60, 0)), who));
                        steps.Add($"receipt-side({who},{dept})");
                    }
                    catch (TargetInvocationException)
                    {
                        steps.Add("receipt-side-skipped"); // 模擬は同じ鍵に数える受付があれば作らない（ORCA でも二重登録）
                    }
                    catch (InvalidOperationException)
                    {
                        steps.Add("receipt-side-skipped");
                    }

                    break;
                case 2 when receiptVisits.Count > 0:
                    var (visitRef, owner) = receiptVisits[random.Next(receiptVisits.Count)];
                    response = await LinkVisitAsync(s.Clerk, encounter, p.PatientId, today, visitRef);
                    steps.Add($"link({who}->{owner}):{(int)response.StatusCode}");
                    break;
                case 3 when receiptVisits.Count > 0:
                    var (createRef, createOwner) = receiptVisits[random.Next(receiptVisits.Count)];
                    response = await CreateFromReceiptAsync(s.Clerk, CreateFromBody(s, people[createOwner].P.PatientId, today, createRef));
                    steps.Add($"create({createOwner}):{(int)response.StatusCode}");
                    break;
                case 4:
                    response = await SubmitAsync(s.Clerk, encounter, p.PatientId);
                    if (response.StatusCode == HttpStatusCode.OK)
                    {
                        submissions[encounter] = SubmissionIdOf(StateOf((await JsonOf(response))!));
                    }

                    steps.Add($"send({who}):{(int)response.StatusCode}");
                    break;
                default:
                    if (submissions.TryGetValue(encounter, out var submissionId))
                    {
                        response = await ResendAsync(s.Clerk, submissionId, p.PatientId, encounter);
                        steps.Add($"resend({who}):{(int)response.StatusCode}");
                    }

                    break;
            }

            if (response is not null)
            {
                Assert.True((int)response.StatusCode < 500, $"種 {seed} の手順 {string.Join(" → ", steps)} で 5xx：{await response.Content.ReadAsStringAsync(Ct)}");
            }

            await AssertDefensesAsync(s, seed, steps);
        }
    }

    private async Task AssertDefensesAsync(Setup s, int seed, List<string> steps)
    {
        var where = $"種 {seed} の手順 {string.Join(" → ", steps)}";
        static long Count(object? value) => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);

        Assert.True(0 == Count(await ScalarAdminAsync("""
            SELECT count(*) FROM billing_link.visit_link v JOIN billing_link.submission x ON x.encounter_id = v.encounter_id AND x.tenant_id = v.tenant_id
            WHERE v.tenant_id = @t AND x.kind = 'visit_registration' AND v.owner = 'receipt_system'
            """, ("t", s.Tenant.Id))), $"{where}：1つの受付に送信と結び付けが並んだ");
        Assert.True(0 == Count(await ScalarAdminAsync("""
            SELECT count(*) FROM billing_link.visit_link v
            WHERE v.tenant_id = @t AND v.owner = 'zero' AND NOT EXISTS (
              SELECT 1 FROM billing_link.submission_attempt_result r WHERE r.tenant_id = v.tenant_id AND r.attempt_id = v.source_attempt_id AND r.outcome IN ('accepted','found'))
            """, ("t", s.Tenant.Id))), $"{where}：owner = zero の結び付けが受理・一致した照会を指していない");
        Assert.True(0 == Count(await ScalarAdminAsync("""
            SELECT count(*) FROM billing_link.visit_link v JOIN reception.encounter e ON e.id = v.encounter_id
            WHERE v.tenant_id = @t AND e.patient_id <> v.patient_id
            """, ("t", s.Tenant.Id))), $"{where}：結び付けの患者が受付の患者と違う");
        Assert.True(0 == Count(await ScalarAdminAsync(
            "SELECT count(*) FROM (SELECT 1 FROM billing_link.visit_link WHERE tenant_id = @t GROUP BY encounter_id HAVING count(*) > 1) d", ("t", s.Tenant.Id))),
            $"{where}：1つの受付に結び付けが2つ");
        Assert.True(0 == Count(await ScalarAdminAsync(
            "SELECT count(*) FROM (SELECT 1 FROM billing_link.visit_link WHERE tenant_id = @t GROUP BY service_date, external_visit_ref HAVING count(*) > 1) d", ("t", s.Tenant.Id))),
            $"{where}：1つのレセコンの受付に結び付けが2つ");
    }
}