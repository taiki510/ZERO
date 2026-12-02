using System.Reflection;
using System.Text.RegularExpressions;
using static Zero.Api.Tests.TenantIsolation.DatabasePrivilegeAudit;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 実装の前の受入試験（#113）。<c>DatabasePrivilegeRules</c>（性格ごとの規則のファイル。ADR-0013「試験の形」）がまだないので、
/// この中の試験は落ちる。<c>Status=Pending</c> を付けてあり、CI の対象から外すかどうかは PM が決める。
/// 規則の型は、まだ存在しないので、コンパイルを壊さないよう反射で読む。期待する形（設計メモに書かれていないので、実装担当と合わせる）：
/// <c>tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs</c> に
/// <c>internal static class DatabasePrivilegeRules</c>（名前空間 <c>Zero.Api.Tests.TenantIsolation</c>）、
/// その公開の静的メンバー <c>Characters</c>（<c>IReadOnlyDictionary&lt;string, string[]&gt;</c>。キーは schema.table、値は性格
/// "audit"・"finalized"・"retention" の部分集合）。性格のない「その他」の表は載せない。
/// </summary>
public sealed class DatabasePrivilegeRulesTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    private const string RulesTypeName = "Zero.Api.Tests.TenantIsolation.DatabasePrivilegeRules";
    private const string RulesPath = "tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs";
    private const string ManifestPath = "tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeManifest.cs";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IReadOnlyDictionary<string, string[]> LoadCharacters()
    {
        var type = typeof(DatabasePrivilegeManifest).Assembly.GetType(RulesTypeName);
        Assert.True(type is not null, $"{RulesTypeName} がない（{RulesPath} を作る。T-02c の前提）");
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var value = type.GetProperty("Characters", flags)?.GetValue(null) ?? type.GetField("Characters", flags)?.GetValue(null);
        var characters = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string[]>>(value);
        return characters;
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("リポジトリの根（CLAUDE.md のある場所）が見つからない");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-017-1")]
    public void NFR017_1_rules_file_defines_characters_with_only_known_character_names()
    {
        var characters = LoadCharacters();
        var known = new[] { DatabasePrivilegeManifest.Audit, DatabasePrivilegeManifest.Finalized, DatabasePrivilegeManifest.Retention };
        foreach (var (table, mine) in characters)
        {
            Assert.NotEmpty(mine);
            Assert.All(mine, c => Assert.Contains(c, known));
            Assert.Matches(@"^[a-z_]+\.[a-z_0-9]+$", table);
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-017-1")]
    [Trait("Req2", "NFR-023-1")]
    [Trait("Req3", "NFR-034-2")]
    public void NFR017_1_every_table_named_in_the_rules_has_the_same_characters_in_the_manifest_and_nothing_else_has_any()
    {
        var rules = LoadCharacters();
        var fromManifest = CharactersOf(DatabasePrivilegeManifest.Tables);

        foreach (var (table, mine) in rules)
        {
            Assert.True(DatabasePrivilegeManifest.Tables.ContainsKey(table), $"{table}：規則にあるが、一覧にない");
            Assert.True(fromManifest.TryGetValue(table, out var inManifest), $"{table}：一覧では性格が付いていない");
            Assert.Equal(mine.Order(), inManifest!.Order());
        }

        // 一覧だけに性格がある表も落ちる（規則を回避して、性格を一覧にだけ書くのを防ぐ）。
        Assert.Empty(fromManifest.Keys.Except(rules.Keys));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-017-1")]
    [Trait("Req2", "NFR-023-1")]
    [Trait("Req3", "NFR-034-2")]
    public async Task NFR017_1_the_rules_hold_for_every_table_of_the_migrated_database()
    {
        var characters = LoadCharacters();
        using var client = factory.CreateClient();
        await using var admin = new Npgsql.NpgsqlConnection(factory.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);

        Assert.Empty(await RuleViolationsAsync(admin, characters));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-023-1")]
    [Trait("Req2", "NFR-034-2")]
    public async Task NFR023_1_foreign_keys_of_tables_named_in_the_rules_are_no_action_or_restrict()
    {
        var characters = LoadCharacters();
        using var client = factory.CreateClient();
        await using var admin = new Npgsql.NpgsqlConnection(factory.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);

        Assert.Empty(await ForeignKeyViolationsAsync(admin, characters));
    }

    /// <summary>T-02c の受入条件1：規則のファイルは関門の一覧に入り、権限の一覧のファイルは入らない（#107 の決定には依らない部分）。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-017-1")]
    public void NFR017_1_protected_paths_list_the_rules_file_and_not_the_manifest_file()
    {
        var pattern = File.ReadAllText(Path.Combine(RepositoryRoot(), "scripts", "protected-paths.regex")).Trim();
        var regex = new Regex(pattern, RegexOptions.CultureInvariant);

        Assert.Matches(regex, RulesPath);
        Assert.DoesNotMatch(regex, ManifestPath);
        Assert.DoesNotMatch(regex, "tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeAudit.cs");
    }
}
