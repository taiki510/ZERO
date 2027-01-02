using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;
using static Zero.Api.Tests.Orders.MasterFiles;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 外のマスタの読み込み --load-master（#1668 の実装A、リスクA）の受入テスト。実装前の受入テスト（qa が実装より先に書いた）。
/// 設計メモ docs/specs/order-master-loading.md 6.1・6.3節・10節、13.2節の MF-1・MF-2（DB が変わらないこと）・MF-4・MF-7・MF-8・MF-14。推測した点は Issue1668MasterCommands.cs の L1〜L4。
/// </summary>
[Trait("Issue", "1668")]
[Trait("Status", "Pending")]
public sealed class Issue1668MasterLoadTests : Issue1668TestBase
{
    private const string ClinicName = "架空第一クリニック";

    // ======================= MF-1：空の医療機関に読み込んで、診療を始められる =======================

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Req", "NFR-033")]
    public async Task MF1_an_empty_clinic_loads_the_samples_every_row_equals_the_file_all_four_kinds_become_current_and_orders_can_be_finalized()
    {
        var s = await SetUpReceptionAsync();
        Assert.Empty(await ReleasesAsync(s.Tenant)); // 種まきを使っていない

        await LoadSamplesAsync(s.Tenant);

        foreach (var file in new[] { Drugs, Diseases, LabTests }) await AssertRowsMatchTheFileAsync(s.Tenant, Text(file), file);
        Assert.Equal(Kinds.ToDictionary(k => k, _ => $"{Source}|{FirstVersion}"), await CurrentAsync(s.Tenant));
        Assert.Equal(4, (await ReleasesAsync(s.Tenant)).Count);

        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var encounter = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        await PrescribeAsync(s, patient.Id, encounter);
        await AddDiseaseOkAsync(s, patient.Id, encounter);
        await OrderLabAsync(s, patient.Id, encounter);
        Assert.Equal(3, (await FinalizedWithMasterRowsAsync(s.Tenant)).Count); // 確定したものが、読み込んだ行を指している
    }

    [Theory]
    [InlineData("drugs", "drug", "usage")]
    [InlineData("usages", "usage", "drug")]
    [Trait("Req", "REQ-402")]
    public async Task MF1_a_file_with_only_drugs_or_only_usages_makes_only_that_release_and_the_other_kind_keeps_its_current_one(string group, string kind, string other)
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        var file = SmallDrugs();
        file.Remove(group == "drugs" ? "usages" : "drugs");

        await LoadJsonOkAsync(tenant, file);
        Assert.Equal([kind], (await CurrentAsync(tenant)).Keys); // 空の版を作らない（今の版になると選べなくなる。4.1節）
        Assert.Single(await ReleasesAsync(tenant));

