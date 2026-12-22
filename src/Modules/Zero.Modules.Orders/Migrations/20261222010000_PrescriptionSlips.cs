using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 処方箋の発行・交付・始末・出さないの記録の表（docs/specs/prescription-slips.md 5.1・5.4〜5.6・5.8、ADR-0056、#541）。4つとも追記だけ（zero_app は SELECT・INSERT）。
/// 表は SQL で作る（EF のモデルには載せない。<see cref="OrdersDbContext"/>）。既存の表は、処方の版に外部キーの参照先の一意制約を足すだけで、行は書き換えない。
/// 「古い版を刷らない」「訂正中・取消は刷らない」は DB で守らない（書き出しの取り込みでは、刷った後に訂正・取消された版の発行が正しく入るため。5.4）。
/// アプリが処方の勧告ロックの下で確かめる（7.1）。DB で守るのは「始末した紙を渡さない」（5.6 のトリガー）と、1つの行の中・行どうしの食い違い。
/// CHECK は、NULL になれる列で結果が NULL にならない形で書く（lessons の「OR と NULL」）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261222010000_PrescriptionSlips")]
public sealed class PrescriptionSlips : Migration
{
    /// <summary>医療機関で分ける、追記だけの表（この移行で足すすべての表。OrdersModule.AppendOnlyTables と同じ表）。</summary>
    private static readonly string[] Tables = ["prescription_slip", "prescription_slip_handover", "prescription_slip_settlement", "prescription_slip_waiver"];

    /// <summary>空白とみなす文字（全角の空白を含む。処方の訂正・取消の理由の CHECK と同じ。20261211030000）。</summary>
    private const string Blank = @"E' \t\n\r\f\x0B　'";

    /// <summary>処方ごとの勧告ロック（アプリの PrescriptionStore.LockPrescriptionAdvisoryAsync と同じ式・同じ定数。prescriptions.md 15.5）。</summary>
    private static readonly string Lock =
        $"PERFORM pg_advisory_xact_lock(hashtextextended('{OrdersModule.PrescriptionLockPrefix}' || NEW.tenant_id::text || ':' || rx::text, {OrdersModule.PrescriptionLockSeed}));";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        // 発行の外部キーの参照先（同じ処方・同じ患者の確定した版だけ。刷る医師はその版を確定した医師。5.4）。
        migrationBuilder.Sql("""
            ALTER TABLE orders.prescription_version
              ADD CONSTRAINT ak_prescription_version_slip UNIQUE (tenant_id, id, prescription_id, patient_id, version_number, finalized_by);
            """);

