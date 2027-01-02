using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Zero.Api.Tests.BillingLink;

// 模擬の会計連携（#246、リスクA）の受入試験：値の型・ToString・依存の向き・部品の登録・起動を止める分岐・ログに本文を出さないこと。
// 実装より先に qa が書いた（実装前なので全件失敗する）。設計メモ docs/specs/billing-link.md の 4.2・8・9・10.5・11.1（B-14・B-15・B-21・B-23）。
// 実装の PR（#246）で Status=Pending を外した。

/// <summary>B-15：値の型・結果の型の ToString が値を出さない。末尾に改行のある値を値の型が拒む（4.2。PR #282 の security の推奨1・2、code の推奨2）。</summary>
public sealed class Issue246BillingLinkTypesTests
{
    private const string Number = "ZQ7731X";
    private const string Department = "ZD7731Q";
    private const string VisitRef = "20261204-00001";
    private static readonly Guid Tenant = Guid.Parse("0a246000-0000-4000-8000-000000000001");

    [Theory]
    [Trait("Req", "REQ-501-6")]
    [InlineData("ExternalPatientNumber", "ExternalPatientNumber(***)", Number)]
    [InlineData("ExternalVisitRef", "ExternalVisitRef(***)", VisitRef)]
    public void B15a_REQ501_6_a_value_type_does_not_show_its_value_in_ToString_and_keeps_it_in_Value(string typeName, string expected, string value)
    {
        var type = BillingReflection.Find(typeName);

        var made = BillingReflection.Make(type, value);

        Assert.Equal(expected, made.ToString());
        Assert.DoesNotContain(value, made.ToString()!, StringComparison.Ordinal);
        Assert.Equal(value, BillingReflection.Flat(made)); // 値は Value でだけ読む
    }

    [Theory]
    [Trait("Req", "REQ-501-6")]
    [InlineData("ExternalPatientNumber", "ZQ7731X\n")] // .NET の $ は末尾の改行の前でも一致する。\z で拒む
    [InlineData("ExternalPatientNumber", "\nZQ7731X")]
    [InlineData("ExternalPatientNumber", " ZQ7731X")]
    [InlineData("ExternalPatientNumber", "ZQ7731X ")]
    [InlineData("ExternalPatientNumber", "")]
    [InlineData("ExternalPatientNumber", "ABCDEFGHIJKLMNOPQRSTU")] // 21文字
    [InlineData("ExternalPatientNumber", "ZQ-7731")]
    [InlineData("ExternalPatientNumber", "ＺＱ７７３１")]
    [InlineData("ExternalVisitRef", "20261204-00001\n")]
    [InlineData("ExternalVisitRef", "20261204 00001")]
    [InlineData("ExternalVisitRef", "")]
    [InlineData("ReceiptErrorCode", "E99\n")]
    [InlineData("ReceiptErrorCode", "E 99")]
    [InlineData("ReceiptErrorCode", "ABCDEFGHIJKLMNOPQRSTU")]
    [InlineData("ReceiptDepartmentCode", "03\n")]
    [InlineData("ReceiptDepartmentCode", "ABCDEFGHIJK")] // 11文字
    [InlineData("ReceiptDepartmentCode", "")]
    public void B15a_REQ501_6_a_value_type_refuses_a_value_with_a_trailing_newline_or_the_wrong_shape_without_trimming_it(string typeName, string value)
    {
        Assert.Null(BillingReflection.TryMake(BillingReflection.Find(typeName), value));
    }

    [Theory]
    [Trait("Req", "REQ-501-6")]
    [InlineData("ExternalPatientNumber", "7")]
    [InlineData("ExternalPatientNumber", "ABCDEFGHIJKLMNOPQRST")] // 20文字
    [InlineData("ExternalVisitRef", "20261204-00001")]
    [InlineData("ExternalVisitRef", "a_b-c")]
    [InlineData("ReceiptErrorCode", "E99")]
    [InlineData("ReceiptErrorCode", "16")]
    [InlineData("ReceiptDepartmentCode", "03")]
    [InlineData("ReceiptDepartmentCode", "ABCDEFGHIJ")] // 10文字
    public void B15a_REQ501_6_a_value_type_accepts_the_values_of_its_shape(string typeName, string value)
    {
        Assert.NotNull(BillingReflection.TryMake(BillingReflection.Find(typeName), value));
    }

