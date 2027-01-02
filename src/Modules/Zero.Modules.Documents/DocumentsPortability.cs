using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Orders;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Documents;

/// <summary>書き出し・取り込みの登録（docs/specs/documents.md 11節、tenant-export.md 31節）。Records・Orders の登録の後に呼ぶ。</summary>
public static class DocumentsPortability
{
    public static IServiceCollection AddDocumentsPortability(this IServiceCollection services)
    {
        services.AddScoped<ITenantPortableSection, DocumentsPortableSection>();
        return services;
    }
}

/// <summary>書き出しの1つの表。列の型の1文字は u＝uuid、t＝文字、i＝整数、s＝小さい整数（smallint）、b＝真偽、d＝日付、z＝時刻、x＝バイト列、j＝JSON（書き出しでは文字）。後ろの ? は NULL になれる列。</summary>
internal sealed record PortableTable(string Name, string Key, params (string Column, string Type)[] Columns)
{
    private PortableItemType? _itemType;

    public string Table => "documents." + Name;

    /// <summary>この表が入った、書き出しの形の版。それより前の版の書き出しは、0件として読む。</summary>
    public int Since { get; init; } = 34;

    public PortableItemType ItemType => _itemType ??= new("documents." + Name, $"documents/{Name}.ndjson", Columns.Select(c => Camel(c.Column)).ToList(), SinceFormatVersion: Since);

    /// <summary>主キーと <see cref="Key"/> のほかの、DB の一意（要求の番号など）。</summary>
    public IReadOnlyList<string[]> AlsoUnique { get; init; } = [];

    /// <summary>同じ値の行が2つあってはならない列の組（DB の主キー・一意と同じ）。</summary>
    public IEnumerable<string[]> UniqueKeys => (Key == "id" || Columns.All(c => c.Column != "id") ? [Key.Split(", ")] : new[] { ["id"], Key.Split(", ") }).Concat(AlsoUnique);

    /// <summary>書き出しの SELECT の列。</summary>
    public string SelectList => string.Join(", ", Columns.Select(c => c.Type[0] == 'j' ? $"{c.Column}::text AS {c.Column}" : c.Column));

    /// <summary>
    /// 文書の入口の文字の決まりを当てない列か（11節の X8）。ほかの所の値の写し：元の入口（処方の補足・測定の項目の名前・職員の氏名など）は、文書の入口が拒む文字も受け付ける。同じ検査をかけると正しい書き出しを
    /// 戻せなくなるので、出所との一致（X2）と、欄の値の決まり（<c>documents.manual_value</c>）と、要約値（X5）で守る。
    /// 設定を変えた理由も同じ：入口（職員の設定の共通の口）は長さだけを見るので、タブや CRLF の入った理由が正しい操作で残る（PR #1226 のコード M1）。
    /// </summary>
    public bool TakesAnyText(string column) => column switch
    {
        "reason" => Name is "setting_change",
        "physician_name" => true,
        "value_text" or "value2_text" => true,
        "item_code" or "item_name" or "unit" or "text" => Name is "draft_source" or "version_source",
        _ => false,
    };

    public string ColumnList => string.Join(", ", Columns.Select(c => c.Column));

    public static string Camel(string column) => string.Concat(column.Split('_').Select((p, i) => i == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));
}

/// <summary>取り込みの1行（型に読んだ値。キーは列の名前）。</summary>
internal sealed record PortedRow(PortableRow Source, IReadOnlyDictionary<string, object?> Values)
{
    public Guid Id(string column) => (Guid)Values[column]!;

    public Guid? OptId(string column) => (Guid?)Values[column];

    public string Text(string column) => (string)Values[column]!;

    public string? OptText(string column) => (string?)Values[column];

    public int Int(string column) => (int)Values[column]!;

    public int? OptInt(string column) => (int?)Values[column];

    public bool Bool(string column) => (bool)Values[column]!;

    public DateOnly? OptDate(string column) => (DateOnly?)Values[column];

    public DateTimeOffset At(string column) => (DateTimeOffset)Values[column]!;

    public DateTimeOffset? OptAt(string column) => (DateTimeOffset?)Values[column];

    public DraftKey DraftKey => new(Id("document_id"), Int("version_number"), (short)Int("attempt_number"));

    /// <summary>時計のずれの幅で照らす行の出どころ（拒むときの項目と規則は <see cref="Require"/> と同じ）。</summary>
    public PortableRowSource SourceOf(string column, string rule) => Source.Source(PortableTable.Camel(column), rule);

    /// <summary>反していれば、この行の項目と規則で拒む（値は出さない）。</summary>
    public void Require(bool ok, string column, string rule)
    {
        if (!ok)
        {
            throw Source.Violation(PortableTable.Camel(column), rule);
        }
    }
}