        // もう一方が先にあれば、その今の版は変わらない
        var second = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        await LoadOkAsync(second, PathOf(Drugs));
        await LoadJsonOkAsync(second, file);
        Assert.Equal($"{Source}|{FirstVersion}", (await CurrentAsync(second))[other]);
        Assert.Single(await ReleasesAsync(second), r => r.StartsWith(other + "|", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    public async Task MF2_every_file_exactly_on_the_boundaries_can_really_be_stored_and_its_rows_equal_the_file()
    {
        // 検証を通ったファイルが、DB の制約で止まらない（版は消せないので、途中まで入ることも許さない）
        var number = 100;
        foreach (var (name, bytes) in MasterFileCases.Good)
        {
            var tenant = await CreateTenantAsync($"kakuu-{++number}", "架空の医院");
            var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            using var folder = new MasterFolder();
            (await LoadAsync(tenant, folder.Write("master.json", bytes), (string)JsonNode.Parse(text)!["version"]!)).AssertExit(0, name);
            await AssertRowsMatchTheFileAsync(tenant, text, name);
        }
    }

    // ======================= MF-2：悪いファイルでは、DB の何も変わらない =======================

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF2_none_of_the_refused_files_changes_any_table_even_when_the_version_is_typed()
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        var before = await EverythingAsync();
        var mismatch = await File.ReadAllBytesAsync(PathOf(ContentMismatch), Ct);
        using var folder = new MasterFolder();

        foreach (var (name, bytes) in MasterFileCases.Form.Concat(MasterFileCases.Content).Select(c => (c.Key, c.Value.Bytes)).Append(("中身の検証に合わない見本", mismatch)))
        {
            var run = (await LoadAsync(tenant, folder.Write("master.json", bytes), name == "中身の検証に合わない見本" ? "2027.1.9" : "2027.1.5")).AssertExit(1, name);
            Assert.True(run.Asked == 0, $"{name}：断るファイルで、打ち直しを求めた");
        }

        await AssertUnchangedSinceAsync(before, "断ったファイル");
    }

    // ======================= MF-14：最初の版は、中身を見せて打ち直してもらってから書く =======================

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF14_the_first_release_shows_the_clinic_the_contents_and_that_it_becomes_current_and_writes_nothing_until_the_version_is_typed()
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        var before = await EverythingAsync();

        foreach (var typed in new[] { "", "2027.1.2", "2027.1.1x", "yes", "kakuu-01" })
        {
            var run = (await LoadAsync(tenant, PathOf(Drugs), typed)).AssertExit(1, $"打ち直し「{typed}」");
            Assert.Equal(1, run.Asked);
        }

        (await RunAsync(new TypedLines(), MasterCommand.Load, tenant.Code, PathOf(Drugs))).AssertExit(1, "入力が終わった（パイプが空）");
        await AssertUnchangedSinceAsync(before, "打ち直しが違う");

        // 見せるのは、打ち直しを求める前：医療機関の表示名、今の版になること、量のまとめと抜き取り、要約値
        string shown = "";
        var output = new StringWriter();
        var input = new TypedLines((FirstVersion, () => { shown = output.ToString(); return Task.CompletedTask; }));
        var exit = await OperatorCommands.TryRunAsync([MasterCommand.Load, tenant.Code, PathOf(Drugs)], new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .Add(new Microsoft.Extensions.Configuration.Memory.MemoryConfigurationSource { InitialData = Connections().Select(c => new KeyValuePair<string, string?>("ConnectionStrings:" + c.Key, c.Value)) }).Build(),
            TestHostEnvironment.Testing, input, output, Ct);

        Assert.Equal(0, exit);
        Assert.Contains(ClinicName, shown, StringComparison.Ordinal);
        Assert.Contains("今の版", shown, StringComparison.Ordinal);
        Assert.Contains(FirstVersion, shown, StringComparison.Ordinal);
        foreach (var digest in Digests(Text(Drugs)).Values) Assert.Contains(digest, shown, StringComparison.Ordinal);
        foreach (var drug in Json(Drugs)["drugs"]!.AsArray()) Assert.Contains((string)drug!["name"]!, shown, StringComparison.Ordinal); // 20件までなので全部が抜き取りに入る
        foreach (var usage in Json(Drugs)["usages"]!.AsArray()) Assert.Contains((string)usage!["name"]!, shown, StringComparison.Ordinal);
        Assert.Matches(@"2\.5\s*mg", shown);
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF14_the_rows_written_are_the_bytes_that_were_shown_even_if_the_file_is_replaced_while_the_version_is_typed()
    {
        // 申し送り（セキュリティ R8・臨床安全 R5）：打ち直しを待った後にファイルを読み直さない
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        using var folder = new MasterFolder();
        var shown = Text(Drugs);
        var path = folder.Write("master.json", Encoding.UTF8.GetBytes(shown));
        var replaced = shown.Replace("\"amount\": \"50\"", "\"amount\": \"500\"", StringComparison.Ordinal);
        Assert.NotEqual(shown, replaced);

        var run = await RunAsync(new TypedLines((FirstVersion, () => File.WriteAllTextAsync(path, replaced, Ct))), MasterCommand.Load, tenant.Code, path);

        run.AssertExit(0);
        await AssertRowsMatchTheFileAsync(tenant, shown, "見せた中身");
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    public async Task MF14_when_another_terminal_makes_a_current_release_while_the_version_is_typed_nothing_of_this_file_is_written()
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        var drugsOnly = SmallDrugs();
        drugsOnly.Remove("usages");
        SortedDictionary<string, List<string>>? after = null;

        // 見せたのは「薬も用法も今の版になる」。待つ間に、別の端末が別の版の薬だけを今の版にした
        var run = await RunAsync(new TypedLines((FirstVersion, async () =>
        {
            await LoadJsonOkAsync(tenant, drugsOnly);
            after = await EverythingAsync();
        })), MasterCommand.Load, tenant.Code, PathOf(Drugs));

        run.AssertExit(1);
        Assert.Contains("もう一度流して", run.Text, StringComparison.Ordinal);
        Assert.NotNull(after);
        await AssertUnchangedSinceAsync(after, "見せたとおりにならない読み込み");
        Assert.Equal(["drug"], (await CurrentAsync(tenant)).Keys);
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    public async Task MF14_while_the_version_is_awaited_no_transaction_and_no_lock_is_held()
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        var (transactions, locks) = (-1L, -1L);

        var run = await RunAsync(new TypedLines((FirstVersion, async () =>
        {
            transactions = await CountAsync("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid() AND xact_start IS NOT NULL");
            locks = await CountAsync("SELECT count(*) FROM pg_locks WHERE database = (SELECT oid FROM pg_database WHERE datname = current_database()) AND pid <> pg_backend_pid()");
        })), MasterCommand.Load, tenant.Code, PathOf(Drugs));

        run.AssertExit(0);
        Assert.Equal((0L, 0L), (transactions, locks));
    }

    // ======================= MF-4：読み込み直し・同じ版で中身が違う・行の書き換え =======================

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-116")]
    public async Task MF4_loading_the_same_file_again_changes_nothing_adds_no_audit_and_asks_nothing()
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        await LoadSamplesAsync(tenant);
        var before = await EverythingAsync();

        foreach (var file in new[] { Drugs, Diseases, LabTests })
        {
            var run = (await LoadAsync(tenant, PathOf(file))).AssertExit(0, file);
            Assert.Contains("読み込み済みです", run.Text, StringComparison.Ordinal);
            Assert.Equal(0, run.Asked); // 入れる版がない（6.1節の2）
        }

        await AssertUnchangedSinceAsync(before, "読み込み直し");
    }

