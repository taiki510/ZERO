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
                        var key = LoginKey.Of(code, LoginId.Parse(reader.GetString(0)));
                        familiar.Remember(key, SourceKey.FromStored(reader.GetFieldValue<System.Net.IPNetwork>(1)), reader.GetFieldValue<DateTimeOffset>(2));
                        loaded++;
                    }
                }

                await unitOfWork.RollbackAsync(cancellationToken);
            }

            LogLoaded(logger, tenants.Count, loaded);
            return true;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            LogLoadFailed(logger, ex.GetType().Name);
            return false;
        }
    }

    [LoggerMessage(EventId = 8321, Level = LogLevel.Information, Message = "なじみの接続元の記憶を DB から作り直しました（医療機関 {Tenants} 件、{Entries} 件）。")]
    private static partial void LogLoaded(ILogger logger, int tenants, int entries);

    [LoggerMessage(EventId = 8322, Level = LogLevel.Warning, Message = "なじみの接続元の記憶を DB から作り直せませんでした（{Error}）。起動は続け、間を空けて取り直します。")]
    private static partial void LogLoadFailed(ILogger logger, string error);
}
