using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Zero.Kernel.Data;

/// <summary>
/// 医療機関で分ける表の移行の補助（docs/specs/tenant-isolation.md 3.4・4.2節）。
/// 作ったポリシーと FORCE は EF のモデルに出ないので、目録の試験（TenantCatalogTests）が確かめる。
/// </summary>
public static partial class TenantIsolationMigrations
{
    /// <summary>4.2節のポリシーの条件。USING と WITH CHECK の両方に使う。</summary>
    internal const string PolicyCondition = "tenant_id = NULLIF(current_setting('zero.tenant_id', true), '')::uuid";

    /// <summary>
    /// 表に行単位のセキュリティ（ENABLE と FORCE）と、許可のポリシー <c>tenant_isolation</c> を1つ付ける。
    /// ポリシーは対象の役割を限らない（TO を書かない）。表には <c>tenant_id uuid NOT NULL</c> が要る。
    /// </summary>
    public static void EnableTenantIsolation(this MigrationBuilder migrationBuilder, string schema, string table)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        var name = Qualified(schema, table);
        migrationBuilder.Sql($"ALTER TABLE {name} ENABLE ROW LEVEL SECURITY;");
        migrationBuilder.Sql($"ALTER TABLE {name} FORCE ROW LEVEL SECURITY;");
        migrationBuilder.Sql(
            $"CREATE POLICY tenant_isolation ON {name} AS PERMISSIVE FOR ALL USING ({PolicyCondition}) WITH CHECK ({PolicyCondition});");
    }

    /// <summary>
    /// 既存の行を読む・書き換える移行の SQL を、同じ移行のトランザクションの中で FORCE を外して流し、FORCE に戻す（3.4節）。
    /// この補助を使う移行は suppressTransaction を使わない（途中で失敗しても FORCE が外れたまま残らないように）。
    /// 書き換えの中で医療機関を決めるときは、その行の tenant_id から決め、他のモジュールの表を読まない。
    /// 行のある表に外部キーを足すのも、指す側・指される側の両方の表の FORCE を外している間に行う。かかったままだと、既にある行の照らしに行が見えず、
    /// 違反した行を残したまま追加が通る（#1019。もう一方の表は <paramref name="sql"/> の中で外して戻す）。
    /// </summary>
    public static void WithoutForcedRowSecurity(this MigrationBuilder migrationBuilder, string schema, string table, string sql)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        var name = Qualified(schema, table);
        migrationBuilder.Sql($"ALTER TABLE {name} NO FORCE ROW LEVEL SECURITY;");
        migrationBuilder.Sql(sql);
        migrationBuilder.Sql($"ALTER TABLE {name} FORCE ROW LEVEL SECURITY;");
    }

    /// <summary>スキーマと表の名前は、移行ファイルに書く定数だけ。英小文字・数字・下線に限り、SQL に埋め込んでも崩れないようにする。</summary>
    private static string Qualified(string schema, string table)
    {
        foreach (var part in new[] { schema, table })
        {
            if (part is null || !Identifier().IsMatch(part))
            {
                throw new ArgumentException($"スキーマ・表の名前が不正です：{part}");
            }
        }

        return $"{schema}.{table}";
    }

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex Identifier();
}
