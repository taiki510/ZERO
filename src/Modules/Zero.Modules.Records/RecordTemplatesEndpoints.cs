using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.Records;

/// <summary>
/// 記録のひな形の API（docs/specs/record-templates.md 7・8節、ADR-0059）。患者の情報を持たないので閲覧の記録はない。
/// 記録を書く職員の口は、見えるひな形（自分のものと医療機関の使っているもの）に絞って 404 にした後で、使う場所の操作を確かめる
/// （逆の順にすると、403 と 404 の違いで他の職員のひな形があることが分かる）。持ち主は本文で受けない。
/// 名前・中身は監査にもログにも誤りの文にも入れない。ひな形の答えを受け取る口はない（記録の保存の口は変えない）。
/// </summary>
internal static partial class RecordsEndpoints
{
    private static void MapRecordTemplates(IEndpointRouteBuilder api)
    {
        Operation[] writers = [Operation.PhysicianRecordWrite, Operation.NutritionRecordWrite, Operation.PreinterviewRecord];
        api.MapGet("/record-templates", ListTemplatesAsync).RequireAnyOperation(writers);
        api.MapGet("/record-templates/{templateId}", GetTemplateAsync).RequireAnyOperation(writers);
        api.MapPost("/record-templates", CreateOwnTemplateAsync).RequireAnyOperation(writers);
        api.MapPut("/record-templates/{templateId}", UpdateOwnTemplateAsync).RequireAnyOperation(writers);

        api.MapGet("/admin/record-templates", ListAdminTemplatesAsync).RequireOperation(Operation.SettingsRead);
        api.MapGet("/admin/record-templates/{templateId}", GetAdminTemplateAsync).RequireOperation(Operation.SettingsRead);
        api.MapPost("/admin/record-templates", CreateAdminTemplateAsync).RequireOperation(Operation.SettingsUpdate);
        api.MapPut("/admin/record-templates/{templateId}", UpdateAdminTemplateAsync).RequireOperation(Operation.SettingsUpdate);
    }

    private static AuditTarget TemplateTarget(RecordTemplateId id) => new(AuditTargetType.RecordTemplate, AuditTargetId.From(id.Value));

    /// <summary>使う場所の操作がない。拒否の記録を新しいトランザクションで残して 403（患者を持たない）。</summary>
    private static async Task<IResult> TemplateDenyAsync(
        IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, Operation operation, AuditTarget? target)
    {
        using (var timeout = new CancellationTokenSource(DenialRecordTimeout))
        {
            await unitOfWork.RollbackAsync(timeout.Token);
            await unitOfWork.BeginAsync(timeout.Token);
            await denials.RecordAsync(operation.Id, timeout.Token);
            recorder.Record(new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied) { Target = target });
            await unitOfWork.CommitAsync(timeout.Token);
        }

