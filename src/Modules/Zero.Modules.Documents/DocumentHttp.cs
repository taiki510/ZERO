using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace Zero.Modules.Documents;

/// <summary>応答の形と、本文・日付の読み（文書の口の共通）。どの文にも入力の値・患者の情報を入れない。</summary>
internal static class DocumentHttp
{
    public const string JsonDate = "yyyy-MM-dd";

    private static readonly TimeZoneInfo Japan = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    public static DateTime JapanTime(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Japan).DateTime;

    public static DateOnly JapanDate(DateTimeOffset at) => DateOnly.FromDateTime(JapanTime(at));

    public static IResult Problem(int status, string code, string title, params (string Name, object? Value)[] extra)
    {
        var body = new Dictionary<string, object?> { ["type"] = "urn:zero:problem:" + code, ["title"] = title, ["status"] = status };
        foreach (var (name, value) in extra)
        {
            body[name] = value;
        }

        return Results.Json(body, contentType: "application/problem+json", statusCode: status);
    }

    public static IResult Conflict(string code, string title, params (string Name, object? Value)[] extra) => Problem(StatusCodes.Status409Conflict, code, title, extra);

    public static IResult Invalid(string field, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    public static IResult RequestReused() => Conflict("request-id-reused", "同じ番号の要求が、別の中身で既に送られています");

    public static bool IsUniqueViolation(PostgresException ex) => ex.SqlState == PostgresErrorCodes.UniqueViolation;

    /// <summary>空でない ID の文字か。</summary>
    public static Guid? ParseId(string? text) => Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty ? id : null;

    public static DateOnly? ParseDate(string? text) => DateOnly.TryParseExact(text, JsonDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// <summary>必ず要る ID の項目。なければ誤りにして <see cref="Guid.Empty"/>。</summary>
    public static Guid RequiredId(this RequestBody body, string name)
    {
        const string message = "ID の指定が正しくありません";
        if (ParseId(body.String(name, message)) is { } id)
        {
            return id;
        }

        body.Errors.TryAdd(name, [message]);
        return Guid.Empty;
    }

    public static Guid? OptionalId(this RequestBody body, string name) => body.Has(name) ? body.RequiredId(name) : null;

    public static DateOnly? OptionalDate(this RequestBody body, string name)
    {
        const string message = "日付の形が正しくありません";
        if (body.String(name, message) is not { } text)
        {
            return null;
        }

        if (ParseDate(text) is { } date)
        {
            return date;
        }

        body.Errors[name] = [message];
        return null;
    }

    /// <summary>必ず要る整数の項目。なければ誤りにして -1。</summary>
    public static int RequiredInt(this RequestBody body, string name)
    {
        if (body.Element(name) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var value))
        {
            return value;
        }

        body.Errors[name] = ["整数で指定してください"];
        return -1;
    }

    /// <summary>画面が見ている下書きの版と試みの番号（どちらも必ず要る。6.4 の1）。試みの列は smallint なので、桁を落とさずに上限を超える値を断る。</summary>
    public static DraftNumbers DraftNumbers(this RequestBody body) =>
        new(body.RequiredPositive("versionNumber", int.MaxValue), body.RequiredPositive("attemptNumber", short.MaxValue));

    private static int RequiredPositive(this RequestBody body, string name, int max)
    {
        var value = body.RequiredInt(name);
        if (value < 1 || value > max)
        {
            body.Errors[name] = [$"1〜{max.ToString(CultureInfo.InvariantCulture)} の整数で指定してください"];
        }

        return value;
    }

    public static List<JsonElement> Items(this RequestBody body, string name, bool required)
    {
        if (body.Element(name) is { ValueKind: JsonValueKind.Array } array)
        {
            return array.EnumerateArray().ToList();
        }

        if (required || body.Has(name))
        {
            body.Errors[name] = ["一覧で指定してください"];
        }

        return [];
    }

    /// <summary>文字の並びの項目（符号の一覧）。</summary>
    public static List<string> Codes(this RequestBody body, string name, bool required)
    {
        var result = new List<string>();
        foreach (var item in body.Items(name, required))
        {
            // 符号は ASCII なので、UTF-8 として読めない文字は知らない符号として扱う。
            var text = item.ValueKind == JsonValueKind.String && IsAscii(item) ? item.GetString() : null;
            if (text is null || result.Contains(text))
            {
                body.Errors[name] = ["符号の一覧が正しくありません"];
                return [];
            }

            result.Add(text);
        }

        return result;
    }

    private static bool IsAscii(JsonElement item) => item.GetRawText().All(char.IsAscii);

    /// <summary>1行の名前（様式の名前・題・欄の名前）。正しくなければ誤りにして空文字。</summary>
    public static string Name(this RequestBody body, string name)
    {
        const string message = "1〜60字で入れてください（制御文字は使えません）";
        if (body.String(name, message) is { } text && DocumentText.IsName(text))
        {
            return text;
        }

        body.Errors.TryAdd(name, [message]);
        return string.Empty;
    }

    /// <summary>必ず要る理由（取消・破棄）。</summary>
    public static string Reason(this RequestBody body, string name)
    {
        const string message = "理由を1〜200字で入れてください";
        if (body.String(name, message) is { } text && DocumentText.NormalizeLines(text) is var lines && DocumentText.IsReason(lines))
        {
            return lines;
        }

        body.Errors.TryAdd(name, [message]);
        return string.Empty;
    }
}
