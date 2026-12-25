using System.Net;

using Npgsql;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 追記の守りが、操作の順番を変えても成り立つか（#548、リスクA。docs/process/design-and-verification.md の 3.5、record-addenda.md 11.1 の「順番を変えても成り立つか」）。実装前に書いた受入テスト（実装は #548 の実装の PR。Pending を外した）。
/// 同じ読みの P1・P1' の受付で、操作を System.Random(種) で選んで並べた列を API で流し、1つの操作ごとに DB で次を確かめる（HZ-101・HZ-103・HZ-108）：
///  (a) 確定した版の行は、一度できたら全列そのまま（元の版も追記の版も）
///  (b) 追記の患者は元の記録の患者と同じ（P1 の記録に P1' の追記が付かない）
///  (c) 取消した元の記録に、生きている追記（破棄していない下書き、または取消していない確定した版）がない
///  (d) 患者 X の記録の表の行が変わるのは、X を指した操作のときだけ
///  (e) どの応答も 5xx でない
/// 落ちたときは、種と操作の列（操作の種類と対象の患者の印だけ）を失敗の文に出す。「相手の ID で送る」操作は、本文の患者・受付を相手のものに入れ替え、409 で何も変わらないことを確かめる。
/// </summary>
public sealed class Issue548OrderIndependenceTests : Issue548TestBase
{
    private const int Steps = 60;

    private enum Op { FinalizeOriginal, CreateAddendum, SaveAddendum, FinalizeAddendum, CorrectAddendum, VoidAddendum, DiscardAddendum, CorrectOriginal, VoidOriginal, WrongContext }

    private sealed record Patient(string Mark, string Id, string Encounter);

