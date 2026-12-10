using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.CareSupport;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;
using Zero.Contracts.FhirRead;
using static Zero.Api.Tests.CareSupport.Issue417Ledger;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 抽出の読みをまとめる束（#417 順2、リスクA）の受入試験のうち、連携元を本体そのもの（種類 zero）にして抽出を動かすもの。
/// 実装より先に、実装者とは別に qa が書いた（設計メモ docs/specs/fhir-read-batch.md v0.2 の 8.1〜8.4、13.1 の T-BB1・T-BB2・T-BB4・T-BB5・T-BB7、AC1・AC4・AC9）。
/// 本体の口 IFhirReadPort を、試験の包み（<see cref="ControlledFhirPort"/>）に差し替え、呼び出しを数え、指定した束だけを失敗・遅延させる。
/// 患者は本体の患者の API で登録し、受診・予約は管理用の接続で入れる（Issue308ZeroSourceTests と同じく、DB の時計と試験の時計は別なので、日付は試験の時計の「今日」から置く）。
/// 台帳の登録は管理用の接続で入れる（読めない患者は登録の前の確かめを通らないため。Issue417Ledger）。
/// 設計メモが決めていなくて推測した点：
/// S3 抽出の読み全体の時間の上限（30秒）は、実際の時間で数える（試験の時計 FakeClock はタイマーを持たない）。T-BB5 は2つ目の束で最長60秒待ち、その間に取り消されることを確かめる。
/// 架空のデータだけ（「架空　太郎」、医療機関「架空第一クリニック」）。
/// </summary>
[Trait("Issue", "417")]
public sealed class Issue417ZeroExtractionBatchAcceptanceTests : FhirApiTestBase
{
    private const string Care = "/api/care";
    private const string CompareProbe = "/api/test-care/source-compare";

    private readonly PortControl _control = new();

    /// <summary>口の包みの操作（試験ごと）。</summary>
    internal sealed class PortControl
    {
        private int _batchCalls;
        private int _singleCalls;

        public int BatchCalls => _batchCalls;

        public int SingleCalls => _singleCalls;

        public ConcurrentQueue<int> BatchSizes { get; } = new();

        /// <summary>束の呼び出し（1から数える）の前に呼ぶ。応答を返せば、本体を呼ばずにそれを返す。</summary>
        public Func<int, IReadOnlyList<FhirReadRequest>, CancellationToken, Task<FhirReadResponse?>>? Before { get; set; }

        /// <summary>束の本体の応答を差し替える。</summary>
        public Func<int, FhirReadResponse, FhirReadResponse>? After { get; set; }

        public int NextBatch() => Interlocked.Increment(ref _batchCalls);

        public void CountSingle() => Interlocked.Increment(ref _singleCalls);

        public void Reset()
        {
            _batchCalls = 0;
            _singleCalls = 0;
            BatchSizes.Clear();
            Before = null;
            After = null;
        }
    }

    internal sealed class ControlledFhirPort(IFhirReadPort inner, PortControl control) : IFhirReadPort
    {
        public Task<FhirReadResponse> ReadAsync(FhirReadRequest request, CancellationToken cancellationToken)
        {
            control.CountSingle();
            return inner.ReadAsync(request, cancellationToken);
        }

