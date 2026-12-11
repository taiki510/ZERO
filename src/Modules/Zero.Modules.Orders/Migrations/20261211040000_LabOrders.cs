using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 検査マスタ（kind = 'lab'）と、検査のセット、検査の指示・中身・行・下書き・確定した版・取消の表（docs/specs/lab-orders-and-nutrition-requests.md 5節、#532、ADR-0042）。
/// 表は SQL で作る（EF のモデルには載せない。<see cref="OrdersDbContext"/>）。処方の表の形（指示の行は変えない、中身は保存のたびに足す、下書きは今の中身を指す、
/// 版は揃った中身を指す）をそのまま当てる。複合の外部キーの列は非NULL（MATCH SIMPLE で確かめが飛ぶ穴を塞ぐ）。
/// 片方が NULL になりうる組の CHECK は IS NOT DISTINCT FROM で書く（CHECK は結果が NULL だと通るため）。
/// 訂正（版2）は作らない（3.5節）。版の表には処方と同じ supersedes_version_id・correction_reason の列と CHECK を置き、下書きは CHECK (version_number = 1) にする。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261211040000_LabOrders")]
public sealed class LabOrders : Migration
{
    /// <summary>医療機関で分ける表（この移行で足すすべての表）。</summary>
    private static readonly string[] IsolatedTables =
    [
        "lab_test", "lab_set", "lab_set_item",
        "lab_order", "lab_order_content", "lab_order_item", "lab_order_draft", "lab_order_version", "lab_order_cancellation",
    ];

    /// <summary>追記だけの表（性格「確定版・保存期間あり」。OrdersModule.AppendOnlyTables と同じ表）。</summary>
    private static readonly string[] AppendOnlyTables = ["lab_order", "lab_order_content", "lab_order_item", "lab_order_version", "lab_order_cancellation"];

    private const string LabCode = "'^ZL[0-9]{4}$'";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        // ---- マスタの版の種類に lab を足す（5.2節。既存の行は drug・usage・disease だけなので違反しない） ----
        migrationBuilder.Sql("""
            ALTER TABLE orders.master_release DROP CONSTRAINT ck_master_release_kind;
            ALTER TABLE orders.master_release ADD CONSTRAINT ck_master_release_kind CHECK (kind IN ('drug','usage','disease','lab'));
            ALTER TABLE orders.master_current DROP CONSTRAINT ck_master_current_kind;
            ALTER TABLE orders.master_current ADD CONSTRAINT ck_master_current_kind CHECK (kind IN ('drug','usage','disease','lab'));
            """);

        // ---- 検査マスタ（5.2節）。符号は架空（ZL と4桁）。JLAC10 などの公開のコードを写さない（#64 の仮の方針） ----
        migrationBuilder.Sql($$"""
            CREATE TABLE orders.lab_test (
                tenant_id uuid NOT NULL,
                release_id uuid NOT NULL,
                release_kind text NOT NULL,
                code text NOT NULL,
                name text NOT NULL,
                name_kana text NOT NULL,
                specimen text NOT NULL,
                available boolean NOT NULL,
                CONSTRAINT pk_lab_test PRIMARY KEY (tenant_id, release_id, code),
                CONSTRAINT ck_lab_test_release_kind CHECK (release_kind = 'lab'),
                CONSTRAINT ck_lab_test_code CHECK (code ~ {{LabCode}}),
                CONSTRAINT ck_lab_test_name CHECK (char_length(name) BETWEEN 1 AND 100),
                CONSTRAINT ck_lab_test_name_kana CHECK (char_length(name_kana) <= 200),
                CONSTRAINT ck_lab_test_specimen CHECK (specimen IN ('blood','urine','other')),
                CONSTRAINT fk_lab_test_release FOREIGN KEY (tenant_id, release_id, release_kind) REFERENCES orders.master_release (tenant_id, id, kind) ON DELETE RESTRICT
            );
            CREATE TRIGGER lab_test_immutable BEFORE UPDATE OR DELETE ON orders.lab_test FOR EACH ROW EXECUTE FUNCTION orders.master_row_immutable();
            CREATE TRIGGER lab_test_no_truncate BEFORE TRUNCATE ON orders.lab_test FOR EACH STATEMENT EXECUTE FUNCTION orders.master_row_immutable();
            """);

