using System.Data.Common;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

// 栄養指導の依頼の表の読み書き（docs/specs/lab-orders-and-nutrition-requests.md 5.5・6.7〜6.9節）。検査の指示と同じく、作業の単位の接続とトランザクションで
// SQL を直に流す（OrdersDbContext の注釈）。時刻は DB の now()。職員の列は ICurrentUser から入れる。医療機関の列は ITenantContext から入れ、行単位のセキュリティが照らす。

internal sealed record NutritionRequestRow(Guid Id, Guid PatientId, Guid EncounterId, Guid Author, DateTimeOffset CreatedAt, Guid CreateRequestId);

/// <summary>依頼の3つの自由記述（目的・指導してほしいこと・注意点）。医師の入れた文字だけ（4.4節。サーバーは何も足さない）。</summary>
internal sealed record NutritionRequestText(string Purpose, string RequestedGuidance, string Cautions);

internal sealed record NutritionDraftRow(Guid NutritionRequestId, int VersionNumber, Guid PatientId, Guid Author, NutritionRequestText Text, int Revision,
    DateTimeOffset LastDraftedAt, Guid? FinalizedVersionId, DateTimeOffset? DiscardedAt);

internal sealed record NutritionVersionRow(Guid Id, Guid NutritionRequestId, Guid PatientId, int VersionNumber, NutritionRequestText Text, Guid Author, Guid FinalizedBy,
    DateTimeOffset FinalizedAt, int FinalizedFromRevision, Guid FinalizeRequestId);

internal sealed record NutritionCancellationRow(Guid NutritionRequestId, Guid PatientId, Guid CancelledVersionId, int CancelledVersionNumber, string Cause, string Reason,
    Guid CancelledBy, DateTimeOffset CancelledAt, Guid CancelRequestId);

internal sealed record NutritionAcceptanceRow(Guid NutritionRequestId, Guid PatientId, Guid AcceptedVersionId, Guid AcceptedBy, DateTimeOffset AcceptedAt, Guid AcceptRequestId);

/// <summary>受け付けた後に取消した依頼を、管理栄養士が確かめた記録（nutrition-records.md 5.5。追記だけ）。</summary>
internal sealed record NutritionCancellationAckRow(Guid NutritionRequestId, Guid PatientId, Guid AckedBy, DateTimeOffset AckedAt, Guid AckRequestId);

internal sealed class NutritionRequestStore(PrescriptionStore db) : IEncounterRecordPresence
{
    public StaffId CurrentStaff => db.CurrentStaff;

    public Guid TenantId => db.TenantId;

    public Task<DateTimeOffset> NowAsync(CancellationToken ct) => db.NowAsync(ct);

