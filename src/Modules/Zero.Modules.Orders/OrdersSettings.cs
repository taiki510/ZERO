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

/// <summary>設定の状態（次回の目安の一覧の condition.settingState。docs/specs/next-visit-guide.md 6.8 の4）。</summary>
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
/// Orders の設定の定義（ADR-0014。設定は定義を持つモジュールが宣言する）。保存先は #534 の orders.setting・orders.setting_change を共有する。
/// <list type="bullet">
/// <item><see cref="HighlightAfterDays"/>：検査結果の未確認を目立たせる日数（docs/specs/lab-results-review.md 5.6。#534 の architect の答え
/// https://github.com/taiki510/ZERO/issues/534#issuecomment-7790073872 ）。区分 ClinicalRule、JSON の整数 1〜90。既定は値なし（目立たせない）で、
/// 保存値が読めないときも値なし（tenant-settings.md 4.3 の4。読めないことは出どころ <c>failSafe</c> で画面に出す）。
/// 検査の値を閾値・目標値と比べる設定は作らない（CASE-01-S3。LV-3）。</item>
/// <item><see cref="OverdueAfterDays"/>：「目安はあるが予約がない」の一覧で、目安の日から何日以上過ぎた行に「過ぎた」の印を付けるか
/// （docs/specs/next-visit-guide.md 3.6・4.1。#539）。区分 ClinicalRule、JSON の整数 1〜365、既定は値なし（使わない）。設定の画面に出す例は V-03 の14日【推測】。</item>
/// <item><see cref="SignatureMode"/>：処方箋の医師の氏名の刷り方（docs/specs/prescription-slips.md 3.11。#541）。区分 Operation、JSON の文字列 <c>seal</c>（押印の枠）・
/// <c>signature</c>（氏名を刷らず、手書きの署名の空き）。既定は <c>seal</c> で、保存値が読めないときも <c>seal</c>。</item>
/// </list>
/// </summary>
internal static class OrdersSettingKeys
{
    public const string HighlightAfterDays = "orders.lab_review.highlight_after_days";

    public const int HighlightMin = 1;

    public const int HighlightMax = 90;

    public const string OverdueAfterDays = "orders.next_visit_guide.overdue_after_days";

    public const int OverdueMin = 1;

    public const int OverdueMax = 365;

    public const string SignatureMode = "orders.prescription_slip.signature_mode";

    public static readonly IReadOnlyList<string> All = [HighlightAfterDays, OverdueAfterDays, SignatureMode];

    public static bool IsKnown(string key) => All.Contains(key, StringComparer.Ordinal);

    /// <summary>
    /// キーごとに値を確かめる（書き出しの取り込みでも使う）。読めれば、保存する JSON の文字列（<paramref name="stored"/>）。
    /// 読めなければ false と、利用者に見せる説明（値の中身は入れない）。
    /// </summary>
    public static bool TryParse(string key, JsonElement value, out string stored, out string? error)
    {
        if (key == SignatureMode)
        {
            stored = TryParseSignatureMode(value, out var mode) ? JsonSerializer.Serialize(mode) : string.Empty;
            error = stored.Length > 0 ? null : "seal（押印の枠）か signature（署名の空き）を指定してください。";
            return error is null;
        }

        int days;
        if (key == OverdueAfterDays)
        {
            error = TryParseDays(value, out days) ? null : $"{OverdueMin}〜{OverdueMax} の整数（日）を指定してください。";
        }
        else if (TryParseHighlightAfterDays(value, out days, out error))
        {
            error = null;
        }

        stored = error is null ? JsonSerializer.Serialize(days) : string.Empty;
        return error is null;
    }

    private static bool TryParseSignatureMode(JsonElement value, out string mode)
    {
        mode = value.ValueKind == JsonValueKind.String && value.GetString() is { } text && SignatureModes.All.Contains(text, StringComparer.Ordinal) ? text : SignatureModes.Seal;
        return value.ValueKind == JsonValueKind.String && value.GetString() == mode;
    }

    /// <summary>処方箋の医師の氏名の刷り方。値がなければ既定の seal、読めなければ seal で、出どころは FailSafe。</summary>
    public static (string Mode, OrdersSettingSource Source) ReadSignatureMode(string? stored)
    {
        if (stored is null)
        {
            return (SignatureModes.Seal, OrdersSettingSource.Default);
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            return TryParseSignatureMode(document.RootElement, out var mode) ? (mode, OrdersSettingSource.Stored) : (SignatureModes.Seal, OrdersSettingSource.FailSafe);
        }
        catch (JsonException)
        {
            return (SignatureModes.Seal, OrdersSettingSource.FailSafe);
        }
    }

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

    /// <summary>「過ぎた」の日数の値（JSON の整数。小数・文字列の数は型違い）を読む。</summary>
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
/// Orders の設定の読み書き（いまの医療機関の値だけ。作業の単位のトランザクションの中で呼ぶ）。保存先は orders.setting（いまの値）と
/// orders.setting_change（追記だけの変更の記録）で、care.setting・care.setting_change と同じ形。設定のモジュール（ADR-0014）ができるまで、
/// Access の仮の置き場所 <c>PUT /api/settings/{key}</c>・<c>GET /api/settings</c> が、Kernel の口（<see cref="ITenantSettingWriter"/>・<see cref="ITenantSettingListing"/>）を通して使う。
/// 変更できるのは <c>settings.update</c> を持つ職員（呼び出し側が確かめる）。Orders の中で値を読むときは、口を通さず
/// <see cref="ReadHighlightAfterDaysAsync"/>・<see cref="ReadOverdueAfterDaysAsync"/> を使う。
/// 監査には変更の記録の行を対象として指すだけ（キー・値・理由は入れない。tenant-settings.md 5.1）。
/// </summary>
internal sealed class OrdersSettingStore(PrescriptionStore db, IUnitOfWork unitOfWork, IAuditRecorder recorder) : ITenantSettingWriter, ITenantSettingListing
{
    public IReadOnlyCollection<string> Keys => OrdersSettingKeys.All;

