using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Documents.Migrations;

/// <summary>
/// 文書の印刷と交付（docs/specs/documents.md 5.6・6.8〜6.10・7.3、22.3 の K5・K7。#550 の C）：印刷 <c>document_print</c>・交付 <c>document_handover</c>（どちらも追記だけ）、
/// 渡し方 <c>handover_method</c>、設定 <c>setting</c>・<c>setting_change</c>（orders の同じ名前の表と同じ形）。測定の一覧の差し込みに、血圧の上と下の組を1行で入れられるようにする。
/// 表は EF のモデルに載せない（SQL で読み書きする）。スキーマをまたぐ参照（受付・職員・患者の基本情報の版）は、外部キーを張らずアプリと取り込みが照らす。
/// </summary>
[DbContext(typeof(DocumentsDbContext))]
[Migration("20261226010000_DocumentPrints")]
public sealed class DocumentPrints : Migration
{
    private static readonly string[] AppendOnlyTables = ["document_print", "document_handover", "setting_change"];

    private static readonly string[] UpdatableTables = ["handover_method", "setting"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            CREATE TABLE documents.handover_method (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                code text NOT NULL,
                label text NOT NULL,
                active boolean NOT NULL DEFAULT true,
                display_order integer NOT NULL,
                request_id uuid NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                created_by uuid NOT NULL,
                updated_at timestamptz NOT NULL DEFAULT now(),
                updated_by uuid NOT NULL,
                CONSTRAINT pk_handover_method PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_handover_method_code UNIQUE (tenant_id, code),
                CONSTRAINT ak_handover_method_request UNIQUE (tenant_id, created_by, request_id),
                CONSTRAINT ck_handover_method_code CHECK (code ~ '^[a-z0-9_]{1,40}$'),
                CONSTRAINT ck_handover_method_label CHECK (char_length(label) BETWEEN 1 AND 60 AND btrim(label, E' \u3000\n') <> ''),
                CONSTRAINT ck_handover_method_display_order CHECK (display_order BETWEEN 0 AND 9999),
                CONSTRAINT ck_handover_method_in_person CHECK (code <> 'in_person' OR active)
            );

            CREATE TABLE documents.document_print (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                version_id uuid NOT NULL,
                document_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                print_number integer NOT NULL,
                print_kind text NOT NULL,
                purpose text,
                layout_version integer NOT NULL,
                page_count integer NOT NULL,
                composed_sha256 bytea NOT NULL,
                printed_at timestamptz NOT NULL DEFAULT now(),
                printed_by uuid NOT NULL,
                request_id uuid NOT NULL,
                acknowledged_demographics_version integer,
                unlinked_sources_acknowledged boolean NOT NULL,
                CONSTRAINT pk_document_print PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_document_print_number UNIQUE (tenant_id, document_id, print_number),
                CONSTRAINT ak_document_print_request UNIQUE (tenant_id, printed_by, request_id),
                CONSTRAINT ck_document_print_number CHECK (print_number >= 1),
                CONSTRAINT ck_document_print_kind CHECK (print_kind IN ('handout','copy')),
                CONSTRAINT ck_document_print_purpose CHECK ((print_kind = 'copy') = (purpose IS NOT NULL)),
                CONSTRAINT ck_document_print_purpose_code CHECK (purpose IS NULL OR purpose IN ('disclosure_request','referral','other')),
                CONSTRAINT ck_document_print_layout CHECK (layout_version >= 1 AND page_count >= 1),
                CONSTRAINT ck_document_print_sha256 CHECK (octet_length(composed_sha256) = 32),
                CONSTRAINT ck_document_print_demographics CHECK (
                    acknowledged_demographics_version IS NULL OR (print_kind = 'handout' AND acknowledged_demographics_version >= 1)),
                CONSTRAINT ck_document_print_unlinked CHECK (print_kind = 'copy' OR NOT unlinked_sources_acknowledged),
                CONSTRAINT fk_document_print_version FOREIGN KEY (tenant_id, version_id, document_id, patient_id)
                    REFERENCES documents.document_version (tenant_id, id, document_id, patient_id)
            );
            CREATE INDEX ix_document_print_version ON documents.document_print (tenant_id, version_id);
            CREATE INDEX ix_document_print_patient ON documents.document_print (tenant_id, patient_id);

            CREATE TABLE documents.document_handover (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                version_id uuid NOT NULL,
                document_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                encounter_id uuid,
                method_id uuid NOT NULL,
                handed_at timestamptz NOT NULL DEFAULT now(),
                handed_by uuid NOT NULL,
                request_id uuid NOT NULL,
                acknowledged_demographics_version integer,
                not_printed_acknowledged boolean NOT NULL,
                CONSTRAINT pk_document_handover PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_document_handover_request UNIQUE (tenant_id, handed_by, request_id),
                CONSTRAINT ck_document_handover_demographics CHECK (acknowledged_demographics_version IS NULL OR acknowledged_demographics_version >= 1),
                CONSTRAINT fk_document_handover_version FOREIGN KEY (tenant_id, version_id, document_id, patient_id)
                    REFERENCES documents.document_version (tenant_id, id, document_id, patient_id),
                CONSTRAINT fk_document_handover_method FOREIGN KEY (tenant_id, method_id) REFERENCES documents.handover_method (tenant_id, id)
            );
            CREATE INDEX ix_document_handover_version ON documents.document_handover (tenant_id, version_id);
            CREATE INDEX ix_document_handover_patient ON documents.document_handover (tenant_id, patient_id);

            CREATE TABLE documents.setting (
                tenant_id uuid NOT NULL,
                key text NOT NULL,
                value jsonb,
                revision bigint NOT NULL,
                updated_at timestamptz NOT NULL,
                updated_by uuid NOT NULL,
                CONSTRAINT pk_setting PRIMARY KEY (tenant_id, key),
                CONSTRAINT ck_setting_key CHECK (key ~ '^documents\.[a-z0-9_.]{1,100}$'),
                CONSTRAINT ck_setting_revision CHECK (revision >= 1)
            );

            CREATE TABLE documents.setting_change (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                key text NOT NULL,
                revision bigint NOT NULL,
                old_value jsonb,
                value jsonb,
                reason text NOT NULL,
                changed_by uuid NOT NULL,
                changed_at timestamptz NOT NULL,
                CONSTRAINT pk_setting_change PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_setting_change_revision UNIQUE (tenant_id, key, revision),
                CONSTRAINT ck_setting_change_key CHECK (key ~ '^documents\.[a-z0-9_.]{1,100}$'),
                CONSTRAINT ck_setting_change_reason CHECK (char_length(btrim(reason)) BETWEEN 1 AND 500),
                CONSTRAINT ck_setting_change_revision CHECK (revision >= 1)
            );
            """);

        // 渡し方の符号は、過去の交付の記録の意味を決めるので変えられない（窓口で手渡しの符号を変えて、使わないにする回り道も塞ぐ。7.3）。
        migrationBuilder.Sql("""
            CREATE FUNCTION documents.handover_method_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF (to_jsonb(NEW) - ARRAY['label','active','display_order','updated_at','updated_by'])
                   IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['label','active','display_order','updated_at','updated_by']) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = '渡し方の、名前・使うか・並び順のほかは書き換えられません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER handover_method_guard BEFORE UPDATE ON documents.handover_method FOR EACH ROW EXECUTE FUNCTION documents.handover_method_guard();
            """);

        // 測定の一覧の行は、1つの値か、血圧の上と下の組（5.4、22.3 の K5）。ほかの種類の欄の決まりは変えない。どの項もNULLにならない形で書く。
        foreach (var table in new[] { "draft_source", "version_source" })
        {
            migrationBuilder.Sql($"""
                ALTER TABLE documents.{table} DROP CONSTRAINT ck_{table}_pair;
                ALTER TABLE documents.{table} ADD CONSTRAINT ck_{table}_pair CHECK (
                    (field_kind IN ('blood_pressure','measurement_list') AND source2_id IS NOT NULL AND value2_text IS NOT NULL AND source2_id <> source_id)
                    OR (field_kind <> 'blood_pressure' AND source2_id IS NULL AND value2_text IS NULL));
                """);
        }

        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.EnableTenantIsolation("documents", table);
            migrationBuilder.Sql($"GRANT SELECT, INSERT ON documents.{table} TO zero_app;");
            migrationBuilder.Sql($"CREATE TRIGGER append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON documents.{table} FOR EACH STATEMENT EXECUTE FUNCTION documents.append_only();");
        }

        foreach (var table in UpdatableTables)
        {
            migrationBuilder.EnableTenantIsolation("documents", table);
            migrationBuilder.Sql($"GRANT SELECT, INSERT, UPDATE ON documents.{table} TO zero_app;");
            migrationBuilder.Sql($"CREATE TRIGGER no_delete BEFORE DELETE OR TRUNCATE ON documents.{table} FOR EACH STATEMENT EXECUTE FUNCTION documents.append_only();");
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        foreach (var table in new[] { "draft_source", "version_source" })
        {
            migrationBuilder.Sql($"""
                ALTER TABLE documents.{table} DROP CONSTRAINT ck_{table}_pair;
                ALTER TABLE documents.{table} ADD CONSTRAINT ck_{table}_pair CHECK (
                    (field_kind = 'blood_pressure' AND source2_id IS NOT NULL AND value2_text IS NOT NULL AND source2_id <> source_id)
                    OR (field_kind <> 'blood_pressure' AND source2_id IS NULL AND value2_text IS NULL));
                """);
        }

        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS documents.document_handover;
            DROP TABLE IF EXISTS documents.document_print;
            DROP TABLE IF EXISTS documents.handover_method;
            DROP FUNCTION IF EXISTS documents.handover_method_guard();
            DROP TABLE IF EXISTS documents.setting_change;
            DROP TABLE IF EXISTS documents.setting;
            """);
    }
}
