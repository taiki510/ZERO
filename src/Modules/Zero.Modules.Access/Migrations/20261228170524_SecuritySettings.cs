using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <summary>
    /// 安全設定（#84 の実装F、docs/specs/staff-administration.md 5.9・11章）。認証の設定の変更の履歴と、差の一覧を確かめた記録の表を作り、
    /// 権限の設定の変更の履歴に承認の項目を足す。今ある行は「承認の仕組みより前（before_approval）」になる。
    /// EF のモデルに出ないもの（決定への外部キー、before_approval の新しい行を拒むトリガー、行単位のセキュリティ、権限）は末尾の SQL。
    /// </summary>
    public partial class SecuritySettings : Migration
    {
        private static readonly string[] ColumnsTenantIdApprovedBy = ["tenant_id", "approved_by"];

        private static readonly string[] ColumnsTenantIdChangeRequestId = ["tenant_id", "change_request_id"];

        private static readonly string[] ColumnsTenantIdChangeRequestIdChangedBy = ["tenant_id", "change_request_id", "changed_by"];

        private static readonly string[] ColumnsTenantIdChangedBy = ["tenant_id", "changed_by"];

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdIdRequestedBy = ["tenant_id", "id", "requested_by"];

        private static readonly string[] ColumnsTenantIdKeyRevision = ["tenant_id", "key", "revision"];

        private static readonly string[] ColumnsTenantIdReviewedAt = ["tenant_id", "reviewed_at"];

        private static readonly string[] ColumnsTenantIdReviewedBy = ["tenant_id", "reviewed_by"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_user_notice_ack_item_kind",
                schema: "access",
                table: "user_notice_ack");

            migrationBuilder.AddColumn<string>(
                name: "approval_kind",
                schema: "access",
                table: "permission_setting_change",
                type: "text",
                nullable: false,
                defaultValue: "before_approval");

            migrationBuilder.AddColumn<Guid>(
                name: "approved_by",
                schema: "access",
                table: "permission_setting_change",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "change_request_id",
                schema: "access",
                table: "permission_setting_change",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "auth_setting_change",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "text", nullable: false),
                    old_value = table.Column<string>(type: "jsonb", nullable: true),
                    new_value = table.Column<string>(type: "jsonb", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_auth_setting_change", x => x.id);
                    table.CheckConstraint("ck_auth_setting_change_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_auth_setting_change_key", "key IN ('auth.idle_lock_after', 'auth.lockout_duration', 'auth.lockout_failure_count')");
                    table.CheckConstraint("ck_auth_setting_change_new_value", "new_value IS NULL OR CASE WHEN jsonb_typeof(new_value) = 'number' THEN CASE key WHEN 'auth.idle_lock_after' THEN (new_value)::numeric BETWEEN 1 AND 60 AND (new_value)::numeric = trunc((new_value)::numeric) WHEN 'auth.lockout_duration' THEN (new_value)::numeric BETWEEN 5 AND 1440 AND (new_value)::numeric = trunc((new_value)::numeric) WHEN 'auth.lockout_failure_count' THEN (new_value)::numeric BETWEEN 3 AND 10 AND (new_value)::numeric = trunc((new_value)::numeric) ELSE false END ELSE false END");
                    table.CheckConstraint("ck_auth_setting_change_old_value", "old_value IS NULL OR CASE WHEN jsonb_typeof(old_value) = 'number' THEN CASE key WHEN 'auth.idle_lock_after' THEN (old_value)::numeric BETWEEN 1 AND 60 AND (old_value)::numeric = trunc((old_value)::numeric) WHEN 'auth.lockout_duration' THEN (old_value)::numeric BETWEEN 5 AND 1440 AND (old_value)::numeric = trunc((old_value)::numeric) WHEN 'auth.lockout_failure_count' THEN (old_value)::numeric BETWEEN 3 AND 10 AND (old_value)::numeric = trunc((old_value)::numeric) ELSE false END ELSE false END");
                    table.CheckConstraint("ck_auth_setting_change_reason", "btrim(reason) <> '' AND char_length(reason) <= 500");
                    table.CheckConstraint("ck_auth_setting_change_revision", "revision >= 1");
                    table.ForeignKey(
                        name: "fk_auth_setting_change_user_account_tenant_id_changed_by",
                        columns: x => new { x.tenant_id, x.changed_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "security_review",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot = table.Column<string>(type: "jsonb", nullable: false),
                    snapshot_hash = table.Column<string>(type: "text", nullable: false),
                    app_version = table.Column<string>(type: "text", nullable: false),
                    reviewed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_security_review", x => x.id);
                    table.CheckConstraint("ck_security_review_app_version", "btrim(app_version) <> '' AND char_length(app_version) <= 200");
                    table.CheckConstraint("ck_security_review_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_security_review_snapshot", "jsonb_typeof(snapshot) = 'object'");
                    table.CheckConstraint("ck_security_review_snapshot_hash", "snapshot_hash ~ '^[0-9a-f]{64}$'");
                    table.ForeignKey(
                        name: "fk_security_review_user_account_tenant_id_reviewed_by",
                        columns: x => new { x.tenant_id, x.reviewed_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notice_ack_item_kind",
                schema: "access",
                table: "user_notice_ack",
                sql: "item_kind IN ('password_reset', 'second_factor_change', 'staff_role_change', 'user_usage_change', 'operator_account_action', 'permission_setting_change', 'approval_policy_change', 'auth_event', 'auth_setting_change', 'security_review')");

            migrationBuilder.CreateIndex(
                name: "ix_permission_setting_change_tenant_id_approved_by",
                schema: "access",
                table: "permission_setting_change",
                columns: ColumnsTenantIdApprovedBy);

            migrationBuilder.CreateIndex(
                name: "ix_permission_setting_change_tenant_id_change_request_id",
                schema: "access",
                table: "permission_setting_change",
                columns: ColumnsTenantIdChangeRequestId,
                unique: true,
                filter: "change_request_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_permission_setting_change_tenant_id_change_request_id_chang",
                schema: "access",
                table: "permission_setting_change",
                columns: ColumnsTenantIdChangeRequestIdChangedBy);

            migrationBuilder.AddCheckConstraint(
                name: "ck_permission_setting_change_approval",
                schema: "access",
                table: "permission_setting_change",
                sql: "(approval_kind = 'before_approval' AND change_request_id IS NULL AND approved_by IS NULL) OR (approval_kind = 'other_admin' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by <> changed_by) OR (approval_kind = 'self' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by = changed_by)");

            migrationBuilder.CreateIndex(
                name: "ix_auth_setting_change_tenant_id_changed_by",
                schema: "access",
                table: "auth_setting_change",
                columns: ColumnsTenantIdChangedBy);

            migrationBuilder.CreateIndex(
                name: "ix_auth_setting_change_tenant_id_key_revision",
                schema: "access",
                table: "auth_setting_change",
                columns: ColumnsTenantIdKeyRevision,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_security_review_tenant_id_reviewed_at",
                schema: "access",
                table: "security_review",
                columns: ColumnsTenantIdReviewedAt);

            migrationBuilder.CreateIndex(
                name: "ix_security_review_tenant_id_reviewed_by",
                schema: "access",
                table: "security_review",
                columns: ColumnsTenantIdReviewedBy);

            migrationBuilder.AddForeignKey(
                name: "fk_permission_setting_change_staff_change_requests_tenant_id_c",
                schema: "access",
                table: "permission_setting_change",
                columns: ColumnsTenantIdChangeRequestIdChangedBy,
                principalSchema: "access",
                principalTable: "staff_change_request",
                principalColumns: ColumnsTenantIdIdRequestedBy,
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_permission_setting_change_user_account_tenant_id_approved_by",
                schema: "access",
                table: "permission_setting_change",
                columns: ColumnsTenantIdApprovedBy,
                principalSchema: "access",
                principalTable: "user_account",
                principalColumns: ColumnsTenantIdId,
                onDelete: ReferentialAction.Restrict);

            // 既定値は今ある行を埋めるためだけ。残すと、承認の種類を書き忘れた行が「仕組みより前」として入ってしまう。
            // 承認は、実際の決定に結ぶ（参照先の一意の制約 uq_staff_change_decision_approval は移行 StaffChangeApproval）。
            // before_approval の新しい行を入れられるのは表の所有者だけ（関数 access.refuse_before_approval も同じ移行）。
            migrationBuilder.Sql("""
                ALTER TABLE access.permission_setting_change ALTER COLUMN approval_kind DROP DEFAULT;
                ALTER TABLE access.permission_setting_change ADD CONSTRAINT fk_permission_setting_change_decision
                    FOREIGN KEY (tenant_id, change_request_id, approved_by, approval_kind)
                    REFERENCES access.staff_change_decision (tenant_id, change_request_id, decided_by, approval_kind) ON DELETE RESTRICT;
                CREATE TRIGGER trg_permission_setting_change_before_approval BEFORE INSERT ON access.permission_setting_change
                    FOR EACH ROW WHEN (NEW.approval_kind = 'before_approval') EXECUTE FUNCTION access.refuse_before_approval();
                """);

            // 行単位のセキュリティ（docs/specs/tenant-isolation.md 4.2節）と、実行用の受け皿 zero_app への権限（ADR-0013）。履歴と確かめた記録は追記だけ。
            // 認証の設定の今の値は、これまで読むだけだった。設定の口ができたので、足す・書き換えるを許す（消すことは許さない）。
            migrationBuilder.EnableTenantIsolation("access", "auth_setting_change");
            migrationBuilder.EnableTenantIsolation("access", "security_review");
            migrationBuilder.Sql("""
                GRANT SELECT, INSERT ON access.auth_setting_change, access.security_review TO zero_app;
                GRANT INSERT, UPDATE ON access.auth_setting TO zero_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                REVOKE INSERT, UPDATE ON access.auth_setting FROM zero_app;
                DROP TRIGGER trg_permission_setting_change_before_approval ON access.permission_setting_change;
                ALTER TABLE access.permission_setting_change DROP CONSTRAINT fk_permission_setting_change_decision;
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_permission_setting_change_staff_change_requests_tenant_id_c",
                schema: "access",
                table: "permission_setting_change");

            migrationBuilder.DropForeignKey(
                name: "fk_permission_setting_change_user_account_tenant_id_approved_by",
                schema: "access",
                table: "permission_setting_change");

            migrationBuilder.DropTable(
                name: "auth_setting_change",
                schema: "access");

            migrationBuilder.DropTable(
                name: "security_review",
                schema: "access");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_notice_ack_item_kind",
                schema: "access",
                table: "user_notice_ack");

            migrationBuilder.DropIndex(
                name: "ix_permission_setting_change_tenant_id_approved_by",
                schema: "access",
                table: "permission_setting_change");

            migrationBuilder.DropIndex(
                name: "ix_permission_setting_change_tenant_id_change_request_id",
                schema: "access",
                table: "permission_setting_change");

            migrationBuilder.DropIndex(
                name: "ix_permission_setting_change_tenant_id_change_request_id_chang",
                schema: "access",
                table: "permission_setting_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_permission_setting_change_approval",
                schema: "access",
                table: "permission_setting_change");

            migrationBuilder.DropColumn(
                name: "approval_kind",
                schema: "access",
                table: "permission_setting_change");

            migrationBuilder.DropColumn(
                name: "approved_by",
                schema: "access",
                table: "permission_setting_change");

            migrationBuilder.DropColumn(
                name: "change_request_id",
                schema: "access",
                table: "permission_setting_change");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notice_ack_item_kind",
                schema: "access",
                table: "user_notice_ack",
                sql: "item_kind IN ('password_reset', 'second_factor_change', 'staff_role_change', 'user_usage_change', 'operator_account_action', 'permission_setting_change', 'approval_policy_change', 'auth_event')");
        }
    }
}
