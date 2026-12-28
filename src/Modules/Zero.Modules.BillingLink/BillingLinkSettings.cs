using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Settings;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 会計連携の設定のキー（docs/specs/billing-link-m3.md 4.3。ADR-0014 の安全設定）。定義は BillingLink の中だけ（ほかのモジュールは読まない）。
/// </summary>
internal static class BillingLinkSettingKeys
{
    /// <summary>
    /// レセコンの受付の持ち主（ADR-0035 決定1）。値は JSON の文字列 <c>"zero"</c>・<c>"receipt_system"</c>。既定 <c>zero</c>。
    /// 読めないときの値は、最後に有効だった値、なければ既定。
    /// </summary>
    public const string ReceiptVisitOwner = "billing_link.receipt_visit_owner";

    /// <summary>送信のきっかけ（billing-automation.md 4節。安全設定）。JSON の文字列 staff_operation・on_physician_finalize。既定 staff_operation。</summary>
    public const string SendTrigger = "billing_link.send_trigger";

    /// <summary>「他端末使用中」の自動の送り直しの回数（安全設定）。JSON の整数 0〜10。既定 3。</summary>
    public const string TerminalBusyResendMax = "billing_link.terminal_busy_resend_max";

    /// <summary>「他端末使用中」の自動の送り直しの間隔（秒。安全設定）。JSON の整数 30〜3600。既定 120。</summary>
    public const string TerminalBusyResendInterval = "billing_link.terminal_busy_resend_interval";

    /// <summary>照合を定時に実行するか（一般）。JSON の真偽。既定 false。</summary>
    public const string ReconciliationSchedule = "billing_link.reconciliation_schedule";

    /// <summary>照合の時刻（Asia/Tokyo の0時からの分。一般）。JSON の整数 0〜1439。既定 1140（19:00）。</summary>
    public const string ReconciliationTime = "billing_link.reconciliation_time";

    /// <summary>
    /// 会計の結果の照会で伝票が見つかったら（found）、同じ手順で受付を会計済みにするか（billing-link-m3.md 14.8。安全設定）。JSON の真偽。既定 false。
    /// 読めないときは false（自動で進めない側が安全側。手で会計済みにできる）。
    /// </summary>
    public const string SettleOnInvoiceFound = "billing_link.settle_on_invoice_found";

    public static readonly IReadOnlyList<string> All =
        [ReceiptVisitOwner, SendTrigger, TerminalBusyResendMax, TerminalBusyResendInterval, ReconciliationSchedule, ReconciliationTime, SettleOnInvoiceFound];

    public static bool IsKnown(string key) => All.Contains(key, StringComparer.Ordinal);
}

/// <summary>送信のきっかけの値（billing-automation.md 4節）。</summary>
internal static class SendTriggers
{
    public const string StaffOperation = "staff_operation";
    public const string OnPhysicianFinalize = "on_physician_finalize";
}

