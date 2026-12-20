using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 注射・外用の投与総量（#911、M3-12b。docs/specs/prescription-slips.md 3.4・5.1〜5.3、ADR-0056 の決定3）。
/// マスタ orders.drug_total_unit（薬ごとの投与総量に使える単位。版ごと）を足し、処方の行に投与総量の3つの列（数・単位・桁）を足す。
/// 投与総量は1回量・1日量と別の列で持ち、外部キーで「選んだ薬に投与総量の単位としてある単位・その桁だけ」を守る（片方だけ NULL の行で外部キーを素通りしないよう、
/// 3つの列は「揃っているか、すべてないか」を IS NULL の比べだけの CHECK で守る）。「注射・外用の行には要る」は別の表の値で決まるので DB では守らず、
/// アプリが保存・確定（と M3-12c の印刷）の同じ関数で確かめる（3.4）。既存の行はすべて3つの列が NULL で、どの CHECK も満たす（行を書き換えない）。
/// 表は SQL で作る（EF のモデルには載せない。<see cref="OrdersDbContext"/>）。#538 の移行（20261220010000）の後に当たるよう、時刻をその後に置く。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261221010000_PrescriptionTotalQuantity")]
public sealed class PrescriptionTotalQuantity : Migration
{
    private const string Code = "'^[A-Za-z0-9_]{1,32}$'";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        // ---- マスタ（5.2）。drug_unit と同じ形。主キーとは別の一意 (… unit_code, decimals) が、処方の行の外部キーの参照先 ----
        migrationBuilder.Sql($$"""
            CREATE TABLE orders.drug_total_unit (
                tenant_id uuid NOT NULL,
                release_id uuid NOT NULL,
                drug_code text NOT NULL,
                unit_code text NOT NULL,
                unit_label text NOT NULL,
                decimals smallint NOT NULL,
                CONSTRAINT pk_drug_total_unit PRIMARY KEY (tenant_id, release_id, drug_code, unit_code),
                CONSTRAINT ak_drug_total_unit_decimals UNIQUE (tenant_id, release_id, drug_code, unit_code, decimals),
                CONSTRAINT ck_drug_total_unit_unit_code CHECK (unit_code ~ {{Code}}),
                CONSTRAINT ck_drug_total_unit_unit_label CHECK (char_length(unit_label) BETWEEN 1 AND 20),
                CONSTRAINT ck_drug_total_unit_decimals CHECK (decimals BETWEEN 0 AND 3),
                CONSTRAINT fk_drug_total_unit_drug FOREIGN KEY (tenant_id, release_id, drug_code) REFERENCES orders.drug (tenant_id, release_id, code) ON DELETE RESTRICT
            );
            """);

        // 読み込んだ版の行は、所有者を含むどの役割からも書き換え・削除・TRUNCATE できない（5.1。今のマスタの表と同じ関数。ZR002）。
        migrationBuilder.Sql("""
            CREATE TRIGGER drug_total_unit_immutable BEFORE UPDATE OR DELETE ON orders.drug_total_unit FOR EACH ROW EXECUTE FUNCTION orders.master_row_immutable();
            CREATE TRIGGER drug_total_unit_no_truncate BEFORE TRUNCATE ON orders.drug_total_unit FOR EACH STATEMENT EXECUTE FUNCTION orders.master_row_immutable();
            """);

        // ---- 処方の行の投与総量（5.3） ----
        // 3つの列が NULL の行は外部キーを確かめない（MATCH SIMPLE）。これは「投与総量がない」を表す NULL（prescriptions.md 5.3 の冒頭の一覧に足した）。
        // 片方だけ NULL で外部キーを素通りする行は、ck_prescription_line_total_set が先に止める（CHECK は外部キーより先に確かめられる）。
        migrationBuilder.Sql("""
            ALTER TABLE orders.prescription_line
                ADD COLUMN total_amount numeric(14,4) NULL,
                ADD COLUMN total_unit text NULL,
                ADD COLUMN total_unit_decimals smallint NULL,
                ADD CONSTRAINT ck_prescription_line_total_amount CHECK (total_amount > 0),
                ADD CONSTRAINT ck_prescription_line_total_amount_decimals CHECK (total_amount = round(total_amount, total_unit_decimals)),
                ADD CONSTRAINT ck_prescription_line_total_set CHECK (
                    (total_amount IS NULL) = (total_unit IS NULL) AND (total_unit IS NULL) = (total_unit_decimals IS NULL)),
                ADD CONSTRAINT fk_prescription_line_drug_total_unit FOREIGN KEY (tenant_id, drug_release_id, drug_code, total_unit, total_unit_decimals)
                    REFERENCES orders.drug_total_unit (tenant_id, release_id, drug_code, unit_code, decimals) ON DELETE RESTRICT;
            """);

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）と、実行用の利用者の権限（マスタは SELECT だけ。5.1）。
        migrationBuilder.EnableTenantIsolation("orders", "drug_total_unit");
        migrationBuilder.Sql("GRANT SELECT ON orders.drug_total_unit TO zero_app;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            ALTER TABLE orders.prescription_line
                DROP CONSTRAINT IF EXISTS fk_prescription_line_drug_total_unit,
                DROP CONSTRAINT IF EXISTS ck_prescription_line_total_set,
                DROP CONSTRAINT IF EXISTS ck_prescription_line_total_amount_decimals,
                DROP CONSTRAINT IF EXISTS ck_prescription_line_total_amount,
                DROP COLUMN IF EXISTS total_unit_decimals,
                DROP COLUMN IF EXISTS total_unit,
                DROP COLUMN IF EXISTS total_amount;
            DROP TABLE IF EXISTS orders.drug_total_unit;
            """);
    }
}
