using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Records.Migrations
{
    /// <summary>
    /// 確定した記録への追記（#548、docs/specs/record-addenda.md 5節）。表は足さず、記録の表に元の記録・元の版を指す3列を足す（既存の行は NULL のまま）。
    /// CHECK・複合の外部キー・所有者のトリガーは EF のモデルに出ないので SQL で置く（エンティティ側に一文ある）。トリガーの関数は所有者が置き（SECURITY INVOKER）、
    /// zero_app に EXECUTE を与えない（既定の権限で PUBLIC から外してある）。SQLSTATE は ZR002。記録ごとの勧告ロックの鍵は #422 のトリガーと同じ式。
    /// </summary>
    public partial class RecordAddenda : Migration
    {
        private static readonly string[] ColumnsTenantIdAddendumOfRecordId = ["tenant_id", "addendum_of_record_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_clinical_record_type",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.AddColumn<Guid>(
                name: "addendum_of_record_id",
                schema: "records",
                table: "clinical_record",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "addendum_of_version_id",
                schema: "records",
                table: "clinical_record",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "addendum_of_version_number",
                schema: "records",
                table: "clinical_record",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_clinical_record_tenant_id_addendum_of_record_id",
                schema: "records",
                table: "clinical_record",
                columns: ColumnsTenantIdAddendumOfRecordId);

            migrationBuilder.AddCheckConstraint(
                name: "ck_clinical_record_type",
                schema: "records",
                table: "clinical_record",
                sql: "record_type IN ('physician_soap', 'physician_addendum')");

            const string Lock = "PERFORM pg_advisory_xact_lock(hashtextextended(NEW.tenant_id::text || ':' || {0}::text, 422));";

            // ---- 列の形（5.1）。NULL になれる列の CHECK は、どちらの辺も NULL にならない形（IS NULL の比べ）で書く ----
            migrationBuilder.Sql("""
                ALTER TABLE records.clinical_record
                  ADD CONSTRAINT ck_clinical_record_addendum_type CHECK ((record_type = 'physician_addendum') = (addendum_of_record_id IS NOT NULL)),
                  ADD CONSTRAINT ck_clinical_record_addendum_version_pair CHECK ((addendum_of_record_id IS NULL) = (addendum_of_version_id IS NULL)),
                  ADD CONSTRAINT ck_clinical_record_addendum_version_number_pair CHECK ((addendum_of_version_id IS NULL) = (addendum_of_version_number IS NULL)),
                  ADD CONSTRAINT ck_clinical_record_addendum_not_self CHECK (addendum_of_record_id IS NULL OR addendum_of_record_id <> id),
                  ADD CONSTRAINT ck_clinical_record_rewrite_soap_only CHECK (rewrite_of_record_id IS NULL OR record_type = 'physician_soap'),
                  ADD CONSTRAINT fk_clinical_record_addendum_of_record FOREIGN KEY (tenant_id, addendum_of_record_id, patient_id)
                    REFERENCES records.clinical_record (tenant_id, id, patient_id),
                  ADD CONSTRAINT fk_clinical_record_addendum_of_version FOREIGN KEY (tenant_id, addendum_of_version_id, addendum_of_record_id, addendum_of_version_number)
                    REFERENCES records.record_version (tenant_id, id, record_id, version_number);
                """);

            // ---- 追記の行の INSERT（5.3 の1行目）：元の記録の勧告ロックを取ってから、(1) 元が取消されていない (2) 元が医師の SOAP（追記への追記でない）
            // (3) 受付・記録の文脈が元と同じ、を確かめる。元が見えない（存在しない・別の医療機関）ときは外部キーと行単位のセキュリティに任せる ----
            migrationBuilder.Sql($$"""
                CREATE FUNCTION records.clinical_record_addendum_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                DECLARE
                    original_type text;
                    original_context text;
                    original_encounter uuid;
                BEGIN
                    {{string.Format(System.Globalization.CultureInfo.InvariantCulture, Lock, "NEW.addendum_of_record_id")}}
                    SELECT o.record_type, o.record_context, o.encounter_id INTO original_type, original_context, original_encounter
                    FROM records.clinical_record o WHERE o.tenant_id = NEW.tenant_id AND o.id = NEW.addendum_of_record_id;
                    IF NOT FOUND THEN
                        RETURN NEW;
                    END IF;
                    IF EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.tenant_id = NEW.tenant_id AND x.record_id = NEW.addendum_of_record_id) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '取消した記録には追記できません';
                    END IF;
                    IF original_type <> 'physician_soap' THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '追記には追記できません';
                    END IF;
                    IF NEW.record_context IS DISTINCT FROM original_context OR NEW.encounter_id IS DISTINCT FROM original_encounter THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '追記の受付は元の記録の受付と同じでなければなりません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER clinical_record_addendum_guard BEFORE INSERT ON records.clinical_record
                FOR EACH ROW WHEN (NEW.addendum_of_record_id IS NOT NULL) EXECUTE FUNCTION records.clinical_record_addendum_guard();
                """);

            // ---- 取消の INSERT（5.3 の2行目。#422 の関数に (3) を足す）：その記録を元とする生きている追記があれば拒む。
            // 生きていない追記＝取消した追記か、確定した版がなく版1の下書きを破棄した追記（版1の試みは1つだけ。CHECK）。それ以外（下書きの行がない追記を含む）は
            // 生きているとみなす（安全な向き。アプリの作成は記録と下書きを同じトランザクションで足すので、下書きのない追記はできない） ----
            migrationBuilder.Sql($$"""
                CREATE OR REPLACE FUNCTION records.record_voiding_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                DECLARE
                    latest integer;
                BEGIN
                    {{string.Format(System.Globalization.CultureInfo.InvariantCulture, Lock, "NEW.record_id")}}
                    -- 版が見えない（存在しない記録・別の医療機関）ときは、外部キーと行単位のセキュリティに任せる。
                    SELECT max(v.version_number) INTO latest FROM records.record_version v WHERE v.tenant_id = NEW.tenant_id AND v.record_id = NEW.record_id;
                    IF latest IS NOT NULL AND NEW.voided_version_number IS DISTINCT FROM latest THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '取消できるのは最新の版だけです';
                    END IF;
                    IF EXISTS (SELECT 1 FROM records.record_draft d
                               WHERE d.tenant_id = NEW.tenant_id AND d.record_id = NEW.record_id AND d.finalized_version_id IS NULL
                                 AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard x
                                                 WHERE x.tenant_id = d.tenant_id AND x.record_id = d.record_id
                                                   AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number)) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '確定していない下書きがある記録は取消せません';
                    END IF;
                    IF EXISTS (SELECT 1 FROM records.clinical_record a
                               WHERE a.tenant_id = NEW.tenant_id AND a.addendum_of_record_id = NEW.record_id
                                 AND NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.tenant_id = a.tenant_id AND x.record_id = a.id)
                                 AND (EXISTS (SELECT 1 FROM records.record_version v WHERE v.tenant_id = a.tenant_id AND v.record_id = a.id)
                                      OR NOT EXISTS (SELECT 1 FROM records.record_draft_discard x
                                                     WHERE x.tenant_id = a.tenant_id AND x.record_id = a.id AND x.version_number = 1))) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '有効な追記がある記録は取消せません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 取消のトリガーの関数を #422 の形に戻す（追記の確かめを外す）。
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION records.record_voiding_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                DECLARE
                    latest integer;
                BEGIN
                    PERFORM pg_advisory_xact_lock(hashtextextended(NEW.tenant_id::text || ':' || NEW.record_id::text, 422));
                    SELECT max(v.version_number) INTO latest FROM records.record_version v WHERE v.tenant_id = NEW.tenant_id AND v.record_id = NEW.record_id;
                    IF latest IS NOT NULL AND NEW.voided_version_number IS DISTINCT FROM latest THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '取消できるのは最新の版だけです';
                    END IF;
                    IF EXISTS (SELECT 1 FROM records.record_draft d
                               WHERE d.tenant_id = NEW.tenant_id AND d.record_id = NEW.record_id AND d.finalized_version_id IS NULL
                                 AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard x
                                                 WHERE x.tenant_id = d.tenant_id AND x.record_id = d.record_id
                                                   AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number)) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '確定していない下書きがある記録は取消せません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                DROP TRIGGER IF EXISTS clinical_record_addendum_guard ON records.clinical_record;
                DROP FUNCTION IF EXISTS records.clinical_record_addendum_guard();
                ALTER TABLE records.clinical_record
                  DROP CONSTRAINT IF EXISTS fk_clinical_record_addendum_of_version,
                  DROP CONSTRAINT IF EXISTS fk_clinical_record_addendum_of_record,
                  DROP CONSTRAINT IF EXISTS ck_clinical_record_rewrite_soap_only,
                  DROP CONSTRAINT IF EXISTS ck_clinical_record_addendum_not_self,
                  DROP CONSTRAINT IF EXISTS ck_clinical_record_addendum_version_number_pair,
                  DROP CONSTRAINT IF EXISTS ck_clinical_record_addendum_version_pair,
                  DROP CONSTRAINT IF EXISTS ck_clinical_record_addendum_type;
                """);

            migrationBuilder.DropIndex(
                name: "ix_clinical_record_tenant_id_addendum_of_record_id",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropCheckConstraint(
                name: "ck_clinical_record_type",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropColumn(
                name: "addendum_of_record_id",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropColumn(
                name: "addendum_of_version_id",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropColumn(
                name: "addendum_of_version_number",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.AddCheckConstraint(
                name: "ck_clinical_record_type",
                schema: "records",
                table: "clinical_record",
                sql: "record_type IN ('physician_soap')");
        }
    }
}
