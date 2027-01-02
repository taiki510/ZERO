using Npgsql;

namespace Zero.Api;

/// <summary>
/// 本番の構成で、開発用DBの資格情報（deploy/compose.yaml に書いてある値）を使わせない（NFR-060 の2）。
/// Development・Testing 以外の環境で、接続文字列か初期化のパスワードに開発用の値が入っていたら、起動・運用者の手順を止める。
/// 値は記録に出さない（どの設定の名前に当たったかだけを出す）。
/// 開発用の値の一覧は compose.yaml と同じであることを試験（DevelopmentCredentialGuardTests）が確かめる。
/// <para>
/// 手元の compose（<c>--profile app</c>）は、Development ではなく専用の環境名 <see cref="LocalComposeEnvironment"/> で動かす
/// （authentication.md 10節）。この確かめだけがその環境名を許し、<see cref="DatabaseRoleGuard.EnsureNoExtraCredentials"/> などの
/// ほかの確かめは本番と同じに効く。Development にすると、実行用の起動に移行用・管理用の接続文字列が紛れ込んでも止まらず、
/// 開発者向けの例外ページも有効になるため。
/// </para>
/// </summary>
internal static class DevelopmentCredentialGuard
{
    /// <summary>手元の deploy/compose.yaml で動かすときの環境名。開発用DBの資格情報だけを許し、ほかは本番と同じに扱う。</summary>
    public const string LocalComposeEnvironment = "LocalCompose";

    /// <summary>deploy/compose.yaml の開発用DBのパスワード（管理用・所有者・実行用）。</summary>
    internal static readonly string[] DevelopmentPasswords = [AdminDevelopmentPassword, OwnerDevelopmentPassword, AppDevelopmentPassword];

    /// <summary>管理用（スーパーユーザー）の開発用パスワード。行単位のセキュリティが効かないので、アプリの書き込みには使わせない。</summary>
    internal const string AdminDevelopmentPassword = "zero_dev";

    /// <summary>所有者（zero_owner）の開発用パスワード。</summary>
    internal const string OwnerDevelopmentPassword = "zero_owner_dev";

    /// <summary>実行用（zero_app_login）の開発用パスワード（#845 のレビュー R2：位置で取らず名前を付ける）。</summary>
    internal const string AppDevelopmentPassword = "zero_app_dev";

    private static readonly string[] ConnectionStringNames = ["Zero", "ZeroMigration", "ZeroAdmin", "ZeroBackup"];

    /// <summary>
    /// <paramref name="otherSecrets"/> は、接続文字列のほかに確かめる値（初期化で設定するロールのパスワード：名前と値）。
    /// </summary>
    public static void EnsureNotUsed(IConfiguration configuration, IHostEnvironment environment, params (string Name, string? Value)[] otherSecrets)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.IsDevelopment() || environment.IsEnvironment("Testing") || environment.IsEnvironment(LocalComposeEnvironment))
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
                "本番の構成では使えません（NFR-060 の2）。手元の deploy/compose.yaml なら ASPNETCORE_ENVIRONMENT=" + LocalComposeEnvironment + "、dotnet run なら Development で起動してください。");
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
