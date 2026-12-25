using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 訂正・取消・破棄・書き直しの守りが、操作の順番を変えても成り立つか（#422、リスクA。docs/process/design-and-verification.md の 3.5、record-corrections.md 12.1 の最後から2つ目）。
/// 実装より先に qa が書いた。同じ読みの P1・P1' の受付（それぞれ内科・糖尿病内科の2つ）で、操作を System.Random(種) で選んで並べた列を API で流し、
/// 1つの操作ごとに次の不変条件を DB で確かめる（危険事象 HZ-101・HZ-103・HZ-105・HZ-108）：
///  (a) 確定した版の行は、一度できたら全列そのまま（HZ-103）
///  (b) 取消した記録に、取消の後で版・下書きが増えない（HZ-103・HZ-108）
///  (c) 1つの記録・版に、生きている（破棄していない確定前の）下書きは1つ以下（REQ-326）
///  (d) 取り消した受付に、生きている記録がない（HZ-105）
///  (e) 患者 X の行（記録・下書き・版・取消・破棄と、下書きの中身）が変わるのは、X を指した操作のときだけ（書き直しの写す元の読みを除く。HZ-101・HZ-108）
///  (f) 1つの取消を写す元にした生きている書き直しは1つ以下で、書き直しの患者は写す元の患者と違う（HZ-108）
///  (g) どの応答も 5xx でない
/// 落ちたときは、種と操作の列（操作の種類と対象の患者の印だけ。氏名などの値は出さない）を失敗の文に出す。
/// 「相手の受付の ID で送る」操作は、本文の患者・受付を相手のものに入れ替えて送り、409 で何も変わらないことを確かめる。
/// </summary>
public sealed class Issue422OrderIndependenceTests : Issue422TestBase
{
    private const int Steps = 60;

    private enum Op
    {
        Create,
        Save,
        Finalize,
        StartCorrection,
        SaveCorrection,
        Void,
        Discard,
        Rewrite,
        CancelEncounter,
        WrongContext,
    }

    private sealed record Patient(string Mark, string Id, string[] Encounters);

