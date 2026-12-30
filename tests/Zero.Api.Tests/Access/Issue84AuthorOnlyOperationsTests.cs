using System.Text.RegularExpressions;

namespace Zero.Api.Tests.Access;

/// <summary>
/// #84 実装G1 の SM-V8 の後半（docs/specs/staff-administration.md 15節・20.6・20.14）。
/// 無効にする窓の「本人にしかできないこと」は、書いた本人だけに限る口（403 の符号 not-…-author）から起こした表である。
/// 口が増えたのに窓の表を直さないと、無効にした後でだれも片付けられない記録が、知らされずに残る。
/// 符号だけで比べると、同じ符号を使い回した新しい口を見落とすので（PR #1246）、符号・ファイル・数の組で比べる。
/// 今の src/ で通る見張りの試験。落ちたら、15節の表と、画面の窓の文と、下の表を一緒に直す。DB は要らない。
/// </summary>
public sealed partial class Issue84AuthorOnlyOperationsTests
{
    [GeneratedRegex("\"(not-[a-z-]*author)\"")]
    private static partial Regex AuthorOnly();

    /// <summary>符号・ファイル・数と、窓に出す項目（出さないものは、その理由）。</summary>
    private static readonly (string Code, string Path, int Count, string Shown)[] Expected =
    [
        ("not-draft-author", "src/Modules/Zero.Modules.Records/RecordsEndpoints.cs", 1, "医師：書きかけの記録の確定と破棄／管理栄養士：書きかけの栄養指導の記録の確定と破棄"),
        ("not-draft-author", "src/Modules/Zero.Modules.Orders/PrescriptionsEndpoints.cs", 1, "医師：書きかけの処方の確定と破棄"),
        ("not-draft-author", "src/Modules/Zero.Modules.Orders/LabOrdersEndpoints.cs", 3, "医師：書きかけの検査の指示の確定と破棄"),
        ("not-draft-author", "src/Modules/Zero.Modules.Orders/NutritionRequestsEndpoints.cs", 3, "医師：書きかけの栄養指導の依頼の確定と破棄"),
        ("not-draft-author", "src/Modules/Zero.Modules.Documents/DocumentService.cs", 1, "窓に出さない：文書の破棄・訂正・取消は、ほかの医師もできる（15節）"),
        ("not-record-author", "src/Modules/Zero.Modules.Records/RecordCorrectionsEndpoints.cs", 1, "医師・管理栄養士：確定した記録の訂正と取消"),
        ("not-prescription-author", "src/Modules/Zero.Modules.Orders/PrescriptionsEndpoints.Corrections.cs", 1, "医師：確定した処方の訂正と取消"),
        ("not-order-author", "src/Modules/Zero.Modules.Orders/LabOrdersEndpoints.cs", 1, "医師：確定した検査の指示の取消"),
        ("not-order-author", "src/Modules/Zero.Modules.Orders/NutritionRequestsEndpoints.cs", 1, "医師：確定した栄養指導の依頼の取消"),
        ("not-preinterview-author", "src/Modules/Zero.Modules.Records/PreinterviewEndpoints.cs", 2, "医師・看護師・管理栄養士：この人が記録した予診の訂正と取消"),
    ];

    private static Dictionary<(string Code, string Path), int> InSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        var root = dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
        return Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(path => (Full: path, Relative: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .Where(f => !f.Relative.Contains("/obj/", StringComparison.Ordinal) && !f.Relative.Contains("/bin/", StringComparison.Ordinal))
            .SelectMany(f => AuthorOnly().Matches(File.ReadAllText(f.Full)).Select(m => (Code: m.Groups[1].Value, Path: f.Relative)))
            .GroupBy(x => x)
            .ToDictionary(g => g.Key, g => g.Count());
    }

    [Fact]
    [Trait("Req", "SM-V8")]
    public void SM_V8_the_items_only_the_author_can_do_match_every_author_only_403_in_the_source()
    {
        var actual = InSource();
        var expected = Expected.ToDictionary(e => (e.Code, e.Path), e => e.Count);

        var problems = actual.Where(a => expected.GetValueOrDefault(a.Key) != a.Value)
            .Select(a => $"{a.Key.Path} の {a.Key.Code} が {a.Value} か所（表は {expected.GetValueOrDefault(a.Key)} か所）")
            .Concat(expected.Keys.Where(k => !actual.ContainsKey(k)).Select(k => $"{k.Path} の {k.Code} がなくなった"))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            problems.Count == 0,
            "本人だけに限る口が、無効にする窓の「本人にしかできないこと」の表と合わない（staff-administration.md 15節・20.6 と画面の文も直す）："
            + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }
}
