using System.Data.Common;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

// 次回の目安の表の読み書き（docs/specs/next-visit-guide.md 5.2・6節、#539）。処方・検査の指示と同じく、作業の単位の接続とトランザクションで SQL を直に流す。
// 時刻は DB の now()。職員の列は ICurrentUser から入れる。医療機関の列は ITenantContext から入れ、行単位のセキュリティが照らす。

/// <summary>目安の同一性の行（受付ごとに1行。患者と診療日は受付から写す。5.3 の1）。</summary>
internal sealed record NextVisitGuideRow(Guid Id, Guid EncounterId, Guid PatientId, DateOnly ServiceDate);

/// <summary>目安の版の行（追記だけ）。</summary>
internal sealed record NextVisitGuideVersionRow(
    Guid Id, Guid GuideId, Guid PatientId, DateOnly BaseDate, int VersionNumber, string Kind, string? Basis, int? IntervalCount, DateOnly? TargetDate, string? Memo,
    string? RemovalCause, string? RemovalReason, Guid RequestId, DateTimeOffset RecordedAt, Guid RecordedBy)
{
    public bool IsSet => Kind == NextVisitGuideCodes.Set;
}

/// <summary>
/// 判定（6.7 の1）と前の目安の読み（7.1）に渡す、目安1つの今の版の要約。<see cref="NextVisitGuideSelection"/> が使う。
/// <paramref name="Kind"/> は <c>set</c>・<c>mixup</c>・<c>withdrawn</c>（取り除きは理由の種類で表す）。
/// </summary>
internal sealed record NextVisitGuideCandidate(
    Guid GuideId, Guid EncounterId, Guid PatientId, DateOnly BaseDate, string Kind, int VersionNumber, string? Basis, int? IntervalCount, DateOnly? TargetDate,
    bool HasMemo, DateTimeOffset RecordedAt, Guid RecordedBy);

/// <summary>次回の目安の符号（5.2節の CHECK と同じ一覧）。</summary>
internal static class NextVisitGuideCodes
{
    public const string Set = "set";
    public const string Removed = "removed";
    public const string Mixup = "mixup";
    public const string Withdrawn = "withdrawn";
    public const string Date = "date";
    public const string Weeks = "weeks";
    public const string Months = "months";

    /// <summary>今の版の種類（記録・取り違え・出さない）。</summary>
    public static string CurrentKind(string kind, string? removalCause) => kind == Set ? Set : removalCause ?? throw new InvalidOperationException("取り除きの版に理由の種類がありません。");
}

internal sealed class NextVisitGuideStore(PrescriptionStore db) : IEncounterRecordPresence
{
    public StaffId CurrentStaff => db.CurrentStaff;

    public Guid TenantId => db.TenantId;

    /// <summary>受付の取消の 409 の本文の種類（<see cref="IEncounterRecordPresence.RecordKind"/>）。</summary>
    public string RecordKind => "next_visit_guide";

