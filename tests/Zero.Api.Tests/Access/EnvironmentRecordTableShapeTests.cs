using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 環境の記録（platform.environment_event）の行を書き直す移行と、この表への外部キーを止める（docs/specs/db-backup-restore.md 5.2、ADR-0072、#1643）。
/// 行を書き直すと、行を書いたトランザクション（xmin）が残した番号と合わなくなり、動いている環境の門が閉じて、診療を始められなくなる。
/// 許す文だけを並べる（並べていない文は、書き直さないものでも落ちる。足すときは、行の xmin が変わらないことを確かめてからここに足す）。
/// 移行の外で表を書き直す操作（手での UPDATE など）は見ていない。
/// </summary>
public sealed partial class EnvironmentRecordTableShapeTests
{
    private const string CreatedBy = "EnvironmentEvents";

    private const string Table = "environment_event";

    [Fact]
    [Trait("Issue", "1643")]
    public void No_migration_after_the_first_one_rewrites_the_environment_record_or_points_a_foreign_key_at_it()
    {
        var migrations = ModuleAssemblies().SelectMany(a => a.GetTypes()).Where(t => !t.IsAbstract && typeof(Migration).IsAssignableFrom(t)).ToList();
        Assert.Contains(migrations, t => t.Name == CreatedBy); // 名前が変わって、空振りしていないこと
        Assert.True(migrations.Count > 50, $"移行を数えていない（{migrations.Count}）");

        var wrong = (
            from type in migrations
            where type.Name != CreatedBy
            let migration = (Migration)Activator.CreateInstance(type, nonPublic: true)!
            from operation in migration.UpOperations
            from statement in Violations(operation)
            select $"{type.Name}：{statement}").ToList();

        Assert.True(wrong.Count == 0, "環境の記録を書き直すか、外部キーを張る移行（動いている環境の門が閉じる・戻せなくなる）：\n" + string.Join("\n", wrong));
    }

    [Theory]
    [InlineData("UPDATE platform.environment_event SET note = ''")]
    [InlineData("update only platform.environment_event set note = ''")]
    [InlineData("UPDATE \"platform\".\"environment_event\" SET note = ''")]
    [InlineData("ALTER TABLE platform.environment_event ALTER COLUMN note TYPE varchar(200)")]
    [InlineData("ALTER TABLE platform.environment_event ADD COLUMN origin text NOT NULL DEFAULT gen_random_uuid()::text")]
    [InlineData("ALTER TABLE platform.environment_event ADD COLUMN origin text DEFAULT 'x'")]
    [InlineData("ALTER TABLE platform.environment_event ADD COLUMN origin text NULL, ALTER COLUMN seq TYPE numeric")]
    [InlineData("ALTER TABLE platform.environment_event DISABLE TRIGGER USER")]
    [InlineData("DELETE FROM platform.environment_event")]
    [InlineData("INSERT INTO platform.environment_event SELECT * FROM old_event")]
    [InlineData("DROP TABLE platform.environment_event")]
    [InlineData("CREATE TABLE billing_link.x (e uuid REFERENCES platform.environment_event (id))")]
    [InlineData("DO $$ BEGIN PERFORM 1; UPDATE platform.environment_event SET note = ''; END $$")]
    [Trait("Issue", "1643")]
    public void Statements_that_rewrite_the_record_or_reference_it_are_found(string sql) => Assert.NotEmpty(Violations(new SqlOperation { Sql = sql }));

    [Theory]
    [InlineData("ALTER TABLE platform.environment_event ADD COLUMN origin text NULL;")]
    [InlineData("ALTER TABLE platform.environment_event ADD COLUMN checked_at timestamptz;")]
    [InlineData("GRANT SELECT ON platform.environment_event TO zero_backup;")]
    [InlineData("-- environment_event は変えない\nUPDATE platform.instance SET id = id;")]
    [Trait("Issue", "1643")]
    public void Adding_a_nullable_column_and_unrelated_statements_are_allowed(string sql) => Assert.Empty(Violations(new SqlOperation { Sql = sql }));

    [Fact]
    [Trait("Issue", "1643")]
    public void Typed_operations_on_the_record_are_found()
    {
        Assert.NotEmpty(Violations(new AlterColumnOperation { Schema = "platform", Table = Table, Name = "note" }));
        Assert.NotEmpty(Violations(new DropTableOperation { Schema = "platform", Name = Table }));
        Assert.NotEmpty(Violations(new AddForeignKeyOperation { Schema = "billing_link", Table = "x", Name = "fk", PrincipalSchema = "platform", PrincipalTable = Table }));
        Assert.Empty(Violations(new DropTableOperation { Schema = "platform", Name = "other" }));
    }

    private static IEnumerable<string> Violations(MigrationOperation operation)
    {
        if (operation is SqlOperation sql)
        {
            return Comment().Replace(sql.Sql, " ").Split(';')
                .Select(s => Spaces().Replace(s, " ").Trim())
                .Where(s => Mentions().IsMatch(s) && !Allowed().IsMatch(s));
        }

        // EF の型つきの操作（表はモデルに入れていないので、出てくること自体がおかしい）。表を作る操作の中の外部キーも見る。
        IEnumerable<MigrationOperation> all = operation is CreateTableOperation create ? [create, .. create.ForeignKeys] : [operation];
        return all.SelectMany(o => o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(string) && p.GetIndexParameters().Length == 0)
            .Where(p => p.Name is "Name" or "NewName" or "Table" or "PrincipalTable")
            .Where(p => (string?)p.GetValue(o) == Table)
            .Select(p => $"{o.GetType().Name}.{p.Name}"));
    }

    private static List<Assembly> ModuleAssemblies() =>
        [.. typeof(Program).Assembly.GetReferencedAssemblies().Where(n => n.Name!.StartsWith("Zero.Modules.", StringComparison.Ordinal)).Select(Assembly.Load)];

    [GeneratedRegex(@"--[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\benvironment_event\b", RegexOptions.IgnoreCase)]
    private static partial Regex Mentions();

    /// <summary>読む権限と、NULL でよく既定値のない列を1つ足す文だけ。</summary>
    [GeneratedRegex(@"\A(GRANT SELECT ON (TABLE )?platform\.environment_event TO \w+|ALTER TABLE platform\.environment_event ADD COLUMN \w+ \w+( NULL)?)\z", RegexOptions.IgnoreCase)]
    private static partial Regex Allowed();
}
