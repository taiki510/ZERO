using System.Data.Common;

namespace Zero.Modules.Orders;

// 検査結果への対応の指示と記録の表の読み書き（docs/specs/lab-result-followups.md 5・6節、#536、ADR-0057）。状態は列に持たず、指示の事実（LabFollowUpFacts）と
// 記録の行から LabFollowUpState の1か所で決める（6.1）。訂正の印（6.6 の1）・取り込めていない訂正の印（6.6a の1）は、下の FactsSql の1か所の照会で決め、
// どちらも結び付けが生きている指示にだけ付く（取り消した結び付けでは照会が NULL を返す。S1・M1）。同じ検体の疑い（6.6b）は LabFollowUpSpecimenDoubt が決める。

/// <summary>対応の種類（5.1）。</summary>
internal sealed record LabFollowUpKindRow(Guid Id, string Code, string Name, string Handling, string AssigneeRole, bool Active, short DisplayOrder);

/// <summary>対応の記録の1行（5.3）。</summary>
internal sealed record LabFollowUpActionRow(Guid Id, Guid FollowUpId, Guid PatientId, string EntryKind, DateTimeOffset? OccurredAt, string? Method, string? Result,
    Guid? EncounterId, string? Note, Guid? RetractsActionId, bool? AfterUnlink, Guid RecordedBy, DateTimeOffset RecordedAt, Guid RequestId);

/// <summary>誰がいつ、なぜ（取消・取り下げ・確かめ）。</summary>
internal sealed record LabFollowUpEvent(DateTimeOffset At, Guid By, string? Reason);

/// <summary>訂正の印の材料（6.6 の1）。最新の値を変えた訂正と、根拠の確認にない今の値の項目の名前。印の有無は <see cref="LabFollowUpState"/> が決める。</summary>
internal sealed record LabFollowUpCorrection(Guid CorrectionId, DateTimeOffset ImportedAt, IReadOnlyList<string> ChangedItemNames, bool Acked);

/// <summary>取り込めていない訂正の印（6.6a の1）。値・氏名・届いた識別の欄は持たない。</summary>
internal sealed record LabFollowUpBlocked(DateTimeOffset LatestAt, string Reason, int Count, Guid LatestRejectionId, bool IdentitySuspect, bool Acknowledged);

/// <summary>
/// 指示の事実（指示の行と、結び付け・取消・取り下げ・確かめ・報告の今の状態）。結び付けが取り消されていれば、報告の今の中身（確認の状態・訂正・拒否・同じ検体の疑い）は持たない。
/// 同じ検体の疑いの null は「求めていない」で、「疑いなし」ではない（<see cref="LabFollowUpState.DoubtMark"/> が例外にする。6.6b の4）。
/// </summary>
internal sealed record LabFollowUpFacts(
    Guid Id, Guid ReportId, Guid LinkId, short LinkNo, Guid PatientId, Guid ReviewId, LabFollowUpKindRow Kind, string? Memo, Guid InstructedBy,
    DateTimeOffset InstructedAt, Guid RequestId, DateOnly CollectedOn, string SourceName, string ItemNames, LabFollowUpEvent? Unlinked, LabFollowUpEvent? Withdrawal,
    string? ReportReviewState, LabFollowUpCorrection? Correction, LabFollowUpBlocked? Blocked, LabFollowUpEvent? UnlinkAck, LabFollowUpDoubt? Doubt)
{
    public IReadOnlyList<LabFollowUpActionRow> Actions { get; init; } = [];
}

/// <summary>一覧に出す指示の ID と、件数の上限で切る前の件数（7.3）。</summary>
internal sealed record LabFollowUpPage(IReadOnlyList<Guid> Ids, int Total, int CorrectionMarks, int BlockedCorrections, int SpecimenDoubts);

/// <summary>件数（7.3a）。</summary>
internal sealed record LabFollowUpCounts(int Role, int Instructed, int All, int CorrectionMarks, int BlockedCorrections, int UnlinkNotices);

/// <summary>根拠の確認の値（指示のとき）と今の値の並べの1行（7.1。値を読める職員にだけ返す）。</summary>
internal sealed record LabFollowUpValuePair(string ItemCode, string ItemName, Guid? BeforeResultId, string? BeforeValue, Guid AfterResultId, string AfterValue, string Unit,
    string ReferenceText, string LabFlag);

/// <summary>
/// 対応の状態（6.1）と、状態から導く値（attemptCount・lastAttempt・contactedPatient・印・知らせ）。行の事実だけから決める1か所（LabFollowUpState）。
/// </summary>
internal static class LabFollowUpState
{
    public const string Completed = "completed";
    public const string Withdrawn = "withdrawn";
    public const string Stopped = "stopped_by_unlink";
    public const string Unreached = "unreached";
    public const string Pending = "pending";

    private static readonly string[] NotReachedResults = ["not_reached", "message_left", "wrong_number"];

    private static HashSet<Guid> RetractedIds(IEnumerable<LabFollowUpActionRow> actions) =>
        actions.Where(a => a.EntryKind == "retraction" && a.RetractsActionId is not null).Select(a => a.RetractsActionId!.Value).ToHashSet();

    /// <summary>打ち消されていない試み・完了。</summary>
    public static List<LabFollowUpActionRow> Live(IReadOnlyList<LabFollowUpActionRow> actions)
    {
        var retracted = RetractedIds(actions);
        return actions.Where(a => a.EntryKind != "retraction" && !retracted.Contains(a.Id)).ToList();
    }

    public static LabFollowUpActionRow? LiveCompletion(LabFollowUpFacts f) => Live(f.Actions).FirstOrDefault(a => a.EntryKind == "completion");

