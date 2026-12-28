using System.Collections;
using System.Diagnostics;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 処方を読む口 IVisitPrescriptions（record-history.md 7.5、#1364）を、型を参照せずに名前で探して使う部品（実装前でもコンパイルできるように）。
/// (1) 試験のホストに探り口（<see cref="Path"/>）を足し、ログインした職員の要求の中で口を直に呼ぶ。(2) 登録された口を、失敗する・読めないと答える・別の患者のものを返す、に差し替える。
/// </summary>
internal sealed class VisitPrescriptionsProbe
{
    public const string Path = "/api/test-1364/visit-prescriptions";

    private static readonly Assembly Records = typeof(RecordsModule).Assembly;

    private static Type? Contract => Records.GetType("Zero.Modules.Records.IVisitPrescriptions");

    /// <summary>口が呼ばれたときの差し替え。null なら、もとの口をそのまま呼ぶ。引数は (メソッドの名前, 引数, もとの口を呼ぶ関数)。</summary>
    public Func<string, object?[], Func<object?[], object?>, object?>? Hook { get; set; }

    public static void AssertExists() => Assert.True(Contract is not null, "Zero.Modules.Records.IVisitPrescriptions がない（record-history.md 7.5。#1364 の実装で足す）");

    public void Configure(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new Filter()));
        builder.ConfigureTestServices(services =>
        {
            if (Contract is not { } contract || services.LastOrDefault(s => s.ServiceType == contract) is not { } original) return;
            services.Remove(original);
            services.Add(new ServiceDescriptor(contract, sp =>
            {
                var proxy = (Proxy)DispatchProxy.Create(contract, typeof(Proxy));
                proxy.Inner = original.ImplementationInstance ?? original.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!);
                proxy.Owner = this;
                return proxy;
            }, original.Lifetime));
        });
    }

    /// <summary>口の引数の「版への参照」の並びを作る。</summary>
    public static Array VersionRefs(params string[] versions)
    {
        var type = Records.GetType("Zero.Modules.Records.PrescriptionVersionRef") ?? throw new Xunit.Sdk.XunitException("PrescriptionVersionRef がない（7.5）");
        var from = type.GetMethod("From", [typeof(Guid)]) ?? throw new Xunit.Sdk.XunitException("PrescriptionVersionRef に From(Guid) がない");
        var array = Array.CreateInstance(type, versions.Length);
        for (var i = 0; i < versions.Length; i++) array.SetValue(from.Invoke(null, [Guid.Parse(versions[i])]), i);
        return array;
    }

    public static EncounterId[] Encounters(params string[] ids) => [.. ids.Select(i => EncounterId.From(Guid.Parse(i)))];

    public static PatientId Patient(string id) => PatientId.From(Guid.Parse(id));

    public static string Query(string patient, string encounter, string version) => $"{Path}?patient={patient}&encounter={encounter}&version={version}";

    private static async Task<object?> AwaitAsync(object? task)
    {
        await (Task)task!;
        return task.GetType().GetProperty("Result")!.GetValue(task);
    }

    /// <summary>渡された患者・受付・版で3つのメソッドを呼び、答えの数だけを返す。</summary>
    private static async Task<IResult> CallAsync(string patient, string encounter, string version, HttpContext http, CancellationToken ct)
    {
        var target = http.RequestServices.GetRequiredService(Contract!);
        object? Invoke(string method, params object?[] args) => Contract!.GetMethod(method)!.Invoke(target, args);
        await http.RequestServices.GetRequiredService<IUnitOfWork>().BeginAsync(ct);
        var canRead = (bool)(await AwaitAsync(Invoke("CanReadAsync", ct)))!;
        var states = ((IEnumerable)(await AwaitAsync(Invoke("StatesAsync", Patient(patient), Encounters(encounter), ct)))!).Cast<object>().Count();
        var contents = ((IEnumerable)(await AwaitAsync(Invoke("ContentsAsync", Patient(patient), VersionRefs(version), ct)))!).Cast<object>().Count();
        await http.RequestServices.GetRequiredService<IUnitOfWork>().RollbackAsync(ct);
        return Results.Ok(new { canRead, states, contents });
    }

    private sealed class Filter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapPost(Path, CallAsync));
        };
    }

    /// <summary>DispatchProxy が継ぐ型（公開の型でないと、動的に作る型から継げない）。</summary>
    public class Proxy : DispatchProxy
    {
        internal object Inner { get; set; } = null!;

        internal VisitPrescriptionsProbe Owner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            object? Original(object?[] a) => targetMethod!.Invoke(Inner, BindingFlags.DoNotWrapExceptions, null, a, null);
            return Owner.Hook is { } hook ? hook(targetMethod!.Name, args ?? [], Original) : Original(args ?? []);
        }
    }
}

/// <summary>
/// 1つの要求が DB へ送る照会を、数える・決まった番目の直前で止める部品。Npgsql が照会ごとに作る追跡（Activity）を、要求の traceparent で見分けて聞く。
/// 実装がどの書き方（EF・直の SQL）で読んでも、同じように数えられる。
/// </summary>
internal sealed class RequestCommands : IDisposable
{
    private readonly ActivityTraceId _trace = ActivityTraceId.CreateRandom();
    private readonly ActivityListener _listener;
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _release = new();
    private readonly int _pauseBefore;
    private int _count;

    /// <param name="pauseBefore">この番目（1 始まり）の照会の直前で止める。0 なら数えるだけ。</param>
    public RequestCommands(int pauseBefore = 0)
    {
        _pauseBefore = pauseBefore;
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Npgsql" or "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => options.TraceId == _trace ? ActivitySamplingResult.AllData : ActivitySamplingResult.None,
            ActivityStarted = OnStarted,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public (string Name, string Value) Header => ("traceparent", $"00-{_trace.ToHexString()}-{ActivitySpanId.CreateRandom().ToHexString()}-01");

    public int Count => Volatile.Read(ref _count);

    /// <summary>止める番目の照会の直前まで来たら終わる。</summary>
    public Task Reached => _reached.Task;

    public void Release() => _release.Set();

    private void OnStarted(Activity activity)
    {
        if (activity.Source.Name != "Npgsql" || activity.TraceId != _trace) return;
        if (Interlocked.Increment(ref _count) != _pauseBefore) return;
        _reached.TrySetResult();
        _release.Wait(TimeSpan.FromSeconds(60));
    }

    public void Dispose()
    {
        _release.Set();
        _listener.Dispose();
    }
}