    private static T? Nullable<T>(DbDataReader r, int i)
        where T : struct => r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);

    // ---- 依頼 ----

    private const string RequestColumns = "o.id, o.patient_id, o.encounter_id, o.author, o.created_at, o.create_request_id";

    private static NutritionRequestRow MapRequest(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3), r.GetFieldValue<DateTimeOffset>(4), r.GetGuid(5));

    public async Task<NutritionRequestRow?> RequestAsync(Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {RequestColumns} FROM orders.nutrition_request o WHERE o.id = @id", MapRequest, ct, ("id", id))).SingleOrDefault();

    public Task<List<NutritionRequestRow>> RequestsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        db.QueryAsync($"SELECT {RequestColumns} FROM orders.nutrition_request o WHERE o.id = ANY(@ids)", MapRequest, ct, ("ids", ids.Distinct().ToArray()));

    /// <summary>同じ職員の同じ requestId の依頼（UNIQUE (tenant_id, author, create_request_id) で1つに決まる。6.2 の2）。</summary>
    public async Task<NutritionRequestRow?> RequestByCreateRequestAsync(Guid author, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {RequestColumns} FROM orders.nutrition_request o WHERE o.author = @a AND o.create_request_id = @q", MapRequest, ct,
            ("a", author), ("q", requestId))).SingleOrDefault();

    public Task<List<NutritionRequestRow>> RequestsOfEncounterAsync(Guid encounter, CancellationToken ct) =>
        db.QueryAsync($"SELECT {RequestColumns} FROM orders.nutrition_request o WHERE o.encounter_id = @e ORDER BY o.created_at, o.id", MapRequest, ct, ("e", encounter));

    // ---- 下書き ----

    private const string DraftColumns =
        "nutrition_request_id, version_number, patient_id, author, purpose, requested_guidance, cautions, revision, last_drafted_at, finalized_version_id, discarded_at";

    private static NutritionDraftRow MapDraft(DbDataReader r) =>
        new(r.GetGuid(0), r.GetInt32(1), r.GetGuid(2), r.GetGuid(3), new NutritionRequestText(r.GetString(4), r.GetString(5), r.GetString(6)), r.GetInt32(7),
            r.GetFieldValue<DateTimeOffset>(8), Nullable<Guid>(r, 9), Nullable<DateTimeOffset>(r, 10));

    /// <summary>依頼の下書きを FOR UPDATE で読む（同じ下書きへの保存・確定・破棄を1件ずつにする）。</summary>
    public async Task<NutritionDraftRow?> LockDraftAsync(Guid request, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {DraftColumns} FROM orders.nutrition_request_draft WHERE nutrition_request_id = @o ORDER BY version_number DESC LIMIT 1 FOR UPDATE",
            MapDraft, ct, ("o", request))).SingleOrDefault();

    public async Task<NutritionDraftRow?> DraftAsync(Guid request, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {DraftColumns} FROM orders.nutrition_request_draft WHERE nutrition_request_id = @o ORDER BY version_number DESC LIMIT 1",
            MapDraft, ct, ("o", request))).SingleOrDefault();

    public Task<List<NutritionDraftRow>> OpenDraftsAsync(IReadOnlyCollection<Guid> requests, CancellationToken ct) =>
        db.QueryAsync($"""
            SELECT {DraftColumns} FROM orders.nutrition_request_draft
            WHERE nutrition_request_id = ANY(@o) AND finalized_version_id IS NULL AND discarded_at IS NULL ORDER BY nutrition_request_id, version_number
            """, MapDraft, ct, ("o", requests.ToArray()));

    // ---- 確定した版 ----

    private const string VersionColumns =
        "v.id, v.nutrition_request_id, v.patient_id, v.version_number, v.purpose, v.requested_guidance, v.cautions, v.author, v.finalized_by, v.finalized_at, v.finalized_from_revision, v.finalize_request_id";

    private static NutritionVersionRow MapVersion(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), new NutritionRequestText(r.GetString(4), r.GetString(5), r.GetString(6)), r.GetGuid(7), r.GetGuid(8),
            r.GetFieldValue<DateTimeOffset>(9), r.GetInt32(10), r.GetGuid(11));

    /// <summary>訂正の版に指されていない版（版1だけの今は、確定した版そのもの）。</summary>
    private const string LatestVersionCondition =
        "NOT EXISTS (SELECT 1 FROM orders.nutrition_request_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)";

    /// <summary>今の確定版：取消の行がない依頼の、訂正の版に指されていない版（検査の指示の CurrentLabOrderVersions と同じ形。5.4節）。</summary>
    private const string CurrentVersionCondition = LatestVersionCondition + """

         AND NOT EXISTS (SELECT 1 FROM orders.nutrition_request_cancellation x WHERE x.tenant_id = v.tenant_id AND x.nutrition_request_id = v.nutrition_request_id)
        """;

    public async Task<NutritionVersionRow?> VersionAsync(Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {VersionColumns} FROM orders.nutrition_request_version v WHERE v.id = @id", MapVersion, ct, ("id", id))).SingleOrDefault();

    public async Task<NutritionVersionRow?> VersionByRequestAsync(Guid finalizedBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {VersionColumns} FROM orders.nutrition_request_version v WHERE v.finalized_by = @b AND v.finalize_request_id = @q", MapVersion, ct,
            ("b", finalizedBy), ("q", requestId))).SingleOrDefault();

    /// <summary>確定した版のうち最新（取消の有無によらない）。確定していなければ null。</summary>
    public async Task<NutritionVersionRow?> LatestVersionAsync(Guid request, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {VersionColumns} FROM orders.nutrition_request_version v WHERE v.nutrition_request_id = @o AND {LatestVersionCondition}",
            MapVersion, ct, ("o", request))).SingleOrDefault();

    public Task<List<NutritionVersionRow>> LatestVersionsAsync(IReadOnlyCollection<Guid> requests, CancellationToken ct) =>
        db.QueryAsync($"SELECT {VersionColumns} FROM orders.nutrition_request_version v WHERE v.nutrition_request_id = ANY(@o) AND {LatestVersionCondition} ORDER BY v.finalized_at, v.id",
            MapVersion, ct, ("o", requests.Distinct().ToArray()));

    public Task<List<NutritionVersionRow>> CurrentVersionsOfRequestsAsync(IReadOnlyCollection<Guid> requests, CancellationToken ct) =>
        db.QueryAsync($"SELECT {VersionColumns} FROM orders.nutrition_request_version v WHERE v.nutrition_request_id = ANY(@o) AND {CurrentVersionCondition} ORDER BY v.finalized_at, v.id",
            MapVersion, ct, ("o", requests.Distinct().ToArray()));

    // ---- 取消 ----

    private const string CancellationColumns =
        "nutrition_request_id, patient_id, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id";

    private static NutritionCancellationRow MapCancellation(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), r.GetString(4), r.GetString(5), r.GetGuid(6), r.GetFieldValue<DateTimeOffset>(7), r.GetGuid(8));

    public async Task<NutritionCancellationRow?> CancellationAsync(Guid request, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {CancellationColumns} FROM orders.nutrition_request_cancellation WHERE nutrition_request_id = @o", MapCancellation, ct,
            ("o", request))).SingleOrDefault();

    public Task<List<NutritionCancellationRow>> CancellationsAsync(IReadOnlyCollection<Guid> requests, CancellationToken ct) =>
        db.QueryAsync($"SELECT {CancellationColumns} FROM orders.nutrition_request_cancellation WHERE nutrition_request_id = ANY(@o)", MapCancellation, ct,
            ("o", requests.Distinct().ToArray()));

    /// <summary>同じ職員の同じ requestId の取消の行（UNIQUE (tenant_id, cancelled_by, cancel_request_id) で1つに決まる。6.7・6.4 の2）。</summary>
    public async Task<NutritionCancellationRow?> CancellationByRequestAsync(Guid cancelledBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {CancellationColumns} FROM orders.nutrition_request_cancellation WHERE cancelled_by = @b AND cancel_request_id = @q",
            MapCancellation, ct, ("b", cancelledBy), ("q", requestId))).SingleOrDefault();

    // ---- 受け付け ----

    private const string AcceptanceColumns = "nutrition_request_id, patient_id, accepted_version_id, accepted_by, accepted_at, accept_request_id";

    private static NutritionAcceptanceRow MapAcceptance(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3), r.GetFieldValue<DateTimeOffset>(4), r.GetGuid(5));

    public async Task<NutritionAcceptanceRow?> AcceptanceAsync(Guid request, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {AcceptanceColumns} FROM orders.nutrition_request_acceptance WHERE nutrition_request_id = @o", MapAcceptance, ct,
            ("o", request))).SingleOrDefault();

    public Task<List<NutritionAcceptanceRow>> AcceptancesAsync(IReadOnlyCollection<Guid> requests, CancellationToken ct) =>
        db.QueryAsync($"SELECT {AcceptanceColumns} FROM orders.nutrition_request_acceptance WHERE nutrition_request_id = ANY(@o)", MapAcceptance, ct,
            ("o", requests.Distinct().ToArray()));

    /// <summary>同じ職員の同じ requestId の受け付けの行（UNIQUE (tenant_id, accepted_by, accept_request_id) で1つに決まる。6.9 の3）。</summary>
    public async Task<NutritionAcceptanceRow?> AcceptanceByRequestAsync(Guid acceptedBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {AcceptanceColumns} FROM orders.nutrition_request_acceptance WHERE accepted_by = @b AND accept_request_id = @q",
            MapAcceptance, ct, ("b", acceptedBy), ("q", requestId))).SingleOrDefault();

    /// <summary>
    /// 管理栄養士の一覧の候補（nutrition-records.md 6.8。依頼メモ 6.8 の2 を置き換えた）：確定した版があり、
    /// (a)・(b) 取消していないもの（日付によらない。(b) の「生きている確定した記録がない」は記録のモジュールの読みで呼ぶ側が絞る）、
    /// (c) <paramref name="date"/>（Asia/Tokyo の日付）に受け付けたもの（取消・記録の有無によらない）、
    /// (d) 受け付けた後に取消し、取消の確かめがないもの（日付によらない）。(e) は記録のモジュールの読みで呼ぶ側が足す。
    /// 受け付けと取消の時刻の前後では決めない（時刻の比べで行が一覧から消える読み方を作らない）。
    /// </summary>
    public Task<List<Guid>> WorklistCandidateIdsAsync(DateOnly date, CancellationToken ct) =>
        db.QueryAsync($"""
            SELECT o.id FROM orders.nutrition_request o
            WHERE EXISTS (SELECT 1 FROM orders.nutrition_request_version v WHERE v.tenant_id = o.tenant_id AND v.nutrition_request_id = o.id)
              AND (
                NOT EXISTS (SELECT 1 FROM orders.nutrition_request_cancellation x WHERE x.tenant_id = o.tenant_id AND x.nutrition_request_id = o.id)
                OR EXISTS (SELECT 1 FROM orders.nutrition_request_acceptance a
                           WHERE a.tenant_id = o.tenant_id AND a.nutrition_request_id = o.id AND (a.accepted_at AT TIME ZONE 'Asia/Tokyo')::date = @d)
                OR (EXISTS (SELECT 1 FROM orders.nutrition_request_acceptance a WHERE a.tenant_id = o.tenant_id AND a.nutrition_request_id = o.id)
                    AND NOT EXISTS (SELECT 1 FROM orders.nutrition_request_cancellation_ack k WHERE k.tenant_id = o.tenant_id AND k.nutrition_request_id = o.id)))
            ORDER BY o.created_at, o.id
            """, r => r.GetGuid(0), ct, ("d", date));

    /// <summary>
    /// 患者の、記録を結び付けられる依頼（nutrition-records.md 7.6 の linkable）：今の確定版がある（取消していない）、受け付けてある。確定の新しい順に上限まで。
    /// 患者の条件は SQL に入れる（ほかの患者の依頼を読まない。HZ-010）。
    /// </summary>
    public Task<List<NutritionVersionRow>> LinkableVersionsAsync(Guid patient, int limit, CancellationToken ct) =>
        db.QueryAsync($"""
            SELECT {VersionColumns} FROM orders.nutrition_request_version v
            WHERE v.patient_id = @p AND {CurrentVersionCondition}
              AND EXISTS (SELECT 1 FROM orders.nutrition_request_acceptance a WHERE a.tenant_id = v.tenant_id AND a.nutrition_request_id = v.nutrition_request_id)
            ORDER BY v.finalized_at DESC, v.id
            LIMIT @limit
            """, MapVersion, ct, ("p", patient), ("limit", limit));

    /// <summary>
    /// 患者の、結び付けられない依頼の件数（nutrition-records.md 7.6 の otherRequests、#1126 の A3）。中身・依頼の ID は返さない。患者の条件は SQL に入れる（HZ-010）。
    /// 引き受けていない依頼：確定した版があり、取消の行も受け付けの行もない。取消した依頼：受け付けの行があり取消の確かめの行がない（日付によらない）か、
    /// 取消の日付（Asia/Tokyo）が <paramref name="cancelledSince"/> 以後（両方に当たっても1）。
    /// </summary>
    public async Task<(int NotAccepted, int Cancelled)> OtherRequestCountsAsync(Guid patient, DateOnly cancelledSince, CancellationToken ct) =>
        (await db.QueryAsync("""
            SELECT
              (SELECT count(*) FROM orders.nutrition_request o
               WHERE o.patient_id = @p
                 AND EXISTS (SELECT 1 FROM orders.nutrition_request_version v WHERE v.tenant_id = o.tenant_id AND v.nutrition_request_id = o.id)
                 AND NOT EXISTS (SELECT 1 FROM orders.nutrition_request_cancellation x WHERE x.tenant_id = o.tenant_id AND x.nutrition_request_id = o.id)
                 AND NOT EXISTS (SELECT 1 FROM orders.nutrition_request_acceptance a WHERE a.tenant_id = o.tenant_id AND a.nutrition_request_id = o.id)),
              (SELECT count(*) FROM orders.nutrition_request o
               JOIN orders.nutrition_request_cancellation x ON x.tenant_id = o.tenant_id AND x.nutrition_request_id = o.id
               WHERE o.patient_id = @p
                 AND ((x.cancelled_at AT TIME ZONE 'Asia/Tokyo')::date >= @since
                      OR (EXISTS (SELECT 1 FROM orders.nutrition_request_acceptance a WHERE a.tenant_id = o.tenant_id AND a.nutrition_request_id = o.id)
                          AND NOT EXISTS (SELECT 1 FROM orders.nutrition_request_cancellation_ack k WHERE k.tenant_id = o.tenant_id AND k.nutrition_request_id = o.id))))
            """, r => ((int)r.GetInt64(0), (int)r.GetInt64(1)), ct, ("p", patient), ("since", cancelledSince))).Single();

    /// <summary>
    /// 患者の、<paramref name="encounter"/> とは別の受付で出した依頼の今の確定版（取消していない）。確定の新しい順（7.5節の earlierOpen）。
    /// 患者の条件は SQL に入れる（ほかの患者の依頼を読まない。HZ-010）。上限は付けない：記録の済んだ依頼を呼ぶ側が除いた後に数える。
    /// </summary>
    public Task<List<NutritionVersionRow>> CurrentVersionsOfPatientOutsideEncounterAsync(Guid patient, Guid encounter, CancellationToken ct) =>
        db.QueryAsync($"""
            SELECT {VersionColumns} FROM orders.nutrition_request_version v
            JOIN orders.nutrition_request o ON o.tenant_id = v.tenant_id AND o.id = v.nutrition_request_id
            WHERE v.patient_id = @p AND o.encounter_id <> @e AND {CurrentVersionCondition}
            ORDER BY v.finalized_at DESC, v.id
            """, MapVersion, ct, ("p", patient), ("e", encounter));

    /// <summary>患者の時系列に出す依頼の確定した版（7.7節）。確定の新しい順に上限まで。取消した依頼は <paramref name="includeCancelled"/> のときだけ。</summary>
    public Task<List<NutritionVersionRow>> VersionsOfPatientAsync(
        Guid patient, DateTimeOffset? from, DateTimeOffset? before, int limit, bool includeCancelled, CancellationToken ct) =>
        db.QueryAsync($"""
            SELECT {VersionColumns} FROM orders.nutrition_request_version v
            WHERE v.patient_id = @p AND {LatestVersionCondition}
              AND (@inc OR NOT EXISTS (SELECT 1 FROM orders.nutrition_request_cancellation x WHERE x.tenant_id = v.tenant_id AND x.nutrition_request_id = v.nutrition_request_id))
              AND (@from::timestamptz IS NULL OR v.finalized_at >= @from) AND (@before::timestamptz IS NULL OR v.finalized_at < @before)
            ORDER BY v.finalized_at DESC, v.id LIMIT @limit
            """, MapVersion, ct, ("p", patient), ("inc", includeCancelled), ("from", from?.UtcDateTime), ("before", before?.UtcDateTime), ("limit", limit));

    // ---- 取消の確かめ（nutrition-records.md 5.5） ----

    private const string CancellationAckColumns = "nutrition_request_id, patient_id, acked_by, acked_at, ack_request_id";

    private static NutritionCancellationAckRow MapCancellationAck(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetFieldValue<DateTimeOffset>(3), r.GetGuid(4));

    public async Task<NutritionCancellationAckRow?> CancellationAckAsync(Guid request, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {CancellationAckColumns} FROM orders.nutrition_request_cancellation_ack WHERE nutrition_request_id = @o", MapCancellationAck, ct,
            ("o", request))).SingleOrDefault();

    public Task<List<NutritionCancellationAckRow>> CancellationAcksAsync(IReadOnlyCollection<Guid> requests, CancellationToken ct) =>
        db.QueryAsync($"SELECT {CancellationAckColumns} FROM orders.nutrition_request_cancellation_ack WHERE nutrition_request_id = ANY(@o)", MapCancellationAck, ct,
            ("o", requests.Distinct().ToArray()));

    /// <summary>同じ職員の同じ requestId の取消の確かめ（UNIQUE (tenant_id, acked_by, ack_request_id) で1つに決まる）。</summary>
    public async Task<NutritionCancellationAckRow?> CancellationAckByRequestAsync(Guid ackedBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {CancellationAckColumns} FROM orders.nutrition_request_cancellation_ack WHERE acked_by = @b AND ack_request_id = @q",
            MapCancellationAck, ct, ("b", ackedBy), ("q", requestId))).SingleOrDefault();

    public Task InsertCancellationAckAsync(NutritionRequestRow request, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.nutrition_request_cancellation_ack (tenant_id, nutrition_request_id, patient_id, acked_by, acked_at, ack_request_id)
            VALUES (@t, @o, @p, @by, now(), @q)
            """, ct, ("t", TenantId), ("o", request.Id), ("p", request.PatientId), ("by", CurrentStaff.Value), ("q", requestId));

    // ---- 書き込み ----

    public Task InsertRequestAsync(NutritionRequestRow row, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.nutrition_request (id, tenant_id, patient_id, encounter_id, author, created_at, create_request_id)
            VALUES (@id, @t, @p, @e, @a, now(), @q)
            """, ct, ("id", row.Id), ("t", TenantId), ("p", row.PatientId), ("e", row.EncounterId), ("a", row.Author), ("q", row.CreateRequestId));

    /// <summary>空の下書き（3つの欄とも空の文字。既定の文・候補を入れない。4.4節）を足す。</summary>
    public Task InsertDraftAsync(NutritionRequestRow request, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.nutrition_request_draft (tenant_id, nutrition_request_id, version_number, patient_id, author, purpose, requested_guidance, cautions, revision, last_drafted_at)
            VALUES (@t, @o, 1, @p, @a, '', '', '', 1, now())
            """, ct, ("t", TenantId), ("o", request.Id), ("p", request.PatientId), ("a", request.Author));

    /// <summary>下書きの文字を書き換え、revision を1つ増やす。読んだ revision と「確定も破棄もしていない」を条件に入れ、1行も変わらなければ不具合として例外。</summary>
    public async Task SaveDraftAsync(NutritionDraftRow draft, NutritionRequestText text, CancellationToken ct)
    {
        var updated = await db.ExecAsync("""
            UPDATE orders.nutrition_request_draft
            SET purpose = @purpose, requested_guidance = @guidance, cautions = @cautions, revision = revision + 1, last_drafted_at = now()
            WHERE nutrition_request_id = @o AND version_number = @v AND revision = @r AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("purpose", text.Purpose), ("guidance", text.RequestedGuidance), ("cautions", text.Cautions),
            ("o", draft.NutritionRequestId), ("v", draft.VersionNumber), ("r", draft.Revision));
        if (updated != 1)
        {
            throw new InvalidOperationException("栄養指導の依頼の下書きを保存できませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    public async Task MarkFinalizedAsync(NutritionDraftRow draft, Guid version, CancellationToken ct)
    {
        var updated = await db.ExecAsync("""
            UPDATE orders.nutrition_request_draft SET finalized_version_id = @fv
            WHERE nutrition_request_id = @o AND version_number = @v AND revision = @r AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("fv", version), ("o", draft.NutritionRequestId), ("v", draft.VersionNumber), ("r", draft.Revision));
        if (updated != 1)
        {
            throw new InvalidOperationException("栄養指導の依頼の下書きを確定済みにできませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    public async Task MarkDiscardedAsync(NutritionDraftRow draft, CancellationToken ct)
    {
        var updated = await db.ExecAsync("""
            UPDATE orders.nutrition_request_draft SET discarded_at = now(), discarded_by = @by
            WHERE nutrition_request_id = @o AND version_number = @v AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("by", CurrentStaff.Value), ("o", draft.NutritionRequestId), ("v", draft.VersionNumber));
        if (updated != 1)
        {
            throw new InvalidOperationException("栄養指導の依頼の下書きを破棄できませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    /// <summary>下書きの文字を版に写して足す（確定。医師が見た文字のまま）。</summary>
    public Task InsertVersionAsync(NutritionVersionRow row, int demographicsVersion, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.nutrition_request_version (id, tenant_id, nutrition_request_id, patient_id, version_number, supersedes_version_id, correction_reason,
                purpose, requested_guidance, cautions, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version)
            VALUES (@id, @t, @o, @p, @n, NULL, NULL, @purpose, @guidance, @cautions, @a, @by, now(), @r, @q, @dv)
            """, ct, ("id", row.Id), ("t", TenantId), ("o", row.NutritionRequestId), ("p", row.PatientId), ("n", row.VersionNumber),
            ("purpose", row.Text.Purpose), ("guidance", row.Text.RequestedGuidance), ("cautions", row.Text.Cautions),
            ("a", row.Author), ("by", row.FinalizedBy), ("r", row.FinalizedFromRevision), ("q", row.FinalizeRequestId), ("dv", demographicsVersion));

    public Task InsertCancellationAsync(NutritionRequestRow request, NutritionVersionRow version, string cause, string reason, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.nutrition_request_cancellation (tenant_id, nutrition_request_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason,
                cancelled_by, cancelled_at, cancel_request_id)
            VALUES (@t, @o, @p, @a, @v, @n, @cause, @reason, @by, now(), @q)
            """, ct, ("t", TenantId), ("o", request.Id), ("p", request.PatientId), ("a", request.Author), ("v", version.Id), ("n", version.VersionNumber),
            ("cause", cause), ("reason", reason), ("by", CurrentStaff.Value), ("q", requestId));

    public Task InsertAcceptanceAsync(NutritionRequestRow request, NutritionVersionRow version, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.nutrition_request_acceptance (tenant_id, nutrition_request_id, patient_id, accepted_version_id, accepted_by, accepted_at, accept_request_id)
            VALUES (@t, @o, @p, @v, @by, now(), @q)
            """, ct, ("t", TenantId), ("o", request.Id), ("p", request.PatientId), ("v", version.Id), ("by", CurrentStaff.Value), ("q", requestId));

    // ---- 他のモジュールが頼る口 ----

    /// <summary>受付の取消の 409 で残っている種類として示す符号。</summary>
    public string RecordKind => "nutrition_request";

    /// <summary>
    /// 受付に「生きている」依頼があるか（6.5節）：確定も破棄もしていない下書きがある、または確定して取消していない版がある。
    /// 破棄した下書きしかない依頼・取消した依頼は数えない（受付を取り消せる）。
    /// </summary>
    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await db.QueryAsync($"""
            SELECT count(*) FROM orders.nutrition_request o
            WHERE o.encounter_id = @e
              AND (EXISTS (SELECT 1 FROM orders.nutrition_request_draft d WHERE d.tenant_id = o.tenant_id AND d.nutrition_request_id = o.id AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL)
                OR EXISTS (SELECT 1 FROM orders.nutrition_request_version v WHERE v.tenant_id = o.tenant_id AND v.nutrition_request_id = o.id AND {CurrentVersionCondition}))
            """, r => r.GetInt64(0), cancellationToken, ("e", encounter.Value))).Single() > 0;

    /// <summary>受付の、確定も破棄もしていない依頼の下書き（6.5節。記録の確定の確かめ）。中身は返さない。</summary>
    public async Task<IReadOnlyList<OpenOrderDraft>> OpenDraftsOfEncounterAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await db.QueryAsync("""
            SELECT d.author FROM orders.nutrition_request_draft d JOIN orders.nutrition_request o ON o.tenant_id = d.tenant_id AND o.id = d.nutrition_request_id
            WHERE o.encounter_id = @e AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL
            """, r => r.GetGuid(0), cancellationToken, ("e", encounter.Value)))
        .Select(a => new OpenOrderDraft("nutrition_request", StaffId.From(a))).ToList();
}
