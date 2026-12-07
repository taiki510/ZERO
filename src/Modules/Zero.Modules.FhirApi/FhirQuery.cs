using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Zero.Contracts.FhirRead;
using Zero.Kernel.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;

namespace Zero.Modules.FhirApi;

/// <summary>要求の種類（5.1節の表の行）。</summary>
internal enum FhirQueryKind
{
    Metadata,
    PatientByNumber,
    PatientRead,
    AppointmentSearch,
    EncounterSearch,
}

/// <summary>
/// 解釈した要求。<see cref="Error"/> があれば、権限の確かめの後で 400 を返す（7.1節の5）。
/// 患者（<see cref="Patient"/>）は、読みの ID か検索の patient の値（形が正しいときだけ。拒否の記録の患者の欄に使う）。
/// </summary>
internal sealed record FhirQuery(FhirQueryKind Kind, string ResourceType, FhirInteraction Interaction)
{
    public string? Error { get; init; }

    public PatientId? Patient { get; init; }

    /// <summary>患者番号（形が正しく、検査用の数字も合うときだけ）。形は正しいが数字が合わないときは null で、<see cref="NumberCheckFailed"/> が true。</summary>
    public PatientNumber? Number { get; init; }

    public bool NumberCheckFailed { get; init; }

    public DateOnly? From { get; init; }

    public DateOnly? To { get; init; }

    public IReadOnlySet<string>? Statuses { get; init; }
}

/// <summary>要求の段の結果：解釈できた（<see cref="Query"/>）か、権限の確かめの前に返す応答（404・405）か。</summary>
internal sealed record FhirRouting(FhirQuery? Query, int? Status, string? IssueCode, string? Message);

/// <summary>
/// 要求の解釈と値の確かめ（docs/specs/fhir-read-api.md 5.1・6.6・11節）。知らない引数は 400（handling=strict）。値は FHIR の検索の逃がしを解いてから確かめる。
/// 誤りの文には入力の値を入れない（応答とログに患者番号を出さない）。
/// </summary>
internal static partial class FhirQueryParser
{
    public static readonly IReadOnlySet<string> AppointmentStatuses = new HashSet<string>(StringComparer.Ordinal)
    {
        "proposed", "pending", "booked", "arrived", "fulfilled", "cancelled", "noshow", "entered-in-error", "checked-in", "waitlist",
    };

    public static readonly IReadOnlySet<string> EncounterStatuses = new HashSet<string>(StringComparer.Ordinal)
    {
        "planned", "arrived", "triaged", "in-progress", "onleave", "finished", "cancelled", "entered-in-error", "unknown",
    };

    private static readonly HashSet<string> Supported = new HashSet<string>(StringComparer.Ordinal) { "Patient", "Appointment", "Encounter" };

    public static FhirRouting Route(FhirReadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.Equals(request.ResourceType, "metadata", StringComparison.Ordinal) && request.Id is null)
        {
            return new FhirRouting(new FhirQuery(FhirQueryKind.Metadata, "metadata", FhirInteraction.Read)
            {
                Error = request.Parameters.Count == 0 ? null : "機能の宣言は引数を取りません。",
            }, null, null, null);
        }

        if (!Supported.Contains(request.ResourceType ?? string.Empty))
        {
            return new FhirRouting(null, 404, "not-supported", "このリソースの種類は、この口では読めません。");
        }

        var type = request.ResourceType!;
        if (request.Id is { } id)
        {
            // 読み方（_history・$everything など）は ID に続けて表す。基本形は Patient の1件の読みだけ（5.1節）。
            if (id.Contains('/', StringComparison.Ordinal) || id.StartsWith('$') || !string.Equals(type, "Patient", StringComparison.Ordinal))
            {
                return new FhirRouting(null, 405, "not-supported", "この読み方は、この口では使えません。");
            }

            var read = new FhirQuery(FhirQueryKind.PatientRead, type, FhirInteraction.Read);
            if (request.Parameters.Count != 0)
            {
                return new FhirRouting(read with { Error = "1件の読みは引数を取りません。" }, null, null, null);
            }

            return new FhirRouting(
                TryParseUuid(id, out var patient) ? read with { Patient = patient } : read with { Error = "ID の形が正しくありません。" }, null, null, null);
        }

