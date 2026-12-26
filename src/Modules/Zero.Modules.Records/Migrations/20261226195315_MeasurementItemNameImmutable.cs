using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Records.Migrations
{
    /// <summary>
    /// 測定の項目の名前を、作った後に書き換えさせない（#1244、docs/specs/preinterview.md 17.2、ADR-0066）。予診の版は名前の写しを持たず今の名前を出すので、
    /// 名前を変えると、確定した過去の予診の表示も変わるため。既にあるトリガー measurement_item_keep_identity の関数が見る列に name を足すだけで、
    /// 表・列・権限・行は変えない（トリガーは止めない）。既に名前を変えてある項目も、そのまま残る。
    /// </summary>
    public partial class MeasurementItemNameImmutable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION records.measurement_item_keep_identity() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                       OR NEW.id IS DISTINCT FROM OLD.id
                       OR NEW.code IS DISTINCT FROM OLD.code
                       OR NEW.standard_kind IS DISTINCT FROM OLD.standard_kind
                       OR NEW.name IS DISTINCT FROM OLD.name
                       OR NEW.unit IS DISTINCT FROM OLD.unit
                       OR NEW.decimal_places IS DISTINCT FROM OLD.decimal_places THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = 'records.measurement_item の符号・標準の種類・名前・単位・小数の桁は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
        }

        /// <summary>元の関数（20261210121630_Preinterviews）に戻す。</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION records.measurement_item_keep_identity() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                       OR NEW.id IS DISTINCT FROM OLD.id
                       OR NEW.code IS DISTINCT FROM OLD.code
                       OR NEW.standard_kind IS DISTINCT FROM OLD.standard_kind
                       OR NEW.unit IS DISTINCT FROM OLD.unit
                       OR NEW.decimal_places IS DISTINCT FROM OLD.decimal_places THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = 'records.measurement_item の符号・標準の種類・単位・小数の桁は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
        }
    }
}
