using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Tenancy;

namespace Zero.Kernel.Data;

/// <summary>
/// 作業の単位（ADR-0012、docs/specs/audit-integrity-chain.md 5節）。要求ごとに1つの接続とトランザクションを持ち、
/// トランザクションを始めた直後に、いまの医療機関をトランザクション限りの設定で渡す（docs/specs/tenant-isolation.md 3.2節）。
/// 医療機関で分ける表への読み書きは、すべてこのトランザクションの中で行う。
/// </summary>
public interface IUnitOfWork
{
    /// <summary>トランザクションが開いているか。</summary>
    bool IsActive { get; }

    /// <summary>開いているトランザクションの接続。開いていなければ <see cref="InvalidOperationException"/>。</summary>
    DbConnection Connection { get; }

    /// <summary>開いているトランザクション。開いていなければ <see cref="InvalidOperationException"/>。</summary>
    DbTransaction Transaction { get; }

    /// <summary>接続を開き、トランザクションを始めて、いまの医療機関を設定する。すでに開いていれば何もしない。</summary>
    Task BeginAsync(CancellationToken cancellationToken);

    /// <summary>コミットの直前に行う処理を登録する（監査の記録など）。</summary>
    void OnBeforeCommit(Func<CancellationToken, Task> action);

    /// <summary>登録した処理を行ってからコミットする。失敗したら取り消して例外を出す。</summary>
    Task CommitAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 取り消す。開いていなければ何もしない。つないでいる DbContext の変更の追跡も捨てる
    /// （取り消した行が、後の保存で書き込まれたり、後の読み取りで返されたりしないように）。
    /// </summary>
    Task RollbackAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 開いているトランザクションを取り消し、新しいトランザクションで <paramref name="work"/> を行ってコミットする
    /// （失敗・拒否の記録。ADR-0012 の決定1）。新しいトランザクションにも、いまの医療機関を設定し直す。
    /// 始める前に、つないでいる DbContext の変更の追跡を捨てる。業務の処理で追加・変更したまま保存していない行や、
    /// 保存に失敗した行が、失敗の記録と一緒に書き込まれないようにするため。
    /// <paramref name="work"/> が例外を出したら、新しいトランザクションも取り消して例外を出し直す。
    /// </summary>
    Task RunInNewTransactionAsync(Func<DbConnection, DbTransaction, CancellationToken, Task> work, CancellationToken cancellationToken);
}

internal sealed class UnitOfWork : IUnitOfWork, IAsyncDisposable
{
    /// <summary>トランザクション限り（第3引数 true）。値はパラメータで渡し、SQL の文字列に埋め込まない。</summary>
    private const string SetTenantSql = "SELECT set_config('zero.tenant_id', @tenant, true)";

    private readonly TenantContext _tenant;
    private readonly NpgsqlConnection _connection;
    private readonly List<Func<CancellationToken, Task>> _beforeCommit = [];
    private readonly List<DbContext> _contexts = [];
    private NpgsqlTransaction? _transaction;

