using System.Globalization;
using System.Text;

namespace Zero.Modules.Documents;

// 文書の符号と行（docs/specs/documents.md 5節、#550）。符号の一覧は移行の CHECK と同じ（試験が照らす）。

/// <summary>文書の種類（<c>template.kind</c>・<c>document.kind</c>）。</summary>
internal static class DocumentKinds
{
    public const string CarePlan = "care_plan";
    public const string Referral = "referral";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [CarePlan, Referral, Other];
}

/// <summary>欄の種類（5.2）。</summary>
internal static class FieldKinds
{
    public const string PatientIdentity = "patient_identity";
    public const string EntryDate = "entry_date";
    public const string PlanRound = "plan_round";
    public const string SingleChoice = "single_choice";
    public const string MultiChoice = "multi_choice";
    public const string Value = "value";
    public const string BloodPressure = "blood_pressure";
    public const string Text = "text";
    public const string DiseaseList = "disease_list";
    public const string PrescriptionList = "prescription_list";
    public const string LabList = "lab_list";
    public const string MeasurementList = "measurement_list";
    public const string Facility = "facility";
    public const string UnderstoodCheck = "understood_check";

    public static readonly IReadOnlyList<string> All =
    [
        PatientIdentity, "patient_sex", "patient_age", "patient_number", "patient_address", EntryDate, PlanRound, SingleChoice, MultiChoice, Value, BloodPressure, Text,
        DiseaseList, PrescriptionList, LabList, MeasurementList, "physician", Facility, "patient_signature", UnderstoodCheck,
    ];

    public static bool IsChoice(string kind) => kind is SingleChoice or MultiChoice;

    public static bool IsValue(string kind) => kind is Value or BloodPressure;

    public static bool IsList(string kind) => kind is DiseaseList or PrescriptionList or LabList or MeasurementList;

    /// <summary>医師が保存で中身を送る欄（ほかはサーバーが入れる）。</summary>
    public static bool IsInput(string kind) => IsChoice(kind) || IsValue(kind) || IsList(kind) || kind is Text or UnderstoodCheck;
}

/// <summary>欄の役割（5.2）。</summary>
internal static class FieldRoles
{
    public const string General = "general";
    public const string FocusArea = "focus_area";

    public static readonly IReadOnlyList<string> OfChoice = ["primary_disease", FocusArea, General];
    public static readonly IReadOnlyList<string> OfText = ["goal", "behavior_goal", "guidance", "achievement", General];

    /// <summary>前回の計画から写せる欄（6.4。値・主病・達成の状況・回は写さない）。</summary>
    public static bool IsCopyable(string kind, string? role) =>
        (kind == FieldKinds.Text && role is "goal" or "behavior_goal" or "guidance") || (FieldKinds.IsChoice(kind) && role == FocusArea);
}

/// <summary>値の欄が受ける出所（5.2）。</summary>
internal static class ValueOrigins
{
    public const string Preinterview = "preinterview";
    public const string Lab = "lab";
    public const string Manual = "manual";
}

/// <summary>差し込みの出所の種類（5.4）。</summary>
internal static class SourceKinds
{
    public const string Preinterview = "preinterview";
    public const string LabResult = "lab_result";
    public const string Disease = "disease";
    public const string Prescription = "prescription";

    public static readonly IReadOnlyList<string> All = [Preinterview, LabResult, Disease, Prescription];
}

/// <summary>出所の状態（6.7）。<see cref="NotOfPatient"/> は応答に出さず、409 にする。</summary>
internal static class SourceStateCodes
{
    public const string Current = "current";
    public const string Superseded = "superseded";
    public const string Withdrawn = "withdrawn";
    public const string Unlinked = "unlinked";
    public const string Unknown = "unknown";
    public const string NotOfPatient = "not-of-patient";
}

/// <summary>知らせの種類（5.7）。</summary>
internal static class NoticeKinds
{
    public const string CopiedSuperseded = "copied_superseded";
    public const string CopiedCancelled = "copied_cancelled";
    public const string LabBlockedCorrection = "lab_blocked_correction";

    public static readonly IReadOnlyList<string> All = [CopiedSuperseded, CopiedCancelled, LabBlockedCorrection];
}

