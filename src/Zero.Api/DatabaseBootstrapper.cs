using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Zero.Api;

/// <summary>
/// DBの初期化（--bootstrap-db。ADR-0013「初期化」、docs/specs/db-roles.md 3.2節）。管理用の接続で、ロールとDB単位の権限をそろえる。
/// 何度実行しても同じ結果になる。表ごとの権限は扱わない（各モジュールの移行が与える）。
/// SQL はすべて定数の文字列で、値はパラメータ（set_config）で渡し、識別子は DB の側で format('%I') により引用する。
/// </summary>
internal static class DatabaseBootstrapper
{
    /// <summary>ADR-0013 で作る（作る予定の）ロール。DBの所有者がこのどれかなら、何も変えずに止める。</summary>
    internal static readonly string[] ManagedRoles = ["zero_owner", "zero_app", "zero_app_login", "zero_backup", "zero_purge", "zero_purge_login"];

    /// <param name="Backup">バックアップを取る役割 zero_backup のパスワード。なければ、その役割はログインできない（docs/specs/db-backup-restore.md 3.2、#1643）。</param>
    internal sealed record Passwords(string? Owner, string? App, string? Backup = null);

    /// <summary>
    /// ロールの属性・所属・パスワード（サーバー全体に効く部分）。パスワードのないログインする役割は NOLOGIN にする。
    /// 所属は zero_app_login → zero_app と zero_backup → pg_read_all_data（どちらも ADMIN FALSE, INHERIT TRUE, SET FALSE）と、zero_owner → zero_app
    /// （ADMIN FALSE, INHERIT FALSE, SET TRUE。取り込みが、データを入れる間だけ実行用の役割に切り替えるため。ADR-0069、docs/specs/tenant-import-retry.md 6.2節）の
    /// 3つだけにそろえ、ほかの所属は取り除く。
    /// BYPASSRLS を持つのは zero_backup だけ（全医療機関の行を読まないと写しに行が欠けるため。db-backup-restore.md 3.2）。守りの本体は書き込みの権限がないことで、
    /// default_transaction_read_only は利用者が外せる二重の守り。
    /// </summary>
    private const string EnsureRolesSql = """
        DO $bootstrap$
        DECLARE
          spec record;
          verifier text;
        BEGIN
          FOR spec IN SELECT * FROM (VALUES
              ('zero_owner', 'zero_bootstrap.owner_verifier', 'NOBYPASSRLS'),
              ('zero_app', NULL, 'NOBYPASSRLS'),
              ('zero_app_login', 'zero_bootstrap.app_verifier', 'NOBYPASSRLS'),
              ('zero_backup', 'zero_bootstrap.backup_verifier', 'BYPASSRLS')) AS s(name, verifier_setting, row_security)
          LOOP
            verifier := CASE WHEN spec.verifier_setting IS NULL THEN '' ELSE coalesce(current_setting(spec.verifier_setting, true), '') END;
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = spec.name) THEN
              BEGIN
                EXECUTE format('CREATE ROLE %I NOLOGIN', spec.name);
              EXCEPTION WHEN duplicate_object THEN
                NULL; -- 同時に作られた（42710）。既にあるとして続ける。
              END;
            END IF;
            EXECUTE format('ALTER ROLE %I NOSUPERUSER NOCREATEDB NOCREATEROLE %s NOREPLICATION INHERIT %s',
                           spec.name, spec.row_security, CASE WHEN verifier = '' THEN 'NOLOGIN' ELSE 'LOGIN' END);
            IF verifier <> '' THEN
              EXECUTE format('ALTER ROLE %I PASSWORD %L', spec.name, verifier);
            END IF;
          END LOOP;

          FOR spec IN
            SELECT g.rolname AS granted, m.rolname AS member, gr.rolname AS grantor
            FROM pg_auth_members a
            JOIN pg_roles g ON g.oid = a.roleid
            JOIN pg_roles m ON m.oid = a.member
            JOIN pg_roles gr ON gr.oid = a.grantor
            WHERE m.rolname IN ('zero_owner', 'zero_app', 'zero_app_login', 'zero_backup')
          LOOP
            EXECUTE format('REVOKE %I FROM %I GRANTED BY %I', spec.granted, spec.member, spec.grantor);
          END LOOP;
          GRANT zero_app TO zero_app_login WITH ADMIN FALSE, INHERIT TRUE, SET FALSE;
          GRANT pg_read_all_data TO zero_backup WITH ADMIN FALSE, INHERIT TRUE, SET FALSE;
          ALTER ROLE zero_backup SET default_transaction_read_only = on;
          GRANT zero_app TO zero_owner WITH ADMIN FALSE, INHERIT FALSE, SET TRUE;
        END
        $bootstrap$;
        """;

