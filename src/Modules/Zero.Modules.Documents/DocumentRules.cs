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

        // 一覧の血圧は上と下の組。片方だけの行は、保存の口が拒む（取り込みは拒まない。組を作る前の版の書き出しを戻せなくなる。11節の X3）。
        FieldKinds.MeasurementList => source.Kind == SourceKinds.Preinterview && (source.Id2 is null || isBloodPressurePair),
        _ => false,
    };

    /// <summary>血圧の上か下か（一覧では、1つだけを候補に出さず・差し込ませない）。</summary>
    public static bool IsBloodPressurePart(StandardMeasurementKind? kind) => kind is StandardMeasurementKind.SystolicBloodPressure or StandardMeasurementKind.DiastolicBloodPressure;

    /// <summary>欄が受ける出所の種類か（出所を引く前に分かる範囲。引いた後に <see cref="FieldAccepts"/> で決める）。</summary>
    public static bool KindFits(TemplateField field, SourceRef source) => field.Kind switch
    {
        FieldKinds.Value => source.Id2 is null && source.Kind == (field.Origin switch
        {
            ValueOrigins.Preinterview => SourceKinds.Preinterview,
            ValueOrigins.Lab => SourceKinds.LabResult,
            _ => string.Empty,
        }),
        FieldKinds.BloodPressure or FieldKinds.MeasurementList => FieldAccepts(field, source, null, true, null, null),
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
    /// 渡せない理由の全部（6.8 の表の順）。空なら渡せる。一覧の <c>handoutBlock</c>・文書の <c>paper</c>・渡すための印刷（送り直しを含む）・交付・<see cref="NeedsAttention"/> が、
    /// 同じこの関数を呼ぶ。<b>途中でやめずに全部返す</b>（最初の1つだけにすると、後ろの条件が隠れる）。今の生年月日の違いは、呼び出し側が1回だけ読んだ基本情報で決めて渡す。
    /// </summary>
    public static List<string> Blocks(PatientDocuments all, VersionRow version, IReadOnlyDictionary<SourceRef, SourceFacts> states, bool birthDateChanged)
    {
        var sources = SourcesOf(all, version, states);
        var blocks = new List<string>();
        void When(bool applies, string code)
        {
            if (applies)
            {
                blocks.Add(code);
            }
        }

        When(all.Cancellations.ContainsKey(version.DocumentId), HandoutBlocks.Cancelled);
        When(all.Latest(version.DocumentId)?.Id != version.Id, HandoutBlocks.NotLatest);
        When(all.LiveDraft(version.DocumentId) is not null, HandoutBlocks.Correcting);
        When(birthDateChanged, HandoutBlocks.BirthDate);
        When(sources.Any(s => s.Code == SourceStateCodes.Unknown), HandoutBlocks.Unreadable);
        When(sources.Any(s => s.Code is not (SourceStateCodes.Current or SourceStateCodes.Unknown)), HandoutBlocks.SourceChanged);
        When(sources.Any(s => s.LinkReviewMissing), HandoutBlocks.Unreviewed);
        When(Unacknowledged(all, version, states).Count > 0, HandoutBlocks.Notices);
        return blocks;
    }

    /// <summary>版の差し込みの、今の状態。その患者の値でない（確定で止めているので、行の書き換えでしか起きない）ものは、確かめられないとして扱う。</summary>
    private static List<SourceFacts> SourcesOf(PatientDocuments all, VersionRow version, IReadOnlyDictionary<SourceRef, SourceFacts> states) =>
        all.VersionContents[version.Id].LiveSources.Select(s => states.GetValueOrDefault(s.Copy.Ref) is { } f && f.Code != SourceStateCodes.NotOfPatient ? f : SourceFacts.Unknown).ToList();

    /// <summary>今の確定版に交付の行がなく、取消していないか（6.10 の件数の undelivered）。</summary>
    public static bool IsUndelivered(PatientDocuments all, Guid document) =>
        !all.Cancellations.ContainsKey(document) && all.Latest(document) is { } latest && !all.Handovers[latest.Id].Any();

    /// <summary>
    /// 文書ごとの「対応が要る」（6.10 の表。医師にだけ返す）。null は「分からない」で、偽や0に読み替えない。
    /// 交付済みの版で数えないのは、病名の更新（誤りの訂正を含まない superseded）と生年月日の変化の2つだけで、ほかと重なれば数える。
    /// </summary>
    public static bool? NeedsAttention(PatientDocuments all, Guid document, IReadOnlyDictionary<SourceRef, SourceFacts> states, Func<VersionRow, bool> birthDateChanged)
    {
        if (all.Latest(document) is not { } latest || all.Cancellations.ContainsKey(document) || all.LiveDraft(document) is not null)
        {
            return false;
        }

        var blocks = Blocks(all, latest, states, birthDateChanged(latest));
        if (blocks.Contains(HandoutBlocks.Unreadable))
        {
            return null;
        }

        if (IsUndelivered(all, document))
        {
            return blocks.Count > 0;
        }

        return blocks.Any(b => b is not (HandoutBlocks.BirthDate or HandoutBlocks.SourceChanged))
            || all.VersionContents[latest.Id].LiveSources.Any(s => states[s.Copy.Ref] is { Code: not SourceStateCodes.Current } changed
                && !(s.Copy.Ref.Kind == SourceKinds.Disease && changed is { Code: SourceStateCodes.Superseded, CorrectedSince: false }));
    }

    /// <summary>版ごとの交付の状態（6.10）。渡した後に訂正され、さらに文書が取消された古い版は「取消」と言う（渡した紙のすべてを使わないと伝えるほうが強いため。21節）。</summary>
    public static string HandoverState(PatientDocuments all, VersionRow version) =>
        !all.Handovers[version.Id].Any() ? HandoverStates.NotHanded
            : all.Cancellations.ContainsKey(version.DocumentId) ? HandoverStates.CancelledAfter
            : all.Latest(version.DocumentId)!.Id != version.Id ? HandoverStates.CorrectedAfter
            : HandoverStates.Handed;
}

/// <summary>渡せない理由の符号（6.8 の表）。</summary>
internal static class HandoutBlocks
{
    public const string Cancelled = "document-cancelled";
    public const string NotLatest = "version-not-latest";
    public const string Correcting = "correction-in-progress";
    public const string BirthDate = "patient-birth-date-changed";
    public const string Unreadable = "document-source-unreadable";
    public const string SourceChanged = "document-source-changed";
    public const string Unreviewed = "lab-result-unreviewed";
    public const string Notices = "document-notices-unacknowledged";
}
