using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Reception.Migrations
{
    /// <inheritdoc />
    public partial class InitialReception : Migration
    {
        private static readonly string[] ColumnsTenantIdAcceptedByCreateRequestId = ["tenant_id", "accepted_by", "create_request_id"];

        private static readonly string[] ColumnsTenantIdCode = ["tenant_id", "code"];

        private static readonly string[] ColumnsTenantIdDepartmentId = ["tenant_id", "department_id"];

        private static readonly string[] ColumnsTenantIdEncounterIdLastSequenceStatus = ["tenant_id", "encounter_id", "last_sequence", "status"];

        private static readonly string[] ColumnsTenantIdEncounterIdSequenceToStatus = ["tenant_id", "encounter_id", "sequence", "to_status"];

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdPatientIdServiceDate = ["tenant_id", "patient_id", "service_date"];

        private static readonly string[] ColumnsTenantIdServiceDate = ["tenant_id", "service_date"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "reception");

            migrationBuilder.CreateTable(
                name: "department",
                schema: "reception",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    display_order = table.Column<int>(type: "integer", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_department", x => x.id);
                    table.UniqueConstraint("ak_department_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_department_code", "code ~ '^[0-9A-Za-z]{1,10}$'");
                    table.CheckConstraint("ck_department_name", "char_length(name) BETWEEN 1 AND 40");
                });

            migrationBuilder.CreateTable(
                name: "patient_day",
                schema: "reception",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_date = table.Column<DateOnly>(type: "date", nullable: false),
                    encounter_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patient_day", x => new { x.tenant_id, x.patient_id, x.service_date });
                    table.CheckConstraint("ck_patient_day_encounter_count", "encounter_count >= 0");
                });

            migrationBuilder.CreateTable(
                name: "encounter",
                schema: "reception",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_date = table.Column<DateOnly>(type: "date", nullable: false),
                    accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    accepted_by = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attending_physician = table.Column<Guid>(type: "uuid", nullable: false),
                    visit_kind = table.Column<string>(type: "text", nullable: false),
                    same_day_reason = table.Column<string>(type: "text", nullable: true),
                    identity_link_acknowledged = table.Column<bool>(type: "boolean", nullable: false),
                    create_request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_encounter", x => x.id);
                    table.UniqueConstraint("ak_encounter_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_encounter_tenant_id_id_patient_id", x => new { x.tenant_id, x.id, x.patient_id });
                    table.CheckConstraint("ck_encounter_same_day_reason", "same_day_reason IS NULL OR char_length(btrim(same_day_reason)) BETWEEN 1 AND 200");
                    table.CheckConstraint("ck_encounter_visit_kind", "visit_kind IN ('first','return')");
                    table.ForeignKey(
                        name: "fk_encounter_department_tenant_id_department_id",
                        columns: x => new { x.tenant_id, x.department_id },
                        principalSchema: "reception",
                        principalTable: "department",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "encounter_status_change",
                schema: "reception",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    from_status = table.Column<string>(type: "text", nullable: true),
                    to_status = table.Column<string>(type: "text", nullable: false),
                    cause = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true),
                    source_id = table.Column<Guid>(type: "uuid", nullable: true),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_encounter_status_change", x => x.id);
                    table.UniqueConstraint("ak_encounter_status_change_tenant_id_encounter_id_sequence", x => new { x.tenant_id, x.encounter_id, x.sequence });
                    table.UniqueConstraint("ak_encounter_status_change_tenant_id_encounter_id_sequence_to_", x => new { x.tenant_id, x.encounter_id, x.sequence, x.to_status });
                    table.CheckConstraint("ck_encounter_status_change_cause", "cause IN ('accepted','examination_started','record_finalized','billing_submitted','cancelled')");
                    table.CheckConstraint("ck_encounter_status_change_first", "(sequence = 1) = (from_status IS NULL)");
                    table.CheckConstraint("ck_encounter_status_change_from_status", "from_status IS NULL OR from_status IN ('accepted','in_examination','examination_finished','awaiting_billing','cancelled')");
                    table.CheckConstraint("ck_encounter_status_change_reason", "(cause = 'cancelled' AND reason IS NOT NULL AND char_length(btrim(reason)) BETWEEN 1 AND 200) OR (cause <> 'cancelled' AND reason IS NULL)");
                    table.CheckConstraint("ck_encounter_status_change_sequence", "sequence >= 1");
                    table.CheckConstraint("ck_encounter_status_change_source", "(cause IN ('record_finalized','billing_submitted')) = (source_id IS NOT NULL)");
                    table.CheckConstraint("ck_encounter_status_change_to_status", "to_status IN ('accepted','in_examination','examination_finished','awaiting_billing','cancelled')");
                    table.ForeignKey(
                        name: "fk_encounter_status_change_encounter_tenant_id_encounter_id",
                        columns: x => new { x.tenant_id, x.encounter_id },
                        principalSchema: "reception",
                        principalTable: "encounter",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "encounter_state",
                schema: "reception",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    last_sequence = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_encounter_state", x => new { x.tenant_id, x.encounter_id });
                    table.ForeignKey(
                        name: "fk_encounter_state_encounter_status_change_tenant_id_encounter",
                        columns: x => new { x.tenant_id, x.encounter_id, x.last_sequence, x.status },
                        principalSchema: "reception",
                        principalTable: "encounter_status_change",
                        principalColumns: ColumnsTenantIdEncounterIdSequenceToStatus,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_encounter_state_encounter_tenant_id_encounter_id",
                        columns: x => new { x.tenant_id, x.encounter_id },
                        principalSchema: "reception",
                        principalTable: "encounter",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_department_tenant_id_code",
                schema: "reception",
                table: "department",
                columns: ColumnsTenantIdCode,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_encounter_tenant_id_accepted_by_create_request_id",
                schema: "reception",
                table: "encounter",
                columns: ColumnsTenantIdAcceptedByCreateRequestId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_encounter_tenant_id_department_id",
                schema: "reception",
                table: "encounter",
                columns: ColumnsTenantIdDepartmentId);

            migrationBuilder.CreateIndex(
                name: "ix_encounter_tenant_id_patient_id_service_date",
                schema: "reception",
                table: "encounter",
                columns: ColumnsTenantIdPatientIdServiceDate);

            migrationBuilder.CreateIndex(
                name: "ix_encounter_tenant_id_service_date",
                schema: "reception",
                table: "encounter",
                columns: ColumnsTenantIdServiceDate);

            migrationBuilder.CreateIndex(
                name: "ix_encounter_state_tenant_id_encounter_id_last_sequence_status",
                schema: "reception",
                table: "encounter_state",
                columns: ColumnsTenantIdEncounterIdLastSequenceStatus);

            // 診療科の既定は有効（visit-flow.md 5.1節）。EF のモデルの既定値にしない（false を入れたときに既定値と見分けられないため）。
            migrationBuilder.Sql("ALTER TABLE reception.department ALTER COLUMN active SET DEFAULT true;");

            // いまの状態の行が誰の（どの医療機関・どの受付の）ものかを決める列は書き換えさせない（visit-flow.md 5節の共通の決まり、PR #251 の security の必須1の案(a)）。
            // 所有者が置く関数で、SECURITY INVOKER のまま。zero_app に EXECUTE を与えない（トリガーから呼ばれる関数は、発火のときに EXECUTE を確かめない）。
            // 独自の SQLSTATE（ReceptionModule.GuardTriggerSqlState）で、主キー・外部キー・行単位のセキュリティの誤りと見分ける。
            // 文言に値を入れない（例外がログに出るため）。
            migrationBuilder.Sql("""
                CREATE FUNCTION reception.encounter_state_keep_identity() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.encounter_id IS DISTINCT FROM OLD.encounter_id THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = 'reception.encounter_state の tenant_id・encounter_id は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER encounter_state_keep_identity
                BEFORE UPDATE ON reception.encounter_state
                FOR EACH ROW EXECUTE FUNCTION reception.encounter_state_keep_identity();
                """);

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
            foreach (var table in IsolatedTables)
            {
                migrationBuilder.EnableTenantIsolation("reception", table);
            }

            // 実行用の利用者の権限（visit-flow.md 5.1節の表）。表単位で与え、列単位の付与はしない。DELETE はどの表にも与えない。
            // 追記だけの表（encounter・encounter_status_change）は SELECT と INSERT だけ。
            migrationBuilder.Sql("GRANT USAGE ON SCHEMA reception TO zero_app;");
            foreach (var table in AppendOnlyTables)
            {
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON reception.{table} TO zero_app;");
            }

            foreach (var table in UpdatableTables)
            {
                migrationBuilder.Sql($"GRANT SELECT, INSERT, UPDATE ON reception.{table} TO zero_app;");
            }
        }

        /// <summary>医療機関で分ける表（このモジュールのすべての表）。</summary>
        private static readonly string[] IsolatedTables = ["department", "encounter", "encounter_status_change", "encounter_state", "patient_day"];

        /// <summary>追記だけの表（性格「確定版・保存期間あり」。visit-flow.md 5.1節）。</summary>
        private static readonly string[] AppendOnlyTables = ["encounter", "encounter_status_change"];

        /// <summary>UPDATE を与える表（診療科の一覧・いまの状態・同じ日のロック）。</summary>
        private static readonly string[] UpdatableTables = ["department", "encounter_state", "patient_day"];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS encounter_state_keep_identity ON reception.encounter_state;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS reception.encounter_state_keep_identity();");

            migrationBuilder.DropTable(
                name: "encounter_state",
                schema: "reception");

            migrationBuilder.DropTable(
                name: "patient_day",
                schema: "reception");

            migrationBuilder.DropTable(
                name: "encounter_status_change",
                schema: "reception");

            migrationBuilder.DropTable(
                name: "encounter",
                schema: "reception");

            migrationBuilder.DropTable(
                name: "department",
                schema: "reception");
        }
    }
}
