using Zero.Api.Tests.TenantIsolation;
using static Zero.Api.Tests.TenantExport.TenantExportTableCatalog;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 医療機関の書き出しの、表の振り分けの網（#597。PR #593 の臨床安全レビューで見つかった main の穴）。
/// 新しい表を足したのに、書き出しにも「範囲の外」にも振り分けず、書き出しから黙って落ちることを止める。
/// 確かめること：
/// (1) DB のカタログの表（パーティションの子を除く普通の表・パーティションの親・外部の表）と、<see cref="TenantExportTableCatalog.Tables"/> の表が、両方向で同じ。
/// (2) 「書き出す」の項目の種類が、実際の書き出しの目録の files にある。目録の files の項目の種類は、どれも一覧のどれかの表（か、表に対応しない種類）が受け持つ。
/// (3) 「範囲の外」「書き出さない」は、実際の書き出しの目録の scope.excluded・scope.notExported に載っている（書き出しを使う人に、欠けていることが見える）。
/// (4) 関門の規則（<see cref="DatabasePrivilegeRules.Characters"/>）で性格（監査ログ・確定版・保存期間あり）を持つ表は、「書き出さない」「医療機関のデータでない」にできない。
/// (5) 「医療機関のデータでない」表は tenant_id の列を持たない。
/// 列の割り当て（表の中の列の漏れ）は、モジュールごとの試験（TenantExportRoundTripTests の 7.1 (2) など）が受け持つ。
/// </summary>
[Trait("Issue", "597")]
public sealed class TenantExportTableCoverageTests : TenantExportTestBase
{
    private const string TablesSql = """
        SELECT n.nspname || '.' || c.relname
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p', 'f') AND NOT c.relispartition AND n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema'
        ORDER BY 1
        """;

    private const string TenantColumnSql = """
        SELECT n.nspname || '.' || c.relname
        FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE a.attname = 'tenant_id' AND a.attnum > 0 AND NOT a.attisdropped AND c.relkind IN ('r', 'p', 'f')
        """;

    /// <summary>DB にあって一覧にない表と、一覧にあって DB にない表。</summary>
    private static async Task<(List<string> Unassigned, List<string> Stale)> CompareWithDatabaseAsync(TestDatabase db)
    {
        var actual = await TextsAsync(db, TablesSql);
        var unassigned = actual.Where(t => !Tables.ContainsKey(t)).ToList();
        var stale = Tables.Keys.Where(t => !actual.Contains(t)).Order(StringComparer.Ordinal).ToList();
        return (unassigned, stale);
    }

    private static string Describe(List<string> unassigned, List<string> stale) =>
        (unassigned.Count == 0 ? "" : $"書き出しの振り分けがない表：{string.Join("、", unassigned)}。")
        + (stale.Count == 0 ? "" : $"DB にない表が一覧に残っている：{string.Join("、", stale)}。")
        + "TenantExportTableCatalog に振り分け（書き出す・作り直す・範囲の外・書き出さない）を足すか消す（tenant-export.md 4.2節も合わせる）";

    [Fact]
    [Trait("Req", "#597")]
    public async Task Every_table_in_the_database_is_assigned_to_exactly_one_export_disposition()
    {
        var (unassigned, stale) = await CompareWithDatabaseAsync(Root.Database);
        Assert.True(unassigned.Count == 0 && stale.Count == 0, Describe(unassigned, stale));

        // (4) 性格を持つ表（関門の規則）は、決めて書き出さない・医療機関のデータでない、に振り分けられない
        var protectedTables = Tables
            .Where(e => e.Value.Kind is Kind.NotExported or Kind.NotTenantData && DatabasePrivilegeRules.Characters.ContainsKey(e.Key))
            .Select(e => e.Key).ToList();
        Assert.True(protectedTables.Count == 0,
            $"性格（監査ログ・確定版・保存期間あり）を持つ表を「書き出さない」「医療機関のデータでない」にしている：{string.Join("、", protectedTables)}。書き出すか、目録の scope.excluded に載せる");

        // (5) 医療機関のデータでない表は tenant_id を持たない
        var withTenant = (await TextsAsync(Root.Database, TenantColumnSql)).ToHashSet(StringComparer.Ordinal);
        var mislabeled = Tables.Where(e => e.Value.Kind == Kind.NotTenantData && withTenant.Contains(e.Key)).Select(e => e.Key).ToList();
        Assert.True(mislabeled.Count == 0, $"tenant_id を持つ表を「医療機関のデータでない」にしている：{string.Join("、", mislabeled)}");
    }

