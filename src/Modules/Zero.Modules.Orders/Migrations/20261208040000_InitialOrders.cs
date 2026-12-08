using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 指示のモジュールの最初の表（docs/specs/prescriptions.md 5節、ADR-0036）。表は SQL で作る（EF のモデルには載せない。<see cref="OrdersDbContext"/>）。
/// 複合の外部キーの列は、意味として「ない」を表す列を除いて NOT NULL にする（5.3節の冒頭。MATCH SIMPLE で確かめが飛ぶ穴を塞ぐ）。
/// 量の組の CHECK は、NULL を通さないよう IS NOT DISTINCT FROM で書く（CHECK は結果が NULL だと通るため）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261208040000_InitialOrders")]
public sealed class InitialOrders : Migration
{
    /// <summary>医療機関で分ける表（このモジュールのすべての表）。</summary>
    private static readonly string[] IsolatedTables =
    [
        "master_release", "master_current", "drug", "drug_unit", "usage",
        "prescription", "prescription_content", "prescription_line", "prescription_line_timing_dose", "prescription_draft", "prescription_version",
    ];

    /// <summary>マスタの表（zero_app は SELECT だけ。読み込んだ版の行はどの役割からも書き換え・削除できない。3.2節）。</summary>
    private static readonly string[] MasterTables = ["master_release", "master_current", "drug", "drug_unit", "usage"];

    /// <summary>版の行を書き換えさせないマスタの表（master_current は今の版の切り替えに UPDATE が要るので除く）。</summary>
    private static readonly string[] ImmutableMasterTables = ["master_release", "drug", "drug_unit", "usage"];

    /// <summary>追記だけの表（性格「確定版・保存期間あり」。OrdersModule.AppendOnlyTables と同じ表）。</summary>
    private static readonly string[] AppendOnlyTables = ["prescription", "prescription_content", "prescription_line", "prescription_line_timing_dose", "prescription_version"];

    private const string Code = "'^[A-Za-z0-9_]{1,32}$'";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.EnsureSchema(name: "orders");

