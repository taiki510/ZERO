using System.Net;
using System.Text;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査の指示の主な防御（患者・受付の照合、確定した版を書き換えない、取消の二重・取り違え、記録の確定との関係）が、操作の順番を乱数（種を固定）で入れ替えても成り立つことの試験
/// （docs/process/design-and-verification.md の 3.5、設計メモ 11.1 の「順番を変える試験」）。#532、リスクA。実装より先に qa が書いた。実装前なので Status=Pending。
/// 同じ読みの患者 P1・P1'（Person(1)・Person(2)）の受付を2つ開き、作成・保存・確定・破棄・取消・記録の確定と、相手の受付・患者・版を名指しした操作を、固定の種で並べて流す。
/// 毎回の操作の後に確かめる不変条件：
///  I1 どの指示も、指示の受付の患者と同じ患者を持つ（指示・中身・下書き・版・取消のどれも別の患者を指さない）。
///  I2 相手を名指しした操作（取り違えの操作）は 4xx で、どの表の行も増えず、どの下書きの revision も変わらない。
///  I3 一度確定した版の中身（日・外注か院内か・検査の行の指紋）は変わらない。
///  I4 受付が examination_finished・awaiting_billing のとき、その受付に確定も破棄もしていない検査の指示の下書きはない（3.3 の不変条件）。
///  I5 取消の行は指示ごとに1つまでで、取り消した指示は受付の読みの finalized に出ない。
/// 「記録の確定 → 作成」の並びは、種によらず列の途中に必ず差し込む。落ちたら種と操作の列を出す。
/// </summary>
public sealed class Issue532LabOrderOrderIndependenceTests : Issue532LabTestBase
{
    private enum Op
    {
        CreateOwn, CreateCross, SaveOwn, SaveCross, FinalizeOwn, FinalizeCross, DiscardOwn, DiscardCross, CancelOwn, CancelCross, FinalizeRecord,
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-410-3")]
    [Trait("Req", "REQ-410-6")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-103")]
    [InlineData(532)]
    [InlineData(5321)]
    [InlineData(53211)]
    public async Task ORDER_lab_orders_never_cross_patients_finalized_versions_never_change_and_finished_encounters_have_no_open_drafts_in_any_order(int seed)
    {
        var c = await TwoLabPatientsAsync();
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
        const int ForcedAt = 20;
        const int Steps = 45;
        try
        {
            for (var step = 0; step < Steps; step++)
            {
                if (step == ForcedAt)
                {
                    await ForcedRecordThenCreateAsync(c, patients, encounters, records, log);
                    await CheckInvariantsAsync(c, fingerprints);
                    continue;
                }

                var op = (Op)random.Next(Enum.GetValues<Op>().Length);
                var k = random.Next(2);
                var before = await SnapshotAsync(c);
                var cross = await RunAsync(op, c, patients, encounters, records, k, 1 - k, random, log);
                if (cross) Assert.Equal(before, await SnapshotAsync(c)); // I2
                await CheckInvariantsAsync(c, fingerprints);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{e}");
        }
    }

    private async Task<bool> RunAsync(Op op, LabCtx c, string[] patients, string[] encounters, (string RecordId, int Revision)[] records, int k, int other, Random random, StringBuilder log)
    {
        var drafts = await OpenDraftsAsync(encounters[k]);
        var versions = await CurrentVersionsOfPatientAsync(patients[k]);
        string? Pick(IReadOnlyList<string> list) => list.Count == 0 ? null : list[random.Next(list.Count)];
        var codes = new[] { Hba1c, Fpg, Urine };
        var timing = new[] { "same_day", "next_visit" }[random.Next(2)];
        var destination = new[] { "outside", "inside" }[random.Next(2)];
        var code = codes[random.Next(codes.Length)];

        HttpResponseMessage? response = null;
        var cross = false;
        string? target = null;
        switch (op)
        {
            case Op.CreateOwn:
                response = await CreateLabAsync(c.S.Physician, encounters[k], patients[k]);
                break;
            case Op.CreateCross:
                cross = true;
                response = await CreateLabAsync(c.S.Physician, encounters[k], patients[other]);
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
                    Op.SaveOwn or Op.SaveCross => await SaveLabAsync(c.S.Physician, target, LabSaveBody(bodyPatient, bodyEncounter, revision, timing, destination, null, LabItem(c.M, 1, code))),
                    Op.FinalizeOwn or Op.FinalizeCross => await FinalizeLabAsync(c.S.Physician, target, bodyPatient, bodyEncounter, revision),
                    _ => await DiscardLabAsync(c.S.Physician, target, bodyPatient, bodyEncounter, revision),
                };
                break;
            case Op.CancelOwn:
            case Op.CancelCross:
                target = Pick(versions);
                if (target is null) break;
                var orderId = await OrderOfVersionAsync(target);
                cross = op == Op.CancelCross;
                var cancelVariant = random.Next(3);
                var cancelPatient = cross && cancelVariant != 1 ? patients[other] : patients[k];
                var cancelEncounter = cross && cancelVariant != 0 ? encounters[other] : encounters[k];
                response = await CancelLabAsync(c.S.Physician, orderId, cancelPatient, cancelEncounter, target);
                break;
            case Op.FinalizeRecord:
                if (records[k].RecordId.Length > 0)
                {
                    response = await FinalizeAsync(c.S.Physician, records[k].RecordId, patients[k], encounters[k], records[k].Revision);
                    if (response.StatusCode == HttpStatusCode.OK) records[k] = ("", 0);
                }

                break;
        }

        log.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"{op} k={k} 対象={target ?? "-"} {timing}/{destination}/{code} → {(response is null ? "（対象なし）" : ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        if (response is null) return false;
        if (cross) Assert.InRange((int)response.StatusCode, 400, 499);
        else Assert.True((int)response.StatusCode < 500, $"{op} が {(int)response.StatusCode}");
        return cross;
    }

    private async Task ForcedRecordThenCreateAsync(LabCtx c, string[] patients, string[] encounters, (string RecordId, int Revision)[] records, StringBuilder log)
    {
        log.AppendLine("（差し込み）E1 の下書きを片付けて記録を確定し、作成を送る");
        foreach (var draft in await OpenDraftsAsync(encounters[0]))
        {
            Assert.Equal(HttpStatusCode.OK, (await DiscardLabAsync(c.S.Physician, draft, patients[0], encounters[0], await RevisionOfAsync(draft))).StatusCode);
        }

        if (records[0].RecordId.Length > 0)
        {
            Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(c.S.Physician, records[0].RecordId, patients[0], encounters[0], records[0].Revision)).StatusCode);
            records[0] = ("", 0);
        }

