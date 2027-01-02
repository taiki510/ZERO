using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 会計連携のシステムの構成の値（docs/specs/billing-link.md 3.4。医療機関の設定（ADR-0014）ではない）。範囲の外は起動を止める。
/// </summary>
internal sealed record BillingLinkOptions(TimeSpan AdapterTimeout, TimeSpan AttemptDeadlineMargin, TimeSpan InquiryHold)
{
    internal const string AdapterTimeoutKey = "BillingLink:AdapterTimeout";
    internal const string AttemptDeadlineMarginKey = "BillingLink:AttemptDeadlineMargin";

    internal const string InquiryHoldKey = "BillingLink:InquiryHold";

    /// <summary>試行の期限（結果のない試行を「不明」とみなすまで）＝ 部品の上限 + 差（visit-flow.md 9.2）。</summary>
    public TimeSpan AttemptDeadline => AdapterTimeout + AttemptDeadlineMargin;

    public static BillingLinkOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var timeout = ReadSpan(configuration, AdapterTimeoutKey, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(120));
        var margin = ReadSpan(configuration, AttemptDeadlineMarginKey, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(300));

        // 時間切れの送信の後、照会を待たせる時間（orca-adapter.md 5節。#1636）。既定は試行の期限と同じ。期限より短い値は模擬の相手だけ（BillingLinkModule.EnsureAdapterTraits が起動を止める）。
        return new BillingLinkOptions(timeout, margin, ReadSpan(configuration, InquiryHoldKey, timeout + margin, TimeSpan.Zero, TimeSpan.FromSeconds(600)));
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
