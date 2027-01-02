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

    /// <summary>
    /// トランザクションを始めるたびに1つ増える番号（開いていなければ最後に始めたものの番号）。Npgsql はトランザクションの入れ物を使い回すので、
    /// 「同じトランザクションか」はこの番号で比べる（コミットの直前の処理を、取り消したトランザクションから持ち越さないため）。
    /// </summary>
    long TransactionNumber { get; }

    /// <summary>
    /// 接続を開き、トランザクションを始めて、いまの医療機関を設定する。すでに開いていれば何もしない。
    /// 接続はトランザクションの間だけ持ち、コミット・取り消しで接続のプールに返す（#147）。
    /// </summary>
    Task BeginAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 読み取りだけで、全部の照会が同じ時点を見るトランザクション（REPEATABLE READ・READ ONLY）を始め、いまの医療機関を設定する
    /// （医療機関単位の書き出し。docs/specs/tenant-export.md 6.1節の2）。書き込みの文は DB が拒む。監査の連鎖のロックは取らない。
    /// すでに開いていれば <see cref="InvalidOperationException"/>（読み書きのトランザクションを、読み取りだけと取り違えないため）。
    /// 終えるときは <see cref="RollbackAsync"/> で閉じる（書いていないので取り消しで足りる）。
    /// </summary>
    Task BeginReadOnlySnapshotAsync(CancellationToken cancellationToken);

    /// <summary>コミットの直前に行う処理を登録する（監査の記録など）。</summary>
    void OnBeforeCommit(Func<CancellationToken, Task> action);

    /// <summary>
    /// 登録した処理を行ってからコミットする。失敗したら取り消して例外を出す。
    /// COMMIT を送った後に接続が切れるなどして結果が分からないときは、取り消したとは扱わず
    /// <see cref="CommitOutcomeUnknownException"/> を出す（docs/specs/audit-integrity-chain.md 7節）。
    /// </summary>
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

    /// <summary>
    /// 開いているトランザクションに、いまの医療機関（未設定なら空）を、トランザクション限りの設定でもう一度渡す
    /// （ログインの入口で、医療機関コードが当たらなかったときにも、当たったときと同じ文を同じ順に送るため。#146、
    /// docs/specs/authentication.md 12.7節の2）。値はいまの医療機関から決め、引数では受け取らない（zero.tenant_id を書くのは Kernel だけ）。
    /// 開いていなければ <see cref="InvalidOperationException"/>。
    /// </summary>
    Task ApplyTenantAgainAsync(CancellationToken cancellationToken);
}

/// <summary>
/// COMMIT を送った後に接続が切れるなどして、コミットが済んだかどうか分からない（docs/specs/audit-integrity-chain.md 7節）。
/// 取り消しとは扱わない（DB の側ではコミットが済んでいることがある）。応答は「結果が分からない」の種類にし、利用者に確かめさせる。
/// </summary>
public sealed class CommitOutcomeUnknownException : Exception
{
    public CommitOutcomeUnknownException()
        : base("コミットの結果が分かりません（COMMIT の後に接続が切れました）。")
    {
    }

    public CommitOutcomeUnknownException(string message)
        : base(message)
    {
    }

    public CommitOutcomeUnknownException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// COMMIT を送る部品。試験だけが差し替える（COMMIT の直後の切断を起こす。設計メモ 8.2 の Commit_outcome_unknown）。
/// </summary>
internal class TransactionCommitter
{
    public virtual Task CommitAsync(NpgsqlTransaction transaction, CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);
}

internal sealed class UnitOfWork : IUnitOfWork, IAsyncDisposable
{
    /// <summary>
    /// ロックの待ちの上限（docs/specs/audit-integrity-chain.md 4節の手順1・7節・9節）。トランザクション限りで設定する。
    /// 超えた文は SQLSTATE 55P03 で止まり、応答は 503（一時的な障害）になる。値は #86 で決めた仮の値：
    /// 監査の連鎖のロックは1件の書き込みの間だけ持たれるので、通常の待ちは数十ミリ秒。5秒は、混んだときに待つ上限で、
    /// 利用者が画面で待てる長さに収める（架空のデータの負荷の測定は M4 の性能の確認で見直す）。
    /// </summary>
    internal static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);

    /// <summary>トランザクション限り（第3引数 true）。値はパラメータで渡し、SQL の文字列に埋め込まない。</summary>
    private const string SetTenantSql = "SELECT set_config('zero.tenant_id', @tenant, true)";

    private const string SetLockTimeoutSql = "SELECT set_config('lock_timeout', @timeout, true)";

    private readonly TenantContext _tenant;
    private readonly TransactionCommitter _committer;
    private readonly NpgsqlConnection _connection;
    private readonly List<Func<CancellationToken, Task>> _beforeCommit = [];
    private readonly List<DbContext> _contexts = [];
    private NpgsqlTransaction? _transaction;

