using System.Text.Json;
using Npgsql;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// #417 順2の T-BB7（AC9。H10・HZ-208）の台帳の並びの作り方と、期待する結果（オラクル）。連携元 zero と fixture の両方の試験が使う。
/// 期待する結果は、データの作り方だけから決める（実装の読み方に頼らない）。束にする前の main（1人ずつの読み）でもこの期待どおりになることを、
/// 受入テストを書いたときに確かめた（PR 本文）。だから「束の抽出の結果が、同じ台帳を1人ずつ読んで抽出した結果とすべて一致する」の比べる相手になる。
/// 条件は「最終受診からの日数 42日」だけを使う（care-followup.md 6.3 の C2）。
/// </summary>
internal static class Issue417Ledger
{
    /// <summary>台帳の1人の状態。</summary>
    public enum Kind
    {
        /// <summary>読める。10日前に受診あり → 拾わない。</summary>
        ReadableVisit,

        /// <summary>読める。遡る期間に受診なし・先の予定なし → 拾う（理由 since_last_visit）。</summary>
        ReadableNoVisit,

        /// <summary>読める。受診なし・10日後に予約あり → 拾わない。</summary>
        ReadableFuture,

        NotFound,
        KeySystemMismatch,
        Ambiguous,
        Malformed,
        Inactive,
        Deceased,
    }

    public const string OtherSystem = "https://example.invalid/fhir/sid/other-number";

    public static readonly Kind[] ReadableKinds = [Kind.ReadableVisit, Kind.ReadableNoVisit, Kind.ReadableFuture];

    public static readonly Kind[] AllUnreadable = [Kind.NotFound, Kind.KeySystemMismatch, Kind.Ambiguous, Kind.Malformed, Kind.Inactive, Kind.Deceased];

    /// <summary>本体（zero）で作れる読めない状態（番号は医療機関で一意、形の崩れ・使われていない記録・死亡は本体の患者で作れない）。</summary>
    public static readonly Kind[] ZeroUnreadable = [Kind.NotFound, Kind.KeySystemMismatch];

    /// <summary>
    /// 決まった並び（205人）：読める患者は「受診あり → 受診なし → 先の予定あり」を繰り返し、隣り合う患者の結果が交互になる。
    /// 読めない患者を、先頭・末尾と、100人ずつの束の境目（99・100・101番目。添字 98〜100）とその前後に置く（unreadable を順に回す）。
    /// </summary>
    public static List<Kind> Fixed(Kind[] unreadable, int count = 205)
    {
        int[] at = [0, 1, 97, 98, 99, 100, 101, 102, 196, 197, 198, 199, 200, 201, count - 2, count - 1];
        var kinds = new List<Kind>();
        var u = 0;
        var r = 0;
        for (var i = 0; i < count; i++)
        {
            kinds.Add(at.Contains(i) ? unreadable[u++ % unreadable.Length] : ReadableKinds[r++ % ReadableKinds.Length]);
        }

        return kinds;
    }

