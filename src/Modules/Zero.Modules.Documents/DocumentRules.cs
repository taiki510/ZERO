using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Zero.Modules.Records;

namespace Zero.Modules.Documents;

/// <summary>報告が確認済みか（<see cref="QuotableLabValue.ReviewState"/> の符号）。</summary>
internal static class LabReviewStates
{
    public const string Reviewed = "reviewed";
}

/// <summary>様式の欄の決まりに反したところ（欄の番号・列・規則の符号）。値を持たない。</summary>
internal sealed record TemplateFault(short FieldNo, string Column, string Rule);

/// <summary>様式の欄の決まり（documents.md 5.2・6.1）。API と書き出しの取り込みが同じ関数を使う。数の上限（選択肢・検査の項目）は API だけで見る。</summary>
internal static class TemplateRules
{
    /// <summary>患者の氏名・生年月日の欄が、ちょうど1つでない（6.1 の template-patient-identity-required）。</summary>
    public const string IdentityRequired = "template.patient-identity-required";

    private const string BloodPressureUnit = "mm[Hg]";

    /// <param name="labSources">この医療機関の検査会社。<paramref name="fields"/> の番号は 1 から続くこと。</param>
    public static List<TemplateFault> Check(string kind, IReadOnlyList<TemplateField> fields, IReadOnlyDictionary<Guid, MeasurementItemFacts> items, IReadOnlySet<Guid> labSources)
    {
        var faults = new List<TemplateFault>();
        if (fields.Count is 0 or > DocumentLimits.MaxFields)
        {
            faults.Add(new(0, "fields", "template.field-count"));
        }

        if (fields.Count(f => f.Kind == FieldKinds.PatientIdentity) != 1)
        {
            faults.Add(new(0, "fields", IdentityRequired));
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            void Require(bool ok, string column, string rule)
            {
                if (!ok)
                {
                    faults.Add(new(f.No, column, rule));
                }
            }

            Require(f.No == i + 1, "fieldNo", "template.field-sequence");
            Require(DocumentText.IsKey(f.Key), "fieldKey", "template.field-key");
            Require(keys.Add(f.Key), "fieldKey", "template.field-key-duplicate");
            Require(FieldKinds.All.Contains(f.Kind), "kind", "template.field-kind");
            Require(DocumentText.IsName(f.Label), "label", "template.label");
            Require(f.Kind != FieldKinds.PlanRound || kind == DocumentKinds.CarePlan, "kind", "template.plan-round-care-plan-only");
            Require(f.Kind is not (FieldKinds.PlanRound or FieldKinds.EntryDate) || fields.Take(i).All(o => o.Kind != f.Kind), "kind", "template.field-kind-duplicate");
            Require(FieldKinds.IsChoice(f.Kind) ? f.Role is not null && FieldRoles.OfChoice.Contains(f.Role)
                : f.Kind == FieldKinds.Text ? f.Role is not null && FieldRoles.OfText.Contains(f.Role) : f.Role is null, "role", "template.role");

            Require(FieldKinds.IsChoice(f.Kind) == f.Choices.Count > 0, "choices", "template.choices");
            Require(f.Choices.All(c => DocumentText.IsKey(c.Key) && DocumentText.IsName(c.Label)), "choices", "template.choice");
            Require(f.Choices.Select(c => c.Key).Distinct(StringComparer.Ordinal).Count() == f.Choices.Count, "choices", "template.choice-key-duplicate");
            Require(f.Choices.Select((c, n) => c.No == n + 1).All(ok => ok), "choices", "template.choice-sequence");

            Require(FieldKinds.IsValue(f.Kind) ? f.Unit is not null && DocumentText.Length(f.Unit) <= DocumentLimits.MaxUnitLength && DocumentText.IsAllowed(f.Unit) : f.Unit is null,
                "unitText", "template.unit");
            Require(f.Kind switch
            {
                FieldKinds.Value => f.Origin is ValueOrigins.Preinterview or ValueOrigins.Lab or ValueOrigins.Manual,
                FieldKinds.BloodPressure => f.Origin is ValueOrigins.Preinterview or ValueOrigins.Manual,
                _ => f.Origin is null,
            }, "valueOrigin", "template.value-origin");
            Require(f.Kind != FieldKinds.BloodPressure || f.Origin != ValueOrigins.Preinterview || f.Unit == BloodPressureUnit, "unitText", "template.unit-of-item");
            if (f is { Kind: FieldKinds.Value, Origin: ValueOrigins.Preinterview })
            {
                var item = f.MeasurementItemId is { } id ? items.GetValueOrDefault(id) : null;
                Require(item is not null, "measurementItemId", "template.measurement-item");
                Require(item is null || MeasurementCodes.Code(item.Unit) == f.Unit, "unitText", "template.unit-of-item");
            }
            else
            {
                Require(f.MeasurementItemId is null, "measurementItemId", "template.measurement-item");
            }

            Require(f is { Kind: FieldKinds.Value, Origin: ValueOrigins.Lab } == f.LabItems.Count > 0, "labItems", "template.lab-items");
            Require(f.LabItems.All(l => labSources.Contains(l.SourceId) && l.ItemCode.Length is >= 1 and <= 60 && DocumentText.IsAllowed(l.ItemCode)), "labItems", "template.lab-item");
            Require(f.LabItems.Distinct().Count() == f.LabItems.Count, "labItems", "template.lab-item-duplicate");
        }

        return faults;
    }
}

