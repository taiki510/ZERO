using System.Globalization;
using System.Net;
using Zero.Modules.Access;
using Zero.Modules.Tenancy;
using Person = Zero.Modules.Access.StaffAccountOperator.Person;

namespace Zero.Api;

/// <summary>
/// 運用者の手順のうち、職員のアカウントを扱う4つ（#84 の実装D、docs/specs/staff-administration.md 12節）。使う順番と本人確認は docs/operations/staff-accounts.md。
/// <list type="bullet">
/// <item><c>--unlock-user &lt;医療機関コード&gt; &lt;利用者ID&gt; [--trust-source &lt;アドレス&gt;] --reason &lt;理由&gt;</c>：失敗によるロックを解く</item>
/// <item><c>--recover-admin &lt;医療機関コード&gt; &lt;利用者ID&gt; [--suspend &lt;利用者ID&gt;]… --reason &lt;理由&gt;</c>：管理者を、仮のパスワード（標準入力）と新しい鍵で戻す。
/// 同じトランザクションで <c>--suspend</c> の人を止める</item>
/// <item><c>--disable-user</c>・<c>--reactivate-user</c>（<c>&lt;医療機関コード&gt; &lt;利用者ID&gt; --reason &lt;理由&gt;</c>）：職員を無効にする・管理者でない人を無効から戻す。
/// 変える前に、だれのことか・だれがいつ止めたかを出し、利用者IDを打ち直させる</item>
/// </list>
/// 終了コードは、求めた状態になっていれば 0、断ったら 1。断る理由は標準エラーに出し、渡された値は入れない。
/// </summary>
internal static class StaffAccountCommands
{
    private const string Unlock = "--unlock-user";
    private const string Recover = "--recover-admin";
    private const string Disable = "--disable-user";
    private const string Reactivate = "--reactivate-user";

    /// <summary>引数の、コマンドの名前・医療機関コード・利用者ID の後ろ。</summary>
    private sealed record Options(string Reason, IPAddress? Trust, IReadOnlyList<string> Suspend);

    public static bool Matches(string[] args) => args.Any(a => a is Unlock or Recover or Disable or Reactivate);