        return Results.Problem(statusCode: StatusCodes.Status403Forbidden);
    }

    private static Dictionary<string, object?> TemplateJson(RecordTemplateRow t) => new(StringComparer.Ordinal)
    {
        ["templateId"] = t.Id.Value,
        ["scope"] = t.OwnerStaffId is null ? "tenant" : "own",
        ["target"] = t.Target,
        ["name"] = t.Name,
        ["displayOrder"] = t.DisplayOrder,
        ["active"] = t.Active,
        ["revision"] = t.Revision,
    };

    private static async Task<IResult> TemplateDetailAsync(RecordTemplateStore store, RecordTemplateRow template, CancellationToken ct)
    {
        var json = TemplateJson(template);
        json["items"] = (await store.ItemsAsync(template.Id, ct)).Select(i => new
        {
            section = i.Section,
            kind = i.Kind,
            body = i.Body,
            label = i.Label,
            selection = i.Selection,
            choices = i.Choices,
            unit = i.Unit,
            decimalPlaces = i.DecimalPlaces,
        }).ToList();
        return Results.Ok(json);
    }

    // ---- 読み ----

    private static async Task<IResult> ListTemplatesAsync(
        string? target, string? includeInactive, RecordTemplateStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (target is null || !TemplateCodes.Targets.Contains(target))
        {
            errors["target"] = ["使う場所の指定が正しくありません"];
        }

        if (includeInactive is not (null or "true" or "false"))
        {
            errors["includeInactive"] = ["指定が正しくありません"];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        await unitOfWork.BeginAsync(ct);
        var operation = TemplateCodes.OperationOf(target!);
        if (!await store.CanAsync(operation, ct))
        {
            return await TemplateDenyAsync(unitOfWork, denials, recorder, operation, null);
        }

        // 自分のもの → 医療機関のもの。その中は並び順・名前（画面はこの順のまま出す）。
        var rows = await store.VisibleToStaff(includeInactive == "true").AsNoTracking().Where(t => t.Target == target)
            .OrderBy(t => t.OwnerStaffId == null).ThenBy(t => t.DisplayOrder).ThenBy(t => t.Name).ThenBy(t => t.Id).ToListAsync(ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new { templates = rows.Select(TemplateJson).ToList() });
    }

    private static async Task<IResult> GetTemplateAsync(
        RecordTemplateId templateId, RecordTemplateStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials,
        CancellationToken ct)
    {
        // 3つの表を1つのスナップショットで読む（同時の置き換えの前後が混ざらないように）。
        await unitOfWork.BeginReadOnlySnapshotAsync(ct);
        var template = await store.FindVisibleAsync(templateId, ct);
        if (template is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var operation = TemplateCodes.OperationOf(template.Target);
        if (!await store.CanAsync(operation, ct))
        {
            return await TemplateDenyAsync(unitOfWork, denials, recorder, operation, TemplateTarget(template.Id));
        }

        var result = await TemplateDetailAsync(store, template, ct);
        await unitOfWork.RollbackAsync(ct);
        return result;
    }

    private static async Task<IResult> ListAdminTemplatesAsync(RecordTemplateStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var rows = await store.OwnedBy(null).AsNoTracking().OrderBy(t => t.Target).ThenBy(t => t.DisplayOrder).ThenBy(t => t.Name).ThenBy(t => t.Id).ToListAsync(ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new { templates = rows.Select(TemplateJson).ToList() });
    }

    private static async Task<IResult> GetAdminTemplateAsync(RecordTemplateId templateId, RecordTemplateStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginReadOnlySnapshotAsync(ct);
        var template = await store.OwnedBy(null).AsNoTracking().SingleOrDefaultAsync(t => t.Id == templateId, ct);
        if (template is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var result = await TemplateDetailAsync(store, template, ct);
        await unitOfWork.RollbackAsync(ct);
        return result;
    }

    // ---- 本文 ----

    /// <summary>作成と置き換えに共通の本文（名前・並び順・使うか・項目）。</summary>
    private sealed record TemplateInput(string Name, short DisplayOrder, bool Active, List<TemplateItemContent> Items);

    private static TemplateInput ReadTemplateInput(RequestBody input)
    {
        var name = input.String("name", "名前は文字で入れてください")?.Trim() ?? "";
        if (!RecordTemplateContent.IsValidName(name))
        {
            input.Errors["name"] = [$"名前は1〜{RecordTemplateContent.MaxNameLength}文字で、改行や見えない文字を使わずに入れてください"];
        }

        short order = 0;
        if (input.Element("displayOrder") is { ValueKind: JsonValueKind.Number } o && o.TryGetInt16(out var parsed) && parsed >= 0)
        {
            order = parsed;
        }
        else
        {
            input.Errors["displayOrder"] = ["並び順が正しくありません"];
        }

        if (input.Element("active") is not { ValueKind: JsonValueKind.True or JsonValueKind.False })
        {
            input.Errors["active"] = ["使うかどうかを入れてください"];
        }

        var active = input.Bool("active", "使うかどうかを入れてください");

        var items = new List<TemplateItemContent>();
        if (input.Element("items") is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() <= RecordTemplateContent.MaxItems)
        {
            foreach (var element in array.EnumerateArray())
            {
                if (ReadTemplateItem(element) is { } item)
                {
                    items.Add(item);
                }
                else
                {
                    input.Errors["items"] = ["項目の形が正しくありません"];
                }
            }
        }
        else
        {
            input.Errors["items"] = [$"項目は1〜{RecordTemplateContent.MaxItems}個で入れてください"];
        }

        return new TemplateInput(name, order, active, items);
    }

    /// <summary>項目1つの形を読む。見出しと選択肢は前後の空白を除く。知らない項目・型の違いは null。</summary>
    private static TemplateItemContent? ReadTemplateItem(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var inner = RequestBody.Read(element, "section", "kind", "body", "label", "selection", "choices", "unit", "decimalPlaces");
        var section = inner.String("section", "x");
        var kind = inner.String("kind", "x");
        var body = inner.String("body", "x");
        var label = inner.String("label", "x")?.Trim();
        var selection = inner.String("selection", "x");
        var unit = inner.String("unit", "x");
        int? decimals = null;
        if (inner.Element("decimalPlaces") is { } places)
        {
            if (places.ValueKind != JsonValueKind.Number || !places.TryGetInt32(out var n))
            {
                return null;
            }

            decimals = n;
        }

        var choices = new List<string>();
        if (inner.Element("choices") is { } list)
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > RecordTemplateContent.MaxChoices)
            {
                return null;
            }

            foreach (var choice in list.EnumerateArray())
            {
                if (choice.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                try
                {
                    choices.Add(choice.GetString()!.Trim());
                }
                catch (InvalidOperationException)
                {
                    return null; // UTF-8 として読めない文字列（#221）
                }
            }
        }

        return inner.Errors.Count > 0 || section is null || kind is null
            ? null
            : new TemplateItemContent(section, kind, body, label, selection, choices, unit, decimals);
    }

    // ---- 作成（7.4） ----

    private static Task<IResult> CreateOwnTemplateAsync(
        JsonElement body, RecordTemplateStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        CreateTemplateAsync(body, store.CurrentStaff, store, unitOfWork, recorder, denials, retried: false, ct);

    private static Task<IResult> CreateAdminTemplateAsync(
        JsonElement body, RecordTemplateStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        CreateTemplateAsync(body, null, store, unitOfWork, recorder, denials, retried: false, ct);

    private static IResult TemplateNameInUse() => Problem(StatusCodes.Status409Conflict, "record-template-name-in-use", "同じ名前のテンプレートがあります");

    /// <param name="owner">自分のひな形なら呼んだ職員、医療機関のひな形（管理者の口）なら null。</param>
    private static async Task<IResult> CreateTemplateAsync(
        JsonElement body, StaffId? owner, RecordTemplateStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials,
        bool retried, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var input = RequestBody.Read(body, "requestId", "target", "name", "displayOrder", "active", "items");
        var target = input.String("target", "使う場所の指定が正しくありません");
        if (target is null || !TemplateCodes.Targets.Contains(target))
        {
            input.Errors["target"] = ["使う場所の指定が正しくありません"];
        }
        else if (owner is not null && !await store.CanAsync(TemplateCodes.OperationOf(target), ct))
        {
            return await TemplateDenyAsync(unitOfWork, denials, recorder, TemplateCodes.OperationOf(target), null);
        }

        var requestId = ReadRequestId(input);
        var content = ReadTemplateInput(input);
        if (input.Errors.Count == 0 && RecordTemplateContent.CheckItems(target!, content.Items) is { } wrong)
        {
            input.Errors["items"] = [wrong];
        }

        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        var staff = store.CurrentStaff;

        // 冪等キー：同じ職員の同じ requestId。持ち主・使う場所・中身が同じで、置き換えられていなければ 200 で同じ ID。
        // まだ受け付けていなければ null。
        async Task<IResult?> ReplayAsync()
        {
            if (await store.Db.Templates.AsNoTracking().SingleOrDefaultAsync(t => t.CreatedBy == staff && t.CreateRequestId == requestId, ct) is not { } existing)
            {
                return null;
            }

            var same = existing.OwnerStaffId == owner && existing.Revision == 1 && existing.Target == target && existing.Name == content.Name
                && existing.DisplayOrder == content.DisplayOrder && existing.Active == content.Active
                && (await store.ItemsAsync(existing.Id, ct)).SequenceEqual(content.Items);
            return same
                ? Results.Ok(new { templateId = existing.Id.Value, revision = 1 })
                : Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 名前と数で断る前に、もう一度 requestId を引く。同じ要求が同時に届くと、最初の引きの後に相手が確定して、
        // その相手の行が名前の重なりや上限に当たりうる（#1072。READ COMMITTED なので、後の文で見えた行は引き直しでも見える）。
        async Task<IResult> RefuseUnlessReplayAsync(IResult refusal)
        {
            var replay = await ReplayAsync();
            await unitOfWork.RollbackAsync(ct);
            return replay ?? refusal;
        }

        if (await ReplayAsync() is { } accepted)
        {
            await unitOfWork.RollbackAsync(ct);
            return accepted;
        }

        if (content.Active && await store.NameInUseAsync(owner, target!, content.Name, null, ct))
        {
            return await RefuseUnlessReplayAsync(TemplateNameInUse());
        }

        // 数の上限（使わないものを含む）。同時に作ると少し超えうるが、害がないのでロックしない（5.3）。
        var max = owner is null ? RecordTemplateContent.MaxTenantTemplates : RecordTemplateContent.MaxOwnTemplates;
        if (await store.OwnedBy(owner).CountAsync(ct) >= max)
        {
            return await RefuseUnlessReplayAsync(
                Problem(StatusCodes.Status409Conflict, "record-template-limit-reached", "テンプレートの数が上限に達しています", new() { ["limit"] = max }));
        }

        var now = await store.NowAsync(ct);
        var template = new RecordTemplateRow
        {
            Id = RecordTemplateId.New(),
            OwnerStaffId = owner,
            Target = target!,
            Name = content.Name,
            DisplayOrder = content.DisplayOrder,
            Active = content.Active,
            CreatedAt = now,
            CreatedBy = staff,
            UpdatedAt = now,
            UpdatedBy = staff,
            CreateRequestId = requestId,
        };
        store.Db.Templates.Add(template);
        RecordTemplateStore.AddItems(store.Db, template.Id, template.Target, content.Items);
        try
        {
            await store.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // 同時に届いた同じ requestId か同じ名前。取り消して変更の追跡も捨て、1回だけやり直す（同じ結果か 409 になる）。
            await unitOfWork.RollbackAsync(ct);
            store.Db.ChangeTracker.Clear();
            return retried ? TemplateNameInUse() : await CreateTemplateAsync(body, owner, store, unitOfWork, recorder, denials, retried: true, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.RecordTemplateCreated, AuditOutcome.Succeeded) { Target = TemplateTarget(template.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { templateId = template.Id.Value, revision = 1 }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 置き換え（7.4） ----

    private static Task<IResult> UpdateOwnTemplateAsync(
        RecordTemplateId templateId, JsonElement body, RecordTemplateStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct) =>
        UpdateTemplateAsync(templateId, body, store.CurrentStaff, store, unitOfWork, recorder, denials, ct);

    private static Task<IResult> UpdateAdminTemplateAsync(
        RecordTemplateId templateId, JsonElement body, RecordTemplateStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct) =>
        UpdateTemplateAsync(templateId, body, null, store, unitOfWork, recorder, denials, ct);

    private static async Task<IResult> UpdateTemplateAsync(
        RecordTemplateId templateId, JsonElement body, StaffId? owner, RecordTemplateStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var template = await store.LockAsync(templateId, owner, ct);
        if (template is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (owner is not null)
        {
            var operation = TemplateCodes.OperationOf(template.Target);
            if (!await store.CanAsync(operation, ct))
            {
                return await TemplateDenyAsync(unitOfWork, denials, recorder, operation, TemplateTarget(template.Id));
            }
        }

        var input = RequestBody.Read(body, "name", "displayOrder", "active", "items", "expectedRevision");
        if (input.Errors.ContainsKey("target") || input.Errors.ContainsKey("scope"))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status400BadRequest, "record-template-immutable-field", "使う場所と持ち主は変えられません。新しいテンプレートを作ってください");
        }

        var content = ReadTemplateInput(input);
        if (input.Element("expectedRevision") is not { ValueKind: JsonValueKind.Number } r || !r.TryGetInt32(out var expected) || expected < 1)
        {
            expected = 0;
            input.Errors["expectedRevision"] = ["版の指定が正しくありません"];
        }

        if (input.Errors.Count == 0 && RecordTemplateContent.CheckItems(template.Target, content.Items) is { } wrong)
        {
            input.Errors["items"] = [wrong];
        }

        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        // 中身は返さない（画面は入力を残して読み直しを促す）。
        if (template.Revision != expected)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "record-template-revision-conflict", "ほかの変更が先に保存されています");
        }

        if (content.Active && await store.NameInUseAsync(owner, template.Target, content.Name, template.Id, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return TemplateNameInUse();
        }

        var now = await store.NowAsync(ct);
        await store.DeleteItemsAsync(template.Id, ct);
        RecordTemplateStore.AddItems(store.Db, template.Id, template.Target, content.Items);
        template.Name = content.Name;
        template.DisplayOrder = content.DisplayOrder;
        template.Active = content.Active;
        template.Revision++;
        template.UpdatedAt = now;
        template.UpdatedBy = store.CurrentStaff;
        try
        {
            await store.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // 同時の改名が一意の索引に当たった。
            await unitOfWork.RollbackAsync(ct);
            store.Db.ChangeTracker.Clear();
            return TemplateNameInUse();
        }

        recorder.Record(new AuditEvent(AuditAction.RecordTemplateUpdated, AuditOutcome.Succeeded) { Target = TemplateTarget(template.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { templateId = template.Id.Value, revision = template.Revision });
    }
}
