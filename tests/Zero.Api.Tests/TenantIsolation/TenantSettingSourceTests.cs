using System.Text.RegularExpressions;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 設計メモ 3.2節「守りを重ねるための決まり」を、ソースの文字列の検査で確かめる（#82）。
/// DBが要らないので、実装が入る前から動く。
/// </summary>
public sealed partial class TenantSettingSourceTests
{
    /// <summary>set_config('zero.tenant_id', 値, false)。呼び出しの括弧の中だけを見る。</summary>
    [GeneratedRegex(@"set_config\s*\(\s*['""]zero\.tenant_id['""]\s*,[^;]*?,\s*false\s*\)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SessionWideSetConfig();

    /// <summary>LOCAL のない SET zero.tenant_id（SESSION・引用符・空白の違いも含む）。</summary>
    [GeneratedRegex(@"\bSET\s+(?!LOCAL\b)(SESSION\s+)?[""]?zero\.tenant_id", RegexOptions.IgnoreCase)]
    private static partial Regex SessionWideSet();

    /// <summary>
    /// 接続を返すときの後始末を止める設定を、有効にする書き方（接続文字列のキーか、接続文字列の組み立ての型の値の代入）。
    /// false の指定と、値を読むだけの参照（AddZeroKernel が拒むための判定、#105）は当たらない。
    /// </summary>
    [GeneratedRegex(@"No\s*Reset\s*On\s*Close\s*=(?!=)\s*(?!false\b)|NoResetOnClose\s*=(?!=)\s*(?!false\b)", RegexOptions.IgnoreCase)]
    private static partial Regex ResetOnCloseDisabled();

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
    }

    private static IEnumerable<(string RelativePath, string Text)> SourceFiles()
    {
        var root = RepositoryRoot();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal)) continue;
            yield return (relative, File.ReadAllText(path));
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public void NFR015_2_zero_tenant_id_is_written_only_inside_the_kernel()
    {
        var outside = SourceFiles()
            .Where(f => !f.RelativePath.StartsWith("src/Zero.Kernel/", StringComparison.Ordinal))
            .Where(f => f.Text.Contains("zero.tenant_id", StringComparison.Ordinal))
            .Select(f => f.RelativePath)
            .ToList();

        Assert.True(outside.Count == 0, "Kernel の外に zero.tenant_id がある：" + string.Join(", ", outside));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public void NFR015_2_the_tenant_setting_is_never_session_wide_and_reset_on_close_is_never_disabled()
    {
        var problems = new List<string>();
        foreach (var (path, text) in SourceFiles())
        {
            if (SessionWideSetConfig().IsMatch(text)) problems.Add($"{path}: set_config の第3引数が false（セッション全体の設定）");
            if (SessionWideSet().IsMatch(text)) problems.Add($"{path}: LOCAL のない SET");
            if (ResetOnCloseDisabled().IsMatch(text))
                problems.Add($"{path}: No Reset On Close を有効にしている");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("Host=h;No Reset On Close=true", true)]
    [InlineData("Host=h;no reset on close = True", true)]
    [InlineData("Host=h;NoResetOnClose=1", true)]
    [InlineData("new NpgsqlConnectionStringBuilder(s) { NoResetOnClose = true }", true)]
    [InlineData("builder.NoResetOnClose = enable;", true)]
    [InlineData("Host=h;No Reset On Close=false", false)]
    [InlineData("if (builder.NoResetOnClose)", false)]
    [InlineData("if (builder.NoResetOnClose == expected)", false)]
    public void NFR015_2_the_reset_on_close_check_finds_every_way_to_enable_it(string source, bool expected)
    {
        Assert.Equal(expected, ResetOnCloseDisabled().IsMatch(source));
    }
}
