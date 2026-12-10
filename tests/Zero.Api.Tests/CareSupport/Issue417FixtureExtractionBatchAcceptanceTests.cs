using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Zero.CareSupport.Fhir;
using static Zero.Api.Tests.CareSupport.Issue417Ledger;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 抽出の読みをまとめる束（#417 順2、リスクA）の受入試験のうち、架空の連携元（種類 fixture）で抽出を動かすもの。
/// 実装より先に、実装者とは別に qa が書いた（設計メモ docs/specs/fhir-read-batch.md v0.2 の 8.3・8.4、13.1 の T-BB7・T-BB8、AC9。H10・hazards.md HZ-208）。
/// fixture では、本体では作れない読めない状態（Ambiguous・Malformed・Inactive・Deceased）も台帳に混ぜられる。
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す。PR 本文にも書いた）：
/// S1 T-BB8 の「試験用の連携元の実装」を抽出に差し込む口。設計メモは差し込み方を決めていない（今の CareSourceResolver は fixture と zero の連携元を自分で作り、
///    試験から差し替える口がない）。この試験は、DI に <c>Func&lt;IClinicalSource, IClinicalSource&gt;</c>（連携元の包み）が登録されていれば、
///    CareSourceResolver が作った連携元をそれで包んで抽出に渡す、と推測した。別の形にするなら、ここ（ConfigureHost と TamperingSource）だけを直す。
/// 架空のデータだけ（「架空　患者S02」、番号 P-xxxx、system は example.invalid）。
/// </summary>
[Trait("Issue", "417")]
public sealed class Issue417FixtureExtractionBatchAcceptanceTests : CareTestBase
{
    private readonly TamperControl _tamper = new();

    /// <summary>T-BB8 の試験用の連携元の操作。</summary>
    internal sealed class TamperControl
    {
        public string? Mode { get; set; }