        return new FhirRouting(type switch
        {
            "Patient" => ParsePatientSearch(request.Parameters),
            "Appointment" => ParsePatientScopedSearch(FhirQueryKind.AppointmentSearch, type, request.Parameters, AppointmentStatuses),
            _ => ParsePatientScopedSearch(FhirQueryKind.EncounterSearch, type, request.Parameters, EncounterStatuses),
        }, null, null, null);
    }

    private static FhirQuery ParsePatientSearch(IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        var query = new FhirQuery(FhirQueryKind.PatientByNumber, "Patient", FhirInteraction.Search);
        if (parameters.Any(p => !string.Equals(p.Key, "identifier", StringComparison.Ordinal)))
        {
            return query with { Error = "知らない検索の引数があります。" };
        }

        if (parameters.Count != 1)
        {
            return query with { Error = "identifier をちょうど1つ指定してください。" };
        }

        var alternatives = SplitUnescaped(parameters[0].Value, ',');
        var parts = alternatives is { Count: 1 } ? SplitUnescaped(alternatives[0], '|') : null;
        if (parts is not { Count: 2 } || Unescape(parts[0]) is not { } system || Unescape(parts[1]) is not { } value)
        {
            return query with { Error = "identifier は <system>|<患者番号> の形で1つだけ指定してください。" };
        }

        if (!string.Equals(system, ZeroFhirNamespaces.PatientNumber, StringComparison.Ordinal))
        {
            return query with { Error = "identifier の system が患者番号の名前空間ではありません。" };
        }

        // 数字（半角）だけ、長さの上限つき。全角・空白・ハイフンも受け付けない（機械の口なので、画面の入力の正規化をしない）。
        if (!DigitsPattern().IsMatch(value))
        {
            return query with { Error = "患者番号の形が正しくありません。" };
        }

        return PatientNumber.TryParse(value, out var number) ? query with { Number = number } : query with { NumberCheckFailed = true };
    }

    private static FhirQuery ParsePatientScopedSearch(FhirQueryKind kind, string type, IReadOnlyList<KeyValuePair<string, string>> parameters, IReadOnlySet<string> statusCodes)
    {
        var query = new FhirQuery(kind, type, FhirInteraction.Search);
        PatientId? patient = null;
        var patientCount = 0;
        var dates = new List<string>();
        var statusValues = new List<string>();
        string? error = null;
        foreach (var (name, value) in parameters)
        {
            switch (name)
            {
                case "patient":
                    patientCount++;
                    var alternatives = SplitUnescaped(value, ',');
                    var raw = alternatives is { Count: 1 } ? Unescape(alternatives[0]) : null;
                    if (raw is not null && raw.StartsWith("Patient/", StringComparison.Ordinal))
                    {
                        raw = raw["Patient/".Length..];
                    }

                    if (raw is not null && TryParseUuid(raw, out var id))
                    {
                        patient = id;
                    }
                    else
                    {
                        error ??= "patient は患者の ID（Patient/<id> か <id>）を1つだけ指定してください。";
                    }

                    break;
                case "date":
                    dates.Add(value);
                    break;
                case "status":
                    statusValues.Add(value);
                    break;
                default:
                    error ??= "知らない検索の引数があります。";
                    break;
            }
        }

        if (patientCount != 1)
        {
            // 患者ごとの読みに限る（5.1節）。集団をまとめて読む口は開けない。
            return query with { Error = "patient をちょうど1つ指定してください。" };
        }

        query = query with { Patient = patient };
        if (error is not null)
        {
            return query with { Error = error };
        }

        if (dates.Count > 2)
        {
            return query with { Error = "date は2つまでです。" };
        }

        DateOnly? from = null;
        DateOnly? to = null;
        foreach (var date in dates)
        {
            var match = DatePattern().Match(date);
            if (!match.Success || !DateOnly.TryParseExact(match.Groups["d"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                return query with { Error = "date は ge・gt・le・lt と日付（YYYY-MM-DD。日本時間の日付）で指定してください。" };
            }

            // gt の最後の日・lt の最初の日は、翌日・前日が表せない（例外を口の外へ出さず 400 にする）。
            var prefix = match.Groups["p"].Value;
            if ((prefix == "gt" && day == DateOnly.MaxValue) || (prefix == "lt" && day == DateOnly.MinValue))
            {
                return query with { Error = "date の範囲が日付の表せる範囲を超えます。" };
            }

            // 日付だけの値は日本時間の日付として解釈する（6.6節）。予約・受付の診療日は日本時間の日付なので、そのまま比べる。
            switch (prefix)
            {
                case "ge": from = Max(from, day); break;
                case "gt": from = Max(from, day.AddDays(1)); break;
                case "le": to = Min(to, day); break;
                default: to = Min(to, day.AddDays(-1)); break;
            }
        }

        HashSet<string>? statuses = null;
        if (statusValues.Count > 1)
        {
            return query with { Error = "status は1つだけ指定してください（カンマ区切りで「どれか」）。" };
        }

        if (statusValues.Count == 1)
        {
            statuses = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in SplitUnescaped(statusValues[0], ',') ?? [])
            {
                if (Unescape(part) is not { } code || !statusCodes.Contains(code))
                {
                    return query with { Error = "status の値が FHIR の符号の一覧にありません。" };
                }

                statuses.Add(code);
            }

            if (statuses.Count == 0)
            {
                return query with { Error = "status の値が空です。" };
            }
        }

        return query with { From = from, To = to, Statuses = statuses };
    }

    private static DateOnly Max(DateOnly? a, DateOnly b) => a is { } x && x > b ? x : b;

    private static DateOnly Min(DateOnly? a, DateOnly b) => a is { } x && x < b ? x : b;

    private static bool TryParseUuid(string text, out PatientId patient)
    {
        patient = default;
        if (!Guid.TryParseExact(text, "D", out var guid) || guid == Guid.Empty)
        {
            return false;
        }

        patient = PatientId.From(guid);
        return true;
    }

    /// <summary>
    /// 逃がしていない区切りの文字で分ける（FHIR の検索の逃がし：\, \| \$ \\。6.6節）。分けた各部分は逃がしたまま。
    /// \ の後に逃がせない文字が来る・末尾が \ のときは null（形の誤り）。
    /// </summary>
    internal static List<string>? SplitUnescaped(string value, char separator)
    {
        ArgumentNullException.ThrowIfNull(value);
        var parts = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\\')
            {
                if (i + 1 >= value.Length || value[i + 1] is not ('\\' or ',' or '|' or '$'))
                {
                    return null;
                }

                current.Append(c).Append(value[i + 1]);
                i++;
            }
            else if (c == separator)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        parts.Add(current.ToString());
        return parts;
    }

    /// <summary>逃がしを解く。逃がしていない , | $ が残っている・\ の後が逃がせない文字なら null（形の誤り）。</summary>
    internal static string? Unescape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\\')
            {
                if (i + 1 >= value.Length || value[i + 1] is not ('\\' or ',' or '|' or '$'))
                {
                    return null;
                }

                result.Append(value[i + 1]);
                i++;
            }
            else if (c is ',' or '|' or '$')
            {
                return null;
            }
            else
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }

    [GeneratedRegex("^[0-9]{1,18}\\z")]
    private static partial Regex DigitsPattern();

    [GeneratedRegex("^(?<p>ge|gt|le|lt)(?<d>[0-9]{4}-[0-9]{2}-[0-9]{2})\\z")]
    private static partial Regex DatePattern();
}
