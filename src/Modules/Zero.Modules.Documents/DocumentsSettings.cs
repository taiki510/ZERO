using System.Text.Json;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Settings;
using Zero.Modules.Audit;

namespace Zero.Modules.Documents;

/// <summary>
/// Documents の設定の定義（ADR-0014、documents.md 5.6・6.10）。<see cref="ReviewAfterMonths"/>：最後に渡した療養計画書から何か月で見直しの時期を強調するか。
/// 区分 ClinicalRule、JSON の整数 1〜24。既定は値なし（強調しない）で、既定の数を画面から示さない（12節）。
/// </summary>
internal static class DocumentsSettingKeys
{
    public const string ReviewAfterMonths = "documents.care_plan.review_highlight_after_months";

    public const int MonthsMin = 1;

    public const int MonthsMax = 24;

    public static readonly IReadOnlyList<string> All = [ReviewAfterMonths];

    public static bool IsKnown(string key) => All.Contains(key, StringComparer.Ordinal);

    /// <summary>値（JSON の整数。小数・文字列の数・指数の形は受けない）を読む。書き出しの取り込みも使う。</summary>
    public static bool TryParseMonths(JsonElement value, out int months)
    {
        months = 0;
        if (value.ValueKind != JsonValueKind.Number || !value.GetRawText().All(char.IsAsciiDigit) || !value.TryGetInt32(out var number) || number is < MonthsMin or > MonthsMax)
        {
            return false;
        }

        months = number;
        return true;
    }

    /// <summary>保存した値（jsonb の文字。null は値なし）を読む。読めなければ値なしで、読めなかったことを返す（使っていないと同じに見せない）。</summary>
    public static (int? Months, bool Unreadable) Read(string? stored)
    {
        if (stored is null)
        {
            return (null, false);
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            return TryParseMonths(document.RootElement, out var months) ? (months, false) : (null, true);
        }
        catch (JsonException)
        {
            return (null, true);
        }
    }
}

/// <summary>療養計画書の見直しの時期の計算（6.10）。日付だけを受け、今日を自分で読まない。検査値・病名は使わない。</summary>
internal static class CarePlanReview
{
    /// <summary>「渡した日に N か月を足した日が今日以前になる最大の N」と、残りの日数。月末は暦の足し算の決まり（10-31 の4か月後は2月の末日）に従う。</summary>
    public static (int Months, int Days) Elapsed(DateOnly handedOn, DateOnly today)
    {
        var months = Math.Max(((today.Year - handedOn.Year) * 12) + today.Month - handedOn.Month, 0);
        if (months > 0 && handedOn.AddMonths(months) > today)
        {
            months--;
        }

        return (months, today.DayNumber - handedOn.AddMonths(months).DayNumber);
    }

    public static bool IsDue(DateOnly handedOn, DateOnly today, int afterMonths) => handedOn.AddMonths(afterMonths) <= today;
}

