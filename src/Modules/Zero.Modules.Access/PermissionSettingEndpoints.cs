using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Zero.Kernel.Data;
using Zero.Kernel.Settings;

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
        api.MapGet("/settings", ListAsync).RequireOperation(Operation.SettingsRead).AllowWhileReviewing();
        api.MapPut("/settings/{key}", PutAsync).RequireOperation(Operation.SettingsUpdate).AllowWhileReviewing()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16 * 1024)); // tenant-settings.md 8節
    }

    private static async Task<IResult> ListAsync(
        AccessDbContext db, IUnitOfWork unitOfWork, [FromServices] IEnumerable<ITenantSettingListing> listings, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await db.PermissionSettingValues.AsNoTracking().ToListAsync(cancellationToken);

        // ほかのモジュールが持つ設定（#534 の architect の答え）。中身の意味は知らず、区分 Permission の定義の後に並べるだけ。
        var others = new List<TenantSettingListItem>();
        foreach (var listing in listings)
        {
            others.AddRange((await listing.ListAsync(cancellationToken)).Where(item => item.ShownInSettings));
        }

        await unitOfWork.RollbackAsync(cancellationToken);
        var permissions = PermissionSettings.All.Select(definition =>
        {
            var row = rows.FirstOrDefault(r => r.Key == definition.Key);
            var effective = PermissionSettings.ReadStored(definition, row?.Value);
            return (object)new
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
        });
        var moduleSettings = others.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => (object)new
        {
            key = o.Key,
            category = o.Category,
            valueType = o.ValueType,
            min = o.Min,
            max = o.Max,
            unit = o.Unit,
            defaultValue = o.DefaultValue,
            value = o.Value,
            source = o.Source,
            revision = o.Revision,
        });
        return Results.Ok(permissions.Concat(moduleSettings).ToList());
    }

    /// <summary>
    /// 権限の設定は、1人で変えられない：申請を足し、別の管理者の承認で適用する（staff-administration.md 5.9・11.3）。承認待ちなら 202、
    /// 兼務を認めている医療機関で自分が承認したことになれば 200。ほかの設定（auth.* を含む）は、設定を持つ側が1人の変更として保存する。
    /// </summary>
    private static async Task<IResult> PutAsync(
        string key, JsonElement body, HttpContext context, AccessDbContext db, IUnitOfWork unitOfWork, AdminOperationGuard guard, StaffChangeService changes,
        [FromServices] IEnumerable<ITenantSettingWriter> writers, CancellationToken cancellationToken)
    {
        if (PermissionSettings.Find(key) is not { } definition)
        {
            // 設定を持つモジュールに渡す（監査の設定など。#86）。設定のモジュールができるまでの仮の受け渡し。
            return writers.FirstOrDefault(w => w.Owns(key)) is { } writer
                ? await PutModuleSettingAsync(key, body, context, writer, cancellationToken)
                : Results.Problem(type: "setting-not-found", title: "その設定はありません", statusCode: StatusCodes.Status404NotFound);
        }

        if (!TryReadBody(definition, body, out var request, out var errors))
        {
            return Results.ValidationProblem(errors);
        }

        var user = SessionClaims.Read(context.User)!.Value.User;
        await guard.BeginAsync(cancellationToken);
        if (!await guard.LockUsersAsync(user, user, cancellationToken))
        {
            await guard.DenyAsync(Operation.SettingsUpdate, user);
            return StaffProblems.NotAllowed();
        }

        // 設定を変える道は、どれも医療機関ごとの勧告ロックの後なので、ここで読んだ版は適用まで変わらない。
        var row = await db.PermissionSettingValues.AsNoTracking().SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        var revision = row?.Revision ?? 0;
        if (revision != request.ExpectedRevision)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return Conflict(definition, row?.Value, revision);
        }

        var change = new StaffChangeRequest
        {
            Kind = StaffChangeKinds.PermissionSetting, SettingKey = key, BaseSettingRevision = checked((int)revision), BaseSettingValue = row?.Value,
            RequestedSettingValue = PermissionSettings.ToRequested(request.Value), Reason = request.Reason,
        };
        return await changes.SubmitAsync(user, change, _ => Results.Ok(new { key, value = Granted(definition, request.Value), revision = revision + 1 }), cancellationToken);
    }

    private static string[] Granted(PermissionSettingDefinition definition, string? value) =>
        [.. (PermissionSettings.ReadStored(definition, value) ?? new HashSet<StaffRole>()).Select(StaffRoles.Name).Order(StringComparer.Ordinal)];

    /// <summary>
    /// ほかのモジュールの設定を保存する。本文の形は同じ <c>{ value, useDefault, expectedRevision, reason }</c>（tenant-settings.md 8節）。
    /// 値の検証と保存・監査の記録は、設定を持つモジュールが行う。
    /// </summary>
    private static async Task<IResult> PutModuleSettingAsync(string key, JsonElement body, HttpContext context, ITenantSettingWriter writer, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (body.ValueKind != JsonValueKind.Object)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["本文は { value, useDefault, expectedRevision, reason } の形で送ってください。"] });
        }

        foreach (var property in body.EnumerateObject())
        {
            if (property.Name is not ("value" or "useDefault" or "expectedRevision" or "reason"))
            {
                errors[property.Name] = ["知らない項目です。"];
            }
        }

        var useDefault = body.TryGetProperty("useDefault", out var flag) && flag.ValueKind == JsonValueKind.True;
        if (body.TryGetProperty("useDefault", out flag) && flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            errors["useDefault"] = ["true か false で指定してください。"];
        }

        // value の null は「送らない」と同じに読む（既定に戻すとき、画面が value: null を添えて送っても通す。#545 の状態の表示名の設定）。
        var hasValue = body.TryGetProperty("value", out var value) && value.ValueKind != JsonValueKind.Null;
        if (useDefault == hasValue)
        {
            errors["value"] = [useDefault ? "既定値に戻すときは value を送らないでください。" : "値を指定してください。"];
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

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var user = SessionClaims.Read(context.User)!.Value.User;
        var result = await writer.WriteAsync(new TenantSettingWrite(key, useDefault ? null : value.Clone(), expected, reason, user), cancellationToken);
        return result switch
        {
            TenantSettingWriteResult.Saved saved => Results.Ok(new { key, value = saved.Value, revision = saved.Revision }),
            TenantSettingWriteResult.Invalid invalid => Results.ValidationProblem(new Dictionary<string, string[]> { ["value"] = [invalid.Error] }),
            TenantSettingWriteResult.Conflict conflict => Results.Json(
                new { title = "ほかの変更が先に保存されています。いまの値を読み直してください。", status = 409, revision = conflict.CurrentRevision },
                statusCode: StatusCodes.Status409Conflict),
            TenantSettingWriteResult.NotAllowed => StaffProblems.NotAllowed(),
            _ => throw new InvalidOperationException(),
        };
    }

    private static IResult Conflict(PermissionSettingDefinition definition, string? value, long revision)
    {
        return Results.Json(new { title = "ほかの変更が先に保存されています。いまの値を読み直してください。", status = 409, value = Granted(definition, value), revision }, statusCode: StatusCodes.Status409Conflict);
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
