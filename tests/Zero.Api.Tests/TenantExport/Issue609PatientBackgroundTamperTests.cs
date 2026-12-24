using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 患者の背景の、細工した書き出しを拒む受入試験（#609、リスクA）。docs/specs/tenant-export.md 30.4 の (A)〜(F) の規則と、30.8 の PB-5 の表。
/// どの細工も、件数とハッシュ値を直して目録の確かめを通した上で、決まった符号で拒まれ、どの表にも行が増えず、出力に記録の値も ID も出ないことを確かめる。
/// 符号が2つ以上ありうる細工（知らない changeKind・eventKind・status、版1の endedPeriod など）と、JSON で書けない対になっていないサロゲートは入れていない。
/// </summary>
[Trait("Issue", "609")]
[Trait("Status", "Pending")]
[Trait("Req", "PB-5")]
public sealed class Issue609PatientBackgroundTamperTests : Issue609PatientBackgroundExportTestBase
{
    private const string Mismatch = "reference.patient_mismatch";
    private const string Missing = "reference.missing";
    private const string SectionMismatch = "patients.background_section_mismatch";
    private const string Duplicate = "value.duplicate";
    private const string WithoutVersions = "patients.background_without_versions";
    private const string VersionSequence = "patients.background_version_sequence_broken";
    private const string VersionTransition = "patients.background_version_transition_invalid";
    private const string Carried = "patients.background_carried_content_changed";
    private const string StateSequence = "patients.background_state_sequence_broken";
    private const string StateEvent = "patients.background_state_event_invalid";
    private const string Ledger = "patients.background_ledger_mismatch";
    private const string Invalid = "value.invalid";
    private const string RoleNotHeld = "role.not_held_at_time";

    private static readonly string[] MovedKeys = ["id", "eventKind", "recordedAt", "recordedBy"];

    private static string NewId() => Guid.NewGuid().ToString();

    /// <summary>細工した後の、条件に合う行（1つ）の場所。</summary>
    private static List<(string File, int Line)> LineOf(string folder, string file, Func<JsonObject, bool> of)
    {
        var index = RowsOf(folder, file).FindIndex(r => of(r));
        Assert.True(index >= 0, $"{file} に照らす行がない（試験の誤り）");
        return [(file, index + 1)];
    }

    private async Task RunTampersAsync(Func<Scene, Tamper[]> tampers)
    {
        var s = await SeedAsync();
        await AssertEachRefusedAsync(await ExportWithBackgroundAsync(s.C.Tenant), s.C.Tenant.Id, tampers(s));
    }

    // ======================= (A) 参照と患者の組 =======================

    [Fact]
    [Trait("Hazard", "HZ-402")]
    public Task PB5_A_row_moved_alone_to_another_patient_is_refused() => RunTampersAsync(s =>
    [
        new("件の患者だけ", Mismatch, f => { Edit(f, EntryFile, r => (string?)r["id"] == s.Lone.Id, r => r["patientId"] = s.P2); return AnyLine; }),
        new("アレルギーの版の患者だけ", Mismatch, f => Edit(f, AllergyFile, VersionOf(s.Lone, 1), r => r["patientId"] = s.P2)),
        new("既往歴の版の患者だけ", Mismatch, f => Edit(f, HistoryFile, VersionOf(s.H1, 3), r => r["patientId"] = s.P2)),
        new("他院の処方薬の版の患者だけ", Mismatch, f => Edit(f, OutsideFile, VersionOf(s.M3, 2), r => r["patientId"] = s.P2)),
        new("件を指す台帳の行の患者だけ", Mismatch, f => Edit(f, LedgerFile, LedgerOf(s.Lone, "entry_created"), r => r["patientId"] = s.P2)),
    ]);

