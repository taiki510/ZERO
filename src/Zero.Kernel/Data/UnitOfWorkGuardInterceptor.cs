using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Zero.Kernel.Data;

/// <summary>
/// 医療機関で分ける表を持つ DbContext の照会が、作業の単位のトランザクションの中で出ていることを確かめる割り込み
/// （docs/specs/tenant-isolation.md 3.2節）。行単位のセキュリティの下では外の照会は0行になるだけで誤りに気づきにくいので、
/// 例外にする。DbContext が自分で接続を開こうとしたときも例外にする。
/// </summary>
internal sealed class UnitOfWorkGuardInterceptor : DbCommandInterceptor, IDbConnectionInterceptor
{
    public static readonly UnitOfWorkGuardInterceptor Instance = new();

    private UnitOfWorkGuardInterceptor()
    {
    }

    public InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
        throw OutsideUnitOfWork(eventData.Context);

    public ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
        throw OutsideUnitOfWork(eventData.Context);

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    private static void Check(DbCommand command, CommandEventData eventData)
    {
        var unitOfWork = eventData.Context switch
        {
            TenantScopedDbContext tenantScoped => tenantScoped.UnitOfWork,
            UnitOfWorkDbContext shared => shared.UnitOfWork,
            _ => null,
        };
        var transaction = unitOfWork?.CurrentTransaction;
        if (transaction is null || !ReferenceEquals(command.Transaction, transaction))
        {
            throw OutsideUnitOfWork(eventData.Context);
        }
    }

    private static InvalidOperationException OutsideUnitOfWork(DbContext? context) =>
        new($"{context?.GetType().Name ?? "DbContext"} の照会が、作業の単位のトランザクションの外で出されました。" +
            "医療機関で分ける表は、IUnitOfWork.BeginAsync の後に読み書きします。");
}