/// <summary>
/// 文書の部分（documents.md 11節）。すべての表を全部の列で書き出し、取り込みでは X1〜X8 を確かめてから、封のトリガーを外さずに入る順で入れる。
/// 出所は、先に取り込んだ Records・Orders の行を、公開の読みの口で文書の患者の値として引く。見つからない ID と別の医療機関の ID は、同じ規則で拒む。
/// </summary>
internal sealed class DocumentsPortableSection(
    IUnitOfWork unitOfWork, ITenantContext tenantContext, IPortableStaffCheck staffCheck, IPortablePatientCheck patientCheck, IPortableEncounterCheck encounterCheck,
    IPortableFacilityProfileCheck facilityCheck, IQuotablePreinterviewValues preinterviews, IMeasurementItemCatalog measurementItems, IPortableLabValueCheck labs, ILabItemCatalog labItems,
    IQuotableOrders orders) : ITenantPortableSection
{
    private static readonly (string, string)[] ContentColumns =
    [
        ("field_no", "s"), ("kind", "t"), ("text", "t?"), ("value_text", "t?"), ("value2_text", "t?"), ("value_date", "d?"), ("checked", "b?"), ("copied_from_version_id", "u?"),
        ("copied_from_field_no", "s?"),
    ];

    private static readonly (string, string)[] SourceColumns =
    [
        ("field_no", "s"), ("field_kind", "t"), ("position", "s"), ("source_kind", "t"), ("source_id", "u"), ("source2_id", "u?"), ("preinterview_version_id", "u?"), ("lab_report_id", "u?"),
        ("lab_link_id", "u?"), ("lab_result_version", "i?"), ("lab_source_id", "u?"), ("item_code", "t?"), ("item_name", "t?"), ("value_text", "t?"), ("value2_text", "t?"), ("unit", "t?"),
        ("measured_at", "z?"), ("recorded_by", "u?"), ("collected_on", "d?"), ("source_version_number", "i?"), ("source_finalized_at", "z?"), ("text", "t?"), ("text_schema", "i?"),
        ("inserted_at", "z"), ("inserted_by", "u"),
    ];

    private static readonly (string, string)[] DraftColumns =
        [("document_id", "u"), ("version_number", "i"), ("attempt_number", "s"), ("patient_id", "u"), ("template_version_id", "u")];

    private static readonly (string, string)[] VersionColumns = [("version_id", "u"), ("document_id", "u"), ("patient_id", "u"), ("template_version_id", "u")];

    private static readonly PortableTable Template = new("template", "id", ("id", "u"), ("kind", "t"), ("name", "t"), ("active", "b"), ("display_order", "i"), ("revision", "i"),
        ("created_at", "z"), ("created_by", "u"), ("updated_at", "z"), ("updated_by", "u"));

    private static readonly PortableTable TemplateVersion = new("template_version", "template_id, version_number", ("id", "u"), ("template_id", "u"), ("version_number", "i"),
        ("previous_version_number", "i?"), ("title", "t"), ("identity_field_no", "s"), ("identity_kind", "t"), ("created_at", "z"), ("created_by", "u"), ("request_id", "u"));

    private static readonly PortableTable TemplateField = new("template_field", "version_id, field_no", ("version_id", "u"), ("field_no", "s"), ("field_key", "t"), ("kind", "t"), ("label", "t"),
        ("role", "t?"), ("required", "b"), ("unit_text", "t?"), ("value_origin", "t?"), ("measurement_item_id", "u?"));

    private static readonly PortableTable TemplateChoice = new("template_choice", "version_id, field_no, choice_no", ("version_id", "u"), ("field_no", "s"), ("kind", "t"), ("choice_no", "s"),
        ("choice_key", "t"), ("label", "t"));

    private static readonly PortableTable TemplateLab = new("template_field_lab_item", "version_id, field_no, source_id, item_code", ("version_id", "u"), ("field_no", "s"), ("kind", "t"),
        ("source_id", "u"), ("item_code", "t"));

    private static readonly PortableTable Document = new("document", "id", ("id", "u"), ("patient_id", "u"), ("encounter_id", "u"), ("kind", "t"), ("template_id", "u"), ("created_at", "z"),
        ("created_by", "u"), ("request_id", "u"));

    private static readonly PortableTable Draft = new("document_draft", "document_id, version_number, attempt_number", [.. DraftColumns, ("previous_attempt_number", "s?"), ("author", "u"),
        ("base_version_id", "u?"), ("base_version_number", "i?"), ("correction_reason", "t?"), ("correction_request_id", "u?"), ("revision", "i"), ("entry_date", "d?"), ("plan_round_kind", "t?"),
        ("plan_round_number", "s?"), ("created_at", "z"), ("last_saved_at", "z"), ("finalized_version_id", "u?")]);

    private static readonly PortableTable DraftField = new("draft_field", "document_id, version_number, attempt_number, field_no", [.. DraftColumns, .. ContentColumns]);

    private static readonly PortableTable DraftChoice = new("draft_choice", "document_id, version_number, attempt_number, field_no, choice_no", [.. DraftColumns, ("field_no", "s"), ("kind", "t"),
        ("choice_no", "s"), ("selected", "b")]);

    private static readonly PortableTable DraftSource = new("draft_source", "document_id, version_number, attempt_number, field_no, position", [("id", "u"), .. DraftColumns, .. SourceColumns,
        ("added_revision", "i"), ("removed_revision", "i?")]);

    private static readonly PortableTable Version = new("document_version", "document_id, version_number", ("id", "u"), ("document_id", "u"), ("patient_id", "u"), ("version_number", "i"),
        ("template_version_id", "u"), ("draft_attempt_number", "s"), ("finalized_by", "u"), ("finalized_at", "z"), ("finalized_from_revision", "i"), ("finalize_request_id", "u"),
        ("correction_reason", "t?"), ("entry_date", "d?"), ("plan_round_kind", "t?"), ("plan_round_number", "s?"), ("patient_demographics_version", "i"), ("facility_profile_version_id", "u?"),
        ("physician_name", "t"), ("content_schema", "i"), ("content_sha256", "x"));

    private static readonly PortableTable VersionField = new("version_field", "version_id, field_no", [.. VersionColumns, .. ContentColumns]);

    private static readonly PortableTable VersionChoice = new("version_choice", "version_id, field_no, choice_no", [.. VersionColumns, ("field_no", "s"), ("kind", "t"), ("choice_no", "s"),
        ("selected", "b")]);

    private static readonly PortableTable VersionSource = new("version_source", "version_id, field_no, position", [("id", "u"), .. VersionColumns, .. SourceColumns]);

    private static readonly PortableTable Discard = new("draft_discard", "document_id, version_number, attempt_number", ("document_id", "u"), ("version_number", "i"), ("attempt_number", "s"),
        ("reason", "t"), ("discarded_by", "u"), ("discarded_at", "z"), ("request_id", "u"));

    private static readonly PortableTable Cancellation = new("document_cancellation", "document_id", ("document_id", "u"), ("cancelled_version_id", "u"), ("cancelled_version_number", "i"),
        ("reason", "t"), ("cancelled_by", "u"), ("cancelled_at", "z"), ("request_id", "u"));

    private static readonly PortableTable Ack = new("document_notice_ack", "version_id, field_no, kind, observed_id", ("id", "u"), ("version_id", "u"), ("document_id", "u"), ("patient_id", "u"),
        ("field_no", "s"), ("kind", "t"), ("observed_id", "u"), ("acknowledged_by", "u"), ("acknowledged_at", "z"), ("request_id", "u"));

    /// <summary>印刷・交付・渡し方・設定（#550 の C）を足した形の版。</summary>
    internal const int PrintsSince = 35;

    private static readonly PortableTable Method = new("handover_method", "code", ("id", "u"), ("code", "t"), ("label", "t"), ("active", "b"), ("display_order", "i"), ("request_id", "u"),
        ("created_at", "z"), ("created_by", "u"), ("updated_at", "z"), ("updated_by", "u")) { Since = PrintsSince, AlsoUnique = [["created_by", "request_id"]] };

    private static readonly PortableTable Print = new("document_print", "document_id, print_number", ("id", "u"), ("version_id", "u"), ("document_id", "u"), ("patient_id", "u"),
        ("print_number", "i"), ("print_kind", "t"), ("purpose", "t?"), ("layout_version", "i"), ("page_count", "i"), ("composed_sha256", "x"), ("printed_at", "z"), ("printed_by", "u"),
        ("request_id", "u"), ("acknowledged_demographics_version", "i?"), ("unlinked_sources_acknowledged", "b")) { Since = PrintsSince, AlsoUnique = [["printed_by", "request_id"]] };

    private static readonly PortableTable Handover = new("document_handover", "id", ("id", "u"), ("version_id", "u"), ("document_id", "u"), ("patient_id", "u"), ("encounter_id", "u?"),
        ("method_id", "u"), ("handed_at", "z"), ("handed_by", "u"), ("request_id", "u"), ("acknowledged_demographics_version", "i?"), ("not_printed_acknowledged", "b"))
        { Since = PrintsSince, AlsoUnique = [["handed_by", "request_id"]] };

    /// <summary>今の設定（documents.setting）は、変更の記録から作り直すので書き出さない。</summary>
    private static readonly PortableTable SettingChange = new("setting_change", "key, revision", ("id", "u"), ("key", "t"), ("revision", "i"), ("old_value", "j?"), ("value", "j?"), ("reason", "t"),
        ("changed_by", "u"), ("changed_at", "z")) { Since = PrintsSince };

    internal static readonly IReadOnlyList<PortableTable> Tables =
    [
        Template, TemplateVersion, TemplateField, TemplateChoice, TemplateLab, Document, Draft, DraftField, DraftChoice, DraftSource, Version, VersionField, VersionChoice, VersionSource,
        Discard, Cancellation, Ack, Method, Print, Handover, SettingChange,
    ];

    /// <summary>改行を許す文字の列（文・理由・処方の写しの文）。ほかの文字の列は1行だけ。</summary>
    private static readonly HashSet<string> Multiline = new(StringComparer.Ordinal) { "text", "reason", "correction_reason" };

    public string Section => "documents";

    public IReadOnlyList<PortableItemType> ItemTypes { get; } = Tables.Select(t => t.ItemType).ToList();

    public async Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        foreach (var t in Tables)
        {
            await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, t.ItemType, $"SELECT {t.SelectList} FROM {t.Table} WHERE tenant_id = @tenant ORDER BY {t.Key}", cancellationToken);
        }
    }

    /// <summary>行の形（型・文字の検査）だけを、DB に触れずに確かめる。</summary>
    public Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        foreach (var t in Tables)
        {
            Read(reader, t);
        }

        return Task.CompletedTask;
    }

    private static List<PortedRow> Read(IPortableReader reader, PortableTable table)
    {
        var rows = reader.Rows(table.ItemType).Select(row => ReadRow(row, table)).ToList();

        // 行の重なりは、DB の一意に当たる前に、規則の符号で拒む（値や ID を例外の文に出さない）。
        foreach (var key in table.UniqueKeys)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                row.Require(seen.Add(string.Join('\n', key.Select(c => Convert.ToString(row.Values[c], CultureInfo.InvariantCulture)))), key[^1], "value.duplicate");
            }
        }

        return rows;
    }

    private static PortedRow ReadRow(PortableRow row, PortableTable table)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (column, type) in table.Columns)
        {
            var field = PortableTable.Camel(column);
            values[column] = type.EndsWith('?') && row.IsNull(field) ? null : (object)(type[0] switch
            {
                'u' => row.Uuid(field),
                't' => row.Text(field),
                'i' => row.Number32(field),
                's' => (int)row.Number16(field), // 桁が落ちて別の番号に一致しないよう、列の型の範囲で読む
                'b' => row.Bool(field),
                'd' => row.Date(field),
                'z' => new DateTimeOffset(row.Timestamp(field), TimeSpan.Zero),
                'j' => ReadJson(row, field),
                _ => row.Hex(field),
            });
            if (values[column] is string text && !(table.TakesAnyText(column) ? DocumentText.IsStorable(text) : DocumentText.IsAllowed(text, Multiline.Contains(column))))
            {
                throw row.Violation(field, "documents.text_characters"); // X8
            }
        }

        return new PortedRow(row, values);
    }

    private static JsonElement ReadJson(PortableRow row, string field)
    {
        try
        {
            using var document = JsonDocument.Parse(row.Text(field));
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw row.Violation(field, SettingInvalid);
        }
    }

    // ---- 取り込み ----

    public async Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var ct = cancellationToken;
        var templates = await ImportTemplatesAsync(reader, ct);

        var documents = Read(reader, Document);
        var byId = documents.ToDictionary(d => d.Id("id"));
        var encounters = await encounterCheck.GetAsync(documents.Select(d => new EncounterId(d.Id("encounter_id"))).ToHashSet(), ct);
        foreach (var d in documents)
        {
            // X1。受付が見つからないことと、別の患者の受付であることは、同じ規則で拒む。
            d.Require(encounters.TryGetValue(new EncounterId(d.Id("encounter_id")), out var visit) && visit.Patient.Value == d.Id("patient_id"), "encounter_id", "documents.encounter_patient");
            d.Require(templates.Kinds.TryGetValue(d.Id("template_id"), out var kind) && kind == d.Text("kind"), "template_id", "documents.template_kind");
        }

        PortedRow Owner(PortedRow r)
        {
            r.Require(byId.ContainsKey(r.Id("document_id")), "document_id", "documents.document_missing");
            return byId[r.Id("document_id")];
        }

        void SamePatient(PortedRow r) => r.Require(Owner(r).Id("patient_id") == r.Id("patient_id"), "patient_id", "documents.document_patient"); // X1

        // ---- 下書き ----
        var drafts = Read(reader, Draft).ToDictionary(d => d.DraftKey);
        var versions = Read(reader, Version);
        var versionById = versions.ToDictionary(v => v.Id("id"));
        foreach (var d in drafts.Values)
        {
            SamePatient(d);
            d.Require(templates.Versions.TryGetValue(d.Id("template_version_id"), out var t) && t.TemplateId == Owner(d).Id("template_id"), "template_version_id", "documents.template_version");
            d.Require(d.OptId("base_version_id") is not { } b || (versionById.TryGetValue(b, out var from) && from.Id("document_id") == d.Id("document_id")
                && from.Int("version_number") == d.Int("version_number") - 1 && from.Id("template_version_id") == d.Id("template_version_id")), "base_version_id", "documents.base_version");
            d.Require(d.OptId("finalized_version_id") is not { } f || (versionById.TryGetValue(f, out var done) && done.Id("document_id") == d.Id("document_id")
                && done.Int("version_number") == d.Int("version_number") && done.Int("draft_attempt_number") == d.Int("attempt_number")), "finalized_version_id", "documents.finalized_version");
        }

        var draftFields = Read(reader, DraftField).ToLookup(r => r.DraftKey);
        var draftChoices = Read(reader, DraftChoice).ToLookup(r => r.DraftKey);
        var draftSources = Read(reader, DraftSource).ToLookup(r => r.DraftKey);
        foreach (var r in draftFields.Concat<IEnumerable<PortedRow>>(draftChoices).Concat(draftSources).SelectMany(g => g))
        {
            SamePatient(r);
            r.Require(drafts.TryGetValue(r.DraftKey, out var d) && d.Id("template_version_id") == r.Id("template_version_id"), "document_id", "documents.draft_missing");
        }

        // ---- 版 ----
        var versionFields = Read(reader, VersionField).ToLookup(r => r.Id("version_id"));
        var versionChoices = Read(reader, VersionChoice).ToLookup(r => r.Id("version_id"));
        var versionSources = Read(reader, VersionSource).ToLookup(r => r.Id("version_id"));
        foreach (var r in versionFields.Concat<IEnumerable<PortedRow>>(versionChoices).Concat(versionSources).SelectMany(g => g))
        {
            SamePatient(r);
            r.Require(versionById.TryGetValue(r.Id("version_id"), out var v) && v.Id("document_id") == r.Id("document_id") && v.Id("template_version_id") == r.Id("template_version_id"),
                "version_id", "documents.version_missing");
        }

        var contents = new Dictionary<Guid, ContentRows>();
        foreach (var v in versions)
        {
            SamePatient(v);
            var key = new DraftKey(v.Id("document_id"), v.Int("version_number"), (short)v.Int("draft_attempt_number"));
            v.Require(drafts.TryGetValue(key, out var d) && d.OptId("finalized_version_id") == v.Id("id") && d.Id("template_version_id") == v.Id("template_version_id"),
                "draft_attempt_number", "documents.version_draft");
            v.Require(v.Int("finalized_from_revision") == d!.Int("revision") && v.Id("finalized_by") == d.Id("author") && v.OptText("correction_reason") == d.OptText("correction_reason")
                && v.OptDate("entry_date") == d.OptDate("entry_date") && v.OptText("plan_round_kind") == d.OptText("plan_round_kind")
                && v.OptInt("plan_round_number") == d.OptInt("plan_round_number"), "finalized_from_revision", "documents.version_content");
            var content = ContentOf(versionFields[v.Id("id")], versionChoices[v.Id("id")], versionSources[v.Id("id")]);
            contents[v.Id("id")] = content;
            var drafted = ContentOf(draftFields[key], draftChoices[key], draftSources[key]);

            // X5。版の中身と、確定した下書きの中身（外していない差し込み）が同じ。要約値が、作り直した値と同じ。
            v.Require(content.Fields.SequenceEqual(drafted.Fields) && content.Choices.SequenceEqual(drafted.Choices)
                && content.LiveSources.Select(s => s with { Id = Guid.Empty }).SequenceEqual(drafted.LiveSources.Select(s => s with { Id = Guid.Empty })), "id", "documents.version_content");
            v.Require(DocumentContent.IsKnownSchema(v.Int("content_schema")), "content_schema", "documents.content_schema_unknown");
            v.Require(DocumentContent.Hash(VersionRowOf(v), content).AsSpan().SequenceEqual((byte[])v.Values["content_sha256"]!), "content_sha256", "documents.content_sha256");
        }

        foreach (var g in versions.GroupBy(v => v.Id("document_id")))
        {
            var numbers = g.Select(v => v.Int("version_number")).Order().ToList();
            g.First().Require(numbers.SequenceEqual(Enumerable.Range(1, numbers.Count)), "version_number", "documents.version_sequence");
        }

        // ---- 欄と様式の対応、差し込みと出所 ----
        foreach (var (key, d) in drafts)
        {
            CheckContent(d, templates.Versions[d.Id("template_version_id")], draftFields[key], draftChoices[key], draftSources[key]);
        }

        foreach (var v in versions)
        {
            CheckContent(v, templates.Versions[v.Id("template_version_id")], versionFields[v.Id("id")], versionChoices[v.Id("id")], versionSources[v.Id("id")]);
        }

        await CheckSourcesAsync(draftSources.Concat<IEnumerable<PortedRow>>(versionSources).SelectMany(g => g).ToList(), templates.Versions, ct);
        CheckCopies(draftFields.Concat<IEnumerable<PortedRow>>(versionFields).SelectMany(g => g), versionById, byId, templates.Versions, contents);

        // ---- 破棄・取消・確かめ ----
        var discards = Read(reader, Discard).ToDictionary(r => r.DraftKey);
        foreach (var r in discards.Values)
        {
            r.Require(drafts.TryGetValue(r.DraftKey, out var d) && d.OptId("finalized_version_id") is null, "document_id", "documents.draft_missing");
        }

        var cancellations = Read(reader, Cancellation);
        foreach (var r in cancellations)
        {
            r.Require(versionById.TryGetValue(r.Id("cancelled_version_id"), out var v) && v.Id("document_id") == r.Id("document_id")
                && v.Int("version_number") == r.Int("cancelled_version_number") && versions.Where(o => o.Id("document_id") == r.Id("document_id")).Max(o => o.Int("version_number")) == v.Int("version_number"),
                "cancelled_version_id", "documents.cancelled_version");
            r.Require(drafts.Values.All(d => d.Id("document_id") != r.Id("document_id") || d.OptId("finalized_version_id") is not null || discards.ContainsKey(d.DraftKey)),
                "document_id", "documents.cancelled_with_draft");
        }

        var acks = Read(reader, Ack);
        await CheckAcksAsync(acks, versionById, byId, contents, ct);
        await CheckPeopleAsync(documents, drafts.Values, versions, discards.Values, cancellations, acks,
            draftSources.Concat<IEnumerable<PortedRow>>(versionSources).SelectMany(g => g), ct);
        await CheckVersionReferencesAsync(versions, ct);
        var methods = await ReadMethodsAsync(reader, ct);
        var prints = Read(reader, Print);
        var handovers = Read(reader, Handover);
        foreach (var r in prints.Concat(handovers))
        {
            SamePatient(r);
            r.Require(versionById.TryGetValue(r.Id("version_id"), out var v) && v.Id("document_id") == r.Id("document_id"), "version_id", "documents.version_missing");
        }

        await CheckOutputsAsync(prints, handovers, versionById, methods.Select(m => m.Id("id")).ToHashSet(), ct);
        var settings = await ReadSettingChangesAsync(reader, ct);

        // ---- 入れる（封のトリガーを外さずに入る順。11節） ----
        await InsertAsync(Document, documents, ct);
        foreach (var d in drafts.Values.OrderBy(d => d.Id("document_id")).ThenBy(d => d.Int("version_number")).ThenBy(d => d.Int("attempt_number")))
        {
            var key = d.DraftKey;
            var open = d with { Values = d.Values.ToDictionary(p => p.Key, p => p.Key == "finalized_version_id" ? null : p.Value) };
            await InsertAsync(Draft, [open], ct);
            await InsertAsync(DraftField, draftFields[key], ct);
            await InsertAsync(DraftChoice, draftChoices[key], ct);
            await InsertAsync(DraftSource, draftSources[key], ct);
            if (discards.TryGetValue(key, out var discard))
            {
                await InsertAsync(Discard, [discard], ct);
            }

            if (d.OptId("finalized_version_id") is not { } version)
            {
                continue;
            }

            await InsertAsync(VersionField, versionFields[version], ct);
            await InsertAsync(VersionChoice, versionChoices[version], ct);
            await InsertAsync(VersionSource, versionSources[version], ct);
            await InsertAsync(Version, [versionById[version]], ct);
            await InsertAsync(Ack, acks.Where(a => a.Id("version_id") == version), ct);
            await PortableSql.ExecuteAsync(unitOfWork, tenantContext, """
                UPDATE documents.document_draft SET finalized_version_id = @v WHERE document_id = @d AND version_number = @n AND attempt_number = @a
                """, ct, ("v", version), ("d", key.DocumentId), ("n", key.Version), ("a", key.Attempt));
        }

        await InsertAsync(Method, methods, ct);
        await InsertAsync(Print, prints, ct);
        await InsertAsync(Handover, handovers, ct);
        await InsertAsync(Cancellation, cancellations, ct);
        await InsertAsync(SettingChange, settings, ct);
        await PortableSql.ExecuteAsync(unitOfWork, tenantContext, """
            INSERT INTO documents.setting (tenant_id, key, value, revision, updated_at, updated_by)
            SELECT DISTINCT ON (key) tenant_id, key, value, revision, changed_at, changed_by FROM documents.setting_change WHERE tenant_id = @tenant ORDER BY key, revision DESC
            """, ct);
    }

    // ---- 印刷・交付・渡し方・設定（11節の X1・X4・X6・X8。#550 の C） ----

    private const string SettingInvalid = "documents.setting_invalid";

    /// <summary>渡し方。標準の行がないことは拒まない（最初の読みで入るので、まだ読んでいない医療機関にはない）。</summary>
    private async Task<List<PortedRow>> ReadMethodsAsync(IPortableReader reader, CancellationToken ct)
    {
        var methods = Read(reader, Method);
        foreach (var m in methods)
        {
            m.Require(DocumentText.IsKey(m.Text("code")), "code", "documents.handover_method");
            m.Require(DocumentText.IsName(m.Text("label")), "label", "documents.handover_method");
            m.Require(m.Int("display_order") is >= 0 and <= 9999, "display_order", "documents.handover_method");
            m.Require(m.Text("code") != HandoverMethods.InPerson || m.Bool("active"), "active", "documents.handover_method_required");
        }

        await RequireStaffAsync(methods.Select(m => (m, "created_by", "created_at")).Concat(methods.Select(m => (m, "updated_by", "updated_at"))), physician: false, ct);
        return methods;
    }

    /// <summary>
    /// 印刷・交付の行。正しい操作の後にできるもの（古い版・取消した文書・出所の変わった版・使わない渡し方・取消した受付・後で職種の変わった職員）は拒まない。時刻の前後は比べない。
    /// <c>composed_sha256</c> は照らさない（組み立てのコードは版で変わる）。
    /// </summary>
    private async Task CheckOutputsAsync(List<PortedRow> prints, List<PortedRow> handovers, Dictionary<Guid, PortedRow> versions, HashSet<Guid> methods, CancellationToken ct)
    {
        const string printRule = "documents.print";
        foreach (var p in prints)
        {
            var isCopy = p.Text("print_kind") == PrintKinds.Copy;
            p.Require(isCopy || p.Text("print_kind") == PrintKinds.Handout, "print_kind", printRule);
            p.Require(isCopy ? OutputPurpose.TryParse(p.OptText("purpose"), out _) : p.OptText("purpose") is null, "purpose", printRule);
            p.Require(!isCopy || p.OptInt("acknowledged_demographics_version") is null, "acknowledged_demographics_version", printRule);
            p.Require(isCopy || !p.Bool("unlinked_sources_acknowledged"), "unlinked_sources_acknowledged", printRule);
            p.Require(p.Int("print_number") >= 1, "print_number", printRule);
            p.Require(p.Int("layout_version") >= 1, "layout_version", printRule);
            p.Require(p.Int("page_count") >= 1, "page_count", printRule);
            p.Require(((byte[])p.Values["composed_sha256"]!).Length == 32, "composed_sha256", printRule);
        }

        var handouts = prints.Where(p => p.Text("print_kind") == PrintKinds.Handout).Select(p => p.Id("version_id")).ToHashSet();
        var encounters = await encounterCheck.GetAsync(handovers.Select(h => h.OptId("encounter_id")).OfType<Guid>().Select(e => new EncounterId(e)).ToHashSet(), ct);
        foreach (var h in handovers)
        {
            h.Require(h.OptId("encounter_id") is not { } e || (encounters.TryGetValue(new EncounterId(e), out var visit) && visit.Patient.Value == h.Id("patient_id")),
                "encounter_id", "documents.encounter_patient"); // X1
            h.Require(methods.Contains(h.Id("method_id")), "method_id", "documents.handover_method_missing");
            h.Require(h.Bool("not_printed_acknowledged") || handouts.Contains(h.Id("version_id")), "not_printed_acknowledged", "documents.handover_not_printed"); // X8
        }

        // X1・X8：確かめた基本情報の版は、この患者の版で、氏名が確定の時点と違い、生年月日が同じ。
        var acknowledged = prints.Concat(handovers).Where(r => r.OptInt("acknowledged_demographics_version") is not null).ToList();
        var identities = await patientCheck.GetMatchIdentitiesAsync(acknowledged.SelectMany(r => new[]
        {
            (new PatientId(r.Id("patient_id")), r.Int("acknowledged_demographics_version")), (new PatientId(r.Id("patient_id")), versions[r.Id("version_id")].Int("patient_demographics_version")),
        }).Distinct().ToList(), ct);
        foreach (var r in acknowledged)
        {
            var patient = new PatientId(r.Id("patient_id"));
            var then = identities[(patient, versions[r.Id("version_id")].Int("patient_demographics_version"))];
            r.Require(identities.TryGetValue((patient, r.Int("acknowledged_demographics_version")), out var seen) && seen.Name != then.Name && seen.BirthDate == then.BirthDate,
                "acknowledged_demographics_version", "documents.acknowledged_demographics");
        }

        // X6：刷った・渡した時点で document.print を持つ職種（今の職種で照らすと、後で職種の変わった職員の行があるだけで、正しい書き出しを拒む）。
        await RequireStaffAsync(prints.Select(p => (p, "printed_by", "printed_at")).Concat(handovers.Select(h => (h, "handed_by", "handed_at"))), Operation.DocumentPrint, "documents.staff_cannot_print", ct);
    }

    /// <summary>設定の変更の記録。いまの定義で読めない値・途切れた記録は拒む（黙って既定に倒さない）。</summary>
    private async Task<List<PortedRow>> ReadSettingChangesAsync(IPortableReader reader, CancellationToken ct)
    {
        var rows = Read(reader, SettingChange);
        foreach (var r in rows)
        {
            r.Require(DocumentsSettingKeys.IsKnown(r.Text("key")), "key", SettingInvalid);
            r.Require(r.Values["value"] is not JsonElement value || DocumentsSettingKeys.TryParseMonths(value, out _), "value", SettingInvalid);
            r.Require(r.Text("reason").Trim().Length is >= 1 and <= 500, "reason", SettingInvalid);
        }

        foreach (var group in rows.GroupBy(r => r.Text("key"), StringComparer.Ordinal))
        {
            var (expected, previous) = (1, (JsonElement?)null);
            foreach (var r in group.OrderBy(r => r.Int("revision")))
            {
                var old = (JsonElement?)r.Values["old_value"];
                r.Require(r.Int("revision") == expected++ && (old is { } a && previous is { } b ? JsonElement.DeepEquals(a, b) : old is null && previous is null),
                    "revision", "documents.setting_history_inconsistent");
                previous = (JsonElement?)r.Values["value"];
            }
        }

        var staff = await staffCheck.StaffOfUsersAsync(rows.Select(r => new UserId(r.Id("changed_by"))).Distinct().ToList(), ct);
        foreach (var r in rows)
        {
            r.Require(staff.ContainsKey(new UserId(r.Id("changed_by"))), "changed_by", "documents.staff_missing");
        }

        var uses = await staffCheck.CheckAsync(rows.Select(r => new PortableStaffUse(staff[new UserId(r.Id("changed_by"))], r.At("changed_at"), Operation.SettingsUpdate, r.SourceOf("changed_by", "documents.staff_missing"))).ToList(), ct);
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Require(uses[i] == PortableStaffCheckResult.Ok, "changed_by", "documents.staff_missing");
        }

        return rows;
    }

    private sealed record ImportedTemplates(Dictionary<Guid, string> Kinds, Dictionary<Guid, TemplateVersion> Versions);

    private async Task<ImportedTemplates> ImportTemplatesAsync(IPortableReader reader, CancellationToken ct)
    {
        var templates = Read(reader, Template);
        var versions = Read(reader, TemplateVersion);
        var fields = Read(reader, TemplateField);
        var choices = Read(reader, TemplateChoice);
        var labRows = Read(reader, TemplateLab);
        var kinds = templates.ToDictionary(t => t.Id("id"), t => t.Text("kind"));
        foreach (var t in templates)
        {
            t.Require(DocumentKinds.All.Contains(t.Text("kind")), "kind", "documents.template_kind");
            t.Require(DocumentText.IsName(t.Text("name")), "name", "documents.template_name");
        }

        var ids = versions.Select(v => v.Id("id")).ToHashSet();
        foreach (var r in fields.Concat(choices).Concat(labRows))
        {
            r.Require(ids.Contains(r.Id("version_id")), "version_id", "documents.template_version");
        }

        var fieldKinds = fields.ToDictionary(f => (f.Id("version_id"), f.Int("field_no")), f => f.Text("kind"));
        foreach (var r in choices.Concat(labRows))
        {
            r.Require(fieldKinds.TryGetValue((r.Id("version_id"), r.Int("field_no")), out var kind) && kind == r.Text("kind"), "field_no", "documents.template_field");
        }

        var items = (await measurementItems.ListAsync(ct)).ToDictionary(i => i.ItemId.Value);
        var sources = (await labItems.ListAsync(ct)).Select(s => s.SourceId.Value).ToHashSet();
        var result = new Dictionary<Guid, TemplateVersion>();
        foreach (var v in versions)
        {
            v.Require(kinds.ContainsKey(v.Id("template_id")), "template_id", "documents.template_missing");
            v.Require(DocumentText.IsName(v.Text("title")), "title", "documents.template_name");
            var id = v.Id("id");
            var version = new TemplateVersion(id, v.Id("template_id"), v.Int("version_number"), v.Text("title"), v.Id("request_id"),
                fields.Where(f => f.Id("version_id") == id).OrderBy(f => f.Int("field_no")).Select(f => new TemplateField((short)f.Int("field_no"), f.Text("field_key"), f.Text("kind"),
                    f.Text("label"), f.OptText("role"), f.Bool("required"), f.OptText("unit_text"), f.OptText("value_origin"), f.OptId("measurement_item_id"),
                    choices.Where(c => c.Id("version_id") == id && c.Int("field_no") == f.Int("field_no")).OrderBy(c => c.Int("choice_no"))
                        .Select(c => new TemplateChoice((short)c.Int("choice_no"), c.Text("choice_key"), c.Text("label"))).ToList(),
                    labRows.Where(l => l.Id("version_id") == id && l.Int("field_no") == f.Int("field_no")).Select(l => new TemplateLabItem(l.Id("source_id"), l.Text("item_code"))).ToList()))
                    .ToList());

            // X4：API と同じ関数。
            if (TemplateRules.Check(kinds[version.TemplateId], version.Fields, items, sources) is [var fault, ..])
            {
                throw v.Source.Violation("id", fault.Rule);
            }

            v.Require(version.Fields.Single(f => f.Kind == FieldKinds.PatientIdentity).No == v.Int("identity_field_no") && v.Text("identity_kind") == FieldKinds.PatientIdentity,
                "identity_field_no", TemplateRules.IdentityRequired);
            result[id] = version;
        }

        foreach (var g in versions.GroupBy(v => v.Id("template_id")))
        {
            var numbers = g.Select(v => v.Int("version_number")).Order().ToList();
            g.First().Require(numbers.SequenceEqual(Enumerable.Range(1, numbers.Count)), "version_number", "documents.version_sequence");
        }

        foreach (var t in templates)
        {
            t.Require(versions.Any(v => v.Id("template_id") == t.Id("id")), "id", "documents.template_version");
        }

        await InsertAsync(Template, templates, ct);
        await InsertAsync(TemplateField, fields, ct);
        await InsertAsync(TemplateChoice, choices, ct);
        await InsertAsync(TemplateLab, labRows, ct);
        foreach (var v in versions.OrderBy(v => v.Int("version_number")))
        {
            await InsertAsync(TemplateVersion, [v], ct);
        }

        // 様式を書いた職員が、この医療機関の職員か（管理者の職種は後から変わりうるので、職種は問わない）。
        await RequireStaffAsync(templates.Select(t => (t, "created_by", "created_at")).Concat(templates.Select(t => (t, "updated_by", "updated_at")))
            .Concat(versions.Select(v => (v, "created_by", "created_at"))), physician: false, ct);
        return new ImportedTemplates(kinds, result);
    }

    // ---- 中身 ----

    private static ContentRows ContentOf(IEnumerable<PortedRow> fields, IEnumerable<PortedRow> choices, IEnumerable<PortedRow> sources) => new(
        fields.Select(f => new FieldRow((short)f.Int("field_no"), f.Text("kind"), f.OptText("text"), f.OptText("value_text"), f.OptText("value2_text"), f.OptDate("value_date"),
            (bool?)f.Values["checked"], f.OptId("copied_from_version_id"), (short?)f.OptInt("copied_from_field_no"))).OrderBy(f => f.No).ToList(),
        choices.Select(c => new ChoiceRow((short)c.Int("field_no"), c.Text("kind"), (short)c.Int("choice_no"), c.Bool("selected"))).OrderBy(c => c.FieldNo).ThenBy(c => c.ChoiceNo).ToList(),
        sources.Select(SourceRowOf).ToList());

    private static SourceRef RefOf(PortedRow s) => new(s.Text("source_kind"), s.Id("source_id"), s.OptId("source2_id"));

    private static SourceRow SourceRowOf(PortedRow s) => new(s.Id("id"), (short)s.Int("field_no"), s.Text("field_kind"), (short)s.Int("position"), new SourceCopy(RefOf(s))
    {
        PreinterviewVersionId = s.OptId("preinterview_version_id"),
        LabReportId = s.OptId("lab_report_id"),
        LabLinkId = s.OptId("lab_link_id"),
        LabResultVersion = s.OptInt("lab_result_version"),
        LabSourceId = s.OptId("lab_source_id"),
        ItemCode = s.OptText("item_code"),
        ItemName = s.OptText("item_name"),
        Value = s.OptText("value_text"),
        Value2 = s.OptText("value2_text"),
        Unit = s.OptText("unit"),
        MeasuredAt = s.OptAt("measured_at"),
        RecordedBy = s.OptId("recorded_by"),
        CollectedOn = s.OptDate("collected_on"),
        SourceVersionNumber = s.OptInt("source_version_number"),
        SourceFinalizedAt = s.OptAt("source_finalized_at"),
        Text = s.OptText("text"),
        TextSchema = s.OptInt("text_schema"),
    }, s.At("inserted_at"), s.Id("inserted_by"), s.Values.TryGetValue("removed_revision", out var removed) && removed is not null);

    private static VersionRow VersionRowOf(PortedRow v) => new(v.Id("id"), v.Id("document_id"), v.Id("patient_id"), v.Int("version_number"), v.Id("template_version_id"),
        (short)v.Int("draft_attempt_number"), v.Id("finalized_by"), v.At("finalized_at"), v.Int("finalized_from_revision"), v.Id("finalize_request_id"), v.OptText("correction_reason"),
        v.OptDate("entry_date"), v.OptText("plan_round_kind"), (short?)v.OptInt("plan_round_number"), v.Int("patient_demographics_version"), v.OptId("facility_profile_version_id"),
        v.Text("physician_name"), v.Int("content_schema"));

    /// <summary>欄・選択の行が様式の版の欄のちょうど全部で、値の決まり（6.4）に合うか。X4 の値の日付もここで見る。</summary>
    private static void CheckContent(PortedRow owner, TemplateVersion template, IEnumerable<PortedRow> fields, IEnumerable<PortedRow> choices, IEnumerable<PortedRow> sources)
    {
        var rows = fields.ToList();
        owner.Require(rows.Select(f => (f.Int("field_no"), f.Text("kind"))).Order().SequenceEqual(template.Fields.Select(f => ((int)f.No, f.Kind)).Order()), "template_version_id",
            "documents.content_fields");
        owner.Require(choices.Select(c => (c.Int("field_no"), c.Int("choice_no"), c.Text("kind"))).Order()
            .SequenceEqual(template.Fields.SelectMany(f => f.Choices.Select(c => ((int)f.No, (int)c.No, f.Kind))).Order()), "template_version_id", "documents.content_choices");
        owner.Require((template.Has(FieldKinds.PlanRound) || owner.OptText("plan_round_kind") is null) && (template.Has(FieldKinds.EntryDate) || owner.OptDate("entry_date") is null),
            "template_version_id", "documents.content_fields");
        var live = sources.Select(SourceRowOf).Where(s => !s.Removed).ToLookup(s => s.FieldNo);
        foreach (var f in rows.Where(f => FieldKinds.IsValue(f.Text("kind"))))
        {
            var no = (short)f.Int("field_no");
            f.Require(live[no].Count() <= 1, "field_no", "documents.value_source");
            var source = live[no].SingleOrDefault();
            var isInserted = source is not null && f.OptText("value_text") == source.Copy.Value && f.OptText("value2_text") == source.Copy.Value2;
            f.Require(source is null || f.OptText("value_text") is not null, "value_text", "documents.value_source");
            f.Require(isInserted || new[] { f.OptText("value_text"), f.OptText("value2_text") }.All(v => v is null || DocumentText.IsManualValue(v)), "value_text", "documents.manual_value");
            f.Require(!isInserted || f.OptDate("value_date") is null, "value_date", "documents.value_date_not_allowed");
        }
    }

    // ---- X2〜X4：出所 ----

    private async Task CheckSourcesAsync(List<PortedRow> rows, Dictionary<Guid, TemplateVersion> templates, CancellationToken ct)
    {
        const string missing = "documents.source_not_of_patient";
        const string copy = "documents.source_copy";
        var names = await measurementItems.GetNamesEverUsedAsync(ct);
        foreach (var group in rows.GroupBy(r => r.Id("patient_id")))
        {
            var patient = new PatientId(group.Key);
            List<Guid> Ids(string kind) => group.Where(r => r.Text("source_kind") == kind).SelectMany(r => new[] { r.Id("source_id"), r.OptId("source2_id") }).OfType<Guid>().Distinct().ToList();
            var measured = await preinterviews.GetStatesAsync(patient, Ids(SourceKinds.Preinterview).Select(PreinterviewMeasurementRef.From).ToList(), ct);
            var results = await labs.GetAsync(patient, Ids(SourceKinds.LabResult).Select(LabResultRef.From).ToList(), ct);
            var diseases = await orders.GetDiseaseStatesAsync(patient, Ids(SourceKinds.Disease).Select(i => new DiseaseVersionId(i)).ToList(), ct);
            var prescriptions = await orders.GetPrescriptionStatesAsync(patient, Ids(SourceKinds.Prescription).Select(i => new PrescriptionVersionId(i)).ToList(), ct);
            foreach (var r in group)
            {
                var source = RefOf(r);
                var field = templates[r.Id("template_version_id")].Fields.SingleOrDefault(f => f.No == r.Int("field_no"));
                r.Require(field is not null && field.Kind == r.Text("field_kind"), "field_no", "documents.source_field");
                var c = SourceRowOf(r).Copy;
                Guid? item = null;
                var isPair = false;
                switch (source.Kind)
                {
                    case SourceKinds.Preinterview:
                        r.Require(measured.TryGetValue(PreinterviewMeasurementRef.From(source.Id), out var high), "source_id", missing);
                        QuotedPreinterviewValueState? low = null;
                        r.Require(source.Id2 is not { } second || measured.TryGetValue(PreinterviewMeasurementRef.From(second), out low), "source2_id", missing);

                        // X3：上と下が、同じ予診の版の、収縮期と拡張期。
                        isPair = low is not null && high!.Value.VersionId == low.Value.VersionId && high.Value.StandardKind == StandardMeasurementKind.SystolicBloodPressure
                            && low.Value.StandardKind == StandardMeasurementKind.DiastolicBloodPressure;
                        r.Require(low is null || isPair, "source2_id", "documents.blood_pressure_pair");
                        item = high!.Value.ItemId.Value;
                        r.Require(SourceReader.CopyOf(high.Value, low?.Value) with { ItemName = c.ItemName } == c, "value_text", copy);
                        r.Require(names.TryGetValue(high.Value.ItemId, out var known) && known.Contains(c.ItemName!), "item_name", copy);
                        break;
                    case SourceKinds.LabResult:
                        r.Require(results.TryGetValue(LabResultRef.From(source.Id), out var lab) && c.LabLinkId is { } link && lab.LinksOfPatient.Contains(LabResultLinkRef.From(link)),
                            "source_id", missing);
                        r.Require(lab!.ReportId.Value == c.LabReportId && lab.VersionNumber == c.LabResultVersion && lab.SourceId.Value == c.LabSourceId && lab.ItemCode == c.ItemCode
                            && lab.ItemName == c.ItemName && lab.ValueText == c.Value && lab.Unit == c.Unit && lab.CollectedOn == c.CollectedOn, "value_text", copy);
                        break;
                    case SourceKinds.Disease:
                        r.Require(diseases.TryGetValue(new DiseaseVersionId(source.Id), out var disease), "source_id", missing);
                        CheckOrder(r, c, disease!.Order.VersionNumber, disease.Order.FinalizedAt, disease.Order.Text);
                        break;
                    case SourceKinds.Prescription:
                        r.Require(prescriptions.TryGetValue(new PrescriptionVersionId(source.Id), out var prescription), "source_id", missing);
                        CheckOrder(r, c, prescription!.Order.VersionNumber, prescription.Order.FinalizedAt, prescription.Order.Text);
                        break;
                    default:
                        throw r.Source.Violation("sourceKind", "documents.source_field");
                }

                r.Require(DocumentRules.FieldAccepts(field!, source, item, isPair, c.LabSourceId, c.ItemCode), "field_no", "documents.source_field"); // X4
                r.Require(DocumentRules.UnitMatches(field!, c), "unit", "documents.source_unit");
            }
        }

        // 文は、作り方の版が今の版と同じときだけ照らす。前の版の作り方で作った文は、作り直せないので照らさない（残る危険。11節）。
        static void CheckOrder(PortedRow r, SourceCopy c, int number, DateTimeOffset finalizedAt, string text)
        {
            r.Require(c.TextSchema is >= 1 and <= QuotableOrderText.Schema, "text_schema", "documents.text_schema_unknown");
            r.Require(c.SourceVersionNumber == number && c.SourceFinalizedAt == finalizedAt && (c.TextSchema != QuotableOrderText.Schema || c.Text == text), "text", copy);
        }
    }

    // ---- X7：写した元・知らせ ----

    private static void CheckCopies(IEnumerable<PortedRow> fields, Dictionary<Guid, PortedRow> versions, Dictionary<Guid, PortedRow> documents, Dictionary<Guid, TemplateVersion> templates,
        Dictionary<Guid, ContentRows> contents)
    {
        const string rule = "documents.copied_from";
        foreach (var f in fields.Where(f => f.OptId("copied_from_version_id") is not null))
        {
            var no = f.OptInt("copied_from_field_no");
            f.Require(versions.TryGetValue(f.OptId("copied_from_version_id")!.Value, out var v) && v.Id("patient_id") == f.Id("patient_id")
                && documents[v.Id("document_id")].Text("kind") == DocumentKinds.CarePlan, "copied_from_version_id", rule);
            var target = templates[f.Id("template_version_id")].Fields.Single(t => t.No == f.Int("field_no"));
            var from = templates[v!.Id("template_version_id")].Fields.SingleOrDefault(t => t.No == no);
            f.Require(from is not null && from.Key == target.Key && from.Kind == target.Kind && FieldRoles.IsCopyable(target.Kind, target.Role) && FieldRoles.IsCopyable(from.Kind, from.Role),
                "copied_from_field_no", rule);
        }

        // 写した元を順にたどって、同じ版・欄へ戻らない（正しい操作では、写せるのは先に確定した版だけなので輪にならない）。
        foreach (var (start, content) in contents)
        {
            foreach (var field in content.Fields)
            {
                var seen = new HashSet<(Guid, short)> { (start, field.No) };
                var next = field;
                while (next is { CopiedVersionId: { } version, CopiedFieldNo: { } no })
                {
                    versions[start].Require(seen.Add((version, no)), "id", "documents.copied_from_cycle");
                    next = contents[version].Fields.FirstOrDefault(f => f.No == no);
                }
            }
        }
    }

    private async Task CheckAcksAsync(List<PortedRow> acks, Dictionary<Guid, PortedRow> versions, Dictionary<Guid, PortedRow> documents,
        Dictionary<Guid, ContentRows> contents, CancellationToken ct)
    {
        var rejected = await labs.GetRejectedReportsAsync(
            acks.Where(a => a.Text("kind") == NoticeKinds.LabBlockedCorrection).Select(a => LabRejectionRef.From(a.Id("observed_id"))).Distinct().ToList(), ct);
        foreach (var a in acks)
        {
            a.Require(versions.TryGetValue(a.Id("version_id"), out var v) && v.Id("document_id") == a.Id("document_id") && v.Id("patient_id") == a.Id("patient_id"),
                "version_id", "documents.version_missing");
            var content = contents[a.Id("version_id")];
            var field = content.Fields.FirstOrDefault(f => f.No == a.Int("field_no"));
            a.Require(field is not null && NoticeKinds.All.Contains(a.Text("kind")), "field_no", "documents.notice");
            var observed = a.Id("observed_id");
            a.Require(a.Text("kind") == NoticeKinds.LabBlockedCorrection
                ? content.SourcesOf(field!.No).Select(s => s.Copy.LabReportId).OfType<Guid>().Intersect(rejected[LabRejectionRef.From(observed)].Select(r => r.Value)).Any()
                : field!.CopiedVersionId is not null && versions.TryGetValue(observed, out var o) && o.Id("patient_id") == a.Id("patient_id")
                    && documents[o.Id("document_id")].Text("kind") == DocumentKinds.CarePlan, "observed_id", "documents.notice");
        }
    }

    // ---- X6・X8 ----

    private Task CheckPeopleAsync(IEnumerable<PortedRow> documents, IEnumerable<PortedRow> drafts, IEnumerable<PortedRow> versions, IEnumerable<PortedRow> discards,
        IEnumerable<PortedRow> cancellations, IEnumerable<PortedRow> acks, IEnumerable<PortedRow> sources, CancellationToken ct) =>
        RequireStaffAsync(documents.Select(r => (r, "created_by", "created_at")).Concat(drafts.Select(r => (r, "author", "created_at"))).Concat(versions.Select(r => (r, "finalized_by", "finalized_at")))
            .Concat(discards.Select(r => (r, "discarded_by", "discarded_at"))).Concat(cancellations.Select(r => (r, "cancelled_by", "cancelled_at")))
            .Concat(acks.Select(r => (r, "acknowledged_by", "acknowledged_at"))).Concat(sources.Select(r => (r, "inserted_by", "inserted_at"))), physician: true, ct);

    /// <summary>その時点で医師か（X6）。<paramref name="physician"/> が偽なら、この医療機関の職員かだけを見る。</summary>
    private Task RequireStaffAsync(IEnumerable<(PortedRow Row, string Column, string At)> uses, bool physician, CancellationToken ct) =>
        RequireStaffAsync(uses, physician ? Operation.DocumentWrite : null, physician ? "documents.staff_not_physician" : "documents.staff_missing", ct);

    private async Task RequireStaffAsync(IEnumerable<(PortedRow Row, string Column, string At)> uses, Operation? operation, string rule, CancellationToken ct)
    {
        var list = uses.ToList();
        var results = await staffCheck.CheckAsync(list.Select(u => new PortableStaffUse(StaffId.From(u.Row.Id(u.Column)), u.Row.At(u.At), operation, u.Row.SourceOf(u.Column, rule))).ToList(), ct);
        for (var i = 0; i < list.Count; i++)
        {
            list[i].Row.Require(results[i] == PortableStaffCheckResult.Ok, list[i].Column, rule);
        }
    }

    private async Task CheckVersionReferencesAsync(List<PortedRow> versions, CancellationToken ct)
    {
        var identities = await patientCheck.GetMatchIdentitiesAsync(versions.Select(v => (new PatientId(v.Id("patient_id")), v.Int("patient_demographics_version"))).Distinct().ToList(), ct);
        var facilities = await facilityCheck.FindMissingAsync(versions.Select(v => v.OptId("facility_profile_version_id")).OfType<Guid>().Distinct().Select(FacilityProfileVersionId.From).ToList(), ct);
        foreach (var v in versions)
        {
            v.Require(identities.ContainsKey((new PatientId(v.Id("patient_id")), v.Int("patient_demographics_version"))), "patient_demographics_version", "documents.demographics_version");
            v.Require(v.OptId("facility_profile_version_id") is not { } f || !facilities.Contains(FacilityProfileVersionId.From(f)), "facility_profile_version_id", "documents.facility_version");
        }
    }

    // ---- 書く ----

    /// <summary>列の名前と値は、このファイルの表の一覧（<see cref="Tables"/>）と、型に読んだ値だけから作る。</summary>
    private async Task InsertAsync(PortableTable table, IEnumerable<PortedRow> rows, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(rows.Select(r => r.Values.ToDictionary(p => p.Key, p => p.Value switch
        {
            byte[] bytes => "\\x" + Convert.ToHexStringLower(bytes),
            DateTimeOffset at => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture),
            DateOnly on => on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            var other => other,
        })));
        if (json != "[]")
        {
            await PortableSql.ExecuteAsync(unitOfWork, tenantContext,
                $"INSERT INTO {table.Table} (tenant_id, {table.ColumnList}) SELECT @tenant, {table.ColumnList} FROM jsonb_populate_recordset(NULL::{table.Table}, @rows::jsonb)", ct, ("rows", json));
        }
    }
}
