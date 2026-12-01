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
    /// 接続を返すときの後始末を止める設定の名前を、ソースに書いてよい唯一の場所（#105）。AddZeroKernel が接続文字列を拒むために読む。
    /// パスは完全一致で比べ、そのファイルの中でも、許す行（前後の空白を除いて完全一致）以外に名前が出てくれば落とす。
    /// </summary>
    private const string ResetOnCloseAllowedPath = "src/Zero.Kernel/Data/TenantSessionDefaults.cs";

    private const string ResetOnCloseAllowedLine = "if (builder.NoResetOnClose)";

    /// <summary>
    /// 後始末を止める設定の名前（No Reset On Close・NoResetOnClose）が、許した1行の外に出てくるか。
    /// 有効にする書き方（キー・プロパティ・インデクサー・Add・文字列の連結など）を区別せず、名前が出てくれば当たる。
    /// </summary>
    private static bool MentionsResetOnClose(string relativePath, string text)
    {
        var lines = text.Split('\n');
        if (string.Equals(relativePath, ResetOnCloseAllowedPath, StringComparison.Ordinal))
        {
            lines = lines.Where(line => !string.Equals(line.Trim(), ResetOnCloseAllowedLine, StringComparison.Ordinal)).ToArray();
        }

        return lines.Any(line =>
            line.Contains("No Reset On Close", StringComparison.OrdinalIgnoreCase)
            || line.Contains("NoResetOnClose", StringComparison.OrdinalIgnoreCase));
    }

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
            if (MentionsResetOnClose(path, text))
                problems.Add($"{path}: No Reset On Close を使っている（許すのは {ResetOnCloseAllowedPath} の「{ResetOnCloseAllowedLine}」の行だけ）");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// 上の検査の除外が、許したファイルの許した行だけに限られること。ほかのファイル・似た名前のパス・許したファイルの別の行では当たる。
    /// </summary>
    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("src/Zero.Kernel/Data/TenantSessionDefaults.cs", "        if (builder.NoResetOnClose)\r", false)]
    [InlineData("src/Zero.Kernel/Data/TenantSessionDefaults.cs", "builder[\"No Reset On Close\"] = true;", true)]
    [InlineData("src/Zero.Kernel/Data/TenantSessionDefaults.cs", "if (builder.NoResetOnClose) builder.NoResetOnClose = true;", true)]
    [InlineData("src/Zero.Kernel/Data/TenantSessionDefaults.cs", "if (builder.NoResetOnClose)\nbuilder.Add(\"NoResetOnClose\", true);", true)]
    [InlineData("src/Zero.Kernel/Data/Other.cs", "if (builder.NoResetOnClose)", true)]
    [InlineData("src/Zero.Api/Data/TenantSessionDefaults.cs", "if (builder.NoResetOnClose)", true)]
    [InlineData("src/Zero.Kernel/Data/TenantSessionDefaults.cs.bak", "if (builder.NoResetOnClose)", true)]
    [InlineData("src/Zero.Kernel/Data/Other.cs", "builder[\"No Reset On Close\"] = true;", true)]
    [InlineData("src/Zero.Kernel/Data/Other.cs", "builder[nameof(NpgsqlConnectionStringBuilder.NoResetOnClose)] = true;", true)]
    [InlineData("src/Zero.Kernel/Data/Other.cs", "builder.Add(\"NoResetOnClose\", true);", true)]
    [InlineData("src/Zero.Kernel/Data/Other.cs", "cs + \";No Reset On Close\" + \"=true\"", true)]
    [InlineData("src/Zero.Kernel/Data/Other.cs", "Host=h;no reset on close=false", true)] // false の指定も、名前が出てくれば当たる
    [InlineData("src/Zero.Kernel/Data/Other.cs", "Host=h;Pooling=true", false)]
    public void NFR015_2_the_reset_on_close_check_allows_only_the_one_line_that_rejects_it(string relativePath, string text, bool expected)
    {
        Assert.Equal(expected, MentionsResetOnClose(relativePath, text));
    }
}