    public static async Task<int> RunAsync(string ownerConnectionString, string[] args, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        var command = args[0];
        var options = Parse(args);
        var code = TenantCode.Parse(args[1]);
        var tenant = await TenancyModule.FindTenantAsync(ownerConnectionString, code, cancellationToken)
                     ?? throw new InvalidOperationException("その医療機関コードの医療機関は見つかりません。");
        return command switch
        {
            Unlock => await UnlockAsync(),
            Recover => await RecoverAsync(),
            Disable => await DisableAsync(),
            _ => await ReactivateAsync(),
        };

        async Task<int> UnlockAsync()
        {
            var result = await StaffAccountOperator.UnlockAsync(ownerConnectionString, tenant.Id, args[2], options.Trust, options.Reason, cancellationToken);
            await output.WriteLineAsync(Describe(result.Target));
            await output.WriteLineAsync(result.Released ? "ロックを解きました。パスワードと2つ目の要素は、前のまま使えます。" : "効いているロックはありませんでした。失敗の回数は0に戻しました。");
            if (result.TrustedSource is { } source)
            {
                await output.WriteLineAsync($"この人のログインの接続元として {source} を認めました（30日間、または次のログインから30日間）。攻撃が続いても、ここからは入れます。");
            }

            await output.WriteLineAsync("動いているアプリの記憶には届きません。攻撃が続いていて、解いても入れないときは、アプリを起動し直してください。");
            await WriteReceiptsAsync(output, result.Audit);
            return 0;
        }

        async Task<int> RecoverAsync()
        {
            var (person, stopping) = await StaffAccountOperator.PreviewRecoveryAsync(ownerConnectionString, tenant.Id, args[2], options.Suspend, cancellationToken);
            await output.WriteLineAsync("戻す管理者：");
            await output.WriteLineAsync(Describe(person));
            await output.WriteLineAsync(stopping.Count == 0 ? "一緒に止める人：なし" : "一緒に止める人：");
            foreach (var other in stopping)
            {
                await output.WriteLineAsync(Describe(other));
            }

            await output.WriteLineAsync("違う人がいれば、Ctrl+C でやめてください（まだ何も変えていません）。本人と確かめたうえで、仮のパスワードを1行で入力してください（本人に伝えるもの。24時間だけ使え、最初のログインで本人が変えます。画面には表示せず、記録にも残しません）：");
            var password = await OperatorCommands.ReadSecretLineAsync(input, cancellationToken);
            var result = await StaffAccountOperator.RecoverAdminAsync(ownerConnectionString, tenant.Id, code, args[2], options.Suspend, password, options.Reason, cancellationToken);

            await output.WriteLineAsync("管理者を戻しました。前のパスワード・鍵・ログインは使えません。管理者本人の認証アプリに、次の鍵を登録してください（この表示は一度だけです）。");
            await output.WriteLineAsync("次の行は2つ目の要素の秘密の鍵です。人に見せず、端末の記録に残さないでください。docker compose run で動かしたときは、"
                                        + "--rm を付けていないと止まったコンテナの記録に残るので、docker compose rm で消してください：");
            await output.WriteLineAsync(result.OtpAuthUri);
            await output.WriteLineAsync($"仮のパスワードの期限：{OperatorText.Time(result.TemporaryUntil)}。過ぎたら、このコマンドをもう一度使ってください。");
            foreach (var stopped in result.Suspended)
            {
                await output.WriteLineAsync($"利用停止にしました：{Name(stopped)}");
            }

            foreach (var already in result.AlreadyStopped)
            {
                await output.WriteLineAsync("初めから止まっていたので、何も変えていません：");
                await output.WriteLineAsync(Describe(already));
            }

            await WriteReceiptsAsync(output, result.Audit);
            return 0;
        }

        async Task<int> DisableAsync()
        {
            var person = await StaffAccountOperator.FindAsync(ownerConnectionString, tenant.Id, args[2], cancellationToken);
            await output.WriteLineAsync(Describe(person));
            if (person.UsageStatus == UsageStatuses.Disabled)
            {
                await output.WriteLineAsync("この人は、すでに無効です。何も変えていません。渡された理由も残していません。");
                return 0;
            }

            await StaffAccountOperator.EnsureCanDisableAsync(ownerConnectionString, tenant.Id, person, cancellationToken);
            await output.WriteLineAsync("無効にすると、この人はすぐに使えなくなります。書きかけの記録と、本人にしか取り消せない処方・指示・予診は残ります。"
                                        + "最後に止めた人が、頼んできた人と同じでないかも確かめてください。");
            if (!await RetypedAsync(person, "無効にして"))
            {
                return 1;
            }

            var result = await StaffAccountOperator.DisableAsync(ownerConnectionString, tenant.Id, person, options.Reason, cancellationToken);
            await output.WriteLineAsync("無効にしました。誤りだったときは、管理者でない人は --reactivate-user、管理者は --recover-admin で戻せます。");
            await WriteReceiptsAsync(output, result.Audit);
            return 0;
        }

        async Task<int> ReactivateAsync()
        {
            var person = await StaffAccountOperator.FindAsync(ownerConnectionString, tenant.Id, args[2], cancellationToken);
            await output.WriteLineAsync(Describe(person));
            StaffAccountOperator.EnsureCanReactivate(person);
            await output.WriteLineAsync("戻すのは、本人がまた働くときだけです。残った仕事を、ほかの人がこの人の名前で片付けるために戻さないでください。前のパスワードと2つ目の要素で、すぐ使えるようになります。");
            if (!await RetypedAsync(person, "戻して"))
            {
                return 1;
            }

            var result = await StaffAccountOperator.ReactivateAsync(ownerConnectionString, tenant.Id, person, options.Reason, cancellationToken);
            await output.WriteLineAsync("有効に戻しました。");
            await WriteReceiptsAsync(output, result.Audit);
            return 0;
        }

        async Task<bool> RetypedAsync(Person person, string what)
        {
            await output.WriteLineAsync($"理由：{OperatorText.Safe(options.Reason)}");
            await output.WriteLineAsync($"この人を{what}よければ、利用者IDをもう一度入力してください：");
            var typed = await input.ReadLineAsync(cancellationToken);
            if (string.Equals(typed?.Trim(), person.LoginId, StringComparison.Ordinal))
            {
                return true;
            }

            await output.WriteLineAsync("入力が利用者IDと違います。何も変えていません。");
            return false;
        }
    }

