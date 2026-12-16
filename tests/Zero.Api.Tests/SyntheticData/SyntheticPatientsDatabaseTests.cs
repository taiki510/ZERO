using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Patients;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Patients;
using Zero.SyntheticData;

namespace Zero.Api.Tests.SyntheticData;

/// <summary>
/// 架空患者データの入口（運用者の手順）の、DB を使う試験（docs/specs/synthetic-patients.md 7.2節 T5・T6・T10・T14〜T16・T19、#91）。
/// NFR-020 の2：試験用の環境を作る手順が架空データだけで完結する。#91 の2：件数・医療機関を指定して作れる。#91 の5：本番の構成では使えない。
/// </summary>
public sealed class SyntheticPatientsDatabaseTests : PatientsTestBase
{
    private const string Generate = DevelopmentSeed.GenerateCommand;

    private IConfiguration Config(string? app = null, string? owner = null)
    {
        var values = new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = owner ?? Root.Database.OwnerConnectionString };
        if (app is not null)
        {
            values["ConnectionStrings:Zero"] = app;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private async Task<(int? Exit, string Output)> RunAsync(string[] args, IHostEnvironment? environment = null, IConfiguration? config = null)
    {
        var output = new StringWriter();
        var exit = await OperatorCommands.TryRunAsync(args, config ?? Config(Root.Database.ConnectionString), environment ?? TestHostEnvironment.Testing, TextReader.Null, output, Ct);
        return (exit, output.ToString());
    }

    private async Task<long> CountAllAsync(string table)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table}", connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static TestUser DevUser((string LoginId, string DisplayName, Zero.Modules.Access.StaffRole Role) user) =>
        new(new TestTenant(Guid.Empty, DevelopmentSeed.TenantCodeText, DevelopmentSeed.TenantDisplayName),
            user.LoginId, user.DisplayName, DevelopmentSeed.Password, DevelopmentSeed.SecondFactorSecret(), user.Role == Zero.Modules.Access.StaffRole.Admin);

    [Fact]
    [Trait("Req", "NFR-020-2")]
    public async Task NFR020_2_T5_after_the_seed_a_clerk_can_search_and_open_the_generated_patients_registered_by_the_generator()
    {
        _ = NewBrowser();
        Assert.Equal(0, (await RunAsync([DevelopmentSeed.Command])).Exit);

        var clerk = NewBrowser();
        using var login = await clerk.LoginAsync(DevUser(DevelopmentSeed.Users.Single(u => u.LoginId == "dev-clerk")), Clock.GetUtcNow());
        Assert.Equal(System.Net.HttpStatusCode.OK, login.StatusCode);

        var generated = SyntheticPatientGenerator.Generate(DevelopmentSeed.PatientSeed, DevelopmentSeed.PatientCount).ToList();
        var expected = generated.Count(p => p.ReadingKey.StartsWith("カクウ", StringComparison.Ordinal)); // 英字の形は名が先で、カナが「カクウ」で始まらない
        var found = await SearchOkAsync(clerk, new JsonObject { ["nameKanaPrefix"] = "カクウ" });
        var results = found["results"]!.AsArray();
        Assert.Equal(expected, results.Count);
        Assert.False((bool)found["truncated"]!);
        Assert.True(expected is > 0 && expected <= DevelopmentSeed.PatientCount);
        Assert.Equal(DevelopmentSeed.PatientCount, await CountAllAsync("patients.patient"));

        var opened = await OpenAsync(clerk, (string)results[0]!["patientId"]!);
        Assert.StartsWith("架空", (string)opened["name"]!, StringComparison.Ordinal);
        Assert.True((string?)opened["address"] is null || ((string?)opened["address"])!.StartsWith("架空県", StringComparison.Ordinal)); // 住所は入らない患者もいる
        Assert.Equal(DevelopmentSeed.GeneratorDisplayName, (string)opened["registeredBy"]!["displayName"]!);
    }

    [Fact]
    [Trait("Req", "NFR-020-2")]
    public async Task NFR020_2_T6_running_the_seed_twice_does_not_add_patients_and_says_it_is_already_in()
    {
        _ = NewBrowser();
        Assert.Equal(0, (await RunAsync([DevelopmentSeed.Command])).Exit);
        Assert.Equal(DevelopmentSeed.PatientCount, await CountAllAsync("patients.patient"));
        var staff = await CountAllAsync("access.staff");

        var (exit, output) = await RunAsync([DevelopmentSeed.Command]);

        Assert.Equal(0, exit);
        Assert.Contains("すでに入っています", output, StringComparison.Ordinal);
        Assert.Equal(DevelopmentSeed.PatientCount, await CountAllAsync("patients.patient"));
        Assert.Equal(DevelopmentSeed.PatientCount, await CountAllAsync("patients.demographics_version"));
        Assert.Equal(staff, await CountAllAsync("access.staff"));
    }

