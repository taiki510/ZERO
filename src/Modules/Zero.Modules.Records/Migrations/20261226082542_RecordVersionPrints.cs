using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Records.Migrations
{
    /// <summary>
    /// 記録の版を刷った事実（#550 の D、docs/specs/documents.md 7.4.4）。刷った版と目的（record_version_print）と、その版が引用した検査結果の報告ごとに、
    /// 刷ったときに生きていた結び付け（record_version_print_lab_link）。どちらも追記だけで、所有者でも書き換え・削除できない（SQLSTATE は ZR003）。
    /// 報告・結び付けは orders の行なので外部キーを張らず、書き出しの取り込みで確かめる。
    /// </summary>
    public partial class RecordVersionPrints : Migration
    {
        /// <summary>この移行で作る表。</summary>
        private static readonly string[] NewTables = ["record_version_print", "record_version_print_lab_link"];

        private static readonly string[] PrintedByColumns = ["tenant_id", "printed_by"];
        private static readonly string[] RecordColumns = ["tenant_id", "record_id", "patient_id"];
        private static readonly string[] VersionColumns = ["tenant_id", "version_id", "record_id"];
        private static readonly string[] ReportColumns = ["tenant_id", "patient_id", "lab_report_id"];
        private static readonly string[] PatientKey = ["tenant_id", "id", "patient_id"];
        private static readonly string[] VersionKey = ["tenant_id", "id", "record_id"];
        private static readonly string[] PrintColumns = ["tenant_id", "print_id", "patient_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "record_version_print",
                schema: "records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purpose = table.Column<string>(type: "text", nullable: false),
                    layout_version = table.Column<int>(type: "integer", nullable: false),
                    page_count = table.Column<int>(type: "integer", nullable: false),
                    printed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    printed_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_record_version_print", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_record_version_print_patient", x => new { x.tenant_id, x.id, x.patient_id });
                    table.CheckConstraint("ck_record_version_print_layout", "layout_version >= 1 AND page_count >= 1");
                    table.CheckConstraint("ck_record_version_print_purpose", "purpose IN ('disclosure_request', 'referral', 'other')");
                    table.ForeignKey(
                        name: "fk_record_version_print_record_patient",
                        columns: x => new { x.tenant_id, x.record_id, x.patient_id },
                        principalSchema: "records",
                        principalTable: "clinical_record",
                        principalColumns: PatientKey);
                    table.ForeignKey(
                        name: "fk_record_version_print_version",
                        columns: x => new { x.tenant_id, x.version_id, x.record_id },
                        principalSchema: "records",
                        principalTable: "record_version",
                        principalColumns: VersionKey);
                });

            migrationBuilder.CreateTable(
                name: "record_version_print_lab_link",
                schema: "records",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    print_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_link_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_record_version_print_lab_link", x => new { x.tenant_id, x.print_id, x.lab_report_id });
                    table.ForeignKey(
                        name: "fk_record_version_print_lab_link_print",
                        columns: x => new { x.tenant_id, x.print_id, x.patient_id },
                        principalSchema: "records",
                        principalTable: "record_version_print",
                        principalColumns: PatientKey);
                });

            migrationBuilder.CreateIndex(
                name: "ix_record_version_print_printed_by",
                schema: "records",
                table: "record_version_print",
                columns: PrintedByColumns);

            migrationBuilder.CreateIndex(
                name: "ix_record_version_print_tenant_id_record_id_patient_id",
                schema: "records",
                table: "record_version_print",
                columns: RecordColumns);

            migrationBuilder.CreateIndex(
                name: "ix_record_version_print_tenant_id_version_id_record_id",
                schema: "records",
                table: "record_version_print",
                columns: VersionColumns);

            migrationBuilder.CreateIndex(
                name: "ix_record_version_print_lab_link_report",
                schema: "records",
                table: "record_version_print_lab_link",
                columns: ReportColumns);

            migrationBuilder.CreateIndex(
                name: "ix_record_version_print_lab_link_tenant_id_print_id_patient_id",
                schema: "records",
                table: "record_version_print_lab_link",
                columns: PrintColumns);

            migrationBuilder.Sql("""
                CREATE FUNCTION records.record_version_print_append_only() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    RAISE EXCEPTION USING ERRCODE = 'ZR003', MESSAGE = '記録の版を印刷した記録は書き換え・削除できません';
                END
                $$;
                """);

            foreach (var table in NewTables)
            {
                migrationBuilder.Sql($"CREATE TRIGGER {table}_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON records.{table} FOR EACH STATEMENT EXECUTE FUNCTION records.record_version_print_append_only();");
                migrationBuilder.EnableTenantIsolation("records", table);
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON records.{table} TO zero_app;");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "record_version_print_lab_link",
                schema: "records");

            migrationBuilder.DropTable(
                name: "record_version_print",
                schema: "records");

            // 表と一緒にトリガーは消えるので、残る関数を消す。
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS records.record_version_print_append_only();");
        }
    }
}