    public static TheoryData<string> Changes => ["含量", "単位の桁", "用法の回数", "カナ", "項目の順番", "公開日"];

    [Theory]
    [MemberData(nameof(Changes))]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-116")]
    public async Task MF4_a_file_with_the_same_source_and_version_but_different_contents_is_refused_and_nothing_changes(string change)
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        await LoadJsonOkAsync(tenant, SmallDrugs());
        var before = await EverythingAsync();
        var file = SmallDrugs();
        var drug = file["drugs"]![0]!;
        switch (change)
        {
            case "含量": drug["strength"]!["amount"] = "25"; break;
            case "単位の桁": drug["units"]![1]!["decimals"] = 2; break;
            case "用法の回数": (file["usages"]![0]!["timings"], file["usages"]![0]!["timesPerDay"]) = (new JsonArray(), 4); break;
            case "公開日": file["publishedOn"] = "2027-01-02"; break;
            case "カナ": drug["nameKana"] = "カクウノチガウクスリ"; break;
            default: (drug["strength"]!.AsObject()["amount"], drug["strength"]) = ("250", new JsonObject { ["unit"] = "mg", ["amount"] = "250" }); break; // 同じ中身でも、書き方が違えば要約値が違う（4.1節）
        }

        using var folder = new MasterFolder();
        var run = (await LoadAsync(tenant, folder.Write("master.json", file), "2027.1.5")).AssertExit(1, change);

