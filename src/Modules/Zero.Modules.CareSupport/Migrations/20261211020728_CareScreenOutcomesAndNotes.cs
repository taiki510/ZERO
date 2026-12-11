using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.CareSupport.Migrations
{
    /// <inheritdoc />
    public partial class CareScreenOutcomesAndNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_note_required",
                schema: "care",
                table: "task",
                sql: "close_note IS NOT NULL OR ((outcome IS NULL OR outcome NOT IN ('declined','other')) AND (cancel_reason IS NULL OR cancel_reason <> 'other'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task",
                sql: "((status = 'done') = (outcome IS NOT NULL)) AND (outcome IS NULL OR outcome IN ('appointment_booked','transferred','unreachable','other','visit_confirmed','declined'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_contact_attempt_other_note",
                schema: "care",
                table: "contact_attempt",
                sql: "note IS NOT NULL OR ((method IS NULL OR method <> 'other') AND (result IS NULL OR result <> 'other'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_task_note_required",
                schema: "care",
                table: "task");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task");

            migrationBuilder.DropCheckConstraint(
                name: "ck_contact_attempt_other_note",
                schema: "care",
                table: "contact_attempt");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task",
                sql: "((status = 'done') = (outcome IS NOT NULL)) AND (outcome IS NULL OR outcome IN ('appointment_booked','transferred','unreachable','other'))");
        }
    }
}