    /// <summary>DB単位の権限（DBを作るたびに要る部分）。PUBLIC の権限を取り消し、zero_owner・zero_app・zero_backup に CONNECT、zero_owner に CREATE。</summary>
    private const string ConfigureDatabaseSql = """
        DO $bootstrap$
        BEGIN
          EXECUTE format('REVOKE ALL ON DATABASE %I FROM PUBLIC', current_database());
          EXECUTE format('GRANT CONNECT ON DATABASE %I TO zero_owner, zero_app, zero_backup', current_database());
          EXECUTE format('GRANT CREATE ON DATABASE %I TO zero_owner', current_database());
          REVOKE ALL ON SCHEMA public FROM PUBLIC;
        END
        $bootstrap$;
        """;

    private const string DatabaseOwnerSql = """
        SELECT r.rolname FROM pg_database d JOIN pg_roles r ON r.oid = d.datdba WHERE d.datname = current_database()
        """;

    /// <summary>初期化のすべて（DBの所有者の確かめ → ロール → DB単位の権限）。</summary>
    public static async Task RunAsync(string adminConnectionString, Passwords passwords, CancellationToken cancellationToken)
    {
        await EnsureDatabaseOwnerIsNotManagedAsync(adminConnectionString, cancellationToken);
        await EnsureRolesAsync(adminConnectionString, passwords, cancellationToken);
        await ConfigureDatabaseAsync(adminConnectionString, cancellationToken);
    }

    /// <summary>DBの所有者が ADR-0013 で作るロールなら止める（P15・P16）。</summary>
    public static async Task EnsureDatabaseOwnerIsNotManagedAsync(string adminConnectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(DatabaseOwnerSql, connection);
        var owner = (string?)await command.ExecuteScalarAsync(cancellationToken);
        if (owner is not null && ManagedRoles.Contains(owner, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                $"DBの所有者が {owner} です。何も変えずに止めます。ALTER DATABASE … OWNER TO <管理用の利用者> で所有者を管理用に移してください（ADR-0013）。");
        }
    }

    public static async Task EnsureRolesAsync(string adminConnectionString, Passwords passwords, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(passwords);
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var set = new NpgsqlCommand(
                         "SELECT set_config('zero_bootstrap.owner_verifier', @owner, true), set_config('zero_bootstrap.app_verifier', @app, true), set_config('zero_bootstrap.backup_verifier', @backup, true)",
                         connection, transaction))
        {
            set.Parameters.AddWithValue("owner", passwords.Owner is null ? string.Empty : ScramSha256Verifier(passwords.Owner));
            set.Parameters.AddWithValue("app", passwords.App is null ? string.Empty : ScramSha256Verifier(passwords.App));
            set.Parameters.AddWithValue("backup", passwords.Backup is null ? string.Empty : ScramSha256Verifier(passwords.Backup));
            await set.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var command = new NpgsqlCommand(EnsureRolesSql, connection, transaction))
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public static async Task ConfigureDatabaseAsync(string adminConnectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(ConfigureDatabaseSql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// パスワードを環境変数（ZERO_DB_OWNER_PASSWORD・ZERO_DB_APP_PASSWORD・ZERO_DB_BACKUP_PASSWORD）か、_FILE の付いた名前で指すファイルから読む。
    /// 起動引数では受け取らない（プロセスの一覧に出るため）。
    /// </summary>
    public static Passwords ReadPasswordsFromEnvironment() =>
        new(ReadSecret("ZERO_DB_OWNER_PASSWORD"), ReadSecret("ZERO_DB_APP_PASSWORD"), ReadSecret("ZERO_DB_BACKUP_PASSWORD"));

    private static string? ReadSecret(string name)
    {
        if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
        {
            return value;
        }

        return Environment.GetEnvironmentVariable(name + "_FILE") is { Length: > 0 } path ? File.ReadAllText(path).TrimEnd('\r', '\n') : null;
    }

    /// <summary>
    /// PostgreSQL の SCRAM-SHA-256 の検証子（RFC 5802・7677 の StoredKey と ServerKey）を作る。平文をサーバーに送らず、記録に残さないため。
    /// PostgreSQL はパスワードに SASLprep をかけるので、正規化で変わりうる文字を避け、印字できる ASCII に限る。
    /// </summary>
    internal static string ScramSha256Verifier(string password)
    {
        if (password.Length == 0 || password.Any(c => c < 0x21 || c > 0x7e))
        {
            throw new ArgumentException("DBのパスワードは、空白を含まない印字できる半角英数字・記号にしてください。", nameof(password));
        }

        const int iterations = 4096;
        var salt = RandomNumberGenerator.GetBytes(16);
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        var clientKey = HMACSHA256.HashData(salted, "Client Key"u8);
        var storedKey = SHA256.HashData(clientKey);
        var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
        return $"SCRAM-SHA-256${iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
    }
}
