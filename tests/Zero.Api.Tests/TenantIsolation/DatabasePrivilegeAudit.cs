using Npgsql;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 権限の一覧との完全一致などの試験（docs/specs/db-roles.md 6.2節）の調べ方。PostgreSQL のカタログを読み、違反を文字列の一覧で返す
/// （空なら適合）。試験は、正しい状態で空になることと、わざと崩した状態で当たることの両方を確かめる（調べ方が空振りしていないことの確認）。
/// 調べる役割は zero_app・zero_app_login・PUBLIC の3つ（ADR-0013「試験の形」）。接続は管理用か所有者で、カタログが読めればよい。
/// 対象のスキーマ：pg_ で始まるもの・information_schema 以外すべて（モジュールのスキーマと public）。
/// </summary>
internal static class DatabasePrivilegeAudit
{
    internal static readonly string[] Roles = ["zero_app", "zero_app_login", "public"];
    internal static readonly string[] TablePrivileges = ["SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER", "MAINTAIN"];
    internal static readonly string[] ColumnPrivileges = ["SELECT", "INSERT", "UPDATE", "REFERENCES"];

    private const string InScope = "n.nspname NOT LIKE 'pg\\_%' AND n.nspname <> 'information_schema'";

    /// <summary>監査ログ・確定版・保存期間あり、のいずれかを持つ表だけを抜く。</summary>
    private static readonly string[] Special = [DatabasePrivilegeManifest.Audit, DatabasePrivilegeManifest.Finalized, DatabasePrivilegeManifest.Retention];

    internal static IReadOnlyDictionary<string, string[]> CharactersOf(IReadOnlyDictionary<string, DatabasePrivilegeManifest.TableEntry> tables) =>
        tables.Where(t => t.Value.Characters.Length > 0).ToDictionary(t => t.Key, t => t.Value.Characters, StringComparer.Ordinal);

    internal static async Task<List<object?[]>> RowsAsync(NpgsqlConnection c, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }

