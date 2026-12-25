using System.Globalization;
using System.Net;
using System.Text;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の記録の主な防御が、操作の順番を乱数（種を固定）で入れ替えても成り立つことの試験（#538、NG-15。docs/process/design-and-verification.md の 3.5、
/// 設計メモ docs/specs/nutrition-records.md の 11.1）。実装より先に qa が書いた。
/// P1・P1'（同じ読み）に依頼を出し、依頼の受け付け・取消、記録の作成（依頼あり・なし・相手の患者の依頼）・保存・確定・訂正・取消・破棄、既読、取消の確かめ、
/// 相手の受付・患者で送る操作を並べて流す。毎回の操作の後に確かめる不変条件：
///  I1 記録の患者と、結び付いた依頼の患者が同じ。
///  I2 取消した依頼に生きた記録（破棄していない確定前の下書きか、取消していない確定した版）が結び付いていない。
///  I3 一度確定した版の行は変わらない。
///  I4 依頼した医師の未読の一覧が、今の版の既読の有無と取消の行から決まる状態と同じ（unread・unread_corrected・voided_unacknowledged だけが出る）。
///  I5 相手を名指しした操作（取り違えの操作）は 4xx で、どの行も変わらない。
/// 落ちたら種と操作の列を出す。
/// </summary>
public sealed class Issue538NutritionOrderIndependenceTests : Issue538NutritionRecordTestBase
{
    private enum Op
    {
        NewRequest, Accept, CancelRequest, CreateLinked, CreateUnlinked, CreateCross, Save, Finalize, Correct, Void, Discard, CrossContext, Read, AckVoid,
    }

    [Theory]
    [Trait("Req", "M3-09")]
    [Trait("Req", "REQ-306-3")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-006")]
    [Trait("Hazard", "HZ-103")]
    [InlineData(538)]
    [InlineData(5381)]
    [InlineData(53811)]
    public async Task NG15_records_never_link_across_patients_cancelled_requests_never_keep_live_records_versions_never_change_and_unread_follows_reads_in_any_order(int seed)
    {
        var c = await NgSetUpAsync();
        var patients = new[] { c.P1, c.P2 };
        var encounters = new[] { c.E1, c.E2 };
        for (var k = 0; k < 2; k++) await AcceptedNrAsync(c.S.Physician, c.Dietitian, patients[k], encounters[k], $"架空の目的：{k}");

        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var fingerprints = new Dictionary<string, string>();
        const int Steps = 60;
        try
        {
            for (var step = 0; step < Steps; step++)
            {
                var op = (Op)random.Next(Enum.GetValues<Op>().Length);
                var k = random.Next(2);
                var before = await NgTablesFingerprintAsync(c.S.Tenant);
                var (cross, status) = await RunAsync(op, c, patients, encounters, k, 1 - k, random);
                log.AppendLine(CultureInfo.InvariantCulture, $"{step}: {op} 患者{k} → {status}");
                Assert.True(status < 500, $"{op} が {status}");
                if (cross)
                {
                    Assert.True(status is >= 400 and < 500, $"取り違えの操作 {op} が {status}");
                    Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant)); // I5
                }

                await CheckInvariantsAsync(c, fingerprints);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{e}");
        }
    }

