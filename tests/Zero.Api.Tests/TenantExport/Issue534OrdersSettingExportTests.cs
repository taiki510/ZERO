using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// Orders の設定（目立たせる日数 orders.lab_review.highlight_after_days）の書き出し・取り込み（#534、lab-results-review.md 5.6・12節。
/// architect の答え https://github.com/taiki510/ZERO/issues/534#issuecomment-7790073872 の5）。継続管理の前例どおり、変更の記録 orders.setting_change を書き出し、
/// いまの値 orders.setting は変更の記録から作り直す。取り込みで、変更の記録の値を今の定義で読み直し、読めなければ拒む（黙って failSafe に倒さない）。
/// revision がキーごとに欠けずに続くことも確かめる。名前の LV-11 は、目立たせる日数を確かめる受入条件（REQ-604 の5）。実装の PR（開発担当）が書いた。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "534")]
public sealed class Issue534OrdersSettingExportTests : TenantExportTestBase
{
    private const string Key = "orders.lab_review.highlight_after_days";
    private const string ChangeFile = "orders/setting_change.ndjson";
    private static readonly string[] SettingTables = ["orders.setting", "orders.setting_change"];

    private static async Task PutOkAsync(Browser admin, object body)
    {
        using var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(Key), body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"設定を保存できない：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>7日 → 既定に戻す → 14日 の3回の変更（revision 1〜3。2回目は値なし）。</summary>
    private async Task<Scenario> SeedAsync()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        await PutOkAsync(s.Admin1, new { value = 7, useDefault = false, expectedRevision = 0, reason = "架空の運用の試験（7日）" });
        await PutOkAsync(s.Admin1, new { useDefault = true, expectedRevision = 1, reason = "架空の運用の試験（既定に戻す）" });
        await PutOkAsync(s.Admin1, new { value = 14, useDefault = false, expectedRevision = 2, reason = "架空の運用の試験（14日）" });
        return s;
    }

