using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.BillingLink.Migrations
{
    /// <inheritdoc />
    public partial class InitialBillingLink : Migration
    {
        private static readonly string[] ColumnsTenantIdAttemptIdMode = ["tenant_id", "attempt_id", "mode"];

        private static readonly string[] ColumnsTenantIdEncounterIdGeneration = ["tenant_id", "encounter_id", "generation"];

        private static readonly string[] ColumnsTenantIdEncounterIdIdempotencyKey = ["tenant_id", "encounter_id", "idempotency_key"];

        private static readonly string[] ColumnsTenantIdEncounterIdKindGeneration = ["tenant_id", "encounter_id", "kind", "generation"];

        private static readonly string[] ColumnsTenantIdExternalPatientNumber = ["tenant_id", "external_patient_number"];

        private static readonly string[] ColumnsTenantIdExternalPatientNumberServiceDateDepartmentCode = ["tenant_id", "external_patient_number", "service_date", "department_code"];

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdIdMode = ["tenant_id", "id", "mode"];

        private static readonly string[] ColumnsTenantIdIdPatientIdExternalPatientNumber = ["tenant_id", "id", "patient_id", "external_patient_number"];

        private static readonly string[] ColumnsTenantIdLinkIdPatientIdExternalPatientNumber = ["tenant_id", "link_id", "patient_id", "external_patient_number"];

        private static readonly string[] ColumnsTenantIdPatientIdServiceDateDepartmentCode = ["tenant_id", "patient_id", "service_date", "department_code"];

        private static readonly string[] ColumnsTenantIdPatientLinkIdPatientIdExternalPatientNumber = ["tenant_id", "patient_link_id", "patient_id", "external_patient_number"];

        private static readonly string[] ColumnsTenantIdRequestedByIdempotencyKey = ["tenant_id", "requested_by", "idempotency_key"];

        private static readonly string[] ColumnsTenantIdSubmissionIdAttemptKey = ["tenant_id", "submission_id", "attempt_key"];

        private static readonly string[] ColumnsTenantIdSubmissionIdAttemptNumber = ["tenant_id", "submission_id", "attempt_number"];

        private static readonly bool[] DescendingFFT = [false, false, true];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "billing_link");

            migrationBuilder.CreateTable(
                name: "patient_link",
                schema: "billing_link",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_patient_number = table.Column<string>(type: "text", nullable: false),
                    linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    linked_by = table.Column<Guid>(type: "uuid", nullable: false),
                    verification = table.Column<string>(type: "text", nullable: false),
                    replaces_link_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patient_link", x => x.id);
                    table.UniqueConstraint("ak_patient_link_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_patient_link_tenant_id_id_patient_id_external_patient_number", x => new { x.tenant_id, x.id, x.patient_id, x.external_patient_number });
                    table.CheckConstraint("ck_patient_link_number", "external_patient_number ~ '^[0-9A-Za-z]{1,20}$'");
                    table.CheckConstraint("ck_patient_link_replaces", "replaces_link_id IS NULL AND reason IS NULL");
                    table.CheckConstraint("ck_patient_link_verification", "verification IN ('not_verified','matched')");
                });

            migrationBuilder.CreateTable(
                name: "patient_link_current",
                schema: "billing_link",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_patient_number = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patient_link_current", x => new { x.tenant_id, x.patient_id });
                    table.CheckConstraint("ck_patient_link_current_number", "external_patient_number ~ '^[0-9A-Za-z]{1,20}$'");
                    table.ForeignKey(
                        name: "fk_patient_link_current_patient_link_tenant_id_link_id_patient",
                        columns: x => new { x.tenant_id, x.link_id, x.patient_id, x.external_patient_number },
                        principalSchema: "billing_link",
                        principalTable: "patient_link",
                        principalColumns: ColumnsTenantIdIdPatientIdExternalPatientNumber,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "submission",
                schema: "billing_link",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    generation = table.Column<int>(type: "integer", nullable: false),
                    idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_patient_number = table.Column<string>(type: "text", nullable: false),
                    service_date = table.Column<DateOnly>(type: "date", nullable: false),
                    department_code = table.Column<string>(type: "text", nullable: false),
                    attending_physician = table.Column<Guid>(type: "uuid", nullable: false),
                    physician_code = table.Column<string>(type: "text", nullable: true),
                    visit_kind = table.Column<string>(type: "text", nullable: false),
                    finalized_record_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_submission", x => x.id);
                    table.UniqueConstraint("ak_submission_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_submission_department", "department_code ~ '^[0-9A-Za-z]{1,10}$'");
                    table.CheckConstraint("ck_submission_finalized_record_count", "finalized_record_count >= 1");
                    table.CheckConstraint("ck_submission_generation", "generation >= 1");
                    table.CheckConstraint("ck_submission_kind", "kind IN ('visit_registration')");
                    table.CheckConstraint("ck_submission_number", "external_patient_number ~ '^[0-9A-Za-z]{1,20}$'");
                    table.CheckConstraint("ck_submission_physician_code", "physician_code IS NULL");
                    table.CheckConstraint("ck_submission_visit_kind", "visit_kind IN ('first','return')");
                    table.ForeignKey(
                        name: "fk_submission_patient_link_tenant_id_patient_link_id_patient_i",
                        columns: x => new { x.tenant_id, x.patient_link_id, x.patient_id, x.external_patient_number },
                        principalSchema: "billing_link",
                        principalTable: "patient_link",
                        principalColumns: ColumnsTenantIdIdPatientIdExternalPatientNumber,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "submission_attempt",
                schema: "billing_link",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    submission_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_number = table.Column<int>(type: "integer", nullable: false),
                    mode = table.Column<string>(type: "text", nullable: false),
                    attempt_key = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_submission_attempt", x => x.id);
                    table.UniqueConstraint("ak_submission_attempt_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_submission_attempt_tenant_id_id_mode", x => new { x.tenant_id, x.id, x.mode });
                    table.CheckConstraint("ck_submission_attempt_mode", "mode IN ('send','inquire')");
                    table.CheckConstraint("ck_submission_attempt_number", "attempt_number >= 1");
                    table.ForeignKey(
                        name: "fk_submission_attempt_submission_tenant_id_submission_id",
                        columns: x => new { x.tenant_id, x.submission_id },
                        principalSchema: "billing_link",
                        principalTable: "submission",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "submission_attempt_result",
                schema: "billing_link",
                columns: table => new
                {
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mode = table.Column<string>(type: "text", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    external_visit_ref = table.Column<string>(type: "text", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true),
                    unknown_cause = table.Column<string>(type: "text", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_submission_attempt_result", x => new { x.tenant_id, x.attempt_id });
                    table.CheckConstraint("ck_attempt_result_cause", "(outcome = 'unknown') = (unknown_cause IS NOT NULL)");
                    table.CheckConstraint("ck_attempt_result_cause_values", "unknown_cause IS NULL OR unknown_cause IN ('timeout','duplicate_suspected','adapter_fault','malformed_response','transport')");
                    table.CheckConstraint("ck_attempt_result_error_code", "error_code IS NULL OR (outcome IN ('rejected','auth_failure','other_terminal_in_use','unknown') AND error_code ~ '^[0-9A-Za-z_-]{1,20}$')");
                    table.CheckConstraint("ck_attempt_result_mode_outcome", "(mode = 'send' AND outcome IN ('accepted','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown')) OR (mode = 'inquire' AND outcome IN ('found','not_found','unknown'))");
                    table.CheckConstraint("ck_attempt_result_outcome", "outcome IN ('accepted','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown','found','not_found')");
                    table.CheckConstraint("ck_attempt_result_ref", "(outcome IN ('accepted','found')) = (external_visit_ref IS NOT NULL)");
                    table.CheckConstraint("ck_attempt_result_ref_shape", "external_visit_ref IS NULL OR external_visit_ref ~ '^[0-9A-Za-z_-]{1,40}$'");
                    table.ForeignKey(
                        name: "fk_submission_attempt_result_submission_attempt_tenant_id_atte",
                        columns: x => new { x.tenant_id, x.attempt_id, x.mode },
                        principalSchema: "billing_link",
                        principalTable: "submission_attempt",
                        principalColumns: ColumnsTenantIdIdMode,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_patient_link_current_tenant_id_link_id_patient_id_external_",
                schema: "billing_link",
                table: "patient_link_current",
                columns: ColumnsTenantIdLinkIdPatientIdExternalPatientNumber);

            migrationBuilder.CreateIndex(
                name: "ux_patient_link_current_number",
                schema: "billing_link",
                table: "patient_link_current",
                columns: ColumnsTenantIdExternalPatientNumber,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_submission_encounter_generation",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsTenantIdEncounterIdGeneration,
                descending: DescendingFFT);

            migrationBuilder.CreateIndex(
                name: "ix_submission_patient_day_department",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsTenantIdPatientIdServiceDateDepartmentCode);

            migrationBuilder.CreateIndex(
                name: "ix_submission_tenant_id_patient_link_id_patient_id_external_pa",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsTenantIdPatientLinkIdPatientIdExternalPatientNumber);

            migrationBuilder.CreateIndex(
                name: "ux_submission_encounter_idempotency_key",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsTenantIdEncounterIdIdempotencyKey,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_submission_encounter_kind_generation",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsTenantIdEncounterIdKindGeneration,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_submission_requested_by_idempotency_key",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsTenantIdRequestedByIdempotencyKey,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_submission_visit_key",
                schema: "billing_link",
                table: "submission",
                columns: ColumnsTenantIdExternalPatientNumberServiceDateDepartmentCode,
                unique: true,
                filter: "kind = 'visit_registration' AND generation = 1");

            migrationBuilder.CreateIndex(
                name: "ux_submission_attempt_key",
                schema: "billing_link",
                table: "submission_attempt",
                columns: ColumnsTenantIdSubmissionIdAttemptKey,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_submission_attempt_number",
                schema: "billing_link",
                table: "submission_attempt",
                columns: ColumnsTenantIdSubmissionIdAttemptNumber,
                unique: true,
                descending: DescendingFFT);

            migrationBuilder.CreateIndex(
                name: "ix_submission_attempt_result_tenant_id_attempt_id_mode",
                schema: "billing_link",
                table: "submission_attempt_result",
                columns: ColumnsTenantIdAttemptIdMode);
            // 時刻の既定値は DB の時刻（visit-flow.md 5節）。試行の開始は文の実行の時刻 clock_timestamp()（トランザクションの開始の now() だと、
            // 受付の行のロックの待ちが上限の勘定から漏れる。billing-link.md 3.4・12節）。行はアプリが SQL で足し、時刻を入れない。
            migrationBuilder.Sql("ALTER TABLE billing_link.patient_link ALTER COLUMN linked_at SET DEFAULT now();");
            migrationBuilder.Sql("ALTER TABLE billing_link.submission ALTER COLUMN requested_at SET DEFAULT now();");
            migrationBuilder.Sql("ALTER TABLE billing_link.submission_attempt ALTER COLUMN started_at SET DEFAULT clock_timestamp();");
            migrationBuilder.Sql("ALTER TABLE billing_link.submission_attempt_result ALTER COLUMN finished_at SET DEFAULT now();");

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
            foreach (var table in Tables)
            {
                migrationBuilder.EnableTenantIsolation("billing_link", table);
            }

            // 実行用の利用者の権限（visit-flow.md 5.3節の表）。5つの表とも SELECT と INSERT だけ（追記だけの台帳。REQ-501 の4）。
            // 表単位で与え、列単位の付与はしない。UPDATE・DELETE・TRUNCATE は与えない（いまの対応の付け替えは M3 で UPDATE を足す）。
            migrationBuilder.Sql("GRANT USAGE ON SCHEMA billing_link TO zero_app;");
            foreach (var table in Tables)
            {
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON billing_link.{table} TO zero_app;");
            }
        }

        /// <summary>このモジュールのすべての表（医療機関で分け、追記だけ。BillingLinkModule.AppendOnlyTables と同じ表）。</summary>
        private static readonly string[] Tables = ["patient_link", "patient_link_current", "submission", "submission_attempt", "submission_attempt_result"];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "patient_link_current",
                schema: "billing_link");

            migrationBuilder.DropTable(
                name: "submission_attempt_result",
                schema: "billing_link");

            migrationBuilder.DropTable(
                name: "submission_attempt",
                schema: "billing_link");

            migrationBuilder.DropTable(
                name: "submission",
                schema: "billing_link");

            migrationBuilder.DropTable(
                name: "patient_link",
                schema: "billing_link");
        }
    }
}
