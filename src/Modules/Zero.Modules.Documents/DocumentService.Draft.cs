using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Audit;
using static Zero.Modules.Documents.DocumentHttp;

namespace Zero.Modules.Documents;

/// <summary>下書きの保存と、前回の計画からの写し（documents.md 6.4）。</summary>
internal sealed partial class DocumentService
{
    /// <summary>本文の欄1つ。</summary>
    private sealed record FieldInput(
        TemplateField Field, string? Text, bool? Checked, List<string> Selected, string? Value, string? Value2, DateOnly? ValueDate, List<SourceRef> Sources, bool IsBlanked = false);

    public Task<IResult> SaveAsync(Guid id, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "patientId", "encounterId", "versionNumber", "attemptNumber", "expectedRevision", "entryDate", "planRound", "fields", "correctionReason");
        var (named, expected) = (body.DraftNumbers(), body.RequiredInt("expectedRevision"));
        var entryDate = body.OptionalDate("entryDate");
        var (roundKind, roundNumber) = ReadRound(body);
        var fields = body.Items("fields", required: true);
        const string wrongReason = "理由は200字までです（制御文字は使えません）";
        var reason = body.String("correctionReason", wrongReason) is { Length: > 0 } text ? DocumentText.NormalizeLines(text) : null;
        if (reason is not null && !DocumentText.IsReason(reason))
        {
            body.Errors["correctionReason"] = [wrongReason];
        }

