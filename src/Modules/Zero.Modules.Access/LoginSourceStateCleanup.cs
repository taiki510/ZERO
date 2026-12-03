using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Tenancy;

namespace Zero.Modules.Access;

/// <summary>ログインの接続元の記録の片付けの配置の設定（<c>Zero:LoginSourceCleanup</c>）。</summary>
internal sealed class LoginSourceCleanupOptions
{
    public const string Section = "Zero:LoginSourceCleanup";

    /// <summary>
    /// 背後で定期に片付けるか（既定 true）。試験のホストだけが false にする（#188 のコメントの推奨3：試験の止まった時計と DB の now() が
    /// 食い違うので、試験の最中に背後で動かさない。試験は <see cref="LoginSourceStateCleanup.CleanTenantAsync"/> などを直接呼ぶ）。
    /// false のときは起動時に警告のログを出す（本番の構成で切ったまま気づかない、を避ける）。
    /// </summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// ログインの接続元の記録（access.login_source_state）の古い行を、医療機関ごとに片付ける背後の処理
/// （#188、docs/specs/login-source-cleanup.md 4.2・5・7節、ADR-0021）。
/// <para>
/// 消すのは「ロックが効いていない、30日以内に成功していない、30日以内に失敗していない」行だけ。比べる時刻は DB の now()。
/// DB にも同じ条件の RESTRICTIVE のポリシー（login_source_state_delete_only_stale）があり、この文の条件を書き誤っても守りの行は消えない。
/// 1回のトランザクションで最大 <see cref="BatchSize"/> 行を消し、同じトランザクションで片付けの記録（access.login_source_cleanup）と
/// 監査ログ（login_sources.cleaned、操作した者は system）を残す。ほかの処理がロックしている行は待たずに飛ばす（SKIP LOCKED）。
/// </para>
/// <para>
/// 時機は起動から5分後に1回、その後は24時間ごと（医療機関の一覧が読めなければ1時間後）。実時間で計る（DI の TimeProvider は試験で止まる）。
/// 例外は背後の処理の外に出さない（ホストを止めない）。ログには医療機関IDと件数・例外の種類だけを出し、接続元・利用者は出さない。
/// </para>
/// </summary>
internal sealed partial class LoginSourceStateCleanup(
    IServiceScopeFactory scopes,
    IOptions<LoginSourceCleanupOptions> options,
    ILogger<LoginSourceStateCleanup> logger) : BackgroundService
{
    /// <summary>1回のトランザクションで消す件数の上限（記録の表の CHECK の上限と同じ）。</summary>
    internal const int BatchSize = 5000;

    /// <summary>1つの医療機関あたり、1回の実行で回すトランザクションの上限（残りは次の回）。</summary>
    internal const int MaxBatchesPerTenant = 100;

    internal static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(5);

    internal static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    internal static readonly TimeSpan RetryInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// 残す期間（時間）。なじみの接続元の判定（<see cref="LoginProtection.FamiliarFor"/>）から作り、別の値を持たない。
    /// 日でなく時間で渡す（DB の '30 days' は夏時間のある時間帯で 720 時間とずれる）。移行のポリシーの '720 hours' と一致することを試験で確かめる。
    /// </summary>
    internal static readonly int RetainHours = checked((int)LoginProtection.FamiliarFor.TotalHours);

    /// <summary>
    /// 消す行を選んでから消す。選ぶ部分は MATERIALIZED の CTE にして1回だけ評価させる（USING の副問い合わせのままだと、結合の計画によっては
    /// 副問い合わせが繰り返し評価され、LIMIT を超えて消えることがある。試験で 3 行の上限に 7 行が消えた）。
    /// </summary>
    private const string DeleteSql = """
        WITH old AS MATERIALIZED (
            SELECT tenant_id, user_id, source
            FROM access.login_source_state
            WHERE tenant_id = @tenant
              AND (locked_until IS NULL OR locked_until <= now())
              AND (last_success_at IS NULL OR last_success_at <= now() - make_interval(hours => @retain_hours))
              AND (last_failure_at IS NULL OR last_failure_at <= now() - make_interval(hours => @retain_hours))
            LIMIT @limit
            FOR UPDATE SKIP LOCKED
        )
        DELETE FROM access.login_source_state s
        USING old
        WHERE s.tenant_id = old.tenant_id AND s.user_id = old.user_id AND s.source = old.source
        """;

    private const string RecordSql = """
        INSERT INTO access.login_source_cleanup (tenant_id, id, cleaned_at, stale_before, deleted_count)
        VALUES (@tenant, @id, now(), now() - make_interval(hours => @retain_hours), @count)
        """;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            LogDisabled(logger);
            return;
        }