    private static async Task<SortedDictionary<string, List<string>>> SettingSnapshotAsync(TestDatabase db, Guid tenantId)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in SettingTables)
            result[table] = await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId));
        return result;
    }

    [Fact]
    [Trait("Req", "REQ-604-5")]
    [Trait("Req", "#534-12")]
    public async Task LV11_setting_RoundTrip_TheChangeHistoryIsExportedAndTheCurrentValueIsRebuiltWithEveryColumnTheSame()
    {
        var s = await SeedAsync();
        var db = Root.Database;
        var original = await SettingSnapshotAsync(db, s.Tenant.Id);
        Assert.Single(original["orders.setting"]);
        Assert.Equal(3, original["orders.setting_change"].Count);

        var (target, folder) = await RoundTripAsync(s.Tenant);
        var imported = await SettingSnapshotAsync(target.Database, s.Tenant.Id);
        foreach (var (table, rows) in original)
            Assert.True(rows.SequenceEqual(imported[table]), $"表 {table} の行が元と違う（元 {rows.Count} 行、取り込み先 {imported[table].Count} 行）");

        // 変更の記録だけがファイルになり、いまの値はファイルにない（作り直す）
        Assert.Equal(3, RowsOf(folder, ChangeFile).Count);
        Assert.DoesNotContain(FilesOf(folder), f => f.StartsWith("orders/setting.", StringComparison.Ordinal));
        var d = TenantExportTableCatalog.Tables["orders.setting_change"];
        Assert.True(d.Kind == TenantExportTableCatalog.Kind.Exported && d.Detail == "orders.setting_change");

        // 書き出し直しのバイト一致
        var again = await ExportOkAsync(s.Tenant, target.Database);
        Assert.True(File.ReadAllBytes(Path.Combine(folder, ChangeFile)).SequenceEqual(File.ReadAllBytes(Path.Combine(again, ChangeFile))));
    }

    public static TheoryData<string, string, int, string> Tampers => new()
    {
        // 値が今の定義（1〜90 の整数）で読めない：読めないまま入れると取り込み先で黙って目立たせない（failSafe）に倒れるので拒む
        { "value_out_of_range", "orders.setting_invalid", 1, "value" },
        { "value_not_integer", "orders.setting_invalid", 1, "value" },
        { "key_unknown", "orders.setting_invalid", 1, "key" },
        // revision の欠け・oldValue のつながりの崩れ
        { "revision_gap", "orders.setting_history_inconsistent", 3, "revision" },
        { "old_value_broken", "orders.setting_history_inconsistent", 2, "revision" },
    };

    [Theory]
    [MemberData(nameof(Tampers))]
    [Trait("Req", "REQ-604-5")]
    [Trait("Req", "#534-12")]
    public async Task LV11_setting_Import_RejectsAnUnreadableValueOrABrokenHistoryWithoutShowingTheValue(string tamper, string rule, int line, string field)
    {
        var s = await SeedAsync();
        var folder = await ExportOkAsync(s.Tenant);
        var tampered = Clone(folder);
        Rewrite(tampered, ChangeFile, rows =>
        {
            switch (tamper)
            {
                case "value_out_of_range": rows[0]["value"] = "0"; break;
                case "value_not_integer": rows[0]["value"] = "\"seven\""; break;
                case "key_unknown": rows[0]["key"] = "orders.lab_review.target_hba1c"; break;
                case "revision_gap": rows[2]["revision"] = 4; break;
                case "old_value_broken": rows[1]["oldValue"] = "8"; break;
            }

            return rows;
        });

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);
        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{ChangeFile} の {line} 行目", StringComparison.Ordinal), $"{tamper}：行の番号 {line} が出ない（出力：{output}）");
        Assert.True(output.Contains($"項目 {field} ", StringComparison.Ordinal), $"{tamper}：項目 {field} が出ない（出力：{output}）");
        foreach (var table in SettingTables)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", s.Tenant.Id)));
        foreach (var value in new[] { "seven", "架空の運用の試験", "target_hba1c" })
            Assert.True(!output.Contains(value, StringComparison.Ordinal), $"{tamper}：出力に値が出た：{value}");
    }

    private const string OverdueKey = "orders.next_visit_guide.overdue_after_days";

    /// <summary>
    /// 値の範囲は設定ごとの定義で読む（#539 の申し送り）：目立たせる日数は 1〜90、過ぎた日数（次回の目安。next-visit-guide.md 4.1）は 1〜365。
    /// 上限の1つ上は、値を出さずに拒み、行を残さない。片方の範囲をもう片方に当てると、どちらかの境目で落ちる。
    /// </summary>
    [Theory]
    [InlineData(Key, 90, 91)]
    [InlineData(OverdueKey, 365, 366)]
    [Trait("Issue", "539")]
    [Trait("Req", "REQ-604-5")]
    [Trait("Req", "REQ-605-5")]
    public async Task Setting_Import_AcceptsTheUpperLimitOfEachDefinitionAndRejectsOneAboveIt(string key, int max, int above)
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        using (var saved = await s.Admin1.SendAsync(HttpMethod.Put, AuthzApi.Setting(key), new { value = max, useDefault = false, expectedRevision = 0, reason = "架空の運用の試験（上限）" }))
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        // 上限の値は取り込め、いまの値が元と同じになる
        var (target, folder) = await RoundTripAsync(s.Tenant);
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM orders.setting WHERE tenant_id = @t AND key = @k AND value = to_jsonb(@v)", ("t", s.Tenant.Id), ("k", key), ("v", max)));

        // 上限の1つ上は拒む
        var tampered = Clone(folder);
        Rewrite(tampered, ChangeFile, rows =>
        {
            Assert.Single(rows)["value"] = above.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return rows;
        });
        var rejecting = await NewTargetAsync();
        var (exit, output) = await ImportAsync(rejecting, tampered);
        Assert.True(exit != 0, $"{key}：{above} が拒まれなかった");
        Assert.True(output.Contains("規則 orders.setting_invalid ", StringComparison.Ordinal), $"{key}：規則 orders.setting_invalid で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{ChangeFile} の 1 行目", StringComparison.Ordinal) && output.Contains("項目 value ", StringComparison.Ordinal), $"{key}：行の番号と項目が出ない（出力：{output}）");
        foreach (var table in SettingTables)
            Assert.Equal(0, await CountAsync(rejecting.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }
}
