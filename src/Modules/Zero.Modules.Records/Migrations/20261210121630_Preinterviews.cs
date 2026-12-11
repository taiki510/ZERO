using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Records.Migrations
{
    /// <summary>
    /// 予診（測定値と聞き取り）と測定の項目の表（#531、docs/specs/preinterview.md 5節、ADR-0043）。CHECK・複合の外部キー・守る列のトリガー・行単位のセキュリティ・
    /// 権限は EF のモデルに出ないので SQL で置く（エンティティ側に一文ある）。
    /// </summary>
    public partial class Preinterviews : Migration
    {
        private static readonly string[] ColumnsTenantIdCode = ["tenant_id", "code"];

        private static readonly string[] ColumnsTenantIdCreatedByCreateRequestId = ["tenant_id", "created_by", "create_request_id"];

        private static readonly string[] ColumnsTenantIdEncounterId = ["tenant_id", "encounter_id"];

        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdIdPatientId = ["tenant_id", "id", "patient_id"];

        private static readonly string[] ColumnsTenantIdIdPatientIdEncounterId = ["tenant_id", "id", "patient_id", "encounter_id"];

        private static readonly string[] ColumnsTenantIdIdUnitDecimalPlaces = ["tenant_id", "id", "unit", "decimal_places"];

        private static readonly string[] ColumnsTenantIdItemId = ["tenant_id", "item_id"];

        private static readonly string[] ColumnsTenantIdItemIdUnitDecimalPlaces = ["tenant_id", "item_id", "unit", "decimal_places"];

        private static readonly string[] ColumnsTenantIdPatientId = ["tenant_id", "patient_id"];

        private static readonly string[] ColumnsTenantIdPreinterviewId = ["tenant_id", "preinterview_id"];

        private static readonly string[] ColumnsTenantIdPreinterviewIdPatientIdEncounterId = ["tenant_id", "preinterview_id", "patient_id", "encounter_id"];

        private static readonly string[] ColumnsTenantIdRecordedByRequestId = ["tenant_id", "recorded_by", "request_id"];

        private static readonly string[] ColumnsTenantIdVersionIdItemId = ["tenant_id", "version_id", "item_id"];

        private static readonly string[] ColumnsTenantIdVersionIdPatientId = ["tenant_id", "version_id", "patient_id"];

        private static readonly string[] ColumnsTenantIdVoidedByRequestId = ["tenant_id", "voided_by", "request_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "measurement_item",
                schema: "records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    standard_kind = table.Column<string>(type: "text", nullable: true),
                    name = table.Column<string>(type: "text", nullable: false),
                    unit = table.Column<string>(type: "text", nullable: false),
                    decimal_places = table.Column<short>(type: "smallint", nullable: false),
                    range_low = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: true),
                    range_high = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: true),
                    display_order = table.Column<int>(type: "integer", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    revision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_measurement_item", x => x.id);
                    table.UniqueConstraint("ak_measurement_item_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_measurement_item_tenant_id_id_unit_decimal_places", x => new { x.tenant_id, x.id, x.unit, x.decimal_places });
                });

            migrationBuilder.CreateTable(
                name: "preinterview",
                schema: "records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    create_request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_preinterview", x => x.id);
                    table.UniqueConstraint("ak_preinterview_tenant_id_id_patient_id_encounter_id", x => new { x.tenant_id, x.id, x.patient_id, x.encounter_id });
                });

            migrationBuilder.CreateTable(
                name: "measurement_item_change",
                schema: "records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    range_low = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: true),
                    range_high = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: true),
                    display_order = table.Column<int>(type: "integer", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_measurement_item_change", x => x.id);
                    table.ForeignKey(
                        name: "fk_measurement_item_change_measurement_item_tenant_id_item_id",
                        columns: x => new { x.tenant_id, x.item_id },
                        principalSchema: "records",
                        principalTable: "measurement_item",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "preinterview_version",
                schema: "records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    preinterview_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    previous_version_number = table.Column<int>(type: "integer", nullable: true),
                    measured_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    interview = table.Column<string>(type: "text", nullable: true),
                    correction_reason = table.Column<string>(type: "text", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_profession = table.Column<string>(type: "text", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_preinterview_version", x => x.id);
                    table.UniqueConstraint("ak_preinterview_version_tenant_id_id_patient_id", x => new { x.tenant_id, x.id, x.patient_id });
                    table.UniqueConstraint("ak_preinterview_version_tenant_id_preinterview_id_version_numb", x => new { x.tenant_id, x.preinterview_id, x.version_number });
                    table.ForeignKey(
                        name: "fk_preinterview_version_preinterview_tenant_id_preinterview_id",
                        columns: x => new { x.tenant_id, x.preinterview_id, x.patient_id, x.encounter_id },
                        principalSchema: "records",
                        principalTable: "preinterview",
                        principalColumns: ColumnsTenantIdIdPatientIdEncounterId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "preinterview_voiding",
                schema: "records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    preinterview_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    voided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    voided_by = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_preinterview_voiding", x => x.id);
                    table.ForeignKey(
                        name: "fk_preinterview_voiding_preinterview_tenant_id_preinterview_id",
                        columns: x => new { x.tenant_id, x.preinterview_id, x.patient_id, x.encounter_id },
                        principalSchema: "records",
                        principalTable: "preinterview",
                        principalColumns: ColumnsTenantIdIdPatientIdEncounterId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "preinterview_measurement",
                schema: "records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unit = table.Column<string>(type: "text", nullable: false),
                    decimal_places = table.Column<short>(type: "smallint", nullable: false),
                    value = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: false),
                    range_low = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: true),
                    range_high = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: true),
                    out_of_range_confirmed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_preinterview_measurement", x => x.id);
                    table.ForeignKey(
                        name: "fk_preinterview_measurement_measurement_item_tenant_id_item_id",
                        columns: x => new { x.tenant_id, x.item_id, x.unit, x.decimal_places },
                        principalSchema: "records",
                        principalTable: "measurement_item",
                        principalColumns: ColumnsTenantIdIdUnitDecimalPlaces,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_preinterview_measurement_preinterview_version_tenant_id_ver",
                        columns: x => new { x.tenant_id, x.version_id, x.patient_id },
                        principalSchema: "records",
                        principalTable: "preinterview_version",
                        principalColumns: ColumnsTenantIdIdPatientId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_measurement_item_tenant_id_code",
                schema: "records",
                table: "measurement_item",
                columns: ColumnsTenantIdCode,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_measurement_item_change_tenant_id_item_id",
                schema: "records",
                table: "measurement_item_change",
                columns: ColumnsTenantIdItemId);

            migrationBuilder.CreateIndex(
                name: "ix_preinterview_tenant_id_created_by_create_request_id",
                schema: "records",
                table: "preinterview",
                columns: ColumnsTenantIdCreatedByCreateRequestId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_preinterview_tenant_id_encounter_id",
                schema: "records",
                table: "preinterview",
                columns: ColumnsTenantIdEncounterId);

            migrationBuilder.CreateIndex(
                name: "ix_preinterview_tenant_id_patient_id",
                schema: "records",
                table: "preinterview",
                columns: ColumnsTenantIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_preinterview_measurement_tenant_id_item_id_unit_decimal_pla",
                schema: "records",
                table: "preinterview_measurement",
                columns: ColumnsTenantIdItemIdUnitDecimalPlaces);

            migrationBuilder.CreateIndex(
                name: "ix_preinterview_measurement_tenant_id_version_id_item_id",
                schema: "records",
                table: "preinterview_measurement",
                columns: ColumnsTenantIdVersionIdItemId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_preinterview_measurement_tenant_id_version_id_patient_id",
                schema: "records",
                table: "preinterview_measurement",
                columns: ColumnsTenantIdVersionIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_preinterview_version_tenant_id_preinterview_id_patient_id_e",
                schema: "records",
                table: "preinterview_version",
                columns: ColumnsTenantIdPreinterviewIdPatientIdEncounterId);

            migrationBuilder.CreateIndex(
                name: "ix_preinterview_version_tenant_id_recorded_by_request_id",
                schema: "records",
                table: "preinterview_version",
                columns: ColumnsTenantIdRecordedByRequestId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_preinterview_voiding_tenant_id_preinterview_id",
                schema: "records",
                table: "preinterview_voiding",
                columns: ColumnsTenantIdPreinterviewId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_preinterview_voiding_tenant_id_preinterview_id_patient_id_e",
                schema: "records",
                table: "preinterview_voiding",
                columns: ColumnsTenantIdPreinterviewIdPatientIdEncounterId);

            migrationBuilder.CreateIndex(
                name: "ix_preinterview_voiding_tenant_id_voided_by_request_id",
                schema: "records",
                table: "preinterview_voiding",
                columns: ColumnsTenantIdVoidedByRequestId,
                unique: true);

            const string Blank = @"E' \t\n\r\f\x0B　'";
            const string Ctrl = @"'[\x01-\x08\x0B\x0C\x0E-\x1F\x7F]'";

            // ---- 測定の項目（5.2） ----
            migrationBuilder.Sql($"""
                ALTER TABLE records.measurement_item
                  ADD CONSTRAINT ck_measurement_item_code CHECK (code ~ '^[a-z0-9_]+$' AND char_length(code) BETWEEN 1 AND 40),
                  ADD CONSTRAINT ck_measurement_item_standard_kind CHECK (standard_kind IS NULL OR standard_kind IN ({MeasurementCodes.StandardKindSqlList})),
                  ADD CONSTRAINT ck_measurement_item_name CHECK (char_length(name) BETWEEN 1 AND 40 AND length(btrim(name, {Blank})) >= 1 AND name !~ {Ctrl} AND name !~ '[\n\r\t]'),
                  ADD CONSTRAINT ck_measurement_item_unit CHECK (unit IN ({MeasurementCodes.UnitSqlList})),
                  ADD CONSTRAINT ck_measurement_item_decimal_places CHECK (decimal_places BETWEEN 0 AND 2),
                  ADD CONSTRAINT ck_measurement_item_standard_pair CHECK ({MeasurementCodes.StandardPairCheckSql}),
                  ADD CONSTRAINT ck_measurement_item_range CHECK (
                    (range_low IS NULL AND range_high IS NULL)
                    OR (range_low IS NOT NULL AND range_high IS NOT NULL AND 0 <= range_low AND range_low <= range_high
                        AND range_low = round(range_low, decimal_places) AND range_high = round(range_high, decimal_places))),
                  ADD CONSTRAINT ck_measurement_item_revision CHECK (revision >= 1);
                CREATE UNIQUE INDEX ux_measurement_item_active_standard_kind ON records.measurement_item (tenant_id, standard_kind)
                  WHERE active AND standard_kind IS NOT NULL;
                """);

            // 書き換えさせない列（tenant_id・id・code・standard_kind・unit・decimal_places）。所有者のトリガーで拒む（visit-flow.md 5節の形。SQLSTATE ZR001）。
            migrationBuilder.Sql("""
                CREATE FUNCTION records.measurement_item_keep_identity() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                       OR NEW.id IS DISTINCT FROM OLD.id
                       OR NEW.code IS DISTINCT FROM OLD.code
                       OR NEW.standard_kind IS DISTINCT FROM OLD.standard_kind
                       OR NEW.unit IS DISTINCT FROM OLD.unit
                       OR NEW.decimal_places IS DISTINCT FROM OLD.decimal_places THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = 'records.measurement_item の符号・標準の種類・単位・小数の桁は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER measurement_item_keep_identity BEFORE UPDATE ON records.measurement_item
                FOR EACH ROW EXECUTE FUNCTION records.measurement_item_keep_identity();
                """);

            migrationBuilder.Sql($"""
                ALTER TABLE records.measurement_item_change
                  ALTER COLUMN changed_at SET DEFAULT now(),
                  ADD CONSTRAINT ck_measurement_item_change_kind CHECK (kind IN ('created','updated')),
                  ADD CONSTRAINT ck_measurement_item_change_range CHECK ((range_low IS NULL) = (range_high IS NULL));
                """);

            // ---- 予診（5.3） ----
            migrationBuilder.Sql("""
                ALTER TABLE records.preinterview
                  ALTER COLUMN created_at SET DEFAULT now();
                """);
            migrationBuilder.Sql($"""
                ALTER TABLE records.preinterview_version
                  ALTER COLUMN recorded_at SET DEFAULT now(),
                  ADD CONSTRAINT ck_preinterview_version_version_number CHECK (version_number >= 1),
                  ADD CONSTRAINT ck_preinterview_version_sequence CHECK (
                    (version_number = 1 AND previous_version_number IS NULL AND correction_reason IS NULL)
                    OR (version_number > 1 AND previous_version_number IS NOT NULL AND previous_version_number = version_number - 1
                        AND correction_reason IS NOT NULL AND char_length(correction_reason) <= 200 AND length(btrim(correction_reason, {Blank})) >= 1)),
                  ADD CONSTRAINT ck_preinterview_version_interview CHECK (
                    interview IS NULL OR (char_length(interview) BETWEEN 1 AND 2000 AND interview !~ {Ctrl})),
                  ADD CONSTRAINT ck_preinterview_version_profession CHECK (recorded_profession IN ('physician','nurse','dietitian')),
                  ADD CONSTRAINT fk_preinterview_version_previous FOREIGN KEY (tenant_id, preinterview_id, previous_version_number)
                    REFERENCES records.preinterview_version (tenant_id, preinterview_id, version_number);
                """);

            // ---- 測定値（5.4）：範囲の写しと「確かめた ⇔ 値が写しの範囲の外」 ----
            migrationBuilder.Sql("""
                ALTER TABLE records.preinterview_measurement
                  ADD CONSTRAINT ck_preinterview_measurement_value CHECK (value >= 0 AND value = round(value, decimal_places)),
                  ADD CONSTRAINT ck_preinterview_measurement_range CHECK (
                    (range_low IS NULL AND range_high IS NULL) OR (range_low IS NOT NULL AND range_high IS NOT NULL AND range_low <= range_high)),
                  ADD CONSTRAINT ck_preinterview_measurement_out_of_range CHECK (
                    out_of_range_confirmed = COALESCE(value < range_low OR value > range_high, false));
                """);

            // ---- 取消（5.5） ----
            migrationBuilder.Sql($"""
                ALTER TABLE records.preinterview_voiding
                  ALTER COLUMN voided_at SET DEFAULT now(),
                  ADD CONSTRAINT ck_preinterview_voiding_reason CHECK (char_length(reason) <= 200 AND length(btrim(reason, {Blank})) >= 1);
                """);

            // ---- 医療機関の分離と権限（5.1）。行は消させない（DELETE を与えない）。項目だけ UPDATE を与える ----
            foreach (var table in new[] { "measurement_item", "measurement_item_change", "preinterview", "preinterview_version", "preinterview_measurement", "preinterview_voiding" })
            {
                migrationBuilder.EnableTenantIsolation("records", table);
            }

            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON records.measurement_item TO zero_app;");
            foreach (var table in new[] { "measurement_item_change", "preinterview", "preinterview_version", "preinterview_measurement", "preinterview_voiding" })
            {
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON records.{table} TO zero_app;");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS measurement_item_keep_identity ON records.measurement_item;
                DROP FUNCTION IF EXISTS records.measurement_item_keep_identity();
                """);
            migrationBuilder.DropTable(
                name: "measurement_item_change",
                schema: "records");

            migrationBuilder.DropTable(
                name: "preinterview_measurement",
                schema: "records");

            migrationBuilder.DropTable(
                name: "preinterview_voiding",
                schema: "records");

            migrationBuilder.DropTable(
                name: "measurement_item",
                schema: "records");

            migrationBuilder.DropTable(
                name: "preinterview_version",
                schema: "records");

            migrationBuilder.DropTable(
                name: "preinterview",
                schema: "records");
        }
    }
}
