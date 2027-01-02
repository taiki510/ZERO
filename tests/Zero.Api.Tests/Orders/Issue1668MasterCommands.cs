using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Zero.Modules.Orders;

namespace Zero.Api.Tests.Orders;

// マスタをファイルから読み込む運用者のコマンド（#1668 の実装A、M4-07b、リスクA）の受入テストの共通部分。実装より先に、実装者とは別に書いた（qa）。
// 根拠：docs/specs/order-master-loading.md の 4〜6節・10節・13.2節（MF-1〜MF-8・MF-14・MF-15）、ADR-0071、#1668 のコメントの申し送り（臨床安全 R1・R3・R5、セキュリティ R8）。
// 運用者のコマンドの入口（OperatorCommands.TryRunAsync。今ある）と DB の表・HTTP の API だけを通して確かめる。まだない型は、MasterReaderAdapter と構造の試験だけが名指しする。
//
// 設計メモが決めていなくて置いた前提（違っていたら、試験と設計メモを一緒に直す。合わせ込みはこのファイルの中で済む）：
// L1 断る理由・案内・結果は、標準出力（TryRunAsync の output）か標準エラーのどちらかに出る。試験は両方を合わせて見る。
// L2 断るときの行は「<場所>：<符号>」（5.1節の例 drugs[12].units[0].decimals：master.out_of_range）で、1件を1行に出す。符号は「master」で始まる。
//    設計メモに名前がある符号（master.source_reserved・master.out_of_range・master.unknown_item・master-total-units-missing・master-version-content-changed）だけを値で照らす。
//    場所は「始まり」だけを照らす（必須の項目がないとき、親の場所を出すか項目の場所を出すかは決まっていないため）。
// L3 打ち直しは1行ずつ非同期に読む（今ある運用者のコマンドと同じ）。影響を受けるセットの数は、版の文字の次の行に打つ。
// L4 「前と後の値」は「<前> → <後>」の形（6.2節の例 含量 250 mg → 25 mg）で、符号と同じ行に出る。
// 架空のデータだけを使う。

/// <summary>見本のファイル（tests/fixtures/order-masters）と、その場で作るファイル。</summary>
internal static class MasterFiles
{
    public const string Source = "架空の外部マスタ";
    public const string FirstVersion = "2027.1.1";
    public const string SecondVersion = "2027.2.1";
    public const string Drugs = "drugs-usages-2027.1.1.json";
    public const string DrugsSecond = "drugs-usages-2027.2.1.json";
    public const string Diseases = "diseases-2027.1.1.json";
    public const string LabTests = "lab-tests-2027.1.1.json";
    public const string ContentMismatch = "drugs-content-mismatch-2027.1.9.json";

    /// <summary>書いたとおりの文字で出す（日本語を \u に直さない）。</summary>
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string PathOf(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures", "order-masters", name);
            if (File.Exists(candidate)) return candidate;
        }

