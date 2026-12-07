using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Zero.Kernel.Data;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Access;

/// <summary>
/// HTTP の認可の仕組み（<see cref="OperationAuthorization"/>）の外で拒んだ要求を、拒否の記録（access.authorization_denial）に残す公開の口
/// （REQ-701 の5。docs/specs/fhir-read-api.md 7.1節の2・3。#308 の FHIR の口が、クライアントの範囲と職員の操作で拒んだときに使う）。
/// 医療機関は ITenantContext から、利用者は ICurrentUser から決め、引数では受け取らない。作業の単位のトランザクションを呼ぶ側が開き、コミットする
/// （監査の記録と同じトランザクションで書くため）。要求の値（患者IDなど）は入れない。
/// </summary>
public interface IAuthorizationDenialLog
{
    /// <summary>
    /// 拒否を1行積む。<paramref name="operationCode"/> は拒んだ操作の符号（小文字の英字・数字・下線を点でつないだ形、100文字以内。患者情報を含めない）。
    /// 業務画面に進めるセッションの利用者がいなければ <see cref="InvalidOperationException"/>。
    /// </summary>
    Task RecordAsync(string operationCode, CancellationToken cancellationToken);
}

internal sealed partial class AuthorizationDenialLog(AccessDbContext db, IUnitOfWork unitOfWork, ICurrentUser user, TimeProvider clock, IHttpContextAccessor http)
    : IAuthorizationDenialLog
{
    public async Task RecordAsync(string operationCode, CancellationToken cancellationToken)
    {
        if (operationCode is null || operationCode.Length > 100 || !CodePattern().IsMatch(operationCode))
        {
            throw new ArgumentException("操作の符号の形が正しくありません。", nameof(operationCode));
        }

        var actor = user.UserId ?? throw new InvalidOperationException("拒否の記録には、業務画面に進めるセッションの利用者が要ります。");
        await unitOfWork.BeginAsync(cancellationToken);
        db.Denials.Add(new AuthorizationDenial
        {
            ActorUserId = actor, Operation = operationCode, OccurredAt = clock.GetUtcNow(),
            ClientAddress = http.HttpContext?.Connection.RemoteIpAddress?.ToString(),
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*\\z")]
    private static partial Regex CodePattern();
}
