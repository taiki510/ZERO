using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.FhirApi.Interchange;
using Zero.Modules.Orders;
using static Zero.Api.Tests.Orders.MasterFiles;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// マスタのファイルの検証（#1668 の実装A、リスクA）の受入テスト。実装前の受入テスト（qa が実装より先に書いた）。
/// 設計メモ docs/specs/order-master-loading.md 4・5.1・5.2節、13.2節の MF-2・MF-3・MF-14（--check-master の分）・MF-15。DB は使わない（検証は DB につなぐ前に終わる）。
/// 「断ったときに DB の何も変わらない」は <see cref="Issue1668MasterLoadTests"/> が、ここと同じファイルの一覧で見る。推測した点は Issue1668MasterCommands.cs の L1〜L4。
/// </summary>
[Trait("Issue", "1668")]
[Trait("Status", "Pending")]
public sealed class Issue1668MasterFileRefusalTests
{
    public static TheoryData<string> FormCases => [.. MasterFileCases.Form.Keys];

    public static TheoryData<string> ContentCases => [.. MasterFileCases.Content.Keys];

    public static TheoryData<string> GoodCases => [.. MasterFileCases.Good.Keys];

    private static void AssertRefused(MasterRun run, BadMasterFile bad, string because)
    {
        run.AssertExit(1, because);
        Assert.True(run.Problems.Count > 0, $"{because}：「場所：符号」の行がない：\n{run.Text}");
        if (bad.Place is { } place)
            Assert.True(run.Problems.Any(p => p.Place.StartsWith(place, StringComparison.Ordinal) && (bad.Code is null || p.Code == bad.Code)),
                $"{because}：場所 {place}・符号 {bad.Code ?? "（問わない）"} の行がない：\n{run.Text}");
    }

    // ======================= MF-2：決まりを1つずつ破ったファイル =======================

    [Theory]
    [MemberData(nameof(FormCases))]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF2_a_file_that_breaks_one_rule_of_the_form_is_refused_with_its_place_by_check_and_by_load_before_the_database_is_used(string name)
    {
        var bad = MasterFileCases.Form[name];
        using var folder = new MasterFolder();
        var path = folder.Write("master.json", bad.Bytes);

        AssertRefused(await MasterCommand.CheckAsync(path), bad, $"{name}（--check-master）");
        AssertRefused(await MasterCommand.LoadWithoutDatabaseAsync(path), bad, $"{name}（--load-master）");
    }

    [Theory]
    [MemberData(nameof(ContentCases))]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF2_a_file_whose_units_strengths_or_names_contradict_is_refused_with_its_place_and_its_digest_is_still_shown(string name)
    {
        var bad = MasterFileCases.Content[name];
        using var folder = new MasterFolder();
        var path = folder.Write("master.json", bad.Bytes);

        var check = await MasterCommand.CheckAsync(path);
        AssertRefused(check, bad, $"{name}（--check-master）");
        // (a) は通り (b) に合わないファイルの要約値は出す（5.1節。前に受け付けた原本の照らしに使う）。(a) に入れてしまうと出なくなり、後で引っ越せなくなる（4.4節）
        foreach (var (kind, digest) in Digests(Encoding.UTF8.GetString(bad.Bytes)))
            Assert.True(check.Text.Contains(digest, StringComparison.Ordinal), $"{name}：{kind} の要約値が出ない（中身の検証の決まりが、形の検証に入っている）");

        AssertRefused(await MasterCommand.LoadWithoutDatabaseAsync(path), bad, $"{name}（--load-master）");
    }

