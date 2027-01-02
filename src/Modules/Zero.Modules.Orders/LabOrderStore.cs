using System.Data.Common;
using Npgsql;
using NpgsqlTypes;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

// 検査の指示・検査マスタ・検査のセットの表の読み書き（docs/specs/lab-orders-and-nutrition-requests.md 5・6節）。処方と同じく、作業の単位の接続とトランザクションで
// SQL を直に流す（OrdersDbContext の注釈）。時刻は DB の now()。職員の列は ICurrentUser から入れる。医療機関の列は ITenantContext から入れ、行単位のセキュリティが照らす。

internal sealed record LabTestRow(Guid ReleaseId, string Code, string Name, string NameKana, string Specimen, bool Available);

internal sealed record LabOrderRow(Guid Id, Guid PatientId, Guid EncounterId, DateOnly ServiceDate, Guid Author, DateTimeOffset CreatedAt, Guid CreateRequestId);

internal sealed record LabContentRow(Guid Id, Guid LabOrderId, string? Timing, DateOnly? ScheduledOn, string? Destination, bool Complete);

internal sealed record LabItemRow(short ItemNo, Guid ReleaseId, string Code, string Name);

internal sealed record LabDraftRow(Guid LabOrderId, int VersionNumber, Guid PatientId, Guid Author, Guid ContentId, int Revision, DateTimeOffset LastDraftedAt,
    Guid? FinalizedVersionId, DateTimeOffset? DiscardedAt);

internal sealed record LabVersionRow(Guid Id, Guid LabOrderId, Guid PatientId, int VersionNumber, Guid ContentId, Guid Author, Guid FinalizedBy,
    DateTimeOffset FinalizedAt, int FinalizedFromRevision, Guid FinalizeRequestId);

internal sealed record LabCancellationRow(Guid LabOrderId, Guid PatientId, Guid CancelledVersionId, int CancelledVersionNumber, string Cause, string Reason,
    Guid CancelledBy, DateTimeOffset CancelledAt, Guid CancelRequestId);

internal sealed record LabSetRow(Guid Id, string Name, short DisplayOrder, bool Active, IReadOnlyList<string> Codes);

/// <summary>「本日の検査あり」で受付に当たった指示（3.2節）。</summary>
internal sealed record LabDueRow(Guid EncounterId, LabOrderRow Order, LabVersionRow Version);

