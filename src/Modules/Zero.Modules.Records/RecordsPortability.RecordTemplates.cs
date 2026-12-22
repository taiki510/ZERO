using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Modules.Access;

namespace Zero.Modules.Records;

/// <summary>
/// 記録のひな形の書き出し・取り込み（#547、record-templates.md 9節、tenant-export.md 28節）。取り込みの中身の確かめは API の入口と同じ
/// <see cref="RecordTemplateContent"/> を使う。ひな形の数の上限と、作成と変更の時刻の前後は拒む条件にしない（正しい書き出しを拒むと復元が止まる）。
/// </summary>
internal sealed partial class RecordsPortableSection
{
    internal static readonly PortableItemType Template = new("records.record_template", "records/record_template.ndjson",
        ["id", "ownerStaffId", "target", "name", "displayOrder", "active", "revision", "createdAt", "createdBy", "updatedAt", "updatedBy", "createRequestId"],
        RecordsPortability.RecordTemplateSinceFormatVersion);

    internal static readonly PortableItemType TemplateItem = new("records.record_template_item", "records/record_template_item.ndjson",
        ["templateId", "itemNo", "target", "section", "kind", "body", "label", "selection", "unit", "decimalPlaces"],
        RecordsPortability.RecordTemplateSinceFormatVersion);

    internal static readonly PortableItemType TemplateChoice = new("records.record_template_choice", "records/record_template_choice.ndjson",
        ["templateId", "itemNo", "choiceNo", "kind", "label"], RecordsPortability.RecordTemplateSinceFormatVersion);

    private const string TemplateInvalid = "records.template_invalid";