/// <summary>
/// 会計連携の設定の値の検証（PUT /api/settings/{key} と、書き出しの取り込み（tenant-export.md 14.5）が共有する1つの部品。billing-automation.md 4節・15.3）。
/// 量は JSON の整数だけを受ける（小数・文字列の数は型違い）。
/// </summary>
internal static class BillingLinkSettingRules
{
    /// <summary>要求の値を検証し、保存する形（JSON の文字列）にする。受けられなければ false と文言。</summary>
    public static bool TryNormalize(string key, JsonElement value, out string stored, out string error)
    {
        stored = string.Empty;
        error = key switch
        {
            BillingLinkSettingKeys.ReceiptVisitOwner => "\"zero\"（ZERO が受付を持つ）か \"receipt_system\"（レセコンが受付を持つ）を指定してください。",
            BillingLinkSettingKeys.SendTrigger => "\"staff_operation\"（医事職員の操作で送る）か \"on_physician_finalize\"（医師の確定と同時に送る）を指定してください。",
            BillingLinkSettingKeys.TerminalBusyResendMax => "0〜10 の整数（回）を指定してください。",
            BillingLinkSettingKeys.TerminalBusyResendInterval => "30〜3600 の整数（秒）を指定してください。",
            BillingLinkSettingKeys.ReconciliationSchedule => "true か false を指定してください。",
            BillingLinkSettingKeys.ReconciliationTime => "0〜1439 の整数（0時からの分）を指定してください。",
            BillingLinkSettingKeys.SettleOnInvoiceFound => "true か false を指定してください。",
            _ => throw new ArgumentException("会計連携の設定のキーではありません。", nameof(key)),
        };
        switch (key)
        {
            case BillingLinkSettingKeys.ReceiptVisitOwner:
                return Text(value, [Owners.Zero, Owners.ReceiptSystem], out stored);
            case BillingLinkSettingKeys.SendTrigger:
                return Text(value, [SendTriggers.StaffOperation, SendTriggers.OnPhysicianFinalize], out stored);
            case BillingLinkSettingKeys.TerminalBusyResendMax:
                return Integer(value, 0, 10, out stored);
            case BillingLinkSettingKeys.TerminalBusyResendInterval:
                return Integer(value, 30, 3600, out stored);
            case BillingLinkSettingKeys.ReconciliationTime:
                return Integer(value, 0, 1439, out stored);
            default:
                if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    stored = JsonSerializer.Serialize(value.GetBoolean());
                    return true;
                }

                return false;
        }
    }

    /// <summary>保存されている値（JSON の文字列）がそのキーの値として読めるか。読めれば正規の形を返す。</summary>
    public static bool TryParseStored(string key, string stored, out JsonElement value)
    {
        value = default;
        try
        {
            using var document = JsonDocument.Parse(stored);
            if (!TryNormalize(key, document.RootElement, out _, out _))
            {
                return false;
            }

            value = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool Text(JsonElement value, string[] allowed, out string stored)
    {
        stored = string.Empty;
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { } text && allowed.Contains(text, StringComparer.Ordinal))
        {
            stored = JsonSerializer.Serialize(text);
            return true;
        }

        return false;
    }

    private static bool Integer(JsonElement value, int min, int max, out string stored)
    {
        stored = string.Empty;
        var raw = value.ValueKind == JsonValueKind.Number ? value.GetRawText() : null;
        if (raw is not null && raw.All(c => c is >= '0' and <= '9' || c == '-') && value.TryGetInt32(out var number) && number >= min && number <= max)
        {
            stored = JsonSerializer.Serialize(number);
            return true;
        }

        return false;
    }
}

/// <summary>
/// 自動の処理の設定の、ある時点の値（billing-automation.md 4節）。<paramref name="OnFinalizeSince"/> は送信のきっかけが on_physician_finalize のとき、
/// そう変えた時刻（続けて on_physician_finalize の記録が並ぶときは、その最初の記録の時刻）。
/// </summary>
internal sealed record AutomationSettings(
    string SendTrigger, DateTimeOffset? OnFinalizeSince, int ResendMax, int ResendIntervalSeconds, bool ReconciliationSchedule, int ReconciliationMinutes)
{
    public const int DefaultResendMax = 3;
    public const int DefaultResendInterval = 120;
    public const int DefaultReconciliationMinutes = 1140;
}

/// <summary>
/// 会計連携の設定の読み書き（いまの医療機関の値だけ。作業の単位のトランザクションの中で呼ぶ）。設定のモジュール（ADR-0014）ができるまで、
/// Access の仮の置き場所 <c>PUT /api/settings/{key}</c> がこの口に渡す（変更できるのは <c>settings.update</c> を持つ職員。呼び出し側が確かめる）。
/// 変更は追記だけの <c>billing_link.setting_change</c> に置き、監査には変更の記録の行を対象として残す（キー・値・理由は監査に入れない）。
/// </summary>
internal sealed class BillingLinkSettingStore(BillingLinkDbContext db, IUnitOfWork unitOfWork, IAuditRecorder recorder, ITenantContext tenant) : ITenantSettingWriter, ITenantSettingListing
{
    private const int ReasonMaxLength = 500;

    public IReadOnlyCollection<string> Keys => BillingLinkSettingKeys.All;

