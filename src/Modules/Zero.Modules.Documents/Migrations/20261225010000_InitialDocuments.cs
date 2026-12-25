using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Documents.Migrations;

/// <summary>
/// 文書のモジュールの最初の表（docs/specs/documents.md 5節、ADR-0063、#550 の A・B）。様式（5.2）、文書と下書き（5.3）、差し込みの行（5.4）、
/// 確定した版・取消・破棄（5.5）、知らせを確かめた記録（5.7）を作る。印刷・交付・渡し方・設定の表は、それを使う C の移行で足す。
/// 表は SQL で作る（EF のモデルには載せない。<see cref="DocumentsDbContext"/>）。NULL になれる列を使う CHECK は IS NOT NULL を明示する（CHECK は結果が NULL だと通るため）。
/// 所有者のトリガーの SQLSTATE は ZR001（守る列）・ZR002（閉じた下書き）・ZR003（確定した版・使われている様式の版の封）・ZR004（取消・破棄の守り）。文言に値を入れない。
/// </summary>
[DbContext(typeof(DocumentsDbContext))]
[Migration("20261225010000_InitialDocuments")]
public sealed class InitialDocuments : Migration
{
    /// <summary>医療機関で分ける表（この移行で作るすべての表）。</summary>
    private static readonly string[] IsolatedTables =
    [
        "template", "template_version", "template_field", "template_choice", "template_field_lab_item",
        "document", "document_draft", "draft_field", "draft_choice", "draft_source",
        "document_version", "version_field", "version_choice", "version_source",
        "draft_discard", "document_cancellation", "document_notice_ack",
    ];

    /// <summary>追記だけの表（DocumentsModule.AppendOnlyTables と同じ表）。</summary>
    private static readonly string[] AppendOnlyTables =
    [
        "template_version", "template_field", "template_choice", "template_field_lab_item", "document",
        "document_version", "version_field", "version_choice", "version_source", "draft_discard", "document_cancellation", "document_notice_ack",
    ];

    /// <summary>UPDATE を持つ表。変えられる列は所有者のトリガーが絞る（列単位の付与は使わない。docs/specs/db-roles.md 6.2節・7節）。</summary>
    private static readonly string[] UpdatableTables = ["template", "document_draft", "draft_field", "draft_choice", "draft_source"];

    /// <summary>欄の種類の一覧（DocumentCodes.FieldKinds と同じ。試験が照らす）。</summary>
    private const string FieldKinds = """
        'patient_identity','patient_sex','patient_age','patient_number','patient_address','entry_date','plan_round','single_choice','multi_choice','value',
        'blood_pressure','text','disease_list','prescription_list','lab_list','measurement_list','physician','facility','patient_signature','understood_check'
        """;

    /// <summary>回：初回なら番号は NULL、継続なら2以上（5.3）。</summary>
    private const string RoundCheck = """
        (plan_round_kind IS NULL AND plan_round_number IS NULL)
        OR (plan_round_kind IS NOT NULL AND plan_round_kind = 'initial' AND plan_round_number IS NULL)
        OR (plan_round_kind IS NOT NULL AND plan_round_kind = 'continuation' AND plan_round_number IS NOT NULL AND plan_round_number BETWEEN 2 AND 999)
        """;

    /// <summary>空白だけの理由を拒む（半角・全角の空白と改行を除いて1字以上、全体で200字まで）。</summary>
    private static string ReasonCheck(string column) => $"char_length({column}) BETWEEN 1 AND 200 AND btrim({column}, E' \\u3000\\n') <> ''";

    /// <summary>下書きと版の欄の中身の列（5.3。種類ごとに入れてよい列を CHECK で縛る）。</summary>
    private static string FieldColumns(string table) => $"""
                field_no smallint NOT NULL,
                kind text NOT NULL,
                text text,
                value_text text,
                value2_text text,
                value_date date,
                checked boolean,
                copied_from_version_id uuid,
                copied_from_field_no smallint,
                CONSTRAINT ck_{table}_text CHECK (text IS NULL OR (kind = 'text' AND char_length(text) <= 1000)),
                CONSTRAINT ck_{table}_value CHECK (value_text IS NULL OR (kind IN ('value','blood_pressure') AND char_length(value_text) BETWEEN 1 AND 200)),
                CONSTRAINT ck_{table}_value2 CHECK (
                    (kind = 'blood_pressure' AND (value_text IS NULL) = (value2_text IS NULL) AND (value2_text IS NULL OR char_length(value2_text) BETWEEN 1 AND 200))
                    OR (kind <> 'blood_pressure' AND value2_text IS NULL)),
                CONSTRAINT ck_{table}_value_date CHECK (value_date IS NULL OR value_text IS NOT NULL),
                CONSTRAINT ck_{table}_checked CHECK (checked IS NULL OR kind = 'understood_check'),
                CONSTRAINT ck_{table}_copied CHECK ((copied_from_version_id IS NULL) = (copied_from_field_no IS NULL)),
                CONSTRAINT ck_{table}_copied_kind CHECK (copied_from_version_id IS NULL OR kind IN ('text','single_choice','multi_choice')),
        """;