        throw new Xunit.Sdk.XunitException($"tests/fixtures/order-masters/{name} が見つからない。");
    }

    public static string Text(string name) => File.ReadAllText(PathOf(name), Encoding.UTF8);

    public static JsonObject Json(string name) => JsonNode.Parse(Text(name))!.AsObject();

    public static byte[] Bytes(JsonNode json) => Encoding.UTF8.GetBytes(json.ToJsonString(Plain));

    /// <summary>ファイルの中の版の要約値（今ある計算。4.1節で変えないと決めている）。</summary>
    public static Dictionary<string, string> Digests(string json) =>
        OrdersModule.MasterReleasesOf(json).ToDictionary(r => r.Kind, r => r.Sha256, StringComparer.Ordinal);

    // ---- その場で作る小さなファイル ----

    public static JsonObject Unit(string code, string label, string substance, int decimals) =>
        new() { ["code"] = code, ["label"] = label, ["substance"] = substance, ["decimals"] = decimals };

    public static JsonObject TotalUnit(string code, string label, int decimals) => new() { ["code"] = code, ["label"] = label, ["decimals"] = decimals };

    /// <summary>内服の錠剤。amount が null なら含量なし。</summary>
    public static JsonObject Tablet(string code, string name, string? amount = null, string unit = "mg", string unitLabel = "mg", int decimals = 0, string? claimCode = "990200001", bool available = true)
    {
        var units = new JsonArray(Unit("tablet", "錠", "product", 1));
        if (amount is not null) units.Add(Unit(unit, unitLabel, "ingredient", decimals));
        var drug = new JsonObject { ["code"] = code };
        if (claimCode is not null) drug["claimCode"] = claimCode;
        drug["name"] = name;
        drug["nameKana"] = "カクウノクスリ";
        drug["productUnit"] = "tablet";
        drug["strength"] = amount is null ? null : new JsonObject { ["amount"] = amount, ["unit"] = unit };
        drug["route"] = "oral";
        drug["available"] = available;
        drug["units"] = units;
        return drug;
    }

    public static JsonObject Injection(string code, string name) => new()
    {
        ["code"] = code, ["claimCode"] = "990200002", ["name"] = name, ["nameKana"] = "カクウノチュウシャ", ["productUnit"] = "unit", ["strength"] = null, ["route"] = "injection", ["available"] = true,
        ["units"] = new JsonArray(Unit("unit", "単位", "product", 0)), ["totalUnits"] = new JsonArray(TotalUnit("kit", "キット", 0)),
    };

    public static JsonObject Usage(string code, string name, int? timesPerDay, string durationKind = "days", params string[] timings) => new()
    {
        ["code"] = code, ["name"] = name, ["timings"] = new JsonArray([.. timings.Select(t => (JsonNode?)JsonValue.Create(t))]), ["timesPerDay"] = timesPerDay, ["durationKind"] = durationKind, ["available"] = true,
    };

    public static JsonObject LabTest(string code, string name, string specimen = "blood", string? claimCode = "190200001", bool available = true)
    {
        var test = new JsonObject { ["code"] = code };
        if (claimCode is not null) test["claimCode"] = claimCode;
        test["name"] = name;
        test["nameKana"] = "カクウノケンサ";
        test["specimen"] = specimen;
        test["available"] = available;
        return test;
    }

    public static JsonObject Disease(string code, string name, string claimCode = "9200101") =>
        new() { ["code"] = code, ["claimCode"] = claimCode, ["name"] = name, ["nameKana"] = "カクウノビョウメイ", ["available"] = true };

    public static JsonObject Modifier(string code, string name, string position = "prefix", string claimCode = "9701") =>
        new() { ["code"] = code, ["claimCode"] = claimCode, ["name"] = name, ["nameKana"] = "カクウノシュウショクゴ", ["position"] = position, ["available"] = true };

    public static JsonObject File_(string version, params (string Group, JsonObject[] Items)[] groups)
    {
        var file = new JsonObject { ["source"] = Source, ["version"] = version, ["publishedOn"] = "2027-01-01" };
        foreach (var (group, items) in groups) file[group] = new JsonArray([.. items]);
        return file;
    }

    /// <summary>検証を通る小さなファイル（医薬品と用法）。誤ったファイルは、ここから1か所だけ変えて作る。</summary>
    public static JsonObject SmallDrugs(string version = "2027.1.5") => File_(version,
        ("drugs", [Tablet("KY0001", "架空小薬A錠 250", "250"), Injection("KY0002", "架空小注射B"), Tablet("KY0003", "架空小薬C錠")]),
        ("usages", [Usage("KV0001", "1日3回 毎食後", 3, "days", "morning", "noon", "evening"), Usage("KV0002", "頓用 痛いとき", null, "times")]));

    public static JsonObject SmallDiseases(string version = "2027.1.5") => File_(version,
        ("diseases", [Disease("KE0001", "架空病A"), Disease("KE0002", "架空病B", "9200102")]), ("modifiers", [Modifier("KN0001", "慢性"), Modifier("KN0002", "術後", "suffix", "9702")]));

    public static JsonObject SmallLabTests(string version = "2027.1.5") => File_(version,
        ("labTests", [LabTest("ZL6001", "架空検査A"), LabTest("ZL6002", "架空検査B", "urine", "190200002")]));
}