    /// <summary>
    /// 設定の一覧と、安全設定の差の一覧（staff-administration.md 11章）に並べる値。ここで出す値は、実際に使う読み方
    /// （<see cref="ReadOwnerAsync"/>・<see cref="ReadAutomationAsync"/>・<see cref="ReadSettleOnInvoiceFoundAsync"/>）が返すものにそろえる。
    /// </summary>
    public async Task<IReadOnlyList<TenantSettingListItem>> ListAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var changes = await db.SettingChanges.AsNoTracking()
            .Select(s => new { s.Key, s.Value, s.Revision })
            .ToListAsync(cancellationToken);
        var owner = await ReadOwnerAsync(cancellationToken);
        var automation = await ReadAutomationAsync(cancellationToken);
        var settle = await ReadSettleOnInvoiceFoundAsync(cancellationToken);

        TenantSettingListItem Item<T>(string key, string category, string valueType, int? min, int? max, string? unit, T defaultValue, T value)
        {
            var latest = changes.Where(c => c.Key == key).MaxBy(c => c.Revision);
            var source = latest?.Value is not { } stored ? "default" : BillingLinkSettingRules.TryParseStored(key, stored, out _) ? "stored" : "failSafe";
            return new TenantSettingListItem(key, category, valueType, min, max, unit, JsonSerializer.SerializeToElement(defaultValue),
                JsonSerializer.SerializeToElement(value), source, latest?.Revision ?? 0);
        }

