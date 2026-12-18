using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Settings;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;

namespace Zero.Modules.Reception;

/// <summary>状態の表示名の組と出どころ（docs/specs/reception-list-remaining.md 6.3・7.1 の statusLabels・statusLabelsSource）。</summary>
/// <param name="Labels">7つの符号すべての有効な表示名（符号の順）。</param>
/// <param name="Source">stored・default・failSafe（tenant-settings.md 4.4）。</param>
internal sealed record StatusLabelsRead(IReadOnlyDictionary<string, string> Labels, string Source);

/// <summary>
/// 状態の表示名の設定 <c>reception.status_labels</c> の定義と検証（6.3、ADR-0055 の決定4）。符号は変えず、表示名だけを医療機関ごとに上書きする。
/// 表示名は画面だけが使い、API・DB・書き出し・FHIR・監査は符号のまま。状態を消す・隠す・足す設定は作らない。
/// </summary>
internal static class StatusLabelRules
{
    public const string Key = "reception.status_labels";

    public const int MaxLength = 10;

    /// <summary>7つの符号と既定の名前（visit-flow.md 5.1 の表の「名前」と会計済み）。並びは状態の順。</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Defaults =
    [
        (EncounterStatusCodes.Accepted, "受付済み"),
        (EncounterStatusCodes.PreExamined, "予診済み"),
        (EncounterStatusCodes.InExamination, "診察中"),
        (EncounterStatusCodes.ExaminationFinished, "診察終了"),
        (EncounterStatusCodes.AwaitingBilling, "会計待ち"),
        (EncounterStatusCodes.Settled, "会計済み"),
        (EncounterStatusCodes.Cancelled, "取消"),
    ];

    /// <summary>絞り込みの組の名前（14.3）。表示名にしない（6.3 の7）。</summary>
    private static readonly string[] GroupNames = ["予診待ち", "診察待ち"];

    private static readonly Dictionary<string, string> DefaultByCode = Defaults.ToDictionary(d => d.Code, d => d.Name, StringComparer.Ordinal);

    public static IReadOnlyDictionary<string, string> DefaultLabels => Merge(new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>上書きを既定に重ねた7つの有効な名前（符号の順）。</summary>
    public static IReadOnlyDictionary<string, string> Merge(IReadOnlyDictionary<string, string> overrides)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (code, name) in Defaults)
        {
            result[code] = overrides.TryGetValue(code, out var o) ? o : name;
        }

        return result;
    }

    /// <summary>
    /// 値を検証して正規化する（6.3 の検証の1〜7。1つでも外れたら false と、利用者に見せる説明。値の中身は説明に入れない）。
    /// 正規化した上書き（前後の空白を除き NFC にした名前）を返す。
    /// </summary>
    public static bool TryNormalize(JsonElement value, out IReadOnlyDictionary<string, string> overrides, out string error)
    {
        overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        error = "状態の符号ごとに、1〜10文字の表示名を {\"符号\":\"表示名\"} の形で指定してください。";
        if (value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!DefaultByCode.ContainsKey(property.Name) || property.Value.ValueKind != JsonValueKind.String || result.ContainsKey(property.Name))
            {
                return false; // 知らない符号・重複したキー・文字列でない値（数・入れ子）
            }

            if (NormalizeName(property.Value.GetString()) is not { } name)
            {
                return false;
            }

            result[property.Name] = name;
        }

        var effective = Merge(result);
        if (effective.Values.Distinct(StringComparer.Ordinal).Count() != effective.Count)
        {
            error = "状態の表示名は、7つとも違う名前にしてください。";
            return false;
        }

        foreach (var (code, name) in effective)
        {
            foreach (var (otherCode, otherDefault) in Defaults.Where(d => d.Code != code))
            {
                var otherEffective = effective[otherCode];
                if (Overlaps(name, otherDefault) || Overlaps(name, otherEffective))
                {
                    error = "ほかの状態の名前と同じか、その名前を含む・含まれる表示名は使えません。";
                    return false;
                }
            }

            if (GroupNames.Contains(name, StringComparer.Ordinal))
            {
                error = "絞り込みの名前（予診待ち・診察待ち）は、状態の表示名に使えません。";
                return false;
            }
        }

        overrides = result;
        return true;
    }

    private static bool Overlaps(string a, string b) => a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal);

    /// <summary>前後の空白（全角を含む）を除き NFC にする。1〜10文字（コードポイント）で、制御文字・書式文字（Cc・Cf）を含まないものだけ。</summary>
    private static string? NormalizeName(string? text)
    {
        var name = text?.Trim().Normalize(NormalizationForm.FormC);
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        var length = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format)
            {
                return null;
            }

            length++;
        }

        return length <= MaxLength ? name : null;
    }

    /// <summary>保存した値（JSON の文字列）を読む。読めなければ false（読めないときは既定。6.3）。</summary>
    public static bool TryParseStored(string stored, out IReadOnlyDictionary<string, string> overrides)
    {
        overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(stored);
            return TryNormalize(document.RootElement, out overrides, out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>上書きを保存の形（JSON の文字列）にする。符号の順に並べる。</summary>
    public static string Serialize(IReadOnlyDictionary<string, string> overrides)
    {
        var ordered = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (code, _) in Defaults.Where(d => overrides.ContainsKey(d.Code)))
        {
            ordered[code] = overrides[code];
        }

        return JsonSerializer.Serialize(ordered);
    }
}