/// <summary>その試験の間だけのフォルダ。</summary>
internal sealed class MasterFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("zero-1668-").FullName;

    public string Write(string name, byte[] bytes)
    {
        var path = System.IO.Path.Combine(Path, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public string Write(string name, JsonNode json) => Write(name, MasterFiles.Bytes(json));

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

/// <summary>コマンドの結果。<see cref="Text"/> は標準出力と標準エラーを合わせたもの（L1）。</summary>
internal sealed record MasterRun(int Exit, string Output, string Error, int Asked)
{
    private static readonly Regex Problem = new(@"(?<place>[A-Za-z][A-Za-z0-9_.\[\]]*)?：(?<code>master[A-Za-z0-9_.\-]*)", RegexOptions.CultureInvariant);

    public string Text => Output + "\n" + Error;

    /// <summary>入力を求められた時点までに出ていた文字（標準出力と標準エラー。L1）。求められた順。終わった後の出力では、打ち直しの前に見せたかが分からないため。</summary>
    public IReadOnlyList<string> ShownWhenAsked { get; init; } = [];

    /// <summary>n 回目（0から）に入力を求められた時点の出力だけを、行で照らせる形で返す。</summary>
    public MasterRun AsShownWhenAsked(int n)
    {
        Assert.True(n < ShownWhenAsked.Count, $"入力を求められたのは {ShownWhenAsked.Count} 回だけ：\n{Text}");
        return this with { Output = ShownWhenAsked[n], Error = "" };
    }

    public string[] Lines => Text.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

    /// <summary>断った行の（場所, 符号）。場所のない行（ファイル全体の誤り）は空の文字（L2）。</summary>
    public IReadOnlyList<(string Place, string Code)> Problems =>
        [.. Lines.Select(l => Problem.Match(l)).Where(m => m.Success).Select(m => (m.Groups["place"].Value, m.Groups["code"].Value))];

    /// <summary>その文字をすべて含む行の、最初の位置。なければ失敗。</summary>
    public int LineOf(params string[] parts)
    {
        var index = Array.FindIndex(Lines, l => parts.All(p => l.Contains(p, StringComparison.Ordinal)));
        Assert.True(index >= 0, $"「{string.Join("」「", parts)}」を含む行がない：\n{Text}");
        return index;
    }

    public MasterRun AssertExit(int expected, string because = "")
    {
        Assert.True(Exit == expected, $"{because} 終了コード {expected} のはずが {Exit}：\n{Text}");
        return this;
    }
}

/// <summary>打ち直しの入力。行ごとに、読まれる直前に行うことを付けられる（確かめを待つ間に、ほかの人が操作した場面を作る）。読まれた行の数を数える。</summary>
internal sealed class TypedLines(params (string Line, Func<Task>? Before)[] lines) : TextReader
{
    private int _next;

    /// <summary>何も打たない。</summary>
    public TypedLines()
        : this(Array.Empty<(string, Func<Task>?)>())
    {
    }

    public TypedLines(params string[] lines)
        : this([.. lines.Select(l => (l, (Func<Task>?)null))])
    {
    }

    /// <summary>入力を求められた回数（用意した行が尽きた後も数える）。</summary>
    public int Asked { get; private set; }

    /// <summary>その時点の出力を返す関数。コマンドを呼ぶ所（<see cref="MasterCommand.RunAsync"/>）が入れる。</summary>
    public Func<string>? OutputNow { get; set; }

    /// <summary>入力を求められるたびの、その時点の出力。</summary>
    public List<string> ShownWhenAsked { get; } = [];

    public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        Asked++;
        if (OutputNow is not null) ShownWhenAsked.Add(OutputNow());
        if (_next >= lines.Length) return null;
        var (line, before) = lines[_next++];
        if (before is not null) await before();
        return line;
    }

    public override async Task<string?> ReadLineAsync() => await ReadLineAsync(CancellationToken.None);

    public override string? ReadLine() => throw new InvalidOperationException("この試験の入力は、非同期に読む（今ある運用者のコマンドと同じ。L3）。");
}

/// <summary>標準エラーを、同時に動くほかの試験と混ぜずに受け取る。受け取る人がいなければ元の標準エラーに流す。</summary>
internal sealed class CapturedError : TextWriter
{
    private static readonly AsyncLocal<StringWriter?> Current = new();
    private static readonly Lock Gate = new();
    private readonly TextWriter _inner;

    private CapturedError(TextWriter inner) => _inner = inner;

    public override Encoding Encoding => _inner.Encoding;

    /// <summary>この先の標準エラーを受け取る。ほかの試験が標準エラーを差し替えて戻した後でも効くように、毎回差し込みを確かめる。</summary>
    public static StringWriter Begin()
    {
        lock (Gate)
        {
            if (!ReferenceEquals(Console.Error, _installed))
            {
                Console.SetError(new CapturedError(_original ??= Console.Error));
                _installed = Console.Error;
            }
        }

        return Current.Value = new StringWriter();
    }

    public static void End() => Current.Value = null;

    private static TextWriter? _original;
    private static TextWriter? _installed;

    public override void Write(char value) => (Current.Value ?? _inner).Write(value);

    public override void Write(string? value) => (Current.Value ?? _inner).Write(value);

    public override void Write(char[] buffer, int index, int count) => (Current.Value ?? _inner).Write(buffer, index, count);
}

/// <summary>運用者のコマンドを呼ぶ関数。DB の要らない試験（--check-master）からも使う。</summary>
internal static class MasterCommand
{
    public const string Check = "--check-master";
    public const string Load = "--load-master";
    public const string Diff = "--diff-master";
    public const string Use = "--use-master";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<MasterRun> RunAsync(IReadOnlyDictionary<string, string?> connections, TypedLines input, string[] args, string environment = "Testing")
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(connections.Select(c => new KeyValuePair<string, string?>("ConnectionStrings:" + c.Key, c.Value))).Build();
        var output = new StringWriter();
        var error = CapturedError.Begin();
        input.OutputNow = () => output + "\n" + error;
        try
        {
            var exit = await OperatorCommands.TryRunAsync(args, configuration, new TestHostEnvironment(environment), input, output, Ct);
            Assert.True(exit.HasValue, $"運用者のコマンド {args[0]} が認識されない（通常の起動に回った。#1668 の実装前）");
            return new MasterRun(exit.Value, output.ToString(), error.ToString(), input.Asked) { ShownWhenAsked = input.ShownWhenAsked };
        }
        finally
        {
            CapturedError.End();
        }
    }

    /// <summary>検証だけ。接続文字列を1つも渡さない（5節：DB につながない）。</summary>
    public static Task<MasterRun> CheckAsync(string path, params string[] more) => RunAsync(new Dictionary<string, string?>(), new TypedLines(), [Check, path, .. more]);

    /// <summary>届かない DB の接続文字列で読み込む。検証は DB につなぐ前に、ファイルの最後まで行う（5.1節）ので、誤ったファイルなら場所と符号が出る。</summary>
    public static Task<MasterRun> LoadWithoutDatabaseAsync(string path)
    {
        const string Nowhere = "Host=127.0.0.1;Port=1;Database=none;Username=none;Timeout=2";
        return RunAsync(new Dictionary<string, string?> { ["Zero"] = Nowhere, ["ZeroMigration"] = Nowhere }, new TypedLines("2027.1.5"), [Load, "kakuu-01", path]);
    }
}