    public static List<LabFollowUpActionRow> LiveAttempts(LabFollowUpFacts f) =>
        Live(f.Actions).Where(a => a.EntryKind == "attempt").OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.RecordedAt).ToList();

    /// <summary>6.1 の表を上から当てはめる。</summary>
    public static string Of(LabFollowUpFacts f)
    {
        if (LiveCompletion(f) is not null)
        {
            return Completed;
        }

        if (f.Withdrawal is not null)
        {
            return Withdrawn;
        }

        if (f.Unlinked is not null)
        {
            return Stopped;
        }

        var last = LiveAttempts(f).FirstOrDefault();
        return last is not null && NotReachedResults.Contains(last.Result) ? Unreached : Pending;
    }

    public static bool IsOpen(string state) => state is Pending or Unreached;

    /// <summary>
    /// 取消の時点で患者に伝えていた（6.7）：取消の時点で打ち消されていなかった完了か、つながった試みがある。打ち消されていない＝印がないか、印が取消の後のもの
    /// （after_unlink = true）。時刻を比べない（S3）。取消のない指示では null。
    /// </summary>
    public static bool? ContactedPatient(LabFollowUpFacts f)
    {
        if (f.Unlinked is null)
        {
            return null;
        }

        var retractedBefore = f.Actions.Where(a => a.EntryKind == "retraction" && a.AfterUnlink == false && a.RetractsActionId is not null)
            .Select(a => a.RetractsActionId!.Value).ToHashSet();
        return f.Actions.Any(a => !retractedBefore.Contains(a.Id) && (a.EntryKind == "completion" || (a.EntryKind == "attempt" && a.Result == "reached")));
    }

    /// <summary>
    /// 患者に伝えたか（設計メモ 14.2 の臨床安全 R5）：打ち消されていない完了か、結果が reached の打ち消されていない試みのうち、最も新しいもの。
    /// 結び付けが取り消された指示では、<see cref="ContactedPatient"/> と同じく取消の時点の事実で決める（取消の後の誤記の印では弱めない。S3）。
    /// </summary>
    public static (bool Told, LabFollowUpActionRow? Latest) ToldPatient(LabFollowUpFacts f)
    {
        var candidates = (f.Unlinked is null ? Live(f.Actions) : RecordsAtUnlink(f))
            .Where(a => a.EntryKind == "completion" || (a.EntryKind == "attempt" && a.Result == "reached"))
            .OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.RecordedAt).ToList();
        return (candidates.Count > 0, candidates.FirstOrDefault());
    }

    /// <summary>取消の時点で打ち消されていなかった試み・完了（知らせに並べる）。</summary>
    public static List<LabFollowUpActionRow> RecordsAtUnlink(LabFollowUpFacts f)
    {
        var retractedBefore = f.Actions.Where(a => a.EntryKind == "retraction" && a.AfterUnlink == false && a.RetractsActionId is not null)
            .Select(a => a.RetractsActionId!.Value).ToHashSet();
        return f.Actions.Where(a => a.EntryKind != "retraction" && !retractedBefore.Contains(a.Id)).OrderBy(a => a.OccurredAt).ThenBy(a => a.RecordedAt).ToList();
    }

    /// <summary>担当の職種への取消の知らせを出すか（6.7）：取消があり、中止か患者に伝えていて、確かめの行がない。</summary>
    public static bool NeedsUnlinkNotice(LabFollowUpFacts f) =>
        f.Unlinked is not null && f.UnlinkAck is null && (Of(f) == Stopped || ContactedPatient(f) == true);

    /// <summary>訂正の印（6.6 の1）：結び付けが生きていて、根拠の確認にない今の値があり、最新の値を変えた訂正をこの指示で確かめていない。</summary>
    public static LabFollowUpCorrection? CorrectionMark(LabFollowUpFacts f) =>
        f.Unlinked is null && f.Correction is { Acked: false, ChangedItemNames.Count: > 0 } c ? c : null;

    /// <summary>取り込めていない訂正の印（6.6a の1）。結び付けが生きている指示だけ。</summary>
    public static LabFollowUpBlocked? BlockedMark(LabFollowUpFacts f) => f.Unlinked is null ? f.Blocked : null;

    /// <summary>同じ検体の疑い（6.6b の1）。結び付けが生きている指示だけ。</summary>
    public static LabFollowUpDoubt DoubtMark(LabFollowUpFacts f) =>
        f.Unlinked is not null ? LabFollowUpDoubt.None : f.Doubt ?? throw new InvalidOperationException("同じ検体の疑いを求めていない指示です。");

    /// <summary>「何かが変わった」もの（一覧の先頭。6.8）：訂正の印か、確かめていない取り込めていない訂正の印か、医師がまだ確かめていない同じ検体の疑いがある。</summary>
    public static bool NeedsAttention(LabFollowUpFacts f) =>
        CorrectionMark(f) is not null || BlockedMark(f) is { Acknowledged: false } || DoubtMark(f) == LabFollowUpDoubt.Unconfirmed;
}

internal sealed partial class LabResultStore
{
    private const string KindColumns = "k.id, k.code, k.name, k.handling, k.assignee_role, k.active, k.display_order";

    private static LabFollowUpKindRow MapKind(DbDataReader r, int o = 0) =>
        new(r.GetGuid(o), r.GetString(o + 1), r.GetString(o + 2), r.GetString(o + 3), r.GetString(o + 4), r.GetBoolean(o + 5), r.GetInt16(o + 6));

    // ---- 種類（5.1） ----

    public Task<List<LabFollowUpKindRow>> FollowUpKindsAsync(bool activeOnly, CancellationToken ct) =>
        Db.QueryAsync($"SELECT {KindColumns} FROM orders.lab_followup_kind k WHERE (NOT @a OR k.active) ORDER BY k.display_order, k.code", r => MapKind(r), ct,
            ("a", activeOnly));

