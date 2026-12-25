using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Records;

/// <summary>書き出しから入れた、検査結果を出所とする引用（検査結果の側の取り込みが照らす。record-quotations.md 9.3）。</summary>
/// <remarks><see cref="ToString"/> は出所の ID だけを出す（写しの値をログ・例外に出さない）。</remarks>
public sealed record PortableLabQuotation(
    PatientId Patient, LabResultRef Result, LabReportRef Report, LabResultLinkRef Link, int ResultVersion, string ItemName, string ValueText, string Unit, DateOnly CollectedOn)
{
    public override string ToString() => Result.ToString();
}

/// <summary>
/// 取り込みの中で、検査結果の側（Orders）が引用の出所と写しを確かめる公開の口（record-quotations.md 9.3、ADR-0016・ADR-0052）。Records の取り込みの後に呼ぶ。
/// </summary>
public interface IPortableRecordQuotationCheck
{
    /// <summary>引用の行のファイル（拒む理由に出す。どちらの表にも同じ引用があるので、下書きの引用のファイルを名指す）。</summary>
    string FilePath { get; }

    /// <summary>
    /// いまの医療機関の、検査結果を出所とする引用のすべて（外した引用を含む）。確定した版の引用は、確定した下書きの引用と同じことを Records の取り込みが
    /// 確かめている（9.2 の (Q5)）ので、下書きの引用だけを返す。
    /// </summary>
    Task<IReadOnlyList<PortableLabQuotation>> GetLabQuotationsAsync(CancellationToken cancellationToken);
}

internal sealed class PortableRecordQuotationCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortableRecordQuotationCheck
{
    public string FilePath => RecordsPortableSection.DraftQuotation.Path;

    public async Task<IReadOnlyList<PortableLabQuotation>> GetLabQuotationsAsync(CancellationToken cancellationToken)
    {
        var result = new List<PortableLabQuotation>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT patient_id, source_id, lab_report_id, lab_link_id, lab_result_version, item_name, value_text, unit, collected_on
            FROM records.record_draft_quotation WHERE tenant_id = @tenant AND source_kind = 'lab_result'
            ORDER BY record_id, version_number, attempt_number, position
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PortableLabQuotation(
                new PatientId(reader.GetGuid(0)), LabResultRef.From(reader.GetGuid(1)), LabReportRef.From(reader.GetGuid(2)), LabResultLinkRef.From(reader.GetGuid(3)),
                reader.GetInt32(4), reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetFieldValue<DateOnly>(8)));
        }

        return result;
    }
}

/// <summary>
/// O欄への引用の書き出し・取り込み（docs/specs/record-quotations.md 9節、tenant-export.md 29節、#535）。2つの表の全部の列を書き、書き出したまま入れる。
/// 取り込みでは、通常の書き込みがアプリで決めること（患者・写しは出所から作る、引用した職員は書き手、確定した版の引用は確定した下書きの引用と同じ）を確かめ、
/// 反したら何も書かずに拒む。別々のトランザクションの時刻（now()）どうしの前後は、拒む条件にしない（9.3）。
/// </summary>
internal sealed partial class RecordsPortableSection
{
    private static readonly string[] QuotationCopyFields =
    [
        "id", "patientId", "section", "position", "sourceKind", "sourceId", "preinterviewVersionId", "labReportId", "labLinkId", "labResultVersion", "itemName", "valueText", "unit",
        "measuredAt", "collectedOn", "recordedBy", "quotedAt", "quotedBy",
    ];

    internal static readonly PortableItemType DraftQuotation = new("records.record_draft_quotation", "records/record_draft_quotation.ndjson",
        ["recordId", "versionNumber", "attemptNumber", "addedRevision", "removedRevision", .. QuotationCopyFields], RecordsPortability.QuotationSinceFormatVersion);

    internal static readonly PortableItemType VersionQuotation = new("records.record_version_quotation", "records/record_version_quotation.ndjson",
        ["versionId", "recordId", .. QuotationCopyFields], RecordsPortability.QuotationSinceFormatVersion);

    private const string QuotationCopyColumns =
        "id, patient_id, section, position, source_kind, source_id, preinterview_version_id, lab_report_id, lab_link_id, lab_result_version, item_name, value_text, unit, " +
        "measured_at, collected_on, recorded_by, quoted_at, quoted_by";

    private const string QuotationCopyParameters =
        "@id, @patient, @section, @position, @kind, @source, @preinterviewVersion, @report, @link, @resultVersion, @item, @value, @unit, @measured, @collected, @recordedBy, @at, @by";

    private const string InsertDraftQuotation =
        "INSERT INTO records.record_draft_quotation (tenant_id, record_id, version_number, attempt_number, added_revision, removed_revision, " + QuotationCopyColumns + ") " +
        "VALUES (@tenant, @record, @number, @attempt, @added, @removed, " + QuotationCopyParameters + ")";

