using System.Text.Json;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Settings;
using Zero.Modules.Audit;

namespace Zero.Modules.Orders;

/// <summary>設定の状態（一覧の condition.settingState。docs/specs/next-visit-guide.md 6.8 の4）。</summary>
internal enum OrdersSettingState
{
    /// <summary>値がない（既定。使わない）。</summary>
    Unset,

    /// <summary>値がある。</summary>
    Set,

    /// <summary>保存値が今の定義に合わない（使わないと同じに見せない）。</summary>
    Unreadable,
}

/// <summary>
/// 指示のモジュールの設定の定義（ADR-0014。設定は定義を持つモジュールが宣言する）。
/// <see cref="OverdueAfterDays"/>：「目安はあるが予約がない」の一覧で、目安の日から何日以上過ぎた行に「過ぎた」の印を付けるか（next-visit-guide.md 3.6・4.1）。
/// 区分 ClinicalRule、JSON の整数 1〜365、既定は値なし（使わない）。設定の画面に出す例は V-03 の14日【推測】。
/// </summary>
internal static class OrdersSettingKeys
{
    public const string OverdueAfterDays = "orders.next_visit_guide.overdue_after_days";

    public const int OverdueMin = 1;

    public const int OverdueMax = 365;

    public static bool IsKnown(string key) => string.Equals(key, OverdueAfterDays, StringComparison.Ordinal);

    /// <summary>日数の値（JSON の整数。小数・文字列の数は型違い）を読む。</summary>
    public static bool TryParseDays(JsonElement value, out int days)
    {
        days = 0;
        var raw = value.ValueKind == JsonValueKind.Number ? value.GetRawText() : null;
        if (raw is not null && raw.All(c => c is >= '0' and <= '9' || c == '-') && value.TryGetInt32(out var number) && number is >= OverdueMin and <= OverdueMax)
        {
            days = number;
            return true;
        }

        return false;
    }
}

/// <summary>
/// 指示のモジュールの設定の読み書き（いまの医療機関の値だけ。作業の単位のトランザクションの中で呼ぶ）。保存先は orders.setting（いまの値）と
/// orders.setting_change（追記だけの変更の記録）で、care.setting・care.setting_change と同じ形。設定のモジュール（ADR-0014）ができるまで、
/// Access の仮の置き場所 <c>PUT /api/settings/{key}</c> がこの口に渡す（変更できるのは管理者。呼び出し側が確かめる）。
/// 監査には変更の記録の行を対象として指すだけ（キー・値・理由は入れない。tenant-settings.md 5.1）。
/// </summary>
internal sealed class OrdersSettingStore(PrescriptionStore db, IUnitOfWork unitOfWork, IAuditRecorder recorder) : ITenantSettingWriter
{
    private const int ReasonMaxLength = 500;

    public bool Owns(string key) => OrdersSettingKeys.IsKnown(key);

    /// <summary>「過ぎた」の日数（6.8 の4）。値・使わない・読めないを分けて返す（読めない設定を「使っていない」と同じに見せない）。</summary>
    public async Task<(int? Days, OrdersSettingState State)> ReadOverdueAfterDaysAsync(CancellationToken ct)
    {
        var rows = await db.QueryAsync("SELECT value::text FROM orders.setting WHERE key = @k", r => r.IsDBNull(0) ? null : r.GetString(0), ct,
            ("k", OrdersSettingKeys.OverdueAfterDays));
        var stored = rows.SingleOrDefault();
        if (stored is null)
        {
            return (null, OrdersSettingState.Unset);
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            return OrdersSettingKeys.TryParseDays(document.RootElement, out var days) ? (days, OrdersSettingState.Set) : (null, OrdersSettingState.Unreadable);
        }
        catch (JsonException)
        {
            return (null, OrdersSettingState.Unreadable);
        }
    }

    public async Task<TenantSettingWriteResult> WriteAsync(TenantSettingWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Owns(request.Key))
        {
            throw new ArgumentException("指示のモジュールの設定のキーではありません。", nameof(request));
        }

        string? stored = null;
        if (request.Value is { } value)
        {
            if (!OrdersSettingKeys.TryParseDays(value, out var days))
            {
                return new TenantSettingWriteResult.Invalid($"{OrdersSettingKeys.OverdueMin}〜{OrdersSettingKeys.OverdueMax} の整数（日）を指定してください。");
            }

            stored = JsonSerializer.Serialize(days);
        }

        var reason = request.Reason.Trim();
        if (reason.Length is 0 or > ReasonMaxLength)
        {
            return new TenantSettingWriteResult.Invalid("変更の理由を1〜500文字で入力してください。");
        }

        await unitOfWork.BeginAsync(cancellationToken);

        // 同じキーを同時に変える要求を1つずつにする（行がなければ、最初の保存どうしは主キーの重なりで後の方が失敗する）。
        var current = (await db.QueryAsync("SELECT revision, value::text FROM orders.setting WHERE key = @k FOR UPDATE",
            r => (Revision: r.GetInt64(0), Value: r.IsDBNull(1) ? null : r.GetString(1)), cancellationToken, ("k", request.Key))).SingleOrDefault();
        var revision = current == default ? 0 : current.Revision;
        if (revision != request.ExpectedRevision)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return new TenantSettingWriteResult.Conflict(revision);
        }

        var changeId = Guid.CreateVersion7();
        try
        {
            await db.ExecAsync("""
                INSERT INTO orders.setting (tenant_id, key, value, revision, updated_at, updated_by) VALUES (@t, @k, @v::jsonb, @r, now(), @by)
                ON CONFLICT (tenant_id, key) DO UPDATE SET value = EXCLUDED.value, revision = EXCLUDED.revision, updated_at = EXCLUDED.updated_at, updated_by = EXCLUDED.updated_by
                """, cancellationToken, ("t", db.TenantId), ("k", request.Key), ("v", stored), ("r", revision + 1), ("by", request.ChangedBy.Value));
            await db.ExecAsync("""
                INSERT INTO orders.setting_change (id, tenant_id, key, revision, old_value, value, reason, changed_by, changed_at)
                VALUES (@id, @t, @k, @r, @old::jsonb, @v::jsonb, @reason, @by, now())
                """, cancellationToken, ("id", changeId), ("t", db.TenantId), ("k", request.Key), ("r", revision + 1), ("old", current == default ? null : current.Value),
                ("v", stored), ("reason", reason), ("by", request.ChangedBy.Value));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return new TenantSettingWriteResult.Conflict(revision + 1);
        }

        recorder.Record(new AuditEvent(AuditAction.SettingsChanged, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.OrdersSettingChange, new AuditTargetId(changeId)),
        });
        await unitOfWork.CommitAsync(cancellationToken);
        return new TenantSettingWriteResult.Saved(revision + 1, request.Value);
    }
}
