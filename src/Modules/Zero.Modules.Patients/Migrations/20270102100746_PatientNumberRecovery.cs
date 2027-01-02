using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Patients.Migrations
{
    /// <summary>
    /// 患者番号を確かめた記録（#1643、docs/specs/db-backup-restore.md 6.3）。この回の行ができるまで、戻した環境・取り込んだ医療機関では新しい患者を登録できない。
    /// 番号が飛んだ理由にもなる。本体（番号の右端の検査用の数字を除いた数）で持ち、答えが「なし」なら NULL。回に外部キーは張らない（5.2）。表は EF のモデルに入れない。
    /// </summary>
    public partial class PatientNumberRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE TABLE patients.patient_number_recovery (
                    environment_event_id uuid NOT NULL,
                    tenant_id uuid NOT NULL,
                    previous_body bigint NOT NULL,
                    card_body bigint NULL,
                    paper_body bigint NULL,
                    previous_environment_body bigint NULL,
                    new_body bigint NOT NULL,
                    confirmed_by text NOT NULL,
                    confirmed_at timestamptz NOT NULL DEFAULT now(),
                    CONSTRAINT pk_patient_number_recovery PRIMARY KEY (environment_event_id, tenant_id),
                    CONSTRAINT ck_patient_number_recovery_bodies CHECK (
                        previous_body >= 0
                        AND new_body > previous_body
                        AND (card_body IS NULL OR new_body > card_body)
                        AND (paper_body IS NULL OR new_body > paper_body)
                        AND (previous_environment_body IS NULL OR new_body > previous_environment_body)),
                    CONSTRAINT ck_patient_number_recovery_confirmed_by CHECK (btrim(confirmed_by) <> '' AND char_length(confirmed_by) <= 100)
                );
                CREATE INDEX ix_patient_number_recovery_tenant_id ON patients.patient_number_recovery (tenant_id);
                """);
            migrationBuilder.Sql(
                """
                CREATE FUNCTION patients.patient_number_recovery_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION USING ERRCODE = 'ZE001', MESSAGE = 'patients.patient_number_recovery is append-only';
                END $$;
                CREATE TRIGGER patient_number_recovery_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON patients.patient_number_recovery
                    FOR EACH STATEMENT EXECUTE FUNCTION patients.patient_number_recovery_append_only();
                """);
            migrationBuilder.Sql("GRANT SELECT ON patients.patient_number_recovery TO zero_app;");
            migrationBuilder.EnableTenantIsolation("patients", "patient_number_recovery");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE patients.patient_number_recovery; DROP FUNCTION patients.patient_number_recovery_append_only();");
        }
    }
}
