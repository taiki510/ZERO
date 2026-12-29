using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.CareSupport.Core;
using Zero.Kernel.Data;
using Zero.Kernel.Settings;
using Zero.Modules.Audit;

namespace Zero.Modules.CareSupport;

/// <summary>設定の値の出どころ（docs/specs/tenant-settings.md 4.4 の SettingSource）。</summary>
internal enum CareSettingSource
{
    Stored,
    Default,
    FailSafe,
}

/// <summary>設定の値と出どころの組。</summary>
internal sealed record CareSettingRead<T>(T Value, CareSettingSource Source);

/// <summary>
/// 継続管理の設定の定義（docs/specs/care-followup.md 7.1節。ADR-0014）。日数の値そのもの（何日にするか）は医学的な判断を含むので、ここでは決めない。
/// 区分 ClinicalRule の日数は、既定も読めないときの値も「使わない」（tenant-settings.md 4.3 の4）。
/// 区分 Operation の「受診に数える区分」は、既定も読めないときの値も {AMB}。
/// 値の形：日数は <c>{ "days": n }</c>、使わないは <c>{ "off": true }</c>。区分の集合は <c>{ "classes": ["AMB", …] }</c>。
/// </summary>
internal static class CareSettingKeys
{
    public const string OverdueDays = "care.extraction.overdue_days";
    public const string SinceLastVisitDays = "care.extraction.since_last_visit_days";
    public const string LabOverdueDays = "care.extraction.lab_overdue_days";
    public const string NextVisitOverdueDays = "care.extraction.next_visit_overdue_days";
    public const string EarlyWindowDays = "care.extraction.early_window_days";
    public const string RepickAfterCloseDays = "care.extraction.repick_after_close_days";
    public const string VisitClasses = "care.visit_classes";

    /// <summary>日数の設定と、その範囲（7.1節の表）。</summary>
    public static readonly IReadOnlyDictionary<string, (int Min, int Max)> DayRanges = new Dictionary<string, (int, int)>(StringComparer.Ordinal)
    {
        [OverdueDays] = (1, ExtractionRules.MaxDays),
        [SinceLastVisitDays] = (1, ExtractionRules.MaxDays),
        [LabOverdueDays] = (1, LabRules.MaxDays),
        [NextVisitOverdueDays] = (1, ExtractionRules.MaxDays),
        [EarlyWindowDays] = (1, 30),
        [RepickAfterCloseDays] = (1, ExtractionRules.MaxDays),
    };

    /// <summary>受診に数える区分の候補（7.1節。外来・電話・訪問）。</summary>
    public static readonly IReadOnlySet<string> VisitClassCandidates = new HashSet<string>(StringComparer.Ordinal) { "AMB", "VR", "HH" };

    public static readonly IReadOnlySet<string> DefaultVisitClasses = new HashSet<string>(StringComparer.Ordinal) { "AMB" };

    public static readonly IReadOnlyList<string> All = [.. DayRanges.Keys, VisitClasses];

    public static bool IsKnown(string key) => All.Contains(key, StringComparer.Ordinal);

    /// <summary>日数の値を読む。使わないなら null。読めなければ false と、利用者に見せる説明（値の中身は入れない）。</summary>
    public static bool TryParseDays(string key, JsonElement value, out int? days, out string? error)
    {
        days = null;
        error = null;
        var (min, max) = DayRanges[key];
        if (value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Count() == 1)
        {
            if (value.TryGetProperty("off", out var off) && off.ValueKind == JsonValueKind.True)
            {
                return true;
            }

            if (value.TryGetProperty("days", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var parsed) && parsed >= min && parsed <= max)
            {
                days = parsed;
                return true;
            }
        }

        error = $"{{ \"days\": {min}〜{max} }} か {{ \"off\": true }} の形で指定してください。";
        return false;
    }

    /// <summary>受診に数える区分を読む。空・候補にない値・重なりは読めない。</summary>
    public static bool TryParseVisitClasses(JsonElement value, out IReadOnlySet<string> classes, out string? error)
    {
        classes = DefaultVisitClasses;
        error = null;
        if (value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Count() == 1
            && value.TryGetProperty("classes", out var array) && array.ValueKind == JsonValueKind.Array && array.GetArrayLength() > 0)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !VisitClassCandidates.Contains(item.GetString()!) || !result.Add(item.GetString()!))
                {
                    result.Clear();
                    break;
                }
            }

            if (result.Count > 0)
            {
                classes = result;
                return true;
            }
        }

        error = "{ \"classes\": [\"AMB\", \"VR\", \"HH\" のうち1つ以上] } の形で指定してください。";
        return false;
    }
}