    /// <summary>差し込みの行の、出所と写しの列（5.4。種類ごとの組を CHECK で縛る。スキーマをまたぐので出所への外部キーは張らない）。</summary>
    private static string SourceColumns(string table) => $"""
                field_no smallint NOT NULL,
                field_kind text NOT NULL,
                position smallint NOT NULL,
                source_kind text NOT NULL,
                source_id uuid NOT NULL,
                source2_id uuid,
                preinterview_version_id uuid,
                lab_report_id uuid,
                lab_link_id uuid,
                lab_result_version integer,
                lab_source_id uuid,
                item_code text,
                item_name text,
                value_text text,
                value2_text text,
                unit text,
                measured_at timestamptz,
                recorded_by uuid,
                collected_on date,
                source_version_number integer,
                source_finalized_at timestamptz,
                text text,
                text_schema integer,
                inserted_at timestamptz NOT NULL DEFAULT now(),
                inserted_by uuid NOT NULL,
                CONSTRAINT ck_{table}_position CHECK (position >= 1),
                CONSTRAINT ck_{table}_field_kind CHECK (
                    (field_kind = 'value' AND source_kind IN ('preinterview','lab_result'))
                    OR (field_kind = 'blood_pressure' AND source_kind = 'preinterview')
                    OR (field_kind = 'measurement_list' AND source_kind = 'preinterview')
                    OR (field_kind = 'lab_list' AND source_kind = 'lab_result')
                    OR (field_kind = 'disease_list' AND source_kind = 'disease')
                    OR (field_kind = 'prescription_list' AND source_kind = 'prescription')),
                CONSTRAINT ck_{table}_pair CHECK (
                    (field_kind = 'blood_pressure' AND source2_id IS NOT NULL AND value2_text IS NOT NULL AND source2_id <> source_id)
                    OR (field_kind <> 'blood_pressure' AND source2_id IS NULL AND value2_text IS NULL)),
                CONSTRAINT ck_{table}_source CHECK (
                    (source_kind = 'preinterview'
                      AND preinterview_version_id IS NOT NULL AND item_name IS NOT NULL AND value_text IS NOT NULL AND unit IS NOT NULL AND measured_at IS NOT NULL AND recorded_by IS NOT NULL
                      AND lab_report_id IS NULL AND lab_link_id IS NULL AND lab_result_version IS NULL AND lab_source_id IS NULL AND item_code IS NULL AND collected_on IS NULL
                      AND source_version_number IS NULL AND source_finalized_at IS NULL AND text IS NULL AND text_schema IS NULL)
                    OR (source_kind = 'lab_result'
                      AND lab_report_id IS NOT NULL AND lab_link_id IS NOT NULL AND lab_result_version IS NOT NULL AND lab_result_version >= 1 AND lab_source_id IS NOT NULL
                      AND item_code IS NOT NULL AND item_name IS NOT NULL AND value_text IS NOT NULL AND unit IS NOT NULL AND collected_on IS NOT NULL
                      AND preinterview_version_id IS NULL AND measured_at IS NULL AND recorded_by IS NULL
                      AND source_version_number IS NULL AND source_finalized_at IS NULL AND text IS NULL AND text_schema IS NULL)
                    OR (source_kind IN ('disease','prescription')
                      AND source_version_number IS NOT NULL AND source_version_number >= 1 AND source_finalized_at IS NOT NULL AND text IS NOT NULL AND char_length(text) >= 1
                      AND text_schema IS NOT NULL AND text_schema >= 1
                      AND preinterview_version_id IS NULL AND measured_at IS NULL AND recorded_by IS NULL
                      AND lab_report_id IS NULL AND lab_link_id IS NULL AND lab_result_version IS NULL AND lab_source_id IS NULL AND item_code IS NULL AND collected_on IS NULL
                      AND item_name IS NULL AND value_text IS NULL AND unit IS NULL)),
                CONSTRAINT ck_{table}_item_name CHECK (item_name IS NULL OR char_length(item_name) BETWEEN 1 AND 60),
                CONSTRAINT ck_{table}_value_text CHECK (value_text IS NULL OR char_length(value_text) BETWEEN 1 AND 200),
                CONSTRAINT ck_{table}_value2_text CHECK (value2_text IS NULL OR char_length(value2_text) BETWEEN 1 AND 200),
                CONSTRAINT ck_{table}_unit CHECK (unit IS NULL OR char_length(unit) <= 20),
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.EnsureSchema(name: "documents");

        // ---- 様式（5.2節） ----
        migrationBuilder.Sql($"""
            CREATE TABLE documents.template (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                kind text NOT NULL,
                name text NOT NULL,
                active boolean NOT NULL DEFAULT true,
                display_order integer NOT NULL,
                revision integer NOT NULL DEFAULT 1,
                created_at timestamptz NOT NULL DEFAULT now(),
                created_by uuid NOT NULL,
                updated_at timestamptz NOT NULL DEFAULT now(),
                updated_by uuid NOT NULL,
                CONSTRAINT pk_template PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_template_kind UNIQUE (tenant_id, id, kind),
                CONSTRAINT ck_template_kind CHECK (kind IN ('care_plan','referral','other')),
                CONSTRAINT ck_template_name CHECK (char_length(name) BETWEEN 1 AND 60),
                CONSTRAINT ck_template_display_order CHECK (display_order BETWEEN 0 AND 9999),
                CONSTRAINT ck_template_revision CHECK (revision >= 1)
            );
            CREATE UNIQUE INDEX uq_template_active_name ON documents.template (tenant_id, kind, name) WHERE active;

            CREATE TABLE documents.template_version (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                template_id uuid NOT NULL,
                version_number integer NOT NULL,
                previous_version_number integer,
                title text NOT NULL,
                identity_field_no smallint NOT NULL,
                identity_kind text NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                created_by uuid NOT NULL,
                request_id uuid NOT NULL,
                CONSTRAINT pk_template_version PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_template_version_number UNIQUE (tenant_id, template_id, version_number),
                CONSTRAINT ak_template_version_request UNIQUE (tenant_id, created_by, request_id),
                CONSTRAINT ck_template_version_title CHECK (char_length(title) BETWEEN 1 AND 60),
                CONSTRAINT ck_template_version_identity_kind CHECK (identity_kind = 'patient_identity'),
                CONSTRAINT ck_template_version_chain CHECK (version_number >= 1 AND (version_number = 1) = (previous_version_number IS NULL)
                    AND (previous_version_number IS NULL OR previous_version_number = version_number - 1)),
                CONSTRAINT fk_template_version_template FOREIGN KEY (tenant_id, template_id) REFERENCES documents.template (tenant_id, id),
                CONSTRAINT fk_template_version_previous FOREIGN KEY (tenant_id, template_id, previous_version_number)
                    REFERENCES documents.template_version (tenant_id, template_id, version_number)
            );