    public async Task<LabFollowUpKindRow?> FollowUpKindAsync(Guid id, bool forUpdate, CancellationToken ct) =>
        (await Db.QueryAsync($"SELECT {KindColumns} FROM orders.lab_followup_kind k WHERE k.id = @i{(forUpdate ? " FOR UPDATE" : "")}", r => MapKind(r), ct, ("i", id)))
        .SingleOrDefault();

    public async Task<bool> FollowUpKindCodeTakenAsync(string code, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT EXISTS (SELECT 1 FROM orders.lab_followup_kind k WHERE k.code = @c)", r => r.GetBoolean(0), ct, ("c", code))).Single();

    public Task InsertFollowUpKindAsync(LabFollowUpKindRow kind, CancellationToken ct) =>
        Db.ExecAsync("""
            INSERT INTO orders.lab_followup_kind (tenant_id, id, code, name, handling, assignee_role, active, display_order, updated_at, updated_by)
            VALUES (@t, @i, @c, @n, @h, @r, @a, @o, now(), @by)
            """, ct, ("t", TenantId), ("i", kind.Id), ("c", kind.Code), ("n", kind.Name), ("h", kind.Handling), ("r", kind.AssigneeRole), ("a", kind.Active),
            ("o", kind.DisplayOrder), ("by", CurrentStaff.Value));

    public Task UpdateFollowUpKindAsync(Guid id, string name, bool active, short displayOrder, CancellationToken ct) =>
        Db.ExecAsync("UPDATE orders.lab_followup_kind SET name = @n, active = @a, display_order = @o, updated_at = now(), updated_by = @by WHERE id = @i", ct,
            ("i", id), ("n", name), ("a", active), ("o", displayOrder), ("by", CurrentStaff.Value));

    // ---- 指示の事実（6.1・6.6・6.6a・6.7） ----

    /// <summary>
    /// 訂正の印（6.6 の1。cm）と取り込めていない訂正の印（6.6a の1。bc）を求める横の照会。f は指示、r は報告、u は結び付けの取消（取り消した結び付けでは読まない）。
    /// 指示の事実（<see cref="FactsSql"/>）と、一覧・件数の絞り込み（<see cref="FollowUpFlags"/>）が同じものを使う。
    /// </summary>
    private const string MarksOfFollowUp = $"""
        LEFT JOIN LATERAL (
            SELECT c.id, ci.imported_at,
                ARRAY(SELECT cur.item_name FROM {CurrentValuesOfReport} cur
                      WHERE NOT EXISTS (SELECT 1 FROM orders.lab_result_review_item i WHERE i.tenant_id = f.tenant_id AND i.review_id = f.review_id AND i.result_id = cur.id)
                      ORDER BY cur.item_no) AS names,
                EXISTS (SELECT 1 FROM orders.lab_followup_correction_ack a WHERE a.tenant_id = f.tenant_id AND a.followup_id = f.id AND a.correction_id = c.id) AS acked
            FROM orders.lab_report_correction c JOIN orders.lab_result_import ci ON ci.tenant_id = c.tenant_id AND ci.id = c.import_id
            WHERE c.tenant_id = f.tenant_id AND c.report_id = f.report_id AND c.changed_item_count + c.added_item_count > 0
            ORDER BY c.revision_no DESC LIMIT 1) cm ON u.link_id IS NULL
        LEFT JOIN LATERAL (
            SELECT max(j.rejected_at) AS at, count(*)::int AS n,
                (array_agg(b.reason ORDER BY j.rejected_at DESC, j.id DESC))[1] AS reason,
                (array_agg(b.rejection_id ORDER BY j.rejected_at DESC, j.id DESC))[1] AS rejection_id,
                coalesce(bool_or(b.reason = 'identity-changed'), false) AS suspect,
                coalesce(bool_and(EXISTS (SELECT 1 FROM orders.lab_followup_blocked_ack a
                    JOIN orders.lab_result_import_rejection_report ab ON ab.tenant_id = a.tenant_id AND ab.rejection_id = a.rejection_id AND ab.report_id = a.report_id
                    WHERE a.tenant_id = b.tenant_id AND a.followup_id = f.id AND ab.content_sha256 = b.content_sha256)), false) AS acked
            FROM orders.lab_result_import_rejection_report b
            JOIN orders.lab_result_import_rejection j ON j.tenant_id = b.tenant_id AND j.id = b.rejection_id
            WHERE b.tenant_id = r.tenant_id AND b.report_id = r.id
              AND b.content_sha256 <> r.content_sha256
              AND NOT EXISTS (SELECT 1 FROM orders.lab_report_correction c WHERE c.tenant_id = b.tenant_id AND c.report_id = b.report_id AND c.content_sha256 = b.content_sha256)
              AND NOT EXISTS (SELECT 1 FROM orders.lab_report_correction c JOIN orders.lab_result_import ci ON ci.tenant_id = c.tenant_id AND ci.id = c.import_id
                              WHERE c.tenant_id = b.tenant_id AND c.report_id = b.report_id AND ci.imported_at > j.rejected_at)) bc ON u.link_id IS NULL
        """;

    /// <summary>
    /// 指示の事実の照会。f は orders.lab_followup、l はその結び付け、r は報告。結び付けが取り消されていれば（u が NULL でない）、確認の状態・訂正・拒否を読まない。
    /// 訂正の材料は、その報告の「値を変えた最新の訂正」（revision_no が最大のもの）と、根拠の確認（f.review_id）の項目にない今の値の項目の名前（6.6 の1）。
    /// 拒否は確認メモ 6.10 の1 の当てはまる子の行（LabResultStore.BlockedOfReport と同じ条件）に、identity-changed の有無と、この指示の確かめの行（同じ中身を含む）の有無を足す。
    /// </summary>
    private static readonly string FactsSql = $"""
        SELECT f.id, f.report_id, f.link_id, l.link_no, f.patient_id, f.review_id, {KindColumns}, f.memo, f.instructed_by, f.instructed_at, f.request_id,
            r.collected_on, s.name,
            coalesce((SELECT string_agg(cur.item_name, '・' ORDER BY cur.item_no) FROM {CurrentValuesOfReport} cur), ''),
            u.unlinked_at, u.unlinked_by, u.reason,
            w.withdrawn_at, w.withdrawn_by, w.reason,
            CASE WHEN u.link_id IS NULL THEN {ReviewStateOfLink} END,
            cm.id, cm.imported_at, cm.names,
            cm.acked,
            bc.at, bc.n, bc.reason, bc.rejection_id, bc.suspect, bc.acked,
            ua.acked_at, ua.acked_by, ua.note
        FROM orders.lab_followup f
        JOIN orders.lab_followup_kind k ON k.tenant_id = f.tenant_id AND k.id = f.kind_id
        JOIN orders.lab_result_link l ON l.tenant_id = f.tenant_id AND l.id = f.link_id
        JOIN orders.lab_report r ON r.tenant_id = f.tenant_id AND r.id = f.report_id
        JOIN orders.lab_result_source s ON s.tenant_id = r.tenant_id AND s.id = r.source_id
        LEFT JOIN orders.lab_result_unlink u ON u.tenant_id = l.tenant_id AND u.link_id = l.id
        LEFT JOIN orders.lab_followup_withdrawal w ON w.tenant_id = f.tenant_id AND w.followup_id = f.id
        LEFT JOIN orders.lab_followup_unlink_ack ua ON ua.tenant_id = f.tenant_id AND ua.followup_id = f.id
        {MarksOfFollowUp}
        WHERE (@f::uuid IS NULL OR f.id = @f::uuid) AND (@p::uuid IS NULL OR f.patient_id = @p::uuid) AND (@rep::uuid IS NULL OR f.report_id = @rep::uuid)
          AND (@ids::uuid[] IS NULL OR f.id = ANY(@ids::uuid[]))
        ORDER BY f.instructed_at, f.id
        """;

    private static LabFollowUpEvent? Event(DbDataReader r, int o) =>
        r.IsDBNull(o) ? null : new LabFollowUpEvent(r.GetFieldValue<DateTimeOffset>(o), r.GetGuid(o + 1), Text(r, o + 2));

    /// <summary>1行の事実。同じ検体の疑いは行からは分からないので null（まだ求めていない）とし、<see cref="ReadFactsAsync"/> が必ず埋める。</summary>
    private static LabFollowUpFacts MapFacts(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt16(3), r.GetGuid(4), r.GetGuid(5), MapKind(r, 6), Text(r, 13), r.GetGuid(14),
            r.GetFieldValue<DateTimeOffset>(15), r.GetGuid(16), r.GetFieldValue<DateOnly>(17), r.GetString(18), r.GetString(19), Event(r, 20), Event(r, 23), Text(r, 26),
            r.IsDBNull(27) ? null : new LabFollowUpCorrection(r.GetGuid(27), r.GetFieldValue<DateTimeOffset>(28), r.GetFieldValue<string[]>(29), r.GetBoolean(30)),
            r.IsDBNull(31) ? null : new LabFollowUpBlocked(r.GetFieldValue<DateTimeOffset>(31), r.GetString(33), r.GetInt32(32), r.GetGuid(34), r.GetBoolean(35), r.GetBoolean(36)),
            Event(r, 37), null);

    /// <summary>指示の事実と記録の全件。<paramref name="followUp"/>・<paramref name="patient"/>・<paramref name="report"/> で絞る（どれも null なら医療機関のすべて）。</summary>
    public Task<List<LabFollowUpFacts>> FollowUpFactsAsync(Guid? followUp, Guid? patient, Guid? report, CancellationToken ct) =>
        ReadFactsAsync(followUp, patient, report, null, null, ct);

    /// <summary>
    /// 指示の事実と記録の全件を、渡した ID の順で返す（一覧。医療機関のすべてを読まない）。疑いは、並びと件数を決めたのと同じ表（<paramref name="doubts"/>）から埋める
    /// （別々に求めると、間に取消が確定したとき、件数と行が食い違う。6.6b の4）。
    /// </summary>
    public async Task<List<LabFollowUpFacts>> FollowUpFactsAsync(IReadOnlyList<Guid> ids, LabFollowUpDoubts doubts, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var facts = (await ReadFactsAsync(null, null, null, ids.Distinct().ToArray(), doubts, ct)).ToDictionary(f => f.Id);
        return ids.Select(id => facts[id]).ToList();
    }

    /// <summary>疑い（6.6b）は、ここでいつも埋める。<paramref name="known"/> が null なら、読んだ指示の結び付けの分を求める。</summary>
    private async Task<List<LabFollowUpFacts>> ReadFactsAsync(Guid? followUp, Guid? patient, Guid? report, Guid[]? ids, LabFollowUpDoubts? known, CancellationToken ct)
    {
        var facts = await Db.QueryAsync(FactsSql, MapFacts, ct, ("f", followUp), ("p", patient), ("rep", report), ("ids", ids));
        if (facts.Count == 0)
        {
            return facts;
        }

        var doubts = known ?? await SpecimenDoubtsAsync(facts.Where(f => f.Unlinked is null).Select(f => f.LinkId).Distinct().ToList(), ct);

        var actions = (await Db.QueryAsync("""
                SELECT a.id, a.followup_id, a.patient_id, a.entry_kind, a.occurred_at, a.method, a.result, a.encounter_id, a.note, a.retracts_action_id, a.after_unlink,
                    a.recorded_by, a.recorded_at, a.request_id
                FROM orders.lab_followup_action a WHERE a.followup_id = ANY(@ids) ORDER BY a.recorded_at, a.id
                """, MapAction, ct, ("ids", facts.Select(f => f.Id).ToArray())))
            .ToLookup(a => a.FollowUpId);
        return facts.Select(f => f with { Actions = actions[f.Id].ToList(), Doubt = f.Unlinked is null ? doubts.Of(f.LinkId) : LabFollowUpDoubt.None }).ToList();
    }

    public async Task<LabFollowUpFacts?> FollowUpAsync(Guid followUp, CancellationToken ct) => (await FollowUpFactsAsync(followUp, null, null, ct)).SingleOrDefault();

    // ---- 一覧と件数の絞り込み（6.8・7.3・7.3a、#950） ----

    /// <summary>
    /// 一覧と件数を絞るための、指示ごとの真偽の照会（c）。医療機関のすべての指示の中身をアプリに運ばずに、出す行と件数だけを決める（PR #940 のコード R2・R3）。
    /// 真偽の意味は <see cref="LabFollowUpState"/> と同じ：completed は打ち消されていない完了（LiveCompletion）、contacted は取消の時点の連絡の事実（ContactedPatient）、
    /// marked・blocked は確かめを待つ印（CorrectionMark、BlockedMark の Acknowledged = false）、doubtful は医師がまだ確かめていない同じ検体の疑い（DoubtMark の
    /// Unconfirmed。当たるかは SQL に写さず、C# で決めた結び付けの並び @doubtful を渡す。6.6b の4）。どちらかを変えたら、もう一方も変える
    /// （Issue950FollowUpListTests と Issue950FollowUpListSqlTests が、一覧・件数と指示ごとの状態の一致を確かめる）。
    /// <paramref name="withMarks"/> が偽なら印と疑いを求めない（取消の知らせは結び付けが取り消された指示だけで、印が付かない）。
    /// </summary>
    private static string FollowUpFlags(bool withMarks) => $"""
        WITH c AS (
            SELECT f.id, f.instructed_at, f.instructed_by, k.assignee_role, u.unlinked_at,
                u.link_id IS NOT NULL AS unlinked, w.followup_id IS NOT NULL AS withdrawn, ua.followup_id IS NOT NULL AS unlink_acked,
                EXISTS (SELECT 1 FROM orders.lab_followup_action a WHERE a.tenant_id = f.tenant_id AND a.followup_id = f.id AND a.entry_kind = 'completion'
                          AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action x WHERE x.tenant_id = a.tenant_id AND x.followup_id = a.followup_id
                                            AND x.entry_kind = 'retraction' AND x.retracts_action_id = a.id)) AS completed,
                u.link_id IS NOT NULL AND EXISTS (SELECT 1 FROM orders.lab_followup_action a WHERE a.tenant_id = f.tenant_id AND a.followup_id = f.id
                          AND (a.entry_kind = 'completion' OR (a.entry_kind = 'attempt' AND a.result = 'reached'))
                          AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action x WHERE x.tenant_id = a.tenant_id AND x.followup_id = a.followup_id
                                            AND x.entry_kind = 'retraction' AND x.retracts_action_id = a.id AND x.after_unlink = false)) AS contacted,
                {(withMarks ? "cm.id IS NOT NULL AND cardinality(cm.names) > 0 AND NOT cm.acked" : "false")} AS marked,
                {(withMarks ? "bc.at IS NOT NULL AND NOT bc.acked" : "false")} AS blocked,
                {(withMarks ? "u.link_id IS NULL AND f.link_id = ANY(@doubtful)" : "false")} AS doubtful
            FROM orders.lab_followup f
            JOIN orders.lab_followup_kind k ON k.tenant_id = f.tenant_id AND k.id = f.kind_id
            JOIN orders.lab_result_link l ON l.tenant_id = f.tenant_id AND l.id = f.link_id
            JOIN orders.lab_report r ON r.tenant_id = f.tenant_id AND r.id = f.report_id
            LEFT JOIN orders.lab_result_unlink u ON u.tenant_id = l.tenant_id AND u.link_id = l.id
            LEFT JOIN orders.lab_followup_withdrawal w ON w.tenant_id = f.tenant_id AND w.followup_id = f.id
            LEFT JOIN orders.lab_followup_unlink_ack ua ON ua.tenant_id = f.tenant_id AND ua.followup_id = f.id
            {(withMarks ? MarksOfFollowUp : "")}
            WHERE @scope = 'all' OR (@scope = 'role' AND k.assignee_role = ANY(@roles)) OR (@scope = 'instructed' AND f.instructed_by = @me))
        """;

    /// <summary>「開いているもの」（6.8）：開いた指示と、確かめを待つ印か確かめ待ちの疑いのある、取り下げていない指示（完了したものを含む）。</summary>
    private const string OpenItem = "((NOT c.completed AND NOT c.withdrawn AND NOT c.unlinked) OR ((c.completed OR NOT c.withdrawn) AND (c.marked OR c.blocked OR c.doubtful)))";

    /// <summary>「閉じたもの」（6.8）：完了・取り下げ・確かめ済みの中止。</summary>
    private const string ClosedItem = "(c.completed OR c.withdrawn OR (c.unlinked AND c.unlink_acked))";

    /// <summary>取消の知らせ（6.7。<see cref="LabFollowUpState.NeedsUnlinkNotice"/>）。</summary>
    private const string UnlinkNoticeItem = "(c.unlinked AND NOT c.unlink_acked AND ((NOT c.completed AND NOT c.withdrawn) OR c.contacted))";

    /// <summary>
    /// 一覧（7.3）に出す指示の ID（並びのとおり。<paramref name="limit"/> 件まで）と、切る前の件数。並びは、開いているものでは印か確かめ待ちの疑いのあるものが先、
    /// その中で指示の古い順。
    /// </summary>
    public async Task<LabFollowUpPage> FollowUpPageAsync(string scope, bool open, int limit, IReadOnlySet<string> roles, LabFollowUpDoubts doubts, CancellationToken ct)
    {
        var rows = await Db.QueryAsync($"""
            {FollowUpFlags(withMarks: true)}
            SELECT c.id, count(*) OVER ()::int, (count(*) FILTER (WHERE c.marked) OVER ())::int, (count(*) FILTER (WHERE c.blocked) OVER ())::int,
                (count(*) FILTER (WHERE c.doubtful) OVER ())::int
            FROM c WHERE {(open ? OpenItem : ClosedItem)}
            ORDER BY {(open ? "(c.marked OR c.blocked OR c.doubtful) DESC, " : "")}c.instructed_at, c.id LIMIT @limit
            """, r => (Id: r.GetGuid(0), Total: r.GetInt32(1), Marked: r.GetInt32(2), Blocked: r.GetInt32(3), Doubtful: r.GetInt32(4)), ct,
            ("scope", scope), ("roles", roles.ToArray()), ("me", CurrentStaff.Value), ("limit", limit), ("doubtful", doubts.UnconfirmedLinks));
        return rows.Count == 0
            ? new LabFollowUpPage([], 0, 0, 0, 0)
            : new LabFollowUpPage(rows.Select(r => r.Id).ToList(), rows[0].Total, rows[0].Marked, rows[0].Blocked, rows[0].Doubtful);
    }

    /// <summary>取消の知らせ（6.7）の指示の ID。取消の古い順。件数で切らない（黙って落とすと、伝えた患者への訂正の連絡の判断が抜ける。HZ-572）。</summary>
    public Task<List<Guid>> FollowUpUnlinkNoticeIdsAsync(string scope, IReadOnlySet<string> roles, CancellationToken ct) =>
        Db.QueryAsync($"""
            {FollowUpFlags(withMarks: false)}
            SELECT c.id FROM c WHERE {UnlinkNoticeItem} ORDER BY c.unlinked_at, c.id
            """, r => r.GetGuid(0), ct, ("scope", scope), ("roles", roles.ToArray()), ("me", CurrentStaff.Value));

    /// <summary>件数（7.3a）。担当の職種・自分が指示した・全体の「開いているもの」と、担当の職種の範囲の印・取消の知らせ。</summary>
    public async Task<LabFollowUpCounts> FollowUpCountsAsync(IReadOnlySet<string> roles, LabFollowUpDoubts doubts, CancellationToken ct) =>
        (await Db.QueryAsync($"""
            {FollowUpFlags(withMarks: true)}
            SELECT (count(*) FILTER (WHERE c.mine AND c.open))::int, (count(*) FILTER (WHERE c.instructed_by = @me AND c.open))::int, (count(*) FILTER (WHERE c.open))::int,
                (count(*) FILTER (WHERE c.mine AND c.open AND c.marked))::int, (count(*) FILTER (WHERE c.mine AND c.open AND c.blocked))::int,
                (count(*) FILTER (WHERE c.mine AND c.notice))::int
            FROM (SELECT c.*, c.assignee_role = ANY(@roles) AS mine, {OpenItem} AS open, {UnlinkNoticeItem} AS notice FROM c) c
            """, r => new LabFollowUpCounts(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5)), ct,
            ("scope", "all"), ("roles", roles.ToArray()), ("me", CurrentStaff.Value), ("doubtful", doubts.UnconfirmedLinks))).Single();