/// <summary>
/// Documents の設定の読み書き（いまの医療機関の値だけ）。保存先は documents.setting（いまの値）と documents.setting_change（追記だけの変更の記録）で、orders・care の設定と同じ形。
/// 設定の口（<c>PUT /api/settings/{key}</c>・<c>GET /api/settings</c>）が Kernel の口を通して使う。変えられるのは <c>settings.update</c> を持つ職員（呼び出し側が確かめる）。
/// 監査には、変更の記録の行を対象として指すだけ（キー・値・理由は入れない。tenant-settings.md 5.1）。
/// </summary>
internal sealed partial class DocumentsSettingStore(DocumentsDb db, IUnitOfWork unitOfWork, IAuditRecorder recorder, ILogger<DocumentsSettingStore> logger)
    : ITenantSettingWriter, ITenantSettingListing
{
    private const string Savepoint = "documents_setting";

    public IReadOnlyCollection<string> Keys => DocumentsSettingKeys.All;

    private async Task<(string? Value, long Revision)?> RowAsync(string key, bool forUpdate, CancellationToken ct) =>
        (await db.QueryAsync(forUpdate ? "SELECT value::text, revision FROM documents.setting WHERE key = @k FOR UPDATE" : "SELECT value::text, revision FROM documents.setting WHERE key = @k",
            r => ((string?, long)?)(DocumentsDb.Text(r, 0), r.GetInt64(1)), ct, ("k", key))).SingleOrDefault();

    /// <summary>
    /// 見直しの月数。設定の表を読めないとき（DB の失敗・決まりに合わない値）は値なしで、読めなかったことを返す。設定が読めないだけで、患者の文書の一覧と経過を止めない（6.10）。
    /// </summary>
    public async Task<(int? Months, bool Unreadable)> ReadReviewMonthsAsync(CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        await unitOfWork.Transaction.SaveAsync(Savepoint, ct);
        try
        {
            var row = await RowAsync(DocumentsSettingKeys.ReviewAfterMonths, false, ct);
            await unitOfWork.Transaction.ReleaseAsync(Savepoint, ct);
            return DocumentsSettingKeys.Read(row?.Value);
        }
        catch (PostgresException ex) when (!ct.IsCancellationRequested)
        {
            await unitOfWork.Transaction.RollbackAsync(Savepoint, ct);
            LogUnreadable(logger, ex.SqlState);
            return (null, true);
        }
    }

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "文書の設定を読めませんでした（SQLSTATE {SqlState}）")]
    private static partial void LogUnreadable(ILogger logger, string sqlState);

    public async Task<IReadOnlyList<TenantSettingListItem>> ListAsync(CancellationToken cancellationToken)
    {
        var row = await RowAsync(DocumentsSettingKeys.ReviewAfterMonths, false, cancellationToken);
        var (months, unreadable) = DocumentsSettingKeys.Read(row?.Value);
        return
        [
            new TenantSettingListItem(DocumentsSettingKeys.ReviewAfterMonths, "clinicalRule", "integer", DocumentsSettingKeys.MonthsMin, DocumentsSettingKeys.MonthsMax, "month",
                null, months is { } m ? JsonSerializer.SerializeToElement(m) : null, unreadable ? "failSafe" : row?.Value is null ? "default" : "stored", row?.Revision ?? 0),
        ];
    }

    public async Task<TenantSettingWriteResult> WriteAsync(TenantSettingWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!this.Owns(request.Key))
        {
            throw new ArgumentException("Documents の設定のキーではありません。", nameof(request));
        }

        string? stored = null;
        if (request.Value is { } value)
        {
            if (!DocumentsSettingKeys.TryParseMonths(value, out var months))
            {
                return new TenantSettingWriteResult.Invalid($"{DocumentsSettingKeys.MonthsMin}〜{DocumentsSettingKeys.MonthsMax} の整数（月）を指定してください。");
            }

            stored = JsonSerializer.Serialize(months);
        }

        var reason = request.Reason.Trim();
        if (reason.Length is 0 or > 500)
        {
            return new TenantSettingWriteResult.Invalid("変更の理由を1〜500文字で入力してください。");
        }

        await unitOfWork.BeginAsync(cancellationToken);

        // 同じキーを同時に変える要求を1つずつにする（行がなければ、最初の保存どうしは主キーの重なりで後の方が失敗する）。
        var row = await RowAsync(request.Key, true, cancellationToken);
        var current = row?.Revision ?? 0;
        if (current != request.ExpectedRevision)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return new TenantSettingWriteResult.Conflict(current);
        }

        var revision = current + 1;
        var changeId = Guid.CreateVersion7();
        try
        {
            await db.ExecAsync(row is null
                ? "INSERT INTO documents.setting (tenant_id, key, value, revision, updated_at, updated_by) VALUES (@t, @k, @v::jsonb, @r, now(), @by)"
                : "UPDATE documents.setting SET value = @v::jsonb, revision = @r, updated_at = now(), updated_by = @by WHERE key = @k",
                cancellationToken, ("k", request.Key), ("v", stored), ("r", revision), ("by", request.ChangedBy.Value));
            await db.ExecAsync("""
                INSERT INTO documents.setting_change (tenant_id, id, key, revision, old_value, value, reason, changed_by, changed_at)
                VALUES (@t, @i, @k, @r, @o::jsonb, @v::jsonb, @reason, @by, now())
                """, cancellationToken, ("i", changeId), ("k", request.Key), ("r", revision), ("o", row?.Value), ("v", stored), ("reason", reason), ("by", request.ChangedBy.Value));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return new TenantSettingWriteResult.Conflict(current + 1);
        }

        recorder.Record(new AuditEvent(AuditAction.SettingsChanged, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.DocumentsSettingChange, new AuditTargetId(changeId)),
        });
        await unitOfWork.CommitAsync(cancellationToken);
        return new TenantSettingWriteResult.Saved(revision, request.Value);
    }
}
