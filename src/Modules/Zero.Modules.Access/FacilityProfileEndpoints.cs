using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>
/// 医療機関の届け出た情報の管理者の API（docs/specs/prescription-slips.md 3.10・8.2・9.1・9.2、#910、ADR-0056 の決定4）。
/// 読み書きとも管理者の職種だけ（<see cref="Operation.SettingsRead"/>・<see cref="Operation.SettingsUpdate"/>。<see cref="PermissionSettingEndpoints"/> と同じ守り）。
/// 版は追記だけで、書き換えない。判定の順：認証 → 操作の権限（403）→ 入力の形（400）→ 同じ医療機関の書き込みを1つずつにする → 頼みの ID（送り直し）→ 期待の版（409）。
/// 書き込みの 409 は中身を返さない（8.2）。名称・所在地・電話は監査・ログ・失敗の本文に出さない（9.2）。
/// </summary>
internal static class FacilityProfileEndpoints
{
    private static readonly string[] Fields = ["requestId", "expectedVersion", "name", "address", "phone", "prefectureCode", "institutionCode"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/facility-profile", ReadAsync).RequireOperation(Operation.SettingsRead);
        api.MapPost("/facility-profile/versions", RecordAsync).RequireOperation(Operation.SettingsUpdate)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16 * 1024));
    }

    private static IResult Problem(int status, string type, string title, Dictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "urn:zero:problem:" + type,
            ["title"] = title,
            ["status"] = status,
        };
        foreach (var (key, value) in extra ?? [])
        {
            body[key] = value;
        }

        return Results.Json(body, contentType: "application/problem+json", statusCode: status);
    }

    private static IResult Invalid(Dictionary<string, string[]> errors) =>
        Problem(StatusCodes.Status400BadRequest, "facility-profile-invalid", "医療機関の情報の入力が正しくありません", new() { ["errors"] = errors });

    private static IResult VersionConflict() =>
        Problem(StatusCodes.Status409Conflict, "facility-profile-version-conflict", "医療機関の情報がほかの操作で変わりました。読み直してください");

    private static IResult RequestIdReused() =>
        Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求は既に別の内容で受け付けています");

    private static async Task<IResult> ReadAsync(AccessDbContext db, IUnitOfWork unitOfWork, IStaffDirectory staff, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var current = await db.FacilityProfileVersions.AsNoTracking().OrderByDescending(v => v.Version).FirstOrDefaultAsync(ct);
        if (current is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status404NotFound, "facility-profile-not-found", "医療機関の情報はまだ記録されていません");
        }

        var body = await BodyAsync(current, staff, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(body);
    }

    private static async Task<object> BodyAsync(FacilityProfileVersionRecord row, IStaffDirectory staff, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync([row.RecordedBy], ct);
        return new
        {
            id = row.Id,
            version = row.Version,
            name = row.Name,
            address = row.Address,
            phone = row.Phone,
            prefectureCode = row.PrefectureCode,
            institutionCode = row.InstitutionCode,
            recordedAt = row.RecordedAt,
            recordedBy = new { staffId = row.RecordedBy.Value, displayName = names.TryGetValue(row.RecordedBy, out var name) ? name : null },
        };
    }

    /// <summary>本文を読んだ値（値の形を確かめた後）。</summary>
    internal sealed record Input(Guid RequestId, int ExpectedVersion, string Name, string Address, string? Phone, PrefectureCode Prefecture, MedicalInstitutionCode Institution);

    /// <summary>本文 <c>{ requestId, expectedVersion, name, address, phone, prefectureCode, institutionCode }</c>（8.2）。知らない項目・欠けた項目・値の形の誤りは 400。</summary>
    internal static Input? ReadBody(JsonElement body, Dictionary<string, string[]> errors)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            errors["body"] = ["本文の形が正しくありません"];
            return null;
        }

        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        try
        {
            foreach (var property in body.EnumerateObject())
            {
                if (!Fields.Contains(property.Name, StringComparer.Ordinal) || properties.ContainsKey(property.Name))
                {
                    errors[property.Name.Length <= 50 && property.Name.All(char.IsAsciiLetterOrDigit) ? property.Name : "body"] = ["知らない項目です"];
                    continue;
                }

                properties[property.Name] = property.Value;
            }
        }
        catch (InvalidOperationException)
        {
            // 項目の名前が UTF-8 として読めない（#221）。
            errors["body"] = ["本文の文字の形（UTF-8）が正しくありません"];
            return null;
        }

        string? Text(string name, bool required)
        {
            if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                if (required)
                {
                    errors[name] = ["入力してください"];
                }

                return null;
            }

            if (value.ValueKind != JsonValueKind.String)
            {
                errors[name] = ["文字で入力してください"];
                return null;
            }

            try
            {
                return value.GetString();
            }
            catch (InvalidOperationException)
            {
                errors[name] = ["本文の文字の形（UTF-8）が正しくありません"];
                return null;
            }
        }

        var requestText = Text("requestId", required: true);
        var requestId = Guid.Empty;
        if (requestText is not null && (!Guid.TryParse(requestText, out requestId) || requestId == Guid.Empty))
        {
            errors["requestId"] = ["要求の識別子が正しくありません"];
        }

        var expected = -1;
        if (!properties.TryGetValue("expectedVersion", out var expectedElement) || expectedElement.ValueKind != JsonValueKind.Number
            || !expectedElement.TryGetInt32(out expected) || expected < 0)
        {
            errors["expectedVersion"] = ["今の版の番号（初めてなら 0）を指定してください"];
        }

        var nameText = Text("name", required: true);
        var name = nameText is null ? null : FacilityProfileRules.Name(nameText, errors);
        var addressText = Text("address", required: true);
        var address = addressText is null ? null : FacilityProfileRules.Address(addressText, errors);
        var phone = Text("phone", required: false);
        if (phone is not null)
        {
            FacilityProfileRules.Phone(phone, errors);
        }

        var prefectureText = Text("prefectureCode", required: true);
        var prefecture = prefectureText is null ? null : FacilityProfileRules.Prefecture(prefectureText, errors);
        var institutionText = Text("institutionCode", required: true);
        var institution = institutionText is null ? null : FacilityProfileRules.Institution(institutionText, errors);

        if (errors.Count > 0 || name is null || address is null || prefecture is null || institution is null)
        {
            return null;
        }

        return new Input(requestId, expected, name, address, phone, prefecture.Value, institution.Value);
    }

    private static bool SameContent(FacilityProfileVersionRecord row, Input input) =>
        row.Name == input.Name && row.Address == input.Address && row.Phone == input.Phone && row.PrefectureCode == input.Prefecture.Value
        && row.InstitutionCode == input.Institution.Value && (row.PrevVersion ?? 0) == input.ExpectedVersion;

    private static async Task<IResult> RecordAsync(
        JsonElement body, AccessDbContext db, IUnitOfWork unitOfWork, ITenantContext tenantContext, ICurrentUser currentUser, IStaffDirectory staff,
        IAuditRecorder audit, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (ReadBody(body, errors) is not { } input)
        {
            return Invalid(errors);
        }

        var me = currentUser.StaffId ?? throw new InvalidOperationException("職員に結びつかない利用者が設定の更新の権限を持っています。");
        await unitOfWork.BeginAsync(ct);

        // 同じ医療機関の記録を1つずつにする（期待の版の比べと追記の間に、ほかの記録が割り込まないように。最後の守りは版の番号の一意）。
        await using (var command = new NpgsqlCommand(
                         "SELECT pg_advisory_xact_lock(hashtextextended('access.facility_profile:' || @tenant, 0))",
                         (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction))
        {
            command.Parameters.AddWithValue("tenant", tenantContext.Required.Value.ToString());
            await command.ExecuteScalarAsync(ct);
        }

        // 頼みの ID（送り直し）：同じ職員・同じ中身（期待の版を含む）なら、同じ版を 200 で返す。別の職員・別の中身なら 409（前の中身は返さない）。
        // 頼みの ID の一意は医療機関ごと（DB の UNIQUE (tenant_id, request_id)）なので、別の医療機関の同じ ID はここで見えず、新しい記録になる。
        var existing = await db.FacilityProfileVersions.AsNoTracking().SingleOrDefaultAsync(v => v.RequestId == input.RequestId, ct);
        if (existing is not null)
        {
            if (existing.RecordedBy != me || !SameContent(existing, input))
            {
                await unitOfWork.RollbackAsync(ct);
                return RequestIdReused();
            }

            var resent = await BodyAsync(existing, staff, ct);
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(resent);
        }

        var current = await db.FacilityProfileVersions.AsNoTracking().OrderByDescending(v => v.Version).Select(v => (int?)v.Version).FirstOrDefaultAsync(ct) ?? 0;
        if (current != input.ExpectedVersion)
        {
            await unitOfWork.RollbackAsync(ct);
            return VersionConflict();
        }

        var row = new FacilityProfileVersionRecord
        {
            Id = Guid.NewGuid(),
            Version = current + 1,
            PrevVersion = current == 0 ? null : current,
            Name = input.Name,
            Address = input.Address,
            Phone = input.Phone,
            PrefectureCode = input.Prefecture.Value,
            InstitutionCode = input.Institution.Value,
            RecordedBy = me,
            RequestId = input.RequestId,
        };
        db.FacilityProfileVersions.Add(row);

        // 監査には「版を記録した」ことと版の ID だけを残す（名称・所在地などの値は入れない。9.2）。
        audit.Record(new AuditEvent(AuditAction.FacilityProfileRecorded, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.FacilityProfileVersion, AuditTargetId.From(row.Id)),
        });

        try
        {
            await db.SaveChangesAsync(ct);
            await unitOfWork.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // 勧告ロックで1つずつにしているので通常は起きない（最後の守り）。
            db.ChangeTracker.Clear();
            await unitOfWork.RollbackAsync(ct);
            return VersionConflict();
        }

        var created = await BodyAsync(row, staff, ct);
        return Results.Json(created, statusCode: StatusCodes.Status201Created);
    }
}
