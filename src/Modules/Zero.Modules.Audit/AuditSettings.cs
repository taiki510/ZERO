using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Zero.Kernel.Data;
using Zero.Kernel.Settings;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Audit;

/// <summary>業務時間（NFR-019 の2「業務時間外の閲覧」）。<see cref="Start"/> 以上 <see cref="End"/> 未満が業務時間。日をまたぐ指定（22:00〜06:00）もできる。</summary>
internal sealed record WorkingHours(TimeOnly Start, TimeOnly End, TimeZoneInfo TimeZone)
{
    public bool IsWithin(DateTimeOffset at)
    {
        var local = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, TimeZone).DateTime);
        return Start < End ? local >= Start && local < End : local >= Start || local < End;
    }
}

/// <summary>一定時間内の多数の患者の閲覧（NFR-019 の2）：<see cref="Minutes"/> 分の間に <see cref="Patients"/> 人以上の別々の患者を開いた。</summary>
internal sealed record BulkViewRule(int Patients, int Minutes);

/// <summary>
/// 監査の設定（docs/specs/tenant-settings.md 7.1・7.2節の監査の行。値は医療機関が決め、既定は「条件なし」。OQ-16 の仮の方針）。
/// 設定のモジュール（ADR-0014）ができるまで、変更は <c>audit.setting_change</c>（追記だけ）に置き、最も新しい revision をいまの値とする。
/// キーは #86 の仮定（docs/specs/audit-integrity-chain.md 12節）。
/// </summary>
internal static class AuditSettingKeys
{
    /// <summary>受付のない患者を開くときに理由を選ばせるか（REQ-702 の2）。真偽。既定は false（選ばせない。記録は必ず残る）。</summary>
    public const string AccessReasonRequired = "audit.access_reason_required";

    /// <summary>業務時間外の閲覧の条件。<c>{ "start": "HH:mm", "end": "HH:mm", "timeZone": "Asia/Tokyo" }</c>。既定は条件なし。</summary>
    public const string AfterHours = "audit.screening.after_hours";

    /// <summary>多数の患者の閲覧の条件。<c>{ "patients": 2〜1000, "minutes": 1〜1440 }</c>。既定は条件なし。</summary>
    public const string BulkView = "audit.screening.bulk_view";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { AccessReasonRequired, AfterHours, BulkView };
}