    [Fact]
    [Trait("Hazard", "HZ-402")]
    public Task PB5_A_reference_to_nothing_in_the_export_is_refused() => RunTampersAsync(s =>
    [
        new("件・版・台帳の患者をそろえてない ID に", Missing, f => { var id = NewId(); return EditWhole(f, s.Lone, (_, r) => r["patientId"] = id); }),
        new("アレルギーの版の件", Missing, f => Edit(f, AllergyFile, VersionOf(s.A, 2), r => r["entryId"] = NewId())),
        new("既往歴の版の件", Missing, f => Edit(f, HistoryFile, VersionOf(s.H1, 2), r => r["entryId"] = NewId())),
        new("他院の処方薬の版の件", Missing, f => Edit(f, OutsideFile, VersionOf(s.M1, 2), r => r["entryId"] = NewId())),
        new("台帳の行の件", Missing, f => Edit(f, LedgerFile, LedgerOf(s.Lone, "entry_created"), r => r["entryId"] = NewId())),
        new("「なし」の行の患者", Missing, f => Edit(f, LedgerFile, LedgerOf(s.P2, Drug, 1), r => r["patientId"] = NewId())),
        new("訂正の版の職員", Missing, f => Edit(f, AllergyFile, VersionOf(s.A, 2), r => r["recordedBy"] = NewId())),
        new("既往歴の変わりないの版の職員", Missing, f => Edit(f, HistoryFile, VersionOf(s.H1, 2), r => r["recordedBy"] = NewId())),
        new("他院の処方薬の訂正の版の職員", Missing, f => Edit(f, OutsideFile, VersionOf(s.M3, 2), r => r["recordedBy"] = NewId())),
        new("「なし」の行の職員", Missing, f => Edit(f, LedgerFile, LedgerOf(s.P2, Drug, 1), r => r["recordedBy"] = NewId())),
        new("件・版・台帳の職員をそろえてない ID に", Missing, f => { var id = NewId(); return EditWhole(f, s.Lone, (file, r) => r[file == EntryFile ? "createdBy" : "recordedBy"] = id); }),
    ]);

    [Fact]
    [Trait("Hazard", "HZ-402")]
    public Task PB5_A_section_that_differs_from_its_entry_and_a_repeated_id_are_refused() => RunTampersAsync(s =>
    [
        new("版の区分を薬から食物に", SectionMismatch, f => Edit(f, AllergyFile, VersionOf(s.Lone, 1), r => r["section"] = Food)),
        new("件の区分を薬から食物に", SectionMismatch, f => { Edit(f, EntryFile, r => (string?)r["id"] == s.Lone.Id, r => r["section"] = Food); return AnyLine; }),
        new("台帳の行の区分を薬から食物に", SectionMismatch, f => Edit(f, LedgerFile, LedgerOf(s.Lone, "entry_created"), r => r["section"] = Food)),
        new("requestId の重なり", Duplicate, f =>
        {
            Edit(f, EntryFile, r => (string?)r["id"] == s.B.Id, r => r["requestId"] = (string)s.A.Body["requestId"]!);
            return [.. new[] { s.A, s.B }.SelectMany(e => LineOf(f, EntryFile, r => (string?)r["id"] == e.Id))];
        }),
        new("件の ID の重なり", Duplicate, f =>
        {
            var (file, line) = AddCopy(f, EntryFile, r => (string?)r["id"] == s.A.Id, r => r["requestId"] = NewId()).Single();
            return [(file, line - 1), (file, line), (file, line + 1)];
        }),
        new("アレルギーの版の ID の重なり", Duplicate, f =>
        {
            Edit(f, AllergyFile, VersionOf(s.Lone, 1), r => r["id"] = s.B.FirstVersion);
            return [.. LineOf(f, AllergyFile, VersionOf(s.Lone, 1)), .. LineOf(f, AllergyFile, VersionOf(s.B, 1))];
        }),
        new("既往歴の版の ID の重なり", Duplicate, f =>
        {
            Edit(f, HistoryFile, VersionOf(s.H2, 1), r => r["id"] = s.H1.FirstVersion);
            return [.. LineOf(f, HistoryFile, VersionOf(s.H2, 1)), .. LineOf(f, HistoryFile, VersionOf(s.H1, 1))];
        }),
        new("他院の処方薬の版の ID の重なり", Duplicate, f =>
        {
            Edit(f, OutsideFile, VersionOf(s.M2, 1), r => r["id"] = s.M1.FirstVersion);
            return [.. LineOf(f, OutsideFile, VersionOf(s.M2, 1)), .. LineOf(f, OutsideFile, VersionOf(s.M1, 1))];
        }),
        new("台帳の行の ID の重なり", Duplicate, f =>
        {
            var other = (string)RowsOf(f, LedgerFile).Single(LedgerOf(s.P2, Drug, 1))["id"]!;
            Edit(f, LedgerFile, LedgerOf(s.P1, Drug, 1), r => r["id"] = other);
            return [.. LineOf(f, LedgerFile, LedgerOf(s.P1, Drug, 1)), .. LineOf(f, LedgerFile, LedgerOf(s.P2, Drug, 1))];
        }),
    ]);

