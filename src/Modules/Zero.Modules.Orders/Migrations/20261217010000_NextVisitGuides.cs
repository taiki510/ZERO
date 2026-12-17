using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 次回の目安と版の表（docs/specs/next-visit-guide.md 5.1・5.2節、#539、ADR-0051）と、Orders の設定の保存先（orders.setting・orders.setting_change。
/// care.setting・care.setting_change と同じ形。ADR-0014。設定 orders.next_visit_guide.overdue_after_days の置き場所）。
/// 表は SQL で作る（EF のモデルには載せない。<see cref="OrdersDbContext"/>）。目安には下書きを置かず、版は追記だけ（3.2節）。
/// 版の CHECK は 5.2 の式のまま（NULL になれる列で結果が NULL にならない形）。版の患者と基準の日は、目安の行への複合の外部キーで縛る（5.3 の1）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261217010000_NextVisitGuides")]
public sealed class NextVisitGuides : Migration
{
    /// <summary>医療機関で分ける表（この移行で足すすべての表）。</summary>
    private static readonly string[] IsolatedTables = ["next_visit_guide", "next_visit_guide_version", "setting", "setting_change"];

    /// <summary>追記だけの表（OrdersModule.AppendOnlyTables と同じ表）。</summary>
    private static readonly string[] AppendOnlyTables = ["next_visit_guide", "next_visit_guide_version", "setting_change"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.Sql("""
            CREATE TABLE orders.next_visit_guide (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                encounter_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                service_date date NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                created_by uuid NOT NULL,
                CONSTRAINT pk_next_visit_guide PRIMARY KEY (id),
                CONSTRAINT ak_next_visit_guide_tenant_id_id UNIQUE (tenant_id, id),
                CONSTRAINT ak_next_visit_guide_encounter UNIQUE (tenant_id, encounter_id),
                CONSTRAINT ak_next_visit_guide_patient_base UNIQUE (tenant_id, id, patient_id, service_date)
            );
            CREATE INDEX ix_next_visit_guide_tenant_id_patient_id_service_date ON orders.next_visit_guide (tenant_id, patient_id, service_date);

            CREATE TABLE orders.next_visit_guide_version (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                guide_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                base_date date NOT NULL,
                version_number integer NOT NULL,
                previous_version_number integer,
                previous_kind text,
                kind text NOT NULL,
                basis text,
                interval_count smallint,
                target_date date,
                memo text,
                removal_cause text,
                removal_reason text,
                request_id uuid NOT NULL,
                recorded_at timestamptz NOT NULL DEFAULT now(),
                recorded_by uuid NOT NULL,
                CONSTRAINT pk_next_visit_guide_version PRIMARY KEY (id),
                CONSTRAINT ak_next_visit_guide_version_number UNIQUE (tenant_id, guide_id, version_number),
                CONSTRAINT ak_next_visit_guide_version_number_kind UNIQUE (tenant_id, guide_id, version_number, kind),
                CONSTRAINT ak_next_visit_guide_version_request UNIQUE (tenant_id, recorded_by, request_id),
                CONSTRAINT ck_next_visit_guide_version_version_number CHECK (version_number >= 1),
                CONSTRAINT ck_next_visit_guide_version_kind CHECK (kind IN ('set','removed')),
                CONSTRAINT ck_next_visit_guide_version_basis CHECK (basis IN ('date','weeks','months')),
                CONSTRAINT ck_next_visit_guide_version_memo CHECK (memo IS NULL OR char_length(memo) BETWEEN 1 AND 500),
                CONSTRAINT ck_next_visit_guide_version_removal_cause CHECK (removal_cause IN ('mixup','withdrawn')),
                CONSTRAINT ck_next_visit_guide_version_removal_reason CHECK (removal_reason IS NULL OR char_length(removal_reason) BETWEEN 1 AND 200),
                CONSTRAINT ck_next_visit_guide_version_removal_reason_kind CHECK (removal_reason IS NULL OR kind = 'removed'),
                CONSTRAINT ck_next_visit_guide_version_chain CHECK (
                    (version_number = 1 AND previous_version_number IS NULL AND previous_kind IS NULL AND kind = 'set')
                    OR (version_number > 1 AND previous_version_number IS NOT NULL AND previous_kind IS NOT NULL
                        AND previous_version_number = version_number - 1)),
                CONSTRAINT ck_next_visit_guide_version_no_double_removal CHECK (kind = 'set' OR previous_kind = 'set'),
                CONSTRAINT ck_next_visit_guide_version_content CHECK (
                    (kind = 'set' AND removal_cause IS NULL AND basis IS NOT NULL AND target_date IS NOT NULL
                      AND target_date > base_date AND target_date <= base_date + 731
                      AND ((basis = 'date' AND interval_count IS NULL)
                        OR (basis = 'weeks' AND interval_count IS NOT NULL AND interval_count BETWEEN 1 AND 104
                            AND target_date = base_date + 7 * interval_count)
                        OR (basis = 'months' AND interval_count IS NOT NULL AND interval_count BETWEEN 1 AND 24
                            AND target_date = (base_date + make_interval(months => interval_count))::date)))
                    OR (kind = 'removed' AND removal_cause IS NOT NULL
                      AND basis IS NULL AND interval_count IS NULL AND target_date IS NULL AND memo IS NULL)),
                CONSTRAINT fk_next_visit_guide_version_guide FOREIGN KEY (tenant_id, guide_id, patient_id, base_date)
                    REFERENCES orders.next_visit_guide (tenant_id, id, patient_id, service_date) ON DELETE RESTRICT,
                CONSTRAINT fk_next_visit_guide_version_previous FOREIGN KEY (tenant_id, guide_id, previous_version_number, previous_kind)
                    REFERENCES orders.next_visit_guide_version (tenant_id, guide_id, version_number, kind) ON DELETE RESTRICT
            );
            CREATE INDEX ix_next_visit_guide_version_tenant_id_patient_id ON orders.next_visit_guide_version (tenant_id, patient_id);

            CREATE TABLE orders.setting (
                tenant_id uuid NOT NULL,
                key text NOT NULL,
                value jsonb,
                revision bigint NOT NULL,
                updated_at timestamptz NOT NULL,
                updated_by uuid NOT NULL,
                CONSTRAINT pk_setting PRIMARY KEY (tenant_id, key),
                CONSTRAINT ck_setting_key CHECK (key ~ '^orders\.[a-z0-9_.]{1,100}$'),
                CONSTRAINT ck_setting_revision CHECK (revision >= 1)
            );

            CREATE TABLE orders.setting_change (
                id uuid NOT NULL,
                tenant_id uuid NOT NULL,
                key text NOT NULL,
                revision bigint NOT NULL,
                old_value jsonb,
                value jsonb,
                reason text NOT NULL,
                changed_by uuid NOT NULL,
                changed_at timestamptz NOT NULL,
                CONSTRAINT pk_setting_change PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_setting_change_revision UNIQUE (tenant_id, key, revision),
                CONSTRAINT ck_setting_change_key CHECK (key ~ '^orders\.[a-z0-9_.]{1,100}$'),
                CONSTRAINT ck_setting_change_reason CHECK (char_length(btrim(reason)) BETWEEN 1 AND 500),
                CONSTRAINT ck_setting_change_revision CHECK (revision >= 1)
            );
            """);

        // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
        foreach (var table in IsolatedTables)
        {
            migrationBuilder.EnableTenantIsolation("orders", table);
        }

        // 実行用の利用者の権限（5.1節の表）。設定のいまの値だけ UPDATE を与える（care.setting と同じ）。
        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.Sql($"GRANT SELECT, INSERT ON orders.{table} TO zero_app;");
        }

        migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON orders.setting TO zero_app;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS orders.setting_change;
            DROP TABLE IF EXISTS orders.setting;
            DROP TABLE IF EXISTS orders.next_visit_guide_version;
            DROP TABLE IF EXISTS orders.next_visit_guide;
            """);
    }
}
