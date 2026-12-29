using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <summary>
    /// 本人が知らせを確かめた記録（#84 の実装E、docs/specs/staff-administration.md 5.8・9節）。表 user_notice_ack を足すだけで、今ある行は書き換えない。
    /// 元の表が8つに分かれるので、元の行への外部キーは張らない。EF のモデルに出ないもの（行単位のセキュリティ、権限）は末尾の SQL。
    /// </summary>
    public partial class UserNoticeAcks : Migration
    {
        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "user_notice_ack",
                schema: "access",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_kind = table.Column<string>(type: "text", nullable: false),
                    item_id = table.Column<string>(type: "text", nullable: false),
                    acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_notice_ack", x => new { x.tenant_id, x.user_id, x.item_kind, x.item_id });
                    table.CheckConstraint("ck_user_notice_ack_item_id", "item_id ~ '^([1-9][0-9]{0,18}|[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12})$'");
                    table.CheckConstraint("ck_user_notice_ack_item_kind", "item_kind IN ('password_reset', 'second_factor_change', 'staff_role_change', 'user_usage_change', 'operator_account_action', 'permission_setting_change', 'approval_policy_change', 'auth_event')");
                    table.ForeignKey(
                        name: "fk_user_notice_ack_user_account_tenant_id_user_id",
                        columns: x => new { x.tenant_id, x.user_id },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            // 追記だけ：確かめた記録を、後から消す・別の人のものに書き換えることはできない。
            migrationBuilder.EnableTenantIsolation("access", "user_notice_ack");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON access.user_notice_ack TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 確かめた記録は消える（知らせは、確かめていないものとしてまた出る）。戻すのは、開発の途中だけを想定する。
            migrationBuilder.DropTable(
                name: "user_notice_ack",
                schema: "access");
        }
    }
}