    [Fact]
    [Trait("Req", "REQ-501-6")]
    public void B15_REQ501_6_the_submission_and_the_query_do_not_show_the_patient_number_department_or_date_in_ToString()
    {
        var submissionId = Guid.Parse("0a246000-0000-4000-8000-0000000000aa");
        var submission = AdapterHandle.MakeSubmission(Tenant, Number, new DateOnly(2026, 12, 4), Department, submissionId: submissionId, attemptNumber: 2);
        var query = AdapterHandle.MakeQuery(Tenant, Number, new DateOnly(2026, 12, 4), Department);

        foreach (var text in new[] { submission.ToString()!, query.ToString()! })
        {
            Assert.DoesNotContain(Number, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Department, text, StringComparison.Ordinal);
            Assert.DoesNotContain("2026-12-04", text, StringComparison.Ordinal);
            Assert.DoesNotContain("12/4/2026", text, StringComparison.Ordinal);
        }

        // 出すのは送信のID・試行の番号（と型の名前）だけ
        Assert.Contains(submissionId.ToString("D"), submission.ToString()!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2", submission.ToString()!, StringComparison.Ordinal);
    }

    private static object MakeOutcome(Type type)
    {
        var ctor = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance).OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p =>
        {
            var parameterType = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            return parameterType.Name switch
            {
                "ExternalVisitRef" => BillingReflection.Make(parameterType, VisitRef),
                "ReceiptErrorCode" => BillingReflection.Make(parameterType, "E99"),
                "UnknownCause" => Enum.GetValues(parameterType).GetValue(0)!,
                "ReceiptVisitFacts" => MakeOutcome(parameterType), // 照会の Found の事実（#428。billing-link-m3.md 5節）
                "ReceiptPhysicianCode" => BillingReflection.Make(parameterType, "D0001"),
                "ReceiptDepartmentCode" => BillingReflection.Make(parameterType, "01"),
                "TimeOnly" => new TimeOnly(9, 15, 0),
                "IReadOnlyList`1" => Array.CreateInstance(parameterType.GetGenericArguments()[0], 0), // 一覧の行（#428）
                _ => throw new Xunit.Sdk.XunitException($"{type.Name} の引数 {parameterType.Name} を試験が作れない（設計メモ 4.2 にない項目）。"),
            };
        }).ToArray();
        return ctor.Invoke(args);
    }

    private static List<Type> Derived(string baseName)
    {
        var baseType = BillingReflection.Find(baseName);
        return baseType.Assembly.GetTypes().Where(t => t != baseType && !t.IsAbstract && baseType.IsAssignableFrom(t)).ToList();
    }

    [Theory]
    [Trait("Req", "REQ-501-6")]
    [InlineData("ReceiptSubmitOutcome", "Accepted")]
    [InlineData("ReceiptSubmitOutcome", "AcceptedWithWarning")] // #430（billing-medical-data.md 6.5）
    [InlineData("ReceiptSubmitOutcome", "Rejected")]
    [InlineData("ReceiptSubmitOutcome", "AuthFailure")]
    [InlineData("ReceiptSubmitOutcome", "OtherTerminalInUse")]
    [InlineData("ReceiptSubmitOutcome", "NotDelivered")]
    [InlineData("ReceiptSubmitOutcome", "Unknown")]
    [InlineData("ReceiptInquiryOutcome", "Found")]
    [InlineData("ReceiptInquiryOutcome", "NotFound")]
    [InlineData("ReceiptInquiryOutcome", "Unknown")]
    [InlineData("ReceiptVisitListOutcome", "Listed")]
    [InlineData("ReceiptVisitListOutcome", "Unknown")]
    public void B15_REQ501_6_each_outcome_type_does_not_show_the_visit_reference_in_ToString_and_shows_its_classification(string baseName, string derivedName)
    {
        var type = Assert.Single(Derived(baseName), t => t.Name == derivedName);

        var text = MakeOutcome(type).ToString()!;

        Assert.DoesNotContain(VisitRef, text, StringComparison.Ordinal);
        Assert.Contains(derivedName, text, StringComparison.Ordinal); // 結果の分類
    }

    [Theory]
    [Trait("Req", "REQ-501-6")]
    [InlineData("ReceiptSubmitOutcome", "Accepted,AcceptedWithWarning,AuthFailure,NotDelivered,OtherTerminalInUse,Rejected,Unknown")]
    [InlineData("ReceiptInquiryOutcome", "Found,NotFound,Unknown")]
    public void B15_REQ501_6_the_outcome_types_found_by_reflection_equal_the_list_tested_above_so_a_new_one_cannot_be_forgotten(string baseName, string expected)
    {
        var names = string.Join(",", Derived(baseName).Select(t => t.Name).Order(StringComparer.Ordinal));

        Assert.Equal(expected, names);
    }
}

