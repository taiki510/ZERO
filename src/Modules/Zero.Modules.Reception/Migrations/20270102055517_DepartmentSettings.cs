using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Reception.Migrations
{
    /// <inheritdoc />
    public partial class DepartmentSettings : Migration
    {
        private static readonly string[] DepartmentKeyColumns = ["tenant_id", "id"];

        private static readonly string[] RevisionColumns = ["tenant_id", "department_id", "revision"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "revision",
                schema: "reception",
                table: "department",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "department_change",
                schema: "reception",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    previous_name = table.Column<string>(type: "text", nullable: true),
                    display_order = table.Column<int>(type: "integer", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_department_change", x => x.id);
                    table.CheckConstraint("ck_department_change_kind", "kind IN ('created','updated')");
                    table.CheckConstraint("ck_department_change_name", "char_length(name) BETWEEN 1 AND 40");
                    table.CheckConstraint("ck_department_change_previous_name", "previous_name IS NULL OR char_length(previous_name) BETWEEN 1 AND 40");
                    table.CheckConstraint("ck_department_change_revision", "revision >= 1");
                    table.ForeignKey(
                        name: "fk_department_change_department_tenant_id_department_id",
                        columns: x => new { x.tenant_id, x.department_id },
                        principalSchema: "reception",
                        principalTable: "department",
                        principalColumns: DepartmentKeyColumns,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_department_revision",
                schema: "reception",
                table: "department",
                sql: "revision >= 1");

            migrationBuilder.CreateIndex(
                name: "ix_department_change_tenant_id_department_id_revision",
                schema: "reception",
                table: "department_change",
                columns: RevisionColumns,
                unique: true);

            // 診療科の変更の記録（#1635）：医療機関ごとの分離（tenant-isolation.md 4.2節）と、実行用の利用者の権限（追記だけ。SELECT と INSERT）。
            migrationBuilder.EnableTenantIsolation("reception", "department_change");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON reception.department_change TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "department_change",
                schema: "reception");

            migrationBuilder.DropCheckConstraint(
                name: "ck_department_revision",
                schema: "reception",
                table: "department");

            migrationBuilder.DropColumn(
                name: "revision",
                schema: "reception",
                table: "department");
        }
    }
}