    private const string InsertVersionQuotation =
        "INSERT INTO records.record_version_quotation (tenant_id, version_id, record_id, " + QuotationCopyColumns + ") " +
        "VALUES (@tenant, @version, @record, " + QuotationCopyParameters + ")";

    private const string SelectDraftQuotations =
        "SELECT record_id, version_number, attempt_number, added_revision, removed_revision, " + QuotationCopyColumns +
        " FROM records.record_draft_quotation WHERE tenant_id = @tenant ORDER BY record_id, version_number, attempt_number, position";

    private const string SelectVersionQuotations =
        "SELECT version_id, record_id, " + QuotationCopyColumns + " FROM records.record_version_quotation WHERE tenant_id = @tenant ORDER BY version_id, position";

    private async Task ExportQuotationsAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, DraftQuotation, SelectDraftQuotations, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, VersionQuotation, SelectVersionQuotations, cancellationToken);
    }

    /// <summary>確かめ終えた引用（下書きの試みごと・確定した版ごと）。</summary>
    private sealed record QuotationsIn(
        ILookup<(RecordId Record, int Number, int Attempt), PortableRow> OfDraft, ILookup<RecordVersionId, PortableRow> OfVersion);

    private sealed record DraftFacts(PortableRow Row, StaffId Author, RecordVersionId? Finalized);

    /// <summary>
    /// 引用の行を読み、9.2 の (Q1)〜(Q7) を確かめる。何も書かない。検査結果の側（出所と写し）は、Orders の取り込みが <see cref="IPortableRecordQuotationCheck"/> で確かめる（9.3）。
    /// </summary>
    private static QuotationsIn ReadQuotations(IPortableReader reader, Dictionary<RecordId, PortableRow> records,
        Dictionary<(RecordId Record, int Number, int Attempt), DraftFacts> drafts, Dictionary<RecordVersionId, (PortableRow Row, RecordId Record)> versions)
    {
        var ofDraft = reader.Rows(DraftQuotation)
            .ToLookup(row => (Record: row.Id<RecordId>("recordId"), Number: row.Number32("versionNumber"), Attempt: row.Number32("attemptNumber")));
        var ofVersion = reader.Rows(VersionQuotation).ToLookup(row => row.Id<RecordVersionId>("versionId"));
        var measurements = MeasurementSources(reader);

        var ids = new HashSet<Guid>();
        foreach (var group in ofDraft)
        {
            foreach (var row in group)
            {
                if (!drafts.TryGetValue(group.Key, out var draft))
                {
                    throw row.Violation("recordId", "reference.missing");
                }

                RequirePatientOfRecord(row, records[group.Key.Record]); // (Q1)
                if (!ids.Add(row.Uuid("id")))
                {
                    throw row.Violation("id", "value.duplicate");
                }

                if (row.Text("sourceKind") == QuotationCodes.PreinterviewMeasurement)
                {
                    RequireMeasurementSnapshot(row, measurements); // (Q2)(Q3)
                }

                // (Q4) 引用した職員は下書きの書き手（書き手の実在と職種は、記録・下書きの行で確かめている）。
                if (row.Id<StaffId>("quotedBy") != draft.Author)
                {
                    throw row.Violation("quotedBy", "records.quotation_quoted_by_not_author");
                }

                var revision = draft.Row.Number32("revision");
                foreach (var field in new[] { "addedRevision", "removedRevision" })
                {
                    if (NullableNumber(row, field) > revision)
                    {
                        throw row.Violation(field, "records.quotation_revision_out_of_range");
                    }
                }
            }

            // (Q6)
            var live = group.Where(row => row.IsNull("removedRevision")).ToList();
            if (live.Count > QuotationCodes.MaxQuotations)
            {
                throw live[QuotationCodes.MaxQuotations].Violation("position", "records.quotation_too_many");
            }

            var positions = new HashSet<short>();
            var sources = new HashSet<QuotationSource>();
            foreach (var row in group)
            {
                if (!positions.Add(row.Number16("position")))
                {
                    throw row.Violation("position", "value.duplicate");
                }

                if (row.IsNull("removedRevision") && !sources.Add(SourceOf(row)))
                {
                    throw row.Violation("sourceId", "value.duplicate");
                }
            }
        }

        // (Q7) 書き直しの記録は別の患者の記録から書き直したものなので、写す元の引用をそのまま持っていれば細工。検査結果の値の ID は、報告の結び付けを別の患者へ
        // 直しても変わらない（正しい患者の記録が、写す元と同じ値を正しく引用しうる）ので、結び付けまで同じときだけ拒む。別の患者の結び付けは Orders の (QL2) が拒む。
        var copiesByRecord = ofDraft.SelectMany(g => g).ToLookup(row => row.Id<RecordId>("recordId"), SourceAndLinkOf);
        foreach (var row in ofDraft.SelectMany(g => g))
        {
            if (records[row.Id<RecordId>("recordId")].NullableId<RecordId>("rewriteOfRecordId") is { } original && copiesByRecord[original].Contains(SourceAndLinkOf(row)))
            {
                throw row.Violation("sourceId", "records.quotation_copied_by_rewrite");
            }
        }

        // (Q5) 確定した版の引用は、その版を確定した下書きの外していない引用と、列の値まで同じ。下書きの引用を (Q1)〜(Q4) で確かめているので、版の引用もそれで足りる。
        foreach (var group in ofVersion)
        {
            var row = group.First();
            if (!versions.TryGetValue(group.Key, out var version) || group.Any(q => q.Id<RecordId>("recordId") != version.Record))
            {
                throw row.Violation("versionId", "reference.missing");
            }

            if (group.FirstOrDefault(q => q.Id<PatientId>("patientId") != records[version.Record].Id<PatientId>("patientId")) is { } other)
            {
                throw other.Violation("patientId", "reference.patient_mismatch");
            }
        }

        var finalizedFrom = drafts.Where(d => d.Value.Finalized is not null).ToLookup(d => d.Value.Finalized!.Value, d => d.Key);
        foreach (var (id, version) in versions)
        {
            var expected = finalizedFrom[id].SelectMany(key => ofDraft[key]).Where(row => row.IsNull("removedRevision")).Select(CopyOf).ToHashSet(StringComparer.Ordinal);
            var actual = ofVersion[id].ToList();
            if (actual.FirstOrDefault(row => !expected.Contains(CopyOf(row))) is { } different)
            {
                throw different.Violation("versionId", "records.quotation_version_mismatch");
            }

            if (actual.Count != expected.Count)
            {
                throw version.Row.Violation("id", "records.quotation_version_mismatch");
            }
        }

        return new QuotationsIn(ofDraft, ofVersion);
    }

    private static QuotationSource SourceOf(PortableRow row) => new(row.Text("sourceKind"), row.Uuid("sourceId"));

    /// <summary>出所と、検査結果ならその値を引用したときの結び付け（予診は NULL）。</summary>
    private static (QuotationSource Source, Guid? Link) SourceAndLinkOf(PortableRow row) => (SourceOf(row), row.NullableUuid("labLinkId"));

    /// <summary>引用の写しの全部の列を1つの文字に並べる（比べるためだけに使う。画面・ログ・例外に出さない）。改行を含む値は CHECK が拒むので、区切りと重ならない。</summary>
    private static string CopyOf(PortableRow row) => string.Join('\n', new[]
    {
        row.Uuid("id").ToString(), row.Uuid("patientId").ToString(), row.Text("section"), row.Number16("position").ToString(Invariant), row.Text("sourceKind"),
        row.Uuid("sourceId").ToString(), row.NullableUuid("preinterviewVersionId")?.ToString(), row.NullableUuid("labReportId")?.ToString(),
        row.NullableUuid("labLinkId")?.ToString(), NullableNumber(row, "labResultVersion")?.ToString(Invariant), row.Text("itemName"), row.Text("valueText"), row.Text("unit"),
        row.NullableTimestamp("measuredAt")?.ToString("O", Invariant), NullableDate(row, "collectedOn")?.ToString("O", Invariant), row.NullableUuid("recordedBy")?.ToString(),
        row.Timestamp("quotedAt").ToString("O", Invariant), row.Uuid("quotedBy").ToString(),
    });

    private static readonly System.Globalization.CultureInfo Invariant = System.Globalization.CultureInfo.InvariantCulture;

    private static DateOnly? NullableDate(PortableRow row, string field) => row.IsNull(field) ? null : row.Date(field);

    private static void RequirePatientOfRecord(PortableRow row, PortableRow record)
    {
        if (row.Id<PatientId>("patientId") != record.Id<PatientId>("patientId"))
        {
            throw row.Violation("patientId", "reference.patient_mismatch");
        }
    }

    /// <summary>予診の測定値の、引用の写しと照らす事実。<see cref="Names"/> は、その項目がこれまでに持った名前（今の名前と変更の履歴）。</summary>
    private sealed record MeasurementSource(
        Guid Version, PatientId Patient, string Value, string Unit, DateTime MeasuredAt, Guid RecordedBy, HashSet<string> Names);

    private static Dictionary<Guid, MeasurementSource> MeasurementSources(IPortableReader reader)
    {
        var names = new Dictionary<Guid, HashSet<string>>();
        foreach (var row in reader.Rows(MeasurementItem))
        {
            names.TryAdd(row.Uuid("id"), new HashSet<string>(StringComparer.Ordinal) { row.Text("name") });
        }

        foreach (var row in reader.Rows(MeasurementItemChange))
        {
            if (names.TryGetValue(row.Uuid("itemId"), out var known))
            {
                known.Add(row.Text("name"));
            }
        }

        var versions = new Dictionary<Guid, PortableRow>();
        foreach (var row in reader.Rows(PreinterviewVersion))
        {
            versions.TryAdd(row.Uuid("id"), row);
        }

        // 予診の行の食い違い（版・項目のない測定値、重なる ID）は、予診の取り込みが拒む。ここでは引用の出所に使わないだけにする。
        var result = new Dictionary<Guid, MeasurementSource>();
        foreach (var row in reader.Rows(PreinterviewMeasurement))
        {
            if (versions.TryGetValue(row.Uuid("versionId"), out var version) && names.TryGetValue(row.Uuid("itemId"), out var known) && Numeric2(row, "value") is { } value)
            {
                result.TryAdd(row.Uuid("id"), new MeasurementSource(row.Uuid("versionId"), row.Id<PatientId>("patientId"),
                    MeasurementValue.Format(value, row.Number16("decimalPlaces")), row.Text("unit"), version.Timestamp("measuredAt"), version.Uuid("recordedBy"), known));
            }
        }

        return result;
    }

    private static void RequireMeasurementSnapshot(PortableRow row, Dictionary<Guid, MeasurementSource> measurements)
    {
        if (!measurements.TryGetValue(row.Uuid("sourceId"), out var source))
        {
            throw row.Violation("sourceId", "reference.missing");
        }

        if (source.Patient != row.Id<PatientId>("patientId"))
        {
            throw row.Violation("sourceId", "reference.patient_mismatch");
        }

        if (row.NullableUuid("preinterviewVersionId") != source.Version)
        {
            throw row.Violation("preinterviewVersionId", "reference.missing");
        }

        // 名前は、引用の時刻に付いていた名前に絞らない（項目の名前の変更と引用が重なると、時刻では決まらないため。9.3）。
        var field = row.Text("valueText") != source.Value ? "valueText"
            : row.Text("unit") != source.Unit ? "unit"
            : row.NullableTimestamp("measuredAt") != source.MeasuredAt ? "measuredAt"
            : row.NullableUuid("recordedBy") != source.RecordedBy ? "recordedBy"
            : !source.Names.Contains(row.Text("itemName")) ? "itemName"
            : null;
        if (field is not null)
        {
            throw row.Violation(field, "records.quotation_snapshot_mismatch");
        }
    }

    /// <summary>下書きの引用を入れる（確定・破棄の印より先に。DB のトリガーは閉じた下書きへの引用を拒む）。</summary>
    private async Task InsertDraftQuotationsAsync(QuotationsIn quotations, RecordId record, int number, int attempt, CancellationToken cancellationToken)
    {
        foreach (var row in quotations.OfDraft[(record, number, attempt)])
        {
            await Exec(InsertDraftQuotation, cancellationToken,
            [
                ("record", record.Value), ("number", number), ("attempt", (short)attempt), ("added", row.Number32("addedRevision")),
                ("removed", NullableNumber(row, "removedRevision")), .. QuotationParameters(row),
            ]);
        }
    }

    /// <summary>確定した版の引用を入れる（版の行より先に。DB のトリガーは、既にある版に引用を足すことを拒む）。</summary>
    private async Task InsertVersionQuotationsAsync(QuotationsIn quotations, RecordId record, RecordVersionId version, CancellationToken cancellationToken)
    {
        foreach (var row in quotations.OfVersion[version])
        {
            await Exec(InsertVersionQuotation, cancellationToken, [("version", version.Value), ("record", record.Value), .. QuotationParameters(row)]);
        }
    }

    private static (string Name, object? Value)[] QuotationParameters(PortableRow row) =>
    [
        ("id", row.Uuid("id")), ("patient", row.Uuid("patientId")), ("section", row.Text("section")), ("position", row.Number16("position")), ("kind", row.Text("sourceKind")),
        ("source", row.Uuid("sourceId")), ("preinterviewVersion", row.NullableUuid("preinterviewVersionId")), ("report", row.NullableUuid("labReportId")),
        ("link", row.NullableUuid("labLinkId")), ("resultVersion", NullableNumber(row, "labResultVersion")), ("item", row.Text("itemName")), ("value", row.Text("valueText")),
        ("unit", row.Text("unit")), ("measured", row.NullableTimestamp("measuredAt")), ("collected", NullableDate(row, "collectedOn")),
        ("recordedBy", row.NullableUuid("recordedBy")), ("at", row.Timestamp("quotedAt")), ("by", row.Uuid("quotedBy")),
    ];
}