/// <summary>監査の設定の読み書き（いまの医療機関の値だけ。作業の単位のトランザクションの中で呼ぶ）。</summary>
internal sealed class AuditSettingStore(AuditDbContext db, IUnitOfWork unitOfWork, ITenantContext tenantContext, IAuditRecorder recorder)
    : ITenantSettingWriter, ITenantSettingListing
{
    private const int ReasonMaxLength = 500;

    public IReadOnlyCollection<string> Keys => AuditSettingKeys.All;

    /// <summary>いまの値（最も新しい revision）。なければ、または既定値に戻したなら null。</summary>
    public async Task<(string? Value, long Revision)> ReadAsync(string key, CancellationToken cancellationToken)
    {
        var latest = await db.SettingChanges.AsNoTracking()
            .Where(s => s.Key == key)
            .OrderByDescending(s => s.Revision)
            .Select(s => new { s.Value, s.Revision })
            .FirstOrDefaultAsync(cancellationToken);
        return latest is null ? (null, 0) : (latest.Value, latest.Revision);
    }

    public async Task<bool> AccessReasonRequiredAsync(CancellationToken cancellationToken)
    {
        var (value, _) = await ReadAsync(AuditSettingKeys.AccessReasonRequired, cancellationToken);
        // 読めない値は厳しい側（選ばせる）に倒す（tenant-settings.md 4.3 の4）。
        return value is not null && (!TryParse(AuditSettingKeys.AccessReasonRequired, value, out var parsed, out _) || parsed is true);
    }

    public async Task<WorkingHours?> AfterHoursAsync(CancellationToken cancellationToken)
    {
        var (value, _) = await ReadAsync(AuditSettingKeys.AfterHours, cancellationToken);
        return value is not null && TryParse(AuditSettingKeys.AfterHours, value, out var parsed, out _) ? parsed as WorkingHours : null;
    }

    public async Task<BulkViewRule?> BulkViewAsync(CancellationToken cancellationToken)
    {
        var (value, _) = await ReadAsync(AuditSettingKeys.BulkView, cancellationToken);
        return value is not null && TryParse(AuditSettingKeys.BulkView, value, out var parsed, out _) ? parsed as BulkViewRule : null;
    }

    /// <summary>
    /// 設定の一覧と、安全設定の差の一覧（staff-administration.md 11章）に並べる値。読めない保存値は、実際に使う値
    /// （理由を選ばせるか＝選ばせる、抽出の条件＝条件なし）に倒し、出どころを <c>failSafe</c> にする。
    /// </summary>
    public async Task<IReadOnlyList<TenantSettingListItem>> ListAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var items = new List<TenantSettingListItem>();
        foreach (var key in AuditSettingKeys.All.Order(StringComparer.Ordinal))
        {
            var (stored, revision) = await ReadAsync(key, cancellationToken);
            var readable = stored is not null && TryParse(key, stored, out _, out _);
            var reasonRequired = key == AuditSettingKeys.AccessReasonRequired;
            JsonElement? value = readable ? JsonSerializer.Deserialize<JsonElement>(stored!)
                : reasonRequired ? JsonSerializer.SerializeToElement(stored is not null)
                : null;
            items.Add(new TenantSettingListItem(key, "security", reasonRequired ? "boolean" : "object", null, null, null,
                reasonRequired ? JsonSerializer.SerializeToElement(false) : null, value,
                stored is null ? "default" : readable ? "stored" : "failSafe", revision));
        }

        return items;
    }

    public async Task<TenantSettingWriteResult> WriteAsync(TenantSettingWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!this.Owns(request.Key))
        {
            throw new ArgumentException("監査の設定のキーではありません。", nameof(request));
        }

        string? stored = null;
        if (request.Value is { } value)
        {
            stored = value.GetRawText();
            if (!TryParse(request.Key, stored, out _, out var error))
            {
                return new TenantSettingWriteResult.Invalid(error!);
            }

            stored = JsonSerializer.Serialize(value); // 空白などをそろえた形で残す
        }

        var reason = request.Reason.Trim();
        if (reason.Length is 0 or > ReasonMaxLength)
        {
            return new TenantSettingWriteResult.Invalid($"変更の理由を1〜{ReasonMaxLength}文字で入力してください。");
        }

        await unitOfWork.BeginAsync(cancellationToken);

        // 同じキーの同時の変更は、主キー（医療機関・キー・revision）の重なりで後の方が失敗する（後勝ちで上書きしない）。
        var (_, current) = await ReadAsync(request.Key, cancellationToken);
        if (current != request.ExpectedRevision)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return new TenantSettingWriteResult.Conflict(current);
        }

        var id = Guid.CreateVersion7();
        await using (var command = new NpgsqlCommand(
                         """
                         INSERT INTO audit.setting_change (tenant_id, id, key, revision, value, reason, changed_by, changed_at)
                         VALUES (@tenant, @id, @key, @revision, @value, @reason, @by, clock_timestamp())
                         """,
                         (NpgsqlConnection)unitOfWork.Connection,
                         (NpgsqlTransaction)unitOfWork.Transaction))
        {
            command.Parameters.AddWithValue("tenant", tenantContext.Required.Value);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("key", request.Key);
            command.Parameters.AddWithValue("revision", current + 1);
            command.Parameters.Add(new NpgsqlParameter("value", NpgsqlDbType.Jsonb) { Value = (object?)stored ?? DBNull.Value });
            command.Parameters.AddWithValue("reason", reason);
            command.Parameters.AddWithValue("by", request.ChangedBy.Value);
            try
            {
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                await unitOfWork.RollbackAsync(cancellationToken);
                return new TenantSettingWriteResult.Conflict(current + 1);
            }
        }

        // 監査ログには、変更の記録の行を対象として指すだけ（キー・値・理由は入れない。tenant-settings.md 5.1）。
        recorder.Record(new AuditEvent(AuditAction.SettingsChanged, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.AuditSettingChange, new AuditTargetId(id)),
        });
        await unitOfWork.CommitAsync(cancellationToken);
        return new TenantSettingWriteResult.Saved(current + 1, request.Value);
    }

    /// <summary>保存値を読む。読めなければ false と、利用者に見せる説明（値の中身は入れない）。</summary>
    internal static bool TryParse(string key, string json, out object? parsed, out string? error)
    {
        parsed = null;
        error = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            switch (key)
            {
                case AuditSettingKeys.AccessReasonRequired:
                    if (root.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        parsed = root.GetBoolean();
                        return true;
                    }

                    error = "true か false で指定してください。";
                    return false;

                case AuditSettingKeys.AfterHours:
                    if (root.ValueKind == JsonValueKind.Object && OnlyProperties(root, "start", "end", "timeZone")
                        && TimeOf(root, "start") is { } start && TimeOf(root, "end") is { } end && start != end
                        && root.TryGetProperty("timeZone", out var zone) && zone.ValueKind == JsonValueKind.String
                        && TimeZoneInfo.TryFindSystemTimeZoneById(zone.GetString()!, out var timeZone))
                    {
                        parsed = new WorkingHours(start, end, timeZone);
                        return true;
                    }

                    error = "{ start: \"HH:mm\", end: \"HH:mm\", timeZone: \"Asia/Tokyo\" } の形で、start と end を違う時刻にしてください。";
                    return false;

                case AuditSettingKeys.BulkView:
                    if (root.ValueKind == JsonValueKind.Object && OnlyProperties(root, "patients", "minutes")
                        && root.TryGetProperty("patients", out var patients) && patients.TryGetInt32(out var p) && p is >= 2 and <= 1000
                        && root.TryGetProperty("minutes", out var minutes) && minutes.TryGetInt32(out var m) && m is >= 1 and <= 1440)
                    {
                        parsed = new BulkViewRule(p, m);
                        return true;
                    }

                    error = "{ patients: 2〜1000, minutes: 1〜1440 } の形で指定してください。";
                    return false;

                default:
                    error = "その設定はありません。";
                    return false;
            }
        }
        catch (JsonException)
        {
            error = "値の形が正しくありません。";
            return false;
        }
    }

    private static bool OnlyProperties(JsonElement element, params string[] names) =>
        element.EnumerateObject().All(p => names.Contains(p.Name, StringComparer.Ordinal));

    private static TimeOnly? TimeOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && TimeOnly.TryParseExact(value.GetString(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : null;
}