    // ======================= (B) 件ごとの版の連なり =======================

    [Fact]
    [Trait("Hazard", "HZ-404")]
    public Task PB5_A_broken_chain_of_versions_is_refused() => RunTampersAsync(s =>
    [
        new("アレルギーの版を全部消す", WithoutVersions, f => { Remove(f, AllergyFile, r => (string?)r["entryId"] == s.A.Id); return AnyLine; }),
        new("既往歴の版を全部消す", WithoutVersions, f => { Remove(f, HistoryFile, r => (string?)r["entryId"] == s.H1.Id); return AnyLine; }),
        new("他院の処方薬の版を全部消す", WithoutVersions, f => { Remove(f, OutsideFile, r => (string?)r["entryId"] == s.M3.Id); return AnyLine; }),
        new("アレルギーの途中の版を消す", VersionSequence, f => { Remove(f, AllergyFile, VersionOf(s.A, 2)); return LineOf(f, AllergyFile, VersionOf(s.A, 3)); }),
        new("既往歴の途中の版を消す", VersionSequence, f => { Remove(f, HistoryFile, VersionOf(s.H1, 2)); return LineOf(f, HistoryFile, VersionOf(s.H1, 3)); }),
        new("他院の処方薬の途中の版を消す", VersionSequence, f => { Remove(f, OutsideFile, VersionOf(s.M1, 2)); return LineOf(f, OutsideFile, VersionOf(s.M1, 3)); }),
        new("取り消しの前の状態を偽る（服用中 → 服用終了）", VersionSequence, f => Edit(f, OutsideFile, VersionOf(s.M4, 2), r => r["prevStatus"] = "discontinued")),
        new("取り消した件の後に版を足す", VersionTransition, f => AddCopy(f, AllergyFile, VersionOf(s.B, 2), r => Next(r, "corrected", "active"))),
        new("取り消した既往歴に「変わりない」を足す", VersionTransition, f => AddCopy(f, HistoryFile, VersionOf(s.H2, 2), r => Next(r, "reconfirmed", "active"))),
        new("服用終了から服用中に戻す", VersionTransition, f => AddCopy(f, OutsideFile, VersionOf(s.M2, 2), r => Next(r, "corrected", "active"))),
    ]);

    /// <summary>写した版の行を、その次の版の行にする。</summary>
    private static void Next(JsonObject row, string changeKind, string status)
    {
        var version = (int)row["version"]!;
        row["id"] = NewId();
        row["prevVersion"] = version;
        row["prevStatus"] = (string)row["status"]!;
        row["version"] = version + 1;
        row["changeKind"] = changeKind;
        row["status"] = status;
        row["retractionReason"] = null;
    }