    public UnitOfWork(NpgsqlDataSource dataSource, TenantContext tenant)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(tenant);
        _tenant = tenant;
        _connection = dataSource.CreateConnection(); // 開くのは BeginAsync
        tenant.OnSet(ReapplyTenantAsync);
    }

    /// <summary>DbContext に渡す接続（まだ開いていないことがある）。DbContext は自分では開かない（割り込みが止める）。</summary>
    internal NpgsqlConnection UnderlyingConnection => _connection;

    internal NpgsqlTransaction? CurrentTransaction => _transaction;

    public bool IsActive => _transaction is not null;

    public DbConnection Connection => _transaction is not null ? _connection : throw NotActive();

    public DbTransaction Transaction => _transaction ?? throw NotActive();

    public async Task BeginAsync(CancellationToken cancellationToken)
    {
        if (_transaction is not null)
        {
            return;
        }

        if (_connection.State != ConnectionState.Open)
        {
            await _connection.OpenAsync(cancellationToken);
        }

        _transaction = await _connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        try
        {
            await ApplyTenantAsync(cancellationToken);
        }
        catch
        {
            await RollbackQuietlyAsync();
            throw;
        }

        foreach (var context in _contexts)
        {
            await context.Database.UseTransactionAsync(_transaction, cancellationToken);
        }
    }

    public void OnBeforeCommit(Func<CancellationToken, Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_transaction is null)
        {
            throw NotActive();
        }

        _beforeCommit.Add(action);
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        var transaction = _transaction ?? throw NotActive();
        try
        {
            foreach (var step in _beforeCommit.ToList())
            {
                await step(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await RollbackQuietlyAsync();
            throw;
        }

        await EndAsync(discardTracked: false); // コミットした行は追跡に残してよい（DB の状態と合っている）
    }

    public async Task RollbackAsync(CancellationToken cancellationToken)
    {
        if (_transaction is null)
        {
            return;
        }

        try
        {
            await _transaction.RollbackAsync(cancellationToken);
        }
        finally
        {
            await EndAsync(discardTracked: true);
        }
    }

    public async Task RunInNewTransactionAsync(Func<DbConnection, DbTransaction, CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        await RollbackQuietlyAsync();
        DiscardTracked(); // 開いていなかった場合も、業務の処理が追跡に残した行を捨てる
        await BeginAsync(cancellationToken);
        try
        {
            await work(_connection, _transaction!, cancellationToken);
        }
        catch
        {
            await RollbackQuietlyAsync();
            throw;
        }

        await CommitAsync(cancellationToken);
    }

    /// <summary>この要求の範囲の DbContext を、作業の単位のトランザクションにつなぐ（開いていれば今すぐ、後で開けばそのとき）。</summary>
    internal void Attach(DbContext context)
    {
        _contexts.Add(context);
        if (_transaction is not null)
        {
            context.Database.UseTransaction(_transaction);
        }
    }

    /// <summary>破棄された DbContext を外す（DI は DbContext を作業の単位より先に破棄する）。</summary>
    internal void Detach(DbContext context) => _contexts.Remove(context);

    public async ValueTask DisposeAsync()
    {
        await RollbackQuietlyAsync(); // コミットしなかった作業は取り消す
        await _connection.DisposeAsync();
    }

    private async Task ApplyTenantAsync(CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(SetTenantSql, _connection, _transaction);
        command.Parameters.AddWithValue("tenant", _tenant.Current?.Value.ToString() ?? string.Empty);
        await command.ExecuteScalarAsync(cancellationToken);
    }

    /// <summary>ログインの入口でいまの医療機関が決まったとき、開いているトランザクションにも設定し直す（3.3節）。</summary>
    private async Task ReapplyTenantAsync(CancellationToken cancellationToken)
    {
        if (_transaction is null)
        {
            return;
        }

        try
        {
            await ApplyTenantAsync(cancellationToken);
        }
        catch
        {
            await RollbackQuietlyAsync();
            throw;
        }
    }

    /// <summary>失敗の後始末としての取り消し。元の例外を隠さないよう、取り消しそのものの失敗は外に出さない。</summary>
    private async Task RollbackQuietlyAsync()
    {
        if (_transaction is null)
        {
            return;
        }

        try
        {
            await _transaction.RollbackAsync(CancellationToken.None);
        }
        catch (NpgsqlException)
        {
            // 接続が切れているなど。トランザクションはサーバー側で終わっている。
        }
        catch (InvalidOperationException)
        {
            // すでに終わったトランザクション（コミットの失敗の後など）。
        }
        finally
        {
            await EndAsync(discardTracked: true);
        }
    }

    /// <summary>
    /// トランザクションを終える。取り消したとき（<paramref name="discardTracked"/> が true）は、つないでいる DbContext の
    /// 変更の追跡も捨てる。EF Core は保存前・保存に失敗した行を Added・Modified のまま、保存してから取り消した行を
    /// Unchanged のまま残すため、捨てないと後の保存で書き込まれたり、Find が DB にない行を返したりする。
    /// </summary>
    private async Task EndAsync(bool discardTracked)
    {
        if (discardTracked)
        {
            DiscardTracked();
        }

        foreach (var context in _contexts)
        {
            await context.Database.UseTransactionAsync(null);
        }

        if (_transaction is not null)
        {
            await _transaction.DisposeAsync();
        }

        _transaction = null;
        _beforeCommit.Clear();
    }

    private void DiscardTracked()
    {
        foreach (var context in _contexts)
        {
            context.ChangeTracker.Clear();
        }
    }

    private static InvalidOperationException NotActive() =>
        new("作業の単位のトランザクションが開いていません。先に IUnitOfWork.BeginAsync を呼んでください。");
}
