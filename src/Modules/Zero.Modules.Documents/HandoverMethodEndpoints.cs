using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Zero.Kernel.Data;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using static Zero.Modules.Documents.DocumentHttp;

namespace Zero.Modules.Documents;

/// <summary>渡し方の口（documents.md 7.3）。患者の情報を持たない。変えるのは管理者だけで、消す口はない（使わないにする）。</summary>
internal static class HandoverMethodEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/document-handover-methods");
        api.MapGet("/", (HandoverMethodService s, CancellationToken ct) => s.ListAsync(ct)).RequireAnyOperation(Operation.DocumentPrint, Operation.SettingsRead);
        api.MapPost("/", (JsonElement body, HandoverMethodService s, CancellationToken ct) => s.CreateAsync(body, ct)).RequireOperation(Operation.SettingsUpdate);
        api.MapPatch("/{id:guid}", (Guid id, JsonElement body, HandoverMethodService s, CancellationToken ct) => s.UpdateAsync(id, body, ct)).RequireOperation(Operation.SettingsUpdate);
    }
}

internal sealed class HandoverMethodService(DocumentStore store, IStaffDirectory staff, IAuditRecorder audit, IUnitOfWork unitOfWork)
{
    /// <summary>設定を読める職員には全部を、渡すだけの職員には使っているものだけを返す（様式の一覧と同じ）。標準の3つは、最初の読みで入る。</summary>
    public async Task<IResult> ListAsync(CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var canManage = await staff.CanStaffPerformAsync(store.CurrentStaff, Operation.SettingsRead, ct);
        var methods = (await store.HandoverMethodsAsync(ct)).Where(m => canManage || m.Active).Select(Body).ToList();
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { methods });
    }

    public async Task<IResult> CreateAsync(JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "requestId", "label", "displayOrder");
        var (requestId, label, order) = (body.RequiredId("requestId"), body.Name("label"), Order(body));
        if (body.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        await store.LockHandoverMethodsAsync(ct);
        await store.HandoverMethodsAsync(ct);
        if (await store.HandoverMethodByRequestAsync(requestId, ct) is { } earlier)
        {
            return earlier.Label == label && earlier.DisplayOrder == order ? Results.Ok(Body(earlier)) : RequestReused();
        }

        // 符号は人に見せない。標準の3つと重ならない形で、サーバーが付ける。
        var id = Guid.CreateVersion7();
        var row = new HandoverMethodRow(id, "m_" + id.ToString("N"), label, true, order!.Value);
        await store.InsertHandoverMethodAsync(row, requestId, ct);
        return await SavedAsync(row, StatusCodes.Status201Created, ct);
    }

    public async Task<IResult> UpdateAsync(Guid id, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "label", "active", "displayOrder");
        var label = body.HasKey("label") ? body.Name("label") : null;
        var active = body.HasKey("active") ? body.Bool("active", "真偽で指定してください") : (bool?)null;
        if (body.HasKey("active") && !body.Has("active"))
        {
            body.Errors["active"] = ["真偽で指定してください"];
        }

        var order = body.HasKey("displayOrder") ? Order(body) : null;
        if (body.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        await store.LockHandoverMethodsAsync(ct);
        if ((await store.HandoverMethodsAsync(ct)).SingleOrDefault(m => m.Id == id) is not { } method)
        {
            return Results.NotFound();
        }

        // 使える渡し方が1つもなくなると、渡したことを記録できなくなる（7.3、HZ-592）。
        if (method.Code == HandoverMethods.InPerson && active == false)
        {
            return Conflict("handover-method-required", "窓口で手渡しは、使わないにできません");
        }

        var next = method with { Label = label ?? method.Label, Active = active ?? method.Active, DisplayOrder = order ?? method.DisplayOrder };
        await store.UpdateHandoverMethodAsync(next, ct);
        return await SavedAsync(next, StatusCodes.Status200OK, ct);
    }

    private static int? Order(RequestBody body)
    {
        var order = body.RequiredInt("displayOrder");
        if (order is < 0 or > 9999)
        {
            body.Errors["displayOrder"] = ["0〜9999 で指定してください"];
        }

        return order;
    }

    private async Task<IResult> SavedAsync(HandoverMethodRow row, int status, CancellationToken ct)
    {
        audit.Record(new AuditEvent(AuditAction.DocumentHandoverMethodSaved, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.DocumentHandoverMethod, AuditTargetId.From(row.Id)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(Body(row), statusCode: status);
    }

    private static object Body(HandoverMethodRow m) => new { methodId = m.Id, code = m.Code, label = m.Label, active = m.Active, displayOrder = m.DisplayOrder };
}
