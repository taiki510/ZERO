using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.CareSupport.Fhir;
using Zero.Contracts.FhirRead;
using Zero.Modules.Audit;

namespace Zero.Api.Tests.CareSupport;

// 台帳の登録と、登録の前の患者の確かめ（#557、リスクA）の受入試験の共通部分。実装より先に、実装者とは独立に qa が書いた
// （設計メモ docs/specs/care-enrollment.md v0.4、ADR-0062）。土台の違う試験（架空の連携元・本体を連携元にしたもの・書き出し）から同じ手順を使う。
// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す。PR 本文にも書いた）：
// E1 確かめの対象の種類（監査の target_type）は、今と同じ care_source_patient_lookup、登録は care_enrollment。
// E2 確かめの後の拒んだ記録（care.patient_mismatch_rejected）の成否は、今の拒みと同じ denied。3・8 の対象は、4 と同じく確かめの行。
// E3 似た患者がいない登録では、similarAcknowledged を false で送っても通る（6.2 の「必須」は true でなければならない場合だけを言う）。
// 架空のデータだけを使う。

/// <summary>確かめ → 登録の手順。</summary>
internal static class EnrollmentSteps
{
    public const string LookupPath = "/api/care/source-patients/lookup";
    public const string EnrollPath = "/api/care/enrollments";
    public const string SearchPath = "/api/care/enrollments/search";

    public static JsonObject SourceKey(string system, string value) => new() { ["system"] = system, ["value"] = value };

    public static async Task<JsonNode> LookupOkAsync(Browser browser, JsonObject key)
    {
        var response = await browser.PostAsync(LookupPath, new JsonObject { ["patientKey"] = key.DeepClone() });
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"確かめが {(int)response.StatusCode}：{text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>登録に使える確かめ（lookupId がある）。</summary>
    public static async Task<JsonNode> UsableLookupAsync(Browser browser, JsonObject key)
    {
        var lookup = await LookupOkAsync(browser, key);
        Assert.True(Guid.TryParse((string?)lookup["lookupId"], out _), "確かめの応答に lookupId がない（6.1）");
        return lookup;
    }

    public static Guid IdOf(JsonNode lookup) => Guid.Parse((string)lookup["lookupId"]!);

    /// <summary>確かめの応答に出た値だけから、登録の本文を作る（画面と同じ作り方。11.7 の3）。</summary>
    public static JsonObject BodyOf(JsonNode lookup, bool acknowledged = true, Guid? primaryStaff = null)
    {
        var patient = lookup["patient"]!;
        return new JsonObject
        {
            ["lookupId"] = lookup["lookupId"]?.DeepClone(),
            ["patientKey"] = lookup["patientKey"]?.DeepClone(),
            ["confirmedName"] = patient["name"]?.DeepClone(),
            ["confirmedKana"] = patient["kana"]?.DeepClone(),
            ["confirmedBirthDate"] = patient["birthDate"]?.DeepClone(),
            ["confirmedGender"] = patient["gender"]?.DeepClone(),
            ["similarAcknowledged"] = acknowledged,
            ["program"] = "diabetes",
            ["primaryStaffId"] = primaryStaff?.ToString(),
        };
    }

    public static Task<HttpResponseMessage> SendEnrollAsync(Browser browser, JsonObject body) => browser.PostAsync(EnrollPath, body.DeepClone());

    /// <summary>確かめて登録する（成功を確かめる）。登録の ID。</summary>
    public static async Task<Guid> ConfirmAndEnrollAsync(Browser browser, JsonObject key, Guid? primaryStaff = null)
    {
        var response = await SendEnrollAsync(browser, BodyOf(await UsableLookupAsync(browser, key), primaryStaff: primaryStaff));
        return await CreatedIdAsync(response);
    }

    public static async Task<Guid> CreatedIdAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == expected, $"登録が {(int)response.StatusCode}（期待は {(int)expected}）：{text}");
        return Guid.Parse((string)JsonNode.Parse(text)!["enrollmentId"]!);
    }

    /// <summary>拒んだ応答の符号と状態。本文を返す（漏れの照らしに使う）。</summary>
    public static async Task<string> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == status, $"{code} を期待したが {(int)response.StatusCode}：{text}");
        Assert.Equal("urn:zero:problem:" + code, (string?)JsonNode.Parse(text)!["type"]);
        return text;
    }

    /// <summary>JSON の中の、すべての文字の値（項目の名前は除く）。</summary>
    public static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => Strings(p.Value)),
        JsonArray a => a.SelectMany(Strings),
        JsonValue v when v.GetValueKind() == JsonValueKind.String => [v.GetValue<string>()],
        _ => [],
    };

    /// <summary>項目があって null（項目がないことと分ける）。</summary>
    public static void AssertPresentNull(JsonNode node, string name)
    {
        Assert.True(node.AsObject().TryGetPropertyValue(name, out var value), $"応答に {name} がない");
        Assert.True(value is null, $"{name} が null でない：{value?.ToJsonString()}");
    }

    public static void AssertSimilar(JsonNode lookup, int? sameKana, int? sameBirthDate, int? both)
    {
        var similar = lookup["similar"] ?? throw new Xunit.Sdk.XunitException("応答に similar がない（6.1）");
        foreach (var (name, expected) in new[] { ("sameKana", sameKana), ("sameBirthDate", sameBirthDate), ("sameKanaAndBirthDate", both) })
        {
            if (expected is { } n) Assert.True((int?)similar[name] == n, $"{name} が {n} でない：{similar.ToJsonString()}");
            else AssertPresentNull(similar, name);
        }
    }
}

