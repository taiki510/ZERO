using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Records.Migrations
{
    /// <summary>
    /// 栄養指導の記録（#538、docs/specs/nutrition-records.md 5.1〜5.4、ADR-0053）。記録の表に種類 nutrition_guidance と依頼の2列、下書き・版の表に
    /// 時間（分）・形の2列を足し（既存の行は NULL のまま。確定した行を書き換えない）、既読と取消の確かめの2つの追記だけの表を作る。
    /// CHECK・複合の外部キー・所有者のトリガーは EF のモデルに出ないものを SQL で置く（エンティティ側に一文ある）。トリガーの関数は所有者が置き
    /// （SECURITY INVOKER）、zero_app に EXECUTE を与えない。SQLSTATE は ZR002。
    /// </summary>
    public partial class NutritionRecords : Migration
    {
        private static readonly string[] ColumnsTenantIdNutritionRequestId = ["tenant_id", "nutrition_request_id"];
        private static readonly string[] ColumnsTenantIdNutritionRequestedBy = ["tenant_id", "nutrition_requested_by"];
        private static readonly string[] ColumnsReadRequest = ["tenant_id", "read_by", "read_request_id"];
        private static readonly string[] ColumnsReadRecord = ["tenant_id", "record_id"];
        private static readonly string[] ColumnsAckRequest = ["tenant_id", "acked_by", "ack_request_id"];

        /// <summary>この移行で作る追記だけの表（RecordsModule.AppendOnlyTables と同じ表）。</summary>
        private static readonly string[] NewTables = ["nutrition_record_read", "nutrition_record_void_ack"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_clinical_record_type",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.AddColumn<string>(
                name: "guidance_form",
                schema: "records",
                table: "record_version",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "guidance_minutes",
                schema: "records",
                table: "record_version",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "guidance_form",
                schema: "records",
                table: "record_draft",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "guidance_minutes",
                schema: "records",
                table: "record_draft",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "nutrition_request_id",
                schema: "records",
                table: "clinical_record",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "nutrition_requested_by",
                schema: "records",
                table: "clinical_record",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "nutrition_record_read",
                schema: "records",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    read_by = table.Column<Guid>(type: "uuid", nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    read_request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_nutrition_record_read", x => new { x.tenant_id, x.version_id, x.read_by });
                });

            migrationBuilder.CreateTable(
                name: "nutrition_record_void_ack",
                schema: "records",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    acked_by = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    acked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ack_request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_nutrition_record_void_ack", x => new { x.tenant_id, x.record_id, x.acked_by });
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_record_version_guidance_form",
                schema: "records",
                table: "record_version",
                sql: "guidance_form IS NULL OR guidance_form IN ('individual', 'group')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_record_version_guidance_minutes",
                schema: "records",
                table: "record_version",
                sql: "guidance_minutes IS NULL OR guidance_minutes BETWEEN 1 AND 600");

            migrationBuilder.AddCheckConstraint(
                name: "ck_record_draft_guidance_form",
                schema: "records",
                table: "record_draft",
                sql: "guidance_form IS NULL OR guidance_form IN ('individual', 'group')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_record_draft_guidance_minutes",
                schema: "records",
                table: "record_draft",
                sql: "guidance_minutes IS NULL OR guidance_minutes BETWEEN 1 AND 600");

            migrationBuilder.CreateIndex(
                name: "ix_clinical_record_tenant_id_nutrition_request_id",
                schema: "records",
                table: "clinical_record",
                columns: ColumnsTenantIdNutritionRequestId);

            migrationBuilder.CreateIndex(
                name: "ix_clinical_record_tenant_id_nutrition_requested_by",
                schema: "records",
                table: "clinical_record",
                columns: ColumnsTenantIdNutritionRequestedBy);

            migrationBuilder.AddCheckConstraint(
                name: "ck_clinical_record_nutrition_request_pair",
                schema: "records",
                table: "clinical_record",
                sql: "(nutrition_request_id IS NULL) = (nutrition_requested_by IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_clinical_record_nutrition_request_type",
                schema: "records",
                table: "clinical_record",
                sql: "nutrition_request_id IS NULL OR record_type = 'nutrition_guidance'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_clinical_record_type",
                schema: "records",
                table: "clinical_record",
                sql: "record_type IN ('physician_soap', 'physician_addendum', 'nutrition_guidance')");

            migrationBuilder.CreateIndex(
                name: "ix_nutrition_record_read_tenant_id_read_by_read_request_id",
                schema: "records",
                table: "nutrition_record_read",
                columns: ColumnsReadRequest,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_nutrition_record_read_tenant_id_record_id",
                schema: "records",
                table: "nutrition_record_read",
                columns: ColumnsReadRecord);

            migrationBuilder.CreateIndex(
                name: "ix_nutrition_record_void_ack_tenant_id_acked_by_ack_request_id",
                schema: "records",
                table: "nutrition_record_void_ack",
                columns: ColumnsAckRequest,
                unique: true);

            // ---- 参照先の一意（5.2・5.4）。既読・取消の確かめの外部キーが「依頼した医師だけ」「取消した記録だけ」を指せるように ----
            // nutrition_requested_by が NULL の行（依頼なし・医師の記録）は、一意の比べに入らず、参照もされない。
            migrationBuilder.Sql("""
                ALTER TABLE records.clinical_record
                  ADD CONSTRAINT uq_clinical_record_nutrition_requester UNIQUE (tenant_id, id, patient_id, nutrition_requested_by);
                ALTER TABLE records.record_voiding
                  ADD CONSTRAINT uq_record_voiding_record_patient UNIQUE (tenant_id, record_id, patient_id);
                """);

            // ---- 既読（5.4）：同じ記録の確定した版だけ、依頼した医師だけ、依頼のある栄養指導の記録だけ ----
            migrationBuilder.Sql("""
                ALTER TABLE records.nutrition_record_read
                  ALTER COLUMN read_at SET DEFAULT now(),
                  ADD CONSTRAINT fk_nutrition_record_read_version FOREIGN KEY (tenant_id, version_id, record_id, version_number)
                    REFERENCES records.record_version (tenant_id, id, record_id, version_number),
                  ADD CONSTRAINT fk_nutrition_record_read_requester FOREIGN KEY (tenant_id, record_id, patient_id, read_by)
                    REFERENCES records.clinical_record (tenant_id, id, patient_id, nutrition_requested_by);
                """);

            // ---- 取消の確かめ（5.4）：取消した記録だけ、依頼した医師だけ ----
            migrationBuilder.Sql("""
                ALTER TABLE records.nutrition_record_void_ack
                  ALTER COLUMN acked_at SET DEFAULT now(),
                  ADD CONSTRAINT fk_nutrition_record_void_ack_voiding FOREIGN KEY (tenant_id, record_id, patient_id)
                    REFERENCES records.record_voiding (tenant_id, record_id, patient_id),
                  ADD CONSTRAINT fk_nutrition_record_void_ack_requester FOREIGN KEY (tenant_id, record_id, patient_id, acked_by)
                    REFERENCES records.clinical_record (tenant_id, id, patient_id, nutrition_requested_by);
                """);

            // ---- 版の追加のトリガー（5.3）：栄養指導の版には時間・形が必ずあり、ほかの種類の版には必ずない ----
            // 記録が見えない（存在しない・別の医療機関）ときは外部キーと行単位のセキュリティに任せる。文言に値を入れない。
            migrationBuilder.Sql("""
                CREATE FUNCTION records.record_version_guidance_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                DECLARE
                    kind text;
                BEGIN
                    SELECT r.record_type INTO kind FROM records.clinical_record r WHERE r.tenant_id = NEW.tenant_id AND r.id = NEW.record_id;
                    IF kind IS NULL THEN
                        RETURN NEW;
                    END IF;
                    IF kind = 'nutrition_guidance' THEN
                        IF NEW.guidance_minutes IS NULL OR NEW.guidance_form IS NULL THEN
                            RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '栄養指導の記録の版には指導の時間と形が要ります';
                        END IF;
                    ELSIF NEW.guidance_minutes IS NOT NULL OR NEW.guidance_form IS NOT NULL THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '栄養指導でない記録の版に指導の時間・形は入れられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER record_version_guidance_guard BEFORE INSERT ON records.record_version
                FOR EACH ROW EXECUTE FUNCTION records.record_version_guidance_guard();
                """);

            // ---- 医療機関の分離と権限（5.1）。新しい2つの表は追記だけ（SELECT・INSERT） ----
            foreach (var table in NewTables)
            {
                migrationBuilder.EnableTenantIsolation("records", table);
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON records.{table} TO zero_app;");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS record_version_guidance_guard ON records.record_version;
                DROP FUNCTION IF EXISTS records.record_version_guidance_guard();
                """);

            migrationBuilder.DropTable(
                name: "nutrition_record_read",
                schema: "records");

            migrationBuilder.DropTable(
                name: "nutrition_record_void_ack",
                schema: "records");

            migrationBuilder.Sql("""
                ALTER TABLE records.clinical_record DROP CONSTRAINT IF EXISTS uq_clinical_record_nutrition_requester;
                ALTER TABLE records.record_voiding DROP CONSTRAINT IF EXISTS uq_record_voiding_record_patient;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_record_version_guidance_form",
                schema: "records",
                table: "record_version");

            migrationBuilder.DropCheckConstraint(
                name: "ck_record_version_guidance_minutes",
                schema: "records",
                table: "record_version");

            migrationBuilder.DropCheckConstraint(
                name: "ck_record_draft_guidance_form",
                schema: "records",
                table: "record_draft");

            migrationBuilder.DropCheckConstraint(
                name: "ck_record_draft_guidance_minutes",
                schema: "records",
                table: "record_draft");

            migrationBuilder.DropIndex(
                name: "ix_clinical_record_tenant_id_nutrition_request_id",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropIndex(
                name: "ix_clinical_record_tenant_id_nutrition_requested_by",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropCheckConstraint(
                name: "ck_clinical_record_nutrition_request_pair",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropCheckConstraint(
                name: "ck_clinical_record_nutrition_request_type",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropCheckConstraint(
                name: "ck_clinical_record_type",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropColumn(
                name: "guidance_form",
                schema: "records",
                table: "record_version");

            migrationBuilder.DropColumn(
                name: "guidance_minutes",
                schema: "records",
                table: "record_version");

            migrationBuilder.DropColumn(
                name: "guidance_form",
                schema: "records",
                table: "record_draft");

            migrationBuilder.DropColumn(
                name: "guidance_minutes",
                schema: "records",
                table: "record_draft");

            migrationBuilder.DropColumn(
                name: "nutrition_request_id",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropColumn(
                name: "nutrition_requested_by",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.AddCheckConstraint(
                name: "ck_clinical_record_type",
                schema: "records",
                table: "clinical_record",
                sql: "record_type IN ('physician_soap', 'physician_addendum')");
        }
    }
}
