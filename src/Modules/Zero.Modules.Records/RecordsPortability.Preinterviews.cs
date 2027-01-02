using System.Globalization;
using System.Text.RegularExpressions;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Modules.Access;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 予診と測定の項目の書き出し・取り込み（docs/specs/preinterview.md 14節、tenant-export.md 18節、#531。PI-17）。
/// 6つの表（測定の項目・項目の変更の履歴・予診・版・測定値・取消）を書き出したまま入れる。取り込みでは、通常の書き込みがアプリで決める組
/// （受付と患者、測った日と診療日、職員の時点の職種、記録した職種、取消した職員、遷移 preinterview_recorded の出どころ）を確かめ、反したら何も書かずに拒む。
/// 拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値（測定値・聞き取り・理由）は出さない。
/// </summary>
internal sealed partial class RecordsPortableSection
{
    private const int PreinterviewSince = RecordsPortability.PreinterviewSinceFormatVersion;

    internal static readonly PortableItemType MeasurementItem = new("records.measurement_item", "records/measurement_item.ndjson",
        ["id", "code", "standardKind", "name", "unit", "decimalPlaces", "rangeLow", "rangeHigh", "displayOrder", "active", "revision"], PreinterviewSince);

    internal static readonly PortableItemType MeasurementItemChange = new("records.measurement_item_change", "records/measurement_item_change.ndjson",
        ["id", "itemId", "kind", "name", "rangeLow", "rangeHigh", "displayOrder", "active", "revision", "changedAt", "changedBy"], PreinterviewSince);

    internal static readonly PortableItemType Preinterview = new("records.preinterview", "records/preinterview.ndjson",
        ["id", "patientId", "encounterId", "createdBy", "createdAt", "createRequestId"], PreinterviewSince);

    internal static readonly PortableItemType PreinterviewVersion = new("records.preinterview_version", "records/preinterview_version.ndjson",
    [
        "id", "preinterviewId", "patientId", "encounterId", "versionNumber", "previousVersionNumber", "measuredAt", "interview", "correctionReason",
        "recordedAt", "recordedBy", "recordedProfession", "requestId",
    ], PreinterviewSince);

    internal static readonly PortableItemType PreinterviewMeasurement = new("records.preinterview_measurement", "records/preinterview_measurement.ndjson",
        ["id", "versionId", "patientId", "itemId", "unit", "decimalPlaces", "value", "rangeLow", "rangeHigh", "outOfRangeConfirmed"], PreinterviewSince);

    internal static readonly PortableItemType PreinterviewVoiding = new("records.preinterview_voiding", "records/preinterview_voiding.ndjson",
        ["id", "preinterviewId", "patientId", "encounterId", "reason", "voidedAt", "voidedBy", "requestId"], PreinterviewSince);

    private const string ProfessionMismatchRule = "records.preinterview_profession_mismatch";

    private const string StatusChangePath = "reception/encounter_status_change.ndjson";

