using System.Data;
using System.Globalization;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Platform;
using Zero.Modules.Tenancy;

namespace Zero.Api;

/// <summary>
/// 写しから戻した環境を、使い始めるまでの運用者の手順（docs/specs/db-backup-restore.md 5・6節、#1643）。
/// <list type="bullet">
/// <item><c>--begin-recovery --recovered-to &lt;T か unknown&gt; --by &lt;名前&gt; [--backup-id &lt;世代のID&gt;]</c>：戻した環境として記録し、門をすべて閉じ、全セッションを終える</item>
/// <item><c>--open-to-staff &lt;医療機関コード&gt; --by &lt;名前&gt;</c>：職員を入れる門を開ける</item>
/// <item><c>--confirm-patient-number &lt;医療機関コード&gt; --by &lt;名前&gt;</c>：患者番号を確かめ、新しい患者の登録の門を開ける</item>
/// <item><c>--verify-audit-chains</c>：全医療機関（無効も含む）の監査の連鎖を、読むだけで確かめる</item>
/// </list>
/// 答えは標準入力で1行ずつ受ける。断る理由・案内・結果は、どれも <c>output</c> に出す。患者の情報は出さない。
/// </summary>
internal static class RecoveryCommands
{
    public const string Begin = RecoveryRequiredException.Command;
    public const string Open = "--open-to-staff";
    public const string ConfirmNumber = "--confirm-patient-number";
    public const string VerifyChains = "--verify-audit-chains";

    private const string Unknown = "unknown";
    private const string None = "なし";
    private const string Yes = "はい";
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:sszzz";

    /// <summary>
    /// 「戻した時点」を、戻す作業をした時刻と読んで答えると、その間に失われた記録がそろっているように見える（HZ-321）。
    /// 正しいかは機械で確かめられないので、T を尋ねる所では必ずこの説明を付ける。
    /// </summary>
    private const string WhatTimeIsIt = "この DB の中身が、いつまでのものか（写しを取り始めた時刻）です。戻す作業をした時刻ではありません。";

    private const string LockTimeoutSql = "SELECT set_config('lock_timeout', '60s', true)";

    private static readonly string[] Names = [Begin, Open, ConfirmNumber, VerifyChains];

    public static bool Matches(string[] args) => args.Any(a => Names.Contains(a, StringComparer.Ordinal));

    public static async Task<int> RunAsync(string ownerConnectionString, string[] args, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        try
        {
            // 知らない引数・重なった引数を黙って読み飛ばさない（門を開ける・閉じる操作なので、形が違えば何もしない）。
            var run = args[0] switch
            {
                Begin => BeginAsync(ownerConnectionString, Options(args, 1, "--recovered-to", "--by", "--backup-id"), input, output, cancellationToken),
                Open => OpenAsync(ownerConnectionString, Code(args), Options(args, 2, "--by"), input, output, cancellationToken),
                ConfirmNumber => ConfirmNumberAsync(ownerConnectionString, Code(args), Options(args, 2, "--by"), input, output, cancellationToken),
                VerifyChains when args.Length == 1 => VerifyChainsAsync(ownerConnectionString, output, cancellationToken),
                _ => throw new ArgumentException("引数の形が違います。コマンドの名前を最初に書き、ほかのコマンドと一緒に使わないでください。"),
            };
            return await run;
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidSchemaName)
        {
            return await RefuseAsync(output, "この DB には、要る表がまだありません。先に --migrate を動かしてください。何も変えていません。");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
        {
            return await RefuseAsync(output, ex.Message);
        }
    }

    private static async Task<int> BeginAsync(string owner, Dictionary<string, string> options, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        var text = options.GetValueOrDefault("--recovered-to")
                   ?? throw new ArgumentException($"戻した時点を {Begin} --recovered-to <2027-01-02T03:04:05+09:00 の形> で渡してください。{WhatTimeIsIt}分からないときは unknown と書きます（門は開けられません）。");
        var recoveredTo = text == Unknown ? (DateTimeOffset?)null : ParseTime(text);
        var by = RequireName(options);
        var backupId = options.GetValueOrDefault("--backup-id");

        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(cancellationToken);
        string database;
        long live = 0;
        await using (var preview = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken))
        {
            await using (var command = new NpgsqlCommand("SELECT current_database()::text, now()", connection, preview))
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                await reader.ReadAsync(cancellationToken);
                database = reader.GetString(0);
                if (recoveredTo is { } at && at.UtcDateTime > reader.GetFieldValue<DateTime>(1))
                {
                    throw new ArgumentException($"戻した時点が、今より後になっています。{WhatTimeIsIt}何も変えていません。");
                }
            }

            foreach (var (tenant, _) in await TenancyModule.ListTenantsAsync(connection, preview, cancellationToken))
            {
                await OwnerTenantSwitch.UseAsync(connection, preview, tenant, cancellationToken);
                live += await StaffDoorOperator.CountSessionsAsync(connection, preview, cancellationToken);
            }

            await preview.RollbackAsync(cancellationToken);
        }

