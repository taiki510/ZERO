using System.Globalization;
using Zero.Kernel.Portability;
using Zero.Modules.Access;
using Zero.Modules.Tenancy;

namespace Zero.Api;

/// <summary>
/// 運用者の手順（起動の引数）。HTTP の API にしない。
/// <list type="bullet">
/// <item><c>--bootstrap-db</c>：DBの初期化（ConnectionStrings:ZeroAdmin。パスワードは環境変数。ADR-0013）</item>
/// <item><c>--migrate</c>：スキーマの移行（ConnectionStrings:ZeroMigration）</item>
/// <item><c>--create-tenant &lt;医療機関コード&gt; &lt;表示名&gt;</c>：医療機関を作る（ConnectionStrings:ZeroMigration。docs/specs/tenant-isolation.md 3.4節）</item>
/// <item><c>--deactivate-tenant &lt;医療機関コード&gt;</c>：医療機関を無効にする（削除はしない）</item>
/// <item><c>--create-initial-admin &lt;医療機関コード&gt; &lt;利用者ID&gt; &lt;氏名&gt;</c>：医療機関の最初の管理者を作る（NFR-060 の1。
/// パスワードは標準入力から1行で読む。起動の引数・環境変数では受け取らない。docs/specs/authentication.md 7.6節）</item>
/// <item><c>--export-tenant &lt;医療機関コード&gt; &lt;書き出し先のフォルダ&gt;</c>・<c>--import-tenant &lt;書き出したフォルダ&gt;
/// [--clock-tolerance-minutes &lt;10〜1440&gt;]</c>・<c>--activate-tenant &lt;医療機関コード&gt;</c>：医療機関単位の書き出しと、空のDBへの取り込み（docs/specs/tenant-export.md 3.1節、<see cref="TenantPortabilityCommands"/>）</item>
/// <item><c>--export-fhir &lt;医療機関コード&gt; &lt;書き出し先のフォルダ&gt;</c>：医療機関の全患者を、患者ごとの FHIR / JP Core の Bundle に書き出す
/// （docs/specs/fhir-interchange.md 6節、<see cref="Zero.Modules.FhirApi.Interchange.FhirExport"/>。HTTP の口からは起動しない。ADR-0033・ADR-0040）</item>
/// <item><c>--reissue-imported-admin &lt;医療機関コード&gt; &lt;利用者ID&gt;</c>：取り込んだ管理者を1人ずつ、本人と一緒に戻す（同 6.3.2節。
/// パスワードは標準入力から1行で読む）</item>
/// <item><c>--allow-self-approval &lt;医療機関コード&gt; --reason &lt;理由&gt;</c>：管理者が1人だけの医療機関で、申請した人が自分で承認することを認める
/// （docs/specs/staff-administration.md 12節、<see cref="SelfApprovalCommand"/>。医療機関コードを標準入力で打ち直す）</item>
/// <item><c>--unlock-user</c>・<c>--recover-admin</c>・<c>--disable-user</c>・<c>--reactivate-user</c>：ロックの解除、管理者の復旧、職員の無効化と戻し
/// （同 12節、<see cref="StaffAccountCommands"/>。使う順番は docs/operations/staff-accounts.md）</item>
/// <item><c>--begin-recovery</c>・<c>--open-to-staff</c>・<c>--confirm-patient-number</c>・<c>--verify-audit-chains</c>：写しから戻した環境を使い始めるまでの手順
/// （docs/specs/db-backup-restore.md 5・6節、<see cref="RecoveryCommands"/>）</item>
/// <item><c>--seed-dev-data</c>：架空の医療機関・利用者・患者を入れる（開発・試験の構成で、開発用DBにだけ。<see cref="DevelopmentSeed"/>、#164・#91）</item>
/// <item><c>--generate-synthetic-patients &lt;医療機関コード&gt; &lt;件数&gt; &lt;種&gt;</c>：指定した医療機関に、同じ種から同じ架空の患者を入れる
/// （開発・試験の構成で、開発用DBにだけ。docs/specs/synthetic-patients.md 5.3節、#91）</item>
/// </list>
/// Development・Testing・LocalCompose 以外の環境では、開発用DBの資格情報を使う手順を止める（NFR-060 の2、<see cref="DevelopmentCredentialGuard"/>）。
/// </summary>
internal static class OperatorCommands
{
    /// <summary>引数が運用者の手順なら実行して終了コードを返す。そうでなければ null（通常の起動）。出力は標準出力。</summary>
    public static Task<int?> TryRunAsync(string[] args, IConfiguration configuration, IHostEnvironment environment, TextReader input, CancellationToken cancellationToken = default) =>
        TryRunAsync(args, configuration, environment, input, Console.Out, cancellationToken);

