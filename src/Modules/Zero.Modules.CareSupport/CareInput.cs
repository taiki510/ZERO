using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Zero.CareSupport.Core;
using Zero.Kernel.Http;
using Zero.Modules.Audit;

namespace Zero.Modules.CareSupport;

/// <summary>
/// 継続管理の API の入力の読み方と、失敗の応答（docs/specs/care-followup.md 8.2・8.5節）。誤りの文・応答の本文・ログに入力の値（患者番号・メモ）を写さない。
/// </summary>
internal static class CareInput
{
    public const int NoteMaxLength = 2000;

    /// <summary>problem+json の応答（本体と同じ形。type は urn:zero:problem:&lt;符号&gt;）。</summary>
    public static IResult Problem(int status, string code, string title, IReadOnlyDictionary<string, object?>? extensions = null)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "urn:zero:problem:" + code, ["title"] = title, ["status"] = status };
        foreach (var (name, value) in extensions ?? new Dictionary<string, object?>())
        {
            body[name] = value;
        }

        return Results.Json(body, contentType: "application/problem+json", statusCode: status);
    }

    public static IResult NotFound() => NotFoundResults.NotFound();

    public static IResult NotConfigured() =>
        Problem(StatusCodes.Status409Conflict, "care-source-not-configured", "この医療機関には連携元が構成されていません");

    public static IResult SourceUnavailable() =>
        Problem(StatusCodes.Status503ServiceUnavailable, "care-source-unavailable", "連携元を読めませんでした。しばらく待ってから、もう一度操作してください（何も保存していません）");

    public static IResult PatientMismatch() =>
        Problem(StatusCodes.Status409Conflict, "patient-mismatch", "開いている患者と作業・台帳の患者が違います。一覧から開き直してください");

    /// <summary>
    /// 開いている患者と違う患者への書き込みを拒んだ記録（care.patient_mismatch_rejected）。開いているトランザクションを取り消し、新しいトランザクションで書く。
    /// 送ってすぐ接続を切っても記録を避けられないよう、要求の CancellationToken は渡さず、自分の時間の上限を持つ（docs/specs/care-enrollment.md 6.2、lessons #85）。
    /// </summary>
    public static async Task RecordPatientMismatchAsync(IAuditRecorder audit, AuditTarget target)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await audit.RecordFailureAsync(new AuditEvent(AuditAction.CarePatientMismatchRejected, AuditOutcome.Denied) { Target = target }, timeout.Token);
    }

    public static IResult TaskClosed() => Problem(StatusCodes.Status409Conflict, "task-closed", "この作業はもう閉じています");

    /// <summary>
    /// 版が古い。<paramref name="lastChange"/> は最後に変えた職員の表示名・日時・自分か（12.11 の3。作業にだけ添える）。
    /// 変えたのが自分（別のタブ）のこともあるので、文は「ほかの職員」と決めつけない。
    /// </summary>
    public static IResult VersionConflict(object? lastChange = null) =>
        Problem(StatusCodes.Status409Conflict, "version-conflict", "読んだ後に変更されました。最新の内容を読み直してください",
            lastChange is null ? null : new Dictionary<string, object?> { ["lastChange"] = lastChange });

    public static IResult InvalidAssignee() =>
        Problem(StatusCodes.Status422UnprocessableEntity, "invalid-assignee", "担当にできない職員です（この医療機関の、作業を扱える職員を選んでください）");

    /// <summary>本文の patientKey（{ system, value }）。無い・形が違えば誤りにして null。</summary>
    public static SourcePatientKey? ReadPatientKey(RequestBody input)
    {
        const string Message = "患者の指定（patientKey の system と value）が正しくありません";
        if (input.Element("patientKey") is not { ValueKind: JsonValueKind.Object } element
            || element.EnumerateObject().Any(p => p.Name is not ("system" or "value"))
            || !element.TryGetProperty("system", out var system) || system.ValueKind != JsonValueKind.String
            || !element.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String
            || !SourcePatientKey.TryCreate(system.GetString(), value.GetString(), out var key))
        {
            input.Errors["patientKey"] = [Message];
            return null;
        }

        return key;
    }

    /// <summary>必須の整数（expectedVersion など）。</summary>
    public static int? ReadInt(RequestBody input, string name, string message)
    {
        if (input.Element(name) is { ValueKind: JsonValueKind.Number } element && element.TryGetInt32(out var value))
        {
            return value;
        }

        input.Errors[name] = [message];
        return null;
    }

    /// <summary>必須の GUID（clientRequestId など）。空の GUID は誤り。</summary>
    public static Guid? ReadGuid(RequestBody input, string name, string message, bool required = true)
    {
        var text = input.String(name, message);
        if (text is null && !required && !input.Errors.ContainsKey(name))
        {
            return null;
        }

        if (Guid.TryParse(text, out var value) && value != Guid.Empty)
        {
            return value;
        }

        input.Errors[name] = [message];
        return null;
    }

    /// <summary>列挙の符号（必須）。</summary>
    public static TEnum? ReadCode<TEnum>(RequestBody input, string name, string message)
        where TEnum : struct, Enum
    {
        if (CareCodes.TryParse<TEnum>(input.String(name, message), out var value))
        {
            return value;
        }

        input.Errors[name] = [message];
        return null;
    }

    /// <summary>任意のメモ。前後の空白を除き、空なら null。長すぎる・NUL を含むものは誤り。</summary>
    public static string? ReadNote(RequestBody input, string name, bool required = false)
    {
        var message = $"{NoteMaxLength}文字以内で入れてください（患者の名前など、必要のない患者情報は書かないでください）";
        var trimmed = input.String(name, message)?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            if (required && !input.Errors.ContainsKey(name))
            {
                input.Errors[name] = ["入れてください"];
            }

            return null;
        }

        if (trimmed.Length > NoteMaxLength || trimmed.Contains('\0', StringComparison.Ordinal))
        {
            input.Errors[name] = [message];
            return null;
        }

        return trimmed;
    }

    /// <summary>日時（オフセットつきの ISO 8601）。マイクロ秒に丸める。</summary>
    public static DateTimeOffset? ReadDateTime(RequestBody input, string name, string message)
    {
        var text = input.String(name, message);
        if (text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value))
        {
            return CareDb.TruncateToMicroseconds(value.ToUniversalTime());
        }

        input.Errors[name] = [message];
        return null;
    }

    /// <summary>日付（yyyy-MM-dd）。</summary>
    public static DateOnly? ReadDate(RequestBody input, string name, string message)
    {
        if (DateOnly.TryParseExact(input.String(name, message), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return value;
        }

        input.Errors[name] = [message];
        return null;
    }

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