        var delay = FirstRunDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delay, TimeProvider.System, stoppingToken);
                delay = await RunOnceAsync(stoppingToken) ? Interval : RetryInterval;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>
    /// 有効な医療機関を1つずつ片付ける。医療機関の一覧が読めなければ false（次は1時間後）。医療機関ごとの失敗は警告のログに出して次の医療機関に進む。
    /// 止める指示のほかは、例外を外に出さない。
    /// </summary>
    internal async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<(TenantId Id, TenantCode Code)> tenants;
        try
        {
            tenants = await ListActiveTenantsAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogListFailed(logger, ex.GetType().Name);
            return false;
        }

        foreach (var (tenant, _) in tenants)
        {
            try
            {
                await CleanTenantAsync(tenant, BatchSize, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogTenantFailed(logger, tenant.Value, ex.GetType().Name);
            }
        }

        return true;
    }

    /// <summary>
    /// 1つの医療機関の古い行を片付ける。<paramref name="batchSize"/> 行ずつ別のトランザクションで消し、消した分ごとに記録と監査ログを残す。
    /// 消した件数の合計を返す。失敗したトランザクションは取り消し（消した行も記録も残らない）、例外をそのまま出す。
    /// </summary>
    internal async Task<int> CleanTenantAsync(TenantId tenant, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, BatchSize);

        var total = 0;
        for (var i = 0; i < MaxBatchesPerTenant; i++)
        {
            var deleted = await CleanBatchAsync(tenant, batchSize, cancellationToken);
            total += deleted;
            if (deleted < batchSize)
            {
                break;
            }
        }

        if (total > 0)
        {
            LogCleaned(logger, tenant.Value, total);
        }

        return total;
    }

    private async Task<IReadOnlyList<(TenantId Id, TenantCode Code)>> ListActiveTenantsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var tenants = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListActiveAsync(cancellationToken);
        await unitOfWork.RollbackAsync(cancellationToken);
        return tenants;
    }

    private async Task<int> CleanBatchAsync(TenantId tenant, int batchSize, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var committed = false;
        try
        {
            var connection = (NpgsqlConnection)unitOfWork.Connection;
            var transaction = (NpgsqlTransaction)unitOfWork.Transaction;
            int deleted;
            await using (var delete = new NpgsqlCommand(DeleteSql, connection, transaction))
            {
                // 行単位のセキュリティとは別に、アプリの側でも医療機関で絞る（tenant-isolation.md 2節の併用）。
                delete.Parameters.AddWithValue("tenant", tenant.Value);
                delete.Parameters.AddWithValue("retain_hours", RetainHours);
                delete.Parameters.AddWithValue("limit", batchSize);
                deleted = await delete.ExecuteNonQueryAsync(cancellationToken);
            }

            if (deleted == 0)
            {
                return 0;
            }

            var id = Guid.CreateVersion7();
            await using (var record = new NpgsqlCommand(RecordSql, connection, transaction))
            {
                record.Parameters.AddWithValue("tenant", tenant.Value);
                record.Parameters.AddWithValue("id", id);
                record.Parameters.AddWithValue("retain_hours", RetainHours);
                record.Parameters.AddWithValue("count", deleted);
                await record.ExecuteNonQueryAsync(cancellationToken);
            }

            // 操作した者（Actor）は入れない。いまの利用者がいないので、監査の側が system にする（#188 のコメントの推奨2）。接続元も空。
            scope.ServiceProvider.GetRequiredService<IAuditRecorder>().Record(
                new AuditEvent(AuditAction.LoginSourcesCleaned, AuditOutcome.Succeeded)
                {
                    Target = new AuditTarget(AuditTargetType.LoginSourceCleanup, new AuditTargetId(id)),
                });
            await unitOfWork.CommitAsync(cancellationToken);
            committed = true;
            return deleted;
        }
        finally
        {
            if (!committed)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
            }
        }
    }

    [LoggerMessage(EventId = 8331, Level = LogLevel.Information, Message = "ログインの接続元の記録の古い行を片付けました（医療機関 {TenantId}、{Count} 件）。")]
    private static partial void LogCleaned(ILogger logger, Guid tenantId, int count);

    [LoggerMessage(EventId = 8332, Level = LogLevel.Warning, Message = "ログインの接続元の記録の片付けに失敗しました（医療機関 {TenantId}、{Error}）。この医療機関の分は取り消し、次の回にまた試します。")]
    private static partial void LogTenantFailed(ILogger logger, Guid tenantId, string error);

    [LoggerMessage(EventId = 8333, Level = LogLevel.Warning, Message = "ログインの接続元の記録の片付けで、医療機関の一覧を読めませんでした（{Error}）。1時間後にまた試します。")]
    private static partial void LogListFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 8334, Level = LogLevel.Warning, Message = "ログインの接続元の記録の片付けを、設定（Zero:LoginSourceCleanup:Enabled）で止めています。古い行が増え続けます。")]
    private static partial void LogDisabled(ILogger logger);
}