internal sealed class LabOrderStore(PrescriptionStore db)
    : IEncounterRecordPresence
{
    public StaffId CurrentStaff => db.CurrentStaff;

    public Guid TenantId => db.TenantId;

    public Task<DateTimeOffset> NowAsync(CancellationToken ct) => db.NowAsync(ct);

    private static T? Nullable<T>(DbDataReader r, int i)
        where T : struct => r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);

    private static string? NullableString(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    // ---- マスタ（5.2節） ----

    /// <summary>検査の今の版。読み込んでいなければ null。</summary>
    public async Task<ReleaseRow?> CurrentReleaseAsync(CancellationToken ct) =>
        (await db.QueryAsync("""
            SELECT r.id, r.kind, r.source, r.version FROM orders.master_current c
            JOIN orders.master_release r ON r.tenant_id = c.tenant_id AND r.id = c.release_id AND r.kind = c.kind
            WHERE c.kind = 'lab'
            """, r => new ReleaseRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)), ct)).SingleOrDefault();

    public Task<List<ReleaseRow>> ReleasesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => db.ReleasesAsync(ids, ct);

    private const string TestColumns = "release_id, code, name, name_kana, specimen, available";

    private static LabTestRow MapTest(DbDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetBoolean(5));

    /// <summary>ある版の検査（符号の集まり）。</summary>
    public Task<List<LabTestRow>> TestsAsync(Guid release, IReadOnlyCollection<string> codes, CancellationToken ct) =>
        db.QueryAsync($"SELECT {TestColumns} FROM orders.lab_test WHERE release_id = @r AND code = ANY(@c)", MapTest, ct,
            ("r", release), ("c", codes.Distinct().ToArray()));

    /// <summary>版と符号の組の検査（行の読み）。</summary>
    public Task<List<LabTestRow>> TestsOfItemsAsync(IReadOnlyCollection<LabItemRow> items, CancellationToken ct) =>
        items.Count == 0
            ? Task.FromResult(new List<LabTestRow>())
            : db.QueryAsync($"SELECT {TestColumns} FROM orders.lab_test WHERE release_id = ANY(@r) AND code = ANY(@c)", MapTest, ct,
                ("r", items.Select(i => i.ReleaseId).Distinct().ToArray()), ("c", items.Select(i => i.Code).Distinct().ToArray()));

    /// <summary>今の版の使える検査を、名前・かな・符号の前方一致で探す（7.1節）。</summary>
    public Task<List<LabTestRow>> SearchTestsAsync(Guid release, string query, int limit, CancellationToken ct) =>
        db.QueryAsync($"""
            SELECT {TestColumns} FROM orders.lab_test
            WHERE release_id = @r AND available
              AND (@q = '' OR starts_with(name, @q) OR starts_with(name_kana, @q) OR starts_with(lower(code), lower(@q)))
            ORDER BY name_kana, code LIMIT {limit}
            """, MapTest, ct, ("r", release), ("q", query));

    // ---- 指示（5.4節） ----

    private const string OrderColumns = "o.id, o.patient_id, o.encounter_id, o.service_date, o.author, o.created_at, o.create_request_id";

    private static LabOrderRow MapOrder(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetFieldValue<DateOnly>(3), r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5), r.GetGuid(6));

    public async Task<LabOrderRow?> OrderAsync(Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {OrderColumns} FROM orders.lab_order o WHERE o.id = @id", MapOrder, ct, ("id", id))).SingleOrDefault();

    public Task<List<LabOrderRow>> OrdersAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        db.QueryAsync($"SELECT {OrderColumns} FROM orders.lab_order o WHERE o.id = ANY(@ids)", MapOrder, ct, ("ids", ids.Distinct().ToArray()));

    public async Task<LabOrderRow?> OrderByRequestAsync(Guid author, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {OrderColumns} FROM orders.lab_order o WHERE o.author = @a AND o.create_request_id = @q", MapOrder, ct,
            ("a", author), ("q", requestId))).SingleOrDefault();

    public Task<List<LabOrderRow>> OrdersOfEncounterAsync(Guid encounter, CancellationToken ct) =>
        db.QueryAsync($"SELECT {OrderColumns} FROM orders.lab_order o WHERE o.encounter_id = @e ORDER BY o.created_at, o.id", MapOrder, ct, ("e", encounter));

    private const string DraftColumns = "lab_order_id, version_number, patient_id, author, content_id, revision, last_drafted_at, finalized_version_id, discarded_at";

    private static LabDraftRow MapDraft(DbDataReader r) =>
        new(r.GetGuid(0), r.GetInt32(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4), r.GetInt32(5), r.GetFieldValue<DateTimeOffset>(6), Nullable<Guid>(r, 7),
            Nullable<DateTimeOffset>(r, 8));

    /// <summary>指示の下書きを FOR UPDATE で読む（同じ下書きへの保存・確定・破棄を1件ずつにする。6.3節）。</summary>
    public async Task<LabDraftRow?> LockDraftAsync(Guid order, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {DraftColumns} FROM orders.lab_order_draft WHERE lab_order_id = @o ORDER BY version_number DESC LIMIT 1 FOR UPDATE",
            MapDraft, ct, ("o", order))).SingleOrDefault();

    public async Task<LabDraftRow?> DraftAsync(Guid order, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {DraftColumns} FROM orders.lab_order_draft WHERE lab_order_id = @o ORDER BY version_number DESC LIMIT 1",
            MapDraft, ct, ("o", order))).SingleOrDefault();

    public Task<List<LabDraftRow>> OpenDraftsAsync(IReadOnlyCollection<Guid> orders, CancellationToken ct) =>
        db.QueryAsync($"""
            SELECT {DraftColumns} FROM orders.lab_order_draft
            WHERE lab_order_id = ANY(@o) AND finalized_version_id IS NULL AND discarded_at IS NULL ORDER BY lab_order_id, version_number
            """, MapDraft, ct, ("o", orders.ToArray()));

    private const string ContentColumns = "id, lab_order_id, timing, scheduled_on, destination, complete";

    private static LabContentRow MapContent(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), NullableString(r, 2), Nullable<DateOnly>(r, 3), NullableString(r, 4), r.GetBoolean(5));

    public Task<List<LabContentRow>> ContentsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        db.QueryAsync($"SELECT {ContentColumns} FROM orders.lab_order_content WHERE id = ANY(@ids)", MapContent, ct, ("ids", ids.Distinct().ToArray()));

    /// <summary>中身の行（検査）を、中身ごとに行の番号の順で。</summary>
    public async Task<Dictionary<Guid, List<LabItemRow>>> ItemsAsync(IReadOnlyCollection<Guid> contents, CancellationToken ct)
    {
        var ids = contents.Distinct().ToArray();
        var rows = await db.QueryAsync("""
            SELECT content_id, item_no, test_release_id, test_code, test_name FROM orders.lab_order_item WHERE content_id = ANY(@c) ORDER BY content_id, item_no
            """, r => (Content: r.GetGuid(0), Row: new LabItemRow(r.GetInt16(1), r.GetGuid(2), r.GetString(3), r.GetString(4))), ct, ("c", ids));
        var result = ids.ToDictionary(id => id, _ => new List<LabItemRow>());
        foreach (var (content, row) in rows)
        {
            result[content].Add(row);
        }

        return result;
    }

    private const string VersionColumns = "v.id, v.lab_order_id, v.patient_id, v.version_number, v.content_id, v.author, v.finalized_by, v.finalized_at, v.finalized_from_revision, v.finalize_request_id";

    private static LabVersionRow MapVersion(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), r.GetGuid(4), r.GetGuid(5), r.GetGuid(6), r.GetFieldValue<DateTimeOffset>(7), r.GetInt32(8), r.GetGuid(9));

    public async Task<LabVersionRow?> VersionAsync(Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {VersionColumns} FROM orders.lab_order_version v WHERE v.id = @id", MapVersion, ct, ("id", id))).SingleOrDefault();

    public async Task<LabVersionRow?> VersionByRequestAsync(Guid finalizedBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {VersionColumns} FROM orders.lab_order_version v WHERE v.finalized_by = @b AND v.finalize_request_id = @q", MapVersion, ct,
            ("b", finalizedBy), ("q", requestId))).SingleOrDefault();

    /// <summary>
    /// 今の確定版（CurrentLabOrderVersions。5.4節）：取消の行がない指示の、訂正の版に指されていない版。一覧・「本日の検査あり」・時系列・受付の取消の確かめのすべてが使う。
    /// </summary>
    private const string CurrentVersionCondition = """
        NOT EXISTS (SELECT 1 FROM orders.lab_order_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)
        AND NOT EXISTS (SELECT 1 FROM orders.lab_order_cancellation x WHERE x.tenant_id = v.tenant_id AND x.lab_order_id = v.lab_order_id)
        """;

    /// <summary>確定した版のうち最新（取消の有無によらない。取消の確かめに使う）。</summary>
    public async Task<LabVersionRow?> LatestVersionAsync(Guid order, CancellationToken ct) =>
        (await db.QueryAsync($"""
            SELECT {VersionColumns} FROM orders.lab_order_version v
            WHERE v.lab_order_id = @o AND NOT EXISTS (SELECT 1 FROM orders.lab_order_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)
            """, MapVersion, ct, ("o", order))).SingleOrDefault();

    public Task<List<LabVersionRow>> CurrentVersionsOfOrdersAsync(IReadOnlyCollection<Guid> orders, CancellationToken ct) =>
        db.QueryAsync($"SELECT {VersionColumns} FROM orders.lab_order_version v WHERE v.lab_order_id = ANY(@o) AND {CurrentVersionCondition} ORDER BY v.finalized_at, v.id",
            MapVersion, ct, ("o", orders.ToArray()));

    /// <summary>
    /// 患者の確定した版のすべて（時系列。確定した順）。<paramref name="includeCancelled"/> なら取消した指示の版も（印は呼ぶ側が付ける）。
    /// 受診の順に並べる・期間で絞る・件数で切るのは <see cref="OrderVisits.NewestVisitFirstAsync"/>（#1397）。
    /// </summary>
    public Task<List<LabVersionRow>> VersionsOfPatientAsync(Guid patient, bool includeCancelled, CancellationToken ct) =>
        db.QueryAsync($"""
            SELECT {VersionColumns} FROM orders.lab_order_version v
            WHERE v.patient_id = @p
              AND NOT EXISTS (SELECT 1 FROM orders.lab_order_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)
              AND (@inc OR NOT EXISTS (SELECT 1 FROM orders.lab_order_cancellation x WHERE x.tenant_id = v.tenant_id AND x.lab_order_id = v.lab_order_id))
            ORDER BY v.finalized_at, v.id
            """, MapVersion, ct, ("p", patient), ("inc", includeCancelled));

    private const string CancellationColumns = "lab_order_id, patient_id, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id";

    private static LabCancellationRow MapCancellation(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), r.GetString(4), r.GetString(5), r.GetGuid(6), r.GetFieldValue<DateTimeOffset>(7), r.GetGuid(8));

    public async Task<LabCancellationRow?> CancellationAsync(Guid order, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {CancellationColumns} FROM orders.lab_order_cancellation WHERE lab_order_id = @o", MapCancellation, ct, ("o", order))).SingleOrDefault();

    public Task<List<LabCancellationRow>> CancellationsAsync(IReadOnlyCollection<Guid> orders, CancellationToken ct) =>
        db.QueryAsync($"SELECT {CancellationColumns} FROM orders.lab_order_cancellation WHERE lab_order_id = ANY(@o)", MapCancellation, ct, ("o", orders.Distinct().ToArray()));

    /// <summary>同じ職員の同じ requestId の取消の行（UNIQUE (tenant_id, cancelled_by, cancel_request_id) で1つに決まる。6.4節の2）。</summary>
    public async Task<LabCancellationRow?> CancellationByRequestAsync(Guid cancelledBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {CancellationColumns} FROM orders.lab_order_cancellation WHERE cancelled_by = @b AND cancel_request_id = @q", MapCancellation, ct,
            ("b", cancelledBy), ("q", requestId))).SingleOrDefault();

    // ---- 書き込み ----

    public Task InsertOrderAsync(LabOrderRow row, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.lab_order (id, tenant_id, patient_id, encounter_id, service_date, author, created_at, create_request_id)
            VALUES (@id, @t, @p, @e, @d, @a, now(), @q)
            """, ct, ("id", row.Id), ("t", TenantId), ("p", row.PatientId), ("e", row.EncounterId), ("d", row.ServiceDate), ("a", row.Author), ("q", row.CreateRequestId));

    /// <summary>中身と行を足す（追記だけ。中身 → 行の順。下書きの差し替え・版は後）。</summary>
    public async Task InsertContentAsync(Guid contentId, LabOrderRow order, string? timing, DateOnly? scheduledOn, string? destination, bool complete,
        IReadOnlyList<LabItemRow> items, CancellationToken ct)
    {
        await db.ExecAsync("""
            INSERT INTO orders.lab_order_content (id, tenant_id, lab_order_id, patient_id, order_service_date, timing, scheduled_on, destination, complete, created_at, created_by)
            VALUES (@id, @t, @o, @p, @d, @timing, @on, @dest, @c, now(), @by)
            """, ct, ("id", contentId), ("t", TenantId), ("o", order.Id), ("p", order.PatientId), ("d", order.ServiceDate), ("timing", timing),
            ("on", scheduledOn is DateOnly on ? on : null), ("dest", destination), ("c", complete), ("by", CurrentStaff.Value));
        foreach (var item in items)
        {
            await db.ExecAsync("""
                INSERT INTO orders.lab_order_item (tenant_id, content_id, content_complete, item_no, test_release_id, test_code, test_name)
                VALUES (@t, @c, @cc, @n, @r, @code, @name)
                """, ct, ("t", TenantId), ("c", contentId), ("cc", complete), ("n", item.ItemNo), ("r", item.ReleaseId), ("code", item.Code), ("name", item.Name));
        }
    }

    public Task InsertDraftAsync(LabOrderRow order, Guid contentId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.lab_order_draft (tenant_id, lab_order_id, version_number, patient_id, author, content_id, revision, last_drafted_at)
            VALUES (@t, @o, 1, @p, @a, @c, 1, now())
            """, ct, ("t", TenantId), ("o", order.Id), ("p", order.PatientId), ("a", order.Author), ("c", contentId));

    /// <summary>下書きの中身を差し替え、revision を1つ増やす。読んだ revision と「確定も破棄もしていない」を条件に入れ、1行も変わらなければ不具合として例外。</summary>
    public async Task ReplaceDraftContentAsync(LabDraftRow draft, Guid contentId, CancellationToken ct)
    {
        var updated = await db.ExecAsync("""
            UPDATE orders.lab_order_draft SET content_id = @c, revision = revision + 1, last_drafted_at = now()
            WHERE lab_order_id = @o AND version_number = @v AND revision = @r AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("c", contentId), ("o", draft.LabOrderId), ("v", draft.VersionNumber), ("r", draft.Revision));
        if (updated != 1)
        {
            throw new InvalidOperationException("検査の指示の下書きを保存できませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    public async Task MarkFinalizedAsync(LabDraftRow draft, Guid version, CancellationToken ct)
    {
        var updated = await db.ExecAsync("""
            UPDATE orders.lab_order_draft SET finalized_version_id = @fv
            WHERE lab_order_id = @o AND version_number = @v AND revision = @r AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("fv", version), ("o", draft.LabOrderId), ("v", draft.VersionNumber), ("r", draft.Revision));
        if (updated != 1)
        {
            throw new InvalidOperationException("検査の指示の下書きを確定済みにできませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    public async Task MarkDiscardedAsync(LabDraftRow draft, CancellationToken ct)
    {
        var updated = await db.ExecAsync("""
            UPDATE orders.lab_order_draft SET discarded_at = now(), discarded_by = @by
            WHERE lab_order_id = @o AND version_number = @v AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("by", CurrentStaff.Value), ("o", draft.LabOrderId), ("v", draft.VersionNumber));
        if (updated != 1)
        {
            throw new InvalidOperationException("検査の指示の下書きを破棄できませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    public Task InsertVersionAsync(LabVersionRow row, int demographicsVersion, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.lab_order_version (id, tenant_id, lab_order_id, patient_id, version_number, supersedes_version_id, correction_reason,
                content_id, content_complete, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version)
            VALUES (@id, @t, @o, @p, @n, NULL, NULL, @c, true, @a, @by, now(), @r, @q, @dv)
            """, ct, ("id", row.Id), ("t", TenantId), ("o", row.LabOrderId), ("p", row.PatientId), ("n", row.VersionNumber), ("c", row.ContentId),
            ("a", row.Author), ("by", row.FinalizedBy), ("r", row.FinalizedFromRevision), ("q", row.FinalizeRequestId), ("dv", demographicsVersion));

    /// <summary>
    /// 確定した指示に依頼番号を付ける（docs/specs/specimen-collection.md 3.1）。確定と同じトランザクションで、連番を1つ進めて番号の行を足す。
    /// 連番の行のロックで同時の確定は1件ずつになり、取り消したトランザクションは連番も戻るので、本体は1から欠けずに続く。
    /// 下書きには付けない。指示1件に1つなので、最初の版（版1）の確定でだけ呼ぶ。
    /// </summary>
    public async Task IssueNumberAsync(Guid order, CancellationToken ct)
    {
        var body = (await db.QueryAsync("""
            INSERT INTO orders.lab_order_number_counter AS c (tenant_id, last_body) VALUES (@t, 1)
            ON CONFLICT (tenant_id) DO UPDATE SET last_body = c.last_body + 1
            RETURNING c.last_body
            """, r => r.GetInt64(0), ct, ("t", TenantId))).Single();
        await db.ExecAsync("INSERT INTO orders.lab_order_number (tenant_id, lab_order_id, number, issued_at) VALUES (@t, @o, @n, now())", ct,
            ("t", TenantId), ("o", order), ("n", LabOrderNumber.FromBody(body).Value));
    }

    public Task InsertCancellationAsync(LabOrderRow order, LabVersionRow version, string cause, string reason, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.lab_order_cancellation (tenant_id, lab_order_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason,
                cancelled_by, cancelled_at, cancel_request_id)
            VALUES (@t, @o, @p, @a, @v, @n, @cause, @reason, @by, now(), @q)
            """, ct, ("t", TenantId), ("o", order.Id), ("p", order.PatientId), ("a", order.Author), ("v", version.Id), ("n", version.VersionNumber),
            ("cause", cause), ("reason", reason), ("by", CurrentStaff.Value), ("q", requestId));

    // ---- 検査のセット（5.3節） ----

    public async Task<List<LabSetRow>> SetsAsync(bool activeOnly, CancellationToken ct)
    {
        var sets = await db.QueryAsync("""
            SELECT id, name, display_order, active FROM orders.lab_set WHERE (NOT @a OR active) ORDER BY display_order, name, id
            """, r => (Id: r.GetGuid(0), Name: r.GetString(1), Order: r.GetInt16(2), Active: r.GetBoolean(3)), ct, ("a", activeOnly));
        var items = await db.QueryAsync("""
            SELECT set_id, test_code FROM orders.lab_set_item WHERE set_id = ANY(@s) ORDER BY set_id, item_no
            """, r => (Set: r.GetGuid(0), Code: r.GetString(1)), ct, ("s", sets.Select(s => s.Id).ToArray()));
        return sets.Select(s => new LabSetRow(s.Id, s.Name, s.Order, s.Active, items.Where(i => i.Set == s.Id).Select(i => i.Code).ToList())).ToList();
    }

    public async Task<bool> SetExistsAsync(Guid id, CancellationToken ct) =>
        (await db.QueryAsync("SELECT count(*) FROM orders.lab_set WHERE id = @id", r => r.GetInt64(0), ct, ("id", id))).Single() > 0;

    public async Task<bool> SetNameTakenAsync(string name, Guid? except, CancellationToken ct) =>
        (await db.QueryAsync("SELECT count(*) FROM orders.lab_set WHERE name = @n AND (@x::uuid IS NULL OR id <> @x)", r => r.GetInt64(0), ct, ("n", name), ("x", except))).Single() > 0;

    /// <summary>セットを足すか置き換える（項目は消して入れ直す。1つのトランザクション。5.3節）。</summary>
    public async Task UpsertSetAsync(Guid id, string name, short displayOrder, bool active, IReadOnlyList<string> codes, bool create, CancellationToken ct)
    {
        if (create)
        {
            await db.ExecAsync("""
                INSERT INTO orders.lab_set (tenant_id, id, name, display_order, active, updated_at, updated_by) VALUES (@t, @id, @n, @o, @a, now(), @by)
                """, ct, ("t", TenantId), ("id", id), ("n", name), ("o", displayOrder), ("a", active), ("by", CurrentStaff.Value));
        }
        else
        {
            await db.ExecAsync("""
                UPDATE orders.lab_set SET name = @n, display_order = @o, active = @a, updated_at = now(), updated_by = @by WHERE id = @id
                """, ct, ("id", id), ("n", name), ("o", displayOrder), ("a", active), ("by", CurrentStaff.Value));
            await db.ExecAsync("DELETE FROM orders.lab_set_item WHERE set_id = @id", ct, ("id", id));
        }

        for (var i = 0; i < codes.Count; i++)
        {
            await db.ExecAsync("INSERT INTO orders.lab_set_item (tenant_id, set_id, item_no, test_code) VALUES (@t, @s, @n, @c)", ct,
                ("t", TenantId), ("s", id), ("n", (short)(i + 1)), ("c", codes[i]));
        }
    }

    // ---- 「本日の検査あり」（3.2節） ----

    /// <summary>
    /// 受付の集まりに当たる、今の確定版の検査の指示（3.2節の表）。1回の照会で読む。受付は取消していないものだけを渡すこと。
    /// 結果が結び付いた指示（ResultAvailable）は数えない（lab-results-import.md 6.5。結果が既に来ている検査に印を出すと、同じ検査をもう一度採りうる。#533）。
    /// same_day は指示を出した受付そのもの、next_visit は「指示の受付の診療日 ＝ 前回の受診日」の同じ患者の受付、date は「scheduled_on ＝ 診療日」の同じ患者の受付。
    /// </summary>
    public async Task<List<LabDueRow>> DueAsync(IReadOnlyCollection<EncounterOrderStateQuery> encounters, CancellationToken ct)
    {
        if (encounters.Count == 0)
        {
            return [];
        }

        var list = encounters.ToList();
        await using var batch = await BatchAsync($"""
            SELECT q.encounter_id, {OrderColumns}, {VersionColumns}
            FROM unnest(@e, @p, @d, @prev) AS q(encounter_id, patient_id, service_date, prev)
            JOIN orders.lab_order o ON o.patient_id = q.patient_id
            JOIN orders.lab_order_version v ON v.tenant_id = o.tenant_id AND v.lab_order_id = o.id
            JOIN orders.lab_order_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            WHERE {CurrentVersionCondition}
              AND NOT EXISTS (SELECT 1 FROM orders.lab_result_link l WHERE l.tenant_id = o.tenant_id AND l.lab_order_id = o.id AND {LabResultStore.LiveLinkCondition})
              AND ((c.timing = 'same_day' AND o.encounter_id = q.encounter_id)
                OR (c.timing = 'next_visit' AND q.prev IS NOT NULL AND o.service_date = q.prev)
                OR (c.timing = 'date' AND c.scheduled_on = q.service_date))
            ORDER BY q.encounter_id, v.finalized_at, v.id
            """, ct,
            new NpgsqlParameter("e", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = list.Select(x => x.EncounterId.Value).ToArray() },
            new NpgsqlParameter("p", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = list.Select(x => x.PatientId.Value).ToArray() },
            new NpgsqlParameter("d", NpgsqlDbType.Array | NpgsqlDbType.Date) { Value = list.Select(x => x.ServiceDate).ToArray() },
            new NpgsqlParameter("prev", NpgsqlDbType.Array | NpgsqlDbType.Date) { Value = list.Select(x => x.PreviousServiceDate is DateOnly d ? (object)d : DBNull.Value).ToArray() });
        await using var reader = await batch.ExecuteReaderAsync(ct);
        var result = new List<LabDueRow>();
        while (await reader.ReadAsync(ct))
        {
            var order = new LabOrderRow(reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetFieldValue<DateOnly>(4), reader.GetGuid(5),
                reader.GetFieldValue<DateTimeOffset>(6), reader.GetGuid(7));
            var version = new LabVersionRow(reader.GetGuid(8), reader.GetGuid(9), reader.GetGuid(10), reader.GetInt32(11), reader.GetGuid(12), reader.GetGuid(13),
                reader.GetGuid(14), reader.GetFieldValue<DateTimeOffset>(15), reader.GetInt32(16), reader.GetGuid(17));
            result.Add(new LabDueRow(reader.GetGuid(0), order, version));
        }

        return result;
    }

    private async Task<NpgsqlBatch> BatchAsync(string sql, CancellationToken ct, params NpgsqlParameter[] parameters)
    {
        var unitOfWork = db.UnitOfWork;
        await unitOfWork.BeginAsync(ct);
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.AddRange(parameters);
        return new NpgsqlBatch((NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction) { BatchCommands = { command } };
    }

    /// <summary>生きている結果の結び付けがある指示（6.5 の ResultAvailable。lab-results-import.md 5.4・6.5、#533）。</summary>
    public async Task<HashSet<Guid>> OrdersWithResultsAsync(IReadOnlyCollection<Guid> orders, CancellationToken ct) =>
        orders.Count == 0 ? [] : (await db.QueryAsync($"""
            SELECT DISTINCT l.lab_order_id FROM orders.lab_result_link l WHERE l.lab_order_id = ANY(@o) AND {LabResultStore.LiveLinkCondition}
            """, r => r.GetGuid(0), ct, ("o", orders.ToArray()))).ToHashSet();

    // ---- 会計連携の読み（billing-medical-data.md 12.5、#543） ----

    /// <summary>
    /// 受付で出した、検査の日が「当日」で確定して取消していない指示の今の版と、その行（確定の順・行番号の順）。請求用コードは行が指す版（test_release_id）の
    /// lab_test の値で、今の版で引き直さない（ない版は null）。
    /// </summary>
    public async Task<List<FinalizedLabOrderForBilling>> SameDayForBillingAsync(Guid encounter, CancellationToken ct)
    {
        var rows = await db.QueryAsync($"""
            SELECT o.id, v.id, o.patient_id, o.encounter_id, c.destination, v.finalized_at, i.item_no, i.test_code, i.test_name, t.claim_code
            FROM orders.lab_order o
            JOIN orders.lab_order_version v ON v.tenant_id = o.tenant_id AND v.lab_order_id = o.id
            JOIN orders.lab_order_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            JOIN orders.lab_order_item i ON i.tenant_id = c.tenant_id AND i.content_id = c.id
            LEFT JOIN orders.lab_test t ON t.tenant_id = i.tenant_id AND t.release_id = i.test_release_id AND t.code = i.test_code
            WHERE o.encounter_id = @e AND c.timing = 'same_day' AND {CurrentVersionCondition}
            ORDER BY v.finalized_at, v.id, i.item_no
            """, r => (Order: r.GetGuid(0), Version: r.GetGuid(1), Patient: r.GetGuid(2), Encounter: r.GetGuid(3), Destination: r.GetString(4),
                FinalizedAt: r.GetFieldValue<DateTimeOffset>(5), ItemNo: (int)r.GetInt16(6), Code: r.GetString(7), Name: r.GetString(8), Claim: NullableString(r, 9)),
            ct, ("e", encounter));
        return rows.GroupBy(x => x.Version).Select(g =>
        {
            var first = g.First();
            return new FinalizedLabOrderForBilling(
                LabOrderId.From(first.Order), LabOrderVersionId.From(first.Version), PatientId.From(first.Patient), EncounterId.From(first.Encounter), first.Destination,
                first.FinalizedAt,
                g.Select(x => new FinalizedLabItemForBilling(x.ItemNo,
                    LabTestCode.TryParse(x.Code, out var code) ? code : throw new InvalidOperationException("検査の指示の行の符号の形が誤っています。"), x.Name, x.Claim)).ToList());
        }).ToList();
    }

    /// <summary>
    /// 受付ごとの、当日の指示の版の集まり（12.5 の GetFactsManyAsync）。今の確定版（取消を除く）、取消した当日の指示のすべての確定版、最後の確定・取消の時刻。
    /// 頼んだ受付はすべて（指示がなくても）返す。頼んでいない受付の行が返れば不具合として止める。
    /// </summary>
    public async Task<IReadOnlyDictionary<EncounterId, EncounterLabOrderFacts>> SameDayFactsAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var ids = encounters.Select(e => e.Value).Distinct().ToArray();
        var result = ids.ToDictionary(EncounterId.From, _ => EncounterLabOrderFacts.None);
        if (ids.Length == 0)
        {
            return result;
        }

        var rows = await db.QueryAsync("""
            SELECT o.encounter_id, v.id, v.finalized_at, x.cancelled_at,
                   NOT EXISTS (SELECT 1 FROM orders.lab_order_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)
            FROM orders.lab_order o
            JOIN orders.lab_order_version v ON v.tenant_id = o.tenant_id AND v.lab_order_id = o.id
            JOIN orders.lab_order_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            LEFT JOIN orders.lab_order_cancellation x ON x.tenant_id = o.tenant_id AND x.lab_order_id = o.id
            WHERE o.encounter_id = ANY(@e) AND c.timing = 'same_day'
            """, r => (Encounter: r.GetGuid(0), Version: r.GetGuid(1), FinalizedAt: r.GetFieldValue<DateTimeOffset>(2), CancelledAt: Nullable<DateTimeOffset>(r, 3),
                Latest: r.GetBoolean(4)), ct, ("e", ids));
        foreach (var group in rows.GroupBy(r => r.Encounter))
        {
            var key = EncounterId.From(group.Key);
            if (!result.ContainsKey(key))
            {
                throw new InvalidOperationException("当日の指示の読みが、頼んでいない受付の行を返しました。");
            }

            var current = group.Where(r => r.Latest && r.CancelledAt is null).Select(r => LabOrderVersionId.From(r.Version)).ToHashSet();
            var cancelled = group.Where(r => r.CancelledAt is not null).Select(r => LabOrderVersionId.From(r.Version)).ToHashSet();
            var last = group.Select(r => (DateTimeOffset?)r.FinalizedAt).Concat(group.Select(r => r.CancelledAt)).Max();
            result[key] = new EncounterLabOrderFacts(current, cancelled, last);
        }

        return result;
    }

    // ---- 他のモジュールが頼る口 ----

    /// <summary>受付の取消の 409 で残っている種類として示す符号。</summary>
    public string RecordKind => "lab_order";

    /// <summary>
    /// 受付に「生きている」検査の指示があるか（6.5節）：確定も破棄もしていない下書きがある、または確定して取消していない版がある。
    /// 破棄した下書きしかない指示・取消した指示は数えない（受付を取り消せる）。
    /// </summary>
    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await db.QueryAsync($"""
            SELECT count(*) FROM orders.lab_order o
            WHERE o.encounter_id = @e
              AND (EXISTS (SELECT 1 FROM orders.lab_order_draft d WHERE d.tenant_id = o.tenant_id AND d.lab_order_id = o.id AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL)
                OR EXISTS (SELECT 1 FROM orders.lab_order_version v WHERE v.tenant_id = o.tenant_id AND v.lab_order_id = o.id AND {CurrentVersionCondition}))
            """, r => r.GetInt64(0), cancellationToken, ("e", encounter.Value))).Single() > 0;

    /// <summary>受付の、確定も破棄もしていない検査の指示の下書き（6.5節。記録の確定の確かめ）。</summary>
    public async Task<IReadOnlyList<OpenOrderDraft>> OpenDraftsOfEncounterAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await db.QueryAsync("""
            SELECT d.author FROM orders.lab_order_draft d JOIN orders.lab_order o ON o.tenant_id = d.tenant_id AND o.id = d.lab_order_id
            WHERE o.encounter_id = @e AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL
            """, r => r.GetGuid(0), cancellationToken, ("e", encounter.Value)))
        .Select(a => new OpenOrderDraft("lab_order", StaffId.From(a))).ToList();

    /// <summary>受付ごとの「本日の検査あり」の数（IEncounterOrderStateSource の検査の側。6.6節）。当たる指示のない受付は含めない。</summary>
    internal async Task<IReadOnlyDictionary<EncounterId, int>> LabDueCountsAsync(IReadOnlyCollection<EncounterOrderStateQuery> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var due = await DueAsync(encounters, cancellationToken);
        return due.GroupBy(d => d.EncounterId).ToDictionary(g => EncounterId.From(g.Key), g => g.Select(x => x.Order.Id).Distinct().Count());
    }
}

/// <summary>受付の処方の印（<see cref="PrescriptionStore.PrescriptionMarksAsync"/> の結果。prescriptions.md 15.4）。</summary>
internal sealed record PrescriptionMarks(bool HasLivePrescription, bool HasCancelledPrescription, bool HasOpenCorrectionDraft, bool SlipReissueRequired, bool SlipSettlementRequired);

/// <summary>
/// 受付の指示の状態を、種類をまたいで返す（Reception の <see cref="IEncounterOrderStateSource"/>。登録は1つだけなので、処方の印（#540、prescriptions.md 15.4）と
/// 検査の「本日の検査あり」（#532、lab-orders-and-nutrition-requests.md 6.6節）をここでまとめる。<see cref="OrderDraftsOfEncounter"/> と同じ形）。
/// </summary>
internal sealed class OrderStatesOfEncounter(PrescriptionStore prescriptions, LabOrderStore labOrders, NextVisitGuideStore nextVisitGuides) : IEncounterOrderStateSource
{
    public async Task<IReadOnlyDictionary<EncounterId, EncounterOrderState>> GetAsync(IReadOnlyCollection<EncounterOrderStateQuery> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var ids = encounters.Select(q => q.EncounterId).ToList();
        var marks = await prescriptions.PrescriptionMarksAsync(ids, cancellationToken);
        var labDue = await labOrders.LabDueCountsAsync(encounters, cancellationToken);

        // 次回の目安の要約と「次回の検査あり」（#539、next-visit-guide.md 4.3・6.5）。
        var guides = await nextVisitGuides.SummariesAsync(ids, cancellationToken);
        var nextVisitLabs = await nextVisitGuides.NextVisitLabCountsAsync(ids, cancellationToken);
        return marks.Keys.Union(labDue.Keys).Union(guides.Keys).Union(nextVisitLabs.Keys).ToDictionary(e => e, e =>
        {
            var m = marks.TryGetValue(e, out var x) ? x : new PrescriptionMarks(false, false, false, false, false);
            return new EncounterOrderState(m.HasLivePrescription, m.HasCancelledPrescription, m.HasOpenCorrectionDraft, m.SlipReissueRequired,
                labDue.TryGetValue(e, out var n) ? n : 0,
                guides.TryGetValue(e, out var g) ? g : null,
                nextVisitLabs.TryGetValue(e, out var l) ? l : 0)
            {
                SlipSettlementRequired = m.SlipSettlementRequired,
            };
        });
    }
}

/// <summary>
/// 受付の、確定も破棄もしていない指示の下書きを、種類をまたいで返す（Records の <see cref="IEncounterOpenOrderDrafts"/>。登録は1つだけなので、処方と検査の指示と栄養指導の依頼をここでまとめる。
/// lab-orders-and-nutrition-requests.md 4.2節）。
/// </summary>
internal sealed class OrderDraftsOfEncounter(PrescriptionStore prescriptions, LabOrderStore labOrders, NutritionRequestStore nutritionRequests) : IEncounterOpenOrderDrafts
{
    public async Task<IReadOnlyList<OpenOrderDraft>> ListAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        var result = new List<OpenOrderDraft>(await prescriptions.ListAsync(encounter, cancellationToken));
        result.AddRange(await labOrders.OpenDraftsOfEncounterAsync(encounter, cancellationToken));
        result.AddRange(await nutritionRequests.OpenDraftsOfEncounterAsync(encounter, cancellationToken)); // 栄養指導の依頼（#537、6.5節）
        return result;
    }
}
