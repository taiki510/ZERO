using Npgsql;
using Zero.Kernel.Data;

namespace Zero.Api;

/// <summary>
/// 通常の起動時の、実行用のDB利用者の確かめ（ADR-0013「アプリの起動時の確かめ」の1〜6）と、
/// 医療機関の設定（Kernel の TenantSessionDefaults）に既定値が入っていないことの確かめ（docs/specs/tenant-isolation.md 3.2節）。当たれば起動を止める。
/// 行単位のセキュリティ（ADR-0015）は、スーパーユーザー・BYPASSRLS・表の所有者には効かないので、その前提が崩れていれば動かさない。
/// 6 には、権限の一覧（テストのコード）がなくても決まる「zero_app にどの表にも与えない権限」も含める（docs/specs/db-roles.md 7節）。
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

    /// <summary>
    /// 5：接続した利用者か zero_app が、接続したDBの中で所有するもの。pg_shdepend の所有の依存（種類を問わない）に、
    /// スキーマ・表など・関数・型の所有者の列を重ねて調べる。名前だけを返す。
    /// </summary>
    private const string OwnedSql = """
        WITH who AS (SELECT oid FROM pg_roles WHERE rolname IN (current_user, 'zero_app'))
        SELECT DISTINCT pg_describe_object(o.classid, o.objid, 0) FROM (
          SELECT d.classid, d.objid FROM pg_shdepend d
          WHERE d.dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
            AND d.deptype = 'o' AND d.refclassid = 'pg_authid'::regclass AND d.refobjid IN (SELECT oid FROM who)
          UNION SELECT 'pg_namespace'::regclass, oid FROM pg_namespace WHERE nspowner IN (SELECT oid FROM who)
          UNION SELECT 'pg_class'::regclass, oid FROM pg_class WHERE relowner IN (SELECT oid FROM who)
          UNION SELECT 'pg_proc'::regclass, oid FROM pg_proc WHERE proowner IN (SELECT oid FROM who)
          UNION SELECT 'pg_type'::regclass, oid FROM pg_type WHERE typowner IN (SELECT oid FROM who)
        ) o
        ORDER BY 1
        """;

    /// <summary>
    /// 6：直接の付与。対象のスキーマ（pg_・information_schema 以外。public を含む）と、その中の表・順序・列・関数について、
    /// 接続した利用者か PUBLIC（受け手の番号0）への付与。権限の配列が NULL のものは acldefault で既定の権限に置き換える（P3・P18）。
    /// あわせて、接続した利用者が権限の配列に現れるもの（pg_shdepend の権限の依存。スキーマの外も含む）、DBへの CREATE・TEMPORARY、
    /// zero_app にどの表にも与えない権限（TRUNCATE・REFERENCES・TRIGGER・MAINTAIN、列単位の付与、順序の権限、スキーマの CREATE、
    /// ビューの INSERT・UPDATE・DELETE、public スキーマへのどの権限も）。
    /// </summary>
    private const string GrantsSql = """
        WITH me AS (SELECT oid FROM pg_roles WHERE rolname = current_user),
        app AS (SELECT oid FROM pg_roles WHERE rolname = 'zero_app'),
        target AS (SELECT oid, nspname, nspowner, nspacl FROM pg_namespace WHERE nspname NOT LIKE 'pg\_%' AND nspname <> 'information_schema'),
        rel AS (
          SELECT c.oid, c.relkind, c.relowner, c.relacl, format('%I.%I', t.nspname, c.relname) AS name
          FROM pg_class c JOIN target t ON t.oid = c.relnamespace
          WHERE c.relkind IN ('r', 'p', 'v', 'm', 'f', 'S')),
        grants AS (
          SELECT 'schema ' || quote_ident(t.nspname) AS object, a.grantee, a.privilege_type
          FROM target t CROSS JOIN LATERAL aclexplode(coalesce(t.nspacl, acldefault('n', t.nspowner))) a
          UNION ALL
          SELECT CASE r.relkind WHEN 'S' THEN 'sequence ' WHEN 'v' THEN 'view ' ELSE 'table ' END || r.name, a.grantee, a.privilege_type
          FROM rel r CROSS JOIN LATERAL aclexplode(coalesce(r.relacl, acldefault((CASE r.relkind WHEN 'S' THEN 's' ELSE 'r' END)::"char", r.relowner))) a
          UNION ALL
          SELECT 'column ' || r.name || '.' || quote_ident(at.attname), a.grantee, a.privilege_type
          FROM rel r JOIN pg_attribute at ON at.attrelid = r.oid AND at.attacl IS NOT NULL
          CROSS JOIN LATERAL aclexplode(at.attacl) a
          UNION ALL
          SELECT 'function ' || p.oid::regprocedure::text, a.grantee, a.privilege_type
          FROM pg_proc p JOIN target t ON t.oid = p.pronamespace
          CROSS JOIN LATERAL aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a)
        SELECT format('%s：%s に %s', g.object, CASE WHEN g.grantee = 0 THEN 'PUBLIC' ELSE current_user::text END, g.privilege_type)
        FROM grants g WHERE g.grantee = 0 OR g.grantee IN (SELECT oid FROM me)
        UNION
        SELECT format('%s：%s が権限の配列に現れる', pg_describe_object(d.classid, d.objid, 0), current_user)
        FROM pg_shdepend d
        WHERE d.dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
          AND d.deptype = 'a' AND d.refclassid = 'pg_authid'::regclass AND d.refobjid IN (SELECT oid FROM me)
        UNION
        SELECT format('database：%s が %s を持つ', current_user, p)
        FROM unnest(ARRAY['CREATE', 'TEMPORARY']) p
        WHERE has_database_privilege(current_user, current_database(), p)
        UNION
        SELECT format('%s：zero_app に %s', g.object, g.privilege_type)
        FROM grants g
        WHERE g.grantee IN (SELECT oid FROM app)
          AND (g.object LIKE 'column %' OR g.object LIKE 'sequence %' OR g.object = 'schema public'
               OR ((g.object LIKE 'table %' OR g.object LIKE 'view %') AND g.privilege_type IN ('TRUNCATE', 'REFERENCES', 'TRIGGER', 'MAINTAIN'))
               OR (g.object LIKE 'view %' AND g.privilege_type IN ('INSERT', 'UPDATE', 'DELETE'))
               OR (g.object LIKE 'schema %' AND g.privilege_type = 'CREATE'))
        ORDER BY 1
        """;

    /// <summary>
    /// 条件7で確かめる追記だけの表：監査ログ（<see cref="Zero.Modules.Audit.AuditModule.AppendOnlyTables"/>）と、診療録の記録・確定した版
    /// （<see cref="Zero.Modules.Records.RecordsModule.AppendOnlyTables"/>。docs/specs/visit-flow.md 5.2節、ADR-0024）と、会計連携の台帳の5つの表
    /// （<see cref="Zero.Modules.BillingLink.BillingLinkModule.AppendOnlyTables"/>。visit-flow.md 5.3節）と、医療機関の届け出た情報の版
    /// （<see cref="Zero.Modules.Access.AccessModule.AppendOnlyTables"/>。#910、docs/specs/prescription-slips.md 5.1）と、問診の確定版
    /// （<see cref="Zero.Modules.Reception.ReceptionModule.AppendOnlyTables"/>。#546、docs/specs/questionnaire-intake.md 5節）と、
    /// 文書の様式の版・確定した版・破棄・取消など（<see cref="Zero.Modules.Documents.DocumentsModule.AppendOnlyTables"/>。#550、docs/specs/documents.md 5.1）と、
    /// 環境の記録と門の確かめ（Platform・Tenancy・Access・Patients の AppendOnlyTables。#1643、docs/specs/db-backup-restore.md 5節。これらは INSERT もアプリに与えない）。
    /// </summary>
    internal static IReadOnlyList<string> AppendOnlyTables { get; } =
        [.. Zero.Modules.Audit.AuditModule.AppendOnlyTables, .. Zero.Modules.Records.RecordsModule.AppendOnlyTables, .. Zero.Modules.Orders.OrdersModule.AppendOnlyTables, .. Zero.Modules.BillingLink.BillingLinkModule.AppendOnlyTables,
         .. Zero.Modules.Access.AccessModule.AppendOnlyTables, .. Zero.Modules.Reception.ReceptionModule.AppendOnlyTables,
         .. Zero.Modules.Documents.DocumentsModule.AppendOnlyTables,
         .. Zero.Modules.Platform.PlatformModule.AppendOnlyTables, .. Zero.Modules.Tenancy.TenancyModule.AppendOnlyTables, .. Zero.Modules.Patients.PatientsModule.AppendOnlyTables];

    /// <summary>
    /// 7：追記だけの表（<see cref="AppendOnlyTables"/>：監査ログと、診療録の記録・確定した版）に、zero_app が UPDATE（列単位を含む）・DELETE・TRUNCATE・TRIGGER のどれかを持つ。
    /// TRUNCATE と TRIGGER は6でも直接の付与を止めるが、ロールの継承で持つ場合も、ここで表ごとに確かめる（PR #140 のコードレビュー 推奨1）。
    /// 表の名前はモジュールのコード（関門の外のテストのコードではない）から渡す（#105 の申し送りを #86 で見直した。docs/specs/audit-integrity-chain.md 12節）。
    /// まだ移行していない表は飛ばす。
    /// </summary>
    private const string AppendOnlySql = """
        SELECT format('table %s：zero_app に %s', t, p)
        FROM unnest(@tables::text[]) AS t CROSS JOIN unnest(ARRAY['UPDATE', 'DELETE', 'TRUNCATE', 'TRIGGER']) AS p
        WHERE to_regclass(t) IS NOT NULL
          AND CASE p WHEN 'UPDATE' THEN has_any_column_privilege('zero_app', t, 'UPDATE') ELSE has_table_privilege('zero_app', t, p) END
        ORDER BY 1
        """;

    /// <summary>当たった条件の番号と、ロールの名前だけを例外の文言に出す（表の中身は出さない）。</summary>
    public static async Task EnsureSafeAsync(string connectionString, CancellationToken cancellationToken)
    {
        // 新しい接続で確かめる（プールの使い回しでなく、接続の既定値がそのまま見える接続）。
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        // 医療機関の設定の既定値は、他の照会より先に、開いたばかりの接続で見る。
        var hasDefaultTenant = await TenantSessionDefaults.HasDefaultTenantAsync(connection, cancellationToken);

        bool selfHasAttributes, appHasAttributes;
        string[] memberOf, canSetTo;
        string databaseOwner, user;
        await using (var command = new NpgsqlCommand(Sql, connection))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            selfHasAttributes = reader.GetBoolean(0);
            appHasAttributes = reader.GetBoolean(1);
            memberOf = reader.GetFieldValue<string[]>(2);
            canSetTo = reader.GetFieldValue<string[]>(3);
            databaseOwner = reader.GetString(4);
            user = reader.GetString(5);
        }

        var owned = await ReadNamesAsync(connection, OwnedSql, cancellationToken);
        var grants = await ReadNamesAsync(connection, GrantsSql, cancellationToken);
        var appendOnly = new List<string>();
        await using (var command = new NpgsqlCommand(AppendOnlySql, connection))
        {
            command.Parameters.AddWithValue("tables", AppendOnlyTables.ToArray());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                appendOnly.Add(reader.GetString(0));
            }
        }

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

        if (owned.Count > 0)
        {
            problems.Add($"5：{user} か {AppRole} が所有するものがある（{string.Join(", ", owned)}）");
        }

        if (grants.Count > 0)
        {
            problems.Add($"6：直接の付与か、{AppRole} にどの表にも与えない権限がある（{string.Join(", ", grants)}）");
        }

        if (appendOnly.Count > 0)
        {
            problems.Add($"7：追記だけの表（監査ログ）に {AppRole} が UPDATE・DELETE・TRUNCATE・TRIGGER のどれかを持つ（{string.Join(", ", appendOnly)}）");
        }

        if (hasDefaultTenant)
        {
            problems.Add("医療機関の設定：新しい接続で医療機関の設定に既定値が入っている（ALTER ROLE/DATABASE … SET・接続文字列の Options・PGOPTIONS。値は記録に出さない）");
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                "実行用のDB利用者（ConnectionStrings:Zero）が ADR-0013 の条件に合わないため、起動を止めます。" + string.Join(" / ", problems));
        }
    }

    private static async Task<List<string>> ReadNamesAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        var names = new List<string>();
// CA2100 抑制の理由：sql の呼び出し元は、このクラスの定数 OwnedSql・GrantsSql だけ。外からの入力は入らない。
#pragma warning disable CA2100
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    /// <summary>Development・Testing 以外で、実行用の起動に移行用・管理用・バックアップ用の接続文字列が渡っていたら止める（ADR-0013、db-backup-restore.md 3.2）。</summary>
    public static void EnsureNoExtraCredentials(IConfiguration configuration, IHostEnvironment environment)
    {
        if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            return;
        }

        foreach (var name in new[] { "ZeroMigration", "ZeroAdmin", "ZeroBackup" })
        {
            if (!string.IsNullOrWhiteSpace(configuration.GetConnectionString(name)))
            {
                throw new InvalidOperationException($"通常の起動に ConnectionStrings:{name} が設定されています。実行用のコンテナには ConnectionStrings:Zero だけを渡します（ADR-0013）。");
            }
        }
    }
}