        Assert.Contains("master-version-content-changed", run.Text, StringComparison.Ordinal);
        await AssertUnchangedSinceAsync(before, change);
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-116")]
    public async Task MF4_when_one_kind_of_the_file_is_loaded_and_the_other_has_different_contents_neither_is_written()
    {
        // 薬は入っておらず、用法だけが同じ版・違う中身。薬だけを入れて終わらない
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        var usagesOnly = SmallDrugs();
        usagesOnly.Remove("drugs");
        await LoadJsonOkAsync(tenant, usagesOnly);
        var before = await EverythingAsync();
        var file = SmallDrugs();
        file["usages"]![1]!["name"] = "頓用 眠れないとき";
        using var folder = new MasterFolder();

        (await LoadAsync(tenant, folder.Write("master.json", file), "2027.1.5")).AssertExit(1);
        await AssertUnchangedSinceAsync(before, "片方の版の中身が違う");

        // 対照：用法が同じなら、薬だけが入る
        await LoadJsonOkAsync(tenant, SmallDrugs());
        await AssertRowsMatchTheFileAsync(tenant, Encoding.UTF8.GetString(Bytes(SmallDrugs())));
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-116")]
    public async Task MF4_even_the_owner_cannot_update_or_delete_the_loaded_rows()
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        await LoadSamplesAsync(tenant);
        var before = await EverythingAsync();
        await using var owner = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await owner.OpenAsync(Ct);

        foreach (var table in new[] { "master_release", "drug", "drug_unit", "drug_total_unit", "usage", "disease_master", "disease_modifier_master", "lab_test" })
        {
            foreach (var statement in new[] { $"UPDATE orders.{table} SET tenant_id = tenant_id", $"DELETE FROM orders.{table}" })
            {
                await using var tx = await owner.BeginTransactionAsync(Ct);
                await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", owner, tx))
                {
                    set.Parameters.AddWithValue("t", tenant.Id.ToString());
                    await set.ExecuteNonQueryAsync(Ct);
                }

#pragma warning disable CA2100 // 表の名前は上の一覧だけ
                await using var command = new NpgsqlCommand(statement, owner, tx);
#pragma warning restore CA2100
                var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
                Assert.True(error.SqlState == OrdersModule.MasterImmutableSqlState, $"{statement}：{error.SqlState}");
            }
        }

        await AssertUnchangedSinceAsync(before, "所有者の書き換え");
    }

    // ======================= MF-5（読み込みの分）：今の版があれば、読み込んでも変わらない =======================

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF5_loading_a_second_release_does_not_change_the_current_one_and_tells_how_to_switch()
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        await LoadSamplesAsync(tenant);
        var current = await CurrentAsync(tenant);

        // 今の版にならない読み込みでも、打ち直しを求める（版は消せない。6.1節の2）
        var before = await EverythingAsync();
        (await LoadAsync(tenant, PathOf(DrugsSecond), FirstVersion)).AssertExit(1, "前の版の文字を打った");
        await AssertUnchangedSinceAsync(before, "打ち直しが違う");

        var run = await LoadOkAsync(tenant, PathOf(DrugsSecond), SecondVersion);

