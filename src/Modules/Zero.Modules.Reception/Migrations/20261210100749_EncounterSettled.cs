using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Reception.Migrations
{
    /// <summary>受付の状態「会計済み」（settled）と遷移の原因 settlement_confirmed を足す（billing-link-m3.md 14.3、#542）。source_id は会計済みの記録（BillingLink）。</summary>
    public partial class EncounterSettled : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_cause",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_from_status",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_source",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_to_status",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_cause",
                schema: "reception",
                table: "encounter_status_change",
                sql: "cause IN ('accepted','examination_started','record_finalized','billing_submitted','settlement_confirmed','cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_from_status",
                schema: "reception",
                table: "encounter_status_change",
                sql: "from_status IS NULL OR from_status IN ('accepted','in_examination','examination_finished','awaiting_billing','settled','cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_settled_cause",
                schema: "reception",
                table: "encounter_status_change",
                sql: "(to_status = 'settled') = (cause = 'settlement_confirmed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_source",
                schema: "reception",
                table: "encounter_status_change",
                sql: "(cause IN ('record_finalized','billing_submitted','settlement_confirmed')) = (source_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_to_status",
                schema: "reception",
                table: "encounter_status_change",
                sql: "to_status IN ('accepted','in_examination','examination_finished','awaiting_billing','settled','cancelled')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_cause",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_from_status",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_settled_cause",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_source",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_to_status",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_cause",
                schema: "reception",
                table: "encounter_status_change",
                sql: "cause IN ('accepted','examination_started','record_finalized','billing_submitted','cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_from_status",
                schema: "reception",
                table: "encounter_status_change",
                sql: "from_status IS NULL OR from_status IN ('accepted','in_examination','examination_finished','awaiting_billing','cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_source",
                schema: "reception",
                table: "encounter_status_change",
                sql: "(cause IN ('record_finalized','billing_submitted')) = (source_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_to_status",
                schema: "reception",
                table: "encounter_status_change",
                sql: "to_status IN ('accepted','in_examination','examination_finished','awaiting_billing','cancelled')");
        }
    }
}