    [Fact]
    [Trait("Req", "#597")]
    public async Task A_table_added_without_an_export_disposition_is_reported_by_name()
    {
        // 受入条件「足し忘れると落ちること」：移行で表を足し、一覧に足し忘れた状態を、使い捨ての DB に表を作って再現する
        var (before, _) = await CompareWithDatabaseAsync(Root.Database);
        Assert.Empty(before);
        await ExecAsync(Root.Database, "CREATE TABLE records.zz_issue597_probe (id uuid PRIMARY KEY, tenant_id uuid NOT NULL)");
        await ExecAsync(Root.Database, "CREATE TABLE records.zz_issue597_parent (id uuid, tenant_id uuid NOT NULL) PARTITION BY HASH (id)");

        var (unassigned, stale) = await CompareWithDatabaseAsync(Root.Database);

        Assert.Equal(["records.zz_issue597_parent", "records.zz_issue597_probe"], unassigned);
        Assert.Empty(stale);
        Assert.Contains("records.zz_issue597_probe", Describe(unassigned, stale), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "#597")]
    public async Task The_disposition_matches_the_files_and_scope_of_an_actual_export()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var folder = await ExportOkAsync(tenant);
        var manifest = ManifestOf(folder);

        // (2) 書き出すと振り分けた表の項目の種類が、目録の files にある。目録の files の項目の種類は、どれも一覧が受け持つ
        var written = manifest["files"]!.AsArray().Select(f => (string)f!["itemType"]!).ToHashSet(StringComparer.Ordinal);
        var claimed = Tables.Values.Where(d => d.Kind == Kind.Exported).Select(d => d.Detail).ToHashSet(StringComparer.Ordinal);
        // 1件1ファイルのバイト列の種類（#546 の画像）は、目録の files に1件ごとの行を持つので、親の行が0件の書き出しには行がない。
        // 親の行が1件以上あるときだけ、files にあることを求める（親の行があるのにバイト列の行がなければ、ここで落ちる）。
        var parentCount = manifest["files"]!.AsArray().ToDictionary(f => (string)f!["itemType"]!, f => (long)f!["count"]!, StringComparer.Ordinal);
        bool BlobWithoutParentRows(string itemType) =>
            BlobItemTypes.TryGetValue(itemType, out var parent) && parentCount.TryGetValue(parent, out var count) && count == 0;
        var notWritten = Tables.Where(e => e.Value.Kind == Kind.Exported && !written.Contains(e.Value.Detail) && !BlobWithoutParentRows(e.Value.Detail))
            .Select(e => $"{e.Key}（{e.Value.Detail}）").ToList();
        Assert.True(notWritten.Count == 0, $"「書き出す」と振り分けた表が、書き出しの目録の files にない：{string.Join("、", notWritten)}");
        var unclaimed = written.Where(t => !claimed.Contains(t) && !ItemTypesWithoutTable.Contains(t)).Order(StringComparer.Ordinal).ToList();
        Assert.True(unclaimed.Count == 0, $"書き出しの目録の files にあるのに、一覧のどの表も受け持たない項目の種類：{string.Join("、", unclaimed)}");
        var duplicated = Tables.Values.Where(d => d.Kind == Kind.Exported).GroupBy(d => d.Detail).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(duplicated.Count == 0, $"同じ項目の種類を2つ以上の表に振り分けている：{string.Join("、", duplicated)}");

        // (3) 範囲の外・書き出さないは、目録で見える
        var scope = manifest["scope"]!;
        var excluded = scope["excluded"]!.AsArray().Select(a => (string)a!["area"]!).ToHashSet(StringComparer.Ordinal);
        var notExported = scope["notExported"]!.AsArray().Select(a => (string)a!).ToHashSet(StringComparer.Ordinal);
        var hidden = Tables
            .Where(e => (e.Value.Kind == Kind.Excluded && !excluded.Contains(e.Value.Detail)) || (e.Value.Kind == Kind.NotExported && !notExported.Contains(e.Value.Detail)))
            .Select(e => $"{e.Key}（{e.Value.Detail}）").ToList();
        Assert.True(hidden.Count == 0, $"「範囲の外」「書き出さない」と振り分けたのに、目録の scope.excluded・scope.notExported にない：{string.Join("、", hidden)}");

        // 目録に書く表（tenancy.tenant）
        Assert.All(Tables.Where(e => e.Value.Kind == Kind.Manifest), e => Assert.NotNull(manifest[e.Value.Detail]));

        // 範囲の外が範囲に入ったのに一覧を直し忘れたこと（excluded から area を外したら、その area の表を Exported に移す）は、上の hidden で落ちる。
        // 逆に、excluded に載っている area は、一覧のどれかの表が使っている（目録の excluded だけ残って、実際は書き出しているのに「欠けている」と見せない）
        var unusedAreas = excluded.Where(a => !Tables.Values.Any(d => d.Kind == Kind.Excluded && d.Detail == a)).ToList();
        Assert.True(unusedAreas.Count == 0, $"目録の scope.excluded にあるのに、一覧のどの表も振り分けていない area：{string.Join("、", unusedAreas)}");
    }
}
