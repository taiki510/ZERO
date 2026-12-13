using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 検査結果の取り込みと照合の表（docs/specs/lab-results-import.md 5節、#533、ADR-0045）：検査会社、取り込み、報告、結果の値、結び付け、結び付けの取消、拒んだ取り込み。
/// 表は SQL で作る（EF のモデルには載せない。<see cref="OrdersDbContext"/>）。検査会社の表のほかは追記だけ（アプリに UPDATE・DELETE を与えず、
/// 所有者を含めて書き換え・削除・TRUNCATE をトリガーで拒む）。結び付けの患者は、指示があれば指示の患者と同じ（複合の外部キー）。
/// 生きている結び付けは報告ごとに多くて1つ（番号の続き方のトリガー）。取消した指示に結び付けない・結果の付いた指示を取り消さない（トリガー）。
/// NULL になれる列を含む CHECK は、NULL を当てた行で拒まれる形に書く（lessons「バックエンドとDB」の CHECK と NULL）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261212010000_LabResults")]
public sealed class LabResults : Migration
{
    /// <summary>医療機関で分ける表（この移行で足すすべての表）。</summary>
    private static readonly string[] IsolatedTables =
        ["lab_result_source", "lab_result_import", "lab_report", "lab_result", "lab_result_link", "lab_result_unlink", "lab_result_import_rejection"];

    /// <summary>追記だけの表（性格「確定版・保存期間あり」。OrdersModule.AppendOnlyTables と同じ表）。</summary>
    private static readonly string[] AppendOnlyTables =
        ["lab_result_import", "lab_report", "lab_result", "lab_result_link", "lab_result_unlink", "lab_result_import_rejection"];

    /// <summary>照合できなかった理由の符号（6.2 の表。閉じた集合）。</summary>
    private const string UnmatchedReasons =
        "'no-order-ref','order-ref-invalid','patient-number-missing','patient-number-invalid','order-not-found','patient-not-found','patient-order-mismatch'," +
        "'order-not-finalized','order-cancelled','demographics-mismatch','collected-before-order'";

    private const string NumberCheck = "numeric(15,6)";

