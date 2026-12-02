using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Audit;

/// <summary>
/// 監査ログの置き方の試験。実行用のDB利用者は追加と読み取りしかできない（NFR-017 の1、設計メモ 8.5）、患者情報の中身を持たない列だけ（REQ-704 の2）、
/// 時刻の型（NFR-018 の2）、別の医療機関に届かない（REQ-703、NFR-015 の1）、職員が変更・削除できない（REQ-704 の4）、文書の明記（#86 の受入条件）。
/// 表がまだ無いので、表を読む試験は Pending。コードと文書だけを読む試験は、実装がなくても今から通る（Pending にしない）。
/// </summary>
public sealed class AuditStorageTests : AuditTestBase
{
    private static readonly string[] UserDocDirectories = ["docs/operations", "docs/guides", "docs/manual"];

    // ---- NFR-017 の1：実行用のDB利用者は追加しかできない（更新・削除の権限がないことを試験で確かめる） ----

    [Theory]
    [Trait(PendingMark.Status, PendingMark.Value)]
    [Trait("Req", "NFR-017-1")]
    [InlineData("audit.audit_entry", "UPDATE audit.audit_entry SET action = 'x'")]
    [InlineData("audit.audit_entry", "DELETE FROM audit.audit_entry")]
    [InlineData("audit.audit_entry", "TRUNCATE audit.audit_entry")]
    [InlineData("audit.chain_checkpoint", "UPDATE audit.chain_checkpoint SET entry_hash = '\\x00'")]
    [InlineData("audit.chain_checkpoint", "DELETE FROM audit.chain_checkpoint")]
    [InlineData("audit.chain_checkpoint", "TRUNCATE audit.chain_checkpoint")]
    public async Task Nfr017_1_App_login_cannot_update_delete_or_truncate_audit_tables(string table, string statement)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var chain = await SeedChainAsync(tenant, "audit", [Sample(1)]);
        await SeedCheckpointAsync(tenant, "audit", chain[0]);

        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString); // zero_app_login
        await connection.OpenAsync(Ct);
        await using var transaction = await TenantIsolation.IsolationDb.BeginForAsync(connection, tenant.Id.ToString()); // 自分の医療機関の行に対しても拒まれる
        await using var command = new NpgsqlCommand(statement, connection, transaction);
        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        Assert.Contains(table.Split('.')[1], error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait(PendingMark.Status, PendingMark.Value)]
    [Trait("Req", "NFR-017-1")]
    [InlineData("audit.audit_entry")]
    [InlineData("audit.chain_checkpoint")]
    public async Task Nfr017_1_Only_insert_and_select_are_granted_on_audit_tables_to_the_app_roles_and_public(string table)
    {
        await CreateTenantAsync("kakuu-01", "架空第一クリニック"); // アプリを起動して移行を当てる
        var schema = table.Split('.')[0];
        var name = table.Split('.')[1];

        var tablePrivileges = new List<string>();
        var columnPrivileges = new List<string>();
        await using var connection = await OpenAdminAsync();
        await using (var command = new NpgsqlCommand(
            "SELECT privilege_type FROM information_schema.role_table_grants WHERE table_schema = @s AND table_name = @n AND grantee IN ('zero_app', 'zero_app_login', 'PUBLIC')", connection))
        {
            command.Parameters.AddWithValue("s", schema);
            command.Parameters.AddWithValue("n", name);
            await using var r = await command.ExecuteReaderAsync(Ct);
            while (await r.ReadAsync(Ct)) tablePrivileges.Add(r.GetString(0));
        }

        await using (var command = new NpgsqlCommand(
            "SELECT privilege_type FROM information_schema.column_privileges WHERE table_schema = @s AND table_name = @n AND grantee IN ('zero_app', 'zero_app_login', 'PUBLIC') AND privilege_type NOT IN ('INSERT', 'SELECT')", connection))
        {
            command.Parameters.AddWithValue("s", schema);
            command.Parameters.AddWithValue("n", name);
            await using var r = await command.ExecuteReaderAsync(Ct);
            while (await r.ReadAsync(Ct)) columnPrivileges.Add(r.GetString(0));
        }

        Assert.DoesNotContain(tablePrivileges, p => p is not ("INSERT" or "SELECT"));
        Assert.Contains("INSERT", tablePrivileges);
        Assert.Contains("SELECT", tablePrivileges);
        Assert.Empty(columnPrivileges); // 列ごとの UPDATE・REFERENCES の抜け道もない
    }

    // ---- REQ-704 の2：患者情報の中身を入れない ----

    [Fact]
    [Trait(PendingMark.Status, PendingMark.Value)]
    [Trait("Req", "REQ-704-2")]
    public async Task Req704_2_Audit_entry_has_only_the_specified_columns_and_no_free_text_or_json_column()
    {
        await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        string[] expected =
        [
            "tenant_id", "chain_kind", "chain_seq", "entry_id", "occurred_at", "actor_kind", "actor_user_id", "action", "outcome", "patient_id",
            "target_type", "target_id", "purpose", "access_reason", "client_address", "correlation_id", "format_version", "prev_hash", "entry_hash",
        ];
        var columns = new List<(string Name, string Type)>();
        await using var connection = await OpenAdminAsync();
        await using var command = new NpgsqlCommand(
            "SELECT column_name, data_type FROM information_schema.columns WHERE table_schema = 'audit' AND table_name = 'audit_entry'", connection);
        await using (var r = await command.ExecuteReaderAsync(Ct))
        {
            while (await r.ReadAsync(Ct)) columns.Add((r.GetString(0), r.GetString(1)));
        }

        // 設計メモ 3.1：項目を足すときは移行で列を足し、format_version を上げる。足したら、この一覧も変わり、レビューで見える
        Assert.Equal(expected.Order(StringComparer.Ordinal), columns.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(columns, c => c.Type is "json" or "jsonb" or "xml" or "ARRAY");
    }

    // ---- NFR-018 の2：時刻はタイムゾーンつきで保存する ----

    [Theory]
    [Trait(PendingMark.Status, PendingMark.Value)]
    [Trait("Req", "NFR-018-2")]
    [InlineData("audit_entry", "occurred_at")]
    [InlineData("chain_checkpoint", "created_at")]
    public async Task Nfr018_2_Audit_timestamps_are_stored_with_time_zone(string table, string column)
    {
        await CreateTenantAsync("kakuu-01", "架空第一クリニック");

        var type = await ScalarAdminAsync<string>(
            "SELECT data_type FROM information_schema.columns WHERE table_schema = 'audit' AND table_name = @t AND column_name = @c", ("t", table), ("c", column));

        Assert.Equal("timestamp with time zone", type);
    }

    // ---- REQ-703、NFR-015 の1：別の医療機関の利用者からは、読み書きとも届かない ----

    [Theory]
    [Trait(PendingMark.Status, PendingMark.Value)]
    [Trait("Req", "NFR-015-1")]
    [InlineData("audit.audit_entry")]
    [InlineData("audit.chain_checkpoint")]
    public async Task Nfr015_1_Audit_tables_are_row_level_isolated_per_tenant_for_the_app_login(string table)
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var b = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var chainA = await SeedChainAsync(a, "audit", [Sample(1), Sample(2)]);
        var chainB = await SeedChainAsync(b, "audit", [Sample(1)]);
        await SeedCheckpointAsync(a, "audit", chainA[1]);
        await SeedCheckpointAsync(b, "audit", chainB[0]);

        await using var app = new NpgsqlConnection(Root.Database.ConnectionString);
        await app.OpenAsync(Ct);

        // 読み：Aの文脈では、Bの行が見えない。医療機関を設定しない経路では、どちらも見えない
        await using (var tx = await TenantIsolation.IsolationDb.BeginForAsync(app, a.Id.ToString()))
        {
            Assert.Equal(0, await CountAsync(app, tx, table, b.Id));
            Assert.True(await CountAsync(app, tx, table, a.Id) > 0);
        }

        await using (var tx = await TenantIsolation.IsolationDb.BeginForAsync(app, null))
        {
            Assert.Equal(0, await CountAsync(app, tx, table, a.Id));
            Assert.Equal(0, await CountAsync(app, tx, table, b.Id));
        }

        // 書き：Aの文脈で、Bの医療機関の行は足せない（行単位のセキュリティの WITH CHECK）
        await using var writeTx = await TenantIsolation.IsolationDb.BeginForAsync(app, a.Id.ToString());
        var insertSql = table == "audit.audit_entry"
            ? """
              INSERT INTO audit.audit_entry (tenant_id, chain_kind, chain_seq, entry_id, occurred_at, actor_kind, actor_user_id, action, outcome, correlation_id, format_version, prev_hash, entry_hash)
              VALUES (@b, 'audit', 99, 'e0000000-0000-4000-8000-0000000000e9', clock_timestamp(), 'staff', 'd1000000-0000-4000-8000-000000000001', 'patient.viewed', 'succeeded',
                      'f0000000-0000-4000-8000-0000000000e9', 1, decode(repeat('00', 32), 'hex'), decode(repeat('11', 32), 'hex'))
              """
            : "INSERT INTO audit.chain_checkpoint (tenant_id, chain_kind, chain_seq, entry_hash, created_at, format_version) VALUES (@b, 'audit', 99, decode(repeat('11', 32), 'hex'), clock_timestamp(), 1)";
        await using var insert = new NpgsqlCommand(insertSql, app, writeTx);
        insert.Parameters.AddWithValue("b", b.Id);
        var error = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string table, Guid tenantId)
    {
        // table は呼び出し側の定数（上の InlineData）だけ。値はパラメータ
        var sql = table == "audit.audit_entry"
            ? "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t"
            : "SELECT count(*) FROM audit.chain_checkpoint WHERE tenant_id = @t";
        await using var command = new NpgsqlCommand(sql, connection, tx);
        command.Parameters.AddWithValue("t", tenantId);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    // ---- REQ-704 の4：職員（管理者を含む）が画面から変更・削除できない ----

    [Fact]
    [Trait("Req", "REQ-704-4")]
    public async Task Req704_4_No_api_route_can_change_or_delete_audit_records_only_search_export_screening_and_verify_exist()
    {
        await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var keys = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(TenantIsolation.ApiIsolationHarnessTests.EndpointKeys)
            .Where(k => k.Contains("/audit", StringComparison.OrdinalIgnoreCase) && !k.Contains("/test-audit/", StringComparison.Ordinal))
            .ToList();

        // 読み取り（GET）と、検証の実行（POST /verify）のほかに、監査に触れる口がない。PUT・PATCH・DELETE、ほかの POST は拒む
        Assert.DoesNotContain(keys, k => k.StartsWith("PUT ", StringComparison.Ordinal) || k.StartsWith("PATCH ", StringComparison.Ordinal) || k.StartsWith("DELETE ", StringComparison.Ordinal));
        Assert.DoesNotContain(keys, k => k.StartsWith("POST ", StringComparison.Ordinal) && !k.EndsWith("/verify", StringComparison.Ordinal));
        Assert.DoesNotContain(keys, k => k.StartsWith("* ", StringComparison.Ordinal)); // 方法を問わない口もない
    }

    [Theory]
    [Trait(PendingMark.Status, PendingMark.Value)]
    [Trait("Req", "REQ-704-4")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Req704_4_Admin_cannot_change_or_delete_an_audit_record_through_the_api(string method)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(tenant);
        var chain = await SeedChainAsync(tenant, "audit", [Sample(1)]);

        foreach (var path in (string[])[$"{AuditApi.Search}/{chain[0].EntryId}", $"{AuditApi.Search}/{chain[0].Seq}", AuditApi.Search])
        {
            using var response = await admin.SendAsync(new HttpMethod(method), path, new { action = "patient.viewed_tampered" });
            Assert.True((int)response.StatusCode is 404 or 405, $"{method} {path} が {(int)response.StatusCode}");
        }

        var after = await ReadEntriesAsync(tenant, "audit");
        Assert.Equal(chain[0].EntryHash, after.Single(e => e.Seq == 1).EntryHash);
        Assert.Equal("patient.viewed", after.Single(e => e.Seq == 1).Fields.Action);
    }

    // ---- #86 の受入条件：ハッシュ値の連鎖の範囲を文書に明記する（#56 の (a)） ----

    [Fact]
    [Trait("Req", "NFR-017-4")]
    public void Nfr017_4_Adr_0012_states_that_db_administrator_tampering_is_out_of_scope_of_option_a_and_the_common_scheme_of_80()
    {
        // ADR-0012（#80 の共通方式）に、(a) の範囲（DB管理者による改ざんは対象外）が書かれている。実装がなくても今から通る。
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "docs/adr/0012-audit-transaction-and-hash-chain.md"));

        Assert.Contains("DB管理者", text, StringComparison.Ordinal);
        Assert.Contains("(a)", text, StringComparison.Ordinal);
        Assert.Contains("対象外", text, StringComparison.Ordinal);
        Assert.Contains("連鎖の共通部品", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait(PendingMark.Status, PendingMark.Value)]
    [Trait("Req", "NFR-017-4")]
    public void Nfr017_4_Design_memo_of_the_audit_module_states_the_limit_of_option_a_in_plain_words()
    {
        // #86 の受入条件：「#56 の仮の方針 (a) の範囲（DB管理者による改ざんは対象外）であることが文書に明記されている」。
        // 設計メモ audit-integrity-chain.md には、この言い方がまだ無い（「DBを直接書き換えられる者」と書いている）。実装の変更で、メモに同じ明記を足す。
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "docs/specs/audit-integrity-chain.md"));

        Assert.Contains("DB管理者", text, StringComparison.Ordinal);
        Assert.Contains("対象外", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait(PendingMark.Status, PendingMark.Value)]
    [Trait("Req", "NFR-017-4")]
    public void Nfr017_4_User_facing_documentation_of_the_audit_module_states_the_limit_of_option_a()
    {
        // 設計メモ 10節：(a) の範囲と限界を、利用者向けの文書にも書く。置き場所は #86 の実装で決まる（docs/operations/ か docs/guides/）。
        var root = FindRepositoryRoot();
        var candidates = UserDocDirectories
            .Select(d => Path.Combine(root, d)).Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.md", SearchOption.AllDirectories))
            .Where(f => File.ReadAllText(f).Contains("監査ログ", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(candidates);
        Assert.Contains(candidates, f => File.ReadAllText(f).Contains("DB管理者", StringComparison.Ordinal) && File.ReadAllText(f).Contains("対象外", StringComparison.Ordinal));
    }

    // ---- NFR-018 の3：本番の構成手順に、時刻を合わせる設定とずれの確認方法がある（本番前に満たす条件） ----

    [Fact]
    [Trait(PendingMark.Status, PendingMark.Value)]
    [Trait("Req", "NFR-018-3")]
    public void Nfr018_3_Deployment_instructions_describe_ntp_setup_and_how_to_check_clock_drift()
    {
        var root = FindRepositoryRoot();
        var text = string.Join('\n', Directory.EnumerateFiles(Path.Combine(root, "deploy"), "*.md", SearchOption.AllDirectories).Select(File.ReadAllText));

        Assert.Contains("NTP", text, StringComparison.Ordinal);
        Assert.Contains("ずれ", text, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
    }
}