    [Fact]
    [Trait("Hazard", "HZ-404")]
    public Task PB5_Content_that_changed_in_a_version_that_only_carries_it_is_refused() => RunTampersAsync(s =>
    [
        new("アレルギーの取り消しの原因", Carried, f => Edit(f, AllergyFile, VersionOf(s.B, 2), r => r["cause"] = "別の原因")),
        new("アレルギーの取り消しの症状", Carried, f => Edit(f, AllergyFile, VersionOf(s.B, 2), r => r["symptom"] = null)),
        new("既往歴の取り消しの病名", Carried, f => Edit(f, HistoryFile, VersionOf(s.H2, 2), r => r["conditionName"] = "別の病名")),
        new("既往歴の取り消しの出どころ", Carried, f => Edit(f, HistoryFile, VersionOf(s.H2, 2), r => r["source"] = "self_report")),
        new("変わりないの病名", Carried, f => Edit(f, HistoryFile, VersionOf(s.H1, 2), r => r["conditionName"] = "別の病名")),
        // 変わりないの版の薬名を変えると、次の服用終了の版とも食い違う
        new("変わりないの薬名", Carried, f => [.. Edit(f, OutsideFile, VersionOf(s.M1, 2), r => r["drugName"] = "別の薬"), .. LineOf(f, OutsideFile, VersionOf(s.M1, 3))]),
        new("服用終了の用法", Carried, f => Edit(f, OutsideFile, VersionOf(s.M2, 2), r => r["dosage"] = "別の用法")),
        new("服用終了の後の訂正の endedPeriod", Carried, f => [.. Edit(f, OutsideFile, VersionOf(s.M1, 4), r => r["endedPeriod"] = "別の時期"), .. LineOf(f, OutsideFile, VersionOf(s.M1, 5))]),
        new("取り消しの endedPeriod", Carried, f => Edit(f, OutsideFile, VersionOf(s.M1, 5), r => r["endedPeriod"] = null)),
    ]);

    // ======================= (C) 区分の台帳 =======================

    [Fact]
    [Trait("Hazard", "HZ-401")]
    public Task PB5_A_broken_ledger_of_a_section_is_refused() => RunTampersAsync(s =>
    [
        new("途中の「変わりない」の行を消す", StateSequence, f => { Remove(f, LedgerFile, LedgerOf(s.P1, History, 2)); return LineOf(f, LedgerFile, LedgerOf(s.P1, History, 3)); }),
        new("「なし」の行を別の患者に付け替える", StateSequence, f =>
        {
            Edit(f, LedgerFile, LedgerOf(s.P1, Drug, 1), r => r["patientId"] = s.P3);
            Rewrite(f, LedgerFile, rows => Sort(LedgerFile, rows));
            return LineOf(f, LedgerFile, LedgerOf(s.P1, Drug, 2));
        }),
        new("前の件数を偽る（後の件数もそろえる）", StateSequence, f => Edit(f, LedgerFile, LedgerOf(s.B, "entry_retracted"), r =>
        {
            r["activeEntriesBefore"] = (int)r["activeEntriesBefore"]! + 1;
            r["activeEntriesAfter"] = (int)r["activeEntriesAfter"]! + 1;
        })),
        new("件数1の後の「なし」", StateEvent, f => AddCopy(f, LedgerFile, LedgerOf(s.P1, Food, 1), r => AfterLast(r, "none_confirmed", "self_report"))),
        new("アレルギーの「変わりない」", StateEvent, f => AddCopy(f, LedgerFile, LedgerOf(s.P2, Drug, 1), r => AfterLast(r, "none_reconfirmed", null))),
        new("既往歴の、効力を失った「なし」への「変わりない」", StateEvent, f => AddCopy(f, LedgerFile, LedgerOf(s.P4, History, 2), r => AfterLast(r, "none_reconfirmed", null))),
        new("「なし」の出どころを消す", StateEvent, f => Edit(f, LedgerFile, LedgerOf(s.P2, Drug, 1), r => r["source"] = null)),
    ]);

    /// <summary>写した台帳の行を、その次の、件を指さない行にする。</summary>
    private static void AfterLast(JsonObject row, string eventKind, string? source)
    {
        var version = (int)row["stateVersion"]!;
        row["id"] = NewId();
        row["prevStateVersion"] = version;
        row["prevEventKind"] = (string)row["eventKind"]!;
        row["activeEntriesBefore"] = (int)row["activeEntriesAfter"]!;
        row["activeEntriesAfter"] = 0;
        row["stateVersion"] = version + 1;
        row["eventKind"] = eventKind;
        row["entryId"] = null;
        row["source"] = source;
    }

