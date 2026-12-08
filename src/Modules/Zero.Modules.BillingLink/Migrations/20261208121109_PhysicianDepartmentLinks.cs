using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.BillingLink.Migrations
{
    /// <inheritdoc />
    public partial class PhysicianDepartmentLinks : Migration
    {
        private static readonly string[] ColumnsTenantIdDepartmentLinkIdDepartmentIdDepartmentCode = ["tenant_id", "department_link_id", "department_id", "department_code"];

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdIdDepartmentIdReceiptDepartmentCode = ["tenant_id", "id", "department_id", "receipt_department_code"];

        private static readonly string[] ColumnsTenantIdIdStaffIdReceiptPhysicianCode = ["tenant_id", "id", "staff_id", "receipt_physician_code"];

        private static readonly string[] ColumnsTenantIdLinkIdDepartmentIdReceiptDepartmentCode = ["tenant_id", "link_id", "department_id", "receipt_department_code"];

        private static readonly string[] ColumnsTenantIdLinkIdStaffIdReceiptPhysicianCode = ["tenant_id", "link_id", "staff_id", "receipt_physician_code"];

        private static readonly string[] ColumnsTenantIdPhysicianLinkIdAttendingPhysicianPhysicianCode = ["tenant_id", "physician_link_id", "attending_physician", "physician_code"];

        private static readonly string[] ColumnsTenantIdReceiptDepartmentCode = ["tenant_id", "receipt_department_code"];

        private static readonly string[] ColumnsTenantIdReceiptPhysicianCode = ["tenant_id", "receipt_physician_code"];

        private static readonly string[] ColumnsTenantIdReplacesLinkId = ["tenant_id", "replaces_link_id"];

        /// <summary>医師・診療科の対応表の4つの表（医療機関で分ける）。</summary>
        private static readonly string[] LinkTables = ["physician_link", "physician_link_current", "department_link", "department_link_current"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_submission_physician_code",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.AddColumn<Guid>(
                name: "department_id",
                schema: "billing_link",
                table: "submission",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "department_link_id",
                schema: "billing_link",
                table: "submission",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "owner",
                schema: "billing_link",
                table: "submission",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "physician_link_id",
                schema: "billing_link",
                table: "submission",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "visit_time",
                schema: "billing_link",
                table: "submission",
                type: "time(0) without time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "department_link",
                schema: "billing_link",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_department_code = table.Column<string>(type: "text", nullable: false),
                    linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    linked_by = table.Column<Guid>(type: "uuid", nullable: false),
                    replaces_link_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_department_link", x => x.id);
                    table.UniqueConstraint("ak_department_link_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_department_link_tenant_id_id_department_id_receipt_departme", x => new { x.tenant_id, x.id, x.department_id, x.receipt_department_code });
                    table.CheckConstraint("ck_department_link_code", "receipt_department_code ~ '^[0-9A-Za-z]{1,10}$'");
                    table.CheckConstraint("ck_department_link_reason", "reason IS NULL OR (char_length(reason) BETWEEN 1 AND 200 AND btrim(reason) <> '')");
                    table.CheckConstraint("ck_department_link_replaces", "(replaces_link_id IS NULL) = (reason IS NULL)");
                    table.ForeignKey(
                        name: "fk_department_link_department_link_tenant_id_replaces_link_id",
                        columns: x => new { x.tenant_id, x.replaces_link_id },
                        principalSchema: "billing_link",
                        principalTable: "department_link",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "physician_link",
                schema: "billing_link",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_physician_code = table.Column<string>(type: "text", nullable: false),
                    linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    linked_by = table.Column<Guid>(type: "uuid", nullable: false),
                    replaces_link_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_physician_link", x => x.id);
                    table.UniqueConstraint("ak_physician_link_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_physician_link_tenant_id_id_staff_id_receipt_physician_code", x => new { x.tenant_id, x.id, x.staff_id, x.receipt_physician_code });
                    table.CheckConstraint("ck_physician_link_code", "receipt_physician_code ~ '^[0-9A-Za-z]{1,20}$'");
                    table.CheckConstraint("ck_physician_link_reason", "reason IS NULL OR (char_length(reason) BETWEEN 1 AND 200 AND btrim(reason) <> '')");
                    table.CheckConstraint("ck_physician_link_replaces", "(replaces_link_id IS NULL) = (reason IS NULL)");
                    table.ForeignKey(
                        name: "fk_physician_link_physician_link_tenant_id_replaces_link_id",
                        columns: x => new { x.tenant_id, x.replaces_link_id },
                        principalSchema: "billing_link",
                        principalTable: "physician_link",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "department_link_current",
                schema: "billing_link",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_department_code = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_department_link_current", x => new { x.tenant_id, x.department_id });
                    table.CheckConstraint("ck_department_link_current_code", "receipt_department_code ~ '^[0-9A-Za-z]{1,10}$'");
                    table.ForeignKey(
                        name: "fk_department_link_current_department_link_tenant_id_link_id_d",
                        columns: x => new { x.tenant_id, x.link_id, x.department_id, x.receipt_department_code },
                        principalSchema: "billing_link",
                        principalTable: "department_link",
                        principalColumns: ColumnsTenantIdIdDepartmentIdReceiptDepartmentCode,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "physician_link_current",
                schema: "billing_link",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_physician_code = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_physician_link_current", x => new { x.tenant_id, x.staff_id });
                    table.CheckConstraint("ck_physician_link_current_code", "receipt_physician_code ~ '^[0-9A-Za-z]{1,20}$'");
                    table.ForeignKey(
                        name: "fk_physician_link_current_physician_link_tenant_id_link_id_sta",
                        columns: x => new { x.tenant_id, x.link_id, x.staff_id, x.receipt_physician_code },
                        principalSchema: "billing_link",
                        principalTable: "physician_link",
                        principalColumns: ColumnsTenantIdIdStaffIdReceiptPhysicianCode,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_submission_tenant_id_department_link_id_department_id_depar",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsTenantIdDepartmentLinkIdDepartmentIdDepartmentCode);

            migrationBuilder.CreateIndex(
                name: "ix_submission_tenant_id_physician_link_id_attending_physician_",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsTenantIdPhysicianLinkIdAttendingPhysicianPhysicianCode);

            migrationBuilder.AddCheckConstraint(
                name: "ck_submission_owner",
                schema: "billing_link",
                table: "submission",
                sql: "owner IS NULL OR owner IN ('zero','receipt_system')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_submission_physician_code",
                schema: "billing_link",
                table: "submission",
                sql: "physician_code IS NULL OR physician_code ~ '^[0-9A-Za-z]{1,20}$'");

            migrationBuilder.CreateIndex(
                name: "ix_department_link_tenant_id_replaces_link_id",
                schema: "billing_link",
                table: "department_link",
                columns: ColumnsTenantIdReplacesLinkId);

            migrationBuilder.CreateIndex(
                name: "ix_department_link_current_tenant_id_link_id_department_id_rec",
                schema: "billing_link",
                table: "department_link_current",
                columns: ColumnsTenantIdLinkIdDepartmentIdReceiptDepartmentCode);

            migrationBuilder.CreateIndex(
                name: "ux_department_link_current_code",
                schema: "billing_link",
                table: "department_link_current",
                columns: ColumnsTenantIdReceiptDepartmentCode,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_physician_link_tenant_id_replaces_link_id",
                schema: "billing_link",
                table: "physician_link",
                columns: ColumnsTenantIdReplacesLinkId);

            migrationBuilder.CreateIndex(
                name: "ix_physician_link_current_tenant_id_link_id_staff_id_receipt_p",
                schema: "billing_link",
                table: "physician_link_current",
                columns: ColumnsTenantIdLinkIdStaffIdReceiptPhysicianCode);

            migrationBuilder.CreateIndex(
                name: "ux_physician_link_current_code",
                schema: "billing_link",
                table: "physician_link_current",
                columns: ColumnsTenantIdReceiptPhysicianCode,
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_submission_department_link_tenant_id_department_link_id_dep",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsTenantIdDepartmentLinkIdDepartmentIdDepartmentCode,
                principalSchema: "billing_link",
                principalTable: "department_link",
                principalColumns: ColumnsTenantIdIdDepartmentIdReceiptDepartmentCode,
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_submission_physician_link_tenant_id_physician_link_id_atten",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsTenantIdPhysicianLinkIdAttendingPhysicianPhysicianCode,
                principalSchema: "billing_link",
                principalTable: "physician_link",
                principalColumns: ColumnsTenantIdIdStaffIdReceiptPhysicianCode,
                onDelete: ReferentialAction.Restrict);

            // 対応づけの時刻は DB の時刻（visit-flow.md 5節）。行はアプリが SQL で足し、時刻を入れない。
            migrationBuilder.Sql("ALTER TABLE billing_link.physician_link ALTER COLUMN linked_at SET DEFAULT now();");
            migrationBuilder.Sql("ALTER TABLE billing_link.department_link ALTER COLUMN linked_at SET DEFAULT now();");

            // 新しい来院の送信の行の必須（billing-link-m3.md 4.2、M3B-03）。右の項は IS NOT NULL と IS NOT DISTINCT FROM だけで組み、NULL にならない
            // （owner = 'zero' と書くと owner が NULL の行で CHECK が素通りする。lessons の「DBの CHECK は OR の片方が NULL で素通りする」）。
            // NOT VALID：既存の M2.5 の形の行（架空のデータ）は検証せずに残し、新しい行と書き換えにだけ効かせる。VALIDATE CONSTRAINT は流さない
            // （M2.5 の行が残る限り通らない。M2.5 の行の照会・送り直しは 409 legacy-submission で受けない）。EF のモデルには出せないので、ここだけにある。
            migrationBuilder.Sql("""
                ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_new_visit_registration_required
                CHECK (kind <> 'visit_registration' OR (visit_time IS NOT NULL AND physician_code IS NOT NULL AND physician_link_id IS NOT NULL
                       AND department_link_id IS NOT NULL AND department_id IS NOT NULL AND owner IS NOT DISTINCT FROM 'zero')) NOT VALID;
                """);

            // いまの対応の守る列（tenant_id と、職員・診療科）の書き換えを拒む（付け替えで変えてよいのは link_id と符号だけ。billing-link-m3.md 4.1）。
            // 独自の SQLSTATE で、主キー・外部キー・行単位のセキュリティの誤りと見分ける。文言に値を入れない（例外がログに出るため）。
            migrationBuilder.Sql("""
                CREATE FUNCTION billing_link.physician_link_current_keep_identity() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.staff_id IS DISTINCT FROM OLD.staff_id THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZB001', MESSAGE = 'billing_link.physician_link_current の tenant_id・staff_id は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER physician_link_current_keep_identity
                BEFORE UPDATE ON billing_link.physician_link_current
                FOR EACH ROW EXECUTE FUNCTION billing_link.physician_link_current_keep_identity();
                CREATE FUNCTION billing_link.department_link_current_keep_identity() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.department_id IS DISTINCT FROM OLD.department_id THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZB001', MESSAGE = 'billing_link.department_link_current の tenant_id・department_id は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER department_link_current_keep_identity
                BEFORE UPDATE ON billing_link.department_link_current
                FOR EACH ROW EXECUTE FUNCTION billing_link.department_link_current_keep_identity();
                """);

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
            foreach (var table in LinkTables)
            {
                migrationBuilder.EnableTenantIsolation("billing_link", table);
            }

            // 実行用の利用者の権限（billing-link-m3.md 4.1 の表）。記録は追記だけ（SELECT・INSERT）、いまの対応は付け替えのため UPDATE も与える。
            // DELETE・TRUNCATE はどれにも与えない。表単位で与え、列単位の付与はしない。
            migrationBuilder.Sql("GRANT SELECT, INSERT ON billing_link.physician_link, billing_link.department_link TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON billing_link.physician_link_current, billing_link.department_link_current TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE billing_link.submission DROP CONSTRAINT ck_submission_new_visit_registration_required;");

            migrationBuilder.DropForeignKey(
                name: "fk_submission_department_link_tenant_id_department_link_id_dep",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropForeignKey(
                name: "fk_submission_physician_link_tenant_id_physician_link_id_atten",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropTable(
                name: "department_link_current",
                schema: "billing_link");

            migrationBuilder.DropTable(
                name: "physician_link_current",
                schema: "billing_link");

            migrationBuilder.Sql("DROP FUNCTION billing_link.physician_link_current_keep_identity(); DROP FUNCTION billing_link.department_link_current_keep_identity();");

            migrationBuilder.DropTable(
                name: "department_link",
                schema: "billing_link");

            migrationBuilder.DropTable(
                name: "physician_link",
                schema: "billing_link");

            migrationBuilder.DropIndex(
                name: "ix_submission_tenant_id_department_link_id_department_id_depar",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropIndex(
                name: "ix_submission_tenant_id_physician_link_id_attending_physician_",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropCheckConstraint(
                name: "ck_submission_owner",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropCheckConstraint(
                name: "ck_submission_physician_code",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropColumn(
                name: "department_id",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropColumn(
                name: "department_link_id",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropColumn(
                name: "owner",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropColumn(
                name: "physician_link_id",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropColumn(
                name: "visit_time",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.AddCheckConstraint(
                name: "ck_submission_physician_code",
                schema: "billing_link",
                table: "submission",
                sql: "physician_code IS NULL");
        }
    }
}
