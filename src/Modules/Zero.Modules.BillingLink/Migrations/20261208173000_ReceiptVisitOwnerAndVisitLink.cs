using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.BillingLink.Migrations
{
    /// <inheritdoc />
    public partial class ReceiptVisitOwnerAndVisitLink : Migration
    {
        private static readonly string[] ColumnsTenantIdIdPatientIdNumber = ["tenant_id", "id", "patient_id", "external_patient_number"];

        private static readonly string[] ColumnsTenantIdAttemptId = ["tenant_id", "attempt_id"];

        private static readonly string[] ColumnsVisitDepartment = ["tenant_id", "external_patient_number", "service_date", "department_id"];

        private static readonly string[] ColumnsVisitLinkPatientLink = ["tenant_id", "patient_link_id", "patient_id", "external_patient_number"];

        private static readonly string[] ColumnsTenantIdSourceAttemptId = ["tenant_id", "source_attempt_id"];

        private static readonly string[] ColumnsTenantIdEncounterId = ["tenant_id", "encounter_id"];

        private static readonly string[] ColumnsTenantIdServiceDateRef = ["tenant_id", "service_date", "external_visit_ref"];

        private static readonly string[] ColumnsTenantIdKeyRevision = ["tenant_id", "key", "revision"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_attempt_result_cause_values",
                schema: "billing_link",
                table: "submission_attempt_result");

            migrationBuilder.DropCheckConstraint(
                name: "ck_attempt_result_mode_outcome",
                schema: "billing_link",
                table: "submission_attempt_result");

            migrationBuilder.DropCheckConstraint(
                name: "ck_attempt_result_outcome",
                schema: "billing_link",
                table: "submission_attempt_result");

            migrationBuilder.DropCheckConstraint(
                name: "ck_attempt_result_ref",
                schema: "billing_link",
                table: "submission_attempt_result");

            migrationBuilder.AddColumn<string[]>(
                name: "different_items",
                schema: "billing_link",
                table: "submission_attempt_result",
                type: "text[]",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "visit_link",
                schema: "billing_link",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_patient_number = table.Column<string>(type: "text", nullable: false),
                    service_date = table.Column<DateOnly>(type: "date", nullable: false),
                    receipt_department_code = table.Column<string>(type: "text", nullable: false),
                    external_visit_ref = table.Column<string>(type: "text", nullable: false),
                    owner = table.Column<string>(type: "text", nullable: false),
                    source_attempt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    linked_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_visit_link", x => x.id);
                    table.CheckConstraint("ck_visit_link_department", "receipt_department_code ~ '^[0-9A-Za-z]{1,10}$'");
                    table.CheckConstraint("ck_visit_link_owner", "owner IN ('zero','receipt_system')");
                    table.CheckConstraint("ck_visit_link_ref", "external_visit_ref ~ '^[0-9A-Za-z_-]{1,40}$'");
                    table.CheckConstraint("ck_visit_link_source_attempt", "(owner = 'zero') = (source_attempt_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_visit_link_patient_link_tenant_id_patient_link_id_patient_i",
                        columns: x => new { x.tenant_id, x.patient_link_id, x.patient_id, x.external_patient_number },
                        principalSchema: "billing_link",
                        principalTable: "patient_link",
                        principalColumns: ColumnsTenantIdIdPatientIdNumber,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_visit_link_submission_attempt_result_tenant_id_source_attem",
                        columns: x => new { x.tenant_id, x.source_attempt_id },
                        principalSchema: "billing_link",
                        principalTable: "submission_attempt_result",
                        principalColumns: ColumnsTenantIdAttemptId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_attempt_result_cause_values",
                schema: "billing_link",
                table: "submission_attempt_result",
                sql: "unknown_cause IS NULL OR unknown_cause IN ('timeout','duplicate_suspected','adapter_fault','malformed_response','transport','ambiguous_match','encounter_already_linked')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_attempt_result_different_items",
                schema: "billing_link",
                table: "submission_attempt_result",
                sql: "(outcome = 'found_different') = (different_items IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_attempt_result_different_items_values",
                schema: "billing_link",
                table: "submission_attempt_result",
                sql: "different_items IS NULL OR (cardinality(different_items) >= 1 AND array_position(different_items, NULL) IS NULL AND different_items <@ ARRAY['physician','department','visit_time']::text[])");

            migrationBuilder.AddCheckConstraint(
                name: "ck_attempt_result_mode_outcome",
                schema: "billing_link",
                table: "submission_attempt_result",
                sql: "(mode = 'send' AND outcome IN ('accepted','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown')) OR (mode = 'inquire' AND outcome IN ('found','found_different','not_found','unknown'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_attempt_result_outcome",
                schema: "billing_link",
                table: "submission_attempt_result",
                sql: "outcome IN ('accepted','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown','found','found_different','not_found')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_attempt_result_ref",
                schema: "billing_link",
                table: "submission_attempt_result",
                sql: "(outcome IN ('accepted','found','found_different')) = (external_visit_ref IS NOT NULL)");

            // 同じ患者番号・診療日・ZERO の診療科の来院の登録を一つにする索引（billing-link-m3.md 6.6 の最後の行）。PR #456 の不具合（付け替えの日に
            // 2つ目が通る）が既に起きた行があると作れないので、先に数え、あれば件数と「手で直す」旨だけを出して止める（値は出さない）。
            // 送信の行は確定版なので、移行で消したり書き換えたりしない（今あるのは開発・試験の架空のデータだけ。開発の DB は作り直すか手で直す）。
            migrationBuilder.Sql("""
                DO $$
                DECLARE duplicated bigint;
                BEGIN
                    SELECT count(*) INTO duplicated FROM (
                        SELECT 1 FROM billing_link.submission
                        WHERE kind = 'visit_registration' AND generation = 1 AND department_id IS NOT NULL
                        GROUP BY tenant_id, external_patient_number, service_date, department_id HAVING count(*) > 1) d;
                    IF duplicated > 0 THEN
                        RAISE EXCEPTION USING MESSAGE = format('同じ患者・日・ZERO の診療科の来院の登録の送信が %s 組あります。手で直してから移行し直してください（billing-link-m3.md 6.6）', duplicated);
                    END IF;
                END
                $$;
                """);

            migrationBuilder.CreateIndex(
                name: "ux_submission_visit_department",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsVisitDepartment,
                unique: true,
                filter: "kind = 'visit_registration' AND generation = 1 AND department_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_visit_link_tenant_id_patient_link_id_patient_id_external_pa",
                schema: "billing_link",
                table: "visit_link",
                columns: ColumnsVisitLinkPatientLink);

            migrationBuilder.CreateIndex(
                name: "ix_visit_link_tenant_id_source_attempt_id",
                schema: "billing_link",
                table: "visit_link",
                columns: ColumnsTenantIdSourceAttemptId);

            migrationBuilder.CreateIndex(
                name: "ux_visit_link_encounter",
                schema: "billing_link",
                table: "visit_link",
                columns: ColumnsTenantIdEncounterId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_visit_link_receipt_visit",
                schema: "billing_link",
                table: "visit_link",
                columns: ColumnsTenantIdServiceDateRef,
                unique: true);

            // 会計連携の設定の変更の記録（billing-link-m3.md 4.3。ADR-0014 の安全設定）。追記だけで、キーごとに最も新しい revision がいまの値。
            migrationBuilder.CreateTable(
                name: "setting_change",
                schema: "billing_link",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "text", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    old_value = table.Column<string>(type: "text", nullable: true),
                    value = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_setting_change", x => x.id);
                    table.CheckConstraint("ck_setting_change_key", "key ~ '^billing_link\\.[a-z0-9_.]{1,100}$'");
                    table.CheckConstraint("ck_setting_change_reason", "char_length(btrim(reason)) BETWEEN 1 AND 500");
                    table.CheckConstraint("ck_setting_change_revision", "revision >= 1");
                });

            migrationBuilder.CreateIndex(
                name: "ux_setting_change_key_revision",
                schema: "billing_link",
                table: "setting_change",
                columns: ColumnsTenantIdKeyRevision,
                unique: true);

            migrationBuilder.EnableTenantIsolation("billing_link", "setting_change");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON billing_link.setting_change TO zero_app;");

            // 結び付けの時刻は DB の時刻（visit-flow.md 5節）。行はアプリが SQL で足し、時刻を入れない。
            migrationBuilder.Sql("ALTER TABLE billing_link.visit_link ALTER COLUMN linked_at SET DEFAULT now();");

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
            migrationBuilder.EnableTenantIsolation("billing_link", "visit_link");

            // 実行用の利用者の権限（billing-link-m3.md 4.1 の表）。結び付けは追記だけ（SELECT・INSERT）。外す・付け替える操作は M3 では作らない。
            // 外部キーの参照先（patient_link、submission_attempt_result）は追記だけの表で、6.4.1 のロックの順の理由づけはそれを前提にする（PR #459 のコードの推奨2）。
            migrationBuilder.Sql("GRANT SELECT, INSERT ON billing_link.visit_link TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "visit_link",
                schema: "billing_link");

            migrationBuilder.DropTable(
                name: "setting_change",
                schema: "billing_link");

            migrationBuilder.DropCheckConstraint(
                name: "ck_attempt_result_cause_values",
                schema: "billing_link",
                table: "submission_attempt_result");

            migrationBuilder.DropCheckConstraint(
                name: "ck_attempt_result_different_items",
                schema: "billing_link",
                table: "submission_attempt_result");

            migrationBuilder.DropCheckConstraint(
                name: "ck_attempt_result_different_items_values",
                schema: "billing_link",
                table: "submission_attempt_result");

            migrationBuilder.DropCheckConstraint(
                name: "ck_attempt_result_mode_outcome",
                schema: "billing_link",
                table: "submission_attempt_result");

            migrationBuilder.DropCheckConstraint(
                name: "ck_attempt_result_outcome",
                schema: "billing_link",
                table: "submission_attempt_result");

            migrationBuilder.DropCheckConstraint(
                name: "ck_attempt_result_ref",
                schema: "billing_link",
                table: "submission_attempt_result");

            migrationBuilder.DropIndex(
                name: "ux_submission_visit_department",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropColumn(
                name: "different_items",
                schema: "billing_link",
                table: "submission_attempt_result");

            migrationBuilder.AddCheckConstraint(
                name: "ck_attempt_result_cause_values",
                schema: "billing_link",
                table: "submission_attempt_result",
                sql: "unknown_cause IS NULL OR unknown_cause IN ('timeout','duplicate_suspected','adapter_fault','malformed_response','transport')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_attempt_result_mode_outcome",
                schema: "billing_link",
                table: "submission_attempt_result",
                sql: "(mode = 'send' AND outcome IN ('accepted','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown')) OR (mode = 'inquire' AND outcome IN ('found','not_found','unknown'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_attempt_result_outcome",
                schema: "billing_link",
                table: "submission_attempt_result",
                sql: "outcome IN ('accepted','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown','found','not_found')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_attempt_result_ref",
                schema: "billing_link",
                table: "submission_attempt_result",
                sql: "(outcome IN ('accepted','found')) = (external_visit_ref IS NOT NULL)");
        }
    }
}
