using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Reception.Migrations
{
    /// <summary>受付の遷移の主体の種類（staff・system）。system は会計連携の背景の処理の送信が進めた行だけ（#434、ADR-0038 決定4）。</summary>
    public partial class EncounterStatusChangeActorKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "changed_by",
                schema: "reception",
                table: "encounter_status_change",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "changed_by_kind",
                schema: "reception",
                table: "encounter_status_change",
                type: "text",
                nullable: false,
                defaultValue: "staff");

            // 既存の行はすべて職員の遷移（ADR-0038 決定4）。列の既定値で埋める（行の書き換えではなく列の追加。billing-automation.md 8.2）。既定値は残す（システムの行は CHECK が職員の ID がないことを求めるので、種類の書き忘れは挿入で失敗する）。

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_changed_by",
                schema: "reception",
                table: "encounter_status_change",
                sql: "(changed_by_kind = 'staff') = (changed_by IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_changed_by_kind",
                schema: "reception",
                table: "encounter_status_change",
                sql: "changed_by_kind IN ('staff','system')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_system_cause",
                schema: "reception",
                table: "encounter_status_change",
                sql: "changed_by_kind = 'staff' OR cause = 'billing_submitted'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_changed_by",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_changed_by_kind",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_system_cause",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropColumn(
                name: "changed_by_kind",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.AlterColumn<Guid>(
                name: "changed_by",
                schema: "reception",
                table: "encounter_status_change",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
