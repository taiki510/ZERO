using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Reception.Migrations
{
    /// <inheritdoc />
    public partial class AppointmentRevertFulfilledOnCancel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_appointment_event_cause",
                schema: "reception",
                table: "appointment_event");

            migrationBuilder.AddCheckConstraint(
                name: "ck_appointment_event_cause",
                schema: "reception",
                table: "appointment_event",
                sql: "(from_status IS NULL AND cause = 'created' AND to_status = 'booked') OR (from_status IS NOT NULL AND (cause, from_status, to_status) IN (('arrived', 'booked', 'arrived'), ('cancelled', 'booked', 'cancelled'), ('changed', 'booked', 'booked'), ('encounter_cancelled', 'arrived', 'booked'), ('encounter_cancelled', 'fulfilled', 'booked'), ('fulfilled', 'arrived', 'fulfilled'), ('marked_noshow', 'booked', 'noshow'), ('noshow_reverted', 'noshow', 'booked')))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_appointment_event_cause",
                schema: "reception",
                table: "appointment_event");

            migrationBuilder.AddCheckConstraint(
                name: "ck_appointment_event_cause",
                schema: "reception",
                table: "appointment_event",
                sql: "(from_status IS NULL AND cause = 'created' AND to_status = 'booked') OR (from_status IS NOT NULL AND (cause, from_status, to_status) IN (('arrived', 'booked', 'arrived'), ('cancelled', 'booked', 'cancelled'), ('changed', 'booked', 'booked'), ('encounter_cancelled', 'arrived', 'booked'), ('fulfilled', 'arrived', 'fulfilled'), ('marked_noshow', 'booked', 'noshow'), ('noshow_reverted', 'noshow', 'booked')))");
        }
    }
}
