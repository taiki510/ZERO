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

    public static bool IsKnown(string key) => string.Equals(key, ReceiptVisitOwner, StringComparison.Ordinal);
}

/// <summary>
/// 会計連携の設定の読み書き（いまの医療機関の値だけ。作業の単位のトランザクションの中で呼ぶ）。設定のモジュール（ADR-0014）ができるまで、
/// Access の仮の置き場所 <c>PUT /api/settings/{key}</c> がこの口に渡す（変更できるのは <c>settings.update</c> を持つ職員。呼び出し側が確かめる）。
/// 変更は追記だけの <c>billing_link.setting_change</c> に置き、監査には変更の記録の行を対象として残す（キー・値・理由は監査に入れない）。
/// </summary>
internal sealed class BillingLinkSettingStore(BillingLinkDbContext db, IUnitOfWork unitOfWork, TimeProvider clock, IAuditRecorder recorder, ITenantContext tenant) : ITenantSettingWriter
{
    private const int ReasonMaxLength = 500;

    public bool Owns(string key) => BillingLinkSettingKeys.IsKnown(key);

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

    /// <summary>保存されている値（JSON の文字列を表す文字列）を持ち主として読む。取り込みの確かめ（tenant-export.md 14.5節）も使う。</summary>
    internal static bool TryParseOwner(string stored, out string owner)
    {
        owner = Owners.Zero;
        try
        {
            using var document = JsonDocument.Parse(stored);
            return TryReadOwner(document.RootElement, out owner);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadOwner(JsonElement value, out string owner)
    {
        owner = Owners.Zero;
        if (value.ValueKind == JsonValueKind.String && value.GetString() is Owners.Zero or Owners.ReceiptSystem)
        {
            owner = value.GetString()!;
            return true;
        }

        return false;
    }

    public async Task<TenantSettingWriteResult> WriteAsync(TenantSettingWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Owns(request.Key))
        {
            throw new ArgumentException("会計連携の設定のキーではありません。", nameof(request));
        }

        string? stored = null;
        if (request.Value is { } value)
        {
            if (!TryReadOwner(value, out var owner))
            {
                return new TenantSettingWriteResult.Invalid("\"zero\"（ZERO が受付を持つ）か \"receipt_system\"（レセコンが受付を持つ）を指定してください。");
            }

            stored = JsonSerializer.Serialize(owner);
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

        var change = new SettingChangeRow
        {
            Id = Guid.CreateVersion7(), Key = request.Key, Revision = current + 1, OldValue = latest?.Value, Value = stored, Reason = reason,
            ChangedBy = request.ChangedBy, ChangedAt = clock.GetUtcNow(),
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
