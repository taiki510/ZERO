using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 処方の訂正・取消（docs/specs/prescriptions.md 15.5、ADR-0041、#540）。表は SQL で変える（EF のモデルには載せない。<see cref="OrdersDbContext"/>）。
/// 既存の行（架空のデータ）は、新しい列の既定値で新しい CHECK を満たす（版の表の行の中身は書き換えない。訂正の版の supersedes_version_number だけを埋める）。
/// 所有者のトリガーは SECURITY INVOKER。zero_app に EXECUTE を与えない（既定の権限で PUBLIC から外してある）。勧告ロックの鍵は
/// <see cref="OrdersModule.PrescriptionLockPrefix"/>・<see cref="OrdersModule.PrescriptionLockSeed"/> から組み、アプリ（PrescriptionStore.LockPrescriptionAdvisoryAsync）と同じ値にする。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261211030000_PrescriptionCorrections")]
public sealed class PrescriptionCorrections : Migration
{
    /// <summary>空白とみなす文字（全角の空白を含む。記録の訂正の CHECK と同じ。record-corrections.md 5.2）。</summary>
    private const string Blank = @"E' \t\n\r\f\x0B　'";

    /// <summary>処方ごとの勧告ロック（アプリと同じ式。15.5）。</summary>
    private static readonly string Lock =
        $"PERFORM pg_advisory_xact_lock(hashtextextended('{OrdersModule.PrescriptionLockPrefix}' || NEW.tenant_id::text || ':' || NEW.prescription_id::text, {OrdersModule.PrescriptionLockSeed}));";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        // ---- 処方：取消・下書き・版の書き手の外部キーの参照先 ----
        migrationBuilder.Sql("""
            ALTER TABLE orders.prescription ADD CONSTRAINT ak_prescription_tenant_id_id_patient_id_author UNIQUE (tenant_id, id, patient_id, author);
            """);

        // ---- 確定した版（15.5）：一つ前の版だけを置き換える。版の書き手は処方の書き手だけ。理由は全角の空白だけを拒む ----
        migrationBuilder.Sql("ALTER TABLE orders.prescription_version ADD COLUMN supersedes_version_number integer;");

        // 既存の訂正の版に前の版の番号を埋める。版の表は FORCE ROW LEVEL SECURITY なので、そのままでは所有者の接続にも行が見えず、何も埋まらないまま
        // 下の CHECK で移行が止まる（#540 の臨床安全レビューの M3 で、架空のデータの入った DB に当てて見つけた）。同じ移行の中で FORCE を外して流す（tenant-isolation.md 3.4節）。
        migrationBuilder.WithoutForcedRowSecurity("orders", "prescription_version", """
            UPDATE orders.prescription_version n SET supersedes_version_number = o.version_number
              FROM orders.prescription_version o WHERE o.tenant_id = n.tenant_id AND o.id = n.supersedes_version_id;
            """);

        migrationBuilder.Sql($"""
            ALTER TABLE orders.prescription_version
              ADD CONSTRAINT ak_prescription_version_tenant_id_id_prescription_id_number UNIQUE (tenant_id, id, prescription_id, version_number),
              ADD CONSTRAINT ck_prescription_version_supersedes_number_present CHECK ((supersedes_version_id IS NULL) = (supersedes_version_number IS NULL)),
              ADD CONSTRAINT ck_prescription_version_supersedes_number CHECK (supersedes_version_number IS NULL OR supersedes_version_number = version_number - 1),
              DROP CONSTRAINT fk_prescription_version_supersedes,
              DROP CONSTRAINT fk_prescription_version_prescription,
              DROP CONSTRAINT ck_prescription_version_correction_reason;
            ALTER TABLE orders.prescription_version
              ADD CONSTRAINT fk_prescription_version_supersedes FOREIGN KEY (tenant_id, supersedes_version_id, prescription_id, supersedes_version_number)
                REFERENCES orders.prescription_version (tenant_id, id, prescription_id, version_number) ON DELETE RESTRICT,
              ADD CONSTRAINT fk_prescription_version_prescription FOREIGN KEY (tenant_id, prescription_id, patient_id, author)
                REFERENCES orders.prescription (tenant_id, id, patient_id, author) ON DELETE RESTRICT,
              ADD CONSTRAINT ck_prescription_version_correction_reason CHECK (
                (version_number = 1 AND correction_reason IS NULL)
                OR (version_number > 1 AND correction_reason IS NOT NULL AND length(btrim(correction_reason, {Blank})) >= 1 AND char_length(correction_reason) <= 500));
            """);