/// <summary>
/// 状態の表示名の設定の読み書き（いまの医療機関の値だけ。作業の単位のトランザクションの中で呼ぶ）。設定のモジュール（ADR-0014）ができるまで、
/// Access の仮の置き場所 <c>PUT /api/settings/{key}</c> がこの口に渡す（変更できるのは <c>settings.update</c> を持つ職員。呼び出し側が確かめる）。
/// 変更は追記だけの <c>reception.setting_change</c> に置き、監査には変更の記録の行を対象として残す（キー・値・理由は監査に入れない）。
/// </summary>
internal sealed partial class ReceptionSettingStore(ReceptionDbContext db, IUnitOfWork unitOfWork, IAuditRecorder recorder, ITenantContext tenant, ILogger<ReceptionSettingStore> logger)
    : ITenantSettingWriter, ITenantSettingListing
{
    private const int ReasonMaxLength = 500;

    public bool Owns(string key) => string.Equals(key, StatusLabelRules.Key, StringComparison.Ordinal);

    /// <summary>有効な表示名と出どころ。最新の記録が既定値に戻したものなら既定、読めなければ既定で failSafe（最後に有効だった値は使わない。6.3）。</summary>
    public async Task<StatusLabelsRead> ReadLabelsAsync(CancellationToken cancellationToken)
    {
        var (read, _) = await ReadWithRevisionAsync(cancellationToken);
        return read;
    }

    private async Task<(StatusLabelsRead Read, long Revision)> ReadWithRevisionAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var latest = await db.SettingChanges.AsNoTracking()
            .Where(s => s.Key == StatusLabelRules.Key)
            .OrderByDescending(s => s.Revision)
            .Select(s => new { s.Revision, s.Value })
            .FirstOrDefaultAsync(cancellationToken);
        if (latest is null)
        {
            return (new StatusLabelsRead(StatusLabelRules.DefaultLabels, "default"), 0);
        }

        if (latest.Value is null)
        {
            return (new StatusLabelsRead(StatusLabelRules.DefaultLabels, "default"), latest.Revision);
        }

        if (StatusLabelRules.TryParseStored(latest.Value, out var overrides))
        {
            return (new StatusLabelsRead(StatusLabelRules.Merge(overrides), "stored"), latest.Revision);
        }

        UnreadableSetting(logger, StatusLabelRules.Key, tenant.Required.Value);
        return (new StatusLabelsRead(StatusLabelRules.DefaultLabels, "failSafe"), latest.Revision);
    }

    public async Task<IReadOnlyList<TenantSettingListItem>> ListAsync(CancellationToken cancellationToken)
    {
        var (read, revision) = await ReadWithRevisionAsync(cancellationToken);
        var value = read.Source == "stored" ? JsonSerializer.SerializeToElement(read.Labels) : (JsonElement?)null;
        return
        [
            new TenantSettingListItem(StatusLabelRules.Key, "operation", "status_labels", null, StatusLabelRules.MaxLength, null,
                JsonSerializer.SerializeToElement(new Dictionary<string, string>()), value, read.Source, revision),
        ];
    }

    public async Task<TenantSettingWriteResult> WriteAsync(TenantSettingWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Owns(request.Key))
        {
            throw new ArgumentException("受付の設定のキーではありません。", nameof(request));
        }

        string? stored = null;
        if (request.Value is { } value)
        {
            if (!StatusLabelRules.TryNormalize(value, out var overrides, out var error))
            {
                return new TenantSettingWriteResult.Invalid(error);
            }

            stored = StatusLabelRules.Serialize(overrides);
        }

        var reason = request.Reason.Trim();
        if (reason.Length is 0 or > ReasonMaxLength)
        {
            return new TenantSettingWriteResult.Invalid("変更の理由を1〜500文字で入力してください。");
        }

        await unitOfWork.BeginAsync(cancellationToken);

        // 同じキーを同時に変える要求を1つずつにする（追記だけの表なので勧告ロック。同じ revision の一意制約が最後の守り。billing_link と同じ形）。
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('reception.setting:' || @t || ':' || @key, 0))",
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

        var changedAt = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT now() AS \"Value\"").SingleAsync(cancellationToken);
        var change = new ReceptionSettingChangeRow
        {
            Id = Guid.CreateVersion7(), Key = request.Key, Revision = current + 1, OldValue = latest?.Value, Value = stored, Reason = reason,
            ChangedBy = request.ChangedBy, ChangedAt = changedAt,
        };
        db.SettingChanges.Add(change);

        // 監査ログには、変更の記録の行を対象として指すだけ（キー・値・理由は入れない。tenant-settings.md 5.1）。
        recorder.Record(new AuditEvent(AuditAction.SettingsChanged, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.ReceptionSettingChange, new AuditTargetId(change.Id)),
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

    [LoggerMessage(EventId = 25102, Level = LogLevel.Warning, Message = "受付の設定の保存値を読めないので既定の値で動きます（キー {Key}、医療機関 {TenantId}）。")]
    private static partial void UnreadableSetting(ILogger logger, string key, Guid tenantId);
}
