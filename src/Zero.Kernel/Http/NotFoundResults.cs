using Microsoft.AspNetCore.Http;

namespace Zero.Kernel.Http;

/// <summary>
/// 「存在しない」の応答（docs/specs/tenant-isolation.md 6節）。別の医療機関のIDを指定されたときも、本当に存在しないときと
/// まったく同じ応答にする。存在するかどうかで文言を変えない。
/// </summary>
public static class NotFoundResults
{
    /// <summary>パスで指定した対象が見えない・更新や削除の対象が見えない：404 の ProblemDetails。</summary>
    public static IResult NotFound() => Results.Problem(title: "見つかりません", statusCode: StatusCodes.Status404NotFound);

    /// <summary>本文の中で参照したIDが見えない：その項目に「存在しません」とする 400 の ValidationProblem。</summary>
    public static IResult ReferenceNotFound(string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        return Results.ValidationProblem(new Dictionary<string, string[]> { [field] = ["存在しません"] });
    }
}
