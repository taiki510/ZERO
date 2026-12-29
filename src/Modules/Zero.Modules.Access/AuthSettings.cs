using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Settings;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>認証の設定の1つ（docs/specs/tenant-settings.md 7.2）。値は整数で、範囲は <see cref="AuthPolicy"/> と DB の CHECK と同じ。</summary>
internal sealed record AuthSettingDefinition(
    string Key, (int Min, int Max) Range, int Default, string Unit, Func<AuthSettingRecord, int?> Read, Action<AuthSettingRecord, int?> Write);

internal static class AuthSettings
{
    public const string LockoutFailureCount = "auth.lockout_failure_count";
    public const string LockoutDuration = "auth.lockout_duration";
    public const string IdleLockAfter = "auth.idle_lock_after";

    /// <summary>キーの順。</summary>
    public static readonly IReadOnlyList<AuthSettingDefinition> All =
    [
        new(IdleLockAfter, AuthPolicy.IdleLockAfterMinutesRange, (int)AuthPolicy.Default.IdleLockAfter.TotalMinutes, "minute", r => r.IdleLockAfterMinutes, (r, v) => r.IdleLockAfterMinutes = v),
        new(LockoutDuration, AuthPolicy.LockoutDurationMinutesRange, (int)AuthPolicy.Default.LockoutDuration.TotalMinutes, "minute", r => r.LockoutDurationMinutes, (r, v) => r.LockoutDurationMinutes = v),
        new(LockoutFailureCount, AuthPolicy.LockoutFailureCountRange, AuthPolicy.Default.LockoutFailureCount, "count", r => r.LockoutFailureCount, (r, v) => r.LockoutFailureCount = v),
    ];

    public static AuthSettingDefinition? Find(string key) => All.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.Ordinal));

    /// <summary>保存する形（JSON の整数）。既定値なら null。</summary>
    public static string? ToJson(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    /// <summary>画面に出す値。既定値（保存した値の null）は、今の既定値の数字で出す。</summary>
    public static StaffChangeService.ValuesView ValuesOf(string key, string? stored) => new(null, null, null, StaffChangeService.Json(stored ?? ToJson(Find(key)?.Default)));
}

/// <summary>
/// 認証の設定の変更と一覧（#84 の実装F、docs/specs/staff-administration.md 11.1）。変更できるのは <c>settings.update</c> を持つ管理者で、
/// 1人で変えられる（別の管理者の承認は要らず、ほかの管理者への知らせと差の一覧に出る）。ログインの入口が読む今の値は access.auth_setting に、
/// 誰が・いつ・なぜは access.auth_setting_change に置く。
/// </summary>
internal sealed class AuthSettingStore(AccessDbContext db, IUnitOfWork unitOfWork, AdminOperationGuard guard, TimeProvider clock, IAuditRecorder audit) : ITenantSettingWriter, ITenantSettingListing
{
    public IReadOnlyCollection<string> Keys { get; } = [.. AuthSettings.All.Select(s => s.Key)];

    /// <summary>設定ごとの、最も新しい版番号（変えたことがなければ項目がない）。</summary>
    private async Task<Dictionary<string, long>> RevisionsAsync(CancellationToken cancellationToken) =>
        await db.AuthSettingChanges.AsNoTracking().GroupBy(c => c.Key).Select(g => new { g.Key, Revision = g.Max(c => c.Revision) })
            .ToDictionaryAsync(g => g.Key, g => g.Revision, StringComparer.Ordinal, cancellationToken);

    public async Task<IReadOnlyList<TenantSettingListItem>> ListAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var row = await db.Settings.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var revisions = await RevisionsAsync(cancellationToken);
        return
        [
            .. AuthSettings.All.Select(s =>
            {
                var stored = row is null ? null : s.Read(row);
                // 範囲外の値は CHECK で入らないが、入っていたらログインの入口は既定値を使う（AuthPolicy.ReadAsync）。同じ値を見せ、読めないと分かるようにする。
                var readable = stored is not { } value || (value >= s.Range.Min && value <= s.Range.Max);
                return new TenantSettingListItem(s.Key, "security", "integer", s.Range.Min, s.Range.Max, s.Unit, JsonSerializer.SerializeToElement(s.Default),
                    JsonSerializer.SerializeToElement(readable ? stored ?? s.Default : s.Default), !readable ? "failSafe" : stored is null ? "default" : "stored",
                    revisions.GetValueOrDefault(s.Key));
            }),
        ];
    }

    public async Task<TenantSettingWriteResult> WriteAsync(TenantSettingWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var setting = AuthSettings.Find(request.Key) ?? throw new ArgumentException("認証の設定のキーではありません。", nameof(request));
        int? value = null;
        if (request.Value is { } sent)
        {
            // 小数・指数の書き方（30.0・3e1）・文字列の数は、整数でないので受けない。
            if (sent.ValueKind != JsonValueKind.Number || !sent.GetRawText().All(char.IsAsciiDigit) || !sent.TryGetInt32(out var number)
                || number < setting.Range.Min || number > setting.Range.Max)
            {
                return new TenantSettingWriteResult.Invalid($"{setting.Range.Min}〜{setting.Range.Max} の整数で指定してください。");
            }

            value = number;
        }

        await guard.BeginAsync(cancellationToken);
        if (!await guard.LockUsersAsync(request.ChangedBy, request.ChangedBy, cancellationToken))
        {
            await guard.DenyAsync(Operation.SettingsUpdate, request.ChangedBy);
            return new TenantSettingWriteResult.NotAllowed();
        }

        var current = (await RevisionsAsync(cancellationToken)).GetValueOrDefault(setting.Key);
        if (current != request.ExpectedRevision)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return new TenantSettingWriteResult.Conflict(current);
        }

        var row = await db.Settings.SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            row = new AuthSettingRecord();
            db.Settings.Add(row);
        }

        var change = new AuthSettingChange
        {
            Id = Guid.CreateVersion7(), Key = setting.Key, OldValue = AuthSettings.ToJson(setting.Read(row)), NewValue = AuthSettings.ToJson(value), Reason = request.Reason,
            Revision = current + 1, ChangedBy = request.ChangedBy, ChangedAt = clock.GetUtcNow(),
        };
        setting.Write(row, value);
        db.AuthSettingChanges.Add(change);
        await db.SaveChangesAsync(cancellationToken);
        audit.Record(new AuditEvent(AuditAction.SettingsChanged, AuditOutcome.Succeeded)
        {
            Actor = request.ChangedBy, Target = new AuditTarget(AuditTargetType.AuthSettingChange, AuditTargetId.From(change.Id)),
        });
        await unitOfWork.CommitAsync(cancellationToken);
        return new TenantSettingWriteResult.Saved(change.Revision, request.Value);
    }
}
