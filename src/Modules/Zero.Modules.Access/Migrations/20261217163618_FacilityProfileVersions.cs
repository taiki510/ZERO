using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <summary>
    /// 医療機関の届け出た情報の版の表 access.facility_profile_version（#910、docs/specs/prescription-slips.md 3.10・5.7、ADR-0056 の決定4）。
    /// 追記だけ。医療機関で分ける（行単位のセキュリティ）。CHECK は 5.7 の式（名称・所在地の制御文字も DB で拒む。PS-27）。
    /// </summary>
    public partial class FacilityProfileVersions : Migration
    {
        private static readonly string[] ColumnsTenantIdVersion = ["tenant_id", "version"];

        private static readonly string[] ColumnsTenantIdPrevVersion = ["tenant_id", "prev_version"];

        private static readonly string[] ColumnsTenantIdRequestId = ["tenant_id", "request_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "facility_profile_version",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    prev_version = table.Column<int>(type: "integer", nullable: true),
                    name = table.Column<string>(type: "text", nullable: false),
                    address = table.Column<string>(type: "text", nullable: false),
                    phone = table.Column<string>(type: "text", nullable: true),
                    prefecture_code = table.Column<string>(type: "text", nullable: false),
                    institution_code = table.Column<string>(type: "text", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_facility_profile_version", x => x.id);
                    table.UniqueConstraint("ak_facility_profile_version_tenant_id_version", x => new { x.tenant_id, x.version });
                    table.CheckConstraint("ck_facility_profile_version_address", "char_length(address) BETWEEN 1 AND 200 AND btrim(address, ' 　') <> '' AND address !~ '[[:cntrl:]]'");
                    table.CheckConstraint("ck_facility_profile_version_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_facility_profile_version_institution_code", "institution_code ~ '^[0-9]{7}$'");
                    table.CheckConstraint("ck_facility_profile_version_name", "char_length(btrim(name, ' 　')) BETWEEN 1 AND 100 AND name !~ '[[:cntrl:]]'");
                    table.CheckConstraint("ck_facility_profile_version_phone", "phone IS NULL OR phone ~ '^[0-9]{2,5}-[0-9]{1,4}-[0-9]{3,4}$'");
                    table.CheckConstraint("ck_facility_profile_version_prefecture_code", "prefecture_code ~ '^(0[1-9]|[1-3][0-9]|4[0-7])$'");
                    table.CheckConstraint("ck_facility_profile_version_prev_version_chain", "prev_version IS NULL OR prev_version = version - 1");
                    table.CheckConstraint("ck_facility_profile_version_prev_version_first", "(version = 1) = (prev_version IS NULL)");
                    table.CheckConstraint("ck_facility_profile_version_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_facility_profile_version_facility_profile_version_tenant_id",
                        columns: x => new { x.tenant_id, x.prev_version },
                        principalSchema: "access",
                        principalTable: "facility_profile_version",
                        principalColumns: ColumnsTenantIdVersion,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_facility_profile_version_tenant_id_prev_version",
                schema: "access",
                table: "facility_profile_version",
                columns: ColumnsTenantIdPrevVersion);

            migrationBuilder.CreateIndex(
                name: "ix_facility_profile_version_tenant_id_request_id",
                schema: "access",
                table: "facility_profile_version",
                columns: ColumnsTenantIdRequestId,
                unique: true);

            // 行単位のセキュリティ（docs/specs/tenant-isolation.md 4.2節。Access の今の表と同じ書き方）。
            migrationBuilder.EnableTenantIsolation("access", "facility_profile_version");

            // 実行用の受け皿 zero_app への権限（ADR-0013）。版は追記だけ（SELECT と INSERT だけ。UPDATE・DELETE・TRUNCATE は与えない）。
            // 性格「確定版・保存期間あり」（prescription-slips.md 5.1）。起動時の確かめ（DatabaseRoleGuard の7）が AccessModule.AppendOnlyTables で確かめる。
            migrationBuilder.Sql("GRANT SELECT, INSERT ON access.facility_profile_version TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "facility_profile_version",
                schema: "access");
        }
    }
}