/// <summary>
/// 継続管理の設定の読み書き（いまの医療機関の値だけ。作業の単位のトランザクションの中で呼ぶ）。設定のモジュール（ADR-0014）ができるまで、
/// Access の仮の置き場所 <c>PUT /api/settings/{key}</c> がこの口に渡す（<see cref="ITenantSettingWriter"/>）。変更できるのは管理者（呼び出し側が確かめる）。
/// </summary>
internal sealed class CareSettingStore(CareSupportDbContext db, IUnitOfWork unitOfWork, TimeProvider clock, IAuditRecorder recorder) : ITenantSettingWriter, ITenantSettingListing
{
    public IReadOnlyCollection<string> Keys => CareSettingKeys.All;

    /// <summary>設定の画面に並べる定義（画面で変えられる3つ。#1057・#561）。説明の文と危険の検討がまだないほかの設定は、安全設定の差の一覧にだけ出す。</summary>
    private static readonly string[] ShownKeys = [CareSettingKeys.NextVisitOverdueDays, CareSettingKeys.LabOverdueDays, CareSettingKeys.RepickAfterCloseDays];

    public async Task<IReadOnlyList<TenantSettingListItem>> ListAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await db.Settings.AsNoTracking().ToDictionaryAsync(r => r.Key, StringComparer.Ordinal, cancellationToken);
        return CareSettingKeys.All.Order(StringComparer.Ordinal).Select(key =>
        {
            var row = rows.GetValueOrDefault(key);
            var (revision, shown) = (row?.Revision ?? 0, ShownKeys.Contains(key, StringComparer.Ordinal));
            if (key == CareSettingKeys.VisitClasses)
            {
                var classes = ReadVisitClasses(row?.Value);
                return new TenantSettingListItem(key, "operation", "visit_classes", null, null, null, ClassList(CareSettingKeys.DefaultVisitClasses), ClassList(classes.Value),
                    SourceName(classes.Source), revision, shown);
            }

            var read = ReadDays(key, row?.Value);
            var (min, max) = CareSettingKeys.DayRanges[key];
            return new TenantSettingListItem(key, "clinicalRule", "integer", min, max, "day", null,
                read.Value is { } days ? JsonSerializer.SerializeToElement(days) : null, SourceName(read.Source), revision, shown);
        }).ToList();
    }

    private static JsonElement ClassList(IReadOnlySet<string> classes) => JsonSerializer.SerializeToElement(classes.Order(StringComparer.Ordinal));

    private static string SourceName(CareSettingSource source) => source switch
    {
        CareSettingSource.Stored => "stored",
        CareSettingSource.Default => "default",
        _ => "failSafe",
    };

    /// <summary>抽出に使う有効な設定と、出どころが FailSafe の設定のキー（6.1 の1・7.1節）。</summary>
    public async Task<(ExtractionSettings Settings, IReadOnlyDictionary<string, CareSettingSource> Sources)> ReadExtractionSettingsAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await db.Settings.AsNoTracking().ToDictionaryAsync(r => r.Key, r => r.Value, StringComparer.Ordinal, cancellationToken);
        var sources = new Dictionary<string, CareSettingSource>(StringComparer.Ordinal);
        int? Days(string key)
        {
            var read = ReadDays(key, rows.GetValueOrDefault(key));
            sources[key] = read.Source;
            return read.Value;
        }

        var visitClasses = ReadVisitClasses(rows.GetValueOrDefault(CareSettingKeys.VisitClasses));
        sources[CareSettingKeys.VisitClasses] = visitClasses.Source;
        var settings = new ExtractionSettings(
            Days(CareSettingKeys.OverdueDays), Days(CareSettingKeys.SinceLastVisitDays), Days(CareSettingKeys.EarlyWindowDays), Days(CareSettingKeys.RepickAfterCloseDays),
            visitClasses.Value) { LabOverdueDays = Days(CareSettingKeys.LabOverdueDays), NextVisitOverdueDays = Days(CareSettingKeys.NextVisitOverdueDays) };
        return (settings, sources);
    }

    /// <summary>
    /// 日数の設定を読む。保存値がない・既定に戻したなら既定（使わない）、保存値がいまの定義に合わないなら読めないときの値（使わない）で、出どころは FailSafe。
    /// 「設定していない」と見せないために出どころを返す（7.1節。HZ-202 の漏れの経路）。
    /// </summary>
    internal static CareSettingRead<int?> ReadDays(string key, string? stored)
    {
        if (stored is null)
        {
            return new CareSettingRead<int?>(null, CareSettingSource.Default);
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            return CareSettingKeys.TryParseDays(key, document.RootElement, out var days, out _)
                ? new CareSettingRead<int?>(days, CareSettingSource.Stored)
                : new CareSettingRead<int?>(null, CareSettingSource.FailSafe);
        }
        catch (JsonException)
        {
            return new CareSettingRead<int?>(null, CareSettingSource.FailSafe);
        }
    }

    internal static CareSettingRead<IReadOnlySet<string>> ReadVisitClasses(string? stored)
    {
        if (stored is null)
        {
            return new CareSettingRead<IReadOnlySet<string>>(CareSettingKeys.DefaultVisitClasses, CareSettingSource.Default);
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            return CareSettingKeys.TryParseVisitClasses(document.RootElement, out var classes, out _)
                ? new CareSettingRead<IReadOnlySet<string>>(classes, CareSettingSource.Stored)
                : new CareSettingRead<IReadOnlySet<string>>(CareSettingKeys.DefaultVisitClasses, CareSettingSource.FailSafe);
        }
        catch (JsonException)
        {
            return new CareSettingRead<IReadOnlySet<string>>(CareSettingKeys.DefaultVisitClasses, CareSettingSource.FailSafe);
        }
    }

    public async Task<TenantSettingWriteResult> WriteAsync(TenantSettingWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!this.Owns(request.Key))
        {
            throw new ArgumentException("継続管理の設定のキーではありません。", nameof(request));
        }

        string? stored = null;
        if (request.Value is { } value)
        {
            string? error;
            var valid = CareSettingKeys.DayRanges.ContainsKey(request.Key)
                ? CareSettingKeys.TryParseDays(request.Key, value, out _, out error)
                : CareSettingKeys.TryParseVisitClasses(value, out _, out error);
            if (!valid)
            {
                return new TenantSettingWriteResult.Invalid(error!);
            }

            stored = JsonSerializer.Serialize(value);
        }

        var reason = request.Reason.Trim();
        if (reason.Length is 0 or > 500)
        {
            return new TenantSettingWriteResult.Invalid("変更の理由を1〜500文字で入力してください。");
        }

        await unitOfWork.BeginAsync(cancellationToken);

        // 同じキーを同時に変える要求を1つずつにする（行がなければ、最初の保存どうしは主キーの重なりで後の方が失敗する）。
        await using (var command = new NpgsqlCommand("SELECT 1 FROM care.setting WHERE key = @key FOR UPDATE", (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction))
        {
            command.Parameters.AddWithValue("key", request.Key);
            await command.ExecuteScalarAsync(cancellationToken);
        }

        var row = await db.Settings.SingleOrDefaultAsync(s => s.Key == request.Key, cancellationToken);
        var current = row?.Revision ?? 0;
        if (current != request.ExpectedRevision)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return new TenantSettingWriteResult.Conflict(current);
        }

        var now = clock.GetUtcNow();
        var oldValue = row?.Value;
        if (row is null)
        {
            row = new SettingRow { Key = request.Key };
            db.Settings.Add(row);
        }

        row.Value = stored;
        row.Revision = current + 1;
        row.UpdatedAt = now;
        row.UpdatedBy = request.ChangedBy;
        var change = new SettingChangeRow
        {
            Id = Guid.CreateVersion7(), Key = request.Key, Revision = row.Revision, OldValue = oldValue, Value = stored, Reason = reason,
            ChangedBy = request.ChangedBy, ChangedAt = now,
        };
        db.SettingChanges.Add(change);

        // 監査ログには、変更の記録の行を対象として指すだけ（キー・値・理由は入れない。tenant-settings.md 5.1）。
        recorder.Record(new AuditEvent(AuditAction.SettingsChanged, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.CareSettingChange, new AuditTargetId(change.Id)),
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

        return new TenantSettingWriteResult.Saved(row.Revision, request.Value);
    }
}
