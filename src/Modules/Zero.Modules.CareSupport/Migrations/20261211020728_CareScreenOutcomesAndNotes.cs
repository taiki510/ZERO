using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.CareSupport.Migrations
{
    /// <inheritdoc />
    public partial class CareScreenOutcomesAndNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // メモ必須の DB の CHECK は、この版で足した閉じ方「本人が受診を望まない」（declined）にだけ置く。
            // 「その他」の閉じ方・取消・連絡は、前の版の API がメモなしで受け付けていたので、前からある行と前の書き出し（版11）を
            // 移行・取り込みで止めないよう、新しく書く行だけをサーバーで確かめる（care-followup.md 12.11 の7、tenant-export.md 17.11）。
            migrationBuilder.DropCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_note_required",
                schema: "care",
                table: "task",
                sql: "close_note IS NOT NULL OR outcome IS DISTINCT FROM 'declined'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task",
                sql: "((status = 'done') = (outcome IS NOT NULL)) AND (outcome IS NULL OR outcome IN ('appointment_booked','transferred','unreachable','other','visit_confirmed','declined'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_task_note_required",
                schema: "care",
                table: "task");

            migrationBuilder.DropCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task");

            migrationBuilder.AddCheckConstraint(
                name: "ck_task_outcome",
                schema: "care",
                table: "task",
                sql: "((status = 'done') = (outcome IS NOT NULL)) AND (outcome IS NULL OR outcome IN ('appointment_booked','transferred','unreachable','other'))");
        }
    }
}
