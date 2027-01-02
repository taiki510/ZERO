using System.Data.Common;
using System.Globalization;
using Zero.Kernel.Data;
using Zero.Modules.Orders;
using Zero.Modules.Tenancy;

namespace Zero.Api;

/// <summary>
/// 運用者の手順：マスタ（医薬品・用法、病名・修飾語、検査）をファイルから入れ、今の版を切り替える（docs/specs/order-master-loading.md 5・6節、ADR-0071、#1668）。
/// <list type="bullet">
/// <item><c>--check-master &lt;ファイル&gt; [--list]</c>：検証だけ。DB につながない</item>
/// <item><c>--load-master &lt;医療機関コード&gt; &lt;ファイル&gt;</c>：検証し、中身を見せ、版の文字を打ち直させてから読み込む</item>
/// <item><c>--diff-master &lt;医療機関コード&gt; &lt;種類&gt; &lt;出典&gt; &lt;版&gt;</c>：今の版との違いを全部出す。何も変えない</item>
/// <item><c>--use-master &lt;医療機関コード&gt; &lt;種類&gt; &lt;出典&gt; &lt;版&gt;</c>：違いを見せ、版の文字（と、影響を受けるセットの数）を打ち直させてから切り替える</item>
/// </list>
/// 終了コードは、0＝済んだ、1＝断った（何も変えていない）、2＝コミットの結果が分からない（同じコマンドをもう一度流せばよい）。
/// 断る理由・案内・結果は、どれも <c>output</c> に出す。ファイルの中の文字は、検証を通る前には出さない（誤って患者の一覧を渡したときのため）。例外の文・種類・スタックも出さない。
/// </summary>
internal static class OrderMasterCommands
{
    public const string Check = "--check-master";
    public const string Load = "--load-master";
    public const string Diff = "--diff-master";
    public const string Use = "--use-master";

    private const int MaxFileBytes = 32 * 1024 * 1024;

    private static readonly string[] Names = [Check, Load, Diff, Use];

    private static readonly string[] Kinds = ["drug", "usage", "disease", "lab"];

    public static bool Matches(string[] args) => args.Any(a => Names.Contains(a, StringComparer.Ordinal));

    public static async Task<int> RunAsync(IConfiguration configuration, string[] args, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        // 知らない引数・余った引数・別の手順との混ざりがあれば、何もせずに断る（読み飛ばさない）。
        var run = args switch
        {
            [Check, var file] => CheckAsync(file, list: false, output, cancellationToken),
            [Check, var file, "--list"] => CheckAsync(file, list: true, output, cancellationToken),
            [Load, var code, var file] => LoadAsync(configuration, code, file, input, output, cancellationToken),
            [Diff, var code, var kind, var source, var version] when Kinds.Contains(kind, StringComparer.Ordinal) =>
                SwitchAsync(configuration, code, kind, source, version, diffOnly: true, input, output, cancellationToken),
            [Use, var code, var kind, var source, var version] when Kinds.Contains(kind, StringComparer.Ordinal) =>
                SwitchAsync(configuration, code, kind, source, version, diffOnly: false, input, output, cancellationToken),
            _ => null,
        };
        if (run is null)
        {
            await output.WriteLineAsync("引数の形が違います。何もしていません。使い方：");
            await output.WriteLineAsync($"  {Check} <ファイル> [--list]");
            await output.WriteLineAsync($"  {Load} <医療機関コード> <ファイル>");
            await output.WriteLineAsync($"  {Diff} <医療機関コード> <種類> <出典> <版>");
            await output.WriteLineAsync($"  {Use} <医療機関コード> <種類> <出典> <版>");
            await output.WriteLineAsync("  種類は drug（医薬品）・usage（用法）・disease（病名）・lab（検査）のどれか。");
            return 1;
        }

        try
        {
            return await run;
        }
        catch (OrderMasterRefusedException ex)
        {
            await output.WriteLineAsync(ex.Message);
            return 1;
        }
        catch (CommitOutcomeUnknownException)
        {
            await output.WriteLineAsync("最後の書き込みの途中で接続が切れ、入ったかどうかが分かりません。同じコマンドをもう一度流してください（入っていれば「読み込み済み」か「すでに今の版」と出ます）。");
            return 2;
        }
        catch (Exception ex) when (OrderMasterOperator.IsDatabaseFailure(ex))
        {
            await output.WriteLineAsync(SqlStateOf(ex) switch
            {
                "23505" or "55P03" or "40P01" or "40001" => "ほかの操作と重なりました。何も変えていません。もう一度流してください。",
                { } state => $"DB が処理を断りました（SQLSTATE {state}）。何も変えていません。",
                null => "DB につながらないか、途中で切れました。何も変えていません。接続を確かめてから、もう一度流してください。",
            });
            return 1;
        }
    }

