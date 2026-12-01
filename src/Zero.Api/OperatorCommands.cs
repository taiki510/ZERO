using Zero.Modules.Tenancy;

namespace Zero.Api;

/// <summary>
/// 運用者の手順（起動の引数）。HTTP の API にしない。
/// <list type="bullet">
/// <item><c>--bootstrap-db</c>：DBの初期化（ConnectionStrings:ZeroAdmin。パスワードは環境変数。ADR-0013）</item>
/// <item><c>--migrate</c>：スキーマの移行（ConnectionStrings:ZeroMigration）</item>
/// <item><c>--create-tenant &lt;医療機関コード&gt; &lt;表示名&gt;</c>：医療機関を作る（ConnectionStrings:ZeroMigration。docs/specs/tenant-isolation.md 3.4節）</item>
/// <item><c>--deactivate-tenant &lt;医療機関コード&gt;</c>：医療機関を無効にする（削除はしない）</item>
/// </list>
/// </summary>
internal static class OperatorCommands
{
    /// <summary>引数が運用者の手順なら実行して終了コードを返す。そうでなければ null（通常の起動）。</summary>
    public static async Task<int?> TryRunAsync(string[] args, IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        try
        {
            if (args.Contains("--bootstrap-db", StringComparer.Ordinal))
            {
                await DatabaseBootstrapper.RunAsync(Required(configuration, "ZeroAdmin"), DatabaseBootstrapper.ReadPasswordsFromEnvironment(), cancellationToken);
                await Console.Out.WriteLineAsync("初期化しました（zero_owner・zero_app・zero_app_login と、このDBの権限）。");
                return 0;
            }

            if (args.Contains("--migrate", StringComparer.Ordinal))
            {
                await DatabaseMigrator.MigrateAllAsync(configuration, cancellationToken);
                await Console.Out.WriteLineAsync("移行しました。");
                return 0;
            }

            if (ValuesAfter(args, "--create-tenant", 2) is { } create)
            {
                var id = await TenancyModule.CreateTenantAsync(Required(configuration, "ZeroMigration"), TenantCode.Parse(create[0]), create[1], cancellationToken);
                await Console.Out.WriteLineAsync($"医療機関を作りました：{id}");
                return 0;
            }

            if (ValuesAfter(args, "--deactivate-tenant", 1) is { } deactivate)
            {
                var found = await TenancyModule.DeactivateTenantAsync(Required(configuration, "ZeroMigration"), TenantCode.Parse(deactivate[0]), cancellationToken);
                await Console.Out.WriteLineAsync(found ? "医療機関を無効にしました。" : "その医療機関コードは見つかりません。");
                return found ? 0 : 1;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or Npgsql.NpgsqlException)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            return 1;
        }

        return null;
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