    [Theory]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-103")]
    [Trait("Hazard", "HZ-108")]
    [InlineData(548)]
    [InlineData(5480)]
    [InlineData(54800)]
    public async Task HZ101_HZ103_HZ108_invariants_hold_for_a_random_order_of_addendum_operations(int seed)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var patients = new[]
        {
            new Patient("P1", p1.Id, await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s))),
            new Patient("P1'", p1b.Id, await CreateOkAsync(s.Clerk, CreateBody(p1b.Id, s))),
        };
        var (second, _) = await SecondPhysicianAsync(s);
        var doctors = new[] { s.Physician, second };
        var log = new List<string>();
        var versionRows = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var step = 0; step < Steps; step++)
        {
            var op = (Op)random.Next(Enum.GetValues<Op>().Length);
            var target = patients[random.Next(2)];
            var other = patients[0] == target ? patients[1] : patients[0];
            var doctor = doctors[random.Next(2)];
            var before = await FingerprintsAsync(s.Tenant, patients);
            log.Add($"{step}:{op}:{target.Mark}");
            try
            {
                await RunAsync(s, op, target, other, doctor, random);
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
            {
                throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列 {string.Join(" ", log)} で例外：{ex.GetType().Name}");
            }

            var after = await FingerprintsAsync(s.Tenant, patients);
            var why = await CheckAsync(s.Tenant, versionRows);
            if (op is Op.WrongContext && (before[other.Mark] != after[other.Mark] || before[target.Mark] != after[target.Mark])) why = "(d) 相手の ID で送った操作が行を変えた";
            else if (before[other.Mark] != after[other.Mark]) why = "(d) 指していない患者の行が変わった";
            if (why is not null) throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列 {string.Join(" ", log)}：{why}");
        }
    }

    /// <summary>患者の最新の元の記録（追記でない）を DB から探す。</summary>
    private async Task<(string Record, string? Version)?> LatestOriginalAsync(Setup s, Patient patient)
    {
        var record = await ScalarAdminAsync(
            "SELECT id::text FROM records.clinical_record WHERE tenant_id = @t AND patient_id = @p AND record_type = 'physician_soap' ORDER BY id LIMIT 1", ("t", s.Tenant.Id), ("p", Guid.Parse(patient.Id))) as string;
        if (record is null) return null;
        var version = await ScalarAdminAsync("SELECT id::text FROM records.record_version WHERE record_id = @r ORDER BY version_number DESC LIMIT 1", ("r", Guid.Parse(record))) as string;
        return (record, version);
    }

    private async Task<string?> AddendumOfAsync(Setup s, Patient patient, string state)
    {
        var sql = state switch
        {
            "draft" => "SELECT r.id::text FROM records.clinical_record r WHERE r.tenant_id = @t AND r.patient_id = @p AND r.record_type = 'physician_addendum' AND EXISTS (SELECT 1 FROM records.record_draft d WHERE d.record_id = r.id AND d.finalized_version_id IS NULL AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard x WHERE x.record_id = d.record_id AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number)) ORDER BY r.id LIMIT 1",
            _ => "SELECT r.id::text FROM records.clinical_record r WHERE r.tenant_id = @t AND r.patient_id = @p AND r.record_type = 'physician_addendum' AND EXISTS (SELECT 1 FROM records.record_version v WHERE v.record_id = r.id) AND NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.record_id = r.id) ORDER BY r.id LIMIT 1",
        };
        return await ScalarAdminAsync(sql, ("t", s.Tenant.Id), ("p", Guid.Parse(patient.Id))) as string;
    }

    private async Task<(int Version, int Attempt, int Revision)?> LiveDraftAsync(string record)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT d.version_number, d.attempt_number, d.revision FROM records.record_draft d WHERE d.record_id = @r AND d.finalized_version_id IS NULL AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard x WHERE x.record_id = d.record_id AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number) ORDER BY d.version_number DESC, d.attempt_number DESC LIMIT 1", connection);
        command.Parameters.AddWithValue("r", Guid.Parse(record));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        return await reader.ReadAsync(Ct) ? (reader.GetInt32(0), reader.GetInt16(1), reader.GetInt32(2)) : null;
    }

    private async Task RunAsync(Setup s, Op op, Patient target, Patient other, Browser doctor, Random random)
    {
        HttpResponseMessage? response = null;
        var original = await LatestOriginalAsync(s, target);
        switch (op)
        {
            case Op.FinalizeOriginal when original is null:
                await FinalizedRecordAsync(s.Physician, target.Encounter, target.Id);
                return;
            case Op.CreateAddendum when original?.Version is not null:
                response = await CreateAddendumAsync(doctor, original.Value.Record, target.Id, target.Encounter, original.Value.Version);
                break;
            case Op.SaveAddendum:
            case Op.FinalizeAddendum:
                {
                    var draft = await AddendumOfAsync(s, target, "draft");
                    var live = draft is null ? null : await LiveDraftAsync(draft);
                    if (draft is null || live is null) return;
                    response = op == Op.SaveAddendum
                        ? await SaveAsync(doctor, draft, AddendumSaveBody(target.Id, target.Encounter, live.Value.Revision, $"追記{random.Next(1000)}", versionNumber: live.Value.Version, attemptNumber: live.Value.Attempt))
                        : await FinalizeAsync(doctor, draft, target.Id, target.Encounter, live.Value.Revision, versionNumber: live.Value.Version, attemptNumber: live.Value.Attempt);
                    break;
                }
            case Op.CorrectAddendum:
                {
                    var addendum = await AddendumOfAsync(s, target, "final");
                    var version = addendum is null ? null : await ScalarAdminAsync("SELECT id::text FROM records.record_version WHERE record_id = @r ORDER BY version_number DESC LIMIT 1", ("r", Guid.Parse(addendum))) as string;
                    if (addendum is null || version is null) return;
                    response = await StartCorrectionAsync(doctor, addendum, target.Id, target.Encounter, version);
                    break;
                }
            case Op.VoidAddendum:
                {
                    var addendum = await AddendumOfAsync(s, target, "final");
                    var version = addendum is null ? null : await ScalarAdminAsync("SELECT id::text FROM records.record_version WHERE record_id = @r ORDER BY version_number DESC LIMIT 1", ("r", Guid.Parse(addendum))) as string;
                    if (addendum is null || version is null) return;
                    response = await VoidAsync(doctor, addendum, target.Id, target.Encounter, version, "架空の理由");
                    break;
                }
            case Op.DiscardAddendum:
                {
                    var draft = await AddendumOfAsync(s, target, "draft");
                    var live = draft is null ? null : await LiveDraftAsync(draft);
                    if (draft is null || live is null) return;
                    response = await DiscardAsync(doctor, draft, target.Id, target.Encounter, live.Value.Version, live.Value.Attempt, live.Value.Revision, "架空の理由");
                    break;
                }
            case Op.CorrectOriginal when original?.Version is not null:
                response = await StartCorrectionAsync(s.Physician, original.Value.Record, target.Id, target.Encounter, original.Value.Version);
                break;
            case Op.VoidOriginal when original?.Version is not null:
                response = await VoidAsync(s.Physician, original.Value.Record, target.Id, target.Encounter, original.Value.Version, "架空の理由");
                break;
            case Op.WrongContext when original?.Version is not null:
                {
                    // 本文の患者・受付を相手のものに入れ替えて、追記の作成と保存を送る
                    response = await CreateAddendumAsync(doctor, original.Value.Record, other.Id, other.Encounter, original.Value.Version);
                    if (response.StatusCode != HttpStatusCode.Conflict) throw new Xunit.Sdk.XunitException($"相手の ID で送った追記の作成が {(int)response.StatusCode}（409 のはず）");
                    var draft = await AddendumOfAsync(s, target, "draft");
                    var live = draft is null ? null : await LiveDraftAsync(draft);
                    if (draft is not null && live is not null)
                    {
                        response = await SaveAsync(doctor, draft, AddendumSaveBody(other.Id, other.Encounter, live.Value.Revision, versionNumber: live.Value.Version, attemptNumber: live.Value.Attempt));
                        if (response.StatusCode != HttpStatusCode.Conflict) throw new Xunit.Sdk.XunitException($"相手の ID で送った追記の保存が {(int)response.StatusCode}（409 のはず）");
                    }

                    break;
                }
            default:
                return;
        }

        if (response is not null && (int)response.StatusCode >= 500) throw new Xunit.Sdk.XunitException($"{op} が {(int)response.StatusCode}");
    }

    private async Task<Dictionary<string, string>> FingerprintsAsync(TestTenant tenant, Patient[] patients)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        foreach (var patient in patients)
        {
            var parts = new List<string>();
            foreach (var table in new[] { "clinical_record", "record_draft", "record_version", "record_voiding", "record_draft_discard" })
            {
                await using var command = new NpgsqlCommand(
                    $"SELECT coalesce(string_agg(row_to_json(x)::text, E'\\n' ORDER BY row_to_json(x)::text), '') FROM records.{table} x WHERE tenant_id = @t AND patient_id = @p", connection);
                command.Parameters.AddWithValue("t", tenant.Id);
                command.Parameters.AddWithValue("p", Guid.Parse(patient.Id));
                parts.Add((string)(await command.ExecuteScalarAsync(Ct))!);
            }

            result[patient.Mark] = string.Join("\n", parts);
        }

        return result;
    }

    private async Task<string?> CheckAsync(TestTenant tenant, Dictionary<string, string> versionRows)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);

        async Task<long> CountAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("t", tenant.Id);
            return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
        }

        // (a)
        await using (var command = new NpgsqlCommand("SELECT id::text, row_to_json(v)::text FROM records.record_version v WHERE tenant_id = @t", connection))
        {
            command.Parameters.AddWithValue("t", tenant.Id);
            var seen = 0;
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                seen++;
                var (id, row) = (reader.GetString(0), reader.GetString(1));
                if (versionRows.TryGetValue(id, out var before) && before != row) return "(a) 確定した版の行が変わった";
                versionRows[id] = row;
            }

            if (seen != versionRows.Count) return "(a) 確定した版の行が消えた";
        }

        // (b)
        if (await CountAsync("SELECT count(*) FROM records.clinical_record a JOIN records.clinical_record o ON o.tenant_id = a.tenant_id AND o.id = a.addendum_of_record_id WHERE a.tenant_id = @t AND a.patient_id <> o.patient_id") > 0)
            return "(b) 追記の患者が元の記録の患者と違う";

        // (c)
        if (await CountAsync("""
            SELECT count(*) FROM records.clinical_record a
            JOIN records.record_voiding ov ON ov.record_id = a.addendum_of_record_id
            WHERE a.tenant_id = @t AND a.record_type = 'physician_addendum'
              AND NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.record_id = a.id)
              AND (EXISTS (SELECT 1 FROM records.record_version v WHERE v.record_id = a.id)
                   OR EXISTS (SELECT 1 FROM records.record_draft d WHERE d.record_id = a.id AND d.finalized_version_id IS NULL
                              AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard x WHERE x.record_id = d.record_id AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number)))
            """) > 0) return "(c) 取消した元の記録に、生きている追記がある";

        return null;
    }
}