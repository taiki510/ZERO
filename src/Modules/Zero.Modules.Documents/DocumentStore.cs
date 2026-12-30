using System.Data.Common;
using System.Text.Json;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Documents;

/// <summary>
/// 1人の患者の文書のすべて（下書き・版・破棄・取消・確かめた知らせ）と、それが使う様式の版。写した元をたどる知らせ（documents.md 6.7）は患者の中で閉じるので、
/// 読み・確定・確かめは、どれもこの1つを読んで、同じ関数で状態を決める。
/// </summary>
internal sealed record PatientDocuments(
    Guid PatientId, IReadOnlyList<DocumentRow> Documents, ILookup<Guid, DraftRow> Drafts, ILookup<Guid, VersionRow> Versions, IReadOnlyDictionary<Guid, ContentRows> VersionContents,
    IReadOnlyDictionary<Guid, CancellationRow> Cancellations, IReadOnlyDictionary<DraftKey, DiscardRow> Discards, ILookup<Guid, AckRow> Acks,
    IReadOnlyDictionary<Guid, TemplateVersion> Templates)
{
    /// <summary>版ごとの印刷（印刷の番号の順）。</summary>
    public required ILookup<Guid, PrintRow> Prints { get; init; }

    /// <summary>版ごとの交付（渡した順）。</summary>
    public required ILookup<Guid, HandoverRow> Handovers { get; init; }

    public DocumentRow Document(Guid id) => Documents.Single(d => d.Id == id);

    public DraftRow? LiveDraft(Guid document) => Drafts[document].SingleOrDefault(d => d.IsLive);

    /// <summary>最も新しい確定した版（取消した文書でも返す。取消は <see cref="Cancellations"/> で見る）。</summary>
    public VersionRow? Latest(Guid document) => Versions[document].MaxBy(v => v.Number);

    public VersionRow? Version(Guid id) => Versions.SelectMany(g => g).SingleOrDefault(v => v.Id == id);

    public TemplateVersion TemplateOf(VersionRow version) => Templates[version.TemplateVersionId];

    public TemplateVersion TemplateOf(DraftRow draft) => Templates[draft.TemplateVersionId];
}

/// <summary>
/// 文書の表の読み書き（documents.md 5節）。時刻は DB の <c>now()</c>、職員は <see cref="ICurrentUser"/>、医療機関は <see cref="DocumentsDb"/> から入れる。
/// 行の集まりは JSON の1つの引数で渡し、表の列の型で読ませる（<c>jsonb_populate_recordset</c>）。
/// </summary>
internal sealed class DocumentStore(DocumentsDb db, ICurrentUser user)
{
    public StaffId CurrentStaff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が文書の操作を呼びました。");

    private Guid Me => CurrentStaff.Value;

    public Task LockDocumentAsync(Guid document, CancellationToken ct) => db.LockDocumentAsync(document, ct);

    public async Task<DateOnly> TodayAsync(CancellationToken ct) =>
        (await db.QueryAsync("SELECT (now() AT TIME ZONE 'Asia/Tokyo')::date", r => r.GetFieldValue<DateOnly>(0), ct)).Single();

    /// <summary>名前の重なりと版の番号を確かめる前に、様式の変更を医療機関で1件ずつにする。</summary>
    public Task LockTemplatesAsync(CancellationToken ct) =>
        db.ExecAsync("SELECT pg_advisory_xact_lock(hashtextextended('zero.documents.template:' || @t::text, 550))", ct);

    // ---- 様式（5.2） ----

    private const string TemplateColumns = "id, kind, name, active, display_order, revision";

    private static TemplateRow MapTemplate(DbDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetInt32(4), r.GetInt32(5));

    public Task<List<TemplateRow>> TemplatesAsync(CancellationToken ct) =>
        db.QueryAsync($"SELECT {TemplateColumns} FROM documents.template ORDER BY kind, display_order, name, id", MapTemplate, ct);

    public async Task<TemplateRow?> TemplateAsync(Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {TemplateColumns} FROM documents.template WHERE id = @i", MapTemplate, ct, ("i", id))).SingleOrDefault();

    /// <summary>様式の今の版（番号の最大）の ID。</summary>
    public async Task<Dictionary<Guid, Guid>> CurrentTemplateVersionIdsAsync(IReadOnlyCollection<Guid> templates, CancellationToken ct) =>
        (await db.QueryAsync("""
            SELECT DISTINCT ON (template_id) template_id, id FROM documents.template_version WHERE template_id = ANY(@i) ORDER BY template_id, version_number DESC
            """, r => (Template: r.GetGuid(0), Version: r.GetGuid(1)), ct, ("i", templates.ToArray()))).ToDictionary(x => x.Template, x => x.Version);

    public async Task<Guid?> TemplateVersionByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync("SELECT id FROM documents.template_version WHERE created_by = @me AND request_id = @q", r => (Guid?)r.GetGuid(0), ct, ("me", Me), ("q", requestId)))
        .SingleOrDefault();

    public async Task<Dictionary<Guid, TemplateVersion>> TemplateVersionsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToArray();
        if (wanted.Length == 0)
        {
            return [];
        }

