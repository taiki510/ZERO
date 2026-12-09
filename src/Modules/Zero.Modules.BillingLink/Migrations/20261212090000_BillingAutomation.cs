using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.BillingLink.Migrations
{
    /// <summary>
    /// 会計連携 BL-8（#434、docs/specs/billing-automation.md 8.2、ADR-0038 決定4）：台帳の行の主体の種類（送信・試行・結び付け・「会計待ち」の印の試み・照合の実行）と、
    /// 背景の処理の3つの表（確定と同時の送信の仕事・その終わり・自動の送り直しが止まった記録）。どれも確定版・保存期間あり・追記だけ（zero_app は SELECT・INSERT）。
    /// 主体の列は、列の既定値 'staff' で既存の行を埋める（行の書き換えではなく列の追加）。既定値は残す：職員の行を書く既存の口はこの列を書かなくてよく、自動の行は CHECK が「staff 以外の種類」と「職員の ID がない」の組を求めるので、種類を書き忘れた自動の行は挿入で失敗する。CHECK の右の項は NULL にならない形で書く。
    /// </summary>
    public partial class BillingAutomation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "linked_by",
                schema: "billing_link",
                table: "visit_link",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "linked_by_kind",
                schema: "billing_link",
                table: "visit_link",
                type: "text",
                nullable: false,
                defaultValue: "staff");

            migrationBuilder.AlterColumn<Guid>(
                name: "started_by",
                schema: "billing_link",
                table: "submission_attempt",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "started_by_kind",
                schema: "billing_link",
                table: "submission_attempt",
                type: "text",
                nullable: false,
                defaultValue: "staff");

            migrationBuilder.AlterColumn<Guid>(
                name: "requested_by",
                schema: "billing_link",
                table: "submission",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "requested_by_kind",
                schema: "billing_link",
                table: "submission",
                type: "text",
                nullable: false,
                defaultValue: "staff");

            migrationBuilder.AddCheckConstraint(
                name: "ck_visit_link_linked_by",
                schema: "billing_link",
                table: "visit_link",
                sql: "(linked_by_kind = 'staff') = (linked_by IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_visit_link_linked_by_kind",
                schema: "billing_link",
                table: "visit_link",
                sql: "linked_by_kind IN ('staff','auto_on_finalize','auto_terminal_busy_resend') AND (linked_by_kind = 'staff' OR owner = 'zero')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_submission_attempt_started_by",
                schema: "billing_link",
                table: "submission_attempt",
                sql: "(started_by_kind = 'staff') = (started_by IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_submission_attempt_started_by_kind",
                schema: "billing_link",
                table: "submission_attempt",
                sql: "started_by_kind IN ('staff','auto_on_finalize','auto_terminal_busy_resend') AND (started_by_kind <> 'auto_terminal_busy_resend' OR (mode = 'send' AND attempt_number >= 2))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_submission_requested_by",
                schema: "billing_link",
                table: "submission",
                sql: "(requested_by_kind = 'staff') = (requested_by IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_submission_requested_by_kind",
                schema: "billing_link",
                table: "submission",
                sql: "requested_by_kind IN ('staff','auto_on_finalize')");

            migrationBuilder.Sql("""

                -- 「会計待ち」の印の試み（自動の送信の受理の後にも付ける。表は SQL だけにある）。
                ALTER TABLE billing_link.awaiting_billing_mark ALTER COLUMN tried_by DROP NOT NULL;
                ALTER TABLE billing_link.awaiting_billing_mark ADD COLUMN tried_by_kind text NOT NULL DEFAULT 'staff';
                ALTER TABLE billing_link.awaiting_billing_mark ADD CONSTRAINT ck_awaiting_billing_mark_tried_by_kind
                  CHECK (tried_by_kind IN ('staff','auto_on_finalize','auto_terminal_busy_resend'));
                ALTER TABLE billing_link.awaiting_billing_mark ADD CONSTRAINT ck_awaiting_billing_mark_tried_by
                  CHECK ((tried_by_kind = 'staff') = (tried_by IS NOT NULL));

                -- 照合の実行の主体（10.2。#432 の申し送り）。
                ALTER TABLE billing_link.reconciliation_run ALTER COLUMN reconciled_by DROP NOT NULL;
                ALTER TABLE billing_link.reconciliation_run ADD COLUMN initiator text NOT NULL DEFAULT 'staff';
                ALTER TABLE billing_link.reconciliation_run ADD CONSTRAINT ck_reconciliation_run_initiator CHECK (initiator IN ('staff','scheduled'));
                ALTER TABLE billing_link.reconciliation_run ADD CONSTRAINT ck_reconciliation_run_reconciled_by CHECK ((initiator = 'staff') = (reconciled_by IS NOT NULL));

                -- 確定と同時の送信の仕事（8.2）。1つの受付に仕事は1つ。
                CREATE TABLE billing_link.auto_send_request (
                    tenant_id uuid NOT NULL,
                    id uuid NOT NULL,
                    encounter_id uuid NOT NULL,
                    patient_id uuid NOT NULL,
                    service_date date NOT NULL,
                    owner text NOT NULL,
                    visit_idempotency_key uuid NOT NULL,
                    medical_data_idempotency_key uuid NOT NULL,
                    detected_at timestamp with time zone NOT NULL DEFAULT now(),
                    CONSTRAINT pk_auto_send_request PRIMARY KEY (tenant_id, id),
                    CONSTRAINT ux_auto_send_request_encounter UNIQUE (tenant_id, encounter_id),
                    CONSTRAINT ck_auto_send_request_owner CHECK (owner IN ('zero','receipt_system'))
                );
                CREATE INDEX ix_auto_send_request_date ON billing_link.auto_send_request (tenant_id, service_date);

                -- 仕事の終わり（8.2）。仕事ごとに1つ。blocked のときだけ符号と種類を持つ。
                CREATE TABLE billing_link.auto_send_outcome (
                    tenant_id uuid NOT NULL,
                    request_id uuid NOT NULL,
                    outcome text NOT NULL,
                    blocked_code text NULL,
                    blocked_kind text NULL,
                    decided_at timestamp with time zone NOT NULL DEFAULT now(),
                    CONSTRAINT pk_auto_send_outcome PRIMARY KEY (tenant_id, request_id),
                    CONSTRAINT fk_auto_send_outcome_request FOREIGN KEY (tenant_id, request_id)
                      REFERENCES billing_link.auto_send_request (tenant_id, id) ON DELETE RESTRICT,
                    CONSTRAINT ck_auto_send_outcome_outcome CHECK (outcome IN ('submitted','superseded','blocked','expired','withdrawn','imported')),
                    CONSTRAINT ck_auto_send_outcome_blocked CHECK ((outcome = 'blocked') = (blocked_code IS NOT NULL)
                      AND (outcome = 'blocked') = (blocked_kind IS NOT NULL)
                      AND (blocked_code IS NULL OR blocked_code ~ '^[a-z0-9-]{1,64}$')
                      AND (blocked_kind IS NULL OR blocked_kind IN ('visit_registration','medical_data')))
                );

                -- 自動の送り直しが止まった記録（7.3）。止まった試行ごとに1つ。
                CREATE TABLE billing_link.auto_resend_stop (
                    tenant_id uuid NOT NULL,
                    submission_id uuid NOT NULL,
                    after_attempt_number integer NOT NULL,
                    stop_code text NOT NULL,
                    stopped_at timestamp with time zone NOT NULL DEFAULT now(),
                    CONSTRAINT pk_auto_resend_stop PRIMARY KEY (tenant_id, submission_id, after_attempt_number),
                    CONSTRAINT fk_auto_resend_stop_submission FOREIGN KEY (tenant_id, submission_id)
                      REFERENCES billing_link.submission (tenant_id, id) ON DELETE RESTRICT,
                    CONSTRAINT ck_auto_resend_stop_number CHECK (after_attempt_number >= 1),
                    CONSTRAINT ck_auto_resend_stop_code CHECK (stop_code ~ '^[a-z0-9-]{1,64}$')
                );
                """);
            migrationBuilder.EnableTenantIsolation("billing_link", "auto_send_request");
            migrationBuilder.EnableTenantIsolation("billing_link", "auto_send_outcome");
            migrationBuilder.EnableTenantIsolation("billing_link", "auto_resend_stop");
            migrationBuilder.Sql("""
                GRANT SELECT, INSERT ON billing_link.auto_send_request TO zero_app;
                GRANT SELECT, INSERT ON billing_link.auto_send_outcome TO zero_app;
                GRANT SELECT, INSERT ON billing_link.auto_resend_stop TO zero_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TABLE IF EXISTS billing_link.auto_resend_stop;
                DROP TABLE IF EXISTS billing_link.auto_send_outcome;
                DROP TABLE IF EXISTS billing_link.auto_send_request;
                ALTER TABLE billing_link.reconciliation_run DROP CONSTRAINT ck_reconciliation_run_reconciled_by;
                ALTER TABLE billing_link.reconciliation_run DROP CONSTRAINT ck_reconciliation_run_initiator;
                ALTER TABLE billing_link.reconciliation_run DROP COLUMN initiator;
                ALTER TABLE billing_link.awaiting_billing_mark DROP CONSTRAINT ck_awaiting_billing_mark_tried_by;
                ALTER TABLE billing_link.awaiting_billing_mark DROP CONSTRAINT ck_awaiting_billing_mark_tried_by_kind;
                ALTER TABLE billing_link.awaiting_billing_mark DROP COLUMN tried_by_kind;
                """);
            migrationBuilder.DropCheckConstraint(
                name: "ck_visit_link_linked_by",
                schema: "billing_link",
                table: "visit_link");

            migrationBuilder.DropCheckConstraint(
                name: "ck_visit_link_linked_by_kind",
                schema: "billing_link",
                table: "visit_link");

            migrationBuilder.DropCheckConstraint(
                name: "ck_submission_attempt_started_by",
                schema: "billing_link",
                table: "submission_attempt");

            migrationBuilder.DropCheckConstraint(
                name: "ck_submission_attempt_started_by_kind",
                schema: "billing_link",
                table: "submission_attempt");

            migrationBuilder.DropCheckConstraint(
                name: "ck_submission_requested_by",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropCheckConstraint(
                name: "ck_submission_requested_by_kind",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.DropColumn(
                name: "linked_by_kind",
                schema: "billing_link",
                table: "visit_link");

            migrationBuilder.DropColumn(
                name: "started_by_kind",
                schema: "billing_link",
                table: "submission_attempt");

            migrationBuilder.DropColumn(
                name: "requested_by_kind",
                schema: "billing_link",
                table: "submission");

            migrationBuilder.AlterColumn<Guid>(
                name: "linked_by",
                schema: "billing_link",
                table: "visit_link",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "started_by",
                schema: "billing_link",
                table: "submission_attempt",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "requested_by",
                schema: "billing_link",
                table: "submission",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
