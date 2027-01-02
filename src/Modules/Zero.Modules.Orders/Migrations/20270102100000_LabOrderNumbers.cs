using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 検査の依頼番号（#1629、REQ-411、docs/specs/specimen-collection.md 3.1、ADR-0068）：確定した指示1件に1つの番号の表（追記だけ）と、医療機関ごとの連番。
/// 番号は連番の本体に Damm の検査用の数字を1桁付けた値で、医療機関の中で重ならない。本体は1から欠けずに続き、連番は本体の最大と同じ。
/// 既にある確定した指示（取消したものを含む）には、医療機関ごとに最初の確定の順で番号を付ける。下書きだけの指示には付けない。
/// 表・制約・トリガー・権限はどれも EF のモデルに出ない（Orders の表は SQL で作っている）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20270102100000_LabOrderNumbers")]
public sealed class LabOrderNumbers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        // 検査用の数字の確かめ。Patients の関数（patients.damm_is_valid）と同じ計算だが、スキーマをまたいで頼らない（3.1。アプリの計算を含む3つが同じ値になることを試験で照らす）。
        // 関数の実行権限は既定で PUBLIC から外しているので、CHECK の評価に要る zero_app にだけ与える。
        migrationBuilder.Sql("""
            CREATE FUNCTION orders.damm_is_valid(n bigint) RETURNS boolean
            LANGUAGE plpgsql IMMUTABLE STRICT PARALLEL SAFE
            AS $$
            DECLARE
                tbl constant smallint[] := ARRAY[
                    0,3,1,7,5,9,8,6,4,2, 7,0,9,2,1,5,4,8,6,3, 4,2,0,6,8,7,1,3,5,9, 1,7,5,0,9,8,3,4,2,6, 6,1,2,3,0,4,5,9,7,8,
                    3,6,7,4,2,0,9,5,8,1, 5,8,6,9,7,2,0,1,3,4, 8,9,4,5,3,6,2,0,1,7, 9,4,3,8,6,1,7,2,0,5, 2,5,8,1,4,3,6,7,9,0];
                digits text := n::text;
                interim integer := 0;
            BEGIN
                IF n < 0 THEN
                    RETURN false;
                END IF;
                FOR i IN 1..length(digits) LOOP
                    interim := tbl[interim * 10 + (ascii(substr(digits, i, 1)) - 48) + 1];
                END LOOP;
                RETURN interim = 0;
            END
            $$;
            GRANT EXECUTE ON FUNCTION orders.damm_is_valid(bigint) TO zero_app;
            """);

        migrationBuilder.Sql("""
            CREATE TABLE orders.lab_order_number (
                tenant_id uuid NOT NULL,
                lab_order_id uuid NOT NULL,
                number bigint NOT NULL,
                issued_at timestamptz NOT NULL DEFAULT now(),
                CONSTRAINT pk_lab_order_number PRIMARY KEY (tenant_id, lab_order_id),
                CONSTRAINT ak_lab_order_number_number UNIQUE (tenant_id, number),
                CONSTRAINT ck_lab_order_number_number CHECK (number BETWEEN 1 AND 9999999999 AND orders.damm_is_valid(number)),
                CONSTRAINT fk_lab_order_number_lab_order FOREIGN KEY (tenant_id, lab_order_id) REFERENCES orders.lab_order (tenant_id, id) ON DELETE RESTRICT
            );

            CREATE TABLE orders.lab_order_number_counter (
                tenant_id uuid NOT NULL,
                last_body bigint NOT NULL,
                CONSTRAINT pk_lab_order_number_counter PRIMARY KEY (tenant_id),
                CONSTRAINT ck_lab_order_number_counter_last_body CHECK (last_body >= 1)
            );
            """);

        // 既にある確定した指示に番号を付ける。版の表は行単位のセキュリティで所有者にも見えないので、この文の間だけ強制を外す。新しい2つの表にはまだかけていない。
        migrationBuilder.WithoutForcedRowSecurity("orders", "lab_order_version", """
            INSERT INTO orders.lab_order_number (tenant_id, lab_order_id, number)
            SELECT f.tenant_id, f.lab_order_id, f.body * 10 + d.digit
            FROM (
                SELECT v.tenant_id, v.lab_order_id, row_number() OVER (PARTITION BY v.tenant_id ORDER BY min(v.finalized_at), v.lab_order_id) AS body
                FROM orders.lab_order_version v
                GROUP BY v.tenant_id, v.lab_order_id
            ) f
            JOIN generate_series(0, 9) AS d(digit) ON orders.damm_is_valid(f.body * 10 + d.digit);

            INSERT INTO orders.lab_order_number_counter (tenant_id, last_body)
            SELECT n.tenant_id, count(*) FROM orders.lab_order_number n GROUP BY n.tenant_id;
            """);

        // 番号は追記だけ（#533 の関数を使う。取消した指示の番号も消さず、使い回さない）。連番は INSERT … ON CONFLICT DO UPDATE で進めるので UPDATE が要る。DELETE はどちらにも与えない。
        migrationBuilder.Sql("""
            CREATE TRIGGER lab_order_number_immutable BEFORE UPDATE OR DELETE ON orders.lab_order_number FOR EACH ROW EXECUTE FUNCTION orders.lab_result_row_immutable();
            CREATE TRIGGER lab_order_number_no_truncate BEFORE TRUNCATE ON orders.lab_order_number FOR EACH STATEMENT EXECUTE FUNCTION orders.lab_result_row_immutable();
            """);
        migrationBuilder.EnableTenantIsolation("orders", "lab_order_number");
        migrationBuilder.EnableTenantIsolation("orders", "lab_order_number_counter");
        migrationBuilder.Sql("""
            GRANT SELECT, INSERT ON orders.lab_order_number TO zero_app;
            GRANT SELECT, INSERT, UPDATE ON orders.lab_order_number_counter TO zero_app;
            """);
    }

    /// <summary>戻すと番号は失われる。もう一度当てると確定の時刻の順で付け直すので、同時に確定した指示などで前と違う番号になりうる。紙に刷った後は戻さない。</summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS orders.lab_order_number_counter;
            DROP TABLE IF EXISTS orders.lab_order_number;
            DROP FUNCTION IF EXISTS orders.damm_is_valid(bigint);
            """);
    }
}