    private async Task<(bool Cross, int Status)> RunAsync(Op op, NgCtx c, string[] patients, string[] encounters, int k, int other, Random random)
    {
        T? Pick<T>(IReadOnlyList<T> list) where T : class => list.Count == 0 ? null : list[random.Next(list.Count)];
        var at = await EncounterAcceptedAtAsync(encounters[k]);
        HttpResponseMessage? response = null;
        var cross = false;
        switch (op)
        {
            case Op.NewRequest:
                await FinalizedNrAsync(c.S.Physician, patients[k], encounters[k], "架空の目的：追加");
                return (false, 200);
            case Op.Accept:
            {
                var target = Pick(await RequestsAsync(patients[k], "q.accepted IS NULL AND q.cancelled IS NULL"));
                if (target is null) return (false, 0);
                response = await AcceptNrAsync(c.Dietitian, target[0], patients[k], target[1]);
                break;
            }
            case Op.CancelRequest:
            {
                var target = Pick(await RequestsAsync(patients[k], "q.cancelled IS NULL"));
                if (target is null) return (false, 0);
                response = await CancelNrAsync(c.S.Physician, target[0], patients[k], encounters[k], target[1]);
                break;
            }
            case Op.CreateLinked:
            {
                var target = Pick(await RequestsAsync(patients[k], "true"));
                if (target is null) return (false, 0);
                response = await CreateNgAsync(c.Dietitian, encounters[k], patients[k], target[0]);
                break;
            }
            case Op.CreateUnlinked:
                response = await CreateNgAsync(c.Dietitian, encounters[k], patients[k], null);
                break;
            case Op.CreateCross:
            {
                var target = Pick(await RequestsAsync(patients[other], "true"));
                if (target is null) return (false, 0);
                cross = true;
                response = await CreateNgAsync(c.Dietitian, encounters[k], patients[k], target[0]);
                break;
            }
            case Op.Save:
            case Op.Finalize:
            case Op.Discard:
            {
                var draft = Pick(await OpenDraftsAsync(patients[k]));
                if (draft is null) return (false, 0);
                var (recordId, versionNumber, attempt, revision) = (draft[0], int.Parse(draft[1], CultureInfo.InvariantCulture), int.Parse(draft[2], CultureInfo.InvariantCulture), int.Parse(draft[3], CultureInfo.InvariantCulture));
                response = op switch
                {
                    Op.Save => await SaveNgAsync(c.Dietitian, recordId, NgSaveBody(patients[k], encounters[k], revision, at, random.Next(2) == 0 ? null : 30 + random.Next(30), "individual",
                        correctionReason: versionNumber > 1 ? "架空の理由：訂正" : null, versionNumber: versionNumber, attemptNumber: attempt)),
                    Op.Finalize => await FinalizeNgAsync(c.Dietitian, recordId, patients[k], encounters[k], revision, versionNumber: versionNumber, attemptNumber: attempt),
                    _ => await DiscardNgAsync(c.Dietitian, recordId, patients[k], encounters[k], versionNumber, attempt, revision),
                };
                break;
            }
            case Op.Correct:
            case Op.Void:
            case Op.Read:
            {
                var finalized = Pick(await LiveFinalizedAsync(patients[k]));
                if (finalized is null) return (false, 0);
                response = op switch
                {
                    Op.Correct => await StartNgCorrectionAsync(c.Dietitian, finalized[0], patients[k], finalized[2], finalized[1]),
                    Op.Void => await VoidNgAsync(c.Dietitian, finalized[0], patients[k], finalized[2], finalized[1]),
                    _ => await MarkReadAsync(c.S.Physician, finalized[0], patients[k], finalized[1]),
                };
                break;
            }
            case Op.AckVoid:
            {
                var voided = Pick(await VoidedAsync(patients[k]));
                if (voided is null) return (false, 0);
                response = await AckVoidAsync(c.S.Physician, voided, patients[k]);
                break;
            }
            case Op.CrossContext:
            {
                var finalized = Pick(await LiveFinalizedAsync(patients[k]));
                var draft = Pick(await OpenDraftsAsync(patients[k]));
                cross = true;
                var choice = random.Next(4);
                if (draft is not null && choice == 0)
                    response = await SaveNgAsync(c.Dietitian, draft[0], NgSaveBody(patients[other], encounters[other], int.Parse(draft[3], CultureInfo.InvariantCulture), at,
                        versionNumber: int.Parse(draft[1], CultureInfo.InvariantCulture), attemptNumber: int.Parse(draft[2], CultureInfo.InvariantCulture)));
                else if (draft is not null && choice == 1)
                    response = await FinalizeNgAsync(c.Dietitian, draft[0], patients[other], encounters[k], int.Parse(draft[3], CultureInfo.InvariantCulture),
                        versionNumber: int.Parse(draft[1], CultureInfo.InvariantCulture), attemptNumber: int.Parse(draft[2], CultureInfo.InvariantCulture));
                else if (finalized is not null && choice == 2)
                    response = await VoidNgAsync(c.Dietitian, finalized[0], patients[other], encounters[other], finalized[1]);
                else if (finalized is not null)
                    response = await MarkReadAsync(c.S.Physician, finalized[0], patients[other], finalized[1]);
                else
                    response = await CreateNgAsync(c.Dietitian, encounters[k], patients[other], null);
                break;
            }
        }

        return (cross, response is null ? 0 : (int)response.StatusCode);
    }

    // ---------- DB から対象を選ぶ ----------