        // ---- 発行（5.4） ----
        migrationBuilder.Sql($$"""
            CREATE TABLE orders.prescription_slip (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                prescription_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                version_id uuid NOT NULL,
                version_number integer NOT NULL,
                prescriber uuid NOT NULL,
                issue_number smallint NOT NULL,
                prev_issue_number smallint NULL,
                prev_version_number integer NULL,
                prev_slip_date date NULL,
                reissue_cause text NULL,
                reissue_reason text NULL,
                slip_date date NOT NULL,
                form_edition text NOT NULL,
                signature_mode text NOT NULL,
                patient_demographics_version integer NOT NULL,
                facility_profile_version_id uuid NOT NULL,
                insurance_selection_sequence integer NOT NULL,
                main_insurance_version_id uuid NULL,
                public_expense1_version_id uuid NULL,
                public_expense2_version_id uuid NULL,
                page_count smallint NOT NULL,
                content text NOT NULL,
                content_schema smallint NOT NULL,
                content_sha256 text NOT NULL,
                issued_at timestamptz NOT NULL DEFAULT now(),
                issued_by uuid NOT NULL,
                issue_request_id uuid NOT NULL,
                CONSTRAINT pk_prescription_slip PRIMARY KEY (id),
                CONSTRAINT ak_prescription_slip_tenant_id_id_patient_id UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ak_prescription_slip_issue_number UNIQUE (tenant_id, prescription_id, issue_number),
                CONSTRAINT ak_prescription_slip_chain UNIQUE (tenant_id, prescription_id, issue_number, version_number, slip_date),
                CONSTRAINT ak_prescription_slip_request UNIQUE (tenant_id, issued_by, issue_request_id),
                CONSTRAINT ck_prescription_slip_issue_number CHECK (issue_number BETWEEN 1 AND 999),
                CONSTRAINT ck_prescription_slip_prev_first CHECK ((issue_number = 1) = (prev_issue_number IS NULL)),
                CONSTRAINT ck_prescription_slip_prev_set CHECK (
                    (prev_issue_number IS NULL) = (prev_version_number IS NULL) AND (prev_issue_number IS NULL) = (prev_slip_date IS NULL)),
                CONSTRAINT ck_prescription_slip_prev_number CHECK (prev_issue_number IS NULL OR prev_issue_number = issue_number - 1),
                CONSTRAINT ck_prescription_slip_reissue_cause CHECK (reissue_cause IN ('correction','print_failed','damaged','lost','other')),
                CONSTRAINT ck_prescription_slip_reissue_cause_first CHECK ((issue_number = 1) = (reissue_cause IS NULL)),
                CONSTRAINT ck_prescription_slip_reissue_cause_version CHECK (
                    prev_version_number IS NULL
                    OR (prev_version_number <= version_number
                        AND ((coalesce(reissue_cause, '') = 'correction') = (prev_version_number < version_number)))),
                CONSTRAINT ck_prescription_slip_reissue_reason CHECK (
                    reissue_reason IS NULL OR char_length(btrim(reissue_reason, {{Blank}})) BETWEEN 1 AND 200),
                CONSTRAINT ck_prescription_slip_reissue_reason_other CHECK (reissue_cause IS DISTINCT FROM 'other' OR reissue_reason IS NOT NULL),
                CONSTRAINT ck_prescription_slip_reissue_reason_cause CHECK (reissue_cause IS NOT NULL OR reissue_reason IS NULL),
                CONSTRAINT ck_prescription_slip_slip_date CHECK (
                    prev_slip_date IS NULL
                    OR (prev_version_number < version_number AND slip_date >= prev_slip_date)
                    OR (prev_version_number = version_number AND slip_date = prev_slip_date)),
                CONSTRAINT ck_prescription_slip_form_edition CHECK (form_edition IN ('2026-06-01')),
                CONSTRAINT ck_prescription_slip_signature_mode CHECK (signature_mode IN ('seal','signature')),
                CONSTRAINT ck_prescription_slip_insurance_selection_sequence CHECK (insurance_selection_sequence >= 1),
                CONSTRAINT ck_prescription_slip_public_expense_order CHECK (public_expense2_version_id IS NULL OR public_expense1_version_id IS NOT NULL),
                CONSTRAINT ck_prescription_slip_page_count CHECK (page_count BETWEEN 1 AND 20),
                CONSTRAINT ck_prescription_slip_content_json CHECK (content IS JSON OBJECT WITH UNIQUE KEYS),
                CONSTRAINT ck_prescription_slip_content_size CHECK (octet_length(content) <= 262144),
                CONSTRAINT ck_prescription_slip_content_schema CHECK (content_schema = 1),
                CONSTRAINT ck_prescription_slip_content_sha256 CHECK (content_sha256 ~ '^[0-9a-f]{64}$'),
                CONSTRAINT fk_prescription_slip_version FOREIGN KEY (tenant_id, version_id, prescription_id, patient_id, version_number, prescriber)
                    REFERENCES orders.prescription_version (tenant_id, id, prescription_id, patient_id, version_number, finalized_by) ON DELETE RESTRICT,
                CONSTRAINT fk_prescription_slip_previous FOREIGN KEY (tenant_id, prescription_id, prev_issue_number, prev_version_number, prev_slip_date)
                    REFERENCES orders.prescription_slip (tenant_id, prescription_id, issue_number, version_number, slip_date) ON DELETE RESTRICT
            );
            CREATE INDEX ix_prescription_slip_tenant_id_prescription_id ON orders.prescription_slip (tenant_id, prescription_id);
            """);

        // ---- 交付・始末（5.5・5.6）。1つの発行に1行まで ----
        migrationBuilder.Sql($$"""
            CREATE TABLE orders.prescription_slip_handover (
                tenant_id uuid NOT NULL,
                slip_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                handed_at timestamptz NOT NULL DEFAULT now(),
                handed_by uuid NOT NULL,
                request_id uuid NOT NULL,
                CONSTRAINT pk_prescription_slip_handover PRIMARY KEY (tenant_id, slip_id),
                CONSTRAINT ak_prescription_slip_handover_request UNIQUE (tenant_id, handed_by, request_id),
                CONSTRAINT fk_prescription_slip_handover_slip FOREIGN KEY (tenant_id, slip_id, patient_id)
                    REFERENCES orders.prescription_slip (tenant_id, id, patient_id) ON DELETE RESTRICT
            );

            CREATE TABLE orders.prescription_slip_settlement (
                tenant_id uuid NOT NULL,
                slip_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                outcome text NOT NULL,
                note text NULL,
                settled_at timestamptz NOT NULL DEFAULT now(),
                settled_by uuid NOT NULL,
                request_id uuid NOT NULL,
                CONSTRAINT pk_prescription_slip_settlement PRIMARY KEY (tenant_id, slip_id),
                CONSTRAINT ak_prescription_slip_settlement_request UNIQUE (tenant_id, settled_by, request_id),
                CONSTRAINT ck_prescription_slip_settlement_outcome CHECK (outcome IN ('retrieved','pharmacy_notified')),
                CONSTRAINT ck_prescription_slip_settlement_note CHECK (note IS NULL OR char_length(btrim(note, {{Blank}})) BETWEEN 1 AND 200),
                CONSTRAINT fk_prescription_slip_settlement_slip FOREIGN KEY (tenant_id, slip_id, patient_id)
                    REFERENCES orders.prescription_slip (tenant_id, id, patient_id) ON DELETE RESTRICT
            );
            """);

