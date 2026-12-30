using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Orders;
using Zero.Modules.Records;
using static Zero.Modules.Documents.DocumentHttp;

namespace Zero.Modules.Documents;

/// <summary>様式の口（documents.md 6.1・7.2）。患者の情報を持たない。書くのは管理者だけ。</summary>
internal static class TemplateEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/document-templates");
        api.MapGet("/", (TemplateService s, CancellationToken ct) => s.ListAsync(ct)).RequireAnyOperation(Operation.DocumentWrite, Operation.SettingsRead);
        api.MapGet("/lab-items", (TemplateService s, CancellationToken ct) => s.LabItemsAsync(ct)).RequireOperation(Operation.SettingsRead);
        api.MapPost("/", (JsonElement body, TemplateService s, CancellationToken ct) => s.CreateAsync(body, ct)).RequireOperation(Operation.SettingsUpdate);
        api.MapPost("/{id:guid}/versions", (Guid id, JsonElement body, TemplateService s, CancellationToken ct) => s.AddVersionAsync(id, body, ct))
            .RequireOperation(Operation.SettingsUpdate);
        api.MapPatch("/{id:guid}", (Guid id, JsonElement body, TemplateService s, CancellationToken ct) => s.UpdateAsync(id, body, ct)).RequireOperation(Operation.SettingsUpdate);
    }
}

