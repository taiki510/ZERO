using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Xunit.Sdk;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 確定していない記録の一覧（#1599）が、操作の順番を変えても、受付ごとの読みと同じ集まりを出すか（unfinalized-records.md 11節。design-and-verification.md の 3.5）。
/// 医師2人・管理栄養士1人が、同じ読みの P1・P1b の受付2つずつに、作成・保存・確定・訂正の開始・追記・破棄・取消を System.Random(種) で選んだ順に行い、1つの操作ごとに次を確かめる：
///  (a) 自分の分の（記録ID・版）の集まりが、受付ごとの読みの myDrafts を全受付で集めたものと同じ
///  (b) 件数の口・total が、その数と同じ
///  (c) 全職員の分が、DB の生きている下書きの全部と同じ集まりで、患者番号と書き手がその記録のもの
/// 落ちたときは、種と操作の列（操作の種類・人・患者の印だけ）を失敗の文に出す。
/// </summary>
[Trait("Issue", "1599")]
[Trait("Status", "Pending")]
public sealed class Issue1599OrderIndependenceTests : Issue1599TestBase
{
    private const int Steps = 60;

    /// <summary>選ぶ割合。確定した記録がないとできない操作（訂正・追記・取消）が選ばれても空振りにならないよう、作成と確定を多くする。</summary>
    private static readonly Op[] Choices = [Op.Create, Op.Create, Op.Save, Op.Save, Op.Finalize, Op.Finalize, Op.Finalize, Op.StartCorrection, Op.StartCorrection, Op.Addendum, Op.Addendum, Op.Discard, Op.Void];

    private enum Op
    {
        Create,
        Save,
        Finalize,
        StartCorrection,
        Addendum,
        Discard,
        Void,
    }

    private sealed record RecordState(string Id, string Encounter, string PatientId, string Type, Guid Author, string? LatestVersion, bool Voided, LiveDraft? Live);

    [Theory]
    [Trait("Req", "REQ-325-1")]
    [Trait("Req", "REQ-325-2")]
    [Trait("Hazard", "HZ-010")]
    [InlineData(1599)]
    [InlineData(15990)]
    [InlineData(159900)]
    public async Task UL18_the_lists_and_the_count_equal_the_drafts_of_every_encounter_after_any_order_of_operations(int seed)
    {
        var random = new Random(seed);
        var w = await WorldAsync();
        Person1599[] people = [w.A, w.B, w.D];
        var encounters = new List<(string Id, Patient Patient)>();
        foreach (var patient in new[] { w.P1, w.P1b, w.P1, w.P1b }) encounters.Add((await EncounterAsync(w, patient), patient));
        var succeeded = new Dictionary<Op, int>();
        var log = new List<string>();

        for (var step = 0; step < Steps;) // 対象がなくて送らなかった操作は数えない
        {
            var op = Choices[random.Next(Choices.Length)];
            var person = people[random.Next(people.Length)];
            var (encounter, patient) = encounters[random.Next(encounters.Count)];
            log.Add($"{step}:{op}:{(person == w.A ? "A" : person == w.B ? "B" : "D")}:{(patient == w.P1 ? "P1" : "P1b")}");
            using var response = await RunAsync(w, op, person, person == w.D, encounter, patient, random);
            if (response is null)
            {
                log.RemoveAt(log.Count - 1);
                continue;
            }

            step++;
            log[^1] += $"({(int)response.StatusCode})";
            if (response.IsSuccessStatusCode) succeeded[op] = succeeded.GetValueOrDefault(op) + 1;
            if (await ProblemAsync(w, people, encounters) is { } problem) throw new XunitException($"種 {seed}、操作の列 {string.Join(" ", log)} の後で {problem}");
        }

        // 選ばれても断られるだけの操作があると、その操作を試したことにならない
        Assert.Equal(Enum.GetValues<Op>(), succeeded.Keys.Order());
    }

