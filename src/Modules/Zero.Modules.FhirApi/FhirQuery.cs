using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Zero.Contracts.FhirRead;
using Zero.Kernel.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;
using Zero.Modules.Patients;

namespace Zero.Modules.FhirApi;

/// <summary>要求の種類（5.1節の表の行）。</summary>
internal enum FhirQueryKind
{
    Metadata,
    PatientByNumber,
    PatientRead,

    /// <summary>件数だけの患者の検索（docs/specs/care-enrollment.md 5節、ADR-0062）。</summary>
    PatientCount,
    AppointmentSearch,
    EncounterSearch,

    /// <summary>検査の指示（docs/specs/missed-lab-follow-up.md 4.2節）。</summary>
    ServiceRequestSearch,

    /// <summary>次回の目安（同じ ServiceRequest で、category が FOLLOWUP。docs/specs/next-visit-follow-up.md 4.3節）。</summary>
    FollowUpRequestSearch,

    /// <summary>検査結果の報告の有無（同）。</summary>
    DiagnosticReportSearch,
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

    /// <summary>件数だけの検索の、読みの鍵と生年月日（どちらか、または両方）。</summary>
    public PatientReadingKey? Reading { get; init; }

    public DateOnly? BirthDate { get; init; }

    public DateOnly? From { get; init; }

    public DateOnly? To { get; init; }

    /// <summary>検査の指示の期間を、確定した日（authored）と検査の日（occurrence）のどちらで絞るか。</summary>
    public StandardLabOrderPeriod OrderPeriod { get; init; }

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