    private static LabFollowUpActionRow MapAction(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), Opt<DateTimeOffset>(r, 4), Text(r, 5), Text(r, 6), Opt<Guid>(r, 7), Text(r, 8), Opt<Guid>(r, 9),
            Opt<bool>(r, 10), r.GetGuid(11), r.GetFieldValue<DateTimeOffset>(12), r.GetGuid(13));

    /// <summary>指示の報告 ID（ロックの前に引く。見えなければ null）。</summary>
    public async Task<Guid?> FollowUpReportAsync(Guid followUp, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT f.report_id FROM orders.lab_followup f WHERE f.id = @f", r => (Guid?)r.GetGuid(0), ct, ("f", followUp))).SingleOrDefault();

    /// <summary>根拠の確認の値（指示のとき）と今の値の並べ（7.1）。根拠の確認にない今の値の項目だけ。</summary>
    public Task<List<LabFollowUpValuePair>> FollowUpValuePairsAsync(Guid report, Guid review, CancellationToken ct) =>
        Db.QueryAsync($"""
            SELECT cur.item_code, cur.item_name,
                prev.id, prev.value_text, cur.id, cur.value_text, cur.unit, cur.reference_text, cur.lab_flag
            FROM orders.lab_report r
            CROSS JOIN LATERAL {CurrentValuesOfReport} cur
            LEFT JOIN LATERAL (SELECT x.id, x.value_text FROM orders.lab_result_review_item i JOIN orders.lab_result x ON x.tenant_id = i.tenant_id AND x.id = i.result_id
                               WHERE i.tenant_id = r.tenant_id AND i.review_id = @v AND x.item_code = cur.item_code LIMIT 1) prev ON true
            WHERE r.id = @r
              AND NOT EXISTS (SELECT 1 FROM orders.lab_result_review_item i WHERE i.tenant_id = r.tenant_id AND i.review_id = @v AND i.result_id = cur.id)
            ORDER BY cur.item_no
            """, r => new LabFollowUpValuePair(r.GetString(0), r.GetString(1), Opt<Guid>(r, 2), Text(r, 3), r.GetGuid(4), r.GetString(5), r.GetString(6), r.GetString(7),
            r.GetString(8)), ct, ("r", report), ("v", review));

    // ---- 書き込み（6.2〜6.7） ----

    public async Task<(Guid Id, DateTimeOffset At)?> FollowUpByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT f.id, f.instructed_at FROM orders.lab_followup f WHERE f.instructed_by = @me AND f.request_id = @q",
            r => ((Guid, DateTimeOffset)?)(r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1)), ct, ("me", CurrentStaff.Value), ("q", requestId))).SingleOrDefault();

    public async Task<DateTimeOffset> InsertFollowUpAsync(Guid id, LabResultLinkRow link, Guid review, Guid kind, string? memo, Guid requestId, CancellationToken ct) =>
        (await Db.QueryAsync("""
            INSERT INTO orders.lab_followup (tenant_id, id, report_id, link_id, patient_id, review_id, kind_id, memo, instructed_by, instructed_at, request_id)
            VALUES (@t, @i, @r, @l, @p, @v, @k, @m::text, @me, now(), @q) RETURNING instructed_at
            """, r => r.GetFieldValue<DateTimeOffset>(0), ct, ("t", TenantId), ("i", id), ("r", link.ReportId), ("l", link.Id), ("p", link.PatientId), ("v", review),
            ("k", kind), ("m", memo), ("me", CurrentStaff.Value), ("q", requestId))).Single();

    public async Task<LabFollowUpActionRow?> ActionByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await Db.QueryAsync("""
            SELECT a.id, a.followup_id, a.patient_id, a.entry_kind, a.occurred_at, a.method, a.result, a.encounter_id, a.note, a.retracts_action_id, a.after_unlink,
                a.recorded_by, a.recorded_at, a.request_id
            FROM orders.lab_followup_action a WHERE a.recorded_by = @me AND a.request_id = @q
            """, MapAction, ct, ("me", CurrentStaff.Value), ("q", requestId))).SingleOrDefault();

    public Task<int> InsertFollowUpActionAsync(LabFollowUpActionRow a, CancellationToken ct) =>
        Db.ExecAsync("""
            INSERT INTO orders.lab_followup_action (tenant_id, id, followup_id, patient_id, entry_kind, occurred_at, method, result, encounter_id, note, retracts_action_id,
                after_unlink, recorded_by, recorded_at, request_id)
            VALUES (@t, @i, @f, @p, @k, coalesce(@o::timestamptz, CASE WHEN @k = 'retraction' THEN NULL ELSE now() END), @m::text, @res::text, @e::uuid, @n::text, @x::uuid,
                @u::boolean, @me, now(), @q)
            """, ct, ("t", TenantId), ("i", a.Id), ("f", a.FollowUpId), ("p", a.PatientId), ("k", a.EntryKind), ("o", a.OccurredAt?.ToUniversalTime()), ("m", a.Method),
            ("res", a.Result), ("e", a.EncounterId), ("n", a.Note), ("x", a.RetractsActionId), ("u", a.AfterUnlink), ("me", CurrentStaff.Value), ("q", a.RequestId));

    public async Task<(Guid FollowUpId, Guid PatientId, string Reason, DateTimeOffset At)?> WithdrawalByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT w.followup_id, w.patient_id, w.reason, w.withdrawn_at FROM orders.lab_followup_withdrawal w WHERE w.withdrawn_by = @me AND w.request_id = @q",
            r => ((Guid, Guid, string, DateTimeOffset)?)(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetFieldValue<DateTimeOffset>(3)), ct,
            ("me", CurrentStaff.Value), ("q", requestId))).SingleOrDefault();

    public Task<int> InsertWithdrawalAsync(Guid followUp, Guid patient, string reason, Guid requestId, CancellationToken ct) =>
        Db.ExecAsync("""
            INSERT INTO orders.lab_followup_withdrawal (tenant_id, followup_id, patient_id, reason, withdrawn_by, withdrawn_at, request_id)
            VALUES (@t, @f, @p, @r, @me, now(), @q)
            """, ct, ("t", TenantId), ("f", followUp), ("p", patient), ("r", reason), ("me", CurrentStaff.Value), ("q", requestId));

    public async Task<(Guid FollowUpId, Guid CorrectionId, Guid PatientId)?> CorrectionAckByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT a.followup_id, a.correction_id, a.patient_id FROM orders.lab_followup_correction_ack a WHERE a.acked_by = @me AND a.request_id = @q",
            r => ((Guid, Guid, Guid)?)(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2)), ct, ("me", CurrentStaff.Value), ("q", requestId))).SingleOrDefault();

    public async Task<bool> CorrectionAckedAsync(Guid followUp, Guid correction, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT EXISTS (SELECT 1 FROM orders.lab_followup_correction_ack a WHERE a.followup_id = @f AND a.correction_id = @c)", r => r.GetBoolean(0), ct,
            ("f", followUp), ("c", correction))).Single();

    public Task<int> InsertCorrectionAckAsync(LabFollowUpFacts f, Guid correction, Guid requestId, CancellationToken ct) =>
        Db.ExecAsync("""
            INSERT INTO orders.lab_followup_correction_ack (tenant_id, followup_id, correction_id, report_id, patient_id, acked_by, acked_at, request_id)
            VALUES (@t, @f, @c, @r, @p, @me, now(), @q)
            """, ct, ("t", TenantId), ("f", f.Id), ("c", correction), ("r", f.ReportId), ("p", f.PatientId), ("me", CurrentStaff.Value), ("q", requestId));

    public async Task<(Guid FollowUpId, Guid RejectionId, Guid PatientId)?> FollowUpBlockedAckByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT a.followup_id, a.rejection_id, a.patient_id FROM orders.lab_followup_blocked_ack a WHERE a.acked_by = @me AND a.request_id = @q",
            r => ((Guid, Guid, Guid)?)(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2)), ct, ("me", CurrentStaff.Value), ("q", requestId))).SingleOrDefault();

    /// <summary>
    /// 当てはまる拒否のうち、この指示の確かめの行（同じ中身を含む）のないものすべてに行を足す（6.6a の5）。画面が出していた拒否の行は要求の requestId で、
    /// ほかの行は requestId と拒否の ID から決まる値で書く（行ごとに一意。同じ要求の送り直しでも同じ値になる）。足した行の数を返す。
    /// 決まる値は SHA-256 の先頭16バイト（暗号の用途ではないが、弱い要約の関数をコードに入れない。AuthDesignTests の ADR-0005 の検査）。
    /// </summary>
    public Task<int> InsertFollowUpBlockedAcksAsync(LabFollowUpFacts f, Guid shownRejection, Guid requestId, CancellationToken ct) =>
        Db.ExecAsync("""
            INSERT INTO orders.lab_followup_blocked_ack (tenant_id, followup_id, rejection_id, report_id, patient_id, acked_by, acked_at, request_id)
            SELECT @t, @f, b.rejection_id, b.report_id, @p, @me, now(), CASE WHEN b.rejection_id = @shown THEN @q ELSE encode(substr(sha256(convert_to(@q::text || ':' || b.rejection_id::text, 'UTF8')), 1, 16), 'hex')::uuid END
            FROM orders.lab_report r
            JOIN orders.lab_result_import_rejection_report b ON b.tenant_id = r.tenant_id AND b.report_id = r.id
            JOIN orders.lab_result_import_rejection j ON j.tenant_id = b.tenant_id AND j.id = b.rejection_id
            WHERE r.id = @r AND b.content_sha256 <> r.content_sha256
              AND NOT EXISTS (SELECT 1 FROM orders.lab_report_correction c WHERE c.tenant_id = b.tenant_id AND c.report_id = b.report_id AND c.content_sha256 = b.content_sha256)
              AND NOT EXISTS (SELECT 1 FROM orders.lab_report_correction c JOIN orders.lab_result_import ci ON ci.tenant_id = c.tenant_id AND ci.id = c.import_id
                              WHERE c.tenant_id = b.tenant_id AND c.report_id = b.report_id AND ci.imported_at > j.rejected_at)
              AND (b.rejection_id = @shown OR NOT EXISTS (SELECT 1 FROM orders.lab_followup_blocked_ack a
                    JOIN orders.lab_result_import_rejection_report ab ON ab.tenant_id = a.tenant_id AND ab.rejection_id = a.rejection_id AND ab.report_id = a.report_id
                    WHERE a.tenant_id = b.tenant_id AND a.followup_id = @f AND ab.content_sha256 = b.content_sha256))
              AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_blocked_ack a WHERE a.tenant_id = b.tenant_id AND a.followup_id = @f AND a.rejection_id = b.rejection_id)
            """, ct, ("t", TenantId), ("f", f.Id), ("p", f.PatientId), ("me", CurrentStaff.Value), ("shown", shownRejection), ("q", requestId), ("r", f.ReportId));

    public async Task<(Guid FollowUpId, Guid PatientId)?> FollowUpUnlinkAckByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT a.followup_id, a.patient_id FROM orders.lab_followup_unlink_ack a WHERE a.acked_by = @me AND a.request_id = @q",
            r => ((Guid, Guid)?)(r.GetGuid(0), r.GetGuid(1)), ct, ("me", CurrentStaff.Value), ("q", requestId))).SingleOrDefault();

    public Task<int> InsertFollowUpUnlinkAckAsync(LabFollowUpFacts f, string? note, Guid requestId, CancellationToken ct) =>
        Db.ExecAsync("""
            INSERT INTO orders.lab_followup_unlink_ack (tenant_id, followup_id, link_id, patient_id, note, acked_by, acked_at, request_id)
            VALUES (@t, @f, @l, @p, @n::text, @me, now(), @q)
            """, ct, ("t", TenantId), ("f", f.Id), ("l", f.LinkId), ("p", f.PatientId), ("n", note), ("me", CurrentStaff.Value), ("q", requestId));

    /// <summary>DB の今の時刻（トランザクションの開始の時刻。未来の日時を拒む。5.3）。</summary>
    public Task<DateTimeOffset> NowAsync(CancellationToken ct) => Db.NowAsync(ct);

    /// <summary>取り消した結び付けを指す指示（指示した医師への知らせの followUps[]。6.7）。</summary>
    public Task<List<LabFollowUpFacts>> FollowUpsOfLinksAsync(IReadOnlyCollection<Guid> reports, CancellationToken ct) =>
        reports.Count == 0 ? Task.FromResult(new List<LabFollowUpFacts>()) : FollowUpsOfReportsAsync(reports, ct);

    private async Task<List<LabFollowUpFacts>> FollowUpsOfReportsAsync(IReadOnlyCollection<Guid> reports, CancellationToken ct)
    {
        var all = new List<LabFollowUpFacts>();
        foreach (var report in reports.Distinct())
        {
            all.AddRange(await FollowUpFactsAsync(null, null, report, ct));
        }

        return all;
    }
}
