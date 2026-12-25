using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Modules.Access;
using Zero.Modules.Patients.Background;

namespace Zero.Modules.Patients;

/// <summary>
/// 患者の背景の5表（件・アレルギーの版・既往歴の版・他院の処方薬の版・区分の台帳。docs/specs/tenant-export.md 30節、#609）。5表とも全列を書き出し、作り直す列はない。
/// 取り込みでは、行を1つも入れる前に 30.4 の (A)〜(E) を順に確かめ、(F) 職員は呼ぶ側がまとめて確かめる。値は出さない。
/// 件と台帳の対応 (D) は DB の制約が守らないので、ここが唯一の守りになる（外すと、件があるのに「なし（確認済み）」と読める台帳が入る）。
/// 版・台帳の列、符号、移り方を変えるときは、patient-background.md 4節・BackgroundModel と一緒にここも直す。
/// </summary>
internal sealed partial class PatientsPortableSection
{
    /// <summary>患者の背景の5表を足した形の版（tenant-export.md 5.4・30.6）。</summary>
    internal const int BackgroundSinceVersion = 31;

    /// <summary>形の版30以下の書き出し（患者の背景がない）。取り込みは0件で入れ、いつも知らせる（30.6）。</summary>
    internal const string BackgroundNotInExportRule = "patients.background_not_in_export";

    /// <summary>版・台帳の行の区分が、件の区分と違う。</summary>
    internal const string BackgroundSectionMismatchRule = "patients.background_section_mismatch";

    /// <summary>版のない件（件と版1は同時に作る）。</summary>
    internal const string BackgroundWithoutVersionsRule = "patients.background_without_versions";

    /// <summary>件ごとの版が1から欠けずに続かない・前の版の番号と状態が前の行と合わない。</summary>
    internal const string BackgroundVersionSequenceRule = "patients.background_version_sequence_broken";

    /// <summary>許されない移り方（取り消した件の後の版、服用終了から服用中への戻しなど）。</summary>
    internal const string BackgroundVersionTransitionRule = "patients.background_version_transition_invalid";

    /// <summary>内容を写すだけの版（変わりない・服用終了・取り消し）で中身が変わっている・服用終了の時期が、服用終了の版より後で変わっている。</summary>
    internal const string BackgroundCarriedContentRule = "patients.background_carried_content_changed";

    /// <summary>区分ごとの台帳が1から欠けずに続かない・前の行の写しが前の行と合わない。</summary>
    internal const string BackgroundStateSequenceRule = "patients.background_state_sequence_broken";

    /// <summary>台帳の出来事が区分・件数・件を指すか・出どころの決まりに合わない。</summary>
    internal const string BackgroundStateEventRule = "patients.background_state_event_invalid";

    /// <summary>件の版と台帳の出来事が対応しない（30.4 の (D)）。</summary>
    internal const string BackgroundLedgerMismatchRule = "patients.background_ledger_mismatch";

    private const string ReferenceMissing = "reference.missing";
    private const string PatientMismatch = "reference.patient_mismatch";
    private const string ValueDuplicate = "value.duplicate";

    private static readonly string[] BackgroundVersionFields =
        ["id", "patientId", "entryId", "section", "version", "changeKind", "status", "prevVersion", "prevStatus", "retractionReason", "recordedAt", "recordedBy"];

    internal static readonly PortableItemType BackgroundEntry = new("patients.background_entry", "patients/background_entry.ndjson",
        ["id", "patientId", "section", "requestId", "createdAt", "createdBy"], SinceFormatVersion: BackgroundSinceVersion);

    internal static readonly PortableItemType AllergyVersion = new("patients.allergy_entry_version", "patients/allergy_entry_version.ndjson",
        [.. BackgroundVersionFields, "cause", "causeCodeSystem", "causeCode", "symptom"], SinceFormatVersion: BackgroundSinceVersion);

    internal static readonly PortableItemType MedicalHistoryVersion = new("patients.medical_history_entry_version", "patients/medical_history_entry_version.ndjson",
        [.. BackgroundVersionFields, "conditionName", "period", "note", "codeSystem", "code", "source"], SinceFormatVersion: BackgroundSinceVersion);

