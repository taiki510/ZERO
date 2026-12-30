using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 前の受診の処方の口（#1364。設計メモ 7.5・7.7）の、実装の試験。受入テストの PV-16 は確定した処方だけを渡すので、下書き・取消の照会が患者で絞られていることを、
/// ここで1つずつ見る（受付は別の患者のものなので、患者の条件を外すと、件数・書き手だけが混ざる）。前提は <see cref="Issue1364TestBase"/>。
/// </summary>
[Trait("Issue", "1364")]
public sealed class Issue1364ImplementationTests : Issue1364TestBase
{
    private readonly VisitPrescriptionsProbe _probe = new();

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        _probe.Configure(builder);
    }

    [Theory]
    [Trait("Req", "REQ-302-1")]
    [Trait("Hazard", "HZ-113")]
    [InlineData("下書き")]
    [InlineData("取消")]
    public async Task PV16_the_port_does_not_count_another_patients_draft_or_cancelled_prescription(string kind)
    {
        VisitPrescriptionsProbe.AssertExists();
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var (p1, p2) = ((await RegisterOkAsync(s.Clerk, Person(1))).Id, (await RegisterOkAsync(s.Clerk, Person(2))).Id);
        var e2 = await VisitAsync(s, p2);
        var version = Guid.NewGuid().ToString();
        if (kind == "取消")
        {
            (var rx, version) = await FinalizedRxAsync(s, m, p2, e2);
            await CancelRxOkAsync(s.Physician, rx, p2, e2, version);
        }
        else
        {
            await RxDraftAsync(s.Physician, m, p2, e2);
        }

        Assert.Equal(1, await StatesAsync(s.Physician, p2, e2, version)); // 準備の確かめ：本人なら1件ある
        Assert.Equal(0, await StatesAsync(s.Physician, p1, e2, version)); // P1 の患者に、P1' の受付
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Hazard", "HZ-113")]
    public async Task PV16_a_record_row_of_another_patient_that_points_to_this_patients_visit_is_not_returned()
    {
        // 記録の行の患者と受付の患者が食い違うことは API からは起きない（受付は別のモジュールなので DB の外部キーでは守れない）。行を直接ずらして、照会の患者の条件を見る。
        var s = await SetUpReceptionAsync();
        var (p1, p2) = ((await RegisterOkAsync(s.Clerk, Person(1))).Id, (await RegisterOkAsync(s.Clerk, Person(2))).Id);
        var (e1, e2) = (await VisitAsync(s, p1), await VisitAsync(s, p2));
        await SoapAsync(s.Physician, p1, e1, "甲の計画の目印");
        var other = await SoapAsync(s.Physician, p2, e2, "乙の計画の目印");
        await InReplicaAsync(
            ["UPDATE records.clinical_record SET encounter_id = @e WHERE id = @r"], ("e", Guid.Parse(e1)), ("r", Guid.Parse(other.RecordId)));
        await AgeAsync(s.Tenant, 28);
        var today = await VisitAsync(s, p1);

        using var response = await s.Physician.GetAsync($"/api/encounters/{today}/previous-visits");
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, raw);
        Assert.Contains("甲の計画の目印", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("乙の計画の目印", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(other.RecordId, raw, StringComparison.Ordinal);
    }

    private static async Task<int> StatesAsync(Browser browser, string patient, string encounter, string version) =>
        (int)(await OkAsync(browser.PostAsync(VisitPrescriptionsProbe.Query(patient, encounter, version))))["states"]!;
}
