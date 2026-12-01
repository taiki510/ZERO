using Npgsql;

namespace Zero.Api;

/// <summary>
/// 本番の構成で、開発用DBの資格情報（deploy/compose.yaml に書いてある値）を使わせない（NFR-060 の2）。
/// Development・Testing 以外の環境で、接続文字列か初期化のパスワードに開発用の値が入っていたら、起動・運用者の手順を止める。
/// 値は記録に出さない（どの設定の名前に当たったかだけを出す）。
/// 開発用の値の一覧は compose.yaml と同じであることを試験（DevelopmentCredentialGuardTests）が確かめる。
/// </summary>
internal static class DevelopmentCredentialGuard
{
    /// <summary>deploy/compose.yaml の開発用DBのパスワード（管理用・所有者・実行用）。</summary>
    internal static readonly string[] DevelopmentPasswords = ["zero_dev", "zero_owner_dev", "zero_app_dev"];

    private static readonly string[] ConnectionStringNames = ["Zero", "ZeroMigration", "ZeroAdmin"];

    /// <summary>
    /// <paramref name="otherSecrets"/> は、接続文字列のほかに確かめる値（初期化で設定するロールのパスワード：名前と値）。
    /// </summary>
    public static void EnsureNotUsed(IConfiguration configuration, IHostEnvironment environment, params (string Name, string? Value)[] otherSecrets)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            return;
        }

        var hits = new List<string>();
        foreach (var name in ConnectionStringNames)
        {
            if (configuration.GetConnectionString(name) is { Length: > 0 } value && IsDevelopmentPassword(PasswordOf(value)))
            {
                hits.Add($"ConnectionStrings:{name}");
            }
        }

        foreach (var (name, value) in otherSecrets)
        {
            if (IsDevelopmentPassword(value))
            {
                hits.Add(name);
            }
        }

        if (hits.Count > 0)
        {
            throw new InvalidOperationException(
                $"環境 {environment.EnvironmentName} で、開発用DBの資格情報（deploy/compose.yaml の値）が使われています：{string.Join("、", hits)}。" +
                "本番の構成では使えません（NFR-060 の2）。開発用の構成なら ASPNETCORE_ENVIRONMENT=Development で起動してください。");
        }
    }

    private static string? PasswordOf(string connectionString)
    {
        try
        {
            return new NpgsqlConnectionStringBuilder(connectionString).Password;
        }
        catch (ArgumentException)
        {
            return null; // 読めない接続文字列は、接続のときに失敗する
        }
    }

    private static bool IsDevelopmentPassword(string? password) =>
        password is not null && DevelopmentPasswords.Contains(password.Trim(), StringComparer.Ordinal);
}
