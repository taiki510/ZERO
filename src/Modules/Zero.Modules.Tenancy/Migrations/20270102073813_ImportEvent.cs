using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Tenancy.Migrations
{
    /// <summary>
    /// 医療機関の取り込みの記録（#1634、docs/specs/tenant-import-retry.md 6.1節、ADR-0069）。追記だけ：書くのは所有者なので、権限を与えないだけでは守れない。
    /// 書き換え・削除・TRUNCATE を、所有者でもトリガーが拒む（SQLSTATE は ZR003）。zero_app には何の権限も与えない（画面からもアプリからも読めない）。
    /// </summary>
    public partial class ImportEvent : Migration
    {
        private static readonly string[] ImportAndEvent = ["import_id", "event"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "import_event",
                schema: "tenancy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    import_id = table.Column<Guid>(type: "uuid", nullable: false),
                    @event = table.Column<string>(name: "event", type: "text", nullable: false),
                    export_id = table.Column<Guid>(type: "uuid", nullable: false),
                    manifest_sha256 = table.Column<string>(type: "text", nullable: false),
                    target_tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    clock_tolerance_minutes = table.Column<int>(type: "integer", nullable: false),
                    rule = table.Column<string>(type: "text", nullable: true),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "clock_timestamp()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_import_event", x => x.id);
                    table.CheckConstraint("ck_import_event_clock_tolerance", "clock_tolerance_minutes BETWEEN 10 AND 1440");
                    table.CheckConstraint("ck_import_event_event", "event IN ('started', 'failed', 'succeeded')");
                    table.CheckConstraint("ck_import_event_manifest_sha256", "manifest_sha256 ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_import_event_rule_format", "rule IS NULL OR (length(rule) <= 200 AND rule ~ '^[a-z0-9_]+(\\.[a-z0-9_]+)*$')");
                    table.CheckConstraint("ck_import_event_rule_only_when_failed", "(event = 'failed') = (rule IS NOT NULL)");
                });

            migrationBuilder.CreateIndex(
                name: "ix_import_event_import_id_event",
                schema: "tenancy",
                table: "import_event",
                columns: ImportAndEvent,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_import_event_target_tenant_id",
                schema: "tenancy",
                table: "import_event",
                column: "target_tenant_id");

            migrationBuilder.CreateIndex(
                name: "ux_import_event_import_id_finished",
                schema: "tenancy",
                table: "import_event",
                column: "import_id",
                unique: true,
                filter: "event <> 'started'");

            migrationBuilder.Sql("""
                CREATE FUNCTION tenancy.import_event_append_only() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    RAISE EXCEPTION USING ERRCODE = 'ZR003', MESSAGE = '取り込みの記録は書き換え・削除できません';
                END
                $$;
                REVOKE ALL ON FUNCTION tenancy.import_event_append_only() FROM PUBLIC;
                CREATE TRIGGER import_event_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON tenancy.import_event
                    FOR EACH STATEMENT EXECUTE FUNCTION tenancy.import_event_append_only();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "import_event",
                schema: "tenancy");

            migrationBuilder.Sql("DROP FUNCTION tenancy.import_event_append_only();");
        }
    }
}