            CREATE TABLE documents.template_field (
                tenant_id uuid NOT NULL,
                version_id uuid NOT NULL,
                field_no smallint NOT NULL,
                field_key text NOT NULL,
                kind text NOT NULL,
                label text NOT NULL,
                role text,
                required boolean NOT NULL,
                unit_text text,
                value_origin text,
                measurement_item_id uuid,
                CONSTRAINT pk_template_field PRIMARY KEY (tenant_id, version_id, field_no),
                CONSTRAINT ak_template_field_key UNIQUE (tenant_id, version_id, field_key),
                CONSTRAINT ak_template_field_kind UNIQUE (tenant_id, version_id, field_no, kind),
                CONSTRAINT ck_template_field_no CHECK (field_no BETWEEN 1 AND 80),
                CONSTRAINT ck_template_field_key CHECK (field_key ~ '^[a-z0-9_]+$' AND char_length(field_key) BETWEEN 1 AND 40),
                CONSTRAINT ck_template_field_kind CHECK (kind IN ({FieldKinds})),
                CONSTRAINT ck_template_field_label CHECK (char_length(label) BETWEEN 1 AND 60),
                CONSTRAINT ck_template_field_role CHECK (
                    (kind IN ('single_choice','multi_choice') AND role IS NOT NULL AND role IN ('primary_disease','focus_area','general'))
                    OR (kind = 'text' AND role IS NOT NULL AND role IN ('goal','behavior_goal','guidance','achievement','general'))
                    OR (kind NOT IN ('single_choice','multi_choice','text') AND role IS NULL)),
                CONSTRAINT ck_template_field_value CHECK (
                    (kind IN ('value','blood_pressure') AND unit_text IS NOT NULL AND char_length(unit_text) <= 20 AND value_origin IS NOT NULL
                      AND value_origin IN ('preinterview','lab','manual') AND (kind = 'value' OR value_origin <> 'lab'))
                    OR (kind NOT IN ('value','blood_pressure') AND unit_text IS NULL AND value_origin IS NULL)),
                CONSTRAINT ck_template_field_measurement_item CHECK (
                    (measurement_item_id IS NOT NULL) = (kind = 'value' AND value_origin IS NOT NULL AND value_origin = 'preinterview')),
                CONSTRAINT fk_template_field_version FOREIGN KEY (tenant_id, version_id) REFERENCES documents.template_version (tenant_id, id)
                    DEFERRABLE INITIALLY DEFERRED
            );
            CREATE UNIQUE INDEX uq_template_field_patient_identity ON documents.template_field (tenant_id, version_id) WHERE kind = 'patient_identity';
            ALTER TABLE documents.template_version ADD CONSTRAINT fk_template_version_identity FOREIGN KEY (tenant_id, id, identity_field_no, identity_kind)
                REFERENCES documents.template_field (tenant_id, version_id, field_no, kind);

            CREATE TABLE documents.template_choice (
                tenant_id uuid NOT NULL,
                version_id uuid NOT NULL,
                field_no smallint NOT NULL,
                kind text NOT NULL,
                choice_no smallint NOT NULL,
                choice_key text NOT NULL,
                label text NOT NULL,
                CONSTRAINT pk_template_choice PRIMARY KEY (tenant_id, version_id, field_no, choice_no),
                CONSTRAINT ak_template_choice_key UNIQUE (tenant_id, version_id, field_no, choice_key),
                CONSTRAINT ck_template_choice_kind CHECK (kind IN ('single_choice','multi_choice')),
                CONSTRAINT ck_template_choice_no CHECK (choice_no >= 1),
                CONSTRAINT ck_template_choice_key CHECK (choice_key ~ '^[a-z0-9_]+$' AND char_length(choice_key) BETWEEN 1 AND 40),
                CONSTRAINT ck_template_choice_label CHECK (char_length(label) BETWEEN 1 AND 60),
                CONSTRAINT fk_template_choice_field FOREIGN KEY (tenant_id, version_id, field_no, kind)
                    REFERENCES documents.template_field (tenant_id, version_id, field_no, kind)
            );

            CREATE TABLE documents.template_field_lab_item (
                tenant_id uuid NOT NULL,
                version_id uuid NOT NULL,
                field_no smallint NOT NULL,
                kind text NOT NULL,
                source_id uuid NOT NULL,
                item_code text NOT NULL,
                CONSTRAINT pk_template_field_lab_item PRIMARY KEY (tenant_id, version_id, field_no, source_id, item_code),
                CONSTRAINT ck_template_field_lab_item_kind CHECK (kind = 'value'),
                CONSTRAINT ck_template_field_lab_item_code CHECK (char_length(item_code) BETWEEN 1 AND 60),
                CONSTRAINT fk_template_field_lab_item_field FOREIGN KEY (tenant_id, version_id, field_no, kind)
                    REFERENCES documents.template_field (tenant_id, version_id, field_no, kind)
            );
            """);

        // ---- 文書と下書き（5.3節） ----
        migrationBuilder.Sql($"""
            CREATE TABLE documents.document (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                encounter_id uuid NOT NULL,
                kind text NOT NULL,
                template_id uuid NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                created_by uuid NOT NULL,
                request_id uuid NOT NULL,
                CONSTRAINT pk_document PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_document_patient UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ak_document_kind UNIQUE (tenant_id, id, kind),
                CONSTRAINT ak_document_request UNIQUE (tenant_id, created_by, request_id),
                CONSTRAINT fk_document_template FOREIGN KEY (tenant_id, template_id, kind) REFERENCES documents.template (tenant_id, id, kind)
            );
            CREATE INDEX ix_document_tenant_id_patient_id ON documents.document (tenant_id, patient_id);
            CREATE INDEX ix_document_tenant_id_encounter_id ON documents.document (tenant_id, encounter_id);

