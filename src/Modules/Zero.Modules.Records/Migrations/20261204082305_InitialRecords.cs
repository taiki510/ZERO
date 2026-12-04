using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Records.Migrations
{
    /// <inheritdoc />
    public partial class InitialRecords : Migration
    {
        private static readonly string[] ColumnsTenantIdAuthorCreateRequestId = ["tenant_id", "author", "create_request_id"];

        private static readonly string[] ColumnsTenantIdEncounterId = ["tenant_id", "encounter_id"];

        private static readonly string[] ColumnsTenantIdFinalizedByFinalizeRequestId = ["tenant_id", "finalized_by", "finalize_request_id"];

        private static readonly string[] ColumnsTenantIdFinalizedVersionIdRecordId = ["tenant_id", "finalized_version_id", "record_id"];

        private static readonly string[] ColumnsTenantIdIdPatientId = ["tenant_id", "id", "patient_id"];

        private static readonly string[] ColumnsTenantIdIdRecordId = ["tenant_id", "id", "record_id"];

        private static readonly string[] ColumnsTenantIdRecordIdPatientId = ["tenant_id", "record_id", "patient_id"];

        private static readonly string[] ColumnsTenantIdRecordIdVersionNumber = ["tenant_id", "record_id", "version_number"];

        private static readonly string[] ColumnsTenantIdSupersedesVersionIdRecordId = ["tenant_id", "supersedes_version_id", "record_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "records");

            migrationBuilder.CreateTable(
                name: "clinical_record",
                schema: "records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_context = table.Column<string>(type: "text", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: true),
                    record_type = table.Column<string>(type: "text", nullable: false),
                    author = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    create_request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_clinical_record", x => x.id);
                    table.UniqueConstraint("ak_clinical_record_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_clinical_record_tenant_id_id_patient_id", x => new { x.tenant_id, x.id, x.patient_id });
                    table.CheckConstraint("ck_clinical_record_context", "record_context IN ('encounter')");
                    table.CheckConstraint("ck_clinical_record_encounter", "(record_context = 'encounter') = (encounter_id IS NOT NULL)");
                    table.CheckConstraint("ck_clinical_record_type", "record_type IN ('physician_soap')");
                });

            migrationBuilder.CreateTable(
                name: "record_version",
                schema: "records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    supersedes_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    correction_reason = table.Column<string>(type: "text", nullable: true),
                    subjective = table.Column<string>(type: "text", nullable: false),
                    objective = table.Column<string>(type: "text", nullable: false),
                    assessment = table.Column<string>(type: "text", nullable: false),
                    plan = table.Column<string>(type: "text", nullable: false),
                    clinical_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_drafted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    author = table.Column<Guid>(type: "uuid", nullable: false),
                    finalized_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finalized_by = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_demographics_version = table.Column<int>(type: "integer", nullable: false),
                    finalized_from_revision = table.Column<int>(type: "integer", nullable: false),
                    finalize_request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_record_version", x => x.id);
                    table.UniqueConstraint("ak_record_version_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_versions_tenant_id_id_record_id", x => new { x.tenant_id, x.id, x.record_id });
                    table.CheckConstraint("ck_record_version_correction_reason", "(version_number = 1 AND correction_reason IS NULL) OR (version_number > 1 AND correction_reason IS NOT NULL AND length(btrim(correction_reason)) BETWEEN 1 AND 500)");
                    table.CheckConstraint("ck_record_version_fields", "char_length(subjective) <= 20000 AND char_length(objective) <= 20000 AND char_length(assessment) <= 20000 AND char_length(plan) <= 20000");
                    table.CheckConstraint("ck_record_version_finalized_by_author", "finalized_by = author");
                    table.CheckConstraint("ck_record_version_finalized_from_revision", "finalized_from_revision >= 1");
                    table.CheckConstraint("ck_record_version_not_all_blank", "length(btrim(subjective, E' \\t\\n\\r\\f\\x0B　')) + length(btrim(objective, E' \\t\\n\\r\\f\\x0B　')) + length(btrim(assessment, E' \\t\\n\\r\\f\\x0B　')) + length(btrim(plan, E' \\t\\n\\r\\f\\x0B　')) > 0");
                    table.CheckConstraint("ck_record_version_supersedes", "(version_number = 1) = (supersedes_version_id IS NULL)");
                    table.CheckConstraint("ck_record_version_version_number", "version_number >= 1");
                    table.ForeignKey(
                        name: "fk_record_version_clinical_record_tenant_id_record_id_patient_",
                        columns: x => new { x.tenant_id, x.record_id, x.patient_id },
                        principalSchema: "records",
                        principalTable: "clinical_record",
                        principalColumns: ColumnsTenantIdIdPatientId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_record_version_record_version_tenant_id_supersedes_version_",
                        columns: x => new { x.tenant_id, x.supersedes_version_id, x.record_id },
                        principalSchema: "records",
                        principalTable: "record_version",
                        principalColumns: ColumnsTenantIdIdRecordId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "record_draft",
                schema: "records",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author = table.Column<Guid>(type: "uuid", nullable: false),
                    subjective = table.Column<string>(type: "text", nullable: false),
                    objective = table.Column<string>(type: "text", nullable: false),
                    assessment = table.Column<string>(type: "text", nullable: false),
                    plan = table.Column<string>(type: "text", nullable: false),
                    clinical_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    last_drafted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finalized_version_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_record_draft", x => new { x.tenant_id, x.record_id, x.version_number });
                    table.CheckConstraint("ck_record_draft_fields", "char_length(subjective) <= 20000 AND char_length(objective) <= 20000 AND char_length(assessment) <= 20000 AND char_length(plan) <= 20000");
                    table.CheckConstraint("ck_record_draft_revision", "revision >= 1");
                    table.CheckConstraint("ck_record_draft_version_number", "version_number >= 1");
                    table.ForeignKey(
                        name: "fk_record_draft_clinical_record_tenant_id_record_id_patient_id",
                        columns: x => new { x.tenant_id, x.record_id, x.patient_id },
                        principalSchema: "records",
                        principalTable: "clinical_record",
                        principalColumns: ColumnsTenantIdIdPatientId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_record_draft_versions_tenant_id_finalized_version_id_record",
                        columns: x => new { x.tenant_id, x.finalized_version_id, x.record_id },
                        principalSchema: "records",
                        principalTable: "record_version",
                        principalColumns: ColumnsTenantIdIdRecordId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_clinical_record_tenant_id_author_create_request_id",
                schema: "records",
                table: "clinical_record",
                columns: ColumnsTenantIdAuthorCreateRequestId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_clinical_record_tenant_id_encounter_id",
                schema: "records",
                table: "clinical_record",
                columns: ColumnsTenantIdEncounterId);

            migrationBuilder.CreateIndex(
                name: "ix_record_draft_tenant_id_finalized_version_id_record_id",
                schema: "records",
                table: "record_draft",
                columns: ColumnsTenantIdFinalizedVersionIdRecordId);

            migrationBuilder.CreateIndex(
                name: "ix_record_draft_tenant_id_record_id_patient_id",
                schema: "records",
                table: "record_draft",
                columns: ColumnsTenantIdRecordIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_record_version_tenant_id_finalized_by_finalize_request_id",
                schema: "records",
                table: "record_version",
                columns: ColumnsTenantIdFinalizedByFinalizeRequestId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_record_version_tenant_id_record_id_patient_id",
                schema: "records",
                table: "record_version",
                columns: ColumnsTenantIdRecordIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_record_version_tenant_id_record_id_version_number",
                schema: "records",
                table: "record_version",
                columns: ColumnsTenantIdRecordIdVersionNumber,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_record_version_tenant_id_supersedes_version_id_record_id",
                schema: "records",
                table: "record_version",
                columns: ColumnsTenantIdSupersedesVersionIdRecordId);

            // 時刻の既定値は DB の now()（visit-flow.md 5節。アプリは DB の now() を読んで入れる。既定値は所有者の接続などで省いたときのため）。
            migrationBuilder.Sql("ALTER TABLE records.clinical_record ALTER COLUMN created_at SET DEFAULT now();");
            migrationBuilder.Sql("ALTER TABLE records.record_version ALTER COLUMN finalized_at SET DEFAULT now();");

            // 下書きが誰の（どの医療機関・どの記録・どの版・どの患者・どの書き手の）ものかを決める列は書き換えさせない（visit-flow.md 5節の共通の決まり、
            // NFR-012 の3・HZ-102：アプリの不具合で作成者が今の職員に書き換わり、作成者の確かめがすり抜けることを防ぐ）。
            // 所有者が置く関数で、SECURITY INVOKER のまま。zero_app に EXECUTE を与えない（トリガーから呼ばれる関数は、発火のときに EXECUTE を確かめない）。
            // 独自の SQLSTATE（RecordsModule.GuardTriggerSqlState）で、主キー・外部キー・行単位のセキュリティの誤りと見分ける。文言に値を入れない。
            migrationBuilder.Sql("""
                CREATE FUNCTION records.record_draft_keep_identity() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                       OR NEW.record_id IS DISTINCT FROM OLD.record_id
                       OR NEW.version_number IS DISTINCT FROM OLD.version_number
                       OR NEW.patient_id IS DISTINCT FROM OLD.patient_id
                       OR NEW.author IS DISTINCT FROM OLD.author THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = 'records.record_draft の tenant_id・record_id・version_number・patient_id・author は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER record_draft_keep_identity
                BEFORE UPDATE ON records.record_draft
                FOR EACH ROW EXECUTE FUNCTION records.record_draft_keep_identity();
                """);

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
            foreach (var table in IsolatedTables)
            {
                migrationBuilder.EnableTenantIsolation("records", table);
            }

            // 実行用の利用者の権限（visit-flow.md 5.2節の表、ADR-0024）。表単位で与え、列単位の付与はしない。DELETE はどの表にも与えない。
            // 記録と確定した版は SELECT と INSERT だけ（確定した版を UPDATE・DELETE できない。REQ-320 の3）。下書きは UPDATE まで。
            migrationBuilder.Sql("GRANT USAGE ON SCHEMA records TO zero_app;");
            foreach (var table in AppendOnlyTables)
            {
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON records.{table} TO zero_app;");
            }

            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON records.record_draft TO zero_app;");
        }

        /// <summary>医療機関で分ける表（このモジュールのすべての表）。</summary>
        private static readonly string[] IsolatedTables = ["clinical_record", "record_draft", "record_version"];

        /// <summary>追記だけの表（性格「確定版・保存期間あり」。RecordsModule.AppendOnlyTables と同じ表）。</summary>
        private static readonly string[] AppendOnlyTables = ["clinical_record", "record_version"];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS record_draft_keep_identity ON records.record_draft;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS records.record_draft_keep_identity();");

            migrationBuilder.DropTable(
                name: "record_draft",
                schema: "records");

            migrationBuilder.DropTable(
                name: "record_version",
                schema: "records");

            migrationBuilder.DropTable(
                name: "clinical_record",
                schema: "records");
        }
    }
}
