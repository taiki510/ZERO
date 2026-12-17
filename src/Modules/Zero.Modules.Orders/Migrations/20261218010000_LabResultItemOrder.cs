using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 値の行に、報告の中の項目の順 <c>item_no</c> を足す（docs/specs/lab-results-review.md 5.3・6.4、PR #874 の画面の確認の必須4への architect の答え
/// https://github.com/taiki510/ZERO/pull/874#issuecomment-7799956304 ）。番号は項目が報告に初めて届いたときに Orders がファイルの行の順で付け、訂正では変えない。
/// 報告の同一性・中身の比べ（要約値・訂正の判定）には使わず、表示の並びにだけ使う。
/// 既にある行（架空のデータ）は、届いた順が残っていないので、今の表示と同じ符号の順で埋める。値の行は FORCE ROW LEVEL SECURITY で所有者にも行が見えず、
/// 書き換えを拒むトリガー（lab_result_immutable）が所有者の UPDATE も拒むので、この移行のトランザクションの中でだけ FORCE とトリガーを外し、同じ移行の中で戻す。
/// 前の移行（20261216010000_LabResultReview）は書き換えない（既に当てた DB に列のない形が黙って残らないように）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261218010000_LabResultItemOrder")]
public sealed class LabResultItemOrder : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        const string guard = OrdersModule.LabResultGuardSqlState;

        migrationBuilder.Sql("ALTER TABLE orders.lab_result ADD COLUMN item_no smallint;");

        // 既にある行を埋める。同じ報告・同じ項目の全部の版に同じ番号（符号の序数の順）。トリガーは同じ SQL の中で止めて戻す。
        migrationBuilder.WithoutForcedRowSecurity("orders", "lab_result", """
            ALTER TABLE orders.lab_result DISABLE TRIGGER lab_result_immutable;
            UPDATE orders.lab_result t SET item_no = n.no
              FROM (SELECT x.id, dense_rank() OVER (PARTITION BY x.tenant_id, x.report_id ORDER BY x.item_code COLLATE "C")::smallint AS no
                    FROM orders.lab_result x) n
             WHERE n.id = t.id;
            ALTER TABLE orders.lab_result ENABLE TRIGGER lab_result_immutable;
            """);

        migrationBuilder.Sql("""
            ALTER TABLE orders.lab_result ALTER COLUMN item_no SET NOT NULL;
            ALTER TABLE orders.lab_result ADD CONSTRAINT ck_lab_result_item_no CHECK (item_no >= 1);
            CREATE UNIQUE INDEX ux_lab_result_item_no ON orders.lab_result (tenant_id, report_id, item_no) WHERE version_number = 1;
            """);

        // 版2以降は前の版と同じ番号（訂正で項目の位置を変えない）。版1の決まりは今のまま。
        migrationBuilder.Sql($$"""
            CREATE OR REPLACE FUNCTION orders.lab_result_version_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW.version_number < 1 THEN
                    RETURN NEW; -- CHECK (version_number >= 1) が拒む
                ELSIF NEW.version_number = 1 THEN
                    IF EXISTS (SELECT 1 FROM orders.lab_result x WHERE x.tenant_id = NEW.tenant_id AND x.report_id = NEW.report_id AND x.item_code = NEW.item_code
                                 AND x.id <> NEW.id) THEN
                        RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_result：版1の前に同じ項目の値があります';
                    END IF;
                ELSIF NOT EXISTS (SELECT 1 FROM orders.lab_result x WHERE x.tenant_id = NEW.tenant_id AND x.report_id = NEW.report_id AND x.item_code = NEW.item_code
                                    AND x.version_number = NEW.version_number - 1) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_result：値の版が欠けずに続いていません';
                ELSIF NOT EXISTS (SELECT 1 FROM orders.lab_result x WHERE x.tenant_id = NEW.tenant_id AND x.report_id = NEW.report_id AND x.item_code = NEW.item_code
                                    AND x.version_number = NEW.version_number - 1 AND x.item_no = NEW.item_no) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_result：項目の順が前の版と違います';
                END IF;
                RETURN NEW;
            END
            $$;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        const string guard = OrdersModule.LabResultGuardSqlState;
        migrationBuilder.Sql($$"""
            CREATE OR REPLACE FUNCTION orders.lab_result_version_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW.version_number < 1 THEN
                    RETURN NEW; -- CHECK (version_number >= 1) が拒む
                ELSIF NEW.version_number = 1 THEN
                    IF EXISTS (SELECT 1 FROM orders.lab_result x WHERE x.tenant_id = NEW.tenant_id AND x.report_id = NEW.report_id AND x.item_code = NEW.item_code
                                 AND x.id <> NEW.id) THEN
                        RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_result：版1の前に同じ項目の値があります';
                    END IF;
                ELSIF NOT EXISTS (SELECT 1 FROM orders.lab_result x WHERE x.tenant_id = NEW.tenant_id AND x.report_id = NEW.report_id AND x.item_code = NEW.item_code
                                    AND x.version_number = NEW.version_number - 1) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_result：値の版が欠けずに続いていません';
                END IF;
                RETURN NEW;
            END
            $$;
            DROP INDEX IF EXISTS orders.ux_lab_result_item_no;
            ALTER TABLE orders.lab_result DROP CONSTRAINT IF EXISTS ck_lab_result_item_no;
            ALTER TABLE orders.lab_result DROP COLUMN IF EXISTS item_no;
            """);
    }
}
