using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class ImportedUserAwaitingReissue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_auth_event_action",
                schema: "access",
                table: "auth_event");

            migrationBuilder.AlterColumn<string>(
                name: "password_hash",
                schema: "access",
                table: "user_account",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<string>(
                name: "credential_status",
                schema: "access",
                table: "user_account",
                type: "text",
                nullable: false,
                defaultValue: "active");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_active_has_password",
                schema: "access",
                table: "user_account",
                sql: "credential_status <> 'active' OR password_hash IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_awaiting_reissue_incomplete",
                schema: "access",
                table: "user_account",
                sql: "credential_status <> 'awaiting_reissue' OR password_hash IS NULL OR second_factor_secret IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_credential_status",
                schema: "access",
                table: "user_account",
                sql: "credential_status IN ('active', 'awaiting_reissue')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_auth_event_action",
                schema: "access",
                table: "auth_event",
                sql: "action IN ('login.succeeded', 'login.failed', 'logout', 'session.locked', 'session.expired', 'account.lockout', 'account.unlock', 'second_factor.enrol', 'second_factor.replace', 'second_factor.remove', 'password.changed', 'password.change_failed', 'password.reset', 'initial_admin.created', 'imported_admin.reissued')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_active_has_password",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_awaiting_reissue_incomplete",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_credential_status",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropCheckConstraint(
                name: "ck_auth_event_action",
                schema: "access",
                table: "auth_event");

            migrationBuilder.DropColumn(
                name: "credential_status",
                schema: "access",
                table: "user_account");

            migrationBuilder.AlterColumn<string>(
                name: "password_hash",
                schema: "access",
                table: "user_account",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_auth_event_action",
                schema: "access",
                table: "auth_event",
                sql: "action IN ('login.succeeded', 'login.failed', 'logout', 'session.locked', 'session.expired', 'account.lockout', 'account.unlock', 'second_factor.enrol', 'second_factor.replace', 'second_factor.remove', 'password.changed', 'password.change_failed', 'password.reset', 'initial_admin.created')");
        }
    }
}
