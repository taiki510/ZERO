using System.Text.Json;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Settings;
using Zero.Modules.Audit;

namespace Zero.Modules.Orders;

/// <summary>設定の値の出どころ（docs/specs/tenant-settings.md 4.4 の SettingSource）。</summary>
internal enum OrdersSettingSource
{
    Stored,
    Default,
    FailSafe,
}

/// <summary>
/// Orders の設定の定義（docs/specs/lab-results-review.md 5.6。#534 の architect の答え https://github.com/taiki510/ZERO/issues/534#issuecomment-7790073872 ）。
/// いまは目立たせる日数（区分 ClinicalRule）だけ。値の形は JSON の整数（<c>{ "value": 7 }</c> の value）。範囲は 1〜90。
/// 既定は値なし（目立たせない）で、保存値が読めないときも値なし（tenant-settings.md 4.3 の4。読めないことは出どころ <c>failSafe</c> で画面に出す）。
/// 検査の値を閾値・目標値と比べる設定は作らない（CASE-01-S3。LV-3）。
/// </summary>
internal static class OrdersSettingKeys
{
    public const string HighlightAfterDays = "orders.lab_review.highlight_after_days";

    public const int HighlightMin = 1;

    public const int HighlightMax = 90;

    public static bool IsKnown(string key) => string.Equals(key, HighlightAfterDays, StringComparison.Ordinal);

    /// <summary>目立たせる日数の値を読む。読めなければ false と、利用者に見せる説明（値の中身は入れない）。</summary>
    public static bool TryParseHighlightAfterDays(JsonElement value, out int days, out string? error)
    {
        error = null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out days) && days is >= HighlightMin and <= HighlightMax)
        {
            return true;
        }

        days = 0;
        error = $"{HighlightMin}〜{HighlightMax} の整数（日数）で指定してください。";
        return false;
    }

    /// <summary>保存した値（jsonb の文字。null は値なし）を読む。読めなければ値なしで、出どころは FailSafe。</summary>
    public static (int? Days, OrdersSettingSource Source) ReadHighlightAfterDays(string? stored)
    {
        if (stored is null)
        {
            return (null, OrdersSettingSource.Default);
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            return TryParseHighlightAfterDays(document.RootElement, out var days, out _) ? (days, OrdersSettingSource.Stored) : (null, OrdersSettingSource.FailSafe);
        }
        catch (JsonException)
        {
            return (null, OrdersSettingSource.FailSafe);
        }
    }

    public static string SourceName(OrdersSettingSource source) => source switch
    {
        OrdersSettingSource.Stored => "stored",
        OrdersSettingSource.Default => "default",
        _ => "failSafe",
    };
}

/// <summary>
/// Orders の設定の読み書き（いまの医療機関の値だけ。作業の単位のトランザクションの中で呼ぶ）。設定のモジュール（ADR-0014）ができるまで、
/// Access の仮の置き場所 <c>PUT /api/settings/{key}</c>・<c>GET /api/settings</c> が、Kernel の口（<see cref="ITenantSettingWriter"/>・<see cref="ITenantSettingListing"/>）を通して使う。
/// 変更できるのは <c>settings.update</c> を持つ職員（呼び出し側が確かめる）。Orders の中で値を読むときは、口を通さず <see cref="ReadHighlightAfterDaysAsync"/> を使う。
/// </summary>
internal sealed class OrdersSettingStore(PrescriptionStore db, IUnitOfWork unitOfWork, IAuditRecorder recorder) : ITenantSettingWriter, ITenantSettingListing
{
    public bool Owns(string key) => OrdersSettingKeys.IsKnown(key);

    private async Task<(string? Value, long Revision)?> RowAsync(string key, CancellationToken ct) =>
        (await db.QueryAsync("SELECT value::text, revision FROM orders.setting WHERE key = @k", r => ((string?, long)?)(r.IsDBNull(0) ? null : r.GetString(0), r.GetInt64(1)),
            ct, ("k", key))).SingleOrDefault();