    [Theory]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-103")]
    [Trait("Hazard", "HZ-105")]
    [Trait("Hazard", "HZ-108")]
    [InlineData(422)]
    [InlineData(4220)]
    [InlineData(42200)]
    public async Task HZ101_HZ103_HZ105_HZ108_invariants_hold_for_a_random_order_of_corrections_voids_discards_and_rewrites(int seed)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var patients = new[]
        {
            new Patient("P1", p1.Id, [await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s)), await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s, s.Diabetes, sameDayReason: "架空の理由"))]),
            new Patient("P1'", p1b.Id, [await CreateOkAsync(s.Clerk, CreateBody(p1b.Id, s)), await CreateOkAsync(s.Clerk, CreateBody(p1b.Id, s, s.Diabetes, sameDayReason: "架空の理由"))]),
        };
        var log = new List<string>();
        var versionRows = new Dictionary<string, string>(StringComparer.Ordinal);
        var countsAtVoid = new Dictionary<string, (long Versions, long Drafts)>(StringComparer.Ordinal);

        for (var step = 0; step < Steps; step++)
        {
            var op = (Op)random.Next(Enum.GetValues<Op>().Length);
            var target = patients[random.Next(2)];
            var other = patients[0] == target ? patients[1] : patients[0];
            var encounter = target.Encounters[random.Next(2)];
            var before = await PatientFingerprintsAsync(s.Tenant, patients);
            log.Add($"{step}:{op}:{target.Mark}");
            string? why;
            try
            {
                why = await RunAsync(s, op, target, other, encounter, random);
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
            {
                throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列 {string.Join(" ", log)} で例外：{ex.GetType().Name}");
            }

            if (why is not null) log[^1] += $"({why})";
            var after = await PatientFingerprintsAsync(s.Tenant, patients);
            var problem = await CheckInvariantsAsync(s.Tenant, versionRows, countsAtVoid);
            if (problem is null && op != Op.WrongContext && before[other.Mark] != after[other.Mark]) problem = $"(e) {other.Mark} を指していない操作で {other.Mark} の行が変わった";
            if (problem is null && op == Op.WrongContext && (before[other.Mark] != after[other.Mark] || before[target.Mark] != after[target.Mark])) problem = "(e) 相手の ID で送った操作で行が変わった";
            if (problem is not null)
            {
                throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列 {string.Join(" ", log)} の後で {problem}");
            }
        }
    }

    /// <summary>1つの操作を流す。状態に合う対象がなければ何もしない（"skip"）。5xx は例外にする。</summary>
    private async Task<string?> RunAsync(Setup s, Op op, Patient target, Patient other, string encounter, Random random)
    {
        var records = await RecordsOfAsync(s.Tenant, target.Id);
        HttpResponseMessage? response = null;
        switch (op)
        {
            case Op.Create:
                response = await CreateRecordAsync(s.Physician, encounter, target.Id);
                break;
            case Op.Save or Op.SaveCorrection:
            {
                var live = records.Where(r => r.LiveDraft is not null && (op == Op.Save) == (r.LiveDraft.Value.Version == 1)).ToArray();
                if (live.Length == 0) return "skip";
                var r = live[random.Next(live.Length)];
                var body = SaveBody(target.Id, r.Encounter, r.LiveDraft!.Value.Revision, $"操作{random.Next(1000)}", "", "", "", await AcceptedAtInDbAsync(r.Encounter),
                    r.LiveDraft.Value.Version, r.LiveDraft.Value.Attempt);
                if (r.LiveDraft.Value.Version > 1) body["correctionReason"] = "架空の理由";
                response = await SaveAsync(s.Physician, r.Record, body);
                break;
            }

            case Op.Finalize:
            {
                var live = records.Where(r => r.LiveDraft is not null).ToArray();
                if (live.Length == 0) return "skip";
                var r = live[random.Next(live.Length)];
                response = await FinalizeAsync(s.Physician, r.Record, target.Id, r.Encounter, r.LiveDraft!.Value.Revision,
                    versionNumber: r.LiveDraft.Value.Version, attemptNumber: r.LiveDraft.Value.Attempt);
                break;
            }

            case Op.StartCorrection:
            {
                var finalized = records.Where(r => r.LatestVersion is not null).ToArray();
                if (finalized.Length == 0) return "skip";
                var r = finalized[random.Next(finalized.Length)];
                response = await StartCorrectionAsync(s.Physician, r.Record, target.Id, r.Encounter, r.LatestVersion!);
                break;
            }

            case Op.Void:
            {
                var finalized = records.Where(r => r.LatestVersion is not null).ToArray();
                if (finalized.Length == 0) return "skip";
                var r = finalized[random.Next(finalized.Length)];
                response = await VoidAsync(s.Physician, r.Record, target.Id, r.Encounter, r.LatestVersion!, "架空の理由");
                break;
            }

            case Op.Discard:
            {
                var live = records.Where(r => r.LiveDraft is not null).ToArray();
                if (live.Length == 0) return "skip";
                var r = live[random.Next(live.Length)];
                var d = r.LiveDraft!.Value;
                response = await DiscardAsync(s.Physician, r.Record, target.Id, r.Encounter, d.Version, d.Attempt, d.Revision, "架空の理由");
                break;
            }

            case Op.Rewrite:
            {
                var voided = (await RecordsOfAsync(s.Tenant, other.Id)).Where(r => r.Voided).ToArray();
                if (voided.Length == 0) return "skip";
                response = await RewriteAsync(s.Physician, encounter, target.Id, voided[random.Next(voided.Length)].Record);
                break;
            }

            case Op.CancelEncounter:
                response = await CancelAsync(s.Clerk, encounter, target.Id, "架空の理由");
                break;

            case Op.WrongContext:
            {
                // target の記録への操作を、other の患者・受付を本文に入れて送る（2つのタブで別の患者を開いたままの画面）
                var any = records.Where(r => r.LatestVersion is not null || r.LiveDraft is not null).ToArray();
                if (any.Length == 0) return "skip";
                var r = any[random.Next(any.Length)];
                var otherEncounter = other.Encounters[random.Next(2)];
                response = random.Next(4) switch
                {
                    0 when r.LatestVersion is not null => await StartCorrectionAsync(s.Physician, r.Record, other.Id, otherEncounter, r.LatestVersion),
                    1 when r.LatestVersion is not null => await VoidAsync(s.Physician, r.Record, other.Id, otherEncounter, r.LatestVersion, "架空の理由"),
                    2 when r.LiveDraft is not null => await FinalizeAsync(s.Physician, r.Record, other.Id, otherEncounter, r.LiveDraft.Value.Revision,
                        versionNumber: r.LiveDraft.Value.Version, attemptNumber: r.LiveDraft.Value.Attempt),
                    _ when r.LiveDraft is not null => await DiscardAsync(s.Physician, r.Record, other.Id, otherEncounter, r.LiveDraft.Value.Version, r.LiveDraft.Value.Attempt, r.LiveDraft.Value.Revision, "架空の理由"),
                    _ => null,
                };
                if (response is null) return "skip";
                if (response.StatusCode != HttpStatusCode.Conflict) throw new Xunit.Sdk.XunitException($"相手の ID で送った操作が {(int)response.StatusCode}（409 record-context-mismatch のはず）");
                break;
            }
        }

        if ((int)response!.StatusCode >= 500) throw new Xunit.Sdk.XunitException($"{op} が {(int)response.StatusCode}");
        return ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private readonly record struct Draft(int Version, int Attempt, int Revision);

    private sealed record RecordState(string Record, string Encounter, string? LatestVersion, Draft? LiveDraft, bool Voided);

    /// <summary>患者の記録ごとの状態（最新の版、生きている下書き、取消）を DB から読む（管理用の接続）。</summary>
    private async Task<List<RecordState>> RecordsOfAsync(TestTenant tenant, string patientId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT r.id::text, r.encounter_id::text,
              (SELECT v.id::text FROM records.record_version v WHERE v.record_id = r.id ORDER BY v.version_number DESC LIMIT 1),
              d.version_number, d.attempt_number, d.revision,
              EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.record_id = r.id)
            FROM records.clinical_record r
            LEFT JOIN LATERAL (
              SELECT d.version_number, d.attempt_number, d.revision FROM records.record_draft d
              WHERE d.record_id = r.id AND d.finalized_version_id IS NULL
                AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard x WHERE x.record_id = d.record_id AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number)
              ORDER BY d.version_number DESC, d.attempt_number DESC LIMIT 1) d ON true
            WHERE r.tenant_id = @t AND r.patient_id = @p ORDER BY r.id
            """, connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("p", Guid.Parse(patientId));
        var result = new List<RecordState>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            var draft = reader.IsDBNull(3) ? (Draft?)null : new Draft(reader.GetInt32(3), reader.GetInt16(4), reader.GetInt32(5));
            result.Add(new RecordState(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), draft, reader.GetBoolean(6)));
        }

        return result;
    }

    /// <summary>患者ごとの、記録の表の行（全列）を文字列にしたもの。</summary>
    private async Task<Dictionary<string, string>> PatientFingerprintsAsync(TestTenant tenant, Patient[] patients)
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

    /// <summary>(a)〜(d)・(f) を確かめ、破れていればその説明を返す。</summary>
    private async Task<string?> CheckInvariantsAsync(TestTenant tenant, Dictionary<string, string> versionRows, Dictionary<string, (long Versions, long Drafts)> countsAtVoid)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);

        async Task<List<(string, string)>> PairsAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("t", tenant.Id);
            var list = new List<(string, string)>();
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct)) list.Add((reader.GetString(0), reader.GetString(1)));
            return list;
        }

        async Task<long> CountAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("t", tenant.Id);
            return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
        }

        // (a)
        foreach (var (id, row) in await PairsAsync("SELECT id::text, row_to_json(v)::text FROM records.record_version v WHERE tenant_id = @t"))
        {
            if (versionRows.TryGetValue(id, out var seen) && seen != row) return "(a) 確定した版の行が変わった";
            versionRows[id] = row;
        }

        if (versionRows.Count != await CountAsync("SELECT count(*) FROM records.record_version WHERE tenant_id = @t")) return "(a) 確定した版の行が消えた";

        // (b)
        foreach (var (record, counts) in await PairsAsync(
            "SELECT x.record_id::text, (SELECT count(*) FROM records.record_version v WHERE v.record_id = x.record_id)::text || ',' || " +
            "(SELECT count(*) FROM records.record_draft d WHERE d.record_id = x.record_id)::text FROM records.record_voiding x WHERE x.tenant_id = @t"))
        {
            var parts = counts.Split(',');
            var now = (long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
            if (countsAtVoid.TryGetValue(record, out var atVoid) && atVoid != now) return "(b) 取消した記録に版・下書きが増えた";
            countsAtVoid[record] = now;
        }

        // (c)
        if (await CountAsync("""
            SELECT count(*) FROM (
              SELECT d.record_id FROM records.record_draft d
              WHERE d.tenant_id = @t AND d.finalized_version_id IS NULL
                AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard x WHERE x.record_id = d.record_id AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number)
              GROUP BY d.record_id HAVING count(*) > 1) z
            """) > 0) return "(c) 1つの記録に生きている下書きが2つ以上";

        // (d)
        if (await CountAsync("""
            SELECT count(*) FROM records.clinical_record r
            JOIN reception.encounter_state st ON st.tenant_id = r.tenant_id AND st.encounter_id = r.encounter_id
            WHERE r.tenant_id = @t AND st.status = 'cancelled' AND (
              EXISTS (SELECT 1 FROM records.record_draft d WHERE d.record_id = r.id AND d.finalized_version_id IS NULL
                      AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard x WHERE x.record_id = d.record_id AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number))
              OR (EXISTS (SELECT 1 FROM records.record_version v WHERE v.record_id = r.id) AND NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.record_id = r.id)))
            """) > 0) return "(d) 取り消した受付に生きている記録がある";

        // (f)
        if (await CountAsync("SELECT count(*) FROM records.clinical_record WHERE tenant_id = @t AND rewrite_of_patient_id = patient_id") > 0) return "(f) 書き直しの患者が写す元の患者と同じ";
        if (await CountAsync("""
            SELECT count(*) FROM (
              SELECT r.rewrite_of_record_id FROM records.clinical_record r
              WHERE r.tenant_id = @t AND r.rewrite_of_record_id IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.record_id = r.id)
                AND (EXISTS (SELECT 1 FROM records.record_version v WHERE v.record_id = r.id)
                     OR EXISTS (SELECT 1 FROM records.record_draft d WHERE d.record_id = r.id AND d.finalized_version_id IS NULL
                                AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard x WHERE x.record_id = d.record_id AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number)))
              GROUP BY r.rewrite_of_record_id HAVING count(*) > 1) z
            """) > 0) return "(f) 1つの取消に生きている書き直しが2つ以上";

        return null;
    }
}