        public int Applied;
    }

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureTestServices(services =>
            services.AddSingleton<Func<IClinicalSource, IClinicalSource>>(inner => TamperingSource.Wrap(inner, _tamper))); // 推測 S1
    }

    /// <summary>
    /// 台帳を架空の連携元に作る。読める患者：受診あり（10日前の終了した受診）・受診なし・先の予定あり（10日後の予約）。
    /// 読めない患者：NotFound（連携元にいない）、KeySystemMismatch（台帳の鍵の system が構成と違う）、Ambiguous（同じ番号の患者が2人）、
    /// Malformed（予定の業務上の識別子が参照の形に合わない）、Inactive（active=false）、Deceased（死亡）。条件は C2=42日。
    /// </summary>
    private async Task<Ctx> SeedFixtureLedgerAsync(IReadOnlyList<Kind> kinds)
    {
        var c = await SetUpCareAsync();
        var d0 = Today();
        var resources = new List<JsonObject>();
        var keys = new List<(string, string)>();
        for (var i = 0; i < kinds.Count; i++)
        {
            var number = $"P-{i + 1:D4}";
            var id = $"pt-{i + 1}";
            keys.Add((kinds[i] == Kind.KeySystemMismatch ? OtherSystem : PatientSystem, number));
            switch (kinds[i])
            {
                case Kind.ReadableVisit:
                    resources.Add(PatientResource(id, number));
                    resources.Add(EncounterResource($"enc-{i + 1}", id, "finished", d0.AddDays(-10)));
                    break;
                case Kind.ReadableNoVisit:
                    resources.Add(PatientResource(id, number));
                    break;
                case Kind.ReadableFuture:
                    resources.Add(PatientResource(id, number));
                    resources.Add(AppointmentResource($"ap-{i + 1}", id, "booked", d0.AddDays(10)));
                    break;
                case Kind.NotFound:
                    break;
                case Kind.KeySystemMismatch:
                    resources.Add(PatientResource(id, number)); // 連携元にはいるが、台帳の鍵の system が違う
                    break;
                case Kind.Ambiguous:
                    resources.Add(PatientResource(id + "a", number));
                    resources.Add(PatientResource(id + "b", number));
                    break;
                case Kind.Malformed:
                    resources.Add(PatientResource(id, number));
                    resources.Add(AppointmentResource($"ap-{i + 1}", id, "noshow", d0.AddDays(-5), identifier: $"APPT/2026/{i + 1}"));
                    break;
                case Kind.Inactive:
                    resources.Add(PatientResource(id, number, active: false));
                    break;
                case Kind.Deceased:
                    resources.Add(PatientResource(id, number, deceased: true));
                    break;
            }
        }

        await PutSourceAsync(c, [.. resources]);
        // 連携元の患者はどれも PatientResource の既定の生年月日（登録のときに確かめた日）
        await InsertEnrollmentsAsync(Root.Database.AdminConnectionString, c.Tenant.Id, c.NurseA.StaffId, keys, keys.Select(_ => new DateOnly(1975, 6, 15)).ToList(), Ct);
        await UseC2Async(c);
        return c;
    }

    // ---------- T-BB7（AC9。H10・HZ-208）：束の境目に読めない患者を混ぜても、登録ごとの結果は1人ずつ読んだときと同じ ----------

    [Fact]
    [Trait("Req", "T-BB7")]
    [Trait("Req", "AC9")]
    public async Task AC9_T_BB7_fixture_all_six_unreadable_states_at_batch_boundaries_do_not_shift_results_between_enrollments()
    {
        var kinds = Fixed(AllUnreadable);
        var c = await SeedFixtureLedgerAsync(kinds);

        Assert.Equal(HttpStatusCode.OK, (await ExtractAsync(c)).StatusCode);

        AssertMatches(kinds, await ActualAsync(Root.Database.AdminConnectionString, c.Tenant.Id, Ct), "T-BB7 fixture 決まった並び");
        Assert.Equal(0, _tamper.Applied);
    }

    [Theory]
    [InlineData(41711)]
    [InlineData(41712)]
    [InlineData(41713)]
    [Trait("Req", "T-BB7")]
    [Trait("Req", "AC9")]
    public async Task AC9_T_BB7_fixture_seeded_ledger_results_equal_one_by_one_reads(int seed)
    {
        var kinds = Seeded(seed, AllUnreadable);
        var c = await SeedFixtureLedgerAsync(kinds);

        Assert.Equal(HttpStatusCode.OK, (await ExtractAsync(c)).StatusCode);

        AssertMatches(kinds, await ActualAsync(Root.Database.AdminConnectionString, c.Tenant.Id, Ct), $"T-BB7 fixture 種 {seed}");
    }

    // ---------- T-BB8（H10・HZ-208、8.4 の (2)、8.3 の件数の不変条件） ----------

    public static TheoryData<string> Tampers =>
    [
        "lookup-key-of-neighbour", // FindPatientsAsync の結果の1つが、隣の登録の鍵に答えたと言う
        "lookup-swap",             // FindPatientsAsync の結果の2つの並びが入れ替わる（数は合う）
        "lookup-drop",             // FindPatientsAsync の結果が1つ少ない（8.3 の件数の不変条件）
        "history-patient-of-neighbour", // ReadHistoriesAsync の結果の1つが、隣の患者の handle を持つ
        "history-swap",            // ReadHistoriesAsync の結果の2つの並びが入れ替わる（数は合う）
        "history-drop",            // ReadHistoriesAsync の結果が1つ少ない
    ];

    [Theory]
    [MemberData(nameof(Tampers))]
    [Trait("Req", "T-BB8")]
    [Trait("Req", "AC9")]
    public async Task AC9_T_BB8_results_answering_a_different_enrollment_make_the_extraction_source_failed_and_change_nothing(string mode)
    {
        // 受診あり／なしが交互の6人。1回目は正しく抽出して、作業と登録の状態を作る。
        Kind[] kinds = [Kind.ReadableVisit, Kind.ReadableNoVisit, Kind.ReadableVisit, Kind.ReadableNoVisit, Kind.ReadableVisit, Kind.ReadableNoVisit];
        var c = await SeedFixtureLedgerAsync(kinds);
        Assert.Equal(HttpStatusCode.OK, (await ExtractAsync(c)).StatusCode);
        AssertMatches(kinds, await ActualAsync(Root.Database.AdminConnectionString, c.Tenant.Id, Ct), "T-BB8 の前の抽出");

        // 2人目（拾われた）に受診を足す。正しく読めば、その作業の印が変わる。
        AdvanceDays(1);
        await PutSourceAsync(c, EncounterResource("enc-2-new", "pt-2", "finished", Today()));
        var before = await SnapshotAsync(Root.Database.AdminConnectionString, c.Tenant.Id, Ct);
        var runs = await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t", ("t", c.Tenant.Id));

        _tamper.Mode = mode;
        var response = await ExtractAsync(c);
        _tamper.Mode = null;

        Assert.True(_tamper.Applied > 0, "試験用の連携元が抽出に差し込まれていない（推測 S1）。結果を偽れないので、8.4 の (2) の照らしを確かめられない");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("source_failed", await Db("SELECT outcome FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
        Assert.Equal(runs + 1, await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t", ("t", c.Tenant.Id)));
        Assert.Equal(before, await SnapshotAsync(Root.Database.AdminConnectionString, c.Tenant.Id, Ct));

        // 対照：偽らなければ、同じデータで状態が変わる
        Assert.Equal(HttpStatusCode.OK, (await ExtractAsync(c)).StatusCode);
        Assert.NotEqual(before, await SnapshotAsync(Root.Database.AdminConnectionString, c.Tenant.Id, Ct));
    }

    /// <summary>
    /// 試験用の連携元（T-BB8）。中の連携元に読みを任せ、束の読みの結果だけを Mode のとおりに偽る。束の読みはまだ口にないので、
    /// DispatchProxy で IClinicalSource のどのメソッドも中へ渡し、名前で見分ける。
    /// </summary>
    public class TamperingSource : DispatchProxy
    {
        private IClinicalSource _inner = null!;
        private TamperControl _control = null!;

        internal static IClinicalSource Wrap(IClinicalSource inner, TamperControl control)
        {
            var proxy = Create<IClinicalSource, TamperingSource>();
            var self = (TamperingSource)(object)proxy;
            self._inner = inner;
            self._control = control;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            object? result;
            try
            {
                result = targetMethod!.Invoke(_inner, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }

            var mode = _control.Mode;
            var isLookup = targetMethod.Name == "FindPatientsAsync" && mode?.StartsWith("lookup-", StringComparison.Ordinal) == true;
            var isHistory = targetMethod.Name == "ReadHistoriesAsync" && mode?.StartsWith("history-", StringComparison.Ordinal) == true;
            if (result is null || !(isLookup || isHistory))
            {
                return result;
            }

            var elementType = targetMethod.ReturnType.GetGenericArguments()[0].GetGenericArguments()[0];
            return Issue417SourceBatchReflection.TamperTask(result, elementType, list =>
            {
                if (list.Count < 3) return list;
                Interlocked.Increment(ref _control.Applied);
                var changed = list.ToList();
                const int k = 1;
                var property = isLookup ? "Key" : "Patient";
                switch (mode!.Split('-', 2)[1])
                {
                    case "key-of-neighbour" or "patient-of-neighbour":
                        changed[k] = Issue417SourceBatchReflection.With(changed[k], property, changed[k + 1].GetType().GetProperty(property)!.GetValue(changed[k + 1])!);
                        break;
                    case "swap":
                        (changed[k], changed[k + 1]) = (changed[k + 1], changed[k]);
                        break;
                    case "drop":
                        changed.RemoveAt(k);
                        break;
                }

                return changed;
            });
        }
    }
}