/// <summary>回（5.3）。</summary>
internal static class PlanRounds
{
    public const string Initial = "initial";
    public const string Continuation = "continuation";
    public const int MaxNumber = 999;
}

/// <summary>数と長さの上限（5節）。</summary>
internal static class DocumentLimits
{
    public const int MaxFields = 80;
    public const int MaxNameLength = 60;
    public const int MaxUnitLength = 20;
    public const int MaxKeyLength = 40;
    public const int MaxTextLength = 1000;
    public const int MaxReasonLength = 200;
    public const int MaxManualValueLength = 10;

    // 次の4つは API だけで止める（同時の作成や、正しい操作の後の書き出しを拒まないよう、取り込みでは見ない。5.2・5.4・11節）。
    public const int MaxChoices = 30;
    public const int MaxLabItems = 20;
    public const int MaxListSources = 50;
    public const int MaxDraftSources = 300;

    /// <summary>候補の、欄ごとの1ページの件数。</summary>
    public const int MaxCandidates = 200;

    /// <summary>候補を読む口に渡す上限（欄に分ける前）。</summary>
    public const int MaxCandidateRead = 5000;
}

/// <summary>人が入れる文字の検査（patients.md 4.3 と同じ拒否）。API と書き出しの取り込みが共有する。</summary>
internal static class DocumentText
{
    /// <summary>制御文字・書式の文字（文字の並びを逆にする印など）・対でないサロゲートがないか。<paramref name="multiline"/> なら改行 <c>\n</c> だけを許す。</summary>
    public static bool IsAllowed(string text, bool multiline = false)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsSurrogate(text[i]))
            {
                if (!char.IsSurrogatePair(text, i))
                {
                    return false;
                }

                if (CharUnicodeInfo.GetUnicodeCategory(text, i) == UnicodeCategory.Format)
                {
                    return false;
                }

                i++;
                continue;
            }

            if (char.GetUnicodeCategory(text[i]) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                && !(multiline && text[i] == '\n'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>DB にそのまま入る文字か（NUL と対でないサロゲートがない）。ほかの所の値の写しに使う。</summary>
    public static bool IsStorable(string text)
    {
        for (var i = 0; i < text.Length;)
        {
            if (!Rune.TryGetRuneAt(text, i, out var rune) || rune.Value == 0)
            {
                return false;
            }

            i += rune.Utf16SequenceLength;
        }

        return true;
    }

    /// <summary>DB の char_length と同じ数え方（コードポイントの数）。</summary>
    public static int Length(string text) => text.EnumerateRunes().Count();

    /// <summary>空白（全角を含む）と改行だけか。DB の CHECK（btrim）と同じ字を空白とみなす。</summary>
    public static bool IsBlank(string text) => text.Trim(' ', '\u3000', '\n').Length == 0;

    /// <summary>1行の名前（様式の名前・題・欄の名前・選択肢）として正しいか。</summary>
    public static bool IsName(string text) => Length(text) is >= 1 and <= DocumentLimits.MaxNameLength && !IsBlank(text) && IsAllowed(text);

    /// <summary>理由として正しいか（1〜200字。空白だけは不可。改行は可）。</summary>
    public static bool IsReason(string text) => Length(text) is >= 1 and <= DocumentLimits.MaxReasonLength && !IsBlank(text) && IsAllowed(text, multiline: true);

    /// <summary>改行を <c>\n</c> にそろえる（ブラウザの入力欄の <c>\r\n</c>）。</summary>
    public static string NormalizeLines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    /// <summary>手で入れる値（6.4 の5）：数字と小数点・先頭の <c>&lt;</c> か <c>&gt;</c> だけ、10字まで。</summary>
    public static bool IsManualValue(string text)
    {
        if (text.Length is 0 or > DocumentLimits.MaxManualValueLength)
        {
            return false;
        }

        var number = text[0] is '<' or '>' ? text[1..] : text;
        var parts = number.Split('.');
        return parts.Length <= 2 && parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit));
    }

    /// <summary>欄・選択肢の符号（小文字・数字・<c>_</c>、1〜40字）。</summary>
    public static bool IsKey(string text) => text.Length is >= 1 and <= DocumentLimits.MaxKeyLength && text.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');
}

// ---- 様式 ----

internal sealed record TemplateChoice(short No, string Key, string Label);

internal sealed record TemplateLabItem(Guid SourceId, string ItemCode);

