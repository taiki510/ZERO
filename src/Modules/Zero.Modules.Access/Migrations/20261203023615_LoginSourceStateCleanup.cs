using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <summary>
    /// ログインの接続元の記録（access.login_source_state）の古い行の片付け（#188、docs/specs/login-source-cleanup.md 4.1節、ADR-0021）。
    /// <list type="bullet">
    /// <item>zero_app に access.login_source_state の DELETE を与える。</item>
    /// <item>DELETE だけに効く、さらに絞る RESTRICTIVE のポリシーを zero_app に足す。消せるのは「ロックが効いていない、なじみでない、
    /// 最近の失敗がない」行だけ。30日は '720 hours' で書く（'30 days' は夏時間のある時間帯で 720 時間と食い違い、アプリの
    /// LoginProtection.FamiliarFor とずれるため。#188 のコメントの推奨1）。所有者には掛けない（将来の破棄の手順のため）。</item>
    /// <item>片付けの記録の表 access.login_source_cleanup を作る（追記だけ。医療機関で分け、行単位のセキュリティと FORCE）。
    /// EF のモデルには入れず、ここの SQL で作る（access.login_source_state と同じく、Access の背後の処理が SQL で書く）。</item>
    /// </list>
    /// </summary>
    public partial class LoginSourceStateCleanup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("GRANT DELETE ON access.login_source_state TO zero_app;");
            migrationBuilder.Sql("""
                CREATE POLICY login_source_state_delete_only_stale ON access.login_source_state
                    AS RESTRICTIVE FOR DELETE TO zero_app
                    USING (
                        (locked_until IS NULL OR locked_until <= now())
                        AND (last_success_at IS NULL OR last_success_at <= now() - interval '720 hours')
                        AND (last_failure_at IS NULL OR last_failure_at <= now() - interval '720 hours')
                    );
                """);

            migrationBuilder.Sql("""
                CREATE TABLE access.login_source_cleanup (
                    tenant_id uuid NOT NULL,
                    id uuid NOT NULL,
                    cleaned_at timestamp with time zone NOT NULL,
                    stale_before timestamp with time zone NOT NULL,
                    deleted_count integer NOT NULL,
                    CONSTRAINT pk_login_source_cleanup PRIMARY KEY (tenant_id, id),
                    CONSTRAINT ck_login_source_cleanup_deleted_count CHECK (deleted_count BETWEEN 1 AND 5000)
                );
                """);
            migrationBuilder.EnableTenantIsolation("access", "login_source_cleanup");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON access.login_source_cleanup TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE access.login_source_cleanup;");
            migrationBuilder.Sql("DROP POLICY login_source_state_delete_only_stale ON access.login_source_state;");
            migrationBuilder.Sql("REVOKE DELETE ON access.login_source_state FROM zero_app;");
        }
    }
}
