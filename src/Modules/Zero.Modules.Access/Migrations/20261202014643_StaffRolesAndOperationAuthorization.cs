using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Access.Migrations
{
    /// <summary>
    /// 職員・職種・操作ごとの認可（#85）。利用者ごとに職員を1人作り、仮の印 is_admin を職種「管理者」に移してから消す。
    /// 職種の配列の重なりは関数 access.text_array_is_distinct で CHECK する（EF のモデルには出ない）。
    /// </summary>
    public partial class StaffRolesAndOperationAuthorization : Migration
    {
        // 列の組（解析器 CA1861 に従い、配列を毎回作らない）
        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];

        private static readonly string[] ColumnsTenantIdActorUserId = ["tenant_id", "actor_user_id"];

        private static readonly string[] ColumnsTenantIdOccurredAt = ["tenant_id", "occurred_at"];

        private static readonly string[] ColumnsTenantIdChangedBy = ["tenant_id", "changed_by"];

        private static readonly string[] ColumnsTenantIdKey = ["tenant_id", "key"];

        private static readonly string[] ColumnsTenantIdUserId = ["tenant_id", "user_id"];

        private static readonly string[] ColumnsTenantIdStaffId = ["tenant_id", "staff_id"];

        private static readonly string[] IsolatedTables = ["staff", "staff_role_change", "authorization_denial", "permission_setting", "permission_setting_change"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 配列に同じ値が2回入っていないか（職種の重なりの CHECK に使う）。表を読まない不変の関数。
            migrationBuilder.Sql("""
                CREATE FUNCTION access.text_array_is_distinct(values_ text[]) RETURNS boolean
                LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
                AS $$ SELECT cardinality(values_) = (SELECT count(DISTINCT v) FROM unnest(values_) AS v) $$;
                """);

            // 関数の実行権限は既定で PUBLIC から外している（GrantAppRole の移行）。CHECK の評価に要るので zero_app にだけ与える。
            migrationBuilder.Sql("GRANT EXECUTE ON FUNCTION access.text_array_is_distinct(text[]) TO zero_app;");

            migrationBuilder.CreateTable(
                name: "authorization_denial",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation = table.Column<string>(type: "text", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    client_address = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_authorization_denial", x => x.id);
                    table.CheckConstraint("ck_authorization_denial_operation", "operation ~ '^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$' AND char_length(operation) <= 100");
                    table.ForeignKey(
                        name: "fk_authorization_denial_user_account_tenant_id_actor_user_id",
                        columns: x => new { x.tenant_id, x.actor_user_id },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "permission_setting",
                schema: "access",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "text", nullable: false),
                    value = table.Column<string>(type: "jsonb", nullable: true),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_permission_setting", x => new { x.tenant_id, x.key });
                    table.CheckConstraint("ck_permission_setting_key", "key ~ '^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)+$' AND char_length(key) <= 200");
                    table.CheckConstraint("ck_permission_setting_revision", "revision >= 1");
                    table.CheckConstraint("ck_permission_setting_value", "value IS NULL OR jsonb_typeof(value) IN ('boolean', 'number', 'string', 'array', 'object')");
                });

            migrationBuilder.CreateTable(
                name: "permission_setting_change",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "text", nullable: false),
                    old_value = table.Column<string>(type: "jsonb", nullable: true),
                    new_value = table.Column<string>(type: "jsonb", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_permission_setting_change", x => x.id);
                    table.CheckConstraint("ck_permission_setting_change_key", "key ~ '^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)+$' AND char_length(key) <= 200");
                    table.CheckConstraint("ck_permission_setting_change_reason", "btrim(reason) <> '' AND char_length(reason) <= 500");
                    table.CheckConstraint("ck_permission_setting_change_revision", "revision >= 1");
                    table.ForeignKey(
                        name: "fk_permission_setting_change_user_account_tenant_id_changed_by",
                        columns: x => new { x.tenant_id, x.changed_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "staff",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    roles = table.Column<string[]>(type: "text[]", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff", x => x.id);
                    table.UniqueConstraint("ak_staff_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_staff_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_staff_roles", "roles <@ ARRAY['physician', 'nurse', 'dietitian', 'clerk', 'admin']::text[] AND access.text_array_is_distinct(roles)");
                    table.ForeignKey(
                        name: "fk_staff_user_account_tenant_id_user_id",
                        columns: x => new { x.tenant_id, x.user_id },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "staff_role_change",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    roles_before = table.Column<string[]>(type: "text[]", nullable: false),
                    roles_after = table.Column<string[]>(type: "text[]", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_role_change", x => x.id);
                    table.CheckConstraint("ck_staff_role_change_reason", "btrim(reason) <> '' AND char_length(reason) <= 500");
                    table.CheckConstraint("ck_staff_role_change_roles_after", "roles_after <@ ARRAY['physician', 'nurse', 'dietitian', 'clerk', 'admin']::text[] AND access.text_array_is_distinct(roles_after) AND cardinality(roles_after) >= 1");
                    table.CheckConstraint("ck_staff_role_change_roles_before", "roles_before <@ ARRAY['physician', 'nurse', 'dietitian', 'clerk', 'admin']::text[] AND access.text_array_is_distinct(roles_before)");
                    table.ForeignKey(
                        name: "fk_staff_role_change_staff_tenant_id_staff_id",
                        columns: x => new { x.tenant_id, x.staff_id },
                        principalSchema: "access",
                        principalTable: "staff",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_staff_role_change_user_account_tenant_id_changed_by",
                        columns: x => new { x.tenant_id, x.changed_by },
                        principalSchema: "access",
                        principalTable: "user_account",
                        principalColumns: ColumnsTenantIdId,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_authorization_denial_tenant_id_actor_user_id",
                schema: "access",
                table: "authorization_denial",
                columns: ColumnsTenantIdActorUserId);

            migrationBuilder.CreateIndex(
                name: "ix_authorization_denial_tenant_id_occurred_at",
                schema: "access",
                table: "authorization_denial",
                columns: ColumnsTenantIdOccurredAt);

            migrationBuilder.CreateIndex(
                name: "ix_permission_setting_change_tenant_id_changed_by",
                schema: "access",
                table: "permission_setting_change",
                columns: ColumnsTenantIdChangedBy);

            migrationBuilder.CreateIndex(
                name: "ix_permission_setting_change_tenant_id_key",
                schema: "access",
                table: "permission_setting_change",
                columns: ColumnsTenantIdKey);

            migrationBuilder.CreateIndex(
                name: "ix_staff_tenant_id_user_id",
                schema: "access",
                table: "staff",
                columns: ColumnsTenantIdUserId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_staff_role_change_tenant_id_changed_by",
                schema: "access",
                table: "staff_role_change",
                columns: ColumnsTenantIdChangedBy);

            migrationBuilder.CreateIndex(
                name: "ix_staff_role_change_tenant_id_staff_id",
                schema: "access",
                table: "staff_role_change",
                columns: ColumnsTenantIdStaffId);

            // 既存の利用者に職員を1人ずつ作り、仮の印 is_admin を職種「管理者」に移す（#83 の authentication.md 4節で予告した置き換え）。
            // 新しい表にはまだ行単位のセキュリティを付けていないので、利用者の表の FORCE だけを外して読む（tenant-isolation.md 3.4節）。
            migrationBuilder.WithoutForcedRowSecurity("access", "user_account", """
                INSERT INTO access.staff (id, tenant_id, user_id, roles, created_at)
                SELECT gen_random_uuid(), u.tenant_id, u.id,
                       CASE WHEN u.is_admin THEN ARRAY['admin']::text[] ELSE ARRAY[]::text[] END, u.created_at
                FROM access.user_account u;
                """);

            migrationBuilder.DropColumn(
                name: "is_admin",
                schema: "access",
                table: "user_account");

            // いまの2つ目の要素の鍵・仮のパスワードを、どの管理者が渡したか（管理者1人でのなりすましを防ぐ。#85）。
            migrationBuilder.AddColumn<Guid>(
                name: "second_factor_enrolled_by",
                schema: "access",
                table: "user_account",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "temporary_issued_by",
                schema: "access",
                table: "user_account",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_second_factor_enrolled_by",
                schema: "access",
                table: "user_account",
                sql: "second_factor_enrolled_by IS NULL OR second_factor_secret IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_account_temporary_issued_by",
                schema: "access",
                table: "user_account",
                sql: "temporary_issued_by IS NULL OR must_change_password");

            // 行単位のセキュリティ（docs/specs/tenant-isolation.md 4.2節）。すべての表が医療機関で分ける表。
            foreach (var table in IsolatedTables)
            {
                migrationBuilder.EnableTenantIsolation("access", table);
            }

            // 実行用の受け皿 zero_app への権限（ADR-0013）。DELETE はどの表にも与えない。
            // 職員は職種を UPDATE で差し替える。職種の変更・拒否・設定の変更の記録は追記だけ（INSERT と SELECT）。
            // 権限の設定のいまの値は SELECT・INSERT・UPDATE（既定値に戻すのも UPDATE。tenant-settings.md 4.1）。
            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON access.staff TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON access.staff_role_change TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON access.authorization_denial TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON access.permission_setting TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT ON access.permission_setting_change TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "authorization_denial",
                schema: "access");

            migrationBuilder.DropTable(
                name: "permission_setting",
                schema: "access");

            migrationBuilder.DropTable(
                name: "permission_setting_change",
                schema: "access");

            migrationBuilder.DropTable(
                name: "staff_role_change",
                schema: "access");

            migrationBuilder.DropTable(
                name: "staff",
                schema: "access");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_second_factor_enrolled_by",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_account_temporary_issued_by",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropColumn(
                name: "second_factor_enrolled_by",
                schema: "access",
                table: "user_account");

            migrationBuilder.DropColumn(
                name: "temporary_issued_by",
                schema: "access",
                table: "user_account");

            migrationBuilder.AddColumn<bool>(
                name: "is_admin",
                schema: "access",
                table: "user_account",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("DROP FUNCTION access.text_array_is_distinct(text[]);");
        }
    }
}