    internal static readonly PortableItemType OutsideMedicationVersion = new("patients.outside_medication_entry_version", "patients/outside_medication_entry_version.ndjson",
        [.. BackgroundVersionFields, "drugName", "dosage", "prescriberKind", "prescriberName", "codeSystem", "code", "source", "endedPeriod"], SinceFormatVersion: BackgroundSinceVersion);

    internal static readonly PortableItemType BackgroundSectionEvent = new("patients.background_section_event", "patients/background_section_event.ndjson",
    [
        "id", "patientId", "section", "stateVersion", "eventKind", "entryId", "prevStateVersion", "prevEventKind", "activeEntriesBefore", "activeEntriesAfter",
        "source", "recordedAt", "recordedBy",
    ], SinceFormatVersion: BackgroundSinceVersion);

    /// <summary>
    /// 版の表1つの決まり。<paramref name="Transitions"/> は許す移り方（変更の種類、状態、前の状態。版1の前の状態は "none"。DB の ck_*_transition と同じ）、
    /// <paramref name="Texts"/> は文字の項目（上限と、必須か）、<paramref name="Codes"/> はまだ誰も書かないコードの項目（null だけを受ける）、
    /// <paramref name="Content"/> は内容を写すだけの版で前の版と同じでなければならない項目。
    /// </summary>
    private sealed record BackgroundVersionTable(
        PortableItemType ItemType, string[] Sections, HashSet<(string ChangeKind, string Status, string PrevStatus)> Transitions,
        (string Field, int Max, bool Required)[] Texts, string[] Codes, string[] Content, bool HasEndedPeriod = false);

    private static readonly BackgroundVersionTable AllergyTable = new(
        AllergyVersion, BackgroundSection.Allergies,
        [
            (EntryChange.Created, EntryChange.Active, "none"),
            (EntryChange.Corrected, EntryChange.Active, EntryChange.Active),
            (EntryChange.Retracted, EntryChange.Retracted, EntryChange.Active),
        ],
        [("cause", 200, true), ("symptom", 1000, false)], ["causeCodeSystem", "causeCode"], ["cause", "causeCodeSystem", "causeCode", "symptom"]);

    private static readonly BackgroundVersionTable MedicalHistoryTable = new(
        MedicalHistoryVersion, [BackgroundSection.MedicalHistory],
        [
            (EntryChange.Created, EntryChange.Active, "none"),
            (EntryChange.Corrected, EntryChange.Active, EntryChange.Active),
            (EntryChange.Reconfirmed, EntryChange.Active, EntryChange.Active),
            (EntryChange.Retracted, EntryChange.Retracted, EntryChange.Active),
        ],
        [("conditionName", 200, true), ("period", 100, false), ("note", 1000, false)], ["codeSystem", "code"], ["conditionName", "period", "note", "codeSystem", "code", "source"]);

    private static readonly BackgroundVersionTable OutsideMedicationTable = new(
        OutsideMedicationVersion, [BackgroundSection.OutsideMedication],
        [
            (EntryChange.Created, EntryChange.Active, "none"),
            (EntryChange.Corrected, EntryChange.Active, EntryChange.Active),
            (EntryChange.Reconfirmed, EntryChange.Active, EntryChange.Active),
            (EntryChange.Discontinued, EntryChange.Discontinued, EntryChange.Active),
            (EntryChange.Corrected, EntryChange.Discontinued, EntryChange.Discontinued),
            (EntryChange.Retracted, EntryChange.Retracted, EntryChange.Active),
            (EntryChange.Retracted, EntryChange.Retracted, EntryChange.Discontinued),
        ],
        [("drugName", 200, true), ("dosage", 500, false), ("prescriberName", 200, false), ("endedPeriod", 100, false)], ["codeSystem", "code"],
        ["drugName", "dosage", "prescriberKind", "prescriberName", "codeSystem", "code", "source"], HasEndedPeriod: true);