/// <summary>
/// 試験から差し込む振る舞い：連携元の口の呼び出しの前に待つ・失敗させる、本体の読みの口の一部を読めなくする、拒んだ記録を書く瞬間に要求の接続を切る。
/// 何も設定しなければ、どれも素通しする。
/// </summary>
public sealed class Issue557Hooks
{
    /// <summary>連携元の口（IClinicalSource）の呼び出しの前（メソッドの名前）。待てば止まり、例外なら読めない。</summary>
    public Func<string, Task>? BeforeSourceCall { get; set; }

    /// <summary>当たる要求を、本体を呼ばずに 503 にする（束に含まれていても束ごと）。</summary>
    public Func<FhirReadRequest, bool>? FailPort { get; set; }

    /// <summary>true の間、拒んだ記録（care.patient_mismatch_rejected）を渡された瞬間に、その要求を取り消す。</summary>
    public bool AbortWhenRejecting { get; set; }

    /// <summary>取り消した回数（空振りでないことの確かめ）。</summary>
    public int Aborted => _aborted;

    private int _aborted;

    private readonly AsyncLocal<CancellationTokenSource?> _request = new();

    /// <summary>似た患者を数える読み（4節の CountSimilarPatientsAsync）だけを読めなくする。</summary>
    public void FailCounting() => BeforeSourceCall = name =>
        IsCounting(name) ? Task.FromException(new ClinicalSourceUnavailableException("試験：数える読みだけを止めている")) : Task.CompletedTask;

    public static bool IsCounting(string method) => method.StartsWith("Count", StringComparison.Ordinal);

