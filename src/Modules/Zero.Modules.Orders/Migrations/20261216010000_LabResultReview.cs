using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 検査結果の表示と医師の確認の表（docs/specs/lab-results-review.md 5節、#534、ADR-0050）：報告の訂正、値の版（訂正から来る版2以降）、確認と確認の項目、
/// 取消の知らせの既読、拒んだ訂正の報告、取り込めていない訂正の知らせの既読。どれも追記だけ（アプリに UPDATE・DELETE を与えず、所有者を含めて書き換え・削除・TRUNCATE を
/// トリガーで拒む）。確認の患者・報告は結び付けの患者・報告と同じ、確認した値はその報告の値（複合の外部キー）。値の版と訂正の番号は欠けずに続く（トリガー）。
/// 取り消した結び付けに確認を足さない（トリガー）。NULL になれる列を含む CHECK は、NULL を当てた行で拒まれる形に書く（lessons「バックエンドとDB」の CHECK と NULL）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261216010000_LabResultReview")]
public sealed class LabResultReview : Migration
{
    /// <summary>この移行で足す表（すべて医療機関で分け、追記だけ。OrdersModule.AppendOnlyTables と同じ）。</summary>
    private static readonly string[] NewTables =
    [
        "lab_report_correction", "lab_result_review", "lab_result_review_item", "lab_result_unlink_ack", "lab_result_import_rejection_report",
        "lab_result_blocked_correction_ack",
    ];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        const string guard = OrdersModule.LabResultGuardSqlState;

        // ---- 取り込みの件数に訂正を足す（5.6） ----
        migrationBuilder.Sql("""
            ALTER TABLE orders.lab_result_import ADD COLUMN corrected_report_count integer NOT NULL DEFAULT 0;
            ALTER TABLE orders.lab_result_import ADD CONSTRAINT ck_lab_result_import_corrected_report_count CHECK (corrected_report_count >= 0);
            ALTER TABLE orders.lab_result_import DROP CONSTRAINT ck_lab_result_import_report_count;
            ALTER TABLE orders.lab_result_import ADD CONSTRAINT ck_lab_result_import_report_count
                CHECK (report_count = new_report_count + duplicate_report_count + corrected_report_count);
            """);

