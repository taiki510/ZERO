using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 病名のマスタ（kind = 'disease'）と、病名・中身・修飾語・確定した版の表（docs/specs/diseases.md 5節、#466）。表は SQL で作る（EF のモデルには載せない。<see cref="OrdersDbContext"/>）。
/// 複合の外部キーの列は非NULL（MATCH SIMPLE で確かめが飛ぶ穴を塞ぐ）。コード化と未コード化の片方だけの NULL は CHECK で拒む（lessons：CHECK は OR の片方が NULL だと素通りする）。
/// 病名の表は処方の表を参照しない（参照するのはマスタの表だけ。3.1節）。受付・患者のスキーマをまたぐ外部キーは張らない（受付と患者の組はアプリの照合と試験が受け持つ）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261209030000_Diseases")]
public sealed class Diseases : Migration
{
    /// <summary>医療機関で分ける表（この移行で足すすべての表）。</summary>
    private static readonly string[] IsolatedTables = ["disease_master", "disease_modifier_master", "disease", "disease_content", "disease_content_modifier", "disease_version"];

    /// <summary>マスタの表（zero_app は SELECT だけ。読み込んだ行はどの役割からも書き換え・削除・TRUNCATE できない）。</summary>
    private static readonly string[] MasterTables = ["disease_master", "disease_modifier_master"];

    /// <summary>追記だけの表（性格「確定版・保存期間あり」。OrdersModule.AppendOnlyTables と同じ表）。</summary>
    private static readonly string[] AppendOnlyTables = ["disease", "disease_content", "disease_content_modifier", "disease_version"];

    private const string Code = "'^[A-Za-z0-9_]{1,32}$'";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        // ---- マスタの版の種類に disease を足す（5.2節。既存の行は drug・usage だけなので違反しない） ----
        migrationBuilder.Sql("""
            ALTER TABLE orders.master_release DROP CONSTRAINT ck_master_release_kind;
            ALTER TABLE orders.master_release ADD CONSTRAINT ck_master_release_kind CHECK (kind IN ('drug','usage','disease'));
            ALTER TABLE orders.master_current DROP CONSTRAINT ck_master_current_kind;
            ALTER TABLE orders.master_current ADD CONSTRAINT ck_master_current_kind CHECK (kind IN ('drug','usage','disease'));
            """);

        // ---- 病名・修飾語のマスタ（5.2節）。架空の傷病名コードは未コード化の符号 0000999 と重ならない ----
        migrationBuilder.Sql($$"""
            CREATE TABLE orders.disease_master (
                tenant_id uuid NOT NULL,
                release_id uuid NOT NULL,
                release_kind text NOT NULL,
                code text NOT NULL,
                name text NOT NULL,
                name_kana text NOT NULL,
                claim_code text NOT NULL,
                available boolean NOT NULL,
                CONSTRAINT pk_disease_master PRIMARY KEY (tenant_id, release_id, code),
                CONSTRAINT ck_disease_master_release_kind CHECK (release_kind = 'disease'),
                CONSTRAINT ck_disease_master_code CHECK (code ~ {{Code}}),
                CONSTRAINT ck_disease_master_name CHECK (char_length(name) BETWEEN 1 AND 200),
                CONSTRAINT ck_disease_master_name_kana CHECK (char_length(name_kana) <= 200),
                CONSTRAINT ck_disease_master_claim_code CHECK (claim_code ~ '^[0-9]{7}$' AND claim_code <> '0000999'),
                CONSTRAINT fk_disease_master_release FOREIGN KEY (tenant_id, release_id, release_kind) REFERENCES orders.master_release (tenant_id, id, kind) ON DELETE RESTRICT
            );
            CREATE TABLE orders.disease_modifier_master (
                tenant_id uuid NOT NULL,
                release_id uuid NOT NULL,
                release_kind text NOT NULL,
                code text NOT NULL,
                name text NOT NULL,
                name_kana text NOT NULL,
                position text NOT NULL,
                claim_code text NOT NULL,
                available boolean NOT NULL,
                CONSTRAINT pk_disease_modifier_master PRIMARY KEY (tenant_id, release_id, code),
                CONSTRAINT ck_disease_modifier_master_release_kind CHECK (release_kind = 'disease'),
                CONSTRAINT ck_disease_modifier_master_code CHECK (code ~ {{Code}}),
                CONSTRAINT ck_disease_modifier_master_name CHECK (char_length(name) BETWEEN 1 AND 50),
                CONSTRAINT ck_disease_modifier_master_name_kana CHECK (char_length(name_kana) <= 200),
                CONSTRAINT ck_disease_modifier_master_position CHECK (position IN ('prefix','suffix')),
                CONSTRAINT ck_disease_modifier_master_claim_code CHECK (claim_code ~ '^[0-9]{4}$'),
                CONSTRAINT fk_disease_modifier_master_release FOREIGN KEY (tenant_id, release_id, release_kind) REFERENCES orders.master_release (tenant_id, id, kind) ON DELETE RESTRICT
            );
            """);

