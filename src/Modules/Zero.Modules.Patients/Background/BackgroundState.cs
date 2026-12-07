using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Patients.Background;

/// <summary>
/// 1人の患者の、見える区分の件・版・台帳の行（docs/specs/patient-background.md 4.6節）。<see cref="LoadAsync"/> は1つの SQL 文で読むので、
/// READ COMMITTED でも台帳と件の版が同じ時点のものになる（2つの文に分けると、間にコミットされた別の書き込みで食い違って見える。PR #403 の R1）。
/// </summary>
internal sealed class BackgroundSnapshot
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true };

    public List<BackgroundEntryRow> Entries { get; set; } = [];

    public List<AllergyEntryVersionRow> Allergy { get; set; } = [];

    public List<MedicalHistoryEntryVersionRow> History { get; set; } = [];

    public List<OutsideMedicationEntryVersionRow> Outside { get; set; } = [];

    public List<SectionEventRow> Events { get; set; } = [];

    /// <summary>区分ごとのまとまり（<paramref name="sections"/> の順）。</summary>
    public IReadOnlyList<SectionView> Sections(IReadOnlyList<string> sections)
    {
        var versions = Allergy.Cast<BackgroundEntryVersionRow>().Concat(History).Concat(Outside).ToLookup(v => v.EntryId);
        return sections.Select(section => new SectionView(
            section,
            Events.Where(e => e.Section == section).OrderBy(e => e.StateVersion).ToList(),
            Entries.Where(e => e.Section == section).OrderBy(e => e.CreatedAt).ThenBy(e => e.Id)
                .Select(e => new EntryView(e, versions[e.Id].OrderBy(v => v.Version).ToList())).ToList())).ToList();
    }

    /// <summary>患者の、挙げた区分の行をすべて1つの文で読む（行単位のセキュリティで、いまの医療機関の行だけ）。</summary>
    public static async Task<BackgroundSnapshot> LoadAsync(PatientsDbContext db, PatientId patient, IReadOnlyList<string> sections, CancellationToken ct)
    {
        var p = patient.Value;
        var s = sections.ToArray();
        var text = await db.Database.SqlQuery<string>($"""
            SELECT json_build_object(
                'entries', coalesce((SELECT json_agg(row_to_json(x)) FROM patients.background_entry x WHERE x.patient_id = {p} AND x.section = ANY({s})), '[]'::json),
                'allergy', coalesce((SELECT json_agg(row_to_json(x)) FROM patients.allergy_entry_version x WHERE x.patient_id = {p} AND x.section = ANY({s})), '[]'::json),
                'history', coalesce((SELECT json_agg(row_to_json(x)) FROM patients.medical_history_entry_version x WHERE x.patient_id = {p} AND x.section = ANY({s})), '[]'::json),
                'outside', coalesce((SELECT json_agg(row_to_json(x)) FROM patients.outside_medication_entry_version x WHERE x.patient_id = {p} AND x.section = ANY({s})), '[]'::json),
                'events', coalesce((SELECT json_agg(row_to_json(x)) FROM patients.background_section_event x WHERE x.patient_id = {p} AND x.section = ANY({s})), '[]'::json)
            )::text AS "Value"
            """).SingleAsync(ct);
        return JsonSerializer.Deserialize<BackgroundSnapshot>(text, Json) ?? throw new InvalidOperationException("区分の行を読めませんでした。");
    }
}

/// <summary>件と、その版（古い順）。</summary>
internal sealed record EntryView(BackgroundEntryRow Entry, List<BackgroundEntryVersionRow> Versions)
{
    public BackgroundEntryVersionRow Current => Versions[^1];

    public string Status => Current.Status;

    /// <summary>最後に確かめた版（作成・訂正・変わりない。REQ-206 の7）。</summary>
    public BackgroundEntryVersionRow LastChecked =>
        Versions.Last(v => v.ChangeKind is EntryChange.Created or EntryChange.Corrected or EntryChange.Reconfirmed);
}

/// <summary>
/// 1つの区分の台帳と件（4.5節の「いまの状態の決め方」）。台帳の先頭の件数と、件の版から数えた有効な件の数が食い違えば
/// <see cref="Consistent"/> が偽（読む口は黙って状態を出さない。REQ-205 の10）。
/// </summary>
internal sealed record SectionView(string Section, List<SectionEventRow> Events, List<EntryView> Entries)
{
    public SectionEventRow? Head => Events.Count == 0 ? null : Events[^1];

    public int ActiveCount => Entries.Count(e => e.Versions.Count > 0 && e.Status == EntryChange.Active);

    public bool Consistent =>
        Entries.All(e => e.Versions.Count > 0 && e.Versions.Select((v, i) => v.Version == i + 1).All(x => x))
        && Events.Select((e, i) => e.StateVersion == i + 1).All(x => x)
        && (Head?.ActiveEntriesAfter ?? 0) == ActiveCount;

    /// <summary>区分の状態：present（有効な件がある）・none_confirmed・unconfirmed。</summary>
    public string State => Head switch
    {
        null => "unconfirmed",
        { ActiveEntriesAfter: > 0 } => "present",
        { } h when SectionEventKind.IsNone(h.EventKind) => "none_confirmed",
        _ => "unconfirmed",
    };

    /// <summary>効力のある「なし（確認済み）」の記録（先頭からさかのぼって最も近い none_confirmed）。効力がなければ null。</summary>
    public SectionEventRow? EffectiveNone =>
        State == "none_confirmed" ? Events.Last(e => e.EventKind == SectionEventKind.NoneConfirmed) : null;
}

/// <summary>アレルギーの分類1つの、まとめに使う状態。</summary>
internal sealed record CategoryState(string Category, string State, DateOnly? ConfirmedOn);

/// <summary>帯のまとめ（5.3節）。</summary>
internal sealed record AllergySummary(
    string Overall, IReadOnlyList<string> PresentCategories, IReadOnlyList<string> UnconfirmedCategories, IReadOnlyList<string> NoneConfirmedCategories, DateOnly? OldestConfirmedOn);

/// <summary>
/// アレルギーのまとめの規則（docs/specs/patient-background.md 5.3節、REQ-205 の9・13）。サーバーのこの1か所だけで決める純粋な関数。
/// 見える範囲の分類だけから決め、見えない分類があるときは患者全体の「なし（確認済み）」にしない。
/// </summary>
internal static class AllergySummaryRule
{
    public static AllergySummary Summarize(IReadOnlyList<CategoryState> visible, bool hasHidden)
    {
        ArgumentNullException.ThrowIfNull(visible);
        string[] Of(string state) => visible.Where(c => c.State == state).Select(c => c.Category).ToArray();
        var present = Of("present");
        var unconfirmed = Of("unconfirmed");
        var none = Of("none_confirmed");
        if (present.Length > 0)
        {
            return new AllergySummary("present", present, unconfirmed, none, null);
        }

        if (unconfirmed.Length > 0 || visible.Count == 0)
        {
            return new AllergySummary("unconfirmed", present, unconfirmed, none, null);
        }

        var oldest = visible.Min(c => c.ConfirmedOn);
        return new AllergySummary(hasHidden ? "none_confirmed_in_visible_scope" : "none_confirmed", present, unconfirmed, none, oldest);
    }
}
