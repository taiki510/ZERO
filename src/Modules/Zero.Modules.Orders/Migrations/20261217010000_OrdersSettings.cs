using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// Orders の設定の置き場所（docs/specs/lab-results-review.md 5.6、#534 の architect の答え https://github.com/taiki510/ZERO/issues/534#issuecomment-7790073872 ）：
/// いまの値 <c>orders.setting</c>（キーごとに1行）と、変更の記録 <c>orders.setting_change</c>（追記だけ）。継続管理の <c>care.setting</c>・<c>care.setting_change</c>
/// と同じ列・同じ制約の形。設定のモジュール（ADR-0014）ができるまでの、このモジュールの置き場所。
/// 実行用の利用者には、いまの値に SELECT・INSERT・UPDATE、変更の記録に SELECT・INSERT だけを与える（ADR-0013 の性格どおり）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261217010000_OrdersSettings")]
public sealed class OrdersSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            CREATE TABLE orders.setting (
                tenant_id uuid NOT NULL,
                key text NOT NULL,
                value jsonb,
                revision bigint NOT NULL,
                updated_at timestamptz NOT NULL,
                updated_by uuid NOT NULL,
                CONSTRAINT pk_setting PRIMARY KEY (tenant_id, key),
                CONSTRAINT ck_setting_key CHECK (key ~ '^orders\.[a-z0-9_.]{1,100}$'),
                CONSTRAINT ck_setting_revision CHECK (revision >= 1)
            );

            CREATE TABLE orders.setting_change (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                key text NOT NULL,
                revision bigint NOT NULL,
                old_value jsonb,
                value jsonb,
                reason text NOT NULL,
                changed_by uuid NOT NULL,
                changed_at timestamptz NOT NULL,
                CONSTRAINT pk_setting_change PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_setting_change_revision UNIQUE (tenant_id, key, revision),
                CONSTRAINT ck_setting_change_key CHECK (key ~ '^orders\.[a-z0-9_.]{1,100}$'),
                CONSTRAINT ck_setting_change_reason CHECK (char_length(btrim(reason)) BETWEEN 1 AND 500),
                CONSTRAINT ck_setting_change_revision CHECK (revision >= 1)
            );
            """);

        // 変更の記録は追記だけ（所有者の書き換え・削除・TRUNCATE もトリガーが拒む。#533 の関数を使う）。
        migrationBuilder.Sql("""
            CREATE TRIGGER setting_change_immutable BEFORE UPDATE OR DELETE ON orders.setting_change FOR EACH ROW EXECUTE FUNCTION orders.lab_result_row_immutable();
            CREATE TRIGGER setting_change_no_truncate BEFORE TRUNCATE ON orders.setting_change FOR EACH STATEMENT EXECUTE FUNCTION orders.lab_result_row_immutable();
            """);

        migrationBuilder.EnableTenantIsolation("orders", "setting");
        migrationBuilder.EnableTenantIsolation("orders", "setting_change");
        migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON orders.setting TO zero_app;");
        migrationBuilder.Sql("GRANT SELECT, INSERT ON orders.setting_change TO zero_app;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS orders.setting_change;
            DROP TABLE IF EXISTS orders.setting;
            """);
    }
}
