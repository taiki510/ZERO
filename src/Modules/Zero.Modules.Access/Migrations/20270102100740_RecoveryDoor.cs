using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <summary>
    /// 戻した環境の、職員を入れる門（#1643、docs/specs/db-backup-restore.md 5.3・6.2、ADR-0071）。門を開けた記録と、この回の見直し役。
    /// 2つの表は EF のモデルに入れない（書くのは運用者のコマンド、読むのは StaffDoor の1文だけ）。回（environment_event_id）に外部キーは張らない（5.2）。
    /// セッションの終わりの理由に environment_recovered を足す。
    /// </summary>
    public partial class RecoveryDoor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_session_end_reason",
                schema: "access",
                table: "session");

            migrationBuilder.AddCheckConstraint(
                name: "ck_session_end_reason",
                schema: "access",
                table: "session",
                sql: "end_reason IN ('logout', 'idle', 'absolute', 'replaced', 'password_reset', 'password_changed', 'tenant_inactive', 'usage_stopped', 'environment_recovered')");

            // 3つの答え（元の環境を止めた・見直しが済んだ・T を知らせた）は、どれも「はい」のときだけ行になる。
            migrationBuilder.Sql(
                """
                CREATE TABLE access.recovery_opening (
                    environment_event_id uuid NOT NULL,
                    tenant_id uuid NOT NULL,
                    recovered_to timestamptz NOT NULL,
                    original_stopped boolean NOT NULL,
                    staff_reviewed boolean NOT NULL,
                    staff_informed boolean NOT NULL,
                    opened_by text NOT NULL,
                    opened_at timestamptz NOT NULL DEFAULT now(),
                    CONSTRAINT pk_recovery_opening PRIMARY KEY (environment_event_id, tenant_id),
                    CONSTRAINT ck_recovery_opening_answers CHECK (original_stopped AND staff_reviewed AND staff_informed),
                    CONSTRAINT ck_recovery_opening_opened_by CHECK (btrim(opened_by) <> '' AND char_length(opened_by) <= 100)
                );
                CREATE INDEX ix_recovery_opening_tenant_id ON access.recovery_opening (tenant_id);
                CREATE TABLE access.recovery_reviewer (
                    environment_event_id uuid NOT NULL,
                    tenant_id uuid NOT NULL,
                    user_id uuid NOT NULL,
                    recorded_at timestamptz NOT NULL DEFAULT now(),
                    CONSTRAINT pk_recovery_reviewer PRIMARY KEY (environment_event_id, tenant_id, user_id),
                    CONSTRAINT fk_recovery_reviewer_user_account FOREIGN KEY (tenant_id, user_id) REFERENCES access.user_account (tenant_id, id) ON DELETE RESTRICT
                );
                CREATE INDEX ix_recovery_reviewer_tenant_id_user_id ON access.recovery_reviewer (tenant_id, user_id);
                """);
            migrationBuilder.Sql(
                """
                CREATE FUNCTION access.recovery_opening_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION USING ERRCODE = 'ZE001', MESSAGE = 'access.recovery_opening is append-only';
                END $$;
                CREATE TRIGGER recovery_opening_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON access.recovery_opening
                    FOR EACH STATEMENT EXECUTE FUNCTION access.recovery_opening_append_only();
                """);
            migrationBuilder.Sql("GRANT SELECT ON access.recovery_opening TO zero_app;");
            migrationBuilder.Sql(
                """
                CREATE FUNCTION access.recovery_reviewer_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION USING ERRCODE = 'ZE001', MESSAGE = 'access.recovery_reviewer is append-only';
                END $$;
                CREATE TRIGGER recovery_reviewer_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON access.recovery_reviewer
                    FOR EACH STATEMENT EXECUTE FUNCTION access.recovery_reviewer_append_only();
                """);
            migrationBuilder.Sql("GRANT SELECT ON access.recovery_reviewer TO zero_app;");
            migrationBuilder.EnableTenantIsolation("access", "recovery_opening");
            migrationBuilder.EnableTenantIsolation("access", "recovery_reviewer");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE access.recovery_reviewer; DROP FUNCTION access.recovery_reviewer_append_only();");
            migrationBuilder.Sql("DROP TABLE access.recovery_opening; DROP FUNCTION access.recovery_opening_append_only();");
            migrationBuilder.DropCheckConstraint(
                name: "ck_session_end_reason",
                schema: "access",
                table: "session");

            migrationBuilder.AddCheckConstraint(
                name: "ck_session_end_reason",
                schema: "access",
                table: "session",
                sql: "end_reason IN ('logout', 'idle', 'absolute', 'replaced', 'password_reset', 'password_changed', 'tenant_inactive', 'usage_stopped')");
        }
    }
}
