using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Patients.Migrations
{
    /// <inheritdoc />
    public partial class PatientBackground : Migration
    {
        private static readonly bool[] HeadDescending = [false, false, false, true];

        private static readonly string[] ColumnsTenantIdEntryId = ["tenant_id", "entry_id"];

        private static readonly string[] ColumnsTenantIdEntryIdPatientIdSection = ["tenant_id", "entry_id", "patient_id", "section"];

        private static readonly string[] ColumnsTenantIdEntryIdPrevVersionPrevStatus = ["tenant_id", "entry_id", "prev_version", "prev_status"];

        private static readonly string[] ColumnsTenantIdEntryIdVersionStatus = ["tenant_id", "entry_id", "version", "status"];

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdIdPatientIdSection = ["tenant_id", "id", "patient_id", "section"];

        private static readonly string[] ColumnsTenantIdPatientId = ["tenant_id", "patient_id"];

        private static readonly string[] ColumnsTenantIdPatientIdSection = ["tenant_id", "patient_id", "section"];

        private static readonly string[] ColumnsTenantIdPatientIdSectionPrevStateVersionPrevEventKindActiveEntriesBefore = ["tenant_id", "patient_id", "section", "prev_state_version", "prev_event_kind", "active_entries_before"];

        private static readonly string[] ColumnsTenantIdPatientIdSectionStateVersion = ["tenant_id", "patient_id", "section", "state_version"];

        private static readonly string[] ColumnsTenantIdPatientIdSectionStateVersionEventKindActiveEntriesAfter = ["tenant_id", "patient_id", "section", "state_version", "event_kind", "active_entries_after"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "background_entry",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_background_entry", x => x.id);
                    table.UniqueConstraint("ak_background_entry_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_background_entry_tenant_id_id_patient_id_section", x => new { x.tenant_id, x.id, x.patient_id, x.section });
                    table.UniqueConstraint("ak_background_entry_tenant_id_request_id", x => new { x.tenant_id, x.request_id });
                    table.CheckConstraint("ck_background_entry_section", "section IN ('allergy_drug','allergy_food','allergy_other','medical_history','outside_medication')");
                    table.ForeignKey(
                        name: "fk_background_entry_patient_tenant_id_patient_id",
                        columns: x => new { x.tenant_id, x.patient_id },
                        principalSchema: "patients",
                        principalTable: "patient",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "allergy_entry_version",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    cause = table.Column<string>(type: "text", nullable: false),
                    cause_code_system = table.Column<string>(type: "text", nullable: true),
                    cause_code = table.Column<string>(type: "text", nullable: true),
                    symptom = table.Column<string>(type: "text", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    change_kind = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    prev_version = table.Column<int>(type: "integer", nullable: true),
                    prev_status = table.Column<string>(type: "text", nullable: true),
                    retraction_reason = table.Column<string>(type: "text", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_allergy_entry_version", x => x.id);
                    table.UniqueConstraint("ak_allergy_entry_version_tenant_id_entry_id_version", x => new { x.tenant_id, x.entry_id, x.version });
                    table.UniqueConstraint("ak_allergy_entry_version_tenant_id_entry_id_version_status", x => new { x.tenant_id, x.entry_id, x.version, x.status });
                    table.UniqueConstraint("ak_allergy_entry_version_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_allergy_entry_version_cause", "char_length(btrim(cause)) >= 1 AND char_length(cause) <= 200");
                    table.CheckConstraint("ck_allergy_entry_version_cause_code", "(cause_code_system IS NULL) = (cause_code IS NULL)");
                    table.CheckConstraint("ck_allergy_entry_version_first", "(version = 1) = (prev_version IS NULL)");
                    table.CheckConstraint("ck_allergy_entry_version_prev_next", "prev_version IS NULL OR prev_version = version - 1");
                    table.CheckConstraint("ck_allergy_entry_version_prev_status", "(prev_version IS NULL) = (prev_status IS NULL)");
                    table.CheckConstraint("ck_allergy_entry_version_retraction_reason", "(status = 'retracted') = (retraction_reason IS NOT NULL)");
                    table.CheckConstraint("ck_allergy_entry_version_retraction_reason_text", "retraction_reason IS NULL OR char_length(btrim(retraction_reason)) BETWEEN 1 AND 500");
                    table.CheckConstraint("ck_allergy_entry_version_section", "section IN ('allergy_drug','allergy_food','allergy_other')");
                    table.CheckConstraint("ck_allergy_entry_version_status", "status IN ('active','retracted')");
                    table.CheckConstraint("ck_allergy_entry_version_symptom", "symptom IS NULL OR (char_length(btrim(symptom)) >= 1 AND char_length(symptom) <= 1000)");
                    table.CheckConstraint("ck_allergy_entry_version_transition", "(change_kind, status, coalesce(prev_status, 'none')) IN (('created','active','none'), ('corrected','active','active'), ('retracted','retracted','active'))");
                    table.CheckConstraint("ck_allergy_entry_version_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_allergy_entry_version_allergy_entry_version_tenant_id_entry",
                        columns: x => new { x.tenant_id, x.entry_id, x.prev_version, x.prev_status },
                        principalSchema: "patients",
                        principalTable: "allergy_entry_version",
                        principalColumns: ColumnsTenantIdEntryIdVersionStatus,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_allergy_entry_version_background_entry_tenant_id_entry_id_p",
                        columns: x => new { x.tenant_id, x.entry_id, x.patient_id, x.section },
                        principalSchema: "patients",
                        principalTable: "background_entry",
                        principalColumns: ColumnsTenantIdIdPatientIdSection,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "background_section_event",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    state_version = table.Column<int>(type: "integer", nullable: false),
                    event_kind = table.Column<string>(type: "text", nullable: false),
                    entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    prev_state_version = table.Column<int>(type: "integer", nullable: true),
                    prev_event_kind = table.Column<string>(type: "text", nullable: true),
                    active_entries_before = table.Column<int>(type: "integer", nullable: true),
                    active_entries_after = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_background_section_event", x => x.id);
                    table.UniqueConstraint("ak_background_section_event_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_background_section_event_tenant_id_patient_id_section_state", x => new { x.tenant_id, x.patient_id, x.section, x.state_version });
                    table.UniqueConstraint("ak_background_section_event_tenant_id_patient_id_section_state1", x => new { x.tenant_id, x.patient_id, x.section, x.state_version, x.event_kind, x.active_entries_after });
                    table.CheckConstraint("ck_background_section_event_active_after", "active_entries_after >= 0");
                    table.CheckConstraint("ck_background_section_event_count", "CASE event_kind\n    WHEN 'entry_created' THEN active_entries_after = coalesce(active_entries_before, 0) + 1\n    WHEN 'entry_retracted' THEN active_entries_after = coalesce(active_entries_before, 0) - 1\n    WHEN 'entry_discontinued' THEN active_entries_after = coalesce(active_entries_before, 0) - 1\n    WHEN 'discontinued_entry_retracted' THEN active_entries_after = coalesce(active_entries_before, 0)\n    WHEN 'none_confirmed' THEN coalesce(active_entries_before, 0) = 0 AND active_entries_after = 0\n    WHEN 'none_reconfirmed' THEN active_entries_after = 0 AND coalesce(prev_event_kind, 'none') IN ('none_confirmed','none_reconfirmed')\n    ELSE false\nEND");
                    table.CheckConstraint("ck_background_section_event_entry", "(entry_id IS NULL) = (event_kind IN ('none_confirmed','none_reconfirmed'))");
                    table.CheckConstraint("ck_background_section_event_event_kind", "event_kind IN ('entry_created','entry_retracted','entry_discontinued','discontinued_entry_retracted','none_confirmed','none_reconfirmed')");
                    table.CheckConstraint("ck_background_section_event_first", "(state_version = 1) = (prev_state_version IS NULL)");
                    table.CheckConstraint("ck_background_section_event_kind_discontinue_section", "event_kind NOT IN ('entry_discontinued','discontinued_entry_retracted') OR section = 'outside_medication'");
                    table.CheckConstraint("ck_background_section_event_kind_reconfirm_section", "event_kind NOT IN ('entry_discontinued','discontinued_entry_retracted','none_reconfirmed') OR section IN ('medical_history','outside_medication')");
                    table.CheckConstraint("ck_background_section_event_prev_count", "(prev_state_version IS NULL) = (active_entries_before IS NULL)");
                    table.CheckConstraint("ck_background_section_event_prev_kind", "(prev_state_version IS NULL) = (prev_event_kind IS NULL)");
                    table.CheckConstraint("ck_background_section_event_prev_next", "prev_state_version IS NULL OR prev_state_version = state_version - 1");
                    table.CheckConstraint("ck_background_section_event_section", "section IN ('allergy_drug','allergy_food','allergy_other','medical_history','outside_medication')");
                    table.CheckConstraint("ck_background_section_event_source", "(source IS NOT NULL) = (event_kind = 'none_confirmed')");
                    table.CheckConstraint("ck_background_section_event_source_section", "source IS NULL OR source <> 'online_eligibility' OR section IN ('medical_history','outside_medication')");
                    table.CheckConstraint("ck_background_section_event_source_value", "source IS NULL OR source IN ('self_report','family_report','medication_notebook','referral_letter','online_eligibility','other')");
                    table.CheckConstraint("ck_background_section_event_state_version", "state_version >= 1");
                    table.ForeignKey(
                        name: "fk_background_section_event_background_entry_tenant_id_entry_i",
                        columns: x => new { x.tenant_id, x.entry_id, x.patient_id, x.section },
                        principalSchema: "patients",
                        principalTable: "background_entry",
                        principalColumns: ColumnsTenantIdIdPatientIdSection,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_background_section_event_background_section_event_tenant_id",
                        columns: x => new { x.tenant_id, x.patient_id, x.section, x.prev_state_version, x.prev_event_kind, x.active_entries_before },
                        principalSchema: "patients",
                        principalTable: "background_section_event",
                        principalColumns: ColumnsTenantIdPatientIdSectionStateVersionEventKindActiveEntriesAfter,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_background_section_event_patient_tenant_id_patient_id",
                        columns: x => new { x.tenant_id, x.patient_id },
                        principalSchema: "patients",
                        principalTable: "patient",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "medical_history_entry_version",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    condition_name = table.Column<string>(type: "text", nullable: false),
                    period = table.Column<string>(type: "text", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    code_system = table.Column<string>(type: "text", nullable: true),
                    code = table.Column<string>(type: "text", nullable: true),
                    source = table.Column<string>(type: "text", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    change_kind = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    prev_version = table.Column<int>(type: "integer", nullable: true),
                    prev_status = table.Column<string>(type: "text", nullable: true),
                    retraction_reason = table.Column<string>(type: "text", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_medical_history_entry_version", x => x.id);
                    table.UniqueConstraint("ak_medical_history_entry_version_tenant_id_entry_id_version", x => new { x.tenant_id, x.entry_id, x.version });
                    table.UniqueConstraint("ak_medical_history_entry_version_tenant_id_entry_id_version_st", x => new { x.tenant_id, x.entry_id, x.version, x.status });
                    table.UniqueConstraint("ak_medical_history_entry_version_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_medical_history_entry_version_code", "(code_system IS NULL) = (code IS NULL)");
                    table.CheckConstraint("ck_medical_history_entry_version_condition_name", "char_length(btrim(condition_name)) >= 1 AND char_length(condition_name) <= 200");
                    table.CheckConstraint("ck_medical_history_entry_version_first", "(version = 1) = (prev_version IS NULL)");
                    table.CheckConstraint("ck_medical_history_entry_version_note", "note IS NULL OR (char_length(btrim(note)) >= 1 AND char_length(note) <= 1000)");
                    table.CheckConstraint("ck_medical_history_entry_version_period", "period IS NULL OR (char_length(btrim(period)) >= 1 AND char_length(period) <= 100)");
                    table.CheckConstraint("ck_medical_history_entry_version_prev_next", "prev_version IS NULL OR prev_version = version - 1");
                    table.CheckConstraint("ck_medical_history_entry_version_prev_status", "(prev_version IS NULL) = (prev_status IS NULL)");
                    table.CheckConstraint("ck_medical_history_entry_version_retraction_reason", "(status = 'retracted') = (retraction_reason IS NOT NULL)");
                    table.CheckConstraint("ck_medical_history_entry_version_retraction_reason_text", "retraction_reason IS NULL OR char_length(btrim(retraction_reason)) BETWEEN 1 AND 500");
                    table.CheckConstraint("ck_medical_history_entry_version_section", "section = 'medical_history'");
                    table.CheckConstraint("ck_medical_history_entry_version_source", "source IN ('self_report','family_report','medication_notebook','referral_letter','online_eligibility','other')");
                    table.CheckConstraint("ck_medical_history_entry_version_status", "status IN ('active','retracted')");
                    table.CheckConstraint("ck_medical_history_entry_version_transition", "(change_kind, status, coalesce(prev_status, 'none')) IN (('created','active','none'), ('corrected','active','active'), ('reconfirmed','active','active'), ('retracted','retracted','active'))");
                    table.CheckConstraint("ck_medical_history_entry_version_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_medical_history_entry_version_background_entry_tenant_id_en",
                        columns: x => new { x.tenant_id, x.entry_id, x.patient_id, x.section },
                        principalSchema: "patients",
                        principalTable: "background_entry",
                        principalColumns: ColumnsTenantIdIdPatientIdSection,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_medical_history_entry_version_medical_history_entry_version",
                        columns: x => new { x.tenant_id, x.entry_id, x.prev_version, x.prev_status },
                        principalSchema: "patients",
                        principalTable: "medical_history_entry_version",
                        principalColumns: ColumnsTenantIdEntryIdVersionStatus,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "outside_medication_entry_version",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    drug_name = table.Column<string>(type: "text", nullable: false),
                    dosage = table.Column<string>(type: "text", nullable: true),
                    prescriber_kind = table.Column<string>(type: "text", nullable: false),
                    prescriber_name = table.Column<string>(type: "text", nullable: true),
                    code_system = table.Column<string>(type: "text", nullable: true),
                    code = table.Column<string>(type: "text", nullable: true),
                    source = table.Column<string>(type: "text", nullable: false),
                    ended_period = table.Column<string>(type: "text", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    change_kind = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    prev_version = table.Column<int>(type: "integer", nullable: true),
                    prev_status = table.Column<string>(type: "text", nullable: true),
                    retraction_reason = table.Column<string>(type: "text", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outside_medication_entry_version", x => x.id);
                    table.UniqueConstraint("ak_outside_medication_entry_version_tenant_id_entry_id_version", x => new { x.tenant_id, x.entry_id, x.version });
                    table.UniqueConstraint("ak_outside_medication_entry_version_tenant_id_entry_id_version1", x => new { x.tenant_id, x.entry_id, x.version, x.status });
                    table.UniqueConstraint("ak_outside_medication_entry_version_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_outside_medication_entry_version_code", "(code_system IS NULL) = (code IS NULL)");
                    table.CheckConstraint("ck_outside_medication_entry_version_dosage", "dosage IS NULL OR (char_length(btrim(dosage)) >= 1 AND char_length(dosage) <= 500)");
                    table.CheckConstraint("ck_outside_medication_entry_version_drug_name", "char_length(btrim(drug_name)) >= 1 AND char_length(drug_name) <= 200");
                    table.CheckConstraint("ck_outside_medication_entry_version_ended_period", "ended_period IS NULL OR (char_length(btrim(ended_period)) >= 1 AND char_length(ended_period) <= 100)");
                    table.CheckConstraint("ck_outside_medication_entry_version_ended_period_status", "ended_period IS NULL OR status IN ('discontinued','retracted')");
                    table.CheckConstraint("ck_outside_medication_entry_version_first", "(version = 1) = (prev_version IS NULL)");
                    table.CheckConstraint("ck_outside_medication_entry_version_prescriber_kind", "prescriber_kind IN ('institution','otc_supplement')");
                    table.CheckConstraint("ck_outside_medication_entry_version_prescriber_name", "prescriber_name IS NULL OR (char_length(btrim(prescriber_name)) >= 1 AND char_length(prescriber_name) <= 200)");
                    table.CheckConstraint("ck_outside_medication_entry_version_prescriber_name_kind", "(prescriber_kind = 'institution') = (prescriber_name IS NOT NULL)");
                    table.CheckConstraint("ck_outside_medication_entry_version_prev_next", "prev_version IS NULL OR prev_version = version - 1");
                    table.CheckConstraint("ck_outside_medication_entry_version_prev_status", "(prev_version IS NULL) = (prev_status IS NULL)");
                    table.CheckConstraint("ck_outside_medication_entry_version_retraction_reason", "(status = 'retracted') = (retraction_reason IS NOT NULL)");
                    table.CheckConstraint("ck_outside_medication_entry_version_retraction_reason_text", "retraction_reason IS NULL OR char_length(btrim(retraction_reason)) BETWEEN 1 AND 500");
                    table.CheckConstraint("ck_outside_medication_entry_version_section", "section = 'outside_medication'");
                    table.CheckConstraint("ck_outside_medication_entry_version_source", "source IN ('self_report','family_report','medication_notebook','referral_letter','online_eligibility','other')");
                    table.CheckConstraint("ck_outside_medication_entry_version_status", "status IN ('active','discontinued','retracted')");
                    table.CheckConstraint("ck_outside_medication_entry_version_transition", "(change_kind, status, coalesce(prev_status, 'none')) IN (('created','active','none'), ('corrected','active','active'), ('reconfirmed','active','active'), ('discontinued','discontinued','active'), ('corrected','discontinued','discontinued'), ('retracted','retracted','active'), ('retracted','retracted','discontinued'))");
                    table.CheckConstraint("ck_outside_medication_entry_version_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_outside_medication_entry_version_background_entry_tenant_id",
                        columns: x => new { x.tenant_id, x.entry_id, x.patient_id, x.section },
                        principalSchema: "patients",
                        principalTable: "background_entry",
                        principalColumns: ColumnsTenantIdIdPatientIdSection,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_outside_medication_entry_version_outside_medication_entry_v",
                        columns: x => new { x.tenant_id, x.entry_id, x.prev_version, x.prev_status },
                        principalSchema: "patients",
                        principalTable: "outside_medication_entry_version",
                        principalColumns: ColumnsTenantIdEntryIdVersionStatus,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_allergy_entry_version_tenant_id_entry_id_patient_id_section",
                schema: "patients",
                table: "allergy_entry_version",
                columns: ColumnsTenantIdEntryIdPatientIdSection);

            migrationBuilder.CreateIndex(
                name: "ix_allergy_entry_version_tenant_id_entry_id_prev_version_prev_",
                schema: "patients",
                table: "allergy_entry_version",
                columns: ColumnsTenantIdEntryIdPrevVersionPrevStatus);

            migrationBuilder.CreateIndex(
                name: "ix_allergy_entry_version_tenant_id_patient_id",
                schema: "patients",
                table: "allergy_entry_version",
                columns: ColumnsTenantIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_background_entry_tenant_id_patient_id_section",
                schema: "patients",
                table: "background_entry",
                columns: ColumnsTenantIdPatientIdSection);

            migrationBuilder.CreateIndex(
                name: "ix_background_section_event_head",
                schema: "patients",
                table: "background_section_event",
                columns: ColumnsTenantIdPatientIdSectionStateVersion,
                descending: HeadDescending);

            migrationBuilder.CreateIndex(
                name: "ix_background_section_event_tenant_id_entry_id_patient_id_sect",
                schema: "patients",
                table: "background_section_event",
                columns: ColumnsTenantIdEntryIdPatientIdSection);

            migrationBuilder.CreateIndex(
                name: "ix_background_section_event_tenant_id_patient_id_section_prev_",
                schema: "patients",
                table: "background_section_event",
                columns: ColumnsTenantIdPatientIdSectionPrevStateVersionPrevEventKindActiveEntriesBefore);

            migrationBuilder.CreateIndex(
                name: "ux_background_section_event_entry_created",
                schema: "patients",
                table: "background_section_event",
                columns: ColumnsTenantIdEntryId,
                unique: true,
                filter: "event_kind = 'entry_created'");

            migrationBuilder.CreateIndex(
                name: "ux_background_section_event_entry_discontinued",
                schema: "patients",
                table: "background_section_event",
                columns: ColumnsTenantIdEntryId,
                unique: true,
                filter: "event_kind = 'entry_discontinued'");

            migrationBuilder.CreateIndex(
                name: "ux_background_section_event_entry_retracted",
                schema: "patients",
                table: "background_section_event",
                columns: ColumnsTenantIdEntryId,
                unique: true,
                filter: "event_kind IN ('entry_retracted','discontinued_entry_retracted')");

            migrationBuilder.CreateIndex(
                name: "ix_medical_history_entry_version_tenant_id_entry_id_patient_id",
                schema: "patients",
                table: "medical_history_entry_version",
                columns: ColumnsTenantIdEntryIdPatientIdSection);

            migrationBuilder.CreateIndex(
                name: "ix_medical_history_entry_version_tenant_id_entry_id_prev_versi",
                schema: "patients",
                table: "medical_history_entry_version",
                columns: ColumnsTenantIdEntryIdPrevVersionPrevStatus);

            migrationBuilder.CreateIndex(
                name: "ix_medical_history_entry_version_tenant_id_patient_id",
                schema: "patients",
                table: "medical_history_entry_version",
                columns: ColumnsTenantIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_outside_medication_entry_version_tenant_id_entry_id_patient",
                schema: "patients",
                table: "outside_medication_entry_version",
                columns: ColumnsTenantIdEntryIdPatientIdSection);

            migrationBuilder.CreateIndex(
                name: "ix_outside_medication_entry_version_tenant_id_entry_id_prev_ve",
                schema: "patients",
                table: "outside_medication_entry_version",
                columns: ColumnsTenantIdEntryIdPrevVersionPrevStatus);

            migrationBuilder.CreateIndex(
                name: "ix_outside_medication_entry_version_tenant_id_patient_id",
                schema: "patients",
                table: "outside_medication_entry_version",
                columns: ColumnsTenantIdPatientId);

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）と、実行用の利用者の権限（docs/specs/patient-background.md 4節の表）。
            // 5表とも追記だけ（性格「確定版・保存期間あり」）。zero_app には SELECT と INSERT だけを与える（UPDATE・DELETE・TRUNCATE を与えない。HZ-404）。
            foreach (var table in BackgroundTables)
            {
                migrationBuilder.EnableTenantIsolation("patients", table);
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON patients.{table} TO zero_app;");
            }
        }

        /// <summary>この移行で足す表（DatabasePrivilegeRules・DatabasePrivilegeManifest と同じ一覧）。</summary>
        private static readonly string[] BackgroundTables =
        [
            "background_entry", "allergy_entry_version", "medical_history_entry_version", "outside_medication_entry_version", "background_section_event",
        ];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "allergy_entry_version",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "background_section_event",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "medical_history_entry_version",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "outside_medication_entry_version",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "background_entry",
                schema: "patients");
        }
    }
}
