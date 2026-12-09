using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.BillingLink.Migrations;

/// <summary>
/// 台帳とレセコンの照合の結果（docs/specs/billing-link-m3.md 13節、#432、REQ-504 の3）。照合の実行（reconciliation_run）と、その行（reconciliation_item）。
/// どちらも確定版・保存期間あり・追記だけ（zero_app は SELECT・INSERT）。表は SQL で足す（EF のモデルには載せない。BL-4・BL-5 の移行と同じ）。
/// CHECK の右の項は NULL にならない形で書き（lessons の「DBの CHECK は OR の片方が NULL で素通りする」）、外部キーに入る列の組は CHECK で縛る（MATCH SIMPLE のため）。
/// </summary>
[DbContext(typeof(BillingLinkDbContext))]
[Migration("20261210090000_Reconciliation")]
public sealed class Reconciliation : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.Sql("""
            CREATE TABLE billing_link.reconciliation_run (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                service_date date NOT NULL,
                owner text NOT NULL,
                outcome text NOT NULL,
                unknown_cause text NULL,
                item_count integer NOT NULL,
                reconciled_at timestamp with time zone NOT NULL DEFAULT now(),
                reconciled_by uuid NOT NULL,
                CONSTRAINT pk_reconciliation_run PRIMARY KEY (tenant_id, id),
                CONSTRAINT ck_reconciliation_run_owner CHECK (owner IN ('zero','receipt_system')),
                CONSTRAINT ck_reconciliation_run_outcome CHECK (outcome IN ('completed','could_not_reconcile')),
                CONSTRAINT ck_reconciliation_run_cause CHECK ((outcome = 'could_not_reconcile') = (unknown_cause IS NOT NULL)
                  AND (unknown_cause IS NULL OR unknown_cause ~ '^[a-z_]{1,40}$')),
                CONSTRAINT ck_reconciliation_run_items CHECK (item_count >= 0 AND (outcome = 'completed' OR item_count = 0))
            );
            CREATE INDEX ix_reconciliation_run_date ON billing_link.reconciliation_run (tenant_id, service_date, reconciled_at);

            CREATE TABLE billing_link.reconciliation_item (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                run_id uuid NOT NULL,
                seq integer NOT NULL,
                kind text NOT NULL,
                encounter_id uuid NULL,
                patient_id uuid NULL,
                submission_id uuid NULL,
                visit_link_id uuid NULL,
                external_visit_ref text NULL,
                zero_visit_state text NULL,
                zero_encounter_cancelled boolean NOT NULL,
                reasons text[] NOT NULL,
                owner_split_sign boolean NOT NULL,
                encounter_already_linked_unknown boolean NOT NULL,
                receipt_patient_number text NULL,
                receipt_department_code text NULL,
                receipt_physician_code text NULL,
                receipt_visit_time time without time zone NULL,
                related_encounter_id uuid NULL,
                CONSTRAINT pk_reconciliation_item PRIMARY KEY (tenant_id, id),
                CONSTRAINT ux_reconciliation_item_seq UNIQUE (tenant_id, run_id, seq),
                CONSTRAINT fk_reconciliation_item_run FOREIGN KEY (tenant_id, run_id)
                  REFERENCES billing_link.reconciliation_run (tenant_id, id) ON DELETE RESTRICT,
                CONSTRAINT fk_reconciliation_item_submission FOREIGN KEY (tenant_id, submission_id, encounter_id)
                  REFERENCES billing_link.submission (tenant_id, id, encounter_id) ON DELETE RESTRICT,
                CONSTRAINT fk_reconciliation_item_visit_link FOREIGN KEY (tenant_id, visit_link_id, encounter_id)
                  REFERENCES billing_link.visit_link (tenant_id, id, encounter_id) ON DELETE RESTRICT,
                CONSTRAINT ck_reconciliation_item_seq CHECK (seq >= 1),
                CONSTRAINT ck_reconciliation_item_kind CHECK (kind IN ('match','mismatch','zero_only','receipt_only')),
                -- ZERO の側：レセコンにだけある行だけが ZERO の受付を持たない。受付があれば患者もある。
                CONSTRAINT ck_reconciliation_item_zero_side CHECK ((kind = 'receipt_only') = (encounter_id IS NULL)
                  AND (encounter_id IS NULL OR patient_id IS NOT NULL)
                  AND (submission_id IS NULL OR encounter_id IS NOT NULL)
                  AND (visit_link_id IS NULL OR encounter_id IS NOT NULL)),
                -- レセコンの側：ZERO にだけある行だけがレセコンの受付の識別子を持たない（結び付けの識別子か、一覧の識別子）。
                CONSTRAINT ck_reconciliation_item_receipt_side CHECK ((kind = 'zero_only') = (external_visit_ref IS NULL)
                  AND (external_visit_ref IS NULL OR external_visit_ref ~ '^[0-9A-Za-z_-]{1,40}$')),
                -- 一覧で見たレセコンの受付の中身：患者番号と診療科はそろって持つ。レセコンにだけある行は必ず持ち、ZERO にだけある行は持たない。
                CONSTRAINT ck_reconciliation_item_receipt_facts CHECK ((receipt_patient_number IS NULL) = (receipt_department_code IS NULL)
                  AND (kind <> 'receipt_only' OR receipt_patient_number IS NOT NULL)
                  AND (kind <> 'zero_only' OR (receipt_patient_number IS NULL AND receipt_physician_code IS NULL AND receipt_visit_time IS NULL))
                  AND (receipt_patient_number IS NOT NULL OR (receipt_physician_code IS NULL AND receipt_visit_time IS NULL))
                  AND (receipt_patient_number IS NULL OR receipt_patient_number ~ '^[0-9A-Za-z]{1,20}$')
                  AND (receipt_department_code IS NULL OR receipt_department_code ~ '^[0-9A-Za-z]{1,10}$')
                  AND (receipt_physician_code IS NULL OR receipt_physician_code ~ '^[0-9A-Za-z]{1,20}$')),
                CONSTRAINT ck_reconciliation_item_zero_state CHECK ((zero_visit_state IS NULL OR kind <> 'receipt_only')
                  AND (zero_visit_state IS NULL OR zero_visit_state IN ('none','sending','accepted','accepted_with_warning','partial','rejected','auth_failure',
                       'other_terminal_in_use','not_delivered','unknown','found','found_different','not_found','linked'))
                  AND (NOT zero_encounter_cancelled OR kind <> 'receipt_only')),
                -- 食い違いの行だけが理由を持つ（1つ以上）。理由は決まった符号だけ。
                CONSTRAINT ck_reconciliation_item_reasons CHECK ((kind = 'mismatch') = (cardinality(reasons) > 0)
                  AND array_position(reasons, NULL) IS NULL
                  AND reasons <@ ARRAY['patient_number','department','physician','visit_time','receipt_visit_missing','zero_encounter_cancelled',
                       'medical_data_missing','medical_data_extra','medical_data_left','medical_data_unsettled','medical_data_fixed_at_receipt',
                       'medical_data_deletion_not_done']::text[]),
                CONSTRAINT ck_reconciliation_item_signs CHECK ((NOT owner_split_sign OR kind = 'receipt_only')
                  AND (NOT encounter_already_linked_unknown OR encounter_id IS NOT NULL)
                  AND (related_encounter_id IS NULL OR kind = 'receipt_only'))
            );
            CREATE INDEX ix_reconciliation_item_encounter ON billing_link.reconciliation_item (tenant_id, encounter_id);
            """);
        migrationBuilder.EnableTenantIsolation("billing_link", "reconciliation_run");
        migrationBuilder.EnableTenantIsolation("billing_link", "reconciliation_item");
        migrationBuilder.Sql("""
            GRANT SELECT, INSERT ON billing_link.reconciliation_run TO zero_app;
            GRANT SELECT, INSERT ON billing_link.reconciliation_item TO zero_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS billing_link.reconciliation_item;
            DROP TABLE IF EXISTS billing_link.reconciliation_run;
            """);
    }
}