    /// <summary>
    /// 引数を読む。知らない引数・重なった引数・値のない引数は、読み飛ばさずに断る：<c>--suspend</c> の書き誤りを飛ばすと、止めたつもりの人が動き続ける。
    /// </summary>
    private static Options Parse(string[] args)
    {
        var usage = args[0] switch
        {
            Unlock => Unlock + " <医療機関コード> <利用者ID> [--trust-source <アドレス>] --reason <理由>",
            Recover => Recover + " <医療機関コード> <利用者ID> [--suspend <利用者ID>]… --reason <理由>",
            Disable or Reactivate => args[0] + " <医療機関コード> <利用者ID> --reason <理由>",
            _ => throw new ArgumentException("職員のアカウントのコマンドは、最初の引数に1つだけ指定してください。何も変えていません。"),
        };
        if (args.Length < 3 || args[1].StartsWith("--", StringComparison.Ordinal) || args[2].StartsWith("--", StringComparison.Ordinal))
        {
            throw Wrong();
        }

        string? reason = null;
        IPAddress? trust = null;
        var suspend = new List<string>();
        for (var i = 3; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw Wrong();
            }

            var value = args[i + 1];
            switch (args[i])
            {
                case "--reason" when reason is null:
                    reason = SelfApprovalOperator.RequireReason(value);
                    break;
                case "--trust-source" when args[0] == Unlock && trust is null:
                    trust = StaffAccountOperator.RequireOneAddress(value);
                    break;
                case "--suspend" when args[0] == Recover:
                    suspend.Add(value);
                    break;
                default:
                    throw Wrong();
            }
        }

        return new Options(reason ?? SelfApprovalOperator.RequireReason(null), trust, suspend);

        ArgumentException Wrong() => new($"引数の形が違います（知らない引数か、値のない引数があります）。何も変えていません。使い方：{usage}");
    }

    private static string Name(Person person) => $"{person.LoginId}（{OperatorText.Safe(person.DisplayName)}）";

    private static string Describe(Person person)
    {
        var line = $"- {Name(person)}、職種 {(person.Roles.Count == 0 ? "なし" : string.Join("・", person.Roles.Select(RoleName)))}、{StatusName(person.UsageStatus)}";
        return line + (person.LastUsageChange is { } change
            ? $"\n    最後の利用状態の変更：{OperatorText.Time(change.ChangedAt)} に {change.ChangedBy ?? "運用者"} が「{StatusName(change.StatusAfter)}」にした（理由：{OperatorText.Safe(change.Reason)}）"
            : "\n    最後の利用状態の変更：なし");
    }

    private static string RoleName(string role) => role switch
    {
        "physician" => "医師",
        "nurse" => "看護師",
        "dietitian" => "管理栄養士",
        "clerk" => "医事職員",
        "admin" => "管理者",
        _ => role,
    };

    private static string StatusName(string status) => status switch
    {
        UsageStatuses.Active => "有効",
        UsageStatuses.Suspended => "利用停止中",
        UsageStatuses.Disabled => "無効",
        _ => status,
    };

    private static async Task WriteReceiptsAsync(TextWriter output, IReadOnlyList<StaffAccountOperator.AuditReceipt> receipts)
    {
        if (receipts.Count == 0)
        {
            await output.WriteLineAsync("変更は済みましたが、監査の記録の番号を読めませんでした。監査の検索で番号と日時を確かめ、実行した人・端末と一緒に運用の記録に書いてください。");
            return;
        }

        await output.WriteLineAsync("監査の記録：");
        foreach (var receipt in receipts)
        {
            await output.WriteLineAsync(
                $"- 連鎖 audit の番号 {receipt.Sequence.ToString(CultureInfo.InvariantCulture)}、日時 {receipt.OccurredAt.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture)}、{receipt.Action}");
        }

        await output.WriteLineAsync("この番号と日時を、実行した人・端末と一緒に、運用の記録に書いてください（docs/operations/staff-accounts.md）。");
    }
}
