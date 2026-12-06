using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Reception.Migrations
{
    /// <summary>
    /// 予約と受付の結び付け（#368、docs/specs/appointments.md 5.2節）。受付に予約を指す列を足し（NULL 可。既存の行は NULL のまま）、
    /// 受付 → 予約の外部キーに患者を含め（予約と受付の患者が同じ。HZ-204 の (a)）、予約の出来事 → 受付の外部キーに予約を含める
    /// （来院・受診済みの出来事は、その予約から作った受付だけを指せる）。受付のほかの列と zero_app の権限（SELECT、INSERT）は変えない。
    /// </summary>
    public partial class AppointmentEncounterLink : Migration
    {
        private static readonly string[] ColumnsTenantIdAppointmentId = ["tenant_id", "appointment_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "appointment_id",
                schema: "reception",
                table: "encounter",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_encounter_tenant_id_appointment_id",
                schema: "reception",
                table: "encounter",
                columns: ColumnsTenantIdAppointmentId);

            // 予約の出来事からの外部キーの参照先（5.2節）。appointment_id が NULL の受付も一意の対象（id が主キーなので重ならない）。
            migrationBuilder.Sql("""
                ALTER TABLE reception.encounter
                  ADD CONSTRAINT ak_encounter_tenant_id_id_appointment_id UNIQUE (tenant_id, id, appointment_id);
                """);

            // 受付 → 予約：予約と患者の組で指す。MATCH SIMPLE（既定）なので、appointment_id が NULL の受付は照らされない。
            migrationBuilder.Sql("""
                ALTER TABLE reception.encounter
                  ADD CONSTRAINT fk_encounter_appointment_tenant_id_appointment_id_patient_id FOREIGN KEY (tenant_id, appointment_id, patient_id)
                  REFERENCES reception.appointment (tenant_id, id, patient_id) ON DELETE RESTRICT;
                """);

            // 予約の出来事 → 受付：T-1 の (tenant_id, encounter_id) を、(tenant_id, encounter_id, appointment_id) に変える（その予約から作った受付だけ）。
            migrationBuilder.Sql("ALTER TABLE reception.appointment_event DROP CONSTRAINT fk_appointment_event_encounter;");
            migrationBuilder.Sql("""
                ALTER TABLE reception.appointment_event
                  ADD CONSTRAINT fk_appointment_event_encounter FOREIGN KEY (tenant_id, encounter_id, appointment_id)
                  REFERENCES reception.encounter (tenant_id, id, appointment_id) ON DELETE RESTRICT;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE reception.appointment_event DROP CONSTRAINT fk_appointment_event_encounter;");
            migrationBuilder.Sql("""
                ALTER TABLE reception.appointment_event
                  ADD CONSTRAINT fk_appointment_event_encounter FOREIGN KEY (tenant_id, encounter_id)
                  REFERENCES reception.encounter (tenant_id, id) ON DELETE RESTRICT;
                """);
            migrationBuilder.Sql("ALTER TABLE reception.encounter DROP CONSTRAINT fk_encounter_appointment_tenant_id_appointment_id_patient_id;");
            migrationBuilder.Sql("ALTER TABLE reception.encounter DROP CONSTRAINT ak_encounter_tenant_id_id_appointment_id;");

            migrationBuilder.DropIndex(
                name: "ix_encounter_tenant_id_appointment_id",
                schema: "reception",
                table: "encounter");

            migrationBuilder.DropColumn(
                name: "appointment_id",
                schema: "reception",
                table: "encounter");
        }
    }
}
