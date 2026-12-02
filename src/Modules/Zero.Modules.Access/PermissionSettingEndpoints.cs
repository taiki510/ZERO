using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Data;

namespace Zero.Modules.Access;

/// <summary>
/// 医療機関の設定のAPI のうち、区分 Permission（REQ-701 の表の「△」を広げるもの）だけ（tenant-settings.md 8節の形）。
/// 設定のモジュール（ADR-0014）ができたら、そちらの <c>/api/settings</c> に移す。それまでの仮の置き場所。
/// 管理者の職種だけが使える（<see cref="Operation.SettingsRead"/>・<see cref="Operation.SettingsUpdate"/>）。
/// 医師だけの操作を広げる設定はない（定義がなく 404。起動時の検査でも止める）。
/// </summary>
internal static class PermissionSettingEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/settings", ListAsync).RequireOperation(Operation.SettingsRead);
        api.MapPut("/settings/{key}", PutAsync).RequireOperation(Operation.SettingsUpdate)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16 * 1024)); // tenant-settings.md 8節
    }

    private static async Task<IResult> ListAsync(AccessDbContext db, IUnitOfWork unitOfWork, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await db.PermissionSettingValues.AsNoTracking().ToListAsync(cancellationToken);
        await unitOfWork.RollbackAsync(cancellationToken);
        return Results.Ok(PermissionSettings.All.Select(definition =>
        {
            var row = rows.FirstOrDefault(r => r.Key == definition.Key);
            var effective = PermissionSettings.ReadStored(definition, row?.Value);
            return new
            {
                key = definition.Key,
                category = "permission",
                operation = definition.Operation.Id,
                candidates = definition.CandidateRoles.Select(StaffRoles.Name).Order(StringComparer.Ordinal).ToArray(),
                defaultValue = Array.Empty<string>(),
                value = (effective ?? new HashSet<StaffRole>()).Select(StaffRoles.Name).Order(StringComparer.Ordinal).ToArray(),
                source = row?.Value is null ? "default" : effective is null ? "failSafe" : "stored",
                revision = row?.Revision ?? 0,
            };
        }).ToList());
    }

    private static async Task<IResult> PutAsync(string key, JsonElement body, HttpContext context, AccessDbContext db, IUnitOfWork unitOfWork, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (PermissionSettings.Find(key) is not { } definition)
        {
            return Results.Problem(type: "setting-not-found", title: "その設定はありません", statusCode: StatusCodes.Status404NotFound);
        }

        if (!TryReadBody(definition, body, out var request, out var errors))
        {
            return Results.ValidationProblem(errors);
        }

        var user = SessionClaims.Read(context.User)!.Value.User;
        var now = clock.GetUtcNow();
        await unitOfWork.BeginAsync(cancellationToken);

        // 同じキーを同時に変える要求を1つずつにする（行がなければ、最初の保存どうしは主キーの重なりで 409 になる）。
        // 後から来た要求は、先の要求のコミットを待ってから読み直すので、revision の食い違いで 409 になる（後勝ちで上書きしない）。
        await using (var command = new NpgsqlCommand("SELECT 1 FROM access.permission_setting WHERE key = @key FOR UPDATE", (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction))
        {
            command.Parameters.AddWithValue("key", key);
            await command.ExecuteScalarAsync(cancellationToken);
        }

        var row = await db.PermissionSettingValues.SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        var currentRevision = row?.Revision ?? 0;
        if (currentRevision != request.ExpectedRevision)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return Conflict(definition, row?.Value, currentRevision);
        }

        var oldValue = row?.Value;
        if (row is null)
        {
            row = new PermissionSettingRecord { Key = key };
            db.PermissionSettingValues.Add(row);
        }

        row.Value = request.Value;
        row.Revision = currentRevision + 1;
        row.UpdatedAt = now;
        row.UpdatedBy = user;
        db.PermissionSettingChanges.Add(new PermissionSettingChange
        {
            Key = key, OldValue = oldValue, NewValue = request.Value, Reason = request.Reason, Revision = row.Revision, ChangedBy = user, ChangedAt = now,
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await unitOfWork.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // 行のないキーに、2人の管理者が同時に最初の値を保存した（tenant-settings.md 4.1）。
            await unitOfWork.RollbackAsync(cancellationToken);
            return Conflict(definition, null, 0);
        }

        var granted = PermissionSettings.ReadStored(definition, request.Value) ?? new HashSet<StaffRole>();
        return Results.Ok(new { key, value = granted.Select(StaffRoles.Name).Order(StringComparer.Ordinal).ToArray(), revision = row.Revision });
    }

    private static IResult Conflict(PermissionSettingDefinition definition, string? value, long revision)
    {
        var current = (PermissionSettings.ReadStored(definition, value) ?? new HashSet<StaffRole>()).Select(StaffRoles.Name).Order(StringComparer.Ordinal).ToArray();
        return Results.Json(new { title = "ほかの変更が先に保存されています。いまの値を読み直してください。", status = 409, value = current, revision }, statusCode: StatusCodes.Status409Conflict);
    }

    private sealed record PutRequest(string? Value, long ExpectedRevision, string Reason);

    /// <summary>本文 <c>{ "value": [...], "useDefault": false, "expectedRevision": n, "reason": "…" }</c>（tenant-settings.md 8節）。</summary>
    private static bool TryReadBody(PermissionSettingDefinition definition, JsonElement body, out PutRequest request, out Dictionary<string, string[]> errors)
    {
        request = new PutRequest(null, 0, string.Empty);
        errors = [];
        if (body.ValueKind != JsonValueKind.Object)
        {
            errors["body"] = ["本文は { value, useDefault, expectedRevision, reason } の形で送ってください。"];
            return false;
        }

        foreach (var property in body.EnumerateObject())
        {
            if (property.Name is not ("value" or "useDefault" or "expectedRevision" or "reason"))
            {
                errors[property.Name] = ["知らない項目です。"];
            }
        }

        var useDefault = false;
        if (body.TryGetProperty("useDefault", out var flag))
        {
            if (flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                useDefault = flag.GetBoolean();
            }
            else
            {
                errors["useDefault"] = ["true か false で指定してください。"];
            }
        }

        string? stored = null;
        var hasValue = body.TryGetProperty("value", out var value);
        if (useDefault && hasValue)
        {
            errors["value"] = ["既定値に戻すときは value を送らないでください。"];
        }
        else if (!useDefault)
        {
            if (!hasValue)
            {
                errors["value"] = ["値を指定してください。"];
            }
            else if (!PermissionSettings.TryValidate(definition, value, out _, out var error))
            {
                errors["value"] = [error!];
            }
            else
            {
                stored = JsonSerializer.Serialize(value.EnumerateArray().Select(e => e.GetString()).Order(StringComparer.Ordinal));
            }
        }

        long expected = -1;
        if (!body.TryGetProperty("expectedRevision", out var revision) || revision.ValueKind != JsonValueKind.Number || !revision.TryGetInt64(out expected) || expected < 0)
        {
            errors["expectedRevision"] = ["いまの revision（0 以上の整数）を指定してください。"];
        }

        if (!StaffEndpoints.TryReadReason(body, out var reason))
        {
            errors["reason"] = [$"変更の理由を1〜{PermissionSettings.ReasonMaxLength}文字で入力してください（患者の名前など患者情報は書かないでください）。"];
        }

        request = new PutRequest(stored, expected, reason);
        return errors.Count == 0;
    }
}