        // ---- 検査のセット（5.3節）。符号で持ち、版を指さない。管理者が設定する（書き換えられる表） ----
        migrationBuilder.Sql($$"""
            CREATE TABLE orders.lab_set (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                name text NOT NULL,
                display_order smallint NOT NULL,
                active boolean NOT NULL,
                updated_at timestamptz NOT NULL DEFAULT now(),
                updated_by uuid NOT NULL,
                CONSTRAINT pk_lab_set PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_lab_set_name UNIQUE (tenant_id, name),
                CONSTRAINT ck_lab_set_name CHECK (char_length(btrim(name)) BETWEEN 1 AND 50 AND char_length(name) <= 50)
            );
            CREATE TABLE orders.lab_set_item (
                tenant_id uuid NOT NULL,
                set_id uuid NOT NULL,
                item_no smallint NOT NULL,
                test_code text NOT NULL,
                CONSTRAINT pk_lab_set_item PRIMARY KEY (tenant_id, set_id, item_no),
                CONSTRAINT ak_lab_set_item_code UNIQUE (tenant_id, set_id, test_code),
                CONSTRAINT ck_lab_set_item_item_no CHECK (item_no BETWEEN 1 AND 50),
                CONSTRAINT ck_lab_set_item_code CHECK (test_code ~ {{LabCode}}),
                CONSTRAINT fk_lab_set_item_set FOREIGN KEY (tenant_id, set_id) REFERENCES orders.lab_set (tenant_id, id) ON DELETE CASCADE
            );
            """);