    private static string? SqlStateOf(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is DbException { SqlState: { } state })
            {
                return state;
            }
        }

        return null;
    }

    // ======================= --check-master =======================

    private static async Task<int> CheckAsync(string path, bool list, TextWriter output, CancellationToken ct)
    {
        if (await ReadFileAsync(path, output, ct) is not { } file)
        {
            return 1;
        }

        await WriteAsync(output, OrderMasterView.Lines(file.Content, OrderMasterOperator.EmbeddedUnits, list));
        await output.WriteLineAsync("検証を通りました。まだ読み込んでいません。");
        return 0;
    }

    /// <summary>
    /// ファイルを1回だけ読み、検証する。通れば、版ごとの出典・版・公開日・要約値と件数を出して返す。通らなければ、場所と符号を出して null。
    /// この後はファイルを読み直さない：見せた中身と、書く中身は、ここで読んだ同じバイト列から作る（打ち直しを待つ間に差し替えられても入らない）。
    /// </summary>
    private static async Task<OrderMasterFile?> ReadFileAsync(string path, TextWriter output, CancellationToken ct)
    {
        await WriteAsync(output, [$"読んだファイル「{Path.GetFileName(path)}」"]);
        var (bytes, refused) = await ReadBytesAsync(path, ct);
        if (bytes is null)
        {
            await WriteProblemsAsync(output, [new OrderMasterProblem("", refused!)], 1);
            return null;
        }

        var file = OrderMasterFileReader.Read(bytes, OrderMasterOperator.EmbeddedUnits);
        if (file.Form.Count > 0)
        {
            await WriteProblemsAsync(output, file.Form.First, file.Form.Count);
            return null;
        }

        await WriteAsync(output, file.Releases.Select(r => $"{Describe(r.Kind)}：{Describe(r.Source, r.Version, r.PublishedOn, r.ContentSha256)}"));
        if (file.ContentProblems.Count > 0)
        {
            await WriteProblemsAsync(output, file.ContentProblems.First, file.ContentProblems.Count);
            return null;
        }

        await WriteAsync(output, OrderMasterView.Counts(file.Content));
        return file;
    }

    /// <summary>通常のファイルだけを、上限まで読む。読めなければ理由の符号。</summary>
    private static async Task<(byte[]? Bytes, string? Refused)> ReadBytesAsync(string path, CancellationToken ct)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists && !Directory.Exists(path))
            {
                return (null, "master.file_not_found");
            }

            if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.Directory) || info.Attributes.HasFlag(FileAttributes.Device))
            {
                return (null, "master.not_ordinary_file");
            }

            if (info.Length == 0)
            {
                return (null, "master.empty_or_not_ordinary_file"); // 装置・名前つきパイプも長さ0に見える。開くと止まることがあるので、開かない
            }

            if (info.Length > MaxFileBytes)
            {
                return (null, "master.file_too_large");
            }

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buffer = new byte[MaxFileBytes + 1]; // 読む間に大きくなっても、上限で気づく
            var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
            return read > MaxFileBytes ? (null, "master.file_too_large") : (buffer[..read], null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return (null, "master.file_unreadable");
        }
    }

    // ======================= --load-master =======================

    private static async Task<int> LoadAsync(IConfiguration configuration, string codeText, string path, TextReader input, TextWriter output, CancellationToken ct)
    {
        var code = CodeOf(codeText);
        if (await ReadFileAsync(path, output, ct) is not { } file)
        {
            await output.WriteLineAsync("読み込んでいません。");
            return 1;
        }

        var owner = OperatorCommands.Required(configuration, "ZeroMigration");
        var tenant = await TenantAsync(owner, code, output, ct);
        var steps = await OrderMasterOperator.PreviewLoadAsync(owner, tenant.Id, file, ct);
        await WriteAsync(output, steps.Select(s => $"- {Describe(s.Release.Kind)} 版 {s.Release.Version}：{Describe(s)}"));
        if (steps.Any(s => s.State == MasterLoadState.ContentChanged))
        {
            await output.WriteLineAsync("何も読み込んでいません。直したものを入れるときは、版を上げてください。");
            return 1;
        }

        if (steps.All(s => s.State == MasterLoadState.Loaded))
        {
            await output.WriteLineAsync("読み込み済みです。何も変えていません。");
            return 0;
        }

        await WriteAsync(output, OrderMasterView.Lines(file.Content, OrderMasterOperator.EmbeddedUnits, all: false));
        await output.WriteLineAsync("読み込んだ版は消せません。医療機関と中身を確かめたうえで、読み込んでよければ、版の文字をもう一度入力してください：");
        if (!await TypedAsync(input, file.Releases[0].Version, ct))
        {
            await output.WriteLineAsync("入力が版の文字と違います。何も変えていません。");
            return 1;
        }

        var receipts = await OrderMasterOperator.LoadAsync(owner, tenant.Id, file, steps, ct);
        foreach (var step in steps.Where(s => s.State == MasterLoadState.New))
        {
            var loaded = $"{Describe(step.Release.Kind)}：読み込みました。{Describe(step.Release.Source, step.Release.Version, step.Release.PublishedOn, step.Release.ContentSha256)}";
            await WriteAsync(output, step.BecomesCurrent
                ? [$"{loaded}。今の版にしました。"]
                : [$"{loaded}", $"  まだ使っていません。{Use} で切り替えてください：{Use} {code.Value} {step.Release.Kind} {Quote(step.Release.Source)} {Quote(step.Release.Version)}"]);
        }

        await WriteReceiptsAsync(output, receipts, steps.Sum(s => s.State != MasterLoadState.New ? 0 : s.BecomesCurrent ? 2 : 1));
        return 0;
    }

    private static string Describe(MasterLoadStep step) => step.State switch
    {
        MasterLoadState.Loaded => "読み込み済みです（同じ中身）。何もしません" + (step.Current is { } c && (c.Source, c.Version) != (step.Release.Source, step.Release.Version) ? $"。今の版は、出典 {c.Source}、版 {c.Version} です" : ""),
        MasterLoadState.ContentChanged => "master-version-content-changed（同じ出典・版で、中身の違うものが読み込んであります）",
        _ when step.Current is { } current => $"読み込みます。今の版（出典 {current.Source}、版 {current.Version}）は変えません",
        _ => "読み込んで、今の版にします（この種類のマスタはまだありません。読み込むとすぐに使われます）",
    };

    // ======================= --diff-master・--use-master =======================

    private static async Task<int> SwitchAsync(
        IConfiguration configuration, string codeText, string kind, string source, string version, bool diffOnly, TextReader input, TextWriter output, CancellationToken ct)
    {
        var code = CodeOf(codeText);
        var owner = OperatorCommands.Required(configuration, "ZeroMigration");
        var tenant = await TenantAsync(owner, code, output, ct);
        var preview = await OrderMasterOperator.PreviewSwitchAsync(owner, tenant.Id, kind, source, version, ct);
        if (preview.After is not { } after)
        {
            await WriteAsync(output, [$"その{Describe(kind)}の版は、この医療機関に読み込まれていません。先に {Load} で読み込んでください。何も変えていません。"]);
            return 1;
        }

        if (preview.Before is not { } before)
        {
            await output.WriteLineAsync("この種類には今の版がありません（版があれば今の版もあるはずです）。何も変えていません。DB の状態を確かめてください。");
            return 1;
        }

        await WriteAsync(output,
        [
            $"{Describe(kind)}の前の版（今の版）：{Describe(before)}",
            $"{Describe(kind)}の後の版：{Describe(after)}",
        ]);
        if (before.Id == after.Id)
        {
            await output.WriteLineAsync("すでに今の版です。何も変えていません。");
            return 0;
        }

        await WriteAsync(output, preview.Finalized.Select(f => $"前の版を指す、確定済みの{f.Name}（取消したものを除く。訂正の前の版も数える）：{f.Count.ToString(CultureInfo.InvariantCulture)} 件"));
        await WriteAsync(output, OrderMasterDiff.Lines(kind, preview.BeforeContent, preview.AfterContent, preview.Sets, OrderMasterOperator.EmbeddedUnits, all: diffOnly));
        if (diffOnly)
        {
            await output.WriteLineAsync("何も変えていません。");
            return 0;
        }

        await output.WriteLineAsync("");
        if (preview.Sets.Count > 0)
        {
            await output.WriteLineAsync("中身の変わる検査を指すセットがあります。先に、医療機関の管理者がセットを直すか止めてから切り替えてください（止めたセットは、ここに出なくなります）。");
        }

        await output.WriteLineAsync("切り替えると、次に出す処方・病名・検査の指示から後の版を使います。確定済みのものは変わりません。切り替えてよければ、後の版の文字をもう一度入力してください：");
        if (!await TypedAsync(input, after.Version, ct))
        {
            await output.WriteLineAsync("入力が後の版の文字と違います。何も変えていません。");
            return 1;
        }

        if (preview.Sets.Count > 0)
        {
            await output.WriteLineAsync("中身の変わる検査を指すセットの数を入力してください：");
            if (!await TypedAsync(input, preview.Sets.Count.ToString(CultureInfo.InvariantCulture), ct))
            {
                await output.WriteLineAsync("入力がセットの数と違います。何も変えていません。");
                return 1;
            }
        }

        var receipts = await OrderMasterOperator.SwitchAsync(owner, tenant.Id, preview, ct);
        await WriteAsync(output,
        [
            $"{Describe(kind)}の今の版を切り替えました。",
            $"  前：{Describe(before.Source, before.Version, before.PublishedOn, before.ContentSha256)}",
            $"  後：{Describe(after.Source, after.Version, after.PublishedOn, after.ContentSha256)}",
            $"  戻すとき：{Use} {code.Value} {kind} {Quote(before.Source)} {Quote(before.Version)}",
        ]);
        await WriteReceiptsAsync(output, receipts, 2);
        return 0;
    }

    // ======================= 共通 =======================

    private static TenantCode CodeOf(string text)
    {
        try
        {
            return TenantCode.Parse(text);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            throw new OrderMasterRefusedException("医療機関コードの形が違います。何もしていません。");
        }
    }

    /// <summary>有効な医療機関だけを受け、表示名を出す（コードの打ち間違いに、書く前に気づけるように）。</summary>
    private static async Task<TenancyModule.TenantInfo> TenantAsync(string owner, TenantCode code, TextWriter output, CancellationToken ct)
    {
        var tenant = await TenancyModule.FindTenantAsync(owner, code, ct);
        if (tenant is null)
        {
            throw new OrderMasterRefusedException("その医療機関コードの医療機関は見つかりません。何も変えていません。");
        }

        await WriteAsync(output, [$"医療機関：{tenant.DisplayName}（{code.Value}）"]);
        return tenant.IsActive ? tenant : throw new OrderMasterRefusedException("この医療機関は有効ではありません。何も変えていません。");
    }

    private static async Task<bool> TypedAsync(TextReader input, string expected, CancellationToken ct) =>
        string.Equals((await input.ReadLineAsync(ct))?.Trim(), expected, StringComparison.Ordinal);

    /// <summary>ファイルか DB から来た文字を含む行は、すべてここを通す（制御文字・向きを変える文字をそのまま端末に出さない）。</summary>
    private static async Task WriteAsync(TextWriter output, IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            await output.WriteLineAsync(OperatorText.Safe(line));
        }
    }

    private static async Task WriteProblemsAsync(TextWriter output, IReadOnlyList<OrderMasterProblem> problems, int count)
    {
        await output.WriteLineAsync("このファイルは読み込めません。次の所を直してください（場所：符号）。");
        foreach (var (place, code) in problems)
        {
            await output.WriteLineAsync($"- {(place.Length == 0 ? "（ファイル全体）" : place)}：{code}　{Explain(code)}");
        }

        if (count > problems.Count)
        {
            await output.WriteLineAsync($"  ほかに {(count - problems.Count).ToString(CultureInfo.InvariantCulture)} 件");
        }
    }

    private static async Task WriteReceiptsAsync(TextWriter output, IReadOnlyList<MasterAuditReceipt> receipts, int expected)
    {
        await output.WriteLineAsync("監査の記録（実行した人・端末と一緒に運用の記録に書いてください。order-master-loading.md 6.3節）：");
        foreach (var receipt in receipts)
        {
            await output.WriteLineAsync(
                $"- 連鎖 audit の番号 {receipt.Sequence.ToString(CultureInfo.InvariantCulture)}、日時 {receipt.OccurredAt.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture)}、{receipt.Action}（{OrderMasterView.KindName(receipt.Kind)}）");
        }

        if (receipts.Count < expected)
        {
            await output.WriteLineAsync("- 監査の番号を読めませんでした。書き込みは済んでいます。監査の記録の一覧で確かめてください。");
        }
    }

    private static string Describe(string kind) => $"{OrderMasterView.KindName(kind)}（{kind}）";

    private static string Describe(LoadedMasterRelease r) => $"{Describe(r.Source, r.Version, r.PublishedOn, r.ContentSha256)}、読み込んだ日時 {OperatorText.Time(r.LoadedAt)}";

    private static string Describe(string source, string version, DateOnly publishedOn, string sha256) =>
        $"出典 {source}、版 {version}、公開日 {publishedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}、要約値 {sha256}";

    /// <summary>そのまま貼れる形の引数（空白や記号を含む出典のため）。</summary>
    private static string Quote(string text) => $"'{text.Replace("'", "'\\''", StringComparison.Ordinal)}'";

    /// <summary>断る符号の説明。ファイルの中の文字は入れない。</summary>
    internal static string Explain(string code) => code switch
    {
        "master.file_not_found" => "ファイルがありません",
        "master.not_ordinary_file" => "通常のファイルではありません（リンク・フォルダ・装置は読みません）",
        "master.empty_or_not_ordinary_file" => "空のファイルか、通常のファイルではありません",
        "master.file_too_large" => "32 MiB を超えています",
        "master.file_unreadable" => "ファイルを開けないか、読めません",
        "master.not_utf8" => "文字の符号が UTF-8 ではありません",
        "master.not_json" => "JSON の形ではありません（注釈・末尾のカンマ・深すぎる入れ子も受けません）",
        "master.wrong_type" => "値の型が違います",
        "master.unknown_item" => "決まりにない項目があります",
        "master.duplicate_item" => "同じ項目が2つあります",
        "master.missing_item" => "必要な項目がありません",
        "master.wrong_group" => "drugs・usages、diseases と modifiers、labTests の、どれか1組だけを入れてください",
        "master.out_of_range" => "決まりの範囲の外です（数の大きさか、件数）",
        "master.source_reserved" => "ZERO で始まる出典は使えません（ZERO に入っているマスタのため）",
        "master.source_not_comparable" => "出典に、文字として使えない符号があります",
        "master.invalid_text" => "保存できない文字があります",
        "master.invalid_length" => "文字の数が決まりの外です",
        "master.invalid_code" => "符号の形が違います",
        "master.duplicate_code" => "同じ符号が前にもあります",
        "master.invalid_date" => "日付は YYYY-MM-DD の実在の日（1900〜2100年）で書いてください",
        "master.invalid_value" => "決まりにない値です",
        "master.invalid_amount" => "含量は、0より大きく1億以下、小数4桁までの10進の数を文字列で書いてください",
        "master.invalid_claim_code" => "請求用コードの桁か形が違います",
        "master.times_mismatch" => "1日の回数が、時点の数と違います",
        "master.unseen_character" => "画面に出ない文字か、文字化けの跡があります",
        "master.surrounding_space" => "前か後ろに空白があります",
        "master.product_unit_missing" => "製剤の単位が、量の単位（製剤量）の中にありません",
        "master.ingredient_without_strength" => "成分量の単位があるのに、含量がありません",
        "master.ingredient_unit_mismatch" => "成分量の単位が、含量の単位と違います",
        "master.unit_label_conflict" => "単位の符号と表示名が、ファイルの中のほかの単位と食い違います",
        "master.unit_label_conflict_with_zero" => "単位の符号と表示名が、ZERO に入っている単位と食い違います",
        "master.strength_decimals" => "含量の小数の桁が、成分量の単位で入れられる桁を超えています",
        "master-total-units-missing" => "注射・外用の薬に、投与総量の単位がありません",
        "master.total_units_on_oral" => "内服の薬に、投与総量の単位は書きません",
        "master.duplicate_timing" => "同じ時点が2つあります",
        _ => "",
    };
}
