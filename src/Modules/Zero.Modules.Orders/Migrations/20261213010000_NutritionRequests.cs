using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 栄養指導の依頼・下書き・確定した版・取消・受け付けの表（docs/specs/lab-orders-and-nutrition-requests.md 5.5節、#537、ADR-0042）。
/// 表は SQL で作る（EF のモデルには載せない。<see cref="OrdersDbContext"/>）。中身は自由記述の3つだけで、マスタを指す行がないので、
/// 記録（ADR-0024）と同じく下書きは文字の列を書き換え、確定のときに版へ写す。複合の外部キーの列は非NULL（MATCH SIMPLE で確かめが飛ぶ穴を塞ぐ）。
/// 訂正（版2）は作らない（3.5節）。版の表には処方と同じ supersedes_version_id・correction_reason の列と CHECK を置き、下書きは CHECK (version_number = 1) にする。
/// 依頼の作成の冪等キーは、検査の指示と同じ UNIQUE (tenant_id, author, create_request_id)（PR #573 の臨床安全の申し送り）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261213010000_NutritionRequests")]
public sealed class NutritionRequests : Migration
{
    /// <summary>医療機関で分ける表（この移行で足すすべての表）。</summary>
    private static readonly string[] IsolatedTables =
    [
        "nutrition_request", "nutrition_request_draft", "nutrition_request_version", "nutrition_request_cancellation", "nutrition_request_acceptance",
    ];

    /// <summary>追記だけの表（性格「確定版・保存期間あり」。OrdersModule.AppendOnlyTables と同じ表）。</summary>
    private static readonly string[] AppendOnlyTables =
        ["nutrition_request", "nutrition_request_version", "nutrition_request_cancellation", "nutrition_request_acceptance"];