internal sealed record TemplateField(
    short No, string Key, string Kind, string Label, string? Role, bool Required, string? Unit, string? Origin, Guid? MeasurementItemId,
    IReadOnlyList<TemplateChoice> Choices, IReadOnlyList<TemplateLabItem> LabItems)
{
    /// <summary>2つの様式の欄の中身が同じか（requestId の送り直しの比べ）。</summary>
    public bool SameAs(TemplateField other) =>
        (No, Key, Kind, Label, Role, Required, Unit, Origin, MeasurementItemId)
        == (other.No, other.Key, other.Kind, other.Label, other.Role, other.Required, other.Unit, other.Origin, other.MeasurementItemId)
        && Choices.SequenceEqual(other.Choices) && LabItems.ToHashSet().SetEquals(other.LabItems);
}

internal sealed record TemplateRow(Guid Id, string Kind, string Name, bool Active, int DisplayOrder, int Revision);

internal sealed record TemplateVersion(Guid Id, Guid TemplateId, int Number, string Title, Guid RequestId, IReadOnlyList<TemplateField> Fields)
{
    /// <summary>版を作った時刻。DB から読んだ版にだけ入る（設定の画面の「第N版（作った日）」。documents.md 7.2）。</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    public TemplateField Field(short no) => Fields.Single(f => f.No == no);

    public bool Has(string kind) => Fields.Any(f => f.Kind == kind);
}

// ---- 文書 ----

internal sealed record DocumentRow(Guid Id, Guid PatientId, Guid EncounterId, string Kind, Guid TemplateId, DateTimeOffset CreatedAt, Guid CreatedBy, Guid RequestId);

internal sealed record DraftKey(Guid DocumentId, int Version, short Attempt);

/// <summary>要求が名指しした下書き（画面が見ているもの）。revision は下書きごとに1から数えるので、revision だけでは別の下書きと見分けられない（6.4 の1。HZ-104）。</summary>
internal readonly record struct DraftNumbers(int Version, int Attempt)
{
    public bool Names(DraftKey key) => key.Version == Version && key.Attempt == Attempt;
}

internal sealed record DraftRow(
    DraftKey Key, Guid PatientId, Guid TemplateVersionId, Guid Author, Guid? BaseVersionId, string? CorrectionReason, Guid? CorrectionRequestId, int Revision,
    DateOnly? EntryDate, string? RoundKind, short? RoundNumber, DateTimeOffset LastSavedAt, Guid? FinalizedVersionId, bool Discarded)
{
    public bool IsLive => FinalizedVersionId is null && !Discarded;
}

/// <summary>欄の中身（下書きと版で同じ形。5.3）。</summary>
internal sealed record FieldRow(
    short No, string Kind, string? Text = null, string? Value = null, string? Value2 = null, DateOnly? ValueDate = null, bool? Checked = null,
    Guid? CopiedVersionId = null, short? CopiedFieldNo = null);

internal sealed record ChoiceRow(short FieldNo, string Kind, short ChoiceNo, bool Selected);

/// <summary>出所を指すもの（血圧は上が <paramref name="Id"/>・下が <paramref name="Id2"/>）。</summary>
internal sealed record SourceRef(string Kind, Guid Id, Guid? Id2);

/// <summary>差し込みの写し（5.4）。種類ごとに使う列は移行の CHECK のとおり。<see cref="ToString"/> は値を出さない。</summary>
internal sealed record SourceCopy(SourceRef Ref)
{
    public Guid? PreinterviewVersionId { get; init; }

    public Guid? LabReportId { get; init; }

    public Guid? LabLinkId { get; init; }

    public int? LabResultVersion { get; init; }

    public Guid? LabSourceId { get; init; }

    public string? ItemCode { get; init; }

    public string? ItemName { get; init; }

    public string? Value { get; init; }

    public string? Value2 { get; init; }

    public string? Unit { get; init; }

    public DateTimeOffset? MeasuredAt { get; init; }

    public Guid? RecordedBy { get; init; }

    public DateOnly? CollectedOn { get; init; }

    public int? SourceVersionNumber { get; init; }

    public DateTimeOffset? SourceFinalizedAt { get; init; }

    public string? Text { get; init; }

    public int? TextSchema { get; init; }

    public override string ToString() => $"{Ref.Kind} {Ref.Id}";
}

