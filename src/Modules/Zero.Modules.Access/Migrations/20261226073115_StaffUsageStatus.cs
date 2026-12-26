using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <summary>
    /// 職員の利用状態（#84 の実装A、docs/specs/staff-administration.md 5.1・5.5、ADR-0065）。利用者に利用状態・版番号・資格情報の版番号・
    /// 最後のログインを足し、利用状態の変更の履歴 access.user_usage_change（追記だけ）を作る。今ある利用者はすべて「有効・版0」になる。
    /// </summary>
    public partial class StaffUsageStatus : Migration
    {
        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdApprovedBy = ["tenant_id", "approved_by"];

        private static readonly string[] ColumnsTenantIdChangedBy = ["tenant_id", "changed_by"];

        private static readonly string[] ColumnsTenantIdUserIdRevision = ["tenant_id", "user_id", "revision"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_session_end_reason",
                schema: "access",
                table: "session");

            migrationBuilder.AddColumn<int>(
                name: "credential_revision",
                schema: "access",
                table: "user_account",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_login_at",
                schema: "access",
                table: "user_account",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "usage_revision",
                schema: "access",
                table: "user_account",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "usage_status",
                schema: "access",
                table: "user_account",
                type: "text",
                nullable: false,
                defaultValue: "active");

            migrationBuilder.CreateTable(
                name: "user_usage_change",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    status_before = table.Column<string>(type: "text", nullable: false),
                    status_after = table.Column<string>(type: "text", nullable: false),
                    actor_kind = table.Column<string>(type: "text", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    approval_kind = table.Column<string>(type: "text", nullable: false),
                    change_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_usage_change", x => x.id);
                    table.UniqueConstraint("ak_user_usage_change_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_user_usage_change_actor", "(actor_kind = 'user' AND changed_by IS NOT NULL) OR (actor_kind = 'operator' AND changed_by IS NULL)");
                    table.CheckConstraint("ck_user_usage_change_approval", "(approval_kind IN ('not_required', 'operator') AND change_request_id IS NULL AND approved_by IS NULL) OR (approval_kind = 'other_admin' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by <> changed_by) OR (approval_kind = 'self' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by = changed_by)");
                    table.CheckConstraint("ck_user_usage_change_approval_kind", "approval_kind IN ('not_required', 'other_admin', 'self', 'operator')");
                    table.CheckConstraint("ck_user_usage_change_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_user_usage_change_not_required", "approval_kind <> 'not_required' OR (status_before, status_after) IN (('active', 'suspended'), ('suspended', 'active'), ('suspended', 'disabled'))");
                    table.CheckConstraint("ck_user_usage_change_operator", "(actor_kind = 'operator') = (approval_kind = 'operator')");
                    table.CheckConstraint("ck_user_usage_change_reason", "btrim(reason) <> '' AND char_length(reason) <= 500");
                    table.CheckConstraint("ck_user_usage_change_revision", "revision >= 1");
                    table.CheckConstraint("ck_user_usage_change_transition", "(status_before, status_after) IN (('active', 'suspended'), ('suspended', 'active'), ('suspended', 'disabled'), ('active', 'disabled'), ('disabled', 'active'))");
                    table.ForeignKey(
                        name: "fk_user_usage_change_user_account_tenant_id_approved_by",
                        columns: x => new { x.tenant_id, x.approved_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_user_usage_change_user_account_tenant_id_changed_by",
                        columns: x => new { x.tenant_id, x.changed_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_user_usage_change_user_account_tenant_id_user_id",
                        columns: x => new { x.tenant_id, x.user_id },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_credential_revision",
                schema: "access",
                table: "user_account",
                sql: "credential_revision >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_usage_revision",
                schema: "access",
                table: "user_account",
                sql: "usage_revision >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_usage_status",
                schema: "access",
                table: "user_account",
                sql: "usage_status IN ('active', 'suspended', 'disabled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_session_end_reason",
                schema: "access",
                table: "session",
                sql: "end_reason IN ('logout', 'idle', 'absolute', 'replaced', 'password_reset', 'password_changed', 'tenant_inactive', 'usage_stopped')");

            migrationBuilder.CreateIndex(
                name: "ix_user_usage_change_tenant_id_approved_by",
                schema: "access",
                table: "user_usage_change",
                columns: ColumnsTenantIdApprovedBy);

            migrationBuilder.CreateIndex(
                name: "ix_user_usage_change_tenant_id_changed_by",
                schema: "access",
                table: "user_usage_change",
                columns: ColumnsTenantIdChangedBy);

            migrationBuilder.CreateIndex(
                name: "ix_user_usage_change_tenant_id_user_id_revision",
                schema: "access",
                table: "user_usage_change",
                columns: ColumnsTenantIdUserIdRevision,
                unique: true);

            // 行単位のセキュリティ（docs/specs/tenant-isolation.md 4.2節）と、実行用の受け皿 zero_app への権限（ADR-0013）。履歴は追記だけ
            // （SELECT と INSERT だけ。UPDATE・DELETE・TRUNCATE は与えない）。起動時の確かめ（DatabaseRoleGuard の7）が AccessModule.AppendOnlyTables で確かめる。
            migrationBuilder.EnableTenantIsolation("access", "user_usage_change");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON access.user_usage_change TO zero_app;");

            // 最後のログインを、残っている認証の出来事の最後の成功から埋める（5.1節）。どちらの表も FORCE ROW LEVEL SECURITY で所有者にも行が見えないので、
            // 両方の FORCE を外して流し、同じトランザクションの中で戻す（外さないと0行のまま黙って通る。Issue84UsageMigrationTests が確かめる）。
            migrationBuilder.WithoutForcedRowSecurity("access", "user_account", """
                ALTER TABLE access.auth_event NO FORCE ROW LEVEL SECURITY;
                UPDATE access.user_account u SET last_login_at = e.last_success
                  FROM (SELECT tenant_id, subject_user_id, max(occurred_at) AS last_success FROM access.auth_event
                         WHERE action = 'login.succeeded' AND subject_user_id IS NOT NULL GROUP BY tenant_id, subject_user_id) e
                 WHERE e.tenant_id = u.tenant_id AND e.subject_user_id = u.id;
                ALTER TABLE access.auth_event FORCE ROW LEVEL SECURITY;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 'usage_stopped' で終えたセッションがあると、最後の CHECK の作り直しで止まる（終えた理由を別の理由に書き換えない）。
            migrationBuilder.DropTable(
                name: "user_usage_change",
                schema: "access");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_credential_revision",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_usage_revision",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_usage_status",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropCheckConstraint(
                name: "ck_session_end_reason",
                schema: "access",
                table: "session");

            migrationBuilder.DropColumn(
                name: "credential_revision",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropColumn(
                name: "last_login_at",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropColumn(
                name: "usage_revision",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropColumn(
                name: "usage_status",
                schema: "access",
                table: "user_account");

            migrationBuilder.AddCheckConstraint(
                name: "ck_session_end_reason",
                schema: "access",
                table: "session",
                sql: "end_reason IN ('logout', 'idle', 'absolute', 'replaced', 'password_reset', 'password_changed', 'tenant_inactive')");
        }
    }
}
