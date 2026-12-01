using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class InitialAccess : Migration
    {
        // 列の組（解析器 CA1861 に従い、配列を毎回作らない）
        private static readonly string[] ColumnsTenantIdActorUserId = ["tenant_id", "actor_user_id"];

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdLoginId = ["tenant_id", "login_id"];

        private static readonly string[] ColumnsTenantIdOccurredAt = ["tenant_id", "occurred_at"];

        private static readonly string[] ColumnsTenantIdPasswordResetId = ["tenant_id", "password_reset_id"];

        private static readonly string[] ColumnsTenantIdResetBy = ["tenant_id", "reset_by"];

        private static readonly string[] ColumnsTenantIdSubjectUserId = ["tenant_id", "subject_user_id"];

        private static readonly string[] ColumnsTenantIdUserId = ["tenant_id", "user_id"];

        private static readonly string[] IsolatedTables = ["user_account", "session", "auth_event", "password_reset", "auth_setting"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "access");

            migrationBuilder.CreateTable(
                name: "auth_setting",
                schema: "access",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lockout_failure_count = table.Column<int>(type: "integer", nullable: true),
                    lockout_duration_minutes = table.Column<int>(type: "integer", nullable: true),
                    idle_lock_after_minutes = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_auth_setting", x => x.tenant_id);
                    table.CheckConstraint("ck_auth_setting_idle_lock_after", "idle_lock_after_minutes IS NULL OR idle_lock_after_minutes BETWEEN 1 AND 60");
                    table.CheckConstraint("ck_auth_setting_lockout_duration", "lockout_duration_minutes IS NULL OR lockout_duration_minutes BETWEEN 5 AND 1440");
                    table.CheckConstraint("ck_auth_setting_lockout_failure_count", "lockout_failure_count IS NULL OR lockout_failure_count BETWEEN 3 AND 10");
                });

            migrationBuilder.CreateTable(
                name: "user_account",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    login_id = table.Column<string>(type: "text", nullable: false),
                    display_name = table.Column<string>(type: "text", nullable: false),
                    password_hash = table.Column<string>(type: "text", nullable: false),
                    must_change_password = table.Column<bool>(type: "boolean", nullable: false),
                    temporary_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    is_admin = table.Column<bool>(type: "boolean", nullable: false),
                    second_factor_secret = table.Column<byte[]>(type: "bytea", nullable: true),
                    second_factor_last_step = table.Column<long>(type: "bigint", nullable: true),
                    failed_count = table.Column<int>(type: "integer", nullable: false),
                    lockout_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_account", x => x.id);
                    table.UniqueConstraint("ak_user_account_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_user_account_display_name", "btrim(display_name) <> '' AND char_length(display_name) <= 100");
                    table.CheckConstraint("ck_user_account_failed_count", "failed_count >= 0");
                    table.CheckConstraint("ck_user_account_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_user_account_login_id_format", "login_id ~ '^[a-z0-9][a-z0-9._-]{2,63}$'");
                    table.CheckConstraint("ck_user_account_password_hash_not_blank", "btrim(password_hash) <> ''");
                    table.CheckConstraint("ck_user_account_second_factor_secret_length", "second_factor_secret IS NULL OR octet_length(second_factor_secret) = 20");
                    table.CheckConstraint("ck_user_account_temporary", "(must_change_password AND temporary_until IS NOT NULL) OR (NOT must_change_password AND temporary_until IS NULL)");
                });

            migrationBuilder.CreateTable(
                name: "password_reset",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reset_by = table.Column<Guid>(type: "uuid", nullable: false),
                    identity_verification_method = table.Column<string>(type: "text", nullable: false),
                    reset_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_password_reset", x => x.id);
                    table.UniqueConstraint("ak_password_resets_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_password_reset_method", "btrim(identity_verification_method) <> '' AND char_length(identity_verification_method) <= 200");
                    table.ForeignKey(
                        name: "fk_password_reset_user_account_tenant_id_reset_by",
                        columns: x => new { x.tenant_id, x.reset_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_password_reset_user_account_tenant_id_user_id",
                        columns: x => new { x.tenant_id, x.user_id },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "session",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_activity_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    locked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    end_reason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_session", x => x.id);
                    table.CheckConstraint("ck_session_end_reason", "end_reason IN ('logout', 'idle', 'absolute', 'replaced', 'password_reset', 'password_changed', 'tenant_inactive')");
                    table.CheckConstraint("ck_session_ended", "(ended_at IS NULL AND end_reason IS NULL) OR (ended_at IS NOT NULL AND end_reason IS NOT NULL)");
                    table.CheckConstraint("ck_session_kind", "kind IN ('full', 'password_change')");
                    table.ForeignKey(
                        name: "fk_session_user_account_tenant_id_user_id",
                        columns: x => new { x.tenant_id, x.user_id },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "auth_event",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    subject_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    session_id = table.Column<Guid>(type: "uuid", nullable: true),
                    password_reset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    client_address = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_auth_event", x => x.id);
                    table.CheckConstraint("ck_auth_event_action", "action IN ('login.succeeded', 'login.failed', 'logout', 'session.locked', 'session.expired', 'account.lockout', 'account.unlock', 'second_factor.enrol', 'second_factor.replace', 'second_factor.remove', 'password.changed', 'password.change_failed', 'password.reset', 'initial_admin.created')");
                    table.ForeignKey(
                        name: "fk_auth_event_password_resets_tenant_id_password_reset_id",
                        columns: x => new { x.tenant_id, x.password_reset_id },
                        principalSchema: "access",
                        principalTable: "password_reset",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_auth_event_user_account_tenant_id_actor_user_id",
                        columns: x => new { x.tenant_id, x.actor_user_id },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_auth_event_user_account_tenant_id_subject_user_id",
                        columns: x => new { x.tenant_id, x.subject_user_id },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_auth_event_tenant_id_actor_user_id",
                schema: "access",
                table: "auth_event",
                columns: ColumnsTenantIdActorUserId);

            migrationBuilder.CreateIndex(
                name: "ix_auth_event_tenant_id_occurred_at",
                schema: "access",
                table: "auth_event",
                columns: ColumnsTenantIdOccurredAt);

            migrationBuilder.CreateIndex(
                name: "ix_auth_event_tenant_id_password_reset_id",
                schema: "access",
                table: "auth_event",
                columns: ColumnsTenantIdPasswordResetId);

            migrationBuilder.CreateIndex(
                name: "ix_auth_event_tenant_id_subject_user_id",
                schema: "access",
                table: "auth_event",
                columns: ColumnsTenantIdSubjectUserId);

            migrationBuilder.CreateIndex(
                name: "ix_password_reset_tenant_id_reset_by",
                schema: "access",
                table: "password_reset",
                columns: ColumnsTenantIdResetBy);

            migrationBuilder.CreateIndex(
                name: "ix_password_reset_tenant_id_user_id",
                schema: "access",
                table: "password_reset",
                columns: ColumnsTenantIdUserId);

            migrationBuilder.CreateIndex(
                name: "ix_session_tenant_id_user_id",
                schema: "access",
                table: "session",
                columns: ColumnsTenantIdUserId);

            migrationBuilder.CreateIndex(
                name: "ix_user_account_tenant_id_login_id",
                schema: "access",
                table: "user_account",
                columns: ColumnsTenantIdLoginId,
                unique: true);

            // 行単位のセキュリティ（docs/specs/tenant-isolation.md 4.2節）。すべての表が医療機関で分ける表。
            foreach (var table in IsolatedTables)
            {
                migrationBuilder.EnableTenantIsolation("access", table);
            }

            // 実行用の受け皿 zero_app への権限（ADR-0013）。DELETE はどの表にも与えない（利用者・セッションは消さずに無効・終了にする）。
            // 認証の出来事と再設定の記録は追記だけ（INSERT と SELECT）。認証の設定は読むだけ（変えるのは運用者。authentication.md 5節）。
            migrationBuilder.Sql("GRANT USAGE ON SCHEMA access TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON access.user_account TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON access.session TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON access.auth_event TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON access.password_reset TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT ON access.auth_setting TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "auth_event",
                schema: "access");

            migrationBuilder.DropTable(
                name: "auth_setting",
                schema: "access");

            migrationBuilder.DropTable(
                name: "session",
                schema: "access");

            migrationBuilder.DropTable(
                name: "password_reset",
                schema: "access");

            migrationBuilder.DropTable(
                name: "user_account",
                schema: "access");
        }
    }
}