/// <summary>依存の向き（ADR-0016、visit-flow.md 4.1・11.1の共通）。</summary>
public sealed class Issue246BillingLinkDependencyTests
{
    private static readonly string[] AllowedOfBillingLink =
        ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.Modules.Patients", "Zero.Modules.Reception", "Zero.Modules.Records",
         "Zero.Modules.Orders"]; // Orders は #430（BL-4）の確定した処方の公開の読み（billing-medical-data.md 4.5。ModuleStructureTests の一覧と同じ）

    private static readonly string[] AllowedOfMock = ["Zero.Kernel", "Zero.Modules.BillingLink"];
    // ListVisitsAsync は #428（billing-link-m3.md 5節）。中途データの4つの口は #430（billing-medical-data.md 5節）。FindPatientAsync・DescribeTraits は #1636（orca-adapter.md 4.1・4.5）。
    private static readonly string[] AdapterMethods =
        ["CancelVisitAsync", "DeleteMedicalDataAsync", "DescribeTraits", "FindMedicalDataAsync", "FindPatientAsync", "FindSettlementsAsync", "FindVisitAsync", "ListVisitsAsync", "MarkAwaitingBillingAsync", "SubmitMedicalDataAsync", "SubmitVisitAsync"];

    private static IEnumerable<string> ReferencesOf(string assemblyName) =>
        Assembly.Load(assemblyName).GetReferencedAssemblies().Select(r => r.Name!).Where(n => n.StartsWith("Zero.", StringComparison.Ordinal));

    [Fact]
    [Trait("Req", "ADR-0016")]
    public void ADR0016_billing_link_depends_only_downward_and_nothing_below_it_knows_it()
    {
        Assert.All(ReferencesOf("Zero.Modules.BillingLink"), r => Assert.Contains(r, AllowedOfBillingLink));
        // 記録の確定は会計連携を呼ばない（Records は BillingLink を知らない。8節）。受付も知らない
        Assert.DoesNotContain("Zero.Modules.BillingLink", ReferencesOf("Zero.Modules.Records"));
        Assert.DoesNotContain("Zero.Modules.BillingLink", ReferencesOf("Zero.Modules.Reception"));
        Assert.DoesNotContain("Zero.ReceiptSystem.Mock", ReferencesOf("Zero.Modules.Records"));
    }

    [Fact]
    [Trait("Req", "ADR-0016")]
    public void ADR0016_the_mock_knows_only_the_kernel_and_the_billing_link_public_types_and_only_the_api_and_tests_know_the_mock()
    {
        Assert.All(ReferencesOf("Zero.ReceiptSystem.Mock"), r => Assert.Contains(r, AllowedOfMock));

        var knowingTheMock = Directory.EnumerateFiles(AppContext.BaseDirectory, "Zero.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n is not null && n != "Zero.Api" && n != "Zero.Api.Tests" && n != "Zero.ReceiptSystem.Mock")
            .Where(n => ReferencesOf(n!).Contains("Zero.ReceiptSystem.Mock"))
            .ToList();
        Assert.Empty(knowingTheMock); // 模擬の相手を参照するのは Zero.Api と試験だけ
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    public void REQ501_the_part_interface_and_its_inputs_are_public_types_of_billing_link_and_do_not_use_the_reception_visit_kind()
    {
        var adapter = BillingReflection.Find("IReceiptSystemAdapter");
        Assert.True(adapter.IsInterface);
        Assert.Equal(AdapterMethods, adapter.GetMethods().Select(m => m.Name).Order(StringComparer.Ordinal).ToArray());
        // 部品の口に Reception の VisitKind を出さない（模擬の相手が Reception の型を使わないため。4.2）
        var submission = BillingReflection.Find("ReceiptVisitSubmission");
        Assert.DoesNotContain(submission.GetConstructors().SelectMany(c => c.GetParameters()), p => p.ParameterType.Name == "VisitKind" && p.ParameterType.Namespace?.Contains("Reception", StringComparison.Ordinal) == true);
        Assert.Contains(submission.GetConstructors().SelectMany(c => c.GetParameters()), p => p.ParameterType.Name == "ReceiptVisitKind");
    }
}

/// <summary>B-21・B-14：部品と状態の取り出し口の登録、ログに本文を出さない。</summary>
public sealed class Issue246BillingLinkRegistrationAndLogTests : BillingLinkTestBase
{
    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        // ログを全カテゴリ・Trace まで集める（9節の試験）
        builder.ConfigureServices(services => services.Configure<LoggerFilterOptions>(o =>
        {
            o.MinLevel = LogLevel.Trace;
            o.Rules.Clear();
        }));
    }

    [Fact]
    [Trait("Req", "REQ-502-1")]
    public async Task B21_REQ502_1_the_encounter_billing_status_source_is_the_billing_link_one_and_the_placeholder_is_gone()
    {
        await using var scope = Services.CreateAsyncScope();
        var sourceType = typeof(Zero.Modules.Reception.IEncounterBillingStatusSource);

        var source = scope.ServiceProvider.GetRequiredService(sourceType);

        Assert.Contains("BillingLink", source.GetType().Assembly.GetName().Name!, StringComparison.Ordinal);
        Assert.DoesNotContain(typeof(Program).Assembly.GetTypes(), t => t.Name == "NothingSubmittedYet"); // 仮の実装を消す（4.1）
        var program = await File.ReadAllTextAsync(FindRepositoryFile("src/Zero.Api/Program.cs"), Ct);
        Assert.DoesNotContain("NothingSubmittedYet", program, StringComparison.Ordinal);
    }

    private static string FindRepositoryFile(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
        }

        throw new FileNotFoundException(relative);
    }

    [Fact]
    [Trait("Req", "REQ-501-6")]
    [Trait("Hazard", "HZ-106")]
    public async Task B14_REQ501_6_no_route_writes_the_external_number_the_other_sides_reference_the_record_text_or_a_reason_to_any_log_at_any_level()
    {
        var s = await SetUpReceptionAsync();
        var secrets = new List<string> { "ZQ7731X", "ZQ5555V" };
        var visits = new List<Visit>();

        // 普通の経路（受理）と、故障の値の経路（不明・拒否・届かない・部品の不具合・照会・送り直し）の全部
        var plain = await FinalizedVisitAsync(s, 1, "ZQ7731X");
        var plainState = await SubmitOkAsync(s.Clerk, plain);
        secrets.Add((string)plainState["externalVisitRef"]!);
        visits.Add(plain);

        foreach (var (person, external) in new[] { (2, "99001"), (3, "99002"), (4, "99006"), (5, "99003"), (6, "99004"), (7, "99005"), (8, "99008"), (9, "99007") })
        {
            var visit = await FinalizedVisitAsync(s, person, external);
            var state = await SubmitOkAsync(s.Clerk, visit);
            secrets.Add(external);
            if (Status(state) == "unknown")
            {
                state = await InquireOkAsync(s.Clerk, visit, SubmissionIdOf(state));
                if (Status(state) == "unknown") state = await InquireOkAsync(s.Clerk, visit, SubmissionIdOf(state));
            }

            if (Status(state) is "not_submitted" or "rejected") await ResendOkAsync(s.Clerk, visit, SubmissionIdOf(state));
            if (state["externalVisitRef"] is { } reference) secrets.Add((string)reference!);
            visits.Add(visit);
        }

        // 拒む経路：患者の対応がない、記録がない、同じ日・同じ診療科の2つ目、対応づけの衝突、形に合わない番号
        var unlinked = await FinalizedVisitAsync(s, 10, "ZQ5555V", link: false);
        Assert.Equal(HttpStatusCode.Conflict, (await SubmitAsync(s.Clerk, unlinked.EncounterId, unlinked.PatientId)).StatusCode);
        var second = await FinalizedVisitAsync(s, 1, "ZQ7731X", existingPatientId: plain.PatientId, existingZeroNumber: plain.ZeroNumber, sameDayReason: "架空の理由：検査結果の説明のため再度受付");
        Assert.Equal(HttpStatusCode.Conflict, (await SubmitAsync(s.Clerk, second.EncounterId, second.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await LinkReceiptAsync(s.Clerk, unlinked.PatientId, "ZQ7731X", unlinked.ZeroNumber)).StatusCode); // 番号が別の患者に使われている
        foreach (var bad in new[] { "ZQ7731X!", "ZQ7731X\n" })
        {
            var response = await LinkReceiptAsync(s.Clerk, unlinked.PatientId, bad, unlinked.ZeroNumber);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.DoesNotContain("ZQ7731X", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 応答の本文にも出ない
        }

        // 台帳・状態の読み出し
        foreach (var visit in visits) Assert.Equal(HttpStatusCode.OK, (await GetBillingAsync(s.Clerk, visit.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Clerk.GetAsync($"/api/patients/{plain.PatientId}/receipt-system-link")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Clerk.GetAsync(Enc)).StatusCode);

        Assert.True(Logs.Lines.Count > 0, "ログが集まっていない（試験の準備の誤り）");
        AssertNoWordInLogs([.. secrets]);
        // 記録の本文・理由は日本語なので、生の文字列で照らす（lessons #218 の(1)）
        foreach (var line in Logs.Lines)
        {
            Assert.DoesNotContain("咳が続く", line, StringComparison.Ordinal);
            Assert.DoesNotContain("胸部に雑音なし", line, StringComparison.Ordinal);
            Assert.DoesNotContain("検査結果の説明のため", line, StringComparison.Ordinal);
        }

        // 結果の分類だけが出ている：試行・送信のログがあるなら、ID と分類だけ。少なくとも、例外の呼び出しの跡（部品の文言）が出ていない
        Assert.DoesNotContain(Logs.Lines, l => l.Contains("QA246", StringComparison.Ordinal));
    }
}

/// <summary>起動時の部品の登録と、起動を止める分岐（B-23。visit-flow.md 7.4、billing-link.md 10.5）。</summary>
public sealed class Issue246BillingLinkStartupTests : IAsyncLifetime
{
    private readonly TestDatabase _database = new();

    public async ValueTask InitializeAsync()
    {
        await _database.CreateAsync();
        Assert.Null(Start("Testing", ("BillingLink:Adapter", "mock"))); // 移行を当てる（Development などの通常の起動は、移行の接続文字列を持たない）
    }

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    private sealed class Factory(TestDatabase db, string environment, IReadOnlyDictionary<string, string> settings) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("ConnectionStrings:Zero", db.ConnectionString);
            if (environment == "Testing")
            {
                builder.UseSetting("ConnectionStrings:ZeroMigration", db.OwnerConnectionString);
                builder.UseSetting("Database:MigrateOnStartup", "true");
            }
            else
            {
                builder.UseSetting("Database:MigrateOnStartup", "false"); // 通常の起動は ConnectionStrings:ZeroMigration を持たない（持つと起動が止まる）
            }

            builder.UseSetting("Zero:LoginSourceCleanup:Enabled", "false");
            foreach (var (key, value) in settings) builder.UseSetting(key, value);
        }

        /// <summary>起動する。止まれば例外の全部の文言（入れ子を含む）を返し、起動できれば null を返す。</summary>
        public string? TryStart()
        {
            try
            {
                using var client = CreateClient();
                return null;
            }
            catch (Exception ex)
            {
                var text = new System.Text.StringBuilder();
                for (var e = ex; e is not null; e = e.InnerException!) text.AppendLine(e.Message);
                return text.ToString();
            }
        }
    }

    private string? Start(string environment, params (string Key, string Value)[] settings)
    {
        using var factory = new Factory(_database, environment, settings.ToDictionary(x => x.Key, x => x.Value));
        return factory.TryStart();
    }

    [Fact]
    [Trait("Req", "REQ-501-7")]
    public void B23_the_app_starts_in_testing_with_the_mock_selected_and_a_sane_limit_even_though_no_receipt_system_is_reachable()
    {
        Assert.Null(Start("Testing", ("BillingLink:Adapter", "mock"), ("BillingLink:AdapterTimeout", "00:00:30"))); // 起動時に相手へつながない
        Assert.Null(Start("Testing", ("BillingLink:Adapter", "mock"))); // 上限は既定（30 秒）
    }

    [Fact]
    [Trait("Req", "REQ-501-7")]
    public void B23_the_development_and_local_compose_environments_may_use_the_mock()
    {
        Assert.Null(Start("Development", ("BillingLink:Adapter", "mock")));
        Assert.Null(Start("LocalCompose", ("BillingLink:Adapter", "mock")));
    }

    [Theory]
    [Trait("Req", "REQ-501-7")]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void B23_an_environment_other_than_development_testing_and_local_compose_stops_the_app_when_the_mock_is_selected(string environment)
    {
        // 実在の患者の会計が、どこにも届かないまま「受理」と出ることを防ぐ（visit-flow.md 7.4）。
        // 開発用DBの資格情報の確かめ（DevelopmentCredentialGuard）より先に、部品の登録の組み立てで止まる前提（止まった理由の文言まで照らす）
        var message = Start(environment, ("BillingLink:Adapter", "mock"));

        Assert.NotNull(message);
        Assert.Contains("BillingLink", message!, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-501-7")]
    public void B23_a_missing_or_empty_or_unknown_adapter_setting_stops_the_app_with_a_message_about_it()
    {
        foreach (var message in new[]
        {
            Start("Testing"), // 設定がない
            Start("Testing", ("BillingLink:Adapter", "")),
            Start("Testing", ("BillingLink:Adapter", "  ")),
            Start("Testing", ("BillingLink:Adapter", "orca")), // M2.5 は mock だけ
            Start("Testing", ("BillingLink:Adapter", "MOCK2")),
        })
        {
            Assert.NotNull(message);
            Assert.Contains("BillingLink:Adapter", message!, StringComparison.Ordinal);
        }
    }

    [Theory]
    [Trait("Req", "REQ-503-3")]
    [InlineData("00:00:00")]
    [InlineData("-00:00:05")]
    [InlineData("01:00:00")] // 1時間：範囲の外（上限 30 秒の仮の値。13節の2）
    [InlineData("abc")]
    [InlineData("")]
    public void B23_a_limit_outside_the_range_stops_the_app_with_a_message_about_the_limit(string value)
    {
        var message = Start("Testing", ("BillingLink:Adapter", "mock"), ("BillingLink:AdapterTimeout", value));

        Assert.NotNull(message);
        Assert.Contains("AdapterTimeout", message!, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-501-4")]
    public async Task B20_REQ501_4_the_startup_check_stops_the_app_when_the_app_role_is_given_update_on_a_ledger_table_and_starts_again_when_it_is_revoked()
    {
        foreach (var table in new[] { "billing_link.submission_attempt_result", "billing_link.submission", "billing_link.submission_attempt", "billing_link.patient_link", "billing_link.patient_link_current" })
        {
            foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
            {
                await RunAdminAsync($"GRANT {privilege} ON {table} TO zero_app");
                try
                {
                    var message = Start("Testing", ("BillingLink:Adapter", "mock"));
                    Assert.True(message is not null, $"{table} に {privilege} があるのに起動した");
                }
                finally
                {
                    await RunAdminAsync($"REVOKE {privilege} ON {table} FROM zero_app");
                }

                Assert.Null(Start("Testing", ("BillingLink:Adapter", "mock")));
            }
        }
    }

    private async Task RunAdminAsync(string sql)
    {
        Npgsql.NpgsqlConnection.ClearAllPools();
        await using var connection = new Npgsql.NpgsqlConnection(_database.AdminConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