        await output.WriteLineAsync($"DB「{database}」を、写しから戻した環境として記録します。");
        await output.WriteLineAsync($"- すべての医療機関で、ログインしているセッション {live.ToString(CultureInfo.InvariantCulture)} 件を終わらせます。");
        await output.WriteLineAsync("- 職員を入れる門と、新しい患者の登録の門を閉じます。医療機関ごとに確かめて開けるまで、診療に使えません。");
        await output.WriteLineAsync("続けてよければ、DB の名前を入力してください：");
        if (!string.Equals(await ReadAnswerAsync(input, cancellationToken), database, StringComparison.Ordinal))
        {
            return await RefuseAsync(output, "入力が DB の名前と違います。何も変えていません。");
        }

        await output.WriteLineAsync($"戻した時点は、{WhatTimeIsIt}違っていたら、ここで止めてください。この時刻より後の記録が失われていることを、全職員の画面に出します。");
        await output.WriteLineAsync("合っていれば、戻した時点をもう一度入力してください（--recovered-to に渡したのと同じ文字）：");
        if (!string.Equals(await ReadAnswerAsync(input, cancellationToken), text, StringComparison.Ordinal))
        {
            return await RefuseAsync(output, "入力が、戻した時点と違います。何も変えていません。");
        }

        // EF を通さない：保存のたびにセーブポイントが置かれ、「ここで書いた行」と読めなくなる（db-backup-restore.md 5.2）。
        var ended = 0;
        await using (var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken))
        {
            await using (var timeout = new NpgsqlCommand(LockTimeoutSql, connection, transaction))
            {
                await timeout.ExecuteScalarAsync(cancellationToken);
            }

            await EnvironmentRecords.RecordRecoveryAsync(connection, transaction, recoveredTo, backupId, by, cancellationToken);
            foreach (var (tenant, _) in await TenancyModule.ListTenantsAsync(connection, transaction, cancellationToken))
            {
                await OwnerTenantSwitch.UseAsync(connection, transaction, tenant, cancellationToken);
                ended += await StaffDoorOperator.EndSessionsAsync(connection, transaction, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        await output.WriteLineAsync($"戻した環境として記録しました。終わらせたセッション：{ended.ToString(CultureInfo.InvariantCulture)} 件。");
        await output.WriteLineAsync(recoveredTo is null
            ? "戻した時点が分からないので、門は開けられません。分かったら、このコマンドをもう一度動かしてください（迷ったら、古いほうの時刻）。"
            : $"次に、医療機関ごとに --recover-admin で管理者を戻し、職員と権限を見直してから {Open}、患者番号を確かめて {ConfirmNumber} を動かしてください。");
        return 0;
    }

    private static async Task<int> OpenAsync(string owner, TenantCode code, Dictionary<string, string> options, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        var by = RequireName(options);
        var tenant = await FindAsync(owner, code, cancellationToken);
        var confirmed = await StaffDoorOperator.PreviewAsync(owner, tenant, cancellationToken);
        await output.WriteLineAsync($"医療機関 {code.Value} に、職員が入れるようにします。次の3つに「{Yes}」と答えられるときだけ、続けてください。");
        foreach (var question in new[]
                 {
                     "元の環境を止め、二度と起動しないようにしましたか：",
                     "見直し役が、職員と権限の見直しを済ませましたか：",
                     "戻した時点と、その後の記録が失われていることを、全職員に知らせましたか：",
                 })
        {
            await output.WriteLineAsync(question);
            if (!string.Equals(await ReadAnswerAsync(input, cancellationToken), Yes, StringComparison.Ordinal))
            {
                return await RefuseAsync(output, $"「{Yes}」以外の答えなので、止めました。何も変えていません。");
            }
        }

        await output.WriteLineAsync($"戻した時点は、{WhatTimeIsIt}記録した時刻が違っていたら、ここで止めて {Begin} からやり直してください。");
        await output.WriteLineAsync("戻した時点を入力してください（2027-01-02T03:04:05+09:00 の形。職員に知らせた時刻です）：");
        if (!DateTimeOffset.TryParseExact(await ReadAnswerAsync(input, cancellationToken), TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var typed)
            || typed != confirmed.RecoveredTo)
        {
            return await RefuseAsync(output, $"入力が、{Begin} で記録した時点と違います。見直し役の画面の上にも出ています。何も変えていません。");
        }

        var ended = await StaffDoorOperator.OpenAsync(owner, tenant, confirmed, by, cancellationToken);
        await output.WriteLineAsync($"職員が入れるようになりました。終わらせたセッション：{ended.ToString(CultureInfo.InvariantCulture)} 件（見直し役も、ログインし直してください）。");
        await output.WriteLineAsync($"新しい患者を登録するには、{ConfirmNumber} で患者番号を確かめてください（済んでいれば要りません）。");
        return 0;
    }

    private static async Task<int> ConfirmNumberAsync(string owner, TenantCode code, Dictionary<string, string> options, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        var by = RequireName(options);
        var tenant = await FindAsync(owner, code, cancellationToken);
        var (round, last) = await PatientNumberDoorOperator.PreviewAsync(owner, tenant, cancellationToken);
        await output.WriteLineAsync($"医療機関 {code.Value} の、これまでに渡した最も大きい患者番号を、3か所について答えてください。ないときは「{None}」と書きます。");
        await output.WriteLineAsync("レセコンの患者番号は使わないでください（ZERO とは別の番号です）。分からないときは、ここで止めて、門を閉じたままにしてください。");
        var answers = new PatientNumber?[3];
        string[] questions = ["診察券（渡した控え）の、最も大きい患者番号：", "戻した時点（写しを取り始めた時刻）の後に ZERO から刷った紙の、最も大きい患者番号：", "前に戻した環境の、最も大きい患者番号（初めて戻したなら「なし」）："];
        for (var i = 0; i < questions.Length; i++)
        {
            await output.WriteLineAsync(questions[i]);
            var typed = await ReadAnswerAsync(input, cancellationToken);
            if (typed == None)
            {
                continue;
            }

            if (!PatientNumber.TryParse(typed, out var number))
            {
                return await RefuseAsync(output, $"患者番号として読めないか、検査用の数字（右端の1桁）が合いません。患者番号か「{None}」で答えてください。何も変えていません。");
            }

            if (PatientNumberDoorOperator.BodyOf(number) - last >= PatientNumberDoorOperator.RetypeFrom)
            {
                await output.WriteLineAsync("今の DB にある番号より10万以上大きい番号です。正しければ、同じ番号をもう一度入力してください：");
                if (!PatientNumber.TryParse(await ReadAnswerAsync(input, cancellationToken), out var again) || again != number)
                {
                    return await RefuseAsync(output, "2回の入力が違います。何も変えていません。");
                }
            }

            answers[i] = number;
        }

        var body = await PatientNumberDoorOperator.ConfirmAsync(owner, tenant, round, new PatientNumberAnswers(answers[0], answers[1], answers[2]), by, cancellationToken);
        await output.WriteLineAsync("患者番号を確かめました。新しい患者を登録できます。");
        await output.WriteLineAsync(
            $"次に登録する患者の番号は、{(body + 1).ToString(CultureInfo.InvariantCulture)} に検査用の数字を1桁足したものです。"
            + $"連番の本体 {body.ToString(CultureInfo.InvariantCulture)} を、写しの世代の記録と一緒に、この DB の外に控えてください。");
        return 0;
    }

    private static async Task<int> VerifyChainsAsync(string owner, TextWriter output, CancellationToken cancellationToken)
    {
        IReadOnlyList<(TenantId Id, string Code)> tenants;
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            tenants = await TenancyModule.ListTenantsAsync(connection, transaction, cancellationToken);
            await transaction.RollbackAsync(cancellationToken);
        }

        var broken = 0;
        foreach (var (id, code) in tenants)
        {
            foreach (var (chain, through, anomalies) in await AuditModule.CheckChainsReadOnlyAsync(owner, id, cancellationToken))
            {
                broken += anomalies > 0 ? 1 : 0;
                await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"医療機関 {code} の {chain}：{through} 件を確かめ、合わないところ {(anomalies == 0 ? "なし" : $"{anomalies} 件（上限で数えるのを止めます）")}"));
            }
        }

        if (broken > 0)
        {
            return await RefuseAsync(output, "監査の記録に、合わないところがあります。この DB を使い始めないでください。詳しくは、監査ログの画面の検証で確かめてください。何も書いていません。");
        }

        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"医療機関 {tenants.Count} つの監査の記録は、どれも合っています。何も書いていません。"));
        return 0;
    }

    private static async Task<int> RefuseAsync(TextWriter output, string message)
    {
        await output.WriteLineAsync(message);
        return 1;
    }

    private static async Task<string?> ReadAnswerAsync(TextReader input, CancellationToken cancellationToken) => (await input.ReadLineAsync(cancellationToken))?.Trim();

    private static async Task<TenantId> FindAsync(string owner, TenantCode code, CancellationToken cancellationToken) =>
        (await TenancyModule.FindTenantAsync(owner, code, cancellationToken) ?? throw new InvalidOperationException("その医療機関コードの医療機関は見つかりません。")).Id;

    private static DateTimeOffset ParseTime(string text) =>
        DateTimeOffset.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at
            : throw new ArgumentException($"戻した時点を読めません。2027-01-02T03:04:05+09:00 の形（時差つき）か、unknown と書いてください。{WhatTimeIsIt}何も変えていません。");

    private static string RequireName(Dictionary<string, string> options) =>
        options.GetValueOrDefault("--by") is { } name && !string.IsNullOrWhiteSpace(name) && name.Length <= 100 && !name.Any(char.IsControl)
            ? name.Trim()
            : throw new ArgumentException("動かした人の名前を --by <名前>（100字まで）で渡してください。何も変えていません。");

    private static TenantCode Code(string[] args) =>
        args.Length > 1 ? TenantCode.Parse(args[1]) : throw new ArgumentException($"{args[0]} には医療機関コードが要ります。");

    private static Dictionary<string, string> Options(string[] args, int from, params string[] known)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = from; i < args.Length; i += 2)
        {
            if (!known.Contains(args[i], StringComparer.Ordinal) || i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || !options.TryAdd(args[i], args[i + 1]))
            {
                throw new ArgumentException($"引数の形が違います。{args[0]} に使えるのは {string.Join("・", known)} で、それぞれ値を1つ取ります。何も変えていません。");
            }
        }

        return options;
    }
}
