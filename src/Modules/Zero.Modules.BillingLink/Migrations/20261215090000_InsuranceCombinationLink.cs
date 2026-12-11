using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.BillingLink.Migrations;

/// <summary>
/// 保険の組合せ番号とレセコンの番号の対応（docs/specs/insurance.md 9節、#611、REQ-207 の4）。対応の記録（insurance_combination_link）、組の中身
/// （insurance_combination_member）、対応を外した記録（insurance_combination_link_removal）。どれも確定版・保存期間あり・追記だけ（zero_app は SELECT・INSERT）。
/// 付け替えは、前の対応を指す行（replaces_link_id）を足して表す（前の行は変えない）。1つの対応を付け替えるのは1回だけ（UNIQUE (tenant_id, replaces_link_id)）。
/// 表は SQL で足す（EF のモデルには載せない。BL-4〜BL-6・#542 の移行と同じ）。外部キーはどれも ON DELETE RESTRICT。
/// Patients の件・版への外部キーは張らない（スキーマをまたがない。insurance.md 9.1節。書くときに IPatientInsuranceDirectory.CheckVersionsAsync で確かめる）。
/// </summary>
[DbContext(typeof(BillingLinkDbContext))]
[Migration("20261215090000_InsuranceCombinationLink")]
public sealed class InsuranceCombinationLink : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.Sql("""
            ALTER TABLE billing_link.patient_link ADD CONSTRAINT ux_patient_link_tenant_id_id_patient UNIQUE (tenant_id, id, patient_id);

            CREATE TABLE billing_link.insurance_combination_link (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                patient_link_id uuid NOT NULL,
                combination_number text NOT NULL,
                verification text NOT NULL,
                replaces_link_id uuid NULL,
                recorded_at timestamp with time zone NOT NULL DEFAULT now(),
                recorded_by uuid NOT NULL,
                CONSTRAINT pk_insurance_combination_link PRIMARY KEY (tenant_id, id),
                CONSTRAINT ux_insurance_combination_link_patient UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ux_insurance_combination_link_number UNIQUE (tenant_id, id, patient_id, combination_number),
                CONSTRAINT ux_insurance_combination_link_replaces UNIQUE (tenant_id, replaces_link_id),
                CONSTRAINT fk_insurance_combination_link_patient_link FOREIGN KEY (tenant_id, patient_link_id, patient_id)
                  REFERENCES billing_link.patient_link (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_insurance_combination_link_replaces FOREIGN KEY (tenant_id, replaces_link_id, patient_id, combination_number)
                  REFERENCES billing_link.insurance_combination_link (tenant_id, id, patient_id, combination_number) ON DELETE RESTRICT,
                CONSTRAINT ck_insurance_combination_link_number CHECK (combination_number ~ '^[0-9]{4}$'),
                CONSTRAINT ck_insurance_combination_link_verification CHECK (verification IN ('not_verified','matched')),
                CONSTRAINT ck_insurance_combination_link_not_self CHECK (replaces_link_id IS NULL OR replaces_link_id <> id)
            );
            CREATE INDEX ix_insurance_combination_link_patient ON billing_link.insurance_combination_link (tenant_id, patient_id);

            CREATE TABLE billing_link.insurance_combination_member (
                tenant_id uuid NOT NULL,
                link_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                position smallint NOT NULL,
                insurance_id uuid NOT NULL,
                insurance_version_id uuid NOT NULL,
                CONSTRAINT pk_insurance_combination_member PRIMARY KEY (tenant_id, link_id, position),
                CONSTRAINT ux_insurance_combination_member_insurance UNIQUE (tenant_id, link_id, insurance_id),
                CONSTRAINT fk_insurance_combination_member_link FOREIGN KEY (tenant_id, link_id, patient_id)
                  REFERENCES billing_link.insurance_combination_link (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT ck_insurance_combination_member_position CHECK (position BETWEEN 0 AND 4)
            );
            CREATE INDEX ix_insurance_combination_member_insurance ON billing_link.insurance_combination_member (tenant_id, insurance_id);

            CREATE TABLE billing_link.insurance_combination_link_removal (
                tenant_id uuid NOT NULL,
                link_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                reason text NOT NULL,
                removed_at timestamp with time zone NOT NULL DEFAULT now(),
                removed_by uuid NOT NULL,
                CONSTRAINT pk_insurance_combination_link_removal PRIMARY KEY (tenant_id, link_id),
                CONSTRAINT fk_insurance_combination_link_removal_link FOREIGN KEY (tenant_id, link_id, patient_id)
                  REFERENCES billing_link.insurance_combination_link (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT ck_insurance_combination_link_removal_reason CHECK (char_length(btrim(reason)) >= 1 AND char_length(reason) <= 200)
            );
            """);
        foreach (var table in new[] { "insurance_combination_link", "insurance_combination_member", "insurance_combination_link_removal" })
        {
            migrationBuilder.EnableTenantIsolation("billing_link", table);
        }

        migrationBuilder.Sql("""
            GRANT SELECT, INSERT ON billing_link.insurance_combination_link TO zero_app;
            GRANT SELECT, INSERT ON billing_link.insurance_combination_member TO zero_app;
            GRANT SELECT, INSERT ON billing_link.insurance_combination_link_removal TO zero_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS billing_link.insurance_combination_link_removal;
            DROP TABLE IF EXISTS billing_link.insurance_combination_member;
            DROP TABLE IF EXISTS billing_link.insurance_combination_link;
            ALTER TABLE billing_link.patient_link DROP CONSTRAINT IF EXISTS ux_patient_link_tenant_id_id_patient;
            """);
    }
}
