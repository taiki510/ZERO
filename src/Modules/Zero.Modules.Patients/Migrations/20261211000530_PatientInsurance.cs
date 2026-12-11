using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Patients.Migrations
{
    /// <inheritdoc />
    public partial class PatientInsurance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "insurance",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_insurance", x => x.id);
                    table.UniqueConstraint("ak_insurance_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_insurance_tenant_id_id_patient_id", x => new { x.tenant_id, x.id, x.patient_id });
                    table.UniqueConstraint("ak_insurance_tenant_id_id_patient_id_kind", x => new { x.tenant_id, x.id, x.patient_id, x.kind });
                    table.UniqueConstraint("ak_insurance_tenant_id_request_id", x => new { x.tenant_id, x.request_id });
                    table.CheckConstraint("ck_insurance_kind", "kind IN ('medical','public_expense')");
                    table.ForeignKey(
                        name: "fk_insurance_patient_tenant_id_patient_id",
                        columns: x => new { x.tenant_id, x.patient_id },
                        principalSchema: "patients",
                        principalTable: "patient",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "insurance_verification",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    insurance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    verified_on = table.Column<DateOnly>(type: "date", nullable: false),
                    method = table.Column<string>(type: "text", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_insurance_verification", x => x.id);
                    table.UniqueConstraint("ak_insurance_verification_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_insurance_verification_tenant_id_request_id", x => new { x.tenant_id, x.request_id });
                    table.CheckConstraint("ck_insurance_verification_method", "method IN ('online_qualification','qualification_certificate','insurance_card','recipient_certificate','other')");
                    table.ForeignKey(
                        name: "fk_insurance_verification_insurance_tenant_id_insurance_id_pat",
                        columns: x => new { x.tenant_id, x.insurance_id, x.patient_id },
                        principalSchema: "patients",
                        principalTable: "insurance",
                        principalColumns: ColumnsTenantIdIdPatientId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "insurance_version",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    insurance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    change_kind = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    prev_version = table.Column<int>(type: "integer", nullable: true),
                    prev_status = table.Column<string>(type: "text", nullable: true),
                    insurer_number = table.Column<string>(type: "text", nullable: true),
                    insured_symbol = table.Column<string>(type: "text", nullable: true),
                    insured_number = table.Column<string>(type: "text", nullable: true),
                    insured_branch = table.Column<string>(type: "text", nullable: true),
                    insured_relationship = table.Column<string>(type: "text", nullable: true),
                    payer_number = table.Column<string>(type: "text", nullable: true),
                    recipient_number = table.Column<string>(type: "text", nullable: true),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: true),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_insurance_version", x => x.id);
                    table.UniqueConstraint("ak_insurance_version_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_insurance_version_tenant_id_id_patient_id_change_kind", x => new { x.tenant_id, x.id, x.patient_id, x.change_kind });
                    table.UniqueConstraint("ak_insurance_version_tenant_id_insurance_id_version", x => new { x.tenant_id, x.insurance_id, x.version });
                    table.UniqueConstraint("ak_insurance_version_tenant_id_insurance_id_version_status", x => new { x.tenant_id, x.insurance_id, x.version, x.status });
                    table.CheckConstraint("ck_insurance_version_change_kind", "change_kind IN ('created','updated','retracted')");
                    table.CheckConstraint("ck_insurance_version_first", "(version = 1) = (prev_version IS NULL)");
                    table.CheckConstraint("ck_insurance_version_insured_branch", "insured_branch IS NULL OR insured_branch ~ '^[0-9]{2}$'");
                    table.CheckConstraint("ck_insurance_version_insured_number", "insured_number IS NULL OR (char_length(btrim(insured_number)) >= 1 AND char_length(insured_number) <= 40)");
                    table.CheckConstraint("ck_insurance_version_insured_relationship", "insured_relationship IS NULL OR insured_relationship IN ('insured','dependent')");
                    table.CheckConstraint("ck_insurance_version_insured_symbol", "insured_symbol IS NULL OR (char_length(btrim(insured_symbol)) >= 1 AND char_length(insured_symbol) <= 40)");
                    table.CheckConstraint("ck_insurance_version_insurer_number", "insurer_number IS NULL OR insurer_number ~ '^([0-9]{6}|[0-9]{8})$'");
                    table.CheckConstraint("ck_insurance_version_kind", "kind IN ('medical','public_expense')");
                    table.CheckConstraint("ck_insurance_version_medical_columns", "kind <> 'medical' OR (insurer_number IS NOT NULL AND insured_number IS NOT NULL AND insured_relationship IS NOT NULL AND payer_number IS NULL AND recipient_number IS NULL)");
                    table.CheckConstraint("ck_insurance_version_payer_number", "payer_number IS NULL OR payer_number ~ '^[0-9]{8}$'");
                    table.CheckConstraint("ck_insurance_version_period", "valid_from IS NULL OR valid_to IS NULL OR valid_from <= valid_to");
                    table.CheckConstraint("ck_insurance_version_prev_next", "prev_version IS NULL OR prev_version = version - 1");
                    table.CheckConstraint("ck_insurance_version_prev_status", "(prev_version IS NULL) = (prev_status IS NULL)");
                    table.CheckConstraint("ck_insurance_version_public_expense_columns", "kind <> 'public_expense' OR (payer_number IS NOT NULL AND insurer_number IS NULL AND insured_symbol IS NULL AND insured_number IS NULL AND insured_branch IS NULL AND insured_relationship IS NULL)");
                    table.CheckConstraint("ck_insurance_version_reason_created", "change_kind <> 'created' OR reason IS NULL");
                    table.CheckConstraint("ck_insurance_version_reason_retracted", "change_kind <> 'retracted' OR reason IS NOT NULL");
                    table.CheckConstraint("ck_insurance_version_reason_text", "reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 500");
                    table.CheckConstraint("ck_insurance_version_recipient_number", "recipient_number IS NULL OR recipient_number ~ '^[0-9]{7}$'");
                    table.CheckConstraint("ck_insurance_version_status", "status IN ('active','retracted')");
                    table.CheckConstraint("ck_insurance_version_transition", "(change_kind, status, coalesce(prev_status, 'none')) IN (('created','active','none'), ('updated','active','active'), ('retracted','retracted','active'))");
                    table.CheckConstraint("ck_insurance_version_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_insurance_version_insurance_tenant_id_insurance_id_patient_",
                        columns: x => new { x.tenant_id, x.insurance_id, x.patient_id, x.kind },
                        principalSchema: "patients",
                        principalTable: "insurance",
                        principalColumns: ColumnsTenantIdIdPatientIdKind,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_insurance_version_insurance_version_tenant_id_insurance_id_",
                        columns: x => new { x.tenant_id, x.insurance_id, x.prev_version, x.prev_status },
                        principalSchema: "patients",
                        principalTable: "insurance_version",
                        principalColumns: ColumnsTenantIdInsuranceIdVersionStatus,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "insurance_review_acknowledgement",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    insurance_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    change_kind = table.Column<string>(type: "text", nullable: false),
                    acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    acknowledged_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_insurance_review_acknowledgement", x => x.id);
                    table.UniqueConstraint("ak_insurance_review_acknowledgement_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_insurance_review_acknowledgement_tenant_id_insurance_versio", x => new { x.tenant_id, x.insurance_version_id });
                    table.CheckConstraint("ck_insurance_review_acknowledgement_change_kind", "change_kind IN ('updated','retracted')");
                    table.ForeignKey(
                        name: "fk_insurance_review_acknowledgement_insurance_version_tenant_i",
                        columns: x => new { x.tenant_id, x.insurance_version_id, x.patient_id, x.change_kind },
                        principalSchema: "patients",
                        principalTable: "insurance_version",
                        principalColumns: ColumnsTenantIdIdPatientIdChangeKind,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_insurance_tenant_id_patient_id",
                schema: "patients",
                table: "insurance",
                columns: ColumnsTenantIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_insurance_review_acknowledgement_tenant_id_insurance_versio",
                schema: "patients",
                table: "insurance_review_acknowledgement",
                columns: ColumnsTenantIdInsuranceVersionIdPatientIdChangeKind);

            migrationBuilder.CreateIndex(
                name: "ix_insurance_verification_latest",
                schema: "patients",
                table: "insurance_verification",
                columns: ColumnsTenantIdInsuranceIdVerifiedOnRecordedAt,
                descending: LatestDescending);

            migrationBuilder.CreateIndex(
                name: "ix_insurance_verification_tenant_id_insurance_id_patient_id",
                schema: "patients",
                table: "insurance_verification",
                columns: ColumnsTenantIdInsuranceIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_insurance_version_tenant_id_insurance_id_patient_id_kind",
                schema: "patients",
                table: "insurance_version",
                columns: ColumnsTenantIdInsuranceIdPatientIdKind);

            migrationBuilder.CreateIndex(
                name: "ix_insurance_version_tenant_id_insurance_id_prev_version_prev_",
                schema: "patients",
                table: "insurance_version",
                columns: ColumnsTenantIdInsuranceIdPrevVersionPrevStatus);

            migrationBuilder.CreateIndex(
                name: "ix_insurance_version_tenant_id_patient_id",
                schema: "patients",
                table: "insurance_version",
                columns: ColumnsTenantIdPatientId);

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）と、実行用の利用者の権限（docs/specs/insurance.md 4節の表）。
            // 4表とも追記だけ（性格「確定版・保存期間あり」）。zero_app には SELECT と INSERT だけを与える（UPDATE・DELETE・TRUNCATE を与えない）。
            foreach (var table in InsuranceTables)
            {
                migrationBuilder.EnableTenantIsolation("patients", table);
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON patients.{table} TO zero_app;");
            }
        }

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdIdPatientId = ["tenant_id", "id", "patient_id"];

        private static readonly string[] ColumnsTenantIdIdPatientIdChangeKind = ["tenant_id", "id", "patient_id", "change_kind"];

        private static readonly string[] ColumnsTenantIdIdPatientIdKind = ["tenant_id", "id", "patient_id", "kind"];

        private static readonly string[] ColumnsTenantIdInsuranceIdPatientId = ["tenant_id", "insurance_id", "patient_id"];

        private static readonly string[] ColumnsTenantIdInsuranceIdPatientIdKind = ["tenant_id", "insurance_id", "patient_id", "kind"];

        private static readonly string[] ColumnsTenantIdInsuranceIdPrevVersionPrevStatus = ["tenant_id", "insurance_id", "prev_version", "prev_status"];

        private static readonly string[] ColumnsTenantIdInsuranceIdVerifiedOnRecordedAt = ["tenant_id", "insurance_id", "verified_on", "recorded_at"];

        private static readonly string[] ColumnsTenantIdInsuranceIdVersionStatus = ["tenant_id", "insurance_id", "version", "status"];

        private static readonly string[] ColumnsTenantIdInsuranceVersionIdPatientIdChangeKind = ["tenant_id", "insurance_version_id", "patient_id", "change_kind"];

        private static readonly string[] ColumnsTenantIdPatientId = ["tenant_id", "patient_id"];

        private static readonly bool[] LatestDescending = [false, false, true, true];

        /// <summary>この移行で足す表（DatabasePrivilegeRules・DatabasePrivilegeManifest と同じ一覧）。</summary>
        private static readonly string[] InsuranceTables = ["insurance", "insurance_version", "insurance_verification", "insurance_review_acknowledgement"];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "insurance_review_acknowledgement",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "insurance_verification",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "insurance_version",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "insurance",
                schema: "patients");
        }
    }
}
