using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Tenancy.Migrations
{
    /// <summary>
    /// 医療機関を作った場所（#1643、docs/specs/db-backup-restore.md 5.2）。始めからの環境で、この回に作った・取り込んだ医療機関だけが行を持つ。
    /// 今ある医療機関には行を足さない（移行だけで門を開けないため。開発用の DB は作り直す）。回は platform.environment_event の行の ID だが、外部キーは張らない
    /// （張ると pg_restore --clean が環境の記録を作り直せない）。表は EF のモデルに入れない（書くのは TenancyModule）。
    /// </summary>
    public partial class TenantOrigins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE TABLE tenancy.tenant_origin (
                    environment_event_id uuid NOT NULL,
                    tenant_id uuid NOT NULL,
                    origin text NOT NULL,
                    recorded_at timestamptz NOT NULL DEFAULT now(),
                    CONSTRAINT pk_tenant_origin PRIMARY KEY (environment_event_id, tenant_id),
                    CONSTRAINT fk_tenant_origin_tenant FOREIGN KEY (tenant_id) REFERENCES tenancy.tenant (id) ON DELETE RESTRICT,
                    CONSTRAINT ck_tenant_origin_origin CHECK (origin IN ('created', 'imported'))
                );
                CREATE INDEX ix_tenant_origin_tenant_id ON tenancy.tenant_origin (tenant_id);
                """);
            migrationBuilder.Sql(
                """
                CREATE FUNCTION tenancy.tenant_origin_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION USING ERRCODE = 'ZE001', MESSAGE = 'tenancy.tenant_origin is append-only';
                END $$;
                CREATE TRIGGER tenant_origin_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON tenancy.tenant_origin
                    FOR EACH STATEMENT EXECUTE FUNCTION tenancy.tenant_origin_append_only();
                """);
            migrationBuilder.Sql("GRANT SELECT ON tenancy.tenant_origin TO zero_app;");
            migrationBuilder.EnableTenantIsolation("tenancy", "tenant_origin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE tenancy.tenant_origin; DROP FUNCTION tenancy.tenant_origin_append_only();");
        }
    }
}
