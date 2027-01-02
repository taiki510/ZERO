using System.Data.Common;
using Npgsql;

namespace Zero.Kernel.Data;

/// <summary>
/// 医療機関の取り込み専用の作業の単位（docs/specs/tenant-import-retry.md 4・5節、ADR-0069）。取り込みの書き込みの全部を、所有者（zero_owner）の接続の
/// 1つのトランザクションにまとめ、データを入れる間だけ実行用の役割（zero_app）に切り替える。途中で失敗すれば、DB が全部を取り消す。
/// 登録するのは取り込みの組み立て（<see cref="KernelServiceCollectionExtensions.AddImportUnitOfWork"/>）だけ。役割の名前は引数で受け取らない。
/// </summary>
public interface IImportUnitOfWork
{
    /// <summary>トランザクションを始め、いまの医療機関を設定する（T1）。1つの取り込みで1回だけ。</summary>
    Task BeginAsOwnerAsync(CancellationToken cancellationToken);

    /// <summary>このトランザクションの残りを実行用の役割で動かす（T4）。切り替わったことを DB に聞いて確かめ、違えば例外。</summary>
    Task SwitchToAppRoleAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 終える（T6 の後半〜T9）：コミットの直前の処理（監査の連鎖）を行い、遅らせた制約を実行用の役割のうちに全部照らし、役割が途中で変わっていないことを
    /// 確かめてから所有者に戻し、<paramref name="asOwner"/>（有効化と成功の記録）を行ってコミットする。失敗したら取り消して例外を出す。
    /// </summary>
    Task CommitAsync(Func<CancellationToken, Task> asOwner, CancellationToken cancellationToken);

    /// <summary>取り消す（開いていなければ何もしない）。元の例外を隠さないよう、取り消しそのものの失敗は外に出さない。</summary>
    Task AbandonAsync();
}

/// <summary>
/// 各部分が使う <see cref="IUnitOfWork"/> も、この同じトランザクションを見せる。ただし、コミット・別のトランザクション・始め直しは例外にする：
/// 新しいトランザクションは所有者の役割で始まり、行単位のセキュリティと追記だけの権限の外になるため（5節）。
/// </summary>
internal sealed class ImportUnitOfWork(UnitOfWork inner) : IUnitOfWork, IImportUnitOfWork
{
    /// <summary>データを入れる間の役割（ADR-0013 の実行用の受け皿）。</summary>
    private const string AppRole = "zero_app";

    private bool _started;
    private bool _switched;

    public bool IsActive => inner.IsActive;

    public DbConnection Connection => inner.Connection;

    public DbTransaction Transaction => inner.Transaction;

    public long TransactionNumber => inner.TransactionNumber;

    public async Task BeginAsOwnerAsync(CancellationToken cancellationToken)
    {
        if (_started)
        {
            throw new InvalidOperationException("取り込みのトランザクションは、1つの取り込みで1回だけ始めます。");
        }

        _started = true;
        await inner.BeginAsync(cancellationToken);
    }

    public async Task SwitchToAppRoleAsync(CancellationToken cancellationToken)
    {
        await RunAsync(new NpgsqlCommand("SET LOCAL ROLE zero_app", OpenConnection, OpenTransaction), cancellationToken);
        await RequireAppRoleAsync(cancellationToken);
        _switched = true;
    }

    public async Task CommitAsync(Func<CancellationToken, Task> asOwner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asOwner);
        if (!_switched)
        {
            throw new InvalidOperationException("取り込みのデータは、実行用の役割に切り替えてから書きます。");
        }

        await inner.RunBeforeCommitAsync(cancellationToken);
        try
        {
            // 遅らせた制約のトリガーは、照らす時点の役割で動く。役割を戻す前に照らす（4節の T7）。
            await RunAsync(new NpgsqlCommand("SET CONSTRAINTS ALL IMMEDIATE", OpenConnection, OpenTransaction), cancellationToken);

            // 途中で所有者に戻っていれば（切り替える前のセーブポイントまで戻した、など）、行単位のセキュリティの外で書いた行がありうるので、全体を止める（T8）。
            await RequireAppRoleAsync(cancellationToken);
            await RunAsync(new NpgsqlCommand("SET LOCAL ROLE NONE", OpenConnection, OpenTransaction), cancellationToken);
            await asOwner(cancellationToken);
        }
        catch
        {
            await AbandonAsync();
            throw;
        }

        await inner.SendCommitAsync();
    }

    public async Task AbandonAsync()
    {
        try
        {
            // 取り消しは、取り消された CancellationToken で止めない（6.1節）。
            await inner.RollbackAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is NpgsqlException or IOException or InvalidOperationException)
        {
            // 接続が切れている・すでに終わっている。トランザクションはサーバー側で取り消されている。
        }
    }

    public Task BeginAsync(CancellationToken cancellationToken) =>
        inner.IsActive ? Task.CompletedTask : throw Forbidden();

    public Task BeginReadOnlySnapshotAsync(CancellationToken cancellationToken) => throw Forbidden();

    public void OnBeforeCommit(Func<CancellationToken, Task> action) => inner.OnBeforeCommit(action);

    public Task CommitAsync(CancellationToken cancellationToken) => throw Forbidden();

    public Task RollbackAsync(CancellationToken cancellationToken) => inner.RollbackAsync(cancellationToken);

    public Task RunInNewTransactionAsync(Func<DbConnection, DbTransaction, CancellationToken, Task> work, CancellationToken cancellationToken) => throw Forbidden();

    public Task ApplyTenantAgainAsync(CancellationToken cancellationToken) => inner.ApplyTenantAgainAsync(cancellationToken);

    private async Task RequireAppRoleAsync(CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT current_user::text", OpenConnection, OpenTransaction);
        if (await command.ExecuteScalarAsync(cancellationToken) as string != AppRole)
        {
            throw new InvalidOperationException("取り込みのデータを書く間の DB の役割が、実行用の役割ではありません。");
        }
    }

    private static async Task RunAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using (command)
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private NpgsqlConnection OpenConnection => (NpgsqlConnection)inner.Connection;

    private NpgsqlTransaction OpenTransaction => (NpgsqlTransaction)inner.Transaction;

    private static InvalidOperationException Forbidden() =>
        new("取り込みの部品は、自分でコミットせず、別のトランザクションも始めません（docs/specs/tenant-import-retry.md 5節）。");
}