    // ======================= (D) 件と台帳の対応 =======================

    [Fact]
    [Trait("Hazard", "HZ-401")]
    public Task PB5_Entries_hidden_behind_a_ledger_that_says_none_and_other_disagreements_are_refused() => RunTampersAsync(s =>
    [
        new("薬のアレルギーを残して、台帳を「なし」の1行に替える", Ledger, f => { Remove(f, LedgerFile, r => LedgerIn(r, s.P1, Drug) && (int)r["stateVersion"]! > 1); return AnyLine; }),
        new("既往歴を残して、台帳を「なし」と「変わりない」に替える", Ledger, f => { Remove(f, LedgerFile, r => LedgerIn(r, s.P1, History) && (int)r["stateVersion"]! > 2); return AnyLine; }),
        new("台帳を1行もなくす", Ledger, f => { Remove(f, LedgerFile, r => LedgerIn(r, s.P1, Food)); return AnyLine; }),
        new("取り消しの台帳だけを消す（最後の行）", Ledger, f => { Remove(f, LedgerFile, LedgerOf(s.B, "entry_retracted")); return AnyLine; }),
        new("服用終了の台帳だけを消す（最後の行）", Ledger, f => { Remove(f, LedgerFile, LedgerOf(s.M2, "entry_discontinued")); return AnyLine; }),
        new("台帳の行の件を、同じ区分の別の件に", Ledger, f => { Edit(f, LedgerFile, LedgerOf(s.Lone, "entry_created"), r => r["entryId"] = s.A.Id); return AnyLine; }),
        new("取り消しの台帳の件を、取り消していない件に", Ledger, f => { Edit(f, LedgerFile, LedgerOf(s.B, "entry_retracted"), r => r["entryId"] = s.Lone.Id); return AnyLine; }),
        new("作成の台帳の職員だけ", Ledger, f => { Edit(f, LedgerFile, LedgerOf(s.A, "entry_created"), r => r["recordedBy"] = Nurse(s)); return AnyLine; }),
        new("作成の台帳の日時だけ", Ledger, f => { Edit(f, LedgerFile, LedgerOf(s.A, "entry_created"), r => r["recordedAt"] = CreatedAt(f, s.Lone)); return AnyLine; }),
        new("件の職員だけ", Ledger, f => { Edit(f, EntryFile, r => (string?)r["id"] == s.A.Id, r => r["createdBy"] = Nurse(s)); return AnyLine; }),
        new("件の日時だけ", Ledger, f => { Edit(f, EntryFile, r => (string?)r["id"] == s.A.Id, r => r["createdAt"] = CreatedAt(f, s.Lone)); return AnyLine; }),
        new("版1の職員だけ", Ledger, f => { Edit(f, AllergyFile, VersionOf(s.A, 1), r => r["recordedBy"] = Nurse(s)); return AnyLine; }),
        new("取り消しの版の職員だけ", Ledger, f => { Edit(f, AllergyFile, VersionOf(s.B, 2), r => r["recordedBy"] = Nurse(s)); return AnyLine; }),
        new("取り消しの台帳の日時だけ", Ledger, f => { Edit(f, LedgerFile, LedgerOf(s.B, "entry_retracted"), r => r["recordedAt"] = CreatedAt(f, s.Lone)); return AnyLine; }),
        new("服用終了の台帳の職員だけ", Ledger, f => { Edit(f, LedgerFile, LedgerOf(s.M2, "entry_discontinued"), r => r["recordedBy"] = s.C.DoctorStaff.StaffId.ToString()); return AnyLine; }),
        new("同じ件の取り消しが作成より前に来る並び（件数の移り方は正しい）", Ledger, f =>
        {
            // P5 の薬：辛の作成 → 壬の作成 → 壬の取り消し を、辛の作成 → 壬の取り消し → 壬の作成 に並べ替える
            Rewrite(f, LedgerFile, rows =>
            {
                var created = rows.Single(LedgerOf(s.OrderB, "entry_created"));
                var retracted = rows.Single(LedgerOf(s.OrderB, "entry_retracted"));
                foreach (var key in MovedKeys)
                {
                    var (x, y) = ((string)created[key]!, (string)retracted[key]!);
                    created[key] = y;
                    retracted[key] = x;
                }

                (created["activeEntriesBefore"], created["activeEntriesAfter"]) = (1, 0);
                (retracted["prevEventKind"], retracted["activeEntriesBefore"], retracted["activeEntriesAfter"]) = ("entry_retracted", 0, 1);
                return rows;
            });
            return AnyLine;
        }),
    ]);