internal sealed record SourceRow(Guid Id, short FieldNo, string FieldKind, short Position, SourceCopy Copy, DateTimeOffset InsertedAt, Guid InsertedBy, bool Removed);

/// <summary>下書きか版の中身（欄・選択・外していない差し込み）。</summary>
internal sealed record ContentRows(IReadOnlyList<FieldRow> Fields, IReadOnlyList<ChoiceRow> Choices, IReadOnlyList<SourceRow> Sources)
{
    public static readonly ContentRows Empty = new([], [], []);

    public FieldRow Field(short no) => Fields.Single(f => f.No == no);

    /// <summary>外していない差し込み（位置の順）。</summary>
    public IEnumerable<SourceRow> LiveSources => Sources.Where(s => !s.Removed).OrderBy(s => s.FieldNo).ThenBy(s => s.Position);

    public IEnumerable<SourceRow> SourcesOf(short no) => LiveSources.Where(s => s.FieldNo == no);
}

internal sealed record VersionRow(
    Guid Id, Guid DocumentId, Guid PatientId, int Number, Guid TemplateVersionId, short DraftAttempt, Guid FinalizedBy, DateTimeOffset FinalizedAt, int FromRevision,
    Guid RequestId, string? CorrectionReason, DateOnly? EntryDate, string? RoundKind, short? RoundNumber, int DemographicsVersion, Guid? FacilityProfileVersionId,
    string PhysicianName, int ContentSchema);

internal sealed record CancellationRow(Guid DocumentId, Guid VersionId, string Reason, Guid CancelledBy, DateTimeOffset CancelledAt, Guid RequestId);

internal sealed record DiscardRow(DraftKey Key, string Reason, Guid DiscardedBy, DateTimeOffset DiscardedAt, Guid RequestId);

internal sealed record AckRow(Guid VersionId, short FieldNo, string Kind, Guid ObservedId, Guid AcknowledgedBy, DateTimeOffset AcknowledgedAt, Guid RequestId);

/// <summary>印刷の種類（5.6）。</summary>
internal static class PrintKinds
{
    /// <summary>患者・渡す相手に渡すための印刷。</summary>
    public const string Handout = "handout";

    /// <summary>写し（どの版も。目的が要る。医師だけ）。</summary>
    public const string Copy = "copy";
}

/// <summary>印刷の行（5.6）。<see cref="ToString"/> は要約値を出さない。</summary>
internal sealed record PrintRow(
    Guid Id, Guid VersionId, Guid DocumentId, int Number, string Kind, string? Purpose, int LayoutVersion, int PageCount, byte[] ComposedSha256, DateTimeOffset PrintedAt, Guid PrintedBy,
    Guid RequestId, int? AcknowledgedDemographicsVersion, bool UnlinkedSourcesAcknowledged)
{
    public override string ToString() => $"PrintRow({Id})";
}

/// <summary>交付の行（5.6）。</summary>
internal sealed record HandoverRow(
    Guid Id, Guid VersionId, Guid DocumentId, Guid? EncounterId, Guid MethodId, DateTimeOffset HandedAt, Guid HandedBy, Guid RequestId, int? AcknowledgedDemographicsVersion,
    bool NotPrintedAcknowledged);

/// <summary>渡し方（7.3）。</summary>
internal sealed record HandoverMethodRow(Guid Id, string Code, string Label, bool Active, int DisplayOrder);

/// <summary>標準の渡し方。最初の読みで入る。<see cref="InPerson"/> は使わないにできない（DB の CHECK も守る）。</summary>
internal static class HandoverMethods
{
    public const string InPerson = "in_person";

    public static readonly IReadOnlyList<(string Code, string Label, int Order)> Standard = [(InPerson, "窓口で手渡し", 10), ("mail", "郵送", 20), ("other", "その他", 30)];
}

/// <summary>版ごとの交付の状態（6.10）。</summary>
internal static class HandoverStates
{
    public const string NotHanded = "not-handed";
    public const string Handed = "handed";
    public const string CorrectedAfter = "corrected-after-handover";
    public const string CancelledAfter = "cancelled-after-handover";
}

/// <summary>知らせ1つ（5.7）。</summary>
internal readonly record struct Notice(short FieldNo, string Kind, Guid ObservedId);
