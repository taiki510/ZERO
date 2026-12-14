using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Reception.Migrations
{
    /// <inheritdoc />
    public partial class EncounterInsurance : Migration
    {
        // 列の組（解析器 CA1861 に従い、配列を毎回作らない）
        private static readonly string[] ColsTenantIdIdPatientId = ["tenant_id", "id", "patient_id"];
        private static readonly string[] ColsTenantIdEncounterIdPatientId = ["tenant_id", "encounter_id", "patient_id"];
        private static readonly string[] ColsTenantIdRequestId = ["tenant_id", "request_id"];
        private static readonly string[] ColsTenantIdSelectionIdInsuranceId = ["tenant_id", "selection_id", "insurance_id"];
        private static readonly string[] ColsTenantIdSelectionIdPatientId = ["tenant_id", "selection_id", "patient_id"];

        /// <summary>受付の保険の選択と資格確認の3つの表（#530）。</summary>
        private static readonly string[] InsuranceTables = ["encounter_insurance_selection", "encounter_insurance_selection_member", "encounter_eligibility_check"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "encounter_eligibility_check",
                schema: "reception",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    method = table.Column<string>(type: "text", nullable: true),
                    insurance_id = table.Column<Guid>(type: "uuid", nullable: true),
                    target_kind = table.Column<string>(type: "text", nullable: false),
                    patient_verification_id = table.Column<Guid>(type: "uuid", nullable: true),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    checked_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_encounter_eligibility_check", x => x.id);
                    table.UniqueConstraint("ak_encounter_eligibility_check_tenant_id_encounter_id_sequence", x => new { x.tenant_id, x.encounter_id, x.sequence });
                    table.UniqueConstraint("ak_encounter_eligibility_check_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_encounter_eligibility_check_method", "method IN ('online_qualification','qualification_certificate','insurance_card','recipient_certificate','other')");
                    table.CheckConstraint("ck_encounter_eligibility_check_outcome", "outcome IN ('verified','not_verified')");
                    table.CheckConstraint("ck_encounter_eligibility_check_patient_verification", "outcome = 'verified' OR patient_verification_id IS NULL");
                    table.CheckConstraint("ck_encounter_eligibility_check_sequence", "sequence >= 1");
                    table.CheckConstraint("ck_encounter_eligibility_check_target_kind", "target_kind IN ('medical','public_expense')");
                    table.CheckConstraint("ck_encounter_eligibility_check_verified", "outcome = 'not_verified' OR (method IS NOT NULL AND insurance_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_encounter_eligibility_check_encounter_tenant_id_encounter_i",
                        columns: x => new { x.tenant_id, x.encounter_id, x.patient_id },
                        principalSchema: "reception",
                        principalTable: "encounter",
                        principalColumns: ColsTenantIdIdPatientId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "encounter_insurance_selection",
                schema: "reception",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    prev_sequence = table.Column<int>(type: "integer", nullable: true),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    selected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    selected_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_encounter_insurance_selection", x => x.id);
                    table.UniqueConstraint("ak_encounter_insurance_selection_tenant_id_encounter_id_sequen", x => new { x.tenant_id, x.encounter_id, x.sequence });
                    table.UniqueConstraint("ak_encounter_insurance_selection_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_encounter_insurance_selection_tenant_id_id_patient_id", x => new { x.tenant_id, x.id, x.patient_id });
                    table.CheckConstraint("ck_encounter_insurance_selection_first", "(sequence = 1) = (prev_sequence IS NULL)");
                    table.CheckConstraint("ck_encounter_insurance_selection_prev", "prev_sequence IS NULL OR prev_sequence = sequence - 1");
                    table.CheckConstraint("ck_encounter_insurance_selection_sequence", "sequence >= 1");
                    table.ForeignKey(
                        name: "fk_encounter_insurance_selection_encounter_tenant_id_encounter",
                        columns: x => new { x.tenant_id, x.encounter_id, x.patient_id },
                        principalSchema: "reception",
                        principalTable: "encounter",
                        principalColumns: ColsTenantIdIdPatientId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "encounter_insurance_selection_member",
                schema: "reception",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    selection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<short>(type: "smallint", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    insurance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    insurance_version_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_encounter_insurance_selection_member", x => new { x.tenant_id, x.selection_id, x.position });
                    table.CheckConstraint("ck_encounter_insurance_selection_member_kind", "kind IN ('medical','public_expense')");
                    table.CheckConstraint("ck_encounter_insurance_selection_member_position", "position BETWEEN 0 AND 4");
                    table.CheckConstraint("ck_encounter_insurance_selection_member_position_kind", "(position = 0) = (kind = 'medical')");
                    table.ForeignKey(
                        name: "fk_encounter_insurance_selection_member_encounter_insurance_se",
                        columns: x => new { x.tenant_id, x.selection_id, x.patient_id },
                        principalSchema: "reception",
                        principalTable: "encounter_insurance_selection",
                        principalColumns: ColsTenantIdIdPatientId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_encounter_eligibility_check_tenant_id_encounter_id_patient_",
                schema: "reception",
                table: "encounter_eligibility_check",
                columns: ColsTenantIdEncounterIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_encounter_eligibility_check_tenant_id_request_id",
                schema: "reception",
                table: "encounter_eligibility_check",
                columns: ColsTenantIdRequestId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_encounter_insurance_selection_tenant_id_encounter_id_patien",
                schema: "reception",
                table: "encounter_insurance_selection",
                columns: ColsTenantIdEncounterIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_encounter_insurance_selection_tenant_id_request_id",
                schema: "reception",
                table: "encounter_insurance_selection",
                columns: ColsTenantIdRequestId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_encounter_insurance_selection_member_tenant_id_selection_id",
                schema: "reception",
                table: "encounter_insurance_selection_member",
                columns: ColsTenantIdSelectionIdInsuranceId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_encounter_insurance_selection_member_tenant_id_selection_id1",
                schema: "reception",
                table: "encounter_insurance_selection_member",
                columns: ColsTenantIdSelectionIdPatientId);

            // 選択のつながり（前の選択は同じ受付の1つ前の番号。reception-insurance.md 5.1節）。prev_sequence が NULL 可なので EF の外部キーにしない。
            migrationBuilder.Sql("""
                ALTER TABLE reception.encounter_insurance_selection
                  ADD CONSTRAINT fk_encounter_insurance_selection_prev FOREIGN KEY (tenant_id, encounter_id, prev_sequence)
                  REFERENCES reception.encounter_insurance_selection (tenant_id, encounter_id, sequence) ON DELETE RESTRICT;
                """);

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
            foreach (var table in InsuranceTables)
            {
                migrationBuilder.EnableTenantIsolation("reception", table);
            }

            // 実行用の利用者の権限（5節の表）。3つとも追記だけ（SELECT と INSERT）。UPDATE・DELETE は与えない。
            foreach (var table in InsuranceTables)
            {
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON reception.{table} TO zero_app;");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE reception.encounter_insurance_selection DROP CONSTRAINT IF EXISTS fk_encounter_insurance_selection_prev;");

            migrationBuilder.DropTable(
                name: "encounter_eligibility_check",
                schema: "reception");

            migrationBuilder.DropTable(
                name: "encounter_insurance_selection_member",
                schema: "reception");

            migrationBuilder.DropTable(
                name: "encounter_insurance_selection",
                schema: "reception");
        }
    }
}
