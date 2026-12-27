using System.Globalization;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Printing;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Documents;

/// <summary>1人の患者の文書と、それに付ける印の材料（出所の状態・基本情報の版・職員の氏名）。</summary>
internal sealed record DocumentFacts(
    PatientDocuments All, IReadOnlyDictionary<SourceRef, SourceFacts> States, PatientMatchIdentity Current,
    IReadOnlyDictionary<(PatientId Patient, int Version), PatientMatchIdentity> Identities, IReadOnlyDictionary<StaffId, string> Staff, IReadOnlyDictionary<Guid, string> MethodLabels)
{
    public string? NameOf(Guid staff) => Staff.GetValueOrDefault(new StaffId(staff));

    /// <summary>確定した後に変わった基本情報の項目（6.7。値は返さない）。</summary>
    public List<string> DemographicsChanged(VersionRow v)
    {
        var changed = new List<string>();
        var then = Identities.GetValueOrDefault((new PatientId(v.PatientId), v.DemographicsVersion));
        if (then is null || then.Name != Current.Name)
        {
            changed.Add("name");
        }

        if (then is null || then.BirthDate != Current.BirthDate)
        {
            changed.Add("birth_date");
        }

        return changed;
    }

    /// <summary>今の生年月日が、確定の時点と違うか（<see cref="Current"/> は、この読みで1回だけ読んだ値。6.8）。</summary>
    public bool BirthDateChanged(VersionRow v) => DemographicsChanged(v).Contains("birth_date");

    /// <summary>渡せない理由の、表の順で最初の1つ。渡せるなら null。</summary>
    public string? HandoutBlock(VersionRow v) => DocumentState.Blocks(All, v, States, BirthDateChanged(v)).FirstOrDefault();

    public bool? NeedsAttention(Guid document) => DocumentState.NeedsAttention(All, document, States, BirthDateChanged);
}

