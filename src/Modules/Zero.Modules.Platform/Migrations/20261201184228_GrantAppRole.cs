using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Platform.Migrations
{
    /// <inheritdoc />
    public partial class GrantAppRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ADR-0013：zero_owner が作る関数の実行権限を、既定では PUBLIC に与えない（関数を作るより前に置く）。
            migrationBuilder.Sql("ALTER DEFAULT PRIVILEGES FOR ROLE zero_owner REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;");
            // 実行用の受け皿 zero_app には、platform.instance の読み取りだけを与える（PlatformDbContext の InstanceRecord を参照）。
            migrationBuilder.Sql("GRANT USAGE ON SCHEMA platform TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT ON platform.instance TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("REVOKE SELECT ON platform.instance FROM zero_app;");
            migrationBuilder.Sql("REVOKE USAGE ON SCHEMA platform FROM zero_app;");
            migrationBuilder.Sql("ALTER DEFAULT PRIVILEGES FOR ROLE zero_owner GRANT EXECUTE ON FUNCTIONS TO PUBLIC;");
        }
    }
}
