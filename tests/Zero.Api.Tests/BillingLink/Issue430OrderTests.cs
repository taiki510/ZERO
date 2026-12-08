using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #430（BL-4）の受入試験：主な防御を、操作の順番を乱数で入れ替えても成り立つかで確かめる（design-and-verification.md 3.5。設計メモ billing-medical-data.md 4.1・6.1・6.2）。
/// 守り：
/// I1 患者の取り違えがない：中途データの送信の行の患者・患者番号・診療日・診療科は、その受付と結び付けのものと同じ。模擬の相手に届いた中途データの患者番号は、
///    中途データの送信がある受付の結び付けの番号だけ（HZ-106）。
/// I2 1つの受付・1つの鍵に中途データの送信は1つ。模擬の相手に残る中途データも鍵ごとに1つまで（HZ-107）。
/// I3 中途データの送信・照会・送り直しで結び付け（visit_link）は増えない。受付ごとに1つで、元は来院の送信の試行（MD-06）。
/// I4 明細は、その受付の確定した処方の版の行だけを指す（HZ-111）。
/// I5 別の医療機関からの操作は何も書かない。
/// 乱数の種は 430・4300・43000。落ちたら種と操作の列（種類と受付の番号だけ。氏名などは出さない）を出す。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue430OrderTests : Issue430Base
{
    private sealed record Slot(Ready R, Guid Key);

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Hazard", "HZ-111")]
    [InlineData(430)]
    [InlineData(4300)]
    [InlineData(43000)]
    public async Task Order_medical_data_sends_swapped_patients_repeats_inquiries_resends_and_another_clinic_in_any_order_keep_the_guards(int seed)
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var masters = await SeedMastersAsync(s.Tenant);
        var slots = new List<Slot>
        {
            new(await ReadyAsync(setup: s, masters: masters, person: 1, prescriptions: m => [[OnceLine(m, 1)]]), Guid.NewGuid()),
            new(await ReadyAsync(setup: s, masters: masters, person: 2, prescriptions: m => [[TimedLine(m, 1), PrnLine(m, 2)]],
                number: FaultNumber(s.Tenant.Id, "MedicalDataLostTimeout", today)), Guid.NewGuid()),
            new(await ReadyAsync(setup: s, masters: masters, person: 3, prescriptions: m => [[IngredientDailyLine(m, 1)], [OnceLine(m, 1)]]), Guid.NewGuid()),
        };
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var otherBefore = await MdWrittenAsync(other.Tenant);
        var links = await VisitLinksAsync(s.Tenant);
        var random = new Random(seed);
        var log = new List<string>();

        for (var step = 0; step < 24; step++)
        {
            var i = random.Next(slots.Count);
            var j = (i + 1 + random.Next(slots.Count - 1)) % slots.Count;
            var a = slots[i].R;
            var op = random.Next(7);
            HttpResponseMessage response;
            switch (op)
            {
                case 0:
                    log.Add($"send({i})");
                    response = await SendMdAsync(a, slots[i].Key);
                    break;
                case 1:
                    log.Add($"send-new-key({i})");
                    response = await SendMdAsync(a);
                    break;
                case 2:
                    log.Add($"send-swapped({i}<-{j})");
                    response = await SendMdAsync(s.Clerk, a.EncounterId, slots[j].R.PatientId);
                    Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"種 {seed}、{string.Join(" ", log)}：患者を取り違えた送信が {(int)response.StatusCode}");
                    break;
                case 3:
                    log.Add($"preview({i})");
                    response = await PreviewAsync(s.Clerk, a.EncounterId);
                    break;
                case 4:
                case 5:
                    var id = (string?)await ScalarAdminAsync("SELECT id::text FROM billing_link.submission WHERE encounter_id = @e AND kind = 'medical_data'", ("e", Guid.Parse(a.EncounterId)));
                    if (id is null)
                    {
                        log.Add($"skip({i})");
                        continue;
                    }

                    // 照会・送り直しは、ときどき別の受付の患者・受付で送る（取り違え）
                    var swap = random.Next(3) == 0;
                    var (patient, encounter) = swap ? (slots[j].R.PatientId, slots[j].R.EncounterId) : (a.PatientId, a.EncounterId);
                    log.Add($"{(op == 4 ? "inquire" : "resend")}({i}{(swap ? $"<-{j}" : "")})");
                    response = op == 4 ? await InquireAsync(s.Clerk, id, patient, encounter) : await ResendAsync(s.Clerk, id, patient, encounter);
                    if (swap) Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"種 {seed}、{string.Join(" ", log)}：取り違えた照会・送り直しが {(int)response.StatusCode}");
                    break;
                default:
                    log.Add($"other-clinic({i})");
                    response = await SendMdAsync(other.Clerk, a.EncounterId, a.PatientId);
                    Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"種 {seed}、{string.Join(" ", log)}：別の医療機関からの送信が {(int)response.StatusCode}");
                    break;
            }

            Assert.True((int)response.StatusCode < 500, $"種 {seed}、{string.Join(" ", log)}：{(int)response.StatusCode}");
            await AssertGuardsAsync(seed, log, s, slots, links);
            Assert.Equal(otherBefore, await MdWrittenAsync(other.Tenant));
        }
    }

    private async Task AssertGuardsAsync(int seed, List<string> log, Setup s, List<Slot> slots, long links)
    {
        var where = $"種 {seed}、操作 {string.Join(" ", log)}";

        // I1：送信の行は、受付の患者と結び付けの番号・日・診療科と同じ
        Assert.True(0 == await AdminCountAsync("""
            SELECT count(*) FROM billing_link.submission m JOIN billing_link.visit_link v ON v.tenant_id = m.tenant_id AND v.id = m.visit_link_id
            WHERE m.tenant_id = @t AND m.kind = 'medical_data' AND (m.encounter_id <> v.encounter_id OR m.patient_id <> v.patient_id
              OR m.external_patient_number <> v.external_patient_number OR m.service_date <> v.service_date OR m.department_code <> v.receipt_department_code)
            """, ("t", s.Tenant.Id)), $"{where}：送信の行が結び付けと違う");
        foreach (var slot in slots)
        {
            Assert.True(0 == await AdminCountAsync(
                "SELECT count(*) FROM billing_link.submission WHERE encounter_id = @e AND kind = 'medical_data' AND patient_id <> @p",
                ("e", Guid.Parse(slot.R.EncounterId)), ("p", Guid.Parse(slot.R.PatientId))), $"{where}：受付 {slots.IndexOf(slot)} の送信の患者が違う");
        }

        var sentNumbers = new HashSet<string>();
        foreach (var slot in slots)
            if (await AdminCountAsync("SELECT count(*) FROM billing_link.submission WHERE encounter_id = @e AND kind = 'medical_data'", ("e", Guid.Parse(slot.R.EncounterId))) > 0)
                sentNumbers.Add(slot.R.Number);
        var allNumbers = slots.Select(x => x.R.Number).ToHashSet();
        foreach (var received in Md().Received(s.Tenant.Id))
        {
            var numbers = received.Where(allNumbers.Contains).ToList();
            Assert.True(numbers.Count == 1 && sentNumbers.Contains(numbers[0]), $"{where}：模擬に届いた中途データの患者番号が、送信のある受付のものでない");
        }

        // I2：受付ごと・鍵ごとに1つ。模擬の相手にも鍵ごとに1つまで
        Assert.True(0 == await AdminCountAsync("""
            SELECT count(*) FROM (SELECT 1 FROM billing_link.submission WHERE tenant_id = @t AND kind = 'medical_data' AND generation = 1
            GROUP BY external_patient_number, service_date, department_code HAVING count(*) > 1) x
            """, ("t", s.Tenant.Id)), $"{where}：同じ鍵に中途データの送信が2つ");
        Assert.True(Md().LiveCount(s.Tenant.Id) <= sentNumbers.Count, $"{where}：模擬に残る中途データが送信より多い");

        // I3：結び付けは増えず、元は来院の送信
        Assert.True(links == await VisitLinksAsync(s.Tenant), $"{where}：結び付けの数が変わった");
        Assert.True(0 == await AdminCountAsync(
            "SELECT count(*) FROM billing_link.visit_link WHERE tenant_id = @t AND owner = 'zero' AND source_attempt_kind IS DISTINCT FROM 'visit_registration'",
            ("t", s.Tenant.Id)), $"{where}：結び付けの元が来院の送信でない");

        // I4：明細はその受付の確定した処方の版だけ
        foreach (var slot in slots)
        {
            var versions = slot.R.Prescriptions.Select(p => Guid.Parse(p.VersionId)).ToHashSet();
            foreach (var item in await DrugItemRowsAsync(slot.R.EncounterId))
                Assert.True(versions.Contains(item.VersionId), $"{where}：受付 {slots.IndexOf(slot)} の明細が別の受付の処方の版を指す");
        }
    }
}