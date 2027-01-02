using System.Text.RegularExpressions;
using Zero.Api.Tests.FhirApi.Interchange;
using Zero.Modules.Access;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.DatabaseVersion;

/// <summary>運用者のコマンドの一覧と、1つずつを成功させるための準備。</summary>
internal static class OperatorCommandCases
{
    public const string Clinic = "kakuu-79";
    public const string Admin = "test-admin-01";
    public const string Nurse = "test-nurse-01";
    public const string Password = "Kakuu-Pass-Version2026x";

    /// <summary>照らしを通さないもの（3.3）。<c>--verify-audit-chains</c> は #1643 で入る。</summary>
    public static readonly string[] Exempt = ["--bootstrap-db", "--migrate", "--verify-audit-chains"];

    /// <summary>照らしを通すもの。コマンドを足したら、ここと <see cref="ArrangeAsync"/> に足す（足し忘れは <see cref="Issue1679CoverageTests"/> が落とす）。</summary>
    public static readonly string[] Checked =
    [
        "--create-tenant", "--deactivate-tenant", "--activate-tenant", "--create-initial-admin", "--export-tenant", "--export-fhir", "--import-tenant", "--reissue-imported-admin",
        "--allow-self-approval", "--unlock-user", "--recover-admin", "--disable-user", "--reactivate-user", "--seed-dev-data", "--generate-synthetic-patients",
    ];

    /// <summary>版の合う DB に、コマンドが成功する場面を作り、そのコマンドの引数と標準入力を返す。<paramref name="folder"/> は、書き出し先を置く空のフォルダ。</summary>
    public static async Task<(string[] Args, string Input)> ArrangeAsync(VersionedSite site, string command, string folder)
    {
        string[] reason = ["--reason", "試験の理由"];
        switch (command)
        {
            case "--create-tenant":
                return ([command, Clinic, "架空七九医院"], "");
            case "--seed-dev-data":
                return ([command], "");
            case "--create-initial-admin":
                await CreateClinicAsync(site);
                return ([command, Clinic, Admin, "試験 管理"], Password + "\n");
            case "--deactivate-tenant":
                await CreateClinicAsync(site);
                return ([command, Clinic], "");
            case "--activate-tenant":
                await CreateClinicAsync(site);
                await site.RunOkAsync("", "--deactivate-tenant", Clinic);
                return ([command, Clinic], "");
            case "--generate-synthetic-patients":
                await CreateClinicAsync(site);
                return ([command, Clinic, "1", "1679"], "");
            case "--import-tenant" or "--reissue-imported-admin":
                var exported = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "source")).FullName, "export");
                await using (var source = await VersionedSite.CreateAsync())
                {
                    await CreateClinicWithAdminAsync(source);
                    await source.RunOkAsync("", "--export-tenant", Clinic, exported);
                }

                if (command == "--import-tenant") return ([command, exported], "");
                await site.RunOkAsync("", "--import-tenant", exported);
                return ([command, Clinic, Admin], Password + "\n");
        }

        await CreateClinicWithAdminAsync(site);
        switch (command)
        {
            case "--export-tenant" or "--export-fhir":
                return ([command, Clinic, Path.Combine(folder, "out")], "");
            case "--allow-self-approval":
                return ([command, Clinic, .. reason], Clinic + "\n");
            case "--unlock-user":
                return ([command, Clinic, Admin, .. reason], "");
            case "--recover-admin":
                return ([command, Clinic, Admin, .. reason], Password + "\n");
            case "--disable-user" or "--reactivate-user":
                var tenant = await TenancyModule.FindTenantAsync(site.Database.OwnerConnectionString, TenantCode.Parse(Clinic), TestContext.Current.CancellationToken);
                await AccessModule.CreateDevelopmentUserAsync(
                    site.Database.OwnerConnectionString, tenant!.Id, Nurse, "試験 看護", Password, [StaffRole.Nurse], new byte[OneTimeCode.SecretLength], TestContext.Current.CancellationToken);
                if (command == "--reactivate-user") await site.RunOkAsync(Nurse + "\n", ["--disable-user", Clinic, Nurse, .. reason]);
                return ([command, Clinic, Nurse, .. reason], Nurse + "\n");
            default:
                throw new ArgumentOutOfRangeException(nameof(command), command, "準備の書いてないコマンド");
        }
    }

    private static Task CreateClinicAsync(VersionedSite site) => site.RunOkAsync("", "--create-tenant", Clinic, "架空七九医院");

    private static async Task CreateClinicWithAdminAsync(VersionedSite site)
    {
        await CreateClinicAsync(site);
        await site.RunOkAsync(Password + "\n", "--create-initial-admin", Clinic, Admin, "試験 管理");
    }

    /// <summary>3.3 の表の4行（最後の行は「ない」と「読めない」の2つ）を1つずつ。</summary>
    public static async Task<Mismatch[]> MismatchesAsync(VersionedSite site) =>
    [
        Mismatch.Missing((await site.AppliedAsync()).Last(a => a.Schema == "documents")), Mismatch.Unknown("orders"), Mismatch.UnknownModule(), Mismatch.NoTable("care"), Mismatch.Unreadable("reception"),
    ];
}