            CREATE TABLE documents.document_draft (
                tenant_id uuid NOT NULL,
                document_id uuid NOT NULL,
                version_number integer NOT NULL,
                attempt_number smallint NOT NULL,
                previous_attempt_number smallint,
                patient_id uuid NOT NULL,
                template_version_id uuid NOT NULL,
                author uuid NOT NULL,
                base_version_id uuid,
                base_version_number integer,
                correction_reason text,
                correction_request_id uuid,
                revision integer NOT NULL,
                entry_date date,
                plan_round_kind text,
                plan_round_number smallint,
                created_at timestamptz NOT NULL DEFAULT now(),
                last_saved_at timestamptz NOT NULL DEFAULT now(),
                finalized_version_id uuid,
                CONSTRAINT pk_document_draft PRIMARY KEY (tenant_id, document_id, version_number, attempt_number),
                CONSTRAINT ak_document_draft_child UNIQUE (tenant_id, document_id, version_number, attempt_number, patient_id, template_version_id),
                CONSTRAINT ak_document_draft_author UNIQUE (tenant_id, document_id, version_number, attempt_number, author, patient_id, template_version_id),
                CONSTRAINT ak_document_draft_correction_request UNIQUE (tenant_id, author, correction_request_id),
                CONSTRAINT ck_document_draft_version_number CHECK (version_number >= 1),
                CONSTRAINT ck_document_draft_attempt CHECK (attempt_number >= 1 AND (attempt_number = 1) = (previous_attempt_number IS NULL)
                    AND (previous_attempt_number IS NULL OR previous_attempt_number = attempt_number - 1)),
                CONSTRAINT ck_document_draft_first_version_attempt CHECK (version_number > 1 OR attempt_number = 1),
                CONSTRAINT ck_document_draft_base CHECK ((version_number = 1) = (base_version_id IS NULL) AND (base_version_id IS NULL) = (base_version_number IS NULL)
                    AND (base_version_number IS NULL OR base_version_number = version_number - 1)),
                CONSTRAINT ck_document_draft_correction_request CHECK ((version_number = 1) = (correction_request_id IS NULL)),
                CONSTRAINT ck_document_draft_correction_reason CHECK (correction_reason IS NULL OR (version_number > 1 AND {ReasonCheck("correction_reason")})),
                CONSTRAINT ck_document_draft_revision CHECK (revision >= 1),
                CONSTRAINT ck_document_draft_round CHECK ({RoundCheck}),
                CONSTRAINT fk_document_draft_document FOREIGN KEY (tenant_id, document_id, patient_id) REFERENCES documents.document (tenant_id, id, patient_id),
                CONSTRAINT fk_document_draft_template_version FOREIGN KEY (tenant_id, template_version_id) REFERENCES documents.template_version (tenant_id, id)
            );

            CREATE TABLE documents.draft_field (
                tenant_id uuid NOT NULL,
                document_id uuid NOT NULL,
                version_number integer NOT NULL,
                attempt_number smallint NOT NULL,
                patient_id uuid NOT NULL,
                template_version_id uuid NOT NULL,
            {FieldColumns("draft_field")}
                CONSTRAINT pk_draft_field PRIMARY KEY (tenant_id, document_id, version_number, attempt_number, field_no),
                CONSTRAINT fk_draft_field_draft FOREIGN KEY (tenant_id, document_id, version_number, attempt_number, patient_id, template_version_id)
                    REFERENCES documents.document_draft (tenant_id, document_id, version_number, attempt_number, patient_id, template_version_id),
                CONSTRAINT fk_draft_field_template_field FOREIGN KEY (tenant_id, template_version_id, field_no, kind)
                    REFERENCES documents.template_field (tenant_id, version_id, field_no, kind)
            );

            CREATE TABLE documents.draft_choice (
                tenant_id uuid NOT NULL,
                document_id uuid NOT NULL,
                version_number integer NOT NULL,
                attempt_number smallint NOT NULL,
                patient_id uuid NOT NULL,
                template_version_id uuid NOT NULL,
                field_no smallint NOT NULL,
                kind text NOT NULL,
                choice_no smallint NOT NULL,
                selected boolean NOT NULL,
                CONSTRAINT pk_draft_choice PRIMARY KEY (tenant_id, document_id, version_number, attempt_number, field_no, choice_no),
                CONSTRAINT fk_draft_choice_draft FOREIGN KEY (tenant_id, document_id, version_number, attempt_number, patient_id, template_version_id)
                    REFERENCES documents.document_draft (tenant_id, document_id, version_number, attempt_number, patient_id, template_version_id),
                CONSTRAINT fk_draft_choice_template_field FOREIGN KEY (tenant_id, template_version_id, field_no, kind)
                    REFERENCES documents.template_field (tenant_id, version_id, field_no, kind),
                CONSTRAINT fk_draft_choice_template_choice FOREIGN KEY (tenant_id, template_version_id, field_no, choice_no)
                    REFERENCES documents.template_choice (tenant_id, version_id, field_no, choice_no)
            );
            CREATE UNIQUE INDEX uq_draft_choice_single ON documents.draft_choice (tenant_id, document_id, version_number, attempt_number, field_no)
                WHERE selected AND kind = 'single_choice';

