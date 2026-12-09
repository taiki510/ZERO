using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Zero.Modules.BillingLink.Migrations;

/// <summary>
/// 医師・診療科の対応の付け替え（replaces_link_id）が、同じ職員（診療科）の前の行だけを指し、1つの行が置き換えられるのは1回だけ（鎖が枝分かれしない）
/// ことを DB で縛る（docs/specs/tenant-export.md 14.7、PR #456 のセキュリティの推奨、#433）。取り込みは書き出しの値をそのまま入れるので、
/// アプリの通常の書き込み（いまの対応の行をロックして置き換える。MappingOperations）だけに頼らない。
/// 制約は NOT VALID にせず、既存の行も検証する（通常の書き込みは満たしている。満たさない開発用の DB は作り直す）。
/// 鎖の根が職員ごとに1つであることは DB では縛らない（将来の「対応を外す・つけ直す」で外すことになるため。取り込みの確かめ billing_link.link_chain_broken が見る）。
/// EF のモデルの外部キー（(tenant_id, replaces_link_id) → (tenant_id, id)）は置き換え前の形のまま残る（EF は読み取りにだけ使い、この外部キーを使う書き込みはない）。
/// </summary>
[DbContext(typeof(BillingLinkDbContext))]
[Migration("20261211090000_MappingReplacesSameOwner")]
public sealed class MappingReplacesSameOwner : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.Sql("""
            ALTER TABLE billing_link.physician_link ADD CONSTRAINT ux_physician_link_tenant_id_staff UNIQUE (tenant_id, id, staff_id);
            ALTER TABLE billing_link.physician_link DROP CONSTRAINT fk_physician_link_physician_link_tenant_id_replaces_link_id;
            ALTER TABLE billing_link.physician_link ADD CONSTRAINT fk_physician_link_replaces_same_staff
              FOREIGN KEY (tenant_id, replaces_link_id, staff_id) REFERENCES billing_link.physician_link (tenant_id, id, staff_id) ON DELETE RESTRICT;
            CREATE UNIQUE INDEX ux_physician_link_replaced_once ON billing_link.physician_link (tenant_id, replaces_link_id) WHERE replaces_link_id IS NOT NULL;

            ALTER TABLE billing_link.department_link ADD CONSTRAINT ux_department_link_tenant_id_department UNIQUE (tenant_id, id, department_id);
            ALTER TABLE billing_link.department_link DROP CONSTRAINT fk_department_link_department_link_tenant_id_replaces_link_id;
            ALTER TABLE billing_link.department_link ADD CONSTRAINT fk_department_link_replaces_same_department
              FOREIGN KEY (tenant_id, replaces_link_id, department_id) REFERENCES billing_link.department_link (tenant_id, id, department_id) ON DELETE RESTRICT;
            CREATE UNIQUE INDEX ux_department_link_replaced_once ON billing_link.department_link (tenant_id, replaces_link_id) WHERE replaces_link_id IS NOT NULL;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS billing_link.ux_department_link_replaced_once;
            ALTER TABLE billing_link.department_link DROP CONSTRAINT IF EXISTS fk_department_link_replaces_same_department;
            ALTER TABLE billing_link.department_link ADD CONSTRAINT fk_department_link_department_link_tenant_id_replaces_link_id
              FOREIGN KEY (tenant_id, replaces_link_id) REFERENCES billing_link.department_link (tenant_id, id) ON DELETE RESTRICT;
            ALTER TABLE billing_link.department_link DROP CONSTRAINT IF EXISTS ux_department_link_tenant_id_department;

            DROP INDEX IF EXISTS billing_link.ux_physician_link_replaced_once;
            ALTER TABLE billing_link.physician_link DROP CONSTRAINT IF EXISTS fk_physician_link_replaces_same_staff;
            ALTER TABLE billing_link.physician_link ADD CONSTRAINT fk_physician_link_physician_link_tenant_id_replaces_link_id
              FOREIGN KEY (tenant_id, replaces_link_id) REFERENCES billing_link.physician_link (tenant_id, id) ON DELETE RESTRICT;
            ALTER TABLE billing_link.physician_link DROP CONSTRAINT IF EXISTS ux_physician_link_tenant_id_staff;
            """);
    }
}
