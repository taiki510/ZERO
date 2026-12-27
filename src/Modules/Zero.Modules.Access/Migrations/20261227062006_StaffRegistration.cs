using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <summary>
    /// 職員の登録・未発行・本人確認の方法（#84 の実装C、docs/specs/staff-administration.md 5.1・5.2・5.7・5.8）。職員に「登録した人」と「登録の要求の番号」、
    /// 資格情報の状態に not_issued、2つ目の要素の登録・再登録・解除の記録の表を足す。今ある行は書き換えない（登録した人は、運用者が作った人と同じ NULL のまま）。
    /// EF のモデルに出ないもの（職員のない利用者を拒む制約トリガー、登録した人などの書き換えを拒むトリガー、行単位のセキュリティ、権限）は末尾の SQL。
    /// </summary>
    public partial class StaffRegistration : Migration
    {
        private static readonly string[] ColumnsTenantIdChangedBy = ["tenant_id", "changed_by"];

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdRegisterRequestId = ["tenant_id", "register_request_id"];

        private static readonly string[] ColumnsTenantIdRegisteredBy = ["tenant_id", "registered_by"];

        private static readonly string[] ColumnsTenantIdUserId = ["tenant_id", "user_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_credential_status",
                schema: "access",
                table: "user_account");

            migrationBuilder.AddColumn<Guid>(
                name: "register_request_id",
                schema: "access",
                table: "staff",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "registered_by",
                schema: "access",
                table: "staff",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "second_factor_change",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    identity_verification_method = table.Column<string>(type: "text", nullable: true),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_second_factor_change", x => x.id);
                    table.CheckConstraint("ck_second_factor_change_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_second_factor_change_kind", "kind IN ('enrolled', 're_enrolled', 'removed')");
                    table.CheckConstraint("ck_second_factor_change_method", "(kind = 'removed' AND identity_verification_method IS NULL) OR (kind <> 'removed' AND identity_verification_method IS NOT NULL AND btrim(identity_verification_method) <> '' AND char_length(identity_verification_method) <= 200)");
                    table.ForeignKey(
                        name: "fk_second_factor_change_user_account_tenant_id_changed_by",
                        columns: x => new { x.tenant_id, x.changed_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_second_factor_change_user_account_tenant_id_user_id",
                        columns: x => new { x.tenant_id, x.user_id },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_credential_status",
                schema: "access",
                table: "user_account",
                sql: "credential_status IN ('active', 'awaiting_reissue', 'not_issued')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_not_issued_incomplete",
                schema: "access",
                table: "user_account",
                sql: "credential_status <> 'not_issued' OR password_hash IS NULL OR second_factor_secret IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_staff_tenant_id_register_request_id",
                schema: "access",
                table: "staff",
                columns: ColumnsTenantIdRegisterRequestId,
                unique: true,
                filter: "register_request_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_staff_tenant_id_registered_by",
                schema: "access",
                table: "staff",
                columns: ColumnsTenantIdRegisteredBy);

            migrationBuilder.AddCheckConstraint(
                name: "ck_staff_register_request",
                schema: "access",
                table: "staff",
                sql: "register_request_id IS NULL OR registered_by IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_second_factor_change_tenant_id_changed_by",
                schema: "access",
                table: "second_factor_change",
                columns: ColumnsTenantIdChangedBy);

            migrationBuilder.CreateIndex(
                name: "ix_second_factor_change_tenant_id_user_id",
                schema: "access",
                table: "second_factor_change",
                columns: ColumnsTenantIdUserId);

            migrationBuilder.AddForeignKey(
                name: "fk_staff_user_account_tenant_id_registered_by",
                schema: "access",
                table: "staff",
                columns: ColumnsTenantIdRegisteredBy,
                principalSchema: "access",
                principalTable: "user_account",
                principalColumns: ColumnsTenantIdId,
                onDelete: ReferentialAction.Restrict);

            // 職員に結びつかない利用者を、コミットのときに拒む（NFR-007 の1、5.7）。登録・運用者のコマンド・取り込みは、どれも同じトランザクションで職員も作る。
            // 行単位のセキュリティのもとで読むので、見えるのは今の医療機関の職員だけ（別の医療機関の職員では通らない）。文に行の ID を入れない。
            migrationBuilder.Sql("""
                CREATE FUNCTION access.require_staff_of_user() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM access.staff s WHERE s.tenant_id = NEW.tenant_id AND s.user_id = NEW.id) THEN
                        RAISE EXCEPTION 'a user account must belong to a member of staff' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NULL;
                END
                $$;
                CREATE CONSTRAINT TRIGGER trg_user_account_requires_staff AFTER INSERT OR UPDATE OF id, tenant_id ON access.user_account
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION access.require_staff_of_user();
                """);

            // だれが・どの要求で登録したかと、どの利用者の職員かは、作った後に変えない。アプリの利用者は staff の UPDATE（職種を変えるため）を持つので、
            // 列の書き換えをここで拒む。職員を別の利用者へ付け替えて、職員のない利用者を残す道もふさぐ。
            migrationBuilder.Sql("""
                CREATE FUNCTION access.refuse_staff_origin_change() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    RAISE EXCEPTION 'the origin of a member of staff cannot be changed' USING ERRCODE = 'insufficient_privilege';
                END
                $$;
                CREATE TRIGGER trg_staff_origin_immutable BEFORE UPDATE ON access.staff
                    FOR EACH ROW WHEN ((OLD.id, OLD.tenant_id, OLD.user_id, OLD.registered_by, OLD.register_request_id, OLD.created_at)
                        IS DISTINCT FROM (NEW.id, NEW.tenant_id, NEW.user_id, NEW.registered_by, NEW.register_request_id, NEW.created_at))
                    EXECUTE FUNCTION access.refuse_staff_origin_change();
                """);

            // 2つ目の要素の記録は追記だけ（起動時の確かめ DatabaseRoleGuard の7が AccessModule.AppendOnlyTables で確かめる）。
            migrationBuilder.EnableTenantIsolation("access", "second_factor_change");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON access.second_factor_change TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 2つ目の要素の記録の表と、登録した人は消える。未発行（not_issued）の利用者がいると、CHECK を戻すところで止まる。戻すのは、開発の途中だけを想定する。
            migrationBuilder.Sql("""
                DROP TRIGGER trg_staff_origin_immutable ON access.staff;
                DROP FUNCTION access.refuse_staff_origin_change();
                DROP TRIGGER trg_user_account_requires_staff ON access.user_account;
                DROP FUNCTION access.require_staff_of_user();
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_staff_user_account_tenant_id_registered_by",
                schema: "access",
                table: "staff");

            migrationBuilder.DropTable(
                name: "second_factor_change",
                schema: "access");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_credential_status",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_not_issued_incomplete",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropIndex(
                name: "ix_staff_tenant_id_register_request_id",
                schema: "access",
                table: "staff");

            migrationBuilder.DropIndex(
                name: "ix_staff_tenant_id_registered_by",
                schema: "access",
                table: "staff");

            migrationBuilder.DropCheckConstraint(
                name: "ck_staff_register_request",
                schema: "access",
                table: "staff");

            migrationBuilder.DropColumn(
                name: "register_request_id",
                schema: "access",
                table: "staff");

            migrationBuilder.DropColumn(
                name: "registered_by",
                schema: "access",
                table: "staff");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_credential_status",
                schema: "access",
                table: "user_account",
                sql: "credential_status IN ('active', 'awaiting_reissue')");
        }
    }
}
