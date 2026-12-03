using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Tenancy;
using Zero.Modules.Tenancy;

namespace Zero.Modules.Access;

/// <summary>
/// 起動時に、L2 のなじみの接続元の記憶（<see cref="FamiliarSources"/>）を DB から作り直す（authentication.md 12.4節「記憶をDBから作り直す」、
/// 臨床安全レビュー必須1）。記憶は成功したときにしか増えないので、再起動で空になったまま攻撃者が L2 を埋め続けると、なじみの端末の医師も
/// 成功できず、記憶が戻らないため。
/// <para>
/// 要求を受け付ける前（ホストのサービスの開始）に、有効な医療機関ごとに作業の単位で医療機関を設定し、その医療機関の利用者のログインIDと、
/// 30日以内に成功した接続元を読む（医療機関をまたいで1つの照会で読まない。行単位のセキュリティと ADR-0015 をそのまま守る）。
/// DBにつながらないときは、起動を止めずに警告のログを出し、背後で間を空けて取り直す。
/// </para>
/// </summary>
internal sealed partial class FamiliarSourcesLoader(
    IServiceScopeFactory scopes,
    FamiliarSources familiar,
    TimeProvider clock,
    ILogger<FamiliarSourcesLoader> logger) : IHostedService, IDisposable
{
    private const string Sql = """
        SELECT u.login_id, s.source, s.last_success_at
        FROM access.login_source_state s
        JOIN access.user_account u ON u.tenant_id = s.tenant_id AND u.id = s.user_id
        WHERE s.last_success_at > @since
        """;

    /// <summary>読み込みに失敗したときに取り直す間隔。</summary>
    internal static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    private readonly CancellationTokenSource _stopping = new();
    private Task? _retry;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (await TryLoadAsync(cancellationToken))
        {
            return;
        }

        _retry = Task.Run(() => RetryAsync(_stopping.Token), CancellationToken.None);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _stopping.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            return; // ホストが先に破棄した（止める相手はもうない）
        }

        if (_retry is { } retry)
        {
            await retry.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    public void Dispose() => _stopping.Dispose();

    private async Task RetryAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(RetryInterval, stopping);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (await TryLoadAsync(stopping))
            {
                return;
            }
        }
    }

    /// <summary>すべての有効な医療機関の分を読む。1つでも読めなければ false（読めた分は記憶に入っている）。</summary>
    internal async Task<bool> TryLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<(Zero.Kernel.Identifiers.TenantId Id, TenantCode Code)> tenants;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await unitOfWork.BeginAsync(cancellationToken);
                tenants = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListActiveAsync(cancellationToken);
                await unitOfWork.RollbackAsync(cancellationToken);
            }

            var since = clock.GetUtcNow() - LoginProtection.FamiliarFor;
            var loaded = 0;
            var skipped = 0;
            foreach (var (tenantId, code) in tenants)
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenantId, cancellationToken);
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await unitOfWork.BeginAsync(cancellationToken);
                await using (var command = new NpgsqlCommand(Sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction))
                {
                    command.Parameters.AddWithValue("since", since);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        if (TryRead(reader, code, out var key, out var source, out var at))
                        {
                            familiar.Remember(key, source, at);
                            loaded++;
                        }
                        else
                        {
                            skipped++;
                        }
                    }
                }

                await unitOfWork.RollbackAsync(cancellationToken);
            }

            LogLoaded(logger, tenants.Count, loaded);
            if (skipped > 0)
            {
                LogRowsSkipped(logger, skipped);
            }

            return true;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            LogLoadFailed(logger, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// 1行を読む。読めない行（ログインIDや接続元の鍵の形が合わない。DB の CHECK 制約があるので通常は起こらない）は飛ばし、
    /// 起動を止めない（#183。PR #181 のセキュリティレビュー推奨3）。1行の読み違いで全員の記憶を作れなくなるより、その行だけ欠ける方がよい
    /// （欠けた分は、本人が次に成功したときか、管理者のロック解除で入れ直される。authentication.md 12.4節）。
    /// </summary>
    private static bool TryRead(NpgsqlDataReader reader, TenantCode code, out LoginKey key, out SourceKey source, out DateTimeOffset at)
    {
        key = default;
        source = default;
        at = default;
        try
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2) || !LoginId.TryParse(reader.GetString(0), out var loginId))
            {
                return false;
            }

            key = LoginKey.Of(code, loginId);
            source = SourceKey.FromStored(reader.GetFieldValue<System.Net.IPNetwork>(1));
            at = reader.GetFieldValue<DateTimeOffset>(2);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or ArgumentException)
        {
            return false;
        }
    }

    [LoggerMessage(EventId = 8323, Level = LogLevel.Warning, Message = "なじみの接続元の記憶を作り直すとき、読めない行を {Count} 件飛ばしました（ログインIDか接続元の形が合いません）。起動は続けます。")]
    private static partial void LogRowsSkipped(ILogger logger, int count);

    [LoggerMessage(EventId = 8321, Level = LogLevel.Information, Message = "なじみの接続元の記憶を DB から作り直しました（医療機関 {Tenants} 件、{Entries} 件）。")]
    private static partial void LogLoaded(ILogger logger, int tenants, int entries);

    [LoggerMessage(EventId = 8322, Level = LogLevel.Warning, Message = "なじみの接続元の記憶を DB から作り直せませんでした（{Error}）。起動は続け、間を空けて取り直します。")]
    private static partial void LogLoadFailed(ILogger logger, string error);
}
