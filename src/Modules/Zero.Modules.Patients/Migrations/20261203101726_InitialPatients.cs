using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Patients.Migrations
{
    /// <inheritdoc />
    public partial class InitialPatients : Migration
    {
        private static readonly string[] ColumnsTenantIdBirthDate = ["tenant_id", "birth_date"];

        private static readonly string[] ColumnsTenantIdCandidatePatientId = ["tenant_id", "candidate_patient_id"];

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdIdPatientLowPatientHigh = ["tenant_id", "id", "patient_low", "patient_high"];

        private static readonly string[] ColumnsTenantIdLinkIdPatientLowPatientHigh = ["tenant_id", "link_id", "patient_low", "patient_high"];

        private static readonly string[] ColumnsTenantIdNameKanaKey = ["tenant_id", "name_kana_key"];

        private static readonly string[] ColumnsTenantIdPatientHigh = ["tenant_id", "patient_high"];

        private static readonly string[] ColumnsTenantIdPatientIdVersionChangeKind = ["tenant_id", "patient_id", "version", "change_kind"];

        private static readonly string[] ColumnsTenantIdPatientLow = ["tenant_id", "patient_low"];

        private static readonly string[] ColumnsTenantIdPatientNumber = ["tenant_id", "patient_number"];

        private static readonly string[] ColumnsTenantIdPhone = ["tenant_id", "phone"];

        private static readonly string[] ColumnsTenantIdRegistrationRequestId = ["tenant_id", "registration_request_id"];

        private static readonly string[] ColumnsUuidOpsTextPatternOps = ["uuid_ops", "text_pattern_ops"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "patients");

            migrationBuilder.CreateTable(
                name: "patient",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_number = table.Column<long>(type: "bigint", nullable: false),
                    registration_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    duplicate_check = table.Column<string>(type: "text", nullable: false),
                    registered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    registered_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patient", x => x.id);
                    table.UniqueConstraint("ak_patient_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_patient_duplicate_check", "duplicate_check IN ('no_candidates','registered_as_distinct')");
                });

            migrationBuilder.CreateTable(
                name: "patient_number_counter",
                schema: "patients",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_body = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patient_number_counter", x => x.tenant_id);
                    table.CheckConstraint("ck_patient_number_counter_last_body", "last_body >= 1");
                });

            migrationBuilder.CreateTable(
                name: "demographics_version",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    change_kind = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    name_kana = table.Column<string>(type: "text", nullable: false),
                    name_kana_key = table.Column<string>(type: "text", nullable: false),
                    birth_date = table.Column<DateOnly>(type: "date", nullable: false),
                    sex = table.Column<string>(type: "text", nullable: false),
                    postal_code = table.Column<string>(type: "text", nullable: true),
                    address = table.Column<string>(type: "text", nullable: true),
                    phone = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_demographics_version", x => x.id);
                    table.UniqueConstraint("ak_demographics_version_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_demographics_version_tenant_id_patient_id_version", x => new { x.tenant_id, x.patient_id, x.version });
                    table.UniqueConstraint("ak_demographics_version_tenant_id_patient_id_version_change_ki", x => new { x.tenant_id, x.patient_id, x.version, x.change_kind });
                    table.CheckConstraint("ck_demographics_version_address", "char_length(address) BETWEEN 1 AND 200");
                    table.CheckConstraint("ck_demographics_version_birth_date", "birth_date >= DATE '1870-01-01'");
                    table.CheckConstraint("ck_demographics_version_change_kind", "change_kind IN ('registration','contact_update','identity_correction')");
                    table.CheckConstraint("ck_demographics_version_first_is_registration", "(version = 1) = (change_kind = 'registration')");
                    table.CheckConstraint("ck_demographics_version_name", "char_length(name) BETWEEN 1 AND 100");
                    table.CheckConstraint("ck_demographics_version_name_kana", "char_length(name_kana) BETWEEN 1 AND 100");
                    table.CheckConstraint("ck_demographics_version_name_kana_key", "name_kana_key ~ '^[ァ-ヺー・]+$'");
                    table.CheckConstraint("ck_demographics_version_phone", "phone ~ '^\\+?[0-9]{6,15}$'");
                    table.CheckConstraint("ck_demographics_version_postal_code", "postal_code ~ '^[0-9]{7}$'");
                    table.CheckConstraint("ck_demographics_version_reason_length", "reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 500");
                    table.CheckConstraint("ck_demographics_version_reason_not_on_registration", "change_kind <> 'registration' OR reason IS NULL");
                    table.CheckConstraint("ck_demographics_version_reason_required", "change_kind <> 'identity_correction' OR reason IS NOT NULL");
                    table.CheckConstraint("ck_demographics_version_sex", "sex IN ('male','female','other','unknown')");
                    table.CheckConstraint("ck_demographics_version_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_demographics_version_patient_tenant_id_patient_id",
                        columns: x => new { x.tenant_id, x.patient_id },
                        principalSchema: "patients",
                        principalTable: "patient",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "identity_link",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_low = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_high = table.Column<Guid>(type: "uuid", nullable: false),
                    generation = table.Column<int>(type: "integer", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_identity_link", x => x.id);
                    table.UniqueConstraint("ak_identity_link_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_identity_link_tenant_id_id_patient_low_patient_high", x => new { x.tenant_id, x.id, x.patient_low, x.patient_high });
                    table.UniqueConstraint("ak_identity_link_tenant_id_patient_low_patient_high_generation", x => new { x.tenant_id, x.patient_low, x.patient_high, x.generation });
                    table.CheckConstraint("ck_identity_link_generation", "generation >= 1");
                    table.CheckConstraint("ck_identity_link_order", "patient_low < patient_high");
                    table.CheckConstraint("ck_identity_link_reason", "char_length(btrim(reason)) BETWEEN 1 AND 500");
                    table.ForeignKey(
                        name: "fk_identity_link_patient_tenant_id_patient_high",
                        columns: x => new { x.tenant_id, x.patient_high },
                        principalSchema: "patients",
                        principalTable: "patient",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_identity_link_patient_tenant_id_patient_low",
                        columns: x => new { x.tenant_id, x.patient_low },
                        principalSchema: "patients",
                        principalTable: "patient",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "registration_dismissed_candidate",
                schema: "patients",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    candidate_patient_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_registration_dismissed_candidate", x => new { x.tenant_id, x.patient_id, x.candidate_patient_id });
                    table.CheckConstraint("ck_registration_dismissed_candidate_distinct", "patient_id <> candidate_patient_id");
                    table.ForeignKey(
                        name: "fk_registration_dismissed_candidate_patient_tenant_id_candidat",
                        columns: x => new { x.tenant_id, x.candidate_patient_id },
                        principalSchema: "patients",
                        principalTable: "patient",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_registration_dismissed_candidate_patient_tenant_id_patient_",
                        columns: x => new { x.tenant_id, x.patient_id },
                        principalSchema: "patients",
                        principalTable: "patient",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "correction_review_acknowledgement",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    change_kind = table.Column<string>(type: "text", nullable: false),
                    acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    acknowledged_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_correction_review_acknowledgement", x => x.id);
                    table.UniqueConstraint("ak_correction_review_acknowledgement_tenant_id_patient_id_vers", x => new { x.tenant_id, x.patient_id, x.version });
                    table.CheckConstraint("ck_correction_review_acknowledgement_kind", "change_kind = 'identity_correction'");
                    table.ForeignKey(
                        name: "fk_correction_review_acknowledgement_demographics_version_tena",
                        columns: x => new { x.tenant_id, x.patient_id, x.version, x.change_kind },
                        principalSchema: "patients",
                        principalTable: "demographics_version",
                        principalColumns: ColumnsTenantIdPatientIdVersionChangeKind,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "identity_link_removal",
                schema: "patients",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_low = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_high = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    removed_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_identity_link_removal", x => new { x.tenant_id, x.link_id });
                    table.CheckConstraint("ck_identity_link_removal_reason", "char_length(btrim(reason)) BETWEEN 1 AND 500");
                    table.ForeignKey(
                        name: "fk_identity_link_removal_identity_link_tenant_id_link_id_patie",
                        columns: x => new { x.tenant_id, x.link_id, x.patient_low, x.patient_high },
                        principalSchema: "patients",
                        principalTable: "identity_link",
                        principalColumns: ColumnsTenantIdIdPatientLowPatientHigh,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_correction_review_acknowledgement_tenant_id_patient_id_vers",
                schema: "patients",
                table: "correction_review_acknowledgement",
                columns: ColumnsTenantIdPatientIdVersionChangeKind);

            migrationBuilder.CreateIndex(
                name: "ix_demographics_version_tenant_id_birth_date",
                schema: "patients",
                table: "demographics_version",
                columns: ColumnsTenantIdBirthDate);

            migrationBuilder.CreateIndex(
                name: "ix_demographics_version_tenant_id_name_kana_key",
                schema: "patients",
                table: "demographics_version",
                columns: ColumnsTenantIdNameKanaKey)
                .Annotation("Npgsql:IndexOperators", ColumnsUuidOpsTextPatternOps);

            migrationBuilder.CreateIndex(
                name: "ix_demographics_version_tenant_id_phone",
                schema: "patients",
                table: "demographics_version",
                columns: ColumnsTenantIdPhone);

            migrationBuilder.CreateIndex(
                name: "ix_identity_link_tenant_id_patient_high",
                schema: "patients",
                table: "identity_link",
                columns: ColumnsTenantIdPatientHigh);

            migrationBuilder.CreateIndex(
                name: "ix_identity_link_removal_tenant_id_link_id_patient_low_patient",
                schema: "patients",
                table: "identity_link_removal",
                columns: ColumnsTenantIdLinkIdPatientLowPatientHigh);

            migrationBuilder.CreateIndex(
                name: "ix_identity_link_removal_tenant_id_patient_high",
                schema: "patients",
                table: "identity_link_removal",
                columns: ColumnsTenantIdPatientHigh);

            migrationBuilder.CreateIndex(
                name: "ix_identity_link_removal_tenant_id_patient_low",
                schema: "patients",
                table: "identity_link_removal",
                columns: ColumnsTenantIdPatientLow);

            migrationBuilder.CreateIndex(
                name: "ix_patient_tenant_id_patient_number",
                schema: "patients",
                table: "patient",
                columns: ColumnsTenantIdPatientNumber,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_patient_tenant_id_registration_request_id",
                schema: "patients",
                table: "patient",
                columns: ColumnsTenantIdRegistrationRequestId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_registration_dismissed_candidate_tenant_id_candidate_patien",
                schema: "patients",
                table: "registration_dismissed_candidate",
                columns: ColumnsTenantIdCandidatePatientId);

            // 患者番号の検査用の数字（Damm 方式。docs/specs/patients.md 3.1・4.1節）。表を読まない不変の関数で、SECURITY DEFINER にしない。
            // 表は Damm の原典の位数10の全反対称な準群（アプリの Damm と同じ）。
            migrationBuilder.Sql("""
                CREATE FUNCTION patients.damm_is_valid(n bigint) RETURNS boolean
                LANGUAGE plpgsql IMMUTABLE STRICT PARALLEL SAFE
                AS $$
                DECLARE
                    tbl constant smallint[] := ARRAY[
                        0,3,1,7,5,9,8,6,4,2, 7,0,9,2,1,5,4,8,6,3, 4,2,0,6,8,7,1,3,5,9, 1,7,5,0,9,8,3,4,2,6, 6,1,2,3,0,4,5,9,7,8,
                        3,6,7,4,2,0,9,5,8,1, 5,8,6,9,7,2,0,1,3,4, 8,9,4,5,3,6,2,0,1,7, 9,4,3,8,6,1,7,2,0,5, 2,5,8,1,4,3,6,7,9,0];
                    digits text := n::text;
                    interim integer := 0;
                BEGIN
                    IF n < 0 THEN
                        RETURN false;
                    END IF;
                    FOR i IN 1..length(digits) LOOP
                        interim := tbl[interim * 10 + (ascii(substr(digits, i, 1)) - 48) + 1];
                    END LOOP;
                    RETURN interim = 0;
                END
                $$;
                """);

            // 関数の実行権限は既定で PUBLIC から外している（GrantAppRole の移行）。CHECK の評価に要るので zero_app にだけ与える。
            migrationBuilder.Sql("GRANT EXECUTE ON FUNCTION patients.damm_is_valid(bigint) TO zero_app;");
            migrationBuilder.Sql("""
                ALTER TABLE patients.patient
                ADD CONSTRAINT ck_patient_patient_number CHECK (patient_number > 0 AND patients.damm_is_valid(patient_number));
                """);

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
            foreach (var table in IsolatedTables)
            {
                migrationBuilder.EnableTenantIsolation("patients", table);
            }

            // 実行用の利用者の権限（docs/specs/patients.md 4節の表）。追記だけの表は SELECT と INSERT だけ（UPDATE・DELETE・TRUNCATE を与えない）。
            // 連番の表だけは UPDATE が要る（INSERT … ON CONFLICT DO UPDATE）。DELETE は与えない。
            migrationBuilder.Sql("GRANT USAGE ON SCHEMA patients TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON patients.patient_number_counter TO zero_app;");
            foreach (var table in AppendOnlyTables)
            {
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON patients.{table} TO zero_app;");
            }
        }

        /// <summary>医療機関で分ける表（このモジュールのすべての表）。</summary>
        private static readonly string[] IsolatedTables =
        [
            "patient", "patient_number_counter", "demographics_version", "registration_dismissed_candidate",
            "correction_review_acknowledgement", "identity_link", "identity_link_removal",
        ];

        /// <summary>追記だけの表（性格「確定版・保存期間あり」。DatabasePrivilegeRules と同じ一覧）。</summary>
        private static readonly string[] AppendOnlyTables =
        [
            "patient", "demographics_version", "registration_dismissed_candidate",
            "correction_review_acknowledgement", "identity_link", "identity_link_removal",
        ];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "correction_review_acknowledgement",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "identity_link_removal",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "patient_number_counter",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "registration_dismissed_candidate",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "demographics_version",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "identity_link",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "patient",
                schema: "patients");

            migrationBuilder.Sql("DROP FUNCTION IF EXISTS patients.damm_is_valid(bigint);");
        }
    }
}