        return rows;
    }

    private static async Task<List<string>> StringsAsync(NpgsqlConnection c, string sql) =>
        (await RowsAsync(c, sql)).Select(r => (string)r[0]!).ToList();

    /// <summary>期待する権限の集合。zero_app_login は zero_app と同じ（受け継ぐ）、PUBLIC は空。</summary>
    private static string[] Expected(string role, string[] appPrivileges) => role == "public" ? [] : appPrivileges;

    // ---- 役割（サーバー全体の属性・所属）-------------------------------------------------------------

    /// <summary>実行用の利用者の属性・所属・DBの所有者（6.2節の「属性」「所属」）。</summary>
    internal static async Task<List<string>> RoleViolationsAsync(NpgsqlConnection c)
    {
        var v = new List<string>();
        foreach (var r in await RowsAsync(c, """
                     SELECT rolname, rolsuper, rolbypassrls, rolcreaterole, rolcreatedb, rolreplication
                     FROM pg_roles WHERE rolname IN ('zero_app_login', 'zero_app')
                     """))
        {
            string[] names = ["rolsuper", "rolbypassrls", "rolcreaterole", "rolcreatedb", "rolreplication"];
            for (var i = 0; i < names.Length; i++)
                if ((bool)r[i + 1]!) v.Add($"role {r[0]}：{names[i]} が真");
        }

        // 所属の集合（自分自身を除く）。pg_has_role は暗黙の所属（DBの所有者など）も含む。
        async Task<string> MembersAsync(string role) => string.Join(",", await StringsAsync(c, $"""
                SELECT r.rolname FROM pg_roles r
                WHERE r.rolname <> '{role}' AND pg_has_role('{role}', r.oid, 'MEMBER') ORDER BY 1
                """));
        var loginMembers = await MembersAsync("zero_app_login");
        var appMembers = await MembersAsync("zero_app");
        if (loginMembers != "zero_app") v.Add($"role zero_app_login：所属の集合が {{{loginMembers}}}（期待は {{zero_app}}）");
        if (appMembers != string.Empty) v.Add($"role zero_app：所属の集合が空でない {{{appMembers}}}");

        foreach (var r in await RowsAsync(c, """
                     SELECT admin_option, inherit_option, set_option FROM pg_auth_members
                     WHERE roleid = 'zero_app'::regrole AND member = 'zero_app_login'::regrole
                     """))
        {
            if ((bool)r[0]! || !(bool)r[1]! || (bool)r[2]!) v.Add($"zero_app → zero_app_login の所属の選択肢が ADMIN {r[0]}・INHERIT {r[1]}・SET {r[2]}（期待は false・true・false）");
        }

        // 所有者は、取り込みがデータを入れる間だけ zero_app に切り替える（#1634、ADR-0069）。受け継がず（INHERIT FALSE）、切り替えるだけ。ほかの所属は持たない。
        var owners = await RowsAsync(c, """
            SELECT g.rolname, a.admin_option, a.inherit_option, a.set_option FROM pg_auth_members a JOIN pg_roles g ON g.oid = a.roleid
            WHERE a.member = 'zero_owner'::regrole ORDER BY 1
            """);
        var ownerMembership = string.Join("・", owners.Select(r => $"{r[0]}（ADMIN {r[1]}・INHERIT {r[2]}・SET {r[3]}）"));
        if (ownerMembership != "zero_app（ADMIN False・INHERIT False・SET True）") v.Add($"role zero_owner：所属が {{{ownerMembership}}}（期待は zero_app だけで、ADMIN false・INHERIT false・SET true）");

        foreach (var owner in await StringsAsync(c, """
                     SELECT r.rolname FROM pg_database d JOIN pg_roles r ON r.oid = d.datdba
                     WHERE d.datname = current_database()
                       AND r.rolname IN ('zero_owner', 'zero_app', 'zero_app_login', 'zero_purge', 'zero_purge_login')
                     """))
            v.Add($"DBの所有者が {owner}");
        return v;
    }

    // ---- 所有 -------------------------------------------------------------------------------------

    /// <summary>対象のスキーマ（public を除く）とその中の表・順序・関数・型の所有者が zero_owner。zero_app_login・zero_app は何も所有しない。</summary>
    internal static async Task<List<string>> OwnershipViolationsAsync(NpgsqlConnection c)
    {
        var v = new List<string>();
        v.AddRange(await StringsAsync(c, $"""
            SELECT 'schema ' || n.nspname || ' の所有者が ' || pg_get_userbyid(n.nspowner) FROM pg_namespace n
            WHERE {InScope} AND n.nspname <> 'public' AND pg_get_userbyid(n.nspowner) <> 'zero_owner'
            """));
        v.AddRange(await StringsAsync(c, $"""
            SELECT 'relation ' || n.nspname || '.' || c.relname || ' の所有者が ' || pg_get_userbyid(c.relowner)
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE {InScope} AND n.nspname <> 'public' AND c.relkind IN ('r','p','v','m','f','S') AND pg_get_userbyid(c.relowner) <> 'zero_owner'
            """));
        v.AddRange(await StringsAsync(c, $"""
            SELECT 'function ' || n.nspname || '.' || p.proname || ' の所有者が ' || pg_get_userbyid(p.proowner)
            FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE {InScope} AND n.nspname <> 'public' AND pg_get_userbyid(p.proowner) <> 'zero_owner'
              AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid = p.oid AND d.deptype = 'e')
            """));
        v.AddRange(await StringsAsync(c, $"""
            SELECT 'type ' || n.nspname || '.' || t.typname || ' の所有者が ' || pg_get_userbyid(t.typowner)
            FROM pg_type t JOIN pg_namespace n ON n.oid = t.typnamespace
            WHERE {InScope} AND n.nspname <> 'public' AND t.typtype IN ('e','d','r','m') AND pg_get_userbyid(t.typowner) <> 'zero_owner'
            """));
        // 実行用の2つの役割は、public を含めて何も所有しない（DB全体の所有の依存で調べる）。
        v.AddRange(await StringsAsync(c, """
            SELECT 'role ' || r.rolname || ' が所有するものがある（' || d.classid::regclass::text || '）'
            FROM pg_shdepend d JOIN pg_roles r ON r.oid = d.refobjid
            WHERE d.dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
              AND d.deptype = 'o' AND r.rolname IN ('zero_app', 'zero_app_login')
            """));
        return v;
    }

    // ---- 表・列・順序・スキーマ・関数の権限 ------------------------------------------------------------

    private static string Quote(string qualified) => string.Join('.', qualified.Split('.').Select(p => "\"" + p + "\""));

    /// <summary>表の権限が一覧と完全に一致すること。一覧にない表・表にない一覧の行も違反。パーティションの子・ビュー・外部表も同じ一覧を当てる。</summary>
    internal static async Task<List<string>> TablePrivilegeViolationsAsync(NpgsqlConnection c, IReadOnlyDictionary<string, DatabasePrivilegeManifest.TableEntry> manifest)
    {
        var v = new List<string>();
        var actual = await StringsAsync(c, $"""
            SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE {InScope} AND c.relkind IN ('r','p','v','m','f') ORDER BY 1
            """);
        v.AddRange(actual.Where(t => !manifest.ContainsKey(t)).Select(t => $"{t}：権限の一覧にない表"));
        v.AddRange(manifest.Keys.Where(t => !actual.Contains(t)).Select(t => $"{t}：一覧にあるが、DBにない表"));

        foreach (var table in actual.Where(manifest.ContainsKey))
        {
            foreach (var role in Roles)
            {
                var expected = Expected(role, manifest[table].AppPrivileges);
                foreach (var privilege in TablePrivileges)
                {
                    var has = (bool)(await IsolationDb.ScalarAsync(c, $"SELECT has_table_privilege('{role}', '{Quote(table)}', '{privilege}')"))!;
                    if (has != expected.Contains(privilege))
                        v.Add($"{table}：{role} の {privilege} が {(has ? "ある（与えすぎ）" : "ない（足りない）")}");
                }
            }
        }

        return v;
    }

    /// <summary>列単位の権限が、表単位の結果と食い違わないこと。権限の配列（attacl）に3つの役割への付与が1つもないこと。</summary>
    internal static async Task<List<string>> ColumnPrivilegeViolationsAsync(NpgsqlConnection c)
    {
        var v = new List<string>();
        foreach (var r in await RowsAsync(c, $"""
                     SELECT n.nspname || '.' || c.relname, role.name, priv.name
                     FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                     CROSS JOIN (VALUES ('zero_app'), ('zero_app_login'), ('public')) AS role(name)
                     CROSS JOIN (VALUES ('SELECT'), ('INSERT'), ('UPDATE'), ('REFERENCES')) AS priv(name)
                     WHERE {InScope} AND c.relkind IN ('r','p','v','m','f')
                       AND has_any_column_privilege(role.name, c.oid, priv.name) <> has_table_privilege(role.name, c.oid, priv.name)
                     """))
            v.Add($"{r[0]}：{r[1]} の {r[2]} が、列単位の結果と表単位の結果で食い違う");
        v.AddRange(await StringsAsync(c, $"""
            SELECT n.nspname || '.' || c.relname || '.' || a.attname || '：列単位の付与（' || x.privilege_type || '）が ' || CASE WHEN x.grantee = 0 THEN 'PUBLIC' ELSE pg_get_userbyid(x.grantee) END || ' にある'
            FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            CROSS JOIN LATERAL aclexplode(a.attacl) x
            WHERE {InScope} AND a.attacl IS NOT NULL
              AND (x.grantee = 0 OR x.grantee IN (SELECT oid FROM pg_roles WHERE rolname IN ('zero_app', 'zero_app_login')))
            """));
        return v;
    }

    /// <summary>順序は何も与えない。スキーマは CREATE がなく、USAGE が一覧のとおり。関数の EXECUTE が一覧のとおり。</summary>
    internal static async Task<List<string>> SequenceSchemaFunctionViolationsAsync(NpgsqlConnection c)
    {
        var v = new List<string>();
        foreach (var seq in await StringsAsync(c, $"SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE {InScope} AND c.relkind = 'S'"))
            foreach (var role in Roles)
                foreach (var privilege in new[] { "USAGE", "SELECT", "UPDATE" })
                    if ((bool)(await IsolationDb.ScalarAsync(c, $"SELECT has_sequence_privilege('{role}', '{Quote(seq)}', '{privilege}')"))!)
                        v.Add($"順序 {seq}：{role} に {privilege} がある");

        foreach (var schema in await StringsAsync(c, $"SELECT n.nspname FROM pg_namespace n WHERE {InScope}"))
            foreach (var role in Roles)
            {
                var usage = (bool)(await IsolationDb.ScalarAsync(c, $"SELECT has_schema_privilege('{role}', '{schema}', 'USAGE')"))!;
                var expectedUsage = role != "public" && DatabasePrivilegeManifest.SchemasWithAppUsage.Contains(schema);
                if (usage != expectedUsage) v.Add($"スキーマ {schema}：{role} の USAGE が {(usage ? "ある" : "ない")}（期待は {(expectedUsage ? "ある" : "ない")}）");
                if ((bool)(await IsolationDb.ScalarAsync(c, $"SELECT has_schema_privilege('{role}', '{schema}', 'CREATE')"))!)
                    v.Add($"スキーマ {schema}：{role} に CREATE がある");
            }

        foreach (var f in await RowsAsync(c, $"""
                     SELECT n.nspname || '.' || p.proname, p.oid::regprocedure::text FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                     WHERE {InScope} AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid = p.oid AND d.deptype = 'e')
                     """))
        {
            var name = (string)f[0]!;
            var allowed = DatabasePrivilegeManifest.FunctionExecute.TryGetValue(name, out var roles) ? roles : [];
            foreach (var role in Roles)
            {
                var has = (bool)(await IsolationDb.ScalarAsync(c, $"SELECT has_function_privilege('{role}', '{((string)f[1]!).Replace("'", "''")}', 'EXECUTE')"))!;
                if (has != allowed.Contains(role)) v.Add($"関数 {f[1]}：{role} の EXECUTE が {(has ? "ある（与えすぎ）" : "ない")}");
            }
        }

        return v;
    }

    /// <summary>SECURITY DEFINER の関数は、一覧に載せたものだけ。かつ proconfig に、pg_temp を最後に置いた search_path がある。</summary>
    internal static async Task<List<string>> SecurityDefinerViolationsAsync(NpgsqlConnection c)
    {
        var v = new List<string>();
        foreach (var f in await RowsAsync(c, $"""
                     SELECT n.nspname || '.' || p.proname, (SELECT s FROM unnest(p.proconfig) s WHERE s LIKE 'search_path=%')
                     FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                     WHERE {InScope} AND p.prosecdef
                     """))
        {
            if (!DatabasePrivilegeManifest.AllowedSecurityDefiner.Contains((string)f[0]!)) v.Add($"関数 {f[0]}：一覧にない SECURITY DEFINER");
            var path = (string?)f[1];
            if (path is null || !path.TrimEnd().EndsWith("pg_temp", StringComparison.Ordinal))
                v.Add($"関数 {f[0]}：search_path の最後が pg_temp でない（{path ?? "未設定"}）");
        }

        foreach (var f in await RowsAsync(c, $"""
                     SELECT p.oid::regprocedure::text FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                     WHERE {InScope} AND p.prosecdef AND has_function_privilege('zero_app', p.oid, 'EXECUTE')
                     """))
            v.Add($"関数 {f[0]}：zero_app が SECURITY DEFINER の関数を実行できる");
        return v;
    }

    // ---- ビュー --------------------------------------------------------------------------------------

    internal static async Task<List<string>> ViewViolationsAsync(NpgsqlConnection c)
    {
        var v = new List<string>();
        v.AddRange(await StringsAsync(c, $"""
            SELECT 'view ' || n.nspname || '.' || c.relname || '：security_invoker = true がない'
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE {InScope} AND c.relkind = 'v' AND NOT coalesce('security_invoker=true' = ANY (c.reloptions), false)
            """));
        foreach (var r in await RowsAsync(c, $"""
                     SELECT n.nspname || '.' || c.relname, role.name, priv.name
                     FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                     CROSS JOIN (VALUES ('zero_app'), ('zero_app_login'), ('public')) AS role(name)
                     CROSS JOIN (VALUES ('INSERT'), ('UPDATE'), ('DELETE')) AS priv(name)
                     WHERE {InScope} AND c.relkind = 'v' AND has_table_privilege(role.name, c.oid, priv.name)
                     """))
            v.Add($"view {r[0]}：{r[1]} に {r[2]} がある");
        return v;
    }

    // ---- 性格ごとの禁止と外部キー --------------------------------------------------------------------

    /// <summary>
    /// 性格ごとの禁止（ADR-0013「表ごとの権限は…」の表）を、規則に名前のある表に当てる。複数の性格があれば重ねる。
    /// 監査ログ・確定版：INSERT・SELECT だけ。保存期間あり：DELETE・TRUNCATE なし。どの表にも：TRUNCATE・REFERENCES・TRIGGER・MAINTAIN なし。
    /// 移行の履歴表：何もなし。調べるのは zero_app・zero_app_login・PUBLIC。SELECT・INSERT・UPDATE・REFERENCES は列単位の付与も含めて見る（#152）。
    /// </summary>
    internal static async Task<List<string>> RuleViolationsAsync(NpgsqlConnection c, IReadOnlyDictionary<string, string[]> characters)
    {
        var v = new List<string>();
        var tables = await StringsAsync(c, $"SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE {InScope} AND c.relkind IN ('r','p','v','m','f')");
        foreach (var table in tables)
        {
            characters.TryGetValue(table, out var mine);
            mine ??= [];
            foreach (var role in new[] { "zero_app", "zero_app_login", "public" })
            {
                // 列単位を持てる権限（SELECT・INSERT・UPDATE・REFERENCES）は、列単位の付与も見る。has_table_privilege は表単位の付与しか見ないので、
                // GRANT UPDATE (action) ON audit.audit_entry のような付与を見落とす（#152）。has_any_column_privilege は表単位の付与でも真になる。
                async Task<bool> HasAsync(string p) => (bool)(await IsolationDb.ScalarAsync(c, ColumnPrivileges.Contains(p)
                    ? $"SELECT has_table_privilege('{role}', '{Quote(table)}', '{p}') OR has_any_column_privilege('{role}', '{Quote(table)}', '{p}')"
                    : $"SELECT has_table_privilege('{role}', '{Quote(table)}', '{p}')"))!;
                foreach (var p in DatabasePrivilegeRules.ForbiddenOnEveryTable)
                    if (await HasAsync(p)) v.Add($"{table}：{role} に、どの表にも与えない権限 {p} がある");
                if (mine.Contains(DatabasePrivilegeManifest.Audit) || mine.Contains(DatabasePrivilegeManifest.Finalized))
                    foreach (var p in DatabasePrivilegeRules.ForbiddenOnAuditOrFinalized)
                        if (await HasAsync(p)) v.Add($"{table}：{role} に、監査ログ・確定版の表に与えない権限 {p} がある");
                if (mine.Contains(DatabasePrivilegeManifest.Retention))
                    foreach (var p in DatabasePrivilegeRules.ForbiddenOnRetention)
                        if (await HasAsync(p)) v.Add($"{table}：{role} に、保存期間のある表に与えない権限 {p} がある");
                // 規則にない性格の名前は、与えない権限が分からないので違反にする（閉じた側に倒す）。
                if (role == "zero_app")
                    foreach (var unknown in mine.Except([DatabasePrivilegeManifest.Audit, DatabasePrivilegeManifest.Finalized, DatabasePrivilegeManifest.Retention]))
                        v.Add($"{table}：規則にない性格 {unknown}");

                if (table.EndsWith(DatabasePrivilegeRules.MigrationHistoryTableSuffix, StringComparison.Ordinal))
                    foreach (var p in TablePrivileges)
                        if (await HasAsync(p)) v.Add($"{table}：{role} に {p} がある（移行の履歴表には何も与えない）");
            }
        }

        v.AddRange(characters.Keys.Where(k => !tables.Contains(k)).Select(k => $"{k}：規則にあるが、DBにない表"));
        return v;
    }

    /// <summary>性格を持つ表を子または親とする外部キーの動作が、NO ACTION（a）か RESTRICT（r）だけであること。</summary>
    internal static async Task<List<string>> ForeignKeyViolationsAsync(NpgsqlConnection c, IReadOnlyDictionary<string, string[]> characters)
    {
        var special = characters.Where(k => k.Value.Any(Special.Contains)).Select(k => k.Key).ToHashSet(StringComparer.Ordinal);
        var v = new List<string>();
        foreach (var r in await RowsAsync(c, """
                     SELECT k.conname,
                            (SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.oid = k.conrelid),
                            (SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.oid = k.confrelid),
                            k.confdeltype::text, k.confupdtype::text
                     FROM pg_constraint k WHERE k.contype = 'f'
                     """))
        {
            if (!special.Contains((string)r[1]!) && !special.Contains((string)r[2]!)) continue;
            if (r[3] is not ("a" or "r") || r[4] is not ("a" or "r"))
                v.Add($"外部キー {r[0]}（{r[1]} → {r[2]}）：ON DELETE が {r[3]}、ON UPDATE が {r[4]}（a か r だけ）");
        }

        return v;
    }
}
