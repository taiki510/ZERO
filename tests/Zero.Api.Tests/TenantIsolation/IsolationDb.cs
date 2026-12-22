using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 医療機関ごとの分離の試験（#82、docs/specs/tenant-isolation.md 7節）の共通部分。
/// 移行を当て終えた使い捨てのDBに、役割ごと（実行用・所有者）の接続を開く。
/// 役割と開発用パスワードは ADR-0013、docs/specs/db-roles.md 6.1節のとおり（#79 が入った後で動く）。
/// 架空の医療機関だけを使う。
/// </summary>
internal sealed class IsolationDb(ZeroApiFactory factory)
{
    public const string AppLogin = "zero_app_login";
    public const string AppPassword = "zero_app_dev";
    public const string Owner = "zero_owner";
    public const string OwnerPassword = "zero_owner_dev";

    public static readonly Guid TenantA = Guid.Parse("a0000000-0000-4000-8000-00000000000a"); // 架空第一医療機関
    public static readonly Guid TenantB = Guid.Parse("b0000000-0000-4000-8000-00000000000b"); // 架空第二医療機関

    /// <summary>実行用の利用者で接続を開く。</summary>
    public async Task<NpgsqlConnection> OpenAppAsync() => await OpenAsync(AppLogin, AppPassword);

    public async Task<NpgsqlConnection> OpenOwnerAsync() => await OpenAsync(Owner, OwnerPassword);

    /// <summary>
    /// 実行用の利用者の、専用のデータソース（専用の接続のプール）を作る。接続文字列で共有するプールと違い、
    /// 他の試験のクラスの後片付け（NpgsqlConnection.ClearAllPools）で空いている接続を閉じられない。
    /// プールの使い回しを確かめる試験で使う。呼び出し側が破棄する。
    /// </summary>
    public NpgsqlDataSource CreateAppDataSource(int maxPoolSize)
    {
        using var client = factory.CreateClient(); // アプリを起動する（移行は当て済み）
        var baseString = factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:Zero"]!;
        var builder = new NpgsqlConnectionStringBuilder(baseString) { Username = AppLogin, Password = AppPassword, MaxPoolSize = maxPoolSize };
        return new NpgsqlDataSourceBuilder(builder.ConnectionString).Build();
    }

    private async Task<NpgsqlConnection> OpenAsync(string user, string password)
    {
        using var client = factory.CreateClient(); // アプリを起動する（移行は当て済み）
        var baseString = factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:Zero"]!;
        var builder = new NpgsqlConnectionStringBuilder(baseString) { Username = user, Password = password };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }

    public static async Task<object?> ScalarAsync(NpgsqlConnection c, string sql, NpgsqlTransaction? tx = null, params (string Name, object Value)[] parameters)
    {
#pragma warning disable CA2100 // 試験の中だけの補助。呼び出し元が埋め込むのは、試験が作った GUID（DB名・目印）、試験用DBの目録から読んだ名前、試験のコードの定数だけで、外からの入力は入らない
        await using var cmd = new NpgsqlCommand(sql, c, tx);
#pragma warning restore CA2100
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<int> ExecAsync(NpgsqlConnection c, string sql, NpgsqlTransaction? tx = null, params (string Name, object Value)[] parameters)
    {
#pragma warning disable CA2100 // 試験の中だけの補助。呼び出し元が埋め込むのは、試験が作った GUID（DB名・目印）、試験用DBの目録から読んだ名前、試験のコードの定数だけで、外からの入力は入らない
        await using var cmd = new NpgsqlCommand(sql, c, tx);
#pragma warning restore CA2100
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>トランザクションを始め、zero.tenant_id をトランザクション限りで設定する（設計メモ 3.2節と同じ形）。tenant が null なら設定しない。</summary>
    public static async Task<NpgsqlTransaction> BeginForAsync(NpgsqlConnection c, string? tenant)
    {
        var tx = await c.BeginTransactionAsync(TestContext.Current.CancellationToken);
        if (tenant is not null)
            await ScalarAsync(c, "SELECT set_config('zero.tenant_id', @t, true)", tx, ("t", tenant));
        return tx;
    }

    /// <summary>
    /// 設計メモ 4.2節のポリシーと同じ形の試験用の表を、所有者が作り、医療機関A・Bの行を1つずつ入れる。
    /// 実装の補助（EnableTenantIsolation）の出力そのものではなく、実行用・所有者の役割にこの形のポリシーがどう効くかの土台。
    /// 実際の表にかかっていることは目録の試験（TenantCatalogTests）が確かめる。
    /// </summary>
    public static async Task CreateProbeTableAsync(NpgsqlConnection owner)
    {
        // 同じクラスの試験は1つのDBを共有する。2回目以降は作らない（行も入っているまま）。試験は行を変えない。
        if (await ScalarAsync(owner, "SELECT to_regclass('isolation_probe.record')::text") is not DBNull) return;

        await ExecAsync(owner, "CREATE SCHEMA isolation_probe");
        await ExecAsync(owner, "CREATE TABLE isolation_probe.record (id uuid PRIMARY KEY DEFAULT gen_random_uuid(), tenant_id uuid NOT NULL, note text NOT NULL)");
        await ExecAsync(owner, "ALTER TABLE isolation_probe.record ENABLE ROW LEVEL SECURITY");
        await ExecAsync(owner, "ALTER TABLE isolation_probe.record FORCE ROW LEVEL SECURITY");
        await ExecAsync(owner, """
            CREATE POLICY tenant_isolation ON isolation_probe.record AS PERMISSIVE FOR ALL
              USING      (tenant_id = NULLIF(current_setting('zero.tenant_id', true), '')::uuid)
              WITH CHECK (tenant_id = NULLIF(current_setting('zero.tenant_id', true), '')::uuid)
            """);
        await ExecAsync(owner, "GRANT USAGE ON SCHEMA isolation_probe TO zero_app");
        await ExecAsync(owner, "GRANT SELECT, INSERT, UPDATE, DELETE ON isolation_probe.record TO zero_app");

        // 所有者にも FORCE が効くので、設定してから入れる。
        foreach (var (tenant, note) in new[] { (TenantA, "架空A-1"), (TenantB, "架空B-1") })
        {
            await using var tx = await BeginForAsync(owner, tenant.ToString());
            await ExecAsync(owner, "INSERT INTO isolation_probe.record (tenant_id, note) VALUES (@t, @n)", tx, ("t", tenant), ("n", note));
            await tx.CommitAsync(TestContext.Current.CancellationToken);
        }
    }
}
