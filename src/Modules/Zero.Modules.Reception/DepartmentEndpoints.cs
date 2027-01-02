using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.Reception;

/// <summary>
/// 診療科の設定（#1635、M4-07a）。追加と、名前・並び順・使う／使わないの変更。診療科は消せない（消す口を作らない）。
/// 受付と予約は診療科の ID だけを持つので、名前を変えると過去の分も新しい名前で出る。変更は追記だけの reception.department_change に残す。
/// 患者の情報は扱わない。
/// </summary>
internal static class DepartmentEndpoints
{
    private const int DisplayOrderMax = 9999;

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/admin/departments", ListAsync).RequireOperation(Operation.SettingsRead);
        api.MapPost("/admin/departments", CreateAsync).RequireOperation(Operation.SettingsUpdate);
        api.MapPut("/admin/departments/{departmentId}", UpdateAsync).RequireOperation(Operation.SettingsUpdate);
    }

    /// <summary>使わないものも含めた一覧（受付と予約の選択肢と同じ順）。最後の変更（日時・職員・そのときに変えた名前の前の値）を付ける。記録がなければ null。</summary>
    private static async Task<IResult> ListAsync(EncounterStore store, IStaffDirectory staff, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var departments = await store.Db.Departments.AsNoTracking().OrderBy(d => d.DisplayOrder).ThenBy(d => d.Code).ToListAsync(ct);
        var changes = store.Db.DepartmentChanges.AsNoTracking();
        var latest = (await changes.Where(c => !changes.Any(o => o.DepartmentId == c.DepartmentId && o.Revision > c.Revision)).ToListAsync(ct))
            .ToDictionary(c => c.DepartmentId);
        var names = await ReceptionEndpoints.StaffRefsAsync(staff, latest.Values.Select(c => c.ChangedBy), ct);
        var rows = departments.Select(d => Json(d, latest.TryGetValue(d.Id, out var c)
            ? new { changedAt = c.ChangedAt, changedBy = names(c.ChangedBy), previousName = c.PreviousName }
            : null)).ToList();
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new { departments = rows });
    }

    private static object Json(DepartmentRow d, object? lastChange = null) =>
        new { departmentId = d.Id.Value, name = d.Name, displayOrder = d.DisplayOrder, active = d.Active, revision = d.Revision, lastChange };

    private static async Task<IResult> CreateAsync(
        JsonElement body, EncounterStore store, ITenantContext tenant, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "requestId", "name", "displayOrder");
        if (!Guid.TryParse(input.String("requestId", "要求の指定が正しくありません"), out var requestId) || requestId == Guid.Empty)
        {
            input.Errors["requestId"] = ["要求の指定が正しくありません"];
        }

        var name = input.String("name", "名前は文字で入れてください")?.Trim();
        if (name is null || !DepartmentNames.IsValid(name))
        {
            input.Errors["name"] = ["名前は1〜40文字で、改行や見えない文字を使わずに入れてください"];
        }

        var order = ReadDisplayOrder(input);
        if (input.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        var (now, _) = await store.ClockAsync(ct);
        await LockAsync(unitOfWork, tenant, ct);

        // 符号は画面に出さず、要求の番号から作る。応答が届かず送り直したときに、2つ目を足さないため（同じ符号を先に見る）。
        var code = requestId.ToString("N")[..10];
        if (await store.Db.Departments.AsNoTracking().SingleOrDefaultAsync(d => d.Code == code, ct) is { } existing)
        {
            await unitOfWork.RollbackAsync(ct);
            return existing.Name == name && existing.DisplayOrder == order
                ? Results.Ok(Json(existing))
                : ReceptionEndpoints.Problem(StatusCodes.Status409Conflict, "department-request-conflict", "前に送った内容と違います。一覧を確かめてください");
        }

        if (await CheckSameNameAsync(store.Db, name!, null, ct) is { } sameName)
        {
            await unitOfWork.RollbackAsync(ct);
            return sameName;
        }

        var row = new DepartmentRow { Id = DepartmentId.New(), Code = code, Name = name!, DisplayOrder = order, Active = true };
        store.Db.Departments.Add(row);
        await store.Db.SaveChangesAsync(ct);
        await RecordChangeAsync(store, recorder, row, "created", null, now, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Json(Json(row), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdateAsync(
        DepartmentId departmentId, JsonElement body, EncounterStore store, ITenantContext tenant, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var (now, _) = await store.ClockAsync(ct);
        await LockAsync(unitOfWork, tenant, ct);
        var row = await store.Db.Departments.SingleOrDefaultAsync(d => d.Id == departmentId, ct);
        if (row is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "name", "displayOrder", "active", "expectedRevision");
        var name = input.String("name", "名前は文字で入れてください");
        // 保存してある名前と同じなら、そのまま通す（前からある名前を、ほかの欄の変更のたびに検査しない）。
        var renamed = !string.Equals(name, row.Name, StringComparison.Ordinal);
        if (renamed)
        {
            name = name?.Trim();
            renamed = !string.Equals(name, row.Name, StringComparison.Ordinal);
            if (name is null || (renamed && !DepartmentNames.IsValid(name)))
            {
                input.Errors["name"] = ["名前は1〜40文字で、改行や見えない文字を使わずに入れてください"];
            }
        }

        var order = ReadDisplayOrder(input);
        if (input.Element("active") is not { ValueKind: JsonValueKind.True or JsonValueKind.False })
        {
            input.Errors["active"] = ["使うかどうかを入れてください"];
        }

        var active = input.Bool("active", "使うかどうかを入れてください");
        var expected = input.Element("expectedRevision") is { ValueKind: JsonValueKind.Number } r && r.TryGetInt32(out var rev) ? rev : 0;
        if (expected < 1)
        {
            input.Errors["expectedRevision"] = ["版の指定が正しくありません"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        if (row.Revision != expected)
        {
            await unitOfWork.RollbackAsync(ct);
            return ReceptionEndpoints.Problem(StatusCodes.Status409Conflict, "department-revision-conflict", "ほかの変更が先に保存されています",
                new() { ["revision"] = row.Revision });
        }

        if (renamed && await CheckSameNameAsync(store.Db, name!, row.Id, ct) is { } sameName)
        {
            await unitOfWork.RollbackAsync(ct);
            return sameName;
        }

        // 使う診療科が1つもなくなると、受付も予約も作れない。2人が別々の診療科を同時に「使わない」にしても残るように、ロックの下で確かめる。
        if (row.Active && !active && !await store.Db.Departments.AsNoTracking().AnyAsync(d => d.Id != row.Id && d.Active, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return ReceptionEndpoints.Problem(StatusCodes.Status409Conflict, "department-last-active", "使う診療科がなくなると、受付も予約も作れません");
        }

        if (!renamed && row.DisplayOrder == order && row.Active == active)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(Json(row));
        }

        var previousName = renamed ? row.Name : null;
        row.Name = renamed ? name! : row.Name;
        row.DisplayOrder = order;
        row.Active = active;
        row.Revision++;
        await store.Db.SaveChangesAsync(ct);
        await RecordChangeAsync(store, recorder, row, "updated", previousName, now, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(Json(row));
    }

    private static int ReadDisplayOrder(RequestBody input)
    {
        if (input.Element("displayOrder") is { ValueKind: JsonValueKind.Number } e && e.TryGetInt32(out var n) && n is >= 0 and <= DisplayOrderMax)
        {
            return n;
        }

        input.Errors["displayOrder"] = ["並び順は 0〜9999 の数で入れてください"];
        return 0;
    }

    /// <summary>使わない診療科とも比べる。呼ぶ前に <see cref="LockAsync"/> を取る。</summary>
    private static async Task<IResult?> CheckSameNameAsync(ReceptionDbContext db, string name, DepartmentId? self, CancellationToken ct)
    {
        var key = DepartmentNames.Key(name);
        var all = await db.Departments.AsNoTracking().Select(d => new { d.Id, d.Name, d.Active }).ToListAsync(ct);
        var same = all.Where(d => d.Id != self && DepartmentNames.Key(d.Name) == key).OrderByDescending(d => d.Active).FirstOrDefault();
        return same is null
            ? null
            : ReceptionEndpoints.Problem(StatusCodes.Status409Conflict, "department-name-exists", "同じ名前の診療科があります",
                new() { ["departmentId"] = same.Id.Value, ["active"] = same.Active });
    }

    /// <summary>診療科の追加と変更を、医療機関ごとに1つずつにする（名前の重なりと、使う診療科が残ることを守る）。</summary>
    private static async Task LockAsync(IUnitOfWork unitOfWork, ITenantContext tenant, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('reception.department:' || @t, 0))",
            (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("t", tenant.Required.Value.ToString());
        await command.ExecuteScalarAsync(ct);
    }

    private static async Task RecordChangeAsync(
        EncounterStore store, IAuditRecorder recorder, DepartmentRow row, string kind, string? previousName, DateTimeOffset now, CancellationToken ct)
    {
        var change = new DepartmentChangeRow
        {
            Id = Guid.CreateVersion7(), DepartmentId = row.Id, Kind = kind, Name = row.Name, PreviousName = previousName,
            DisplayOrder = row.DisplayOrder, Active = row.Active, Revision = row.Revision, ChangedAt = now, ChangedBy = store.CurrentStaff,
        };
        store.Db.DepartmentChanges.Add(change);
        recorder.Record(new AuditEvent(AuditAction.DepartmentChanged, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.DepartmentChange, new AuditTargetId(change.Id)),
        });
        await store.Db.SaveChangesAsync(ct);
    }
}