        return
        [
            Item(BillingLinkSettingKeys.ReceiptVisitOwner, "security", "enum", null, null, null, Owners.Zero, owner),
            Item(BillingLinkSettingKeys.ReconciliationSchedule, "operation", "boolean", null, null, null, false, automation.ReconciliationSchedule),
            Item(BillingLinkSettingKeys.ReconciliationTime, "operation", "integer", 0, 1439, "minuteOfDay",
                AutomationSettings.DefaultReconciliationMinutes, automation.ReconciliationMinutes),
            Item(BillingLinkSettingKeys.SendTrigger, "security", "enum", null, null, null, SendTriggers.StaffOperation, automation.SendTrigger),
            Item(BillingLinkSettingKeys.SettleOnInvoiceFound, "security", "boolean", null, null, null, false, settle),
            Item(BillingLinkSettingKeys.TerminalBusyResendInterval, "security", "integer", 30, 3600, "second",
                AutomationSettings.DefaultResendInterval, automation.ResendIntervalSeconds),
            Item(BillingLinkSettingKeys.TerminalBusyResendMax, "security", "integer", 0, 10, "count",
                AutomationSettings.DefaultResendMax, automation.ResendMax),
        ];
    }

    /// <summary>
    /// 今の持ち主（<see cref="Owners.Zero"/>・<see cref="Owners.ReceiptSystem"/>）。新しい revision から順に見て、最初に読める値（既定値に戻した記録なら既定）。
    /// 読める値がなければ既定（4.3 の「読めないときの値」）。
    /// </summary>
    public async Task<string> ReadOwnerAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var values = await db.SettingChanges.AsNoTracking()
            .Where(s => s.Key == BillingLinkSettingKeys.ReceiptVisitOwner)
            .OrderByDescending(s => s.Revision)
            .Select(s => s.Value)
            .ToListAsync(cancellationToken);
        foreach (var value in values)
        {
            if (value is null)
            {
                return Owners.Zero; // 既定値に戻した
            }

            if (TryParseOwner(value, out var owner))
            {
                return owner;
            }
        }

        return Owners.Zero;
    }

    /// <summary>
    /// 画面に出す設定の今の値（billing-link-m3-ui.md 10節の6。行き先の列に画面L1 を出すかと、設定の画面の案内）。表示の補助だけで、守りはサーバーの 409。
    /// revision は設定を変えるとき（PUT /api/settings/{key} の expectedRevision）に使う。
    /// </summary>
    public async Task<IResult> GetForScreenAsync(CancellationToken cancellationToken)
    {
        var owner = await ReadOwnerAsync(cancellationToken);
        var revision = await db.SettingChanges.AsNoTracking()
            .Where(s => s.Key == BillingLinkSettingKeys.ReceiptVisitOwner)
            .MaxAsync(s => (long?)s.Revision, cancellationToken) ?? 0;
        await unitOfWork.RollbackAsync(cancellationToken);
        return Results.Ok(new { receiptVisitOwner = owner, receiptVisitOwnerRevision = revision });
    }

    /// <summary>保存されている値（JSON の文字列を表す文字列）を持ち主として読む。</summary>
    internal static bool TryParseOwner(string stored, out string owner)
    {
        owner = Owners.Zero;
        if (BillingLinkSettingRules.TryParseStored(BillingLinkSettingKeys.ReceiptVisitOwner, stored, out var value))
        {
            owner = value.GetString()!;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 自動の処理の設定（billing-automation.md 4節）を1回の照会で読む。最新の記録が読めないとき（JSON でない・型違い・範囲の外）は「読めないときの値」：
    /// 安全設定は既定と最後に有効だった値のうち厳しい方（自動で外へ送ることが少ない側）、一般は最後に有効だった値（なければ既定）。
    /// </summary>
    public async Task<AutomationSettings> ReadAutomationAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        string[] keys = [BillingLinkSettingKeys.SendTrigger, BillingLinkSettingKeys.TerminalBusyResendMax, BillingLinkSettingKeys.TerminalBusyResendInterval,
            BillingLinkSettingKeys.ReconciliationSchedule, BillingLinkSettingKeys.ReconciliationTime];
        var rows = await db.SettingChanges.AsNoTracking()
            .Where(s => keys.Contains(s.Key))
            .OrderByDescending(s => s.Revision)
            .Select(s => new { s.Key, s.Value, s.ChangedAt })
            .ToListAsync(cancellationToken);
        IReadOnlyList<(string? Value, DateTimeOffset At)> Of(string key) => [.. rows.Where(r => r.Key == key).Select(r => (r.Value, r.ChangedAt))];

        // 新しい順の記録を、読める値（既定値に戻した記録は既定）か読めない（null）かに直す。
        static IReadOnlyList<(JsonElement? Value, DateTimeOffset At)> Parse(string key, IReadOnlyList<(string? Value, DateTimeOffset At)> history, JsonElement fallback) =>
            [.. history.Select(h => (h.Value is null ? fallback : BillingLinkSettingRules.TryParseStored(key, h.Value, out var v) ? v : (JsonElement?)null, h.At))];

        T Resolve<T>(string key, T fallback, Func<JsonElement, T> read, Func<T, T, T>? stricter)
        {
            var history = Parse(key, Of(key), JsonSerializer.SerializeToElement(fallback));
            if (history.Count == 0)
            {
                return fallback;
            }

            if (history[0].Value is { } latest)
            {
                return read(latest);
            }

            var lastValid = history.Skip(1).FirstOrDefault(h => h.Value is not null).Value is { } v ? read(v) : fallback;
            return stricter is null ? lastValid : stricter(fallback, lastValid);
        }

        var trigger = Resolve(BillingLinkSettingKeys.SendTrigger, SendTriggers.StaffOperation, v => v.GetString()!, (_, _) => SendTriggers.StaffOperation);
        DateTimeOffset? since = null;
        if (trigger == SendTriggers.OnPhysicianFinalize)
        {
            var history = Parse(BillingLinkSettingKeys.SendTrigger, Of(BillingLinkSettingKeys.SendTrigger), JsonSerializer.SerializeToElement(SendTriggers.StaffOperation));
            foreach (var (value, at) in history)
            {
                if (value is not { } v || v.GetString() != SendTriggers.OnPhysicianFinalize)
                {
                    break;
                }

                since = at;
            }
        }

        return new AutomationSettings(
            trigger, since,
            Resolve(BillingLinkSettingKeys.TerminalBusyResendMax, AutomationSettings.DefaultResendMax, v => v.GetInt32(), Math.Min),
            Resolve(BillingLinkSettingKeys.TerminalBusyResendInterval, AutomationSettings.DefaultResendInterval, v => v.GetInt32(), Math.Max),
            Resolve(BillingLinkSettingKeys.ReconciliationSchedule, false, v => v.GetBoolean(), null),
            Resolve(BillingLinkSettingKeys.ReconciliationTime, AutomationSettings.DefaultReconciliationMinutes, v => v.GetInt32(), null));
    }

    /// <summary>
    /// 会計の結果の照会で found なら会計済みにするか（14.8）。最新の記録が読める値ならその値、既定値に戻した記録・記録なし・読めない値なら false
    /// （安全設定の「読めないときの値」は既定と最後に有効だった値のうち厳しい方で、既定が false なのでいつも false）。
    /// </summary>
    public async Task<bool> ReadSettleOnInvoiceFoundAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var latest = await db.SettingChanges.AsNoTracking()
            .Where(s => s.Key == BillingLinkSettingKeys.SettleOnInvoiceFound)
            .OrderByDescending(s => s.Revision)
            .Select(s => new { s.Value })
            .FirstOrDefaultAsync(cancellationToken);
        return latest?.Value is { } stored
            && BillingLinkSettingRules.TryParseStored(BillingLinkSettingKeys.SettleOnInvoiceFound, stored, out var value)
            && value.ValueKind == JsonValueKind.True;
    }

    public async Task<TenantSettingWriteResult> WriteAsync(TenantSettingWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!this.Owns(request.Key))
        {
            throw new ArgumentException("会計連携の設定のキーではありません。", nameof(request));
        }

        string? stored = null;
        if (request.Value is { } value)
        {
            // 値の検証はキーごと（billing-automation.md 4節・15.1 の (2)）。範囲の外・型違いは 400 で、記録を足さない。
            if (!BillingLinkSettingRules.TryNormalize(request.Key, value, out var normalized, out var error))
            {
                return new TenantSettingWriteResult.Invalid(error);
            }

            stored = normalized;
        }

        var reason = request.Reason.Trim();
        if (reason.Length is 0 or > ReasonMaxLength)
        {
            return new TenantSettingWriteResult.Invalid("変更の理由を1〜500文字で入力してください。");
        }

        await unitOfWork.BeginAsync(cancellationToken);

        // 同じキーを同時に変える要求を1つずつにする（追記だけの表なので、医療機関の行を勧告ロックの鍵にする。同じ revision の一意制約が最後の守り）。
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('billing_link.setting:' || @t || ':' || @key, 0))",
                         (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction))
        {
            command.Parameters.AddWithValue("t", tenant.Required.Value.ToString());
            command.Parameters.AddWithValue("key", request.Key);
            await command.ExecuteScalarAsync(cancellationToken);
        }

        var latest = await db.SettingChanges.AsNoTracking()
            .Where(s => s.Key == request.Key)
            .OrderByDescending(s => s.Revision)
            .Select(s => new { s.Revision, s.Value })
            .FirstOrDefaultAsync(cancellationToken);
        var current = latest?.Revision ?? 0;
        if (current != request.ExpectedRevision)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return new TenantSettingWriteResult.Conflict(current);
        }

        // 変更の時刻は DB の時計（トランザクションの始まりの now()）で置く。確定と同時の送信は、受付の記録の確定の時刻（DB の now()）と
        // この時刻を比べる（billing-automation.md 4節・8.1）ので、同じ時計にそろえる。
        var changedAt = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT now() AS \"Value\"").SingleAsync(cancellationToken);
        var change = new SettingChangeRow
        {
            Id = Guid.CreateVersion7(), Key = request.Key, Revision = current + 1, OldValue = latest?.Value, Value = stored, Reason = reason,
            ChangedBy = request.ChangedBy, ChangedAt = changedAt,
        };
        db.SettingChanges.Add(change);

        // 監査ログには、変更の記録の行を対象として指すだけ（キー・値・理由は入れない。tenant-settings.md 5.1）。
        recorder.Record(new AuditEvent(AuditAction.SettingsChanged, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.BillingLinkSettingChange, new AuditTargetId(change.Id)),
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await unitOfWork.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return new TenantSettingWriteResult.Conflict(current + 1);
        }

        return new TenantSettingWriteResult.Saved(change.Revision, request.Value);
    }
}