    /// <summary>理由の空白だけを拒む式（記録の理由・検査の指示の取消の理由と同じ）。</summary>
    private const string ReasonTrim = "E' \\t\\r\\n　'";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        // ---- 検査会社と形式（5.1）。符号と形式は変えない（名前と active だけ変えられる） ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.lab_result_source (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                code text NOT NULL,
                name text NOT NULL,
                format text NOT NULL,
                active boolean NOT NULL,
                updated_at timestamptz NOT NULL DEFAULT now(),
                updated_by uuid NOT NULL,
                CONSTRAINT pk_lab_result_source PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_lab_result_source_code UNIQUE (tenant_id, code),
                CONSTRAINT ck_lab_result_source_code CHECK (code ~ '^[A-Z0-9]{2,8}$'),
                CONSTRAINT ck_lab_result_source_name CHECK (char_length(btrim(name)) BETWEEN 1 AND 60 AND char_length(name) <= 60),
                CONSTRAINT ck_lab_result_source_format CHECK (format IN ('zero-fictional-v1'))
            );
            """);

        // ---- 取り込み（5.2）。成功した取り込みだけを残す（拒否は監査に残す） ----
        migrationBuilder.Sql($$"""
            CREATE TABLE orders.lab_result_import (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                source_id uuid NOT NULL,
                file_sha256 bytea NOT NULL,
                file_size integer NOT NULL,
                file_name text NOT NULL,
                sender_batch_id text NOT NULL,
                file_created_at timestamptz NOT NULL,
                result_row_count integer NOT NULL,
                report_count integer NOT NULL,
                new_report_count integer NOT NULL,
                linked_count integer NOT NULL,
                unmatched_count integer NOT NULL,
                duplicate_report_count integer NOT NULL,
                imported_by uuid NOT NULL,
                imported_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_lab_result_import PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_lab_result_import_file UNIQUE (tenant_id, file_sha256),
                CONSTRAINT ak_lab_result_import_request UNIQUE (tenant_id, imported_by, request_id),
                CONSTRAINT ck_lab_result_import_file_sha256 CHECK (octet_length(file_sha256) = 32),
                CONSTRAINT ck_lab_result_import_file_size CHECK (file_size BETWEEN 1 AND 1048576),
                CONSTRAINT ck_lab_result_import_file_name CHECK (char_length(file_name) BETWEEN 1 AND 255),
                CONSTRAINT ck_lab_result_import_sender_batch_id CHECK (sender_batch_id ~ '^[A-Za-z0-9-]{1,32}$'),
                CONSTRAINT ck_lab_result_import_counts CHECK (
                    result_row_count BETWEEN 1 AND 5000 AND report_count BETWEEN 1 AND 1000 AND new_report_count >= 0 AND linked_count >= 0
                    AND unmatched_count >= 0 AND duplicate_report_count >= 0),
                CONSTRAINT ck_lab_result_import_report_count CHECK (report_count = new_report_count + duplicate_report_count),
                CONSTRAINT ck_lab_result_import_new_report_count CHECK (new_report_count = linked_count + unmatched_count),
                CONSTRAINT fk_lab_result_import_source FOREIGN KEY (tenant_id, source_id) REFERENCES orders.lab_result_source (tenant_id, id) ON DELETE RESTRICT
            );
            """);

        // ---- 報告と結果の値（5.3） ----
        migrationBuilder.Sql($$"""
            CREATE TABLE orders.lab_report (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                source_id uuid NOT NULL,
                accession_no text NOT NULL,
                import_id uuid NOT NULL,
                order_ref_text text,
                patient_number_text text,
                subject_name text,
                subject_name_kana text NOT NULL,
                subject_birth_date date NOT NULL,
                subject_sex text NOT NULL,
                collected_on date NOT NULL,
                reported_on date NOT NULL,
                content_sha256 bytea NOT NULL,
                initial_outcome text NOT NULL,
                unmatched_reason text,
                CONSTRAINT pk_lab_report PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_lab_report_accession UNIQUE (tenant_id, source_id, accession_no),
                CONSTRAINT ck_lab_report_accession_no CHECK (accession_no ~ '^[A-Za-z0-9-]{1,20}$'),
                CONSTRAINT ck_lab_report_order_ref_text CHECK (order_ref_text IS NULL OR char_length(order_ref_text) BETWEEN 1 AND 64),
                CONSTRAINT ck_lab_report_patient_number_text CHECK (patient_number_text IS NULL OR char_length(patient_number_text) BETWEEN 1 AND 20),
                CONSTRAINT ck_lab_report_subject_name CHECK (subject_name IS NULL OR char_length(subject_name) BETWEEN 1 AND 100),
                CONSTRAINT ck_lab_report_subject_name_kana CHECK (char_length(subject_name_kana) BETWEEN 1 AND 100),
                CONSTRAINT ck_lab_report_subject_sex CHECK (subject_sex IN ('M','F','U')),
                CONSTRAINT ck_lab_report_collected_on CHECK (collected_on <= reported_on),
                CONSTRAINT ck_lab_report_birth_date CHECK (subject_birth_date >= DATE '1900-01-01' AND subject_birth_date <= collected_on),
                CONSTRAINT ck_lab_report_content_sha256 CHECK (octet_length(content_sha256) = 32),
                CONSTRAINT ck_lab_report_initial_outcome CHECK (initial_outcome IN ('linked','unmatched')),
                CONSTRAINT ck_lab_report_unmatched_reason_set CHECK ((initial_outcome = 'unmatched') = (unmatched_reason IS NOT NULL)),
                CONSTRAINT ck_lab_report_unmatched_reason CHECK (unmatched_reason IS NULL OR unmatched_reason IN ({{UnmatchedReasons}})),
                CONSTRAINT fk_lab_report_source FOREIGN KEY (tenant_id, source_id) REFERENCES orders.lab_result_source (tenant_id, id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_report_import FOREIGN KEY (tenant_id, import_id) REFERENCES orders.lab_result_import (tenant_id, id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_report_tenant_id_import_id ON orders.lab_report (tenant_id, import_id);

            CREATE TABLE orders.lab_result (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                report_id uuid NOT NULL,
                item_code text NOT NULL,
                item_name text NOT NULL,
                version_number smallint NOT NULL,
                value_kind text NOT NULL,
                value_text text NOT NULL,
                value_numeric {{NumberCheck}},
                unit text NOT NULL,
                reference_low {{NumberCheck}},
                reference_high {{NumberCheck}},
                reference_text text NOT NULL,
                lab_flag text NOT NULL,
                import_id uuid NOT NULL,
                CONSTRAINT pk_lab_result PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_lab_result_item UNIQUE (tenant_id, report_id, item_code, version_number),
                CONSTRAINT ak_lab_result_report UNIQUE (tenant_id, id, report_id),
                CONSTRAINT ck_lab_result_item_code CHECK (item_code ~ '^[A-Za-z0-9]{1,16}$'),
                CONSTRAINT ck_lab_result_item_name CHECK (char_length(item_name) BETWEEN 1 AND 60),
                CONSTRAINT ck_lab_result_version_number CHECK (version_number = 1),
                CONSTRAINT ck_lab_result_value_kind CHECK (value_kind IN ('numeric','text')),
                CONSTRAINT ck_lab_result_value_text CHECK (char_length(value_text) BETWEEN 1 AND 200),
                CONSTRAINT ck_lab_result_value_numeric CHECK ((value_kind = 'numeric') = (value_numeric IS NOT NULL)),
                CONSTRAINT ck_lab_result_unit CHECK (char_length(unit) <= 20),
                CONSTRAINT ck_lab_result_reference CHECK (reference_low IS NULL OR reference_high IS NULL OR reference_low <= reference_high),
                CONSTRAINT ck_lab_result_reference_text CHECK (char_length(reference_text) <= 60),
                CONSTRAINT ck_lab_result_lab_flag CHECK (lab_flag IN ('','H','L','HH','LL','A','P')),
                CONSTRAINT fk_lab_result_report FOREIGN KEY (tenant_id, report_id) REFERENCES orders.lab_report (tenant_id, id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_result_import FOREIGN KEY (tenant_id, import_id) REFERENCES orders.lab_result_import (tenant_id, id) ON DELETE RESTRICT
            );
            """);

        // ---- 結び付けと取消（5.4）。結び付けの患者は、指示があれば指示の患者と同じ（複合の外部キー。MATCH SIMPLE だが patient_id は非NULL なので、
        //      lab_order_id があるときに素通りしない） ----
        migrationBuilder.Sql($$"""
            CREATE TABLE orders.lab_result_link (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                report_id uuid NOT NULL,
                link_no smallint NOT NULL,
                patient_id uuid NOT NULL,
                lab_order_id uuid,
                reviewer_staff_id uuid NOT NULL,
                method text NOT NULL,
                demographics_version integer NOT NULL,
                identity_differ boolean NOT NULL,
                reason text,
                linked_by uuid NOT NULL,
                linked_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid,
                CONSTRAINT pk_lab_result_link PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_lab_result_link_no UNIQUE (tenant_id, report_id, link_no),
                CONSTRAINT ak_lab_result_link_request UNIQUE (tenant_id, linked_by, request_id),
                CONSTRAINT ak_lab_result_link_patient UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ak_lab_result_link_report UNIQUE (tenant_id, id, report_id),
                CONSTRAINT ck_lab_result_link_link_no CHECK (link_no >= 1),
                CONSTRAINT ck_lab_result_link_method CHECK (method IN ('auto','manual')),
                CONSTRAINT ck_lab_result_link_demographics_version CHECK (demographics_version >= 1),
                CONSTRAINT ck_lab_result_link_auto CHECK (
                    method <> 'auto' OR (lab_order_id IS NOT NULL AND NOT identity_differ AND reason IS NULL AND request_id IS NULL)),
                CONSTRAINT ck_lab_result_link_manual CHECK (method <> 'manual' OR request_id IS NOT NULL),
                CONSTRAINT ck_lab_result_link_reason_required CHECK (NOT identity_differ OR (reason IS NOT NULL AND length(btrim(reason, {{ReasonTrim}})) >= 1)),
                CONSTRAINT ck_lab_result_link_reason CHECK (reason IS NULL OR (length(btrim(reason, {{ReasonTrim}})) >= 1 AND char_length(reason) <= 500)),
                CONSTRAINT fk_lab_result_link_report FOREIGN KEY (tenant_id, report_id) REFERENCES orders.lab_report (tenant_id, id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_result_link_order FOREIGN KEY (tenant_id, lab_order_id, patient_id)
                    REFERENCES orders.lab_order (tenant_id, id, patient_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_result_link_tenant_id_lab_order_id ON orders.lab_result_link (tenant_id, lab_order_id);
            CREATE INDEX ix_lab_result_link_tenant_id_patient_id ON orders.lab_result_link (tenant_id, patient_id);

            CREATE TABLE orders.lab_result_unlink (
                tenant_id uuid NOT NULL,
                link_id uuid NOT NULL,
                report_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                reason text NOT NULL,
                unlinked_by uuid NOT NULL,
                unlinked_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_lab_result_unlink PRIMARY KEY (tenant_id, link_id),
                CONSTRAINT ak_lab_result_unlink_request UNIQUE (tenant_id, unlinked_by, request_id),
                CONSTRAINT ck_lab_result_unlink_reason CHECK (length(btrim(reason, {{ReasonTrim}})) >= 1 AND char_length(reason) <= 500),
                CONSTRAINT fk_lab_result_unlink_patient FOREIGN KEY (tenant_id, link_id, patient_id)
                    REFERENCES orders.lab_result_link (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_result_unlink_report FOREIGN KEY (tenant_id, link_id, report_id)
                    REFERENCES orders.lab_result_link (tenant_id, id, report_id) ON DELETE RESTRICT
            );
            """);

        // ---- 拒んだ取り込み（5.5）。拒否の符号・行の番号・欄の名前・受付番号・ファイルの大きさと要約値（読めたときだけ）・職員・日時。
        //      ファイルの名前・結果の側の氏名・値は持たない（監査の行の中身の列がないため、拒否の理由はこの表に残し、監査の行はこの行を対象として指す。8節） ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.lab_result_import_rejection (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                code text NOT NULL,
                line_no integer,
                field_name text,
                accession_no text,
                file_size integer,
                file_sha256 bytea,
                rejected_by uuid NOT NULL,
                rejected_at timestamptz NOT NULL DEFAULT now(),
                CONSTRAINT pk_lab_result_import_rejection PRIMARY KEY (tenant_id, id),
                CONSTRAINT ck_lab_result_import_rejection_code CHECK (code ~ '^[a-z][a-z-]{1,39}$'),
                CONSTRAINT ck_lab_result_import_rejection_line_no CHECK (line_no IS NULL OR line_no >= 1),
                CONSTRAINT ck_lab_result_import_rejection_field_name CHECK (field_name IS NULL OR field_name ~ '^[A-Za-z]{1,32}$'),
                CONSTRAINT ck_lab_result_import_rejection_accession_no CHECK (accession_no IS NULL OR accession_no ~ '^[A-Za-z0-9-]{1,20}$'),
                CONSTRAINT ck_lab_result_import_rejection_file_size CHECK (file_size IS NULL OR file_size BETWEEN 0 AND 1048576),
                CONSTRAINT ck_lab_result_import_rejection_file_sha256 CHECK (file_sha256 IS NULL OR octet_length(file_sha256) = 32),
                CONSTRAINT ck_lab_result_import_rejection_file CHECK ((file_size IS NULL) = (file_sha256 IS NULL))
            );
            CREATE INDEX ix_lab_result_import_rejection_tenant_id_rejected_at ON orders.lab_result_import_rejection (tenant_id, rejected_at);
            """);

        // 検査会社の符号・形式・医療機関・ID は書き換えさせない（取り込んだ報告が指す検査会社の意味を変えない。5.1）。消させない。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.lab_result_source_keep_identity() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF TG_OP = 'DELETE' OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.id IS DISTINCT FROM OLD.id
                   OR NEW.code IS DISTINCT FROM OLD.code OR NEW.format IS DISTINCT FROM OLD.format THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.LabResultGuardSqlState}}', MESSAGE = 'orders.lab_result_source の符号・形式は変えられず、行は消せません（名前と active だけ変えられる）';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_result_source_keep_identity BEFORE UPDATE OR DELETE ON orders.lab_result_source
            FOR EACH ROW EXECUTE FUNCTION orders.lab_result_source_keep_identity();
            """);

        // 追記だけの表は、所有者を含むどの役割からも書き換え・削除・TRUNCATE できない（取り込んだ値・結び付けの履歴を変えない。3.4）。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.lab_result_row_immutable() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.LabResultGuardSqlState}}', MESSAGE = format('orders.%s は追記だけの表です（書き換え・削除できません）', TG_TABLE_NAME);
            END
            $$;
            """);
        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.Sql($"""
                CREATE TRIGGER {table}_immutable BEFORE UPDATE OR DELETE ON orders.{table} FOR EACH ROW EXECUTE FUNCTION orders.lab_result_row_immutable();
                CREATE TRIGGER {table}_no_truncate BEFORE TRUNCATE ON orders.{table} FOR EACH STATEMENT EXECUTE FUNCTION orders.lab_result_row_immutable();
                """);
        }

        // 結び付けの番号の続き方（5.4）：番号1は同じ報告の結び付けがないとき、番号 n > 1 は n-1 の結び付けに取消があるときだけ。
        // これで「生きている結び付けは報告ごとに多くて1つ」を DB が守る。取消した指示・確定していない指示には結び付けない。文言に行の値を入れない。
        // AFTER にして、CHECK・一意・外部キーの拒否を先に出す（検査の指示の中身の封の ZR003 と同じ形）。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.lab_result_link_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                previous uuid;
            BEGIN
                IF NEW.link_no = 1 THEN
                    IF EXISTS (SELECT 1 FROM orders.lab_result_link l WHERE l.tenant_id = NEW.tenant_id AND l.report_id = NEW.report_id AND l.id <> NEW.id) THEN
                        RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.LabResultGuardSqlState}}', MESSAGE = 'orders.lab_result_link：番号1の前に結び付けがあります';
                    END IF;
                ELSE
                    SELECT l.id INTO previous FROM orders.lab_result_link l
                    WHERE l.tenant_id = NEW.tenant_id AND l.report_id = NEW.report_id AND l.link_no = NEW.link_no - 1;
                    IF previous IS NULL OR NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = NEW.tenant_id AND u.link_id = previous) THEN
                        RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.LabResultGuardSqlState}}', MESSAGE = 'orders.lab_result_link：前の番号の結び付けが取り消されていません';
                    END IF;
                END IF;
                IF NEW.lab_order_id IS NOT NULL AND (
                    EXISTS (SELECT 1 FROM orders.lab_order_cancellation x WHERE x.tenant_id = NEW.tenant_id AND x.lab_order_id = NEW.lab_order_id)
                    OR NOT EXISTS (SELECT 1 FROM orders.lab_order_version v WHERE v.tenant_id = NEW.tenant_id AND v.lab_order_id = NEW.lab_order_id)) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.LabResultGuardSqlState}}', MESSAGE = 'orders.lab_result_link：取り消した・確定していない検査の指示には結び付けられません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_result_link_guard AFTER INSERT ON orders.lab_result_link
            FOR EACH ROW EXECUTE FUNCTION orders.lab_result_link_guard();

            CREATE FUNCTION orders.lab_result_unlink_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM orders.lab_result_link l JOIN orders.lab_result_link n
                             ON n.tenant_id = l.tenant_id AND n.report_id = l.report_id AND n.link_no > l.link_no
                           WHERE l.tenant_id = NEW.tenant_id AND l.id = NEW.link_id) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.LabResultGuardSqlState}}', MESSAGE = 'orders.lab_result_unlink：今の結び付けでないものは取り消せません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_result_unlink_guard AFTER INSERT ON orders.lab_result_unlink
            FOR EACH ROW EXECUTE FUNCTION orders.lab_result_unlink_guard();

            CREATE FUNCTION orders.lab_order_cancellation_no_live_results() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM orders.lab_result_link l
                           WHERE l.tenant_id = NEW.tenant_id AND l.lab_order_id = NEW.lab_order_id
                             AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.LabResultGuardSqlState}}', MESSAGE = 'orders.lab_order_cancellation：結果の結び付いた検査の指示は取り消せません（先に結び付けを取り消す）';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_order_cancellation_no_live_results BEFORE INSERT ON orders.lab_order_cancellation
            FOR EACH ROW EXECUTE FUNCTION orders.lab_order_cancellation_no_live_results();
            """);

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
        foreach (var table in IsolatedTables)
        {
            migrationBuilder.EnableTenantIsolation("orders", table);
        }

        // 実行用の利用者の権限（5節の表）。表単位で与え、列単位の付与はしない。DELETE はどの表にも与えない。
        migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON orders.lab_result_source TO zero_app;");
        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.Sql($"GRANT SELECT, INSERT ON orders.{table} TO zero_app;");
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS lab_order_cancellation_no_live_results ON orders.lab_order_cancellation;
            DROP TABLE IF EXISTS orders.lab_result_import_rejection;
            DROP TABLE IF EXISTS orders.lab_result_unlink;
            DROP TABLE IF EXISTS orders.lab_result_link;
            DROP TABLE IF EXISTS orders.lab_result;
            DROP TABLE IF EXISTS orders.lab_report;
            DROP TABLE IF EXISTS orders.lab_result_import;
            DROP TABLE IF EXISTS orders.lab_result_source;
            DROP FUNCTION IF EXISTS orders.lab_order_cancellation_no_live_results();
            DROP FUNCTION IF EXISTS orders.lab_result_unlink_guard();
            DROP FUNCTION IF EXISTS orders.lab_result_link_guard();
            DROP FUNCTION IF EXISTS orders.lab_result_row_immutable();
            DROP FUNCTION IF EXISTS orders.lab_result_source_keep_identity();
            """);
    }
}