        Assert.Contains("まだ使っていません", run.Text, StringComparison.Ordinal);
        Assert.Contains(MasterCommand.Use, run.Text, StringComparison.Ordinal);
        Assert.Equal(current, await CurrentAsync(tenant));
        await AssertRowsMatchTheFileAsync(tenant, Text(DrugsSecond)); // 決まりが許す最も長い名前・補助の面の漢字も、そのまま入る
    }

    // ======================= MF-7：医療機関の分離 =======================

    [Fact]
    [Trait("Req", "NFR-015")]
    public async Task MF7_loading_into_one_clinic_leaves_every_row_of_another_clinic_as_it_was_and_each_clinic_can_have_its_own_contents_of_the_same_version()
    {
        var a = await CreateTenantAsync("kakuu-01", ClinicName);
        var c = await CreateTenantAsync("kakuu-03", "架空第三クリニック");
        var own = Json(Drugs);
        own["drugs"]![0]!["strength"]!["amount"] = "25";
        own["drugs"]![0]!["name"] = "架空経口血糖降下薬X錠 25";
        await LoadJsonOkAsync(c, own); // C は、同じ出典・版で中身の違うマスタを先に持っている
        var before = Of(await EverythingAsync(), c.Id);
        Assert.NotEmpty(before["orders.drug"]);

        await LoadSamplesAsync(a); // C の版と照らして断らない
        await LoadOkAsync(a, PathOf(DrugsSecond), SecondVersion);

        AssertSame(before, Of(await EverythingAsync(), c.Id), "A への読み込み");
        await AssertRowsMatchTheFileAsync(a, Text(Drugs));
        await AssertRowsMatchTheFileAsync(c, own.ToJsonString());
    }

    private static void AssertSame(SortedDictionary<string, List<string>> before, SortedDictionary<string, List<string>> after, string because) =>
        TenantExport.Issue1634ImportRetryTestBase.AssertNothingChanged(before, after, because);

    [Fact]
    [Trait("Req", "NFR-015")]
    public async Task MF7_an_unknown_or_inactive_clinic_is_refused_before_anything_is_asked()
    {
        var a = await CreateTenantAsync("kakuu-01", ClinicName);
        await LoadOkAsync(a, PathOf(Drugs));
        Assert.Equal(0, (await RunAsync(new TypedLines(), "--deactivate-tenant", a.Code)).Exit);
        await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var before = await EverythingAsync();

        foreach (var code in new[] { a.Code, "kakuu-99", "" })
        {
            foreach (var args in new[] { new[] { MasterCommand.Load, code, PathOf(Diseases) }, [MasterCommand.Use, code, "drug", Source, FirstVersion], [MasterCommand.Diff, code, "drug", Source, FirstVersion] })
            {
                var run = (await RunAsync(new TypedLines(FirstVersion), args)).AssertExit(1, string.Join(' ', args));
                Assert.Equal(0, run.Asked);
            }
        }

        await AssertUnchangedSinceAsync(before, "使えない医療機関");
    }

    [Fact]
    [Trait("Req", "NFR-015")]
    public async Task MF7_the_application_connection_can_read_but_not_write_the_loaded_masters()
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        await LoadSamplesAsync(tenant);
        var before = await EverythingAsync();
        await using var app = new NpgsqlConnection(Root.Database.ConnectionString);
        await app.OpenAsync(Ct);

        foreach (var statement in new[]
                 {
                     "INSERT INTO orders.master_release SELECT * FROM orders.master_release", "UPDATE orders.drug SET available = false", "DELETE FROM orders.usage",
                     "UPDATE orders.master_current SET release_id = release_id", "INSERT INTO orders.lab_test SELECT * FROM orders.lab_test", "DELETE FROM orders.master_current",
                 })
        {
            await using var tx = await app.BeginTransactionAsync(Ct);
#pragma warning disable CA2100 // 上の一覧の文だけ
            await using var command = new NpgsqlCommand($"SET LOCAL ROLE zero_app; {statement}", app, tx);
#pragma warning restore CA2100
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.True(error.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{statement}：{error.SqlState}");
        }

        await AssertUnchangedSinceAsync(before, "アプリの接続");
    }

    // ======================= MF-8：途中の失敗・同時・コミットの前後で切れる =======================

    [Theory]
    [InlineData("orders.drug", "NEW.code = 'KX0201'")]
    [InlineData("orders.drug_unit", "NEW.drug_code = 'KX0901'")]
    [InlineData("orders.drug_total_unit", "NEW.unit_code = 'tube'")]
    [InlineData("orders.usage", "NEW.code = 'KU0900'")]
    [InlineData("orders.master_release", "NEW.kind = 'usage'")]
    [InlineData("orders.master_current", "NEW.kind = 'usage'")]
    [InlineData("audit.audit_entry", "true")]
    [Trait("Req", "NFR-043")]
    public async Task MF8_a_failure_at_any_row_leaves_nothing_behind_and_the_same_command_loads_it_once_afterwards(string table, string when)
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        var before = await EverythingAsync();
        await BreakAsync(table, when);

        var failed = await LoadAsync(tenant, PathOf(Drugs));

        failed.AssertExit(1, $"{table} で失敗");
        AssertNoExceptionText(failed);
        await AssertUnchangedSinceAsync(before, $"{table} で失敗");
        await RepairAsync();
        await LoadOkAsync(tenant, PathOf(Drugs));
        await AssertLoadedOnceAsync(tenant);
    }

    /// <summary>見本の薬と用法が、今の版として1回分だけ入っている（版・行・監査）。</summary>
    private async Task AssertLoadedOnceAsync(TestTenant tenant)
    {
        Assert.Equal(["drug", "usage"], (await CurrentAsync(tenant)).Keys);
        Assert.Equal(2, (await ReleasesAsync(tenant)).Count);
        await AssertRowsMatchTheFileAsync(tenant, Text(Drugs));
        var (drug, usage) = (await ReleaseIdAsync(tenant, "drug", FirstVersion), await ReleaseIdAsync(tenant, "usage", FirstVersion));
        Assert.Equal(new[] { Audited("master_load", drug), Audited("master_load", usage), Audited("master_switch", drug), Audited("master_switch", usage) }.Order(StringComparer.Ordinal),
            (await MasterAuditAsync(tenant)).Order(StringComparer.Ordinal));
        await AssertEveryKindWithAReleaseHasACurrentOneAsync("読み込みの後");
    }

    [Fact]
    [Trait("Req", "NFR-043")]
    public async Task MF8_two_operators_loading_the_same_file_at_the_same_time_store_it_once()
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        var (first, second) = (new TaskCompletionSource(), new TaskCompletionSource());
        Task<MasterRun> Load(TaskCompletionSource mine, TaskCompletionSource other) => Task.Run(() => RunAsync(new TypedLines((FirstVersion, async () =>
        {
            mine.TrySetResult();
            await other.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct); // 2人とも中身を見終えてから、同時に書く
        })), MasterCommand.Load, tenant.Code, PathOf(Drugs)), Ct);

        var runs = await Task.WhenAll(Load(first, second), Load(second, first));

        Assert.Equal([0, 1], runs.Select(r => r.Exit).Order());
        var loser = runs.Single(r => r.Exit == 1);
        Assert.Contains("もう一度流して", loser.Text, StringComparison.Ordinal);
        AssertNoExceptionText(loser);
        await AssertLoadedOnceAsync(tenant);
        Assert.Contains("読み込み済みです", (await LoadOkAsync(tenant, PathOf(Drugs))).Text, StringComparison.Ordinal);
        await AssertLoadedOnceAsync(tenant);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "NFR-043")]
    public async Task MF8_when_the_connection_is_cut_around_the_commit_the_result_is_unknown_and_running_it_again_leaves_exactly_one_copy(bool committed)
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        var before = await EverythingAsync();
        var run = await RunThroughACutAsync(committed, FirstVersion, MasterCommand.Load, tenant.Code, PathOf(Drugs));

        run.AssertExit(2, "コミットの結果が分からない");
        Assert.Contains("もう一度流", run.Text, StringComparison.Ordinal);
        AssertNoExceptionText(run);
        if (committed) await EventuallyAsync(async () => (await ReleasesAsync(tenant)).Count == 2, "コミットが届いた読み込み");
        else await AssertUnchangedSinceAsync(before, "コミットが届いていない読み込み");

        var again = await LoadOkAsync(tenant, PathOf(Drugs));
        Assert.Equal(committed, again.Text.Contains("読み込み済みです", StringComparison.Ordinal));
        await AssertLoadedOnceAsync(tenant);
    }

    private async Task<MasterRun> RunThroughACutAsync(bool committed, string typed, params string[] args)
    {
        var real = new NpgsqlConnectionStringBuilder(Root.Database.OwnerConnectionString);
        await using var proxy = new CommitCuttingProxy(real.Host!, real.Port, committed);
        string Through(string text) => new NpgsqlConnectionStringBuilder(text) { Host = "127.0.0.1", Port = proxy.Port, SslMode = SslMode.Disable, Pooling = false }.ConnectionString;
        var connections = Connections().ToDictionary(c => c.Key, c => (string?)Through(c.Value!));
        var run = await MasterCommand.RunAsync(connections, new TypedLines((typed, () => { proxy.Arm(); return Task.CompletedTask; })), args);
        Assert.True(proxy.Cuts == 1, $"書き込みのコミットを1回だけ切るはずが {proxy.Cuts} 回：\n{run.Text}");
        return run;
    }

    private static async Task EventuallyAsync(Func<Task<bool>> condition, string what)
    {
        for (var i = 0; i < 600; i++)
        {
            if (await condition()) return;
            await Task.Delay(100, Ct);
        }

        Assert.Fail($"60秒待っても、{what}が見えない");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "NFR-043")]
    public async Task MF8_when_the_connection_is_cut_around_the_commit_of_a_switch_running_it_again_ends_with_one_record_of_the_switch(bool committed)
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        await LoadOkAsync(tenant, PathOf(Drugs));
        await LoadOkAsync(tenant, PathOf(DrugsSecond), SecondVersion);
        var before = await EverythingAsync();

        (await RunThroughACutAsync(committed, SecondVersion, MasterCommand.Use, tenant.Code, "drug", Source, SecondVersion)).AssertExit(2);

        if (committed) await EventuallyAsync(async () => (await CurrentAsync(tenant))["drug"].EndsWith(SecondVersion, StringComparison.Ordinal), "コミットが届いた切り替え");
        else await AssertUnchangedSinceAsync(before, "コミットが届いていない切り替え");
        await UseAsync(tenant, "drug", SecondVersion, new TypedLines(SecondVersion)); // 済んでいれば何もしない（終了コードは決まっていない）
        Assert.EndsWith(SecondVersion, (await CurrentAsync(tenant))["drug"], StringComparison.Ordinal);
        var audit = await MasterAuditAsync(tenant);
        Assert.Single(audit, Audited("master_switch", await ReleaseIdAsync(tenant, "drug", SecondVersion)));
        Assert.Single(audit, Audited("master_replaced", await ReleaseIdAsync(tenant, "drug", FirstVersion)));
    }

    // ======================= 監査（6.3節） =======================

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task MF8_each_loaded_release_is_audited_once_as_the_system_and_the_numbers_are_printed()
    {
        var tenant = await CreateTenantAsync("kakuu-01", ClinicName);
        var run = await LoadOkAsync(tenant, PathOf(Drugs));
        await AssertLoadedOnceAsync(tenant);
        foreach (var kind in new[] { "drug", "usage" })
        {
            var release = await ReleaseIdAsync(tenant, kind, FirstVersion);
            await Access.StaffOperator.AssertAuditedAsync(Root, tenant, "master_load", release, run.Output); // 連鎖の番号と日時が出る（6.3節）
            await Access.StaffOperator.AssertAuditedAsync(Root, tenant, "master_switch", release, run.Output);
        }

        // 今の版にならない読み込みは master_load だけ
        await LoadOkAsync(tenant, PathOf(DrugsSecond), SecondVersion);
        var added = (await MasterAuditAsync(tenant)).Skip(4).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { Audited("master_load", await ReleaseIdAsync(tenant, "drug", SecondVersion)), Audited("master_load", await ReleaseIdAsync(tenant, "usage", SecondVersion)) }.Order(StringComparer.Ordinal), added);
    }
}

