using Zero.Kernel.Identifiers;

namespace Zero.Kernel.Tenancy;

/// <summary>
/// いまの医療機関（docs/specs/tenant-isolation.md 3.1節）。要求の範囲（scope）ごとに1つ。
/// 認証したセッションからだけ決まり、要求の本文・パス・ヘッダーからは受け取らない。
/// 未設定から設定済みへ一度だけ設定でき、二度目は例外にする。
/// </summary>
public interface ITenantContext
{
    /// <summary>いまの医療機関。未設定なら null。</summary>
    TenantId? Current { get; }

    /// <summary>いまの医療機関。未設定なら <see cref="InvalidOperationException"/>。</summary>
    TenantId Required { get; }

    /// <summary>
    /// いまの医療機関を設定する。空の GUID は <see cref="ArgumentException"/>、二度目は <see cref="InvalidOperationException"/>。
    /// 作業の単位のトランザクションがすでに開いていれば、そのトランザクションにも設定し直す（3.3節）。
    /// 設定し直しに失敗したら例外が出る（作業の単位はトランザクションを取り消す）。そのときは未設定に戻り
    /// （<see cref="Required"/> は例外）、同じ要求の範囲では二度と設定できない。
    /// </summary>
    Task SetAsync(TenantId tenant, CancellationToken cancellationToken);
}

/// <summary>
/// いまの利用者を読む口（読み取りだけ。docs/specs/m2-modules.md 4節）。実装は Access が認証の情報から作り、DI に登録する。
/// 医療機関は持たない（<see cref="ITenantContext"/> から読む）。
/// </summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }

    UserId? UserId { get; }

    StaffId? StaffId { get; }

    /// <summary>
    /// いまのセッションのID（業務画面に進めるセッションのときだけ。認証されていなければ null）。読み取りだけ。
    /// 患者の画面の自動の読み直しの印をセッションに結ぶために使う（docs/specs/patient-background.md 7.1・12節）。
    /// </summary>
    Guid? SessionId { get; }
}

internal sealed class TenantContext : ITenantContext
{
    private TenantId? _current;
    private bool _broken;
    private Func<CancellationToken, Task>? _afterSet;

    public TenantId? Current => _current;

    public TenantId Required => _current ?? throw new InvalidOperationException("いまの医療機関が設定されていません。");

    public async Task SetAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        GuidIdentifier.RequireNotEmpty(tenant.Value, nameof(TenantId));
        if (_broken)
        {
            throw new InvalidOperationException("この要求では、いまの医療機関の設定に一度失敗しています。この要求の範囲は使えません。");
        }

        if (_current is not null)
        {
            throw new InvalidOperationException("いまの医療機関は、この要求の中ですでに設定されています。");
        }

        _current = tenant;
        if (_afterSet is not null)
        {
            try
            {
                await _afterSet(cancellationToken);
            }
            catch
            {
                // 開いているトランザクションへの設定し直しに失敗した（作業の単位は取り消している）。
                // 「設定済みなのにトランザクションには設定がない」状態を残さないよう未設定に戻し、
                // この要求の範囲では二度と設定できないようにする（#104 の臨床安全レビュー推奨2）。
                _current = null;
                _broken = true;
                throw;
            }
        }
    }

    /// <summary>作業の単位が、設定されたときに開いているトランザクションへ設定し直すために登録する。</summary>
    internal void OnSet(Func<CancellationToken, Task> afterSet) => _afterSet = afterSet;
}