        // ---- 報告の訂正（5.2） ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.lab_report_correction (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                report_id uuid NOT NULL,
                revision_no smallint NOT NULL,
                import_id uuid NOT NULL,
                reported_on date NOT NULL,
                content_sha256 bytea NOT NULL,
                changed_item_count smallint NOT NULL,
                added_item_count smallint NOT NULL,
                CONSTRAINT pk_lab_report_correction PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_lab_report_correction_revision UNIQUE (tenant_id, report_id, revision_no),
                CONSTRAINT ak_lab_report_correction_content UNIQUE (tenant_id, report_id, content_sha256),
                CONSTRAINT ak_lab_report_correction_report UNIQUE (tenant_id, id, report_id),
                CONSTRAINT ck_lab_report_correction_revision_no CHECK (revision_no >= 2),
                CONSTRAINT ck_lab_report_correction_content_sha256 CHECK (octet_length(content_sha256) = 32),
                CONSTRAINT ck_lab_report_correction_counts CHECK (changed_item_count >= 0 AND added_item_count >= 0),
                CONSTRAINT fk_lab_report_correction_report FOREIGN KEY (tenant_id, report_id) REFERENCES orders.lab_report (tenant_id, id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_report_correction_import FOREIGN KEY (tenant_id, import_id) REFERENCES orders.lab_result_import (tenant_id, id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_report_correction_tenant_id_import_id ON orders.lab_report_correction (tenant_id, import_id);
            """);

        // ---- 値の版（5.3）：版2以降は訂正から来る。1つの訂正で同じ項目に2つの版を作らない ----
        migrationBuilder.Sql("""
            ALTER TABLE orders.lab_result DROP CONSTRAINT ck_lab_result_version_number;
            ALTER TABLE orders.lab_result ADD COLUMN correction_id uuid;
            ALTER TABLE orders.lab_result ADD CONSTRAINT ck_lab_result_version_number CHECK (version_number >= 1);
            ALTER TABLE orders.lab_result ADD CONSTRAINT ck_lab_result_version_correction CHECK (version_number = 1 OR correction_id IS NOT NULL);
            ALTER TABLE orders.lab_result ADD CONSTRAINT fk_lab_result_correction FOREIGN KEY (tenant_id, correction_id, report_id)
                REFERENCES orders.lab_report_correction (tenant_id, id, report_id) ON DELETE RESTRICT;
            CREATE UNIQUE INDEX ux_lab_result_correction_item ON orders.lab_result (tenant_id, report_id, item_code, correction_id) WHERE correction_id IS NOT NULL;
            """);

        // 版と改訂の番号の続き方（5.2・5.3）。文言に行の値を入れない。AFTER にして、CHECK・一意・外部キーの拒否を先に出す（結び付けの番号の守りと同じ形）。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.lab_result_version_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW.version_number < 1 THEN
                    RETURN NEW; -- CHECK (version_number >= 1) が拒む
                ELSIF NEW.version_number = 1 THEN
                    IF EXISTS (SELECT 1 FROM orders.lab_result x WHERE x.tenant_id = NEW.tenant_id AND x.report_id = NEW.report_id AND x.item_code = NEW.item_code
                                 AND x.id <> NEW.id) THEN
                        RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_result：版1の前に同じ項目の値があります';
                    END IF;
                ELSIF NOT EXISTS (SELECT 1 FROM orders.lab_result x WHERE x.tenant_id = NEW.tenant_id AND x.report_id = NEW.report_id AND x.item_code = NEW.item_code
                                    AND x.version_number = NEW.version_number - 1) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_result：値の版が欠けずに続いていません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_result_version_guard AFTER INSERT ON orders.lab_result FOR EACH ROW EXECUTE FUNCTION orders.lab_result_version_guard();

            CREATE FUNCTION orders.lab_report_correction_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW.revision_no < 2 THEN
                    RETURN NEW; -- CHECK (revision_no >= 2) が拒む
                ELSIF NEW.revision_no = 2 THEN
                    IF EXISTS (SELECT 1 FROM orders.lab_report_correction c WHERE c.tenant_id = NEW.tenant_id AND c.report_id = NEW.report_id AND c.id <> NEW.id) THEN
                        RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_report_correction：改訂2の前に訂正があります';
                    END IF;
                ELSIF NOT EXISTS (SELECT 1 FROM orders.lab_report_correction c WHERE c.tenant_id = NEW.tenant_id AND c.report_id = NEW.report_id
                                    AND c.revision_no = NEW.revision_no - 1) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_report_correction：改訂の番号が欠けずに続いていません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_report_correction_guard AFTER INSERT ON orders.lab_report_correction
            FOR EACH ROW EXECUTE FUNCTION orders.lab_report_correction_guard();
            """);

        // ---- 確認と確認の項目（5.4）。確認の患者・報告は結び付けの組、確認した値はその報告の値 ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.lab_result_review (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                link_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                report_id uuid NOT NULL,
                reviewed_by uuid NOT NULL,
                reviewed_at timestamptz NOT NULL DEFAULT now(),
                item_count smallint NOT NULL,
                request_id uuid NOT NULL,
                CONSTRAINT pk_lab_result_review PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_lab_result_review_request UNIQUE (tenant_id, reviewed_by, request_id),
                CONSTRAINT ak_lab_result_review_report UNIQUE (tenant_id, id, report_id),
                CONSTRAINT ak_lab_result_review_link_patient UNIQUE (tenant_id, id, link_id, patient_id),
                CONSTRAINT ck_lab_result_review_item_count CHECK (item_count >= 1),
                CONSTRAINT fk_lab_result_review_link_patient FOREIGN KEY (tenant_id, link_id, patient_id)
                    REFERENCES orders.lab_result_link (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_result_review_link_report FOREIGN KEY (tenant_id, link_id, report_id)
                    REFERENCES orders.lab_result_link (tenant_id, id, report_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_result_review_tenant_id_link_id ON orders.lab_result_review (tenant_id, link_id);
            CREATE INDEX ix_lab_result_review_tenant_id_report_id ON orders.lab_result_review (tenant_id, report_id);

            CREATE TABLE orders.lab_result_review_item (
                tenant_id uuid NOT NULL,
                review_id uuid NOT NULL,
                result_id uuid NOT NULL,
                report_id uuid NOT NULL,
                CONSTRAINT pk_lab_result_review_item PRIMARY KEY (tenant_id, review_id, result_id),
                CONSTRAINT fk_lab_result_review_item_review FOREIGN KEY (tenant_id, review_id, report_id)
                    REFERENCES orders.lab_result_review (tenant_id, id, report_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_result_review_item_result FOREIGN KEY (tenant_id, result_id, report_id)
                    REFERENCES orders.lab_result (tenant_id, id, report_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_result_review_item_tenant_id_result_id ON orders.lab_result_review_item (tenant_id, result_id);
            """);

        // 取り消した結び付けに確認を足さない（5.4。アプリの 409 の最後の守り）。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.lab_result_review_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = NEW.tenant_id AND u.link_id = NEW.link_id) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_result_review：取り消した結び付けには確認を足せません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_result_review_guard BEFORE INSERT ON orders.lab_result_review FOR EACH ROW EXECUTE FUNCTION orders.lab_result_review_guard();
            """);

        // ---- 取消の知らせの既読（5.5） ----
        migrationBuilder.Sql("""
            ALTER TABLE orders.lab_result_unlink ADD CONSTRAINT ak_lab_result_unlink_patient UNIQUE (tenant_id, link_id, patient_id);

            CREATE TABLE orders.lab_result_unlink_ack (
                tenant_id uuid NOT NULL,
                link_id uuid NOT NULL,
                staff_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                acked_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_lab_result_unlink_ack PRIMARY KEY (tenant_id, link_id, staff_id),
                CONSTRAINT ak_lab_result_unlink_ack_request UNIQUE (tenant_id, staff_id, request_id),
                CONSTRAINT fk_lab_result_unlink_ack_unlink FOREIGN KEY (tenant_id, link_id, patient_id)
                    REFERENCES orders.lab_result_unlink (tenant_id, link_id, patient_id) ON DELETE RESTRICT
            );
            """);

        // ---- 拒んだ訂正の報告と、取り込めていない訂正の知らせの既読（5.7） ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.lab_result_import_rejection_report (
                tenant_id uuid NOT NULL,
                rejection_id uuid NOT NULL,
                report_id uuid NOT NULL,
                reason text NOT NULL,
                content_sha256 bytea NOT NULL,
                CONSTRAINT pk_lab_result_import_rejection_report PRIMARY KEY (tenant_id, rejection_id, report_id),
                CONSTRAINT ck_lab_result_import_rejection_report_reason CHECK (reason IN ('identity-changed', 'item-missing', 'date-regressed', 'blocked-by-other')),
                CONSTRAINT ck_lab_result_import_rejection_report_content_sha256 CHECK (octet_length(content_sha256) = 32),
                CONSTRAINT fk_lab_result_import_rejection_report_rejection FOREIGN KEY (tenant_id, rejection_id)
                    REFERENCES orders.lab_result_import_rejection (tenant_id, id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_result_import_rejection_report_report FOREIGN KEY (tenant_id, report_id)
                    REFERENCES orders.lab_report (tenant_id, id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_result_import_rejection_report_tenant_id_report_id ON orders.lab_result_import_rejection_report (tenant_id, report_id);

            CREATE TABLE orders.lab_result_blocked_correction_ack (
                tenant_id uuid NOT NULL,
                rejection_id uuid NOT NULL,
                report_id uuid NOT NULL,
                staff_id uuid NOT NULL,
                link_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                acked_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_lab_result_blocked_correction_ack PRIMARY KEY (tenant_id, rejection_id, report_id, staff_id),
                CONSTRAINT ak_lab_result_blocked_correction_ack_request UNIQUE (tenant_id, staff_id, request_id),
                CONSTRAINT fk_lab_result_blocked_correction_ack_report FOREIGN KEY (tenant_id, rejection_id, report_id)
                    REFERENCES orders.lab_result_import_rejection_report (tenant_id, rejection_id, report_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_result_blocked_correction_ack_link FOREIGN KEY (tenant_id, link_id, patient_id)
                    REFERENCES orders.lab_result_link (tenant_id, id, patient_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_result_blocked_correction_ack_tenant_id_report_id ON orders.lab_result_blocked_correction_ack (tenant_id, report_id);
            """);

        // 追記だけ（#533 の関数を使う）。
        foreach (var table in NewTables)
        {
            migrationBuilder.Sql($"""
                CREATE TRIGGER {table}_immutable BEFORE UPDATE OR DELETE ON orders.{table} FOR EACH ROW EXECUTE FUNCTION orders.lab_result_row_immutable();
                CREATE TRIGGER {table}_no_truncate BEFORE TRUNCATE ON orders.{table} FOR EACH STATEMENT EXECUTE FUNCTION orders.lab_result_row_immutable();
                """);
            migrationBuilder.EnableTenantIsolation("orders", table);
            migrationBuilder.Sql($"GRANT SELECT, INSERT ON orders.{table} TO zero_app;");
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS orders.lab_result_blocked_correction_ack;
            DROP TABLE IF EXISTS orders.lab_result_import_rejection_report;
            DROP TABLE IF EXISTS orders.lab_result_unlink_ack;
            ALTER TABLE orders.lab_result_unlink DROP CONSTRAINT IF EXISTS ak_lab_result_unlink_patient;
            DROP TABLE IF EXISTS orders.lab_result_review_item;
            DROP TABLE IF EXISTS orders.lab_result_review;
            DROP FUNCTION IF EXISTS orders.lab_result_review_guard();
            DROP TRIGGER IF EXISTS lab_result_version_guard ON orders.lab_result;
            DROP FUNCTION IF EXISTS orders.lab_result_version_guard();
            DROP INDEX IF EXISTS orders.ux_lab_result_correction_item;
            ALTER TABLE orders.lab_result DROP CONSTRAINT IF EXISTS fk_lab_result_correction;
            ALTER TABLE orders.lab_result DROP CONSTRAINT IF EXISTS ck_lab_result_version_correction;
            ALTER TABLE orders.lab_result DROP CONSTRAINT IF EXISTS ck_lab_result_version_number;
            ALTER TABLE orders.lab_result DROP COLUMN IF EXISTS correction_id;
            ALTER TABLE orders.lab_result ADD CONSTRAINT ck_lab_result_version_number CHECK (version_number = 1);
            DROP TABLE IF EXISTS orders.lab_report_correction;
            DROP FUNCTION IF EXISTS orders.lab_report_correction_guard();
            ALTER TABLE orders.lab_result_import DROP CONSTRAINT IF EXISTS ck_lab_result_import_report_count;
            ALTER TABLE orders.lab_result_import ADD CONSTRAINT ck_lab_result_import_report_count CHECK (report_count = new_report_count + duplicate_report_count);
            ALTER TABLE orders.lab_result_import DROP CONSTRAINT IF EXISTS ck_lab_result_import_corrected_report_count;
            ALTER TABLE orders.lab_result_import DROP COLUMN IF EXISTS corrected_report_count;
            """);
    }
}
