using System;
using System.Net;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <summary>
    /// 運用者がロックを解いた・管理者を戻した理由の記録と、運用者が作った鍵の記録（#84 の実装D、docs/specs/staff-administration.md 5.8・5.10・21.5）。
    /// 表 operator_account_action を足し、second_factor_change に「運用者の操作の行」を足す。今ある行は書き換えない（足した列は NULL のまま）。
    /// EF のモデルに出ないもの（鍵の行から理由の行への外部キー、行単位のセキュリティ、権限）は末尾の SQL。
    /// </summary>
    public partial class OperatorAccountActions : Migration
    {
        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdOperatorActionId = ["tenant_id", "operator_action_id"];

        private static readonly string[] ColumnsTenantIdUserId = ["tenant_id", "user_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_second_factor_change_method",
                schema: "access",
                table: "second_factor_change");

            migrationBuilder.AddColumn<Guid>(
                name: "operator_action_id",
                schema: "access",
                table: "second_factor_change",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "operator_action_kind",
                schema: "access",
                table: "second_factor_change",
                type: "text",
                nullable: true,
                computedColumnSql: "CASE WHEN operator_action_id IS NULL THEN NULL ELSE 'recovered' END",
                stored: true);

            migrationBuilder.CreateTable(
                name: "operator_account_action",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    trusted_source = table.Column<IPNetwork>(type: "cidr", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    performed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_operator_account_action", x => x.id);
                    table.UniqueConstraint("ak_operator_account_action_tenant_id_id_user_id_kind", x => new { x.tenant_id, x.id, x.user_id, x.kind });
                    table.CheckConstraint("ck_operator_account_action_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_operator_account_action_kind", "kind IN ('unlocked', 'recovered')");
                    table.CheckConstraint("ck_operator_account_action_reason", "btrim(reason) <> '' AND char_length(reason) <= 500");
                    table.CheckConstraint("ck_operator_account_action_trusted_source", "trusted_source IS NULL OR (kind = 'unlocked' AND ((family(trusted_source) = 4 AND masklen(trusted_source) = 32) OR (family(trusted_source) = 6 AND masklen(trusted_source) IN (64, 128))))");
                    table.ForeignKey(
                        name: "fk_operator_account_action_user_account_tenant_id_user_id",
                        columns: x => new { x.tenant_id, x.user_id },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_second_factor_change_tenant_id_operator_action_id",
                schema: "access",
                table: "second_factor_change",
                columns: ColumnsTenantIdOperatorActionId,
                unique: true,
                filter: "operator_action_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_second_factor_change_method",
                schema: "access",
                table: "second_factor_change",
                sql: "(kind = 'removed' AND identity_verification_method IS NULL AND operator_action_id IS NULL) OR (kind <> 'removed' AND changed_by IS NOT NULL AND operator_action_id IS NULL AND identity_verification_method IS NOT NULL AND btrim(identity_verification_method) <> '' AND char_length(identity_verification_method) <= 200) OR (kind <> 'removed' AND changed_by IS NULL AND operator_action_id IS NOT NULL AND identity_verification_method IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_operator_account_action_tenant_id_user_id",
                schema: "access",
                table: "operator_account_action",
                columns: ColumnsTenantIdUserId);

            // 鍵の行が指せるのは、同じ医療機関・同じ人の、管理者を戻した（recovered）理由の行だけ。種類は生成列（いつも recovered）で照らすので、
            // ロックを解いた（unlocked）行を根拠に、アプリの利用者が「運用者が作った鍵」の行を足すことはできない（21.5節）。
            migrationBuilder.Sql("""
                ALTER TABLE access.second_factor_change
                    ADD CONSTRAINT fk_second_factor_change_operator_account_action
                    FOREIGN KEY (tenant_id, operator_action_id, user_id, operator_action_kind)
                    REFERENCES access.operator_account_action (tenant_id, id, user_id, kind) ON DELETE RESTRICT;
                """);

            // 書くのは所有者の接続で動く運用者のコマンドだけ。アプリの利用者は読むだけ。
            migrationBuilder.EnableTenantIsolation("access", "operator_account_action");
            migrationBuilder.Sql("GRANT SELECT ON access.operator_account_action TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 運用者の理由の記録は消える。運用者が作った鍵の行があると、CHECK を戻すところで止まる。戻すのは、開発の途中だけを想定する。
            migrationBuilder.Sql("ALTER TABLE access.second_factor_change DROP CONSTRAINT fk_second_factor_change_operator_account_action;");

            migrationBuilder.DropTable(
                name: "operator_account_action",
                schema: "access");

            migrationBuilder.DropIndex(
                name: "ix_second_factor_change_tenant_id_operator_action_id",
                schema: "access",
                table: "second_factor_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_second_factor_change_method",
                schema: "access",
                table: "second_factor_change");

            migrationBuilder.DropColumn(
                name: "operator_action_kind",
                schema: "access",
                table: "second_factor_change");

            migrationBuilder.DropColumn(
                name: "operator_action_id",
                schema: "access",
                table: "second_factor_change");

            migrationBuilder.AddCheckConstraint(
                name: "ck_second_factor_change_method",
                schema: "access",
                table: "second_factor_change",
                sql: "(kind = 'removed' AND identity_verification_method IS NULL) OR (kind <> 'removed' AND identity_verification_method IS NOT NULL AND btrim(identity_verification_method) <> '' AND char_length(identity_verification_method) <= 200)");
        }
    }
}