    /// <summary>1つの操作を送る。状態に合う対象がなければ null。</summary>
    private async Task<HttpResponseMessage?> RunAsync(World w, Op op, Person1599 person, bool dietitian, string encounter, Patient patient, Random random)
    {
        var browser = person.Browser;
        var records = (await RecordsInDbAsync(w.Tenant)).Where(r => r.PatientId == patient.Id).ToList();
        var mine = records.Where(r => r.Author == person.Staff.StaffId).ToList();
        RecordState? Pick(IEnumerable<RecordState> from) => from.ToList() is { Count: > 0 } list ? list[random.Next(list.Count)] : null;
        var root = dietitian ? NRec : Rec;
        switch (op)
        {
            case Op.Create:
                return dietitian
                    ? await browser.PostAsync($"{Enc}/{encounter}/nutrition-records", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient.Id, ["nutritionRequestId"] = null })
                    : await CreateRecordAsync(browser, encounter, patient.Id);

            case Op.Save:
                return Pick(mine.Where(r => r.Live is not null)) is { } saved ? await SaveLiveAsync(browser, saved, random) : null;

            case Op.Finalize:
            {
                // 確定に要る欄（4欄・訂正の理由・指導の時間と形）を保存してから確定する
                if (Pick(mine.Where(r => r.Live is not null)) is not { } r) return null;
                var revision = (int)(await OkAsync(await SaveLiveAsync(browser, r, random)))["revision"]!;
                return await browser.PostAsync($"{root}/{r.Id}/finalize", OnDraft(r.PatientId, r.Encounter, revision, r.Live!.Version, r.Live.Attempt));
            }

            case Op.StartCorrection:
                return Pick(mine.Where(r => r is { LatestVersion: not null, Voided: false })) is { } corrected
                    ? await browser.PostAsync($"{root}/{corrected.Id}/corrections", new JsonObject
                    {
                        ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = corrected.PatientId, ["encounterId"] = corrected.Encounter, ["baseVersionId"] = corrected.LatestVersion,
                    })
                    : null;

            case Op.Addendum: // 追記は、ほかの医師の記録にも書ける
                return !dietitian && Pick(records.Where(r => r is { Type: Soap, LatestVersion: not null, Voided: false })) is { } original
                    ? await CreateAddendumAsync(browser, original.Id, original.PatientId, original.Encounter, original.LatestVersion!)
                    : null;

            case Op.Discard:
            {
                if (Pick(mine.Where(r => r.Live is not null)) is not { } r) return null;
                var body = OnDraft(r.PatientId, r.Encounter, r.Live!.Revision, r.Live.Version, r.Live.Attempt);
                body.Remove("requestId");
                body["reason"] = "架空の理由";
                return await browser.PostAsync($"{root}/{r.Id}/discard", body);
            }

            case Op.Void:
                return Pick(mine.Where(r => r is { LatestVersion: not null, Voided: false })) is { } voided
                    ? await browser.PostAsync($"{root}/{voided.Id}/void", new JsonObject
                    {
                        ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = voided.PatientId, ["encounterId"] = voided.Encounter, ["versionId"] = voided.LatestVersion, ["reason"] = "架空の理由",
                    })
                    : null;

            default:
                throw new ArgumentOutOfRangeException(nameof(op), op, null);
        }
    }

    private async Task<HttpResponseMessage> SaveLiveAsync(Browser browser, RecordState record, Random random)
    {
        var live = record.Live!;
        var text = $"架空の書きかけ{random.Next(1000)}";
        var reason = live.Version > 1 ? "架空の理由" : null;
        if (record.Type == Nutrition)
            return await SaveNutritionAsync(browser, record.Id, await NutritionSaveBodyAsync(record.PatientId, record.Encounter, live.Revision, live.Version, live.Attempt, text, reason: reason));
        var body = record.Type == Addendum
            ? AddendumSaveBody(record.PatientId, record.Encounter, live.Revision, text, versionNumber: live.Version, attemptNumber: live.Attempt)
            : SaveBody(record.PatientId, record.Encounter, live.Revision, text, text, text, text, await AcceptedAtInDbAsync(record.Encounter), live.Version, live.Attempt);
        if (reason is not null) body["correctionReason"] = reason;
        return await SaveAsync(browser, record.Id, body);
    }

    private async Task<string?> ProblemAsync(World w, Person1599[] people, List<(string Id, Patient Patient)> encounters)
    {
        foreach (var person in people)
        {
            var expected = new List<string>();
            foreach (var (encounter, _) in encounters)
            {
                var read = await OkAsync(await person.Browser.GetAsync($"{Enc}/{encounter}/{(person == w.D ? "nutrition-records" : "records")}"));
                expected.AddRange(read["myDrafts"]!.AsArray().Select(d => $"{d!["recordId"]} v{d["versionNumber"]} {read["patientId"]}"));
            }

            var (json, _) = await ReadListAsync(person.Browser, Mine);
            var actual = json["items"]!.AsArray().Select(r => $"{r!["recordId"]} v{r["versionNumber"]} {r["patient"]!["patientId"]}");
            if (!expected.Order(StringComparer.Ordinal).SequenceEqual(actual.Order(StringComparer.Ordinal))) return $"(a) {person.Staff.User.UserId} の一覧が、受付ごとの読みの myDrafts と違う";
            if ((int)json["total"]! != expected.Count || await CountOfAsync(person.Browser) != expected.Count) return $"(b) {person.Staff.User.UserId} の件数が、行の数と違う";
        }

        var numbers = new[] { w.P1, w.P1b }.ToDictionary(p => p.Id, p => p.Number);
        var (all, _) = await ReadListAsync(w.Admin.Browser, All);
        var rows = all["items"]!.AsArray().Select(r => $"{r!["recordId"]} v{r["versionNumber"]} {r["patientNumber"]} {r["author"]!["staffId"]}");
        var live = (await LiveDraftsInDbAsync(w.Tenant)).Select(d => $"{d.RecordId} v{d.Version} {numbers[d.PatientId]} {d.Author}");
        return live.SequenceEqual(rows) ? null : "(c) 全職員の分が、生きている下書きの全部（診療の日時の順）と違う";
    }

    private async Task<List<RecordState>> RecordsInDbAsync(TestTenant tenant)
    {
        var live = (await LiveDraftsInDbAsync(tenant)).ToDictionary(d => d.RecordId);
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT r.id::text, r.encounter_id::text, r.patient_id::text, r.record_type, r.author,
              (SELECT v.id::text FROM records.record_version v WHERE v.record_id = r.id ORDER BY v.version_number DESC LIMIT 1),
              EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.record_id = r.id)
            FROM records.clinical_record r WHERE r.tenant_id = @t ORDER BY r.created_at, r.id
            """, connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        var rows = new List<RecordState>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new RecordState(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetGuid(4),
                reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetBoolean(6), live.GetValueOrDefault(reader.GetString(0))));
        }

        return rows;
    }
}