    private static readonly HashSet<string> Supported = new HashSet<string>(StringComparer.Ordinal) { "Patient", "Appointment", "Encounter", "ServiceRequest", "DiagnosticReport" };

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
            "ServiceRequest" => ParseServiceRequestSearch(type, request.Parameters),
            "DiagnosticReport" => ParseLabSearch(FhirQueryKind.DiagnosticReportSearch, type, request.Parameters, "date"),
            _ => ParsePatientScopedSearch(FhirQueryKind.EncounterSearch, type, request.Parameters, EncounterStatuses),
        }, null, null, null);
    }

    private static FhirQuery ParsePatientSearch(IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        if (parameters.Any(p => p.Key is "phonetic" or "birthdate" or "_summary"))
        {
            return ParsePatientCount(parameters);
        }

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

    /// <summary>
    /// 件数だけの患者の検索（docs/specs/care-enrollment.md 5節、ADR-0062）：<c>phonetic</c>（読みの全体が、空白を除いて同じ）・<c>birthdate</c>（日付だけ）のどちらか
    /// または両方を1つずつと、<c>_summary=count</c>。一覧を返す形（_summary のない検索）は受け付けない。
    /// 読みの鍵を作れない値は 400（0件と返すと「数えられなかった」が「いない」に見える）。
    /// </summary>
    private static FhirQuery ParsePatientCount(IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        var query = new FhirQuery(FhirQueryKind.PatientCount, "Patient", FhirInteraction.Search);
        if (parameters.Any(p => p.Key is not ("phonetic" or "birthdate" or "_summary")))
        {
            return query with { Error = "知らない検索の引数か、組み合わせられない引数があります。" };
        }

        List<string> Values(string name) => parameters.Where(p => string.Equals(p.Key, name, StringComparison.Ordinal)).Select(p => p.Value).ToList();
        if (Values("_summary") is not ["count"])
        {
            return query with { Error = "phonetic・birthdate の検索は件数だけです。_summary=count をちょうど1つ指定してください。" };
        }

        var (phonetic, birthDates) = (Values("phonetic"), Values("birthdate"));
        if (phonetic.Count > 1 || birthDates.Count > 1 || phonetic.Count + birthDates.Count == 0)
        {
            return query with { Error = "phonetic と birthdate は、どちらか一方か両方を1つずつ指定してください。" };
        }

        if (phonetic.Count == 1)
        {
            if (SplitUnescaped(phonetic[0], ',') is not { Count: 1 } alternatives || !PatientReading.TryCreateKey(Unescape(alternatives[0]), out var reading))
            {
                return query with { Error = "phonetic は全角のカタカナで1つだけ指定してください。" };
            }

            query = query with { Reading = reading };
        }

        if (birthDates.Count == 1)
        {
            if (!DateOnly.TryParseExact(birthDates[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var birth))
            {
                return query with { Error = "birthdate は日付（YYYY-MM-DD）を1つだけ指定してください（ge などは付けられません）。" };
            }

            query = query with { BirthDate = birth };
        }

        return query;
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
                    patient = ParsePatientReference(value) ?? patient;
                    error ??= patient is null ? PatientReferenceError : null;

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

        if (ParseDateRange(dates, "date", out var from, out var to) is { } dateError)
        {
            return query with { Error = dateError };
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

    /// <summary>
    /// ServiceRequest の検索。category が検査（LAB）か次回の目安（FOLLOWUP）かで、読むもの・監査の種類・受ける引数が違う（next-visit-follow-up.md 4.3・4.4節）。
    /// ほかの引数の誤りより先に category を見る：拒否は引数の確かめ（400）より先に記録するので、誤った引数の付いた目安の検索も「目安の検索の拒否」として残す。
    /// category がちょうど1つで FOLLOWUP と読めないときは、検査の指示の検索として扱う（誤りの文はそちらが出す）。
    /// </summary>
    private static FhirQuery ParseServiceRequestSearch(string type, IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        var categories = parameters.Where(p => string.Equals(p.Key, "category", StringComparison.Ordinal)).Select(p => p.Value).ToList();
        if (categories.Count != 1 || !IsCategory(categories[0], ZeroFhirNamespaces.AppointmentReason, ZeroFhirNamespaces.FollowUpCategoryCode))
        {
            return ParseLabSearch(FhirQueryKind.ServiceRequestSearch, type, parameters, "authored", "occurrence");
        }

        var query = ParseCategorySearch(FhirQueryKind.FollowUpRequestSearch, type, parameters, "authored");
        if (query.Error is null && query.To is not null)
        {
            // 黙って無視すると、求めたより広い期間を返す。
            return query with { To = null, Error = "次回の目安の authored は、下限（ge・gt）だけを受け付けます。" };
        }

        return query;
    }

    /// <summary>
    /// 検査の指示・報告の検索（docs/specs/missed-lab-follow-up.md 4.2節）。<c>patient</c> と <c>category</c>（検査〈LAB〉だけ）をちょうど1つずつ、
    /// 日付の引数は <paramref name="dateNames"/> のどれか1種類を0〜2個。category を必須にするのは、同じ資源のほかの種類（次回の目安。#561）が検査の読みへ混ざらないため。
    /// </summary>
    private static FhirQuery ParseLabSearch(FhirQueryKind kind, string type, IReadOnlyList<KeyValuePair<string, string>> parameters, params string[] dateNames)
    {
        var categories = parameters.Where(p => string.Equals(p.Key, "category", StringComparison.Ordinal)).Select(p => p.Value).ToList();
        var query = ParseCategorySearch(kind, type, parameters, dateNames);
        if (query.Error is not null || (categories.Count == 1 && IsCategory(categories[0], ZeroFhirNamespaces.DiagnosticServiceSection, ZeroFhirNamespaces.LaboratoryCategoryCode)))
        {
            return query;
        }

        var allowed = kind == FhirQueryKind.ServiceRequestSearch ? "検査（v2-0074 の LAB）か次回の目安（v2-0276 の FOLLOWUP）" : "検査（v2-0074 の LAB）";
        return query with { Error = $"category は{allowed}をちょうど1つ、<system>|<符号> の形で指定してください。" };
    }

    /// <summary>patient をちょうど1つ、category、日付の引数（<paramref name="dateNames"/> のどれか1種類を0〜2個）を取る検索の共通の部分。category の中身は呼ぶ側が確かめる。</summary>
    private static FhirQuery ParseCategorySearch(FhirQueryKind kind, string type, IReadOnlyList<KeyValuePair<string, string>> parameters, params string[] dateNames)
    {
        var query = new FhirQuery(kind, type, FhirInteraction.Search);
        var patients = parameters.Where(p => string.Equals(p.Key, "patient", StringComparison.Ordinal)).Select(p => p.Value).ToList();
        if (patients.Count != 1)
        {
            return query with { Error = "patient をちょうど1つ指定してください。" };
        }

        if (ParsePatientReference(patients[0]) is not { } patient)
        {
            return query with { Error = PatientReferenceError };
        }

        query = query with { Patient = patient };
        if (parameters.Any(p => p.Key is not ("patient" or "category") && !dateNames.Contains(p.Key, StringComparer.Ordinal)))
        {
            return query with { Error = "知らない検索の引数があります。" };
        }

        var used = dateNames.Where(n => parameters.Any(p => string.Equals(p.Key, n, StringComparison.Ordinal))).ToList();
        if (used.Count > 1)
        {
            return query with { Error = string.Join("と", dateNames) + "は、どちらか一方だけ指定してください。" };
        }

        var dateName = used.Count == 1 ? used[0] : dateNames[0];
        var dates = parameters.Where(p => string.Equals(p.Key, dateName, StringComparison.Ordinal)).Select(p => p.Value).ToList();
        if (ParseDateRange(dates, dateName, out var from, out var to) is { } dateError)
        {
            return query with { Error = dateError };
        }

        var period = dateName == "occurrence" ? StandardLabOrderPeriod.Occurrence : StandardLabOrderPeriod.Finalized;
        return query with { From = from, To = to, OrderPeriod = period };
    }

    private static bool IsCategory(string value, string system, string code)
    {
        var alternatives = SplitUnescaped(value, ',');
        var parts = alternatives is { Count: 1 } ? SplitUnescaped(alternatives[0], '|') : null;
        return parts is { Count: 2 }
            && string.Equals(Unescape(parts[0]), system, StringComparison.Ordinal)
            && string.Equals(Unescape(parts[1]), code, StringComparison.Ordinal);
    }

    private const string PatientReferenceError = "patient は患者の ID（Patient/<id> か <id>）を1つだけ指定してください。";

    /// <summary>検索の patient の値（Patient/&lt;id&gt; か &lt;id&gt; を1つ）。形が正しくなければ null。</summary>
    private static PatientId? ParsePatientReference(string value)
    {
        var alternatives = SplitUnescaped(value, ',');
        var raw = alternatives is { Count: 1 } ? Unescape(alternatives[0]) : null;
        if (raw is not null && raw.StartsWith("Patient/", StringComparison.Ordinal))
        {
            raw = raw["Patient/".Length..];
        }

        return raw is not null && TryParseUuid(raw, out var id) ? id : null;
    }

    /// <summary>日付の引数（ge・gt・le・lt と日付。0〜2個）を範囲にする。誤りなら文を返す（入力の値は入れない）。</summary>
    private static string? ParseDateRange(List<string> dates, string name, out DateOnly? from, out DateOnly? to)
    {
        from = null;
        to = null;
        if (dates.Count > 2)
        {
            return $"{name} は2つまでです。";
        }

        foreach (var date in dates)
        {
            var match = DatePattern().Match(date);
            if (!match.Success || !DateOnly.TryParseExact(match.Groups["d"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                return $"{name} は ge・gt・le・lt と日付（YYYY-MM-DD。日本時間の日付）で指定してください。";
            }

            // gt の最後の日・lt の最初の日は、翌日・前日が表せない（例外を口の外へ出さず 400 にする）。
            var prefix = match.Groups["p"].Value;
            if ((prefix == "gt" && day == DateOnly.MaxValue) || (prefix == "lt" && day == DateOnly.MinValue))
            {
                return $"{name} の範囲が日付の表せる範囲を超えます。";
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

        return null;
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
