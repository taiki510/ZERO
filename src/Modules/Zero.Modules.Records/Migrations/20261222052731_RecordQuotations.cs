using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Records.Migrations
{
    /// <summary>
    /// O欄への引用（#535、docs/specs/record-quotations.md 5.1、ADR-0052）。下書きの引用（外した印 removed_revision だけを変えられる）と、確定した版の引用
    /// （追記だけ。版の行より先に、同じトランザクションの中でだけ入れられる）の2表を作り、予診の測定値に複合の外部キーの参照先の一意を足す。
    /// 複合の外部キー・所有者のトリガー・権限は EF のモデルに出ないものを SQL で置く（エンティティ側に一文ある）。トリガーの関数は所有者が置き
    /// （SECURITY INVOKER）、文言に値を入れない。SQLSTATE は ZR001（守る列）・ZR002（閉じた下書き）・ZR003（確定した版の封）。
    /// </summary>
    public partial class RecordQuotations : Migration
    {
        private static readonly string[] MeasurementReferenceColumns = ["tenant_id", "id", "version_id", "patient_id"];
        private static readonly string[] LiveSourceColumns = ["tenant_id", "record_id", "version_number", "attempt_number", "source_kind", "source_id"];
        private static readonly string[] DraftPositionColumns = ["tenant_id", "record_id", "version_number", "attempt_number", "position"];
        private static readonly string[] VersionRecordColumns = ["tenant_id", "record_id"];
        private static readonly string[] VersionPositionColumns = ["tenant_id", "version_id", "position"];
        private static readonly string[] VersionSourceColumns = ["tenant_id", "version_id", "source_kind", "source_id"];

        /// <summary>この移行で作る表。</summary>
        private static readonly string[] NewTables = ["record_draft_quotation", "record_version_quotation"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "uq_preinterview_measurement_version_patient",
                schema: "records",
                table: "preinterview_measurement",
                columns: MeasurementReferenceColumns);

            migrationBuilder.CreateTable(
                name: "record_draft_quotation",
                schema: "records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    attempt_number = table.Column<short>(type: "smallint", nullable: false),
                    added_revision = table.Column<int>(type: "integer", nullable: false),
                    removed_revision = table.Column<int>(type: "integer", nullable: true),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    position = table.Column<short>(type: "smallint", nullable: false),
                    source_kind = table.Column<string>(type: "text", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    preinterview_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lab_report_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lab_link_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lab_result_version = table.Column<int>(type: "integer", nullable: true),
                    item_name = table.Column<string>(type: "text", nullable: false),
                    value_text = table.Column<string>(type: "text", nullable: false),
                    unit = table.Column<string>(type: "text", nullable: false),
                    measured_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    collected_on = table.Column<DateOnly>(type: "date", nullable: true),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: true),
                    quoted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    quoted_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_record_draft_quotation", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_record_draft_quotation_added_revision", "added_revision >= 1");
                    table.CheckConstraint("ck_record_draft_quotation_item_name", "char_length(item_name) BETWEEN 1 AND CASE WHEN source_kind = 'preinterview_measurement' THEN 40 ELSE 60 END AND item_name !~ '[[:cntrl:]]'");
                    table.CheckConstraint("ck_record_draft_quotation_lab_result_version", "lab_result_version IS NULL OR lab_result_version >= 1");
                    table.CheckConstraint("ck_record_draft_quotation_position", "position BETWEEN 1 AND 100");
                    table.CheckConstraint("ck_record_draft_quotation_removed_revision", "removed_revision IS NULL OR removed_revision > added_revision");
                    table.CheckConstraint("ck_record_draft_quotation_section", "section = 'objective'");
                    table.CheckConstraint("ck_record_draft_quotation_source", "(source_kind = 'preinterview_measurement' AND preinterview_version_id IS NOT NULL AND measured_at IS NOT NULL AND recorded_by IS NOT NULL AND lab_report_id IS NULL AND lab_link_id IS NULL AND lab_result_version IS NULL AND collected_on IS NULL) OR (source_kind = 'lab_result' AND lab_report_id IS NOT NULL AND lab_link_id IS NOT NULL AND lab_result_version IS NOT NULL AND collected_on IS NOT NULL AND preinterview_version_id IS NULL AND measured_at IS NULL AND recorded_by IS NULL)");
                    table.CheckConstraint("ck_record_draft_quotation_source_kind", "source_kind IN ('preinterview_measurement', 'lab_result')");
                    table.CheckConstraint("ck_record_draft_quotation_unit", "char_length(unit) <= 20 AND unit !~ '[[:cntrl:]]'");
                    table.CheckConstraint("ck_record_draft_quotation_value_text", "char_length(value_text) BETWEEN 1 AND 200 AND value_text !~ '[[:cntrl:]]'");
                });

            migrationBuilder.CreateTable(
                name: "record_version_quotation",
                schema: "records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    position = table.Column<short>(type: "smallint", nullable: false),
                    source_kind = table.Column<string>(type: "text", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    preinterview_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lab_report_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lab_link_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lab_result_version = table.Column<int>(type: "integer", nullable: true),
                    item_name = table.Column<string>(type: "text", nullable: false),
                    value_text = table.Column<string>(type: "text", nullable: false),
                    unit = table.Column<string>(type: "text", nullable: false),
                    measured_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    collected_on = table.Column<DateOnly>(type: "date", nullable: true),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: true),
                    quoted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    quoted_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_record_version_quotation", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_record_version_quotation_item_name", "char_length(item_name) BETWEEN 1 AND CASE WHEN source_kind = 'preinterview_measurement' THEN 40 ELSE 60 END AND item_name !~ '[[:cntrl:]]'");
                    table.CheckConstraint("ck_record_version_quotation_lab_result_version", "lab_result_version IS NULL OR lab_result_version >= 1");
                    table.CheckConstraint("ck_record_version_quotation_position", "position BETWEEN 1 AND 100");
                    table.CheckConstraint("ck_record_version_quotation_section", "section = 'objective'");
                    table.CheckConstraint("ck_record_version_quotation_source", "(source_kind = 'preinterview_measurement' AND preinterview_version_id IS NOT NULL AND measured_at IS NOT NULL AND recorded_by IS NOT NULL AND lab_report_id IS NULL AND lab_link_id IS NULL AND lab_result_version IS NULL AND collected_on IS NULL) OR (source_kind = 'lab_result' AND lab_report_id IS NOT NULL AND lab_link_id IS NOT NULL AND lab_result_version IS NOT NULL AND collected_on IS NOT NULL AND preinterview_version_id IS NULL AND measured_at IS NULL AND recorded_by IS NULL)");
                    table.CheckConstraint("ck_record_version_quotation_source_kind", "source_kind IN ('preinterview_measurement', 'lab_result')");
                    table.CheckConstraint("ck_record_version_quotation_unit", "char_length(unit) <= 20 AND unit !~ '[[:cntrl:]]'");
                    table.CheckConstraint("ck_record_version_quotation_value_text", "char_length(value_text) BETWEEN 1 AND 200 AND value_text !~ '[[:cntrl:]]'");
                });

            migrationBuilder.CreateIndex(
                name: "uq_record_draft_quotation_live_source",
                schema: "records",
                table: "record_draft_quotation",
                columns: LiveSourceColumns,
                unique: true,
                filter: "removed_revision IS NULL");

            migrationBuilder.CreateIndex(
                name: "uq_record_draft_quotation_position",
                schema: "records",
                table: "record_draft_quotation",
                columns: DraftPositionColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_record_version_quotation_tenant_id_record_id",
                schema: "records",
                table: "record_version_quotation",
                columns: VersionRecordColumns);

            migrationBuilder.CreateIndex(
                name: "uq_record_version_quotation_position",
                schema: "records",
                table: "record_version_quotation",
                columns: VersionPositionColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_record_version_quotation_source",
                schema: "records",
                table: "record_version_quotation",
                columns: VersionSourceColumns,
                unique: true);

            // ---- 複合の外部キー（5.1） ----
            // 引用の患者は記録の患者で、予診の引用なら測定値の患者とも同じ（別の患者の測定値を引用できない）。検査結果は別のスキーマなので外部キーを張らず、
            // 保存・確定の照らしと書き出しの取り込みで確かめる。
            foreach (var table in NewTables)
            {
                migrationBuilder.Sql($"""
                    ALTER TABLE records.{table}
                      ADD CONSTRAINT fk_{table}_record_patient FOREIGN KEY (tenant_id, record_id, patient_id)
                        REFERENCES records.clinical_record (tenant_id, id, patient_id),
                      ADD CONSTRAINT fk_{table}_measurement FOREIGN KEY (tenant_id, source_id, preinterview_version_id, patient_id)
                        REFERENCES records.preinterview_measurement (tenant_id, id, version_id, patient_id);
                    """);
            }

            // 版の引用は版の行より先に書くので、版への外部キーはコミットのときに照らす（EF Core は遅らせる外部キーを作れない）。
            migrationBuilder.Sql("""
                ALTER TABLE records.record_draft_quotation
                  ADD CONSTRAINT fk_record_draft_quotation_draft FOREIGN KEY (tenant_id, record_id, version_number, attempt_number)
                    REFERENCES records.record_draft (tenant_id, record_id, version_number, attempt_number);
                ALTER TABLE records.record_version_quotation
                  ADD CONSTRAINT fk_record_version_quotation_version FOREIGN KEY (tenant_id, version_id, record_id)
                    REFERENCES records.record_version (tenant_id, id, record_id) DEFERRABLE INITIALLY DEFERRED;
                """);

            // ---- 下書きの引用のトリガー（5.1）：変えられるのは外した印だけ。確定・破棄した下書きの引用は足せず、外せない ----
            // 下書きの行を FOR SHARE で読み、確定・破棄と1件ずつにする（record_draft_discard_guard と同じ形）。下書きが見えない（存在しない・別の医療機関）ときは
            // 外部キーと行単位のセキュリティに任せる。
            migrationBuilder.Sql("""
                CREATE FUNCTION records.record_draft_quotation_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                DECLARE
                    finalized uuid;
                BEGIN
                    IF TG_OP = 'UPDATE' THEN
                        IF to_jsonb(NEW) - 'removed_revision' IS DISTINCT FROM to_jsonb(OLD) - 'removed_revision' THEN
                            RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = 'records.record_draft_quotation は、外した印のほかは書き換えられません';
                        END IF;
                        IF OLD.removed_revision IS NOT NULL THEN
                            RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = '外した引用の印は変えられません';
                        END IF;
                    END IF;
                    SELECT d.finalized_version_id INTO finalized FROM records.record_draft d
                    WHERE d.tenant_id = NEW.tenant_id AND d.record_id = NEW.record_id
                      AND d.version_number = NEW.version_number AND d.attempt_number = NEW.attempt_number
                    FOR SHARE;
                    IF finalized IS NOT NULL THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '確定した下書きの引用は変えられません';
                    END IF;
                    IF EXISTS (SELECT 1 FROM records.record_draft_discard x
                               WHERE x.tenant_id = NEW.tenant_id AND x.record_id = NEW.record_id
                                 AND x.version_number = NEW.version_number AND x.attempt_number = NEW.attempt_number) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '破棄した下書きの引用は変えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER record_draft_quotation_guard BEFORE INSERT OR UPDATE ON records.record_draft_quotation
                FOR EACH ROW EXECUTE FUNCTION records.record_draft_quotation_guard();
                """);

            // ---- 確定した版の封（5.1）：既にある版に引用を足さない。確定した版の引用は、所有者でも書き換え・削除しない ----
            // 足す側は AFTER INSERT（CHECK・外部キーの拒否を先に出す。名前の順で外部キーの照らしの後に動く）。版の ID は確定の中で作り、コミットするまで
            // 外に出ないので、版の行があるのは確定した後だけ。
            migrationBuilder.Sql("""
                CREATE FUNCTION records.record_version_quotation_seal() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM records.record_version v WHERE v.tenant_id = NEW.tenant_id AND v.id = NEW.version_id) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR003', MESSAGE = '確定した版に、後から引用は足せません';
                    END IF;
                    RETURN NULL;
                END
                $$;
                CREATE TRIGGER record_version_quotation_seal AFTER INSERT ON records.record_version_quotation
                FOR EACH ROW EXECUTE FUNCTION records.record_version_quotation_seal();

                CREATE FUNCTION records.record_version_quotation_append_only() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    RAISE EXCEPTION USING ERRCODE = 'ZR003', MESSAGE = '確定した版の引用は書き換え・削除できません';
                END
                $$;
                CREATE TRIGGER record_version_quotation_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON records.record_version_quotation
                FOR EACH STATEMENT EXECUTE FUNCTION records.record_version_quotation_append_only();
                """);

            // ---- 医療機関の分離と権限（5節の表） ----
            foreach (var table in NewTables)
            {
                migrationBuilder.EnableTenantIsolation("records", table);
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON records.{table} TO zero_app;");
            }

            // 変えられる列（外した印）はトリガーが絞る。列単位の付与は、権限の一覧の試験が表ごとの一覧と照らせないので使わない（db-roles.md 6.2節）。
            migrationBuilder.Sql("GRANT UPDATE ON records.record_draft_quotation TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "record_draft_quotation",
                schema: "records");

            migrationBuilder.DropTable(
                name: "record_version_quotation",
                schema: "records");

            migrationBuilder.DropUniqueConstraint(
                name: "uq_preinterview_measurement_version_patient",
                schema: "records",
                table: "preinterview_measurement");

            // 表と一緒にトリガーは消えるので、残る関数を消す。
            migrationBuilder.Sql("""
                DROP FUNCTION IF EXISTS records.record_draft_quotation_guard();
                DROP FUNCTION IF EXISTS records.record_version_quotation_seal();
                DROP FUNCTION IF EXISTS records.record_version_quotation_append_only();
                """);
        }
    }
}