    /// <summary>文字が空白だけでないことの式（記録の理由・検査の指示の取消の理由の CHECK と同じ空白の扱い。全角の空白を含む）。</summary>
    private const string Blank = "E' \\t\\r\\n　'";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.Sql($$"""
            CREATE TABLE orders.nutrition_request (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                encounter_id uuid NOT NULL,
                author uuid NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                create_request_id uuid NOT NULL,
                CONSTRAINT pk_nutrition_request PRIMARY KEY (id),
                CONSTRAINT ak_nutrition_request_tenant_id_id UNIQUE (tenant_id, id),
                CONSTRAINT ak_nutrition_request_tenant_id_id_patient_id UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ak_nutrition_request_author UNIQUE (tenant_id, id, patient_id, author),
                CONSTRAINT ak_nutrition_request_request UNIQUE (tenant_id, author, create_request_id)
            );
            CREATE INDEX ix_nutrition_request_tenant_id_encounter_id ON orders.nutrition_request (tenant_id, encounter_id);
            CREATE INDEX ix_nutrition_request_tenant_id_patient_id ON orders.nutrition_request (tenant_id, patient_id);

            CREATE TABLE orders.nutrition_request_version (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                nutrition_request_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                version_number integer NOT NULL,
                supersedes_version_id uuid,
                correction_reason text,
                purpose text NOT NULL,
                requested_guidance text NOT NULL,
                cautions text NOT NULL,
                author uuid NOT NULL,
                finalized_by uuid NOT NULL,
                finalized_at timestamptz NOT NULL DEFAULT now(),
                finalized_from_revision integer NOT NULL,
                finalize_request_id uuid NOT NULL,
                patient_demographics_version integer NOT NULL,
                CONSTRAINT pk_nutrition_request_version PRIMARY KEY (id),
                CONSTRAINT ak_nutrition_request_version_tenant_id_id UNIQUE (tenant_id, id),
                CONSTRAINT ak_nutrition_request_version_tenant_id_id_patient_id UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ak_nutrition_request_version_tenant_id_id_request UNIQUE (tenant_id, id, nutrition_request_id),
                CONSTRAINT ak_nutrition_request_version_for_cancellation UNIQUE (tenant_id, id, nutrition_request_id, version_number),
                CONSTRAINT ak_nutrition_request_version_number UNIQUE (tenant_id, nutrition_request_id, version_number),
                CONSTRAINT ak_nutrition_request_version_request UNIQUE (tenant_id, finalized_by, finalize_request_id),
                CONSTRAINT ck_nutrition_request_version_version_number CHECK (version_number >= 1),
                CONSTRAINT ck_nutrition_request_version_supersedes CHECK ((version_number = 1) = (supersedes_version_id IS NULL)),
                CONSTRAINT ck_nutrition_request_version_correction_reason CHECK (
                    (version_number = 1 AND correction_reason IS NULL)
                    OR (version_number > 1 AND correction_reason IS NOT NULL AND length(btrim(correction_reason)) BETWEEN 1 AND 500)),
                CONSTRAINT ck_nutrition_request_version_purpose CHECK (length(btrim(purpose, {{Blank}})) >= 1 AND char_length(purpose) <= 1000),
                CONSTRAINT ck_nutrition_request_version_requested_guidance CHECK (char_length(requested_guidance) <= 1000),
                CONSTRAINT ck_nutrition_request_version_cautions CHECK (char_length(cautions) <= 1000),
                CONSTRAINT ck_nutrition_request_version_finalized_by_author CHECK (finalized_by = author),
                CONSTRAINT ck_nutrition_request_version_finalized_from_revision CHECK (finalized_from_revision >= 1),
                CONSTRAINT fk_nutrition_request_version_request FOREIGN KEY (tenant_id, nutrition_request_id, patient_id, author)
                    REFERENCES orders.nutrition_request (tenant_id, id, patient_id, author) ON DELETE RESTRICT,
                CONSTRAINT fk_nutrition_request_version_supersedes FOREIGN KEY (tenant_id, supersedes_version_id, nutrition_request_id)
                    REFERENCES orders.nutrition_request_version (tenant_id, id, nutrition_request_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_nutrition_request_version_tenant_id_patient_id ON orders.nutrition_request_version (tenant_id, patient_id);

            CREATE TABLE orders.nutrition_request_draft (
                tenant_id uuid NOT NULL,
                nutrition_request_id uuid NOT NULL,
                version_number integer NOT NULL,
                patient_id uuid NOT NULL,
                author uuid NOT NULL,
                purpose text NOT NULL,
                requested_guidance text NOT NULL,
                cautions text NOT NULL,
                revision integer NOT NULL,
                last_drafted_at timestamptz NOT NULL,
                finalized_version_id uuid,
                discarded_at timestamptz,
                discarded_by uuid,
                CONSTRAINT pk_nutrition_request_draft PRIMARY KEY (tenant_id, nutrition_request_id, version_number),
                CONSTRAINT ck_nutrition_request_draft_version_number CHECK (version_number = 1),
                CONSTRAINT ck_nutrition_request_draft_revision CHECK (revision >= 1),
                CONSTRAINT ck_nutrition_request_draft_purpose CHECK (char_length(purpose) <= 1000),
                CONSTRAINT ck_nutrition_request_draft_requested_guidance CHECK (char_length(requested_guidance) <= 1000),
                CONSTRAINT ck_nutrition_request_draft_cautions CHECK (char_length(cautions) <= 1000),
                CONSTRAINT ck_nutrition_request_draft_discarded CHECK ((discarded_at IS NULL) = (discarded_by IS NULL)),
                CONSTRAINT ck_nutrition_request_draft_finalized_or_discarded CHECK (finalized_version_id IS NULL OR discarded_at IS NULL),
                CONSTRAINT fk_nutrition_request_draft_request FOREIGN KEY (tenant_id, nutrition_request_id, patient_id, author)
                    REFERENCES orders.nutrition_request (tenant_id, id, patient_id, author) ON DELETE RESTRICT,
                CONSTRAINT fk_nutrition_request_draft_finalized_version FOREIGN KEY (tenant_id, finalized_version_id, nutrition_request_id)
                    REFERENCES orders.nutrition_request_version (tenant_id, id, nutrition_request_id) ON DELETE RESTRICT
            );

            CREATE TABLE orders.nutrition_request_cancellation (
                tenant_id uuid NOT NULL,
                nutrition_request_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                author uuid NOT NULL,
                cancelled_version_id uuid NOT NULL,
                cancelled_version_number integer NOT NULL,
                cause text NOT NULL,
                reason text NOT NULL,
                cancelled_by uuid NOT NULL,
                cancelled_at timestamptz NOT NULL DEFAULT now(),
                cancel_request_id uuid NOT NULL,
                CONSTRAINT pk_nutrition_request_cancellation PRIMARY KEY (tenant_id, nutrition_request_id),
                CONSTRAINT ak_nutrition_request_cancellation_request UNIQUE (tenant_id, cancelled_by, cancel_request_id),
                CONSTRAINT ck_nutrition_request_cancellation_cause CHECK (cause IN ('mixup','other')),
                CONSTRAINT ck_nutrition_request_cancellation_reason CHECK (length(btrim(reason, {{Blank}})) >= 1 AND char_length(reason) <= 500),
                CONSTRAINT ck_nutrition_request_cancellation_cancelled_by_author CHECK (cancelled_by = author),
                CONSTRAINT fk_nutrition_request_cancellation_request FOREIGN KEY (tenant_id, nutrition_request_id, patient_id, author)
                    REFERENCES orders.nutrition_request (tenant_id, id, patient_id, author) ON DELETE RESTRICT,
                CONSTRAINT fk_nutrition_request_cancellation_version FOREIGN KEY (tenant_id, cancelled_version_id, nutrition_request_id, cancelled_version_number)
                    REFERENCES orders.nutrition_request_version (tenant_id, id, nutrition_request_id, version_number) ON DELETE RESTRICT,
                CONSTRAINT fk_nutrition_request_cancellation_patient FOREIGN KEY (tenant_id, cancelled_version_id, patient_id)
                    REFERENCES orders.nutrition_request_version (tenant_id, id, patient_id) ON DELETE RESTRICT
            );

            CREATE TABLE orders.nutrition_request_acceptance (
                tenant_id uuid NOT NULL,
                nutrition_request_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                accepted_version_id uuid NOT NULL,
                accepted_by uuid NOT NULL,
                accepted_at timestamptz NOT NULL DEFAULT now(),
                accept_request_id uuid NOT NULL,
                CONSTRAINT pk_nutrition_request_acceptance PRIMARY KEY (tenant_id, nutrition_request_id),
                CONSTRAINT ak_nutrition_request_acceptance_request UNIQUE (tenant_id, accepted_by, accept_request_id),
                CONSTRAINT fk_nutrition_request_acceptance_request FOREIGN KEY (tenant_id, nutrition_request_id, patient_id)
                    REFERENCES orders.nutrition_request (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_nutrition_request_acceptance_patient FOREIGN KEY (tenant_id, accepted_version_id, patient_id)
                    REFERENCES orders.nutrition_request_version (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_nutrition_request_acceptance_version FOREIGN KEY (tenant_id, accepted_version_id, nutrition_request_id)
                    REFERENCES orders.nutrition_request_version (tenant_id, id, nutrition_request_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_nutrition_request_acceptance_tenant_id_accepted_at ON orders.nutrition_request_acceptance (tenant_id, accepted_at);
            """);

