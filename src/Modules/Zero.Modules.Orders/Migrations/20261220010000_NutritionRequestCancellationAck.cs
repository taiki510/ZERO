using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 受け付けた後に取消した栄養指導の依頼の、管理栄養士の取消の確かめ（#538、docs/specs/nutrition-records.md 3.6・5.5、ADR-0053 の決定5）。
/// 確かめは依頼ごとに1つ（どの管理栄養士が確かめても一覧から外れる）。取消・受け付けの両方の行への複合の外部キーで「受け付けてから取消した依頼だけ」を守る
/// （参照先の一意 (tenant_id, nutrition_request_id, patient_id) を取消・受け付けの表に足す）。追記だけ。
/// #534（20261216〜20261218）・#539（20261219010000_NextVisitGuides）の移行より後に当たるよう、時刻をその後に置く。表は SQL で作る（EF のモデルには載せない）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261220010000_NutritionRequestCancellationAck")]
public sealed class NutritionRequestCancellationAck : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.Sql("""
            ALTER TABLE orders.nutrition_request_cancellation
              ADD CONSTRAINT ak_nutrition_request_cancellation_patient UNIQUE (tenant_id, nutrition_request_id, patient_id);
            ALTER TABLE orders.nutrition_request_acceptance
              ADD CONSTRAINT ak_nutrition_request_acceptance_patient UNIQUE (tenant_id, nutrition_request_id, patient_id);

            CREATE TABLE orders.nutrition_request_cancellation_ack (
                tenant_id uuid NOT NULL,
                nutrition_request_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                acked_by uuid NOT NULL,
                acked_at timestamptz NOT NULL DEFAULT now(),
                ack_request_id uuid NOT NULL,
                CONSTRAINT pk_nutrition_request_cancellation_ack PRIMARY KEY (tenant_id, nutrition_request_id),
                CONSTRAINT ak_nutrition_request_cancellation_ack_request UNIQUE (tenant_id, acked_by, ack_request_id),
                CONSTRAINT fk_nutrition_request_cancellation_ack_cancellation FOREIGN KEY (tenant_id, nutrition_request_id, patient_id)
                    REFERENCES orders.nutrition_request_cancellation (tenant_id, nutrition_request_id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_nutrition_request_cancellation_ack_acceptance FOREIGN KEY (tenant_id, nutrition_request_id, patient_id)
                    REFERENCES orders.nutrition_request_acceptance (tenant_id, nutrition_request_id, patient_id) ON DELETE RESTRICT
            );
            """);

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）と、実行用の利用者の権限（追記だけ。5.1節の表）。
        migrationBuilder.EnableTenantIsolation("orders", "nutrition_request_cancellation_ack");
        migrationBuilder.Sql("GRANT SELECT, INSERT ON orders.nutrition_request_cancellation_ack TO zero_app;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS orders.nutrition_request_cancellation_ack;
            ALTER TABLE orders.nutrition_request_acceptance DROP CONSTRAINT IF EXISTS ak_nutrition_request_acceptance_patient;
            ALTER TABLE orders.nutrition_request_cancellation DROP CONSTRAINT IF EXISTS ak_nutrition_request_cancellation_patient;
            """);
    }
}
