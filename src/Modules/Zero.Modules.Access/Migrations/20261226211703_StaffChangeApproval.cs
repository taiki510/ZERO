using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <summary>
    /// 権限の変更の申請と承認、兼務（#84 の実装B、docs/specs/staff-administration.md 5.2〜5.6、ADR-0065）。申請・決定・兼務の表を作り、職員に職種の版番号、
    /// 職種の変更の記録に承認の項目を足す。今ある職種の変更は「この仕組みより前（before_approval）」、職員の版番号は変更の行の数になる。
    /// EF のモデルに出ないもの（決定への外部キーとその参照先の一意の制約、before_approval の新しい行を拒むトリガー、行単位のセキュリティ、権限）は末尾の SQL。
    /// </summary>
    public partial class StaffChangeApproval : Migration
    {
        private static readonly string[] ColumnsTenantIdApprovedBy = ["tenant_id", "approved_by"];

        private static readonly string[] ColumnsTenantIdChangeRequestId = ["tenant_id", "change_request_id"];

        private static readonly string[] ColumnsTenantIdChangeRequestIdChangedBy = ["tenant_id", "change_request_id", "changed_by"];

        private static readonly string[] ColumnsTenantIdChangeRequestIdRequestedBy = ["tenant_id", "change_request_id", "requested_by"];

        private static readonly string[] ColumnsTenantIdChangedBy = ["tenant_id", "changed_by"];

        private static readonly string[] ColumnsTenantIdDecidedBy = ["tenant_id", "decided_by"];

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdIdRequestedBy = ["tenant_id", "id", "requested_by"];

        private static readonly string[] ColumnsTenantIdRequestedAt = ["tenant_id", "requested_at"];

        private static readonly string[] ColumnsTenantIdRequestedBy = ["tenant_id", "requested_by"];

        private static readonly string[] ColumnsTenantIdRevision = ["tenant_id", "revision"];

        private static readonly string[] ColumnsTenantIdStaffId = ["tenant_id", "staff_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "approval_kind",
                schema: "access",
                table: "staff_role_change",
                type: "text",
                nullable: false,
                defaultValue: "before_approval"); // 今ある行の値。既定値はすぐ下の SQL で外す（新しい行は、承認の種類を必ず書く）

            migrationBuilder.AddColumn<Guid>(
                name: "approved_by",
                schema: "access",
                table: "staff_role_change",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "change_request_id",
                schema: "access",
                table: "staff_role_change",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "roles_revision",
                schema: "access",
                table: "staff",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "approval_policy",
                schema: "access",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    self_approval = table.Column<bool>(type: "boolean", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approval_policy", x => x.tenant_id);
                    table.CheckConstraint("ck_approval_policy_revision", "revision >= 1");
                });

            migrationBuilder.CreateTable(
                name: "staff_change_request",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: true),
                    base_roles = table.Column<string[]>(type: "text[]", nullable: true),
                    base_roles_revision = table.Column<int>(type: "integer", nullable: true),
                    base_usage_revision = table.Column<int>(type: "integer", nullable: true),
                    requested_roles = table.Column<string[]>(type: "text[]", nullable: true),
                    setting_key = table.Column<string>(type: "text", nullable: true),
                    base_setting_revision = table.Column<int>(type: "integer", nullable: true),
                    base_setting_value = table.Column<string>(type: "jsonb", nullable: true),
                    requested_setting_value = table.Column<string>(type: "jsonb", nullable: true),
                    base_policy_revision = table.Column<int>(type: "integer", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    requester_usage_revision = table.Column<int>(type: "integer", nullable: false),
                    requester_roles_revision = table.Column<int>(type: "integer", nullable: false),
                    requester_credential_revision = table.Column<int>(type: "integer", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_change_request", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_staff_change_requests_tenant_id_id_requested_by", x => new { x.tenant_id, x.id, x.requested_by });
                    table.CheckConstraint("ck_staff_change_request_base_revisions", "coalesce(base_roles_revision, 0) >= 0 AND coalesce(base_usage_revision, 0) >= 0 AND coalesce(base_setting_revision, 0) >= 0 AND coalesce(base_policy_revision, 0) >= 0");
                    table.CheckConstraint("ck_staff_change_request_base_roles", "base_roles IS NULL OR (base_roles <@ ARRAY['physician', 'nurse', 'dietitian', 'clerk', 'admin']::text[] AND access.text_array_is_distinct(base_roles))");
                    table.CheckConstraint("ck_staff_change_request_columns", "(kind IN ('roles') AND staff_id IS NOT NULL AND base_roles IS NOT NULL AND base_roles_revision IS NOT NULL AND base_usage_revision IS NULL AND requested_roles IS NOT NULL AND setting_key IS NULL AND base_setting_revision IS NULL AND base_setting_value IS NULL AND requested_setting_value IS NULL AND base_policy_revision IS NULL) OR (kind IN ('disable', 'reactivate') AND staff_id IS NOT NULL AND base_roles IS NOT NULL AND base_roles_revision IS NOT NULL AND base_usage_revision IS NOT NULL AND requested_roles IS NULL AND setting_key IS NULL AND base_setting_revision IS NULL AND base_setting_value IS NULL AND requested_setting_value IS NULL AND base_policy_revision IS NULL) OR (kind IN ('self_approval') AND staff_id IS NULL AND base_roles IS NULL AND base_roles_revision IS NULL AND base_usage_revision IS NULL AND requested_roles IS NULL AND setting_key IS NULL AND base_setting_revision IS NULL AND base_setting_value IS NULL AND requested_setting_value IS NULL AND base_policy_revision IS NOT NULL) OR (kind IN ('permission_setting') AND staff_id IS NULL AND base_roles IS NULL AND base_roles_revision IS NULL AND base_usage_revision IS NULL AND requested_roles IS NULL AND setting_key IS NOT NULL AND base_setting_revision IS NOT NULL AND requested_setting_value IS NOT NULL AND base_policy_revision IS NULL)");
                    table.CheckConstraint("ck_staff_change_request_expires_at", "expires_at > requested_at");
                    table.CheckConstraint("ck_staff_change_request_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_staff_change_request_kind", "kind IN ('roles', 'disable', 'reactivate', 'self_approval', 'permission_setting')");
                    table.CheckConstraint("ck_staff_change_request_reason", "btrim(reason) <> '' AND char_length(reason) <= 500");
                    table.CheckConstraint("ck_staff_change_request_requested_roles", "requested_roles IS NULL OR (cardinality(requested_roles) >= 1 AND requested_roles <@ ARRAY['physician', 'nurse', 'dietitian', 'clerk', 'admin']::text[] AND access.text_array_is_distinct(requested_roles) AND NOT (requested_roles <@ base_roles AND base_roles <@ requested_roles))");
                    table.CheckConstraint("ck_staff_change_request_requester_revisions", "requester_usage_revision >= 0 AND requester_roles_revision >= 0 AND requester_credential_revision >= 0");
                    table.ForeignKey(
                        name: "fk_staff_change_request_staff_tenant_id_staff_id",
                        columns: x => new { x.tenant_id, x.staff_id },
                        principalSchema: "access",
                        principalTable: "staff",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_staff_change_request_user_account_tenant_id_requested_by",
                        columns: x => new { x.tenant_id, x.requested_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "approval_policy_change",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    self_approval_before = table.Column<bool>(type: "boolean", nullable: false),
                    self_approval_after = table.Column<bool>(type: "boolean", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    actor_kind = table.Column<string>(type: "text", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    change_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    approval_kind = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approval_policy_change", x => x.id);
                    table.UniqueConstraint("ak_approval_policy_change_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_approval_policy_change_actor", "(actor_kind = 'user' AND changed_by IS NOT NULL) OR (actor_kind = 'operator' AND changed_by IS NULL)");
                    table.CheckConstraint("ck_approval_policy_change_allow", "NOT self_approval_after OR approval_kind IN ('other_admin', 'operator')");
                    table.CheckConstraint("ck_approval_policy_change_approval", "(approval_kind IN ('not_required', 'operator') AND change_request_id IS NULL AND approved_by IS NULL) OR (approval_kind = 'other_admin' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by <> changed_by) OR (approval_kind = 'self' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by = changed_by)");
                    table.CheckConstraint("ck_approval_policy_change_different", "self_approval_before <> self_approval_after");
                    table.CheckConstraint("ck_approval_policy_change_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_approval_policy_change_operator", "(actor_kind = 'operator') = (approval_kind = 'operator')");
                    table.CheckConstraint("ck_approval_policy_change_reason", "btrim(reason) <> '' AND char_length(reason) <= 500");
                    table.CheckConstraint("ck_approval_policy_change_revision", "revision >= 1");
                    table.ForeignKey(
                        name: "fk_approval_policy_change_staff_change_request_tenant_id_chang",
                        columns: x => new { x.tenant_id, x.change_request_id, x.changed_by },
                        principalSchema: "access",
                        principalTable: "staff_change_request",
                        principalColumns: ColumnsTenantIdIdRequestedBy,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_approval_policy_change_user_account_tenant_id_approved_by",
                        columns: x => new { x.tenant_id, x.approved_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_approval_policy_change_user_account_tenant_id_changed_by",
                        columns: x => new { x.tenant_id, x.changed_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "staff_change_decision",
                schema: "access",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    change_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    approval_kind = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_change_decision", x => new { x.tenant_id, x.change_request_id });
                    table.CheckConstraint("ck_staff_change_decision_approval", "(outcome = 'approved' AND approval_kind IS NOT NULL AND ((approval_kind = 'other_admin' AND decided_by <> requested_by) OR (approval_kind = 'self' AND decided_by = requested_by))) OR (outcome <> 'approved' AND approval_kind IS NULL)");
                    table.CheckConstraint("ck_staff_change_decision_outcome", "outcome IN ('approved', 'rejected', 'withdrawn')");
                    table.CheckConstraint("ck_staff_change_decision_reason", "(outcome = 'rejected' AND reason IS NOT NULL AND btrim(reason) <> '' AND char_length(reason) <= 500) OR (outcome <> 'rejected' AND reason IS NULL)");
                    table.CheckConstraint("ck_staff_change_decision_withdrawn", "outcome <> 'withdrawn' OR decided_by = requested_by");
                    table.ForeignKey(
                        name: "fk_staff_change_decision_staff_change_request_tenant_id_change",
                        columns: x => new { x.tenant_id, x.change_request_id, x.requested_by },
                        principalSchema: "access",
                        principalTable: "staff_change_request",
                        principalColumns: ColumnsTenantIdIdRequestedBy,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_staff_change_decision_user_account_tenant_id_decided_by",
                        columns: x => new { x.tenant_id, x.decided_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_user_usage_change_tenant_id_change_request_id",
                schema: "access",
                table: "user_usage_change",
                columns: ColumnsTenantIdChangeRequestId,
                unique: true,
                filter: "change_request_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_user_usage_change_tenant_id_change_request_id_changed_by",
                schema: "access",
                table: "user_usage_change",
                columns: ColumnsTenantIdChangeRequestIdChangedBy);

            migrationBuilder.CreateIndex(
                name: "ix_staff_role_change_tenant_id_approved_by",
                schema: "access",
                table: "staff_role_change",
                columns: ColumnsTenantIdApprovedBy);

            migrationBuilder.CreateIndex(
                name: "ix_staff_role_change_tenant_id_change_request_id",
                schema: "access",
                table: "staff_role_change",
                columns: ColumnsTenantIdChangeRequestId,
                unique: true,
                filter: "change_request_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_staff_role_change_tenant_id_change_request_id_changed_by",
                schema: "access",
                table: "staff_role_change",
                columns: ColumnsTenantIdChangeRequestIdChangedBy);

            migrationBuilder.AddCheckConstraint(
                name: "ck_staff_role_change_approval",
                schema: "access",
                table: "staff_role_change",
                sql: "(approval_kind = 'before_approval' AND change_request_id IS NULL AND approved_by IS NULL) OR (approval_kind = 'other_admin' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by <> changed_by) OR (approval_kind = 'self' AND change_request_id IS NOT NULL AND approved_by IS NOT NULL AND changed_by IS NOT NULL AND approved_by = changed_by)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_staff_roles_revision",
                schema: "access",
                table: "staff",
                sql: "roles_revision >= 0");

            migrationBuilder.CreateIndex(
                name: "ix_approval_policy_change_tenant_id_approved_by",
                schema: "access",
                table: "approval_policy_change",
                columns: ColumnsTenantIdApprovedBy);

            migrationBuilder.CreateIndex(
                name: "ix_approval_policy_change_tenant_id_change_request_id",
                schema: "access",
                table: "approval_policy_change",
                columns: ColumnsTenantIdChangeRequestId,
                unique: true,
                filter: "change_request_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_approval_policy_change_tenant_id_change_request_id_changed_",
                schema: "access",
                table: "approval_policy_change",
                columns: ColumnsTenantIdChangeRequestIdChangedBy);

            migrationBuilder.CreateIndex(
                name: "ix_approval_policy_change_tenant_id_changed_by",
                schema: "access",
                table: "approval_policy_change",
                columns: ColumnsTenantIdChangedBy);

            migrationBuilder.CreateIndex(
                name: "ix_approval_policy_change_tenant_id_revision",
                schema: "access",
                table: "approval_policy_change",
                columns: ColumnsTenantIdRevision,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_staff_change_decision_tenant_id_change_request_id_requested",
                schema: "access",
                table: "staff_change_decision",
                columns: ColumnsTenantIdChangeRequestIdRequestedBy);

            migrationBuilder.CreateIndex(
                name: "ix_staff_change_decision_tenant_id_decided_by",
                schema: "access",
                table: "staff_change_decision",
                columns: ColumnsTenantIdDecidedBy);

            migrationBuilder.CreateIndex(
                name: "ix_staff_change_request_tenant_id_requested_at",
                schema: "access",
                table: "staff_change_request",
                columns: ColumnsTenantIdRequestedAt);

            migrationBuilder.CreateIndex(
                name: "ix_staff_change_request_tenant_id_requested_by",
                schema: "access",
                table: "staff_change_request",
                columns: ColumnsTenantIdRequestedBy);

            migrationBuilder.CreateIndex(
                name: "ix_staff_change_request_tenant_id_staff_id",
                schema: "access",
                table: "staff_change_request",
                columns: ColumnsTenantIdStaffId);

            migrationBuilder.AddForeignKey(
                name: "fk_staff_role_change_staff_change_requests_tenant_id_change_re",
                schema: "access",
                table: "staff_role_change",
                columns: ColumnsTenantIdChangeRequestIdChangedBy,
                principalSchema: "access",
                principalTable: "staff_change_request",
                principalColumns: ColumnsTenantIdIdRequestedBy,
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_staff_role_change_user_account_tenant_id_approved_by",
                schema: "access",
                table: "staff_role_change",
                columns: ColumnsTenantIdApprovedBy,
                principalSchema: "access",
                principalTable: "user_account",
                principalColumns: ColumnsTenantIdId,
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_user_usage_change_staff_change_requests_tenant_id_change_re",
                schema: "access",
                table: "user_usage_change",
                columns: ColumnsTenantIdChangeRequestIdChangedBy,
                principalSchema: "access",
                principalTable: "staff_change_request",
                principalColumns: ColumnsTenantIdIdRequestedBy,
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("ALTER TABLE access.staff_role_change ALTER COLUMN approval_kind DROP DEFAULT;");

            // 履歴の承認を、実際の決定に結ぶ（5.4）。参照先の approval_kind は承認のときだけ値を持つので、却下・取り下げ・決定のない申請や、
            // 決めた人・承認の種類が違う行は入らない。NULL を含む一意の制約なので、EF の代替キーでは表せない。
            migrationBuilder.Sql("""
                ALTER TABLE access.staff_change_decision ADD CONSTRAINT uq_staff_change_decision_approval UNIQUE (tenant_id, change_request_id, decided_by, approval_kind);
                ALTER TABLE access.staff_role_change ADD CONSTRAINT fk_staff_role_change_decision
                    FOREIGN KEY (tenant_id, change_request_id, approved_by, approval_kind)
                    REFERENCES access.staff_change_decision (tenant_id, change_request_id, decided_by, approval_kind) ON DELETE RESTRICT;
                ALTER TABLE access.user_usage_change ADD CONSTRAINT fk_user_usage_change_decision
                    FOREIGN KEY (tenant_id, change_request_id, approved_by, approval_kind)
                    REFERENCES access.staff_change_decision (tenant_id, change_request_id, decided_by, approval_kind) ON DELETE RESTRICT;
                ALTER TABLE access.approval_policy_change ADD CONSTRAINT fk_approval_policy_change_decision
                    FOREIGN KEY (tenant_id, change_request_id, approved_by, approval_kind)
                    REFERENCES access.staff_change_decision (tenant_id, change_request_id, decided_by, approval_kind) ON DELETE RESTRICT;
                """);

            // 「この仕組みより前」の行は、申請も承認も要らない。アプリの接続（zero_app）が新しく書けると承認を飛ばせるので、
            // 使われている医療機関では、表の所有者のほかからは入れさせない（5.4）。取り込みは実行用の利用者で書くので（tenant-export.md 6.2節の5）、
            // まだ有効にしていない医療機関（取り込みの間だけ。だれもログインできない）には入れられるようにする。医療機関の状態は、
            // zero_app には SELECT だけがあり、作るのも有効にするのも所有者の接続なので、アプリの接続を奪っても、この条件は作れない。
            migrationBuilder.Sql("""
                CREATE FUNCTION access.refuse_before_approval() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NOT pg_has_role(current_user, (SELECT relowner FROM pg_class WHERE oid = TG_RELID), 'USAGE')
                       AND NOT EXISTS (SELECT 1 FROM tenancy.tenant t WHERE t.id = NEW.tenant_id AND t.status = 'inactive') THEN
                        RAISE EXCEPTION 'before_approval rows can only be written by the owner of the table or while the tenant is being imported' USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_staff_role_change_before_approval BEFORE INSERT ON access.staff_role_change
                    FOR EACH ROW WHEN (NEW.approval_kind = 'before_approval') EXECUTE FUNCTION access.refuse_before_approval();
                """);

            // 行単位のセキュリティ（docs/specs/tenant-isolation.md 4.2節）と、実行用の受け皿 zero_app への権限（ADR-0013）。申請・決定・履歴は追記だけ
            // （起動時の確かめ DatabaseRoleGuard の7が AccessModule.AppendOnlyTables で確かめる）。兼務の今の値だけは UPDATE も要る。
            migrationBuilder.EnableTenantIsolation("access", "staff_change_request");
            migrationBuilder.EnableTenantIsolation("access", "staff_change_decision");
            migrationBuilder.EnableTenantIsolation("access", "approval_policy");
            migrationBuilder.EnableTenantIsolation("access", "approval_policy_change");
            migrationBuilder.Sql("""
                GRANT SELECT, INSERT ON access.staff_change_request, access.staff_change_decision, access.approval_policy_change TO zero_app;
                GRANT SELECT, INSERT, UPDATE ON access.approval_policy TO zero_app;
                """);

            // 職種の版番号を、今ある変更の行の数で埋める（5.2節）。FORCE ROW LEVEL SECURITY で所有者にも行が見えないので、両方の FORCE を外して流し、
            // 同じトランザクションの中で戻す（外さないと0行のまま黙って通る。Issue84ApprovalMigrationTests が確かめる）。
            migrationBuilder.WithoutForcedRowSecurity("access", "staff", """
                ALTER TABLE access.staff_role_change NO FORCE ROW LEVEL SECURITY;
                UPDATE access.staff s SET roles_revision = c.changes
                  FROM (SELECT tenant_id, staff_id, count(*)::integer AS changes FROM access.staff_role_change GROUP BY tenant_id, staff_id) c
                 WHERE c.tenant_id = s.tenant_id AND c.staff_id = s.id;
                ALTER TABLE access.staff_role_change FORCE ROW LEVEL SECURITY;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 申請・決定・兼務の表は消える。元の形に戻すのは、開発の途中だけを想定する。
            migrationBuilder.Sql("""
                DROP TRIGGER trg_staff_role_change_before_approval ON access.staff_role_change;
                DROP FUNCTION access.refuse_before_approval();
                ALTER TABLE access.staff_role_change DROP CONSTRAINT fk_staff_role_change_decision;
                ALTER TABLE access.user_usage_change DROP CONSTRAINT fk_user_usage_change_decision;
                ALTER TABLE access.approval_policy_change DROP CONSTRAINT fk_approval_policy_change_decision;
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_staff_role_change_staff_change_requests_tenant_id_change_re",
                schema: "access",
                table: "staff_role_change");

            migrationBuilder.DropForeignKey(
                name: "fk_staff_role_change_user_account_tenant_id_approved_by",
                schema: "access",
                table: "staff_role_change");

            migrationBuilder.DropForeignKey(
                name: "fk_user_usage_change_staff_change_requests_tenant_id_change_re",
                schema: "access",
                table: "user_usage_change");

            migrationBuilder.DropTable(
                name: "approval_policy",
                schema: "access");

            migrationBuilder.DropTable(
                name: "approval_policy_change",
                schema: "access");

            migrationBuilder.DropTable(
                name: "staff_change_decision",
                schema: "access");

            migrationBuilder.DropTable(
                name: "staff_change_request",
                schema: "access");

            migrationBuilder.DropIndex(
                name: "ix_user_usage_change_tenant_id_change_request_id",
                schema: "access",
                table: "user_usage_change");

            migrationBuilder.DropIndex(
                name: "ix_user_usage_change_tenant_id_change_request_id_changed_by",
                schema: "access",
                table: "user_usage_change");

            migrationBuilder.DropIndex(
                name: "ix_staff_role_change_tenant_id_approved_by",
                schema: "access",
                table: "staff_role_change");

            migrationBuilder.DropIndex(
                name: "ix_staff_role_change_tenant_id_change_request_id",
                schema: "access",
                table: "staff_role_change");

            migrationBuilder.DropIndex(
                name: "ix_staff_role_change_tenant_id_change_request_id_changed_by",
                schema: "access",
                table: "staff_role_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_staff_role_change_approval",
                schema: "access",
                table: "staff_role_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_staff_roles_revision",
                schema: "access",
                table: "staff");

            migrationBuilder.DropColumn(
                name: "approval_kind",
                schema: "access",
                table: "staff_role_change");

            migrationBuilder.DropColumn(
                name: "approved_by",
                schema: "access",
                table: "staff_role_change");

            migrationBuilder.DropColumn(
                name: "change_request_id",
                schema: "access",
                table: "staff_role_change");

            migrationBuilder.DropColumn(
                name: "roles_revision",
                schema: "access",
                table: "staff");
        }
    }
}