    /// <summary>numeric(8,2) の書き出しの形（小数点以下2桁の10進の文字列。整数部は1〜6桁）。JSON の数は受けない（2進の浮動小数に丸めうるため）。</summary>
    [GeneratedRegex(@"^\d{1,6}\.\d{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex Numeric2Pattern();

    private async Task ExportPreinterviewsAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        // 範囲・値は numeric(8,2) の文字列（小数点以下2桁）。
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, MeasurementItem, """
            SELECT id, code, standard_kind, name, unit, decimal_places, range_low::text, range_high::text, display_order, active, revision
            FROM records.measurement_item WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, MeasurementItemChange, """
            SELECT id, item_id, kind, name, range_low::text, range_high::text, display_order, active, revision, changed_at, changed_by
            FROM records.measurement_item_change WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Preinterview, """
            SELECT id, patient_id, encounter_id, created_by, created_at, create_request_id
            FROM records.preinterview WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, PreinterviewVersion, """
            SELECT id, preinterview_id, patient_id, encounter_id, version_number, previous_version_number, measured_at, interview, correction_reason,
                   recorded_at, recorded_by, recorded_profession, request_id
            FROM records.preinterview_version WHERE tenant_id = @tenant ORDER BY preinterview_id, version_number
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, PreinterviewMeasurement, """
            SELECT id, version_id, patient_id, item_id, unit, decimal_places, value::text, range_low::text, range_high::text, out_of_range_confirmed
            FROM records.preinterview_measurement WHERE tenant_id = @tenant ORDER BY version_id, id
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, PreinterviewVoiding, """
            SELECT id, preinterview_id, patient_id, encounter_id, reason, voided_at, voided_by, request_id
            FROM records.preinterview_voiding WHERE tenant_id = @tenant ORDER BY preinterview_id
            """, cancellationToken);
    }

    private sealed record PreinterviewEntry(PortableRow Row, PreinterviewId Id, PatientId Patient, EncounterId Encounter, StaffId CreatedBy);

    private sealed record VersionEntry(
        PortableRow Row, PreinterviewVersionId Id, PreinterviewId Preinterview, int Number, StaffId RecordedBy, DateTime RecordedAt, string? Interview)
    {
        public List<(PortableRow Row, MeasurementItemId Item)> Measurements { get; } = [];
    }

    /// <summary>
    /// 測定の項目の名前と変更の履歴を、何も書く前に照らす（17.6、#1244）。ファイルの中だけで決まるので、検証（ValidateAsync）から呼ぶ。
    /// 項目の名前だけを書き換えると、確定した過去の予診の名前がすべて変わるため、項目と同じ revision の履歴の行の「すべて」と比べる
    /// （同じ revision の行が重なる細工があるため。通常の操作は、項目と履歴を同じトランザクションで同じ値から書くので、いつも同じ）。
    /// 項目の ID の重なりと、項目のない履歴は、取り込み（value.duplicate・reference.missing）で拒むので、ここでは最初の行を使い、ない項目は飛ばす。
    /// </summary>
    private static void ValidateMeasurementItemNames(IPortableReader reader)
    {
        var items = new Dictionary<MeasurementItemId, PortableRow>();
        foreach (var row in reader.Rows(MeasurementItem))
        {
            _ = items.TryAdd(row.Id<MeasurementItemId>("id"), row);
        }

        var withChanges = new HashSet<MeasurementItemId>();
        var withCurrentChange = new HashSet<MeasurementItemId>();
        foreach (var row in reader.Rows(MeasurementItemChange))
        {
            var itemId = row.Id<MeasurementItemId>("itemId");
            if (!items.TryGetValue(itemId, out var item))
            {
                continue;
            }

            _ = withChanges.Add(itemId);
            if (row.Number32("revision") != item.Number32("revision"))
            {
                continue;
            }

            _ = withCurrentChange.Add(itemId);
            if (!string.Equals(row.Text("name"), item.Text("name"), StringComparison.Ordinal))
            {
                throw item.Violation("name", "records.measurement_item_name_mismatch");
            }
        }

        // 履歴が1行でもある項目には、項目と同じ revision の行がある。ない書き出しは、revision をずらして上の照らしをよけたもの。
        // 履歴が1行もない項目（開発用の種で入れたもの）は拒まない。
        if (items.FirstOrDefault(i => withChanges.Contains(i.Key) && !withCurrentChange.Contains(i.Key)) is { Value: { } withoutCurrent })
        {
            throw withoutCurrent.Violation("revision", "records.measurement_item_without_current_change");
        }
    }

    /// <summary>
    /// 予診の取り込み（preinterview.md 14節の表）。受付・職員の取り込みの後（Reception・Access の部分の後）に、記録の取り込みに続けて呼ぶ。
    /// </summary>
    private async Task ImportPreinterviewsAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();

        // ---- 測定の項目と変更の履歴 ----
        var items = new Dictionary<MeasurementItemId, PortableRow>();
        foreach (var row in reader.Rows(MeasurementItem))
        {
            if (!items.TryAdd(row.Id<MeasurementItemId>("id"), row))
            {
                throw row.Violation("id", "value.duplicate");
            }

            _ = Numeric2(row, "rangeLow");
            _ = Numeric2(row, "rangeHigh");
        }

        foreach (var row in reader.Rows(MeasurementItemChange))
        {
            if (!items.ContainsKey(row.Id<MeasurementItemId>("itemId")))
            {
                throw row.Violation("itemId", "reference.missing");
            }

            // 項目を作る・変えるのは管理者だけ（PreinterviewEndpoints の settings.update）。
            staffUses.Add((row, "changedBy", new PortableStaffUse(row.Id<StaffId>("changedBy"), At(row.Timestamp("changedAt")), Operation.SettingsUpdate)));
        }

        // ---- 予診と受付・患者の組（14節の表の1行目） ----
        var preinterviews = new Dictionary<PreinterviewId, PreinterviewEntry>();
        foreach (var row in reader.Rows(Preinterview))
        {
            var entry = new PreinterviewEntry(row, row.Id<PreinterviewId>("id"), row.Id<PatientId>("patientId"), row.Id<EncounterId>("encounterId"), row.Id<StaffId>("createdBy"));
            if (!preinterviews.TryAdd(entry.Id, entry))
            {
                throw row.Violation("id", "value.duplicate");
            }

            staffUses.Add((row, "createdBy", new PortableStaffUse(entry.CreatedBy, At(row.Timestamp("createdAt")), Operation.PreinterviewHeightWeightRecord)));
        }

        var facts = await encounterCheck.GetAsync(preinterviews.Values.Select(p => p.Encounter).ToList(), cancellationToken);
        foreach (var p in preinterviews.Values)
        {
            if (!facts.TryGetValue(p.Encounter, out var fact))
            {
                throw p.Row.Violation("encounterId", "reference.missing");
            }

            // 予診の患者は、受付の患者と同じ（通常の書き込みは、予診の患者を受付から写す。6.2 の1）。
            if (fact.Patient != p.Patient)
            {
                throw p.Row.Violation("patientId", "reference.patient_mismatch");
            }
        }

        PreinterviewEntry RequirePreinterview(PortableRow row)
        {
            var p = preinterviews.TryGetValue(row.Id<PreinterviewId>("preinterviewId"), out var found) ? found : throw row.Violation("preinterviewId", "reference.missing");
            if (row.Id<PatientId>("patientId") != p.Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            if (row.Id<EncounterId>("encounterId") != p.Encounter)
            {
                throw row.Violation("encounterId", "reference.patient_mismatch");
            }

            return p;
        }

        // ---- 版：測った日、書いた職員（14節の表の2〜4行目） ----
        var versions = new Dictionary<PreinterviewVersionId, VersionEntry>();
        foreach (var row in reader.Rows(PreinterviewVersion))
        {
            var p = RequirePreinterview(row);
            var version = new VersionEntry(row, row.Id<PreinterviewVersionId>("id"), p.Id, row.Number32("versionNumber"), row.Id<StaffId>("recordedBy"),
                row.Timestamp("recordedAt"), row.NullableText("interview"));
            if (!versions.TryAdd(version.Id, version))
            {
                throw row.Violation("id", "value.duplicate");
            }

            // 測った日時の日付（Asia/Tokyo）は受付の診療日（6.2 の5）。
            if (RecordStore.ServiceDateOf(At(row.Timestamp("measuredAt"))) != facts[p.Encounter].ServiceDate)
            {
                throw row.Violation("measuredAt", "records.preinterview_measured_at_outside_service_date");
            }

            // 訂正できるのは書いた職員だけ（6.3）。版1も、予診を作った職員が書く。
            if (version.RecordedBy != p.CreatedBy)
            {
                throw row.Violation("recordedBy", "records.preinterview_recorded_by_not_author");
            }
        }

        foreach (var row in reader.Rows(PreinterviewMeasurement))
        {
            var version = versions.TryGetValue(row.Id<PreinterviewVersionId>("versionId"), out var found) ? found : throw row.Violation("versionId", "reference.missing");
            if (row.Id<PatientId>("patientId") != preinterviews[version.Preinterview].Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            var item = row.Id<MeasurementItemId>("itemId");
            if (!items.ContainsKey(item))
            {
                throw row.Violation("itemId", "reference.missing");
            }

            if (Numeric2(row, "value") is null)
            {
                throw row.Violation("value", "value.required");
            }

            _ = Numeric2(row, "rangeLow");
            _ = Numeric2(row, "rangeHigh");
            version.Measurements.Add((row, item));
        }

        // 版の中身に要る操作（6.2 の4）：身長・体重の標準の項目だけで聞き取りがなければ preinterview.record.height_weight、それ以外は preinterview.record。
        Operation RequiredOf(VersionEntry v) =>
            v.Interview is null && v.Measurements.All(m => MeasurementCodes.IsHeightOrWeight(items[m.Item].NullableText("standardKind")))
                ? Operation.PreinterviewHeightWeightRecord
                : Operation.PreinterviewRecord;

        foreach (var v in versions.Values)
        {
            if (v.Interview is null && v.Measurements.Count == 0)
            {
                throw v.Row.Violation("interview", "records.preinterview_empty");
            }

            staffUses.Add((v.Row, "recordedBy", new PortableStaffUse(v.RecordedBy, At(v.RecordedAt), RequiredOf(v))));
        }

        // どの予診にも版1がある（作成は予診と版1を同じトランザクションで書く）。番号の続き方は DB の制約が守る。
        if (preinterviews.Values.FirstOrDefault(p => !versions.Values.Any(v => v.Preinterview == p.Id && v.Number == 1)) is { } withoutVersion)
        {
            throw withoutVersion.Row.Violation("id", "records.preinterview_without_version");
        }

        VersionEntry Latest(PreinterviewId id) => versions.Values.Where(v => v.Preinterview == id).MaxBy(v => v.Number)!;

        // ---- 取消：取消した職員は書いた職員、取消の後に版がない（14節の表の4行目、6.4） ----
        var voidings = new Dictionary<PreinterviewId, PortableRow>();
        foreach (var row in reader.Rows(PreinterviewVoiding))
        {
            var p = RequirePreinterview(row);
            if (!voidings.TryAdd(p.Id, row))
            {
                throw row.Violation("preinterviewId", "value.duplicate");
            }

            var voidedBy = row.Id<StaffId>("voidedBy");
            if (voidedBy != p.CreatedBy)
            {
                throw row.Violation("voidedBy", "records.preinterview_voided_by_not_author");
            }

            var latest = Latest(p.Id);
            var voidedAt = row.Timestamp("voidedAt");
            if (latest.RecordedAt > voidedAt)
            {
                throw latest.Row.Violation("recordedAt", "records.preinterview_corrected_after_void");
            }

            // 取消に要る操作は、今の版の中身に要る操作（6.4）。
            staffUses.Add((row, "voidedBy", new PortableStaffUse(voidedBy, At(voidedAt), RequiredOf(latest))));
        }

        // 取り消した受付には、生きている予診がない（6.7。予診が残る受付は取り消せない）。
        if (preinterviews.Values.FirstOrDefault(p => facts[p.Encounter].Cancelled && !voidings.ContainsKey(p.Id)) is { } onCancelled)
        {
            throw onCancelled.Row.Violation("encounterId", "records.preinterview_on_cancelled_encounter");
        }

        // ---- 職員の実在と時点の職種（(A)(B)） ----
        await staffCheck.RequireAllAsync(staffUses, cancellationToken);

        // 記録した職種は、時点の職種から 5.3 の規則で決まる値（看護師 → 医師 → 管理栄養士の順。PreinterviewStore.ProfessionAsync と同じ）。
        // 時計のずれの幅の中の職種の組を1つずつ見て、その版に要る操作を許す組だけから決める（tenant-import-retry.md 7.2節。絞らないと、許さない組が最後の「管理栄養士」に落ちる）。
        var ordered = versions.Values.ToList();
        var professionMatches = await staffCheck.AnyRoleSetAsync([.. ordered.Select(v => new PortableRoleSetUse(
            v.RecordedBy, At(v.RecordedAt), v.Row.Source("recordedProfession", ProfessionMismatchRule),
            set => set.Allows(RequiredOf(v)) && string.Equals(v.Row.Text("recordedProfession"), ProfessionOf(set), StringComparison.Ordinal)))], cancellationToken);
        for (var i = 0; i < ordered.Count; i++)
        {
            if (!professionMatches[i])
            {
                throw ordered[i].Row.Violation("recordedProfession", ProfessionMismatchRule);
            }
        }

        static string ProfessionOf(PortableRoleSet set) =>
            set.Allows(Operation.NursingRecordWrite) ? RecordKinds.Nurse : set.Allows(Operation.PhysicianRecordWrite) ? RecordKinds.Physician : RecordKinds.Dietitian;

        // ---- 遷移 preinterview_recorded の出どころ（14節の表の5行目。billing_submitted の (w) と同じ形） ----
        foreach (var transition in await encounterCheck.GetPreinterviewRecordedTransitionsAsync(cancellationToken))
        {
            if (transition.Source is not { } source || !versions.TryGetValue(new PreinterviewVersionId(source.Value), out var version) || version.Number != 1
                || preinterviews[version.Preinterview].Encounter != transition.Encounter)
            {
                throw new PortableImportException(StatusChangePath, null, "sourceId", "records.status_source_mismatch");
            }

            if (transition.ChangedBy != version.RecordedBy)
            {
                throw new PortableImportException(StatusChangePath, null, "changedBy", "records.status_changed_by_mismatch");
            }
        }

        // ---- 入れる（外部キーの向き：項目 → 履歴 → 予診 → 版（番号の順）→ 測定値 → 取消）。項目の単位・桁と範囲の確かめの印は DB の制約が守る ----
        foreach (var (id, row) in items.OrderBy(i => i.Key.Value))
        {
            await Exec("""
                INSERT INTO records.measurement_item
                  (id, tenant_id, code, standard_kind, name, unit, decimal_places, range_low, range_high, display_order, active, revision)
                VALUES (@id, @tenant, @code, @kind, @name, @unit, @places, @low, @high, @order, @active, @revision)
                """, cancellationToken, ("id", id.Value), ("code", row.Text("code")), ("kind", row.NullableText("standardKind")), ("name", row.Text("name")),
                ("unit", row.Text("unit")), ("places", row.Number16("decimalPlaces")), ("low", Numeric2(row, "rangeLow")), ("high", Numeric2(row, "rangeHigh")),
                ("order", row.Number32("displayOrder")), ("active", row.Bool("active")), ("revision", row.Number32("revision")));
        }

        foreach (var row in reader.Rows(MeasurementItemChange))
        {
            await Exec("""
                INSERT INTO records.measurement_item_change
                  (id, tenant_id, item_id, kind, name, range_low, range_high, display_order, active, revision, changed_at, changed_by)
                VALUES (@id, @tenant, @item, @kind, @name, @low, @high, @order, @active, @revision, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("item", row.Uuid("itemId")), ("kind", row.Text("kind")), ("name", row.Text("name")),
                ("low", Numeric2(row, "rangeLow")), ("high", Numeric2(row, "rangeHigh")), ("order", row.Number32("displayOrder")), ("active", row.Bool("active")),
                ("revision", row.Number32("revision")), ("at", row.Timestamp("changedAt")), ("by", row.Uuid("changedBy")));
        }

        foreach (var p in preinterviews.Values.OrderBy(p => p.Id.Value))
        {
            await Exec("""
                INSERT INTO records.preinterview (id, tenant_id, patient_id, encounter_id, created_by, created_at, create_request_id)
                VALUES (@id, @tenant, @patient, @encounter, @by, @at, @request)
                """, cancellationToken, ("id", p.Id.Value), ("patient", p.Patient.Value), ("encounter", p.Encounter.Value), ("by", p.CreatedBy.Value),
                ("at", p.Row.Timestamp("createdAt")), ("request", p.Row.Uuid("createRequestId")));

            foreach (var v in versions.Values.Where(v => v.Preinterview == p.Id).OrderBy(v => v.Number))
            {
                var row = v.Row;
                await Exec("""
                    INSERT INTO records.preinterview_version
                      (id, tenant_id, preinterview_id, patient_id, encounter_id, version_number, previous_version_number, measured_at, interview, correction_reason,
                       recorded_at, recorded_by, recorded_profession, request_id)
                    VALUES (@id, @tenant, @preinterview, @patient, @encounter, @number, @previous, @measured, @interview, @reason, @at, @by, @profession, @request)
                    """, cancellationToken, ("id", v.Id.Value), ("preinterview", p.Id.Value), ("patient", p.Patient.Value), ("encounter", p.Encounter.Value),
                    ("number", v.Number), ("previous", NullableNumber(row, "previousVersionNumber")), ("measured", row.Timestamp("measuredAt")),
                    ("interview", v.Interview), ("reason", row.NullableText("correctionReason")), ("at", v.RecordedAt), ("by", v.RecordedBy.Value),
                    ("profession", row.Text("recordedProfession")), ("request", row.Uuid("requestId")));

                foreach (var (m, item) in v.Measurements)
                {
                    await Exec("""
                        INSERT INTO records.preinterview_measurement
                          (id, tenant_id, version_id, patient_id, item_id, unit, decimal_places, value, range_low, range_high, out_of_range_confirmed)
                        VALUES (@id, @tenant, @version, @patient, @item, @unit, @places, @value, @low, @high, @confirmed)
                        """, cancellationToken, ("id", m.Uuid("id")), ("version", v.Id.Value), ("patient", p.Patient.Value), ("item", item.Value),
                        ("unit", m.Text("unit")), ("places", m.Number16("decimalPlaces")), ("value", Numeric2(m, "value")), ("low", Numeric2(m, "rangeLow")),
                        ("high", Numeric2(m, "rangeHigh")), ("confirmed", m.Bool("outOfRangeConfirmed")));
                }
            }

            if (voidings.TryGetValue(p.Id, out var voiding))
            {
                await Exec("""
                    INSERT INTO records.preinterview_voiding (id, tenant_id, preinterview_id, patient_id, encounter_id, reason, voided_at, voided_by, request_id)
                    VALUES (@id, @tenant, @preinterview, @patient, @encounter, @reason, @at, @by, @request)
                    """, cancellationToken, ("id", voiding.Uuid("id")), ("preinterview", p.Id.Value), ("patient", p.Patient.Value), ("encounter", p.Encounter.Value),
                    ("reason", voiding.Text("reason")), ("at", voiding.Timestamp("voidedAt")), ("by", voiding.Id<StaffId>("voidedBy").Value),
                    ("request", voiding.Uuid("requestId")));
            }
        }
    }

    /// <summary>numeric(8,2) の値（小数点以下2桁の10進の文字列）。null は null。形が違えば value.not_decimal。</summary>
    private static decimal? Numeric2(PortableRow row, string field)
    {
        var text = row.NullableText(field);
        if (text is null)
        {
            return null;
        }

        return Numeric2Pattern().IsMatch(text)
            ? decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)
            : throw row.Violation(field, "value.not_decimal");
    }
}