        Assert.Equal("examination_finished", await StatusOfAsync(c.S.Clerk, encounters[0]));
        var before = await SnapshotAsync(c);
        var create = await CreateLabAsync(c.S.Physician, encounters[0], patients[0]);
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Equal(ProblemOf("encounter-examination-finished"), await ProblemTypeAsync(create));
        Assert.Equal(before, await SnapshotAsync(c));
    }

    private async Task<int> RevisionOfAsync(string labOrderId) =>
        Convert.ToInt32(await ScalarAdminAsync("SELECT revision FROM orders.lab_order_draft WHERE lab_order_id = @r ORDER BY version_number DESC LIMIT 1", ("r", Guid.Parse(labOrderId))), System.Globalization.CultureInfo.InvariantCulture);

    private async Task<string> OrderOfVersionAsync(string versionId) =>
        ((Guid)(await ScalarAdminAsync("SELECT lab_order_id FROM orders.lab_order_version WHERE id = @v", ("v", Guid.Parse(versionId))))!).ToString();

    private Task<IReadOnlyList<string>> OpenDraftsAsync(string encounterId) =>
        ListAdminAsync("""
            SELECT d.lab_order_id::text FROM orders.lab_order_draft d JOIN orders.lab_order o ON o.tenant_id = d.tenant_id AND o.id = d.lab_order_id
            WHERE o.encounter_id = @x AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL ORDER BY d.lab_order_id
            """, Guid.Parse(encounterId));

    private Task<IReadOnlyList<string>> CurrentVersionsOfPatientAsync(string patientId) =>
        ListAdminAsync("""
            SELECT v.id::text FROM orders.lab_order_version v
            WHERE v.patient_id = @x AND NOT EXISTS (SELECT 1 FROM orders.lab_order_cancellation x WHERE x.lab_order_id = v.lab_order_id) ORDER BY v.id
            """, Guid.Parse(patientId));

