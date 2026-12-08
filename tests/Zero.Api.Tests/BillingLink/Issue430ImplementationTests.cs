using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.BillingLink;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 実装の PR（#430）で足した試験。コードのレビュー（PR #468）の必須1：追記だけの表を起動時の確かめに載せ忘れないこと
/// （設計メモ billing-medical-data.md 4節の冒頭「表の性格は DatabasePrivilegeRules と起動時の確かめに同じPRで載せる」）。
/// </summary>
public sealed class Issue430ImplementationTests
{
    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-111")]
    public void MD_the_billing_link_append_only_tables_are_checked_at_startup_and_match_the_finalized_tables_of_the_gate_rules()
    {
        // 中途データの明細・時点ごとの量・「会計待ち」の印が、起動時の確かめ（DatabaseRoleGuard の条件7）の対象に入っている。
        Assert.Contains("billing_link.submission_drug_item", Zero.Api.DatabaseRoleGuard.AppendOnlyTables);
        Assert.Contains("billing_link.submission_drug_item_timing", Zero.Api.DatabaseRoleGuard.AppendOnlyTables);
        Assert.Contains("billing_link.awaiting_billing_mark", Zero.Api.DatabaseRoleGuard.AppendOnlyTables);
        Assert.All(BillingLinkModule.AppendOnlyTables, t => Assert.Contains(t, Zero.Api.DatabaseRoleGuard.AppendOnlyTables));

        // 関門のファイルの性格の一覧で「確定版」とした billing_link の表は、すべてモジュールの一覧に載っている（次に足す表の載せ忘れを防ぐ）。
        // 逆向きは、いまの患者の対応（patient_link_current）だけが余分にある。いまは zero_app に SELECT・INSERT だけを与えて追記だけとして確かめ、
        // 付け替え（UPDATE）を足すときに一覧から外す表なので、関門では確定版にしていない（DatabasePrivilegeRules の注釈）。
        var finalizedInRules = DatabasePrivilegeRules.Characters
            .Where(pair => pair.Key.StartsWith(BillingLinkModule.Schema + ".", StringComparison.Ordinal) && pair.Value.Contains("finalized", StringComparer.Ordinal))
            .Select(pair => pair.Key)
            .ToArray();
        Assert.Empty(finalizedInRules.Except(BillingLinkModule.AppendOnlyTables, StringComparer.Ordinal));
        Assert.Equal(["billing_link.patient_link_current"], BillingLinkModule.AppendOnlyTables.Except(finalizedInRules, StringComparer.Ordinal).ToArray());
    }
}