    public UnitOfWork(NpgsqlDataSource dataSource, TenantContext tenant, TransactionCommitter committer)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(tenant);
        ArgumentNullException.ThrowIfNull(committer);
        _tenant = tenant;
        _committer = committer;
        _connection = dataSource.CreateConnection(); // 開くのは BeginAsync
        tenant.OnSet(ReapplyTenantAsync);
    }

    /// <summary>DbContext に渡す接続（まだ開いていないことがある）。DbContext は自分では開かない（割り込みが止める）。</summary>
    internal NpgsqlConnection UnderlyingConnection => _connection;

    internal NpgsqlTransaction? CurrentTransaction => _transaction;

    public bool IsActive => _transaction is not null;

    public long TransactionNumber { get; private set; }

    public DbConnection Connection => _transaction is not null ? _connection : throw NotActive();

    public DbTransaction Transaction => _transaction ?? throw NotActive();

    public async Task BeginAsync(CancellationToken cancellationToken)
    {
        if (_transaction is not null)
        {
            return;
        }

        await StartAsync(IsolationLevel.ReadCommitted, readOnly: false, cancellationToken);
    }

    public async Task BeginReadOnlySnapshotAsync(CancellationToken cancellationToken)
    {
        if (_transaction is not null)
        {
            throw new InvalidOperationException("作業の単位のトランザクションがすでに開いています。読み取りだけのトランザクションは、閉じてから始めます。");
        }

        await StartAsync(IsolationLevel.RepeatableRead, readOnly: true, cancellationToken);
    }

    private async Task StartAsync(IsolationLevel isolationLevel, bool readOnly, CancellationToken cancellationToken)
    {
        if (_connection.State != ConnectionState.Open)
        {
            await _connection.OpenAsync(cancellationToken);
        }

        _transaction = await _connection.BeginTransactionAsync(isolationLevel, cancellationToken);
        TransactionNumber++;
        try
        {
            if (readOnly)
            {
                // 最初の照会より前に送る（PostgreSQL は、照会の後に READ ONLY へ変えることを許さない）。
                await using var command = new NpgsqlCommand("SET TRANSACTION READ ONLY", _connection, _transaction);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var command = new NpgsqlCommand(SetLockTimeoutSql, _connection, _transaction))
            {
                command.Parameters.AddWithValue("timeout", $"{(int)LockTimeout.TotalMilliseconds}ms");
                await command.ExecuteScalarAsync(cancellationToken);
            }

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
        await RunBeforeCommitAsync(cancellationToken);
        await SendCommitAsync();
    }

    /// <summary>
    /// コミットの直前の処理（監査の記録など）を行う。失敗したら取り消して例外を出す。医療機関の取り込み（<see cref="ImportUnitOfWork"/>）は、
    /// この後に DB の役割を戻してから <see cref="SendCommitAsync"/> を呼ぶ（docs/specs/tenant-import-retry.md 4節の T6〜T9）。
    /// </summary>
    internal async Task RunBeforeCommitAsync(CancellationToken cancellationToken)
    {
        if (_transaction is null)
        {
            throw NotActive();
        }

        try
        {
            foreach (var step in _beforeCommit.ToList())
            {
                await step(cancellationToken);
            }
        }
        catch
        {
            await RollbackQuietlyAsync();
            throw;
        }
    }

    /// <summary>COMMIT を送る（<see cref="RunBeforeCommitAsync"/> の後）。</summary>
    internal async Task SendCommitAsync()
    {
        var transaction = _transaction ?? throw NotActive();
        try
        {
            // COMMIT は要求の取り消し（接続の切断）で止めない。止めると、送った後に結果が分からない状態を自分で作る。
            await _committer.CommitAsync(transaction, CancellationToken.None);
        }
        catch (PostgresException)
        {
            // サーバーが COMMIT に誤りを返した（遅延した制約の違反など）。サーバーの側で取り消されている。
            await RollbackQuietlyAsync();
            throw;
        }
        catch (Exception ex) when (ex is NpgsqlException or IOException or TimeoutException or ObjectDisposedException)
        {
            // COMMIT を送った後に接続が切れた・応答がない。コミットが済んだかどうか分からない（#104 の臨床安全レビュー、7節）。
            // 取り消しとは扱わない。PostgresException（サーバーの応答）は上で分けたので、ここに来るのは接続の層の失敗だけ。
            await RollbackQuietlyAsync();
            throw new CommitOutcomeUnknownException("コミットの結果が分かりません（COMMIT の後に接続が切れました）。", ex);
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

    public async Task ApplyTenantAgainAsync(CancellationToken cancellationToken)
    {
        if (_transaction is null)
        {
            throw NotActive();
        }

        await ReapplyTenantAsync(cancellationToken);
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

        // トランザクションの外では接続を持たない（プールに返す）。次の BeginAsync がまた開く。要求の中で重い処理（パスワードの照合など）を
        // トランザクションの間に挟んでも、その間は接続の枠を使わない（docs/specs/tenant-isolation.md 3.2節、#147）。
        await _connection.CloseAsync();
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
