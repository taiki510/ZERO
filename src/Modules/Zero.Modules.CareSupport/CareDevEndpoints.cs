using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Zero.Modules.CareSupport;

/// <summary>
/// 架空の連携元にデータを入れる・読めない状態にする口（docs/specs/care-followup.md 9.4節。e2e と試験の準備に使う）。
/// 架空の連携元と同じく、環境が Development・Testing のときだけ経路に載せる（宿主のモジュールが決める）。
/// セッションの認証と偽造リクエスト対策を通し、操作 care.enrollment.manage を求める。入れる先は、ログインした職員のセッションの医療機関の連携元だけで、
/// 本文で医療機関を指定できない（本文に医療機関の欄があれば、黙って無視せず 400）。
/// </summary>
internal static class CareDevEndpoints
{
    private const int MaxBundleBytes = 1024 * 1024;

    /// <summary>POST /api/dev/care-source/bundles：本文は FHIR の Bundle（JSON）そのもの。同じ種類と論理IDのリソースは差し替え、なければ足す。</summary>
    public static async Task<IResult> LoadAsync(HttpRequest request, CareDb care, CareSourceResolver sources, CancellationToken ct)
    {
        if (request.ContentLength is > MaxBundleBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        using var reader = new StreamReader(request.Body);
        var text = await reader.ReadToEndAsync(ct);
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.EnumerateObject().Any(p => p.Name.Contains("tenant", StringComparison.OrdinalIgnoreCase)))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["body"] = ["医療機関は本文で指定できません。ログインした職員の医療機関の連携元に入ります"],
                });
            }
        }
        catch (JsonException)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["JSON として読めません"] });
        }

        if (await FixtureAsync(care, sources, ct) is not { } fixture)
        {
            return CareInput.NotConfigured();
        }

        return fixture.TryLoad(text, out var count, out var error)
            ? Results.Ok(new { loaded = count })
            : Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = [error!] });
    }

    /// <summary>PUT /api/dev/care-source/availability：本文 { available, failAfterReads? }。</summary>
    public static async Task<IResult> AvailabilityAsync(JsonElement body, CareDb care, CareSourceResolver sources, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "available", "failAfterReads");
        var available = input.Bool("available", "available は true か false で指定してください");
        int? failAfter = null;
        if (input.Element("failAfterReads") is { } element)
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var n) && n >= 0)
            {
                failAfter = n;
            }
            else
            {
                input.Errors["failAfterReads"] = ["0 以上の整数で指定してください"];
            }
        }

        if (input.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        if (await FixtureAsync(care, sources, ct) is not { } fixture)
        {
            return CareInput.NotConfigured();
        }

        fixture.SetAvailability(available, failAfter);
        return Results.Ok(new { available, failAfterReads = failAfter });
    }

    private static async Task<Zero.CareSupport.Fhir.FixtureClinicalSource?> FixtureAsync(CareDb care, CareSourceResolver sources, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        var source = await sources.CurrentAsync(ct);
        await care.UnitOfWork.RollbackAsync(ct);
        return source?.Fixture;
    }
}
