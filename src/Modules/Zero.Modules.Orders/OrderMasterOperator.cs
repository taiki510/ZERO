using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;

namespace Zero.Modules.Orders;

/// <summary>運用者のマスタの操作を断った理由。文はそのまま運用者に出す（ファイルの中の文字・例外の文を入れない）。</summary>
internal sealed class OrderMasterRefusedException(string message) : Exception(message);

/// <summary>読み込んである版の見出し。</summary>
internal sealed record LoadedMasterRelease(Guid Id, string Kind, string Source, string Version, DateOnly PublishedOn, string ContentSha256, DateTimeOffset LoadedAt);

/// <summary>ファイルの中の1つの版を読み込むとどうなるか（6.1節の表）。</summary>
internal enum MasterLoadState
{
    /// <summary>同じ（種類、出典、版）がない。入れる。</summary>
    New,

    /// <summary>あり、要約値も公開日も同じ。何もしない。</summary>
    Loaded,

    /// <summary>あり、要約値が違う。断る。</summary>
    ContentChanged,
}

/// <summary>読み込みの下見の1行。<paramref name="Current"/> は、その種類の今の版（なければ null で、入れた版が今の版になる）。</summary>
internal sealed record MasterLoadStep(OrderMasterFileRelease Release, MasterLoadState State, LoadedMasterRelease? Current)
{
    public bool BecomesCurrent => State == MasterLoadState.New && Current is null;
}

/// <summary>切り替えの下見。<paramref name="After"/> が null なら読み込んでいない版、<paramref name="Before"/> が null ならその種類の今の版がない。</summary>
internal sealed record MasterSwitchPreview(
    LoadedMasterRelease? Before, LoadedMasterRelease? After, MasterContent BeforeContent, MasterContent AfterContent, IReadOnlyList<AffectedLabSet> Sets, IReadOnlyList<(string Name, long Count)> Finalized);

/// <summary>残した監査の記録（連鎖の番号、日時、操作の符号）。</summary>
internal sealed record MasterAuditReceipt(string Action, string Kind, long Sequence, DateTimeOffset OccurredAt);

/// <summary>
/// 運用者がマスタの版を読み込み・切り替える処理（docs/specs/order-master-loading.md 6節、ADR-0071、#1668）。所有者の接続で、いまの医療機関を設定して動く
/// （所有者にも FORCE の行単位のセキュリティが効くので、ほかの医療機関の行は読めも書けもしない）。
/// 下見（Preview）と書き込みを分ける：運用者が見て版を打ち直す間は、トランザクションもロックも持たない。書き込みは読み直して、下見と同じときだけ行う。
/// 「今の版がなければ今の版にする」のは、ここだけの決まり（種まき・試験の <see cref="OrdersModule.LoadMasterAsync"/> は、読み込んだ版を今の版にする）。
/// </summary>
internal static class OrderMasterOperator
{
    public const string TryAgain = "確かめている間に、マスタの状態が変わりました。何も変えていません。もう一度流してください。";

    /// <summary>ZERO に埋め込んだマスタの単位（符号 → 表示名）。読む部品は目録に触らないので、ここで作って渡す。</summary>
    public static IReadOnlyDictionary<string, string> EmbeddedUnits { get; } = ReadEmbeddedUnits();

    private static Dictionary<string, string> ReadEmbeddedUnits()
    {
        var units = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var release in OrderMasterCatalog.Releases.Where(r => r.Kind == "drug"))
        {
            var items = OrdersModule.MasterReleasesOf(OrderMasterCatalog.ReadJson(release)).Single(r => r.Kind == "drug").Items;
            foreach (var drug in OrderMasterItems.FromJson("drug", items).Drugs)
            {
                foreach (var (code, label) in drug.Units.Select(u => (u.Code.Value, u.Label)).Concat(drug.TotalUnits.Select(u => (u.Code.Value, u.Label))))
                {
                    units[code] = label;
                }
            }
        }