    /// <summary>種を固定した乱数の並び（design-and-verification.md 3.5）。およそ4人に1人を読めない状態にする。</summary>
    public static List<Kind> Seeded(int seed, Kind[] unreadable, int count = 205)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, count)
            .Select(_ => random.Next(4) == 0 ? unreadable[random.Next(unreadable.Length)] : ReadableKinds[random.Next(ReadableKinds.Length)])
            .ToList();
    }

    /// <summary>失敗の文に出す並び（種類の頭文字だけ。氏名・番号は出さない）。</summary>
    public static string Describe(IEnumerable<Kind> kinds) => string.Concat(kinds.Select(k => k switch
    {
        Kind.ReadableVisit => 'v', Kind.ReadableNoVisit => 'n', Kind.ReadableFuture => 'f', Kind.NotFound => 'N', Kind.KeySystemMismatch => 'K',
        Kind.Ambiguous => 'A', Kind.Malformed => 'M', Kind.Inactive => 'I', Kind.Deceased => 'D', _ => '?',
    }));

    /// <summary>登録ごとの期待する結果「last_source_state|開いた作業の理由（なければ -）」。</summary>
    public static string Expected(Kind kind) => kind switch
    {
        Kind.ReadableVisit or Kind.ReadableFuture => $"{CareCodes.Code(SourceState.Readable)}|-",
        Kind.ReadableNoVisit => $"{CareCodes.Code(SourceState.Readable)}|{CareCodes.Code(ConditionKind.SinceLastVisit)}",
        Kind.NotFound => $"{CareCodes.Code(SourceState.NotFound)}|-",
        Kind.KeySystemMismatch => $"{CareCodes.Code(SourceState.KeySystemMismatch)}|-",
        Kind.Ambiguous => $"{CareCodes.Code(SourceState.Ambiguous)}|-",
        Kind.Malformed => $"{CareCodes.Code(SourceState.Malformed)}|-",
        Kind.Inactive => $"{CareCodes.Code(SourceState.Inactive)}|-",
        Kind.Deceased => $"{CareCodes.Code(SourceState.Deceased)}|-",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>
    /// 台帳の登録を、並びの順（started_at が1秒ずつ進む）に、管理用の接続で入れる。抽出は started_at の順に台帳を読む。
    /// 読めない患者は登録の前の確かめ（care-followup.md 6.5）を通らないので、業務の道ではなく直接入れる。
    /// 本人の照らしの値（identity_birth_date。#587、care-followup.md 6.7）には、登録のときに確かめたはずの生年月日（並びの順）を入れる。
    /// 入れないと、#587 より前の古い登録（identity_unconfirmed）になり、この試験の比べる相手（1人ずつ読んだときの結果）と別のものを試すことになる。
    /// </summary>
    public static async Task InsertEnrollmentsAsync(
        string adminConnectionString, Guid tenantId, Guid startedBy, IReadOnlyList<(string System, string Value)> keys, IReadOnlyList<DateOnly> identityBirthDates, CancellationToken ct)
    {
        if (identityBirthDates.Count != keys.Count) throw new ArgumentException("鍵と生年月日の数が違います。", nameof(identityBirthDates));

        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO care.enrollment (id, tenant_id, patient_key_system, patient_key_value, program, status, started_at, started_by, version, identity_birth_date)
            SELECT gen_random_uuid(), @t, u.s, u.v, 'diabetes', 'active', TIMESTAMPTZ '2026-11-01 00:00:00+00' + make_interval(secs => u.n), @by, 1, u.b
            FROM unnest(@systems::text[], @values::text[], @births::date[]) WITH ORDINALITY AS u(s, v, b, n)
            """, connection);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("by", startedBy);
        command.Parameters.AddWithValue("systems", keys.Select(k => k.System).ToArray());
        command.Parameters.AddWithValue("values", keys.Select(k => k.Value).ToArray());
        command.Parameters.AddWithValue("births", identityBirthDates.ToArray());
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>登録ごとの実際の結果（並びの順）。期待の形 <see cref="Expected"/> と同じ。</summary>
    public static async Task<List<string>> ActualAsync(string adminConnectionString, Guid tenantId, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT coalesce(e.last_source_state, '(none)') || '|' || coalesce((
                SELECT string_agg(tt.condition_kind, ',' ORDER BY tt.seq)
                FROM care.task t JOIN care.task_trigger tt ON tt.tenant_id = t.tenant_id AND tt.task_id = t.id
                WHERE t.tenant_id = e.tenant_id AND t.patient_key_system = e.patient_key_system AND t.patient_key_value = e.patient_key_value AND t.status = 'open'), '-')
            FROM care.enrollment e WHERE e.tenant_id = @t ORDER BY e.started_at, e.id
            """, connection);
        command.Parameters.AddWithValue("t", tenantId);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) rows.Add(reader.GetString(0));
        return rows;
    }

    /// <summary>期待と実際を比べ、違う位置を、種と並び（頭文字）と一緒に出す。</summary>
    public static void AssertMatches(IReadOnlyList<Kind> kinds, IReadOnlyList<string> actual, string label)
    {
        var expected = kinds.Select(Expected).ToList();
        var diffs = Enumerable.Range(0, Math.Max(expected.Count, actual.Count))
            .Where(i => i >= expected.Count || i >= actual.Count || expected[i] != actual[i])
            .Select(i => $"{i + 1}番目（{(i < kinds.Count ? Describe([kinds[i]]) : "?")}）：期待 {(i < expected.Count ? expected[i] : "-")} / 実際 {(i < actual.Count ? actual[i] : "-")}")
            .Take(10).ToList();
        Assert.True(diffs.Count == 0, $"{label}：登録ごとの結果が、1人ずつ読んだときの結果と違う。並び {Describe(kinds)}。{string.Join(" ; ", diffs)}");
    }

    /// <summary>この医療機関の登録・作業・理由・割当の状態の写し（失敗した抽出が何も変えないことの確かめ）。</summary>
    public static async Task<string> SnapshotAsync(string adminConnectionString, Guid tenantId, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT coalesce(string_agg(x, ';' ORDER BY x), '') FROM (
                SELECT 'e:' || id || ':' || coalesce(last_source_state, '') || ':' || coalesce(last_run_id::text, '') || ':' || coalesce(source_state_since_run_id::text, '')
                       || ':' || coalesce(still_matching_closed_task_id::text, '') || ':' || version AS x FROM care.enrollment WHERE tenant_id = @t
                UNION ALL SELECT 't:' || id || ':' || status || ':' || coalesce(last_run_id::text, '') || ':' || coalesce(last_match_state, '') || ':' || version FROM care.task WHERE tenant_id = @t
                UNION ALL SELECT 'tr:' || count(*) FROM care.task_trigger WHERE tenant_id = @t
                UNION ALL SELECT 'ta:' || count(*) FROM care.task_assignment WHERE tenant_id = @t) q
            """, connection);
        command.Parameters.AddWithValue("t", tenantId);
        return (string)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// 同じ連携元を、束の読み（FindPatientsAsync・ReadHistoriesAsync）と1人ずつの読み（今の口）で読み、
    /// 登録ごと・患者ごとの結果を同じ形の文字列の並びで返す（T-BB2）。形の崩れは、束では Malformed、1人ずつでは ClinicalSourceRecordMalformedException。
    /// </summary>
    public static async Task<(List<string> OneByOne, List<string> Batch)> CompareBatchWithOneByOneAsync(
        IClinicalSource source, IReadOnlyList<SourcePatientKey> keys, DateOnly since, CancellationToken ct)
    {
        var single = new List<string>();
        var handles = new List<SourcePatientHandle>();
        foreach (var key in keys)
        {
            var lookup = await source.FindPatientAsync(key, ct);
            single.Add($"key {key.System}|{key.Value} {Canon(lookup)}");
            if (lookup.Patient is { } p) handles.Add(p.Handle);
        }

        foreach (var handle in handles)
        {
            string text;
            try
            {
                text = Canon(await source.ReadAppointmentsAsync(handle, since, ct), await source.ReadEncountersAsync(handle, since, ct));
            }
            catch (ClinicalSourceRecordMalformedException)
            {
                text = "malformed";
            }

            single.Add($"history {handle.SourceId} {text}");
        }

        var batch = new List<string>();
        foreach (var r in await Issue417SourceBatchReflection.FindPatientsAsync(source, keys, ct))
        {
            batch.Add($"key {r.Key.System}|{r.Key.Value} {Canon(r.Lookup)}");
        }

        foreach (var h in await Issue417SourceBatchReflection.ReadHistoriesAsync(source, handles, since, ct))
        {
            batch.Add($"history {h.Patient.SourceId} {(h.Malformed ? "malformed" : Canon(h.Appointments, h.Encounters))}");
        }

        return (single, batch);
    }

    private static string Canon(SourcePatientLookup lookup) => JsonSerializer.Serialize(new { state = lookup.State.ToString(), patient = lookup.Patient });

    private static string Canon(IReadOnlyList<AppointmentFact> appointments, IReadOnlyList<EncounterFact> encounters) => JsonSerializer.Serialize(new { appointments, encounters });
}