        // ---- マスタ（5.2節） ----
        migrationBuilder.Sql($$"""
            CREATE TABLE orders.master_release (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                kind text NOT NULL,
                source text NOT NULL,
                version text NOT NULL,
                published_on date NOT NULL,
                loaded_at timestamptz NOT NULL DEFAULT now(),
                content_sha256 text NOT NULL,
                CONSTRAINT pk_master_release PRIMARY KEY (id),
                CONSTRAINT ck_master_release_kind CHECK (kind IN ('drug','usage')),
                CONSTRAINT ck_master_release_source CHECK (char_length(source) BETWEEN 1 AND 100),
                CONSTRAINT ck_master_release_version CHECK (char_length(version) BETWEEN 1 AND 50),
                CONSTRAINT ck_master_release_content_sha256 CHECK (content_sha256 ~ '^[0-9a-f]{64}$'),
                CONSTRAINT ak_master_release_tenant_id_kind_source_version UNIQUE (tenant_id, kind, source, version),
                CONSTRAINT ak_master_release_tenant_id_id_kind UNIQUE (tenant_id, id, kind)
            );
            CREATE TABLE orders.master_current (
                tenant_id uuid NOT NULL,
                kind text NOT NULL,
                release_id uuid NOT NULL,
                CONSTRAINT pk_master_current PRIMARY KEY (tenant_id, kind),
                CONSTRAINT ck_master_current_kind CHECK (kind IN ('drug','usage')),
                CONSTRAINT fk_master_current_release FOREIGN KEY (tenant_id, release_id, kind) REFERENCES orders.master_release (tenant_id, id, kind) ON DELETE RESTRICT
            );
            CREATE TABLE orders.drug (
                tenant_id uuid NOT NULL,
                release_id uuid NOT NULL,
                release_kind text NOT NULL,
                code text NOT NULL,
                name text NOT NULL,
                name_kana text NOT NULL,
                product_unit text NOT NULL,
                strength_amount numeric(14,4),
                strength_unit text,
                route text NOT NULL,
                available boolean NOT NULL,
                CONSTRAINT pk_drug PRIMARY KEY (tenant_id, release_id, code),
                CONSTRAINT ck_drug_release_kind CHECK (release_kind = 'drug'),
                CONSTRAINT ck_drug_code CHECK (code ~ {{Code}}),
                CONSTRAINT ck_drug_name CHECK (char_length(name) BETWEEN 1 AND 200),
                CONSTRAINT ck_drug_name_kana CHECK (char_length(name_kana) <= 200),
                CONSTRAINT ck_drug_product_unit CHECK (product_unit ~ {{Code}}),
                CONSTRAINT ck_drug_strength_amount CHECK (strength_amount > 0),
                CONSTRAINT ck_drug_strength_unit CHECK (strength_unit ~ {{Code}}),
                CONSTRAINT ck_drug_strength CHECK ((strength_amount IS NULL) = (strength_unit IS NULL)),
                CONSTRAINT ck_drug_route CHECK (route IN ('oral','injection','external')),
                CONSTRAINT fk_drug_release FOREIGN KEY (tenant_id, release_id, release_kind) REFERENCES orders.master_release (tenant_id, id, kind) ON DELETE RESTRICT
            );
            CREATE TABLE orders.drug_unit (
                tenant_id uuid NOT NULL,
                release_id uuid NOT NULL,
                drug_code text NOT NULL,
                unit_code text NOT NULL,
                unit_label text NOT NULL,
                substance text NOT NULL,
                decimals smallint NOT NULL,
                CONSTRAINT pk_drug_unit PRIMARY KEY (tenant_id, release_id, drug_code, unit_code),
                CONSTRAINT ak_drug_unit_basis UNIQUE (tenant_id, release_id, drug_code, unit_code, substance, decimals),
                CONSTRAINT ck_drug_unit_unit_code CHECK (unit_code ~ {{Code}}),
                CONSTRAINT ck_drug_unit_unit_label CHECK (char_length(unit_label) BETWEEN 1 AND 20),
                CONSTRAINT ck_drug_unit_substance CHECK (substance IN ('product','ingredient')),
                CONSTRAINT ck_drug_unit_decimals CHECK (decimals BETWEEN 0 AND 3),
                CONSTRAINT fk_drug_unit_drug FOREIGN KEY (tenant_id, release_id, drug_code) REFERENCES orders.drug (tenant_id, release_id, code) ON DELETE RESTRICT
            );
            CREATE TABLE orders.usage (
                tenant_id uuid NOT NULL,
                release_id uuid NOT NULL,
                release_kind text NOT NULL,
                code text NOT NULL,
                name text NOT NULL,
                timings text[] NOT NULL,
                times_per_day smallint,
                duration_kind text NOT NULL,
                available boolean NOT NULL,
                CONSTRAINT pk_usage PRIMARY KEY (tenant_id, release_id, code),
                CONSTRAINT ak_usage_duration_kind UNIQUE (tenant_id, release_id, code, duration_kind),
                CONSTRAINT ck_usage_release_kind CHECK (release_kind = 'usage'),
                CONSTRAINT ck_usage_code CHECK (code ~ {{Code}}),
                CONSTRAINT ck_usage_name CHECK (char_length(name) BETWEEN 1 AND 100),
                CONSTRAINT ck_usage_timings CHECK (timings <@ ARRAY['morning','noon','evening','bedtime']::text[] AND array_position(timings, NULL) IS NULL),
                CONSTRAINT ck_usage_times_per_day CHECK (times_per_day BETWEEN 1 AND 24),
                CONSTRAINT ck_usage_timings_count CHECK (cardinality(timings) = 0 OR (times_per_day IS NOT NULL AND times_per_day = cardinality(timings))),
                CONSTRAINT ck_usage_duration_kind CHECK (duration_kind IN ('days','times')),
                CONSTRAINT fk_usage_release FOREIGN KEY (tenant_id, release_id, release_kind) REFERENCES orders.master_release (tenant_id, id, kind) ON DELETE RESTRICT
            );
            """);