    private static readonly BackgroundVersionTable[] BackgroundVersionTables = [AllergyTable, MedicalHistoryTable, OutsideMedicationTable];

    private static readonly HashSet<string> BackgroundEventKinds = new(StringComparer.Ordinal)
    {
        SectionEventKind.EntryCreated, SectionEventKind.EntryRetracted, SectionEventKind.EntryDiscontinued, SectionEventKind.DiscontinuedEntryRetracted,
        SectionEventKind.NoneConfirmed, SectionEventKind.NoneReconfirmed,
    };

    private sealed record BackgroundEntryItem(PortableRow Row, PatientId Patient, string Section, DateTime At, StaffId By);

    private sealed record BackgroundVersionItem(
        BackgroundVersionTable Table, PortableRow Row, Guid Entry, string Section, int Version, string ChangeKind, string Status, DateTime At, StaffId By);

    private sealed record BackgroundEventItem(
        PortableRow Row, PatientId Patient, string Section, int StateVersion, string Kind, Guid? Entry, int After, DateTime At, StaffId By);

    /// <summary>確かめ終えた行。入れる順（件、件ごとに版の番号の順、患者・区分ごとに台帳の番号の順）に並べてある（前の行への外部キーのため）。</summary>
    private sealed record BackgroundRows(IReadOnlyList<BackgroundEntryItem> Entries, IReadOnlyList<BackgroundVersionItem> Versions, IReadOnlyList<BackgroundEventItem> Events);

