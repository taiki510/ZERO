using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Records.Migrations
{
    /// <summary>
    /// 確定した記録の訂正・取消・下書きの破棄・書き直し（#422、docs/specs/record-corrections.md 5節、ADR-0037）。
    /// 既存の行は書き換えない（列は既定値つきの追加だけ。新しい CHECK・外部キーは既存の版1の行と下書きが満たす）。
    /// 外部キー・CHECK・所有者のトリガーは EF のモデルに出ないので、SQL で置く（エンティティ側に一文ある）。
    /// トリガーは記録ごとの勧告ロック（5.4）を取る。鍵は hashtextextended(tenant_id || ':' || record_id, <see cref="RecordsModule.RecordLockSeed"/>) で、
    /// アプリ（RecordStore.LockRecordAsync）も同じ式で取る（関数にすると zero_app に EXECUTE が要るため、式を書く）。
    /// </summary>
    public partial class RecordCorrections : Migration
    {
        private static readonly string[] ColumnsTenantIdIdPatientIdAuthor = ["tenant_id", "id", "patient_id", "author"];

        private static readonly string[] ColumnsTenantIdIdRecordIdVersionNumber = ["tenant_id", "id", "record_id", "version_number"];

        private static readonly string[] ColumnsTenantIdRecordIdVersionNumber = ["tenant_id", "record_id", "version_number"];

        private static readonly string[] ColumnsTenantIdRecordIdVersionNumberAttemptNumber = ["tenant_id", "record_id", "version_number", "attempt_number"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "pk_record_draft",
                schema: "records",
                table: "record_draft");

            migrationBuilder.AddColumn<int>(
                name: "supersedes_version_number",
                schema: "records",
                table: "record_version",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "attempt_number",
                schema: "records",
                table: "record_draft",
                type: "smallint",
                nullable: false,
                defaultValue: (short)1);

            migrationBuilder.AddColumn<Guid>(
                name: "base_version_id",
                schema: "records",
                table: "record_draft",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "base_version_number",
                schema: "records",
                table: "record_draft",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "correction_reason",
                schema: "records",
                table: "record_draft",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "create_request_id",
                schema: "records",
                table: "record_draft",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "previous_attempt_number",
                schema: "records",
                table: "record_draft",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rewrite_of_patient_id",
                schema: "records",
                table: "clinical_record",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rewrite_of_record_id",
                schema: "records",
                table: "clinical_record",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_record_version_tenant_id_id_record_id_version_number",
                schema: "records",
                table: "record_version",
                columns: ColumnsTenantIdIdRecordIdVersionNumber);

            migrationBuilder.AddPrimaryKey(
                name: "pk_record_draft",
                schema: "records",
                table: "record_draft",
                columns: ColumnsTenantIdRecordIdVersionNumberAttemptNumber);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_clinical_record_tenant_id_id_patient_id_author",
                schema: "records",
                table: "clinical_record",
                columns: ColumnsTenantIdIdPatientIdAuthor);

            migrationBuilder.CreateTable(
                name: "record_draft_discard",
                schema: "records",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    attempt_number = table.Column<short>(type: "smallint", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    discarded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    discarded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_record_draft_discard", x => new { x.tenant_id, x.record_id, x.version_number, x.attempt_number });
                });

            migrationBuilder.CreateTable(
                name: "record_voiding",
                schema: "records",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author = table.Column<Guid>(type: "uuid", nullable: false),
                    voided_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    voided_version_number = table.Column<int>(type: "integer", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    voided_by = table.Column<Guid>(type: "uuid", nullable: false),
                    voided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    void_request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_record_voiding", x => new { x.tenant_id, x.record_id });
                });

            const string Blank = @"E' \t\n\r\f\x0B　'";
            const string Lock = "PERFORM pg_advisory_xact_lock(hashtextextended(NEW.tenant_id::text || ':' || {0}::text, 422));";

            // ---- 記録（書き直しの元。5.2） ----
            migrationBuilder.Sql("""
                ALTER TABLE records.clinical_record
                  ADD CONSTRAINT ck_clinical_record_rewrite_pair CHECK ((rewrite_of_record_id IS NULL) = (rewrite_of_patient_id IS NULL)),
                  ADD CONSTRAINT ck_clinical_record_rewrite_other_patient CHECK (rewrite_of_patient_id IS NULL OR rewrite_of_patient_id <> patient_id);
                """);

            // ---- 確定した版（5.2） ----
            migrationBuilder.Sql($"""
                ALTER TABLE records.record_version
                  DROP CONSTRAINT fk_record_version_clinical_record_tenant_id_record_id_patient_,
                  DROP CONSTRAINT fk_record_version_record_version_tenant_id_supersedes_version_,
                  DROP CONSTRAINT ck_record_version_correction_reason,
                  ADD CONSTRAINT ck_record_version_supersedes_number_pair CHECK ((supersedes_version_id IS NULL) = (supersedes_version_number IS NULL)),
                  ADD CONSTRAINT ck_record_version_supersedes_previous CHECK (supersedes_version_number IS NULL OR supersedes_version_number = version_number - 1),
                  ADD CONSTRAINT ck_record_version_correction_reason CHECK (
                    (version_number = 1 AND correction_reason IS NULL)
                    OR (version_number > 1 AND correction_reason IS NOT NULL AND length(btrim(correction_reason, {Blank})) >= 1 AND char_length(correction_reason) <= 500)),
                  ADD CONSTRAINT fk_record_version_clinical_record_author FOREIGN KEY (tenant_id, record_id, patient_id, author)
                    REFERENCES records.clinical_record (tenant_id, id, patient_id, author),
                  ADD CONSTRAINT fk_record_version_supersedes_previous FOREIGN KEY (tenant_id, supersedes_version_id, record_id, supersedes_version_number)
                    REFERENCES records.record_version (tenant_id, id, record_id, version_number);
                """);

            // ---- 下書き（5.2） ----
            migrationBuilder.Sql($"""
                ALTER TABLE records.record_draft
                  DROP CONSTRAINT fk_record_draft_clinical_record_tenant_id_record_id_patient_id,
                  DROP CONSTRAINT fk_record_draft_versions_tenant_id_finalized_version_id_record,
                  ADD CONSTRAINT ck_record_draft_attempt_number CHECK (attempt_number >= 1),
                  ADD CONSTRAINT ck_record_draft_version_1_single_attempt CHECK (version_number > 1 OR attempt_number = 1),
                  ADD CONSTRAINT ck_record_draft_previous_attempt_presence CHECK ((attempt_number = 1) = (previous_attempt_number IS NULL)),
                  ADD CONSTRAINT ck_record_draft_previous_attempt CHECK (previous_attempt_number IS NULL OR previous_attempt_number = attempt_number - 1),
                  ADD CONSTRAINT ck_record_draft_base_version_presence CHECK ((version_number = 1) = (base_version_id IS NULL)),
                  ADD CONSTRAINT ck_record_draft_base_version_pair CHECK ((base_version_id IS NULL) = (base_version_number IS NULL)),
                  ADD CONSTRAINT ck_record_draft_base_version_previous CHECK (base_version_number IS NULL OR base_version_number = version_number - 1),
                  ADD CONSTRAINT ck_record_draft_correction_reason_version CHECK (version_number > 1 OR correction_reason IS NULL),
                  ADD CONSTRAINT ck_record_draft_correction_reason_length CHECK (correction_reason IS NULL OR char_length(correction_reason) <= 500),
                  ADD CONSTRAINT ck_record_draft_create_request_id CHECK ((version_number = 1) = (create_request_id IS NULL)),
                  ADD CONSTRAINT uq_record_draft_create_request UNIQUE (tenant_id, author, create_request_id),
                  ADD CONSTRAINT uq_record_draft_attempt_identity UNIQUE (tenant_id, record_id, version_number, attempt_number, patient_id, author),
                  ADD CONSTRAINT fk_record_draft_clinical_record_author FOREIGN KEY (tenant_id, record_id, patient_id, author)
                    REFERENCES records.clinical_record (tenant_id, id, patient_id, author),
                  ADD CONSTRAINT fk_record_draft_finalized_version FOREIGN KEY (tenant_id, finalized_version_id, record_id, version_number)
                    REFERENCES records.record_version (tenant_id, id, record_id, version_number),
                  ADD CONSTRAINT fk_record_draft_base_version FOREIGN KEY (tenant_id, base_version_id, record_id, base_version_number)
                    REFERENCES records.record_version (tenant_id, id, record_id, version_number);
                """);

            // ---- 取消（5.3） ----
            migrationBuilder.Sql($"""
                ALTER TABLE records.record_voiding
                  ALTER COLUMN voided_at SET DEFAULT now(),
                  ADD CONSTRAINT ck_record_voiding_reason CHECK (length(btrim(reason, {Blank})) >= 1 AND char_length(reason) <= 500),
                  ADD CONSTRAINT ck_record_voiding_voided_by_author CHECK (voided_by = author),
                  ADD CONSTRAINT uq_record_voiding_request UNIQUE (tenant_id, voided_by, void_request_id),
                  ADD CONSTRAINT uq_record_voiding_identity UNIQUE (tenant_id, record_id, patient_id, author),
                  ADD CONSTRAINT fk_record_voiding_clinical_record_author FOREIGN KEY (tenant_id, record_id, patient_id, author)
                    REFERENCES records.clinical_record (tenant_id, id, patient_id, author),
                  ADD CONSTRAINT fk_record_voiding_voided_version FOREIGN KEY (tenant_id, voided_version_id, record_id, voided_version_number)
                    REFERENCES records.record_version (tenant_id, id, record_id, version_number);
                """);

            // ---- 下書きの破棄（5.3） ----
            migrationBuilder.Sql($"""
                ALTER TABLE records.record_draft_discard
                  ALTER COLUMN discarded_at SET DEFAULT now(),
                  ADD CONSTRAINT ck_record_draft_discard_reason CHECK (length(btrim(reason, {Blank})) >= 1 AND char_length(reason) <= 500),
                  ADD CONSTRAINT ck_record_draft_discard_discarded_by_author CHECK (discarded_by = author),
                  ADD CONSTRAINT fk_record_draft_discard_draft FOREIGN KEY (tenant_id, record_id, version_number, attempt_number, patient_id, author)
                    REFERENCES records.record_draft (tenant_id, record_id, version_number, attempt_number, patient_id, author);
                """);

            // 前の試みを破棄していなければ次の試みを作れない（1つの版に生きている下書きは1つ。3.3）。
            migrationBuilder.Sql("""
                ALTER TABLE records.record_draft
                  ADD CONSTRAINT fk_record_draft_previous_attempt_discarded FOREIGN KEY (tenant_id, record_id, version_number, previous_attempt_number)
                    REFERENCES records.record_draft_discard (tenant_id, record_id, version_number, attempt_number);
                """);

            // 写せるのは自分が取消した記録だけで、写した元の患者はその記録の患者（5.2。PR #441 のセキュリティの必須2）。
            migrationBuilder.Sql("""
                ALTER TABLE records.clinical_record
                  ADD CONSTRAINT fk_clinical_record_rewrite_of_voiding FOREIGN KEY (tenant_id, rewrite_of_record_id, rewrite_of_patient_id, author)
                    REFERENCES records.record_voiding (tenant_id, record_id, patient_id, author);
                """);

            // ---- 所有者のトリガー（5.4）。SECURITY INVOKER。zero_app に EXECUTE を与えない。SQLSTATE ZR002。文言に値を入れない ----

            // 守る列（既存の ZR001）に、足した列を加える。破棄した試みと、確定した下書きは書き換えない（ZR002）。
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION records.record_draft_keep_identity() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                       OR NEW.record_id IS DISTINCT FROM OLD.record_id
                       OR NEW.version_number IS DISTINCT FROM OLD.version_number
                       OR NEW.patient_id IS DISTINCT FROM OLD.patient_id
                       OR NEW.author IS DISTINCT FROM OLD.author
                       OR NEW.attempt_number IS DISTINCT FROM OLD.attempt_number
                       OR NEW.previous_attempt_number IS DISTINCT FROM OLD.previous_attempt_number
                       OR NEW.base_version_id IS DISTINCT FROM OLD.base_version_id
                       OR NEW.base_version_number IS DISTINCT FROM OLD.base_version_number
                       OR NEW.create_request_id IS DISTINCT FROM OLD.create_request_id THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = 'records.record_draft の記録・版・試み・患者・書き手・訂正の元・作成の要求は書き換えられません';
                    END IF;
                    IF OLD.finalized_version_id IS NOT NULL THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '確定した下書きは書き換えられません';
                    END IF;
                    IF EXISTS (SELECT 1 FROM records.record_draft_discard x
                               WHERE x.tenant_id = OLD.tenant_id AND x.record_id = OLD.record_id
                                 AND x.version_number = OLD.version_number AND x.attempt_number = OLD.attempt_number) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '破棄した下書きは書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);

            // 取消の後に版・下書きが増えない（記録の勧告ロックを取ってから読む）。
            migrationBuilder.Sql($$"""
                CREATE FUNCTION records.record_refuse_after_voiding() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    {{string.Format(System.Globalization.CultureInfo.InvariantCulture, Lock, "NEW.record_id")}}
                    IF EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.tenant_id = NEW.tenant_id AND x.record_id = NEW.record_id) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '取消した記録に版・下書きは足せません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER record_version_refuse_after_voiding BEFORE INSERT ON records.record_version
                FOR EACH ROW EXECUTE FUNCTION records.record_refuse_after_voiding();
                CREATE TRIGGER record_draft_refuse_after_voiding BEFORE INSERT ON records.record_draft
                FOR EACH ROW EXECUTE FUNCTION records.record_refuse_after_voiding();
                """);

            // 取消は、最新の版について、訂正の途中の下書きがないときだけ。
            migrationBuilder.Sql($$"""
                CREATE FUNCTION records.record_voiding_guard() RETURNS trigger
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
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER record_voiding_guard BEFORE INSERT ON records.record_voiding
                FOR EACH ROW EXECUTE FUNCTION records.record_voiding_guard();
                """);

            // 確定した下書きは破棄しない（下書きの行を FOR SHARE で読み、確定と1件ずつにする）。
            migrationBuilder.Sql("""
                CREATE FUNCTION records.record_draft_discard_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                DECLARE
                    finalized uuid;
                BEGIN
                    SELECT d.finalized_version_id INTO finalized FROM records.record_draft d
                    WHERE d.tenant_id = NEW.tenant_id AND d.record_id = NEW.record_id
                      AND d.version_number = NEW.version_number AND d.attempt_number = NEW.attempt_number
                    FOR SHARE;
                    IF finalized IS NOT NULL THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '確定した下書きは破棄できません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER record_draft_discard_guard BEFORE INSERT ON records.record_draft_discard
                FOR EACH ROW EXECUTE FUNCTION records.record_draft_discard_guard();
                """);

            // 1つの取消から生きている書き直しは1つ。書き直しの記録の取消は写す元にしない（3.4.2。写す元の記録の勧告ロック）。
            // 生きている記録：破棄していない確定前の下書きがあるか、確定した版があり取消していない記録。
            migrationBuilder.Sql($$"""
                CREATE FUNCTION records.clinical_record_rewrite_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    {{string.Format(System.Globalization.CultureInfo.InvariantCulture, Lock, "NEW.rewrite_of_record_id")}}
                    IF EXISTS (SELECT 1 FROM records.clinical_record s
                               WHERE s.tenant_id = NEW.tenant_id AND s.id = NEW.rewrite_of_record_id AND s.rewrite_of_record_id IS NOT NULL) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '書き直しの記録は写す元にできません';
                    END IF;
                    IF EXISTS (SELECT 1 FROM records.clinical_record r
                               WHERE r.tenant_id = NEW.tenant_id AND r.rewrite_of_record_id = NEW.rewrite_of_record_id
                                 AND (EXISTS (SELECT 1 FROM records.record_draft d
                                              WHERE d.tenant_id = r.tenant_id AND d.record_id = r.id AND d.finalized_version_id IS NULL
                                                AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard x
                                                                WHERE x.tenant_id = d.tenant_id AND x.record_id = d.record_id
                                                                  AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number))
                                      OR (EXISTS (SELECT 1 FROM records.record_version v WHERE v.tenant_id = r.tenant_id AND v.record_id = r.id)
                                          AND NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.tenant_id = r.tenant_id AND x.record_id = r.id)))) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = 'この取消は既に書き直されています';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER clinical_record_rewrite_guard BEFORE INSERT ON records.clinical_record
                FOR EACH ROW WHEN (NEW.rewrite_of_record_id IS NOT NULL) EXECUTE FUNCTION records.clinical_record_rewrite_guard();
                """);

            // ---- 医療機関の分離と権限（5.1）。新しい2つの表は追記だけ ----
            foreach (var table in new[] { "record_voiding", "record_draft_discard" })
            {
                migrationBuilder.EnableTenantIsolation("records", table);
                migrationBuilder.Sql($"GRANT SELECT, INSERT ON records.{table} TO zero_app;");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS clinical_record_rewrite_guard ON records.clinical_record;
                DROP TRIGGER IF EXISTS record_version_refuse_after_voiding ON records.record_version;
                DROP TRIGGER IF EXISTS record_draft_refuse_after_voiding ON records.record_draft;
                DROP FUNCTION IF EXISTS records.clinical_record_rewrite_guard();
                DROP FUNCTION IF EXISTS records.record_refuse_after_voiding();
                ALTER TABLE records.clinical_record DROP CONSTRAINT IF EXISTS fk_clinical_record_rewrite_of_voiding,
                  DROP CONSTRAINT IF EXISTS ck_clinical_record_rewrite_pair, DROP CONSTRAINT IF EXISTS ck_clinical_record_rewrite_other_patient;
                ALTER TABLE records.record_draft DROP CONSTRAINT IF EXISTS fk_record_draft_previous_attempt_discarded;
                """);
            migrationBuilder.DropTable(
                name: "record_draft_discard",
                schema: "records");

            migrationBuilder.DropTable(
                name: "record_voiding",
                schema: "records");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_record_version_tenant_id_id_record_id_version_number",
                schema: "records",
                table: "record_version");

            migrationBuilder.DropPrimaryKey(
                name: "pk_record_draft",
                schema: "records",
                table: "record_draft");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_clinical_record_tenant_id_id_patient_id_author",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropColumn(
                name: "supersedes_version_number",
                schema: "records",
                table: "record_version");

            migrationBuilder.DropColumn(
                name: "attempt_number",
                schema: "records",
                table: "record_draft");

            migrationBuilder.DropColumn(
                name: "base_version_id",
                schema: "records",
                table: "record_draft");

            migrationBuilder.DropColumn(
                name: "base_version_number",
                schema: "records",
                table: "record_draft");

            migrationBuilder.DropColumn(
                name: "correction_reason",
                schema: "records",
                table: "record_draft");

            migrationBuilder.DropColumn(
                name: "create_request_id",
                schema: "records",
                table: "record_draft");

            migrationBuilder.DropColumn(
                name: "previous_attempt_number",
                schema: "records",
                table: "record_draft");

            migrationBuilder.DropColumn(
                name: "rewrite_of_patient_id",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.DropColumn(
                name: "rewrite_of_record_id",
                schema: "records",
                table: "clinical_record");

            migrationBuilder.AddPrimaryKey(
                name: "pk_record_draft",
                schema: "records",
                table: "record_draft",
                columns: ColumnsTenantIdRecordIdVersionNumber);
        }
    }
}
