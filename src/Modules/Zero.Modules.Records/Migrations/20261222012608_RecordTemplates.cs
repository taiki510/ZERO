using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Records.Migrations
{
    /// <summary>
    /// 記録のひな形（#547、docs/specs/record-templates.md 5節、ADR-0059）。ひな形は記録でないので置き換えられる：
    /// 台帳は SELECT・INSERT・UPDATE、項目と選択肢は丸ごと置き換えるので SELECT・INSERT・DELETE。台帳の DELETE は与えない（やめるときは active = false）。
    /// </summary>
    public partial class RecordTemplates : Migration
    {
        private static readonly string[] ColumnsTenantIdId = ["tenant_id", "id"];
        private static readonly string[] ColumnsTenantIdIdTarget = ["tenant_id", "id", "target"];
        private static readonly string[] ColumnsTenantIdTemplateIdTarget = ["tenant_id", "template_id", "target"];
        private static readonly string[] ColumnsTenantIdTemplateIdItemNo = ["tenant_id", "template_id", "item_no"];
        private static readonly string[] ColumnsTenantIdTemplateIdItemNoKind = ["tenant_id", "template_id", "item_no", "kind"];
        private static readonly string[] ColumnsTenantIdTemplateIdItemNoChoiceNo = ["tenant_id", "template_id", "item_no", "choice_no"];
        private static readonly string[] ColumnsTenantIdTemplateIdItemNoLabel = ["tenant_id", "template_id", "item_no", "label"];
        private static readonly string[] ColumnsTenantIdCreatedByCreateRequestId = ["tenant_id", "created_by", "create_request_id"];
        private static readonly string[] Tables = ["record_template", "record_template_item", "record_template_choice"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);

            migrationBuilder.CreateTable(
                name: "record_template",
                schema: "records",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_staff_id = table.Column<Guid>(type: "uuid", nullable: true),
                    target = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    display_order = table.Column<short>(type: "smallint", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false),
                    create_request_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_record_template", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_record_template_tenant_id_id_target", x => new { x.tenant_id, x.id, x.target });
                });

            migrationBuilder.CreateTable(
                name: "record_template_item",
                schema: "records",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_no = table.Column<short>(type: "smallint", nullable: false),
                    target = table.Column<string>(type: "text", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    body = table.Column<string>(type: "text", nullable: true),
                    label = table.Column<string>(type: "text", nullable: true),
                    selection = table.Column<string>(type: "text", nullable: true),
                    unit = table.Column<string>(type: "text", nullable: true),
                    decimal_places = table.Column<short>(type: "smallint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_record_template_item", x => new { x.tenant_id, x.template_id, x.item_no });
                    table.UniqueConstraint("ak_record_template_item_tenant_id_template_id_item_no_kind", x => new { x.tenant_id, x.template_id, x.item_no, x.kind });
                    table.ForeignKey(
                        name: "fk_record_template_item_record_template_tenant_id_template_id_",
                        columns: x => new { x.tenant_id, x.template_id, x.target },
                        principalSchema: "records",
                        principalTable: "record_template",
                        principalColumns: ColumnsTenantIdIdTarget);
                });

            migrationBuilder.CreateTable(
                name: "record_template_choice",
                schema: "records",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_no = table.Column<short>(type: "smallint", nullable: false),
                    choice_no = table.Column<short>(type: "smallint", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    label = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_record_template_choice", x => new { x.tenant_id, x.template_id, x.item_no, x.choice_no });
                    table.ForeignKey(
                        name: "fk_record_template_choice_record_template_item_tenant_id_templ",
                        columns: x => new { x.tenant_id, x.template_id, x.item_no, x.kind },
                        principalSchema: "records",
                        principalTable: "record_template_item",
                        principalColumns: ColumnsTenantIdTemplateIdItemNoKind);
                });

            migrationBuilder.CreateIndex(
                name: "ix_record_template_tenant_id_created_by_create_request_id",
                schema: "records",
                table: "record_template",
                columns: ColumnsTenantIdCreatedByCreateRequestId,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_record_template_choice_tenant_id_template_id_item_no_kind",
                schema: "records",
                table: "record_template_choice",
                columns: ColumnsTenantIdTemplateIdItemNoKind);

            migrationBuilder.CreateIndex(
                name: "ix_record_template_choice_tenant_id_template_id_item_no_label",
                schema: "records",
                table: "record_template_choice",
                columns: ColumnsTenantIdTemplateIdItemNoLabel,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_record_template_item_tenant_id_template_id_target",
                schema: "records",
                table: "record_template_item",
                columns: ColumnsTenantIdTemplateIdTarget);

            // EF のモデルに出ない制約（DB で守る不変条件）。OR の片方が NULL で素通りしないよう、各分岐で IS NULL / IS NOT NULL を明示する。
            migrationBuilder.Sql("""
                ALTER TABLE records.record_template
                  ALTER COLUMN created_at SET DEFAULT now(),
                  ALTER COLUMN updated_at SET DEFAULT now(),
                  ADD CONSTRAINT ck_record_template_name CHECK (char_length(name) BETWEEN 1 AND 50 AND btrim(name) <> ''),
                  ADD CONSTRAINT ck_record_template_target CHECK (target IN ('physician_soap', 'nutrition_guidance', 'preinterview_interview')),
                  ADD CONSTRAINT ck_record_template_display_order CHECK (display_order >= 0),
                  ADD CONSTRAINT ck_record_template_revision CHECK (revision >= 1),
                  ADD CONSTRAINT ck_record_template_owner CHECK (owner_staff_id IS NULL OR (owner_staff_id = created_by AND owner_staff_id = updated_by));
                """);
            migrationBuilder.Sql("""
                CREATE UNIQUE INDEX ux_record_template_active_tenant_name ON records.record_template (tenant_id, target, name)
                  WHERE active AND owner_staff_id IS NULL;
                CREATE UNIQUE INDEX ux_record_template_active_own_name ON records.record_template (tenant_id, owner_staff_id, target, name)
                  WHERE active AND owner_staff_id IS NOT NULL;
                """);
            migrationBuilder.Sql("""
                ALTER TABLE records.record_template_item
                  ADD CONSTRAINT ck_record_template_item_item_no CHECK (item_no BETWEEN 1 AND 50),
                  ADD CONSTRAINT ck_record_template_item_section CHECK (
                    (target = 'preinterview_interview' AND section = 'interview')
                    OR (target IN ('physician_soap', 'nutrition_guidance') AND section IN ('subjective', 'objective', 'assessment', 'plan'))),
                  ADD CONSTRAINT ck_record_template_item_kind CHECK (kind IN ('text', 'choice', 'number')),
                  ADD CONSTRAINT ck_record_template_item_columns CHECK (
                    (kind = 'text' AND body IS NOT NULL AND label IS NULL AND selection IS NULL AND unit IS NULL AND decimal_places IS NULL)
                    OR (kind = 'choice' AND body IS NULL AND label IS NOT NULL AND selection IS NOT NULL AND unit IS NULL AND decimal_places IS NULL)
                    OR (kind = 'number' AND body IS NULL AND label IS NOT NULL AND selection IS NULL AND unit IS NOT NULL AND decimal_places IS NOT NULL)),
                  ADD CONSTRAINT ck_record_template_item_body CHECK (body IS NULL OR char_length(body) BETWEEN 1 AND 2000),
                  ADD CONSTRAINT ck_record_template_item_label CHECK (label IS NULL OR char_length(label) BETWEEN 1 AND 40),
                  ADD CONSTRAINT ck_record_template_item_selection CHECK (selection IS NULL OR selection IN ('single', 'multiple')),
                  ADD CONSTRAINT ck_record_template_item_unit CHECK (unit IS NULL OR unit IN (
                    'mm[Hg]', '/min', 'Cel', 'cm', 'kg', '%', 'mg/dL', '/d', '{steps}/d', 'min/d', 'h/d', '{cigarettes}/d', '/wk', 'd/wk', 'a', 'kcal/d', 'g/d')),
                  ADD CONSTRAINT ck_record_template_item_decimal_places CHECK (decimal_places IS NULL OR decimal_places BETWEEN 0 AND 2);
                """);
            migrationBuilder.Sql("""
                ALTER TABLE records.record_template_choice
                  ADD CONSTRAINT ck_record_template_choice_choice_no CHECK (choice_no BETWEEN 1 AND 20),
                  ADD CONSTRAINT ck_record_template_choice_kind CHECK (kind = 'choice'),
                  ADD CONSTRAINT ck_record_template_choice_label CHECK (char_length(label) BETWEEN 1 AND 30);
                """);

            foreach (var table in Tables)
            {
                migrationBuilder.EnableTenantIsolation("records", table);
            }

            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON records.record_template TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT, DELETE ON records.record_template_item TO zero_app;");
            migrationBuilder.Sql("GRANT SELECT, INSERT, DELETE ON records.record_template_choice TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);

            migrationBuilder.DropTable(
                name: "record_template_choice",
                schema: "records");

            migrationBuilder.DropTable(
                name: "record_template_item",
                schema: "records");

            migrationBuilder.DropTable(
                name: "record_template",
                schema: "records");
        }
    }
}