        return units;
    }

    // ======================= 読み込み（6.1節） =======================

    public static Task<IReadOnlyList<MasterLoadStep>> PreviewLoadAsync(string owner, TenantId tenant, OrderMasterFile file, CancellationToken ct) =>
        InTransactionAsync(owner, tenant, commit: false, (c, _) => StepsAsync(c, tenant, file, ct), ct);

    private static async Task<IReadOnlyList<MasterLoadStep>> StepsAsync(Connected c, TenantId tenant, OrderMasterFile file, CancellationToken ct)
    {
        var steps = new List<MasterLoadStep>();
        foreach (var release in file.Releases)
        {
            var existing = await OrdersModule.FindReleaseAsync(c.Connection, c.Transaction, tenant, release.Kind, release.Source, release.Version, ct);
            var state = existing is not { } e ? MasterLoadState.New
                : e.ContentSha256 == release.ContentSha256 && e.PublishedOn == release.PublishedOn ? MasterLoadState.Loaded : MasterLoadState.ContentChanged;
            steps.Add(new MasterLoadStep(release, state, await CurrentAsync(c, tenant, release.Kind, forUpdate: false, ct)));
        }

        return steps;
    }

    /// <summary>下見のとおりに読み込む。1つのトランザクションで、版と行・今の版・監査をまとめて書く。下見と違う状態になっていれば、全部を取り消して断る。</summary>
    public static async Task<IReadOnlyList<MasterAuditReceipt>> LoadAsync(
        string owner, TenantId tenant, OrderMasterFile file, IReadOnlyList<MasterLoadStep> preview, CancellationToken ct)
    {
        var written = await InTransactionAsync(owner, tenant, commit: true, async (c, audit) =>
        {
            var now = await StepsAsync(c, tenant, file, ct);
            if (!now.Select(Seen).SequenceEqual(preview.Select(Seen)))
            {
                throw new OrderMasterRefusedException(TryAgain);
            }

            var actions = new List<(AuditAction Action, string Kind, Guid Release)>();
            foreach (var step in now.Where(s => s.State == MasterLoadState.New))
            {
                var id = await OrdersModule.InsertReleaseAsync(c.Connection, c.Transaction, tenant, step.Release, Only(file.Content, step.Release.Kind), ct);
                actions.Add((AuditAction.MasterLoad, step.Release.Kind, id));
                if (!step.BecomesCurrent)
                {
                    continue;
                }

                // 今の版がない種類だけ（ON CONFLICT DO NOTHING：同時に今の版ができていたら 0 行になり、見せた「今の版になります」と違うので全部を取り消す）
                await using var current = PrescriptionStore.Batch(c.Connection, c.Transaction, """
                    INSERT INTO orders.master_current (tenant_id, kind, release_id) VALUES (@t, @k, @r) ON CONFLICT (tenant_id, kind) DO NOTHING
                    """, [("t", tenant.Value), ("k", step.Release.Kind), ("r", id)]);
                if (await current.ExecuteNonQueryAsync(ct) != 1)
                {
                    throw new OrderMasterRefusedException(TryAgain);
                }

                actions.Add((AuditAction.MasterSwitch, step.Release.Kind, id));
            }

            Record(audit, actions);
            return actions;
        }, ct);
        return await ReceiptsAsync(owner, tenant, written, ct);

        static (MasterLoadState, Guid?) Seen(MasterLoadStep step) => (step.State, step.Current?.Id);
    }

    /// <summary>その種類の行だけの中身（1つのファイルの医薬品と用法は、別々の版になる）。</summary>
    private static MasterContent Only(MasterContent content, string kind) => kind switch
    {
        "drug" => MasterContent.Empty with { Drugs = content.Drugs },
        "usage" => MasterContent.Empty with { Usages = content.Usages },
        "disease" => MasterContent.Empty with { Diseases = content.Diseases, Modifiers = content.Modifiers },
        _ => MasterContent.Empty with { LabTests = content.LabTests },
    };

    // ======================= 切り替え（6.2節） =======================

    public static Task<MasterSwitchPreview> PreviewSwitchAsync(string owner, TenantId tenant, string kind, string source, string version, CancellationToken ct) =>
        InTransactionAsync(owner, tenant, commit: false, async (c, _) =>
        {
            var before = await CurrentAsync(c, tenant, kind, forUpdate: false, ct);
            var after = await OrdersModule.FindReleaseAsync(c.Connection, c.Transaction, tenant, kind, source, version, ct) is { } found
                ? new LoadedMasterRelease(found.Id, kind, source, version, found.PublishedOn, found.ContentSha256, found.LoadedAt)
                : null;
            if (before is null || after is null || before.Id == after.Id)
            {
                return new MasterSwitchPreview(before, after, MasterContent.Empty, MasterContent.Empty, [], []);
            }

            var beforeContent = await OrderMasterItems.FromDatabaseAsync(c.Connection, c.Transaction, tenant, before.Id, ct);
            var afterContent = await OrderMasterItems.FromDatabaseAsync(c.Connection, c.Transaction, tenant, after.Id, ct);
            var sets = kind == "lab" ? OrderMasterDiff.AffectedSets(await ActiveSetsAsync(c, tenant, ct), beforeContent, afterContent) : [];
            return new MasterSwitchPreview(before, after, beforeContent, afterContent, sets, await FinalizedAsync(c, tenant, kind, before.Id, ct));
        }, ct);

    /// <summary>
    /// 下見のとおりに今の版を切り替える。今の版の行をロックして読み直し、今の版か、影響を受けるセット（どのセットの、どの検査が、どう変わるか）が
    /// 下見から変わっていれば断る。
    /// </summary>
    public static async Task<IReadOnlyList<MasterAuditReceipt>> SwitchAsync(string owner, TenantId tenant, MasterSwitchPreview preview, CancellationToken ct)
    {
        var (before, after) = (preview.Before!, preview.After!);
        var written = await InTransactionAsync(owner, tenant, commit: true, async (c, audit) =>
        {
            if (after.Kind == "lab")
            {
                // 読み直した後、コミットまでの間にセットが作られる・書き換わるのを待たせる（セットを読む人は待たない）。
                await using var sets = PrescriptionStore.Batch(c.Connection, c.Transaction, "LOCK TABLE orders.lab_set, orders.lab_set_item IN SHARE MODE", []);
                await sets.ExecuteNonQueryAsync(ct);
            }

            if ((await CurrentAsync(c, tenant, after.Kind, forUpdate: true, ct))?.Id != before.Id)
            {
                throw new OrderMasterRefusedException(TryAgain);
            }

            if (after.Kind == "lab")
            {
                // 版の中身は変わらない（ZR002）ので、下見で読んだ中身とセットの今の中身を比べ直す。
                var now = OrderMasterDiff.AffectedSets(await ActiveSetsAsync(c, tenant, ct), preview.BeforeContent, preview.AfterContent);
                if (!now.Select(Seen).SequenceEqual(preview.Sets.Select(Seen), StringComparer.Ordinal))
                {
                    throw new OrderMasterRefusedException("確かめている間に、影響を受ける検査のセットが変わりました。何も変えていません。もう一度流してください。");
                }
            }

            await using (var update = PrescriptionStore.Batch(c.Connection, c.Transaction, """
                UPDATE orders.master_current SET release_id = @r WHERE tenant_id = @t AND kind = @k AND release_id = @b
                """, [("t", tenant.Value), ("k", after.Kind), ("r", after.Id), ("b", before.Id)]))
            {
                if (await update.ExecuteNonQueryAsync(ct) != 1)
                {
                    throw new OrderMasterRefusedException(TryAgain);
                }
            }

            var actions = new List<(AuditAction Action, string Kind, Guid Release)> { (AuditAction.MasterSwitch, after.Kind, after.Id), (AuditAction.MasterReplaced, before.Kind, before.Id) };
            Record(audit, actions);
            return actions;
        }, ct);
        return await ReceiptsAsync(owner, tenant, written, ct);

        static string Seen(AffectedLabSet set) => $"{set.Id:D}\n{set.Name}\n{string.Join('\n', set.Changes)}";
    }

    /// <summary>
    /// その版を指す、確定済みの処方・病名・検査の指示の件数（取消したものを除く）。訂正で指す版が変わったものも、どれかの確定した版がその版を指していれば数える
    /// （その版を見て出した指示が、一度は確定しているため）。患者の情報は読まない。
    /// </summary>
    private static async Task<IReadOnlyList<(string Name, long Count)>> FinalizedAsync(Connected c, TenantId tenant, string kind, Guid releaseId, CancellationToken ct)
    {
        (string Name, string Sql) query = kind switch
        {
            "drug" => ("処方", """
                SELECT count(DISTINCT v.prescription_id) FROM orders.prescription_version v
                JOIN orders.prescription_line l ON l.tenant_id = v.tenant_id AND l.content_id = v.content_id
                WHERE v.tenant_id = @t AND l.drug_release_id = @r
                  AND NOT EXISTS (SELECT 1 FROM orders.prescription_cancellation x WHERE x.tenant_id = v.tenant_id AND x.prescription_id = v.prescription_id)
                """),
            "usage" => ("処方", """
                SELECT count(DISTINCT v.prescription_id) FROM orders.prescription_version v
                JOIN orders.prescription_line l ON l.tenant_id = v.tenant_id AND l.content_id = v.content_id
                WHERE v.tenant_id = @t AND l.usage_release_id = @r
                  AND NOT EXISTS (SELECT 1 FROM orders.prescription_cancellation x WHERE x.tenant_id = v.tenant_id AND x.prescription_id = v.prescription_id)
                """),
            "disease" => ("病名", """
                SELECT count(DISTINCT v.disease_id) FROM orders.disease_version v
                JOIN orders.disease_content d ON d.tenant_id = v.tenant_id AND d.id = v.content_id
                WHERE v.tenant_id = @t
                  AND (d.disease_release_id = @r
                       OR EXISTS (SELECT 1 FROM orders.disease_content_modifier m WHERE m.tenant_id = d.tenant_id AND m.content_id = d.id AND m.modifier_release_id = @r))
                  AND NOT EXISTS (SELECT 1 FROM orders.disease_cancellation x WHERE x.tenant_id = v.tenant_id AND x.disease_id = v.disease_id)
                """),
            _ => ("検査の指示", """
                SELECT count(DISTINCT v.lab_order_id) FROM orders.lab_order_version v
                JOIN orders.lab_order_item i ON i.tenant_id = v.tenant_id AND i.content_id = v.content_id
                WHERE v.tenant_id = @t AND i.test_release_id = @r
                  AND NOT EXISTS (SELECT 1 FROM orders.lab_order_cancellation x WHERE x.tenant_id = v.tenant_id AND x.lab_order_id = v.lab_order_id)
                """),
        };
        await using var batch = PrescriptionStore.Batch(c.Connection, c.Transaction, query.Sql, [("t", tenant.Value), ("r", releaseId)]);
        batch.Timeout = 600; // 数年分の処方を数える
        return [(query.Name, (long)(await batch.ExecuteScalarAsync(ct))!)];
    }

    // ======================= DB の共通 =======================

    private sealed record Connected(NpgsqlConnection Connection, NpgsqlTransaction Transaction);

    private static async Task<LoadedMasterRelease?> CurrentAsync(Connected c, TenantId tenant, string kind, bool forUpdate, CancellationToken ct)
    {
        const string Sql = """
            SELECT r.id, r.kind, r.source, r.version, r.published_on, r.content_sha256, r.loaded_at FROM orders.master_current m
            JOIN orders.master_release r ON r.tenant_id = m.tenant_id AND r.id = m.release_id AND r.kind = m.kind
            WHERE m.tenant_id = @t AND m.kind = @k
            """;
        await using var batch = PrescriptionStore.Batch(c.Connection, c.Transaction, forUpdate ? Sql + " FOR UPDATE OF m" : Sql, [("t", tenant.Value), ("k", kind)]);
        await using var reader = await batch.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new LoadedMasterRelease(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetFieldValue<DateOnly>(4), reader.GetString(5), reader.GetFieldValue<DateTimeOffset>(6))
            : null;
    }

    private static async Task<IReadOnlyList<ActiveLabSet>> ActiveSetsAsync(Connected c, TenantId tenant, CancellationToken ct)
    {
        await using var batch = PrescriptionStore.Batch(c.Connection, c.Transaction, """
            SELECT s.id, s.name, i.test_code FROM orders.lab_set s JOIN orders.lab_set_item i ON i.tenant_id = s.tenant_id AND i.set_id = s.id
            WHERE s.tenant_id = @t AND s.active ORDER BY s.display_order, s.id, i.item_no
            """, [("t", tenant.Value)]);
        await using var reader = await batch.ExecuteReaderAsync(ct);
        var rows = new List<(Guid Id, string Name, string Code)>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add((reader.GetGuid(0), reader.GetString(1), reader.GetString(2)));
        }

        return [.. rows.GroupBy(r => (r.Id, r.Name)).Select(g => new ActiveLabSet(g.Key.Id, g.Key.Name, [.. g.Select(r => r.Code)]))];
    }

    private static void Record(IAuditRecorder audit, IReadOnlyList<(AuditAction Action, string Kind, Guid Release)> actions)
    {
        foreach (var (action, _, release) in actions)
        {
            audit.Record(new AuditEvent(action, AuditOutcome.Succeeded) { Target = new AuditTarget(AuditTargetType.OrderMasterRelease, AuditTargetId.From(release)) });
        }
    }

    /// <summary>
    /// 残した監査の記録の、連鎖の番号と日時（運用の記録との突き合わせに出す）。コミットの後に読むので、読めなくても書き込みの失敗にしない：空を返し、
    /// 呼ぶ側が「番号を読めませんでした」と出す。
    /// </summary>
    private static async Task<IReadOnlyList<MasterAuditReceipt>> ReceiptsAsync(
        string owner, TenantId tenant, IReadOnlyList<(AuditAction Action, string Kind, Guid Release)> actions, CancellationToken ct)
    {
        try
        {
            return await InTransactionAsync<IReadOnlyList<MasterAuditReceipt>>(owner, tenant, commit: false, async (c, _) =>
            {
                var receipts = new List<MasterAuditReceipt>();
                foreach (var (action, kind, release) in actions)
                {
                    await using var batch = PrescriptionStore.Batch(c.Connection, c.Transaction, """
                        SELECT chain_seq, occurred_at FROM audit.audit_entry WHERE tenant_id = @t AND action = @a AND target_id = @r ORDER BY chain_seq DESC LIMIT 1
                        """, [("t", tenant.Value), ("a", action.Code), ("r", release)]);
                    await using var reader = await batch.ExecuteReaderAsync(ct);
                    if (await reader.ReadAsync(ct))
                    {
                        receipts.Add(new MasterAuditReceipt(action.Code, kind, reader.GetInt64(0), new DateTimeOffset(reader.GetFieldValue<DateTime>(1), TimeSpan.Zero)));
                    }
                }

                return receipts;
            }, ct);
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            return [];
        }
    }

    /// <summary>DB の失敗（EF Core が包んだものを含む）。自分の断り（<see cref="OrderMasterRefusedException"/>）と、コミットの結果が分からない失敗は含まない。</summary>
    public static bool IsDatabaseFailure(Exception ex) =>
        ex is not CommitOutcomeUnknownException and (DbException or DbUpdateException or IOException or TimeoutException)
        || (ex is InvalidOperationException && ex.InnerException is { } inner && IsDatabaseFailure(inner));

    private static async Task<T> InTransactionAsync<T>(string owner, TenantId tenant, bool commit, Func<Connected, IAuditRecorder, Task<T>> work, CancellationToken ct)
    {
        await using var provider = OrdersModule.OwnerServices(owner);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(ct);
        var result = await work(new Connected((NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction), scope.ServiceProvider.GetRequiredService<IAuditRecorder>());
        if (commit)
        {
            await unitOfWork.CommitAsync(ct);
        }
        else
        {
            await unitOfWork.RollbackAsync(ct);
        }

        return result;
    }
}
