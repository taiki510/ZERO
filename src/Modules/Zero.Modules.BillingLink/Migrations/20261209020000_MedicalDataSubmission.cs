using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.BillingLink.Migrations;

/// <summary>
/// 中途データ（処方）の送信、明細の表、警告つき受理・一部だけ登録、「会計待ち」の印（docs/specs/billing-medical-data.md 4.1〜4.3、#430）。
/// 列・制約・表はすべて SQL で足す（EF のモデルには載せない。台帳の読み書きは SubmissionLedger・MedicalDataLedger の SQL だけ。BillingLinkDbContext の注釈）。
/// CHECK の右の項は NULL にならない形で書く（lessons の「DBの CHECK は OR の片方が NULL で素通りする」）。
/// </summary>
[DbContext(typeof(BillingLinkDbContext))]
[Migration("20261209020000_MedicalDataSubmission")]
public sealed class MedicalDataSubmission : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        // ---- 送信の行（4.1） ----
        migrationBuilder.Sql("""
            ALTER TABLE billing_link.submission DROP CONSTRAINT ck_submission_kind;
            ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_kind CHECK (kind IN ('visit_registration','medical_data'));
            ALTER TABLE billing_link.submission ADD COLUMN visit_link_id uuid NULL;
            ALTER TABLE billing_link.submission ADD COLUMN drug_item_count integer NULL;
            ALTER TABLE billing_link.submission ADD COLUMN disease_item_count integer NULL;
            ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_visit_link CHECK ((kind = 'medical_data') = (visit_link_id IS NOT NULL));
            ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_drug_item_count
              CHECK ((kind = 'medical_data') = (drug_item_count IS NOT NULL) AND (drug_item_count IS NULL OR drug_item_count >= 0));
            ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_disease_item_count
              CHECK ((kind = 'medical_data') = (disease_item_count IS NOT NULL) AND (disease_item_count IS NULL OR disease_item_count >= 0));
            ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_medical_data_items
              CHECK (kind <> 'medical_data' OR (drug_item_count IS NOT NULL AND disease_item_count IS NOT NULL AND drug_item_count + disease_item_count >= 1));
            ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_medical_data_owner CHECK (kind <> 'medical_data' OR owner IS NOT NULL);
            ALTER TABLE billing_link.submission ADD CONSTRAINT ux_submission_tenant_id_kind UNIQUE (tenant_id, id, kind);
            ALTER TABLE billing_link.submission ADD CONSTRAINT ux_submission_tenant_id_visit_link UNIQUE (tenant_id, id, visit_link_id);
            ALTER TABLE billing_link.visit_link ADD CONSTRAINT ux_visit_link_medical_data_key
              UNIQUE (tenant_id, id, encounter_id, patient_id, external_patient_number, service_date, receipt_department_code);
            ALTER TABLE billing_link.submission ADD CONSTRAINT fk_submission_visit_link
              FOREIGN KEY (tenant_id, visit_link_id, encounter_id, patient_id, external_patient_number, service_date, department_code)
              REFERENCES billing_link.visit_link (tenant_id, id, encounter_id, patient_id, external_patient_number, service_date, receipt_department_code)
              ON DELETE RESTRICT;
            CREATE UNIQUE INDEX ux_submission_medical_data_key ON billing_link.submission (tenant_id, external_patient_number, service_date, department_code)
              WHERE kind = 'medical_data' AND generation = 1;
            """);

        // ---- 試行と結果の送信の種類（4.2） ----
        migrationBuilder.Sql("""
            ALTER TABLE billing_link.submission_attempt ADD COLUMN submission_kind text NOT NULL DEFAULT 'visit_registration';
            ALTER TABLE billing_link.submission_attempt ALTER COLUMN submission_kind DROP DEFAULT;
            ALTER TABLE billing_link.submission_attempt ADD CONSTRAINT ck_submission_attempt_kind CHECK (submission_kind IN ('visit_registration','medical_data'));
            ALTER TABLE billing_link.submission_attempt ADD CONSTRAINT ux_submission_attempt_tenant_id_kind UNIQUE (tenant_id, id, submission_kind);
            ALTER TABLE billing_link.submission_attempt ADD CONSTRAINT fk_submission_attempt_submission_kind
              FOREIGN KEY (tenant_id, submission_id, submission_kind) REFERENCES billing_link.submission (tenant_id, id, kind) ON DELETE RESTRICT;

            ALTER TABLE billing_link.submission_attempt_result ADD COLUMN submission_kind text NOT NULL DEFAULT 'visit_registration';
            ALTER TABLE billing_link.submission_attempt_result ALTER COLUMN submission_kind DROP DEFAULT;
            ALTER TABLE billing_link.submission_attempt_result ADD COLUMN external_data_ref text NULL;
            ALTER TABLE billing_link.submission_attempt_result ADD COLUMN partial_registered text[] NULL;
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ux_attempt_result_tenant_id_kind UNIQUE (tenant_id, attempt_id, submission_kind);
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT fk_attempt_result_attempt_kind
              FOREIGN KEY (tenant_id, attempt_id, submission_kind) REFERENCES billing_link.submission_attempt (tenant_id, id, submission_kind) ON DELETE RESTRICT;

            ALTER TABLE billing_link.submission_attempt_result DROP CONSTRAINT ck_attempt_result_outcome;
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_outcome
              CHECK (outcome IN ('accepted','accepted_with_warning','partial','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown','found','found_different','not_found'));
            ALTER TABLE billing_link.submission_attempt_result DROP CONSTRAINT ck_attempt_result_mode_outcome;
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_mode_outcome
              CHECK ((mode = 'send' AND outcome IN ('accepted','accepted_with_warning','partial','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown'))
                  OR (mode = 'inquire' AND outcome IN ('found','found_different','not_found','unknown')));
            ALTER TABLE billing_link.submission_attempt_result DROP CONSTRAINT ck_attempt_result_ref;
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_ref
              CHECK ((outcome IN ('accepted','accepted_with_warning','found','found_different','partial')) = (external_visit_ref IS NOT NULL OR external_data_ref IS NOT NULL));
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_ref_kind_medical CHECK (submission_kind <> 'medical_data' OR external_visit_ref IS NULL);
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_ref_kind_visit CHECK (submission_kind <> 'visit_registration' OR external_data_ref IS NULL);
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_data_ref_shape
              CHECK (external_data_ref IS NULL OR external_data_ref ~ '^[0-9A-Za-z_-]{1,64}$');
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_partial CHECK ((outcome = 'partial') = (partial_registered IS NOT NULL));
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_partial_values
              CHECK (partial_registered IS NULL OR (cardinality(partial_registered) = 1 AND array_position(partial_registered, NULL) IS NULL
                     AND partial_registered <@ ARRAY['drugs','diseases']::text[]));
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_partial_kind CHECK (outcome <> 'partial' OR submission_kind = 'medical_data');
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_warning_code CHECK (outcome <> 'accepted_with_warning' OR error_code IS NOT NULL);
            ALTER TABLE billing_link.submission_attempt_result DROP CONSTRAINT ck_attempt_result_error_code;
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_error_code
              CHECK (error_code IS NULL OR (outcome IN ('rejected','auth_failure','other_terminal_in_use','unknown','accepted_with_warning') AND error_code ~ '^[0-9A-Za-z_-]{1,20}$'));
            ALTER TABLE billing_link.submission_attempt_result DROP CONSTRAINT ck_attempt_result_different_items_values;
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_different_items_values
              CHECK (different_items IS NULL OR (cardinality(different_items) >= 1 AND array_position(different_items, NULL) IS NULL
                     AND different_items <@ ARRAY['physician','department','visit_time','registered_at']::text[]));
            ALTER TABLE billing_link.submission_attempt_result DROP CONSTRAINT ck_attempt_result_cause_values;
            ALTER TABLE billing_link.submission_attempt_result ADD CONSTRAINT ck_attempt_result_cause_values
              CHECK (unknown_cause IS NULL OR unknown_cause IN ('timeout','duplicate_suspected','adapter_fault','malformed_response','transport','ambiguous_match',
                     'encounter_already_linked','unrecognized_warning'));
            """);

        // ---- 結び付けの元は来院の送信の試行だけ（4.2 の最後） ----
        migrationBuilder.Sql("""
            ALTER TABLE billing_link.visit_link ADD COLUMN source_attempt_kind text NULL;
            UPDATE billing_link.visit_link SET source_attempt_kind = 'visit_registration' WHERE owner = 'zero';
            ALTER TABLE billing_link.visit_link ADD CONSTRAINT ck_visit_link_source_attempt_kind
              CHECK ((owner = 'zero') = (source_attempt_kind IS NOT DISTINCT FROM 'visit_registration'));
            ALTER TABLE billing_link.visit_link ADD CONSTRAINT fk_visit_link_source_attempt_kind
              FOREIGN KEY (tenant_id, source_attempt_id, source_attempt_kind) REFERENCES billing_link.submission_attempt_result (tenant_id, attempt_id, submission_kind)
              ON DELETE RESTRICT;
            """);

        // ---- 明細の表（4.3） ----
        migrationBuilder.Sql("""
            CREATE TABLE billing_link.submission_drug_item (
                tenant_id uuid NOT NULL,
                submission_id uuid NOT NULL,
                submission_kind text NOT NULL,
                item_no smallint NOT NULL,
                prescription_id uuid NOT NULL,
                prescription_version_id uuid NOT NULL,
                line_no smallint NOT NULL,
                drug_code text NOT NULL,
                drug_claim_code text NOT NULL,
                drug_name text NOT NULL,
                dispensing text NOT NULL,
                route text NOT NULL,
                dose_mode text NOT NULL,
                dose_amount numeric(14,4) NULL,
                dose_unit text NOT NULL,
                dose_substance text NOT NULL,
                dose_per text NOT NULL,
                usage_code text NOT NULL,
                times_per_day smallint NULL,
                duration_kind text NOT NULL,
                duration_value integer NOT NULL,
                conversions text[] NOT NULL DEFAULT '{}',
                CONSTRAINT pk_submission_drug_item PRIMARY KEY (tenant_id, submission_id, item_no),
                CONSTRAINT ux_submission_drug_item_line UNIQUE (tenant_id, submission_id, prescription_version_id, line_no),
                CONSTRAINT ux_submission_drug_item_mode UNIQUE (tenant_id, submission_id, item_no, dose_mode),
                CONSTRAINT fk_submission_drug_item_submission FOREIGN KEY (tenant_id, submission_id, submission_kind)
                  REFERENCES billing_link.submission (tenant_id, id, kind) ON DELETE RESTRICT,
                CONSTRAINT ck_submission_drug_item_kind CHECK (submission_kind = 'medical_data'),
                CONSTRAINT ck_submission_drug_item_no CHECK (item_no BETWEEN 1 AND 200),
                CONSTRAINT ck_submission_drug_item_line_no CHECK (line_no >= 1),
                CONSTRAINT ck_submission_drug_item_drug_code CHECK (drug_code ~ '^[A-Za-z0-9_]{1,32}$'),
                CONSTRAINT ck_submission_drug_item_claim_code CHECK (drug_claim_code ~ '^[0-9]{9}$'),
                CONSTRAINT ck_submission_drug_item_drug_name CHECK (char_length(drug_name) BETWEEN 1 AND 200),
                CONSTRAINT ck_submission_drug_item_dispensing CHECK (dispensing IN ('outside','inside')),
                CONSTRAINT ck_submission_drug_item_route CHECK (route IN ('oral','injection','external')),
                CONSTRAINT ck_submission_drug_item_dose_mode CHECK (dose_mode IN ('uniform','per_timing')),
                CONSTRAINT ck_submission_drug_item_dose_amount CHECK (dose_amount IS NULL OR dose_amount > 0),
                CONSTRAINT ck_submission_drug_item_dose_unit CHECK (dose_unit ~ '^[A-Za-z0-9_]{1,32}$'),
                CONSTRAINT ck_submission_drug_item_dose_substance CHECK (dose_substance = 'product'),
                CONSTRAINT ck_submission_drug_item_dose_per CHECK (dose_per IN ('once','daily')),
                CONSTRAINT ck_submission_drug_item_usage_code CHECK (usage_code ~ '^[A-Za-z0-9_]{1,32}$'),
                CONSTRAINT ck_submission_drug_item_times_per_day CHECK (times_per_day IS NULL OR times_per_day BETWEEN 1 AND 24),
                CONSTRAINT ck_submission_drug_item_duration_kind CHECK (duration_kind IN ('days','times')),
                CONSTRAINT ck_submission_drug_item_duration_value CHECK (duration_value BETWEEN 1 AND 999),
                CONSTRAINT ck_submission_drug_item_conversions
                  CHECK (array_position(conversions, NULL) IS NULL AND conversions <@ ARRAY['daily_from_once','product_from_ingredient']::text[]),
                CONSTRAINT ck_submission_drug_item_uniform
                  CHECK (dose_mode <> 'uniform' OR (dose_amount IS NOT NULL AND dose_per = CASE duration_kind WHEN 'days' THEN 'daily' ELSE 'once' END)),
                CONSTRAINT ck_submission_drug_item_per_timing
                  CHECK (dose_mode <> 'per_timing' OR (dose_amount IS NULL AND dose_per = 'once' AND duration_kind = 'days'))
            );

            CREATE TABLE billing_link.submission_drug_item_timing (
                tenant_id uuid NOT NULL,
                submission_id uuid NOT NULL,
                item_no smallint NOT NULL,
                item_dose_mode text NOT NULL,
                timing text NOT NULL,
                amount numeric(14,4) NOT NULL,
                CONSTRAINT pk_submission_drug_item_timing PRIMARY KEY (tenant_id, submission_id, item_no, timing),
                CONSTRAINT fk_submission_drug_item_timing_item FOREIGN KEY (tenant_id, submission_id, item_no, item_dose_mode)
                  REFERENCES billing_link.submission_drug_item (tenant_id, submission_id, item_no, dose_mode) ON DELETE RESTRICT,
                CONSTRAINT ck_submission_drug_item_timing_mode CHECK (item_dose_mode = 'per_timing'),
                CONSTRAINT ck_submission_drug_item_timing_timing CHECK (timing IN ('morning','noon','evening','bedtime')),
                CONSTRAINT ck_submission_drug_item_timing_amount CHECK (amount > 0)
            );

            CREATE TABLE billing_link.awaiting_billing_mark (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                submission_id uuid NOT NULL,
                submission_kind text NOT NULL,
                visit_link_id uuid NOT NULL,
                outcome text NOT NULL,
                error_code text NULL,
                tried_at timestamp with time zone NOT NULL DEFAULT now(),
                tried_by uuid NOT NULL,
                CONSTRAINT pk_awaiting_billing_mark PRIMARY KEY (tenant_id, id),
                CONSTRAINT fk_awaiting_billing_mark_submission FOREIGN KEY (tenant_id, submission_id, submission_kind)
                  REFERENCES billing_link.submission (tenant_id, id, kind) ON DELETE RESTRICT,
                CONSTRAINT fk_awaiting_billing_mark_visit_link FOREIGN KEY (tenant_id, submission_id, visit_link_id)
                  REFERENCES billing_link.submission (tenant_id, id, visit_link_id) ON DELETE RESTRICT,
                CONSTRAINT ck_awaiting_billing_mark_kind CHECK (submission_kind = 'medical_data'),
                CONSTRAINT ck_awaiting_billing_mark_outcome CHECK (outcome IN ('marked','rejected','not_delivered','unknown')),
                CONSTRAINT ck_awaiting_billing_mark_error_code CHECK (error_code IS NULL OR error_code ~ '^[0-9A-Za-z_-]{1,20}$')
            );
            CREATE INDEX ix_awaiting_billing_mark_submission ON billing_link.awaiting_billing_mark (tenant_id, submission_id, tried_at);
            """);

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）と、実行用の利用者の権限（4.3 の表。追記だけ）。
        foreach (var table in new[] { "submission_drug_item", "submission_drug_item_timing", "awaiting_billing_mark" })
        {
            migrationBuilder.EnableTenantIsolation("billing_link", table);
        }

        migrationBuilder.Sql("""
            GRANT SELECT, INSERT ON billing_link.submission_drug_item TO zero_app;
            GRANT SELECT, INSERT ON billing_link.submission_drug_item_timing TO zero_app;
            GRANT SELECT, INSERT ON billing_link.awaiting_billing_mark TO zero_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS billing_link.awaiting_billing_mark;
            DROP TABLE IF EXISTS billing_link.submission_drug_item_timing;
            DROP TABLE IF EXISTS billing_link.submission_drug_item;
            ALTER TABLE billing_link.visit_link DROP CONSTRAINT IF EXISTS fk_visit_link_source_attempt_kind;
            ALTER TABLE billing_link.visit_link DROP CONSTRAINT IF EXISTS ck_visit_link_source_attempt_kind;
            ALTER TABLE billing_link.visit_link DROP COLUMN IF EXISTS source_attempt_kind;
            ALTER TABLE billing_link.submission DROP CONSTRAINT IF EXISTS fk_submission_visit_link;
            ALTER TABLE billing_link.visit_link DROP CONSTRAINT IF EXISTS ux_visit_link_medical_data_key;
            """);
    }
}