/// <summary>
/// 開発の種まきが使う読み込み（LoadMasterAsync）の、今の動きが変わらないこと（#1668、設計メモ 6.1節の最後・6.3節）。今の main でも通る回帰試験。
/// </summary>
[Trait("Issue", "1668")]
public sealed class Issue1668DevelopmentSeedStaysTests : Issue1668TestBase
{
    [Fact]
    [Trait("Req", "REQ-402")]
    public async Task MF8_the_development_seed_writes_no_master_audit_and_still_makes_what_it_loads_current()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await OrdersModule.LoadMasterAsync(Root.Database.OwnerConnectionString, new TenantId(tenant.Id), Text(Drugs), Ct);
        await OrdersModule.LoadMasterAsync(Root.Database.OwnerConnectionString, new TenantId(tenant.Id), Text(DrugsSecond), Ct);
        Assert.Equal($"{Source}|{SecondVersion}", (await CurrentAsync(tenant))["drug"]); // 種まきの関数は、読み込んだ版を今の版にするまま
        await OrdersModule.SeedDevelopmentMastersAsync(Root.Database.OwnerConnectionString, new TenantId(tenant.Id), Ct);

        Assert.Equal(Kinds, (await CurrentAsync(tenant)).Keys);
        Assert.Empty(await MasterAuditAsync(tenant));
    }
}