/// <summary>差し込みと様式の欄の対応（6.4 の2・11節の X4）。</summary>
internal static class DocumentRules
{
    /// <summary>単位は換算せず、文字のまま比べる。値の欄でなければ（一覧）単位を問わない。</summary>
    public static bool UnitMatches(TemplateField field, SourceCopy copy) => !FieldKinds.IsValue(field.Kind) || field.Unit == copy.Unit;

    /// <summary>欄がその出所を受けるか。単位は <see cref="UnitMatches"/> で別に見る。</summary>
    public static bool FieldAccepts(TemplateField field, SourceRef source, Guid? measurementItemId, bool isBloodPressurePair, Guid? labSourceId, string? itemCode) => field.Kind switch
    {
        FieldKinds.Value => source.Id2 is null && field.Origin switch
        {
            ValueOrigins.Preinterview => source.Kind == SourceKinds.Preinterview && measurementItemId is not null && measurementItemId == field.MeasurementItemId,
            ValueOrigins.Lab => source.Kind == SourceKinds.LabResult && labSourceId is { } lab && itemCode is not null && field.LabItems.Contains(new TemplateLabItem(lab, itemCode)),
            _ => false,
        },
        FieldKinds.BloodPressure => field.Origin == ValueOrigins.Preinterview && source is { Kind: SourceKinds.Preinterview, Id2: not null } && isBloodPressurePair,
        FieldKinds.DiseaseList => source is { Kind: SourceKinds.Disease, Id2: null },
        FieldKinds.PrescriptionList => source is { Kind: SourceKinds.Prescription, Id2: null },
        FieldKinds.LabList => source is { Kind: SourceKinds.LabResult, Id2: null },
        FieldKinds.MeasurementList => source is { Kind: SourceKinds.Preinterview, Id2: null },
        _ => false,
    };

    /// <summary>欄が受ける出所の種類か（出所を引く前に分かる範囲。引いた後に <see cref="FieldAccepts"/> で決める）。</summary>
    public static bool KindFits(TemplateField field, SourceRef source) => field.Kind switch
    {
        FieldKinds.Value => source.Id2 is null && source.Kind == (field.Origin switch
        {
            ValueOrigins.Preinterview => SourceKinds.Preinterview,
            ValueOrigins.Lab => SourceKinds.LabResult,
            _ => string.Empty,
        }),
        FieldKinds.BloodPressure => FieldAccepts(field, source, null, true, null, null),
        _ => FieldAccepts(field, source, null, false, null, null),
    };
}

