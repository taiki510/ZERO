using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.BillingLink.Migrations;

/// <summary>
/// 会計の結果と「会計済み」（docs/specs/billing-link-m3.md 14.5、#542、REQ-510・REQ-502 の3）。照会（settlement_inquiry）、見つけた伝票（settlement_invoice）、
/// 会計済みの記録（settlement_confirmation）、会計済みに使った伝票（settlement_confirmed_invoice）。どれも確定版・保存期間あり・追記だけ（zero_app は SELECT・INSERT）。
/// 表は SQL で足す（EF のモデルには載せない。BL-4・BL-5・BL-6 の移行と同じ）。CHECK は NULL になれる列が NULL でも素通りしない形で書く（4節の冒頭の決まり）。
/// 外部キーはどれも ON DELETE RESTRICT（会計済みの根拠の行を連鎖で消さない。PR #570 の security の推奨3）。
/// </summary>
[DbContext(typeof(BillingLinkDbContext))]
[Migration("20261214090000_Settlement")]
public sealed class Settlement : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.Sql("""
            ALTER TABLE billing_link.visit_link ADD CONSTRAINT ux_visit_link_tenant_id_encounter_patient UNIQUE (tenant_id, id, encounter_id, patient_id);

            CREATE TABLE billing_link.settlement_inquiry (
                id uuid NOT NULL,
                seq bigint GENERATED ALWAYS AS IDENTITY,
                tenant_id uuid NOT NULL,
                encounter_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                visit_link_id uuid NOT NULL,
                external_patient_number text NOT NULL,
                service_date date NOT NULL,
                receipt_department_code text NOT NULL,
                outcome text NOT NULL,
                cause text NULL,
                candidate_count integer NULL,
                inquired_at timestamp with time zone NOT NULL DEFAULT now(),
                inquired_by uuid NOT NULL,
                CONSTRAINT pk_settlement_inquiry PRIMARY KEY (tenant_id, id),
                CONSTRAINT ux_settlement_inquiry_encounter_patient UNIQUE (tenant_id, id, encounter_id, patient_id),
                CONSTRAINT fk_settlement_inquiry_visit_link FOREIGN KEY (tenant_id, visit_link_id, encounter_id, patient_id)
                  REFERENCES billing_link.visit_link (tenant_id, id, encounter_id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT ck_settlement_inquiry_patient_number CHECK (external_patient_number ~ '^[0-9A-Za-z]{1,20}$'),
                CONSTRAINT ck_settlement_inquiry_department CHECK (receipt_department_code ~ '^[0-9A-Za-z]{1,10}$'),
                CONSTRAINT ck_settlement_inquiry_outcome CHECK (outcome IN ('found','not_found','ambiguous','patient_mismatch','unavailable')),
                CONSTRAINT ck_settlement_inquiry_cause CHECK (
                  (outcome IN ('found','not_found') AND cause IS NULL AND candidate_count IS NULL)
                  OR (outcome = 'patient_mismatch' AND candidate_count IS NULL AND cause IS NOT NULL
                      AND cause IN ('patient_not_found','patient_number_differs','identity_differs','identity_not_comparable'))
                  OR (outcome = 'unavailable' AND candidate_count IS NULL AND cause IS NOT NULL
                      AND cause IN ('timeout','transport','adapter_fault','malformed_response','not_delivered','auth_failure',
                                    'income_list_truncated','visit_list_unavailable'))
                  OR (outcome = 'ambiguous' AND cause IS NOT NULL AND (
                         (cause IN ('multiple_invoice_groups','multiple_zero_encounters') AND candidate_count IS NOT NULL AND candidate_count >= 2)
                      OR (cause = 'receipt_visits_not_one' AND candidate_count IS NOT NULL AND candidate_count >= 0 AND candidate_count <> 1)
                      OR (cause = 'invoice_settled_elsewhere' AND candidate_count IS NULL)))
                )
            );
            CREATE INDEX ix_settlement_inquiry_encounter ON billing_link.settlement_inquiry (tenant_id, encounter_id, seq);

            CREATE TABLE billing_link.settlement_invoice (
                tenant_id uuid NOT NULL,
                inquiry_id uuid NOT NULL,
                seq integer NOT NULL,
                invoice_number text NOT NULL,
                group_invoice_number text NULL,
                billed_amount bigint NULL,
                paid_amount bigint NULL,
                unpaid_amount bigint NULL,
                CONSTRAINT pk_settlement_invoice PRIMARY KEY (tenant_id, inquiry_id, seq),
                CONSTRAINT ux_settlement_invoice_number UNIQUE (tenant_id, inquiry_id, invoice_number),
                CONSTRAINT fk_settlement_invoice_inquiry FOREIGN KEY (tenant_id, inquiry_id)
                  REFERENCES billing_link.settlement_inquiry (tenant_id, id) ON DELETE RESTRICT,
                CONSTRAINT ck_settlement_invoice_seq CHECK (seq >= 1),
                CONSTRAINT ck_settlement_invoice_number CHECK (invoice_number ~ '^[0-9A-Za-z_-]{1,20}$'),
                CONSTRAINT ck_settlement_invoice_group CHECK (group_invoice_number IS NULL OR group_invoice_number ~ '^[0-9A-Za-z_-]{1,20}$'),
                CONSTRAINT ck_settlement_invoice_billed CHECK (billed_amount IS NULL OR billed_amount >= 0),
                CONSTRAINT ck_settlement_invoice_paid CHECK (paid_amount IS NULL OR paid_amount >= 0)
            );

            CREATE TABLE billing_link.settlement_confirmation (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                encounter_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                inquiry_id uuid NOT NULL,
                mode text NOT NULL,
                idempotency_key uuid NULL,
                confirmed_at timestamp with time zone NOT NULL DEFAULT now(),
                confirmed_by uuid NOT NULL,
                CONSTRAINT pk_settlement_confirmation PRIMARY KEY (tenant_id, id),
                CONSTRAINT ux_settlement_confirmation_encounter UNIQUE (tenant_id, encounter_id),
                CONSTRAINT fk_settlement_confirmation_inquiry FOREIGN KEY (tenant_id, inquiry_id, encounter_id, patient_id)
                  REFERENCES billing_link.settlement_inquiry (tenant_id, id, encounter_id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT ck_settlement_confirmation_mode CHECK (mode IN ('manual','automatic')),
                CONSTRAINT ck_settlement_confirmation_key CHECK ((mode = 'manual') = (idempotency_key IS NOT NULL))
            );
            CREATE UNIQUE INDEX ux_settlement_confirmation_idempotency_key ON billing_link.settlement_confirmation (tenant_id, idempotency_key)
              WHERE idempotency_key IS NOT NULL;

            CREATE TABLE billing_link.settlement_confirmed_invoice (
                tenant_id uuid NOT NULL,
                confirmation_id uuid NOT NULL,
                invoice_number text NOT NULL,
                CONSTRAINT pk_settlement_confirmed_invoice PRIMARY KEY (tenant_id, confirmation_id, invoice_number),
                CONSTRAINT ux_settlement_confirmed_invoice_number UNIQUE (tenant_id, invoice_number),
                CONSTRAINT fk_settlement_confirmed_invoice_confirmation FOREIGN KEY (tenant_id, confirmation_id)
                  REFERENCES billing_link.settlement_confirmation (tenant_id, id) ON DELETE RESTRICT,
                CONSTRAINT ck_settlement_confirmed_invoice_number CHECK (invoice_number ~ '^[0-9A-Za-z_-]{1,20}$')
            );
            """);
        foreach (var table in new[] { "settlement_inquiry", "settlement_invoice", "settlement_confirmation", "settlement_confirmed_invoice" })
        {
            migrationBuilder.EnableTenantIsolation("billing_link", table);
        }

        migrationBuilder.Sql("""
            GRANT SELECT, INSERT ON billing_link.settlement_inquiry TO zero_app;
            GRANT SELECT, INSERT ON billing_link.settlement_invoice TO zero_app;
            GRANT SELECT, INSERT ON billing_link.settlement_confirmation TO zero_app;
            GRANT SELECT, INSERT ON billing_link.settlement_confirmed_invoice TO zero_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS billing_link.settlement_confirmed_invoice;
            DROP TABLE IF EXISTS billing_link.settlement_confirmation;
            DROP TABLE IF EXISTS billing_link.settlement_invoice;
            DROP TABLE IF EXISTS billing_link.settlement_inquiry;
            ALTER TABLE billing_link.visit_link DROP CONSTRAINT IF EXISTS ux_visit_link_tenant_id_encounter_patient;
            """);
    }
}
