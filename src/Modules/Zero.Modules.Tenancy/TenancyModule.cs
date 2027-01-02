using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Tenancy;

/// <summary>
/// 医療機関のモジュール（docs/specs/m2-modules.md 2節）。医療機関の台帳を持つ。
/// 医療機関を作る・無効にするHTTPのAPIは作らない。運用者のコマンド（起動の引数）から、所有者の接続で行う。
/// </summary>
public static class TenancyModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "tenancy";

    /// <summary>追記だけの表（起動時の確かめ <c>DatabaseRoleGuard</c> が使う）。医療機関を作った場所（<see cref="TenantEnvironment"/>、#1643）。アプリは読むだけで、INSERT も持たない。</summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables = ["tenancy.tenant_origin"];

    /// <summary>表示名の長さの上限。</summary>
    public const int DisplayNameMaxLength = 100;

    /// <summary>
    /// Kernel の作業の単位の接続（実行用の利用者）を使う。AddZeroKernel の後に呼ぶ。
    /// 台帳を引く処理は、作業の単位のトランザクションを始めてから呼ぶ（docs/specs/tenant-isolation.md 3.3節）。
    /// </summary>
    public static IServiceCollection AddTenancyModule(this IServiceCollection services)
    {
        services.AddUnitOfWorkDbContext<TenancyDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddScoped<ITenantDirectory, TenantDirectory>();
        return services;
    }

    /// <summary>このモジュールのDBスキーマを最新にする。移行用の接続（zero_owner）で動く。</summary>
    public static async Task MigrateAsync(string migrationConnectionString, CancellationToken cancellationToken = default)
    {
        await using var db = CreateOwnerContext(migrationConnectionString);
        await db.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>
    /// 運用者のコマンド：医療機関を作る。所有者の接続（ConnectionStrings:ZeroMigration）で動く。
    /// コードがすでにあれば <see cref="InvalidOperationException"/>。
    /// </summary>
    public static async Task<TenantId> CreateTenantAsync(string ownerConnectionString, TenantCode code, string displayName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        var name = displayName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > DisplayNameMaxLength)
        {
            throw new ArgumentException($"表示名は1〜{DisplayNameMaxLength}文字で指定してください。", nameof(displayName));
        }

        await using var db = CreateOwnerContext(ownerConnectionString);
        var record = new TenantRecord { Id = TenantId.New(), Code = code, DisplayName = name, Status = TenantStatus.Active };
        db.Tenants.Add(record);
        try
        {
            await SaveWithOriginAsync(db, record.Id, TenantOrigins.Created, cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new InvalidOperationException($"医療機関コード {code} はすでに使われています。", ex);
        }

        return record.Id;
    }

    /// <summary>運用者のコマンド：医療機関を無効にする（削除はしない）。見つからなければ false。</summary>
    public static async Task<bool> DeactivateTenantAsync(string ownerConnectionString, TenantCode code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        await using var db = CreateOwnerContext(ownerConnectionString);
        var changed = await db.Tenants
            .Where(t => t.Code == code)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TenantStatus.Inactive), cancellationToken);
        return changed == 1;
    }

    /// <summary>
    /// 運用者のコマンド：書き出した医療機関を、目録のID・コード・表示名・作った日時のまま、無効の状態で作る
    /// （医療機関単位の取り込み。docs/specs/tenant-export.md 3節・6.2節の4、ADR-0028 の決定3）。IDを振り直さない。
    /// 所有者の接続で動く。同じIDかコードがすでにあれば <see cref="InvalidOperationException"/>（同じ書き出しの二重の取り込みも、ここで拒む）。
    /// 有効にするのは、取り込みのコミットの後（<see cref="ActivateTenantAsync"/>）。
    /// </summary>
    public static async Task CreateImportedTenantAsync(
        string ownerConnectionString, TenantId id, TenantCode code, string displayName, DateTimeOffset createdAt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        GuidIdentifier.RequireNotEmpty(id.Value, nameof(TenantId));
        var name = displayName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > DisplayNameMaxLength || name != displayName)
        {
            throw new ArgumentException($"表示名は1〜{DisplayNameMaxLength}文字で、前後に空白のないものにしてください。", nameof(displayName));
        }

        await using var db = CreateOwnerContext(ownerConnectionString);
        db.Tenants.Add(new TenantRecord { Id = id, Code = code, DisplayName = name, Status = TenantStatus.Inactive, CreatedAt = createdAt });
        try
        {
            await SaveWithOriginAsync(db, id, TenantOrigins.Imported, cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new InvalidOperationException("取り込み先に、同じ医療機関IDか医療機関コードの医療機関がすでにあります。", ex);
        }
    }

    /// <summary>運用者のコマンド：医療機関を有効にする（取り込みの後、または有効にし直すとき。tenant-export.md 10節）。見つからなければ false。</summary>
    public static async Task<bool> ActivateTenantAsync(string ownerConnectionString, TenantCode code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        await using var db = CreateOwnerContext(ownerConnectionString);
        var changed = await db.Tenants
            .Where(t => t.Code == code)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TenantStatus.Active), cancellationToken);
        return changed == 1;
    }

    /// <summary>医療機関の台帳の1行（書き出しの目録の tenant。tenant-export.md 5.2節）。</summary>
    public sealed record TenantInfo(TenantId Id, TenantCode Code, string DisplayName, DateTimeOffset CreatedAt, bool IsActive);

    /// <summary>運用者のコマンド：コードから医療機関を引く（有効・無効を問わない）。所有者の接続で動く。なければ null。</summary>
    public static async Task<TenantInfo?> FindTenantAsync(string ownerConnectionString, TenantCode code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        await using var db = CreateOwnerContext(ownerConnectionString);
        var row = await db.Tenants.AsNoTracking().Where(t => t.Code == code).SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : new TenantInfo(row.Id, row.Code, row.DisplayName, row.CreatedAt, row.Status == TenantStatus.Active);
    }

    /// <summary>
    /// 運用者のコマンド：有効な医療機関のIDをコードから引く（初期の管理者の作成などに使う）。所有者の接続で動く。
    /// 存在しない・無効のどちらも null。
    /// </summary>
    public static async Task<TenantId?> FindActiveTenantAsync(string ownerConnectionString, TenantCode code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        await using var db = CreateOwnerContext(ownerConnectionString);
        return await db.Tenants.AsNoTracking()
            .Where(t => t.Code == code && t.Status == TenantStatus.Active)
            .Select(t => (TenantId?)t.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// 運用者のコマンド：登録されている医療機関のコードをすべて返す（無効のものも含む）。開発用データの投入が、
    /// ほかの医療機関があるDBへ入れないための確かめに使う（#180）。所有者の接続で動く。
    /// </summary>
    public static async Task<IReadOnlyList<TenantCode>> ListTenantCodesAsync(string ownerConnectionString, CancellationToken cancellationToken = default)
    {
        await using var db = CreateOwnerContext(ownerConnectionString);
        return await db.Tenants.AsNoTracking().Select(t => t.Code).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// 医療機関の行と、作った場所の行（<see cref="TenantOrigins"/>）を、1つのトランザクションで残す（docs/specs/db-backup-restore.md 5.2）。
    /// ほかの道で作った医療機関は作った場所の行を持たず、門が閉じる。
    /// </summary>
    private static async Task SaveWithOriginAsync(TenancyDbContext db, TenantId tenant, string origin, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await TenantOrigins.RecordAsync((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)transaction.GetDbTransaction(), tenant, origin, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>運用者のコマンド：すべての医療機関（無効のものも含む）を、コードの順に返す。呼ぶ側のトランザクションで読む（<c>--begin-recovery</c>）。</summary>
    public static async Task<IReadOnlyList<(TenantId Id, string Code)>> ListTenantsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT id, code FROM tenancy.tenant ORDER BY code", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var tenants = new List<(TenantId, string)>();
        while (await reader.ReadAsync(cancellationToken))
        {
            tenants.Add((new TenantId(reader.GetGuid(0)), reader.GetString(1)));
        }

        return tenants;
    }

    private static TenancyDbContext CreateOwnerContext(string ownerConnectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        var options = new DbContextOptionsBuilder<TenancyDbContext>();
        TenancyDbContext.Configure(options, ownerConnectionString);
        return new TenancyDbContext(options.Options);
    }
}
