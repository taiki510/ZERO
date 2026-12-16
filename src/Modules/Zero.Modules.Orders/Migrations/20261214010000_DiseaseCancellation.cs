using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 病名の取消（docs/specs/diseases.md 15.3、ADR-0048、#470）。表は SQL で足す（EF のモデルには載せない。<see cref="OrdersDbContext"/>）。
/// 取消は病名ごとに1行の追記だけの表。版・中身・修飾語は書き換えない。所有者のトリガーは SECURITY INVOKER で、zero_app に EXECUTE を与えない
/// （既定の権限で PUBLIC から外してある）。勧告ロックの鍵は <see cref="OrdersModule.DiseaseLockPrefix"/>・<see cref="OrdersModule.DiseaseLockSeed"/> から組み、
/// アプリ（DiseaseStore.LockPatientDiseasesAsync）と同じ値にする。既存の行は書き換えない（新しい表と新しいトリガーだけ）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261214010000_DiseaseCancellation")]
public sealed class DiseaseCancellation : Migration
{
    /// <summary>空白とみなす文字（全角の空白を含む。処方の取消・記録の訂正の CHECK と同じ。record-corrections.md 5.2）。</summary>
    private const string Blank = @"E' \t\n\r\f\x0B　'";

    /// <summary>患者ごとの病名の勧告ロック（アプリと同じ式。6.0・15.3）。</summary>
    private static readonly string Lock =
        $"PERFORM pg_advisory_xact_lock(hashtextextended('{OrdersModule.DiseaseLockPrefix}' || NEW.tenant_id::text || ':' || NEW.patient_id::text, {OrdersModule.DiseaseLockSeed}));";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        // ---- 取消（15.3）：病名ごとに1行、追記だけ。病名の患者と同じ患者、同じ病名の版を指す ----
        migrationBuilder.Sql($"""
            CREATE TABLE orders.disease_cancellation (
                tenant_id uuid NOT NULL,
                disease_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                cancelled_version_id uuid NOT NULL,
                cancelled_version_number integer NOT NULL,
                encounter_id uuid NOT NULL,
                cause text NOT NULL,
                reason text NOT NULL,
                cancelled_by uuid NOT NULL,
                cancelled_at timestamptz NOT NULL DEFAULT now(),
                cancel_request_id uuid NOT NULL,
                CONSTRAINT pk_disease_cancellation PRIMARY KEY (tenant_id, disease_id),
                CONSTRAINT ak_disease_cancellation_request UNIQUE (tenant_id, cancelled_by, cancel_request_id),
                CONSTRAINT ck_disease_cancellation_cause CHECK (cause IN ('mixup', 'other')),
                CONSTRAINT ck_disease_cancellation_reason CHECK (length(btrim(reason, {Blank})) >= 1 AND char_length(reason) <= 500),
                CONSTRAINT fk_disease_cancellation_disease FOREIGN KEY (tenant_id, disease_id, patient_id)
                    REFERENCES orders.disease (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_disease_cancellation_version FOREIGN KEY (tenant_id, cancelled_version_id, disease_id, cancelled_version_number)
                    REFERENCES orders.disease_version (tenant_id, id, disease_id, version_number) ON DELETE RESTRICT
            );
            CREATE INDEX ix_disease_cancellation_tenant_id_patient_id ON orders.disease_cancellation (tenant_id, patient_id);
            """);
        migrationBuilder.EnableTenantIsolation("orders", "disease_cancellation");
        migrationBuilder.Sql("GRANT SELECT, INSERT ON orders.disease_cancellation TO zero_app;");

        // ---- 所有者のトリガー（15.3）。患者ごとの病名の勧告ロックを取ってから読む。文言に行の値を入れない ----

        // 取消の後に版（転帰・変更・訂正）を足せない（REQ-406 の3）。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.disease_refuse_after_cancellation() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW.patient_id IS NULL OR NEW.disease_id IS NULL THEN
                    RETURN NEW; -- NOT NULL の制約に任せる
                END IF;
                {{Lock}}
                IF EXISTS (SELECT 1 FROM orders.disease_cancellation c WHERE c.tenant_id = NEW.tenant_id AND c.disease_id = NEW.disease_id) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.DiseaseCancellationGuardSqlState}}', MESSAGE = 'orders.disease_version：取消した病名に版は足せません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER disease_version_refuse_after_cancellation BEFORE INSERT ON orders.disease_version
            FOR EACH ROW EXECUTE FUNCTION orders.disease_refuse_after_cancellation();
            """);

        // 取消できるのは最新の版だけ（REQ-406 の4）。指す版が同じ病名の版でない・番号が合わないときは、複合の外部キーに任せる（拒む理由を外部キーの符号にする）。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.disease_cancellation_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                latest integer;
            BEGIN
                IF NEW.patient_id IS NULL OR NEW.disease_id IS NULL OR NEW.cancelled_version_id IS NULL OR NEW.cancelled_version_number IS NULL THEN
                    RETURN NEW; -- NOT NULL の制約に任せる
                END IF;
                {{Lock}}
                IF NOT EXISTS (SELECT 1 FROM orders.disease_version v
                               WHERE v.tenant_id = NEW.tenant_id AND v.id = NEW.cancelled_version_id AND v.disease_id = NEW.disease_id
                                 AND v.version_number = NEW.cancelled_version_number) THEN
                    RETURN NEW; -- 外部キーに任せる
                END IF;
                SELECT max(v.version_number) INTO latest FROM orders.disease_version v WHERE v.tenant_id = NEW.tenant_id AND v.disease_id = NEW.disease_id;
                IF NEW.cancelled_version_number IS DISTINCT FROM latest THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.DiseaseCancellationGuardSqlState}}', MESSAGE = 'orders.disease_cancellation：取消できるのは最新の版だけです';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER disease_cancellation_guard BEFORE INSERT ON orders.disease_cancellation
            FOR EACH ROW EXECUTE FUNCTION orders.disease_cancellation_guard();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS disease_version_refuse_after_cancellation ON orders.disease_version;
            DROP TABLE IF EXISTS orders.disease_cancellation;
            DROP FUNCTION IF EXISTS orders.disease_cancellation_guard();
            DROP FUNCTION IF EXISTS orders.disease_refuse_after_cancellation();
            """);
    }
}