        // ---- 出さないの記録（5.8）。処方の版ごとに1行まで。参照先の一意制約は既にある ----
        migrationBuilder.Sql($$"""
            CREATE TABLE orders.prescription_slip_waiver (
                tenant_id uuid NOT NULL,
                version_id uuid NOT NULL,
                prescription_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                version_number integer NOT NULL,
                reason text NOT NULL,
                note text NULL,
                recorded_at timestamptz NOT NULL DEFAULT now(),
                recorded_by uuid NOT NULL,
                request_id uuid NOT NULL,
                CONSTRAINT pk_prescription_slip_waiver PRIMARY KEY (tenant_id, version_id),
                CONSTRAINT ak_prescription_slip_waiver_request UNIQUE (tenant_id, recorded_by, request_id),
                CONSTRAINT ck_prescription_slip_waiver_reason CHECK (reason IN ('pharmacy_inquiry','not_handed_to_patient','other')),
                CONSTRAINT ck_prescription_slip_waiver_note CHECK (note IS NULL OR char_length(btrim(note, {{Blank}})) BETWEEN 1 AND 200),
                CONSTRAINT ck_prescription_slip_waiver_note_other CHECK (reason <> 'other' OR note IS NOT NULL),
                CONSTRAINT fk_prescription_slip_waiver_version FOREIGN KEY (tenant_id, version_id, prescription_id, version_number)
                    REFERENCES orders.prescription_version (tenant_id, id, prescription_id, version_number) ON DELETE RESTRICT,
                CONSTRAINT fk_prescription_slip_waiver_prescription FOREIGN KEY (tenant_id, prescription_id, patient_id)
                    REFERENCES orders.prescription (tenant_id, id, patient_id) ON DELETE RESTRICT
            );
            """);

        // ---- 始末した紙を渡さない（5.6 のトリガー。SECURITY INVOKER。zero_app に EXECUTE を与えない＝既定の権限で PUBLIC から外してある） ----
        // 処方の勧告ロックを取ってから読む（同時の始末と1件ずつ並ぶ）。発行が見えなければ、外部キーと行単位のセキュリティに任せる。文言に行の値を入れない。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.prescription_slip_handover_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                rx uuid;
            BEGIN
                SELECT s.prescription_id INTO rx FROM orders.prescription_slip s WHERE s.tenant_id = NEW.tenant_id AND s.id = NEW.slip_id;
                IF rx IS NULL THEN
                    RETURN NEW;
                END IF;
                {{Lock}}
                IF EXISTS (SELECT 1 FROM orders.prescription_slip_settlement t WHERE t.tenant_id = NEW.tenant_id AND t.slip_id = NEW.slip_id) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.SlipGuardSqlState}}', MESSAGE = '始末した処方箋に交付は記録できません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER prescription_slip_handover_guard BEFORE INSERT ON orders.prescription_slip_handover
            FOR EACH ROW EXECUTE FUNCTION orders.prescription_slip_handover_guard();
            """);

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）と、実行用の利用者の権限（5.1）。
        foreach (var table in Tables)
        {
            migrationBuilder.EnableTenantIsolation("orders", table);
            migrationBuilder.Sql($"GRANT SELECT, INSERT ON orders.{table} TO zero_app;");
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS orders.prescription_slip_waiver;
            DROP TABLE IF EXISTS orders.prescription_slip_settlement;
            DROP TABLE IF EXISTS orders.prescription_slip_handover;
            DROP FUNCTION IF EXISTS orders.prescription_slip_handover_guard();
            DROP TABLE IF EXISTS orders.prescription_slip;
            ALTER TABLE orders.prescription_version DROP CONSTRAINT IF EXISTS ak_prescription_version_slip;
            """);
    }
}