        return WriteAsync(id, body, async (document, all) =>
        {
            var (draft, refused) = OwnDraft(document, all, named, expected);
            if (refused is not null)
            {
                return refused;
            }

            if (draft.Key.Version == 1 && reason is not null)
            {
                return Invalid("correctionReason", "訂正の下書きにだけ入れられます");
            }

            var template = all.TemplateOf(draft);
            if ((roundKind is not null && !template.Has(FieldKinds.PlanRound)) || (entryDate is not null && !template.Has(FieldKinds.EntryDate)))
            {
                return Invalid(roundKind is null ? "entryDate" : "planRound", "この様式にない欄です");
            }

            var (inputs, invalid) = ReadFields(template, fields);
            if (invalid is not null)
            {
                return invalid;
            }

            var content = await store.DraftContentAsync(draft.Key, ct);

            // 差し込みを変えずに値を送らない欄（同じ差し込みの送り直し）は、差し込みのままとする。空の文字は「値を消す」なので、差し込みを外させる（CheckValue）。
            inputs = inputs.Select(i => FieldKinds.IsValue(i.Field.Kind) && i is { IsBlanked: false, Value: null, Value2: null, Sources: [var same] }
                && content.SourcesOf(i.Field.No).SingleOrDefault() is { } kept && same == kept.Copy.Ref ? i with { Value = kept.Copy.Value, Value2 = kept.Copy.Value2 } : i).ToList();
            foreach (var i in inputs.Where(i => FieldKinds.IsValue(i.Field.Kind)))
            {
                if (CheckValue(i, content.SourcesOf(i.Field.No).SingleOrDefault()) is { } wrong)
                {
                    return wrong;
                }
            }

            // 新しい差し込みの出所だけを照らす（既にある差し込みは確定で照らす。自動の保存を止めない）。
            var before = content.LiveSources.ToLookup(s => s.FieldNo);
            var added = inputs.SelectMany(i => i.Sources.Except(before[i.Field.No].Select(s => s.Copy.Ref)).Select(r => (i.Field, Source: r))).ToList();
            var removed = inputs.SelectMany(i => before[i.Field.No].Where(s => !i.Sources.Contains(s.Copy.Ref))).Select(s => s.Id).ToList();
            var states = await sources.StatesAsync(new PatientId(document.PatientId), added.Select(a => a.Source), ct);
            if (await CheckSourcesAsync(document, added, states, ct) is { } stopped)
            {
                return stopped;
            }

            if (content.Sources.Count + added.Count > DocumentLimits.MaxDraftSources)
            {
                return Conflict("too-many-sources", "差し込みの数が上限を超えます");
            }

            var next = new Dictionary<short, int>();
            var rows = added.Select(a =>
            {
                var position = next.GetValueOrDefault(a.Field.No, content.Sources.Where(s => s.FieldNo == a.Field.No).Select(s => (int)s.Position).DefaultIfEmpty(0).Max()) + 1;
                next[a.Field.No] = position;
                return new SourceRow(Guid.CreateVersion7(), a.Field.No, a.Field.Kind, (short)position, states[a.Source].Copy!, default, store.CurrentStaff.Value, false);
            }).ToList();

            var fieldRows = inputs.Select(i =>
            {
                var row = content.Field(i.Field.No);
                var inserted = rows.FirstOrDefault(r => r.FieldNo == i.Field.No);
                return FieldKinds.IsValue(i.Field.Kind) && inserted is not null
                    ? row with { Value = inserted.Copy.Value, Value2 = inserted.Copy.Value2, ValueDate = null }
                    : row with { Text = i.Text, Checked = i.Checked, Value = i.Value, Value2 = i.Value2, ValueDate = i.ValueDate };
            }).ToList();
            var choices = inputs.SelectMany(i => i.Field.Choices.Select(c => new ChoiceRow(i.Field.No, i.Field.Kind, c.No, i.Selected.Contains(c.Key)))).ToList();
            await store.SaveDraftAsync(draft with { EntryDate = entryDate, RoundKind = roundKind, RoundNumber = roundNumber, CorrectionReason = reason }, fieldRows, choices, removed, rows, ct);
            Record(AuditAction.DocumentDraftSaved, document);
            return await OkAsync(new
            {
                revision = draft.Revision + 1,
                inserted = rows.Select(r => new { fieldKey = template.Field(r.FieldNo).Key, id = r.Id, sourceId = r.Copy.Ref.Id }),
            }, ct);
        }, ct);
    }

    /// <summary>値の欄の決まり（6.4 の3〜5）。<paramref name="stored"/> は保存してある差し込み。</summary>
    private IResult? CheckValue(FieldInput input, SourceRow? stored)
    {
        IResult Refuse(string code, string title) => Problem(StatusCodes.Status400BadRequest, code, title, ("fieldKey", input.Field.Key));
        var source = input.Sources.SingleOrDefault();
        var hasAny = input.Value is not null || input.Value2 is not null || input.ValueDate is not null;
        if (source != stored?.Copy.Ref)
        {
            // 前の差し込みの値（別の患者の値かもしれない）が、新しい出所つきの値や「手で入れた値」として残らないようにする。
            return hasAny ? Refuse("value-with-source-change", "差し込みを変える欄には、値を付けられません") : null;
        }

        var isPair = input.Field.Kind == FieldKinds.BloodPressure;
        if ((isPair && input.Value is null != input.Value2 is null) || (!isPair && input.Value2 is not null))
        {
            return Refuse("value-invalid", "値の組が正しくありません");
        }

        var inserted = stored is not null && input.Value == stored.Copy.Value && input.Value2 == stored.Copy.Value2;
        if (!inserted && new[] { input.Value, input.Value2 }.Any(v => v is not null && !DocumentText.IsManualValue(v)))
        {
            return Refuse("value-invalid", "数字と小数点、先頭の < > だけを、10字までで入れてください");
        }

        if (stored is not null && input.Value is null)
        {
            return Refuse("value-invalid", "差し込んだ値を消すときは、差し込みを外してください");
        }

        return input.ValueDate is not { } on ? null
            : inserted || input.Value is null ? Refuse("value-date-not-allowed", "日付を付けられるのは、手で入れた値だけです")
            : on > Today ? Refuse("value-date-in-future", "今日より後の日付です") : null;
    }

    /// <summary>新しい差し込みの出所の照らし（6.4 の2）。どれも何も書かない。</summary>
    private async Task<IResult?> CheckSourcesAsync(
        DocumentRow document, List<(TemplateField Field, SourceRef Source)> added, IReadOnlyDictionary<SourceRef, SourceFacts> states, CancellationToken ct)
    {
        if (added.Any(a => states[a.Source].Code == SourceStateCodes.NotOfPatient))
        {
            return await DenyAsync(document, NotOfPatient());
        }

        if (!await CanReadSourcesAsync(added.Select(a => a.Source.Kind), ct))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        foreach (var (field, source) in added)
        {
            var state = states[source];
            var at = new (string, object?)[] { ("fieldKey", field.Key), ("sourceId", source.Id) };
            if (state.Code == SourceStateCodes.Unknown)
            {
                return Unreadable();
            }

            if (!DocumentRules.KindFits(field, source))
            {
                return Problem(StatusCodes.Status400BadRequest, "source-field-mismatch", "この欄に差し込めない項目です", at);
            }

            if (state.Code != SourceStateCodes.Current)
            {
                return Conflict("document-source-not-current", "今の値ではありません（訂正か取消が済んでいます）", at);
            }

            var copy = state.Copy!;
            if (!DocumentRules.FieldAccepts(field, source, state.MeasurementItemId, state.IsBloodPressurePair, copy.LabSourceId, copy.ItemCode)
                || (field.Kind == FieldKinds.MeasurementList && state.IsHalfOfBloodPressure))
            {
                return Problem(StatusCodes.Status400BadRequest, "source-field-mismatch", "この欄に差し込めない項目です", at);
            }

            if (!DocumentRules.UnitMatches(field, copy))
            {
                return Problem(StatusCodes.Status400BadRequest, "source-unit-mismatch", "欄の単位と違います", at);
            }

            if (!state.Reviewed)
            {
                return Conflict("lab-result-unreviewed", "まだ確認していない検査結果です", at);
            }
        }

        return null;
    }

    private static (string? Kind, short? Number) ReadRound(RequestBody body)
    {
        if (body.Element("planRound") is not { } json)
        {
            return (null, null);
        }

        var round = RequestBody.Read(json, "kind", "number");
        var kind = round.String("kind", "回が正しくありません");
        var number = round.Has("number") ? round.RequiredInt("number") : (int?)null;
        if (round.Errors.Count == 0 && ((kind == PlanRounds.Initial && number is null) || (kind == PlanRounds.Continuation && number is >= 2 and <= PlanRounds.MaxNumber)))
        {
            return (kind, (short?)number);
        }

        body.Errors["planRound"] = ["回は、初回か、継続の2回目以降で指定してください"];
        return (null, null);
    }

    /// <summary>入力の欄の全部を1回ずつ読む。足りない・余る・種類に合わない項目は 400。</summary>
    private static (List<FieldInput> Inputs, IResult? Invalid) ReadFields(TemplateVersion template, List<JsonElement> items)
    {
        const string wrong = "欄の指定が正しくありません";
        var inputs = new List<FieldInput>();
        foreach (var item in items)
        {
            var key = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("fieldKey", out var k) && k.ValueKind == JsonValueKind.String && k.GetRawText().All(char.IsAscii)
                ? k.GetString() : null;
            var field = template.Fields.FirstOrDefault(f => f.Key == key);
            if (field is null || !FieldKinds.IsInput(field.Kind) || inputs.Any(i => i.Field == field))
            {
                return ([], Invalid("fields", wrong));
            }

            string[] allowed = field.Kind switch
            {
                FieldKinds.Text => ["fieldKey", "text"],
                FieldKinds.UnderstoodCheck => ["fieldKey", "checked"],
                _ when FieldKinds.IsChoice(field.Kind) => ["fieldKey", "selected"],
                _ when FieldKinds.IsValue(field.Kind) => ["fieldKey", "value", "value2", "valueDate", "source"],
                _ => ["fieldKey", "sources"],
            };
            var f = RequestBody.Read(item, allowed);
            var text = f.String("text", wrong) is { Length: > 0 } sent ? DocumentText.NormalizeLines(sent) : null;
            if (text is not null && (DocumentText.Length(text) > DocumentLimits.MaxTextLength || !DocumentText.IsAllowed(text, multiline: true)))
            {
                f.Errors["text"] = ["1000字までで入れてください（制御文字は使えません）"];
            }

            var selected = FieldKinds.IsChoice(field.Kind) ? f.Codes("selected", required: true) : [];
            if (selected.Any(s => field.Choices.All(c => c.Key != s)) || (field.Kind == FieldKinds.SingleChoice && selected.Count > 1))
            {
                f.Errors["selected"] = [wrong];
            }

            var sources = f.Element("source") is { } one ? [ReadSource(one)] : f.Items("sources", FieldKinds.IsList(field.Kind)).Select(ReadSource).ToList();
            if (sources.Contains(null) || sources.Distinct().Count() != sources.Count || sources.Count > DocumentLimits.MaxListSources)
            {
                f.Errors["sources"] = ["差し込みの指定が正しくありません（1つの欄に50まで）"];
            }

            inputs.Add(new FieldInput(field, text, field.Kind == FieldKinds.UnderstoodCheck ? f.Bool("checked", wrong) : null, selected, EmptyToNull(f.String("value", wrong)),
                EmptyToNull(f.String("value2", wrong)), f.OptionalDate("valueDate"), sources.OfType<SourceRef>().ToList(),
                FieldKinds.IsValue(field.Kind) && (f.String("value", wrong) == "" || f.String("value2", wrong) == "")));
            if (f.Errors.Count > 0)
            {
                return ([], Problem(StatusCodes.Status400BadRequest, "field-invalid", f.Errors.Values.First()[0], ("fieldKey", field.Key), ("items", f.Errors.Keys)));
            }
        }

        return template.Fields.Count(f => FieldKinds.IsInput(f.Kind)) == inputs.Count ? (inputs, null) : ([], Invalid("fields", "欄の全部を送ってください"));
    }

    private static string? EmptyToNull(string? text) => string.IsNullOrEmpty(text) ? null : text;

    private static SourceRef? ReadSource(JsonElement json)
    {
        var s = RequestBody.Read(json, "sourceKind", "sourceId", "source2Id");
        var kind = s.String("sourceKind", "種類が正しくありません");
        var source = new SourceRef(kind ?? string.Empty, s.RequiredId("sourceId"), s.OptionalId("source2Id"));

        // 上と下が同じ値の組は、出所を引いた後に「この欄に差し込めない」で断る（血圧の組でないため。CheckSourcesAsync）。
        return s.Errors.Count == 0 && kind is not null && SourceKinds.All.Contains(kind) ? source : null;
    }

    // ---- 前回の写し ----

    public Task<IResult> CopyAsync(Guid id, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "patientId", "encounterId", "versionNumber", "attemptNumber", "expectedRevision", "sourceVersionId", "fieldKeys", "overwrite");
        var (named, expected) = (body.DraftNumbers(), body.RequiredInt("expectedRevision"));
        var sourceId = body.RequiredId("sourceVersionId");
        var keys = body.Codes("fieldKeys", required: true);
        var overwrite = body.Codes("overwrite", required: false);
        return WriteAsync(id, body, async (document, all) =>
        {
            var (draft, refused) = OwnDraft(document, all, named, expected);
            if (refused is not null)
            {
                return refused;
            }

            var template = all.TemplateOf(draft);
            var targets = keys.Select(k => (Key: k, Field: template.Fields.FirstOrDefault(f => f.Key == k))).ToList();
            if (keys.Count == 0 || targets.Any(t => t.Field is { } f && !FieldRoles.IsCopyable(f.Kind, f.Role)) || overwrite.Except(keys).Any())
            {
                return Invalid("fieldKeys", "写せる欄を指定してください");
            }

            if (all.Version(sourceId) is not { } source)
            {
                return await DenyAsync(document, Conflict("copy-source-not-of-patient", "この患者の計画ではありません"));
            }

            if (DocumentReader.CopyableVersions(all, id).All(v => v.Id != sourceId))
            {
                return Conflict("copy-source-not-current", "写せるのは、この患者の、取消していない療養計画書の今の版だけです");
            }

            var from = all.TemplateOf(source);
            var origin = all.VersionContents[sourceId];
            var content = await store.DraftContentAsync(draft.Key, ct);
            var (fieldRows, choices, skipped) = (new List<FieldRow>(), new List<ChoiceRow>(), targets.Where(t => t.Field is null).Select(t => t.Key).ToList());
            foreach (var target in targets.Select(t => t.Field).OfType<TemplateField>())
            {
                // 符号が同じでも、管理者が欄の名前か役割を直していれば、前回の文は意味の違う欄に入る（HZ-584）。写さずに返し、画面が知らせる。
                var match = from.Fields.FirstOrDefault(f => f.Key == target.Key && f.Kind == target.Kind && f.Role == target.Role && f.Label == target.Label && FieldRoles.IsCopyable(f.Kind, f.Role));
                var row = content.Field(target.No);
                var replace = overwrite.Contains(target.Key);
                var copied = match is null ? null : row with { CopiedVersionId = sourceId, CopiedFieldNo = match.No };
                if (match is not null && target.Kind == FieldKinds.Text && origin.Field(match.No).Text is { } text && (replace || row.Text is null))
                {
                    fieldRows.Add(copied! with { Text = text });
                    continue;
                }

                if (match is not null && FieldKinds.IsChoice(target.Kind))
                {
                    var selected = origin.Choices.Where(c => c.FieldNo == match.No && c.Selected).Select(c => match.Choices.Single(m => m.No == c.ChoiceNo)).ToList();
                    var isEmpty = !content.Choices.Any(c => c.FieldNo == target.No && c.Selected);

                    // 選択肢の一部だけを写すと、前回と違う選択になる。今の様式にない選択肢か、言葉の変わった選択肢があれば、欄ごと写さない。
                    if (selected.Count > 0 && (replace || isEmpty) && selected.All(s => target.Choices.Any(c => c.Key == s.Key && c.Label == s.Label)))
                    {
                        fieldRows.Add(copied!);
                        choices.AddRange(target.Choices.Select(c => new ChoiceRow(target.No, target.Kind, c.No, selected.Any(x => x.Key == c.Key))));
                        continue;
                    }
                }

                skipped.Add(target.Key);
            }

            if (fieldRows.Count == 0)
            {
                return Results.Ok(new { revision = draft.Revision, notCopied = skipped });
            }

            await store.SaveDraftAsync(draft, fieldRows, choices, [], [], ct);
            Record(AuditAction.DocumentPreviousCopied, document, AuditTargetType.DocumentVersion, sourceId);
            return await OkAsync(new { revision = draft.Revision + 1, notCopied = skipped }, ct);
        }, ct);
    }
}