/// <summary>
/// 読む部品を直接呼ぶ所（MF-15：照らす単位の表を引数で受ける関数。設計メモに型と関数の名前がないので、ここだけを実装のPRで合わせ込む）。
/// </summary>
internal static class MasterReaderAdapter
{
    /// <summary>
    /// バイト列を、照らす単位の表（符号 → 表示名）を渡して読む。返すのは、(a) 形の検証を通ったかと、(b) 中身の検証に合わない所の数。
    /// </summary>
    public static (bool FormAccepted, int ContentProblems) Read(byte[] file, IReadOnlyDictionary<string, string> knownUnits)
    {
        var read = OrderMasterFileReader.Read(file, knownUnits);
        return (read.Form.Count == 0, read.ContentProblems.Count);
    }
}

/// <summary>
/// 試験のアプリ（運用者のコマンド）と DB の間に立ち、書き込みのコミットのところで接続を切る（MF-8：コミットの直前と直後に切る）。
/// 製品のコードに口を足さずに「結果が分からない」を起こす。<see cref="Arm"/> の後に、書き込みの文を流した接続の COMMIT だけを対象にする。
/// </summary>
internal sealed class CommitCuttingProxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _host;
    private readonly int _port;
    private readonly bool _serverReceivesCommit;
    private volatile bool _armed;

    public CommitCuttingProxy(string host, int port, bool serverReceivesCommit)
    {
        (_host, _port, _serverReceivesCommit) = (host, port, serverReceivesCommit);
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>接続を切った回数。</summary>
    public int Cuts { get; private set; }

    public void Arm() => _armed = true;

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = PumpAsync(client);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    private async Task PumpAsync(TcpClient client)
    {
        using var _ = client;
        using var server = new TcpClient();
        try
        {
            await server.ConnectAsync(_host, _port, _stop.Token);
            var (up, down) = (client.GetStream(), server.GetStream());
            var answers = down.CopyToAsync(up, _stop.Token);
            var buffer = new byte[65536];
            var (wrote, tail) = (false, "");
            int read;
            while ((read = await up.ReadAsync(buffer, _stop.Token)) > 0)
            {
                var chunk = tail + Encoding.Latin1.GetString(buffer, 0, read);
                wrote |= Regex.IsMatch(chunk, @"\b(INSERT\s+INTO|UPDATE)\s+orders\.", RegexOptions.IgnoreCase);
                if (_armed && wrote && Regex.IsMatch(chunk, @"\bCOMMIT\b", RegexOptions.IgnoreCase))
                {
                    _armed = false;
                    Cuts++;
                    client.Client.Shutdown(SocketShutdown.Both); // 返事を届けない
                    if (_serverReceivesCommit)
                    {
                        await down.WriteAsync(buffer.AsMemory(0, read), _stop.Token);
                        await down.FlushAsync(_stop.Token);
                        server.Client.Shutdown(SocketShutdown.Send);
                        await Task.Delay(TimeSpan.FromSeconds(1), _stop.Token); // サーバーがコミットを終えるまで、向こう側の接続を残す
                    }

                    return;
                }

                tail = chunk.Length > 64 ? chunk[^64..] : chunk;
                await down.WriteAsync(buffer.AsMemory(0, read), _stop.Token);
            }

            server.Client.Shutdown(SocketShutdown.Send);
            await answers;
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
    }
}