            CREATE TABLE documents.draft_source (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                document_id uuid NOT NULL,
                version_number integer NOT NULL,
                attempt_number smallint NOT NULL,
                patient_id uuid NOT NULL,
                template_version_id uuid NOT NULL,
            {SourceColumns("draft_source")}
                added_revision integer NOT NULL,
                removed_revision integer,
                CONSTRAINT pk_draft_source PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_draft_source_position UNIQUE (tenant_id, document_id, version_number, attempt_number, field_no, position),
                CONSTRAINT ck_draft_source_added_revision CHECK (added_revision >= 1),
                CONSTRAINT ck_draft_source_removed_revision CHECK (removed_revision IS NULL OR removed_revision > added_revision),
                CONSTRAINT fk_draft_source_draft FOREIGN KEY (tenant_id, document_id, version_number, attempt_number, patient_id, template_version_id)
                    REFERENCES documents.document_draft (tenant_id, document_id, version_number, attempt_number, patient_id, template_version_id),
                CONSTRAINT fk_draft_source_template_field FOREIGN KEY (tenant_id, template_version_id, field_no, field_kind)
                    REFERENCES documents.template_field (tenant_id, version_id, field_no, kind)
            );
            CREATE UNIQUE INDEX uq_draft_source_single_value ON documents.draft_source (tenant_id, document_id, version_number, attempt_number, field_no)
                WHERE removed_revision IS NULL AND field_kind IN ('value','blood_pressure');
            CREATE UNIQUE INDEX uq_draft_source_live ON documents.draft_source (tenant_id, document_id, version_number, attempt_number, field_no, source_kind, source_id)
                WHERE removed_revision IS NULL;
            CREATE INDEX ix_draft_source_lab_report ON documents.draft_source (tenant_id, lab_report_id) WHERE lab_report_id IS NOT NULL;
            """);

        // ---- 確定した版・取消・破棄・知らせを確かめた記録（5.5・5.7節） ----
        migrationBuilder.Sql($"""
            CREATE TABLE documents.document_version (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                document_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                version_number integer NOT NULL,
                template_version_id uuid NOT NULL,
                draft_attempt_number smallint NOT NULL,
                finalized_by uuid NOT NULL,
                finalized_at timestamptz NOT NULL DEFAULT now(),
                finalized_from_revision integer NOT NULL,
                finalize_request_id uuid NOT NULL,
                correction_reason text,
                entry_date date,
                plan_round_kind text,
                plan_round_number smallint,
                patient_demographics_version integer NOT NULL,
                facility_profile_version_id uuid,
                physician_name text NOT NULL,
                content_schema integer NOT NULL,
                content_sha256 bytea NOT NULL,
                CONSTRAINT pk_document_version PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_document_version_number UNIQUE (tenant_id, document_id, version_number),
                CONSTRAINT ak_document_version_request UNIQUE (tenant_id, finalized_by, finalize_request_id),
                CONSTRAINT ak_document_version_document UNIQUE (tenant_id, id, document_id, version_number),
                CONSTRAINT ak_document_version_base UNIQUE (tenant_id, id, document_id, version_number, template_version_id),
                CONSTRAINT ak_document_version_draft UNIQUE (tenant_id, id, document_id, version_number, draft_attempt_number),
                CONSTRAINT ak_document_version_child UNIQUE (tenant_id, id, document_id, patient_id, template_version_id),
                CONSTRAINT ak_document_version_patient UNIQUE (tenant_id, id, document_id, patient_id),
                CONSTRAINT ck_document_version_finalized_from_revision CHECK (finalized_from_revision >= 1),
                CONSTRAINT ck_document_version_correction_reason CHECK (
                    (version_number = 1 AND correction_reason IS NULL)
                    OR (version_number > 1 AND correction_reason IS NOT NULL AND {ReasonCheck("correction_reason")})),
                CONSTRAINT ck_document_version_round CHECK ({RoundCheck}),
                CONSTRAINT ck_document_version_demographics CHECK (patient_demographics_version >= 1),
                CONSTRAINT ck_document_version_physician_name CHECK (char_length(physician_name) BETWEEN 1 AND 200),
                CONSTRAINT ck_document_version_content_schema CHECK (content_schema >= 1),
                CONSTRAINT ck_document_version_content_sha256 CHECK (octet_length(content_sha256) = 32),
                CONSTRAINT fk_document_version_draft FOREIGN KEY (tenant_id, document_id, version_number, draft_attempt_number, finalized_by, patient_id, template_version_id)
                    REFERENCES documents.document_draft (tenant_id, document_id, version_number, attempt_number, author, patient_id, template_version_id)
            );

            CREATE TABLE documents.version_field (
                tenant_id uuid NOT NULL,
                version_id uuid NOT NULL,
                document_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                template_version_id uuid NOT NULL,
            {FieldColumns("version_field")}
                CONSTRAINT pk_version_field PRIMARY KEY (tenant_id, version_id, field_no),
                CONSTRAINT ak_version_field_patient UNIQUE (tenant_id, version_id, field_no, patient_id),
                CONSTRAINT fk_version_field_version FOREIGN KEY (tenant_id, version_id, document_id, patient_id, template_version_id)
                    REFERENCES documents.document_version (tenant_id, id, document_id, patient_id, template_version_id) DEFERRABLE INITIALLY DEFERRED,
                CONSTRAINT fk_version_field_template_field FOREIGN KEY (tenant_id, template_version_id, field_no, kind)
                    REFERENCES documents.template_field (tenant_id, version_id, field_no, kind),
                CONSTRAINT fk_version_field_copied_from FOREIGN KEY (tenant_id, copied_from_version_id, copied_from_field_no, patient_id)
                    REFERENCES documents.version_field (tenant_id, version_id, field_no, patient_id) DEFERRABLE INITIALLY DEFERRED
            );
            ALTER TABLE documents.draft_field ADD CONSTRAINT fk_draft_field_copied_from FOREIGN KEY (tenant_id, copied_from_version_id, copied_from_field_no, patient_id)
                REFERENCES documents.version_field (tenant_id, version_id, field_no, patient_id) DEFERRABLE INITIALLY DEFERRED;

