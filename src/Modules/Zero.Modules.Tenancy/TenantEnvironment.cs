using Npgsql;
using Zero.Kernel.Identifiers;
using Zero.Modules.Platform;

namespace Zero.Modules.Tenancy;

/// <summary>この医療機関から見た、今の環境の状態（docs/specs/db-backup-restore.md 5.3 の状態の表）。</summary>
public enum TenantEnvironmentKind
{
    /// <summary>環境の記録がない・読めない・ここで書いたものでない、または、始めからの環境だがこの回に作った医療機関でない。門は閉じ、確かめの行も作れない（先に --begin-recovery が要る）。</summary>
    Unknown,

    /// <summary>始めからの環境で、この回に、ここで作った医療機関。門はすべて開く。</summary>
    CreatedHere,

    /// <summary>始めからの環境で、この回に取り込んだ医療機関。職員の門は開き、患者番号の門は確かめの行が要る。</summary>
    ImportedHere,

    /// <summary>戻した環境。どの門も、この回の確かめの行が要る。<see cref="TenantEnvironment.RecoveredTo"/> がなければ（T が分からない）開けられない。</summary>
    Recovered,
}

/// <summary>
/// 3つの門（職員・患者番号・外部への送信）が共通に使う判定（5.3、ADR-0072）。門ごとの確かめの行は、門を持つモジュールが自分の表から読む。
/// <see cref="Round"/> は「回」（環境の記録の行の ID）。<see cref="TenantEnvironmentKind.Unknown"/> では null。
/// </summary>
public sealed record TenantEnvironment(TenantEnvironmentKind Kind, Guid? Round, DateTimeOffset? RecoveredTo)
{
    private const string OriginSql = "SELECT origin FROM tenancy.tenant_origin WHERE environment_event_id = @round AND tenant_id = @tenant";

    private static readonly TenantEnvironment Unknown = new(TenantEnvironmentKind.Unknown, null, null);

    /// <summary>確かめの行があれば開く状態か。戻した時点 T が分からない間は、行があっても開かない。</summary>
    public bool CanBeConfirmed => Kind == TenantEnvironmentKind.ImportedHere || (Kind == TenantEnvironmentKind.Recovered && RecoveredTo is not null);

    /// <summary>
    /// 今の環境と、この医療機関を作った場所を読む。トランザクションの中で、医療機関の設定をした後に呼ぶ（<c>tenant_origin</c> は医療機関で分ける表）。
    /// 医療機関が分からない（ログインの入口で、コードが当たらなかった）ときは null を渡す：同じ文を送り、<see cref="TenantEnvironmentKind.Unknown"/> になる。
    /// 読めないことは例外にせず、閉じる側に倒す。
    /// </summary>
    public static async Task<TenantEnvironment> ReadAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, TenantId? tenant, CancellationToken cancellationToken)
    {
        var current = await EnvironmentRecords.ReadCurrentAsync(connection, transaction, cancellationToken);
        if (current is null)
        {
            return Unknown;
        }

        if (current.IsRecovery)
        {
            return tenant is null ? Unknown : new TenantEnvironment(TenantEnvironmentKind.Recovered, current.Round, current.RecoveredTo);
        }

        var query = new NpgsqlBatchCommand(OriginSql);
        query.Parameters.AddWithValue("round", current.Round);
        query.Parameters.AddWithValue("tenant", tenant?.Value ?? Guid.Empty);
        var (_, origin) = await GuardedRead.SingleRowAsync(connection, transaction, query, r => r.GetString(0), cancellationToken);
        return origin switch
        {
            TenantOrigins.Created => new TenantEnvironment(TenantEnvironmentKind.CreatedHere, current.Round, null),
            TenantOrigins.Imported => new TenantEnvironment(TenantEnvironmentKind.ImportedHere, current.Round, null),
            _ => Unknown,
        };
    }
}

/// <summary>医療機関を作った場所 <c>tenancy.tenant_origin</c> の種類と書き込み（5.2）。表は移行の SQL で作り、EF のモデルに入れない。</summary>
internal static class TenantOrigins
{
    public const string Created = "created";
    public const string Imported = "imported";

    private const string InsertSql = "INSERT INTO tenancy.tenant_origin (environment_event_id, tenant_id, origin) VALUES (@round, @tenant, @origin)";

    /// <summary>
    /// 今の回が始めからの環境（initial）のときだけ、この医療機関をここで作ったことを残す。医療機関の行と同じトランザクションで呼ぶ。
    /// 戻した環境で作った医療機関は行を持たず、自分の確かめの行がなければ門が閉じている。
    /// </summary>
    public static async Task RecordAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, TenantId tenant, string origin, CancellationToken cancellationToken)
    {
        if (await EnvironmentRecords.ReadCurrentAsync(connection, transaction, cancellationToken) is not { IsRecovery: false } current)
        {
            return;
        }

        await Zero.Kernel.Data.OwnerTenantSwitch.UseAsync(connection, transaction, tenant, cancellationToken);
        await using var command = new NpgsqlCommand(InsertSql, connection, transaction);
        command.Parameters.AddWithValue("round", current.Round);
        command.Parameters.AddWithValue("tenant", tenant.Value);
        command.Parameters.AddWithValue("origin", origin);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
