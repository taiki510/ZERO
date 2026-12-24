using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Documents;

/// <summary>1人の患者の文書と、それに付ける印の材料（出所の状態・基本情報の版・職員の氏名）。</summary>
internal sealed record DocumentFacts(
    PatientDocuments All, IReadOnlyDictionary<SourceRef, SourceFacts> States, PatientMatchIdentity Current,
    IReadOnlyDictionary<(PatientId Patient, int Version), PatientMatchIdentity> Identities, IReadOnlyDictionary<StaffId, string> Staff)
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

    public string? HandoutBlock(VersionRow v) => DocumentState.HandoutBlock(All, v, States, DemographicsChanged(v).Contains("birth_date"));
}

/// <summary>
/// 文書の応答を組み立てる（documents.md 6.7・7.1・8.1）。医師でない職員（<c>document.write.view</c> を持たない）には、中身・出所の状態・知らせ・理由を、
/// 項目を隠すのでなく応答に入れない。項目を足すときは 8.1 の表に照らす。
/// </summary>
internal sealed class DocumentReader(
    DocumentStore store, SourceReader sources, IPatientIdentityMatching identities, IStaffDirectory staff, IEncounterDirectory encounters)
{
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
            .Distinct().Select(StaffId.From).ToList();
        return new DocumentFacts(all, states, current, then, await staff.GetDisplayNamesAsync(people, ct));
    }

    // ---- 一覧（7.1 の表） ----

    public async Task<object> ListBodyAsync(DocumentFacts f, PatientId patient, string? kind, DateOnly today, bool physician, CancellationToken ct)
    {
        var documents = f.All.Documents.Where(d => kind is null || d.Kind == kind).ToList();
        var visits = (await encounters.GetManyAsync(documents.Select(d => new EncounterId(d.EncounterId)).Distinct().ToList(), ct)).ToDictionary(e => e.EncounterId.Value);
        var todays = await encounters.ListOfPatientsOnDateAsync([patient], today, ct);
        return new
        {
            patientId = patient.Value,
            todayEncounters = todays.Select(e => new { encounterId = e.EncounterId.Value, acceptedAt = e.AcceptedAt, departmentName = e.DepartmentName }),
            documents = documents.Select(d => ListRow(f, d, visits[d.EncounterId], today, physician)),
        };
    }

    private Dictionary<string, object?> ListRow(DocumentFacts f, DocumentRow d, EncounterSummary visit, DateOnly today, bool physician)
    {
        var body = Head(f, d, visit, today);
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
    };

    private static object? Round(string? kind, short? number) => kind is null ? null : new { kind, number };

    // ---- 文書・版 ----

    public Dictionary<string, object?> DocumentBody(DocumentFacts f, DocumentRow d, EncounterSummary visit, DateOnly today, bool physician, ContentRows? draftContent)
    {
        var body = Head(f, d, visit, today);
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
        body["needsAttention"] = NeedsAttention(f, v);
        body["sources"] = f.All.VersionContents[v.Id].LiveSources.Select(s =>
        {
            var state = f.States[s.Copy.Ref];
            return new { fieldKey = template.Field(s.FieldNo).Key, sourceId = s.Copy.Ref.Id, sourceState = ShownState(state), blockedCorrection = state.BlockedRejectionId is not null };
        });
        body["notices"] = DocumentState.Unacknowledged(f.All, v, f.States).Select(n => NoticeBody(f, template, n));
    }

    /// <summary>その患者の値でない（確定で止めているので、行の書き換えでしか起きない）ものは、確かめられないと出す。</summary>
    private static string ShownState(SourceFacts state) => state.Code == SourceStateCodes.NotOfPatient ? SourceStateCodes.Unknown : state.Code;

    /// <summary>出所の変化か、確かめていない知らせがあるか（読めない出所があれば null）。</summary>
    private static bool? NeedsAttention(DocumentFacts f, VersionRow v)
    {
        var codes = f.All.VersionContents[v.Id].LiveSources.Select(s => f.States[s.Copy.Ref].Code).ToHashSet();
        return codes.Any(c => c is not (SourceStateCodes.Current or SourceStateCodes.Unknown)) || DocumentState.Unacknowledged(f.All, v, f.States).Count > 0 ? true
            : codes.Contains(SourceStateCodes.Unknown) ? null : false;
    }

    /// <summary>版の中身（医師だけ）。</summary>
    public static Dictionary<string, object?> VersionBody(DocumentFacts f, VersionRow v)
    {
        var template = f.All.TemplateOf(v);
        var body = VersionSummary(f, v);
        body["correctionReason"] = v.CorrectionReason;
        body["physicianName"] = v.PhysicianName;
        body["needsAttention"] = NeedsAttention(f, v);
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
            var selected = content.Choices.Where(c => c.FieldNo == t.No && c.Selected).Select(c => c.ChoiceNo).ToHashSet();
            body["choices"] = t.Choices.Select(c => new { choiceKey = c.Key, label = c.Label });
            body["selected"] = t.Choices.Where(c => selected.Contains(c.No)).Select(c => c.Key);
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
            var original = f.All.VersionContents[copied];
            body["copiedSourceState"] = DocumentState.CopiedState(f.All, copied);
            body["copiedFrom"] = from is null ? null : OtherVersion(f, from);
            body["copiedUnchanged"] = t.Kind == FieldKinds.Text ? original.Field(row.CopiedFieldNo!.Value).Text == row.Text : (bool?)null;
        }

        return body;
    }).ToList();

    public static bool IsEdited(FieldRow row, SourceRow source) => row.Value != source.Copy.Value || row.Value2 != source.Copy.Value2;

    private static Dictionary<string, object?> SourceBody(DocumentFacts f, SourceRow s)
    {
        var state = f.States[s.Copy.Ref];
        var body = CopyBody(f, s.Copy);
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
