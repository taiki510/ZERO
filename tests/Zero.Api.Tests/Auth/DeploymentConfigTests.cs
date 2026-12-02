namespace Zero.Api.Tests.Auth;

/// <summary>NFR-004 の3。構成ファイルだけを読むので、実装がなくても今から通る（Pending にしない）。</summary>
public sealed class DeploymentConfigTests
{
    [Fact]
    [Trait("Req", "NFR-004-3")]
    public void NFR004_3_no_deployment_file_has_a_field_for_a_production_user_password()
    {
        // 配布物の構成ファイル（deploy/）に、利用者・管理者のパスワードを書く欄（環境変数・設定キー）がない。
        // 開発用DBの資格情報（POSTGRES_PASSWORD など）はこの条件の対象外（CLAUDE.md の例外）。
        var root = FindRepositoryRoot();
        var pattern = new System.Text.RegularExpressions.Regex(
            @"(ADMIN|USER|INITIAL|BOOTSTRAP|OPERATOR)[A-Z_]*PASSWORD|(Admin|Initial|Bootstrap)(User)?Password",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var hits = Directory.EnumerateFiles(Path.Combine(root, "deploy"), "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".md", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => pattern.IsMatch(x.line) && !x.line.Contains("POSTGRES", StringComparison.Ordinal) && !x.line.Contains("ZERO_DB", StringComparison.Ordinal))
            .Select(x => $"{Path.GetRelativePath(root, x.f)}:{x.i + 1}")
            .ToList();

        Assert.Empty(hits);
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
    }
}