    [Fact]
    [Trait("Req", "#91-AC2")]
    public async Task Issue91_AC2_T10_generate_adds_the_requested_number_to_the_named_clinic_only_and_a_second_run_adds_none()
    {
        var first = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var second = await CreateTenantAsync("kakuu-02", "架空第二クリニック");

        var (exit, output) = await RunAsync([Generate, "kakuu-01", "25", "7"]);

        Assert.Equal(0, exit);
        Assert.Contains("入れた 25 人、すでにあった 0 人、入れられなかった 0 人", output, StringComparison.Ordinal);
        Assert.Equal(25, await CountRowsAsync("patients.patient", first));
        Assert.Equal(0, await CountRowsAsync("patients.patient", second));
        Assert.Equal(25, await CountAuditAsync(first, "patient.registered", null));
        foreach (var forbidden in new[] { "カクウ", "架空県", "000-" })
        {
            Assert.DoesNotContain(forbidden, output, StringComparison.Ordinal); // 出力に患者情報を出さない
        }

        var (exitAgain, outputAgain) = await RunAsync([Generate, "kakuu-01", "25", "7"]);

        Assert.Equal(0, exitAgain);
        Assert.Contains("入れた 0 人、すでにあった 25 人、入れられなかった 0 人", outputAgain, StringComparison.Ordinal);
        Assert.Equal(25, await CountRowsAsync("patients.patient", first));
        Assert.Equal(25, await CountAuditAsync(first, "patient.registered", null)); // 二重送信の扱いで、監査も増えない

        // 同じ種で件数を増やすと、前の25人は同じで、増えるのは後ろだけ。
        Assert.Equal(0, (await RunAsync([Generate, "kakuu-01", "30", "7"])).Exit);
        Assert.Equal(30, await CountRowsAsync("patients.patient", first));
        Assert.Equal(0, await CountRowsAsync("patients.patient", second));
    }

    [Fact]
    [Trait("Req", "#91-AC2")]
    public async Task Issue91_AC2_generate_stops_without_adding_anything_for_an_unknown_clinic_or_a_bad_number()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");

        Assert.Equal(1, (await RunAsync([Generate, "no-such-clinic", "5", "1"])).Exit);
        Assert.Equal(1, (await RunAsync([Generate, "kakuu-01", "0", "1"])).Exit);
        Assert.Equal(1, (await RunAsync([Generate, "kakuu-01", "50001", "1"])).Exit);
        Assert.Equal(1, (await RunAsync([Generate, "kakuu-01", "5", "-1"])).Exit);
        Assert.Equal(1, (await RunAsync([Generate, "kakuu-01", "abc", "1"])).Exit);

        Assert.Equal(0, await CountRowsAsync("patients.patient", tenant));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [Trait("Req", "#91-AC5")]
    public async Task Issue91_AC5_T14_both_commands_stop_before_touching_the_database_in_a_production_environment(string environment)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var users = await CountUsersAsync();

        Assert.Equal(1, (await RunAsync([DevelopmentSeed.Command], new TestHostEnvironment(environment))).Exit);
        Assert.Equal(1, (await RunAsync([Generate, "kakuu-01", "5", "1"], new TestHostEnvironment(environment))).Exit);

        Assert.Equal(0, await CountRowsAsync("patients.patient", tenant));
        Assert.Equal(users, await CountUsersAsync());