    /// <summary>引数が運用者の手順なら実行して終了コードを返す。<paramref name="output"/> は案内と結果の出力先（試験が受け取る）。</summary>
    public static async Task<int?> TryRunAsync(string[] args, IConfiguration configuration, IHostEnvironment environment, TextReader input, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        try
        {
            if (args.Contains("--bootstrap-db", StringComparer.Ordinal))
            {
                var passwords = DatabaseBootstrapper.ReadPasswordsFromEnvironment();
                DevelopmentCredentialGuard.EnsureNotUsed(configuration, environment, ("ZERO_DB_OWNER_PASSWORD", passwords.Owner), ("ZERO_DB_APP_PASSWORD", passwords.App), ("ZERO_DB_BACKUP_PASSWORD", passwords.Backup));
                await DatabaseBootstrapper.RunAsync(Required(configuration, "ZeroAdmin"), passwords, cancellationToken);
                await output.WriteLineAsync("初期化しました（zero_owner・zero_app・zero_app_login・zero_backup と、このDBの権限）。");
                return 0;
            }

            if (IsOperatorCommand(args))
            {
                DevelopmentCredentialGuard.EnsureNotUsed(configuration, environment);
            }

            if (StaffAccountCommands.Matches(args))
            {
                return await StaffAccountCommands.RunAsync(Required(configuration, "ZeroMigration"), args, input, output, cancellationToken);
            }

            if (RecoveryCommands.Matches(args))
            {
                return await RecoveryCommands.RunAsync(Required(configuration, "ZeroMigration"), args, input, output, cancellationToken);
            }

            if (args.Contains(DevelopmentSeed.Command, StringComparer.Ordinal))
            {
                return await DevelopmentSeed.RunAsync(configuration, environment, output, cancellationToken);
            }

            if (ValuesAfter(args, DevelopmentSeed.GenerateCommand, 3) is { } generate)
            {
                return await DevelopmentSeed.RunGenerateAsync(configuration, environment, generate, output, cancellationToken);
            }

            if (args.Contains("--migrate", StringComparer.Ordinal))
            {
                await DatabaseMigrator.MigrateAllAsync(configuration, cancellationToken);
                await output.WriteLineAsync("移行しました。");
                return 0;
            }

            if (ValuesAfter(args, "--create-tenant", 2) is { } create)
            {
                var id = await TenancyModule.CreateTenantAsync(Required(configuration, "ZeroMigration"), TenantCode.Parse(create[0]), create[1], cancellationToken);
                await output.WriteLineAsync($"医療機関を作りました：{id}");
                return 0;
            }

            if (ValuesAfter(args, "--deactivate-tenant", 1) is { } deactivate)
            {
                var found = await TenancyModule.DeactivateTenantAsync(Required(configuration, "ZeroMigration"), TenantCode.Parse(deactivate[0]), cancellationToken);
                await output.WriteLineAsync(found ? "医療機関を無効にしました。" : "その医療機関コードは見つかりません。");
                return found ? 0 : 1;
            }

            if (ValuesAfter(args, "--export-tenant", 2) is { } export)
            {
                return await TenantPortabilityCommands.ExportAsync(configuration, export[0], export[1], output, cancellationToken);
            }

            if (ValuesAfter(args, "--export-fhir", 2) is { } exportFhir)
            {
                return await Zero.Modules.FhirApi.Interchange.FhirExport.RunAsync(configuration, exportFhir[0], exportFhir[1], output, cancellationToken);
            }

            if (ValuesAfter(args, "--import-tenant", 1) is { } import)
            {
                return await TenantPortabilityCommands.ImportAsync(configuration, import[0], ClockToleranceMinutes(args), output, cancellationToken);
            }

            if (ValuesAfter(args, "--activate-tenant", 1) is { } activate)
            {
                return await TenantPortabilityCommands.ActivateAsync(configuration, activate[0], output, cancellationToken);
            }

            if (ValuesAfter(args, "--reissue-imported-admin", 2) is { } reissue)
            {
                var owner = Required(configuration, "ZeroMigration");
                var code = TenantCode.Parse(reissue[0]);
                var tenant = await TenancyModule.FindTenantAsync(owner, code, cancellationToken)
                             ?? throw new InvalidOperationException("その医療機関コードの医療機関は見つかりません。");
                await StaffDoorOperator.RequireRecoveryOrOpenAsync(owner, tenant.Id, cancellationToken);
                await output.WriteLineAsync("取り込んだ管理者に設定するパスワードを1行で入力してください（本人と一緒に決めたもの。画面には表示せず、記録にも残しません）：");
                var password = await ReadSecretLineAsync(input, cancellationToken);
                var reissued = await AccessModule.ReissueImportedAdminAsync(owner, tenant.Id, code, reissue[1], password, cancellationToken);
                await output.WriteLineAsync("取り込んだ管理者を戻しました。管理者本人の認証アプリに、次の鍵を登録してください（この表示は一度だけです）。");
                await output.WriteLineAsync("次の行は2つ目の要素の秘密の鍵です。人に見せず、端末の記録に残さないでください。docker compose run で動かしたときは、"
                                            + "--rm を付けていないと止まったコンテナの記録に残るので、docker compose rm で消してください：");
                await output.WriteLineAsync(reissued.OtpAuthUri);
                await output.WriteLineAsync(
                    $"監査の記録：連鎖 audit の番号 {reissued.AuditChainSequence.ToString(System.Globalization.CultureInfo.InvariantCulture)}、"
                    + $"日時 {reissued.AuditOccurredAt.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", System.Globalization.CultureInfo.InvariantCulture)}。"
                    + "実行した人・端末と一緒に運用の記録に書いてください（tenant-export.md 6.3.2節）。");
                return 0;
            }

