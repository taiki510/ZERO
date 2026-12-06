using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Reception.Migrations
{
    /// <inheritdoc />
    public partial class Appointments : Migration
    {
        private static readonly string[] ColumnsTenantIdAppointmentIdLastSequenceStatusServiceDate = ["tenant_id", "appointment_id", "last_sequence", "status", "service_date"];
        private static readonly string[] ColumnsTenantIdAppointmentIdSequenceToStatusServiceDate = ["tenant_id", "appointment_id", "sequence", "to_status", "service_date"];
        private static readonly string[] ColumnsTenantIdCreatedByCreateRequestId = ["tenant_id", "created_by", "create_request_id"];
        private static readonly string[] ColumnsTenantIdDepartmentId = ["tenant_id", "department_id"];
        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];
        private static readonly string[] ColumnsTenantIdPatientId = ["tenant_id", "patient_id"];
        private static readonly string[] ColumnsTenantIdServiceDate = ["tenant_id", "service_date"];
        private static readonly string[] AppointmentTables = ["appointment", "appointment_event", "appointment_state"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "appointment",
                schema: "reception",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    identity_link_acknowledged = table.Column<bool>(type: "boolean", nullable: false),
                    create_request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_appointment", x => x.id);
                    table.UniqueConstraint("ak_appointment_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_appointment_tenant_id_id_patient_id", x => new { x.tenant_id, x.id, x.patient_id });
                });

            migrationBuilder.CreateTable(
                name: "appointment_event",
                schema: "reception",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    appointment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    previous_sequence = table.Column<int>(type: "integer", nullable: true),
                    from_status = table.Column<string>(type: "text", nullable: true),
                    to_status = table.Column<string>(type: "text", nullable: false),
                    cause = table.Column<string>(type: "text", nullable: false),
                    service_date = table.Column<DateOnly>(type: "date", nullable: false),
                    start_time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    duration_minutes = table.Column<int>(type: "integer", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attending_physician = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "text", nullable: false),
                    memo = table.Column<string>(type: "text", nullable: true),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cancel_reason_kind = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_appointment_event", x => x.id);
                    table.UniqueConstraint("ak_appointment_event_tenant_id_appointment_id_sequence", x => new { x.tenant_id, x.appointment_id, x.sequence });
                    table.UniqueConstraint("ak_appointment_event_tenant_id_appointment_id_sequence_to_stat", x => new { x.tenant_id, x.appointment_id, x.sequence, x.to_status });
                    table.UniqueConstraint("ak_appointment_event_tenant_id_appointment_id_sequence_to_stat1", x => new { x.tenant_id, x.appointment_id, x.sequence, x.to_status, x.service_date });
                    table.CheckConstraint("ck_appointment_event_cancel_reason_kind", "cancel_reason_kind IN ('patient_request','clinic','entered_in_error','other')");
                    table.CheckConstraint("ck_appointment_event_cancel_reason_kind_presence", "(cause = 'cancelled') = (cancel_reason_kind IS NOT NULL)");
                    table.CheckConstraint("ck_appointment_event_cause", "(from_status IS NULL AND cause = 'created' AND to_status = 'booked') OR (from_status IS NOT NULL AND (cause, from_status, to_status) IN (('arrived', 'booked', 'arrived'), ('cancelled', 'booked', 'cancelled'), ('changed', 'booked', 'booked'), ('encounter_cancelled', 'arrived', 'booked'), ('fulfilled', 'arrived', 'fulfilled'), ('marked_noshow', 'booked', 'noshow'), ('noshow_reverted', 'noshow', 'booked')))");
                    table.CheckConstraint("ck_appointment_event_duration", "duration_minutes BETWEEN 5 AND 480");
                    table.CheckConstraint("ck_appointment_event_encounter", "(to_status IN ('arrived','fulfilled')) = (encounter_id IS NOT NULL)");
                    table.CheckConstraint("ck_appointment_event_from_status", "(previous_sequence IS NULL) = (from_status IS NULL)");
                    table.CheckConstraint("ck_appointment_event_kind", "kind IN ('consultation','test_only','nutrition_guidance')");
                    table.CheckConstraint("ck_appointment_event_memo", "memo IS NULL OR char_length(memo) BETWEEN 1 AND 500");
                    table.CheckConstraint("ck_appointment_event_other_reason", "cancel_reason_kind IS DISTINCT FROM 'other' OR reason IS NOT NULL");
                    table.CheckConstraint("ck_appointment_event_previous_sequence", "(sequence = 1 AND previous_sequence IS NULL) OR (sequence > 1 AND previous_sequence IS NOT NULL AND previous_sequence = sequence - 1)");
                    table.CheckConstraint("ck_appointment_event_reason", "reason IS NULL OR char_length(reason) BETWEEN 1 AND 200");
                    table.CheckConstraint("ck_appointment_event_reason_cause", "reason IS NULL OR cause IN ('cancelled','noshow_reverted','changed')");
                    table.CheckConstraint("ck_appointment_event_sequence", "sequence >= 1");
                    table.CheckConstraint("ck_appointment_event_start_time", "date_part('second', start_time) = 0");
                    table.CheckConstraint("ck_appointment_event_to_status", "to_status IN ('booked','arrived','fulfilled','noshow','cancelled')");
                    table.ForeignKey(
                        name: "fk_appointment_event_appointment_tenant_id_appointment_id",
                        columns: x => new { x.tenant_id, x.appointment_id },
                        principalSchema: "reception",
                        principalTable: "appointment",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_appointment_event_department_tenant_id_department_id",
                        columns: x => new { x.tenant_id, x.department_id },
                        principalSchema: "reception",
                        principalTable: "department",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "appointment_state",
                schema: "reception",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    appointment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    service_date = table.Column<DateOnly>(type: "date", nullable: false),
                    last_sequence = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_appointment_state", x => new { x.tenant_id, x.appointment_id });
                    table.ForeignKey(
                        name: "fk_appointment_state_appointment_event_tenant_id_appointment_i",
                        columns: x => new { x.tenant_id, x.appointment_id, x.last_sequence, x.status, x.service_date },
                        principalSchema: "reception",
                        principalTable: "appointment_event",
                        principalColumns: ColumnsTenantIdAppointmentIdSequenceToStatusServiceDate,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_appointment_state_appointment_tenant_id_appointment_id",
                        columns: x => new { x.tenant_id, x.appointment_id },
                        principalSchema: "reception",
                        principalTable: "appointment",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_appointment_tenant_id_created_by_create_request_id",
                schema: "reception",
                table: "appointment",
                columns: ColumnsTenantIdCreatedByCreateRequestId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_appointment_tenant_id_patient_id",
                schema: "reception",
                table: "appointment",
                columns: ColumnsTenantIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_appointment_event_tenant_id_department_id",
                schema: "reception",
                table: "appointment_event",
                columns: ColumnsTenantIdDepartmentId);

            migrationBuilder.CreateIndex(
                name: "ix_appointment_state_tenant_id_appointment_id_last_sequence_st",
                schema: "reception",
                table: "appointment_state",
                columns: ColumnsTenantIdAppointmentIdLastSequenceStatusServiceDate);

            migrationBuilder.CreateIndex(
                name: "ix_appointment_state_tenant_id_service_date",
                schema: "reception",
                table: "appointment_state",
                columns: ColumnsTenantIdServiceDate);

            // 出来事のつながり（docs/specs/appointments.md 5.2節）：前の出来事の「次の状態」が、この出来事の「前の状態」と一致する。
            // 1件目は previous_sequence が NULL なので照らされない（MATCH SIMPLE）。2件目以降は CHECK が previous_sequence と from_status を非NULL にする。
            migrationBuilder.Sql("""
                ALTER TABLE reception.appointment_event
                  ADD CONSTRAINT fk_appointment_event_previous FOREIGN KEY (tenant_id, appointment_id, previous_sequence, from_status)
                  REFERENCES reception.appointment_event (tenant_id, appointment_id, sequence, to_status) ON DELETE RESTRICT;
                """);

            // 来院・受診済みの出来事は受付を指す（5.2節）。T-1 では同じ医療機関の受付であることだけを守る。
            // T-2（受付との結び付け）で、受付の appointment_id を足し、(tenant_id, encounter_id, appointment_id) → reception.encounter (tenant_id, id, appointment_id)
            // に変える（その予約から作った受付だけを指せるようにする。HZ-204 の (a)）。
            migrationBuilder.Sql("""
                ALTER TABLE reception.appointment_event
                  ADD CONSTRAINT fk_appointment_event_encounter FOREIGN KEY (tenant_id, encounter_id)
                  REFERENCES reception.encounter (tenant_id, id) ON DELETE RESTRICT;
                """);

            // いまの状態の行が誰の（どの医療機関・どの予約の）ものかを決める列は書き換えさせない（encounter_state と同じ形。5.1節）。
            // 所有者が置く関数で、SECURITY INVOKER のまま。独自の SQLSTATE（ReceptionModule.GuardTriggerSqlState）。文言に値を入れない。
            migrationBuilder.Sql("""
                CREATE FUNCTION reception.appointment_state_keep_identity() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.appointment_id IS DISTINCT FROM OLD.appointment_id THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = 'reception.appointment_state の tenant_id・appointment_id は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER appointment_state_keep_identity
                BEFORE UPDATE ON reception.appointment_state
                FOR EACH ROW EXECUTE FUNCTION reception.appointment_state_keep_identity();
                """);

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
            foreach (var table in AppointmentTables)
            {
                migrationBuilder.EnableTenantIsolation("reception", table);
            }

            // 実行用の利用者の権限（5.1節の表）。表単位で与え、列単位の付与はしない。DELETE はどの表にも与えない。
            migrationBuilder.Sql("GRANT SELECT, INSERT ON reception.appointment TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON reception.appointment_event TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON reception.appointment_state TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS appointment_state_keep_identity ON reception.appointment_state;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS reception.appointment_state_keep_identity();");
            migrationBuilder.Sql("ALTER TABLE reception.appointment_event DROP CONSTRAINT IF EXISTS fk_appointment_event_previous;");
            migrationBuilder.Sql("ALTER TABLE reception.appointment_event DROP CONSTRAINT IF EXISTS fk_appointment_event_encounter;");

            migrationBuilder.DropTable(
                name: "appointment_state",
                schema: "reception");

            migrationBuilder.DropTable(
                name: "appointment_event",
                schema: "reception");

            migrationBuilder.DropTable(
                name: "appointment",
                schema: "reception");
        }
    }
}