/// <summary>
/// 版の中身の要約値（5.5・11節の X5）。中身を決まった順・決まった文字で書いた JSON の SHA-256。列を足して書き方を変えるときは、番号（<see cref="Schema"/>）を上げ、
/// 古い番号の書き方を残す（古い版を作り直して照らすため）。要約値は患者の値から作るので、応答・ログ・409 に出さない。
/// </summary>
internal static class DocumentContent
{
    public const int Schema = 1;

    public static bool IsKnownSchema(int schema) => schema == Schema;

    public static byte[] Hash(VersionRow v, ContentRows content)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            w.WriteNumberValue(v.ContentSchema);
            w.WriteStringValue(v.DocumentId);
            w.WriteStringValue(v.PatientId);
            w.WriteNumberValue(v.Number);
            w.WriteStringValue(v.TemplateVersionId);
            w.WriteStringValue(v.FinalizedBy);
            w.WriteStringValue(v.PhysicianName);
            w.WriteNumberValue(v.DemographicsVersion);
            Id(w, v.FacilityProfileVersionId);
            w.WriteStringValue(v.CorrectionReason);
            Date(w, v.EntryDate);
            w.WriteStringValue(v.RoundKind);
            Number(w, v.RoundNumber);
            w.WriteStartArray();
            foreach (var f in content.Fields.OrderBy(f => f.No))
            {
                w.WriteStartArray();
                w.WriteNumberValue(f.No);
                w.WriteStringValue(f.Kind);
                w.WriteStringValue(f.Text);
                w.WriteStringValue(f.Value);
                w.WriteStringValue(f.Value2);
                Date(w, f.ValueDate);
                if (f.Checked is { } check)
                {
                    w.WriteBooleanValue(check);
                }
                else
                {
                    w.WriteNullValue();
                }

                Id(w, f.CopiedVersionId);
                Number(w, f.CopiedFieldNo);
                w.WriteEndArray();
            }

            w.WriteEndArray();
            w.WriteStartArray();
            foreach (var c in content.Choices.OrderBy(c => c.FieldNo).ThenBy(c => c.ChoiceNo))
            {
                w.WriteStartArray();
                w.WriteNumberValue(c.FieldNo);
                w.WriteStringValue(c.Kind);
                w.WriteNumberValue(c.ChoiceNo);
                w.WriteBooleanValue(c.Selected);
                w.WriteEndArray();
            }

            w.WriteEndArray();
            w.WriteStartArray();
            foreach (var s in content.LiveSources)
            {
                var c = s.Copy;
                w.WriteStartArray();
                w.WriteStringValue(s.Id);
                w.WriteNumberValue(s.FieldNo);
                w.WriteStringValue(s.FieldKind);
                w.WriteNumberValue(s.Position);
                w.WriteStringValue(c.Ref.Kind);
                w.WriteStringValue(c.Ref.Id);
                Id(w, c.Ref.Id2);
                Id(w, c.PreinterviewVersionId);
                Id(w, c.LabReportId);
                Id(w, c.LabLinkId);
                Number(w, c.LabResultVersion);
                Id(w, c.LabSourceId);
                w.WriteStringValue(c.ItemCode);
                w.WriteStringValue(c.ItemName);
                w.WriteStringValue(c.Value);
                w.WriteStringValue(c.Value2);
                w.WriteStringValue(c.Unit);
                At(w, c.MeasuredAt);
                Id(w, c.RecordedBy);
                Date(w, c.CollectedOn);
                Number(w, c.SourceVersionNumber);
                At(w, c.SourceFinalizedAt);
                w.WriteStringValue(c.Text);
                Number(w, c.TextSchema);
                At(w, s.InsertedAt);
                w.WriteStringValue(s.InsertedBy);
                w.WriteEndArray();
            }