/// <summary>
/// UP-04 のうち、運用者のコマンド（#1679、docs/specs/upgrade-and-rollback.md 3.3）。起動と別の道で動くので、同じ照らしを通す：通さないと、混ざった DB から欠けた書き出しを作れたり、
/// 職員を変えられたりする。実装前の受入テスト。実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Issue", "1679")]
[Trait("Req", "UP-04")]
public sealed class Issue1679OperatorCommandTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("zero-1679-");

    public static TheoryData<string> Commands => [.. OperatorCommandCases.Checked];

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [MemberData(nameof(Commands))]
    [Trait("Status", "Pending")]
    public async Task UP04_the_command_refuses_and_writes_nothing_while_the_database_differs_and_works_once_it_matches(string command)
    {
        await using var site = await VersionedSite.CreateAsync();
        var (args, input) = await OperatorCommandCases.ArrangeAsync(site, command, _folder.FullName);
        var files = FilesOf();

        foreach (var mismatch in await OperatorCommandCases.MismatchesAsync(site))
        {
            await site.BreakAsync(mismatch);
            var before = await site.SnapshotAsync();

            var (exit, output) = await site.RunAsync(input, args);

            Assert.True(exit == 1, $"{mismatch.Title}：{command} が {exit} で終わった（断って 1 のはず）：{output}");
            Assert.True(before == await site.SnapshotAsync(), $"{mismatch.Title}：{command} が DB に書いた");
            Assert.Equal(files, FilesOf()); // 欠けた書き出しも、途中の一時フォルダも残さない
            Assert.DoesNotContain("otpauth://", output, StringComparison.Ordinal);
            await site.RepairAsync(mismatch);
        }

        // 対照：同じ引数・同じ入力で、版が合えば通る（上の断りが、引数や場面の誤りによるものでない）
        await site.RunOkAsync(input, args);
    }

    [Fact]
    [Trait("Status", "Pending")]
    public async Task UP04_migrate_is_not_refused_and_repairs_a_database_that_lacks_a_migration()
    {
        // --migrate まで断ると、移行を忘れた DB を直せない。本物の移行を1つ当てる前に戻す（StartupMigrationTests と同じ移行）
        await using var site = await VersionedSite.CreateAsync();
        var complete = await site.AppliedAsync();
        var missing = Mismatch.Missing(complete.Single(a => a.Id == "20261201041352_EnforceSingleInstanceRow"));
        await site.ExecAsync("DROP INDEX platform.ux_instance_single_row");
        await site.BreakAsync(missing);
        await site.AssertRefusesToStartAsync(missing);

        await site.RunOkAsync("", "--migrate");

        Assert.Equal(complete, await site.AppliedAsync());
        await site.AssertStartsAsync("移行を当てた後");
        await site.RunOkAsync("", "--create-tenant", OperatorCommandCases.Clinic, "架空七九医院");
    }

    private string[] FilesOf() => [.. Directory.EnumerateFileSystemEntries(_folder.FullName, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
}

/// <summary>断った理由（標準エラー）にモジュールと移行の名前が出ること。標準エラーはプロセスに1つなので、ほかの試験と重ねない集まりに入れ、コマンドは1つだけで確かめる。</summary>
[Trait("Issue", "1679")]
[Trait("Req", "UP-04")]
[Collection(nameof(Issue307ConsoleCapture))]
public sealed class Issue1679OperatorCommandReasonTests
{
    [Fact]
    [Trait("Status", "Pending")]
    public async Task UP04_the_refusal_of_a_command_names_the_module_and_the_migration_checked_with_create_tenant_only()
    {
        await using var site = await VersionedSite.CreateAsync();
        foreach (var mismatch in await OperatorCommandCases.MismatchesAsync(site))
        {
            await site.BreakAsync(mismatch);
            var error = new StringWriter();
            var original = Console.Error;
            string output;
            Console.SetError(error);
            try
            {
                (_, output) = await site.RunAsync("", "--create-tenant", OperatorCommandCases.Clinic, "架空七九医院");
            }
            finally
            {
                Console.SetError(original);
            }

            VersionedSite.AssertNames(error + output, mismatch);
            await site.RepairAsync(mismatch);
        }
    }
}

/// <summary>この試験の一覧（モジュール・運用者のコマンド）が、製品の一覧から漏れていないこと。今も成り立つので Status=Pending を付けない。</summary>
[Trait("Issue", "1679")]
[Trait("Req", "UP-04")]
public sealed class Issue1679CoverageTests
{
    /// <summary>コマンドの後ろに付ける引数（コマンドではないもの）。</summary>
    private static readonly string[] Options = ["--reason", "--suspend", "--trust-source", "--clock-tolerance-minutes"];

    [Fact]
    public async Task UP04_the_modules_tried_are_exactly_those_with_a_migration_history_in_the_database()
    {
        await using var site = await VersionedSite.CreateAsync();

        Assert.Equal(VersionedSite.Modules.Order(StringComparer.Ordinal), (await site.HistorySchemasAsync()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void UP04_every_operator_command_in_the_source_is_either_tried_or_one_of_the_three_exempt()
    {
        // コマンドを足したら、照らしを通すのを既定とする（3.3）。製品のソースの全部から、"--名前" だけの文字列を拾う（名前をモジュールの側に置くコマンドもある）
        var source = Path.Combine(RepositoryRoot(), "src");
        var found = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(source, file).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), "\"(--[a-z][a-z-]*)\"").Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("--migrate", found);
        Assert.Empty(OperatorCommandCases.Checked.Except(found)); // なくなったコマンドを試していない
        Assert.Empty(found.Except(OperatorCommandCases.Checked).Except(OperatorCommandCases.Exempt).Except(Options));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CLAUDE.md"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
    }
}