/// <summary>
/// 文書の応答を組み立てる（documents.md 6.7・7.1・8.1）。医師でない職員（<c>document.write.view</c> を持たない）には、中身・出所の状態・知らせ・理由を、
/// 項目を隠すのでなく応答に入れない。項目を足すときは 8.1 の表に照らす。
/// </summary>
internal sealed class DocumentReader(
    DocumentStore store, SourceReader sources, IPatientIdentityMatching identities, IPatientDirectory patients, IFacilityProfileDirectory facilities, IStaffDirectory staff,
    IEncounterDirectory encounters, DocumentsSettingStore settings)
{
    // ---- 紙（6.8） ----

    /// <summary>渡すための紙（<paramref name="copy"/> なし）か、写しの紙。材料は確定の時点の値だけで、足（文書の番号・出力日時）は入れない。</summary>
    public async Task<Paper> PaperAsync(DocumentFacts f, VersionRow v, PaperCopy? copy, CancellationToken ct)
    {
        var template = f.All.TemplateOf(v);
        var patient = new PatientId(v.PatientId);
        var identity = f.Identities[(patient, v.DemographicsVersion)];
        var facility = v.FacilityProfileVersionId is { } id ? await facilities.GetVersionAsync(FacilityProfileVersionId.From(id), ct) : null;
        var first = f.All.Versions[v.DocumentId].MinBy(x => x.Number)!;
        return DocumentPaper.Compose(new PaperInput(template, v, f.All.VersionContents[v.Id], identity, await AddressAsync(template, patient, v.DemographicsVersion, ct), facility,
            v.EntryDate ?? DocumentHttp.JapanDate(first.FinalizedAt)), copy);
    }

    /// <summary>様式に住所の欄があるときだけ、その版の住所を読む。</summary>
    public async Task<string?> AddressAsync(TemplateVersion template, PatientId patient, int version, CancellationToken ct)
    {
        if (!template.Has("patient_address") || await patients.GetDemographicsAsync(patient, version, ct) is not { } then)
        {
            return null;
        }

        return string.Join(' ', new[] { then.PostalCode is { Length: > 0 } post ? "〒" + post : null, then.Address }.Where(t => !string.IsNullOrEmpty(t)));
    }

    /// <summary>写しの紙の、版の状態・登録の変化・欄の状態（6.8）。今の値・結び直した先は入れない。</summary>
    public static PaperCopy CopyOf(DocumentFacts f, VersionRow v)
    {
        var latest = f.All.Latest(v.DocumentId)!;
        var changed = f.DemographicsChanged(v);
        return new PaperCopy(
            PaperTexts.CopyStatus(latest.Id == v.Id ? null : latest.Number, f.All.Cancellations.GetValueOrDefault(v.DocumentId)?.CancelledAt),
            PaperTexts.RegistrationChange(changed.Contains("name"), changed.Contains("birth_date")), f.States,
            DocumentState.Notices(f.All, v.DocumentId, f.All.VersionContents[v.Id], f.States));
    }

    /// <summary>患者の文書のすべてと、その出所の今の状態を読む。<paramref name="draft"/> を渡せば、その下書きの差し込みの状態も引く。</summary>
    public async Task<DocumentFacts?> LoadAsync(PatientId patient, ContentRows? draft, CancellationToken ct)
    {
        if (!(await identities.GetCurrentAsync([patient], ct)).TryGetValue(patient, out var current))
        {
            return null;
        }

        var all = await store.PatientAsync(patient.Value, ct);
        var versions = all.Versions.SelectMany(g => g).ToList();
        var refs = all.VersionContents.Values.Append(draft ?? ContentRows.Empty).SelectMany(c => c.LiveSources).Select(s => s.Copy.Ref);
        var states = await sources.StatesAsync(patient, refs, ct);
        var then = await identities.GetByVersionsAsync(versions.Select(v => (patient, v.DemographicsVersion)).Distinct().ToList(), ct);
        var people = versions.Select(v => v.FinalizedBy).Concat(all.Drafts.SelectMany(g => g).Select(d => d.Author)).Concat(all.Cancellations.Values.Select(c => c.CancelledBy))
            .Concat(all.Acks.SelectMany(g => g).Select(a => a.AcknowledgedBy)).Concat(all.Documents.Select(d => d.CreatedBy))
            .Concat(all.VersionContents.Values.Append(draft ?? ContentRows.Empty).SelectMany(c => c.LiveSources).Select(s => s.Copy.RecordedBy).OfType<Guid>())
            .Concat(all.Prints.SelectMany(g => g).Select(p => p.PrintedBy)).Concat(all.Handovers.SelectMany(g => g).Select(h => h.HandedBy))
            .Distinct().Select(StaffId.From).ToList();
        var methods = all.Handovers.Count == 0 ? new Dictionary<Guid, string>() : (await store.HandoverMethodsAsync(ct)).ToDictionary(m => m.Id, m => m.Label);
        return new DocumentFacts(all, states, current, then, await staff.GetDisplayNamesAsync(people, ct), methods);
    }

    // ---- 一覧（7.1 の表） ----

    public async Task<object> ListBodyAsync(DocumentFacts f, PatientId patient, string? kind, DateOnly today, bool physician, CancellationToken ct)
    {
        var visits = await VisitsAsync(f, ct);
        var todays = await encounters.ListOfPatientsOnDateAsync([patient], today, ct);
        return new
        {
            patientId = patient.Value,
            todayEncounters = todays.Select(e => new { encounterId = e.EncounterId.Value, acceptedAt = e.AcceptedAt, departmentName = e.DepartmentName }),

            // 種類で行を絞っても、件数と見直しの時期は患者の全部の文書で決める（document-counts と食い違わせない。7.1）。
            counts = Counts(f, visits, today, physician),
            carePlanReview = await ReviewAsync(f, today, ct),
            documents = f.All.Documents.Where(d => kind is null || d.Kind == kind).Select(d => ListRow(f, d, visits[d.EncounterId], today, physician)),
        };
    }

    /// <summary>件数だけの応答（7.1 の document-counts）。見直しの時期は、診察画面が一覧を読まずに出せるように、医師にだけ足す（26.2）。</summary>
    public async Task<object> CountsBodyAsync(DocumentFacts f, PatientId patient, DateOnly today, bool physician, CancellationToken ct)
    {
        var body = new Dictionary<string, object?> { ["patientId"] = patient.Value, ["counts"] = Counts(f, await VisitsAsync(f, ct), today, physician) };
        if (physician)
        {
            body["carePlanReview"] = await ReviewAsync(f, today, ct);
        }

        return body;
    }

    private async Task<Dictionary<Guid, EncounterSummary>> VisitsAsync(DocumentFacts f, CancellationToken ct) =>
        (await encounters.GetManyAsync(f.All.Documents.Select(d => new EncounterId(d.EncounterId)).Distinct().ToList(), ct)).ToDictionary(e => e.EncounterId.Value);

    /// <summary>渡し忘れの件数（6.10）。1つの文書は、未交付か書いている途中のどちらか一方に1回だけ数える。</summary>
    private static Dictionary<string, object?> Counts(DocumentFacts f, Dictionary<Guid, EncounterSummary> visits, DateOnly today, bool physician)
    {
        var undelivered = f.All.Documents.Where(d => DocumentState.IsUndelivered(f.All, d.Id)).ToList();
        var body = new Dictionary<string, object?>
        {
            ["undelivered"] = undelivered.Count,
            ["undeliveredPreviousEncounters"] = undelivered.Count(d => visits[d.EncounterId].ServiceDate != today),
            ["inProgress"] = f.All.Documents.Except(undelivered).Count(d => f.All.LiveDraft(d.Id) is not null),
        };
        if (physician)
        {
            var needs = f.All.Documents.Select(d => f.NeedsAttention(d.Id)).ToList();

            // 1件でも確かめられなければ「分からない」。0件に見せない（HZ-589）。
            body["needsAttention"] = needs.Contains(null) ? null : needs.Count(n => n == true);

            // inProgress は患者の単位で、未交付の版の訂正中を含まない。診察画面の「この受付の書きかけ」は、こちらで数える（26.1・26.2）。
            body["draftsByEncounter"] = f.All.Documents.Where(d => f.All.LiveDraft(d.Id) is not null).GroupBy(d => d.EncounterId).Select(g => new { encounterId = g.Key, drafts = g.Count() });
        }

        return body;
    }

    /// <summary>療養計画書の見直しの時期（6.10）。取消していない計画ごとの最初の交付日のうち、最も新しいものからの経過。交付がなければ null。</summary>
    private async Task<object?> ReviewAsync(DocumentFacts f, DateOnly today, CancellationToken ct)
    {
        var handed = f.All.Documents.Where(d => d.Kind == DocumentKinds.CarePlan && !f.All.Cancellations.ContainsKey(d.Id))
            .Select(d => f.All.Versions[d.Id].SelectMany(v => f.All.Handovers[v.Id]).Select(h => (DateOnly?)DocumentHttp.JapanDate(h.HandedAt)).Min()).Max();
        if (handed is not { } on)
        {
            return null;
        }

        var (setting, unreadable) = await settings.ReadReviewMonthsAsync(ct);
        var (months, days) = CarePlanReview.Elapsed(on, today);
        var body = new Dictionary<string, object?>
        {
            ["handedOverOn"] = on, ["months"] = months, ["days"] = days, ["highlight"] = setting is { } limit && CarePlanReview.IsDue(on, today, limit), ["highlightAfterMonths"] = setting,
        };
        if (unreadable)
        {
            body["settingUnreadable"] = true;
        }

        return body;
    }

    private Dictionary<string, object?> ListRow(DocumentFacts f, DocumentRow d, EncounterSummary visit, DateOnly today, bool physician)
    {
        var body = Head(f, d, visit, today);
        if (physician)
        {
            body["needsAttention"] = f.NeedsAttention(d.Id);
        }

        body["draft"] = f.All.LiveDraft(d.Id) is { } draft ? DraftSummary(f, draft) : null;
        body["versions"] = VersionsBody(f, d.Id, physician);
        return body;
    }

    private static Dictionary<string, object?> Head(DocumentFacts f, DocumentRow d, EncounterSummary visit, DateOnly today)
    {
        var template = f.All.Drafts[d.Id].Select(f.All.TemplateOf).Last();
        return new Dictionary<string, object?>
        {
            ["documentId"] = d.Id,
            ["patientId"] = d.PatientId,
            ["kind"] = d.Kind,
            ["title"] = template.Title,
            ["createdAt"] = d.CreatedAt,
            ["createdByName"] = f.NameOf(d.CreatedBy),
            ["encounter"] = new
            {
                encounterId = visit.EncounterId.Value, acceptedAt = visit.AcceptedAt, serviceDate = visit.ServiceDate, isToday = visit.ServiceDate == today,
                departmentName = visit.DepartmentName,
            },
            ["status"] = f.All.Cancellations.ContainsKey(d.Id) ? "cancelled"
                : f.All.Latest(d.Id) is null ? f.All.LiveDraft(d.Id) is null ? "discarded" : "draft"
                : f.All.LiveDraft(d.Id) is null ? "finalized" : "correcting",
            ["cancelledAt"] = f.All.Cancellations.GetValueOrDefault(d.Id)?.CancelledAt,
            ["cancelledByName"] = f.All.Cancellations.GetValueOrDefault(d.Id) is { } c ? f.NameOf(c.CancelledBy) : null,
        };
    }

    /// <summary>中身のない下書き。誰に聞くかが分かるだけの項目（8.1）。</summary>
    private Dictionary<string, object?> DraftSummary(DocumentFacts f, DraftRow d) => new()
    {
        ["kind"] = d.Key.Version == 1 ? "new" : "correction",
        ["authorName"] = f.NameOf(d.Author),
        ["lastSavedAt"] = d.LastSavedAt,
        ["isMine"] = d.Author == store.CurrentStaff.Value,
        ["versionNumber"] = d.Key.Version,
        ["attemptNumber"] = d.Key.Attempt,
    };

    /// <summary>版の一覧の1行。全職種に返してよい項目だけ。</summary>
    private static Dictionary<string, object?> VersionSummary(DocumentFacts f, VersionRow v) => new()
    {
        ["versionId"] = v.Id,
        ["versionNumber"] = v.Number,
        ["title"] = f.All.TemplateOf(v).Title,
        ["entryDate"] = v.EntryDate,
        ["planRound"] = Round(v.RoundKind, v.RoundNumber),
        ["finalizedAt"] = v.FinalizedAt,
        ["finalizedByName"] = f.NameOf(v.FinalizedBy),
        ["isCurrent"] = f.All.Latest(v.DocumentId)!.Id == v.Id && !f.All.Cancellations.ContainsKey(v.DocumentId),
        ["handoutBlock"] = f.HandoutBlock(v),
        ["patientDemographicsChanged"] = f.DemographicsChanged(v),
        ["currentDemographicsVersionId"] = f.Current.VersionId.Value,
        ["handoverState"] = DocumentState.HandoverState(f.All, v),

        // 渡すための印刷だけ。写しの印刷と目的は医師だけに返す（AddCopies。8.1）。
        ["handoutPrints"] = f.All.Prints[v.Id].Where(p => p.Kind == PrintKinds.Handout).Select(p => new { printNumber = p.Number, printedAt = p.PrintedAt, printedByName = f.NameOf(p.PrintedBy) }),
        ["handovers"] = f.All.Handovers[v.Id].Select(h => new { handedAt = h.HandedAt, handedByName = f.NameOf(h.HandedBy), methodLabel = f.MethodLabels.GetValueOrDefault(h.MethodId) }),
    };

    private static void AddCopies(DocumentFacts f, VersionRow v, Dictionary<string, object?> body) =>
        body["copies"] = f.All.Prints[v.Id].Where(p => p.Kind == PrintKinds.Copy)
            .Select(p => new { printNumber = p.Number, purpose = p.Purpose, printedAt = p.PrintedAt, printedByName = f.NameOf(p.PrintedBy) });

    private static object? Round(string? kind, short? number) => kind is null ? null : new { kind, number };

    // ---- 文書・版 ----

    /// <param name="paper">今の版が渡せる状態のときだけの、渡す紙の中身（全職種に同じもの。8.1）。</param>
    public Dictionary<string, object?> DocumentBody(
        DocumentFacts f, DocumentRow d, EncounterSummary visit, DateOnly today, bool physician, ContentRows? draftContent, Paper? paper)
    {
        var body = Head(f, d, visit, today);
        body["paper"] = paper;
        if (physician)
        {
            body["needsAttention"] = f.NeedsAttention(d.Id);
        }

        if (f.All.LiveDraft(d.Id) is { } draft)
        {
            var part = DraftSummary(f, draft);
            if (physician && draftContent is not null)
            {
                part["revision"] = draft.Revision;
                part["entryDate"] = draft.EntryDate;
                part["planRound"] = Round(draft.RoundKind, draft.RoundNumber);
                part["correctionReason"] = draft.CorrectionReason;
                part["templateVersionId"] = draft.TemplateVersionId;
                part["fields"] = Fields(f, f.All.TemplateOf(draft), draftContent);
                part["notices"] = DocumentState.Sorted(DocumentState.Notices(f.All, d.Id, draftContent, f.States)).Select(n => NoticeBody(f, f.All.TemplateOf(draft), n));
            }

            body["draft"] = part;
        }
        else
        {
            body["draft"] = null;
        }

        if (physician && f.All.Cancellations.GetValueOrDefault(d.Id) is { } cancelled)
        {
            body["cancellationReason"] = cancelled.Reason;
            body["cancelledVersionId"] = cancelled.VersionId;
        }

        body["version"] = f.All.Latest(d.Id) is { } latest ? physician ? VersionBody(f, latest) : VersionSummary(f, latest) : null;
        return body;
    }

    public static List<Dictionary<string, object?>> VersionsBody(DocumentFacts f, Guid document, bool physician) =>
        f.All.Versions[document].OrderByDescending(v => v.Number).Select(v =>
        {
            var body = VersionSummary(f, v);
            if (physician)
            {
                body["correctionReason"] = v.CorrectionReason;
                AddMarks(f, v, body);
            }

            return body;
        }).ToList();

    /// <summary>版ごとの、出所の状態と知らせ（医師だけ。値は入れない。6.7 の「数える単位は版」）。</summary>
    private static void AddMarks(DocumentFacts f, VersionRow v, Dictionary<string, object?> body)
    {
        var template = f.All.TemplateOf(v);
        AddCopies(f, v, body);
        body["sources"] = f.All.VersionContents[v.Id].LiveSources.Select(s =>
        {
            var state = f.States[s.Copy.Ref];
            return new
            {
                fieldKey = template.Field(s.FieldNo).Key, sourceId = s.Copy.Ref.Id, sourceState = ShownState(state), blockedCorrection = state.BlockedRejectionId is not null,
                linkReviewMissing = state.LinkReviewMissing,
            };
        });
        body["notices"] = DocumentState.Unacknowledged(f.All, v, f.States).Select(n => NoticeBody(f, template, n));
    }

    /// <summary>その患者の値でない（確定で止めているので、行の書き換えでしか起きない）ものは、確かめられないと出す。</summary>
    private static string ShownState(SourceFacts state) => state.Code == SourceStateCodes.NotOfPatient ? SourceStateCodes.Unknown : state.Code;

    /// <summary>版の中身（医師だけ）。</summary>
    public static Dictionary<string, object?> VersionBody(DocumentFacts f, VersionRow v)
    {
        var template = f.All.TemplateOf(v);
        var body = VersionSummary(f, v);
        body["correctionReason"] = v.CorrectionReason;
        body["physicianName"] = v.PhysicianName;
        AddCopies(f, v, body);
        body["fields"] = Fields(f, template, f.All.VersionContents[v.Id]);
        body["notices"] = DocumentState.Unacknowledged(f.All, v, f.States).Select(n => NoticeBody(f, template, n));
        body["acknowledgements"] = f.All.Acks[v.Id].Select(a =>
        {
            var notice = NoticeBody(f, template, new Notice(a.FieldNo, a.Kind, a.ObservedId));
            notice["acknowledgedByName"] = f.NameOf(a.AcknowledgedBy);
            notice["acknowledgedAt"] = a.AcknowledgedAt;
            return notice;
        });
        return body;
    }

    /// <summary>知らせ1つと、書き直すかを決める材料（相手の文書の記入日か確定した日・版の番号）。</summary>
    public static Dictionary<string, object?> NoticeBody(DocumentFacts f, TemplateVersion template, Notice n)
    {
        var observed = n.Kind == NoticeKinds.LabBlockedCorrection ? null : f.All.Version(n.ObservedId);
        return new Dictionary<string, object?>
        {
            ["fieldKey"] = template.Field(n.FieldNo).Key,
            ["kind"] = n.Kind,
            ["observedId"] = n.ObservedId,
            ["document"] = observed is null ? null : OtherVersion(f, observed),
        };
    }

    private static object OtherVersion(DocumentFacts f, VersionRow v) => new
    {
        id = v.DocumentId, number = v.Number, currentNumber = f.All.Latest(v.DocumentId)!.Number, date = v.EntryDate ?? DocumentHttp.JapanDate(v.FinalizedAt),
    };

    /// <summary>欄の中身。差し込み・手で直した・手で入れたの区別と、出所の今の状態を付ける（医師だけ）。</summary>
    private static List<Dictionary<string, object?>> Fields(DocumentFacts f, TemplateVersion template, ContentRows content) => template.Fields.Select(t =>
    {
        var row = content.Field(t.No);
        var body = new Dictionary<string, object?>
        {
            ["fieldKey"] = t.Key, ["kind"] = t.Kind, ["label"] = t.Label, ["role"] = t.Role, ["required"] = t.Required, ["unitText"] = t.Unit, ["valueOrigin"] = t.Origin,
        };
        if (t.Kind == FieldKinds.Text)
        {
            body["text"] = row.Text;
        }

        if (t.Kind == FieldKinds.UnderstoodCheck)
        {
            body["checked"] = row.Checked ?? false;
        }

        if (FieldKinds.IsChoice(t.Kind))
        {
            var selected = SelectedKeys(t, content);
            body["choices"] = t.Choices.Select(c => new { choiceKey = c.Key, label = c.Label });
            body["selected"] = t.Choices.Select(c => c.Key).Where(selected.Contains);
        }

        if (FieldKinds.IsValue(t.Kind))
        {
            var source = content.SourcesOf(t.No).SingleOrDefault();
            body["value"] = row.Value;
            body["value2"] = row.Value2;
            body["valueDate"] = row.ValueDate;
            body["origin"] = row.Value is null ? null : source is null ? "manual" : IsEdited(row, source) ? "edited" : "inserted";
            body["source"] = source is null ? null : SourceBody(f, source);
        }

        if (FieldKinds.IsList(t.Kind))
        {
            body["sources"] = content.SourcesOf(t.No).Select(s => SourceBody(f, s));
        }

        if (row.CopiedVersionId is { } copied)
        {
            var from = f.All.Version(copied);
            body["copiedSourceState"] = DocumentState.CopiedState(f.All, copied);
            body["copiedFrom"] = from is null ? null : OtherVersion(f, from);
            body["copiedUnchanged"] = from is null ? null : IsCopyUnchanged(f, t, row, content, from);
        }

        return body;
    }).ToList();

    /// <summary>
    /// 写した欄が、写した元と同じままか（documents.md 6.4・20.5。HZ-593）。写せるのは文と選択の欄だけ（<see cref="FieldRoles.IsCopyable"/>）で、ほかの種類は比べずに null にする。
    /// 選択の番号は様式の版ごとに変わりうるので、選んだ符号の集まりで比べる（写すときと同じ。CopyAsync）。
    /// </summary>
    private static bool? IsCopyUnchanged(DocumentFacts f, TemplateField field, FieldRow row, ContentRows content, VersionRow from)
    {
        var (original, no) = (f.All.VersionContents[from.Id], row.CopiedFieldNo!.Value);
        return FieldKinds.IsChoice(field.Kind) ? SelectedKeys(field, content).SetEquals(SelectedKeys(f.All.TemplateOf(from).Field(no), original))
            : field.Kind == FieldKinds.Text ? original.Field(no).Text == row.Text
            : null;
    }

    /// <summary>選んである選択肢の符号。</summary>
    private static HashSet<string> SelectedKeys(TemplateField field, ContentRows content)
    {
        var selected = content.Choices.Where(c => c.FieldNo == field.No && c.Selected).Select(c => c.ChoiceNo).ToHashSet();
        return field.Choices.Where(c => selected.Contains(c.No)).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
    }

    public static bool IsEdited(FieldRow row, SourceRow source) => row.Value != source.Copy.Value || row.Value2 != source.Copy.Value2;

    private static Dictionary<string, object?> SourceBody(DocumentFacts f, SourceRow s)
    {
        var state = f.States[s.Copy.Ref];
        var body = CopyBody(f, s.Copy);

        // 差し込みの行の ID。写しの印刷で「別の患者の値だった」行を確かめた印（acknowledgedUnlinkedSourceIds）に送る（6.8）。
        body["sourceRowId"] = s.Id;
        body["linkReviewMissing"] = state.LinkReviewMissing;
        if (s.Copy.Ref.Kind == SourceKinds.LabResult)
        {
            // 確認の画面へ進む行き先（26.2）。検査結果でなければ項目を入れない。
            body["reportId"] = s.Copy.LabReportId;
        }

        body["sourceState"] = ShownState(state);
        body["blockedCorrection"] = state.BlockedRejectionId is not null;
        body["unlinkedAt"] = state.LastUnlinkedAt;
        body["currentValue"] = state.Current is { } current ? CopyBody(f, current) : null;
        body["currentVersionNumber"] = state.CurrentVersionNumber;
        return body;
    }

    private static Dictionary<string, object?> CopyBody(DocumentFacts f, SourceCopy c) => new()
    {
        ["sourceKind"] = c.Ref.Kind, ["sourceId"] = c.Ref.Id, ["source2Id"] = c.Ref.Id2, ["itemCode"] = c.ItemCode, ["itemName"] = c.ItemName, ["value"] = c.Value,
        ["value2"] = c.Value2, ["unit"] = c.Unit, ["measuredAt"] = c.MeasuredAt, ["collectedOn"] = c.CollectedOn,
        ["recordedByName"] = c.RecordedBy is { } by ? f.NameOf(by) : null, ["sourceVersionNumber"] = c.SourceVersionNumber, ["sourceFinalizedAt"] = c.SourceFinalizedAt, ["text"] = c.Text,
    };

    // ---- 候補・写す元 ----

    public static object CandidatesBody(IEnumerable<FieldCandidates> fields) => new
    {
        fields = fields.Select(c => new
        {
            fieldKey = c.Field.Key, truncated = c.Truncated, nextBefore = c.NextBefore,
            candidates = c.Rows.Select(r => new
            {
                sourceKind = r.Copy.Ref.Kind, sourceId = r.Copy.Ref.Id, source2Id = r.Copy.Ref.Id2, itemCode = r.Copy.ItemCode, itemName = r.Copy.ItemName, value = r.Copy.Value,
                value2 = r.Copy.Value2, unit = r.Copy.Unit, date = r.Date, measuredAt = r.At, sourceName = r.SourceName, sourceVersionNumber = r.Copy.SourceVersionNumber,
                text = r.Copy.Text, insertable = r.Insertable, reason = r.Reason, reportId = r.Reason == "unreviewed" ? r.Copy.LabReportId : null,
            }),
        }),
    };

    /// <summary>写せる元（取消していない療養計画書の今の版。自分を除く）。新しい順。</summary>
    public static List<VersionRow> CopyableVersions(PatientDocuments all, Guid self) =>
        all.Documents.Where(d => d.Id != self && d.Kind == DocumentKinds.CarePlan && !all.Cancellations.ContainsKey(d.Id)).Select(d => all.Latest(d.Id)).OfType<VersionRow>()
            .OrderByDescending(v => v.FinalizedAt).ToList();

    public static object CopySourcesBody(DocumentFacts f, Guid self) => new
    {
        sources = CopyableVersions(f.All, self).Select(v =>
        {
            var template = f.All.TemplateOf(v);
            var body = VersionSummary(f, v);
            body["documentId"] = v.DocumentId;
            body["fields"] = Fields(f, template, f.All.VersionContents[v.Id]);
            return body;
        }),
    };
}
