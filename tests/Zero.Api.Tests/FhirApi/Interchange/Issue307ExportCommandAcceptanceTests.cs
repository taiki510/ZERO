using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.SyntheticData;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// #307 の受入試験：運用者の手順 --export-fhir（T-X1）。医療機関の分離、書き出し先の決まり、監査、標準出力・標準エラーに値を出さないこと、
/// 往復変換の読みの口に別の医療機関の患者IDを直接渡しても読めないこと。設計メモ docs/specs/fhir-interchange.md v0.3 の 4.4・6節・8節・10節。
/// 実装より先に qa が書いた。実装の PR で Status=Pending を外す。
/// 推測した点（PR 本文にも書いた）：
/// C1 summary.json の件数の項目名は設計メモが決めていないので、値（患者 4・Patient 7・DocumentReference 6 など）が数として現れることだけを見ない。
///    件数は Bundle のファイルの中身から数え、summary.json は Base と、受け手への注意の文（6節の3 の (1)〜(3)）の要点の語を含むことだけを見る。
/// C2 往復変換の読みの口の容器は、運用者の手順と同じ部品（AddZeroKernel・AddLogging・AddAuditModule・AddPatientsFhirInterchange・AddRecordsFhirInterchange）で試験が組み立てる。
/// 標準エラー（Console.Error）は、ほかの試験と共有の出力なので、この試験の値に固有の印（架空の氏名の断片）が現れないことだけを見る。
/// </summary>
[Trait("Issue", "307")]
public sealed class Issue307ExportCommandAcceptanceTests : Issue307InterchangeTestBase
{
    private const string OtherTenantMarker = "架空第二院の患者XQ5";