        // 下書きが誰の（どの医療機関・どの依頼・どの版・どの患者・どの書き手の）ものかを決める列は書き換えさせない（5.5節。処方・検査の指示の下書きと同じ形）。
        // 確定・破棄の印は NULL から値へ一度だけ。確定・破棄した下書きの文字（と revision・最後の保存の時刻）は変えさせない（中身を下書きの行に持つため、
        // 検査の指示の「中身の外部キー」の代わりにここで守る）。文言に行の値を入れない。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.nutrition_request_draft_keep_identity() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.nutrition_request_id IS DISTINCT FROM OLD.nutrition_request_id
                   OR NEW.version_number IS DISTINCT FROM OLD.version_number
                   OR NEW.patient_id IS DISTINCT FROM OLD.patient_id
                   OR NEW.author IS DISTINCT FROM OLD.author THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.GuardTriggerSqlState}}', MESSAGE = 'orders.nutrition_request_draft の tenant_id・nutrition_request_id・version_number・patient_id・author は書き換えられません';
                END IF;
                IF (OLD.finalized_version_id IS NOT NULL AND NEW.finalized_version_id IS DISTINCT FROM OLD.finalized_version_id)
                   OR (OLD.discarded_at IS NOT NULL AND (NEW.discarded_at IS DISTINCT FROM OLD.discarded_at OR NEW.discarded_by IS DISTINCT FROM OLD.discarded_by)) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.GuardTriggerSqlState}}', MESSAGE = 'orders.nutrition_request_draft の finalized_version_id・discarded_at・discarded_by は一度入れたら書き換えられません';
                END IF;
                IF (OLD.finalized_version_id IS NOT NULL OR OLD.discarded_at IS NOT NULL)
                   AND (NEW.purpose IS DISTINCT FROM OLD.purpose OR NEW.requested_guidance IS DISTINCT FROM OLD.requested_guidance
                        OR NEW.cautions IS DISTINCT FROM OLD.cautions OR NEW.revision IS DISTINCT FROM OLD.revision
                        OR NEW.last_drafted_at IS DISTINCT FROM OLD.last_drafted_at) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.GuardTriggerSqlState}}', MESSAGE = 'orders.nutrition_request_draft：確定・破棄した下書きの中身は書き換えられません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER nutrition_request_draft_keep_identity
            BEFORE UPDATE ON orders.nutrition_request_draft
            FOR EACH ROW EXECUTE FUNCTION orders.nutrition_request_draft_keep_identity();
            """);

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
        foreach (var table in IsolatedTables)
        {
            migrationBuilder.EnableTenantIsolation("orders", table);
        }

        // 実行用の利用者の権限（5.1節の表）。表単位で与え、列単位の付与はしない。
        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.Sql($"GRANT SELECT, INSERT ON orders.{table} TO zero_app;");
        }

        migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON orders.nutrition_request_draft TO zero_app;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS orders.nutrition_request_acceptance;
            DROP TABLE IF EXISTS orders.nutrition_request_cancellation;
            DROP TABLE IF EXISTS orders.nutrition_request_draft;
            DROP TABLE IF EXISTS orders.nutrition_request_version;
            DROP TABLE IF EXISTS orders.nutrition_request;
            DROP FUNCTION IF EXISTS orders.nutrition_request_draft_keep_identity();
            """);
    }
}
