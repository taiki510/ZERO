using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.BillingLink.Migrations;

/// <summary>
/// 検査と栄養指導を中途データに入れる（M3-14、#543。docs/specs/billing-medical-data.md 12.4、ADR-0058）。
/// <list type="bullet">
/// <item><c>submission</c> に検査・栄養指導の件数の2列。NULL は「この節より前に送った中途データ」で、新しい中途データの行の必須は DB の CHECK にせず、
/// アプリが null にできない型で必ず入れる（NOT VALID の CHECK <c>ck_submission_new_visit_registration_required</c> にも足さない。書き出しが止まるため。12.4）。
/// 2列は NULL か非NULL かをそろえる。<c>ck_submission_medical_data_items</c> は検査か栄養指導だけの中途データを許す形に置き換える（COALESCE で NULL の素通りを作らない）。</item>
/// <item>送った検査の明細 <c>submission_lab_item</c>・栄養指導の明細 <c>submission_nutrition_item</c>（確定版・保存期間あり・追記だけ。zero_app は SELECT・INSERT）。
/// 栄養指導の明細は記録の中身（4欄）と算定の項目の列を持たない（ADR-0058 の決定3）。元の指示・記録はスキーマをまたぐので外部キーを張らない。</item>
/// <item><c>manual_resolution</c> に「レセコンで直した」の時点の検査・栄養指導の版の写し（NULL は「この節より前の記録」）。</item>
/// </list>
/// CHECK の右の項は NULL にならない形で書く（lessons の「DBの CHECK は OR の片方が NULL で素通りする」）。
/// </summary>
[DbContext(typeof(BillingLinkDbContext))]
[Migration("20261220090000_MedicalDataLabNutrition")]
public sealed class MedicalDataLabNutrition : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.Sql("""
            ALTER TABLE billing_link.submission ADD COLUMN lab_item_count integer NULL;
            ALTER TABLE billing_link.submission ADD COLUMN nutrition_item_count integer NULL;
            ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_lab_item_count
              CHECK ((kind = 'medical_data' OR lab_item_count IS NULL) AND (lab_item_count IS NULL OR lab_item_count >= 0));
            ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_nutrition_item_count
              CHECK ((kind = 'medical_data' OR nutrition_item_count IS NULL) AND (nutrition_item_count IS NULL OR nutrition_item_count >= 0));
            ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_lab_nutrition_counts_together
              CHECK ((lab_item_count IS NULL) = (nutrition_item_count IS NULL));
            ALTER TABLE billing_link.submission DROP CONSTRAINT ck_submission_medical_data_items;
            ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_medical_data_items
              CHECK (kind <> 'medical_data' OR (drug_item_count IS NOT NULL AND disease_item_count IS NOT NULL
                     AND drug_item_count + disease_item_count + COALESCE(lab_item_count, 0) + COALESCE(nutrition_item_count, 0) >= 1));

            CREATE TABLE billing_link.submission_lab_item (
                tenant_id uuid NOT NULL,
                submission_id uuid NOT NULL,
                submission_kind text NOT NULL,
                item_no smallint NOT NULL,
                lab_order_id uuid NOT NULL,
                lab_order_version_id uuid NOT NULL,
                order_item_no smallint NOT NULL,
                send_trigger text NOT NULL,
                test_code text NOT NULL,
                test_claim_code text NOT NULL,
                test_name text NOT NULL,
                destination text NOT NULL,
                CONSTRAINT pk_submission_lab_item PRIMARY KEY (tenant_id, submission_id, item_no),
                CONSTRAINT fk_submission_lab_item_submission FOREIGN KEY (tenant_id, submission_id, submission_kind)
                  REFERENCES billing_link.submission (tenant_id, id, kind) ON DELETE RESTRICT,
                CONSTRAINT ux_submission_lab_item_version_line UNIQUE (tenant_id, submission_id, lab_order_version_id, order_item_no),
                CONSTRAINT ck_submission_lab_item_kind CHECK (submission_kind = 'medical_data'),
                CONSTRAINT ck_submission_lab_item_no CHECK (item_no BETWEEN 1 AND 200),
                CONSTRAINT ck_submission_lab_item_order_item_no CHECK (order_item_no BETWEEN 1 AND 50),
                CONSTRAINT ck_submission_lab_item_send_trigger CHECK (send_trigger = 'same_day_order'),
                CONSTRAINT ck_submission_lab_item_test_code CHECK (test_code ~ '^ZL[0-9]{4}$'),
                CONSTRAINT ck_submission_lab_item_claim_code CHECK (test_claim_code ~ '^[0-9]{9}$'),
                CONSTRAINT ck_submission_lab_item_name CHECK (char_length(test_name) BETWEEN 1 AND 100),
                CONSTRAINT ck_submission_lab_item_destination CHECK (destination IN ('outside','inside'))
            );

            CREATE TABLE billing_link.submission_nutrition_item (
                tenant_id uuid NOT NULL,
                submission_id uuid NOT NULL,
                submission_kind text NOT NULL,
                item_no smallint NOT NULL,
                record_id uuid NOT NULL,
                record_version_id uuid NOT NULL,
                record_version_number integer NOT NULL,
                guided_at timestamptz NOT NULL,
                guidance_minutes smallint NOT NULL,
                guidance_form text NOT NULL,
                nutrition_request_id uuid NULL,
                recorded_by uuid NOT NULL,
                CONSTRAINT pk_submission_nutrition_item PRIMARY KEY (tenant_id, submission_id, item_no),
                CONSTRAINT fk_submission_nutrition_item_submission FOREIGN KEY (tenant_id, submission_id, submission_kind)
                  REFERENCES billing_link.submission (tenant_id, id, kind) ON DELETE RESTRICT,
                CONSTRAINT ux_submission_nutrition_item_record UNIQUE (tenant_id, submission_id, record_id),
                CONSTRAINT ck_submission_nutrition_item_kind CHECK (submission_kind = 'medical_data'),
                CONSTRAINT ck_submission_nutrition_item_no CHECK (item_no BETWEEN 1 AND 20),
                CONSTRAINT ck_submission_nutrition_item_version_number CHECK (record_version_number >= 1),
                CONSTRAINT ck_submission_nutrition_item_minutes CHECK (guidance_minutes BETWEEN 1 AND 600),
                CONSTRAINT ck_submission_nutrition_item_form CHECK (guidance_form IN ('individual','group'))
            );

            ALTER TABLE billing_link.manual_resolution ADD COLUMN lab_order_versions uuid[] NULL;
            ALTER TABLE billing_link.manual_resolution ADD COLUMN nutrition_record_versions uuid[] NULL;
            ALTER TABLE billing_link.manual_resolution ADD CONSTRAINT ck_manual_resolution_lab_nutrition_kind
              CHECK (kind = 'fixed_at_receipt' OR (lab_order_versions IS NULL AND nutrition_record_versions IS NULL));
            ALTER TABLE billing_link.manual_resolution ADD CONSTRAINT ck_manual_resolution_lab_order_versions
              CHECK (lab_order_versions IS NULL OR array_position(lab_order_versions, NULL) IS NULL);
            ALTER TABLE billing_link.manual_resolution ADD CONSTRAINT ck_manual_resolution_nutrition_record_versions
              CHECK (nutrition_record_versions IS NULL OR array_position(nutrition_record_versions, NULL) IS NULL);
            """);

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）と、実行用の利用者の権限（追記だけ）。
        migrationBuilder.EnableTenantIsolation("billing_link", "submission_lab_item");
        migrationBuilder.EnableTenantIsolation("billing_link", "submission_nutrition_item");
        migrationBuilder.Sql("""
            GRANT SELECT, INSERT ON billing_link.submission_lab_item TO zero_app;
            GRANT SELECT, INSERT ON billing_link.submission_nutrition_item TO zero_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS billing_link.submission_nutrition_item;
            DROP TABLE IF EXISTS billing_link.submission_lab_item;
            ALTER TABLE billing_link.manual_resolution DROP COLUMN IF EXISTS nutrition_record_versions;
            ALTER TABLE billing_link.manual_resolution DROP COLUMN IF EXISTS lab_order_versions;
            ALTER TABLE billing_link.submission DROP CONSTRAINT IF EXISTS ck_submission_medical_data_items;
            ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_medical_data_items
              CHECK (kind <> 'medical_data' OR (drug_item_count IS NOT NULL AND disease_item_count IS NOT NULL AND drug_item_count + disease_item_count >= 1));
            ALTER TABLE billing_link.submission DROP COLUMN IF EXISTS nutrition_item_count;
            ALTER TABLE billing_link.submission DROP COLUMN IF EXISTS lab_item_count;
            """);
    }
}
