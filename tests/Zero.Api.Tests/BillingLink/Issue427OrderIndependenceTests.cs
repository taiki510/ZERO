using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #427（BL-1）の、操作の順番を乱数（種を固定）で入れ替えても成り立つべきことの試験（docs/process/design-and-verification.md の 3.5）。
/// 守るもの：(1) 担当医・診療科の対応がなければ、どの順番でも送信の行も模擬の相手への送信も残らない（HZ-106）、(2) 送信の行は、送ったときの対応の記録を指し、
/// 後の付け替えで書き換わらない、(3) 対応づけをしていない別の医療機関は、この医療機関の対応で送れない（HZ-106・REQ-703）、(4) 同じ鍵の再送は二重に送らない（HZ-107）。
/// 種は 427・4270・42700 の3つ。失敗したときは種と操作の並びを出す。実装の PR で Status=Pending を外す。
/// </summary>
public sealed class Issue427OrderIndependenceTests : Issue427Base
{
    private enum Op { LinkPhysician, LinkInternal, LinkDiabetes, Submit, Replay, SubmitOtherClinic, ReplacePhysician }

    [Theory]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-106")]
    [InlineData(427)]
    [InlineData(4270)]
    [InlineData(42700)]
    public async Task HZ106_in_any_order_of_linking_replacing_and_submitting_the_ledger_never_holds_a_row_without_the_links_it_was_sent_with(int seed)
    {
        var random = new Random(seed);
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (admin, _) = await AdminAsync(a);
        var visits = new[]
        {
            await FinalizedVisitAsync(a, 1, "ZQ7731X", a.Diabetes),
            await FinalizedVisitAsync(a, 2, "ZQ8842Z", a.Internal),
            await FinalizedVisitAsync(a, 3, "ZQ9953W", a.Diabetes),
        };
        var otherVisit = await FinalizedVisitAsync(b, 1, "ZQ7731X");
        var keys = visits.Select(_ => Guid.NewGuid()).ToArray();
        var sent = new bool[visits.Length];
        (bool Physician, bool Internal, bool Diabetes) linked = (false, false, false);
        var codeCounter = 0;
        string? currentCode = null; // いまの対応の医師コード（付け替えの後は新しい符号）
        var trail = new List<string>();

        for (var step = 0; step < 24; step++)
        {
            var op = (Op)random.Next(Enum.GetValues<Op>().Length);
            var i = random.Next(visits.Length);
            trail.Add(op == Op.Submit || op == Op.Replay ? $"{op}({i})" : op.ToString());
            var where = $"種 {seed}、{step} 手目、これまでの並び：{string.Join(" → ", trail)}";

            switch (op)
            {
                case Op.LinkPhysician when !linked.Physician:
                    await LinkPhysicianOkAsync(admin, a.PhysicianStaff.StaffId, DoctorCode1);
                    linked.Physician = true;
                    currentCode = DoctorCode1;
                    break;
                case Op.LinkInternal when !linked.Internal:
                    await LinkDepartmentOkAsync(admin, a.Internal, InternalReceiptCode);
                    linked.Internal = true;
                    break;
                case Op.LinkDiabetes when !linked.Diabetes:
                    await LinkDepartmentOkAsync(admin, a.Diabetes, DiabetesReceiptCode);
                    linked.Diabetes = true;
                    break;
                case Op.ReplacePhysician when linked.Physician:
                    codeCounter++;
                    currentCode = $"D9{codeCounter:D3}";
                    KnowReceiptCodes(a.Tenant.Id, [currentCode], []); // 模擬の相手（レセコン）にも、振り直した医師コードを登録しておく（#428 の後、模擬は知らない医師コードを 14 で拒む）
                    await LinkPhysicianOkAsync(admin, a.PhysicianStaff.StaffId, currentCode, "架空の理由：振り直し");
                    break;
                case Op.Submit or Op.Replay:
                {
                    var departmentLinked = visits[i].EncounterId == visits[1].EncounterId ? linked.Internal : linked.Diabetes;
                    var response = await SubmitAsync(a.Clerk, visits[i].EncounterId, visits[i].PatientId, keys[i]);
                    if (sent[i] || (linked.Physician && departmentLinked))
                    {
                        Assert.True(HttpStatusCode.OK == response.StatusCode, $"{where}：200 のはずが {(int)response.StatusCode}");
                        if (!sent[i])
                        {
                            // 新しく送った行は、送った時点のいまの対応（付け替えの後の値）と、いまの対応の記録を指す
                            var row = await SubmissionRowAsync(visits[i].EncounterId);
                            var currentLinkId = await AdminValueAsync<Guid>("SELECT link_id FROM billing_link.physician_link_current WHERE tenant_id = @t AND staff_id = @s", ("t", a.Tenant.Id), ("s", a.PhysicianStaff.StaffId));
                            Assert.True(currentCode == (string?)row["physician_code"], $"{where}：医師コードがいまの対応（{currentCode}）でない（{row["physician_code"]}）");
                            Assert.True(currentLinkId.Equals(row["physician_link_id"]), $"{where}：送信の行がいまの対応の記録を指していない");
                        }

                        sent[i] = true;
                    }
                    else
                    {
                        Assert.True(HttpStatusCode.Conflict == response.StatusCode, $"{where}：409 のはずが {(int)response.StatusCode}");
                        var type = await ProblemTypeAsync(response);
                        Assert.True(type is "urn:zero:problem:physician-link-missing" or "urn:zero:problem:department-link-missing", $"{where}：問題の種類 {type}");
                        if (linked.Physician) Assert.Equal(Problem("department-link-missing"), type);
                        if (departmentLinked) Assert.Equal(Problem("physician-link-missing"), type);
                    }

                    break;
                }

                case Op.SubmitOtherClinic:
                    // B は対応づけをしていないので、A の対応があっても必ず断られる
                    Assert.True(HttpStatusCode.Conflict == (await SubmitAsync(b.Clerk, otherVisit.EncounterId, otherVisit.PatientId)).StatusCode, $"{where}：別の医療機関の送信は 409");
                    break;
                default:
                    break; // すでにつけた対応を、もう一度つける手は何もしない
            }

            // 不変条件（どの順番でも、各手の後で成り立つ）
            var expected = sent.Count(x => x);
            Assert.True(expected == await SubmissionsAsync(a.Tenant), $"{where}：送信の行の数");
            Assert.True(expected == Mock().ReceivedCount(a.Tenant.Id), $"{where}：模擬の相手が受け取った数");
            Assert.True(0 == await SubmissionsAsync(b.Tenant) && 0 == Mock().ReceivedCount(b.Tenant.Id), $"{where}：別の医療機関に送信がある");
            var consistent = await AdminValueAsync<long>("""
                SELECT count(*) FROM billing_link.submission s
                JOIN billing_link.physician_link pl ON pl.tenant_id = s.tenant_id AND pl.id = s.physician_link_id AND pl.staff_id = s.attending_physician AND pl.receipt_physician_code = s.physician_code
                JOIN billing_link.department_link dl ON dl.tenant_id = s.tenant_id AND dl.id = s.department_link_id AND dl.department_id = s.department_id AND dl.receipt_department_code = s.department_code
                WHERE s.tenant_id = @t AND s.visit_time IS NOT NULL AND s.owner = 'zero'
                """, ("t", a.Tenant.Id));
            Assert.True(expected == consistent, $"{where}：送信の行が送ったときの対応の記録と食い違う（{consistent}/{expected}）");
        }
    }
}
