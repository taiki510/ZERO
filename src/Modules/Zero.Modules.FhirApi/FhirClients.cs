using System.Text.RegularExpressions;
using Zero.Modules.Access;

namespace Zero.Modules.FhirApi;

/// <summary>標準 API のクライアントの識別子（docs/specs/fhir-read-api.md 4.2・7.2節）。小文字の英字・数字・ハイフンだけ。</summary>
internal readonly partial record struct FhirClientId
{
    private FhirClientId(string value) => Value = value;

    public string Value { get; }

    public static FhirClientId Parse(string value)
    {
        if (value is null || value.Length is 0 or > 64 || !Pattern().IsMatch(value))
        {
            throw new FormatException("クライアントの識別子の形が正しくありません。");
        }

        return new FhirClientId(value);
    }

    public override string ToString() => Value;

    [GeneratedRegex("^[a-z][a-z0-9-]*\\z")]
    private static partial Regex Pattern();
}

/// <summary>読み方（SMART App Launch 2.2.0 の範囲の r と s。7.2節）。</summary>
internal enum FhirInteraction
{
    Read,
    Search,
}

/// <summary>
/// クライアントの範囲の1つ（SMART App Launch 2.2.0 の書き方：<c>system/Patient.rs</c>。7.2節）。文字列のまま比べない。
/// この口は system/ の読み（r・s）だけを受け付け、書き込み（c・u・d）と <c>*</c>（すべてのリソース）は作れない。
/// </summary>
internal sealed partial record FhirScope(string ResourceType, bool Read, bool Search)
{
    public static FhirScope Parse(string text)
    {
        var match = text is null ? null : Pattern().Match(text);
        if (match is null || !match.Success)
        {
            throw new FormatException("範囲の書き方が正しくありません（system/<リソース>.<r・s> の形だけ）。");
        }

        var permissions = match.Groups["p"].Value;
        return new FhirScope(match.Groups["t"].Value, permissions.Contains('r', StringComparison.Ordinal), permissions.Contains('s', StringComparison.Ordinal));
    }

    public bool Allows(string resourceType, FhirInteraction interaction) =>
        string.Equals(ResourceType, resourceType, StringComparison.Ordinal) && (interaction == FhirInteraction.Read ? Read : Search);

    [GeneratedRegex("^system/(?<t>[A-Z][A-Za-z]{1,63})\\.(?<p>rs|r|s)\\z")]
    private static partial Regex Pattern();
}

/// <summary>クライアント（識別子・範囲・職員に求める操作のどれか。4.2・7.1・7.2節）。</summary>
internal sealed record FhirClient(FhirClientId Id, IReadOnlySet<FhirScope> Scopes, IReadOnlySet<Operation> RequiredStaffOperations)
{
    public bool Allows(string resourceType, FhirInteraction interaction) => Scopes.Any(s => s.Allows(resourceType, interaction));
}

/// <summary>
/// 内蔵のクライアントの一覧（7.2節）。コードの定数で、設定では変えない。行を足すのは、クライアントを足す設計の PR（セキュリティのレビューを受ける）に限る。
/// </summary>
internal static class FhirClients
{
    /// <summary>同じプロセスの診療支援層。IFhirReadPort の DI の登録はこのクライアントに結び付く（4.2節）。</summary>
    public static readonly FhirClient ZeroCareSupport = new(
        FhirClientId.Parse("zero-care-support"),
        new HashSet<FhirScope>
        {
            FhirScope.Parse("system/Patient.rs"), FhirScope.Parse("system/Appointment.rs"), FhirScope.Parse("system/Encounter.rs"),
            // 検査の指示と結果の有無（#562、ADR-0060）と、次回の目安（#561、ADR-0064。同じ ServiceRequest で、category が FOLLOWUP）。検索だけで、1件の読みは持たせない。
            // 範囲は資源の種類ごとにしか決められない（ServiceRequest を持つと両方を読める）。ほかの種類を足すとき・外部のアプリに開けるときは、読ませてよいかを設計で決め直す。
            FhirScope.Parse("system/ServiceRequest.s"), FhirScope.Parse("system/DiagnosticReport.s"),
        },
        new HashSet<Operation> { Operation.CareTaskRead, Operation.CareExtractionRun, Operation.CareTaskHandle, Operation.CareEnrollmentManage });
}
