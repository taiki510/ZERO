using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.CareSupport.Migrations
{
    /// <inheritdoc />
    public partial class EnrollmentConfirmationAndPrimaryStaffHistory : Migration
    {
        // 列の組（解析器 CA1861 に従い、配列を毎回作らない）
        private static readonly string[] LookupKeyColumns = ["tenant_id", "id", "patient_key_system", "patient_key_value", "looked_up_by"];
        private static readonly string[] EnrollmentIdColumns = ["tenant_id", "id"];
        private static readonly string[] ConfirmedLookupKeyColumns = ["tenant_id", "confirmed_lookup_id", "patient_key_system", "patient_key_value", "started_by"];
        private static readonly string[] ConfirmedLookupColumns = ["tenant_id", "confirmed_lookup_id"];
        private static readonly string[] ChangeVersionColumns = ["tenant_id", "enrollment_id", "enrollment_version"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "same_birth_date_count",
                schema: "care",
                table: "source_patient_lookup",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "same_kana_and_birth_date_count",
                schema: "care",
                table: "source_patient_lookup",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "same_kana_count",
                schema: "care",
                table: "source_patient_lookup",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "confirmed_lookup_id",
                schema: "care",
                table: "enrollment",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_source_patient_lookup_key_and_staff",
                schema: "care",
                table: "source_patient_lookup",
                columns: LookupKeyColumns);

            migrationBuilder.CreateTable(
                name: "enrollment_primary_staff_change",
                schema: "care",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enrollment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enrollment_version = table.Column<int>(type: "integer", nullable: false),
                    from_staff_id = table.Column<Guid>(type: "uuid", nullable: true),
                    to_staff_id = table.Column<Guid>(type: "uuid", nullable: true),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_enrollment_primary_staff_change", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_enrollment_primary_staff_change_changed", "enrollment_version = 1 OR from_staff_id IS DISTINCT FROM to_staff_id");
                    table.CheckConstraint("ck_enrollment_primary_staff_change_first", "enrollment_version <> 1 OR from_staff_id IS NULL");
                    table.CheckConstraint("ck_enrollment_primary_staff_change_version", "enrollment_version >= 1");
                    table.ForeignKey(
                        name: "fk_enrollment_primary_staff_change_enrollment",
                        columns: x => new { x.tenant_id, x.enrollment_id },
                        principalSchema: "care",
                        principalTable: "enrollment",
                        principalColumns: EnrollmentIdColumns);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_source_patient_lookup_counts",
                schema: "care",
                table: "source_patient_lookup",
                sql: "(same_kana_count IS NULL OR same_kana_count >= 0) AND (same_birth_date_count IS NULL OR same_birth_date_count >= 0) AND (same_kana_and_birth_date_count IS NULL OR same_kana_and_birth_date_count >= 0)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_source_patient_lookup_counts_readable",
                schema: "care",
                table: "source_patient_lookup",
                sql: "result = 'readable' OR (same_kana_count IS NULL AND same_birth_date_count IS NULL AND same_kana_and_birth_date_count IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_enrollment_tenant_id_confirmed_lookup_id_patient_key_system",
                schema: "care",
                table: "enrollment",
                columns: ConfirmedLookupKeyColumns);

            migrationBuilder.CreateIndex(
                name: "ux_enrollment_confirmed_lookup",
                schema: "care",
                table: "enrollment",
                columns: ConfirmedLookupColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_enrollment_primary_staff_change_version",
                schema: "care",
                table: "enrollment_primary_staff_change",
                columns: ChangeVersionColumns,
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_enrollment_confirmed_lookup",
                schema: "care",
                table: "enrollment",
                columns: ConfirmedLookupKeyColumns,
                principalSchema: "care",
                principalTable: "source_patient_lookup",
                principalColumns: LookupKeyColumns);

            // どの確かめから作った登録か（confirmed_lookup_id）は、作った後に書き換えない（docs/specs/care-enrollment.md 8.2）。関数のほかの行は EnrollmentIdentityBirthDate と同じ。
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION care.enrollment_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF OLD.status <> 'active' THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC003', MESSAGE = 'care.enrollment の終えた登録は書き換えられません';
                    END IF;
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.id IS DISTINCT FROM OLD.id
                       OR NEW.patient_key_system IS DISTINCT FROM OLD.patient_key_system OR NEW.patient_key_value IS DISTINCT FROM OLD.patient_key_value
                       OR NEW.program IS DISTINCT FROM OLD.program OR NEW.started_at IS DISTINCT FROM OLD.started_at OR NEW.started_by IS DISTINCT FROM OLD.started_by
                       OR NEW.identity_birth_date IS DISTINCT FROM OLD.identity_birth_date OR NEW.confirmed_lookup_id IS DISTINCT FROM OLD.confirmed_lookup_id THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC004', MESSAGE = 'care.enrollment の誰の登録か・始めた記録・本人の照らしの値・元にした確かめは書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);

            // 主担当の履歴は追記だけ（8.3）。権限（SELECT・INSERT だけ）に加えて、所有者の権限で動く経路の書き換え・削除もトリガーで拒む。
            // 関数の形は InitialCareSupport と同じ（SECURITY INVOKER、zero_app に EXECUTE を与えない、文言に値を入れない）。
            migrationBuilder.Sql("""
                CREATE FUNCTION care.enrollment_primary_staff_change_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    RAISE EXCEPTION USING ERRCODE = 'ZC007', MESSAGE = 'care.enrollment_primary_staff_change の主担当の履歴は書き換え・削除できません';
                END
                $$;
                """);
            migrationBuilder.Sql(
                "CREATE TRIGGER enrollment_primary_staff_change_guard BEFORE UPDATE OR DELETE ON care.enrollment_primary_staff_change " +
                "FOR EACH ROW EXECUTE FUNCTION care.enrollment_primary_staff_change_guard();");

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）と、追記だけの権限。
            migrationBuilder.EnableTenantIsolation("care", "enrollment_primary_staff_change");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON care.enrollment_primary_staff_change TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION care.enrollment_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF OLD.status <> 'active' THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC003', MESSAGE = 'care.enrollment の終えた登録は書き換えられません';
                    END IF;
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.id IS DISTINCT FROM OLD.id
                       OR NEW.patient_key_system IS DISTINCT FROM OLD.patient_key_system OR NEW.patient_key_value IS DISTINCT FROM OLD.patient_key_value
                       OR NEW.program IS DISTINCT FROM OLD.program OR NEW.started_at IS DISTINCT FROM OLD.started_at OR NEW.started_by IS DISTINCT FROM OLD.started_by
                       OR NEW.identity_birth_date IS DISTINCT FROM OLD.identity_birth_date THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC004', MESSAGE = 'care.enrollment の誰の登録か・始めた記録・本人の照らしの値は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("REVOKE ALL ON care.enrollment_primary_staff_change FROM zero_app;");

            migrationBuilder.DropForeignKey(
                name: "fk_enrollment_confirmed_lookup",
                schema: "care",
                table: "enrollment");

            migrationBuilder.DropTable(
                name: "enrollment_primary_staff_change",
                schema: "care");

            migrationBuilder.Sql("DROP FUNCTION care.enrollment_primary_staff_change_guard();");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_source_patient_lookup_key_and_staff",
                schema: "care",
                table: "source_patient_lookup");

            migrationBuilder.DropCheckConstraint(
                name: "ck_source_patient_lookup_counts",
                schema: "care",
                table: "source_patient_lookup");

            migrationBuilder.DropCheckConstraint(
                name: "ck_source_patient_lookup_counts_readable",
                schema: "care",
                table: "source_patient_lookup");

            migrationBuilder.DropIndex(
                name: "ix_enrollment_tenant_id_confirmed_lookup_id_patient_key_system",
                schema: "care",
                table: "enrollment");

            migrationBuilder.DropIndex(
                name: "ux_enrollment_confirmed_lookup",
                schema: "care",
                table: "enrollment");

            migrationBuilder.DropColumn(
                name: "same_birth_date_count",
                schema: "care",
                table: "source_patient_lookup");

            migrationBuilder.DropColumn(
                name: "same_kana_and_birth_date_count",
                schema: "care",
                table: "source_patient_lookup");

            migrationBuilder.DropColumn(
                name: "same_kana_count",
                schema: "care",
                table: "source_patient_lookup");

            migrationBuilder.DropColumn(
                name: "confirmed_lookup_id",
                schema: "care",
                table: "enrollment");
        }
    }
}