    /// <summary>
    /// 次の1回の「患者の引き」（登録の手順8）を、中の連携元を呼ぶ前に止める。Reached は止まったとき、Release は続けさせる口。ほかの引きは止めない。
    /// 止まった引きは、続けさせた時点の連携元の値を読む。
    /// </summary>
    public (Task Reached, Action Release) HoldNextPatientRead()
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armed = 1;
        BeforeSourceCall = async name =>
        {
            if (IsCounting(name) || !name.StartsWith("FindPatient", StringComparison.Ordinal) || Interlocked.Exchange(ref armed, 0) == 0) return;
            reached.SetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(60));
        };
        return (reached.Task.WaitAsync(TimeSpan.FromSeconds(60)), () => release.TrySetResult());
    }

    public void Install(IWebHostBuilder builder) => builder.ConfigureTestServices(services =>
    {
        services.AddSingleton<Func<IClinicalSource, IClinicalSource>>(inner => SourceProxy.Wrap(inner, this));
        services.AddSingleton<IStartupFilter>(new AbortFilter(this));
        Replace<IAuditRecorder>(services, inner => AuditProxy.Wrap(inner, this));
        Replace<IFhirReadPort>(services, inner => new FailingPort(inner, this));
    });

    private static void Replace<T>(IServiceCollection services, Func<T, T> wrap)
        where T : class
    {
        var original = services.Last(d => d.ServiceType == typeof(T));
        services.Remove(original);
        services.Add(new ServiceDescriptor(typeof(T), provider => wrap((T)(original.ImplementationInstance
            ?? original.ImplementationFactory?.Invoke(provider)
            ?? ActivatorUtilities.CreateInstance(provider, original.ImplementationType!))), original.Lifetime));
    }

    /// <summary>要求ごとに、試験が取り消せる合図を RequestAborted にする（送ってすぐ接続を切ったときと同じ。DenialRecordOnAbortedRequestTests と同じ考え方）。</summary>
    private sealed class AbortFilter(Issue557Hooks hooks) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, inner) =>
            {
                if (!hooks.AbortWhenRejecting)
                {
                    await inner(context);
                    return;
                }

                using var source = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                context.RequestAborted = source.Token;
                hooks._request.Value = source;
                await inner(context);
            });
            next(app);
        };
    }

    public class AuditProxy : DispatchProxy
    {
        private IAuditRecorder _inner = null!;
        private Issue557Hooks _hooks = null!;

        internal static IAuditRecorder Wrap(IAuditRecorder inner, Issue557Hooks hooks)
        {
            var proxy = Create<IAuditRecorder, AuditProxy>();
            ((AuditProxy)(object)proxy)._inner = inner;
            ((AuditProxy)(object)proxy)._hooks = hooks;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (_hooks._request.Value is { } request && args!.OfType<AuditEvent>().Any(e => e.Action == AuditAction.CarePatientMismatchRejected))
            {
                Interlocked.Increment(ref _hooks._aborted);
                request.Cancel();
            }

            return Call(targetMethod!, _inner, args);
        }
    }

    public class SourceProxy : DispatchProxy
    {
        private static readonly MethodInfo AfterMethod = typeof(SourceProxy).GetMethod(nameof(AfterAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
        private IClinicalSource _inner = null!;
        private Issue557Hooks _hooks = null!;

        internal static IClinicalSource Wrap(IClinicalSource inner, Issue557Hooks hooks)
        {
            var proxy = Create<IClinicalSource, SourceProxy>();
            ((SourceProxy)(object)proxy)._inner = inner;
            ((SourceProxy)(object)proxy)._hooks = hooks;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var before = _hooks.BeforeSourceCall?.Invoke(targetMethod!.Name) ?? Task.CompletedTask;
            if (before.IsCompletedSuccessfully) return Call(targetMethod!, _inner, args);
            Func<object?> call = () => Call(targetMethod!, _inner, args);
            return AfterMethod.MakeGenericMethod(targetMethod!.ReturnType.GetGenericArguments()[0]).Invoke(null, [before, call]);
        }

        private static async Task<T> AfterAsync<T>(Task before, Func<object?> call)
        {
            await before;
            return await (Task<T>)call()!;
        }
    }

    private static object? Call(MethodInfo method, object inner, object?[]? args)
    {
        try
        {
            return method.Invoke(inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private sealed class FailingPort(IFhirReadPort inner, Issue557Hooks hooks) : IFhirReadPort
    {
        private static FhirReadResponse Unavailable() =>
            new(503, """{"resourceType":"OperationOutcome","issue":[{"severity":"error","code":"transient"}]}""");

        public Task<FhirReadResponse> ReadAsync(FhirReadRequest request, CancellationToken cancellationToken) =>
            hooks.FailPort?.Invoke(request) == true ? Task.FromResult(Unavailable()) : inner.ReadAsync(request, cancellationToken);

        public Task<FhirReadResponse> ReadBatchAsync(IReadOnlyList<FhirReadRequest> entries, CancellationToken cancellationToken) =>
            hooks.FailPort is { } fail && entries.Any(fail) ? Task.FromResult(Unavailable()) : inner.ReadBatchAsync(entries, cancellationToken);
    }
}
