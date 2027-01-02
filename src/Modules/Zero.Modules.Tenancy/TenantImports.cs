using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;

namespace Zero.Modules.Tenancy;

/// <summary>1回の取り込み（docs/specs/tenant-import-retry.md 6.1節）。どの書き出しを、どの医療機関として、どの幅で入れるか。</summary>
/// <param name="ImportId">この取り込みの ID（1回ごとに新しく振る）。</param>
/// <param name="ExportId">目録の書き出しID。</param>
/// <param name="ManifestSha256">目録のファイルの SHA-256（小文字の16進64桁）。目録がほかの全部のファイルのハッシュ値を持つので、どれか1つでも違えば変わる。</param>
/// <param name="Tenant">目録の医療機関ID。</param>
/// <param name="ClockToleranceMinutes">使う時計のずれの幅（分）。</param>
public sealed record TenantImportAttempt(Guid ImportId, Guid ExportId, string ManifestSha256, TenantId Tenant, int ClockToleranceMinutes);

/// <summary>その医療機関IDの、前の取り込みの1回分（最後の記録）。</summary>
/// <param name="ExportId">書き出しID。</param>
/// <param name="ManifestSha256">目録のファイルの SHA-256。</param>
/// <param name="Event">started（終わりの記録がない）・failed・succeeded。</param>
/// <param name="Rule">失敗したときの規則の符号。</param>
/// <param name="OccurredAt">その記録の日時。</param>
public sealed record PreviousTenantImport(Guid ExportId, string ManifestSha256, string Event, string? Rule, DateTimeOffset OccurredAt)
{
    public bool Succeeded => Event == TenantImports.SucceededEvent;

    public bool Failed => Event == TenantImports.FailedEvent;
}

/// <summary>
/// 運用者の取り込みの手順が使う、医療機関の台帳と取り込みの記録（tenancy.import_event）の口（docs/specs/tenant-import-retry.md 4・6節、ADR-0069）。
/// 始まりと失敗は自分の接続で書いて確定する。医療機関の作成・有効化・成功の記録は、渡された作業の単位（取り込みと同じトランザクション。役割は所有者）の中で行い、
/// 自分では確定しない。
/// </summary>
public static class TenantImports
{
    internal const string StartedEvent = "started";
    internal const string FailedEvent = "failed";
    internal const string SucceededEvent = "succeeded";

    /// <summary>取り込み先に、同じ医療機関IDかコードの医療機関がもうあるか（有効・無効を問わない）。所有者の接続で読むだけ。</summary>
    public static async Task<bool> TenantExistsAsync(string ownerConnectionString, TenantId id, TenantCode code, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(code);
        await using var db = TenancyModule.CreateOwnerContext(ownerConnectionString);
        return await db.Tenants.AsNoTracking().AnyAsync(t => t.Id == id || t.Code == code, cancellationToken);
    }

    /// <summary>その医療機関IDの前の取り込みを、新しい順に返す（1回の取り込みにつき、終わりの記録。なければ始まりの記録）。所有者の接続で読むだけ。</summary>
    public static async Task<IReadOnlyList<PreviousTenantImport>> FindPreviousAsync(string ownerConnectionString, TenantId id, CancellationToken cancellationToken)
    {
        await using var db = TenancyModule.CreateOwnerContext(ownerConnectionString);
        var rows = await db.ImportEvents.AsNoTracking().Where(e => e.TargetTenantId == id).ToListAsync(cancellationToken);
        return [.. rows.GroupBy(e => e.ImportId)
            .Select(g => g.OrderBy(e => e.Event == StartedEvent).First())
            .OrderByDescending(e => e.OccurredAt)
            .Select(e => new PreviousTenantImport(e.ExportId, e.ManifestSha256, e.Event, e.Rule, e.OccurredAt))];
    }

    /// <summary>取り込みを始めたことを、別のトランザクションで残す（P2）。</summary>
    public static Task RecordStartedAsync(string ownerConnectionString, TenantImportAttempt attempt, CancellationToken cancellationToken) =>
        RecordAsync(ownerConnectionString, attempt, StartedEvent, rule: null, cancellationToken);

