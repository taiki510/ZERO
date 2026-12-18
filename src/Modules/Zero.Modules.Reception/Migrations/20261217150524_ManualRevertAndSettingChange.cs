using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Reception.Migrations
{
    /// <inheritdoc />
    public partial class ManualRevertAndSettingChange : Migration
    {
        private static readonly string[] ManualRequestColumns = ["tenant_id", "changed_by", "request_id"];

        private static readonly string[] SettingRevisionColumns = ["tenant_id", "key", "revision"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_cause",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_reason",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.AddColumn<Guid>(
                name: "request_id",
                schema: "reception",
                table: "encounter_status_change",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "setting_change",
                schema: "reception",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "text", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    old_value = table.Column<string>(type: "jsonb", nullable: true),
                    value = table.Column<string>(type: "jsonb", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_setting_change", x => x.id);
                    table.CheckConstraint("ck_setting_change_key", "key ~ '^reception\\.[a-z0-9_.]{1,100}$'");
                    table.CheckConstraint("ck_setting_change_reason", "char_length(btrim(reason)) BETWEEN 1 AND 500");
                    table.CheckConstraint("ck_setting_change_revision", "revision >= 1");
                });

            migrationBuilder.CreateIndex(
                name: "ux_encounter_status_change_manual_request",
                schema: "reception",
                table: "encounter_status_change",
                columns: ManualRequestColumns,
                unique: true,
                filter: "request_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_cause",
                schema: "reception",
                table: "encounter_status_change",
                sql: "cause IN ('accepted','examination_started','record_finalized','billing_submitted','settlement_confirmed','cancelled','preinterview_recorded','manual_revert')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_manual_revert",
                schema: "reception",
                table: "encounter_status_change",
                sql: "cause <> 'manual_revert' OR (from_status IS NOT NULL AND (from_status, to_status) IN (('pre_examined','accepted'), ('in_examination','accepted'), ('in_examination','pre_examined'), ('examination_finished','in_examination')))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_reason",
                schema: "reception",
                table: "encounter_status_change",
                sql: "(cause IN ('cancelled','manual_revert') AND reason IS NOT NULL AND char_length(btrim(reason, ' ' || chr(9) || chr(10) || chr(13) || chr(12288))) BETWEEN 1 AND 200) OR (cause NOT IN ('cancelled','manual_revert') AND reason IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_request_id",
                schema: "reception",
                table: "encounter_status_change",
                sql: "(cause = 'manual_revert') = (request_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ux_setting_change_key_revision",
                schema: "reception",
                table: "setting_change",
                columns: SettingRevisionColumns,
                unique: true);

            // 受付の設定の変更の記録（#545、reception-list-remaining.md 6.3）：医療機関ごとの分離（tenant-isolation.md 4.2節）と、
            // 実行用の利用者の権限（追記だけ。SELECT と INSERT。UPDATE・DELETE・TRUNCATE は与えない。確定版）。
            migrationBuilder.EnableTenantIsolation("reception", "setting_change");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON reception.setting_change TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "setting_change",
                schema: "reception");

            migrationBuilder.DropIndex(
                name: "ux_encounter_status_change_manual_request",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_cause",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_manual_revert",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_reason",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropCheckConstraint(
                name: "ck_encounter_status_change_request_id",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.DropColumn(
                name: "request_id",
                schema: "reception",
                table: "encounter_status_change");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_cause",
                schema: "reception",
                table: "encounter_status_change",
                sql: "cause IN ('accepted','examination_started','record_finalized','billing_submitted','settlement_confirmed','cancelled','preinterview_recorded')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_encounter_status_change_reason",
                schema: "reception",
                table: "encounter_status_change",
                sql: "(cause = 'cancelled' AND reason IS NOT NULL AND char_length(btrim(reason)) BETWEEN 1 AND 200) OR (cause <> 'cancelled' AND reason IS NULL)");
        }
    }
}