    private async Task ExportBackgroundAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await Write(writer, BackgroundEntry, "SELECT id, patient_id, section, request_id, created_at, created_by FROM patients.background_entry WHERE tenant_id = @tenant ORDER BY id", cancellationToken);
        await Write(writer, AllergyVersion, """
            SELECT id, patient_id, entry_id, section, version, change_kind, status, prev_version, prev_status, retraction_reason, recorded_at, recorded_by,
                   cause, cause_code_system, cause_code, symptom
            FROM patients.allergy_entry_version WHERE tenant_id = @tenant ORDER BY entry_id, version
            """, cancellationToken);
        await Write(writer, MedicalHistoryVersion, """
            SELECT id, patient_id, entry_id, section, version, change_kind, status, prev_version, prev_status, retraction_reason, recorded_at, recorded_by,
                   condition_name, period, note, code_system, code, source
            FROM patients.medical_history_entry_version WHERE tenant_id = @tenant ORDER BY entry_id, version
            """, cancellationToken);
        await Write(writer, OutsideMedicationVersion, """
            SELECT id, patient_id, entry_id, section, version, change_kind, status, prev_version, prev_status, retraction_reason, recorded_at, recorded_by,
                   drug_name, dosage, prescriber_kind, prescriber_name, code_system, code, source, ended_period
            FROM patients.outside_medication_entry_version WHERE tenant_id = @tenant ORDER BY entry_id, version
            """, cancellationToken);
        // 区分は文字の列なので、並べ方が DB の照合順序で変わらないようにする（30.3）。
        await Write(writer, BackgroundSectionEvent, """
            SELECT id, patient_id, section, state_version, event_kind, entry_id, prev_state_version, prev_event_kind, active_entries_before, active_entries_after,
                   source, recorded_at, recorded_by
            FROM patients.background_section_event WHERE tenant_id = @tenant ORDER BY patient_id, section COLLATE "C", state_version
            """, cancellationToken);
    }

    /// <summary>患者の背景の確かめ（30.4 の (A)〜(E)。この順で、最初に反した行で拒む）。DB に触れない。(F) 職員は <paramref name="staffUses"/> に足す（呼ぶ側がまとめて確かめる）。</summary>
    private BackgroundRows ValidateBackground(IPortableReader reader, HashSet<PatientId> patients, List<(PortableRow Row, string Field, PortableStaffUse Use)> staffUses)
    {
        if (FormatVersionOf(reader) < BackgroundSinceVersion)
        {
            // 今までの書き出しは記録があっても黙って落としていて、古い目録からは元に記録があったかが分からないので、いつも知らせる（30.6）。
            _notices.Add(new PortableNotice(BackgroundEntry.Name, null, BackgroundNotInExportRule));
            return new BackgroundRows([], [], []);
        }

        // (A) 参照と患者の組、区分、重なり
        var entries = ReadBackgroundEntries(reader, patients);
        var versions = ReadBackgroundVersions(reader, entries);
        var events = ReadBackgroundEvents(reader, patients, entries);

        // (B) 件ごとの版の連なり
        var chains = versions.GroupBy(v => v.Entry).ToDictionary(g => g.Key, g => g.OrderBy(v => v.Version).ToList());
        foreach (var (id, entry) in entries)
        {
            CheckVersionChain(chains.TryGetValue(id, out var chain) ? chain : throw entry.Row.Violation("id", BackgroundWithoutVersionsRule));
        }

        // (C) 区分ごとの台帳
        var ledgers = events.GroupBy(e => (e.Patient, e.Section)).Select(g => g.OrderBy(e => e.StateVersion).ToList()).ToList();
        foreach (var ledger in ledgers)
        {
            CheckLedger(ledger);
        }

        // (D) 件と台帳の対応
        var eventsByEntry = events.Where(e => e.Entry is not null).ToLookup(e => e.Entry!.Value);
        foreach (var (id, entry) in entries)
        {
            CheckEntryAgainstLedger(entry, chains[id], eventsByEntry[id].OrderBy(e => e.StateVersion).ToList());
        }

        // (E) 値の形
        foreach (var version in versions)
        {
            CheckVersionValues(version);
        }

        foreach (var e in events.Where(e => e.Kind == SectionEventKind.NoneConfirmed))
        {
            Require(e.Row, "source", BackgroundSource.IsValid(e.Row.NullableText("source"), e.Section));
        }

        // (F) 職員：その行の日時の時点の職種で、区分の記録の操作を持つ
        staffUses.AddRange(entries.Values.Select(e => (e.Row, "createdBy", new PortableStaffUse(e.By, At(e.At), RecordOperation(e.Section)))));
        staffUses.AddRange(versions.Select(v => (v.Row, "recordedBy", new PortableStaffUse(v.By, At(v.At), RecordOperation(v.Section)))));
        staffUses.AddRange(events.Select(e => (e.Row, "recordedBy", new PortableStaffUse(e.By, At(e.At), RecordOperation(e.Section)))));

        return new BackgroundRows([.. entries.Values], [.. chains.Values.SelectMany(c => c)], [.. ledgers.SelectMany(l => l)]);
    }

    /// <summary>食物アレルギーだけは管理栄養士も記録する（patient-background.md 5.4）。</summary>
    private static Operation RecordOperation(string section) => section == BackgroundSection.AllergyFood ? Operation.FoodAllergyRecord : Operation.AllergyRecord;

    private static Dictionary<Guid, BackgroundEntryItem> ReadBackgroundEntries(IPortableReader reader, HashSet<PatientId> patients)
    {
        var entries = new Dictionary<Guid, BackgroundEntryItem>();
        var requests = new HashSet<Guid>();
        foreach (var row in reader.Rows(BackgroundEntry))
        {
            var patient = row.Id<PatientId>("patientId");
            if (!patients.Contains(patient))
            {
                throw row.Violation("patientId", ReferenceMissing);
            }

            var section = row.Text("section");
            Require(row, "section", BackgroundSection.All.Contains(section, StringComparer.Ordinal));
            if (!entries.TryAdd(row.Uuid("id"), new BackgroundEntryItem(row, patient, section, row.Timestamp("createdAt"), row.Id<StaffId>("createdBy"))))
            {
                throw row.Violation("id", ValueDuplicate);
            }

            if (!requests.Add(row.Uuid("requestId")))
            {
                throw row.Violation("requestId", ValueDuplicate);
            }
        }

        return entries;
    }

    private static List<BackgroundVersionItem> ReadBackgroundVersions(IPortableReader reader, Dictionary<Guid, BackgroundEntryItem> entries)
    {
        var versions = new List<BackgroundVersionItem>();
        foreach (var table in BackgroundVersionTables)
        {
            var ids = new HashSet<Guid>();
            foreach (var row in reader.Rows(table.ItemType))
            {
                var entryId = row.Uuid("entryId");
                var entry = entries.TryGetValue(entryId, out var found) ? found : throw row.Violation("entryId", ReferenceMissing);
                CheckSameEntry(row, entry);
                Require(row, "section", table.Sections.Contains(entry.Section, StringComparer.Ordinal)); // 版の表は区分で決まる（別の表の版を付けない）
                var changeKind = row.Text("changeKind");
                Require(row, "changeKind", table.Transitions.Any(t => t.ChangeKind == changeKind));
                var status = row.Text("status");
                Require(row, "status", table.Transitions.Any(t => t.Status == status));
                if (!ids.Add(row.Uuid("id")))
                {
                    throw row.Violation("id", ValueDuplicate);
                }

                versions.Add(new BackgroundVersionItem(table, row, entryId, entry.Section, row.Number32("version"), changeKind, status, row.Timestamp("recordedAt"), row.Id<StaffId>("recordedBy")));
            }
        }

        return versions;
    }

    private static List<BackgroundEventItem> ReadBackgroundEvents(IPortableReader reader, HashSet<PatientId> patients, Dictionary<Guid, BackgroundEntryItem> entries)
    {
        var events = new List<BackgroundEventItem>();
        var ids = new HashSet<Guid>();
        foreach (var row in reader.Rows(BackgroundSectionEvent))
        {
            var patient = row.Id<PatientId>("patientId");
            if (!patients.Contains(patient))
            {
                throw row.Violation("patientId", ReferenceMissing);
            }

            var section = row.Text("section");
            Require(row, "section", BackgroundSection.All.Contains(section, StringComparer.Ordinal));
            var entryId = row.NullableUuid("entryId");
            if (entryId is { } id)
            {
                CheckSameEntry(row, entries.TryGetValue(id, out var entry) ? entry : throw row.Violation("entryId", ReferenceMissing));
            }

            var kind = row.Text("eventKind");
            Require(row, "eventKind", BackgroundEventKinds.Contains(kind));
            if (!ids.Add(row.Uuid("id")))
            {
                throw row.Violation("id", ValueDuplicate);
            }

            events.Add(new BackgroundEventItem(row, patient, section, row.Number32("stateVersion"), kind, entryId, row.Number32("activeEntriesAfter"), row.Timestamp("recordedAt"), row.Id<StaffId>("recordedBy")));
        }

        return events;
    }

    /// <summary>件を指す行の患者と区分が、件と同じ（患者の取り違えの守り。DB の複合の外部キーでも止まるが、先に規則の符号で拒む）。</summary>
    private static void CheckSameEntry(PortableRow row, BackgroundEntryItem entry)
    {
        if (row.Id<PatientId>("patientId") != entry.Patient)
        {
            throw row.Violation("patientId", PatientMismatch);
        }

        if (row.Text("section") != entry.Section)
        {
            throw row.Violation("section", BackgroundSectionMismatchRule);
        }
    }

    /// <summary>(B) 1つの件の版（番号の順）。日時の前後は見ない（番号の順と逆になりうる。30.4 の「確かめないもの」）。</summary>
    private static void CheckVersionChain(List<BackgroundVersionItem> chain)
    {
        for (var i = 0; i < chain.Count; i++)
        {
            var (version, previous) = (chain[i], i == 0 ? null : chain[i - 1]);
            var row = version.Row;
            if (version.Version != i + 1)
            {
                throw row.Violation("version", BackgroundVersionSequenceRule);
            }

            if (row.NullableNumber("prevVersion") != previous?.Version)
            {
                throw row.Violation("prevVersion", BackgroundVersionSequenceRule);
            }

            if (row.NullableText("prevStatus") != previous?.Status)
            {
                throw row.Violation("prevStatus", BackgroundVersionSequenceRule);
            }

            if (!version.Table.Transitions.Contains((version.ChangeKind, version.Status, previous?.Status ?? "none")))
            {
                throw row.Violation("changeKind", BackgroundVersionTransitionRule);
            }

            if (previous is not null && version.ChangeKind is not EntryChange.Corrected)
            {
                if (version.Table.Content.FirstOrDefault(f => row.NullableText(f) != previous.Row.NullableText(f)) is { } changed)
                {
                    throw row.Violation(changed, BackgroundCarriedContentRule);
                }
            }

            // 服用終了の時期を入れるのは服用終了の版だけで、その後の版は写す。版1は null なので、服用中の版に時期が付くこともここで止まる。
            if (version.Table.HasEndedPeriod && version.ChangeKind != EntryChange.Discontinued
                && row.NullableText("endedPeriod") != previous?.Row.NullableText("endedPeriod"))
            {
                throw row.Violation("endedPeriod", BackgroundCarriedContentRule);
            }
        }
    }

    /// <summary>(C) 1人の患者の1つの区分の台帳（番号の順）。patient-background.md 4.5 の CHECK と自己参照の外部キーと同じ決まり。</summary>
    private static void CheckLedger(List<BackgroundEventItem> ledger)
    {
        for (var i = 0; i < ledger.Count; i++)
        {
            var (e, previous) = (ledger[i], i == 0 ? null : ledger[i - 1]);
            var row = e.Row;
            if (e.StateVersion != i + 1)
            {
                throw row.Violation("stateVersion", BackgroundStateSequenceRule);
            }

            if (row.NullableNumber("prevStateVersion") != previous?.StateVersion)
            {
                throw row.Violation("prevStateVersion", BackgroundStateSequenceRule);
            }

            if (row.NullableText("prevEventKind") != previous?.Kind)
            {
                throw row.Violation("prevEventKind", BackgroundStateSequenceRule);
            }

            if (row.NullableNumber("activeEntriesBefore") != previous?.After)
            {
                throw row.Violation("activeEntriesBefore", BackgroundStateSequenceRule);
            }

            var before = previous?.After ?? 0;
            var allowed = e.Kind switch
            {
                SectionEventKind.EntryCreated => e.After == before + 1,
                SectionEventKind.EntryRetracted => e.After == before - 1,
                SectionEventKind.EntryDiscontinued => e.After == before - 1 && e.Section == BackgroundSection.OutsideMedication,
                SectionEventKind.DiscontinuedEntryRetracted => e.After == before && e.Section == BackgroundSection.OutsideMedication,
                SectionEventKind.NoneConfirmed => e.After == 0 && before == 0,
                SectionEventKind.NoneReconfirmed => e.After == 0 && previous is not null && SectionEventKind.IsNone(previous.Kind) && !BackgroundSection.IsAllergy(e.Section),
                _ => false,
            };
            if (!allowed || e.After < 0)
            {
                throw row.Violation("eventKind", BackgroundStateEventRule);
            }

            if ((e.Entry is null) != SectionEventKind.IsNone(e.Kind))
            {
                throw row.Violation("entryId", BackgroundStateEventRule);
            }

            if (row.IsNull("source") == (e.Kind == SectionEventKind.NoneConfirmed))
            {
                throw row.Violation("source", BackgroundStateEventRule);
            }
        }
    }

    /// <summary>
    /// (D) 1つの件の版と、その件を指す台帳の出来事（番号の順）の対応。作成・服用終了・取り消しの版ごとに、決まった出来事がこの順でちょうど1つずつあり、
    /// 同じ操作の行は職員と日時が同じ（1つのトランザクションの now()）。版があって出来事がない向きも、出来事があって版がない向き
    /// （取り消しの版だけを抜くと、誤りとして取り消した薬が戻って見える）も拒む。
    /// </summary>
    private static void CheckEntryAgainstLedger(BackgroundEntryItem entry, List<BackgroundVersionItem> chain, List<BackgroundEventItem> events)
    {
        var expected = new List<(string Kind, BackgroundVersionItem Version)>();
        for (var i = 0; i < chain.Count; i++)
        {
            var kind = chain[i].ChangeKind switch
            {
                EntryChange.Created => SectionEventKind.EntryCreated,
                EntryChange.Discontinued => SectionEventKind.EntryDiscontinued,
                EntryChange.Retracted => chain[i - 1].Status == EntryChange.Discontinued ? SectionEventKind.DiscontinuedEntryRetracted : SectionEventKind.EntryRetracted,
                _ => null, // 訂正と「変わりない」は、台帳に行を作らない
            };
            if (kind is not null)
            {
                expected.Add((kind, chain[i]));
            }
        }

        if (events.Count != expected.Count)
        {
            throw entry.Row.Violation("id", BackgroundLedgerMismatchRule);
        }

        for (var i = 0; i < expected.Count; i++)
        {
            var (e, (kind, version)) = (events[i], expected[i]);
            if (e.Kind != kind)
            {
                throw e.Row.Violation("eventKind", BackgroundLedgerMismatchRule);
            }

            if (e.By != version.By || e.At != version.At)
            {
                throw e.Row.Violation(e.By != version.By ? "recordedBy" : "recordedAt", BackgroundLedgerMismatchRule);
            }
        }

        if (entry.By != chain[0].By || entry.At != chain[0].At)
        {
            throw entry.Row.Violation(entry.By != chain[0].By ? "createdBy" : "createdAt", BackgroundLedgerMismatchRule);
        }
    }

    /// <summary>(E) 版の値の形（通常の境界と同じ検査。保存の形で書かれていること）。服用中の版の endedPeriod は (B) で止まる。</summary>
    private static void CheckVersionValues(BackgroundVersionItem version)
    {
        var row = version.Row;
        foreach (var (field, max, required) in version.Table.Texts)
        {
            Require(row, field, row.NullableText(field) is { } text ? DemographicsInput.IsStoredText(text, max) : !required);
        }

        foreach (var field in version.Table.Codes)
        {
            Require(row, field, row.IsNull(field)); // 今のどの口も書かず、画面も出さない値。取り込みを別の入口にしない（30.4 の (E)）
        }

        var reason = row.NullableText("retractionReason");
        Require(row, "retractionReason", (reason is not null) == (version.Status == EntryChange.Retracted) && (reason is null || DemographicsInput.IsStoredReason(reason)));

        if (version.Table != AllergyTable)
        {
            Require(row, "source", BackgroundSource.IsValid(row.NullableText("source"), version.Section));
        }

        if (version.Table == OutsideMedicationTable)
        {
            var kind = row.NullableText("prescriberKind");
            Require(row, "prescriberKind", kind is "institution" or "otc_supplement");
            Require(row, "prescriberName", (kind == "institution") == !row.IsNull("prescriberName"));
        }
    }

    private static void Require(PortableRow row, string field, bool ok)
    {
        if (!ok)
        {
            throw row.Violation(field, ValueInvalid);
        }
    }

    /// <summary>件 → 版 → 台帳の順に入れる（前の版・前の行への外部キーのため、<see cref="BackgroundRows"/> の並びのまま）。日時・職員は書き出しの値で、now() に任せない。</summary>
    private async Task InsertBackgroundAsync(BackgroundRows rows, CancellationToken cancellationToken)
    {
        foreach (var entry in rows.Entries)
        {
            await Exec("""
                INSERT INTO patients.background_entry (id, tenant_id, patient_id, section, request_id, created_at, created_by)
                VALUES (@id, @tenant, @patient, @section, @request, @at, @by)
                """, cancellationToken, ("id", entry.Row.Uuid("id")), ("patient", entry.Patient.Value), ("section", entry.Section), ("request", entry.Row.Uuid("requestId")),
                ("at", entry.At), ("by", entry.By.Value));
        }

        foreach (var version in rows.Versions)
        {
            await InsertVersionAsync(version, cancellationToken);
        }

        foreach (var e in rows.Events)
        {
            await Exec("""
                INSERT INTO patients.background_section_event
                  (id, tenant_id, patient_id, section, state_version, event_kind, entry_id, prev_state_version, prev_event_kind, active_entries_before, active_entries_after,
                   source, recorded_at, recorded_by)
                VALUES (@id, @tenant, @patient, @section, @version, @kind, @entry, @prevVersion, @prevKind, @before, @after, @source, @at, @by)
                """, cancellationToken, ("id", e.Row.Uuid("id")), ("patient", e.Patient.Value), ("section", e.Section), ("version", e.StateVersion), ("kind", e.Kind),
                ("entry", e.Entry), ("prevVersion", NullableNumber32(e.Row, "prevStateVersion")), ("prevKind", e.Row.NullableText("prevEventKind")),
                ("before", NullableNumber32(e.Row, "activeEntriesBefore")), ("after", e.After), ("source", e.Row.NullableText("source")), ("at", e.At), ("by", e.By.Value));
        }
    }

    private Task InsertVersionAsync(BackgroundVersionItem version, CancellationToken cancellationToken)
    {
        var row = version.Row;
        (string Name, object? Value)[] common =
        [
            ("id", row.Uuid("id")), ("patient", row.Id<PatientId>("patientId").Value), ("entry", version.Entry), ("section", version.Section), ("version", version.Version),
            ("change", version.ChangeKind), ("status", version.Status), ("prevVersion", NullableNumber32(row, "prevVersion")), ("prevStatus", row.NullableText("prevStatus")),
            ("reason", row.NullableText("retractionReason")), ("at", version.At), ("by", version.By.Value),
        ];

        // コードの項目は (E) で null と確かめた。列は NULL のまま入る。
        if (version.Table == AllergyTable)
        {
            return Exec("""
                INSERT INTO patients.allergy_entry_version
                  (id, tenant_id, patient_id, entry_id, section, version, change_kind, status, prev_version, prev_status, retraction_reason, recorded_at, recorded_by, cause, symptom)
                VALUES (@id, @tenant, @patient, @entry, @section, @version, @change, @status, @prevVersion, @prevStatus, @reason, @at, @by, @cause, @symptom)
                """, cancellationToken, [.. common, ("cause", row.Text("cause")), ("symptom", row.NullableText("symptom"))]);
        }

        if (version.Table == MedicalHistoryTable)
        {
            return Exec("""
                INSERT INTO patients.medical_history_entry_version
                  (id, tenant_id, patient_id, entry_id, section, version, change_kind, status, prev_version, prev_status, retraction_reason, recorded_at, recorded_by,
                   condition_name, period, note, source)
                VALUES (@id, @tenant, @patient, @entry, @section, @version, @change, @status, @prevVersion, @prevStatus, @reason, @at, @by, @name, @period, @note, @source)
                """, cancellationToken,
                [.. common, ("name", row.Text("conditionName")), ("period", row.NullableText("period")), ("note", row.NullableText("note")), ("source", row.Text("source"))]);
        }

        return Exec("""
            INSERT INTO patients.outside_medication_entry_version
              (id, tenant_id, patient_id, entry_id, section, version, change_kind, status, prev_version, prev_status, retraction_reason, recorded_at, recorded_by,
               drug_name, dosage, prescriber_kind, prescriber_name, source, ended_period)
            VALUES (@id, @tenant, @patient, @entry, @section, @version, @change, @status, @prevVersion, @prevStatus, @reason, @at, @by,
                    @drug, @dosage, @prescriberKind, @prescriberName, @source, @ended)
            """, cancellationToken,
            [
                .. common, ("drug", row.Text("drugName")), ("dosage", row.NullableText("dosage")), ("prescriberKind", row.Text("prescriberKind")),
                ("prescriberName", row.NullableText("prescriberName")), ("source", row.Text("source")), ("ended", row.NullableText("endedPeriod")),
            ]);
    }

    private static int? NullableNumber32(PortableRow row, string field) => row.IsNull(field) ? null : row.Number32(field);
}