            w.WriteEndArray();
            w.WriteEndArray();
        }

        return SHA256.HashData(buffer.WrittenSpan);
    }

    private static void Id(Utf8JsonWriter w, Guid? value)
    {
        if (value is { } id)
        {
            w.WriteStringValue(id);
        }
        else
        {
            w.WriteNullValue();
        }
    }

    private static void Number(Utf8JsonWriter w, int? value)
    {
        if (value is { } number)
        {
            w.WriteNumberValue(number);
        }
        else
        {
            w.WriteNullValue();
        }
    }

    private static void Date(Utf8JsonWriter w, DateOnly? value) => w.WriteStringValue(value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>DB の桁（マイクロ秒）の UTC で書く。</summary>
    private static void At(Utf8JsonWriter w, DateTimeOffset? value) => w.WriteStringValue(value?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.ffffff", CultureInfo.InvariantCulture));

    // ---- 紙の枚数（6.5 の5） ----

    private const int LinesPerPage = 40;
    private const int LabelWidth = 12;
    private const int ValueWidth = 34;
    private const int HeaderLines = 4;
    public const int MaxPages = 10;

    /// <summary>
    /// 刷ったときの枚数の見積もり。確定した文書は必ず刷れるよう、紙の型（20.11。A4 の縦、1ページ40段、値の欄は1行34字）より多めに数える。
    /// 紙を組み立てる部品（6.8。#550 の C）を作るときは、この関数をそこへ移し、実際のページの割り方と1つにする。
    /// </summary>
    public static int EstimatePages(TemplateVersion template, ContentRows content)
    {
        var lines = HeaderLines;
        foreach (var field in template.Fields)
        {
            var row = content.Fields.FirstOrDefault(f => f.No == field.No);
            var body = FieldKinds.IsChoice(field.Kind) ? field.Choices.Sum(c => LinesOf(c.Label, ValueWidth - 2))
                : FieldKinds.IsList(field.Kind) ? content.SourcesOf(field.No).Sum(s => LinesOf(s.Copy.Text ?? $"{s.Copy.ItemName} {s.Copy.Value} {s.Copy.Unit} 0000-00-00", ValueWidth))
                : row?.Text is { } text ? LinesOf(text, ValueWidth) : 2;
            lines += Math.Max(LinesOf(field.Label, LabelWidth), Math.Max(body, 1)) + (field.Kind == FieldKinds.Facility ? 2 : 0);
        }

        return (lines + LinesPerPage - 1) / LinesPerPage;
    }

    /// <summary>折り返した行の数。全角は1、半角は0.7（幅の広い英字は1）と数える。</summary>
    internal static int LinesOf(string text, int width) => text.Split('\n').Sum(line =>
    {
        var rows = 1;
        var used = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            var tenths = rune.IsAscii && !"MWmw@%".Contains((char)rune.Value, StringComparison.Ordinal) ? 7 : 10;
            if (used + tenths > width * 10)
            {
                rows++;
                used = 0;
            }

            used += tenths;
        }

        return rows;
    });
}

/// <summary>確定した版・下書きの、知らせと渡せない理由（6.7・6.8）。読み・確定・確かめ・一覧は、どれもここの関数で決める。</summary>
internal static class DocumentState
{
    /// <summary>
    /// 中身にある知らせのすべて（確かめたかは問わない）。写した欄は、写した元の版を順にたどる。途中の版で医師が確かめた知らせは、その先では数えない（6.7）。
    /// 自分の文書の古い版は数えない（訂正の下書きは元の版から作るので、いつも「古い版」になる）が、その先はたどる。
    /// </summary>
    public static HashSet<Notice> Notices(PatientDocuments all, Guid document, ContentRows content, IReadOnlyDictionary<SourceRef, SourceFacts> states)
    {
        var result = new HashSet<Notice>();
        foreach (var field in content.Fields)
        {
            var seen = new HashSet<Guid>();
            var settled = new HashSet<(string, Guid)>();
            var (id, no) = (field.CopiedVersionId, field.CopiedFieldNo);
            while (id is { } version && seen.Add(version) && all.Version(version) is { } source)
            {
                if (source.DocumentId != document && ChangeOf(all, source) is { } change && !settled.Contains(change))
                {
                    result.Add(new Notice(field.No, change.Kind, change.Observed));
                }

                settled.UnionWith(all.Acks[version].Where(a => a.FieldNo == no).Select(a => (a.Kind, a.ObservedId)));
                var next = all.VersionContents[version].Fields.FirstOrDefault(f => f.No == no);
                (id, no) = (next?.CopiedVersionId, next?.CopiedFieldNo);
            }
        }

        foreach (var source in content.LiveSources)
        {
            if (states.GetValueOrDefault(source.Copy.Ref) is { BlockedRejectionId: { } rejection, Code: SourceStateCodes.Current or SourceStateCodes.Superseded })
            {
                result.Add(new Notice(source.FieldNo, NoticeKinds.LabBlockedCorrection, rejection));
            }
        }

        return result;
    }