    private async Task ExportRecordTemplatesAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Template, """
            SELECT id, owner_staff_id, target, name, display_order, active, revision, created_at, created_by, updated_at, updated_by, create_request_id
            FROM records.record_template WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, TemplateItem, """
            SELECT template_id, item_no, target, section, kind, body, label, selection, unit, decimal_places
            FROM records.record_template_item WHERE tenant_id = @tenant ORDER BY template_id, item_no
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, TemplateChoice, """
            SELECT template_id, item_no, choice_no, kind, label
            FROM records.record_template_choice WHERE tenant_id = @tenant ORDER BY template_id, item_no, choice_no
            """, cancellationToken);
    }

    private sealed record TemplateEntry(PortableRow Row, string Target, StaffId? Owner, StaffId CreatedBy, StaffId UpdatedBy);

    private async Task ImportRecordTemplatesAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        var templates = new Dictionary<RecordTemplateId, TemplateEntry>();
        var names = new HashSet<(StaffId?, string, string)>();
        var requests = new HashSet<(StaffId, Guid)>();
        foreach (var row in reader.Rows(Template))
        {
            var id = row.Id<RecordTemplateId>("id");
            var target = row.Text("target");
            if (!TemplateCodes.Targets.Contains(target))
            {
                throw row.Violation("target", TemplateInvalid);
            }

            var entry = new TemplateEntry(row, target, row.NullableId<StaffId>("ownerStaffId"), row.Id<StaffId>("createdBy"), row.Id<StaffId>("updatedBy"));
            if (!templates.TryAdd(id, entry))
            {
                throw row.Violation("id", "value.duplicate");
            }

            var name = row.Text("name");
            if (!RecordTemplateContent.IsValidName(name))
            {
                throw row.Violation("name", TemplateInvalid);
            }

            if (row.Number32("displayOrder") is < 0 or > short.MaxValue)
            {
                throw row.Violation("displayOrder", TemplateInvalid);
            }

            if (row.Number32("revision") < 1)
            {
                throw row.Violation("revision", TemplateInvalid);
            }

            // 使っている名前は、持ち主と使う場所ごとに重ならない（DB の部分の一意の索引任せにせず、行の番号つきで出す）。
            if (row.Bool("active") && !names.Add((entry.Owner, target, name)))
            {
                throw row.Violation("name", "value.duplicate");
            }

            if (!requests.Add((entry.CreatedBy, row.Uuid("createRequestId"))))
            {
                throw row.Violation("createRequestId", "value.duplicate");
            }

            // 職員のひな形を作る・変えるのは持ち主だけ。作成者・変更者はその時点に要る操作を持っていた。
            var operation = TemplateCodes.OperationOf(target);
            if (entry.Owner is { } owner)
            {
                if (entry.CreatedBy != owner)
                {
                    throw row.Violation("createdBy", TemplateInvalid);
                }

                if (entry.UpdatedBy != owner)
                {
                    throw row.Violation("updatedBy", TemplateInvalid);
                }

                staffUses.Add((row, "ownerStaffId", new PortableStaffUse(owner, At(row.Timestamp("createdAt")), null)));
            }
            else
            {
                operation = Operation.SettingsUpdate;
            }

            staffUses.Add((row, "createdBy", new PortableStaffUse(entry.CreatedBy, At(row.Timestamp("createdAt")), operation)));
            staffUses.Add((row, "updatedBy", new PortableStaffUse(entry.UpdatedBy, At(row.Timestamp("updatedAt")), operation)));
        }

        var items = new Dictionary<RecordTemplateId, SortedDictionary<int, PortableRow>>();
        foreach (var row in reader.Rows(TemplateItem))
        {
            var id = row.Id<RecordTemplateId>("templateId");
            if (!templates.TryGetValue(id, out var template))
            {
                throw row.Violation("templateId", "reference.missing");
            }

            if (row.Text("target") != template.Target)
            {
                throw row.Violation("target", TemplateInvalid);
            }

            var list = items.TryGetValue(id, out var known) ? known : items[id] = [];
            if (!list.TryAdd(row.Number32("itemNo"), row))
            {
                throw row.Violation("itemNo", "value.duplicate");
            }
        }

        var choices = new Dictionary<(RecordTemplateId, int), SortedDictionary<int, string>>();
        foreach (var row in reader.Rows(TemplateChoice))
        {
            var id = row.Id<RecordTemplateId>("templateId");
            var itemNo = row.Number32("itemNo");
            if (!items.TryGetValue(id, out var list) || !list.TryGetValue(itemNo, out var item))
            {
                throw row.Violation("itemNo", "reference.missing");
            }

            if (row.Text("kind") != TemplateCodes.ChoiceKind || item.Text("kind") != TemplateCodes.ChoiceKind)
            {
                throw row.Violation("kind", TemplateInvalid);
            }

            var labels = choices.TryGetValue((id, itemNo), out var known) ? known : choices[(id, itemNo)] = [];
            if (!labels.TryAdd(row.Number32("choiceNo"), row.Text("label")))
            {
                throw row.Violation("choiceNo", "value.duplicate");
            }
        }

        // 中身：番号は1からの連番、ほかは API の入口と同じ関数。
        foreach (var (id, template) in templates)
        {
            var list = items.GetValueOrDefault(id) ?? [];
            if (!IsNumberedFromOne(list.Keys))
            {
                throw template.Row.Violation("id", TemplateInvalid);
            }

            var content = new List<TemplateItemContent>();
            foreach (var (itemNo, row) in list)
            {
                var labels = choices.GetValueOrDefault((id, itemNo)) ?? [];
                if (!IsNumberedFromOne(labels.Keys))
                {
                    throw row.Violation("itemNo", TemplateInvalid);
                }

                content.Add(new TemplateItemContent(row.Text("section"), row.Text("kind"), row.NullableText("body"), row.NullableText("label"),
                    row.NullableText("selection"), [.. labels.Values], row.NullableText("unit"), NullableNumber(row, "decimalPlaces")));
            }

            if (RecordTemplateContent.CheckItems(template.Target, content) is not null)
            {
                throw template.Row.Violation("id", TemplateInvalid);
            }
        }

        await staffCheck.RequireAllAsync(staffUses, cancellationToken);

        foreach (var (id, t) in templates)
        {
            await Exec("""
                INSERT INTO records.record_template
                  (tenant_id, id, owner_staff_id, target, name, display_order, active, revision, created_at, created_by, updated_at, updated_by, create_request_id)
                VALUES (@tenant, @id, @owner, @target, @name, @order, @active, @revision, @createdAt, @createdBy, @updatedAt, @updatedBy, @request)
                """, cancellationToken, ("id", id.Value), ("owner", t.Owner?.Value), ("target", t.Target), ("name", t.Row.Text("name")),
                ("order", (short)t.Row.Number32("displayOrder")), ("active", t.Row.Bool("active")), ("revision", t.Row.Number32("revision")),
                ("createdAt", t.Row.Timestamp("createdAt")), ("createdBy", t.CreatedBy.Value), ("updatedAt", t.Row.Timestamp("updatedAt")),
                ("updatedBy", t.UpdatedBy.Value), ("request", t.Row.Uuid("createRequestId")));

            foreach (var (itemNo, row) in items[id])
            {
                await Exec("""
                    INSERT INTO records.record_template_item (tenant_id, template_id, item_no, target, section, kind, body, label, selection, unit, decimal_places)
                    VALUES (@tenant, @template, @no, @target, @section, @kind, @body, @label, @selection, @unit, @places)
                    """, cancellationToken, ("template", id.Value), ("no", (short)itemNo), ("target", t.Target), ("section", row.Text("section")),
                    ("kind", row.Text("kind")), ("body", row.NullableText("body")), ("label", row.NullableText("label")),
                    ("selection", row.NullableText("selection")), ("unit", row.NullableText("unit")),
                    ("places", NullableNumber(row, "decimalPlaces") is { } places ? (short)places : null));

                foreach (var (choiceNo, label) in choices.GetValueOrDefault((id, itemNo)) ?? [])
                {
                    await Exec("""
                        INSERT INTO records.record_template_choice (tenant_id, template_id, item_no, choice_no, kind, label)
                        VALUES (@tenant, @template, @item, @no, @kind, @label)
                        """, cancellationToken, ("template", id.Value), ("item", (short)itemNo), ("no", (short)choiceNo), ("kind", TemplateCodes.ChoiceKind),
                        ("label", label));
                }
            }
        }
    }

    private static bool IsNumberedFromOne(IEnumerable<int> numbers) => numbers.Select((n, i) => n == i + 1).All(ok => ok);
}