        // ---- 下書き（15.5）：試み・訂正の元・理由・作成の要求。生きている下書きは処方ごとに1つ ----
        migrationBuilder.Sql("""
            ALTER TABLE orders.prescription_draft
              ADD COLUMN attempt_number smallint NOT NULL DEFAULT 1,
              ADD COLUMN base_version_id uuid,
              ADD COLUMN base_version_number integer,
              ADD COLUMN correction_reason text,
              ADD COLUMN create_request_id uuid,
              ADD COLUMN created_at timestamptz NOT NULL DEFAULT now(),
              ALTER COLUMN last_drafted_at SET DEFAULT now();
            ALTER TABLE orders.prescription_draft
              DROP CONSTRAINT pk_prescription_draft,
              DROP CONSTRAINT fk_prescription_draft_prescription,
              DROP CONSTRAINT fk_prescription_draft_finalized_version;
            ALTER TABLE orders.prescription_draft
              ADD CONSTRAINT pk_prescription_draft PRIMARY KEY (tenant_id, prescription_id, version_number, attempt_number),
              ADD CONSTRAINT ck_prescription_draft_attempt_number CHECK (attempt_number >= 1),
              ADD CONSTRAINT ck_prescription_draft_attempt_version_1 CHECK (version_number > 1 OR attempt_number = 1),
              ADD CONSTRAINT ck_prescription_draft_base_present CHECK ((version_number = 1) = (base_version_id IS NULL)),
              ADD CONSTRAINT ck_prescription_draft_base_number_present CHECK ((base_version_id IS NULL) = (base_version_number IS NULL)),
              ADD CONSTRAINT ck_prescription_draft_base_number CHECK (base_version_number IS NULL OR base_version_number = version_number - 1),
              ADD CONSTRAINT ck_prescription_draft_correction_reason_version CHECK (version_number > 1 OR correction_reason IS NULL),
              ADD CONSTRAINT ck_prescription_draft_correction_reason_length CHECK (correction_reason IS NULL OR char_length(correction_reason) <= 500),
              ADD CONSTRAINT ck_prescription_draft_create_request CHECK ((version_number = 1) = (create_request_id IS NULL)),
              ADD CONSTRAINT ak_prescription_draft_create_request UNIQUE (tenant_id, author, create_request_id),
              ADD CONSTRAINT fk_prescription_draft_base_version FOREIGN KEY (tenant_id, base_version_id, prescription_id, base_version_number)
                REFERENCES orders.prescription_version (tenant_id, id, prescription_id, version_number) ON DELETE RESTRICT,
              ADD CONSTRAINT fk_prescription_draft_prescription FOREIGN KEY (tenant_id, prescription_id, patient_id, author)
                REFERENCES orders.prescription (tenant_id, id, patient_id, author) ON DELETE RESTRICT,
              ADD CONSTRAINT fk_prescription_draft_finalized_version FOREIGN KEY (tenant_id, finalized_version_id, prescription_id, version_number)
                REFERENCES orders.prescription_version (tenant_id, id, prescription_id, version_number) ON DELETE RESTRICT;
            CREATE UNIQUE INDEX ux_prescription_draft_live ON orders.prescription_draft (tenant_id, prescription_id)
              WHERE finalized_version_id IS NULL AND discarded_at IS NULL;
            CREATE UNIQUE INDEX ux_prescription_draft_version_not_discarded ON orders.prescription_draft (tenant_id, prescription_id, version_number)
              WHERE discarded_at IS NULL;
            CREATE INDEX ix_prescription_draft_tenant_id_author_open ON orders.prescription_draft (tenant_id, author)
              WHERE finalized_version_id IS NULL AND discarded_at IS NULL;
            """);

