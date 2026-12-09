using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Zero.Modules.Orders;

/// <summary>本文から読んだ病名の状態の全体（diseases.md 7.2 の disease）。コード化の病名・修飾語はまだマスタと照らしていない。</summary>
internal sealed record DiseaseBody(DiseaseContentRow Content);

/// <summary>
/// 病名の本文（7.2節の disease）を読む。知らない項目・形の違う値は 400（誤りの文に入力の値を含めない）。
/// 日付は YYYY-MM-DD の文字列だけ。未コード化の名前は前後の空白を除いて1〜200文字、使えない文字（制御文字・書式の文字）は 400。修飾語は 0〜20 個で重複なし。
/// 転帰と転帰日の組（None ⇔ 日付なし）と「転帰日 ≧ 開始日」は、公開の型 DiseaseOutcomeOn・DiseaseState の生成の関数で確かめる。
/// </summary>
internal static class DiseaseInput
{
    public const int MaxNameLength = 200;

    /// <summary>本文の disease を読む。誤りは errors に積んで null。outcome-before-start だけは符号つきで返す（problemType）。</summary>
    public static DiseaseBody? Read(JsonElement? element, Dictionary<string, string[]> errors, out string? problemType)
    {
        problemType = null;
        if (element is not { ValueKind: JsonValueKind.Object } disease)
        {
            errors["disease"] = ["病名の指定が正しくありません"];
            return null;
        }

        var body = RequestBody.Read(disease, "name", "modifiers", "startedOn", "suspected", "primary", "outcome");
        Prefix(body.Errors, errors, "disease.");
        var name = ReadName(body.Element("name"), errors);
        var modifiers = ReadModifiers(body.Element("modifiers"), errors);
        var startedOn = ReadDate(body.String("startedOn", "開始日の指定が正しくありません"), "disease.startedOn", errors);
        var suspected = ReadBool(body, "suspected", errors);
        var primary = ReadBool(body, "primary", errors);
        var outcome = ReadOutcome(body.Element("outcome"), errors);
        Prefix(body.Errors, errors, "disease.");
        if (errors.Count > 0 || name is null || modifiers is null || startedOn is null || outcome is null)
        {
            return null;
        }

        var o = outcome.Value;
        if (o.On is DateOnly on && on < startedOn.Value)
        {
            problemType = "outcome-before-start";
            return null;
        }

        var (release, code, text) = name.Value;
        var outcomeCode = DiseaseCodes.OutcomeCodes[(int)o.Outcome];
        return new DiseaseBody(new DiseaseContentRow(release, code, text ?? "", modifiers, startedOn.Value, suspected, primary, outcomeCode, o.On));
    }

    private static void Prefix(Dictionary<string, string[]> from, Dictionary<string, string[]> to, string prefix)
    {
        foreach (var (key, value) in from)
        {
            to[prefix + key] = value;
        }

        from.Clear();
    }

    private static bool ReadBool(RequestBody body, string name, Dictionary<string, string[]> errors)
    {
        if (body.Element(name) is not { ValueKind: JsonValueKind.True or JsonValueKind.False } value)
        {
            errors["disease." + name] = ["真偽の指定が正しくありません"];
            return false;
        }

        return value.GetBoolean();
    }

    /// <summary>YYYY-MM-DD の文字列だけを受ける（時刻・時差つき・別の区切りは誤り）。</summary>
    public static DateOnly? ReadDate(string? text, string field, Dictionary<string, string[]> errors)
    {
        if (text is not null && text.Length == 10 && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        errors[field] = ["日付の指定が正しくありません（YYYY-MM-DD）"];
        return null;
    }

    private static (Guid? Release, string? Code, string? Text)? ReadName(JsonElement? element, Dictionary<string, string[]> errors)
    {
        if (element is not { ValueKind: JsonValueKind.Object } value)
        {
            errors["disease.name"] = ["病名の指定が正しくありません"];
            return null;
        }

        var coded = value.TryGetProperty("coded", out var c) && c.ValueKind is JsonValueKind.True or JsonValueKind.False ? c.GetBoolean() : (bool?)null;
        if (coded is null)
        {
            errors["disease.name.coded"] = ["病名の指定が正しくありません"];
            return null;
        }

        if (coded.Value)
        {
            var body = RequestBody.Read(value, "coded", "releaseId", "code");
            var release = MasterReleaseId.TryParse(body.String("releaseId", "マスタの版の指定が正しくありません"), out var r) ? r.Value : (Guid?)null;
            var code = DiseaseCode.TryParse(body.String("code", "病名の符号の指定が正しくありません"), out var dc) ? dc.Value : null;
            Prefix(body.Errors, errors, "disease.name.");
            if (release is null || code is null)
            {
                errors["disease.name"] = ["病名の指定が正しくありません"];
                return null;
            }

            return (release, code, null);
        }

        var uncoded = RequestBody.Read(value, "coded", "text");
        var raw = uncoded.String("text", "病名の指定が正しくありません");
        Prefix(uncoded.Errors, errors, "disease.name.");
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxNameLength || HasForbiddenCharacters(text))
        {
            errors["disease.name.text"] = ["病名は1〜200文字で、使えない文字を含めずに書いてください"];
            return null;
        }

        return (null, null, text);
    }