    private static T? Nullable<T>(DbDataReader r, int i)
        where T : struct => r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);

    private static string? NullableString(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private const string VersionColumns =
        "v.id, v.guide_id, v.patient_id, v.base_date, v.version_number, v.kind, v.basis, v.interval_count, v.target_date, v.memo, v.removal_cause, v.removal_reason, " +
        "v.request_id, v.recorded_at, v.recorded_by";

    private static NextVisitGuideVersionRow MapVersion(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetFieldValue<DateOnly>(3), r.GetInt32(4), r.GetString(5), NullableString(r, 6),
            r.IsDBNull(7) ? null : r.GetInt16(7), Nullable<DateOnly>(r, 8), NullableString(r, 9), NullableString(r, 10), NullableString(r, 11), r.GetGuid(12),
            r.GetFieldValue<DateTimeOffset>(13), r.GetGuid(14));

    // ---- 目安と版 ----

    public async Task<NextVisitGuideRow?> GuideOfEncounterAsync(EncounterId encounter, CancellationToken ct) =>
        (await db.QueryAsync("SELECT id, encounter_id, patient_id, service_date FROM orders.next_visit_guide WHERE encounter_id = @e",
            r => new NextVisitGuideRow(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetFieldValue<DateOnly>(3)), ct, ("e", encounter.Value))).SingleOrDefault();

    public Task<List<NextVisitGuideVersionRow>> VersionsAsync(Guid guide, CancellationToken ct) =>
        db.QueryAsync($"SELECT {VersionColumns} FROM orders.next_visit_guide_version v WHERE v.guide_id = @g ORDER BY v.version_number", MapVersion, ct, ("g", guide));

    /// <summary>同じ職員の同じ requestId の版と、その目安（UNIQUE (tenant_id, recorded_by, request_id) で1つに決まる。6.2 の3）。</summary>
    public async Task<(NextVisitGuideRow Guide, NextVisitGuideVersionRow Version)?> VersionByRequestAsync(Guid requestId, CancellationToken ct)
    {
        var rows = await db.QueryAsync($"""
            SELECT g.id, g.encounter_id, g.patient_id, g.service_date, {VersionColumns}
            FROM orders.next_visit_guide_version v JOIN orders.next_visit_guide g ON g.tenant_id = v.tenant_id AND g.id = v.guide_id
            WHERE v.recorded_by = @by AND v.request_id = @q
            """, r => (new NextVisitGuideRow(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetFieldValue<DateOnly>(3)), MapVersionAt(r, 4)), ct,
            ("by", CurrentStaff.Value), ("q", requestId));
        return rows.Count == 0 ? null : rows[0];
    }

    private static NextVisitGuideVersionRow MapVersionAt(DbDataReader r, int o) =>
        new(r.GetGuid(o), r.GetGuid(o + 1), r.GetGuid(o + 2), r.GetFieldValue<DateOnly>(o + 3), r.GetInt32(o + 4), r.GetString(o + 5), NullableString(r, o + 6),
            r.IsDBNull(o + 7) ? null : r.GetInt16(o + 7), Nullable<DateOnly>(r, o + 8), NullableString(r, o + 9), NullableString(r, o + 10), NullableString(r, o + 11),
            r.GetGuid(o + 12), r.GetFieldValue<DateTimeOffset>(o + 13), r.GetGuid(o + 14));

    public Task<int> InsertGuideAsync(NextVisitGuideRow guide, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.next_visit_guide (id, tenant_id, encounter_id, patient_id, service_date, created_by)
            VALUES (@id, @t, @e, @p, @d, @by)
            """, ct, ("id", guide.Id), ("t", TenantId), ("e", guide.EncounterId), ("p", guide.PatientId), ("d", guide.ServiceDate), ("by", CurrentStaff.Value));

    /// <summary>版を足し、記録した時刻（DB の now()）を返す。番号・要求の一意に当たったら PostgresException（23505）。</summary>
    public async Task<DateTimeOffset> InsertVersionAsync(NextVisitGuideVersionRow v, int? previousVersionNumber, string? previousKind, CancellationToken ct) =>
        (await db.QueryAsync("""
            INSERT INTO orders.next_visit_guide_version (id, tenant_id, guide_id, patient_id, base_date, version_number, previous_version_number, previous_kind,
              kind, basis, interval_count, target_date, memo, removal_cause, removal_reason, request_id, recorded_by)
            VALUES (@id, @t, @g, @p, @b, @n, @pn, @pk, @k, @basis, @c, @td, @memo, @rc, @rr, @q, @by)
            RETURNING recorded_at
            """, r => r.GetFieldValue<DateTimeOffset>(0), ct,
            ("id", v.Id), ("t", TenantId), ("g", v.GuideId), ("p", v.PatientId), ("b", v.BaseDate), ("n", v.VersionNumber), ("pn", previousVersionNumber),
            ("pk", previousKind), ("k", v.Kind), ("basis", v.Basis), ("c", v.IntervalCount is int count ? (short)count : null), ("td", v.TargetDate), ("memo", v.Memo),
            ("rc", v.RemovalCause), ("rr", v.RemovalReason), ("q", v.RequestId), ("by", v.RecordedBy))).Single();

    // ---- 受付の取消（IEncounterRecordPresence。6.4） ----

    /// <summary>今の版が「記録」の目安があれば真（受付の取消を 409 encounter-has-records で拒む）。取り除いた目安は数えない。</summary>
    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await db.QueryAsync("""
            SELECT 1 FROM orders.next_visit_guide g
            JOIN orders.next_visit_guide_version v ON v.tenant_id = g.tenant_id AND v.guide_id = g.id
            WHERE g.encounter_id = @e AND v.kind = 'set'
              AND v.version_number = (SELECT max(m.version_number) FROM orders.next_visit_guide_version m WHERE m.tenant_id = g.tenant_id AND m.guide_id = g.id)
            """, r => r.GetInt32(0), cancellationToken, ("e", encounter.Value))).Count > 0;

    // ---- 受付一覧の要約（IEncounterOrderStateSource。6.5） ----

    /// <summary>受付ごとの、今の版が「記録」の目安の要約。記録の目安のない受付は含めない。</summary>
    public async Task<IReadOnlyDictionary<EncounterId, NextVisitGuideSummary>> SummariesAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        if (encounters.Count == 0)
        {
            return new Dictionary<EncounterId, NextVisitGuideSummary>();
        }

        var rows = await db.QueryAsync("""
            SELECT g.encounter_id, g.id, v.version_number, v.basis, v.interval_count, v.target_date, v.memo IS NOT NULL
            FROM orders.next_visit_guide g
            JOIN orders.next_visit_guide_version v ON v.tenant_id = g.tenant_id AND v.guide_id = g.id
            WHERE g.encounter_id = ANY(@e) AND v.kind = 'set'
              AND v.version_number = (SELECT max(m.version_number) FROM orders.next_visit_guide_version m WHERE m.tenant_id = g.tenant_id AND m.guide_id = g.id)
            """, r => (EncounterId.From(r.GetGuid(0)), new NextVisitGuideSummary(NextVisitGuideId.From(r.GetGuid(1)), r.GetInt32(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt16(4),
                r.GetFieldValue<DateOnly>(5), r.GetBoolean(6))), ct, ("e", encounters.Select(e => e.Value).Distinct().ToArray()));
        return rows.ToDictionary(x => x.Item1, x => x.Item2);
    }

    /// <summary>
    /// 受付ごとの「次回の検査あり」の数（6.5、REQ-512 の3）：その受付で確定して取消していない、timing = next_visit の検査の指示の数（今の確定版で数える）。
    /// 当たる指示のない受付は含めない。
    /// </summary>
    public async Task<IReadOnlyDictionary<EncounterId, int>> NextVisitLabCountsAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        if (encounters.Count == 0)
        {
            return new Dictionary<EncounterId, int>();
        }

        var rows = await db.QueryAsync("""
            SELECT o.encounter_id, count(DISTINCT o.id)
            FROM orders.lab_order o
            JOIN orders.lab_order_version v ON v.tenant_id = o.tenant_id AND v.lab_order_id = o.id
            JOIN orders.lab_order_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            WHERE o.encounter_id = ANY(@e) AND c.timing = 'next_visit'
              AND NOT EXISTS (SELECT 1 FROM orders.lab_order_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)
              AND NOT EXISTS (SELECT 1 FROM orders.lab_order_cancellation x WHERE x.tenant_id = v.tenant_id AND x.lab_order_id = v.lab_order_id)
            GROUP BY o.encounter_id
            """, r => (EncounterId.From(r.GetGuid(0)), checked((int)r.GetInt64(1))), ct, ("e", encounters.Select(e => e.Value).Distinct().ToArray()));
        return rows.ToDictionary(x => x.Item1, x => x.Item2);
    }

    // ---- 判定と前の目安の読みの材料（6.7 の1、7.1） ----

    private const string CandidateSelect = """
        SELECT g.id, g.encounter_id, g.patient_id, g.service_date, v.kind, v.removal_cause, v.version_number, v.basis, v.interval_count, v.target_date,
               v.memo IS NOT NULL, v.recorded_at, v.recorded_by
        FROM orders.next_visit_guide g
        JOIN orders.next_visit_guide_version v ON v.tenant_id = g.tenant_id AND v.guide_id = g.id
          AND v.version_number = (SELECT max(m.version_number) FROM orders.next_visit_guide_version m WHERE m.tenant_id = g.tenant_id AND m.guide_id = g.id)
        """;

    private static NextVisitGuideCandidate MapCandidate(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetFieldValue<DateOnly>(3), NextVisitGuideCodes.CurrentKind(r.GetString(4), NullableString(r, 5)), r.GetInt32(6),
            NullableString(r, 7), r.IsDBNull(8) ? null : r.GetInt16(8), Nullable<DateOnly>(r, 9), r.GetBoolean(10), r.GetFieldValue<DateTimeOffset>(11), r.GetGuid(12));

    /// <summary>医療機関のすべての目安の今の版（一覧。1回の照会。取り違え（mixup）の目安は判定に使わないので含めない）。</summary>
    public Task<List<NextVisitGuideCandidate>> AllCandidatesAsync(CancellationToken ct) =>
        db.QueryAsync($"{CandidateSelect} WHERE NOT (v.kind = 'removed' AND v.removal_cause = 'mixup')", MapCandidate, ct);

    /// <summary>1人の患者の目安の今の版（前の目安の読み。患者は照らした後の受付の患者。7.1 の「絞り」）。</summary>
    public Task<List<NextVisitGuideCandidate>> CandidatesOfPatientAsync(PatientId patient, CancellationToken ct) =>
        db.QueryAsync($"{CandidateSelect} WHERE g.patient_id = @p AND NOT (v.kind = 'removed' AND v.removal_cause = 'mixup')", MapCandidate, ct, ("p", patient.Value));

    /// <summary>DB の今の時刻。</summary>
    public Task<DateTimeOffset> NowAsync(CancellationToken ct) => db.NowAsync(ct);
}

/// <summary>
/// 「基にする目安」の選び方（docs/specs/next-visit-guide.md 6.7 の1。ADR-0051 の決定2）。一覧（6.8）と目安の読みの前の目安（7.1 の priorGuide）が、
/// この1つの関数を使う（規則を2か所に書かない。3.4 の C）。入力は、取り違え（mixup）の目安と、取り消した受付の目安を除いた後の、1人の患者の目安。
/// </summary>
internal static class NextVisitGuideSelection
{
    /// <summary>選んだ結果。<see cref="Guide"/> は基にする目安（「記録」）か、その日がすべて「出さない」のときはその日の最も新しい取り除き。どちらもなければ null。</summary>
    internal sealed record Choice(NextVisitGuideCandidate? Guide)
    {
        public bool IsSet => Guide?.Kind == NextVisitGuideCodes.Set;

        public bool IsWithdrawn => Guide?.Kind == NextVisitGuideCodes.Withdrawn;
    }

    /// <summary>
    /// 受付の診療日が最も新しい日の目安を見る。その日に「記録」が1つでもあれば、目安の日が早いもの（同じなら今の版を記録した時刻が新しいもの、
    /// それも同じなら目安の ID の順）。すべて「出さない」なら、その日の取り除きのうち記録した時刻が最も新しいもの（前の日に戻らない）。目安がなければ null。
    /// </summary>
    public static Choice Choose(IEnumerable<NextVisitGuideCandidate> candidates)
    {
        var list = candidates.Where(c => c.Kind != NextVisitGuideCodes.Mixup).ToList();
        if (list.Count == 0)
        {
            return new Choice(null);
        }

        var latestDay = list.Max(c => c.BaseDate);
        var day = list.Where(c => c.BaseDate == latestDay).ToList();
        var set = day.Where(c => c.Kind == NextVisitGuideCodes.Set)
            .OrderBy(c => c.TargetDate)
            .ThenByDescending(c => c.RecordedAt)
            .ThenBy(c => c.GuideId)
            .FirstOrDefault();
        if (set is not null)
        {
            return new Choice(set);
        }

        return new Choice(day.OrderByDescending(c => c.RecordedAt).ThenBy(c => c.GuideId).First());
    }

    /// <summary>
    /// 取り消した受付（見えない受付を含む）の目安を除く（#866、3.7）。<paramref name="liveEncounters"/> は、Reception の「取り消していない受付」の読みが返した受付。
    /// 受付の状態を読んだのは今の版が「出さない」の目安の受付だけなので、それ以外の目安はそのまま残す（「記録」は 5.3 の2 により取り消した受付に残らず、
    /// 取り違えは受付の状態によらず除かれている）。組み合わせは受付の ID を鍵にする（NV-22 の (f)）。
    /// </summary>
    public static IEnumerable<NextVisitGuideCandidate> WithoutCancelledEncounters(IEnumerable<NextVisitGuideCandidate> candidates, IReadOnlySet<EncounterId> liveEncounters) =>
        candidates.Where(c => c.Kind != NextVisitGuideCodes.Withdrawn || liveEncounters.Contains(EncounterId.From(c.EncounterId)));

    /// <summary>
    /// 取り消していない受付の読み（Reception）を1回呼び、渡していない受付の ID が返ってきたら使わずに止める（PR #873 のセキュリティの推奨3）。
    /// 渡すのは今の版が「出さない」の目安の受付だけ。渡す ID の集まりはログに出さない。作業の単位のトランザクションの中で呼ぶ。
    /// </summary>
    public static async Task<IReadOnlySet<EncounterId>> LiveWithdrawnEncountersAsync(
        INextVisitFacts facts, IReadOnlyCollection<NextVisitGuideCandidate> candidates, CancellationToken ct)
    {
        var asked = candidates.Where(c => c.Kind == NextVisitGuideCodes.Withdrawn).Select(c => EncounterId.From(c.EncounterId)).ToHashSet();
        var live = await facts.LiveEncountersAsync(asked, ct);
        if (!live.IsSubsetOf(asked))
        {
            throw new InvalidOperationException("取り消していない受付の読みが、渡していない受付を返しました。");
        }

        return live;
    }
}