        public async Task<FhirReadResponse> ReadBatchAsync(IReadOnlyList<FhirReadRequest> entries, CancellationToken cancellationToken)
        {
            var n = control.NextBatch();
            control.BatchSizes.Enqueue(entries.Count);
            if (control.Before is { } before && await before(n, entries, cancellationToken) is { } replaced)
            {
                return replaced;
            }

            var response = await inner.ReadBatchAsync(entries, cancellationToken);
            return control.After is { } after ? after(n, response) : response;
        }
    }

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("CareSupport:Sources:kakuu-01:Kind", "zero");
        builder.ConfigureTestServices(services =>
        {
            var original = services.Last(d => d.ServiceType == typeof(IFhirReadPort));
            services.Remove(original);
            services.Add(new ServiceDescriptor(typeof(IFhirReadPort), provider =>
            {
                var inner = (IFhirReadPort)(original.ImplementationInstance
                    ?? original.ImplementationFactory?.Invoke(provider)
                    ?? ActivatorUtilities.CreateInstance(provider, original.ImplementationType!));
                return new ControlledFhirPort(inner, _control);
            }, original.Lifetime));
            services.AddSingleton<IStartupFilter>(new CompareProbeFilter());
        });
    }

    private DateOnly CareToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);

    /// <summary>i 番目の架空の患者。カナを人ごとに変える（同じ読みの患者の確認を通らずに続けて登録するため）。</summary>
    private static JsonObject UniquePerson(int i)
    {
        var body = Person(i);
        body["nameKana"] = "カクウ　" + string.Concat(i.ToString(System.Globalization.CultureInfo.InvariantCulture).Select(c => "アイウエオカキクケコ"[c - '0']));
        return body;
    }

    /// <summary>
    /// 台帳を本体に作る：読める患者は本体の患者として登録し、受診あり（10日前の受付）・先の予定あり（10日後の予約）を置く。
    /// 読めない患者は、本体にいない番号（NotFound）と、別の system の鍵（KeySystemMismatch）。台帳の登録を並びの順に入れ、条件は C2=42日。
    /// </summary>
    private async Task<Setup> SeedZeroLedgerAsync(IReadOnlyList<Kind> kinds) => (await SeedZeroLedgerWithIdsAsync(kinds)).Setup;

    /// <summary><see cref="SeedZeroLedgerAsync"/> と同じ。並びの位置ごとの本体の患者ID（読めない患者は null）も返す。</summary>
    private async Task<(Setup Setup, List<Guid?> PatientIds)> SeedZeroLedgerWithIdsAsync(IReadOnlyList<Kind> kinds)
    {
        var s = await SetUpReceptionAsync();
        var staffs = await CareStaffsAsync(s);
        var d0 = CareToday();
        var keys = new List<(string, string)>();
        var visits = new List<Guid>();
        var ids = new List<Guid?>();
        var births = new List<DateOnly>(); // 登録のときに確かめた生年月日（本人の照らしの値。#587）。本体にいない患者は照らしの前に読めないので、どの日でもよい
        for (var i = 0; i < kinds.Count; i++)
        {
            switch (kinds[i])
            {
                case Kind.NotFound:
                    keys.Add((PatientNumberSystem, $"90{i:D6}"));
                    ids.Add(null);
                    births.Add(new DateOnly(1975, 6, 15));
                    break;
                case Kind.KeySystemMismatch:
                    keys.Add((OtherSystem, $"M-{i:D4}"));
                    ids.Add(null);
                    births.Add(new DateOnly(1975, 6, 15));
                    break;
                case Kind.ReadableVisit or Kind.ReadableNoVisit or Kind.ReadableFuture:
                {
                    var person = UniquePerson(i + 1);
                    var p = await RegisterOkAsync(s.Clerk, person);
                    keys.Add((PatientNumberSystem, p.Number));
                    births.Add(DateOnly.Parse((string)person["birthDate"]!, System.Globalization.CultureInfo.InvariantCulture));
                    ids.Add(Guid.Parse(p.Id));
                    if (kinds[i] == Kind.ReadableVisit) visits.Add(Guid.Parse(p.Id));
                    if (kinds[i] == Kind.ReadableFuture) await SeedBookedAsync(s, p.Id, d0.AddDays(10), "10:00");
                    break;
                }

                default:
                    throw new InvalidOperationException($"本体では作れない状態：{kinds[i]}");
            }
        }

        await SeedVisitsAsync(s, visits, d0.AddDays(-10));
        await InsertEnrollmentsAsync(Root.Database.AdminConnectionString, s.Tenant.Id, s.ClerkStaffId, keys, births, Ct);
        var response = await staffs.Admin.SendAsync(HttpMethod.Put, "/api/settings/care.extraction.since_last_visit_days", new JsonObject
        {
            ["value"] = new JsonObject { ["days"] = 42 }, ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "試験の設定",
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (s, ids);
    }

    /// <summary>患者ごとに、その日の受付（受付済＝FHIR の arrived。数える受診）を1件ずつ入れる。visit-flow.md 5.1 の列のとおり。</summary>
    private async Task SeedVisitsAsync(Setup s, List<Guid> patients, DateOnly day)
    {
        if (patients.Count == 0) return;
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("""
            WITH ids AS (SELECT gen_random_uuid() AS id, p FROM unnest(@patients::uuid[]) p),
            e AS (INSERT INTO reception.encounter (id, tenant_id, patient_id, service_date, accepted_at, accepted_by, department_id, attending_physician, visit_kind, identity_link_acknowledged, create_request_id)
                  SELECT id, @t, p, @d, @at, @by, @dep, @ph, 'return', false, gen_random_uuid() FROM ids RETURNING id),
            c AS (INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, changed_by)
                  SELECT gen_random_uuid(), @t, id, 1, NULL, 'accepted', 'accepted', @by FROM e RETURNING encounter_id)
            INSERT INTO reception.encounter_state (tenant_id, encounter_id, status, last_sequence, updated_at)
            SELECT @t, encounter_id, 'accepted', 1, now() FROM c
            """, connection, tx);
        command.Parameters.AddWithValue("patients", patients.ToArray());
        command.Parameters.AddWithValue("t", s.Tenant.Id);
        command.Parameters.AddWithValue("d", day);
        command.Parameters.AddWithValue("at", new DateTimeOffset(day.ToDateTime(new TimeOnly(9, 0)), TimeSpan.FromHours(9)).ToUniversalTime());
        command.Parameters.AddWithValue("by", s.ClerkStaffId);
        command.Parameters.AddWithValue("dep", s.Internal);
        command.Parameters.AddWithValue("ph", s.PhysicianStaff.StaffId);
        await command.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
    }

    private static Task<HttpResponseMessage> ExtractAsync(Setup s) => s.Clerk.PostAsync($"{Care}/extraction-runs");

    private async Task<string?> LastRunOutcomeAsync(Setup s) =>
        (string?)await ScalarAdminAsync("SELECT outcome FROM care.extraction_run WHERE tenant_id = @t ORDER BY run_at DESC LIMIT 1", ("t", s.Tenant.Id));

    private Task<long> RunCountAsync(Setup s) => CountAsync("SELECT count(*) FROM care.extraction_run WHERE tenant_id = @t", ("t", s.Tenant.Id));

    private static List<Kind> AllReadable(int count = 205) => Enumerable.Range(0, count).Select(i => ReadableKinds[i % ReadableKinds.Length]).ToList();

    // ---------- T-BB1（AC1）：束だけで読み、回数は 2×⌈205/100⌉ = 6 ----------

    [Fact]
    [Trait("Req", "T-BB1")]
    [Trait("Req", "AC1")]
    public async Task AC1_T_BB1_extraction_of_205_patients_on_the_zero_source_completes_with_six_batch_calls_and_no_single_reads()
    {
        var kinds = AllReadable();
        var s = await SeedZeroLedgerAsync(kinds);
        _control.Reset();

        var response = await ExtractAsync(s);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("completed", await LastRunOutcomeAsync(s));
        Assert.Equal(6, _control.BatchCalls);
        Assert.Equal(0, _control.SingleCalls);
        Assert.All(_control.BatchSizes, n => Assert.InRange(n, 1, 200));
        AssertMatches(kinds, await ActualAsync(Root.Database.AdminConnectionString, s.Tenant.Id, Ct), "T-BB1");
    }

    // ---------- T-BB7（AC9。H10・HZ-208）：束の境目に読めない患者を混ぜても、登録ごとの結果は1人ずつ読んだときと同じ ----------

    [Fact]
    [Trait("Req", "T-BB7")]
    [Trait("Req", "AC9")]
    public async Task AC9_T_BB7_zero_source_unreadable_patients_at_batch_boundaries_do_not_shift_results_between_enrollments()
    {
        var kinds = Fixed(ZeroUnreadable);
        var s = await SeedZeroLedgerAsync(kinds);
        _control.Reset();

        Assert.Equal(HttpStatusCode.OK, (await ExtractAsync(s)).StatusCode);

        AssertMatches(kinds, await ActualAsync(Root.Database.AdminConnectionString, s.Tenant.Id, Ct), "T-BB7 zero 決まった並び");
        Assert.Equal(0, _control.SingleCalls);
    }

    [Theory]
    [InlineData(41701)]
    [Trait("Req", "T-BB7")]
    [Trait("Req", "AC9")]
    public async Task AC9_T_BB7_zero_source_seeded_ledger_results_equal_one_by_one_reads(int seed)
    {
        var kinds = Seeded(seed, ZeroUnreadable);
        var s = await SeedZeroLedgerAsync(kinds);

        Assert.Equal(HttpStatusCode.OK, (await ExtractAsync(s)).StatusCode);

        AssertMatches(kinds, await ActualAsync(Root.Database.AdminConnectionString, s.Tenant.Id, Ct), $"T-BB7 zero 種 {seed}");
    }

    // ---------- T-BB4（AC4）：束の1つが失敗すると、全部か無しか ----------

    [Fact]
    [Trait("Req", "T-BB4")]
    [Trait("Req", "AC4")]
    public async Task AC4_T_BB4_when_one_of_three_batches_fails_the_extraction_is_source_failed_and_nothing_changes()
    {
        var kinds = AllReadable();
        var (s, ids) = await SeedZeroLedgerWithIdsAsync(kinds);
        Assert.Equal(HttpStatusCode.OK, (await ExtractAsync(s)).StatusCode); // 前の状態を作る（作業と登録の状態がある）

        // 拾われた患者（受診なし）のうち30人に、今日の受診を足す。成功すれば作業の印と登録の last_run_id が変わる状態にしておく。
        var noVisit = Enumerable.Range(0, kinds.Count).Where(i => kinds[i] == Kind.ReadableNoVisit).Take(30).Select(i => ids[i]!.Value).ToList();
        await SeedVisitsAsync(s, noVisit, CareToday());
        var before = await SnapshotAsync(Root.Database.AdminConnectionString, s.Tenant.Id, Ct);

        // 束の並び：1〜3 が患者の引き（100・100・5人）、4〜6 が履歴（100・100・5人）。2つ目の束を落とす。
        var variants = new (string Label, Action Arrange)[]
        {
            ("患者の引きの2つ目の束が 503", () => _control.Before = (n, _, _) => Task.FromResult(n == 2 ? new FhirReadResponse(503, """{"resourceType":"OperationOutcome","issue":[{"severity":"error","code":"transient"}]}""") : null)),
            ("履歴の2つ目の束が 503", () => _control.Before = (n, _, _) => Task.FromResult(n == 5 ? new FhirReadResponse(503, """{"resourceType":"OperationOutcome","issue":[{"severity":"error","code":"transient"}]}""") : null)),
            ("履歴の2つ目の束の entry の1つが 422", () => _control.After = (n, r) => n == 5 ? WithEntry422(r, 7) : r),
        };
        foreach (var (label, arrange) in variants)
        {
            _control.Reset();
            arrange();
            var runs = await RunCountAsync(s);

            var response = await ExtractAsync(s);

            Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{label}：抽出が {(int)response.StatusCode}（503 でない）");
            Assert.Equal("source_failed", await LastRunOutcomeAsync(s));
            Assert.Equal(runs + 1, await RunCountAsync(s));
            Assert.True(before == await SnapshotAsync(Root.Database.AdminConnectionString, s.Tenant.Id, Ct), $"{label}：登録の状態・作業・作業の印が変わった");
        }

        // 対照：失敗させなければ、同じデータで状態が変わる（上の「変わらない」が、もともと変わらない場面で通っていないことの確かめ）
        _control.Reset();
        Assert.Equal(HttpStatusCode.OK, (await ExtractAsync(s)).StatusCode);
        Assert.NotEqual(before, await SnapshotAsync(Root.Database.AdminConnectionString, s.Tenant.Id, Ct));
    }

    /// <summary>束の応答の index 番目の entry を 422（件数の上限）に差し替える。</summary>
    private static FhirReadResponse WithEntry422(FhirReadResponse response, int index)
    {
        if (response.StatusCode != 200) return response;
        var node = JsonNode.Parse(response.Json)!;
        node["entry"]![index] = new JsonObject
        {
            ["response"] = new JsonObject
            {
                ["status"] = "422 Unprocessable Entity",
                ["outcome"] = new JsonObject { ["resourceType"] = "OperationOutcome", ["issue"] = new JsonArray(new JsonObject { ["severity"] = "error", ["code"] = "too-costly" }) },
            },
        };
        return new FhirReadResponse(200, node.ToJsonString());
    }

    // ---------- T-BB5（8.3）：読み全体の時間の上限を超えたら source_failed、途中の結果を書かない ----------

    [Fact]
    [Trait("Req", "T-BB5")]
    [Trait("Req", "AC4")]
    public async Task AC4_T_BB5_when_the_whole_read_exceeds_its_deadline_at_the_second_batch_the_extraction_is_source_failed_and_writes_nothing()
    {
        var s = await SeedZeroLedgerAsync(AllReadable());
        var before = await SnapshotAsync(Root.Database.AdminConnectionString, s.Tenant.Id, Ct);
        var cancelledInBatch = false;
        _control.Reset();
        _control.Before = async (n, _, ct) =>
        {
            if (n != 2) return null;
            Clock.Advance(TimeSpan.FromSeconds(31)); // 試験の時計で上限を超えさせる（上限を試験の時計で数える実装のため）
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(60), ct); // 実際の時間で数える実装なら、30秒で取り消される（推測 S3）
            }
            catch (OperationCanceledException)
            {
                cancelledInBatch = true;
                throw;
            }

            return null; // 60秒たっても取り消されなければ、そのまま読ませる（下の確かめで落ちる）
        };

        var response = await ExtractAsync(s);

        Assert.True(cancelledInBatch, "抽出の読み全体の時間の上限（30秒）で、2つ目の束の読みが取り消されなかった");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("source_failed", await LastRunOutcomeAsync(s));
        Assert.Equal(before, await SnapshotAsync(Root.Database.AdminConnectionString, s.Tenant.Id, Ct));
        Assert.Equal(2, _control.BatchCalls); // 上限を超えた後に、次の束を読みに行かない
    }

    // ---------- T-BB2（zero）：束の結果は1人ずつの読みの結果と同じ ----------

    [Fact]
    [Trait("Req", "T-BB2")]
    public async Task T_BB2_zero_source_batch_reads_equal_one_by_one_reads_for_the_same_data()
    {
        var kinds = Fixed(ZeroUnreadable, 30);
        var s = await SeedZeroLedgerAsync(kinds);
        var keys = new List<JsonObject>();
        await using (var connection = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("SELECT patient_key_system, patient_key_value FROM care.enrollment WHERE tenant_id = @t ORDER BY started_at", connection);
            command.Parameters.AddWithValue("t", s.Tenant.Id);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct)) keys.Add(new JsonObject { ["system"] = reader.GetString(0), ["value"] = reader.GetString(1) });
        }

        var response = await s.Clerk.PostAsync(CompareProbe, new JsonObject
        {
            ["keys"] = new JsonArray(keys.Select(k => (JsonNode?)k).ToArray()),
            ["since"] = CareToday().AddDays(-ExtractionRules.LookbackDays).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        Assert.True(json["error"] is null, $"比べ口で例外：{(string?)json["error"]}");
        var oneByOne = json["oneByOne"]!.AsArray().Select(x => (string)x!).ToList();
        var batch = json["batch"]!.AsArray().Select(x => (string)x!).ToList();
        Assert.Equal(oneByOne.Count, batch.Count);
        for (var i = 0; i < oneByOne.Count; i++) Assert.True(oneByOne[i] == batch[i], $"{i} 番目が違う。束：{batch[i]} / 1人ずつ：{oneByOne[i]}");
    }

    private sealed class CompareProbeFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapPost(CompareProbe, CompareAsync));
        };

        /// <summary>認証したセッションの要求のスコープの中で、本体の口から FhirRestClinicalSource を作り、束と1人ずつの読みを比べる（T-BB2）。</summary>
        private static async Task<IResult> CompareAsync(HttpContext http, JsonElement body, CancellationToken ct)
        {
            try
            {
                var port = http.RequestServices.GetRequiredService<IFhirReadPort>();
                var source = new FhirRestClinicalSource(port, PatientNumberSystem);
                var keys = body.GetProperty("keys").EnumerateArray()
                    .Select(k => SourcePatientKey.FromStored(k.GetProperty("system").GetString()!, k.GetProperty("value").GetString()!)).ToList();
                var since = DateOnly.Parse(body.GetProperty("since").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                var (oneByOne, batch) = await CompareBatchWithOneByOneAsync(source, keys, since, ct);
                return Results.Ok(new { oneByOne, batch });
            }
            catch (Exception ex)
            {
                return Results.Ok(new { error = ex.GetType().Name + "：" + ex.Message });
            }
        }
    }
}