    private static bool LedgerIn(JsonObject row, string patient, string section) => (string?)row["patientId"] == patient && (string?)row["section"] == section;

    private static string Nurse(Scene s) => s.C.NurseStaff.StaffId.ToString();

    private static string CreatedAt(string folder, Entry entry) => (string)RowsOf(folder, EntryFile).Single(r => (string?)r["id"] == entry.Id)["createdAt"]!;

    // ======================= (E) 値の形 =======================

    private static Tamper Value(string file, Func<JsonObject, bool> of, string field, string what, string? value) =>
        new($"{field}：{what}", Invalid, f => Edit(f, file, of, r => r[field] = value));

    [Fact]
    public Task PB5_Text_that_no_screen_could_have_stored_is_refused() => RunTampersAsync(s =>
    [
        .. Required(AllergyFile, VersionOf(s.A, 3), "cause"),
        .. Required(HistoryFile, VersionOf(s.H1, 3), "conditionName"),
        .. Required(OutsideFile, VersionOf(s.M3, 2), "drugName"),
        .. Optional(AllergyFile, VersionOf(s.A, 3), "symptom", 1000),
        .. Optional(HistoryFile, VersionOf(s.H1, 3), "note", 1000),
        .. Optional(HistoryFile, VersionOf(s.H1, 3), "period", 100),
        .. Optional(OutsideFile, VersionOf(s.M3, 2), "dosage", 500),
        .. Optional(OutsideFile, VersionOf(s.M3, 2), "prescriberName", 200),
        .. Optional(OutsideFile, VersionOf(s.M2, 2), "endedPeriod", 100),
    ]);

    private static Tamper[] Required(string file, Func<JsonObject, bool> of, string field) => [.. Optional(file, of, field, 200), Value(file, of, field, "null", null)];

    private static Tamper[] Optional(string file, Func<JsonObject, bool> of, string field, int max) =>
    [
        Value(file, of, field, "上限より1文字長い", new string('長', max + 1)),
        Value(file, of, field, "空", ""),
        Value(file, of, field, "改行", "架空の行一\n架空の行二"),
        Value(file, of, field, "制御文字", "架空の\u0001文字"),
        Value(file, of, field, "書式の文字", "架空の\u202E文字"),
        Value(file, of, field, "前の半角空白", " 架空の前空白"),
        Value(file, of, field, "後ろの全角空白", "架空の後空白\u3000"),
    ];