    [Fact]
    [Trait("Req", "T-X1")]
    public async Task AC_isolation_T_X1_export_contains_only_the_tenants_patients()
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync("kakuu-01", "架空第一クリニック"));
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var other = await RegisterOkAsync(b.Clerk, Body(OtherTenantMarker, "カクウ　ダイニ", "1980-04-02", "male", "1000001", "架空県第二市", "000-9999-0001"));
        var otherEncounter = await CreateOkAsync(b.Clerk, CreateBody(other.Id, b));
        var (otherRecord, _) = await FinalizedRecordAsync(b.Physician, otherEncounter, other.Id, OtherTenantMarker + "の所見");

        var folder = await ExportFhirOkAsync(a.S.Tenant);
        var files = Directory.EnumerateFiles(Path.Combine(folder, "bundles")).Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { a.P1.Id, a.P2.Id, a.P3.Id, a.P4.Id }.Select(id => Guid.Parse(id).ToString("D")).Order(StringComparer.Ordinal), files);

        var all = RawAll(folder);
        var texts = ExportTexts(folder); // 日本語が \uXXXX になっても、base64 になっても見える（セキュリティレビューの必須 S1）
        AssertFoundInExport(texts, SyntheticPatientCatalog.P1CorrectedName); // 対照：第一院の日本語の値は同じ集め方で見つかる
        AssertNowhereInExport(texts, OtherTenantMarker, "第二院の患者の氏名・記録の本文");
        Assert.DoesNotContain(other.Id, all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(otherRecord, all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(b.Tenant.Id.ToString("D"), all, StringComparison.OrdinalIgnoreCase); // 医療機関の ID も出さない（5.4）
        Assert.DoesNotContain(a.S.Tenant.Id.ToString("D"), all, StringComparison.OrdinalIgnoreCase);

        // 第二院を書き出すと、第二院の患者だけ
        var folderB = await ExportFhirOkAsync(b.Tenant);
        Assert.Equal([Guid.Parse(other.Id).ToString("D")], Directory.EnumerateFiles(Path.Combine(folderB, "bundles")).Select(Path.GetFileNameWithoutExtension));
        Assert.DoesNotContain(a.P1.Id, RawAll(folderB), StringComparison.OrdinalIgnoreCase);

        // summary.json と定義（6節の3）
        var summary = File.ReadAllText(Path.Combine(folder, "summary.json"));
        Assert.Contains(InterchangeReflection.Base, summary, StringComparison.Ordinal);
        Assert.Contains("versionId", summary, StringComparison.Ordinal);
        Assert.Contains("entered-in-error", summary, StringComparison.Ordinal);
        Assert.Contains("current", summary, StringComparison.Ordinal);
        Assert.Equal(2, Directory.EnumerateFiles(Path.Combine(folder, "definitions")).Count());
    }

    [Fact]
    [Trait("Req", "T-X1")]
    public async Task AC_isolation_T_X1_folder_and_files_are_owner_only()
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(a.S.Tenant);
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            Assert.Skip("権限の確かめは Unix の上だけ");
            return;
        }

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
    }

    [Fact]
    [Trait("Req", "T-X1")]
    public async Task AC_failure_T_X1_non_empty_destination_fails_and_writes_nothing()
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync());
        var destination = NewTemporaryParent().FullName;
        await File.WriteAllTextAsync(Path.Combine(destination, "already-here.txt"), "架空の既存ファイル", Ct);

        var (exit, _) = await RunExportFhirAsync(a.S.Tenant.Code, destination);
        Assert.NotEqual(0, exit);
        Assert.Equal(["already-here.txt"], Directory.EnumerateFileSystemEntries(destination).Select(Path.GetFileName));
        Assert.Equal(0, await CountExportAuditAsync(a.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "T-X1")]
    public async Task AC_failure_T_X1_unknown_tenant_code_fails_without_reading()
    {
        await SeedScenarioAsync(await SetUpReceptionAsync());
        var parent = NewTemporaryParent().FullName;
        var (exit, _) = await RunExportFhirAsync("kakuu-99", Path.Combine(parent, "out"));
        Assert.NotEqual(0, exit);
        Assert.Empty(Directory.EnumerateFileSystemEntries(parent));
    }

    [Fact]
    [Trait("Req", "T-X1")]
    public async Task AC_audit_T_X1_one_fhir_export_audit_row_is_recorded_as_system()
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync());
        await ExportFhirOkAsync(a.S.Tenant);
        var rows = await RowsAsync("SELECT actor_kind, outcome, target_type FROM audit.audit_entry WHERE tenant_id = @t AND action = 'fhir_export'", ("t", a.S.Tenant.Id));
        var row = Assert.Single(rows);
        Assert.Equal("system", S(row["actor_kind"]));
        Assert.Equal("succeeded", S(row["outcome"]));
        Assert.Equal("fhir_export", S(row["target_type"]));
    }

    /// <summary>
    /// 監査の行の対象の ID が、持ち出したフォルダの summary.json の書き出しID と同じ（6節の3・5。持ち出したフォルダと監査の行を突き合わせられる。
    /// セキュリティレビューの推奨 R1）。summary.json の項目名は設計メモが決めていないので（推測 C1）、文字列の値として現れることを見る。
    /// 2回書き出すと、書き出しID は別の値で、それぞれのフォルダに自分の ID だけが現れる。
    /// </summary>
    [Fact]
    [Trait("Req", "T-X1")]
    public async Task AC_audit_T_X1_audit_target_id_is_the_export_id_written_in_summary_json()
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync());
        var first = await ExportFhirOkAsync(a.S.Tenant);
        var second = await ExportFhirOkAsync(a.S.Tenant);
        var ids = (await RowsAsync("SELECT target_id FROM audit.audit_entry WHERE tenant_id = @t AND action = 'fhir_export' ORDER BY occurred_at, chain_seq", ("t", a.S.Tenant.Id)))
            .Select(r => S(r["target_id"])).ToList();
        Assert.Equal(2, ids.Count);
        Assert.NotEqual(ids[0], ids[1]);
        Assert.All(ids, id => Assert.False(string.IsNullOrEmpty(id)));
        var summaryFirst = SummaryStrings(first);
        var summarySecond = SummaryStrings(second);
        Assert.Contains(summaryFirst, v => string.Equals(v, ids[0], StringComparison.OrdinalIgnoreCase));
        Assert.Contains(summarySecond, v => string.Equals(v, ids[1], StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(summaryFirst, v => string.Equals(v, ids[1], StringComparison.OrdinalIgnoreCase));

        static List<string> SummaryStrings(string folder)
        {
            var values = new List<string>();
            void Walk(JsonNode? node)
            {
                switch (node)
                {
                    case JsonObject o: foreach (var (_, v) in o) Walk(v); break;
                    case JsonArray arr: foreach (var v in arr) Walk(v); break;
                    case JsonValue v when v.TryGetValue<string>(out var text): values.Add(text); break;
                }
            }

            Walk(JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "summary.json"))));
            return values;
        }
    }

    /// <summary>監査に残せないと、書き出し先も一時フォルダも残らない（記録のない持ち出しを作らない。6節の5、10節）。</summary>
    [Fact]
    [Trait("Req", "T-X1")]
    public async Task AC_failure_T_X1_when_audit_cannot_be_written_no_folder_remains()
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync());
        var parent = NewTemporaryParent().FullName;
        int exit;
        await using (await HoldAuditLockAsync(a.S.Tenant))
        {
            (exit, _) = await RunExportFhirAsync(a.S.Tenant.Code, Path.Combine(parent, "out"));
        }

        Assert.NotEqual(0, exit);
        Assert.Empty(Directory.EnumerateFileSystemEntries(parent)); // 書き出し先も、同じ親フォルダの一時フォルダも残らない
        Assert.Equal(0, await CountExportAuditAsync(a.S.Tenant.Id));
    }

    /// <summary>往復変換の読みの口に、別の医療機関の患者IDを直接渡しても読めない（行単位のセキュリティが口ごとに効く。4.4・10節）。</summary>
    [Fact]
    [Trait("Req", "T-X1")]
    public async Task AC_isolation_T_X1_read_ports_return_nothing_for_another_tenants_patient()
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync("kakuu-01", "架空第一クリニック"));
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var other = await RegisterOkAsync(b.Clerk, Body(OtherTenantMarker, "カクウ　ダイニ", "1980-04-02", "male", null, null, null));
        var otherEncounter = await CreateOkAsync(b.Clerk, CreateBody(other.Id, b));
        await FinalizedRecordAsync(b.Physician, otherEncounter, other.Id, OtherTenantMarker + "の所見");

        await using var services = BuildInterchangeServices();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(TenantId.From(a.S.Tenant.Id), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginReadOnlySnapshotAsync(Ct);
        var patients = scope.ServiceProvider.GetRequiredService(InterchangeReflection.PatientReadsType);
        var records = scope.ServiceProvider.GetRequiredService(InterchangeReflection.RecordReadsType);

        // 対照：自分の医療機関の患者は読める
        Assert.NotNull(await InvokeAsync(patients, "GetAsync", PatientId.From(Guid.Parse(a.P1.Id))));
        Assert.NotEmpty((IEnumerable)(await InvokeAsync(records, "ListForPatientAsync", PatientId.From(Guid.Parse(a.P1.Id))))!);
        var listed = ((IEnumerable)(await InvokeAsync(patients, "ListPatientIdsAsync", null, 100))!).Cast<object>().Select(x => x.ToString()).ToList();
        Assert.Equal(4, listed.Count);
        Assert.DoesNotContain(other.Id, listed);

        // 別の医療機関の患者
        Assert.Null(await InvokeAsync(patients, "GetAsync", PatientId.From(Guid.Parse(other.Id))));
        Assert.Empty((IEnumerable)(await InvokeAsync(records, "ListForPatientAsync", PatientId.From(Guid.Parse(other.Id))))!);
        await unitOfWork.RollbackAsync(Ct);
    }

    /// <summary>
    /// 書き出しのページ読み（ListPatientIdsAsync(after, limit)。4.4・6節の2）の境目（コードレビューの必須2）。
    /// limit を 1〜5 にして、after に前のページの最後の ID を渡しながら最後まで読む。場面の4人がちょうど1回ずつ、患者IDの順（DB の uuid の順＝小文字の "D" の書式の文字の順）に出て、
    /// 最後の ID の後は空、別の医療機関の患者は入らない。after を「以上」で比べる・最後のページが limit ちょうどで打ち切る・別の列で比べる、の誤りを落とす。
    /// 運用者の手順（--export-fhir）のページの大きさは設計メモにないので、手順のループの境目は、患者の数をページの大きさより多くしないと通らない（PR 本文の申し送り）。
    /// </summary>
    [Theory]
    [Trait("Req", "T-X1")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task AC_completeness_T_X1_paged_patient_listing_returns_every_patient_exactly_once_in_id_order_across_page_boundaries(int limit)
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync("kakuu-01", "架空第一クリニック"));
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var other = await RegisterOkAsync(b.Clerk, Body(OtherTenantMarker, "カクウ　ダイニ", "1980-04-02", "male", null, null, null));
        var expected = new[] { a.P1.Id, a.P2.Id, a.P3.Id, a.P4.Id }.Select(id => Guid.Parse(id).ToString("D")).Order(StringComparer.Ordinal).ToList();

        await using var services = BuildInterchangeServices();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(TenantId.From(a.S.Tenant.Id), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginReadOnlySnapshotAsync(Ct);
        var patients = scope.ServiceProvider.GetRequiredService(InterchangeReflection.PatientReadsType);

        var seen = new List<string>();
        object? after = null;
        var pages = 0;
        while (true)
        {
            var page = ((IEnumerable)(await InvokeAsync(patients, "ListPatientIdsAsync", after, limit))!).Cast<object>().ToList();
            Assert.True(page.Count <= limit, $"ページの大きさ {limit} を超えた（{page.Count} 件）");
            if (page.Count == 0) break;
            seen.AddRange(page.Select(x => Guid.Parse(x.ToString()!).ToString("D")));
            after = page[^1];
            Assert.True(++pages <= expected.Count + 1, "ページ読みが終わらない");
        }

        Assert.Equal(expected, seen); // ちょうど1回ずつ、患者IDの順
        Assert.Equal((expected.Count + limit - 1) / limit, pages);
        Assert.DoesNotContain(Guid.Parse(other.Id).ToString("D"), seen);

        // 最後の ID の後は空（after より「後」。以上でない）
        var last = ((IEnumerable)(await InvokeAsync(patients, "ListPatientIdsAsync", null, expected.Count))!).Cast<object>().Last();
        Assert.Empty((IEnumerable)(await InvokeAsync(patients, "ListPatientIdsAsync", last, limit))!);
        await unitOfWork.RollbackAsync(Ct);
    }

    /// <summary>
    /// 往復変換の読みの口を、医療機関を設定しないで呼ぶと、何も返さないか失敗する（全医療機関を読まない）。この口は権限を確かめないので、
    /// 医療機関が決まっていないときの扱いを口ごとに固定する（セキュリティレビューの推奨 R2）。どちらで止まるかは設計メモにないので、両方を受ける。
    /// </summary>
    [Fact]
    [Trait("Req", "T-X1")]
    public async Task AC_isolation_T_X1_read_ports_without_tenant_context_return_nothing_or_fail()
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync());
        var p1 = PatientId.From(Guid.Parse(a.P1.Id));

        await using var services = BuildInterchangeServices();
        foreach (var call in new Func<object, object, Task<bool>>[]
        {
            async (patients, _) => !((IEnumerable)(await InvokeAsync(patients, "ListPatientIdsAsync", null, 100))!).Cast<object>().Any(),
            async (patients, _) => await InvokeAsync(patients, "GetAsync", p1) is null,
            async (_, records) => !((IEnumerable)(await InvokeAsync(records, "ListForPatientAsync", p1))!).Cast<object>().Any(),
        })
        {
            await using var scope = services.CreateAsyncScope();
            bool returnedNothing;
            try
            {
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await unitOfWork.BeginReadOnlySnapshotAsync(Ct);
                var patients = scope.ServiceProvider.GetRequiredService(InterchangeReflection.PatientReadsType);
                var records = scope.ServiceProvider.GetRequiredService(InterchangeReflection.RecordReadsType);
                returnedNothing = await call(patients, records);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Npgsql.PostgresException or TargetInvocationException)
            {
                returnedNothing = true; // 失敗した（読まなかった）
            }

            Assert.True(returnedNothing, "医療機関を設定しない読みの口が、患者・記録を返した");
        }
    }

    internal ServiceProvider BuildInterchangeServices()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = Root.Database.ConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddLogging();
        services.AddAuditModule();
        foreach (var (port, name) in new[] { (InterchangeReflection.PatientReadsType, "AddPatientsFhirInterchange"), (InterchangeReflection.RecordReadsType, "AddRecordsFhirInterchange") })
        {
            var register = port.Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static)).Single(m => m.Name == name);
            register.Invoke(null, [services]);
        }

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    /// <summary>口のメソッドを呼ぶ。最後の引数の CancellationToken は試験のものを足す。</summary>
    internal static async Task<object?> InvokeAsync(object port, string method, params object?[] arguments)
    {
        var info = port.GetType().GetInterfaces().SelectMany(i => i.GetMethods()).Single(m => m.Name == method);
        var task = (Task)info.Invoke(port, [.. arguments, Ct])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task);
    }

    /// <summary>
    /// 「出力に現れない」を確かめる値の一覧（<see cref="PatientValues"/>）が空振りしていないこと：どの値も空でなく、場面で実際に登録されている
    /// （一覧の値が登録の値とずれると、漏れがあっても必ず通る。synthetic-patients.md 5.5節の T17）。
    /// </summary>
    [Fact]
    [Trait("Req", "#91-T17")]
    public async Task Issue91_T17_every_value_in_the_leak_check_list_is_registered_in_the_scenario()
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync());
        var rows = await RowsAsync("SELECT name, name_kana, address, phone FROM patients.demographics_version WHERE tenant_id = @t", ("t", a.S.Tenant.Id));
        var stored = rows.SelectMany(r => new[] { r["name"], r["name_kana"], r["address"], r["phone"] }).OfType<string>().ToHashSet(StringComparer.Ordinal);

        var patientValues = PatientValues.Where(v => v != VoidedBodyMarker && v != R1V1Subjective).ToList();
        Assert.NotEmpty(patientValues);
        foreach (var value in patientValues)
        {
            Assert.False(string.IsNullOrWhiteSpace(value));
            // 一覧の値は、保存・出力される形そのもの（語の間の空白は全角1つ、電話番号は区切りなし）で持つので、読み替えずにそのまま照らす。
            Assert.True(stored.Contains(value),
                "漏れを確かめる一覧の値が、場面で登録されていません（値は出しません）。");
        }
    }

    private async Task<long> CountExportAuditAsync(Guid tenantId) =>
        (await RowsAsync("SELECT count(*) AS n FROM audit.audit_entry WHERE tenant_id = @t AND action = 'fhir_export'", ("t", tenantId))).Single()["n"] is long n ? n : -1;

    /// <summary>
    /// 場面の患者の値（氏名・カナ・住所・電話）。「出力に現れない」を確かめる一覧なので、登録の値と同じ出どころ（落ちやすい形の一覧。
    /// <see cref="SyntheticPatientCatalog"/>）から取る（別に書くと、場面の値を変えたときに、この一覧が空振りして必ず通る。synthetic-patients.md 5.5節）。
    /// </summary>
    internal static readonly string[] PatientValues =
    [
        SyntheticPatientCatalog.P1Name, SyntheticPatientCatalog.P1Kana, SyntheticPatientCatalog.P1CorrectedName, SyntheticPatientCatalog.P1CorrectedKana,
        SyntheticPatientCatalog.P2NameStored, SyntheticPatientCatalog.P3Name, SyntheticPatientCatalog.P4Name, SyntheticPatientCatalog.P4Kana,
        SyntheticPatientCatalog.P1Address, SyntheticPatientCatalog.P1ContactAddress, SyntheticPatientCatalog.P4Address,
        StoredPhone(SyntheticPatientCatalog.P1ContactPhone), StoredPhone(SyntheticPatientCatalog.P1Phone), StoredPhone(SyntheticPatientCatalog.P4Phone),
        VoidedBodyMarker, R1V1Subjective,
    ];

    /// <summary>電話番号の保存・出力の形（区切りを除く）。</summary>
    private static string StoredPhone(string phone) => phone.Replace("-", string.Empty, StringComparison.Ordinal);
}

