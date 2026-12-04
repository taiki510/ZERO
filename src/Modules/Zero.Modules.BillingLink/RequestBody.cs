// 受付・記録のモジュールの RequestBody（internal）と同じ作り（知らない項目を読み飛ばす口 ReadIgnoringUnknown を足した）。モジュールの中身は他のモジュールから使わない決まり（CLAUDE.md）なので写した。共通にするなら Kernel に移す（範囲外）。
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 要求の本文（JSON のオブジェクト）を、決まった項目だけで読む。知らない項目・オブジェクトでない本文は 400（docs/specs/patients.md 5節）。
/// 誤りの文には入力の値を含めない。
/// </summary>
internal sealed class RequestBody
{
    private readonly Dictionary<string, JsonElement> _properties;

    private RequestBody(Dictionary<string, JsonElement> properties, Dictionary<string, string[]> errors)
    {
        _properties = properties;
        Errors = errors;
    }

    public Dictionary<string, string[]> Errors { get; }

    public static RequestBody Read(JsonElement body, params string[] allowed) => Read(body, ignoreUnknown: false, allowed);

    /// <summary>
    /// 知らない項目を誤りにせず読み飛ばす（送信の本文。要求の本文から取るのは idempotencyKey と patientId だけで、余計な項目
    /// （serviceDate など）を入れても使わない。docs/specs/billing-link.md 6.1・11.1 の B-01）。
    /// </summary>
    public static RequestBody ReadIgnoringUnknown(JsonElement body, params string[] allowed) => Read(body, ignoreUnknown: true, allowed);

    private static RequestBody Read(JsonElement body, bool ignoreUnknown, string[] allowed)
    {
        var errors = new Dictionary<string, string[]>();
        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (body.ValueKind != JsonValueKind.Object)
        {
            errors["body"] = ["本文の形が正しくありません"];
            return new RequestBody(properties, errors);
        }

        try
        {
            foreach (var property in body.EnumerateObject())
            {
                if (ignoreUnknown && !allowed.Contains(property.Name, StringComparer.Ordinal))
                {
                    continue;
                }

                if (!allowed.Contains(property.Name, StringComparer.Ordinal) || properties.ContainsKey(property.Name))
                {
                    errors[property.Name.Length <= 50 && property.Name.All(char.IsAsciiLetterOrDigit) ? property.Name : "body"] = ["知らない項目です"];
                    continue;
                }

                properties[property.Name] = property.Value;
            }
        }
        catch (InvalidOperationException)
        {
            // 項目の名前が UTF-8 として読めない（#221）。文字列は読み出すときに初めて UTF-8 から直すので、ここで 400 にする。
            errors["body"] = [NotUtf8];
            properties.Clear();
        }

        return new RequestBody(properties, errors);
    }

    public bool Has(string name) => _properties.TryGetValue(name, out var value) && value.ValueKind != JsonValueKind.Null;

    public JsonElement? Element(string name) => _properties.TryGetValue(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    /// <summary>文字列の項目。無い・null は null。文字列でなければ誤りにして null。</summary>
    public string? String(string name, string message)
    {
        if (!_properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            Errors[name] = [message];
            return null;
        }

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            // UTF-8 として読めない文字列（#221）。誤りの文に入力の値を含めない。
            Errors[name] = [NotUtf8];
            return null;
        }
    }

    /// <summary>真偽値の項目。無い・null は false。真偽値でなければ誤りにして false。</summary>
    public bool Bool(string name, string message)
    {
        if (!_properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return false;
        }

        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            Errors[name] = [message];
            return false;
        }

        return value.GetBoolean();
    }

    /// <summary>本文が UTF-8 として読めないときの文（#221）。</summary>
    public const string NotUtf8 = "本文の文字の形（UTF-8）が正しくありません";

    public IResult? ErrorResult() => Errors.Count > 0 ? Results.ValidationProblem(Errors) : null;
}
