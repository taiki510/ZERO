namespace Zero.Api.Tests.Access;

/// <summary>
/// #910 の受入条件のうち、他の文書を直すもの（設計メモ docs/specs/prescription-slips.md の 16節）。リポジトリのファイルだけを読む
/// （Authorization/ClientRequirementsTests と同じ形）。実装前の受入テスト（qa が実装より先に書いた）。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "910")]
public sealed class Issue910FacilityProfileDocumentTests
{
    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
    }

    [Fact]
    [Trait("Req", "NFR-066")]
    public void PS27_documents_the_information_assets_list_has_the_facility_profile_table_in_the_access_section()
    {
        // 情報資産の一覧（NFR-066）の 3.3 Access の表に、新しい表の行がある（性格と患者情報の印。設計メモ 5.1・16節。完了の定義の「新しい保存先」）
        var lines = File.ReadAllLines(Path.Combine(FindRepositoryRoot(), "docs", "operations", "information-assets.md"));
        var start = Array.FindIndex(lines, l => l.StartsWith("### 3.3 Access", StringComparison.Ordinal));
        Assert.True(start >= 0, "information-assets.md に 3.3 Access の節がない");
        var section = lines.Skip(start + 1).TakeWhile(l => !l.StartsWith("### ", StringComparison.Ordinal)).ToArray();
        Assert.Contains(section, l => l.StartsWith("| `facility_profile_version`", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    public void PS27_documents_the_module_table_gives_the_facility_profile_to_access()
    {
        // docs/specs/m2-modules.md 3節の表の Access の行：受け持ちに「医療機関の届け出た情報」、表に facility_profile_version（16節。ADR-0056 の「影響」）
        var lines = File.ReadAllLines(Path.Combine(FindRepositoryRoot(), "docs", "specs", "m2-modules.md"));
        var access = Assert.Single(lines, l => l.StartsWith("| `Zero.Modules.Access`", StringComparison.Ordinal));
        Assert.Contains("医療機関の届け出た情報", access, StringComparison.Ordinal);
        Assert.Contains("facility_profile_version", access, StringComparison.Ordinal);
    }
}