    private async Task<(string? Value, long Revision)?> RowAsync(string key, CancellationToken ct) =>
        (await db.QueryAsync("SELECT value::text, revision FROM orders.setting WHERE key = @k", r => ((string?, long)?)(r.IsDBNull(0) ? null : r.GetString(0), r.GetInt64(1)),
            ct, ("k", key))).SingleOrDefault();

    /// <summary>目立たせる日数（lab-results-review.md 7.3 の highlightAfterDays と highlightAfterDaysSource）。</summary>
    public async Task<(int? Days, OrdersSettingSource Source)> ReadHighlightAfterDaysAsync(CancellationToken ct) =>
        OrdersSettingKeys.ReadHighlightAfterDays((await RowAsync(OrdersSettingKeys.HighlightAfterDays, ct))?.Value);

    /// <summary>「過ぎた」の日数（next-visit-guide.md 6.8 の4）。値・使わない・読めないを分けて返す（読めない設定を「使っていない」と同じに見せない）。</summary>
    public async Task<(int? Days, OrdersSettingState State)> ReadOverdueAfterDaysAsync(CancellationToken ct) =>
        ReadOverdueAfterDays((await RowAsync(OrdersSettingKeys.OverdueAfterDays, ct))?.Value);

    private static (int? Days, OrdersSettingState State) ReadOverdueAfterDays(string? stored)
    {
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

    /// <summary>処方箋の医師の氏名の刷り方（prescription-slips.md 3.11）。</summary>
    public async Task<string> ReadSignatureModeAsync(CancellationToken ct) => OrdersSettingKeys.ReadSignatureMode((await RowAsync(OrdersSettingKeys.SignatureMode, ct))?.Value).Mode;

    public async Task<IReadOnlyList<TenantSettingListItem>> ListAsync(CancellationToken cancellationToken)
    {
        var row = await RowAsync(OrdersSettingKeys.HighlightAfterDays, cancellationToken);
        var (days, source) = OrdersSettingKeys.ReadHighlightAfterDays(row?.Value);
        var overdueRow = await RowAsync(OrdersSettingKeys.OverdueAfterDays, cancellationToken);
        var (overdue, overdueState) = ReadOverdueAfterDays(overdueRow?.Value);
        var overdueSource = overdueState switch
        {
            OrdersSettingState.Unset => OrdersSettingSource.Default,
            OrdersSettingState.Set => OrdersSettingSource.Stored,
            _ => OrdersSettingSource.FailSafe,
        };
        var signatureRow = await RowAsync(OrdersSettingKeys.SignatureMode, cancellationToken);
        var (mode, modeSource) = OrdersSettingKeys.ReadSignatureMode(signatureRow?.Value);
        return
        [
            new TenantSettingListItem(OrdersSettingKeys.HighlightAfterDays, "clinicalRule", "integer", OrdersSettingKeys.HighlightMin, OrdersSettingKeys.HighlightMax, "day",
                null, days is { } d ? JsonSerializer.SerializeToElement(d) : null, OrdersSettingKeys.SourceName(source), row?.Revision ?? 0),
            // 設定の画面にはまだ並べない（説明の文がない）。安全設定の差の一覧には出す。
            new TenantSettingListItem(OrdersSettingKeys.OverdueAfterDays, "clinicalRule", "integer", OrdersSettingKeys.OverdueMin, OrdersSettingKeys.OverdueMax, "day",
                null, overdue is { } o ? JsonSerializer.SerializeToElement(o) : null, OrdersSettingKeys.SourceName(overdueSource), overdueRow?.Revision ?? 0, ShownInSettings: false),
            new TenantSettingListItem(OrdersSettingKeys.SignatureMode, "operation", "enum", null, null, null, JsonSerializer.SerializeToElement(SignatureModes.Seal),
                JsonSerializer.SerializeToElement(mode), OrdersSettingKeys.SourceName(modeSource), signatureRow?.Revision ?? 0),
        ];
    }

    public async Task<TenantSettingWriteResult> WriteAsync(TenantSettingWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!this.Owns(request.Key))
        {
            throw new ArgumentException("Orders の設定のキーではありません。", nameof(request));
        }

        string? stored = null;
        if (request.Value is { } value)
        {
            if (!OrdersSettingKeys.TryParse(request.Key, value, out var normalized, out var error))
            {
                return new TenantSettingWriteResult.Invalid(error!);
            }

            stored = normalized;
        }

        var reason = request.Reason.Trim();
        if (reason.Length is 0 or > 500)
        {
            return new TenantSettingWriteResult.Invalid("変更の理由を1〜500文字で入力してください。");
        }

        // 呼び出し側が作業の単位を始めていなければ始める（始めていれば何もしない）。
        await unitOfWork.BeginAsync(cancellationToken);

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