        // ---- 取消（15.5）：処方ごとに1行、追記だけ ----
        migrationBuilder.Sql($"""
            CREATE TABLE orders.prescription_cancellation (
                tenant_id uuid NOT NULL,
                prescription_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                author uuid NOT NULL,
                cancelled_version_id uuid NOT NULL,
                cancelled_version_number integer NOT NULL,
                cause text NOT NULL,
                reason text NOT NULL,
                cancelled_by uuid NOT NULL,
                cancelled_at timestamptz NOT NULL DEFAULT now(),
                cancel_request_id uuid NOT NULL,
                CONSTRAINT pk_prescription_cancellation PRIMARY KEY (tenant_id, prescription_id),
                CONSTRAINT ak_prescription_cancellation_request UNIQUE (tenant_id, cancelled_by, cancel_request_id),
                CONSTRAINT ck_prescription_cancellation_cause CHECK (cause IN ('mixup', 'other')),
                CONSTRAINT ck_prescription_cancellation_reason CHECK (length(btrim(reason, {Blank})) >= 1 AND char_length(reason) <= 500),
                CONSTRAINT ck_prescription_cancellation_cancelled_by_author CHECK (cancelled_by = author),
                CONSTRAINT fk_prescription_cancellation_prescription FOREIGN KEY (tenant_id, prescription_id, patient_id, author)
                    REFERENCES orders.prescription (tenant_id, id, patient_id, author) ON DELETE RESTRICT,
                CONSTRAINT fk_prescription_cancellation_version FOREIGN KEY (tenant_id, cancelled_version_id, prescription_id, cancelled_version_number)
                    REFERENCES orders.prescription_version (tenant_id, id, prescription_id, version_number) ON DELETE RESTRICT
            );
            """);
        migrationBuilder.EnableTenantIsolation("orders", "prescription_cancellation");
        migrationBuilder.Sql("GRANT SELECT, INSERT ON orders.prescription_cancellation TO zero_app;");

        // ---- 所有者のトリガー（15.5）。文言に行の値を入れない ----

        // 下書きの守る列に足した列を加え（ZR001）、破棄・確定した下書きの中身を書き換えさせない。
        migrationBuilder.Sql($$"""
            CREATE OR REPLACE FUNCTION orders.prescription_draft_keep_identity() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.prescription_id IS DISTINCT FROM OLD.prescription_id
                   OR NEW.version_number IS DISTINCT FROM OLD.version_number
                   OR NEW.attempt_number IS DISTINCT FROM OLD.attempt_number
                   OR NEW.patient_id IS DISTINCT FROM OLD.patient_id
                   OR NEW.author IS DISTINCT FROM OLD.author
                   OR NEW.base_version_id IS DISTINCT FROM OLD.base_version_id
                   OR NEW.base_version_number IS DISTINCT FROM OLD.base_version_number
                   OR NEW.create_request_id IS DISTINCT FROM OLD.create_request_id
                   OR NEW.created_at IS DISTINCT FROM OLD.created_at THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.GuardTriggerSqlState}}', MESSAGE = 'orders.prescription_draft の医療機関・処方・版・試み・患者・書き手・訂正の元・作成の要求は書き換えられません';
                END IF;
                IF (OLD.finalized_version_id IS NOT NULL AND NEW.finalized_version_id IS DISTINCT FROM OLD.finalized_version_id)
                   OR (OLD.discarded_at IS NOT NULL AND (NEW.discarded_at IS DISTINCT FROM OLD.discarded_at OR NEW.discarded_by IS DISTINCT FROM OLD.discarded_by)) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.GuardTriggerSqlState}}', MESSAGE = 'orders.prescription_draft の finalized_version_id・discarded_at・discarded_by は一度入れたら書き換えられません';
                END IF;
                IF (OLD.finalized_version_id IS NOT NULL OR OLD.discarded_at IS NOT NULL)
                   AND (NEW.content_id IS DISTINCT FROM OLD.content_id OR NEW.revision IS DISTINCT FROM OLD.revision
                        OR NEW.correction_reason IS DISTINCT FROM OLD.correction_reason) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.GuardTriggerSqlState}}', MESSAGE = '確定・破棄した処方の下書きの中身は書き換えられません';
                END IF;
                RETURN NEW;
            END
            $$;
            """);