    /// <summary>写した元の版そのものの変化（取消を先に見る）。変化がなければ null。</summary>
    private static (string Kind, Guid Observed)? ChangeOf(PatientDocuments all, VersionRow source) =>
        all.Cancellations.TryGetValue(source.DocumentId, out var cancelled) ? (NoticeKinds.CopiedCancelled, cancelled.VersionId)
        : all.Latest(source.DocumentId) is { } latest && latest.Id != source.Id ? (NoticeKinds.CopiedSuperseded, latest.Id)
        : null;

    /// <summary>写した元（直接の1つ）の今の状態（6.7 の copiedSourceState）。</summary>
    public static string CopiedState(PatientDocuments all, Guid version) => all.Version(version) is { } source && ChangeOf(all, source) is { } change
        ? change.Kind == NoticeKinds.CopiedCancelled ? "cancelled" : "superseded" : "current";

    /// <summary>確定した版の、まだ確かめていない知らせ。</summary>
    public static List<Notice> Unacknowledged(PatientDocuments all, VersionRow version, IReadOnlyDictionary<SourceRef, SourceFacts> states)
    {
        var notices = Notices(all, version.DocumentId, all.VersionContents[version.Id], states);
        notices.ExceptWith(all.Acks[version.Id].Select(a => new Notice(a.FieldNo, a.Kind, a.ObservedId)));
        return Sorted(notices);
    }

    public static List<Notice> Sorted(IEnumerable<Notice> notices) => notices.OrderBy(n => n.FieldNo).ThenBy(n => n.Kind, StringComparer.Ordinal).ThenBy(n => n.ObservedId).ToList();

    /// <summary>
    /// 渡せない理由（6.8 の表の順で、最初に当たる1つ）。渡せるなら null。一覧・文書・（後の印刷と交付）が、同じこの関数を呼ぶ。
    /// </summary>
    public static string? HandoutBlock(PatientDocuments all, VersionRow version, IReadOnlyDictionary<SourceRef, SourceFacts> states, bool birthDateChanged)
    {
        if (all.Cancellations.ContainsKey(version.DocumentId))
        {
            return "document-cancelled";
        }

        if (all.Latest(version.DocumentId)?.Id != version.Id)
        {
            return "version-not-latest";
        }

        if (all.LiveDraft(version.DocumentId) is not null)
        {
            return "correction-in-progress";
        }

        if (birthDateChanged)
        {
            return "patient-birth-date-changed";
        }

        var codes = all.VersionContents[version.Id].LiveSources.Select(s => states.GetValueOrDefault(s.Copy.Ref)?.Code ?? SourceStateCodes.Unknown).ToHashSet();
        return codes.Contains(SourceStateCodes.Unknown) ? "document-source-unreadable"
            : codes.Any(c => c != SourceStateCodes.Current) ? "document-source-changed"
            : Unacknowledged(all, version, states).Count > 0 ? "document-notices-unacknowledged"
            : null;
    }
}
