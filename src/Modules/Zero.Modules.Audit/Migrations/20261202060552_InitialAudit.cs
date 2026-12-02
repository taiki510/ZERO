using System;
using System.Net;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Audit.Migrations
{
    /// <inheritdoc />
    public partial class InitialAudit : Migration
    {
        // 列の組（解析器 CA1861 に従い、配列を毎回作らない）
        private static readonly string[] ColumnsTenantIdActorUserId = ["tenant_id", "actor_user_id"];

        private static readonly string[] ColumnsTenantIdChainKindOccurredAt = ["tenant_id", "chain_kind", "occurred_at"];

        private static readonly string[] ColumnsTenantIdEntryId = ["tenant_id", "entry_id"];

        private static readonly string[] ColumnsTenantIdPatientId = ["tenant_id", "patient_id"];

        private static readonly string[] IsolatedTables = ["audit_entry", "chain_checkpoint", "setting_change"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "audit");

            migrationBuilder.CreateTable(
                name: "audit_entry",
                schema: "audit",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chain_kind = table.Column<string>(type: "text", nullable: false),
                    chain_seq = table.Column<long>(type: "bigint", nullable: false),
                    entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_kind = table.Column<string>(type: "text", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "text", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: true),
                    target_type = table.Column<string>(type: "text", nullable: true),
                    target_id = table.Column<Guid>(type: "uuid", nullable: true),
                    purpose = table.Column<string>(type: "text", nullable: true),
                    access_reason = table.Column<string>(type: "text", nullable: true),
                    client_address = table.Column<IPAddress>(type: "inet", nullable: true),
                    correlation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    format_version = table.Column<short>(type: "smallint", nullable: false),
                    prev_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    entry_hash = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_entry", x => new { x.tenant_id, x.chain_kind, x.chain_seq });
                    table.CheckConstraint("ck_audit_entry_access_reason", "access_reason IS NULL OR access_reason IN ('emergency_contact', 'result_followup', 'document_preparation', 'visit_preparation', 'other')");
                    table.CheckConstraint("ck_audit_entry_action", "char_length(action) BETWEEN 1 AND 100");
                    table.CheckConstraint("ck_audit_entry_actor_kind", "actor_kind IN ('staff', 'system', 'emergency', 'anonymous')");
                    table.CheckConstraint("ck_audit_entry_actor_user", "(actor_kind IN ('staff', 'emergency') AND actor_user_id IS NOT NULL) OR (actor_kind IN ('system', 'anonymous') AND actor_user_id IS NULL)");
                    table.CheckConstraint("ck_audit_entry_chain_kind", "chain_kind IN ('audit', 'auth')");
                    table.CheckConstraint("ck_audit_entry_chain_seq", "chain_seq >= 1");
                    table.CheckConstraint("ck_audit_entry_entry_hash", "octet_length(entry_hash) = 32");
                    table.CheckConstraint("ck_audit_entry_first_prev_hash", "chain_seq > 1 OR prev_hash = decode(repeat('00', 32), 'hex')");
                    table.CheckConstraint("ck_audit_entry_format_version", "format_version = 1");
                    table.CheckConstraint("ck_audit_entry_outcome", "outcome IN ('succeeded', 'denied', 'failed')");
                    table.CheckConstraint("ck_audit_entry_prev_hash", "octet_length(prev_hash) = 32");
                    table.CheckConstraint("ck_audit_entry_purpose", "purpose IS NULL OR purpose IN ('disclosure_request', 'referral', 'other')");
                    table.CheckConstraint("ck_audit_entry_target", "(target_type IS NULL) = (target_id IS NULL)");
                    table.CheckConstraint("ck_audit_entry_target_type", "target_type IS NULL OR target_type ~ '^[a-z][a-z0-9_]{0,63}$'");
                });

            migrationBuilder.CreateTable(
                name: "chain_checkpoint",
                schema: "audit",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chain_kind = table.Column<string>(type: "text", nullable: false),
                    chain_seq = table.Column<long>(type: "bigint", nullable: false),
                    entry_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    format_version = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_chain_checkpoint", x => new { x.tenant_id, x.chain_kind, x.chain_seq });
                    table.CheckConstraint("ck_chain_checkpoint_chain_kind", "chain_kind IN ('audit', 'auth')");
                    table.CheckConstraint("ck_chain_checkpoint_chain_seq", "chain_seq >= 1");
                    table.CheckConstraint("ck_chain_checkpoint_entry_hash", "octet_length(entry_hash) = 32");
                    table.CheckConstraint("ck_chain_checkpoint_format_version", "format_version = 1");
                });

            migrationBuilder.CreateTable(
                name: "setting_change",
                schema: "audit",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "text", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    value = table.Column<string>(type: "jsonb", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_setting_change", x => new { x.tenant_id, x.key, x.revision });
                    table.CheckConstraint("ck_setting_change_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_setting_change_key", "key ~ '^audit\\.[a-z][a-z0-9_.]{0,99}$'");
                    table.CheckConstraint("ck_setting_change_reason", "btrim(reason) <> '' AND char_length(reason) <= 500");
                    table.CheckConstraint("ck_setting_change_revision", "revision >= 1");
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_entry_tenant_id_actor_user_id",
                schema: "audit",
                table: "audit_entry",
                columns: ColumnsTenantIdActorUserId);

            migrationBuilder.CreateIndex(
                name: "ix_audit_entry_tenant_id_chain_kind_occurred_at",
                schema: "audit",
                table: "audit_entry",
                columns: ColumnsTenantIdChainKindOccurredAt);

            migrationBuilder.CreateIndex(
                name: "ix_audit_entry_tenant_id_entry_id",
                schema: "audit",
                table: "audit_entry",
                columns: ColumnsTenantIdEntryId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_audit_entry_tenant_id_patient_id",
                schema: "audit",
                table: "audit_entry",
                columns: ColumnsTenantIdPatientId);

            migrationBuilder.CreateIndex(
                name: "ix_setting_change_id",
                schema: "audit",
                table: "setting_change",
                column: "id",
                unique: true);

            // 医療機関ごとの分離（docs/specs/tenant-isolation.md 4.2節）。
            foreach (var table in IsolatedTables)
            {
                migrationBuilder.EnableTenantIsolation("audit", table);
            }

            // 実行用の利用者には追加と読み取りだけ（NFR-017 の1、ADR-0013 の性格「監査ログ」）。UPDATE・DELETE・TRUNCATE は与えない。
            migrationBuilder.Sql("GRANT USAGE ON SCHEMA audit TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON audit.audit_entry TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON audit.chain_checkpoint TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON audit.setting_change TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "audit_entry",
                schema: "audit");

            migrationBuilder.DropTable(
                name: "chain_checkpoint",
                schema: "audit");

            migrationBuilder.DropTable(
                name: "setting_change",
                schema: "audit");
        }
    }
}