        // ---- 検査の指示（5.4節） ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.lab_order (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                encounter_id uuid NOT NULL,
                service_date date NOT NULL,
                author uuid NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                create_request_id uuid NOT NULL,
                CONSTRAINT pk_lab_order PRIMARY KEY (id),
                CONSTRAINT ak_lab_order_tenant_id_id UNIQUE (tenant_id, id),
                CONSTRAINT ak_lab_order_tenant_id_id_patient_id UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ak_lab_order_author UNIQUE (tenant_id, id, patient_id, author),
                CONSTRAINT ak_lab_order_service_date UNIQUE (tenant_id, id, patient_id, service_date),
                CONSTRAINT ak_lab_order_request UNIQUE (tenant_id, author, create_request_id)
            );
            CREATE INDEX ix_lab_order_tenant_id_encounter_id ON orders.lab_order (tenant_id, encounter_id);
            CREATE INDEX ix_lab_order_tenant_id_patient_id ON orders.lab_order (tenant_id, patient_id, service_date);

            CREATE TABLE orders.lab_order_content (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                lab_order_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                order_service_date date NOT NULL,
                timing text,
                scheduled_on date,
                destination text,
                complete boolean NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                created_by uuid NOT NULL,
                CONSTRAINT pk_lab_order_content PRIMARY KEY (id),
                CONSTRAINT ck_lab_order_content_timing CHECK (timing IN ('same_day','next_visit','date')),
                CONSTRAINT ck_lab_order_content_scheduled_on_set CHECK ((timing IS NOT DISTINCT FROM 'date') = (scheduled_on IS NOT NULL)),
                CONSTRAINT ck_lab_order_content_scheduled_on_after CHECK (scheduled_on IS NULL OR scheduled_on > order_service_date),
                CONSTRAINT ck_lab_order_content_destination CHECK (destination IN ('outside','inside')),
                CONSTRAINT ck_lab_order_content_complete CHECK (NOT complete OR (timing IS NOT NULL AND destination IS NOT NULL)),
                CONSTRAINT ak_lab_order_content_for_draft UNIQUE (tenant_id, id, lab_order_id, patient_id),
                CONSTRAINT ak_lab_order_content_for_version UNIQUE (tenant_id, id, lab_order_id, patient_id, complete),
                CONSTRAINT ak_lab_order_content_for_item UNIQUE (tenant_id, id, complete),
                CONSTRAINT fk_lab_order_content_order FOREIGN KEY (tenant_id, lab_order_id, patient_id, order_service_date)
                    REFERENCES orders.lab_order (tenant_id, id, patient_id, service_date) ON DELETE RESTRICT
            );

            CREATE TABLE orders.lab_order_item (
                tenant_id uuid NOT NULL,
                content_id uuid NOT NULL,
                content_complete boolean NOT NULL,
                item_no smallint NOT NULL,
                test_release_id uuid NOT NULL,
                test_code text NOT NULL,
                test_name text NOT NULL,
                CONSTRAINT pk_lab_order_item PRIMARY KEY (tenant_id, content_id, item_no),
                CONSTRAINT ak_lab_order_item_code UNIQUE (tenant_id, content_id, test_code),
                CONSTRAINT ck_lab_order_item_item_no CHECK (item_no BETWEEN 1 AND 50),
                CONSTRAINT ck_lab_order_item_test_name CHECK (char_length(test_name) BETWEEN 1 AND 100),
                CONSTRAINT fk_lab_order_item_content FOREIGN KEY (tenant_id, content_id, content_complete)
                    REFERENCES orders.lab_order_content (tenant_id, id, complete) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_order_item_test FOREIGN KEY (tenant_id, test_release_id, test_code)
                    REFERENCES orders.lab_test (tenant_id, release_id, code) ON DELETE RESTRICT
            );

            CREATE TABLE orders.lab_order_version (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                lab_order_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                version_number integer NOT NULL,
                supersedes_version_id uuid,
                correction_reason text,
                content_id uuid NOT NULL,
                content_complete boolean NOT NULL,
                author uuid NOT NULL,
                finalized_by uuid NOT NULL,
                finalized_at timestamptz NOT NULL DEFAULT now(),
                finalized_from_revision integer NOT NULL,
                finalize_request_id uuid NOT NULL,
                patient_demographics_version integer NOT NULL,
                CONSTRAINT pk_lab_order_version PRIMARY KEY (id),
                CONSTRAINT ak_lab_order_version_tenant_id_id UNIQUE (tenant_id, id),
                CONSTRAINT ak_lab_order_version_tenant_id_id_patient_id UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ak_lab_order_version_tenant_id_id_lab_order_id UNIQUE (tenant_id, id, lab_order_id),
                CONSTRAINT ak_lab_order_version_for_cancellation UNIQUE (tenant_id, id, lab_order_id, version_number),
                CONSTRAINT ak_lab_order_version_number UNIQUE (tenant_id, lab_order_id, version_number),
                CONSTRAINT ak_lab_order_version_request UNIQUE (tenant_id, finalized_by, finalize_request_id),
                CONSTRAINT ck_lab_order_version_version_number CHECK (version_number >= 1),
                CONSTRAINT ck_lab_order_version_supersedes CHECK ((version_number = 1) = (supersedes_version_id IS NULL)),
                CONSTRAINT ck_lab_order_version_correction_reason CHECK (
                    (version_number = 1 AND correction_reason IS NULL)
                    OR (version_number > 1 AND correction_reason IS NOT NULL AND length(btrim(correction_reason)) BETWEEN 1 AND 500)),
                CONSTRAINT ck_lab_order_version_content_complete CHECK (content_complete),
                CONSTRAINT ck_lab_order_version_finalized_by_author CHECK (finalized_by = author),
                CONSTRAINT ck_lab_order_version_finalized_from_revision CHECK (finalized_from_revision >= 1),
                CONSTRAINT fk_lab_order_version_order FOREIGN KEY (tenant_id, lab_order_id, patient_id, author)
                    REFERENCES orders.lab_order (tenant_id, id, patient_id, author) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_order_version_content FOREIGN KEY (tenant_id, content_id, lab_order_id, patient_id, content_complete)
                    REFERENCES orders.lab_order_content (tenant_id, id, lab_order_id, patient_id, complete) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_order_version_supersedes FOREIGN KEY (tenant_id, supersedes_version_id, lab_order_id)
                    REFERENCES orders.lab_order_version (tenant_id, id, lab_order_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_order_version_tenant_id_patient_id ON orders.lab_order_version (tenant_id, patient_id);
            CREATE INDEX ix_lab_order_version_tenant_id_content_id ON orders.lab_order_version (tenant_id, content_id);

            CREATE TABLE orders.lab_order_draft (
                tenant_id uuid NOT NULL,
                lab_order_id uuid NOT NULL,
                version_number integer NOT NULL,
                patient_id uuid NOT NULL,
                author uuid NOT NULL,
                content_id uuid NOT NULL,
                revision integer NOT NULL,
                last_drafted_at timestamptz NOT NULL,
                finalized_version_id uuid,
                discarded_at timestamptz,
                discarded_by uuid,
                CONSTRAINT pk_lab_order_draft PRIMARY KEY (tenant_id, lab_order_id, version_number),
                CONSTRAINT ck_lab_order_draft_version_number CHECK (version_number = 1),
                CONSTRAINT ck_lab_order_draft_revision CHECK (revision >= 1),
                CONSTRAINT ck_lab_order_draft_discarded CHECK ((discarded_at IS NULL) = (discarded_by IS NULL)),
                CONSTRAINT ck_lab_order_draft_finalized_or_discarded CHECK (finalized_version_id IS NULL OR discarded_at IS NULL),
                CONSTRAINT fk_lab_order_draft_order FOREIGN KEY (tenant_id, lab_order_id, patient_id, author)
                    REFERENCES orders.lab_order (tenant_id, id, patient_id, author) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_order_draft_content FOREIGN KEY (tenant_id, content_id, lab_order_id, patient_id)
                    REFERENCES orders.lab_order_content (tenant_id, id, lab_order_id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_order_draft_finalized_version FOREIGN KEY (tenant_id, finalized_version_id, lab_order_id)
                    REFERENCES orders.lab_order_version (tenant_id, id, lab_order_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_order_draft_tenant_id_content_id ON orders.lab_order_draft (tenant_id, content_id);

            CREATE TABLE orders.lab_order_cancellation (
                tenant_id uuid NOT NULL,
                lab_order_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                author uuid NOT NULL,
                cancelled_version_id uuid NOT NULL,
                cancelled_version_number integer NOT NULL,
                cause text NOT NULL,
                reason text NOT NULL,
                cancelled_by uuid NOT NULL,
                cancelled_at timestamptz NOT NULL DEFAULT now(),
                cancel_request_id uuid NOT NULL,
                CONSTRAINT pk_lab_order_cancellation PRIMARY KEY (tenant_id, lab_order_id),
                CONSTRAINT ak_lab_order_cancellation_request UNIQUE (tenant_id, cancelled_by, cancel_request_id),
                CONSTRAINT ck_lab_order_cancellation_cause CHECK (cause IN ('mixup','other')),
                CONSTRAINT ck_lab_order_cancellation_reason CHECK (length(btrim(reason, E' \t\r\n　')) >= 1 AND char_length(reason) <= 500),
                CONSTRAINT ck_lab_order_cancellation_cancelled_by_author CHECK (cancelled_by = author),
                CONSTRAINT fk_lab_order_cancellation_order FOREIGN KEY (tenant_id, lab_order_id, patient_id, author)
                    REFERENCES orders.lab_order (tenant_id, id, patient_id, author) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_order_cancellation_version FOREIGN KEY (tenant_id, cancelled_version_id, lab_order_id, cancelled_version_number)
                    REFERENCES orders.lab_order_version (tenant_id, id, lab_order_id, version_number) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_order_cancellation_patient FOREIGN KEY (tenant_id, cancelled_version_id, patient_id)
                    REFERENCES orders.lab_order_version (tenant_id, id, patient_id) ON DELETE RESTRICT
            );
            """);

        // 下書きが誰の（どの医療機関・どの指示・どの版・どの患者・どの書き手の）ものかを決める列は書き換えさせない（5.1節。処方の下書きと同じ形）。
        // 確定・破棄の印は NULL から値へ一度だけ。確定・破棄した下書きの中身の差し替えは、アプリの UPDATE の条件（確定も破棄もしていない）と、
        // 中身の外部キー（同じ指示・同じ患者の中身だけ）が受け持つ（処方の下書きと同じ）。文言に行の値を入れない。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.lab_order_draft_keep_identity() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.lab_order_id IS DISTINCT FROM OLD.lab_order_id
                   OR NEW.version_number IS DISTINCT FROM OLD.version_number
                   OR NEW.patient_id IS DISTINCT FROM OLD.patient_id
                   OR NEW.author IS DISTINCT FROM OLD.author THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.GuardTriggerSqlState}}', MESSAGE = 'orders.lab_order_draft の tenant_id・lab_order_id・version_number・patient_id・author は書き換えられません';
                END IF;
                IF (OLD.finalized_version_id IS NOT NULL AND NEW.finalized_version_id IS DISTINCT FROM OLD.finalized_version_id)
                   OR (OLD.discarded_at IS NOT NULL AND (NEW.discarded_at IS DISTINCT FROM OLD.discarded_at OR NEW.discarded_by IS DISTINCT FROM OLD.discarded_by)) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.GuardTriggerSqlState}}', MESSAGE = 'orders.lab_order_draft の finalized_version_id・discarded_at・discarded_by は一度入れたら書き換えられません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_order_draft_keep_identity
            BEFORE UPDATE ON orders.lab_order_draft
            FOR EACH ROW EXECUTE FUNCTION orders.lab_order_draft_keep_identity();
            """);

        // 下書きか確定した版が既に指している中身には、行を足させない（5.4節。処方の ZR003 と同じ形。AFTER にして CHECK・外部キーの拒否を先に出す）。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.lab_order_content_sealed() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM orders.lab_order_draft d WHERE d.tenant_id = NEW.tenant_id AND d.content_id = NEW.content_id)
                   OR EXISTS (SELECT 1 FROM orders.lab_order_version v WHERE v.tenant_id = NEW.tenant_id AND v.content_id = NEW.content_id) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.ContentSealedSqlState}}', MESSAGE = 'orders.lab_order_item：下書きか確定した版が指している中身には足せません（中身を新しく作る）';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_order_item_content_sealed
            AFTER INSERT ON orders.lab_order_item
            FOR EACH ROW EXECUTE FUNCTION orders.lab_order_content_sealed();
            """);

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
        foreach (var table in IsolatedTables)
        {
            migrationBuilder.EnableTenantIsolation("orders", table);
        }

        // 実行用の利用者の権限（5.1節の表）。表単位で与え、列単位の付与はしない。
        migrationBuilder.Sql("GRANT SELECT ON orders.lab_test TO zero_app;");
        migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE, DELETE ON orders.lab_set TO zero_app;");
        migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE, DELETE ON orders.lab_set_item TO zero_app;");
        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.Sql($"GRANT SELECT, INSERT ON orders.{table} TO zero_app;");
        }

        migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON orders.lab_order_draft TO zero_app;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS orders.lab_order_cancellation;
            DROP TABLE IF EXISTS orders.lab_order_draft;
            DROP TABLE IF EXISTS orders.lab_order_version;
            DROP TABLE IF EXISTS orders.lab_order_item;
            DROP TABLE IF EXISTS orders.lab_order_content;
            DROP TABLE IF EXISTS orders.lab_order;
            DROP TABLE IF EXISTS orders.lab_set_item;
            DROP TABLE IF EXISTS orders.lab_set;
            DROP TABLE IF EXISTS orders.lab_test;
            DROP FUNCTION IF EXISTS orders.lab_order_draft_keep_identity();
            DROP FUNCTION IF EXISTS orders.lab_order_content_sealed();
            DELETE FROM orders.master_current WHERE kind = 'lab';
            ALTER TABLE orders.master_current DROP CONSTRAINT ck_master_current_kind;
            ALTER TABLE orders.master_current ADD CONSTRAINT ck_master_current_kind CHECK (kind IN ('drug','usage','disease'));
            ALTER TABLE orders.master_release DROP CONSTRAINT ck_master_release_kind;
            ALTER TABLE orders.master_release ADD CONSTRAINT ck_master_release_kind CHECK (kind IN ('drug','usage','disease')) NOT VALID;
            """);
    }
}
