using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.CareSupport.Migrations
{
    /// <inheritdoc />
    public partial class InitialCareSupport : Migration
    {
        private static readonly string[] ColumnsTenantIdClientRequestId = ["tenant_id", "client_request_id"];

        private static readonly string[] ColumnsTenantIdEnrollmentIdPatientKeySystemPatientKeyValue = ["tenant_id", "enrollment_id", "patient_key_system", "patient_key_value"];

        private static readonly string[] ColumnsTenantIdEnteredInErrorOf = ["tenant_id", "entered_in_error_of"];

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdIdPatientKeySystemPatientKeyValue = ["tenant_id", "id", "patient_key_system", "patient_key_value"];

        private static readonly string[] ColumnsTenantIdKeyRevision = ["tenant_id", "key", "revision"];

        private static readonly string[] ColumnsTenantIdPatientKeySystemPatientKeyValueKind = ["tenant_id", "patient_key_system", "patient_key_value", "kind"];

        private static readonly string[] ColumnsTenantIdPatientKeySystemPatientKeyValueProgram = ["tenant_id", "patient_key_system", "patient_key_value", "program"];

        private static readonly string[] ColumnsTenantIdRunAt = ["tenant_id", "run_at"];

        private static readonly string[] ColumnsTenantIdStatusAssigneeStaffId = ["tenant_id", "status", "assignee_staff_id"];

        private static readonly string[] ColumnsTenantIdTaskIdChangedAt = ["tenant_id", "task_id", "changed_at"];

        private static readonly string[] ColumnsTenantIdTaskIdEnteredInErrorOf = ["tenant_id", "task_id", "entered_in_error_of"];

        private static readonly string[] ColumnsTenantIdTaskIdId = ["tenant_id", "task_id", "id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "care");

            migrationBuilder.CreateTable(
                name: "enrollment",
                schema: "care",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_key_system = table.Column<string>(type: "text", nullable: false),
                    patient_key_value = table.Column<string>(type: "text", nullable: false),
                    program = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    primary_staff_id = table.Column<Guid>(type: "uuid", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_by = table.Column<Guid>(type: "uuid", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_by = table.Column<Guid>(type: "uuid", nullable: true),
                    end_reason = table.Column<string>(type: "text", nullable: true),
                    end_note = table.Column<string>(type: "text", nullable: true),
                    last_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    last_source_state = table.Column<string>(type: "text", nullable: true),
                    source_state_since_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    still_matching_closed_task_id = table.Column<Guid>(type: "uuid", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_enrollment", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_enrollment_tenant_id_id_patient_key_system_patient_key_value", x => new { x.tenant_id, x.id, x.patient_key_system, x.patient_key_value });
                    table.CheckConstraint("ck_enrollment_end_note", "end_note IS NULL OR char_length(btrim(end_note)) BETWEEN 1 AND 2000");
                    table.CheckConstraint("ck_enrollment_end_reason", "end_reason IS NULL OR end_reason IN ('transferred','deceased','other')");
                    table.CheckConstraint("ck_enrollment_ended_columns", "(status = 'ended' AND ended_at IS NOT NULL AND ended_by IS NOT NULL AND end_reason IS NOT NULL) OR (status = 'active' AND ended_at IS NULL AND ended_by IS NULL AND end_reason IS NULL AND end_note IS NULL)");
                    table.CheckConstraint("ck_enrollment_last_run", "(last_source_state IS NULL) = (last_run_id IS NULL)");
                    table.CheckConstraint("ck_enrollment_patient_key", "char_length(patient_key_system) BETWEEN 1 AND 200 AND patient_key_value ~ '^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$'");
                    table.CheckConstraint("ck_enrollment_program", "program IN ('diabetes')");
                    table.CheckConstraint("ck_enrollment_source_state", "last_source_state IS NULL OR last_source_state IN ('readable','not_found','ambiguous','inactive','deceased','key_system_mismatch','malformed')");
                    table.CheckConstraint("ck_enrollment_source_state_since", "(last_source_state IS NULL) = (source_state_since_run_id IS NULL)");
                    table.CheckConstraint("ck_enrollment_status", "status IN ('active','ended')");
                    table.CheckConstraint("ck_enrollment_version", "version >= 1");
                });

            migrationBuilder.CreateTable(
                name: "extraction_run",
                schema: "care",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    as_of_date = table.Column<DateOnly>(type: "date", nullable: false),
                    run_by = table.Column<Guid>(type: "uuid", nullable: false),
                    overdue_days = table.Column<int>(type: "integer", nullable: true),
                    since_last_visit_days = table.Column<int>(type: "integer", nullable: true),
                    early_window_days = table.Column<int>(type: "integer", nullable: true),
                    repick_after_close_days = table.Column<int>(type: "integer", nullable: true),
                    failsafe_setting_keys = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    visit_classes = table.Column<string[]>(type: "text[]", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    enrolled_count = table.Column<int>(type: "integer", nullable: false),
                    created_count = table.Column<int>(type: "integer", nullable: false),
                    already_open_count = table.Column<int>(type: "integer", nullable: false),
                    suppressed_count = table.Column<int>(type: "integer", nullable: false),
                    unreadable_count = table.Column<int>(type: "integer", nullable: false),
                    out_of_scope_count = table.Column<int>(type: "integer", nullable: false),
                    not_matching_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_extraction_run", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_extraction_run_counts", "enrolled_count >= 0 AND created_count >= 0 AND already_open_count >= 0 AND suppressed_count >= 0 AND unreadable_count >= 0 AND out_of_scope_count >= 0 AND not_matching_count >= 0");
                    table.CheckConstraint("ck_extraction_run_days", "(overdue_days IS NULL OR overdue_days BETWEEN 1 AND 365) AND (since_last_visit_days IS NULL OR since_last_visit_days BETWEEN 1 AND 365) AND (early_window_days IS NULL OR early_window_days BETWEEN 1 AND 30) AND (repick_after_close_days IS NULL OR repick_after_close_days BETWEEN 1 AND 365)");
                    table.CheckConstraint("ck_extraction_run_failed_counts", "outcome = 'completed' OR (created_count + already_open_count + suppressed_count + unreadable_count + out_of_scope_count + not_matching_count) = 0");
                    table.CheckConstraint("ck_extraction_run_outcome", "outcome IN ('completed','source_failed')");
                });

            migrationBuilder.CreateTable(
                name: "setting",
                schema: "care",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "text", nullable: false),
                    value = table.Column<string>(type: "jsonb", nullable: true),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_setting", x => new { x.tenant_id, x.key });
                    table.CheckConstraint("ck_setting_key", "key ~ '^care\\.[a-z0-9_.]{1,100}$'");
                    table.CheckConstraint("ck_setting_revision", "revision >= 1");
                });

            migrationBuilder.CreateTable(
                name: "setting_change",
                schema: "care",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "text", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    old_value = table.Column<string>(type: "text", nullable: true),
                    value = table.Column<string>(type: "jsonb", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_setting_change", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_setting_change_key", "key ~ '^care\\.[a-z0-9_.]{1,100}$'");
                    table.CheckConstraint("ck_setting_change_reason", "char_length(btrim(reason)) BETWEEN 1 AND 500");
                    table.CheckConstraint("ck_setting_change_revision", "revision >= 1");
                });

            migrationBuilder.CreateTable(
                name: "task",
                schema: "care",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    enrollment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_key_system = table.Column<string>(type: "text", nullable: false),
                    patient_key_value = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    assignee_staff_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fact_fingerprint = table.Column<string>(type: "text", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: true),
                    outcome_appointment_ref = table.Column<string>(type: "text", nullable: true),
                    cancel_reason = table.Column<string>(type: "text", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    close_note = table.Column<string>(type: "text", nullable: true),
                    last_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    last_match_state = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_task", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_task_cancel_reason", "((status = 'cancelled') = (cancel_reason IS NOT NULL)) AND (cancel_reason IS NULL OR cancel_reason IN ('created_in_error','duplicate','other'))");
                    table.CheckConstraint("ck_task_close_note", "close_note IS NULL OR char_length(btrim(close_note)) BETWEEN 1 AND 2000");
                    table.CheckConstraint("ck_task_closed_columns", "(status = 'open' AND closed_at IS NULL AND closed_by IS NULL AND close_note IS NULL) OR (status <> 'open' AND closed_at IS NOT NULL AND closed_by IS NOT NULL)");
                    table.CheckConstraint("ck_task_fingerprint", "char_length(fact_fingerprint) BETWEEN 1 AND 400");
                    table.CheckConstraint("ck_task_kind", "kind IN ('missed_visit_follow_up')");
                    table.CheckConstraint("ck_task_last_run", "(last_match_state IS NULL) = (last_run_id IS NULL)");
                    table.CheckConstraint("ck_task_match_state", "last_match_state IS NULL OR last_match_state IN ('matching','no_longer_matching','out_of_scope','unreadable')");
                    table.CheckConstraint("ck_task_outcome", "((status = 'done') = (outcome IS NOT NULL)) AND (outcome IS NULL OR outcome IN ('appointment_booked','transferred','unreachable','other'))");
                    table.CheckConstraint("ck_task_outcome_appointment", "(outcome IS NOT DISTINCT FROM 'appointment_booked') = (outcome_appointment_ref IS NOT NULL) AND (outcome_appointment_ref IS NULL OR outcome_appointment_ref ~ '^[0-9A-Za-z][0-9A-Za-z:._-]{0,127}$')");
                    table.CheckConstraint("ck_task_patient_key", "char_length(patient_key_system) BETWEEN 1 AND 200 AND patient_key_value ~ '^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$'");
                    table.CheckConstraint("ck_task_status", "status IN ('open','done','cancelled')");
                    table.CheckConstraint("ck_task_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_task_enrollment_tenant_id_enrollment_id_patient_key_system_",
                        columns: x => new { x.tenant_id, x.enrollment_id, x.patient_key_system, x.patient_key_value },
                        principalSchema: "care",
                        principalTable: "enrollment",
                        principalColumns: ColumnsTenantIdIdPatientKeySystemPatientKeyValue,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "contact_attempt",
                schema: "care",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entry_kind = table.Column<string>(type: "text", nullable: false),
                    client_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    method = table.Column<string>(type: "text", nullable: true),
                    result = table.Column<string>(type: "text", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    entered_in_error_of = table.Column<Guid>(type: "uuid", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_contact_attempt", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_contact_attempt_tenant_id_task_id_id", x => new { x.tenant_id, x.task_id, x.id });
                    table.CheckConstraint("ck_contact_attempt_attempted_at", "attempted_at IS NULL OR attempted_at <= recorded_at");
                    table.CheckConstraint("ck_contact_attempt_columns", "(entry_kind = 'attempt' AND attempted_at IS NOT NULL AND method IS NOT NULL AND result IS NOT NULL AND entered_in_error_of IS NULL) OR (entry_kind = 'retraction' AND entered_in_error_of IS NOT NULL AND note IS NOT NULL AND attempted_at IS NULL AND method IS NULL AND result IS NULL)");
                    table.CheckConstraint("ck_contact_attempt_entry_kind", "entry_kind IN ('attempt','retraction')");
                    table.CheckConstraint("ck_contact_attempt_method", "method IS NULL OR method IN ('phone','letter','in_person','other')");
                    table.CheckConstraint("ck_contact_attempt_not_self", "entered_in_error_of IS NULL OR entered_in_error_of <> id");
                    table.CheckConstraint("ck_contact_attempt_note", "note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 2000");
                    table.CheckConstraint("ck_contact_attempt_result", "result IS NULL OR result IN ('reached','not_reached','message_left','wrong_number','other')");
                    table.ForeignKey(
                        name: "fk_contact_attempt_contact_attempt_tenant_id_task_id_entered_i",
                        columns: x => new { x.tenant_id, x.task_id, x.entered_in_error_of },
                        principalSchema: "care",
                        principalTable: "contact_attempt",
                        principalColumns: ColumnsTenantIdTaskIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_contact_attempt_task_tenant_id_task_id",
                        columns: x => new { x.tenant_id, x.task_id },
                        principalSchema: "care",
                        principalTable: "task",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "task_assignment",
                schema: "care",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_staff_id = table.Column<Guid>(type: "uuid", nullable: true),
                    to_staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    memo = table.Column<string>(type: "text", nullable: true),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_task_assignment", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_task_assignment_handoff", "(kind = 'handoff') = (from_staff_id IS NOT NULL)");
                    table.CheckConstraint("ck_task_assignment_kind", "kind IN ('assign','handoff','auto')");
                    table.CheckConstraint("ck_task_assignment_memo", "memo IS NULL OR char_length(btrim(memo)) BETWEEN 1 AND 2000");
                    table.ForeignKey(
                        name: "fk_task_assignment_task_tenant_id_task_id",
                        columns: x => new { x.tenant_id, x.task_id },
                        principalSchema: "care",
                        principalTable: "task",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "task_trigger",
                schema: "care",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<int>(type: "integer", nullable: false),
                    condition_kind = table.Column<string>(type: "text", nullable: false),
                    reference_basis = table.Column<string>(type: "text", nullable: false),
                    reference_ref = table.Column<string>(type: "text", nullable: true),
                    reference_date = table.Column<DateOnly>(type: "date", nullable: false),
                    threshold_days = table.Column<int>(type: "integer", nullable: false),
                    elapsed_days = table.Column<int>(type: "integer", nullable: false),
                    as_of_date = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_task_trigger", x => new { x.tenant_id, x.task_id, x.seq });
                    table.CheckConstraint("ck_task_trigger_basis", "reference_basis IN ('appointment','last_visit','no_visit_in_lookback')");
                    table.CheckConstraint("ck_task_trigger_condition", "condition_kind IN ('appointment_overdue','since_last_visit')");
                    table.CheckConstraint("ck_task_trigger_condition_basis", "(condition_kind = 'appointment_overdue') = (reference_basis = 'appointment')");
                    table.CheckConstraint("ck_task_trigger_days", "threshold_days > 0 AND elapsed_days >= threshold_days");
                    table.CheckConstraint("ck_task_trigger_reference", "(reference_basis IN ('appointment','last_visit')) = (reference_ref IS NOT NULL) AND (reference_ref IS NULL OR reference_ref ~ '^[0-9A-Za-z][0-9A-Za-z:._-]{0,127}$')");
                    table.CheckConstraint("ck_task_trigger_seq", "seq >= 1");
                    table.ForeignKey(
                        name: "fk_task_trigger_task_tenant_id_task_id",
                        columns: x => new { x.tenant_id, x.task_id },
                        principalSchema: "care",
                        principalTable: "task",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_contact_attempt_tenant_id_client_request_id",
                schema: "care",
                table: "contact_attempt",
                columns: ColumnsTenantIdClientRequestId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_contact_attempt_tenant_id_task_id_entered_in_error_of",
                schema: "care",
                table: "contact_attempt",
                columns: ColumnsTenantIdTaskIdEnteredInErrorOf);

            migrationBuilder.CreateIndex(
                name: "ux_contact_attempt_one_retraction",
                schema: "care",
                table: "contact_attempt",
                columns: ColumnsTenantIdEnteredInErrorOf,
                unique: true,
                filter: "entered_in_error_of IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_enrollment_active_per_patient_program",
                schema: "care",
                table: "enrollment",
                columns: ColumnsTenantIdPatientKeySystemPatientKeyValueProgram,
                unique: true,
                filter: "status = 'active'");

            migrationBuilder.CreateIndex(
                name: "ix_extraction_run_tenant_id_run_at",
                schema: "care",
                table: "extraction_run",
                columns: ColumnsTenantIdRunAt);

            migrationBuilder.CreateIndex(
                name: "ix_setting_change_tenant_id_key_revision",
                schema: "care",
                table: "setting_change",
                columns: ColumnsTenantIdKeyRevision,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_task_tenant_id_enrollment_id_patient_key_system_patient_key",
                schema: "care",
                table: "task",
                columns: ColumnsTenantIdEnrollmentIdPatientKeySystemPatientKeyValue);

            migrationBuilder.CreateIndex(
                name: "ix_task_tenant_id_status_assignee_staff_id",
                schema: "care",
                table: "task",
                columns: ColumnsTenantIdStatusAssigneeStaffId);

            migrationBuilder.CreateIndex(
                name: "ux_task_open_per_patient_kind",
                schema: "care",
                table: "task",
                columns: ColumnsTenantIdPatientKeySystemPatientKeyValueKind,
                unique: true,
                filter: "status = 'open'");

            migrationBuilder.CreateIndex(
                name: "ix_task_assignment_tenant_id_task_id_changed_at",
                schema: "care",
                table: "task_assignment",
                columns: ColumnsTenantIdTaskIdChangedAt);

            // care.extraction_run を指す外部キーは遅らせて照らす（docs/specs/care-followup.md 5.2節）。抽出は、作業を ON CONFLICT DO NOTHING で入れた結果を
            // 見てから件数が決まるので、実行の行をトランザクションの最後に1度だけ INSERT する。照らすのはコミットのときで、実行の行のない作業・登録はコミットできない。
            // EF Core は遅らせる外部キーを作れないので、ここで SQL で書く（目録の試験で condeferrable・condeferred を確かめる）。
            foreach (var (table, column) in RunReferences)
            {
                migrationBuilder.Sql(
                    $"ALTER TABLE care.{table} ADD CONSTRAINT fk_{table}_{column}_extraction_run FOREIGN KEY (tenant_id, {column}) " +
                    "REFERENCES care.extraction_run (tenant_id, id) DEFERRABLE INITIALLY DEFERRED;");
            }

            // 閉じた後も条件に当たり続けている患者の、その閉じた作業（台帳の側に持つ。6.4節）。作業は台帳を指し、台帳はこの列で作業を指す（循環するので SQL で足す）。
            migrationBuilder.Sql(
                "ALTER TABLE care.enrollment ADD CONSTRAINT fk_enrollment_still_matching_closed_task FOREIGN KEY (tenant_id, still_matching_closed_task_id) " +
                "REFERENCES care.task (tenant_id, id) DEFERRABLE INITIALLY DEFERRED;");

            // 閉じた作業（done・cancelled）は開いた状態に戻さず、書き換えない（5.2節）。zero_app に UPDATE を与えるので、表の権限だけでは守れない。
            // 誰の作業か（医療機関・台帳・患者の鍵・種類）と、作ったときの記録も書き換えさせない。
            // 所有者が置く関数で、SECURITY INVOKER のまま。zero_app に EXECUTE を与えない（トリガーから呼ばれる関数は、発火のときに EXECUTE を確かめない）。
            // 文言に値を入れない（例外がログに出るため）。独自の SQLSTATE で、主キー・外部キー・CHECK の誤りと見分ける。
            migrationBuilder.Sql("""
                CREATE FUNCTION care.task_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF OLD.status <> 'open' THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC001', MESSAGE = 'care.task の閉じた作業は書き換えられません';
                    END IF;
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.id IS DISTINCT FROM OLD.id OR NEW.enrollment_id IS DISTINCT FROM OLD.enrollment_id
                       OR NEW.patient_key_system IS DISTINCT FROM OLD.patient_key_system OR NEW.patient_key_value IS DISTINCT FROM OLD.patient_key_value
                       OR NEW.kind IS DISTINCT FROM OLD.kind OR NEW.created_at IS DISTINCT FROM OLD.created_at
                       OR NEW.created_by_run_id IS DISTINCT FROM OLD.created_by_run_id OR NEW.fact_fingerprint IS DISTINCT FROM OLD.fact_fingerprint THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC002', MESSAGE = 'care.task の誰の作業か・作ったときの記録は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("CREATE TRIGGER task_guard BEFORE UPDATE ON care.task FOR EACH ROW EXECUTE FUNCTION care.task_guard();");

            // 終えた台帳の登録は書き換えない。誰の登録か（医療機関・患者の鍵・管理の種類）と、始めた記録も書き換えさせない。
            migrationBuilder.Sql("""
                CREATE FUNCTION care.enrollment_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF OLD.status <> 'active' THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC003', MESSAGE = 'care.enrollment の終えた登録は書き換えられません';
                    END IF;
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.id IS DISTINCT FROM OLD.id
                       OR NEW.patient_key_system IS DISTINCT FROM OLD.patient_key_system OR NEW.patient_key_value IS DISTINCT FROM OLD.patient_key_value
                       OR NEW.program IS DISTINCT FROM OLD.program OR NEW.started_at IS DISTINCT FROM OLD.started_at OR NEW.started_by IS DISTINCT FROM OLD.started_by THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC004', MESSAGE = 'care.enrollment の誰の登録か・始めた記録は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("CREATE TRIGGER enrollment_guard BEFORE UPDATE ON care.enrollment FOR EACH ROW EXECUTE FUNCTION care.enrollment_guard();");

            // 連絡の試みの INSERT の守り（5.2節）：閉じた作業には attempt を追記できない（retraction は閉じた作業にも追記できる）。
            // 誤記の印の先が印の行（retraction）であることを拒む（外部キーでは種類を照らせないため）。
            migrationBuilder.Sql("""
                CREATE FUNCTION care.contact_attempt_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW.entry_kind = 'attempt' AND EXISTS (
                        SELECT 1 FROM care.task t WHERE t.tenant_id = NEW.tenant_id AND t.id = NEW.task_id AND t.status <> 'open') THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC005', MESSAGE = 'care.contact_attempt：閉じた作業には連絡の試みを追記できません';
                    END IF;
                    IF NEW.entry_kind = 'retraction' AND EXISTS (
                        SELECT 1 FROM care.contact_attempt c
                        WHERE c.tenant_id = NEW.tenant_id AND c.task_id = NEW.task_id AND c.id = NEW.entered_in_error_of AND c.entry_kind = 'retraction') THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC006', MESSAGE = 'care.contact_attempt：誤記の印には印を付けられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("CREATE TRIGGER contact_attempt_guard BEFORE INSERT ON care.contact_attempt FOR EACH ROW EXECUTE FUNCTION care.contact_attempt_guard();");

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
            foreach (var table in IsolatedTables)
            {
                migrationBuilder.EnableTenantIsolation("care", table);
            }

            // 実行用の利用者の権限（care-followup.md 5.2節）。表単位で与え、列単位の付与はしない。DELETE はどの表にも与えない。
            migrationBuilder.Sql("GRANT USAGE ON SCHEMA care TO zero_app;");
            foreach (var table in AppendOnlyTables)
            {
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON care.{table} TO zero_app;");
            }

            foreach (var table in UpdatableTables)
            {
                migrationBuilder.Sql($"GRANT SELECT, INSERT, UPDATE ON care.{table} TO zero_app;");
            }
        }

        /// <summary>care.extraction_run を指す外部キー（表と列）。</summary>
        private static readonly (string Table, string Column)[] RunReferences =
            [("task", "created_by_run_id"), ("task", "last_run_id"), ("enrollment", "last_run_id"), ("enrollment", "source_state_since_run_id")];

        /// <summary>医療機関で分ける表（このモジュールのすべての表）。</summary>
        private static readonly string[] IsolatedTables =
            ["enrollment", "extraction_run", "task", "task_trigger", "task_assignment", "contact_attempt", "setting", "setting_change"];

        /// <summary>追記だけの表。</summary>
        private static readonly string[] AppendOnlyTables = ["extraction_run", "task_trigger", "task_assignment", "contact_attempt", "setting_change"];

        /// <summary>UPDATE を与える表（台帳の状態・作業の状態・設定のいまの値）。</summary>
        private static readonly string[] UpdatableTables = ["enrollment", "task", "setting"];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS contact_attempt_guard ON care.contact_attempt;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS enrollment_guard ON care.enrollment;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS task_guard ON care.task;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS care.contact_attempt_guard();");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS care.enrollment_guard();");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS care.task_guard();");
            migrationBuilder.Sql("ALTER TABLE care.enrollment DROP CONSTRAINT IF EXISTS fk_enrollment_still_matching_closed_task;");
            foreach (var (table, column) in RunReferences)
            {
                migrationBuilder.Sql($"ALTER TABLE care.{table} DROP CONSTRAINT IF EXISTS fk_{table}_{column}_extraction_run;");
            }
            migrationBuilder.DropTable(
                name: "contact_attempt",
                schema: "care");

            migrationBuilder.DropTable(
                name: "extraction_run",
                schema: "care");

            migrationBuilder.DropTable(
                name: "setting",
                schema: "care");

            migrationBuilder.DropTable(
                name: "setting_change",
                schema: "care");

            migrationBuilder.DropTable(
                name: "task_assignment",
                schema: "care");

            migrationBuilder.DropTable(
                name: "task_trigger",
                schema: "care");

            migrationBuilder.DropTable(
                name: "task",
                schema: "care");

            migrationBuilder.DropTable(
                name: "enrollment",
                schema: "care");
        }
    }
}