    [Fact]
    public Task PB5_Codes_kinds_and_reasons_that_no_screen_could_have_stored_are_refused() => RunTampersAsync(s =>
    [
        .. Codes(AllergyFile, VersionOf(s.A, 3), "causeCodeSystem", "causeCode"),
        .. Codes(HistoryFile, VersionOf(s.H1, 3), "codeSystem", "code"),
        .. Codes(OutsideFile, VersionOf(s.M3, 2), "codeSystem", "code"),
        Value(HistoryFile, VersionOf(s.H1, 3), "source", "知らない符号", "kakuu_unknown_source"),
        Value(OutsideFile, VersionOf(s.M3, 2), "source", "知らない符号", "kakuu_unknown_source"),
        Value(LedgerFile, LedgerOf(s.P2, Drug, 1), "source", "知らない符号", "kakuu_unknown_source"),
        Value(LedgerFile, LedgerOf(s.P2, Drug, 1), "source", "アレルギーのなしに online_eligibility", "online_eligibility"),
        Value(OutsideFile, VersionOf(s.M3, 2), "prescriberKind", "知らない符号", "kakuu_unknown_kind"),
        Value(OutsideFile, VersionOf(s.M3, 2), "prescriberKind", "市販薬なのに処方元の名前がある", "otc_supplement"),
        Value(OutsideFile, VersionOf(s.M3, 2), "prescriberName", "医療機関なのに処方元の名前がない", null),
        Value(AllergyFile, VersionOf(s.B, 2), "retractionReason", "取り消しなのに理由がない", null),
        Value(AllergyFile, VersionOf(s.Lone, 1), "retractionReason", "取り消していないのに理由がある", "架空の理由"),
        Value(AllergyFile, VersionOf(s.B, 2), "retractionReason", "501文字", new string('由', 501)),
        Value(AllergyFile, VersionOf(s.B, 2), "retractionReason", "空", ""),
        Value(AllergyFile, VersionOf(s.B, 2), "retractionReason", "後ろの改行", "架空の理由の後改行\n"),
        Value(HistoryFile, VersionOf(s.H2, 2), "retractionReason", "前の空白", " 架空の理由の前空白"),
        Value(OutsideFile, VersionOf(s.M4, 2), "retractionReason", "制御文字", "架空の\u0001理由"),
    ]);

    private static Tamper[] Codes(string file, Func<JsonObject, bool> of, string system, string code) =>
    [
        new($"{file} のコードの2項目に値", Invalid, f => Edit(f, file, of, r => (r[system], r[code]) = ("urn:kakuu:codes", "KAKUU-CODE-1"))),
        Value(file, of, system, "片方だけ", "urn:kakuu:codes"),
        Value(file, of, code, "片方だけ", "KAKUU-CODE-1"),
    ];

    // ======================= (F) 職員 =======================

    [Fact]
    [Trait("Hazard", "HZ-303")]
    [Trait("Hazard", "HZ-407")]
    public Task PB5_A_recorder_without_the_right_role_at_that_time_is_refused() => RunTampersAsync(s =>
    [
        new("薬のアレルギーを管理栄養士に（件・版・台帳）", RoleNotHeld, f => ByStaff(f, s.Lone, s.C.DietitianStaff)),
        new("その他のアレルギーを管理栄養士に（件・版・台帳）", RoleNotHeld, f => ByStaff(f, s.OtherEntry, s.C.DietitianStaff)),
        new("食物アレルギーを医事職員に（件・版・台帳）", RoleNotHeld, f => ByStaff(f, s.FoodEntry, s.C.ClerkStaff)),
        new("既往歴を医事職員に（件・版・台帳）", RoleNotHeld, f => ByStaff(f, s.H1, s.C.ClerkStaff)),
        new("他院の処方薬を管理栄養士に（件・版・台帳）", RoleNotHeld, f => ByStaff(f, s.M2, s.C.DietitianStaff)),
        new("薬の訂正の版だけを管理栄養士に", RoleNotHeld, f => Edit(f, AllergyFile, VersionOf(s.A, 2), r => r["recordedBy"] = Id(s.C.DietitianStaff))),
        new("既往歴の「変わりない」の版だけを医事職員に", RoleNotHeld, f => Edit(f, HistoryFile, VersionOf(s.H1, 2), r => r["recordedBy"] = Id(s.C.ClerkStaff))),
        new("薬の「なし」を管理栄養士に", RoleNotHeld, f => Edit(f, LedgerFile, LedgerOf(s.P2, Drug, 1), r => r["recordedBy"] = Id(s.C.DietitianStaff))),
        new("既往歴の「なし」の「変わりない」を医事職員に", RoleNotHeld, f => Edit(f, LedgerFile, LedgerOf(s.P2, History, 2), r => r["recordedBy"] = Id(s.C.ClerkStaff))),
    ]);

    private static string Id(TestStaff staff) => staff.StaffId.ToString();

    private static List<(string File, int Line)> ByStaff(string folder, Entry entry, TestStaff staff) =>
        EditWhole(folder, entry, (file, r) => r[file == EntryFile ? "createdBy" : "recordedBy"] = Id(staff));
}