    private async Task<List<string[]>> QueryAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string[]>();
        while (await reader.ReadAsync(Ct))
            rows.Add(Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "").ToArray());
        return rows;
    }

    /// <summary>患者の確定した依頼（依頼ID・今の版ID）。条件は q.accepted・q.cancelled（行の有無）で書く。</summary>
    private Task<List<string[]>> RequestsAsync(string patientId, string condition) => QueryAsync($"""
        SELECT q.id::text, q.version_id::text FROM (
          SELECT r.id,
                 (SELECT v.id FROM orders.nutrition_request_version v WHERE v.nutrition_request_id = r.id ORDER BY v.version_number DESC LIMIT 1) AS version_id,
                 (SELECT 1 FROM orders.nutrition_request_acceptance a WHERE a.nutrition_request_id = r.id) AS accepted,
                 (SELECT 1 FROM orders.nutrition_request_cancellation x WHERE x.nutrition_request_id = r.id) AS cancelled
          FROM orders.nutrition_request r WHERE r.patient_id = @p) q
        WHERE q.version_id IS NOT NULL AND {condition}
        ORDER BY q.id
        """, ("p", Guid.Parse(patientId)));

    private const string OpenDraftCondition = """
        d.finalized_version_id IS NULL
        AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard x WHERE x.record_id = d.record_id AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number)
        """;

    /// <summary>患者の栄養指導の記録の、確定も破棄もしていない下書き（記録ID・版の番号・試み・revision）。</summary>
    private Task<List<string[]>> OpenDraftsAsync(string patientId) => QueryAsync($"""
        SELECT d.record_id::text, d.version_number, d.attempt_number, d.revision
        FROM records.record_draft d JOIN records.clinical_record r ON r.id = d.record_id
        WHERE r.patient_id = @p AND r.record_type = 'nutrition_guidance' AND {OpenDraftCondition}
        ORDER BY d.record_id, d.version_number, d.attempt_number
        """, ("p", Guid.Parse(patientId)));

    /// <summary>患者の、取消していない確定した栄養指導の記録（記録ID・今の版ID・受付ID）。</summary>
    private Task<List<string[]>> LiveFinalizedAsync(string patientId) => QueryAsync("""
        SELECT r.id::text, (SELECT v.id::text FROM records.record_version v WHERE v.record_id = r.id ORDER BY v.version_number DESC LIMIT 1), r.encounter_id::text
        FROM records.clinical_record r
        WHERE r.patient_id = @p AND r.record_type = 'nutrition_guidance'
          AND EXISTS (SELECT 1 FROM records.record_version v WHERE v.record_id = r.id)
          AND NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.record_id = r.id)
        ORDER BY r.id
        """, ("p", Guid.Parse(patientId)));

    private async Task<List<string>> VoidedAsync(string patientId) =>
        (await QueryAsync("SELECT x.record_id::text FROM records.record_voiding x JOIN records.clinical_record r ON r.id = x.record_id WHERE r.patient_id = @p AND r.record_type = 'nutrition_guidance' ORDER BY 1",
            ("p", Guid.Parse(patientId)))).Select(r => r[0]).ToList();

    // ---------- 不変条件 ----------

    private async Task CheckInvariantsAsync(NgCtx c, Dictionary<string, string> fingerprints)
    {
        var t = c.S.Tenant.Id;
        // I1
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM records.clinical_record r JOIN orders.nutrition_request q ON q.tenant_id = r.tenant_id AND q.id = r.nutrition_request_id
            WHERE r.tenant_id = @t AND (q.patient_id <> r.patient_id OR q.author <> r.nutrition_requested_by)
            """, ("t", t)));
        // I2
        Assert.Equal(0, await CountAsync($"""
            SELECT count(*) FROM records.clinical_record r
            JOIN orders.nutrition_request_cancellation x ON x.tenant_id = r.tenant_id AND x.nutrition_request_id = r.nutrition_request_id
            WHERE r.tenant_id = @t
              AND NOT EXISTS (SELECT 1 FROM records.record_voiding v WHERE v.record_id = r.id)
              AND (EXISTS (SELECT 1 FROM records.record_version v WHERE v.record_id = r.id)
                   OR EXISTS (SELECT 1 FROM records.record_draft d WHERE d.record_id = r.id AND {OpenDraftCondition}))
            """, ("t", t)));
        // I3
        foreach (var row in await QueryAsync("SELECT id::text, row_to_json(v)::text FROM records.record_version v WHERE tenant_id = @t", ("t", t)))
        {
            if (fingerprints.TryGetValue(row[0], out var known)) Assert.True(known == row[1], $"確定した版 {row[0]} が変わった");
            else fingerprints[row[0]] = row[1];
        }

        // I4：DB から決めた状態と、依頼した医師の未読の一覧
        var expected = (await QueryAsync("""
            SELECT r.id::text,
              CASE
                WHEN EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.record_id = r.id) THEN
                  CASE WHEN EXISTS (SELECT 1 FROM records.nutrition_record_read d WHERE d.record_id = r.id AND d.read_by = r.nutrition_requested_by)
                        AND NOT EXISTS (SELECT 1 FROM records.nutrition_record_void_ack a WHERE a.record_id = r.id AND a.acked_by = r.nutrition_requested_by)
                       THEN 'voided_unacknowledged' ELSE 'voided' END
                WHEN EXISTS (SELECT 1 FROM records.nutrition_record_read d WHERE d.record_id = r.id AND d.read_by = r.nutrition_requested_by
                             AND d.version_number = (SELECT max(v.version_number) FROM records.record_version v WHERE v.record_id = r.id)) THEN 'read'
                WHEN EXISTS (SELECT 1 FROM records.nutrition_record_read d WHERE d.record_id = r.id AND d.read_by = r.nutrition_requested_by) THEN 'unread_corrected'
                ELSE 'unread'
              END
            FROM records.clinical_record r
            WHERE r.tenant_id = @t AND r.record_type = 'nutrition_guidance' AND r.nutrition_requested_by IS NOT NULL
              AND EXISTS (SELECT 1 FROM records.record_version v WHERE v.record_id = r.id)
            """, ("t", t)))
            .Where(r => r[1] is "unread" or "unread_corrected" or "voided_unacknowledged")
            .Select(r => $"{r[0]}={r[1]}").Order().ToArray();
        var actual = (await UnreadItemsAsync(c.S.Physician)).Select(r => $"{(string)r!["recordId"]!}={(string)r["state"]!}").Order().ToArray();
        Assert.Equal(expected, actual);
    }
}
