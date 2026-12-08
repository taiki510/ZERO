using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 医薬品マスタに請求用コード（レセプト電算処理用の9桁のコード）の列を足す（docs/specs/billing-medical-data.md 3節の3・4.5、#430）。
/// 読み込んだ版の行は書き換えない（3.2節のトリガー）ので、今ある版の行は NULL のまま残り、新しい版（zero-fictional-master-2026.12.2 など）で値が入る。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261209010000_DrugClaimCode")]
public sealed class DrugClaimCode : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            ALTER TABLE orders.drug ADD COLUMN claim_code text NULL;
            ALTER TABLE orders.drug ADD CONSTRAINT ck_drug_claim_code CHECK (claim_code IS NULL OR claim_code ~ '^[0-9]{9}$');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("ALTER TABLE orders.drug DROP COLUMN IF EXISTS claim_code;");
    }
}
