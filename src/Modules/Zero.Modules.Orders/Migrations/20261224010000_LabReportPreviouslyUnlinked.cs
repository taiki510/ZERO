using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 照合できなかった理由に、前に結び付けを取り消した検体の送り直し <c>previously-unlinked</c> を足す（docs/specs/lab-results-import.md 6.2 の12・6.2.1、#1133）。
/// 制約の置き換えだけで、既にある行は変えない（前に自動で結び付いた報告も、さかのぼって直さない）。
/// この制約は EF のモデルに出ない（表は SQL で作っている。20261212010000_LabResults）。許す値は OrdersPortability.Lab.cs の UnmatchedReasons と同じ集合。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261224010000_LabReportPreviouslyUnlinked")]
public sealed class LabReportPreviouslyUnlinked : Migration
{
    private const string Before =
        "'no-order-ref','order-ref-invalid','patient-number-missing','patient-number-invalid','order-not-found','patient-not-found','patient-order-mismatch'," +
        "'order-not-finalized','order-cancelled','demographics-mismatch','collected-before-order'";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql($"""
            ALTER TABLE orders.lab_report
              DROP CONSTRAINT ck_lab_report_unmatched_reason,
              ADD CONSTRAINT ck_lab_report_unmatched_reason CHECK (unmatched_reason IS NULL OR unmatched_reason IN ({Before},'previously-unlinked'));
            """);
    }

    /// <summary>戻すと、previously-unlinked の報告があれば制約の違反で止まる（報告は追記だけの表なので、理由を書き換えて通すことはしない）。</summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql($"""
            ALTER TABLE orders.lab_report
              DROP CONSTRAINT ck_lab_report_unmatched_reason,
              ADD CONSTRAINT ck_lab_report_unmatched_reason CHECK (unmatched_reason IS NULL OR unmatched_reason IN ({Before}));
            """);
    }
}