        // 本番の環境名は、環境の確かめ（手順の名前を出す）が先に止める。
        var ex = Assert.Throws<InvalidOperationException>(() => DevelopmentSeed.EnsureAllowed(Config(), new TestHostEnvironment(environment), Generate));
        Assert.Contains(Generate, ex.Message, StringComparison.Ordinal);
        Assert.Contains("開発・試験の構成でだけ", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Host=127.0.0.1;Port=1;Username=zero_app_login;Password=Kakuu-Prod-Pass-01")]
    [InlineData("Host=127.0.0.1;Port=1;Username=zero_app_login")]
    [InlineData("Host=127.0.0.1;Port=1;Username=zero;Password=zero_dev")] // 管理用（スーパーユーザー）の開発用パスワード：行単位のセキュリティが効かないので通さない（#845 のレビュー R2）
    [InlineData("Host=127.0.0.1;Port=1;Username=zero_owner;Password=zero_owner_dev")] // 所有者：実行用の役割ではない
    [InlineData("Host=127.0.0.1;Port=1;Username=zero_app_login;Password=zero_dev")] // 役割は実行用でも、パスワードが別の開発用の値
    [Trait("Req", "#91-AC5")]
    public async Task Issue91_AC5_T15_both_commands_stop_when_the_write_connection_is_not_a_development_one_even_if_the_owner_connection_is(string app)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var users = await CountUsersAsync();
        var config = Config(app);

        // 所有者の接続は開発用の値、書き込む実行用の接続は開発用でない：DB に触れる前（接続先は存在しないポート）に止まる。
        Assert.Equal(1, (await RunAsync([DevelopmentSeed.Command], config: config)).Exit);
        Assert.Equal(1, (await RunAsync([Generate, "kakuu-01", "5", "1"], config: config)).Exit);
        var ex = Assert.Throws<InvalidOperationException>(() => DevelopmentSeed.EnsureAppConnectionAllowed(config, Root.Database.OwnerConnectionString, Generate));
        Assert.Contains("ConnectionStrings:Zero", ex.Message, StringComparison.Ordinal);

        // 所有者の接続が開発用でないときも止まる。
        var nonDevelopmentOwner = "Host=127.0.0.1;Port=1;Username=zero_owner;Password=Kakuu-Prod-Pass-01";
        Assert.Equal(1, (await RunAsync([Generate, "kakuu-01", "5", "1"], config: Config(Root.Database.ConnectionString, nonDevelopmentOwner))).Exit);

        Assert.Equal(0, await CountRowsAsync("patients.patient", tenant));
        Assert.Equal(users, await CountUsersAsync());
    }

    [Fact]
    [Trait("Req", "#91-AC5")]
    public async Task Issue91_AC5_without_a_Zero_connection_the_generator_uses_the_development_app_role_of_the_checked_database()
    {
        _ = NewBrowser();

        // ConnectionStrings:Zero がなくても、確かめ済みの開発用DB（所有者の接続が開発用）の実行用の開発用ロールで入る（compose の移行のサービスと同じ）。
        var (exit, _) = await RunAsync([DevelopmentSeed.Command], config: Config(app: null));

        Assert.Equal(0, exit);
        Assert.Equal(DevelopmentSeed.PatientCount, await CountAllAsync("patients.patient"));
    }

    [Fact]
    [Trait("Req", "NFR-020-1")]
    public async Task NFR020_1_T16_a_generated_patient_with_the_same_reading_and_birth_date_as_an_existing_patient_is_skipped_without_a_distinct_decision()
    {
        var (tenant, clerk) = await SetUpAsync();
        var existing = SyntheticPatientGenerator.Generate(7, 1).Single().Input;
        var body = new JsonObject
        {
            ["name"] = "手で登録した別人",
            ["nameKana"] = existing.NameKana,
            ["birthDate"] = existing.BirthDate,
            ["sex"] = existing.Sex,
            ["postalCode"] = null,
            ["address"] = null,
            ["phone"] = null,
            ["duplicateDecision"] = null,
        };
        await RegisterOkAsync(clerk, body);

        var (exit, output) = await RunAsync([Generate, tenant.Code, "25", "7"]);

        Assert.Equal(2, exit);
        Assert.Contains("入れた 24 人、すでにあった 0 人、入れられなかった 1 人", output, StringComparison.Ordinal);
        Assert.Equal(25, await CountRowsAsync("patients.patient", tenant));
        Assert.Equal(0, await CountRowsAsync("patients.registration_dismissed_candidate", tenant)); // 「別人として登録」の記録を作らない
        Assert.True(await CountAuditAsync(tenant, "patient.searched", null) >= 1); // 候補の ID を返した事実だけが残る
    }

    [Fact]
    [Trait("Req", "#91-AC4")]
    public async Task Issue91_AC4_T19_the_generators_container_builds_with_validation_and_resolves_the_registrar_without_access_parts()
    {
        var actor = new SyntheticDataActor(UserId.New(), StaffId.New());
        await using var services = SyntheticPatients.BuildServices(Root.Database.ConnectionString, actor, validateOnBuild: true);
        await using var scope = services.CreateAsyncScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IPatientRegistrar>());
        Assert.Null(scope.ServiceProvider.GetService<Zero.Modules.Access.IStaffDirectory>()); // 職員の名簿（Access の部品）を要らない
        var current = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        Assert.True(current.IsAuthenticated);
        Assert.Null(current.SessionId);
        Assert.Equal(actor.StaffId, current.StaffId);
    }
}