        // ---- 病名と版（5.3節） ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.disease (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                created_encounter_id uuid NOT NULL,
                created_by uuid NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                create_request_id uuid NOT NULL,
                CONSTRAINT pk_disease PRIMARY KEY (id),
                CONSTRAINT ak_disease_tenant_id_id_patient_id UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ak_disease_request UNIQUE (tenant_id, created_by, create_request_id)
            );
            CREATE INDEX ix_disease_tenant_id_patient_id ON orders.disease (tenant_id, patient_id);

            CREATE TABLE orders.disease_content (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                disease_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                disease_release_id uuid,
                disease_release_kind text NOT NULL,
                disease_code text,
                disease_name text NOT NULL,
                started_on date NOT NULL,
                suspected boolean NOT NULL,
                is_primary boolean NOT NULL,
                outcome text NOT NULL,
                outcome_on date,
                modifier_count smallint NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                created_by uuid NOT NULL,
                CONSTRAINT pk_disease_content PRIMARY KEY (id),
                CONSTRAINT ak_disease_content_for_version UNIQUE (tenant_id, id, disease_id, patient_id),
                CONSTRAINT ak_disease_content_tenant_id_id UNIQUE (tenant_id, id),
                CONSTRAINT ck_disease_content_release_kind CHECK (disease_release_kind = 'disease'),
                CONSTRAINT ck_disease_content_coded CHECK ((disease_release_id IS NULL) = (disease_code IS NULL)),
                CONSTRAINT ck_disease_content_name CHECK (char_length(disease_name) BETWEEN 1 AND 200),
                CONSTRAINT ck_disease_content_outcome CHECK (outcome IN ('none','cured','died','discontinued','transferred')),
                CONSTRAINT ck_disease_content_outcome_on CHECK ((outcome = 'none') = (outcome_on IS NULL)),
                CONSTRAINT ck_disease_content_outcome_after_start CHECK (outcome_on IS NULL OR outcome_on >= started_on),
                CONSTRAINT ck_disease_content_modifier_count CHECK (modifier_count BETWEEN 0 AND 20),
                CONSTRAINT fk_disease_content_disease FOREIGN KEY (tenant_id, disease_id, patient_id)
                    REFERENCES orders.disease (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_disease_content_master FOREIGN KEY (tenant_id, disease_release_id, disease_code)
                    REFERENCES orders.disease_master (tenant_id, release_id, code) ON DELETE RESTRICT
            );

            CREATE TABLE orders.disease_content_modifier (
                tenant_id uuid NOT NULL,
                content_id uuid NOT NULL,
                seq smallint NOT NULL,
                modifier_release_id uuid NOT NULL,
                modifier_release_kind text NOT NULL,
                modifier_code text NOT NULL,
                CONSTRAINT pk_disease_content_modifier PRIMARY KEY (tenant_id, content_id, seq),
                CONSTRAINT ck_disease_content_modifier_seq CHECK (seq BETWEEN 1 AND 20),
                CONSTRAINT ck_disease_content_modifier_release_kind CHECK (modifier_release_kind = 'disease'),
                CONSTRAINT fk_disease_content_modifier_content FOREIGN KEY (tenant_id, content_id)
                    REFERENCES orders.disease_content (tenant_id, id) ON DELETE RESTRICT,
                CONSTRAINT fk_disease_content_modifier_master FOREIGN KEY (tenant_id, modifier_release_id, modifier_code)
                    REFERENCES orders.disease_modifier_master (tenant_id, release_id, code) ON DELETE RESTRICT
            );

            CREATE TABLE orders.disease_version (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                disease_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                version_number integer NOT NULL,
                supersedes_version_id uuid,
                supersedes_version_number integer,
                change_kind text NOT NULL,
                correction_reason text,
                content_id uuid NOT NULL,
                encounter_id uuid NOT NULL,
                finalized_by uuid NOT NULL,
                finalized_at timestamptz NOT NULL DEFAULT now(),
                finalize_request_id uuid NOT NULL,
                patient_demographics_version integer NOT NULL,
                CONSTRAINT pk_disease_version PRIMARY KEY (id),
                CONSTRAINT ak_disease_version_for_supersedes UNIQUE (tenant_id, id, disease_id, version_number),
                CONSTRAINT ak_disease_version_number UNIQUE (tenant_id, disease_id, version_number),
                CONSTRAINT ak_disease_version_supersedes UNIQUE (tenant_id, supersedes_version_id),
                CONSTRAINT ak_disease_version_content UNIQUE (tenant_id, content_id),
                CONSTRAINT ak_disease_version_request UNIQUE (tenant_id, finalized_by, finalize_request_id),
                CONSTRAINT ck_disease_version_version_number CHECK (version_number >= 1),
                CONSTRAINT ck_disease_version_supersedes CHECK ((version_number = 1) = (supersedes_version_id IS NULL)),
                CONSTRAINT ck_disease_version_supersedes_pair CHECK ((supersedes_version_id IS NULL) = (supersedes_version_number IS NULL)),
                CONSTRAINT ck_disease_version_supersedes_number CHECK (supersedes_version_number IS NULL OR version_number = supersedes_version_number + 1),
                CONSTRAINT ck_disease_version_change_kind CHECK (change_kind IN ('added','outcome','updated','corrected')),
                CONSTRAINT ck_disease_version_added_first CHECK ((version_number = 1) = (change_kind = 'added')),
                CONSTRAINT ck_disease_version_correction_reason CHECK ((change_kind = 'corrected') = (correction_reason IS NOT NULL)),
                CONSTRAINT ck_disease_version_correction_reason_length CHECK (correction_reason IS NULL OR length(btrim(correction_reason)) BETWEEN 1 AND 500),
                CONSTRAINT fk_disease_version_disease FOREIGN KEY (tenant_id, disease_id, patient_id)
                    REFERENCES orders.disease (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_disease_version_content FOREIGN KEY (tenant_id, content_id, disease_id, patient_id)
                    REFERENCES orders.disease_content (tenant_id, id, disease_id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_disease_version_supersedes FOREIGN KEY (tenant_id, supersedes_version_id, disease_id, supersedes_version_number)
                    REFERENCES orders.disease_version (tenant_id, id, disease_id, version_number) ON DELETE RESTRICT
            );
            CREATE INDEX ix_disease_version_tenant_id_encounter_id ON orders.disease_version (tenant_id, encounter_id);
            CREATE INDEX ix_disease_version_tenant_id_patient_id ON orders.disease_version (tenant_id, patient_id);
            """);

        // 版が既に指している中身には修飾語を足させない（5.3節の封。処方の ZR003 と同じ形）。正しい流れは「中身 → 修飾語 → 版」の順に書くので当たらない。
        // 版の content_id は UNIQUE (tenant_id, content_id) の索引で引ける。AFTER の行のトリガーにして、値の CHECK と外部キーの拒否を先に出す。文言に行の値を入れない。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.disease_content_sealed() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM orders.disease_version v WHERE v.tenant_id = NEW.tenant_id AND v.content_id = NEW.content_id) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{OrdersModule.ContentSealedSqlState}}', MESSAGE = format('orders.%s：確定した版が指している中身には足せません（中身を新しく作る）', TG_TABLE_NAME);
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER disease_content_modifier_content_sealed
            AFTER INSERT ON orders.disease_content_modifier
            FOR EACH ROW EXECUTE FUNCTION orders.disease_content_sealed();
            """);

        // 読み込んだマスタの行は、所有者を含むどの役割からも書き換え・削除・TRUNCATE できない（処方のマスタと同じ関数 orders.master_row_immutable、ZR002）。
        foreach (var table in MasterTables)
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

        // 実行用の利用者の権限（5.1節の表）。UPDATE・DELETE はどの表にも与えない（同時の変更は勧告ロックで並べる。6.0節）。
        foreach (var table in MasterTables)
        {
            migrationBuilder.Sql($"GRANT SELECT ON orders.{table} TO zero_app;");
        }

        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.Sql($"GRANT SELECT, INSERT ON orders.{table} TO zero_app;");
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS orders.disease_version;
            DROP TABLE IF EXISTS orders.disease_content_modifier;
            DROP TABLE IF EXISTS orders.disease_content;
            DROP TABLE IF EXISTS orders.disease;
            DROP TABLE IF EXISTS orders.disease_modifier_master;
            DROP TABLE IF EXISTS orders.disease_master;
            DROP FUNCTION IF EXISTS orders.disease_content_sealed();
            DELETE FROM orders.master_current WHERE kind = 'disease';
            ALTER TABLE orders.master_current DROP CONSTRAINT ck_master_current_kind;
            ALTER TABLE orders.master_current ADD CONSTRAINT ck_master_current_kind CHECK (kind IN ('drug','usage'));
            ALTER TABLE orders.master_release DROP CONSTRAINT ck_master_release_kind;
            ALTER TABLE orders.master_release ADD CONSTRAINT ck_master_release_kind CHECK (kind IN ('drug','usage')) NOT VALID;
            """);
    }
}
