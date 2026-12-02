using Microsoft.EntityFrameworkCore;

namespace Zero.Modules.Access;

/// <summary>
/// 医療機関ごとの認証の設定の、いま効いている値（docs/specs/authentication.md 5節、tenant-settings.md 7.2）。
/// 回数は <see cref="LockoutFailureCount"/>、時間は <see cref="TimeSpan"/> で持ち、素の int の分を受け渡さない。
/// </summary>
internal sealed record AuthPolicy(int LockoutFailureCount, TimeSpan LockoutDuration, TimeSpan IdleLockAfter)
{
    /// <summary>auth.lockout_failure_count の範囲（tenant-settings.md 7.2）。</summary>
    public static readonly (int Min, int Max) LockoutFailureCountRange = (3, 10);

    /// <summary>auth.lockout_duration（分）の範囲。</summary>
    public static readonly (int Min, int Max) LockoutDurationMinutesRange = (5, 1440);

    /// <summary>auth.idle_lock_after（分）の範囲。画面は 1〜3600 秒だけを受け取る（web-shell.md 2節）。</summary>
    public static readonly (int Min, int Max) IdleLockAfterMinutesRange = (1, 60);

    /// <summary>
    /// 既定値（設計で決めてよい値。NFR-005・NFR-012、tenant-settings.md 11節の9）：5回続けて失敗したら30分止める、
    /// 10分操作がなければロックする。
    /// </summary>
    public static readonly AuthPolicy Default = new(5, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(10));

    /// <summary>
    /// セッションの絶対の上限。無操作でなくても、ログインからこの時間が過ぎたら失効させる（1日の診療を通して使える長さ）。
    /// 医療機関の設定にはしない（構成の値。tenant-settings.md 3.1節の (C)）。
    /// </summary>
    public static readonly TimeSpan AbsoluteSessionLifetime = TimeSpan.FromHours(12);

    /// <summary>管理者の再設定で渡す仮の値の有効期限。</summary>
    public static readonly TimeSpan TemporaryPasswordLifetime = TimeSpan.FromHours(24);

    /// <summary>
    /// いまの医療機関の値を読む。行がない・列が NULL なら既定値。範囲外の値は CHECK 制約で入らないが、
    /// 入っていた場合（制約を外した直接の書き換えなど）も既定値を使う。最も厳しい端の値（1分でロックなど）に倒すと業務を止めるため
    /// （tenant-settings.md 4.3 の4、最後に有効だった値がない場合の Security の扱いと同じ）。
    /// </summary>
    public static async Task<AuthPolicy> ReadAsync(AccessDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var row = await db.Settings.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return Default;
        }

        return new AuthPolicy(
            Pick(row.LockoutFailureCount, LockoutFailureCountRange, Default.LockoutFailureCount),
            TimeSpan.FromMinutes(Pick(row.LockoutDurationMinutes, LockoutDurationMinutesRange, (int)Default.LockoutDuration.TotalMinutes)),
            TimeSpan.FromMinutes(Pick(row.IdleLockAfterMinutes, IdleLockAfterMinutesRange, (int)Default.IdleLockAfter.TotalMinutes)));
    }

    private static int Pick(int? stored, (int Min, int Max) range, int @default) =>
        stored is { } value && value >= range.Min && value <= range.Max ? value : @default;
}