        var choices = (await db.QueryAsync("""
            SELECT version_id, field_no, choice_no, choice_key, label FROM documents.template_choice WHERE version_id = ANY(@i) ORDER BY version_id, field_no, choice_no
            """, r => (Version: r.GetGuid(0), Field: r.GetInt16(1), Choice: new TemplateChoice(r.GetInt16(2), r.GetString(3), r.GetString(4))), ct, ("i", wanted)))
            .ToLookup(x => (x.Version, x.Field), x => x.Choice);
        var items = (await db.QueryAsync("""
            SELECT version_id, field_no, source_id, item_code FROM documents.template_field_lab_item WHERE version_id = ANY(@i) ORDER BY version_id, field_no, source_id, item_code
            """, r => (Version: r.GetGuid(0), Field: r.GetInt16(1), Item: new TemplateLabItem(r.GetGuid(2), r.GetString(3))), ct, ("i", wanted)))
            .ToLookup(x => (x.Version, x.Field), x => x.Item);
        var fields = (await db.QueryAsync("""
            SELECT version_id, field_no, field_key, kind, label, role, required, unit_text, value_origin, measurement_item_id FROM documents.template_field
            WHERE version_id = ANY(@i) ORDER BY version_id, field_no
            """, r => (Version: r.GetGuid(0), Field: new TemplateField(r.GetInt16(1), r.GetString(2), r.GetString(3), r.GetString(4), DocumentsDb.Text(r, 5), r.GetBoolean(6),
                DocumentsDb.Text(r, 7), DocumentsDb.Text(r, 8), DocumentsDb.Nullable<Guid>(r, 9),
                choices[(r.GetGuid(0), r.GetInt16(1))].ToList(), items[(r.GetGuid(0), r.GetInt16(1))].ToList())), ct, ("i", wanted)))
            .ToLookup(x => x.Version, x => x.Field);
        return (await db.QueryAsync("SELECT id, template_id, version_number, title, request_id, created_at FROM documents.template_version WHERE id = ANY(@i)",
                r => new TemplateVersion(r.GetGuid(0), r.GetGuid(1), r.GetInt32(2), r.GetString(3), r.GetGuid(4), fields[r.GetGuid(0)].ToList())
                {
                    CreatedAt = r.GetFieldValue<DateTimeOffset>(5),
                }, ct, ("i", wanted)))
            .ToDictionary(v => v.Id);
    }

    public Task InsertTemplateAsync(Guid id, string kind, string name, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO documents.template (id, tenant_id, kind, name, display_order, created_by, updated_by)
            VALUES (@i, @t, @k, @n, (SELECT least(coalesce(max(display_order), 0) + 10, 9999) FROM documents.template WHERE kind = @k), @me, @me)
            """, ct, ("i", id), ("k", kind), ("n", name), ("me", Me));

    public Task UpdateTemplateAsync(TemplateRow row, CancellationToken ct) =>
        db.ExecAsync("""
            UPDATE documents.template SET name = @n, active = @a, display_order = @o, revision = revision + 1, updated_at = now(), updated_by = @me WHERE id = @i
            """, ct, ("i", row.Id), ("n", row.Name), ("a", row.Active), ("o", row.DisplayOrder), ("me", Me));

    /// <summary>版の欄・選択肢・検査の項目を先に、版の行を最後に入れる（封。5.2）。</summary>
    public async Task InsertTemplateVersionAsync(TemplateVersion version, CancellationToken ct)
    {
        await InsertAsync("documents.template_field", "tenant_id, version_id, field_no, field_key, kind, label, role, required, unit_text, value_origin, measurement_item_id",
            version.Fields.Select(f => Row(("version_id", version.Id), ("field_no", f.No), ("field_key", f.Key), ("kind", f.Kind), ("label", f.Label), ("role", f.Role),
                ("required", f.Required), ("unit_text", f.Unit), ("value_origin", f.Origin), ("measurement_item_id", f.MeasurementItemId))), ct);
        await InsertAsync("documents.template_choice", "tenant_id, version_id, field_no, kind, choice_no, choice_key, label",
            version.Fields.SelectMany(f => f.Choices.Select(c => Row(("version_id", version.Id), ("field_no", f.No), ("kind", f.Kind), ("choice_no", c.No), ("choice_key", c.Key),
                ("label", c.Label)))), ct);
        await InsertAsync("documents.template_field_lab_item", "tenant_id, version_id, field_no, kind, source_id, item_code",
            version.Fields.SelectMany(f => f.LabItems.Select(i => Row(("version_id", version.Id), ("field_no", f.No), ("kind", f.Kind), ("source_id", i.SourceId),
                ("item_code", i.ItemCode)))), ct);
        await db.ExecAsync("""
            INSERT INTO documents.template_version (id, tenant_id, template_id, version_number, previous_version_number, title, identity_field_no, identity_kind, created_by, request_id)
            VALUES (@i, @t, @m, @n, @prev::int, @title, @no, 'patient_identity', @me, @q)
            """, ct, ("i", version.Id), ("m", version.TemplateId), ("n", version.Number), ("prev", version.Number == 1 ? null : version.Number - 1), ("title", version.Title),
            ("no", version.Fields.Single(f => f.Kind == FieldKinds.PatientIdentity).No), ("me", Me), ("q", version.RequestId));
    }

    // ---- 文書の読み ----

    private const string DocumentColumns = "id, patient_id, encounter_id, kind, template_id, created_at, created_by, request_id";

    private static DocumentRow MapDocument(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5), r.GetGuid(6), r.GetGuid(7));

    public async Task<DocumentRow?> DocumentAsync(Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {DocumentColumns} FROM documents.document WHERE id = @i", MapDocument, ct, ("i", id))).SingleOrDefault();

    public async Task<DocumentRow?> DocumentByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {DocumentColumns} FROM documents.document WHERE created_by = @me AND request_id = @q", MapDocument, ct, ("me", Me), ("q", requestId)))
        .SingleOrDefault();

    /// <summary>その受付の、自分の書きかけの同じ種類の文書（6.2 の open-draft-exists）。訂正の下書きは数えない。</summary>
    public async Task<Guid?> OwnOpenDocumentAsync(Guid encounter, string kind, CancellationToken ct) =>
        (await db.QueryAsync($"""
            SELECT c.id FROM documents.document c JOIN documents.document_draft d ON d.tenant_id = c.tenant_id AND d.document_id = c.id
            WHERE c.encounter_id = @e AND c.kind = @k AND d.author = @me AND d.version_number = 1 AND {LiveDraftCondition} ORDER BY c.created_at LIMIT 1
            """, r => (Guid?)r.GetGuid(0), ct, ("e", encounter), ("k", kind), ("me", Me))).SingleOrDefault();

    /// <summary>生きている下書き（確定も破棄もしていない）。d は documents.document_draft。</summary>
    internal const string LiveDraftCondition = """
        d.finalized_version_id IS NULL AND NOT EXISTS (SELECT 1 FROM documents.draft_discard x WHERE x.tenant_id = d.tenant_id AND x.document_id = d.document_id
            AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number)
        """;

    private const string FieldColumns = "field_no, kind, text, value_text, value2_text, value_date, checked, copied_from_version_id, copied_from_field_no";

    private static FieldRow MapField(DbDataReader r, int o) =>
        new(r.GetInt16(o), r.GetString(o + 1), DocumentsDb.Text(r, o + 2), DocumentsDb.Text(r, o + 3), DocumentsDb.Text(r, o + 4), DocumentsDb.Nullable<DateOnly>(r, o + 5),
            DocumentsDb.Nullable<bool>(r, o + 6), DocumentsDb.Nullable<Guid>(r, o + 7), DocumentsDb.Nullable<short>(r, o + 8));

    private const string SourceColumns = "id, field_no, field_kind, position, source_kind, source_id, source2_id, preinterview_version_id, lab_report_id, lab_link_id, lab_result_version, "
        + "lab_source_id, item_code, item_name, value_text, value2_text, unit, measured_at, recorded_by, collected_on, source_version_number, source_finalized_at, text, text_schema, "
        + "inserted_at, inserted_by";

    private static SourceRow MapSource(DbDataReader r, int o, bool removed) =>
        new(r.GetGuid(o), r.GetInt16(o + 1), r.GetString(o + 2), r.GetInt16(o + 3),
            new SourceCopy(new SourceRef(r.GetString(o + 4), r.GetGuid(o + 5), DocumentsDb.Nullable<Guid>(r, o + 6)))
            {
                PreinterviewVersionId = DocumentsDb.Nullable<Guid>(r, o + 7),
                LabReportId = DocumentsDb.Nullable<Guid>(r, o + 8),
                LabLinkId = DocumentsDb.Nullable<Guid>(r, o + 9),
                LabResultVersion = DocumentsDb.Nullable<int>(r, o + 10),
                LabSourceId = DocumentsDb.Nullable<Guid>(r, o + 11),
                ItemCode = DocumentsDb.Text(r, o + 12),
                ItemName = DocumentsDb.Text(r, o + 13),
                Value = DocumentsDb.Text(r, o + 14),
                Value2 = DocumentsDb.Text(r, o + 15),
                Unit = DocumentsDb.Text(r, o + 16),
                MeasuredAt = DocumentsDb.Nullable<DateTimeOffset>(r, o + 17),
                RecordedBy = DocumentsDb.Nullable<Guid>(r, o + 18),
                CollectedOn = DocumentsDb.Nullable<DateOnly>(r, o + 19),
                SourceVersionNumber = DocumentsDb.Nullable<int>(r, o + 20),
                SourceFinalizedAt = DocumentsDb.Nullable<DateTimeOffset>(r, o + 21),
                Text = DocumentsDb.Text(r, o + 22),
                TextSchema = DocumentsDb.Nullable<int>(r, o + 23),
            }, r.GetFieldValue<DateTimeOffset>(o + 24), r.GetGuid(o + 25), removed);

    /// <summary>下書きの中身（外した差し込みも、印を付けて返す）。</summary>
    public async Task<ContentRows> DraftContentAsync(DraftKey key, CancellationToken ct)
    {
        const string of = "document_id = @d AND version_number = @v AND attempt_number = @a";
        (string, object?)[] parameters = [("d", key.DocumentId), ("v", key.Version), ("a", key.Attempt)];
        return new ContentRows(
            await db.QueryAsync($"SELECT {FieldColumns} FROM documents.draft_field WHERE {of} ORDER BY field_no", r => MapField(r, 0), ct, parameters),
            await db.QueryAsync($"SELECT field_no, kind, choice_no, selected FROM documents.draft_choice WHERE {of} ORDER BY field_no, choice_no",
                r => new ChoiceRow(r.GetInt16(0), r.GetString(1), r.GetInt16(2), r.GetBoolean(3)), ct, parameters),
            await db.QueryAsync($"SELECT {SourceColumns}, removed_revision IS NOT NULL FROM documents.draft_source WHERE {of} ORDER BY field_no, position",
                r => MapSource(r, 0, r.GetBoolean(26)), ct, parameters));
    }

    /// <summary>患者の文書のすべて。</summary>
    public async Task<PatientDocuments> PatientAsync(Guid patient, CancellationToken ct)
    {
        var p = ("p", (object?)patient);
        var documents = await db.QueryAsync($"SELECT {DocumentColumns} FROM documents.document WHERE patient_id = @p ORDER BY created_at DESC, id", MapDocument, ct, p);
        var drafts = await db.QueryAsync("""
            SELECT d.document_id, d.version_number, d.attempt_number, d.patient_id, d.template_version_id, d.author, d.base_version_id, d.correction_reason, d.correction_request_id,
                d.revision, d.entry_date, d.plan_round_kind, d.plan_round_number, d.last_saved_at, d.finalized_version_id,
                EXISTS (SELECT 1 FROM documents.draft_discard x WHERE x.tenant_id = d.tenant_id AND x.document_id = d.document_id AND x.version_number = d.version_number
                          AND x.attempt_number = d.attempt_number)
            FROM documents.document_draft d WHERE d.patient_id = @p ORDER BY d.version_number, d.attempt_number
            """, r => new DraftRow(new DraftKey(r.GetGuid(0), r.GetInt32(1), r.GetInt16(2)), r.GetGuid(3), r.GetGuid(4), r.GetGuid(5), DocumentsDb.Nullable<Guid>(r, 6),
            DocumentsDb.Text(r, 7), DocumentsDb.Nullable<Guid>(r, 8), r.GetInt32(9), DocumentsDb.Nullable<DateOnly>(r, 10), DocumentsDb.Text(r, 11),
            DocumentsDb.Nullable<short>(r, 12), r.GetFieldValue<DateTimeOffset>(13), DocumentsDb.Nullable<Guid>(r, 14), r.GetBoolean(15)), ct, p);
        var versions = await db.QueryAsync("""
            SELECT id, document_id, patient_id, version_number, template_version_id, draft_attempt_number, finalized_by, finalized_at, finalized_from_revision, finalize_request_id,
                correction_reason, entry_date, plan_round_kind, plan_round_number, patient_demographics_version, facility_profile_version_id, physician_name, content_schema
            FROM documents.document_version WHERE patient_id = @p ORDER BY version_number
            """, r => new VersionRow(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), r.GetGuid(4), r.GetInt16(5), r.GetGuid(6), r.GetFieldValue<DateTimeOffset>(7), r.GetInt32(8),
            r.GetGuid(9), DocumentsDb.Text(r, 10), DocumentsDb.Nullable<DateOnly>(r, 11), DocumentsDb.Text(r, 12), DocumentsDb.Nullable<short>(r, 13), r.GetInt32(14),
            DocumentsDb.Nullable<Guid>(r, 15), r.GetString(16), r.GetInt32(17)), ct, p);
        var fields = (await db.QueryAsync($"SELECT version_id, {FieldColumns} FROM documents.version_field WHERE patient_id = @p ORDER BY field_no",
            r => (Version: r.GetGuid(0), Row: MapField(r, 1)), ct, p)).ToLookup(x => x.Version, x => x.Row);
        var choices = (await db.QueryAsync("SELECT version_id, field_no, kind, choice_no, selected FROM documents.version_choice WHERE patient_id = @p ORDER BY field_no, choice_no",
            r => (Version: r.GetGuid(0), Row: new ChoiceRow(r.GetInt16(1), r.GetString(2), r.GetInt16(3), r.GetBoolean(4))), ct, p)).ToLookup(x => x.Version, x => x.Row);
        var sources = (await db.QueryAsync($"SELECT version_id, {SourceColumns} FROM documents.version_source WHERE patient_id = @p ORDER BY field_no, position",
            r => (Version: r.GetGuid(0), Row: MapSource(r, 1, false)), ct, p)).ToLookup(x => x.Version, x => x.Row);
        var cancellations = await db.QueryAsync("""
            SELECT c.document_id, c.cancelled_version_id, c.reason, c.cancelled_by, c.cancelled_at, c.request_id FROM documents.document_cancellation c
            JOIN documents.document d ON d.tenant_id = c.tenant_id AND d.id = c.document_id WHERE d.patient_id = @p
            """, r => new CancellationRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetGuid(3), r.GetFieldValue<DateTimeOffset>(4), r.GetGuid(5)), ct, p);
        var discards = await db.QueryAsync("""
            SELECT x.document_id, x.version_number, x.attempt_number, x.reason, x.discarded_by, x.discarded_at, x.request_id FROM documents.draft_discard x
            JOIN documents.document d ON d.tenant_id = x.tenant_id AND d.id = x.document_id WHERE d.patient_id = @p
            """, r => new DiscardRow(new DraftKey(r.GetGuid(0), r.GetInt32(1), r.GetInt16(2)), r.GetString(3), r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5), r.GetGuid(6)), ct, p);
        var acks = await db.QueryAsync("""
            SELECT version_id, field_no, kind, observed_id, acknowledged_by, acknowledged_at, request_id FROM documents.document_notice_ack WHERE patient_id = @p
            ORDER BY acknowledged_at, id
            """, r => new AckRow(r.GetGuid(0), r.GetInt16(1), r.GetString(2), r.GetGuid(3), r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5), r.GetGuid(6)), ct, p);
        var prints = await db.QueryAsync($"SELECT {PrintColumns} FROM documents.document_print WHERE patient_id = @p ORDER BY print_number", MapPrint, ct, p);
        var handovers = await db.QueryAsync($"SELECT {HandoverColumns} FROM documents.document_handover WHERE patient_id = @p ORDER BY handed_at, id", MapHandover, ct, p);
        var templates = await TemplateVersionsAsync(drafts.Select(d => d.TemplateVersionId).ToHashSet(), ct);
        return new PatientDocuments(patient, documents, drafts.ToLookup(d => d.Key.DocumentId), versions.ToLookup(v => v.DocumentId),
            versions.ToDictionary(v => v.Id, v => new ContentRows(fields[v.Id].ToList(), choices[v.Id].ToList(), sources[v.Id].ToList())),
            cancellations.ToDictionary(c => c.DocumentId), discards.ToDictionary(x => x.Key), acks.ToLookup(a => a.VersionId), templates)
        {
            Prints = prints.ToLookup(x => x.VersionId),
            Handovers = handovers.ToLookup(h => h.VersionId),
        };
    }

    // ---- 印刷・交付・渡し方（5.6・7.3） ----

    private const string PrintColumns = "id, version_id, document_id, print_number, print_kind, purpose, layout_version, page_count, composed_sha256, printed_at, printed_by, request_id, "
        + "acknowledged_demographics_version, unlinked_sources_acknowledged";

    private static PrintRow MapPrint(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), r.GetString(4), DocumentsDb.Text(r, 5), r.GetInt32(6), r.GetInt32(7), r.GetFieldValue<byte[]>(8),
            r.GetFieldValue<DateTimeOffset>(9), r.GetGuid(10), r.GetGuid(11), DocumentsDb.Nullable<int>(r, 12), r.GetBoolean(13));

    private const string HandoverColumns = "id, version_id, document_id, encounter_id, method_id, handed_at, handed_by, request_id, acknowledged_demographics_version, not_printed_acknowledged";

    private static HandoverRow MapHandover(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), DocumentsDb.Nullable<Guid>(r, 3), r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5), r.GetGuid(6), r.GetGuid(7),
            DocumentsDb.Nullable<int>(r, 8), r.GetBoolean(9));

    /// <summary>このトランザクションの時刻（印刷の行の既定値と同じ。紙の出力日時を行と一致させる）。</summary>
    public async Task<DateTimeOffset> NowAsync(CancellationToken ct) => (await db.QueryAsync("SELECT now()", r => r.GetFieldValue<DateTimeOffset>(0), ct)).Single();

    public async Task<PrintRow?> PrintByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {PrintColumns} FROM documents.document_print WHERE printed_by = @me AND request_id = @q", MapPrint, ct, ("me", Me), ("q", requestId))).SingleOrDefault();

    public async Task<HandoverRow?> HandoverByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {HandoverColumns} FROM documents.document_handover WHERE handed_by = @me AND request_id = @q", MapHandover, ct, ("me", Me), ("q", requestId)))
        .SingleOrDefault();

    /// <summary>文書・患者は、いつも版の行から取る（受けた値を行に書かない）。</summary>
    public Task InsertPrintAsync(PrintRow row, VersionRow version, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO documents.document_print (id, tenant_id, version_id, document_id, patient_id, print_number, print_kind, purpose, layout_version, page_count, composed_sha256, printed_at,
                printed_by, request_id, acknowledged_demographics_version, unlinked_sources_acknowledged)
            VALUES (@i, @t, @v, @d, @p, @n, @k, @purpose::text, @l, @c, @sha, @at, @me, @q, @demo::int, @u)
            """, ct, ("i", row.Id), ("v", version.Id), ("d", version.DocumentId), ("p", version.PatientId), ("n", row.Number), ("k", row.Kind), ("purpose", row.Purpose),
            ("l", row.LayoutVersion), ("c", row.PageCount), ("sha", row.ComposedSha256), ("at", row.PrintedAt), ("me", Me), ("q", row.RequestId),
            ("demo", row.AcknowledgedDemographicsVersion), ("u", row.UnlinkedSourcesAcknowledged));

    public async Task<DateTimeOffset> InsertHandoverAsync(HandoverRow row, VersionRow version, CancellationToken ct) =>
        (await db.QueryAsync("""
            INSERT INTO documents.document_handover (id, tenant_id, version_id, document_id, patient_id, encounter_id, method_id, handed_by, request_id, acknowledged_demographics_version,
                not_printed_acknowledged)
            VALUES (@i, @t, @v, @d, @p, @e::uuid, @m, @me, @q, @demo::int, @np) RETURNING handed_at
            """, r => r.GetFieldValue<DateTimeOffset>(0), ct, ("i", row.Id), ("v", version.Id), ("d", version.DocumentId), ("p", version.PatientId), ("e", row.EncounterId),
            ("m", row.MethodId), ("me", Me), ("q", row.RequestId), ("demo", row.AcknowledgedDemographicsVersion), ("np", row.NotPrintedAcknowledged))).Single();

    /// <summary>
    /// 渡し方のすべて（使わないものも）。標準の3つがなければ入れてから読む（医療機関を作る口に、このモジュールの行を足さないため）。
    /// 同時の最初の読みは、符号の一意で1組だけになる。
    /// </summary>
    public async Task<List<HandoverMethodRow>> HandoverMethodsAsync(CancellationToken ct)
    {
        const string select = "SELECT id, code, label, active, display_order FROM documents.handover_method ORDER BY display_order, code";
        static HandoverMethodRow Map(DbDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetInt32(4));
        var rows = await db.QueryAsync(select, Map, ct);
        if (HandoverMethods.Standard.All(s => rows.Any(r => r.Code == s.Code)))
        {
            return rows;
        }

        foreach (var (code, label, order) in HandoverMethods.Standard)
        {
            var id = Guid.CreateVersion7();
            await db.ExecAsync("""
                INSERT INTO documents.handover_method (id, tenant_id, code, label, display_order, request_id, created_by, updated_by) VALUES (@i, @t, @c, @l, @o, @i, @me, @me)
                ON CONFLICT (tenant_id, code) DO NOTHING
                """, ct, ("i", id), ("c", code), ("l", label), ("o", order), ("me", Me));
        }

        return await db.QueryAsync(select, Map, ct);
    }

    public async Task<HandoverMethodRow?> HandoverMethodByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync("SELECT id, code, label, active, display_order FROM documents.handover_method WHERE created_by = @me AND request_id = @q",
            r => new HandoverMethodRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetInt32(4)), ct, ("me", Me), ("q", requestId))).SingleOrDefault();

    /// <summary>渡し方の変更を医療機関で1件ずつにする（交付は <see cref="HandoverMethodForShareAsync"/> で行を押さえる）。</summary>
    public Task LockHandoverMethodsAsync(CancellationToken ct) =>
        db.ExecAsync("SELECT pg_advisory_xact_lock(hashtextextended('zero.documents.handover_method:' || @t::text, 550))", ct);

    /// <summary>使っている渡し方か。交付の行がコミットされるまで、使わないに変えられないよう行を押さえる。</summary>
    public async Task<bool> HandoverMethodForShareAsync(Guid id, CancellationToken ct) =>
        (await db.QueryAsync("SELECT active FROM documents.handover_method WHERE id = @i FOR SHARE", r => r.GetBoolean(0), ct, ("i", id))).SingleOrDefault();

    public Task InsertHandoverMethodAsync(HandoverMethodRow row, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO documents.handover_method (id, tenant_id, code, label, display_order, request_id, created_by, updated_by) VALUES (@i, @t, @c, @l, @o, @q, @me, @me)
            """, ct, ("i", row.Id), ("c", row.Code), ("l", row.Label), ("o", row.DisplayOrder), ("q", requestId), ("me", Me));

    public Task UpdateHandoverMethodAsync(HandoverMethodRow row, CancellationToken ct) =>
        db.ExecAsync("UPDATE documents.handover_method SET label = @l, active = @a, display_order = @o, updated_at = now(), updated_by = @me WHERE id = @i", ct,
            ("i", row.Id), ("l", row.Label), ("a", row.Active), ("o", row.DisplayOrder), ("me", Me));

    // ---- 文書の書き込み ----

    public Task InsertDocumentAsync(DocumentRow row, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO documents.document (id, tenant_id, patient_id, encounter_id, kind, template_id, created_by, request_id) VALUES (@i, @t, @p, @e, @k, @m, @me, @q)
            """, ct, ("i", row.Id), ("p", row.PatientId), ("e", row.EncounterId), ("k", row.Kind), ("m", row.TemplateId), ("me", Me), ("q", row.RequestId));

    /// <summary>下書きと、その欄・選択のすべての行を入れる（保存は UPDATE だけで、行を足し引きしない。5.3）。</summary>
    public async Task InsertDraftAsync(DraftRow row, ContentRows content, CancellationToken ct)
    {
        await db.ExecAsync("""
            INSERT INTO documents.document_draft (tenant_id, document_id, version_number, attempt_number, previous_attempt_number, patient_id, template_version_id, author,
                base_version_id, base_version_number, correction_reason, correction_request_id, revision, entry_date, plan_round_kind, plan_round_number)
            VALUES (@t, @d, @v, @a, @prev::smallint, @p, @tv, @me, @b::uuid, @bn::int, @reason::text, @cq::uuid, @rev, @on::date, @rk::text, @rn::smallint)
            """, ct, ("d", row.Key.DocumentId), ("v", row.Key.Version), ("a", row.Key.Attempt), ("prev", row.Key.Attempt == 1 ? null : (short)(row.Key.Attempt - 1)),
            ("p", row.PatientId), ("tv", row.TemplateVersionId), ("me", row.Author), ("b", row.BaseVersionId), ("bn", row.BaseVersionId is null ? null : row.Key.Version - 1),
            ("reason", row.CorrectionReason), ("cq", row.CorrectionRequestId), ("rev", row.Revision), ("on", row.EntryDate), ("rk", row.RoundKind), ("rn", row.RoundNumber));
        var keys = DraftKeys(row);
        await InsertAsync("documents.draft_field", $"{DraftKeyColumns}, {FieldColumns}", content.Fields.Select(f => FieldValues(f, keys)), ct);
        await InsertAsync("documents.draft_choice", $"{DraftKeyColumns}, field_no, kind, choice_no, selected", content.Choices.Select(c => ChoiceValues(c, keys)), ct);
        await InsertDraftSourcesAsync(row, content.Sources, row.Revision, ct);
    }

    private const string DraftKeyColumns = "tenant_id, document_id, version_number, attempt_number, patient_id, template_version_id";

    private static (string, object?)[] DraftKeys(DraftRow row) =>
        [("document_id", row.Key.DocumentId), ("version_number", row.Key.Version), ("attempt_number", row.Key.Attempt), ("patient_id", row.PatientId), ("template_version_id", row.TemplateVersionId)];

    /// <summary>
    /// 差し込みの行を足す。<see cref="SourceRow.InsertedAt"/> が既定値の行は今入れるもの（DB の時刻）、値のある行は前の版からの写し。
    /// </summary>
    public Task InsertDraftSourcesAsync(DraftRow row, IEnumerable<SourceRow> sources, int revision, CancellationToken ct) =>
        InsertAsync("documents.draft_source", $"{DraftKeyColumns}, {SourceColumns}, added_revision",
            sources.Select(s => SourceValues(s, [.. DraftKeys(row), ("added_revision", revision)])), ct);

    public async Task SaveDraftAsync(DraftRow row, IReadOnlyList<FieldRow> fields, IReadOnlyList<ChoiceRow> choices, IReadOnlyList<Guid> removed, IReadOnlyList<SourceRow> added, CancellationToken ct)
    {
        const string of = "x.document_id = @d AND x.version_number = @v AND x.attempt_number = @a";
        (string, object?)[] key = [("d", row.Key.DocumentId), ("v", row.Key.Version), ("a", row.Key.Attempt)];
        if (fields.Count > 0)
        {
            await db.ExecAsync($"""
                UPDATE documents.draft_field x SET text = n.text, value_text = n.value_text, value2_text = n.value2_text, value_date = n.value_date, checked = n.checked,
                    copied_from_version_id = n.copied_from_version_id, copied_from_field_no = n.copied_from_field_no
                FROM jsonb_populate_recordset(NULL::documents.draft_field, @rows::jsonb) n WHERE {of} AND x.field_no = n.field_no
                """, ct, [.. key, ("rows", Json(fields.Select(f => FieldValues(f, []))))]);
        }

        // 1つだけ選ぶ欄の一意の索引は行ごとに照らされるので、外す → 選ぶ、の順に書く（5.3）。差し込みも同じ。
        foreach (var selected in new[] { false, true })
        {
            var rows = choices.Where(c => c.Selected == selected).ToList();
            if (rows.Count > 0)
            {
                await db.ExecAsync($"""
                    UPDATE documents.draft_choice x SET selected = n.selected FROM jsonb_populate_recordset(NULL::documents.draft_choice, @rows::jsonb) n
                    WHERE {of} AND x.field_no = n.field_no AND x.choice_no = n.choice_no
                    """, ct, [.. key, ("rows", Json(rows.Select(c => ChoiceValues(c, []))))]);
            }
        }

        var next = row.Revision + 1;
        if (removed.Count > 0)
        {
            await db.ExecAsync($"UPDATE documents.draft_source x SET removed_revision = @rev WHERE {of} AND x.id = ANY(@ids)", ct, [.. key, ("rev", next), ("ids", removed.ToArray())]);
        }

        await InsertDraftSourcesAsync(row, added, next, ct);
        await db.ExecAsync($"""
            UPDATE documents.document_draft x SET revision = @rev, entry_date = @on::date, plan_round_kind = @rk::text, plan_round_number = @rn::smallint, correction_reason = @reason::text,
                last_saved_at = now()
            WHERE {of}
            """, ct, [.. key, ("rev", next), ("on", row.EntryDate), ("rk", row.RoundKind), ("rn", row.RoundNumber), ("reason", row.CorrectionReason)]);
    }

    /// <summary>確定：版の子の行 → 版の行 → 確かめた知らせ → 下書きの確定の印（6.5 の7）。確定の時刻は DB の now()（同じトランザクションで1つ）。</summary>
    public async Task InsertVersionAsync(DraftRow draft, VersionRow version, ContentRows content, byte[] sha256, IReadOnlyCollection<Notice> acknowledged, CancellationToken ct)
    {
        (string, object?)[] keys = [("version_id", version.Id), ("document_id", version.DocumentId), ("patient_id", version.PatientId), ("template_version_id", version.TemplateVersionId)];
        const string columns = "tenant_id, version_id, document_id, patient_id, template_version_id";
        await InsertAsync("documents.version_field", $"{columns}, {FieldColumns}", content.Fields.Select(f => FieldValues(f, keys)), ct);
        await InsertAsync("documents.version_choice", $"{columns}, field_no, kind, choice_no, selected", content.Choices.Select(c => ChoiceValues(c, keys)), ct);
        await InsertAsync("documents.version_source", $"{columns}, {SourceColumns}", content.LiveSources.Select(s => SourceValues(s, keys)), ct);
        await db.ExecAsync("""
            INSERT INTO documents.document_version (id, tenant_id, document_id, patient_id, version_number, template_version_id, draft_attempt_number, finalized_by, finalized_from_revision,
                finalize_request_id, correction_reason, entry_date, plan_round_kind, plan_round_number, patient_demographics_version, facility_profile_version_id, physician_name,
                content_schema, content_sha256)
            VALUES (@i, @t, @d, @p, @n, @tv, @a, @me, @rev, @q, @reason::text, @on::date, @rk::text, @rn::smallint, @demo, @fac::uuid, @name, @schema, @sha)
            """, ct, ("i", version.Id), ("d", version.DocumentId), ("p", version.PatientId), ("n", version.Number), ("tv", version.TemplateVersionId), ("a", version.DraftAttempt),
            ("me", version.FinalizedBy), ("rev", version.FromRevision), ("q", version.RequestId), ("reason", version.CorrectionReason), ("on", version.EntryDate), ("rk", version.RoundKind),
            ("rn", version.RoundNumber), ("demo", version.DemographicsVersion), ("fac", version.FacilityProfileVersionId), ("name", version.PhysicianName),
            ("schema", version.ContentSchema), ("sha", sha256));
        await InsertAcksAsync(version, acknowledged, version.RequestId, ct);
        await db.ExecAsync("UPDATE documents.document_draft SET finalized_version_id = @i WHERE document_id = @d AND version_number = @v AND attempt_number = @a", ct,
            ("i", version.Id), ("d", draft.Key.DocumentId), ("v", draft.Key.Version), ("a", draft.Key.Attempt));
    }

    public Task InsertAcksAsync(VersionRow version, IReadOnlyCollection<Notice> notices, Guid requestId, CancellationToken ct) =>
        InsertAsync("documents.document_notice_ack", "id, tenant_id, version_id, document_id, patient_id, field_no, kind, observed_id, acknowledged_by, request_id",
            notices.Select(n => Row(("id", Guid.CreateVersion7()), ("version_id", version.Id), ("document_id", version.DocumentId), ("patient_id", version.PatientId), ("field_no", n.FieldNo),
                ("kind", n.Kind), ("observed_id", n.ObservedId), ("acknowledged_by", Me), ("request_id", requestId))), ct);

    public Task InsertDiscardAsync(DraftKey key, string reason, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO documents.draft_discard (tenant_id, document_id, version_number, attempt_number, reason, discarded_by, request_id) VALUES (@t, @d, @v, @a, @r, @me, @q)
            """, ct, ("d", key.DocumentId), ("v", key.Version), ("a", key.Attempt), ("r", reason), ("me", Me), ("q", requestId));

    public Task InsertCancellationAsync(VersionRow version, string reason, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO documents.document_cancellation (tenant_id, document_id, cancelled_version_id, cancelled_version_number, reason, cancelled_by, request_id)
            VALUES (@t, @d, @i, @n, @r, @me, @q)
            """, ct, ("d", version.DocumentId), ("i", version.Id), ("n", version.Number), ("r", reason), ("me", Me), ("q", requestId));

    // ---- 冪等キー（6節の表）。同じ職員の requestId を、対象の文書に限らずに引く（別の文書で使っていれば中身が違う＝409） ----

    public Task<List<DraftKey>> CorrectionByRequestAsync(Guid requestId, CancellationToken ct) =>
        db.QueryAsync("SELECT document_id, version_number, attempt_number FROM documents.document_draft WHERE author = @me AND correction_request_id = @q",
            r => new DraftKey(r.GetGuid(0), r.GetInt32(1), r.GetInt16(2)), ct, ("me", Me), ("q", requestId));

    public Task<List<(Guid Document, Guid Version)>> VersionByRequestAsync(Guid requestId, CancellationToken ct) =>
        db.QueryAsync("SELECT document_id, id FROM documents.document_version WHERE finalized_by = @me AND finalize_request_id = @q",
            r => (r.GetGuid(0), r.GetGuid(1)), ct, ("me", Me), ("q", requestId));

    public Task<List<DiscardRow>> DiscardByRequestAsync(Guid requestId, CancellationToken ct) =>
        db.QueryAsync("SELECT document_id, version_number, attempt_number, reason, discarded_by, discarded_at, request_id FROM documents.draft_discard WHERE discarded_by = @me AND request_id = @q",
            r => new DiscardRow(new DraftKey(r.GetGuid(0), r.GetInt32(1), r.GetInt16(2)), r.GetString(3), r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5), r.GetGuid(6)), ct,
            ("me", Me), ("q", requestId));

    public Task<List<CancellationRow>> CancellationByRequestAsync(Guid requestId, CancellationToken ct) =>
        db.QueryAsync("SELECT document_id, cancelled_version_id, reason, cancelled_by, cancelled_at, request_id FROM documents.document_cancellation WHERE cancelled_by = @me AND request_id = @q",
            r => new CancellationRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetGuid(3), r.GetFieldValue<DateTimeOffset>(4), r.GetGuid(5)), ct, ("me", Me), ("q", requestId));

    public Task<List<AckRow>> AcksByRequestAsync(Guid requestId, CancellationToken ct) =>
        db.QueryAsync("SELECT version_id, field_no, kind, observed_id, acknowledged_by, acknowledged_at, request_id FROM documents.document_notice_ack WHERE acknowledged_by = @me AND request_id = @q",
            r => new AckRow(r.GetGuid(0), r.GetInt16(1), r.GetString(2), r.GetGuid(3), r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5), r.GetGuid(6)), ct, ("me", Me), ("q", requestId));

    // ---- 行の集まり ----

    private static Dictionary<string, object?> Row(params (string Column, object? Value)[] values) => values.ToDictionary(v => v.Column, v => v.Value, StringComparer.Ordinal);

    private static Dictionary<string, object?> FieldValues(FieldRow f, (string, object?)[] keys) => Row([.. keys, ("field_no", f.No), ("kind", f.Kind), ("text", f.Text), ("value_text", f.Value),
        ("value2_text", f.Value2), ("value_date", f.ValueDate), ("checked", f.Checked), ("copied_from_version_id", f.CopiedVersionId), ("copied_from_field_no", f.CopiedFieldNo)]);

    private static Dictionary<string, object?> ChoiceValues(ChoiceRow c, (string, object?)[] keys) =>
        Row([.. keys, ("field_no", c.FieldNo), ("kind", c.Kind), ("choice_no", c.ChoiceNo), ("selected", c.Selected)]);

    private static Dictionary<string, object?> SourceValues(SourceRow s, (string, object?)[] keys)
    {
        var c = s.Copy;
        return Row([.. keys, ("id", s.Id), ("field_no", s.FieldNo), ("field_kind", s.FieldKind), ("position", s.Position), ("source_kind", c.Ref.Kind), ("source_id", c.Ref.Id),
            ("source2_id", c.Ref.Id2), ("preinterview_version_id", c.PreinterviewVersionId), ("lab_report_id", c.LabReportId), ("lab_link_id", c.LabLinkId),
            ("lab_result_version", c.LabResultVersion), ("lab_source_id", c.LabSourceId), ("item_code", c.ItemCode), ("item_name", c.ItemName), ("value_text", c.Value),
            ("value2_text", c.Value2), ("unit", c.Unit), ("measured_at", c.MeasuredAt), ("recorded_by", c.RecordedBy), ("collected_on", c.CollectedOn),
            ("source_version_number", c.SourceVersionNumber), ("source_finalized_at", c.SourceFinalizedAt), ("text", c.Text), ("text_schema", c.TextSchema),
            ("inserted_at", s.InsertedAt == default ? null : s.InsertedAt), ("inserted_by", s.InsertedBy)]);
    }

    private static string Json(IEnumerable<Dictionary<string, object?>> rows) => JsonSerializer.Serialize(rows);

    /// <summary><paramref name="table"/>・<paramref name="columns"/> は、このファイルの定数だけ（値は JSON の引数で渡す）。</summary>
    private async Task InsertAsync(string table, string columns, IEnumerable<Dictionary<string, object?>> rows, CancellationToken ct)
    {
        var list = rows.ToList();
        if (list.Count == 0)
        {
            return;
        }

        var selected = columns.Replace("tenant_id", "@t", StringComparison.Ordinal).Replace("inserted_at", "coalesce(inserted_at, now())", StringComparison.Ordinal);
        await db.ExecAsync($"INSERT INTO {table} ({columns}) SELECT {selected} FROM jsonb_populate_recordset(NULL::{table}, @rows::jsonb)", ct, ("rows", Json(list)));
    }
}