    /// <summary>
    /// 取り込みを取り消したことを、規則の符号と一緒に別のトランザクションで残す。コミットの結果が分からないときは呼ばない（入っていることがあるため）。
    /// </summary>
    public static Task RecordFailedAsync(string ownerConnectionString, TenantImportAttempt attempt, string rule, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rule);
        return RecordAsync(ownerConnectionString, attempt, FailedEvent, rule, cancellationToken);
    }

    /// <summary>
    /// 医療機関を、目録のID・コード・表示名・作った日時のまま、無効の状態で作る（T2。IDを振り直さない。ADR-0028 の決定3）。
    /// 同じIDかコードがあれば、DB の一意の制約の例外（SQLSTATE 23505）のまま出す：同時に2つ流したときの守りの本体。
    /// 取り込んだ場所の行（<see cref="TenantOrigins"/>）も一緒に書く（docs/specs/db-backup-restore.md 5.2）。所有者の役割のうちに呼ぶ。
    /// </summary>
    public static async Task CreateInactiveTenantAsync(
        IUnitOfWork unitOfWork, TenantId id, TenantCode code, string displayName, DateTimeOffset createdAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(code);
        GuidIdentifier.RequireNotEmpty(id.Value, nameof(TenantId));
        if (!IsValidDisplayName(displayName))
        {
            throw new ArgumentException($"表示名は1〜{TenancyModule.DisplayNameMaxLength}文字で、前後に空白のないものにしてください。", nameof(displayName));
        }

        var connection = (NpgsqlConnection)unitOfWork.Connection;
        var transaction = (NpgsqlTransaction)unitOfWork.Transaction;
        await using var command = new NpgsqlCommand(
            "INSERT INTO tenancy.tenant (id, code, display_name, status, created_at) VALUES (@id, @code, @name, 'inactive', @created)", connection, transaction);
        command.Parameters.AddWithValue("id", id.Value);
        command.Parameters.AddWithValue("code", code.Value);
        command.Parameters.AddWithValue("name", displayName);
        command.Parameters.AddWithValue("created", createdAt.ToUniversalTime());
        await command.ExecuteNonQueryAsync(cancellationToken);
        await TenantOrigins.RecordAsync(connection, transaction, id, TenantOrigins.Imported, cancellationToken);
    }

    /// <summary>取り込む医療機関の表示名として受け付けるか（目録の検証で、何も書く前に確かめる）。</summary>
    public static bool IsValidDisplayName(string? displayName) =>
        displayName is { Length: > 0 and <= TenancyModule.DisplayNameMaxLength } && displayName == displayName.Trim();

    /// <summary>
    /// 取り込みの最後（T8。所有者の役割に戻した後）：作った医療機関を ID で無効から有効にし、成功を残す。取り込みと同じトランザクションなので、
    /// 成功の記録があることと、データが入っていることが一致する。有効にするのがちょうど1行でなければ例外。
    /// </summary>
    public static async Task ActivateAndRecordSucceededAsync(IUnitOfWork unitOfWork, TenantImportAttempt attempt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(attempt);
        var connection = (NpgsqlConnection)unitOfWork.Connection;
        var transaction = (NpgsqlTransaction)unitOfWork.Transaction;
        await using (var activate = new NpgsqlCommand("UPDATE tenancy.tenant SET status = 'active' WHERE id = @id AND status = 'inactive'", connection, transaction))
        {
            activate.Parameters.AddWithValue("id", attempt.Tenant.Value);
            if (await activate.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                throw new InvalidOperationException("取り込んだ医療機関を有効にできませんでした。");
            }
        }

        await InsertAsync(connection, transaction, attempt, SucceededEvent, rule: null, cancellationToken);
    }

    private static async Task RecordAsync(string ownerConnectionString, TenantImportAttempt attempt, string name, string? rule, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        ArgumentNullException.ThrowIfNull(attempt);
        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(cancellationToken);
        await InsertAsync(connection, transaction: null, attempt, name, rule, cancellationToken);
    }

    private static async Task InsertAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, TenantImportAttempt attempt, string name, string? rule, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO tenancy.import_event (id, import_id, event, export_id, manifest_sha256, target_tenant_id, clock_tolerance_minutes, rule)
            VALUES (@id, @import, @event, @export, @manifest, @tenant, @minutes, @rule)
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("import", attempt.ImportId);
        command.Parameters.AddWithValue("event", name);
        command.Parameters.AddWithValue("export", attempt.ExportId);
        command.Parameters.AddWithValue("manifest", attempt.ManifestSha256);
        command.Parameters.AddWithValue("tenant", attempt.Tenant.Value);
        command.Parameters.AddWithValue("minutes", attempt.ClockToleranceMinutes);
        command.Parameters.AddWithValue("rule", NpgsqlTypes.NpgsqlDbType.Text, (object?)rule ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
