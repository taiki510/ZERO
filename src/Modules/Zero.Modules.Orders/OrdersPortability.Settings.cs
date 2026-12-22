using System.Text.Json;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Modules.Access;

namespace Zero.Modules.Orders;

/// <summary>
/// Orders の設定の変更の記録（orders.setting_change。lab-results-review.md 12節・5.6、tenant-export.md 20.12）。継続管理の前例（care.setting_change を書き出し、
/// care.setting は変更の記録から作り直す）に合わせる。取り込みでは、変更の記録の値を取り込み先のいまの定義で読み直し、読めなければ拒む（黙って failSafe に倒さない）。
/// キーごとに revision が1から欠けずに続き、oldValue が前の行の value であることも確かめる。拒む理由には値・理由の文字を出さない（20.8）。
/// </summary>
internal sealed partial class OrdersPortableSection
{
    internal static readonly PortableItemType SettingChange = new("orders.setting_change", "orders/setting_change.ndjson",
        ["id", "key", "revision", "oldValue", "value", "reason", "changedAt", "changedBy"], SinceFormatVersion: LabReviewSince);

    /// <summary>設定のキーが今の定義にない、または値が今の定義で読めない。</summary>
    internal const string SettingInvalidRule = "orders.setting_invalid";

    /// <summary>キーごとの revision が1から欠けずに続いていない、または oldValue が前の行の value でない。</summary>
    internal const string SettingHistoryInconsistentRule = "orders.setting_history_inconsistent";

    // ---- 書き出し（orders.setting は変更の記録から作り直すので書かない） ----

    private Task ExportSettingsAsync(IPortableWriter writer, CancellationToken cancellationToken) =>
        Write(writer, SettingChange, """
            SELECT id, key, revision, old_value::text, value::text, reason, changed_at, changed_by
            FROM orders.setting_change WHERE tenant_id = @tenant ORDER BY key, revision
            """, cancellationToken);

    // ---- 取り込み ----

    private async Task ImportSettingsAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        if (FormatVersionOf(reader) < LabReviewSince)
        {
            return; // 古い版には設定がない（版18で足した。足すだけの変更なので知らせない。値なし＝既定のまま）
        }

        var ids = new HashSet<Guid>();
        var rows = new List<PortableRow>();
        foreach (var row in reader.Rows(SettingChange))
        {
            if (!ids.Add(row.Uuid("id")))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (!OrdersSettingKeys.IsKnown(row.Text("key")))
            {
                throw row.Violation("key", SettingInvalidRule);
            }

            if (!SettingValueReadable(row.Text("key"), row.NullableText("value")))
            {
                throw row.Violation("value", SettingInvalidRule);
            }

            var reason = row.Text("reason");
            if (reason.Trim().Length is 0 or > 500)
            {
                throw row.Violation("reason", "value.invalid");
            }

            rows.Add(row);
        }

        foreach (var group in rows.GroupBy(r => r.Text("key"), StringComparer.Ordinal))
        {
            string? previous = null;
            var expected = 1L;
            foreach (var row in group.OrderBy(r => r.Number("revision")))
            {
                if (row.Number("revision") != expected || !SameJson(row.NullableText("oldValue"), previous))
                {
                    throw row.Violation("revision", SettingHistoryInconsistentRule);
                }

                previous = row.NullableText("value");
                expected++;
            }
        }

        if (rows.Count == 0)
        {
            return;
        }

        // 変えた職員：その時点で settings.update を持つ職員の利用者（行単位のセキュリティの内側。別の医療機関の利用者は見えないので reference.missing）。
        var staffOf = await staffCheck.StaffOfUsersAsync(rows.Select(r => r.Id<UserId>("changedBy")).Distinct().ToList(), cancellationToken);
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        foreach (var row in rows)
        {
            if (!staffOf.TryGetValue(row.Id<UserId>("changedBy"), out var staff))
            {
                throw row.Violation("changedBy", "reference.missing");
            }

            staffUses.Add((row, "changedBy", new PortableStaffUse(staff, new DateTimeOffset(row.Timestamp("changedAt"), TimeSpan.Zero), Operation.SettingsUpdate)));
        }

        await staffCheck.RequireAllAsync(staffUses, cancellationToken);

        foreach (var row in rows)
        {
            await Exec("""
                INSERT INTO orders.setting_change (tenant_id, id, key, revision, old_value, value, reason, changed_by, changed_at)
                VALUES (@tenant, @id, @key, @revision, @old::jsonb, @value::jsonb, @reason, @by, @at)
                """, cancellationToken, ("id", row.Uuid("id")), ("key", row.Text("key")), ("revision", row.Number("revision")), ("old", row.NullableText("oldValue")),
                ("value", row.NullableText("value")), ("reason", row.Text("reason")), ("by", row.Id<UserId>("changedBy").Value), ("at", row.Timestamp("changedAt")));
        }

        foreach (var latest in rows.GroupBy(r => r.Text("key"), StringComparer.Ordinal).Select(g => g.MaxBy(r => r.Number("revision"))!))
        {
            await Exec("""
                INSERT INTO orders.setting (tenant_id, key, value, revision, updated_at, updated_by)
                VALUES (@tenant, @key, @value::jsonb, @revision, @at, @by)
                """, cancellationToken, ("key", latest.Text("key")), ("value", latest.NullableText("value")), ("revision", latest.Number("revision")),
                ("at", latest.Timestamp("changedAt")), ("by", latest.Id<UserId>("changedBy").Value));
        }
    }

    /// <summary>キーごとの定義で値を確かめる（目立たせる日数は 1〜90、次回の目安の「過ぎた」の日数は 1〜365、処方箋の医師の氏名の刷り方は seal・signature。<see cref="OrdersSettingKeys.TryParse"/>）。</summary>
    private static bool SettingValueReadable(string key, string? stored)
    {
        if (stored is null)
        {
            return true; // 既定に戻した変更
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            return OrdersSettingKeys.TryParse(key, document.RootElement, out _, out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool SameJson(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        try
        {
            using var x = JsonDocument.Parse(a);
            using var y = JsonDocument.Parse(b);
            return JsonElement.DeepEquals(x.RootElement, y.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
