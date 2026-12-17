using System.Net;

namespace Zero.Api.Tests.Patients.Insurance;

/// <summary>
/// 確かめ待ちの一覧の保険の行に件の種類（insuranceKind）を足したこと（insurance.md 13.12 の要望1、13.9節）。
/// 画面Gが「保険（主保険）」「保険（公費）」と出し、同じ患者の主保険と公費の確かめ待ちを見分けるため。番号は足さない（5.7節）。
/// </summary>
public sealed class Issue90InsuranceReviewKindTests : Issue90InsuranceTestBase
{
    [Fact]
    [Trait("Req", "REQ-208-5")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue90_REQ208_5_確かめ待ちの保険の行は件の種類を持ち番号は持たない()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var a = await RecordOkAsync(s.Clerk, pid, Medical());
        var b = await RecordOkAsync(s.Clerk, pid, Public());
        await UpdateOkAsync(s.Clerk, pid, a.InsuranceId, AsUpdate(Medical(number: "5678"), pid, a.VersionId));
        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(s.Clerk, pid, b.InsuranceId, b.VersionId)).StatusCode);

        var items = await ReviewItemsAsync(s.Clerk);
        Assert.Equal(2, items.Count);
        var byInsurance = items.ToDictionary(i => (string)i!["insuranceId"]!, i => (string?)i!["insuranceKind"]);
        Assert.Equal("medical", byInsurance[a.InsuranceId]);
        Assert.Equal("public_expense", byInsurance[b.InsuranceId]);
        // 種類を足しても、番号は一覧に出さない（ID の GUID との偶然の一致は除く。#673）。
        IdentifierNoise.AssertDoesNotContainOutsideIds("5678", Text(items), "確認の一覧");
        IdentifierNoise.AssertDoesNotContainOutsideIds(PayerNumber(), Text(items), "確認の一覧");
    }
}
