using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.BillingLink.Migrations
{
    /// <inheritdoc />
    public partial class ReceiptVisitListView : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "receipt_visit_list_view",
                schema: "billing_link",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_date = table.Column<DateOnly>(type: "date", nullable: false),
                    patient_filter_id = table.Column<Guid>(type: "uuid", nullable: true),
                    shown_patient_count = table.Column<int>(type: "integer", nullable: false),
                    unmatched_row_count = table.Column<int>(type: "integer", nullable: false),
                    viewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    viewed_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_receipt_visit_list_view", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_receipt_visit_list_view_shown", "shown_patient_count >= 0");
                    table.CheckConstraint("ck_receipt_visit_list_view_unmatched", "unmatched_row_count >= 0");
                });

            // 見た時刻は DB の時計（visit_link と同じ）。行はアプリが SQL で足し、時刻を入れない。
            migrationBuilder.Sql("ALTER TABLE billing_link.receipt_visit_list_view ALTER COLUMN viewed_at SET DEFAULT now();");

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
            migrationBuilder.EnableTenantIsolation("billing_link", "receipt_visit_list_view");

            // 実行用の利用者の権限（billing-link-m3.md 4.1 の表）。一覧を見た記録は追記だけ（SELECT・INSERT）。
            migrationBuilder.Sql("GRANT SELECT, INSERT ON billing_link.receipt_visit_list_view TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "receipt_visit_list_view",
                schema: "billing_link");
        }
    }
}