    private async Task<IReadOnlyList<string>> ListAdminAsync(string sql, Guid value)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("x", value);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var list = new List<string>();
        while (await reader.ReadAsync(Ct)) list.Add(reader.GetString(0));
        return list;
    }

    private async Task<string> SnapshotAsync(LabCtx c) =>
        (string?)await ScalarAdminAsync("""
            SELECT (SELECT count(*) FROM orders.lab_order WHERE tenant_id = @t) || '/' ||
                   (SELECT count(*) FROM orders.lab_order_content WHERE tenant_id = @t) || '/' ||
                   (SELECT count(*) FROM orders.lab_order_item WHERE tenant_id = @t) || '/' ||
                   (SELECT count(*) FROM orders.lab_order_version WHERE tenant_id = @t) || '/' ||
                   (SELECT count(*) FROM orders.lab_order_cancellation WHERE tenant_id = @t) || '/' ||
                   coalesce((SELECT string_agg(lab_order_id || ':' || revision || ':' || coalesce(finalized_version_id::text, '-') || ':' || (discarded_at IS NOT NULL), ',' ORDER BY lab_order_id)
                             FROM orders.lab_order_draft WHERE tenant_id = @t), '')
            """, ("t", c.S.Tenant.Id)) ?? "";

    private async Task CheckInvariantsAsync(LabCtx c, Dictionary<string, string> fingerprints)
    {
        var t = ("t", (object)c.S.Tenant.Id);
        // I1
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.lab_order o JOIN reception.encounter e ON e.tenant_id = o.tenant_id AND e.id = o.encounter_id
            WHERE o.tenant_id = @t AND o.patient_id <> e.patient_id
            """, t));
        Assert.Equal(0, await CountAsync("""
            SELECT (SELECT count(*) FROM orders.lab_order_content x JOIN orders.lab_order o ON o.id = x.lab_order_id WHERE x.tenant_id = @t AND x.patient_id <> o.patient_id)
                 + (SELECT count(*) FROM orders.lab_order_draft x JOIN orders.lab_order o ON o.id = x.lab_order_id WHERE x.tenant_id = @t AND x.patient_id <> o.patient_id)
                 + (SELECT count(*) FROM orders.lab_order_version x JOIN orders.lab_order o ON o.id = x.lab_order_id WHERE x.tenant_id = @t AND x.patient_id <> o.patient_id)
                 + (SELECT count(*) FROM orders.lab_order_cancellation x JOIN orders.lab_order o ON o.id = x.lab_order_id WHERE x.tenant_id = @t AND x.patient_id <> o.patient_id)
                 + (SELECT count(*) FROM orders.lab_order_draft d JOIN orders.lab_order_content x ON x.id = d.content_id WHERE d.tenant_id = @t AND x.lab_order_id <> d.lab_order_id)
                 + (SELECT count(*) FROM orders.lab_order_version v JOIN orders.lab_order_content x ON x.id = v.content_id WHERE v.tenant_id = @t AND x.lab_order_id <> v.lab_order_id)
            """, t));

        // I3
        foreach (var id in await ListAdminAsync("SELECT id::text FROM orders.lab_order_version WHERE tenant_id = @x", c.S.Tenant.Id))
        {
            var now = await LabVersionFingerprintAsync(id);
            if (fingerprints.TryGetValue(id, out var seen)) Assert.Equal(seen, now);
            else fingerprints[id] = now;
        }

        // I4
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.lab_order_draft d
            JOIN orders.lab_order o ON o.tenant_id = d.tenant_id AND o.id = d.lab_order_id
            JOIN reception.encounter_state st ON st.tenant_id = o.tenant_id AND st.encounter_id = o.encounter_id
            WHERE d.tenant_id = @t AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL AND st.status IN ('examination_finished', 'awaiting_billing')
            """, t));

        // I5
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM (SELECT lab_order_id FROM orders.lab_order_cancellation WHERE tenant_id = @t GROUP BY lab_order_id HAVING count(*) > 1) x", t));
        foreach (var encounterId in new[] { c.E1, c.E2 })
        {
            var finalized = (await ListLabOkAsync(c.S.Physician, encounterId))["finalized"]!.AsArray().Select(f => (string)f!["labOrderId"]!).ToArray();
            foreach (var id in finalized)
            {
                Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.lab_order_cancellation WHERE lab_order_id = @o", ("o", Guid.Parse(id))));
            }
        }
    }
}
