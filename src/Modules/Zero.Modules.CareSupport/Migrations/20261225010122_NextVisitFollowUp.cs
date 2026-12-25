using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.CareSupport.Migrations
{
    /// <summary>
    /// 次回の目安で拾った作業（condition_kind = next_visit_unbooked。docs/specs/next-visit-follow-up.md 6.1。#561）。前からある行は、足した列が NULL・false になるだけで、値は変えない
    /// （閉じた作業のトリガーは止めない。定数の既定値を持つ列の追加は、行の書き換えの扱いにならない）。前からある開いた作業の印は、次の抽出で決まる。
    /// 戻す（Down）ときに次回の目安の理由の行があれば、前の形の制約に反するので失敗し、何も変わらない（行を黙って消さない）。
    /// </summary>
    public partial class NextVisitFollowUp : Migration
    {
        private static readonly string[] TaskColumns = ["tenant_id", "task_id"];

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

            migrationBuilder.AddColumn<bool>(
                name: "visit_or_booking_found",
                schema: "care",
                table: "task",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "next_visit_overdue_days",
                schema: "care",
                table: "extraction_run",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_task_trigger_next_visit",
                schema: "care",
                table: "task_trigger",
                columns: TaskColumns,
                unique: true,
                filter: "condition_kind = 'next_visit_unbooked'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_trigger_basis",
                schema: "care",
                table: "task_trigger",
                sql: "reference_basis IN ('appointment','last_visit','no_visit_in_lookback','lab_order','next_visit_guide')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_trigger_condition",
                schema: "care",
                table: "task_trigger",
                sql: "condition_kind IN ('appointment_overdue','since_last_visit','lab_order_without_result','next_visit_unbooked')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_trigger_guide_basis",
                schema: "care",
                table: "task_trigger",
                sql: "(condition_kind = 'next_visit_unbooked') = (reference_basis = 'next_visit_guide')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_trigger_reference",
                schema: "care",
                table: "task_trigger",
                sql: "(reference_basis IN ('appointment','last_visit','lab_order','next_visit_guide')) = (reference_ref IS NOT NULL) AND (reference_ref IS NULL OR reference_ref ~ '^[0-9A-Za-z][0-9A-Za-z:._-]{0,127}$')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_visit_found",
                schema: "care",
                table: "task",
                sql: "NOT visit_or_booking_found OR (kind = 'missed_visit_follow_up' AND last_match_state IS NOT NULL AND last_match_state IN ('matching','no_longer_matching'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_extraction_run_next_visit",
                schema: "care",
                table: "extraction_run",
                sql: "next_visit_overdue_days IS NULL OR next_visit_overdue_days BETWEEN 1 AND 365");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_task_trigger_next_visit",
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
                name: "ck_task_trigger_guide_basis",
                schema: "care",
                table: "task_trigger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_trigger_reference",
                schema: "care",
                table: "task_trigger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_visit_found",
                schema: "care",
                table: "task");

            migrationBuilder.DropCheckConstraint(
                name: "ck_extraction_run_next_visit",
                schema: "care",
                table: "extraction_run");

            migrationBuilder.DropColumn(
                name: "visit_or_booking_found",
                schema: "care",
                table: "task");

            migrationBuilder.DropColumn(
                name: "next_visit_overdue_days",
                schema: "care",
                table: "extraction_run");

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
                name: "ck_task_trigger_reference",
                schema: "care",
                table: "task_trigger",
                sql: "(reference_basis IN ('appointment','last_visit','lab_order')) = (reference_ref IS NOT NULL) AND (reference_ref IS NULL OR reference_ref ~ '^[0-9A-Za-z][0-9A-Za-z:._-]{0,127}$')");
        }
    }
}
