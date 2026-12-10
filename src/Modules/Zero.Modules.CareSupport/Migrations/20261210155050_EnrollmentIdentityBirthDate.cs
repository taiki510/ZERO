using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.CareSupport.Migrations
{
    /// <inheritdoc />
    public partial class EnrollmentIdentityBirthDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_enrollment_source_state",
                schema: "care",
                table: "enrollment");

            migrationBuilder.AddColumn<DateOnly>(
                name: "identity_birth_date",
                schema: "care",
                table: "enrollment",
                type: "date",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_enrollment_source_state",
                schema: "care",
                table: "enrollment",
                sql: "last_source_state IS NULL OR last_source_state IN ('readable','not_found','ambiguous','inactive','deceased','key_system_mismatch','malformed','identity_mismatch','identity_unconfirmed')");

            // 本人の照らしの値（identity_birth_date。care-followup.md 5.2・5.3節）は、登録のときに入れたら書き換えない（#587）。
            // 連携元の値が変わっても、アプリの誤りがあっても、取り違えに気づくための値が消えない・すり替わらないようにする。NULL から値への書き換えも拒む
            // （古い登録へ遡って埋めるには、その時点で鍵が正しい人を指していたことを確かめ直す必要がある。tenant-export.md 17.2 の (3)）。
            // 新しい行の NULL は DB では拒まない：書き出し・取り込み（#560）が、この列を足す前の登録（NULL）をそのまま入れ直すため。
            // 新しい登録では必ず入れることはアプリ（POST /enrollments の confirmedBirthDate が必須）が守る。
            // 関数の形は InitialCareSupport と同じ（SECURITY INVOKER、zero_app に EXECUTE を与えない、文言に値を入れない）。
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION care.enrollment_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF OLD.status <> 'active' THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC003', MESSAGE = 'care.enrollment の終えた登録は書き換えられません';
                    END IF;
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.id IS DISTINCT FROM OLD.id
                       OR NEW.patient_key_system IS DISTINCT FROM OLD.patient_key_system OR NEW.patient_key_value IS DISTINCT FROM OLD.patient_key_value
                       OR NEW.program IS DISTINCT FROM OLD.program OR NEW.started_at IS DISTINCT FROM OLD.started_at OR NEW.started_by IS DISTINCT FROM OLD.started_by
                       OR NEW.identity_birth_date IS DISTINCT FROM OLD.identity_birth_date THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC004', MESSAGE = 'care.enrollment の誰の登録か・始めた記録・本人の照らしの値は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 戻すと本人の照らしの状態（identity_mismatch・identity_unconfirmed）の行は CHECK に合わず、戻しは失敗する（読めない登録を黙って別の状態にしない）。
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION care.enrollment_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF OLD.status <> 'active' THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC003', MESSAGE = 'care.enrollment の終えた登録は書き換えられません';
                    END IF;
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.id IS DISTINCT FROM OLD.id
                       OR NEW.patient_key_system IS DISTINCT FROM OLD.patient_key_system OR NEW.patient_key_value IS DISTINCT FROM OLD.patient_key_value
                       OR NEW.program IS DISTINCT FROM OLD.program OR NEW.started_at IS DISTINCT FROM OLD.started_at OR NEW.started_by IS DISTINCT FROM OLD.started_by THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZC004', MESSAGE = 'care.enrollment の誰の登録か・始めた記録は書き換えられません';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_enrollment_source_state",
                schema: "care",
                table: "enrollment");

            migrationBuilder.DropColumn(
                name: "identity_birth_date",
                schema: "care",
                table: "enrollment");

            migrationBuilder.AddCheckConstraint(
                name: "ck_enrollment_source_state",
                schema: "care",
                table: "enrollment",
                sql: "last_source_state IS NULL OR last_source_state IN ('readable','not_found','ambiguous','inactive','deceased','key_system_mismatch','malformed')");
        }
    }
}
