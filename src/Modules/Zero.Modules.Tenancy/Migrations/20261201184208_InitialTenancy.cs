using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Tenancy.Migrations
{
    /// <inheritdoc />
    public partial class InitialTenancy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "tenancy");

            migrationBuilder.CreateTable(
                name: "tenant",
                schema: "tenancy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    display_name = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tenant", x => x.id);
                    table.CheckConstraint("ck_tenant_code_format", "code ~ '^[a-z0-9][a-z0-9-]{2,31}$'");
                    table.CheckConstraint("ck_tenant_display_name_not_blank", "btrim(display_name) <> ''");
                    table.CheckConstraint("ck_tenant_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_tenant_status", "status IN ('active', 'inactive')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_tenant_code",
                schema: "tenancy",
                table: "tenant",
                column: "code",
                unique: true);

            // 実行用の受け皿 zero_app には読み取りだけを与える（ADR-0013）。医療機関の作成・無効化は所有者の接続で行う。
            // tenancy.tenant は医療機関の台帳そのもので、行単位のセキュリティをかけない（docs/specs/tenant-isolation.md 4.1節）。
            migrationBuilder.Sql("GRANT USAGE ON SCHEMA tenancy TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT ON tenancy.tenant TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tenant",
                schema: "tenancy");
        }
    }
}
