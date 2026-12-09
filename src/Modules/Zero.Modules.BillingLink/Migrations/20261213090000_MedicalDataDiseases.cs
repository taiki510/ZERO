using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.BillingLink.Migrations;

/// <summary>
/// 病名を中途データに入れる（BL-4b、#467。docs/specs/billing-medical-data.md 4.3 の <c>submission_disease_item</c>、diseases.md 4.3・12節）。
/// 送った病名の1行は、その受付で確定した病名の版（<c>IEncounterDiseasesForBilling.ListAsync</c>）の値の写し。確定版・保存期間あり・追記だけ（zero_app は SELECT・INSERT）。
/// 主病の列は SQL の予約語 primary を避けて <c>is_primary</c>（orders.disease_content と同じ名前）。病名の ID・版の ID はスキーマをまたぐので外部キーを張らない（処方の明細と同じ）。
/// CHECK の右の項は NULL にならない形で書く（lessons の「DBの CHECK は OR の片方が NULL で素通りする」）。
/// </summary>
[DbContext(typeof(BillingLinkDbContext))]
[Migration("20261213090000_MedicalDataDiseases")]
public sealed class MedicalDataDiseases : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.Sql("""
            CREATE TABLE billing_link.submission_disease_item (
                tenant_id uuid NOT NULL,
                submission_id uuid NOT NULL,
                submission_kind text NOT NULL,
                item_no smallint NOT NULL,
                disease_id uuid NOT NULL,
                disease_version_id uuid NOT NULL,
                disease_claim_code text NOT NULL,
                disease_name text NULL,
                modifier_codes text[] NOT NULL DEFAULT '{}',
                started_on date NOT NULL,
                suspected boolean NOT NULL,
                is_primary boolean NOT NULL,
                outcome text NOT NULL,
                outcome_on date NULL,
                CONSTRAINT pk_submission_disease_item PRIMARY KEY (tenant_id, submission_id, item_no),
                CONSTRAINT fk_submission_disease_item_submission FOREIGN KEY (tenant_id, submission_id, submission_kind)
                  REFERENCES billing_link.submission (tenant_id, id, kind) ON DELETE RESTRICT,
                CONSTRAINT ck_submission_disease_item_kind CHECK (submission_kind = 'medical_data'),
                CONSTRAINT ck_submission_disease_item_no CHECK (item_no BETWEEN 1 AND 50),
                CONSTRAINT ck_submission_disease_item_claim_code CHECK (disease_claim_code ~ '^[0-9]{7}$'),
                CONSTRAINT ck_submission_disease_item_name CHECK (disease_name IS NULL OR char_length(disease_name) BETWEEN 1 AND 200),
                CONSTRAINT ck_submission_disease_item_modifiers
                  CHECK (array_position(modifier_codes, NULL) IS NULL
                         AND coalesce(array_ndims(modifier_codes), 1) = 1
                         AND cardinality(modifier_codes) <= 20
                         AND array_to_string(modifier_codes, ',') ~ '^([0-9]{4}(,[0-9]{4})*)?$'),
                CONSTRAINT ck_submission_disease_item_outcome CHECK (outcome IN ('none','cured','died','discontinued','transferred')),
                CONSTRAINT ck_submission_disease_item_outcome_on CHECK ((outcome = 'none') = (outcome_on IS NULL)),
                CONSTRAINT ck_submission_disease_item_outcome_after_start CHECK (outcome_on IS NULL OR outcome_on >= started_on)
            );
            """);

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）と、実行用の利用者の権限（追記だけ）。
        migrationBuilder.EnableTenantIsolation("billing_link", "submission_disease_item");
        migrationBuilder.Sql("GRANT SELECT, INSERT ON billing_link.submission_disease_item TO zero_app;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("DROP TABLE IF EXISTS billing_link.submission_disease_item;");
    }
}
