using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 運用者に「戻した時点」を尋ねる所で、それが写しの時刻で、戻す作業の時刻ではないと読めること（docs/specs/db-backup-restore.md 6.6・12節、HZ-321。#1643。実装者が足した）。
/// 打った時刻が正しいかは、機械で確かめられない。ここで守るのは、尋ねる文だけ。
/// </summary>
public sealed class Issue1643RecoveredTimeMeaningTests : RecoveryTestBase
{
    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Hazard", "HZ-321")]
    public async Task Every_place_that_asks_for_T_says_it_is_when_the_copy_was_taken_and_not_when_it_was_restored()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var t = RecoveryOperator.SomeT();
        var text = RecoveryOperator.TextOf(t);

        // --begin-recovery：T を渡していない・形が違う・未来・打ち直しを待っているところ（DB の名前まで答えて止めた）
        AssertAsked("T がない", await site.RunAsync("", RecoveryOperator.Begin, "--by", RecoveryOperator.By));
        AssertAsked("形が違う", await site.RunAsync("", RecoveryOperator.Begin, "--recovered-to", "きのう", "--by", RecoveryOperator.By));
        AssertAsked("未来", await RecoveryOperator.BeginAsync(site, DateTimeOffset.UtcNow.AddDays(1)));
        AssertAsked("打ち直しの前", await site.RunAsync($"{site.DatabaseName}\n", RecoveryOperator.Begin, "--recovered-to", text, "--by", RecoveryOperator.By));
        Assert.Equal(0, await site.EnvironmentRowsHereAsync("recovery"));

        // --open-to-staff：3つの問いに答え、T を待っているところ。--confirm-patient-number：T の後に刷った紙の番号を待っているところ
        await RecoveryOperator.BeginOkAsync(site, t);
        await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin);
        AssertAsked("職員の門", await site.RunAsync($"{RecoveryOperator.Yes}\n{RecoveryOperator.Yes}\n{RecoveryOperator.Yes}\n", RecoveryOperator.Open, clinic.Tenant.Code, "--by", RecoveryOperator.By));
        var (exit, output) = await site.RunAsync($"{RecoveryOperator.None}\n", RecoveryOperator.ConfirmNumber, clinic.Tenant.Code, "--by", RecoveryOperator.By);
        Assert.NotEqual(0, exit);
        Assert.Contains("戻した時点（写しを取り始めた時刻）の後に", output, StringComparison.Ordinal);
    }

    private static void AssertAsked(string at, (int Exit, string Output) result)
    {
        Assert.True(result.Exit != 0, $"{at}：答えきっていないのに終わった");
        Assert.True(
            result.Output.Contains("この DB の中身が、いつまでのものか（写しを取り始めた時刻）です。戻す作業をした時刻ではありません。", StringComparison.Ordinal),
            $"{at}：戻した時点の説明がない：{result.Output}");
    }
}
