using System.Net;
using System.Text;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の主な防御（患者・受付の照合、写す元の照合、確定した版を書き換えない、記録の確定との関係）が、操作の順番を乱数（種を固定）で入れ替えても成り立つことの試験
/// （docs/process/design-and-verification.md の 3.5、docs/specs/prescriptions.md 11.1 の「順番を変えても成り立つか」）。#421、リスクA。実装より先に qa が書いた。実装前なので Status=Pending。
/// 同じ読みの患者 P1・P1'（Person(1)・Person(2)）の受付を2つ開き、作成・写す・保存・確定・破棄・記録の確定と、相手の受付・患者・版を名指しした操作を、固定の種で並べて流す。
/// 毎回の操作の後に確かめる不変条件：
///  I1 どの処方も、処方の受付の患者と同じ患者を持つ（処方・中身・下書き・版・写した元のどれも、別の患者を指さない）。
///  I2 相手を名指しした操作（取り違えの操作）は 4xx で、どの表の行も増えず、どの下書きの revision も変わらない。
///  I3 一度確定した版の中身（行の指紋）は変わらない。
///  I4 受付が examination_finished・awaiting_billing のとき、その受付に確定も破棄もしていない処方の下書きはない（3.3 の不変条件）。
/// 「記録の確定 → 作成（写すときも）」の並びは、種によらず列の途中に必ず差し込む（11.1）。落ちたら種と操作の列を出す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue421PrescriptionOrderIndependenceTests : OrdersTestBase
{
    private enum Op
    {
        CreateOwn, CreateCross, CopyOwn, CopyCross, CopyIntoOtherEncounterFromOwnVersion,
        SaveOwn, SaveCross, FinalizeOwn, FinalizeCross, DiscardOwn, DiscardCross, FinalizeRecord,
    }

    [Theory]
    [Trait("Req", "REQ-402")]
    [Trait("Req", "REQ-403-4")]
    [Trait("Req", "REQ-404-2")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-103")]
    [InlineData(421)]
    [InlineData(4211)]
    [InlineData(42111)]
    public async Task ORDER_prescriptions_never_cross_patients_finalized_versions_never_change_and_finished_encounters_have_no_open_drafts_in_any_order(int seed)
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var patients = new[] { p1, p2 };
        var encounters = new[] { e1, e2 };
        var records = new (string RecordId, int Revision)[2];
        for (var k = 0; k < 2; k++)
        {
            var (recordId, revision) = await CreateDraftOkAsync(s.Physician, encounters[k], patients[k]);
            records[k] = (recordId, await SaveOkAsync(s.Physician, recordId, patients[k], encounters[k], revision, "架空の訴え", "", "", ""));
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
                    await ForcedRecordThenCreateAsync(s, m, patients, encounters, records, log);
                    await CheckInvariantsAsync(s, fingerprints);
                    continue;
                }

                var op = (Op)random.Next(Enum.GetValues<Op>().Length);
                var k = random.Next(2);
                var other = 1 - k;
                var before = await SnapshotAsync(s);
                var cross = await RunAsync(op, s, m, patients, encounters, records, k, other, random, log);
                if (cross)
                {
                    Assert.Equal(before, await SnapshotAsync(s)); // I2
                }

                await CheckInvariantsAsync(s, fingerprints);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{e}");
        }
    }

    /// <summary>1つの操作を流す。相手を名指しした操作なら true を返す（このとき応答は 4xx であることもここで確かめる）。</summary>
    private async Task<bool> RunAsync(Op op, Setup s, MasterIds m, string[] patients, string[] encounters, (string RecordId, int Revision)[] records, int k, int other, Random random, StringBuilder log)
    {
        var drafts = await OpenDraftsAsync(encounters[k]);
        var versions = await CurrentVersionsOfPatientAsync(patients[k]);
        var otherVersions = await CurrentVersionsOfPatientAsync(patients[other]);
        string? Pick(IReadOnlyList<string> list) => list.Count == 0 ? null : list[random.Next(list.Count)];
        var amount = random.Next(1, 40).ToString(System.Globalization.CultureInfo.InvariantCulture) + (random.Next(2) == 0 ? "" : ".5");

        HttpResponseMessage? response = null;
        var cross = false;
        string? target = null;
        switch (op)
        {
            case Op.CreateOwn:
                response = await CreateRxAsync(s.Physician, encounters[k], patients[k]);
                break;
            case Op.CreateCross:
                cross = true;
                response = await CreateRxAsync(s.Physician, encounters[k], patients[other]);
                break;
            case Op.CopyOwn:
                target = Pick(versions);
                if (target is not null) response = await CreateRxAsync(s.Physician, encounters[k], patients[k], copyFromVersionId: target);
                break;
            case Op.CopyCross:
                target = Pick(otherVersions);
                cross = target is not null;
                if (target is not null) response = await CreateRxAsync(s.Physician, encounters[k], patients[k], copyFromVersionId: target);
                break;
            case Op.CopyIntoOtherEncounterFromOwnVersion:
                // 自分の版を、相手の受付（URL）に、相手の患者の本文で写す（写す向きの取り違え）
                target = Pick(versions);
                cross = target is not null;
                if (target is not null) response = await CreateRxAsync(s.Physician, encounters[other], patients[other], copyFromVersionId: target);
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
                // 取り違えの本文は、相手の患者・相手の受付・その両方のどれか
                var variant = random.Next(3);
                var bodyPatient = isCross && variant != 1 ? patients[other] : patients[k];
                var bodyEncounter = isCross && variant != 0 ? encounters[other] : encounters[k];
                response = op switch
                {
                    Op.SaveOwn or Op.SaveCross => await SaveRxAsync(s.Physician, target, RxSaveBody(bodyPatient, bodyEncounter, revision, StandardLine(m, 1, amount))),
                    Op.FinalizeOwn or Op.FinalizeCross => await FinalizeRxAsync(s.Physician, target, bodyPatient, bodyEncounter, revision),
                    _ => await DiscardRxAsync(s.Physician, target, bodyPatient, bodyEncounter, revision),
                };
                break;
            case Op.FinalizeRecord:
                if (records[k].RecordId.Length > 0)
                {
                    response = await FinalizeAsync(s.Physician, records[k].RecordId, patients[k], encounters[k], records[k].Revision);
                    if (response.StatusCode == HttpStatusCode.OK) records[k] = ("", 0);
                }

                break;
        }

        log.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"{op} k={k} 対象={target ?? "-"} 量={amount} → {(response is null ? "（対象なし）" : ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        if (response is null) return false;
        if (cross)
        {
            Assert.InRange((int)response.StatusCode, 400, 499);
        }
        else
        {
            Assert.True((int)response.StatusCode < 500, $"{op} が {(int)response.StatusCode}");
        }

        return cross;
    }

    /// <summary>種によらず差し込む並び：E1 の下書きを確定か破棄で片付け、記録を確定し、その後に作成・写すを送る。どちらも 409 encounter-examination-finished。</summary>
    private async Task ForcedRecordThenCreateAsync(Setup s, MasterIds m, string[] patients, string[] encounters, (string RecordId, int Revision)[] records, StringBuilder log)
    {
        log.AppendLine("（差し込み）E1 の下書きを片付けて記録を確定し、作成・写すを送る");
        foreach (var draft in await OpenDraftsAsync(encounters[0]))
        {
            var revision = await RevisionOfAsync(draft);
            Assert.Equal(HttpStatusCode.OK, (await DiscardRxAsync(s.Physician, draft, patients[0], encounters[0], revision)).StatusCode);
        }

        if (records[0].RecordId.Length > 0)
        {
            var finalize = await FinalizeAsync(s.Physician, records[0].RecordId, patients[0], encounters[0], records[0].Revision);
            Assert.Equal(HttpStatusCode.OK, finalize.StatusCode);
            records[0] = ("", 0);
        }

        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, encounters[0]));
        var before = await SnapshotAsync(s);
        var create = await CreateRxAsync(s.Physician, encounters[0], patients[0]);
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Equal(ProblemOf("encounter-examination-finished"), await ProblemTypeAsync(create));
        var sources = await CurrentVersionsOfPatientAsync(patients[0]);
        var source = sources.Count == 0 ? null : sources[0];
        if (source is null)
        {
            // 写す元がなければ、E2 側ではなく E1 の患者の版を作れないので、写すの確かめは作成の確かめだけにする（列の上で版ができていない種）
            log.AppendLine("（差し込み）P1 の確定版がまだないので、写すの確かめは飛ばす");
        }
        else
        {
            var copy = await CreateRxAsync(s.Physician, encounters[0], patients[0], copyFromVersionId: source);
            Assert.Equal(HttpStatusCode.Conflict, copy.StatusCode);
            Assert.Equal(ProblemOf("encounter-examination-finished"), await ProblemTypeAsync(copy));
        }

        Assert.Equal(before, await SnapshotAsync(s));
        _ = m;
    }

    private async Task<int> RevisionOfAsync(string prescriptionId) =>
        Convert.ToInt32(await ScalarAdminAsync("SELECT revision FROM orders.prescription_draft WHERE prescription_id = @r ORDER BY version_number DESC LIMIT 1", ("r", Guid.Parse(prescriptionId))), System.Globalization.CultureInfo.InvariantCulture);

    private async Task<IReadOnlyList<string>> OpenDraftsAsync(string encounterId) =>
        await ListAdminAsync("""
            SELECT d.prescription_id::text FROM orders.prescription_draft d JOIN orders.prescription p ON p.tenant_id = d.tenant_id AND p.id = d.prescription_id
            WHERE p.encounter_id = @x AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL ORDER BY d.prescription_id
            """, Guid.Parse(encounterId));

    private async Task<IReadOnlyList<string>> CurrentVersionsOfPatientAsync(string patientId) =>
        await ListAdminAsync("""
            SELECT v.id::text FROM orders.prescription_version v
            WHERE v.patient_id = @x AND NOT EXISTS (SELECT 1 FROM orders.prescription_version n WHERE n.supersedes_version_id = v.id) ORDER BY v.id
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

    /// <summary>行の数と、下書きの revision・確定・破棄の状態の要約（I2 で前後を比べる）。</summary>
    private async Task<string> SnapshotAsync(Setup s) =>
        (string?)await ScalarAdminAsync("""
            SELECT (SELECT count(*) FROM orders.prescription WHERE tenant_id = @t) || '/' ||
                   (SELECT count(*) FROM orders.prescription_content WHERE tenant_id = @t) || '/' ||
                   (SELECT count(*) FROM orders.prescription_line WHERE tenant_id = @t) || '/' ||
                   (SELECT count(*) FROM orders.prescription_version WHERE tenant_id = @t) || '/' ||
                   coalesce((SELECT string_agg(prescription_id || ':' || revision || ':' || coalesce(finalized_version_id::text, '-') || ':' || (discarded_at IS NOT NULL), ',' ORDER BY prescription_id)
                             FROM orders.prescription_draft WHERE tenant_id = @t), '')
            """, ("t", s.Tenant.Id)) ?? "";

    private async Task CheckInvariantsAsync(Setup s, Dictionary<string, string> fingerprints)
    {
        // I1：処方の患者は受付の患者。中身・下書き・版・写した元の患者も処方の患者
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.prescription p JOIN reception.encounter e ON e.tenant_id = p.tenant_id AND e.id = p.encounter_id
            WHERE p.tenant_id = @t AND p.patient_id <> e.patient_id
            """, ("t", s.Tenant.Id)));
        Assert.Equal(0, await CountAsync("""
            SELECT (SELECT count(*) FROM orders.prescription_content c JOIN orders.prescription p ON p.id = c.prescription_id WHERE c.tenant_id = @t AND c.patient_id <> p.patient_id)
                 + (SELECT count(*) FROM orders.prescription_draft d JOIN orders.prescription p ON p.id = d.prescription_id WHERE d.tenant_id = @t AND d.patient_id <> p.patient_id)
                 + (SELECT count(*) FROM orders.prescription_version v JOIN orders.prescription p ON p.id = v.prescription_id WHERE v.tenant_id = @t AND v.patient_id <> p.patient_id)
                 + (SELECT count(*) FROM orders.prescription p JOIN orders.prescription_version src ON src.id = p.copied_from_version_id WHERE p.tenant_id = @t AND src.patient_id <> p.patient_id)
                 + (SELECT count(*) FROM orders.prescription_draft d JOIN orders.prescription_content c ON c.id = d.content_id WHERE d.tenant_id = @t AND c.prescription_id <> d.prescription_id)
                 + (SELECT count(*) FROM orders.prescription_version v JOIN orders.prescription_content c ON c.id = v.content_id WHERE v.tenant_id = @t AND c.prescription_id <> v.prescription_id)
            """, ("t", s.Tenant.Id)));

        // I3：一度見た確定した版の中身は変わらない
        await using (var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var command = new Npgsql.NpgsqlCommand("SELECT id::text FROM orders.prescription_version WHERE tenant_id = @t", connection);
            command.Parameters.AddWithValue("t", s.Tenant.Id);
            var ids = new List<string>();
            await using (var reader = await command.ExecuteReaderAsync(Ct))
            {
                while (await reader.ReadAsync(Ct)) ids.Add(reader.GetString(0));
            }

            foreach (var id in ids)
            {
                var now = await VersionFingerprintAsync(id);
                if (fingerprints.TryGetValue(id, out var seen)) Assert.Equal(seen, now);
                else fingerprints[id] = now;
            }
        }

        // I4：診察終了・会計待ちの受付に、開いた処方の下書きはない
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.prescription_draft d
            JOIN orders.prescription p ON p.tenant_id = d.tenant_id AND p.id = d.prescription_id
            JOIN reception.encounter_state st ON st.tenant_id = p.tenant_id AND st.encounter_id = p.encounter_id
            WHERE d.tenant_id = @t AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL AND st.status IN ('examination_finished', 'awaiting_billing')
            """, ("t", s.Tenant.Id)));
    }
}
