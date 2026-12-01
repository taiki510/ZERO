namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 設計メモ 3.2節「守りを重ねるための決まり」を、ソースの文字列の検査で確かめる（#82）。
/// DBが要らないので、実装が入る前から動く。
/// </summary>
public sealed class TenantSettingSourceTests
{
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
            var compact = text.Replace(" ", "", StringComparison.Ordinal);
            if (compact.Contains("set_config('zero.tenant_id',", StringComparison.Ordinal) && compact.Contains(",false)", StringComparison.Ordinal))
                problems.Add($"{path}: set_config の第3引数が false（セッション全体の設定）");
            if (text.Contains("SETzero.tenant_id", StringComparison.OrdinalIgnoreCase) || text.Contains("SET zero.tenant_id", StringComparison.OrdinalIgnoreCase))
                problems.Add($"{path}: LOCAL のない SET");
            if (text.Contains("No Reset On Close", StringComparison.OrdinalIgnoreCase) || text.Contains("NoResetOnClose", StringComparison.OrdinalIgnoreCase))
                problems.Add($"{path}: No Reset On Close を使っている");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    [Trait("Req", "REQ-703-2")]
    public void REQ703_2_no_endpoint_takes_a_tenant_id_as_input()
    {
        // 医療機関IDを引数に取る・医療機関を切り替えるエンドポイントを作らない（設計メモ 3.1節、REQ-703 の5）。
        var problems = SourceFiles()
            .Where(f => f.Text.Contains("MapGet(", StringComparison.Ordinal) || f.Text.Contains("MapPost(", StringComparison.Ordinal)
                        || f.Text.Contains("MapPut(", StringComparison.Ordinal) || f.Text.Contains("MapDelete(", StringComparison.Ordinal)
                        || f.Text.Contains("MapPatch(", StringComparison.Ordinal))
            .Where(f => f.Text.Contains("{tenantId", StringComparison.OrdinalIgnoreCase) || f.Text.Contains("FromHeader", StringComparison.Ordinal))
            .Select(f => f.RelativePath)
            .ToList();

        Assert.True(problems.Count == 0, "医療機関IDやヘッダーを入力に取りうるエンドポイント：" + string.Join(", ", problems));
    }
}