    private static List<DiseaseModifierRef>? ReadModifiers(JsonElement? element, Dictionary<string, string[]> errors)
    {
        if (element is null)
        {
            return [];
        }

        if (element.Value.ValueKind != JsonValueKind.Array || element.Value.GetArrayLength() > DiseaseState.MaxModifiers)
        {
            errors["disease.modifiers"] = ["修飾語は20個までです"];
            return null;
        }

        var list = new List<DiseaseModifierRef>();
        foreach (var item in element.Value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                errors["disease.modifiers"] = ["修飾語の指定が正しくありません"];
                return null;
            }

            var body = RequestBody.Read(item, "releaseId", "code");
            var release = MasterReleaseId.TryParse(body.String("releaseId", "修飾語の指定が正しくありません"), out var r) ? r.Value : (Guid?)null;
            var code = DiseaseModifierCode.TryParse(body.String("code", "修飾語の指定が正しくありません"), out var mc) ? mc.Value : null;
            if (body.Errors.Count > 0 || release is null || code is null)
            {
                errors["disease.modifiers"] = ["修飾語の指定が正しくありません"];
                return null;
            }

            list.Add(new DiseaseModifierRef(release.Value, code));
        }

        if (list.Distinct().Count() != list.Count)
        {
            errors["disease.modifiers"] = ["同じ修飾語が重なっています"];
            return null;
        }

        return list;
    }

    private static DiseaseOutcomeOn? ReadOutcome(JsonElement? element, Dictionary<string, string[]> errors)
    {
        if (element is not { ValueKind: JsonValueKind.Object } value)
        {
            errors["disease.outcome"] = ["転帰の指定が正しくありません"];
            return null;
        }

        var body = RequestBody.Read(value, "kind", "on");
        var kind = Array.IndexOf(DiseaseCodes.OutcomeCodes, body.String("kind", "転帰の指定が正しくありません") ?? "");
        DateOnly? on = body.Has("on") ? ReadDate(body.String("on", "転帰日の指定が正しくありません"), "disease.outcome.on", errors) : null;
        Prefix(body.Errors, errors, "disease.outcome.");
        if (kind < 0)
        {
            errors["disease.outcome.kind"] = ["転帰の指定が正しくありません"];
            return null;
        }

        if (errors.ContainsKey("disease.outcome.on"))
        {
            return null;
        }

        if (!DiseaseOutcomeOn.TryCreate((DiseaseOutcome)kind, on, out var result))
        {
            errors["disease.outcome"] = ["転帰なしのときは転帰日を送らず、転帰ありのときは転帰日を送ってください"];
            return null;
        }

        return result;
    }

    /// <summary>
    /// 書式の文字（Cf。U+202E などの向きの上書きを含む）・対になっていないサロゲート・制御文字（Cc）を含むか（Patients の DemographicsInput と同じ規則。
    /// モジュールの中身は他のモジュールから使わない決まりなので写した）。
    /// </summary>
    public static bool HasForbiddenCharacters(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]) || Rune.GetUnicodeCategory(new Rune(c, text[i + 1])) == UnicodeCategory.Format)
                {
                    return true;
                }

                i++;
                continue;
            }

            if (char.IsLowSurrogate(c) || char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format)
            {
                return true;
            }
        }

        return false;
    }
}