    [Theory]
    [MemberData(nameof(GoodCases))]
    [Trait("Req", "REQ-402")]
    public async Task MF2_a_file_exactly_on_the_boundaries_is_accepted_and_its_digests_are_shown(string name)
    {
        var bytes = MasterFileCases.Good[name];
        using var folder = new MasterFolder();

        var run = (await MasterCommand.CheckAsync(folder.Write("master.json", bytes))).AssertExit(0, name);

        Assert.Empty(run.Problems);
        foreach (var digest in Digests(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')).Values) Assert.Contains(digest, run.Text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    public async Task MF2_a_file_of_exactly_32_mebibytes_is_read_and_one_byte_more_is_refused()
    {
        const int Limit = 32 * 1024 * 1024;
        var small = Bytes(SmallDrugs());
        var padded = Enumerable.Repeat((byte)' ', Limit + 1).ToArray();
        small.CopyTo(padded, 0); // JSON の後ろの空白
        using var folder = new MasterFolder();

        (await MasterCommand.CheckAsync(folder.Write("limit.json", padded[..Limit]))).AssertExit(0, "ちょうど 32 MiB");
        (await MasterCommand.CheckAsync(folder.Write("over.json", padded))).AssertExit(1, "32 MiB と1バイト");
    }

    [Theory]
    [InlineData("drugs")]
    [InlineData("usages")]
    [InlineData("diseases")]
    [InlineData("modifiers")]
    [InlineData("labTests")]
    [Trait("Req", "REQ-402")]
    public async Task MF2_fifty_thousand_items_of_a_kind_are_accepted_and_one_more_is_refused(string group)
    {
        // labTests の符号は ZL と4桁なので、1万件で尽きる。5万件の上限より先に符号の重なりで断られる（上限の外が断られることだけを見る）
        JsonObject FileOf(int count)
        {
            var file = group switch { "drugs" or "usages" => SmallDrugs(), "labTests" => SmallLabTests(), _ => SmallDiseases() };
            file[group] = new JsonArray([.. Enumerable.Range(0, count).Select(i => (JsonNode?)(group switch
            {
                "drugs" => Tablet($"K{i}", "架空の薬"),
                "usages" => Usage($"U{i}", "架空の用法", 1, "days", "morning"),
                "diseases" => Disease($"D{i}", "架空の病名"),
                "modifiers" => Modifier($"M{i}", "架空の語"),
                _ => LabTest($"ZL{i:D4}", "架空の検査"),
            }))]);
            return file;
        }

        using var folder = new MasterFolder();
        var accepted = group == "labTests" ? 10_000 : 50_000;
        (await MasterCommand.CheckAsync(folder.Write("limit.json", FileOf(accepted)))).AssertExit(0, $"{group} が {accepted} 件");
        (await MasterCommand.CheckAsync(folder.Write("over.json", FileOf(50_001)))).AssertExit(1, $"{group} が 50,001 件");
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    public async Task MF2_only_an_ordinary_file_is_read_links_folders_devices_and_missing_files_are_refused()
    {
        using var folder = new MasterFolder();
        var real = folder.Write("real.json", SmallDrugs());
        var link = Path.Combine(folder.Path, "link.json");
        File.CreateSymbolicLink(link, real);

        (await MasterCommand.CheckAsync(real)).AssertExit(0, "対照：ふつうのファイル");
        (await MasterCommand.CheckAsync(link)).AssertExit(1, "リンク");
        (await MasterCommand.LoadWithoutDatabaseAsync(link)).AssertExit(1, "リンク（--load-master）");
        (await MasterCommand.CheckAsync(folder.Path)).AssertExit(1, "フォルダ");
        (await MasterCommand.CheckAsync(Path.Combine(folder.Path, "none.json"))).AssertExit(1, "ないファイル");
        if (OperatingSystem.IsLinux()) (await MasterCommand.CheckAsync("/dev/zero").WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken)).AssertExit(1, "装置");
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    public async Task MF2_at_most_twenty_places_are_listed_and_the_number_of_the_rest_is_told()
    {
        var file = File_("2027.1.5", ("drugs", [.. Enumerable.Range(0, 27).Select(i => Tablet($"KY{i:D4}", "架空の薬", claimCode: "99"))]));
        using var folder = new MasterFolder();

        var run = (await MasterCommand.CheckAsync(folder.Write("master.json", file))).AssertExit(1);

        Assert.Equal(20, run.Problems.Count);
        Assert.Matches(@"(?<!\d)7\s*件", run.Text); // 27件のうちの残り
    }

    [Theory]
    [InlineData(MasterCommand.Check, "{file}", "extra")]
    [InlineData(MasterCommand.Check, "{file}", "--lsit")]
    [InlineData(MasterCommand.Check)]
    [InlineData(MasterCommand.Load, "kakuu-01")]
    [InlineData(MasterCommand.Load, "kakuu-01", "{file}", "--yes")]
    [InlineData(MasterCommand.Load, "{file}", "kakuu-01")]
    [InlineData(MasterCommand.Diff, "kakuu-01", "drug", Source)]
    [InlineData(MasterCommand.Diff, "kakuu-01", "drug", Source, "2027.1.5", "extra")]
    [InlineData(MasterCommand.Use, "kakuu-01", "drug", Source)]
    [InlineData(MasterCommand.Use, "kakuu-01", "drug", Source, "2027.1.5", "--yes")]
    [InlineData(MasterCommand.Use, "kakuu-01", "drugs", Source, "2027.1.5")]
    [Trait("Req", "REQ-402")]
    public async Task Unknown_missing_or_extra_arguments_are_refused_without_asking_anything(params string[] args)
    {
        // 5.1節：知らない引数・余った引数があれば、何もせずに断る。届かない DB を渡すので、DB につなごうとしても通らない
        using var folder = new MasterFolder();
        var path = folder.Write("master.json", SmallDrugs());
        var nowhere = new Dictionary<string, string?> { ["Zero"] = "Host=127.0.0.1;Port=1;Timeout=2", ["ZeroMigration"] = "Host=127.0.0.1;Port=1;Timeout=2" };

        var run = await MasterCommand.RunAsync(nowhere, new TypedLines("2027.1.5"), [.. args.Select(a => a == "{file}" ? path : a)]);

        run.AssertExit(1, string.Join(' ', args));
        Assert.Equal(0, run.Asked);
    }

    // ======================= MF-3：断った文に、ファイルの中の文字を出さない =======================

    private const string PatientName = "試験　花子";
    private const string PatientNumber = "K0099913";
    private const string PatientPhone = "000-0000-9913";

    public static TheoryData<string> Leaks => ["氏名を鍵にした JSON", "番号を鍵にした患者の一覧", "マスタの中の知らない項目が氏名", "マスタの中で重なった項目が氏名", "値のほうが氏名と番号", "壊れた JSON", "CSV", "BOM のない Shift_JIS の CSV"];

    private static byte[] LeakFile(string name)
    {
        static string Drug(string extra) => $$"""{"source":"架空の外部マスタ","version":"2027.1.5","publishedOn":"2027-01-01","drugs":[{{{extra}}}]}""";
        return name switch
        {
            "氏名を鍵にした JSON" => Encoding.UTF8.GetBytes($$$"""{"{{{PatientName}}}":{"{{{PatientNumber}}}":"{{{PatientPhone}}}"}}"""),
            "番号を鍵にした患者の一覧" => Encoding.UTF8.GetBytes($$"""[{"{{PatientNumber}}":"{{PatientName}}","phone":"{{PatientPhone}}"}]"""),
            "マスタの中の知らない項目が氏名" => Encoding.UTF8.GetBytes(Drug($"\"code\":\"KY0001\",\"{PatientName}\":\"{PatientNumber}\",\"{PatientPhone}\":1")),
            "マスタの中で重なった項目が氏名" => Encoding.UTF8.GetBytes(Drug($"\"{PatientName}\":\"{PatientNumber}\",\"{PatientName}\":\"{PatientPhone}\"")),
            "値のほうが氏名と番号" => Encoding.UTF8.GetBytes(Drug($"\"code\":\"{PatientName}\",\"name\":\"\",\"nameKana\":\"{PatientName}\\u0000\",\"route\":\"{PatientNumber}\",\"available\":\"{PatientPhone}\"")),
            "壊れた JSON" => Encoding.UTF8.GetBytes($$$"""{"{{{PatientName}}}":{"{{{PatientNumber}}}":{{{PatientPhone}}}"""),
            "CSV" => Encoding.UTF8.GetBytes($"番号,氏名,電話\n{PatientNumber},{PatientName},{PatientPhone}\n"),
            _ => [.. Encoding.ASCII.GetBytes($"{PatientNumber},"), 0x8E, 0x8E, 0x8C, 0xB1, .. Encoding.ASCII.GetBytes($",{PatientPhone}\n")],
        };
    }

    /// <summary>ファイルの中の文字も、例外の種類・スタックも、標準出力と標準エラーのどちらにも出ない。</summary>
    private static void AssertNothingOfTheFileIsShown(MasterRun run, string because)
    {
        foreach (var secret in new[] { PatientName, "試験", "花子", PatientNumber, PatientPhone })
        {
            Assert.False(run.Text.Contains(secret, StringComparison.Ordinal), $"{because}：ファイルの中の文字が出た");
            Assert.False(run.Text.Contains(JavaScriptEncoder.Default.Encode(secret), StringComparison.OrdinalIgnoreCase), $"{because}：ファイルの中の文字が \\u の形で出た");
        }

        foreach (var trace in new[] { "JsonException", "JsonReaderException", "IOException", "   at ", "Path: $", "BytePositionInLine" })
            Assert.False(run.Text.Contains(trace, StringComparison.Ordinal), $"{because}：例外の文かスタックが出た（{trace}）：\n{run.Text}");
    }

    [Theory]
    [MemberData(nameof(Leaks))]
    [Trait("Req", "NFR-033")]
    public async Task MF3_when_a_list_of_patients_is_given_by_mistake_neither_the_output_nor_the_errors_show_anything_written_in_it(string name)
    {
        using var folder = new MasterFolder();
        var path = folder.Write("master.json", LeakFile(name));

        var check = (await MasterCommand.CheckAsync(path)).AssertExit(1);
        var list = (await MasterCommand.CheckAsync(path, "--list")).AssertExit(1);
        var load = (await MasterCommand.LoadWithoutDatabaseAsync(path)).AssertExit(1);

        AssertNothingOfTheFileIsShown(check, $"{name}（--check-master）");
        AssertNothingOfTheFileIsShown(list, $"{name}（--check-master --list）");
        AssertNothingOfTheFileIsShown(load, $"{name}（--load-master）");
        Assert.True(check.Problems.Count > 0, "断った理由の符号が出ない");
        if (name.StartsWith("マスタの中の知らない", StringComparison.Ordinal))
            Assert.Contains(check.Problems, p => p is { Place: "drugs[0]", Code: "master.unknown_item" }); // 項目の名前は出さず、親の場所だけ（5.1節）
    }

    [Fact]
    [Trait("Req", "NFR-033")]
    public async Task MF3_a_file_that_cannot_be_opened_and_a_file_name_with_control_characters_are_told_without_a_stack_or_raw_control_characters()
    {
        using var folder = new MasterFolder();
        var closed = folder.Write("closed.json", LeakFile("CSV"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(closed, UnixFileMode.None);
        AssertNothingOfTheFileIsShown((await MasterCommand.CheckAsync(closed)).AssertExit(1), "開けないファイル");

        var odd = folder.Write("架空\u001b[2J\u202e.json", LeakFile("CSV"));
        var run = (await MasterCommand.CheckAsync(odd)).AssertExit(1);
        AssertNothingOfTheFileIsShown(run, "名前に制御文字のあるファイル");
        Assert.DoesNotContain("\u001b", run.Text, StringComparison.Ordinal); // OperatorText.Safe（5.1節）
        Assert.DoesNotContain("\u202e", run.Text, StringComparison.Ordinal);
    }

    // ======================= MF-14（--check-master の分）：中身の見せ方（5.2節） =======================

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF14_check_runs_in_production_without_any_connection_string_and_shows_the_source_version_digests_and_counts()
    {
        foreach (var file in new[] { Drugs, DrugsSecond, Diseases, LabTests })
        {
            var run = (await MasterCommand.RunAsync(new Dictionary<string, string?>(), new TypedLines(), [MasterCommand.Check, PathOf(file)], "Production")).AssertExit(0, file);
            var json = Json(file);
            Assert.Equal(0, run.Asked);
            Assert.Contains(Source, run.Text, StringComparison.Ordinal);
            Assert.Contains((string)json["version"]!, run.Text, StringComparison.Ordinal);
            Assert.Contains((string)json["publishedOn"]!, run.Text, StringComparison.Ordinal);
            foreach (var digest in Digests(Text(file)).Values) Assert.Contains(digest, run.Text, StringComparison.Ordinal);
            foreach (var group in Groups.Where(g => json[g] is not null))
                Assert.Matches($@"(?<!\d){json[group]!.AsArray().Count}\s*件", run.Text);
        }
    }

    private static readonly string[] Groups = ["drugs", "usages", "diseases", "modifiers", "labTests"];

    /// <summary>架空の薬60件。31番目だけ、含量の桁が1つ多い（名前は「50」で含量が 500）。</summary>
    private static JsonObject SixtyDrugs() => File_("2027.1.5", ("drugs",
        [.. Enumerable.Range(1, 60).Select(i => Tablet($"KZ{i:D4}", $"架空錠{(char)('あ' + i)} 50", i == 31 ? "500" : "50"))]));

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF14_check_shows_the_range_of_strengths_and_twenty_samples_from_the_first_to_the_last_and_list_shows_every_row()
    {
        using var folder = new MasterFolder();
        var path = folder.Write("master.json", SixtyDrugs());

        var run = (await MasterCommand.CheckAsync(path)).AssertExit(0);
        // 量のまとめ：含量の単位ごとの件数と、最も小さい・大きい含量。桁の誤り（500）が外れた値として見える
        var summary = run.Lines.Where(l => !l.Contains("KZ", StringComparison.Ordinal)).ToList(); // 薬の行でない行
        Assert.Contains(summary, l => l.Contains("mg", StringComparison.Ordinal) && Regex.IsMatch(l, @"(?<!\d)50(?!\d)") && Regex.IsMatch(l, @"(?<!\d)500(?!\d)"));
        Assert.Contains(summary, l => l.Contains("mg", StringComparison.Ordinal) && Regex.IsMatch(l, @"(?<!\d)60\s*件"));
        // 抜き取り：先頭と末尾を含む20件。薬の行に、名前・含量と単位が並ぶ（名前の数と合わない31番目は、知らせの側にも出る）
        var sampled = Enumerable.Range(1, 60).Where(i => run.Text.Contains($"KZ{i:D4}", StringComparison.Ordinal)).ToList();
        Assert.Contains(1, sampled);
        Assert.Contains(60, sampled);
        Assert.InRange(sampled.Count, 20, 21);
        var first = run.Lines[run.LineOf("KZ0001", "架空錠")];
        Assert.Matches(@"(?<!\d)50\s*mg", first);
        Assert.Contains("錠", first, StringComparison.Ordinal);

        var all = (await MasterCommand.CheckAsync(path, "--list")).AssertExit(0);
        for (var i = 1; i <= 60; i++) all.LineOf($"KZ{i:D4}", "架空錠", "mg");
    }

    [Theory]
    [InlineData("架空錠Q 250", "25", "mg", "mg", true)] // 含量の桁が違う
    [InlineData("架空錠Q 50mg", "5", "mg", "mg", true)] // 名前の側の桁が違う
    [InlineData("架空錠Q 250mg", "250", "ug", "μg", true)] // 数は同じで、単位だけが違う（申し送りの臨床安全 R1）
    [InlineData("架空錠Q 250", "250", "mg", "mg", false)]
    [InlineData("架空錠Q 2.5mg", "2.50", "mg", "mg", false)] // 末尾の0は比べない
    [InlineData("架空錠Q12 250mg（10錠）", "250", "mg", "mg", false)] // 名前の数のどれかが合えば知らせない
    [InlineData("架空錠Q", "250", "mg", "mg", false)] // 名前に数がない
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF14_a_drug_whose_name_does_not_match_its_strength_is_pointed_out_without_being_refused(string name, string amount, string unit, string label, bool pointedOut)
    {
        // 知らせの行は、抜き取り（20件）とは別に数える。合う薬を先頭と末尾に置き、対象を抜き取りに入らない位置に置く
        var drugs = Enumerable.Range(1, 60).Select(i => Tablet($"KZ{i:D4}", $"架空錠{(char)('あ' + i)} 50", "50")).ToArray();
        int[] sampledIndexes;
        using (var probe = new MasterFolder())
        {
            var before = (await MasterCommand.CheckAsync(probe.Write("probe.json", File_("2027.1.5", ("drugs", drugs))))).AssertExit(0);
            sampledIndexes = [.. Enumerable.Range(0, 60).Where(i => before.Text.Contains($"KZ{i + 1:D4}", StringComparison.Ordinal))];
        }

        var target = Enumerable.Range(0, 60).First(i => !sampledIndexes.Contains(i));
        drugs = [.. drugs.Select(d => d.DeepClone().AsObject())];
        drugs[target] = Tablet("KZ9999", name, amount, unit, label, 2);
        using var folder = new MasterFolder();

        var run = (await MasterCommand.CheckAsync(folder.Write("master.json", File_("2027.1.5", ("drugs", drugs))))).AssertExit(0);

        Assert.True(run.Text.Contains("KZ9999", StringComparison.Ordinal) == pointedOut, $"{name}（{amount} {label}）の知らせが違う：\n{run.Text}");
        if (pointedOut) Assert.Contains(amount, run.Lines[run.LineOf("KZ9999", name)], StringComparison.Ordinal);
    }

    // ======================= MF-15：(a) と (b) の分け方と、読む部品の構造 =======================

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-310")]
    public void MF15_when_a_later_ZERO_adds_a_unit_a_file_accepted_before_still_passes_the_form_and_only_the_content_check_refuses_it()
    {
        var file = Bytes(File_("2027.1.5", ("drugs", [Tablet("KY0001", "架空液剤A 250", "250", "mL", "ミリリットル")])));
        var before = new Dictionary<string, string> { ["tablet"] = "錠", ["mg"] = "mg" };
        var after = new Dictionary<string, string>(before) { ["mL"] = "mL" };

        Assert.Equal((true, 0), MasterReaderAdapter.Read(file, before)); // 「mL」が表にない間は受け付ける
        var (formAccepted, contentProblems) = MasterReaderAdapter.Read(file, after);
        Assert.True(formAccepted, "形の検証が、埋め込みの単位の表と照らしている（前に受け付けた原本が、後の版で引っ越せなくなる）");
        Assert.NotEqual(0, contentProblems);
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-310")]
    public void MF15_the_reader_takes_bytes_and_touches_neither_the_database_files_clock_nor_network_nor_the_embedded_catalog()
    {
        // 見ているのは、読む部品の型（入れ子の型・ラムダを含む）が直接使う型とメソッドだけ。呼んだ先の型の中は見ない
        var reader = typeof(OrdersModule).Assembly.GetType("Zero.Modules.Orders.OrderMasterFileReader");
        Assert.True(reader is not null, "読む部品 Zero.Modules.Orders.OrderMasterFileReader がない（5.1節。#1668 の実装前）");
        Assert.False(reader.IsPublic, "読む部品が公開されている（Orders の internal に置く）");

        var parts = typeof(OrdersModule).Assembly.GetTypes().Where(t => IsInside(t, reader)).ToList();
        var types = parts.SelectMany(IlReferenceScanner.AllReferences).ToHashSet();
        var methods = parts.SelectMany(t => IlReferenceScanner.BodyReferences(t).Methods).ToHashSet();
        Assert.Contains(types, t => t.Namespace == "System.Text.Json"); // 走査が空振りしていない

        string[] forbiddenNamespaces = ["Npgsql", "System.Data", "Microsoft.EntityFrameworkCore", "System.Net", "System.Diagnostics.Process", "Zero.Kernel.Data", "Microsoft.Extensions.Configuration"];
        Type[] forbidden = [typeof(File), typeof(FileInfo), typeof(FileStream), typeof(Directory), typeof(DirectoryInfo), typeof(StreamReader), typeof(Path), typeof(TimeProvider), typeof(Environment), typeof(System.Diagnostics.Stopwatch), typeof(OrderMasterCatalog)];
        Assert.DoesNotContain(types, t => forbiddenNamespaces.Any(n => IlReferenceScanner.IsInNamespace(t, n)));
        Assert.DoesNotContain(types, forbidden.Contains);
        Assert.DoesNotContain(methods, m => (m.DeclaringType == typeof(DateTime) || m.DeclaringType == typeof(DateTimeOffset)) && m.Name is "get_Now" or "get_UtcNow" or "get_Today");
    }

    private static bool IsInside(Type type, Type outer)
    {
        for (var t = (Type?)type; t is not null; t = t.DeclaringType)
            if (t == outer) return true;
        return false;
    }
}
