using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Zero.Modules.Platform;

/// <summary>GET /api/system/status の応答。</summary>
public sealed record SystemStatus(
    string Status,
    Guid InstanceId,
    DateTimeOffset InstanceCreatedAt,
    string ApplicationVersion);

internal static class SystemStatusEndpoint
{
    private static readonly string ApplicationVersion =
        typeof(SystemStatusEndpoint).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    internal static async Task<IResult> HandleAsync(PlatformDbContext db, CancellationToken cancellationToken)
    {
        InstanceRecord? instance;
        try
        {
            instance = await db.Instance
                .AsNoTracking()
                .OrderBy(x => x.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);
        }
        catch (NpgsqlException)
        {
            return Results.Problem(
                title: "データベースに接続できません",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (instance is null)
        {
            return Results.Problem(
                title: "データベースが初期化されていません",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        return Results.Ok(new SystemStatus("ok", instance.Id, instance.CreatedAt, ApplicationVersion));
    }
}
