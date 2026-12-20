using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 検査マスタに請求用コード（レセプト電算処理用の9桁の診療行為コード）の列を足す（docs/specs/billing-medical-data.md 12.4、#543。医薬品の DrugClaimCode と同じ形）。
/// 読み込んだ版の行は書き換えない（orders.master_row_immutable()）ので、今ある版（2026.12.1）の行は NULL のまま残り、新しい版（zero-fictional-lab-master-2026.12.2）で値が入る。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261220090000_LabTestClaimCode")]
public sealed class LabTestClaimCodeColumn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            ALTER TABLE orders.lab_test ADD COLUMN claim_code text NULL;
            ALTER TABLE orders.lab_test ADD CONSTRAINT ck_lab_test_claim_code CHECK (claim_code IS NULL OR claim_code ~ '^[0-9]{9}$');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("ALTER TABLE orders.lab_test DROP COLUMN IF EXISTS claim_code;");
    }
}