        // ---- 処方（5.3節） ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.prescription (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                encounter_id uuid NOT NULL,
                author uuid NOT NULL,
                copied_from_version_id uuid,
                created_at timestamptz NOT NULL DEFAULT now(),
                create_request_id uuid NOT NULL,
                CONSTRAINT pk_prescription PRIMARY KEY (id),
                CONSTRAINT ak_prescription_tenant_id_id UNIQUE (tenant_id, id),
                CONSTRAINT ak_prescription_tenant_id_id_patient_id UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ak_prescription_request UNIQUE (tenant_id, author, create_request_id)
            );
            CREATE INDEX ix_prescription_tenant_id_encounter_id ON orders.prescription (tenant_id, encounter_id);
            CREATE INDEX ix_prescription_tenant_id_patient_id ON orders.prescription (tenant_id, patient_id);

            CREATE TABLE orders.prescription_content (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                prescription_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                dispensing text NOT NULL,
                complete boolean NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                created_by uuid NOT NULL,
                CONSTRAINT pk_prescription_content PRIMARY KEY (id),
                CONSTRAINT ck_prescription_content_dispensing CHECK (dispensing IN ('outside','inside')),
                CONSTRAINT ak_prescription_content_for_draft UNIQUE (tenant_id, id, prescription_id, patient_id),
                CONSTRAINT ak_prescription_content_for_version UNIQUE (tenant_id, id, prescription_id, patient_id, complete),
                CONSTRAINT ak_prescription_content_for_line UNIQUE (tenant_id, id, complete),
                CONSTRAINT fk_prescription_content_prescription FOREIGN KEY (tenant_id, prescription_id, patient_id)
                    REFERENCES orders.prescription (tenant_id, id, patient_id) ON DELETE RESTRICT
            );

            CREATE TABLE orders.prescription_line (
                tenant_id uuid NOT NULL,
                content_id uuid NOT NULL,
                content_complete boolean NOT NULL,
                line_no smallint NOT NULL,
                drug_release_id uuid NOT NULL,
                drug_code text NOT NULL,
                drug_name text NOT NULL,
                dose_mode text,
                dose_amount numeric(14,4),
                dose_unit text,
                dose_substance text,
                dose_unit_decimals smallint,
                dose_per text,
                usage_release_id uuid,
                usage_code text,
                duration_kind text,
                duration_value integer,
                note text NOT NULL,
                CONSTRAINT pk_prescription_line PRIMARY KEY (tenant_id, content_id, line_no),
                CONSTRAINT ak_prescription_line_for_timing UNIQUE (tenant_id, content_id, line_no, dose_mode, dose_unit_decimals),
                CONSTRAINT ck_prescription_line_line_no CHECK (line_no BETWEEN 1 AND 50),
                CONSTRAINT ck_prescription_line_drug_name CHECK (char_length(drug_name) BETWEEN 1 AND 200),
                CONSTRAINT ck_prescription_line_dose_mode CHECK (dose_mode IN ('uniform','per_timing')),
                CONSTRAINT ck_prescription_line_dose_amount CHECK (dose_amount > 0),
                CONSTRAINT ck_prescription_line_dose_amount_decimals CHECK (dose_amount = round(dose_amount, dose_unit_decimals)),
                CONSTRAINT ck_prescription_line_dose_substance CHECK (dose_substance IN ('product','ingredient')),
                CONSTRAINT ck_prescription_line_dose_per CHECK (dose_per IN ('once','daily')),
                CONSTRAINT ck_prescription_line_dose_set CHECK (
                    (dose_mode IS NULL AND dose_amount IS NULL AND dose_unit IS NULL AND dose_substance IS NULL AND dose_unit_decimals IS NULL AND dose_per IS NULL)
                    OR (dose_mode IS NOT DISTINCT FROM 'uniform' AND dose_amount IS NOT NULL AND dose_unit IS NOT NULL AND dose_substance IS NOT NULL
                        AND dose_unit_decimals IS NOT NULL AND dose_per IS NOT NULL)
                    OR (dose_mode IS NOT DISTINCT FROM 'per_timing' AND dose_amount IS NULL AND dose_unit IS NOT NULL AND dose_substance IS NOT NULL
                        AND dose_unit_decimals IS NOT NULL AND dose_per IS NOT DISTINCT FROM 'once')),
                CONSTRAINT ck_prescription_line_usage_set CHECK (
                    (usage_release_id IS NULL) = (usage_code IS NULL) AND (usage_code IS NULL) = (duration_kind IS NULL) AND (duration_kind IS NULL) = (duration_value IS NULL)),
                CONSTRAINT ck_prescription_line_duration_kind CHECK (duration_kind IN ('days','times')),
                CONSTRAINT ck_prescription_line_duration_value CHECK (duration_value BETWEEN 1 AND 999),
                CONSTRAINT ck_prescription_line_complete CHECK (NOT content_complete OR (dose_mode IS NOT NULL AND usage_code IS NOT NULL AND duration_value IS NOT NULL)),
                CONSTRAINT ck_prescription_line_note CHECK (char_length(note) <= 200),
                CONSTRAINT fk_prescription_line_content FOREIGN KEY (tenant_id, content_id, content_complete)
                    REFERENCES orders.prescription_content (tenant_id, id, complete) ON DELETE RESTRICT,
                CONSTRAINT fk_prescription_line_drug FOREIGN KEY (tenant_id, drug_release_id, drug_code)
                    REFERENCES orders.drug (tenant_id, release_id, code) ON DELETE RESTRICT,
                CONSTRAINT fk_prescription_line_drug_unit FOREIGN KEY (tenant_id, drug_release_id, drug_code, dose_unit, dose_substance, dose_unit_decimals)
                    REFERENCES orders.drug_unit (tenant_id, release_id, drug_code, unit_code, substance, decimals) ON DELETE RESTRICT,
                CONSTRAINT fk_prescription_line_usage FOREIGN KEY (tenant_id, usage_release_id, usage_code, duration_kind)
                    REFERENCES orders.usage (tenant_id, release_id, code, duration_kind) ON DELETE RESTRICT
            );

            CREATE TABLE orders.prescription_line_timing_dose (
                tenant_id uuid NOT NULL,
                content_id uuid NOT NULL,
                line_no smallint NOT NULL,
                line_dose_mode text NOT NULL,
                unit_decimals smallint NOT NULL,
                timing text NOT NULL,
                amount numeric(14,4) NOT NULL,
                CONSTRAINT pk_prescription_line_timing_dose PRIMARY KEY (tenant_id, content_id, line_no, timing),
                CONSTRAINT ck_prescription_line_timing_dose_mode CHECK (line_dose_mode = 'per_timing'),
                CONSTRAINT ck_prescription_line_timing_dose_timing CHECK (timing IN ('morning','noon','evening','bedtime')),
                CONSTRAINT ck_prescription_line_timing_dose_amount CHECK (amount > 0),
                CONSTRAINT ck_prescription_line_timing_dose_decimals CHECK (amount = round(amount, unit_decimals)),
                CONSTRAINT fk_prescription_line_timing_dose_line FOREIGN KEY (tenant_id, content_id, line_no, line_dose_mode, unit_decimals)
                    REFERENCES orders.prescription_line (tenant_id, content_id, line_no, dose_mode, dose_unit_decimals) ON DELETE RESTRICT
            );

            CREATE TABLE orders.prescription_version (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                prescription_id uuid NOT NULL,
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
                acknowledged_note_lines smallint[] NOT NULL DEFAULT '{}',
                CONSTRAINT pk_prescription_version PRIMARY KEY (id),
                CONSTRAINT ak_prescription_version_tenant_id_id UNIQUE (tenant_id, id),
                CONSTRAINT ak_prescription_version_tenant_id_id_patient_id UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ak_prescription_version_tenant_id_id_prescription_id UNIQUE (tenant_id, id, prescription_id),
                CONSTRAINT ak_prescription_version_number UNIQUE (tenant_id, prescription_id, version_number),
                CONSTRAINT ak_prescription_version_request UNIQUE (tenant_id, finalized_by, finalize_request_id),
                CONSTRAINT ck_prescription_version_version_number CHECK (version_number >= 1),
                CONSTRAINT ck_prescription_version_supersedes CHECK ((version_number = 1) = (supersedes_version_id IS NULL)),
                CONSTRAINT ck_prescription_version_correction_reason CHECK (
                    (version_number = 1 AND correction_reason IS NULL)
                    OR (version_number > 1 AND correction_reason IS NOT NULL AND length(btrim(correction_reason)) BETWEEN 1 AND 500)),
                CONSTRAINT ck_prescription_version_content_complete CHECK (content_complete),
                CONSTRAINT ck_prescription_version_finalized_by_author CHECK (finalized_by = author),
                CONSTRAINT ck_prescription_version_finalized_from_revision CHECK (finalized_from_revision >= 1),
                CONSTRAINT ck_prescription_version_acknowledged_note_lines CHECK (array_position(acknowledged_note_lines, NULL) IS NULL),
                CONSTRAINT fk_prescription_version_prescription FOREIGN KEY (tenant_id, prescription_id, patient_id)
                    REFERENCES orders.prescription (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_prescription_version_content FOREIGN KEY (tenant_id, content_id, prescription_id, patient_id, content_complete)
                    REFERENCES orders.prescription_content (tenant_id, id, prescription_id, patient_id, complete) ON DELETE RESTRICT,
                CONSTRAINT fk_prescription_version_supersedes FOREIGN KEY (tenant_id, supersedes_version_id, prescription_id)
                    REFERENCES orders.prescription_version (tenant_id, id, prescription_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_prescription_version_tenant_id_patient_id ON orders.prescription_version (tenant_id, patient_id);
            CREATE INDEX ix_prescription_version_tenant_id_content_id ON orders.prescription_version (tenant_id, content_id);

            -- 写した元は同じ患者の確定した版だけ（REQ-403 の4・5、CASE-01-S1。別の患者の版を写した処方は DB が拒む）
            ALTER TABLE orders.prescription ADD CONSTRAINT fk_prescription_copied_from FOREIGN KEY (tenant_id, copied_from_version_id, patient_id)
                REFERENCES orders.prescription_version (tenant_id, id, patient_id) ON DELETE RESTRICT;

            CREATE TABLE orders.prescription_draft (
                tenant_id uuid NOT NULL,
                prescription_id uuid NOT NULL,
                version_number integer NOT NULL,
                patient_id uuid NOT NULL,
                author uuid NOT NULL,
                content_id uuid NOT NULL,
                revision integer NOT NULL,
                last_drafted_at timestamptz NOT NULL,
                finalized_version_id uuid,
                discarded_at timestamptz,
                discarded_by uuid,
                CONSTRAINT pk_prescription_draft PRIMARY KEY (tenant_id, prescription_id, version_number),
                CONSTRAINT ck_prescription_draft_version_number CHECK (version_number >= 1),
                CONSTRAINT ck_prescription_draft_revision CHECK (revision >= 1),
                CONSTRAINT ck_prescription_draft_discarded CHECK ((discarded_at IS NULL) = (discarded_by IS NULL)),
                CONSTRAINT ck_prescription_draft_finalized_or_discarded CHECK (finalized_version_id IS NULL OR discarded_at IS NULL),
                CONSTRAINT fk_prescription_draft_prescription FOREIGN KEY (tenant_id, prescription_id, patient_id)
                    REFERENCES orders.prescription (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_prescription_draft_content FOREIGN KEY (tenant_id, content_id, prescription_id, patient_id)
                    REFERENCES orders.prescription_content (tenant_id, id, prescription_id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_prescription_draft_finalized_version FOREIGN KEY (tenant_id, finalized_version_id, prescription_id)
                    REFERENCES orders.prescription_version (tenant_id, id, prescription_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_prescription_draft_tenant_id_content_id ON orders.prescription_draft (tenant_id, content_id);
            """);

        // 下書きが誰の（どの医療機関・どの処方・どの版・どの患者・どの書き手の）ものかを決める列は書き換えさせない（5.1節。記録と同じ形）。
        // 確定・破棄の印は NULL から値へ一度だけ入れられる（13節の12）。文言に行の値を入れない（13節の23）。
        migrationBuilder.Sql("""
            CREATE FUNCTION orders.prescription_draft_keep_identity() RETURNS trigger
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
            CREATE TRIGGER prescription_draft_keep_identity
            BEFORE UPDATE ON orders.prescription_draft
            FOR EACH ROW EXECUTE FUNCTION orders.prescription_draft_keep_identity();
            """);

        // 下書きか確定した版が既に指している中身には、行も時点ごとの量も足させない（5.3節。REQ-404 の2の「DBでも」）。
        // 中身は追記だけだが、行は別の表なので、INSERT だけで確定した処方に薬や時点を足せてしまう（#449 のコードのレビューの必須1）。
        // 正しい流れは「中身 → 行 → 時点ごとの量 → 下書きの差し替え・版」の順に書くので、この守りに当たらない。文言に行の値を入れない。
        // AFTER の行のトリガーにして、値の CHECK と外部キー（名前の順で先に動く）の拒否を先に出す（どの守りで止まったかを試験で見分けられるように）。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.prescription_content_sealed() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM orders.prescription_draft d WHERE d.tenant_id = NEW.tenant_id AND d.content_id = NEW.content_id)
                   OR EXISTS (SELECT 1 FROM orders.prescription_version v WHERE v.tenant_id = NEW.tenant_id AND v.content_id = NEW.content_id) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.ContentSealedSqlState}}', MESSAGE = format('orders.%s：下書きか確定した版が指している中身には足せません（中身を新しく作る）', TG_TABLE_NAME);
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER prescription_line_content_sealed
            AFTER INSERT ON orders.prescription_line
            FOR EACH ROW EXECUTE FUNCTION orders.prescription_content_sealed();
            CREATE TRIGGER prescription_line_timing_dose_content_sealed
            AFTER INSERT ON orders.prescription_line_timing_dose
            FOR EACH ROW EXECUTE FUNCTION orders.prescription_content_sealed();
            """);

        // 読み込んだマスタの版の行は、所有者を含むどの役割からも書き換え・削除・TRUNCATE できない（3.2節、13節の18）。
        migrationBuilder.Sql("""
            CREATE FUNCTION orders.master_row_immutable() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                RAISE EXCEPTION USING ERRCODE = 'ZR002', MESSAGE = format('orders.%s の読み込んだ版の行は書き換え・削除できません（直すときは版を上げる）', TG_TABLE_NAME);
            END
            $$;
            """);
        foreach (var table in ImmutableMasterTables)
        {
            migrationBuilder.Sql($"""
                CREATE TRIGGER {table}_immutable BEFORE UPDATE OR DELETE ON orders.{table} FOR EACH ROW EXECUTE FUNCTION orders.master_row_immutable();
                CREATE TRIGGER {table}_no_truncate BEFORE TRUNCATE ON orders.{table} FOR EACH STATEMENT EXECUTE FUNCTION orders.master_row_immutable();
                """);
        }

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
        foreach (var table in IsolatedTables)
        {
            migrationBuilder.EnableTenantIsolation("orders", table);
        }

        // 実行用の利用者の権限（5.1節の表）。表単位で与え、列単位の付与はしない。DELETE はどの表にも与えない。
        migrationBuilder.Sql("GRANT USAGE ON SCHEMA orders TO zero_app;");
        foreach (var table in MasterTables)
        {
            migrationBuilder.Sql($"GRANT SELECT ON orders.{table} TO zero_app;");
        }

        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.Sql($"GRANT SELECT, INSERT ON orders.{table} TO zero_app;");
        }

        migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON orders.prescription_draft TO zero_app;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS orders.prescription_draft;
            ALTER TABLE IF EXISTS orders.prescription DROP CONSTRAINT IF EXISTS fk_prescription_copied_from;
            DROP TABLE IF EXISTS orders.prescription_version;
            DROP TABLE IF EXISTS orders.prescription_line_timing_dose;
            DROP TABLE IF EXISTS orders.prescription_line;
            DROP TABLE IF EXISTS orders.prescription_content;
            DROP TABLE IF EXISTS orders.prescription;
            DROP TABLE IF EXISTS orders.usage;
            DROP TABLE IF EXISTS orders.drug_unit;
            DROP TABLE IF EXISTS orders.drug;
            DROP TABLE IF EXISTS orders.master_current;
            DROP TABLE IF EXISTS orders.master_release;
            DROP FUNCTION IF EXISTS orders.master_row_immutable();
            DROP FUNCTION IF EXISTS orders.prescription_draft_keep_identity();
            DROP FUNCTION IF EXISTS orders.prescription_content_sealed();
            """);
    }
}