        // 取消の後に版・下書きが増えない（処方の勧告ロックを取ってから読む）。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.prescription_refuse_after_cancellation() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                {{Lock}}
                IF EXISTS (SELECT 1 FROM orders.prescription_cancellation c WHERE c.tenant_id = NEW.tenant_id AND c.prescription_id = NEW.prescription_id) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.CorrectionGuardSqlState}}', MESSAGE = '取消した処方に版・下書きは足せません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER prescription_version_refuse_after_cancellation BEFORE INSERT ON orders.prescription_version
            FOR EACH ROW EXECUTE FUNCTION orders.prescription_refuse_after_cancellation();
            CREATE TRIGGER prescription_draft_refuse_after_cancellation BEFORE INSERT ON orders.prescription_draft
            FOR EACH ROW EXECUTE FUNCTION orders.prescription_refuse_after_cancellation();

            -- 前の版の番号は、前の版を指す行では「版の番号 - 1」に決まる。書き手が省いたときは埋める（M3-8 からの直接の INSERT の形を保つ）。
            -- 埋めた値も CHECK と複合の外部キー（前の版の ID と番号と処方の組）で確かめるので、別の処方・別の番号の版は指せない。
            CREATE FUNCTION orders.prescription_version_fill_supersedes_number() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW.supersedes_version_id IS NOT NULL AND NEW.supersedes_version_number IS NULL THEN
                    NEW.supersedes_version_number := NEW.version_number - 1;
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER prescription_version_fill_supersedes_number BEFORE INSERT ON orders.prescription_version
            FOR EACH ROW EXECUTE FUNCTION orders.prescription_version_fill_supersedes_number();
            """);

        // 取消は、最新の版について、確定も破棄もしていない下書きがないときだけ。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.prescription_cancellation_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                latest integer;
            BEGIN
                {{Lock}}
                -- 版が見えない（存在しない処方・別の医療機関）ときは、外部キーと行単位のセキュリティに任せる。
                SELECT max(v.version_number) INTO latest FROM orders.prescription_version v WHERE v.tenant_id = NEW.tenant_id AND v.prescription_id = NEW.prescription_id;
                IF latest IS NOT NULL AND NEW.cancelled_version_number IS DISTINCT FROM latest THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.CorrectionGuardSqlState}}', MESSAGE = '取消できるのは最新の版だけです';
                END IF;
                IF EXISTS (SELECT 1 FROM orders.prescription_draft d
                           WHERE d.tenant_id = NEW.tenant_id AND d.prescription_id = NEW.prescription_id
                             AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.CorrectionGuardSqlState}}', MESSAGE = '確定も破棄もしていない下書きがある処方は取消せません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER prescription_cancellation_guard BEFORE INSERT ON orders.prescription_cancellation
            FOR EACH ROW EXECUTE FUNCTION orders.prescription_cancellation_guard();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS prescription_version_refuse_after_cancellation ON orders.prescription_version;
            DROP TRIGGER IF EXISTS prescription_version_fill_supersedes_number ON orders.prescription_version;
            DROP FUNCTION IF EXISTS orders.prescription_version_fill_supersedes_number();
            DROP TRIGGER IF EXISTS prescription_draft_refuse_after_cancellation ON orders.prescription_draft;
            DROP TABLE IF EXISTS orders.prescription_cancellation;
            DROP FUNCTION IF EXISTS orders.prescription_cancellation_guard();
            DROP FUNCTION IF EXISTS orders.prescription_refuse_after_cancellation();
            DROP INDEX IF EXISTS orders.ux_prescription_draft_live;
            DROP INDEX IF EXISTS orders.ux_prescription_draft_version_not_discarded;
            DROP INDEX IF EXISTS orders.ix_prescription_draft_tenant_id_author_open;
            """);
        // 訂正の下書き（版2以降）があれば、主キーを戻せないので止まる（戻すのは開発のときだけ）。
        migrationBuilder.Sql("""
            ALTER TABLE orders.prescription_draft
              DROP CONSTRAINT pk_prescription_draft,
              DROP CONSTRAINT fk_prescription_draft_base_version,
              DROP CONSTRAINT fk_prescription_draft_prescription,
              DROP CONSTRAINT fk_prescription_draft_finalized_version,
              DROP CONSTRAINT ak_prescription_draft_create_request,
              DROP COLUMN attempt_number, DROP COLUMN base_version_id, DROP COLUMN base_version_number, DROP COLUMN correction_reason,
              DROP COLUMN create_request_id, DROP COLUMN created_at,
              ALTER COLUMN last_drafted_at DROP DEFAULT;
            ALTER TABLE orders.prescription_draft
              ADD CONSTRAINT pk_prescription_draft PRIMARY KEY (tenant_id, prescription_id, version_number),
              ADD CONSTRAINT fk_prescription_draft_prescription FOREIGN KEY (tenant_id, prescription_id, patient_id)
                REFERENCES orders.prescription (tenant_id, id, patient_id) ON DELETE RESTRICT,
              ADD CONSTRAINT fk_prescription_draft_finalized_version FOREIGN KEY (tenant_id, finalized_version_id, prescription_id)
                REFERENCES orders.prescription_version (tenant_id, id, prescription_id) ON DELETE RESTRICT;
            ALTER TABLE orders.prescription_version
              DROP CONSTRAINT fk_prescription_version_supersedes,
              DROP CONSTRAINT fk_prescription_version_prescription,
              DROP CONSTRAINT ck_prescription_version_correction_reason,
              DROP CONSTRAINT ck_prescription_version_supersedes_number_present,
              DROP CONSTRAINT ck_prescription_version_supersedes_number,
              DROP CONSTRAINT ak_prescription_version_tenant_id_id_prescription_id_number,
              DROP COLUMN supersedes_version_number;
            ALTER TABLE orders.prescription_version
              ADD CONSTRAINT fk_prescription_version_supersedes FOREIGN KEY (tenant_id, supersedes_version_id, prescription_id)
                REFERENCES orders.prescription_version (tenant_id, id, prescription_id) ON DELETE RESTRICT,
              ADD CONSTRAINT fk_prescription_version_prescription FOREIGN KEY (tenant_id, prescription_id, patient_id)
                REFERENCES orders.prescription (tenant_id, id, patient_id) ON DELETE RESTRICT,
              ADD CONSTRAINT ck_prescription_version_correction_reason CHECK (
                (version_number = 1 AND correction_reason IS NULL)
                OR (version_number > 1 AND correction_reason IS NOT NULL AND length(btrim(correction_reason)) BETWEEN 1 AND 500));
            ALTER TABLE orders.prescription DROP CONSTRAINT ak_prescription_tenant_id_id_patient_id_author;
            """);
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION orders.prescription_draft_keep_identity() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.prescription_id IS DISTINCT FROM OLD.prescription_id
                   OR NEW.version_number IS DISTINCT FROM OLD.version_number
                   OR NEW.patient_id IS DISTINCT FROM OLD.patient_id
                   OR NEW.author IS DISTINCT FROM OLD.author THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = 'orders.prescription_draft の tenant_id・prescription_id・version_number・patient_id・author は書き換えられません';
                END IF;
                IF (OLD.finalized_version_id IS NOT NULL AND NEW.finalized_version_id IS DISTINCT FROM OLD.finalized_version_id)
                   OR (OLD.discarded_at IS NOT NULL AND (NEW.discarded_at IS DISTINCT FROM OLD.discarded_at OR NEW.discarded_by IS DISTINCT FROM OLD.discarded_by)) THEN
                    RAISE EXCEPTION USING ERRCODE = 'ZR001', MESSAGE = 'orders.prescription_draft の finalized_version_id・discarded_at・discarded_by は一度入れたら書き換えられません';
                END IF;
                RETURN NEW;
            END
            $$;
            """);
    }
}