internal sealed class TemplateService(
    DocumentStore store, IMeasurementItemCatalog measurementItems, ILabItemCatalog labItems, IStaffDirectory staff, IAuditRecorder audit, IUnitOfWork unitOfWork)
{
    private const string NameTaken = "template-name-taken";

    public async Task<IResult> ListAsync(CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var canManage = await staff.CanStaffPerformAsync(store.CurrentStaff, Operation.SettingsRead, ct);
        var templates = (await store.TemplatesAsync(ct)).Where(t => canManage || t.Active).ToList();
        var current = await store.CurrentTemplateVersionIdsAsync(templates.Select(t => t.Id).ToList(), ct);
        var versions = await store.TemplateVersionsAsync(current.Values, ct);
        return Results.Json(new
        {
            templates = templates.Select(t =>
            {
                var v = versions[current[t.Id]];
                return new
                {
                    templateId = t.Id, kind = t.Kind, name = t.Name, active = t.Active, displayOrder = t.DisplayOrder, revision = t.Revision, versionId = v.Id,
                    versionNumber = v.Number, versionCreatedAt = v.CreatedAt, title = v.Title, fields = v.Fields.Select(FieldBody),
                };
            }),
        });
    }

    /// <summary>様式の欄1つ（患者の情報を持たない）。</summary>
    internal static object FieldBody(TemplateField f) => new
    {
        fieldKey = f.Key, kind = f.Kind, label = f.Label, role = f.Role, required = f.Required, unitText = f.Unit, valueOrigin = f.Origin, measurementItemId = f.MeasurementItemId,
        choices = f.Choices.Select(c => new { choiceKey = c.Key, label = c.Label }), labItems = f.LabItems.Select(i => new { sourceId = i.SourceId, itemCode = i.ItemCode }),
    };

    public async Task<IResult> LabItemsAsync(CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        return Results.Json(new
        {
            sources = (await labItems.ListAsync(ct)).Select(s => new
            {
                sourceId = s.SourceId.Value, sourceName = s.SourceName, active = s.Active,
                items = s.Items.Select(i => new { itemCode = i.ItemCode, names = i.Names, units = i.Units }),
            }),
            measurementItems = (await measurementItems.ListAsync(ct)).Select(m => new
            {
                measurementItemId = m.ItemId.Value, name = m.Name, unitText = MeasurementCodes.Code(m.Unit), active = m.Active,
            }),
        });
    }

    public async Task<IResult> CreateAsync(JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "requestId", "kind", "name", "title", "fields");
        var requestId = body.RequiredId("requestId");
        var kind = body.String("kind", "種類が正しくありません");
        if (kind is null || !DocumentKinds.All.Contains(kind))
        {
            body.Errors["kind"] = ["種類が正しくありません"];
        }

        var name = body.Name("name");
        var title = body.Name("title");
        var fields = ReadFields(body);
        if (body.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        await store.LockTemplatesAsync(ct);
        if (await store.TemplateVersionByRequestAsync(requestId, ct) is { } earlier)
        {
            var version = (await store.TemplateVersionsAsync([earlier], ct))[earlier];
            var template = await store.TemplateAsync(version.TemplateId, ct);
            // 様式の名前は後から変えられ、作った時の名前は残していない。作ったまま（revision が 1）なら名前も照らし、変えた後は照らさない
            // （名前を直した後に届いた、正しい送り直しを断らないため）。照らさないと、直した名前が残っていないのに「保存しました」になる（#550）。
            var sameName = template!.Revision > 1 || template.Name == name;
            return version.Number == 1 && template.Kind == kind && sameName && Same(version, title, fields) ? Results.Ok(VersionBody(version)) : RequestReused();
        }

        if (await CheckAsync(kind!, fields, ct) is { } faults)
        {
            return faults;
        }

        if ((await store.TemplatesAsync(ct)).Any(t => t.Active && t.Kind == kind && t.Name == name))
        {
            return Conflict(NameTaken, "同じ名前の様式があります");
        }

        var id = Guid.CreateVersion7();
        await store.InsertTemplateAsync(id, kind!, name, ct);
        return await InsertVersionAsync(new TemplateVersion(Guid.CreateVersion7(), id, 1, title, requestId, fields), ct);
    }

    public async Task<IResult> AddVersionAsync(Guid id, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "requestId", "expectedVersion", "title", "fields");
        var requestId = body.RequiredId("requestId");
        var expected = body.RequiredInt("expectedVersion");
        var title = body.Name("title");
        var fields = ReadFields(body);
        if (body.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        await store.LockTemplatesAsync(ct);
        if (await store.TemplateAsync(id, ct) is not { } template)
        {
            return Results.NotFound();
        }

        if (await store.TemplateVersionByRequestAsync(requestId, ct) is { } earlier)
        {
            var version = (await store.TemplateVersionsAsync([earlier], ct))[earlier];
            return version.TemplateId == id && version.Number == expected + 1 && Same(version, title, fields) ? Results.Ok(VersionBody(version)) : RequestReused();
        }

        if (await CheckAsync(template.Kind, fields, ct) is { } faults)
        {
            return faults;
        }

        var currentId = (await store.CurrentTemplateVersionIdsAsync([id], ct))[id];
        var current = (await store.TemplateVersionsAsync([currentId], ct))[currentId];
        return current.Number != expected
            ? Conflict("version-conflict", "ほかの人が様式を変えました")
            : await InsertVersionAsync(new TemplateVersion(Guid.CreateVersion7(), id, expected + 1, title, requestId, fields), ct);
    }

    public async Task<IResult> UpdateAsync(Guid id, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "expectedRevision", "name", "active", "displayOrder");
        var expected = body.RequiredInt("expectedRevision");
        var name = body.HasKey("name") ? body.Name("name") : null;
        var active = body.HasKey("active") ? body.Bool("active", "真偽で指定してください") : (bool?)null;
        var order = body.HasKey("displayOrder") ? body.RequiredInt("displayOrder") : (int?)null;
        if (order is < 0 or > 9999)
        {
            body.Errors["displayOrder"] = ["0〜9999 で指定してください"];
        }

        if (body.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        await store.LockTemplatesAsync(ct);
        if (await store.TemplateAsync(id, ct) is not { } template)
        {
            return Results.NotFound();
        }

        if (template.Revision != expected)
        {
            return Conflict("version-conflict", "ほかの人が様式を変えました");
        }

        var next = template with { Name = name ?? template.Name, Active = active ?? template.Active, DisplayOrder = order ?? template.DisplayOrder };
        if (next.Active && (await store.TemplatesAsync(ct)).Any(t => t.Id != id && t.Active && t.Kind == next.Kind && t.Name == next.Name))
        {
            return Conflict(NameTaken, "同じ名前の様式があります");
        }

        await store.UpdateTemplateAsync(next, ct);
        var version = (await store.CurrentTemplateVersionIdsAsync([id], ct))[id];
        Record(version);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { templateId = id, revision = expected + 1 });
    }

    private async Task<IResult> InsertVersionAsync(TemplateVersion version, CancellationToken ct)
    {
        try
        {
            await store.InsertTemplateVersionAsync(version, ct);
            Record(version.Id);
            await unitOfWork.CommitAsync(ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("version-conflict", "ほかの人が様式を変えました");
        }

        return Results.Json(VersionBody(version), statusCode: StatusCodes.Status201Created);
    }

    private void Record(Guid version) => audit.Record(new AuditEvent(AuditAction.DocumentTemplateSaved, AuditOutcome.Succeeded)
    {
        Target = new AuditTarget(AuditTargetType.DocumentTemplateVersion, AuditTargetId.From(version)),
    });

    private static object VersionBody(TemplateVersion v) => new { templateId = v.TemplateId, versionId = v.Id, versionNumber = v.Number };

    private static bool Same(TemplateVersion version, string title, List<TemplateField> fields) =>
        version.Title == title && version.Fields.Count == fields.Count && version.Fields.Zip(fields).All(p => p.First.SameAs(p.Second));

    /// <summary>欄の決まり（取り込みと同じ関数）と、API だけの数の上限。</summary>
    private async Task<IResult?> CheckAsync(string kind, List<TemplateField> fields, CancellationToken ct)
    {
        if (fields.Any(f => f.Choices.Count > DocumentLimits.MaxChoices || f.LabItems.Count > DocumentLimits.MaxLabItems))
        {
            return Invalid("fields", "選択肢は30まで、検査の項目の対応は20までです");
        }

        var items = (await measurementItems.ListAsync(ct)).ToDictionary(i => i.ItemId.Value);
        var sources = (await labItems.ListAsync(ct)).Select(s => s.SourceId.Value).ToHashSet();
        var faults = TemplateRules.Check(kind, fields, items, sources);
        if (faults.Count == 0)
        {
            return null;
        }

        return faults.Any(f => f.Rule == TemplateRules.IdentityRequired)
            ? Problem(StatusCodes.Status400BadRequest, "template-patient-identity-required", "患者の氏名・生年月日の欄が、ちょうど1つ要ります")
            : Problem(StatusCodes.Status400BadRequest, "template-invalid", "様式の欄が正しくありません",
                ("faults", faults.Select(f => new { fieldNo = f.FieldNo, item = f.Column, rule = f.Rule })));
    }

    /// <summary>欄の並びを読む。形だけを見る（決まりは <see cref="TemplateRules"/>）。</summary>
    private static List<TemplateField> ReadFields(RequestBody body)
    {
        var result = new List<TemplateField>();
        var items = body.Items("fields", required: true);
        if (items.Count > DocumentLimits.MaxFields)
        {
            body.Errors["fields"] = ["欄は80までです"];
            return result;
        }

        foreach (var item in items)
        {
            const string wrong = "欄の指定が正しくありません";
            var f = RequestBody.Read(item, "fieldKey", "kind", "label", "role", "required", "unitText", "valueOrigin", "measurementItemId", "labItems", "choices");
            var kind = f.String("kind", wrong) ?? string.Empty;
            var role = f.String("role", wrong);
            var choices = f.Items("choices", required: false).Select((c, i) =>
            {
                var choice = RequestBody.Read(c, "choiceKey", "label");
                var read = new TemplateChoice((short)(i + 1), choice.String("choiceKey", wrong) ?? string.Empty, choice.String("label", wrong) ?? string.Empty);
                return choice.Errors.Count == 0 ? read : null;
            }).ToList();
            var labs = f.Items("labItems", required: false).Select(l =>
            {
                var lab = RequestBody.Read(l, "sourceId", "itemCode");
                var read = new TemplateLabItem(lab.RequiredId("sourceId"), lab.String("itemCode", wrong) ?? string.Empty);
                return lab.Errors.Count == 0 ? read : null;
            }).ToList();
            var field = new TemplateField((short)(result.Count + 1), f.String("fieldKey", wrong) ?? string.Empty, kind, f.String("label", wrong) ?? string.Empty,
                role ?? (FieldKinds.IsChoice(kind) || kind == FieldKinds.Text ? FieldRoles.General : null), f.Bool("required", wrong), f.String("unitText", wrong),
                f.String("valueOrigin", wrong), f.OptionalId("measurementItemId"), choices.OfType<TemplateChoice>().ToList(), labs.OfType<TemplateLabItem>().ToList());
            if (f.Errors.Count > 0 || choices.Contains(null) || labs.Contains(null))
            {
                body.Errors["fields"] = [wrong];
                return result;
            }

            result.Add(field);
        }

        return result;
    }
}
