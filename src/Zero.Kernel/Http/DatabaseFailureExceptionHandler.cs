using System.Diagnostics;
using System.Text;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Kernel.Data;

namespace Zero.Kernel.Http;

/// <summary>
/// 応答の問題の種類（ProblemDetails の type）。画面はこの値で扱いを分ける（docs/specs/audit-integrity-chain.md 7節「画面の約束」）。
/// </summary>
public static class ProblemTypes
{
    /// <summary>一時的な障害（DBにつながらない、ロックの待ちが上限を超えたなど）。取り消し済みなので、同じ操作をし直してよい。</summary>
    public const string TemporarilyUnavailable = "urn:zero:problem:temporarily-unavailable";

    /// <summary>
    /// コミットの結果が分からない。保存されたかもしれない。冪等キーのない操作は自動で再送せず、保存されたかを確かめてから操作し直す。
    /// </summary>
    public const string CommitOutcomeUnknown = "urn:zero:problem:commit-outcome-unknown";

    /// <summary>回数・同時実行数の上限に当たった（429。#146）。しばらく待ってから試す。どの上限に当たったかは示さない。</summary>
    public const string TooManyRequests = "urn:zero:problem:too-many-requests";

    /// <summary>不具合・設定の誤り（権限不足、制約の違反など）。繰り返しても直らない。</summary>
    public const string InternalError = "urn:zero:problem:internal-error";
}

/// <summary>
/// 要求の処理で出た例外を、決まった応答に変える（audit-integrity-chain.md 7節の表）。
/// 本文は種類・題名・状態・追跡IDだけで、例外の文言・パス・要求の値を入れない（閲覧の失敗で患者情報や患者IDを返さない。NFR-016 の3・4）。
/// ここで処理済みにした例外は、ASP.NET Core の例外の処理がログを出さない（.NET 10 の既定）ので、500 はここで記録する（#1424）。
/// 記録するのは、追跡ID・例外の型の連なり・SQLSTATE・呼び出しの場所だけ。例外の文言・Data・要求のパスは、値（患者情報や患者ID）が入りうるので出さない。
/// </summary>
internal sealed partial class DatabaseFailureExceptionHandler(ILogger<DatabaseFailureExceptionHandler> logger) : IExceptionHandler
{
    /// <summary>一時的な障害として扱う SQLSTATE（PostgreSQL 17 付録A）。</summary>
    private static readonly HashSet<string> TransientStates = new(StringComparer.Ordinal)
    {
        PostgresErrorCodes.LockNotAvailable, // 55P03：lock_timeout
        PostgresErrorCodes.QueryCanceled, // 57014
        PostgresErrorCodes.SerializationFailure, // 40001
        PostgresErrorCodes.DeadlockDetected, // 40P01
        PostgresErrorCodes.AdminShutdown, // 57P01
        PostgresErrorCodes.CrashShutdown, // 57P02
        PostgresErrorCodes.CannotConnectNow, // 57P03
        PostgresErrorCodes.TooManyConnections, // 53300
    };

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (exception is BadHttpRequestException)
        {
            return false; // 要求の形の誤り（本文が大きすぎるなど）は、ASP.NET Core の既定の扱いに任せる
        }

        var (status, type, title) = Classify(exception);
        var traceId = Activity.Current?.Id ?? httpContext.TraceIdentifier;
        if (status == StatusCodes.Status500InternalServerError && logger.IsEnabled(LogLevel.Error))
        {
            LogInternalError(logger, traceId, Describe(exception));
        }

        httpContext.Response.StatusCode = status;
        await httpContext.Response.WriteAsJsonAsync(
            new
            {
                type,
                title,
                status,
                traceId,
            },
            options: null,
            contentType: "application/problem+json",
            cancellationToken: cancellationToken);
        return true;
    }

    internal static (int Status, string Type, string Title) Classify(Exception exception)
    {
        if (exception is CommitOutcomeUnknownException)
        {
            return (StatusCodes.Status503ServiceUnavailable, ProblemTypes.CommitOutcomeUnknown,
                "保存されたかどうか分かりません。同じ操作をする前に、保存されたかを確かめてください。");
        }

        // EF Core は、一時的な障害と見た失敗を InvalidOperationException に包んで投げる（読み：中が PostgresException など。
        // 保存：中が DbUpdateException で、その中が DB の例外）。中が DB の失敗のときだけ包みを解く（ほかの InvalidOperationException は不具合）。
        var root = exception is InvalidOperationException { InnerException: DbUpdateException or NpgsqlException or TimeoutException }
            ? exception.InnerException
            : exception;
        if (root is DbUpdateException { InnerException: { } inner })
        {
            root = inner;
        }

        var transient = root switch
        {
            PostgresException postgres => TransientStates.Contains(postgres.SqlState) || postgres.SqlState.StartsWith("08", StringComparison.Ordinal),
            NpgsqlException => true, // サーバーの応答でない失敗（つながらない、接続が切れた、時間切れ）
            TimeoutException => true,
            _ => false,
        };
        return transient
            ? (StatusCodes.Status503ServiceUnavailable, ProblemTypes.TemporarilyUnavailable, "一時的に処理できませんでした。少し待ってから、もう一度操作してください（保存されていません）。")
            : (StatusCodes.Status500InternalServerError, ProblemTypes.InternalError, "処理できませんでした。管理者に連絡してください。");
    }

    /// <summary>例外と中の例外を、外から順に「型（SQLSTATE）」と呼び出しの場所で書き出す。文言は読まない。</summary>
    private static string Describe(Exception exception)
    {
        var text = new StringBuilder();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            text.Append(current.GetType().FullName);
            if (current is PostgresException postgres)
            {
                text.Append(" SQLSTATE=").Append(postgres.SqlState);
            }

            text.AppendLine().AppendLine(current.StackTrace);
        }

        return text.ToString();
    }

    [LoggerMessage(EventId = 8402, Level = LogLevel.Error, Message = "500 を返しました（追跡ID {TraceId}）。例外：{Exceptions}")]
    private static partial void LogInternalError(ILogger logger, string traceId, string exceptions);
}
