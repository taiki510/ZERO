using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Api.Tests.Reception.Insurance;

/// <summary>
/// 受付の資格確認のまとめの規則（docs/specs/reception-insurance.md 6.3節の表）と、方法の符号の集合（5.3節）の単体の試験（#530）。DB を使わない。
/// 表の番号ごとに1件。M は主保険、P は公費、A・B・M2 は主保険の別の件。「-M」「-P」は保険を指さない行（その target_kind）。
/// </summary>
[Trait("Issue", "530")]
public sealed class Issue530SummaryRuleUnitTests
{
    private static readonly Dictionary<string, (Guid Id, InsuranceKind Kind)> Keys = new(StringComparer.Ordinal)
    {
        ["M"] = (Guid.Parse("53000000-0000-4000-8000-000000000001"), InsuranceKind.Medical),
        ["M2"] = (Guid.Parse("53000000-0000-4000-8000-000000000002"), InsuranceKind.Medical),
        ["A"] = (Guid.Parse("53000000-0000-4000-8000-000000000003"), InsuranceKind.Medical),
        ["B"] = (Guid.Parse("53000000-0000-4000-8000-000000000004"), InsuranceKind.Medical),
        ["P"] = (Guid.Parse("53000000-0000-4000-8000-000000000005"), InsuranceKind.PublicExpense),
    };

    private static List<EligibilityFact> Facts(string steps)
    {
        var result = new List<EligibilityFact>();
        foreach (var step in steps.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var (target, outcome) = (step.Split(':')[0], step.Split(':')[1] == "v" ? EligibilityOutcome.Verified : EligibilityOutcome.NotVerified);
            var unmarked = target.StartsWith('-');
            var key = Keys[target.TrimStart('-')];
            result.Add(new EligibilityFact(result.Count + 1, outcome, unmarked ? null : key.Id, key.Kind));
        }

        return result;
    }

    private static Guid[] Selection(string keys) => keys.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(k => Keys[k].Id).ToArray();

    [Theory]
    [Trait("Req", "REQ-104-2")]
    [Trait("Hazard", "HZ-146")]
    [InlineData("1_行がなければ未記録", "", "", "none")]
    [InlineData("2_公費の確認できなかったが出る", "M:v,P:nv", "M,P", "not_verified")]
    [InlineData("3_同じ件の後の行が勝つ", "M:v,P:nv,P:v", "M,P", "verified")]
    [InlineData("4_種類の違う後の行では保険を指さない行を解かない", "-P:nv,M:v", "M", "not_verified")]
    [InlineData("5_同じ種類の選んだ件の後の行で解ける", "-P:nv,M:v,P:v", "M,P", "verified")]
    [InlineData("6_保険証を後で持ってきたを確認済みにする", "-M:nv,M:v", "M", "verified")]
    [InlineData("6b_選択なしでも同じ種類のどの件でも解ける", "-M:nv,M:v", "", "verified")]
    [InlineData("7_選んでいない件の確認できなかったは数えない", "A:nv,B:v", "B", "verified")]
    [InlineData("7b_選ぶまではAの確認できなかったが出る", "A:nv,B:v", "", "not_verified")]
    [InlineData("8_公費の確認済みで主保険の確認できなかったを消さない", "-M:nv,P:v", "M,P", "not_verified")]
    [InlineData("9_選んだMを確かめていないので確認済みにしない", "-P:nv,P:v", "M,P", "incomplete")]
    [InlineData("10_選んでいない件の確認済みで確認済みにしない", "A:v", "M", "none")]
    [InlineData("11_選んだ件の一部だけ確かめた", "M:v", "M,P", "incomplete")]
    [InlineData("12_同じ件の後の行が勝つ", "M:v,M:nv", "M", "not_verified")]
    [InlineData("13_保険を指さない行はそれより前の行では解けない", "M:v,-M:nv", "M", "not_verified")]
    [InlineData("14_選び直しでまとめが変わる", "M:v", "M2", "none")]
    public void Issue530_REQ104_2_まとめの規則(string no, string steps, string selection, string expected)
    {
        Assert.True(expected == EligibilityCodes.Summary(EligibilitySummaryRule.Decide(Facts(steps), Selection(selection))), no);
    }

    [Fact]
    [Trait("Req", "REQ-104-2")]
    public void Issue530_REQ104_2_まとめの規則は行の並びの順に頼らない()
    {
        var facts = Facts("-P:nv,M:v,P:v");
        facts.Reverse();
        Assert.Equal("verified", EligibilityCodes.Summary(EligibilitySummaryRule.Decide(facts, Selection("M,P"))));
    }

    [Fact]
    [Trait("Req", "REQ-104-1")]
    public void Issue530_REQ104_1_方法の符号の集合はPatientsの確かめの方法と一致する()
    {
        Assert.Equal(Enum.GetValues<InsuranceVerificationMethod>().Order(), EligibilityCodes.Methods.Values.Order());
        Assert.Equal(EligibilityCodes.Methods.Count, EligibilityCodes.Methods.Values.Distinct().Count());
        Assert.Equal(
            EligibilityCodes.MethodSqlList,
            string.Join(",", EligibilityCodes.Methods.Keys.Select(k => $"'{k}'")));
    }
}
