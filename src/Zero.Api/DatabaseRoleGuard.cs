using Npgsql;

namespace Zero.Api;

/// <summary>
/// 通常の起動時の、実行用のDB利用者の確かめ（ADR-0013「アプリの起動時の確かめ」の1〜4）。当たれば起動を止める。
/// 行単位のセキュリティ（ADR-0015）は、スーパーユーザー・BYPASSRLS・表の所有者には効かないので、その前提が崩れていれば動かさない。
/// 5（所有）と6（直接の付与）は DB 利用者の分離の残りのチケットで足す。
/// </summary>
internal static class DatabaseRoleGuard
{
    internal const string Owner = "zero_owner";
    internal const string AppRole = "zero_app";

    private const string Sql = """
        SELECT
          (SELECT rolsuper OR rolbypassrls OR rolcreaterole OR rolcreatedb OR rolreplication FROM pg_roles WHERE rolname = current_user),
          coalesce((SELECT rolsuper OR rolbypassrls OR rolcreaterole OR rolcreatedb OR rolreplication FROM pg_roles WHERE rolname = 'zero_app'), true),
          ARRAY(SELECT rolname::text FROM pg_roles WHERE pg_has_role(current_user, oid, 'MEMBER') AND rolname <> current_user ORDER BY 1),
          ARRAY(SELECT rolname::text FROM pg_roles WHERE pg_has_role(current_user, oid, 'SET') AND rolname <> current_user ORDER BY 1),
          (SELECT r.rolname::text FROM pg_database d JOIN pg_roles r ON r.oid = d.datdba WHERE d.datname = current_database()),
          current_user::text
        """;

    /// <summary>当たった条件の番号と、ロールの名前だけを例外の文言に出す（表の中身は出さない）。</summary>
    public static async Task EnsureSafeAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(Sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);

        var selfHasAttributes = reader.GetBoolean(0);
        var appHasAttributes = reader.GetBoolean(1);
        var memberOf = reader.GetFieldValue<string[]>(2);
        var canSetTo = reader.GetFieldValue<string[]>(3);
        var databaseOwner = reader.GetString(4);
        var user = reader.GetString(5);

        var problems = new List<string>();
        if (selfHasAttributes || appHasAttributes)
        {
            problems.Add($"1：{user} か {AppRole} が SUPERUSER・BYPASSRLS・CREATEROLE・CREATEDB・REPLICATION のどれかを持つ（または {AppRole} がない）");
        }

        if (memberOf is not [AppRole])
        {
            problems.Add($"2：{user} の所属が {{{AppRole}}} でない（{string.Join(", ", memberOf)}）");
        }

        if (canSetTo.Length > 0)
        {
            problems.Add($"3：{user} が SET ROLE で切り替えられる役割がある（{string.Join(", ", canSetTo)}）");
        }

        if (databaseOwner == user || memberOf.Contains(databaseOwner, StringComparer.Ordinal))
        {
            problems.Add($"4：DBの所有者（{databaseOwner}）が {user} かその所属先");
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                "実行用のDB利用者（ConnectionStrings:Zero）が ADR-0013 の条件に合わないため、起動を止めます。" + string.Join(" / ", problems));
        }
    }

    /// <summary>Development・Testing 以外で、実行用の起動に移行用・管理用の接続文字列が渡っていたら止める（ADR-0013）。</summary>
    public static void EnsureNoExtraCredentials(IConfiguration configuration, IHostEnvironment environment)
    {
        if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            return;
        }

        foreach (var name in new[] { "ZeroMigration", "ZeroAdmin" })
        {
            if (!string.IsNullOrWhiteSpace(configuration.GetConnectionString(name)))
            {
                throw new InvalidOperationException($"通常の起動に ConnectionStrings:{name} が設定されています。実行用のコンテナには ConnectionStrings:Zero だけを渡します（ADR-0013）。");
            }
        }
    }
}
