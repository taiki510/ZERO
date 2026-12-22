using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;

namespace Zero.Modules.Records;

/// <summary>記録のひな形のID（records.record_template の行。docs/specs/record-templates.md 4.2）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<RecordTemplateId>))]
public readonly record struct RecordTemplateId : IGuidIdentifier<RecordTemplateId>
{
    public RecordTemplateId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(RecordTemplateId));

    public Guid Value { get; }

    public static RecordTemplateId From(Guid value) => new(value);

    public static RecordTemplateId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out RecordTemplateId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// 記録のひな形の符号（使う場所・欄・項目の種類・選び方・単位の閉じた一覧。record-templates.md 3.3・3.5・4.2）。DB の CHECK も同じ定数から作る。
/// 単位は測定の単位（<see cref="MeasurementUnit"/>）と別の一覧にする（予診の測定の項目で「歩/日」を選べないように）。薬の量の単位は入れない。
/// </summary>
internal static class TemplateCodes
{
    public const string PhysicianSoap = "physician_soap";
    public const string NutritionGuidance = "nutrition_guidance";
    public const string PreinterviewInterview = "preinterview_interview";

    public const string Interview = "interview";

    public const string TextKind = "text";
    public const string ChoiceKind = "choice";
    public const string NumberKind = "number";

    public static readonly IReadOnlyList<string> Targets = [PhysicianSoap, NutritionGuidance, PreinterviewInterview];

    private static readonly IReadOnlyList<string> SoapSections = ["subjective", "objective", "assessment", "plan"];

    public static readonly IReadOnlyList<string> Kinds = [TextKind, ChoiceKind, NumberKind];

    public static readonly IReadOnlyList<string> Selections = ["single", "multiple"];

    /// <summary>UCUM の符号。測定の単位の7つと、聞き取りの単位。</summary>
    public static readonly IReadOnlyList<string> Units =
    [
        "mm[Hg]", "/min", "Cel", "cm", "kg", "%", "mg/dL",
        "/d", "{steps}/d", "min/d", "h/d", "{cigarettes}/d", "/wk", "d/wk", "a", "kcal/d", "g/d",
    ];

    /// <summary>使う場所ごとの欄：予診の聞き取りは interview だけ、記録は S・O・A・P。</summary>
    public static IReadOnlyList<string> SectionsOf(string target) => target == PreinterviewInterview ? [Interview] : SoapSections;

    /// <summary>使う場所の自分のひな形を読み書きするのに要る操作（7.1。新しい操作は足さない）。</summary>
    public static Operation OperationOf(string target) => target switch
    {
        PhysicianSoap => Operation.PhysicianRecordWrite,
        NutritionGuidance => Operation.NutritionRecordWrite,
        PreinterviewInterview => Operation.PreinterviewRecord,
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
    };

    public static string SqlList(IReadOnlyList<string> values) => string.Join(",", values.Select(v => "'" + v + "'"));
}

/// <summary>ひな形の項目1つ（番号は一覧の順の1からの連番。選択肢も同じ）。</summary>
internal sealed record TemplateItemContent(
    string Section, string Kind, string? Body, string? Label, string? Selection, IReadOnlyList<string> Choices, string? Unit, int? DecimalPlaces)
{
    public bool Equals(TemplateItemContent? other) =>
        other is not null && Section == other.Section && Kind == other.Kind && Body == other.Body && Label == other.Label && Selection == other.Selection
        && Unit == other.Unit && DecimalPlaces == other.DecimalPlaces && Choices.SequenceEqual(other.Choices, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Section, Kind, Body, Label, Selection, Unit, DecimalPlaces, Choices.Count);
}

/// <summary>
/// ひな形の中身の確かめ（record-templates.md 5.3）。API の入口と、医療機関の書き出しの取り込みが同じ関数を呼ぶ。
/// 目標値・範囲・計算式・点数・既定の答え・分岐は持たない（5.4）。誤りの文には入力の値を含めない。
/// </summary>
internal static class RecordTemplateContent
{
    public const int MaxNameLength = 50;
    public const int MaxLabelLength = 40;
    public const int MaxChoiceLabelLength = 30;
    public const int MaxBodyLength = 2000;
    public const int MaxTotalBodyLength = 10000;
    public const int MaxItems = 50;
    public const int MinChoices = 2;
    public const int MaxChoices = 20;

    /// <summary>ひな形の数の上限（使わないものを含む）。作成の口だけで確かめ、取り込みでは拒まない（正しい書き出しを拒むと復元が止まる）。</summary>
    public const int MaxTenantTemplates = 200;

    public const int MaxOwnTemplates = 100;

    public static bool IsValidName(string name) => IsValidLine(name, MaxNameLength);

    /// <summary>
    /// 1行の文字（名前・見出し・選択肢）：前後の空白がなく、空でない。制御文字（Cc）・見えない／向きを変える書式の文字（Cf）・行と段落の区切り（Zl・Zp）を拒む。
    /// </summary>
    private static bool IsValidLine(string text, int maxLength) =>
        text.Length >= 1 && text.Length <= maxLength && text == text.Trim() && !text.EnumerateRunes().Any(IsForbidden);

    /// <summary>決まった文：空白だけでなく、改行（\n）のほかの上の文字を含まない。</summary>
    private static bool IsValidBody(string body) =>
        body.Length <= MaxBodyLength && !string.IsNullOrWhiteSpace(body) && !body.EnumerateRunes().Any(r => r.Value != '\n' && IsForbidden(r));

    private static bool IsForbidden(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    /// <summary>項目の並びの誤りの文（なければ null）。名前は <see cref="IsValidName"/> で確かめる。</summary>
    public static string? CheckItems(string target, IReadOnlyList<TemplateItemContent> items)
    {
        if (items.Count is < 1 or > MaxItems)
        {
            return $"項目は1〜{MaxItems}個で入れてください";
        }

        var sections = TemplateCodes.SectionsOf(target);
        var total = 0;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var at = $"{i + 1}番目の項目";
            if (!sections.Contains(item.Section))
            {
                return $"{at}の欄の指定が正しくありません";
            }

            var ok = item.Kind switch
            {
                TemplateCodes.TextKind => item is { Body: not null, Label: null, Selection: null, Unit: null, DecimalPlaces: null }
                    && item.Choices.Count == 0 && IsValidBody(item.Body),
                TemplateCodes.ChoiceKind => item is { Body: null, Label: not null, Selection: not null, Unit: null, DecimalPlaces: null }
                    && IsValidLine(item.Label, MaxLabelLength) && TemplateCodes.Selections.Contains(item.Selection)
                    && item.Choices.Count is >= MinChoices and <= MaxChoices
                    && item.Choices.All(c => IsValidLine(c, MaxChoiceLabelLength))
                    && item.Choices.Distinct(StringComparer.Ordinal).Count() == item.Choices.Count,
                TemplateCodes.NumberKind => item is { Body: null, Label: not null, Selection: null, Unit: not null, DecimalPlaces: >= 0 and <= 2 }
                    && item.Choices.Count == 0 && IsValidLine(item.Label, MaxLabelLength) && TemplateCodes.Units.Contains(item.Unit),
                _ => false,
            };
            if (!ok)
            {
                return $"{at}の中身が正しくありません";
            }

            total += item.Body?.Length ?? 0;
        }

        return total > MaxTotalBodyLength ? $"決まった文は合わせて{MaxTotalBodyLength}文字までです" : null;
    }
}
