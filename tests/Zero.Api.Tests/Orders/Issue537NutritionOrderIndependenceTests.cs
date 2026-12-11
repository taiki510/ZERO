using System.Net;
using System.Text;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の依頼の主な防御（患者・受付の照合、確定した版を書き換えない、取消・受け付けの二重と取り違え、記録の確定との関係）が、
/// 操作の順番を乱数（種を固定）で入れ替えても成り立つことの試験（docs/process/design-and-verification.md の 3.5、設計メモ 11.1 の「順番を変える試験」）。#537、リスクA。実装より先に qa が書いた。
/// P1・P2 の受付を2つ開き、作成・保存・確定・破棄・取消・受け付け・記録の確定と、相手の受付・患者・版を名指しした操作を、固定の種で並べて流す。
/// 毎回の操作の後に確かめる不変条件：
///  I1 どの依頼・下書き・版・取消・受け付けも、依頼の患者と同じ患者を持つ。
///  I2 相手を名指しした操作（取り違えの操作）は 4xx で、どの表の行も増えず、どの下書きの revision も変わらない。
///  I3 一度確定した版の中身は変わらない。
///  I4 受付が examination_finished・awaiting_billing のとき、その受付に確定も破棄もしていない依頼の下書きはない。
///  I5 取消の行・受け付けの行は依頼ごとに1つまで。受け付けた版は、その依頼の確定した版で、同じ患者のもの。
///  I6 管理栄養士の一覧に、取消していない確定済みの未受け付けの依頼はすべて出る（一覧から依頼が消えて見えなくならない）。
/// 「記録の確定 → 作成」の並びは、種によらず列の途中に必ず差し込む。落ちたら種と操作の列を出す。
/// </summary>
public sealed class Issue537NutritionOrderIndependenceTests : Issue537NutritionTestBase
{
    private enum Op
    {
        CreateOwn, CreateCross, SaveOwn, SaveCross, FinalizeOwn, FinalizeCross, DiscardOwn, DiscardCross, CancelOwn, CancelCross, AcceptOwn, AcceptCross, FinalizeRecord,
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Req", "REQ-412-2")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-103")]
    [InlineData(537)]
    [InlineData(5371)]
    [InlineData(53711)]
    public async Task ORDER_nutrition_requests_never_cross_patients_finalized_versions_never_change_and_finished_encounters_have_no_open_drafts_in_any_order(int seed)
    {
        var c = await TwoNutritionPatientsAsync();
        var dietitian = (await StaffOfAsync(c.S.Tenant, Role.Dietitian, 80)).Browser;
        var patients = new[] { c.P1, c.P2 };
        var encounters = new[] { c.E1, c.E2 };
        var records = new (string RecordId, int Revision)[2];
        for (var k = 0; k < 2; k++)
        {
            var (recordId, revision) = await CreateDraftOkAsync(c.S.Physician, encounters[k], patients[k]);
            records[k] = (recordId, await SaveOkAsync(c.S.Physician, recordId, patients[k], encounters[k], revision, "架空の訴え", "", "", ""));
        }

        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"種 {seed}");
        var fingerprints = new Dictionary<string, string>();
        const int ForcedAt = 24;
        const int Steps = 50;
        try
        {
            for (var step = 0; step < Steps; step++)
            {
                if (step == ForcedAt)
                {
                    await ForcedRecordThenCreateAsync(c, patients, encounters, records, log);
                    await CheckInvariantsAsync(c, dietitian, fingerprints);
                    continue;
                }

                var op = (Op)random.Next(Enum.GetValues<Op>().Length);
                var k = random.Next(2);
                var before = await SnapshotAsync(c);
                var cross = await RunAsync(op, c, dietitian, patients, encounters, records, k, 1 - k, random, log);
                if (cross) Assert.Equal(before, await SnapshotAsync(c)); // I2
                await CheckInvariantsAsync(c, dietitian, fingerprints);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{e}");
        }
    }

    private async Task<bool> RunAsync(Op op, NrCtx c, Browser dietitian, string[] patients, string[] encounters, (string RecordId, int Revision)[] records, int k, int other, Random random, StringBuilder log)
    {
        var drafts = await OpenDraftsAsync(encounters[k]);
        var versions = await CurrentVersionsOfPatientAsync(patients[k]);
        string? Pick(IReadOnlyList<string> list) => list.Count == 0 ? null : list[random.Next(list.Count)];
        var purpose = new[] { "目的A", "目的B", "" }[random.Next(3)];

        HttpResponseMessage? response = null;
        var cross = false;
        string? target = null;
        switch (op)
        {
            case Op.CreateOwn:
                response = await CreateNrAsync(c.S.Physician, encounters[k], patients[k]);
                break;
            case Op.CreateCross:
                cross = true;
                response = await CreateNrAsync(c.S.Physician, encounters[k], patients[other]);
                break;
            case Op.SaveOwn:
            case Op.SaveCross:
            case Op.FinalizeOwn:
            case Op.FinalizeCross:
            case Op.DiscardOwn:
            case Op.DiscardCross:
                target = Pick(drafts);
                if (target is null) break;
                var revision = await RevisionOfAsync(target);
                var isCross = op is Op.SaveCross or Op.FinalizeCross or Op.DiscardCross;
                cross = isCross;
                var variant = random.Next(3); // 相手の患者・相手の受付・その両方
                var bodyPatient = isCross && variant != 1 ? patients[other] : patients[k];
                var bodyEncounter = isCross && variant != 0 ? encounters[other] : encounters[k];
                response = op switch
                {
                    Op.SaveOwn or Op.SaveCross => await SaveNrAsync(c.S.Physician, target, NrSaveBody(bodyPatient, bodyEncounter, revision, purpose, "指導", "注意")),
                    Op.FinalizeOwn or Op.FinalizeCross => await FinalizeNrAsync(c.S.Physician, target, bodyPatient, bodyEncounter, revision),
                    _ => await DiscardNrAsync(c.S.Physician, target, bodyPatient, bodyEncounter, revision),
                };
                break;
            case Op.CancelOwn:
            case Op.CancelCross:
                target = Pick(versions);
                if (target is null) break;
                var requestId = await RequestOfVersionAsync(target);
                cross = op == Op.CancelCross;
                var cancelVariant = random.Next(3);
                var cancelPatient = cross && cancelVariant != 1 ? patients[other] : patients[k];
                var cancelEncounter = cross && cancelVariant != 0 ? encounters[other] : encounters[k];
                response = await CancelNrAsync(c.S.Physician, requestId, cancelPatient, cancelEncounter, target);
                break;
            case Op.AcceptOwn:
            case Op.AcceptCross:
                target = Pick(versions);
                if (target is null) break;
                var acceptRequest = await RequestOfVersionAsync(target);
                cross = op == Op.AcceptCross;
                // 取り違え：別の患者を名指しする、または別の患者の依頼の版を名指しする
                var otherVersion = Pick(await CurrentVersionsOfPatientAsync(patients[other]));
                response = cross && random.Next(2) == 0 && otherVersion is not null
                    ? await AcceptNrAsync(dietitian, acceptRequest, patients[k], otherVersion)
                    : await AcceptNrAsync(dietitian, acceptRequest, cross ? patients[other] : patients[k], target);
                break;
            case Op.FinalizeRecord:
                if (records[k].RecordId.Length > 0)
                {
                    response = await FinalizeAsync(c.S.Physician, records[k].RecordId, patients[k], encounters[k], records[k].Revision);
                    if (response.StatusCode == HttpStatusCode.OK) records[k] = ("", 0);
                }

                break;
        }

        log.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"{op} k={k} 対象={target ?? "-"} 目的={purpose} → {(response is null ? "（対象なし）" : ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        if (response is null) return false;
        if (cross) Assert.InRange((int)response.StatusCode, 400, 499);
        else Assert.True((int)response.StatusCode < 500, $"{op} が {(int)response.StatusCode}");
        return cross;
    }

    private async Task ForcedRecordThenCreateAsync(NrCtx c, string[] patients, string[] encounters, (string RecordId, int Revision)[] records, StringBuilder log)
    {
        log.AppendLine("（差し込み）E1 の下書きを片付けて記録を確定し、作成を送る");
        foreach (var draft in await OpenDraftsAsync(encounters[0]))
        {
            Assert.Equal(HttpStatusCode.OK, (await DiscardNrAsync(c.S.Physician, draft, patients[0], encounters[0], await RevisionOfAsync(draft))).StatusCode);
        }

        if (records[0].RecordId.Length > 0)
        {
            Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(c.S.Physician, records[0].RecordId, patients[0], encounters[0], records[0].Revision)).StatusCode);
            records[0] = ("", 0);
        }

        Assert.Equal("examination_finished", await StatusOfAsync(c.S.Clerk, encounters[0]));
        var before = await SnapshotAsync(c);
        var create = await CreateNrAsync(c.S.Physician, encounters[0], patients[0]);
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Equal(ProblemOf("encounter-examination-finished"), await ProblemTypeAsync(create));
        Assert.Equal(before, await SnapshotAsync(c));
    }

    private async Task<int> RevisionOfAsync(string requestId) =>
        Convert.ToInt32(await ScalarAdminAsync("SELECT revision FROM orders.nutrition_request_draft WHERE nutrition_request_id = @r ORDER BY version_number DESC LIMIT 1", ("r", Guid.Parse(requestId))), System.Globalization.CultureInfo.InvariantCulture);

    private async Task<string> RequestOfVersionAsync(string versionId) =>
        ((Guid)(await ScalarAdminAsync("SELECT nutrition_request_id FROM orders.nutrition_request_version WHERE id = @v", ("v", Guid.Parse(versionId))))!).ToString();

    private Task<IReadOnlyList<string>> OpenDraftsAsync(string encounterId) =>
        ListAdminAsync("""
            SELECT d.nutrition_request_id::text FROM orders.nutrition_request_draft d JOIN orders.nutrition_request o ON o.tenant_id = d.tenant_id AND o.id = d.nutrition_request_id
            WHERE o.encounter_id = @x AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL ORDER BY d.nutrition_request_id
            """, Guid.Parse(encounterId));

    /// <summary>取消していない確定版（受け付け済みも含む）。取消・受け付けの対象に選ぶ。</summary>
    private Task<IReadOnlyList<string>> CurrentVersionsOfPatientAsync(string patientId) =>
        ListAdminAsync("""
            SELECT v.id::text FROM orders.nutrition_request_version v
            WHERE v.patient_id = @x AND NOT EXISTS (SELECT 1 FROM orders.nutrition_request_cancellation x WHERE x.nutrition_request_id = v.nutrition_request_id) ORDER BY v.id
            """, Guid.Parse(patientId));

    private async Task<IReadOnlyList<string>> ListAdminAsync(string sql, Guid value)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("x", value);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var list = new List<string>();
        while (await reader.ReadAsync(Ct)) list.Add(reader.GetString(0));
        return list;
    }

    private async Task<string> SnapshotAsync(NrCtx c) =>
        (string?)await ScalarAdminAsync("""
            SELECT (SELECT count(*) FROM orders.nutrition_request WHERE tenant_id = @t) || '/' ||
                   (SELECT count(*) FROM orders.nutrition_request_version WHERE tenant_id = @t) || '/' ||
                   (SELECT count(*) FROM orders.nutrition_request_cancellation WHERE tenant_id = @t) || '/' ||
                   (SELECT count(*) FROM orders.nutrition_request_acceptance WHERE tenant_id = @t) || '/' ||
                   coalesce((SELECT string_agg(nutrition_request_id || ':' || revision || ':' || coalesce(finalized_version_id::text, '-') || ':' || (discarded_at IS NOT NULL) || ':' || purpose, ',' ORDER BY nutrition_request_id)
                             FROM orders.nutrition_request_draft WHERE tenant_id = @t), '')
            """, ("t", c.S.Tenant.Id)) ?? "";

    private async Task CheckInvariantsAsync(NrCtx c, Browser dietitian, Dictionary<string, string> fingerprints)
    {
        var t = ("t", (object)c.S.Tenant.Id);
        // I1
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.nutrition_request o JOIN reception.encounter e ON e.tenant_id = o.tenant_id AND e.id = o.encounter_id
            WHERE o.tenant_id = @t AND o.patient_id <> e.patient_id
            """, t));
        Assert.Equal(0, await CountAsync("""
            SELECT (SELECT count(*) FROM orders.nutrition_request_draft x JOIN orders.nutrition_request o ON o.id = x.nutrition_request_id WHERE x.tenant_id = @t AND x.patient_id <> o.patient_id)
                 + (SELECT count(*) FROM orders.nutrition_request_version x JOIN orders.nutrition_request o ON o.id = x.nutrition_request_id WHERE x.tenant_id = @t AND x.patient_id <> o.patient_id)
                 + (SELECT count(*) FROM orders.nutrition_request_cancellation x JOIN orders.nutrition_request o ON o.id = x.nutrition_request_id WHERE x.tenant_id = @t AND x.patient_id <> o.patient_id)
                 + (SELECT count(*) FROM orders.nutrition_request_acceptance x JOIN orders.nutrition_request o ON o.id = x.nutrition_request_id WHERE x.tenant_id = @t AND x.patient_id <> o.patient_id)
            """, t));

        // I3
        foreach (var id in await ListAdminAsync("SELECT id::text FROM orders.nutrition_request_version WHERE tenant_id = @x", c.S.Tenant.Id))
        {
            var now = await NrVersionFingerprintAsync(id);
            if (fingerprints.TryGetValue(id, out var seen)) Assert.Equal(seen, now);
            else fingerprints[id] = now;
        }

        // I4
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.nutrition_request_draft d
            JOIN orders.nutrition_request o ON o.tenant_id = d.tenant_id AND o.id = d.nutrition_request_id
            JOIN reception.encounter_state st ON st.tenant_id = o.tenant_id AND st.encounter_id = o.encounter_id
            WHERE d.tenant_id = @t AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL AND st.status IN ('examination_finished', 'awaiting_billing')
            """, t));

        // I5
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM (SELECT nutrition_request_id FROM orders.nutrition_request_cancellation WHERE tenant_id = @t GROUP BY nutrition_request_id HAVING count(*) > 1) x", t));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM (SELECT nutrition_request_id FROM orders.nutrition_request_acceptance WHERE tenant_id = @t GROUP BY nutrition_request_id HAVING count(*) > 1) x", t));
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.nutrition_request_acceptance a
            LEFT JOIN orders.nutrition_request_version v ON v.tenant_id = a.tenant_id AND v.id = a.accepted_version_id
            WHERE a.tenant_id = @t AND (v.id IS NULL OR v.nutrition_request_id <> a.nutrition_request_id OR v.patient_id <> a.patient_id)
            """, t));

        // I6：取消していない確定済みの未受け付けの依頼は、一覧に必ず出る。取消した未受け付けの依頼は出ない
        var worklist = await WorklistOkAsync(dietitian);
        foreach (var id in await ListAdminAsync("""
            SELECT r.id::text FROM orders.nutrition_request r
            WHERE r.tenant_id = @x AND EXISTS (SELECT 1 FROM orders.nutrition_request_version v WHERE v.nutrition_request_id = r.id)
              AND NOT EXISTS (SELECT 1 FROM orders.nutrition_request_cancellation x WHERE x.nutrition_request_id = r.id)
              AND NOT EXISTS (SELECT 1 FROM orders.nutrition_request_acceptance a WHERE a.nutrition_request_id = r.id)
            """, c.S.Tenant.Id))
        {
            Assert.NotNull(RequestRow(worklist, id));
        }

        foreach (var id in await ListAdminAsync("""
            SELECT r.id::text FROM orders.nutrition_request r
            WHERE r.tenant_id = @x AND EXISTS (SELECT 1 FROM orders.nutrition_request_cancellation x WHERE x.nutrition_request_id = r.id)
              AND NOT EXISTS (SELECT 1 FROM orders.nutrition_request_acceptance a WHERE a.nutrition_request_id = r.id)
            """, c.S.Tenant.Id))
        {
            Assert.Null(RequestRow(worklist, id));
        }
    }
}
