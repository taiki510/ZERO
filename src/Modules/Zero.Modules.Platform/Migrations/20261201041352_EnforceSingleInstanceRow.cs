using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Platform.Migrations
{
    /// <inheritdoc />
    public partial class EnforceSingleInstanceRow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 定数に対する一意索引。どの行でも値が同じ (true) になるので、2行目は必ず重複として拒否される。
            // 既に1行だけ入っているDBには、そのまま作れる。
            migrationBuilder.Sql("CREATE UNIQUE INDEX ux_instance_single_row ON platform.instance ((true));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX platform.ux_instance_single_row;");
        }
    }
}
