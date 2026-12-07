using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.CareSupport.Migrations
{
    /// <inheritdoc />
    public partial class SourcePatientLookup : Migration
    {
        // 列の組（解析器 CA1861 に従い、配列を毎回作らない）
        private static readonly string[] KeyAndTimeColumns = ["tenant_id", "patient_key_system", "patient_key_value", "looked_up_at"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "source_patient_lookup",
                schema: "care",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_key_system = table.Column<string>(type: "text", nullable: false),
                    patient_key_value = table.Column<string>(type: "text", nullable: false),
                    looked_up_by = table.Column<Guid>(type: "uuid", nullable: false),
                    looked_up_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    result = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_source_patient_lookup", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_source_patient_lookup_patient_key", "char_length(patient_key_system) BETWEEN 1 AND 200 AND patient_key_value ~ '^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$'");
                    table.CheckConstraint("ck_source_patient_lookup_result", "result IN ('readable','not_found','ambiguous','inactive','deceased','key_system_mismatch','malformed','source_unavailable','not_configured')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_source_patient_lookup_tenant_id_patient_key_system_patient_",
                schema: "care",
                table: "source_patient_lookup",
                columns: KeyAndTimeColumns);

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）と、追記だけの権限（fhir-read-api.md 9節。zero_app は SELECT・INSERT だけ）。
            migrationBuilder.EnableTenantIsolation("care", "source_patient_lookup");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON care.source_patient_lookup TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("REVOKE ALL ON care.source_patient_lookup FROM zero_app;");
            migrationBuilder.DropTable(
                name: "source_patient_lookup",
                schema: "care");
        }
    }
}