            if (args.Contains(SelfApprovalCommand.Name, StringComparer.Ordinal))
            {
                return await SelfApprovalCommand.RunAsync(Required(configuration, "ZeroMigration"), args, input, output, cancellationToken);
            }

            if (ValuesAfter(args, "--create-initial-admin", 3) is { } admin)
            {
                var owner = Required(configuration, "ZeroMigration");
                var code = TenantCode.Parse(admin[0]);
                var tenant = await TenancyModule.FindActiveTenantAsync(owner, code, cancellationToken)
                             ?? throw new InvalidOperationException("その医療機関コードの有効な医療機関は見つかりません。");
                await StaffDoorOperator.RequireRecoveryOrOpenAsync(owner, tenant, cancellationToken);
                await output.WriteLineAsync("初期の管理者のパスワードを1行で入力してください（画面には表示せず、記録にも残しません。パイプかリダイレクトでも渡せます）：");
                var password = await ReadSecretLineAsync(input, cancellationToken);
                var created = await AccessModule.CreateInitialAdminAsync(owner, tenant, code, admin[1], admin[2], password, cancellationToken);
                await output.WriteLineAsync("初期の管理者を作りました。管理者本人の認証アプリに、次の鍵を登録してください（この表示は一度だけです）。");
                await output.WriteLineAsync("次の行は2つ目の要素の秘密の鍵です。人に見せず、端末の記録に残さないでください。docker compose run で動かしたときは、"
                                            + "--rm を付けていないと止まったコンテナの記録に残るので、docker compose rm で消してください：");
                await output.WriteLineAsync(created.OtpAuthUri);
                return 0;
            }
        }
        catch (RecoveryRequiredException ex)
        {
            await output.WriteLineAsync(ex.Message); // 次に動かすコマンドの案内なので、標準出力に出す
            return 1;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or Npgsql.NpgsqlException)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            return 1;
        }

        return null;
    }

    /// <summary>
    /// 秘密の値を1行読む。対話の端末（標準入力がリダイレクトされていない）なら、打った文字を表示しない（のぞき見・端末の履歴に残さない。
    /// セキュリティレビュー R-6）。パイプ・リダイレクト・試験の入力はそのまま1行読む。
    /// </summary>
    internal static async Task<string> ReadSecretLineAsync(TextReader input, CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(input, Console.In) || Console.IsInputRedirected)
        {
            return await input.ReadLineAsync(cancellationToken) ?? string.Empty;
        }

        var buffer = new System.Text.StringBuilder();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return buffer.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                buffer.Append(key.KeyChar);
            }
        }
    }

    private static bool IsOperatorCommand(string[] args) =>
        StaffAccountCommands.Matches(args) || RecoveryCommands.Matches(args) || args.Any(a => a is "--migrate" or "--create-tenant" or "--deactivate-tenant" or "--create-initial-admin" or DevelopmentSeed.Command
            or "--export-tenant" or "--import-tenant" or "--activate-tenant" or "--reissue-imported-admin" or "--export-fhir" or SelfApprovalCommand.Name or DevelopmentSeed.GenerateCommand);

    /// <summary>取り込みの時計のずれの幅（分。docs/specs/tenant-import-retry.md 7.3節）。指定がなければ既定。数でない・範囲の外は、何も書かずに断る。</summary>
    private static int ClockToleranceMinutes(string[] args)
    {
        const string Name = "--clock-tolerance-minutes";
        if (!args.Contains(Name, StringComparer.Ordinal))
        {
            return ImportClockTolerance.DefaultMinutes;
        }

        return ValuesAfter(args, Name, 1) is [var text]
               && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && ImportClockTolerance.IsAllowed(minutes)
            ? minutes
            : throw new ArgumentException($"{Name} は {ImportClockTolerance.DefaultMinutes}〜{ImportClockTolerance.MaximumMinutes} の整数（分）で指定してください（何も書いていません）。");
    }

    private static string[]? ValuesAfter(string[] args, string name, int count)
    {
        var index = Array.IndexOf(args, name);
        if (index < 0)
        {
            return null;
        }

        if (args.Length - index - 1 < count)
        {
            throw new ArgumentException($"{name} には {count} 個の値が要ります。");
        }

        return args[(index + 1)..(index + 1 + count)];
    }

    private static string Required(IConfiguration configuration, string name) =>
        configuration.GetConnectionString(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"接続文字列 ConnectionStrings:{name} が設定されていません。");
}
