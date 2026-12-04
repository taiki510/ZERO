using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 会計連携のシステムの構成の値（docs/specs/billing-link.md 3.4。医療機関の設定（ADR-0014）ではない）。範囲の外は起動を止める。
/// </summary>
internal sealed record BillingLinkOptions(TimeSpan AdapterTimeout, TimeSpan AttemptDeadlineMargin)
{
    internal const string AdapterTimeoutKey = "BillingLink:AdapterTimeout";
    internal const string AttemptDeadlineMarginKey = "BillingLink:AttemptDeadlineMargin";

    /// <summary>試行の期限（結果のない試行を「不明」とみなすまで）＝ 部品の上限 + 差（visit-flow.md 9.2）。</summary>
    public TimeSpan AttemptDeadline => AdapterTimeout + AttemptDeadlineMargin;

    public static BillingLinkOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new BillingLinkOptions(
            ReadSpan(configuration, AdapterTimeoutKey, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(120)),
            ReadSpan(configuration, AttemptDeadlineMarginKey, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(300)));
    }

    private static TimeSpan ReadSpan(IConfiguration configuration, string key, TimeSpan fallback, TimeSpan min, TimeSpan max)
    {
        var text = configuration[key];
        if (text is null)
        {
            return fallback;
        }

        if (!TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
        {
            // 値そのものは文言に入れない（構成の値で患者情報ではないが、決まりをそろえる）。
            throw new InvalidOperationException(
                $"{key} は {min.TotalSeconds:0}〜{max.TotalSeconds:0} 秒の時間（例：00:00:30）で設定してください（docs/specs/billing-link.md 3.4）。");
        }

        return value;
    }
}