/// <summary>
/// 標準出力・標準エラー（Console）を差し替える T-X1 の試験。Console はプロセスに1つなので、並行に動く他の試験（DevelopmentCredentialGuardTests など）と
/// 差し替えを取り合うと、漏れが他の試験の書き先に入り、見逃して通る（コードレビューの推奨3）。並行させない集まりに入れる
/// （xUnit v3 では、並行させない集まりは他の試験と同時に動かない）。
/// </summary>
[CollectionDefinition(nameof(Issue307ConsoleCapture), DisableParallelization = true)]
public sealed class Issue307ConsoleCapture;

[Trait("Issue", "307")]
[Collection(nameof(Issue307ConsoleCapture))]
public sealed class Issue307ExportConsoleAcceptanceTests : Issue307InterchangeTestBase
{
    [Fact]
    [Trait("Req", "T-X1")]
    public async Task AC_privacy_T_X1_standard_output_and_error_do_not_contain_patient_values()
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync());
        var destination = Path.Combine(NewTemporaryParent().FullName, "out");
        var error = new StringWriter();
        var original = Console.Error;
        int exit;
        string output;
        Console.SetError(error);
        try
        {
            (exit, output) = await RunExportFhirAsync(a.S.Tenant.Code, destination);
        }
        finally
        {
            Console.SetError(original);
        }

        Assert.Equal(0, exit);
        foreach (var value in Issue307ExportCommandAcceptanceTests.PatientValues)
        {
            Assert.DoesNotContain(value, output, StringComparison.Ordinal);
            Assert.DoesNotContain(value, error.ToString(), StringComparison.Ordinal);
        }
    }

    /// <summary>読み直しをわざと失敗させても（値の型の検査の例外を含む）、問題の一覧・標準出力・標準エラーに架空の氏名・住所が現れない（8節の例外の扱い）。</summary>
    [Fact]
    [Trait("Req", "T-X1")]
    public async Task AC_privacy_T_X1_reader_failures_do_not_leak_values_to_problems_or_console()
    {
        var a = await SeedScenarioAsync(await SetUpReceptionAsync());
        var raw = RawBundle(await ExportFhirOkAsync(a.S.Tenant), a.P1.Id);
        var leakName = "架空漏洩印NM7";
        var leakAddress = "架空漏洩県AD3";
        var tampered = new[]
        {
            Tamper(raw, b => b["entry"]![0]!["resource"]!["address"]![0]!["postalCode"] = leakName),           // 郵便番号の形の誤り
            Tamper(raw, b => b["entry"]![0]!["resource"]!["birthDate"] = leakName),                            // Firely の厳しい読み方の例外
            Tamper(raw, b => b["entry"]![0]!["resource"]!["name"]![0]!["text"] = leakName + "\u0001"),          // 氏名の検査（制御文字）
            Tamper(raw, b => b["entry"]![0]!["resource"]!["address"]![0]!["text"] = leakAddress + new string('長', 300)), // 住所の長さ
        };

        var error = new StringWriter();
        var output = new StringWriter();
        var (originalError, originalOut) = (Console.Error, Console.Out);
        Console.SetError(error);
        Console.SetOut(output);
        try
        {
            foreach (var json in tampered)
            {
                var result = InterchangeReflection.Read(json);
                Assert.True(result.Rejected);
                Assert.DoesNotContain(result.Problems, p => p.Contains(leakName, StringComparison.Ordinal) || p.Contains(leakAddress, StringComparison.Ordinal));
            }
        }
        finally
        {
            Console.SetError(originalError);
            Console.SetOut(originalOut);
        }

        Assert.DoesNotContain(leakName, error.ToString() + output, StringComparison.Ordinal);
        Assert.DoesNotContain(leakAddress, error.ToString() + output, StringComparison.Ordinal);
    }

}