            CREATE TABLE documents.version_choice (
                tenant_id uuid NOT NULL,
                version_id uuid NOT NULL,
                document_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                template_version_id uuid NOT NULL,
                field_no smallint NOT NULL,
                kind text NOT NULL,
                choice_no smallint NOT NULL,
                selected boolean NOT NULL,
                CONSTRAINT pk_version_choice PRIMARY KEY (tenant_id, version_id, field_no, choice_no),
                CONSTRAINT fk_version_choice_version FOREIGN KEY (tenant_id, version_id, document_id, patient_id, template_version_id)
                    REFERENCES documents.document_version (tenant_id, id, document_id, patient_id, template_version_id) DEFERRABLE INITIALLY DEFERRED,
                CONSTRAINT fk_version_choice_template_field FOREIGN KEY (tenant_id, template_version_id, field_no, kind)
                    REFERENCES documents.template_field (tenant_id, version_id, field_no, kind),
                CONSTRAINT fk_version_choice_template_choice FOREIGN KEY (tenant_id, template_version_id, field_no, choice_no)
                    REFERENCES documents.template_choice (tenant_id, version_id, field_no, choice_no)
            );
            CREATE UNIQUE INDEX uq_version_choice_single ON documents.version_choice (tenant_id, version_id, field_no) WHERE selected AND kind = 'single_choice';

            CREATE TABLE documents.version_source (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                version_id uuid NOT NULL,
                document_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                template_version_id uuid NOT NULL,
            {SourceColumns("version_source")}
                CONSTRAINT pk_version_source PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_version_source_position UNIQUE (tenant_id, version_id, field_no, position),
                CONSTRAINT ak_version_source_source UNIQUE (tenant_id, version_id, field_no, source_kind, source_id),
                CONSTRAINT fk_version_source_version FOREIGN KEY (tenant_id, version_id, document_id, patient_id, template_version_id)
                    REFERENCES documents.document_version (tenant_id, id, document_id, patient_id, template_version_id) DEFERRABLE INITIALLY DEFERRED,
                CONSTRAINT fk_version_source_template_field FOREIGN KEY (tenant_id, template_version_id, field_no, field_kind)
                    REFERENCES documents.template_field (tenant_id, version_id, field_no, kind)
            );
            CREATE UNIQUE INDEX uq_version_source_single_value ON documents.version_source (tenant_id, version_id, field_no) WHERE field_kind IN ('value','blood_pressure');
            CREATE INDEX ix_version_source_lab_report ON documents.version_source (tenant_id, lab_report_id) WHERE lab_report_id IS NOT NULL;

            CREATE TABLE documents.draft_discard (
                tenant_id uuid NOT NULL,
                document_id uuid NOT NULL,
                version_number integer NOT NULL,
                attempt_number smallint NOT NULL,
                reason text NOT NULL,
                discarded_by uuid NOT NULL,
                discarded_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_draft_discard PRIMARY KEY (tenant_id, document_id, version_number, attempt_number),
                CONSTRAINT ak_draft_discard_request UNIQUE (tenant_id, discarded_by, request_id),
                CONSTRAINT ck_draft_discard_reason CHECK ({ReasonCheck("reason")}),
                CONSTRAINT fk_draft_discard_draft FOREIGN KEY (tenant_id, document_id, version_number, attempt_number)
                    REFERENCES documents.document_draft (tenant_id, document_id, version_number, attempt_number)
            );

            CREATE TABLE documents.document_cancellation (
                tenant_id uuid NOT NULL,
                document_id uuid NOT NULL,
                cancelled_version_id uuid NOT NULL,
                cancelled_version_number integer NOT NULL,
                reason text NOT NULL,
                cancelled_by uuid NOT NULL,
                cancelled_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_document_cancellation PRIMARY KEY (tenant_id, document_id),
                CONSTRAINT ak_document_cancellation_request UNIQUE (tenant_id, cancelled_by, request_id),
                CONSTRAINT ck_document_cancellation_reason CHECK ({ReasonCheck("reason")}),
                CONSTRAINT fk_document_cancellation_version FOREIGN KEY (tenant_id, cancelled_version_id, document_id, cancelled_version_number)
                    REFERENCES documents.document_version (tenant_id, id, document_id, version_number)
            );

            CREATE TABLE documents.document_notice_ack (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                version_id uuid NOT NULL,
                document_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                field_no smallint NOT NULL,
                kind text NOT NULL,
                observed_id uuid NOT NULL,
                acknowledged_by uuid NOT NULL,
                acknowledged_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_document_notice_ack PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_document_notice_ack_notice UNIQUE (tenant_id, version_id, field_no, kind, observed_id),
                CONSTRAINT ak_document_notice_ack_request UNIQUE (tenant_id, acknowledged_by, request_id, field_no, kind, observed_id),
                CONSTRAINT ck_document_notice_ack_kind CHECK (kind IN ('copied_superseded','copied_cancelled','lab_blocked_correction')),
                CONSTRAINT fk_document_notice_ack_version FOREIGN KEY (tenant_id, version_id, document_id, patient_id)
                    REFERENCES documents.document_version (tenant_id, id, document_id, patient_id),
                CONSTRAINT fk_document_notice_ack_field FOREIGN KEY (tenant_id, version_id, field_no) REFERENCES documents.version_field (tenant_id, version_id, field_no)
            );

