using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.CareSupport.Migrations
{
    /// <summary>
    /// 検査漏れの作業（kind = missed_lab_follow_up。docs/specs/missed-lab-follow-up.md 6節。#562）。既にある行は、足した列が NULL・0・false になるだけで、値は変えない
    /// （閉じた作業・終えた登録のトリガーは止めない。定数の既定値を持つ列の追加は、行の書き換えの扱いにならない）。
    /// 戻す（Down）ときに検査漏れの作業の行があれば、前の形の制約に反するので失敗し、何も変わらない（行を黙って消さない）。
    /// </summary>
    public partial class MissedLabFollowUp : Migration
    {
        private static readonly string[] ReasonOrderColumns = ["tenant_id", "task_id", "reference_ref"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_task_trigger_basis",
                schema: "care",
                table: "task_trigger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_trigger_condition",
                schema: "care",
                table: "task_trigger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_trigger_reference",
                schema: "care",
                table: "task_trigger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_fingerprint",
                schema: "care",
                table: "task");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_kind",
                schema: "care",
                table: "task");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task");

            migrationBuilder.AlterColumn<string>(
                name: "fact_fingerprint",
                schema: "care",
                table: "task",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<bool>(
                name: "lab_reasons_resolved",
                schema: "care",
                table: "task",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "lab_uncovered_count",
                schema: "care",
                table: "task",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "lab_already_open_count",
                schema: "care",
                table: "extraction_run",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "lab_created_count",
                schema: "care",
                table: "extraction_run",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "lab_not_matching_count",
                schema: "care",
                table: "extraction_run",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "lab_overdue_days",
                schema: "care",
                table: "extraction_run",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "lab_suppressed_count",
                schema: "care",
                table: "extraction_run",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "still_matching_closed_lab_task_id",
                schema: "care",
                table: "enrollment",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_task_trigger_lab_order",
                schema: "care",
                table: "task_trigger",
                columns: ReasonOrderColumns,
                unique: true,
                filter: "reference_basis = 'lab_order'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_trigger_basis",
                schema: "care",
                table: "task_trigger",
                sql: "reference_basis IN ('appointment','last_visit','no_visit_in_lookback','lab_order')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_trigger_condition",
                schema: "care",
                table: "task_trigger",
                sql: "condition_kind IN ('appointment_overdue','since_last_visit','lab_order_without_result')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_trigger_lab_basis",
                schema: "care",
                table: "task_trigger",
                sql: "(condition_kind = 'lab_order_without_result') = (reference_basis = 'lab_order')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_trigger_reference",
                schema: "care",
                table: "task_trigger",
                sql: "(reference_basis IN ('appointment','last_visit','lab_order')) = (reference_ref IS NOT NULL) AND (reference_ref IS NULL OR reference_ref ~ '^[0-9A-Za-z][0-9A-Za-z:._-]{0,127}$')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_fingerprint",
                schema: "care",
                table: "task",
                sql: "(kind = 'missed_visit_follow_up') = (fact_fingerprint IS NOT NULL) AND (fact_fingerprint IS NULL OR char_length(fact_fingerprint) BETWEEN 1 AND 400)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_kind",
                schema: "care",
                table: "task",
                sql: "kind IN ('missed_visit_follow_up','missed_lab_follow_up')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_lab_state",
                schema: "care",
                table: "task",
                sql: "lab_uncovered_count >= 0 AND (kind = 'missed_lab_follow_up' OR (lab_uncovered_count = 0 AND NOT lab_reasons_resolved)) AND (NOT lab_reasons_resolved OR last_match_state IS NOT DISTINCT FROM 'no_longer_matching') AND (outcome IS DISTINCT FROM 'lab_resolved' OR lab_reasons_resolved)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task",
                sql: "((status = 'done') = (outcome IS NOT NULL)) AND (outcome IS NULL OR outcome IN ('appointment_booked','transferred','unreachable','other','visit_confirmed','declined','lab_resolved'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_outcome_kind",
                schema: "care",
                table: "task",
                sql: "(outcome IS DISTINCT FROM 'lab_resolved' OR kind = 'missed_lab_follow_up') AND (outcome IS DISTINCT FROM 'visit_confirmed' OR kind = 'missed_visit_follow_up')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_extraction_run_lab",
                schema: "care",
                table: "extraction_run",
                sql: "(lab_overdue_days IS NULL OR lab_overdue_days BETWEEN 1 AND 180) AND lab_created_count >= 0 AND lab_already_open_count >= 0 AND lab_suppressed_count >= 0 AND lab_not_matching_count >= 0 AND ((lab_overdue_days IS NOT NULL AND outcome = 'completed') OR (lab_created_count = 0 AND lab_already_open_count = 0 AND lab_suppressed_count = 0 AND lab_not_matching_count = 0))");

            // 「閉じた後も」の列は、同じ登録の作業しか指せない（受診中断の列と同じ形。先の一意は StillMatchingTaskOfSameEnrollment で足してある）。
            // 取り込みは台帳を作業より先に入れるので、遅らせて照らす（EF Core は遅らせる外部キーを作れない）。
            // 2つの表の FORCE を外している間に足す：かかったままだと、既にある行の照らしに行が見えず、違反があっても追加が通る（#1019）。
            migrationBuilder.WithoutForcedRowSecurity("care", "task", """
                ALTER TABLE care.enrollment NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE care.enrollment ADD CONSTRAINT fk_enrollment_still_matching_closed_lab_task FOREIGN KEY (tenant_id, id, still_matching_closed_lab_task_id)
                  REFERENCES care.task (tenant_id, enrollment_id, id) DEFERRABLE INITIALLY DEFERRED;
                ALTER TABLE care.enrollment FORCE ROW LEVEL SECURITY;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE care.enrollment DROP CONSTRAINT fk_enrollment_still_matching_closed_lab_task;");

            migrationBuilder.DropIndex(
                name: "ux_task_trigger_lab_order",
                schema: "care",
                table: "task_trigger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_trigger_basis",
                schema: "care",
                table: "task_trigger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_trigger_condition",
                schema: "care",
                table: "task_trigger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_trigger_lab_basis",
                schema: "care",
                table: "task_trigger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_trigger_reference",
                schema: "care",
                table: "task_trigger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_fingerprint",
                schema: "care",
                table: "task");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_kind",
                schema: "care",
                table: "task");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_lab_state",
                schema: "care",
                table: "task");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_outcome_kind",
                schema: "care",
                table: "task");

            migrationBuilder.DropCheckConstraint(
                name: "ck_extraction_run_lab",
                schema: "care",
                table: "extraction_run");

            migrationBuilder.DropColumn(
                name: "lab_reasons_resolved",
                schema: "care",
                table: "task");

            migrationBuilder.DropColumn(
                name: "lab_uncovered_count",
                schema: "care",
                table: "task");

            migrationBuilder.DropColumn(
                name: "lab_already_open_count",
                schema: "care",
                table: "extraction_run");

            migrationBuilder.DropColumn(
                name: "lab_created_count",
                schema: "care",
                table: "extraction_run");

            migrationBuilder.DropColumn(
                name: "lab_not_matching_count",
                schema: "care",
                table: "extraction_run");

            migrationBuilder.DropColumn(
                name: "lab_overdue_days",
                schema: "care",
                table: "extraction_run");

            migrationBuilder.DropColumn(
                name: "lab_suppressed_count",
                schema: "care",
                table: "extraction_run");

            migrationBuilder.DropColumn(
                name: "still_matching_closed_lab_task_id",
                schema: "care",
                table: "enrollment");

            migrationBuilder.AlterColumn<string>(
                name: "fact_fingerprint",
                schema: "care",
                table: "task",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_trigger_basis",
                schema: "care",
                table: "task_trigger",
                sql: "reference_basis IN ('appointment','last_visit','no_visit_in_lookback')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_trigger_condition",
                schema: "care",
                table: "task_trigger",
                sql: "condition_kind IN ('appointment_overdue','since_last_visit')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_trigger_reference",
                schema: "care",
                table: "task_trigger",
                sql: "(reference_basis IN ('appointment','last_visit')) = (reference_ref IS NOT NULL) AND (reference_ref IS NULL OR reference_ref ~ '^[0-9A-Za-z][0-9A-Za-z:._-]{0,127}$')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_fingerprint",
                schema: "care",
                table: "task",
                sql: "char_length(fact_fingerprint) BETWEEN 1 AND 400");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_kind",
                schema: "care",
                table: "task",
                sql: "kind IN ('missed_visit_follow_up')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task",
                sql: "((status = 'done') = (outcome IS NOT NULL)) AND (outcome IS NULL OR outcome IN ('appointment_booked','transferred','unreachable','other','visit_confirmed','declined'))");
        }
    }
}
