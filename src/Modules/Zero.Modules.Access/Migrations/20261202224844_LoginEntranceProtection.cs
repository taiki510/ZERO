using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <summary>
    /// ログインの入口の守り（#146、docs/specs/authentication.md 12.9節）。
    /// <list type="bullet">
    /// <item>access.login_source_state を作る（利用者ごと・接続元の鍵ごとの失敗の回数・ロック・最後の成功）。主キーの cidr を EF が扱えないので、
    /// 表は EF のモデルに入れず、ここの SQL で作る。行単位のセキュリティと FORCE を掛け、zero_app には SELECT・INSERT・UPDATE（DELETE なし）。</item>
    /// <item>利用者の failed_count・lockout_until を、なじみのない接続元の合計（unfamiliar_failure_count・unfamiliar_window_started_at・
    /// unfamiliar_locked_until）に置き換える。lockout_until は unfamiliar_locked_until に写す（本番のデータはまだない）。</item>
    /// <item>access.auth_event に lockout_scope（ロックと解除の範囲）を足す。</item>
    /// </list>
    /// </summary>
    public partial class LoginEntranceProtection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE access.login_source_state (
                    tenant_id uuid NOT NULL,
                    user_id uuid NOT NULL,
                    source cidr NOT NULL,
                    consecutive_failures integer NOT NULL DEFAULT 0,
                    locked_until timestamp with time zone NULL,
                    last_failure_at timestamp with time zone NULL,
                    last_success_at timestamp with time zone NULL,
                    CONSTRAINT pk_login_source_state PRIMARY KEY (tenant_id, user_id, source),
                    CONSTRAINT fk_login_source_state_user_account_tenant_id_user_id FOREIGN KEY (tenant_id, user_id)
                        REFERENCES access.user_account (tenant_id, id) ON DELETE RESTRICT,
                    CONSTRAINT ck_login_source_state_source CHECK ((family(source) = 4 AND masklen(source) = 32) OR (family(source) = 6 AND masklen(source) IN (64, 128))),
                    CONSTRAINT ck_login_source_state_consecutive_failures CHECK (consecutive_failures >= 0)
                );
                """);
            migrationBuilder.EnableTenantIsolation("access", "login_source_state");
            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON access.login_source_state TO zero_app;");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_failed_count",
                schema: "access",
                table: "user_account");

            migrationBuilder.RenameColumn(
                name: "failed_count",
                schema: "access",
                table: "user_account",
                newName: "unfamiliar_failure_count");

            migrationBuilder.RenameColumn(
                name: "lockout_until",
                schema: "access",
                table: "user_account",
                newName: "unfamiliar_locked_until");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "unfamiliar_window_started_at",
                schema: "access",
                table: "user_account",
                type: "timestamp with time zone",
                nullable: true);

            // 回数は数え方が変わるので0から数え直す（ロックの期限は unfamiliar_locked_until にそのまま残る）。
            migrationBuilder.WithoutForcedRowSecurity("access", "user_account", "UPDATE access.user_account SET unfamiliar_failure_count = 0;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_unfamiliar_failure_count",
                schema: "access",
                table: "user_account",
                sql: "unfamiliar_failure_count >= 0");

            migrationBuilder.AddColumn<string>(
                name: "lockout_scope",
                schema: "access",
                table: "auth_event",
                type: "text",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_auth_event_lockout_scope",
                schema: "access",
                table: "auth_event",
                sql: "lockout_scope IS NULL OR (lockout_scope IN ('source', 'unfamiliar') AND action IN ('account.lockout', 'account.unlock'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_auth_event_lockout_scope",
                schema: "access",
                table: "auth_event");

            migrationBuilder.DropColumn(
                name: "lockout_scope",
                schema: "access",
                table: "auth_event");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_unfamiliar_failure_count",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropColumn(
                name: "unfamiliar_window_started_at",
                schema: "access",
                table: "user_account");

            migrationBuilder.RenameColumn(
                name: "unfamiliar_locked_until",
                schema: "access",
                table: "user_account",
                newName: "lockout_until");

            migrationBuilder.RenameColumn(
                name: "unfamiliar_failure_count",
                schema: "access",
                table: "user_account",
                newName: "failed_count");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_failed_count",
                schema: "access",
                table: "user_account",
                sql: "failed_count >= 0");

            migrationBuilder.Sql("DROP TABLE access.login_source_state;");
        }
    }
}