            ALTER TABLE documents.document_draft
                ADD CONSTRAINT fk_document_draft_previous_attempt FOREIGN KEY (tenant_id, document_id, version_number, previous_attempt_number)
                    REFERENCES documents.draft_discard (tenant_id, document_id, version_number, attempt_number),
                ADD CONSTRAINT fk_document_draft_base_version FOREIGN KEY (tenant_id, base_version_id, document_id, base_version_number, template_version_id)
                    REFERENCES documents.document_version (tenant_id, id, document_id, version_number, template_version_id),
                ADD CONSTRAINT fk_document_draft_finalized_version FOREIGN KEY (tenant_id, finalized_version_id, document_id, version_number, attempt_number)
                    REFERENCES documents.document_version (tenant_id, id, document_id, version_number, draft_attempt_number);
            """);

        CreateGuards(migrationBuilder);

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）と、実行用の利用者の権限（5.1節の表）。
        foreach (var table in IsolatedTables)
        {
            migrationBuilder.EnableTenantIsolation("documents", table);
        }

        migrationBuilder.Sql("GRANT USAGE ON SCHEMA documents TO zero_app;");
        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.Sql($"GRANT SELECT, INSERT ON documents.{table} TO zero_app;");
        }

        foreach (var table in UpdatableTables)
        {
            migrationBuilder.Sql($"GRANT SELECT, INSERT, UPDATE ON documents.{table} TO zero_app;");
        }
    }

    /// <summary>
    /// 所有者のトリガー（5.2・5.5節）。足す側の守りは AFTER INSERT（CHECK・外部キーの拒否を先に出す。名前の順で、外部キーの照らし RI_… の後に動く）。
    /// 状態を読む前に、文書の勧告ロック（アプリと同じ鍵。DocumentsDb.LockDocumentAsync）を取る。
    /// </summary>
    private static void CreateGuards(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION documents.append_only() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                RAISE EXCEPTION USING ERRCODE = 'ZR003', MESSAGE = 'documents の追記だけの表の行は、書き換え・削除できません';
            END
            $$;

            CREATE FUNCTION documents.template_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF (to_jsonb(NEW) - ARRAY['name','active','display_order','revision','updated_at','updated_by'])
                   IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['name','active','display_order','revision','updated_at','updated_by']) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = '様式の、名前・使うか・並び順のほかは書き換えられません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER template_guard BEFORE UPDATE ON documents.template FOR EACH ROW EXECUTE FUNCTION documents.template_guard();

            CREATE FUNCTION documents.template_version_seal() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM documents.template_version v WHERE v.tenant_id = NEW.tenant_id AND v.id = NEW.version_id) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR003', MESSAGE = '既にある様式の版に、後から欄は足せません';
                END IF;
                RETURN NULL;
            END
            $$;

            CREATE FUNCTION documents.document_version_seal() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM documents.document_version v WHERE v.tenant_id = NEW.tenant_id AND v.id = NEW.version_id) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR003', MESSAGE = '確定した版に、後から行は足せません';
                END IF;
                RETURN NULL;
            END
            $$;

            CREATE FUNCTION documents.draft_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                editable text[] := ARRAY['correction_reason','revision','entry_date','plan_round_kind','plan_round_number','last_saved_at','finalized_version_id'];
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended('zero.documents.document:' || OLD.tenant_id::text || ':' || OLD.document_id::text, 0));
                IF (to_jsonb(NEW) - editable) IS DISTINCT FROM (to_jsonb(OLD) - editable) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = '下書きの患者・様式・書き手・元の版は書き換えられません';
                END IF;
                IF OLD.finalized_version_id IS NOT NULL THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '確定した下書きは変えられません';
                END IF;
                IF EXISTS (SELECT 1 FROM documents.draft_discard x WHERE x.tenant_id = OLD.tenant_id AND x.document_id = OLD.document_id
                             AND x.version_number = OLD.version_number AND x.attempt_number = OLD.attempt_number) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '破棄した下書きは変えられません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER draft_guard BEFORE UPDATE ON documents.document_draft FOR EACH ROW EXECUTE FUNCTION documents.draft_guard();

            CREATE FUNCTION documents.draft_content_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                editable text[];
                finalized uuid;
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended('zero.documents.document:' || NEW.tenant_id::text || ':' || NEW.document_id::text, 0));
                IF TG_OP = 'UPDATE' THEN
                    editable := CASE TG_TABLE_NAME
                        WHEN 'draft_field' THEN ARRAY['text','value_text','value2_text','value_date','checked','copied_from_version_id','copied_from_field_no']
                        WHEN 'draft_choice' THEN ARRAY['selected']
                        ELSE ARRAY['removed_revision'] END;
                    IF (to_jsonb(NEW) - editable) IS DISTINCT FROM (to_jsonb(OLD) - editable) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = '下書きの行の、中身のほかの列は書き換えられません';
                    END IF;
                    IF TG_TABLE_NAME = 'draft_source' AND to_jsonb(OLD) -> 'removed_revision' <> 'null'::jsonb THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = '外した差し込みの印は変えられません';
                    END IF;
                END IF;
                SELECT d.finalized_version_id INTO finalized FROM documents.document_draft d
                WHERE d.tenant_id = NEW.tenant_id AND d.document_id = NEW.document_id AND d.version_number = NEW.version_number AND d.attempt_number = NEW.attempt_number;
                IF finalized IS NOT NULL THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '確定した下書きの中身は変えられません';
                END IF;
                IF EXISTS (SELECT 1 FROM documents.draft_discard x WHERE x.tenant_id = NEW.tenant_id AND x.document_id = NEW.document_id
                             AND x.version_number = NEW.version_number AND x.attempt_number = NEW.attempt_number) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = '破棄した下書きの中身は変えられません';
                END IF;
                RETURN NEW;
            END
            $$;

            CREATE FUNCTION documents.draft_added_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended('zero.documents.document:' || NEW.tenant_id::text || ':' || NEW.document_id::text, 0));
                IF EXISTS (SELECT 1 FROM documents.document_cancellation c WHERE c.tenant_id = NEW.tenant_id AND c.document_id = NEW.document_id) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR004', MESSAGE = '取消した文書に下書きは足せません';
                END IF;
                RETURN NULL;
            END
            $$;
            CREATE TRIGGER draft_added_guard AFTER INSERT ON documents.document_draft FOR EACH ROW EXECUTE FUNCTION documents.draft_added_guard();

            CREATE FUNCTION documents.document_version_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended('zero.documents.document:' || NEW.tenant_id::text || ':' || NEW.document_id::text, 0));
                IF EXISTS (SELECT 1 FROM documents.document_cancellation c WHERE c.tenant_id = NEW.tenant_id AND c.document_id = NEW.document_id) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR004', MESSAGE = '取消した文書に版は足せません';
                END IF;
                IF EXISTS (SELECT 1 FROM documents.draft_discard x WHERE x.tenant_id = NEW.tenant_id AND x.document_id = NEW.document_id
                             AND x.version_number = NEW.version_number AND x.attempt_number = NEW.draft_attempt_number) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR004', MESSAGE = '破棄した下書きから版は作れません';
                END IF;
                RETURN NULL;
            END
            $$;
            CREATE TRIGGER document_version_guard AFTER INSERT ON documents.document_version FOR EACH ROW EXECUTE FUNCTION documents.document_version_guard();

            CREATE FUNCTION documents.draft_discard_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended('zero.documents.document:' || NEW.tenant_id::text || ':' || NEW.document_id::text, 0));
                IF EXISTS (SELECT 1 FROM documents.document_version v WHERE v.tenant_id = NEW.tenant_id AND v.document_id = NEW.document_id
                             AND v.version_number = NEW.version_number AND v.draft_attempt_number = NEW.attempt_number) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR004', MESSAGE = '確定した下書きは破棄できません';
                END IF;
                RETURN NULL;
            END
            $$;
            CREATE TRIGGER draft_discard_guard AFTER INSERT ON documents.draft_discard FOR EACH ROW EXECUTE FUNCTION documents.draft_discard_guard();

            CREATE FUNCTION documents.document_cancellation_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended('zero.documents.document:' || NEW.tenant_id::text || ':' || NEW.document_id::text, 0));
                IF EXISTS (SELECT 1 FROM documents.document_version v WHERE v.tenant_id = NEW.tenant_id AND v.document_id = NEW.document_id
                             AND v.version_number > NEW.cancelled_version_number) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR004', MESSAGE = '最新でない版で文書は取消できません';
                END IF;
                IF EXISTS (SELECT 1 FROM documents.document_draft d WHERE d.tenant_id = NEW.tenant_id AND d.document_id = NEW.document_id AND d.finalized_version_id IS NULL
                             AND NOT EXISTS (SELECT 1 FROM documents.draft_discard x WHERE x.tenant_id = d.tenant_id AND x.document_id = d.document_id
                                               AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number)) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR004', MESSAGE = '書きかけの訂正のある文書は取消できません';
                END IF;
                RETURN NULL;
            END
            $$;
            CREATE TRIGGER document_cancellation_guard AFTER INSERT ON documents.document_cancellation
            FOR EACH ROW EXECUTE FUNCTION documents.document_cancellation_guard();
            """);

        foreach (var table in new[] { "template_field", "template_choice", "template_field_lab_item" })
        {
            migrationBuilder.Sql($"CREATE TRIGGER template_version_seal AFTER INSERT ON documents.{table} FOR EACH ROW EXECUTE FUNCTION documents.template_version_seal();");
        }

        foreach (var table in new[] { "version_field", "version_choice", "version_source" })
        {
            migrationBuilder.Sql($"CREATE TRIGGER document_version_seal AFTER INSERT ON documents.{table} FOR EACH ROW EXECUTE FUNCTION documents.document_version_seal();");
        }

        foreach (var table in new[] { "draft_field", "draft_choice", "draft_source" })
        {
            migrationBuilder.Sql($"CREATE TRIGGER draft_content_guard BEFORE INSERT OR UPDATE ON documents.{table} FOR EACH ROW EXECUTE FUNCTION documents.draft_content_guard();");
        }

        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.Sql($"CREATE TRIGGER append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON documents.{table} FOR EACH STATEMENT EXECUTE FUNCTION documents.append_only();");
        }

        // 下書き・様式の行も消す道を作らない（UPDATE は上の守りが絞る）。
        foreach (var table in UpdatableTables)
        {
            migrationBuilder.Sql($"CREATE TRIGGER no_delete BEFORE DELETE OR TRUNCATE ON documents.{table} FOR EACH STATEMENT EXECUTE FUNCTION documents.append_only();");
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS documents.document_notice_ack, documents.document_cancellation, documents.version_source, documents.version_choice, documents.draft_source,
                documents.draft_choice, documents.draft_field, documents.version_field, documents.draft_discard, documents.document_version, documents.document_draft,
                documents.document, documents.template_field_lab_item, documents.template_choice, documents.template_field, documents.template_version, documents.template CASCADE;
            DROP FUNCTION IF EXISTS documents.append_only(), documents.template_guard(), documents.template_version_seal(), documents.document_version_seal(), documents.draft_guard(),
                documents.draft_content_guard(), documents.draft_added_guard(), documents.document_version_guard(), documents.draft_discard_guard(),
                documents.document_cancellation_guard();
            """);
    }
}