    /// <summary>目立たせる日数（7.3 の highlightAfterDays と highlightAfterDaysSource）。</summary>
    public async Task<(int? Days, OrdersSettingSource Source)> ReadHighlightAfterDaysAsync(CancellationToken ct) =>
        OrdersSettingKeys.ReadHighlightAfterDays((await RowAsync(OrdersSettingKeys.HighlightAfterDays, ct))?.Value);

    public async Task<IReadOnlyList<TenantSettingListItem>> ListAsync(CancellationToken cancellationToken)
    {
        var row = await RowAsync(OrdersSettingKeys.HighlightAfterDays, cancellationToken);
        var (days, source) = OrdersSettingKeys.ReadHighlightAfterDays(row?.Value);
        return
        [
            new TenantSettingListItem(OrdersSettingKeys.HighlightAfterDays, "clinicalRule", "integer", OrdersSettingKeys.HighlightMin, OrdersSettingKeys.HighlightMax, "day",
                null, days is { } d ? JsonSerializer.SerializeToElement(d) : null, OrdersSettingKeys.SourceName(source), row?.Revision ?? 0),
        ];
    }

    public async Task<TenantSettingWriteResult> WriteAsync(TenantSettingWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Owns(request.Key))
        {
            throw new ArgumentException("Orders の設定のキーではありません。", nameof(request));
        }

        string? stored = null;
        if (request.Value is { } value)
        {
            if (!OrdersSettingKeys.TryParseHighlightAfterDays(value, out var days, out var error))
            {
                return new TenantSettingWriteResult.Invalid(error!);
            }

            stored = JsonSerializer.Serialize(days);
        }

        var reason = request.Reason.Trim();
        if (reason.Length is 0 or > 500)
        {
            return new TenantSettingWriteResult.Invalid("変更の理由を1〜500文字で入力してください。");
        }

        // 同じキーを同時に変える要求を1つずつにする（行がなければ、最初の保存どうしは主キーの重なりで後の方が失敗する）。
        var row = (await db.QueryAsync("SELECT value::text, revision FROM orders.setting WHERE key = @k FOR UPDATE",
            r => ((string?, long)?)(r.IsDBNull(0) ? null : r.GetString(0), r.GetInt64(1)), cancellationToken, ("k", request.Key))).SingleOrDefault();
        var current = row?.Item2 ?? 0;
        if (current != request.ExpectedRevision)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return new TenantSettingWriteResult.Conflict(current);
        }

        var revision = current + 1;
        var changeId = Guid.CreateVersion7();
        try
        {
            if (row is null)
            {
                await db.ExecAsync("""
                    INSERT INTO orders.setting (tenant_id, key, value, revision, updated_at, updated_by) VALUES (@t, @k, @v::jsonb, @r, now(), @by)
                    """, cancellationToken, ("t", db.TenantId), ("k", request.Key), ("v", stored), ("r", revision), ("by", request.ChangedBy.Value));
            }
            else
            {
                await db.ExecAsync("UPDATE orders.setting SET value = @v::jsonb, revision = @r, updated_at = now(), updated_by = @by WHERE key = @k",
                    cancellationToken, ("k", request.Key), ("v", stored), ("r", revision), ("by", request.ChangedBy.Value));
            }

            await db.ExecAsync("""
                INSERT INTO orders.setting_change (tenant_id, id, key, revision, old_value, value, reason, changed_by, changed_at)
                VALUES (@t, @i, @k, @r, @o::jsonb, @v::jsonb, @reason, @by, now())
                """, cancellationToken, ("t", db.TenantId), ("i", changeId), ("k", request.Key), ("r", revision), ("o", row?.Item1), ("v", stored), ("reason", reason),
                ("by", request.ChangedBy.Value));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return new TenantSettingWriteResult.Conflict(current + 1);
        }

        // 監査ログには、変更の記録の行を対象として指すだけ（キー・値・理由は入れない。tenant-settings.md 5.1）。
        recorder.Record(new AuditEvent(AuditAction.SettingsChanged, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.OrdersSettingChange, new AuditTargetId(changeId)),
        });
        await unitOfWork.CommitAsync(cancellationToken);
        return new TenantSettingWriteResult.Saved(revision, request.Value);
    }
}
